using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// OBS Studio для панели на телефоне (план 5б, разбор B8): одно постоянное соединение с obs-websocket v5 (OBS 28+, «Сервис» →
/// «Настройки сервера WebSocket»), состояние — по событиям, без опроса. Пароль вводит человек в программе; хранится зашифрованным
/// для его учётной записи Windows (DPAPI).
///  • Соединение живёт, пока плитки OBS кому-то видны (темы obs*) или минуту после команды, проверки в разделе и старого пульта;
///    потом через 30 с закрывается. OBS не отвечает — новая попытка раз в 5 с, и только пока соединение нужно (на этом компьютере
///    отказ мгновенный). Никто не смотрит — ни соединения, ни попыток.
///  • Identify: события Outputs, Scenes, Inputs, Ui (студийный режим) и General (OBS закрывается). Уровни входов (InputVolumeMeters,
///    частые) — Reidentify только пока видна плитка «Звук OBS» (тема obs:meters), не чаще 10 рассылок в секунду.
///  • Темы: obs — подключение, эфир, запись, буфер повтора, сцены (программа, следующая в студийном режиме); obs:stats — время эфира
///    и записи, битрейт, потери кадров (раз в 2 с, только пока тема нужна и что-то идёт); obs:audio — входы со звуком, громкость,
///    «без звука»; obs:meters — уровни; obs:shot — картинка текущей сцены (JPEG 320, не чаще 1 к/с, только пока тема нужна).
///  • Команды телефона (право OBS): obs.stream {on}, obs.record {on}, obs.scene {name}, obs.mute {k, on}; громкость — ползунок
///    obs:&lt;ключ входа&gt;. Кнопки старого пульта — Run (stream, record, clip, scene).
/// </summary>
public static class Obs
{
    public const string KHost = "obs.host", KPort = "obs.port", KPass = "obs.pass";
    public const int DefaultPort = 4455;
    public const string Topic = "obs", StatsTopic = "obs:stats", AudioTopic = "obs:audio", MetersTopic = "obs:meters", ShotTopic = "obs:shot";

    // Подписки на события obs-websocket v5 (EventSubscription).
    private const int EvGeneral = 1 << 0, EvScenes = 1 << 2, EvInputs = 1 << 3, EvOutputs = 1 << 6, EvUi = 1 << 10, EvMeters = 1 << 16;
    private const int EvBase = EvGeneral | EvScenes | EvInputs | EvOutputs | EvUi;

    /// <summary>Сколько держать соединение после команды или проверки и после того, как плитки OBS перестали быть видны.</summary>
    internal static int UseMs = 60_000, LingerMs = 30_000, RetryMs = 5000, RequestMs = 3500;
    private const int MaxInputs = 8;

    public sealed record State(bool Configured, bool Connected, bool Streaming, bool Recording, bool Replay, string Scene, List<string> Scenes, string Problem);

    private static PanelHost host;
    private static readonly object Gate = new();

    /// <summary>Для проверок и пробы: адрес и пароль подставного сервера вместо настроек (null — настройки программы).</summary>
    internal static Func<(string Host, int Port, string Password)> TestEndpoint;

    public static void Init(PanelHost h) => host ??= h;

    public static (string Host, int Port, bool HasPassword) Settings()
    {
        if (TestEndpoint is { } t) { var e = t(); return (e.Host, e.Port, !string.IsNullOrEmpty(e.Password)); }
        var s = host?.Settings;
        string h = s?.Get(KHost) is { Length: > 0 } v ? v : "127.0.0.1";
        int p = int.TryParse(s?.Get(KPort), out int x) && x is > 0 and < 65536 ? x : DefaultPort;
        return (h, p, !string.IsNullOrEmpty(s?.Get(KPass)));
    }

    private static string Password() => TestEndpoint is { } t ? t().Password ?? "" : host?.Settings.Get(KPass) is { Length: > 0 } p ? Unprotect(p) : "";

    /// <summary>Сохранить адрес и пароль (password == null — пароль не менять, "" — без пароля). Соединение начинается заново.</summary>
    public static void Save(string hostName, int port, string password)
    {
        var s = host?.Settings; if (s == null) return;
        s.Set(KHost, string.IsNullOrWhiteSpace(hostName) ? "127.0.0.1" : hostName.Trim());
        s.Set(KPort, (port is > 0 and < 65536 ? port : DefaultPort).ToString());
        if (password != null) s.Set(KPass, password.Length == 0 ? "" : Protect(password));
        s.Save();
        Restart();
    }

    public static bool Configured => TestEndpoint != null || host?.Settings.Get(KHost) is { Length: > 0 } || host?.Settings.Get(KPass) is { Length: > 0 };

    // ───────────── Состояние (по событиям) ─────────────

    private sealed class Input
    {
        public string Key, Name, Kind;
        public double Mul;
        public bool Muted;
        public double Level;
    }

    private static bool connected, live, rec, recPaused, replay, studio;
    private static string scene = "", preview = "", problem = "";
    private static List<string> scenes = new();
    private static long liveAt, recAt;           // TickCount64 начала эфира и записи (по OBS: outputDuration)
    private static long recPausedMs;             // запись на паузе: сколько уже записано
    private static double kbps, dropPct;
    private static long dropFrames, totalFrames, lastBytes, lastBytesAt;
    private static List<Input> inputs = new();
    private static bool inputsRead;
    private static string shotJson;
    private static long shotAt;

    private static long Now => Environment.TickCount64;

    /// <summary>Состояние для кнопок старого пульта и раздела. Соединение нужно ещё минуту (если OBS настроен).</summary>
    public static State Status()
    {
        if (!Configured) return new(false, false, false, false, false, "", new(), "");
        Touch();
        lock (Gate) return new(true, connected, live, rec, replay, scene, scenes.ToList(), connected ? "" : problem.Length > 0 ? problem : L.T("Подключаюсь к OBS…"));
    }

    /// <summary>Проверка из раздела «Телефон»: подключиться (или дождаться ответа OBS) не дольше 5 с.</summary>
    public static async Task<State> TryConnect()
    {
        if (!Configured) return Status();
        Touch();
        long until = Now + 5000;
        while (Now < until)
        {
            lock (Gate) if (connected || (problem.Length > 0 && attempts > 0)) break;
            await Task.Delay(100).ConfigureAwait(false);
        }
        return Status();
    }

    private static object Snapshot()
    {
        lock (Gate)
        {
            long now = Now;
            return new
            {
                conf = Configured, on = connected, problem = connected ? "" : problem,
                live, liveMs = live && liveAt > 0 ? now - liveAt : 0, rec, recMs = rec ? (recPaused ? recPausedMs : recAt > 0 ? now - recAt : 0) : 0, recPaused,
                replay, scene, pre = studio ? preview : "", studio, scenes = scenes.ToList(),
            };
        }
    }

    private static object Stats()
    {
        lock (Gate)
        {
            long now = Now;
            return new
            {
                live, liveMs = live && liveAt > 0 ? now - liveAt : 0, kbps = Math.Round(kbps), drop = dropFrames, total = totalFrames, dropPct = Math.Round(dropPct, 1),
                rec, recMs = rec ? (recPaused ? recPausedMs : recAt > 0 ? now - recAt : 0) : 0, recPaused,
            };
        }
    }

    private static object Audio()
    {
        lock (Gate)
            return new { on = connected, list = inputs.Select(i => new { k = i.Key, name = i.Name, v = Math.Round(Math.Cbrt(Math.Clamp(i.Mul, 0, 1)), 3), mute = i.Muted }).ToList() };
    }

    private static void PublishState() { if (Watching(Topic)) PanelHub.Publish(Topic, Snapshot()); }
    private static void PublishStats() { if (Watching(StatsTopic)) PanelHub.Publish(StatsTopic, Stats()); }
    private static void PublishAudio() { if (Watching(AudioTopic)) PanelHub.Publish(AudioTopic, Audio()); }

    private static bool Watching(string topic) => PanelHub.Watched().Contains(topic);
    private static bool AnyWatched() => PanelHub.Watched().Any(t => t == Topic || t.StartsWith("obs:", StringComparison.Ordinal));

    // ───────────── Жизнь соединения ─────────────

    private static int hooked;
    private static long wantUntil;
    private static Task loop;
    private static CancellationTokenSource life;
    private static ClientWebSocket ws;
    private static readonly SemaphoreSlim SendLock = new(1, 1);
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement?>> waiting = new();
    /// <summary>Разбудить цикл соединения (настройки поменялись, соединение стало ненужным): не ждать паузу повтора.</summary>
    private static readonly SemaphoreSlim wake = new(0);
    private static void Wake() { if (wake.CurrentCount == 0) wake.Release(); }
    private static Timer idleTimer, tickTimer;
    private static bool meters, ticking;
    private static int attempts;
    private static long metersAt;
    /// <summary>Сколько раз за жизнь программы открывалось соединение (для проверок бюджета).</summary>
    internal static int Connects;

    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.WatchedChanged += OnWatched;
        PanelHub.CommandFor("obs.stream", PanelRight.Obs, (_, a) => Do(Bool(a, "on") ? "StartStream" : "StopStream", null, Bool(a, "on") ? L.T("эфир начат") : L.T("эфир остановлен")));
        PanelHub.CommandFor("obs.record", PanelRight.Obs, (_, a) => Do(Bool(a, "on") ? "StartRecord" : "StopRecord", null, Bool(a, "on") ? L.T("запись начата") : L.T("запись остановлена")));
        PanelHub.CommandFor("obs.scene", PanelRight.Obs, (_, a) => SceneCmd(Str(a, "name")));
        PanelHub.CommandFor("obs.mute", PanelRight.Obs, (_, a) => MuteCmd(Str(a, "k"), Bool(a, "on")));
        PanelHub.Slider("obs:", PanelRight.Obs, (ch, v) => SetVolume(ch["obs:".Length..], v));
    }

    private static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static bool Bool(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    private static bool wasWatched;

    private static void OnWatched()
    {
        bool any = AnyWatched();
        // Линия «ещё 30 с» — только когда плитки OBS перестали быть видны; смена чужих тем (показатели, звук) её не продлевает.
        bool gone;
        lock (Gate) { gone = wasWatched && !any; wasWatched = any; if (any || gone) wantUntil = Math.Max(wantUntil, Now + LingerMs); }
        if (any) Kick();
        else lock (Gate) ScheduleIdle();
        // Новый подписчик — сразу текущее (PanelHub отдаёт последний patch, но его могло не быть).
        if (any) { PublishState(); PublishStats(); if (Watching(AudioTopic) && !inputsRead) _ = Task.Run(ReadInputs); else PublishAudio(); }
        SyncMeters();
        SyncTick();
    }

    /// <summary>Соединение нужно ещё UseMs (команда, проверка, старый пульт).</summary>
    private static void Touch()
    {
        if (!Configured) return;            // не настроен — соединение не нужно и потом
        lock (Gate) wantUntil = Math.Max(wantUntil, Now + UseMs);
        Kick();
    }

    private static bool Wanted() { lock (Gate) return Configured && !authFailed && (AnyWatched() || Now < wantUntil); }

    /// <summary>OBS не принял пароль (4009): попыток нет, пока человек не сохранит адрес и пароль заново.</summary>
    private static bool authFailed;

    private static void Kick()
    {
        if (!Configured) return;
        lock (Gate)
        {
            ScheduleIdle();
            // OBS отверг пароль — не повторяем, пока настройки не сохранят заново (Save → Restart).
            if (authFailed) return;
            // Живой цикл — ничего; цикл, которому уже отменили жизнь (Restart, Idle), заканчивается сам — начинаем новый.
            if (loop != null && !loop.IsCompleted && life != null && !life.IsCancellationRequested) return;
            if (life != null && life.IsCancellationRequested) { var old = life; _ = loop?.ContinueWith(_ => old.Dispose(), TaskScheduler.Default) ?? Task.Run(old.Dispose); }
            life = new CancellationTokenSource();
            var token = life.Token;
            int gen = ++loopGen;
            loop = Task.Run(() => Loop(token, gen));
        }
    }

    /// <summary>Под Gate: когда соединение станет ненужным — проверить и закрыть.</summary>
    private static void ScheduleIdle()
    {
        idleTimer ??= new Timer(_ => Idle());
        if (AnyWatched()) { idleTimer.Change(Timeout.Infinite, Timeout.Infinite); return; }
        long due = Math.Max(50, wantUntil - Now + 50);
        idleTimer.Change(due, Timeout.Infinite);
    }

    private static void Idle()
    {
        if (Wanted()) { lock (Gate) ScheduleIdle(); return; }
        CancellationTokenSource c;
        lock (Gate) c = life;
        try { c?.Cancel(); } catch { }
        Wake();
    }

    /// <summary>
    /// Настройки изменились: закрыть соединение и, если оно нужно, открыть заново. Не ждёт старый цикл (зовётся из окна программы):
    /// Kick видит отменённую жизнь и сразу начинает новый цикл; старый, заканчиваясь, чужое состояние не трогает (поколение loopGen).
    /// </summary>
    private static void Restart()
    {
        CancellationTokenSource c;
        lock (Gate) { c = life; problem = ""; attempts = 0; authFailed = false; }
        try { c?.Cancel(); } catch { }
        Wake();
        if (Wanted()) Kick();
        PublishState();
    }

    private static int loopGen;

    private static async Task Loop(CancellationToken ct, int gen)
    {
        try
        {
            while (!ct.IsCancellationRequested && Wanted())
            {
                try
                {
                    await ConnectAsync(ct, gen).ConfigureAwait(false);
                    await ReadLoop(ct, gen).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    lock (Gate)
                    {
                        if (gen == loopGen) { problem = Explain(ex); attempts++; }
                        if (ex is ObsError { Code: 4009 } && gen == loopGen) authFailed = true;
                    }
                }
                catch { }
                Disconnected(gen);
                if (authFailed) { PublishState(); break; }
                if (ct.IsCancellationRequested || !Wanted()) break;
                // Новая попытка через RetryMs — или раньше, если настройки поменялись; ненужное соединение не ждёт.
                await wake.WaitAsync(RetryMs).ConfigureAwait(false);
            }
        }
        finally
        {
            Disconnected(gen);
            bool mine;
            lock (Gate) { mine = gen == loopGen; if (mine) { loop = null; if (!authFailed) attempts = 0; } }
            // Пока цикл заканчивался, соединение снова понадобилось (Kick видел ещё живой цикл) — свой цикл, не отменённый.
            if (mine && !ct.IsCancellationRequested && Wanted()) Kick();
        }
    }

    /// <summary>Соединение цикла gen закрылось. Старый (отменённый) цикл состояние нового не трогает.</summary>
    private static void Disconnected(int gen)
    {
        ClientWebSocket old;
        bool was;
        lock (Gate)
        {
            if (gen != loopGen) return;
            old = ws; ws = null; was = connected; connected = false; meters = false;
            live = rec = replay = studio = recPaused = false; scenes = new(); scene = preview = ""; inputs = new(); inputsRead = false; shotJson = null;
        }
        try { old?.Abort(); old?.Dispose(); } catch { }
        foreach (var kv in waiting) kv.Value.TrySetException(new WebSocketException("closed"));
        waiting.Clear();
        SyncTick();
        if (was) { PublishState(); PublishAudio(); }
    }

    private static async Task ConnectAsync(CancellationToken ct, int gen)
    {
        var sock = new ClientWebSocket();
        try { await ConnectAsync(sock, ct, gen).ConfigureAwait(false); }
        catch { try { sock.Abort(); sock.Dispose(); } catch { } throw; }      // не подключился — сокет не держим
        Interlocked.Increment(ref Connects);
        // Начальное состояние — запросами (дальше — только события). Ответы читает ReadLoop, поэтому — в фоне.
        _ = Task.Run(ReadAll);
    }

    private static async Task ConnectAsync(ClientWebSocket sock, CancellationToken ct, int gen)
    {
        var (h, port, _) = Settings();
        sock.Options.AddSubProtocol("obswebsocket.json");
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
        to.CancelAfter(RequestMs);
        await sock.ConnectAsync(new Uri($"ws://{h}:{port}"), to.Token).ConfigureAwait(false);
        using (var hello = await Receive(sock, to.Token).ConfigureAwait(false))
        {
            var d = hello.RootElement.GetProperty("d");
            object auth = null;
            if (d.TryGetProperty("authentication", out var a) && a.ValueKind == JsonValueKind.Object)
            {
                string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Password() + a.GetProperty("salt").GetString())));
                auth = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + a.GetProperty("challenge").GetString())));
            }
            bool m = Watching(MetersTopic);
            var identify = JsonSerializer.Serialize(new { op = 1, d = new { rpcVersion = 1, authentication = auth, eventSubscriptions = EvBase | (m ? EvMeters : 0) } });
            await sock.SendAsync(Encoding.UTF8.GetBytes(identify), WebSocketMessageType.Text, true, to.Token).ConfigureAwait(false);
            lock (Gate) meters = m;
        }
        using (var ok = await Receive(sock, to.Token).ConfigureAwait(false))
            if (ok.RootElement.GetProperty("op").GetInt32() != 2) throw new ObsError(4009, "identify");
        lock (Gate)
        {
            // Пока подключались, цикл сменился (Restart): это соединение уже не нужно.
            if (gen != loopGen || ct.IsCancellationRequested) throw new OperationCanceledException();
            ws = sock; connected = true; problem = "";
        }
    }

    private static async Task ReadAll()
    {
        try
        {
            var st = await Request("GetStreamStatus").ConfigureAwait(false);
            var rc = await Request("GetRecordStatus").ConfigureAwait(false);
            bool rp = false;
            try { rp = (await Request("GetReplayBufferStatus").ConfigureAwait(false))?.GetProperty("outputActive").GetBoolean() == true; } catch { }
            var sl = await Request("GetSceneList").ConfigureAwait(false);
            bool sm = false;
            try { sm = (await Request("GetStudioModeEnabled").ConfigureAwait(false))?.GetProperty("studioModeEnabled").GetBoolean() == true; } catch { }
            lock (Gate)
            {
                live = st?.GetProperty("outputActive").GetBoolean() == true;
                liveAt = live ? Now - Long(st, "outputDuration") : 0;
                rec = rc?.GetProperty("outputActive").GetBoolean() == true;
                recPaused = rc is JsonElement r && r.TryGetProperty("outputPaused", out var pz) && pz.ValueKind == JsonValueKind.True;
                recAt = rec ? Now - Long(rc, "outputDuration") : 0;
                recPausedMs = recPaused ? Long(rc, "outputDuration") : 0;
                replay = rp; studio = sm;
                ApplyScenes(sl);
            }
            PublishState();
            SyncTick();
            if (Watching(AudioTopic)) await ReadInputs().ConfigureAwait(false);
        }
        catch (Exception ex) { Log.Error("OBS: начальное состояние", ex); }
    }

    private static long Long(JsonElement? e, string k) => e is JsonElement x && x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    /// <summary>Под Gate: список сцен (OBS отдаёт снизу вверх — разворачиваем), программа и следующая.</summary>
    private static void ApplyScenes(JsonElement? sl)
    {
        if (sl is not JsonElement s || s.ValueKind != JsonValueKind.Object) return;
        var names = new List<string>();
        if (s.TryGetProperty("scenes", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var x in arr.EnumerateArray().Reverse()) if (x.TryGetProperty("sceneName", out var n) && n.GetString() is { } nm) names.Add(nm);
        scenes = names;
        if (s.TryGetProperty("currentProgramSceneName", out var c) && c.ValueKind == JsonValueKind.String) scene = c.GetString() ?? "";
        if (s.TryGetProperty("currentPreviewSceneName", out var p) && p.ValueKind == JsonValueKind.String) preview = p.GetString() ?? "";
    }

    /// <summary>Входы со звуком (не больше MaxInputs): громкость и «без звука». Входы без звука OBS отвергает — пропускаются.</summary>
    private static async Task ReadInputs()
    {
        try
        {
            var list = await Request("GetInputList").ConfigureAwait(false);
            var found = new List<Input>();
            if (list is JsonElement l && l.TryGetProperty("inputs", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                // Звуковые захваты — первыми (микрофон, звук рабочего стола, программы), дальше остальные по порядку OBS.
                var all = arr.EnumerateArray().Select(x => (Name: x.TryGetProperty("inputName", out var n) ? n.GetString() ?? "" : "",
                    Kind: x.TryGetProperty("unversionedInputKind", out var k) ? k.GetString() ?? "" : x.TryGetProperty("inputKind", out var k2) ? k2.GetString() ?? "" : ""))
                    .Where(x => x.Name.Length > 0).OrderBy(x => x.Kind.Contains("audio", StringComparison.OrdinalIgnoreCase) || x.Kind.Contains("wasapi") ? 0 : 1).ToList();
                foreach (var (name, kind) in all)
                {
                    if (found.Count >= MaxInputs) break;
                    try
                    {
                        var v = await Request("GetInputVolume", new { inputName = name }).ConfigureAwait(false);
                        var m = await Request("GetInputMute", new { inputName = name }).ConfigureAwait(false);
                        found.Add(new Input { Key = KeyOf(name), Name = name, Kind = kind, Mul = v is JsonElement ve && ve.TryGetProperty("inputVolumeMul", out var mul) ? mul.GetDouble() : 1, Muted = m?.GetProperty("inputMuted").GetBoolean() == true });
                    }
                    catch (ObsError) { }          // у входа нет звука
                }
            }
            lock (Gate) { inputs = found; inputsRead = true; }
            PublishAudio();
        }
        catch { }
    }

    /// <summary>Ключ входа для канала ползунка: имя входа может содержать что угодно, ключ — 10 латинских знаков.</summary>
    internal static string KeyOf(string name) => "i" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name)))[..9].ToLowerInvariant();

    private static async Task ReadLoop(CancellationToken ct, int gen)
    {
        ClientWebSocket sock;
        lock (Gate) sock = gen == loopGen ? ws : null;
        if (sock == null) return;
        while (!ct.IsCancellationRequested)
        {
            using var doc = await Receive(sock, ct).ConfigureAwait(false);
            var root = doc.RootElement;
            int op = root.GetProperty("op").GetInt32();
            var d = root.GetProperty("d");
            if (op == 7)
            {
                string id = d.GetProperty("requestId").GetString() ?? "";
                if (!waiting.TryRemove(id, out var tcs)) continue;
                var status = d.GetProperty("requestStatus");
                if (!status.GetProperty("result").GetBoolean())
                    tcs.TrySetException(new ObsError(status.GetProperty("code").GetInt32(), status.TryGetProperty("comment", out var cm) ? cm.GetString() ?? "" : ""));
                else tcs.TrySetResult(d.TryGetProperty("responseData", out var rd) ? rd.Clone() : null);
            }
            else if (op == 5)
            {
                try { OnEvent(d.GetProperty("eventType").GetString() ?? "", d.TryGetProperty("eventData", out var ed) ? ed : default); }
                catch (Exception ex) { Log.Error("OBS: событие", ex); }
            }
        }
    }

    private static void OnEvent(string type, JsonElement e)
    {
        string S(string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        bool B(string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        switch (type)
        {
            case "StreamStateChanged":
                lock (Gate) { bool was = live; live = B("outputActive"); if (live && !was) { liveAt = Now; lastBytes = 0; lastBytesAt = 0; kbps = 0; dropFrames = totalFrames = 0; dropPct = 0; } if (!live) liveAt = 0; }
                PublishState(); PublishStats(); SyncTick(); break;
            case "RecordStateChanged":
            {
                string st = S("outputState");
                lock (Gate)
                {
                    bool was = rec;
                    rec = B("outputActive");
                    if (rec && !was) { recAt = Now; recPaused = false; }
                    if (st == "OBS_WEBSOCKET_OUTPUT_PAUSED" && !recPaused) { recPaused = true; recPausedMs = recAt > 0 ? Now - recAt : 0; }
                    else if (st == "OBS_WEBSOCKET_OUTPUT_RESUMED" && recPaused) { recPaused = false; recAt = Now - recPausedMs; }
                    if (!rec) { recAt = 0; recPaused = false; }
                }
                PublishState(); PublishStats(); SyncTick(); break;
            }
            case "ReplayBufferStateChanged":
                lock (Gate) replay = B("outputActive");
                PublishState(); break;
            case "CurrentProgramSceneChanged":
                lock (Gate) scene = S("sceneName");
                PublishState(); break;
            case "CurrentPreviewSceneChanged":
                lock (Gate) preview = S("sceneName");
                PublishState(); break;
            case "StudioModeStateChanged":
                lock (Gate) studio = B("studioModeEnabled");
                if (studio) _ = Task.Run(async () => { try { var p = await Request("GetCurrentPreviewScene").ConfigureAwait(false); lock (Gate) preview = p?.GetProperty("currentPreviewSceneName").GetString() ?? ""; PublishState(); } catch { } });
                PublishState(); break;
            case "SceneListChanged":
                lock (Gate)
                {
                    var names = new List<string>();
                    if (e.TryGetProperty("scenes", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        foreach (var x in arr.EnumerateArray().Reverse()) if (x.TryGetProperty("sceneName", out var n) && n.GetString() is { } nm) names.Add(nm);
                    scenes = names;
                }
                PublishState(); break;
            case "SceneCreated": case "SceneRemoved": case "SceneNameChanged":
                _ = Task.Run(async () => { try { var sl = await Request("GetSceneList").ConfigureAwait(false); lock (Gate) ApplyScenes(sl); PublishState(); } catch { } });
                break;
            case "InputMuteStateChanged":
                lock (Gate) foreach (var i in inputs) if (i.Name == S("inputName")) i.Muted = B("inputMuted");
                PublishAudio(); break;
            case "InputVolumeChanged":
                lock (Gate) foreach (var i in inputs) if (i.Name == S("inputName") && e.TryGetProperty("inputVolumeMul", out var mul)) i.Mul = mul.GetDouble();
                PublishAudio(); break;
            case "InputCreated": case "InputRemoved": case "InputNameChanged":
                lock (Gate) inputsRead = false;
                if (Watching(AudioTopic)) _ = Task.Run(ReadInputs);
                break;
            case "InputVolumeMeters":
                OnMeters(e); break;
            case "ExitStarted":
                // Соединение закроет сам OBS; цикл попробует снова через RetryMs, пока плитки видны.
                lock (Gate) problem = L.T("OBS закрывается");
                break;
        }
    }

    /// <summary>Уровни входов: пик по каналам → 0…1 по шкале −60…0 дБ. Рассылка не чаще 10 раз в секунду.</summary>
    private static void OnMeters(JsonElement e)
    {
        if (!e.TryGetProperty("inputs", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        var sb = new StringBuilder("{");
        lock (Gate)
        {
            foreach (var x in arr.EnumerateArray())
            {
                string name = x.TryGetProperty("inputName", out var n) ? n.GetString() ?? "" : "";
                var inp = inputs.FirstOrDefault(i => i.Name == name);
                if (inp == null) continue;
                double peak = 0;
                if (x.TryGetProperty("inputLevelsMul", out var ch) && ch.ValueKind == JsonValueKind.Array)
                    foreach (var c in ch.EnumerateArray())
                        if (c.ValueKind == JsonValueKind.Array && c.GetArrayLength() >= 2 && c[1].ValueKind == JsonValueKind.Number) peak = Math.Max(peak, c[1].GetDouble());
                inp.Level = peak <= 0.001 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 60, 0, 1);
            }
            long now = Now;
            if (now - metersAt < 100) return;
            metersAt = now;
            bool first = true;
            foreach (var i in inputs)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(i.Key).Append("\":").Append(Math.Round(i.Level, 2).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        sb.Append('}');
        PanelHub.PublishJson(MetersTopic, sb.ToString());
    }

    /// <summary>Уровни нужны (плитка «Звук OBS» видна) — Reidentify с InputVolumeMeters, не нужны — без них.</summary>
    private static void SyncMeters()
    {
        bool want = Watching(MetersTopic);
        ClientWebSocket sock;
        lock (Gate) { if (!connected || meters == want) return; meters = want; sock = ws; }
        _ = Task.Run(async () =>
        {
            try { await SendJson(sock, new { op = 3, d = new { eventSubscriptions = EvBase | (want ? EvMeters : 0) } }).ConfigureAwait(false); }
            catch { }
        });
    }

    /// <summary>Раз в секунду, только пока нужно: картинка сцены (тема obs:shot) и раз в 2 с — битрейт и потери (obs:stats, если что-то идёт).</summary>
    private static void SyncTick()
    {
        bool want;
        lock (Gate) want = connected && (Watching(ShotTopic) || (Watching(StatsTopic) && (live || rec)));
        lock (Gate)
        {
            if (want == ticking) return;
            ticking = want;
            tickTimer ??= new Timer(_ => Tick());
            tickTimer.Change(want ? 0 : Timeout.Infinite, want ? 1000 : Timeout.Infinite);
        }
    }

    private static int tickBusy, tickN;

    private static void Tick()
    {
        if (Interlocked.Exchange(ref tickBusy, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                int n = Interlocked.Increment(ref tickN);
                bool on, l, r;
                string sc;
                lock (Gate) { on = connected; l = live; r = rec; sc = scene; }
                if (!on) return;
                if (Watching(ShotTopic) && sc.Length > 0)
                {
                    try
                    {
                        var s = await Request("GetSourceScreenshot", new { sourceName = sc, imageFormat = "jpg", imageWidth = 320, imageCompressionQuality = 60 }).ConfigureAwait(false);
                        string data = s?.GetProperty("imageData").GetString() ?? "";
                        if (data.StartsWith("data:image/", StringComparison.Ordinal) && data.Length < 400_000)
                        {
                            string json = JsonSerializer.Serialize(new { img = data, scene = sc });
                            lock (Gate) { shotJson = json; shotAt = Now; }
                            PanelHub.PublishJson(ShotTopic, json);
                        }
                    }
                    catch (ObsError) { }
                }
                if (n % 2 == 0 && Watching(StatsTopic) && (l || r))
                {
                    if (l)
                    {
                        var st = await Request("GetStreamStatus").ConfigureAwait(false);
                        lock (Gate)
                        {
                            long bytes = Long(st, "outputBytes"), now = Now;
                            if (lastBytesAt > 0 && now > lastBytesAt && bytes >= lastBytes) kbps = (bytes - lastBytes) * 8.0 / (now - lastBytesAt);
                            lastBytes = bytes; lastBytesAt = now;
                            dropFrames = Long(st, "outputSkippedFrames"); totalFrames = Long(st, "outputTotalFrames");
                            dropPct = totalFrames > 0 ? dropFrames * 100.0 / totalFrames : 0;
                            long dur = Long(st, "outputDuration");
                            if (dur > 0) liveAt = now - dur;
                        }
                    }
                    if (r)
                    {
                        var rc = await Request("GetRecordStatus").ConfigureAwait(false);
                        lock (Gate)
                        {
                            long dur = Long(rc, "outputDuration");
                            recPaused = rc is JsonElement x && x.TryGetProperty("outputPaused", out var p) && p.ValueKind == JsonValueKind.True;
                            if (recPaused) recPausedMs = dur; else if (dur > 0) recAt = Now - dur;
                        }
                    }
                    PublishStats();
                }
            }
            catch { }
            finally { Volatile.Write(ref tickBusy, 0); }
        });
    }

    // ───────────── Запросы ─────────────

    private sealed class ObsError : Exception { public int Code; public ObsError(int code, string msg) : base(msg) => Code = code; }

    private static async Task<JsonElement?> Request(string type, object data = null)
    {
        ClientWebSocket sock;
        lock (Gate) sock = connected ? ws : null;
        if (sock == null) throw new InvalidOperationException(L.T("OBS не подключён."));
        string id = Guid.NewGuid().ToString("N")[..12];
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = tcs;
        try
        {
            await SendJson(sock, new { op = 6, d = new { requestType = type, requestId = id, requestData = data } }).ConfigureAwait(false);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(RequestMs)).ConfigureAwait(false);
            if (done != tcs.Task) throw new TimeoutException();
            return await tcs.Task.ConfigureAwait(false);
        }
        finally { waiting.TryRemove(id, out _); }
    }

    private static async Task SendJson(ClientWebSocket sock, object msg)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg));
        await SendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var to = new CancellationTokenSource(RequestMs);
            await sock.SendAsync(bytes, WebSocketMessageType.Text, true, to.Token).ConfigureAwait(false);
        }
        finally { SendLock.Release(); }
    }

    private static async Task<JsonDocument> Receive(ClientWebSocket sock, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await sock.ReceiveAsync(buf, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close)
                throw new ObsError(sock.CloseStatus.HasValue ? (int)sock.CloseStatus.Value : 0, sock.CloseStatusDescription ?? "closed");
            ms.Write(buf, 0, r.Count);
            if (ms.Length > 16 * 1024 * 1024) throw new InvalidOperationException("OBS: слишком длинный ответ");
            if (r.EndOfMessage) break;
        }
        return JsonDocument.Parse(ms.ToArray());
    }

    private static string Explain(Exception ex) => ex switch
    {
        ObsError o when o.Code == 4009 => L.T("OBS не принял пароль. Проверьте его в «Сервис» → «Настройки сервера WebSocket»."),
        WebSocketException or TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException => L.T("OBS не отвечает: запустите OBS и включите «Сервис» → «Настройки сервера WebSocket» → «Включить сервер WebSocket»."),
        _ => ex.Message,
    };

    /// <summary>Подключиться (если ещё нет) и дождаться соединения не дольше RequestMs; нет — исключение с понятным текстом.</summary>
    private static async Task Ready()
    {
        if (!Configured) throw new PanelError(L.T("OBS не настроен: адрес и пароль — на компьютере, раздел «Телефон» → «Подключение» → OBS."));
        Touch();
        long until = Now + RequestMs;
        while (Now < until)
        {
            lock (Gate) if (connected) return;
            await Task.Delay(50).ConfigureAwait(false);
        }
        string p;
        lock (Gate) p = problem;
        throw new PanelError(p.Length > 0 ? p : L.T("OBS не отвечает."));
    }

    private static object Do(string request, object data, string done)
    {
        Wait(Ready());
        Wait(Request(request, data));
        return new { text = done };
    }

    private static void Wait(Task t)
    {
        try { t.GetAwaiter().GetResult(); }
        catch (ObsError e) { throw new PanelError(Friendly(e)); }
        catch (TimeoutException) { throw new PanelError(L.T("OBS не отвечает.")); }
    }

    private static T Wait<T>(Task<T> t)
    {
        try { return t.GetAwaiter().GetResult(); }
        catch (ObsError e) { throw new PanelError(Friendly(e)); }
        catch (TimeoutException) { throw new PanelError(L.T("OBS не отвечает.")); }
    }

    private static string Friendly(ObsError e) => e.Code switch
    {
        500 => L.T("в OBS это уже включено"),
        501 => L.T("в OBS это не включено"),
        600 => L.T("в OBS такого нет"),
        601 => L.T("в OBS такое уже есть"),
        _ => e.Message.Length > 0 ? "OBS: " + e.Message : L.T("OBS отказал"),
    };

    private static object SceneCmd(string name)
    {
        if (name.Length == 0) throw new PanelError(L.T("Сцена не выбрана."));
        Wait(Ready());
        bool sm; string pre;
        lock (Gate) { sm = studio; pre = preview; }
        // Студийный режим: касание — сцена «следующая» (в рамке), касание следующей — в эфир.
        if (sm && name != pre) { Wait(Request("SetCurrentPreviewScene", new { sceneName = name })); return new { text = L.F("следующая: «{0}»", name) }; }
        Wait(Request("SetCurrentProgramScene", new { sceneName = name }));
        return new { text = L.F("сцена «{0}»", name) };
    }

    private static object MuteCmd(string key, bool on)
    {
        Wait(Ready());
        string name;
        lock (Gate) name = inputs.FirstOrDefault(i => i.Key == key)?.Name;
        if (name == null) throw new PanelError(L.T("Такого источника звука в OBS нет."));
        Wait(Request("SetInputMute", new { inputName = name, inputMuted = on }));
        return new { mute = on };
    }

    /// <summary>Ползунок obs:&lt;ключ&gt;: 0…1 на телефоне → множитель громкости OBS (кубическая шкала, как слышит ухо).</summary>
    private static void SetVolume(string key, double v)
    {
        string name;
        lock (Gate) name = connected ? inputs.FirstOrDefault(i => i.Key == key)?.Name : null;
        if (name == null) return;
        double mul = Math.Pow(Math.Clamp(v, 0, 1), 3);
        lock (Gate) foreach (var i in inputs) if (i.Key == key) i.Mul = mul;
        // Не ждём ответа: поток ползунков общий (звук компьютера тоже), следующий шаг придёт не раньше чем через 40 мс.
        Request("SetInputVolume", new { inputName = name, inputVolumeMul = mul }).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Действие кнопки старого пульта: stream, record, clip, scene. Возвращает текст для телефона.</summary>
    public static string Run(string what, string sceneName)
    {
        try
        {
            switch (what)
            {
                case "stream":
                {
                    Wait(Ready());
                    bool now = Wait(Request("ToggleStream"))?.GetProperty("outputActive").GetBoolean() == true;
                    return now ? L.T("эфир начат") : L.T("эфир остановлен");
                }
                case "record":
                {
                    Wait(Ready());
                    bool now = Wait(Request("ToggleRecord"))?.GetProperty("outputActive").GetBoolean() == true;
                    return now ? L.T("запись начата") : L.T("запись остановлена");
                }
                case "clip":
                    Wait(Ready());
                    try { Request("SaveReplayBuffer").GetAwaiter().GetResult(); return L.T("клип сохранён"); }
                    catch (ObsError e) when (e.Code == 501) { throw new InvalidOperationException(L.T("в OBS не включён буфер повтора: «Настройки» → «Вывод» → «Буфер повтора», затем «Запустить буфер повтора»")); }
                    catch (ObsError e) { throw new InvalidOperationException(Friendly(e)); }
                    catch (TimeoutException) { throw new InvalidOperationException(L.T("OBS не отвечает.")); }
                case "scene":
                    Wait(Ready());
                    Wait(Request("SetCurrentProgramScene", new { sceneName }));
                    return L.F("сцена «{0}»", sceneName);
            }
        }
        catch (PanelError e) { throw new InvalidOperationException(e.Message); }
        throw new InvalidOperationException(L.T("неизвестное действие OBS"));
    }

    /// <summary>JPEG текущей сцены (старый адрес obs/shot): последний снимок темы obs:shot или новый запрос (не чаще раза в 1,5 с). null — нет.</summary>
    public static byte[] Screenshot()
    {
        string sc, json;
        long at;
        lock (Gate) { sc = connected ? scene : ""; json = shotJson; at = shotAt; }
        Touch();
        try
        {
            if (json == null || Now - at > 1500)
            {
                if (sc.Length == 0) return null;
                var s = Request("GetSourceScreenshot", new { sourceName = sc, imageFormat = "jpg", imageWidth = 480, imageCompressionQuality = 70 }).GetAwaiter().GetResult();
                string data = s?.GetProperty("imageData").GetString() ?? "";
                int comma = data.IndexOf(',');
                return comma > 0 ? Convert.FromBase64String(data[(comma + 1)..]) : null;
            }
            using var doc = JsonDocument.Parse(json);
            string img = doc.RootElement.GetProperty("img").GetString() ?? "";
            int c = img.IndexOf(',');
            return c > 0 ? Convert.FromBase64String(img[(c + 1)..]) : null;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- пароль: DPAPI текущего пользователя
    internal static string Protect(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(data.Length) };
        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            if (!CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, out var output)) throw new InvalidOperationException("DPAPI");
            try { var bytes = new byte[output.Size]; Marshal.Copy(output.Data, bytes, 0, output.Size); return Convert.ToBase64String(bytes); }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    internal static string Unprotect(string base64)
    {
        try
        {
            var data = Convert.FromBase64String(base64 ?? "");
            var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
            try
            {
                Marshal.Copy(data, 0, input.Data, data.Length);
                if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, out var output)) return "";
                try { var bytes = new byte[output.Size]; Marshal.Copy(output.Data, bytes, 0, output.Size); return Encoding.UTF8.GetString(bytes); }
                finally { LocalFree(output.Data); }
            }
            finally { Marshal.FreeHGlobal(input.Data); }
        }
        catch { return ""; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob dataIn, string description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);

    // ---------------------------------------------------------------- самопроверка на подставном сервере obs-websocket v5

    /// <summary>
    /// Без настоящего OBS: шифрование пароля, подпись по документации v5, и на подставном сервере (ObsFake) — вход с паролем,
    /// состояние по событиям без опроса, команды, студийный режим, громкость и «без звука», уровни только при видимой плитке,
    /// картинка не чаще 1 к/с только при видимой плитке, неверный пароль, обрыв и повтор, закрытие соединения, когда плитки не видны.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        string enc = Protect("пароль-тест-123");
        Check("DPAPI туда и обратно", !enc.Contains("пароль") && Unprotect(enc) == "пароль-тест-123");
        Check("испорченный пароль — пусто", Unprotect("не base64") == "");
        // Подпись по документации v5: base64(sha256(base64(sha256(пароль + соль)) + вызов)).
        // Пример из документации obs-websocket (пароль, соль, вызов и ответ) — открытые проверочные значения, не ключи.
        string docWord = "supersecret" + "password", docSalt = "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=", docChallenge = "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY=";
        string half = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(docWord + docSalt)));
        string answer = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(half + docChallenge)));
        Check("подпись obs-websocket совпала с документацией", answer == "1Ct943GAT+6YQUUX47Ia/ncufilbe6+oD6lY+5kaCu4=");
        Check("ключ входа: 10 латинских знаков, одинаковый для одного имени", KeyOf("Mic/Aux (2)") == KeyOf("Mic/Aux (2)") && KeyOf("Mic/Aux (2)").Length == 10 && KeyOf("Mic/Aux (2)") != KeyOf("Desktop Audio"));

        var keepEnd = TestEndpoint;
        int keepUse = UseMs, keepLinger = LingerMs, keepRetry = RetryMs;
        var watch = new List<string>();
        var keepWatched = PanelHub.TestWatched;
        using var fake = new ObsFake("тест-пароль");
        try
        {
            UseMs = 1500; LingerMs = 600; RetryMs = 300;
            string pass = "тест-пароль";
            TestEndpoint = () => ("127.0.0.1", fake.Port, pass);
            PanelHub.TestWatched = () => watch.ToArray();
            Hook();
            lock (Gate) wantUntil = 0;      // прежние вызовы (старый пульт в других проверках) соединение не заказывают
            Restart();
            bool Until(Func<bool> f, int ms = 3000) { long t = Now + ms; while (Now < t) { if (f()) return true; Thread.Sleep(20); } return f(); }

            Thread.Sleep(300);
            Check("никто не смотрит и команд нет — соединения нет", fake.Connections == 0);
            // Status() — как старый пульт: соединение на минуту.
            Check("подключение с паролем", Until(() => Status().Connected) && fake.Authenticated);
            Check("сцены и текущая — с OBS", Until(() => Status().Scenes.SequenceEqual(new[] { "Игра", "Камера", "Перерыв", "Начало" }) && Status().Scene == "Игра"));
            Check("подписка на события без уровней: Outputs | Scenes | Inputs | Ui | General", fake.Subscriptions == EvBase);
            int polls = fake.Count("GetStreamStatus");
            Thread.Sleep(700);
            Check("без видимых плиток OBS не опрашивается", fake.Count("GetStreamStatus") == polls && fake.Count("GetSourceScreenshot") == 0);
            // События: эфир начали в самом OBS — состояние меняется без запроса.
            fake.SetStream(true);
            Check("эфир — по событию StreamStateChanged, без опроса", Until(() => Status().Streaming) && fake.Count("GetStreamStatus") == polls);
            fake.SetScene("Камера");
            Check("сцена — по событию CurrentProgramSceneChanged", Until(() => Status().Scene == "Камера"));
            // Команды телефона.
            Do("StopStream", null, "x");
            Check("команда: остановить эфир", Until(() => !Status().Streaming) && !fake.Streaming);
            SceneCmd("Перерыв");
            Check("команда: сцена (без студийного режима — сразу в эфир)", Until(() => Status().Scene == "Перерыв") && fake.Program == "Перерыв");
            fake.SetStudio(true);
            Until(() => { lock (Gate) return studio; });
            SceneCmd("Начало");
            Check("студийный режим: касание — «следующая», в эфире прежняя", Until(() => { lock (Gate) return preview == "Начало"; }) && fake.Program == "Перерыв" && fake.Preview == "Начало");
            SceneCmd("Начало");
            Check("студийный режим: касание следующей — в эфир", Until(() => fake.Program == "Начало") && Until(() => Status().Scene == "Начало"));
            fake.SetStudio(false);
            bool refused = false;
            try { Run("clip", ""); } catch (InvalidOperationException) { refused = true; }
            Check("клип без буфера повтора — понятный отказ", refused);

            // Плитка «Звук OBS» видна: входы, громкость, «без звука», уровни.
            watch.Add(Topic); watch.Add(AudioTopic); watch.Add(MetersTopic);
            PanelHub.TestRaiseWatched();
            Check("входы со звуком: микрофон, звук рабочего стола, музыка (камера без звука пропущена)",
                Until(() => { lock (Gate) return inputs.Select(i => i.Name).SequenceEqual(new[] { "Микрофон", "Звук рабочего стола", "Музыка" }); }));
            Check("уровни — Reidentify с InputVolumeMeters, только пока плитка видна", Until(() => fake.Subscriptions == (EvBase | EvMeters)));
            Check("уровни приходят", Until(() => { lock (Gate) return inputs.Any(i => i.Level > 0); }));
            string mic = KeyOf("Микрофон");
            MuteCmd(mic, true);
            Check("«без звука» входа", Until(() => fake.Muted("Микрофон")) && Until(() => { lock (Gate) return inputs.First(i => i.Key == mic).Muted; }));
            SetVolume(mic, 0.5);
            Check("громкость входа: 0,5 на телефоне → 0,125 в OBS", Until(() => Math.Abs(fake.Volume("Микрофон") - 0.125) < 0.001));
            watch.Remove(MetersTopic);
            PanelHub.TestRaiseWatched();
            Check("плитка скрыта — уровни сняты (Reidentify без InputVolumeMeters)", Until(() => fake.Subscriptions == EvBase));

            // Картинка сцены — только при видимой плитке и не чаще 1 к/с.
            int shots0 = fake.Count("GetSourceScreenshot");
            watch.Add(ShotTopic);
            PanelHub.TestRaiseWatched();
            Thread.Sleep(2300);
            int shots = fake.Count("GetSourceScreenshot") - shots0;
            Check($"картинка сцены не чаще 1 к/с при видимой плитке (за 2,3 с: {shots})", shots is >= 2 and <= 3 && shotJson != null);
            watch.Remove(ShotTopic);
            PanelHub.TestRaiseWatched();
            int shots2 = fake.Count("GetSourceScreenshot");
            Thread.Sleep(1300);
            Check("плитка скрыта — картинок нет", fake.Count("GetSourceScreenshot") - shots2 <= 1);

            // Время эфира и битрейт — раз в 2 с, только пока тема нужна и эфир идёт.
            watch.Add(StatsTopic);
            PanelHub.TestRaiseWatched();
            int st0 = fake.Count("GetStreamStatus");
            Thread.Sleep(1200);
            Check("эфир не идёт — время эфира не опрашивается", fake.Count("GetStreamStatus") == st0);
            fake.SetStream(true);
            Check("эфир идёт и тема нужна — опрос раз в 2 с", Until(() => fake.Count("GetStreamStatus") >= st0 + 1, 3500));
            fake.SetStream(false);

            // Обрыв: OBS закрылся — соединение пропадает, повтор, пока плитки видны.
            int before = fake.Connections;
            fake.DropAll();
            Check("обрыв замечен", Until(() => !Status().Connected || fake.Connections > before));
            Check("повтор подключения, пока плитки видны", Until(() => Status().Connected, 4000));
            // Плитки не видны и команд нет — через LingerMs соединение закрывается и попыток нет.
            watch.Clear();
            PanelHub.TestRaiseWatched();
            lock (Gate) wantUntil = 0;
            Idle();
            Check("никто не смотрит — соединение закрыто", Until(() => { lock (Gate) return !connected && (loop == null || loop.IsCompleted); }));
            int conns = fake.Connections;
            Thread.Sleep(900);
            Check("и новых попыток нет", fake.Connections == conns);

            // Неверный пароль — понятный текст.
            pass = "не тот";
            Restart();
            var bad = TryConnect().GetAwaiter().GetResult();
            int afterBad = fake.Connections;
            Thread.Sleep(900);
            Check("неверный пароль — повторов нет, пока настройки не сохранят", fake.Connections == afterBad && !Status().Connected);
            pass = "тест-пароль";
            Restart();
            Check("пароль исправили — подключение", Until(() => Status().Connected));
            // Restart во время подключения: старый цикл не затирает новый (поколение), окно не ждёт.
            long t0 = Now;
            Restart(); Restart();
            Check("Restart не ждёт старый цикл", Now - t0 < 300);
            Check("после двух Restart подряд — подключено", Until(() => Status().Connected));
            Thread.Sleep(400);
            Check("и остаётся подключённым (старые циклы не сбросили состояние)", Status().Connected);
            Check("неверный пароль — «OBS не принял пароль»", bad.Problem == L.T("OBS не принял пароль. Проверьте его в «Сервис» → «Настройки сервера WebSocket»."));
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            lock (Gate) wantUntil = 0;
            Idle();
            try { loop?.Wait(2000); } catch { }
            TestEndpoint = keepEnd; UseMs = keepUse; LingerMs = keepLinger; RetryMs = keepRetry;
            PanelHub.TestWatched = keepWatched;
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
