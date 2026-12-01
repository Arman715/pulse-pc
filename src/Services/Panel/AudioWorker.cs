using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PulsePC.Services;

/// <summary>Канал микшера: out | app:&lt;ключ&gt; | mic:console | mic:comms. Level — положение ползунка 0…1.</summary>
public sealed record AudioChannel(string Ch, string Name, string Device, double Level, bool Muted, string IconId)
{
    /// <summary>
    /// Программа открыта, но звука у неё сейчас нет (нет сеанса Windows): строка видна, громкость не задать — уровня нет,
    /// ползунок выключен. Появится сеанс — тот же канал становится обычным. В JSON только true.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Silent { get; init; }

    /// <summary>Микрофон: программы, которые сейчас пишут с него (активный сеанс записи), например «Discord». У программ — null (в JSON нет).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string> Users { get; init; }
}

/// <summary>Звук компьютера для телефона. MicSame — основной микрофон и микрофон «для связи» — одно устройство.</summary>
public sealed record AudioState(string OutputId, IReadOnlyList<(string Id, string Name)> Outputs, IReadOnlyList<AudioChannel> Channels, bool MicSame);

/// <summary>Сеанс звука программы на устройстве вывода (как его видит источник звука).</summary>
internal readonly record struct AudioSession(string Id, int Pid, int State, float Level, bool Muted);

/// <summary>
/// Источник звука: Core Audio (CoreAudioBackend) или заглушка самопроверки (TestAudioBackend). Все методы вызываются только
/// из потока звука. Ошибка устройства — исключение (COMException с AUDCLNT_E_DEVICE_INVALIDATED и др.): поток пересобирает кеш.
/// </summary>
internal interface IAudioBackend
{
    /// <summary>Начать: перечислитель устройств и подписка на их изменения. Уведомления — в sink (из любых потоков).</summary>
    void Start(IAudioSink sink);
    /// <summary>Отпустить всё: подписки и объекты COM.</summary>
    void Stop();
    /// <summary>Закрыть все устройства и сеансы (перед пересборкой кеша); перечислитель остаётся.</summary>
    void Reset();
    /// <summary>Включённые устройства (открываются с подпиской на громкость; у вывода — и на новые сеансы).</summary>
    List<(string Id, string Name)> Devices(bool capture);
    /// <summary>Основное устройство роли (0 — основное, 2 — для связи) или null.</summary>
    string DefaultId(bool capture, int role);
    (float Level, bool Muted) Endpoint(string id);
    void SetEndpoint(string id, float level, Guid ctx);
    void MuteEndpoint(string id, bool on, Guid ctx);
    float EndpointPeak(string id);
    /// <summary>
    /// Живые сеансы устройства (новые — с подпиской на события, пропавшие — освобождаются). У вывода — звук программ,
    /// у микрофона — кто пишет с него (только перечисление сеансов, свой поток записи не открывается).
    /// </summary>
    List<AudioSession> Sessions(string deviceId);
    /// <summary>Запущенные процессы: номер и имя без .exe (снимок списка, процессы не открываются).</summary>
    List<(int Pid, string Name)> Processes();
    void DropSession(string sid);
    void SetSession(string sid, float level, Guid ctx);
    void MuteSession(string sid, bool on, Guid ctx);
    float SessionPeak(string sid);
    /// <summary>Сделать устройство основным выводом. null — получилось, иначе причина.</summary>
    string SetDefaultOutput(string id);
    /// <summary>Свой поток записи на устройстве: открыть (on) или закрыть. null — получилось, иначе причина.</summary>
    string Listen(string captureId, bool on);
    /// <summary>Выбросить записанное своими потоками (вызывается на каждом замере уровня).</summary>
    void Drain();
}

/// <summary>Уведомления источника звука. Приходят из чужих потоков: только ставят сообщение в очередь потока звука.</summary>
internal interface IAudioSink
{
    void Devices();
    void Defaults();
    void Endpoint(string id, Guid ctx, float level, bool muted);
    void SessionsOf(string deviceId);
    void Session(string sid, Guid ctx, float level, bool muted);
    void SessionState(string sid, int state);
}

/// <summary>
/// Звук для панели телефона (разбор B2): один долгоживущий поток MTA владеет всеми объектами Core Audio, команды приходят
/// через очередь, изменения — уведомлениями Windows (без опроса). Ползунки: на канал — последнее значение, в Core Audio
/// не чаще раза в 38 мс. Свои изменения помечены своим GUID контекста — их отзвук не рассылается. Тема «audio» — State()
/// с объединением за 50 мс; «level:&lt;канал&gt;» — уровень 15–20 Гц, только пока на него подписаны.
/// Программа — по ключу из AUMID или пути exe (не PID): перезапуск не меняет канал. Процессы открываются только
/// с PROCESS_QUERY_LIMITED_INFORMATION.
/// </summary>
public static class AudioWorker
{
    internal static readonly AudioState Empty = new("", Array.Empty<(string, string)>(), Array.Empty<AudioChannel>(), true);

    /// <summary>Путь exe и AUMID процесса. Подменяется в самопроверке.</summary>
    internal static Func<int, (string Image, string Aumid)> Lookup = ProcessInfo.ImageAndAumid;
    /// <summary>Имя процесса, если путь не прочитался (снимок списка процессов, без открытия процесса). Подменяется в самопроверке.</summary>
    internal static Func<int, string> NameOf = pid => { try { using var p = Process.GetProcessById(pid); return p.ProcessName; } catch { return null; } };

    private static readonly object Gate = new();
    private static AudioEngine shared;
    private static bool hooked;
    /// <summary>Поток звука можно запускать: сервер панели работает (Start). Stop снимает — позднее обращение его не воскресит.</summary>
    private static bool enabled;
    /// <summary>Имя процесса (строчными) → путь exe: для значков прежнего микшера без открытия процессов.</summary>
    private static readonly ConcurrentDictionary<string, string> images = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex ChRx = new(@"^(out|mic|mic:console|mic:comms|app:[A-Za-z0-9._-]{1,40})$", RegexOptions.CultureInvariant);

    /// <summary>Общий поток звука; null — панель выключена (Stop) и поток не нужен.</summary>
    private static AudioEngine Engine()
    {
        lock (Gate)
        {
            if (shared != null || !enabled) return shared;
            string apps = null;
            try { apps = Path.Combine(SessionStore.Folder, AppsFileName); } catch (Exception ex) { Log.Error("панель: звук, список программ", ex); }
            return shared = new AudioEngine(new CoreAudioBackend(), PanelHub.Watched, PanelHub.Publish, PanelHub.PublishJson, apps);
        }
    }

    /// <summary>Программы, у которых был звук за последние 30 дней (в папке данных): их строка видна, пока они открыты.</summary>
    internal const string AppsFileName = "audio-apps.json";

    private static string Off => L.T("управление с телефона выключено");

    /// <summary>Снимок звука (без обращения к Core Audio, если поток уже работает; при первом вызове — ждёт сборку, до 2 с).</summary>
    public static AudioState State() => Engine()?.State() ?? Empty;

    /// <summary>Громкость канала (0…1). Возвращается сразу; применяется потоком звука, последнее значение не теряется.</summary>
    public static void Set(string ch, double level) => Engine()?.Set(ch, level);

    /// <summary>Выключить или включить канал. «mic» — микрофон «для связи», если он отличается от основного.</summary>
    public static void Mute(string ch, bool on) => Engine()?.Mute(ch, on);

    /// <summary>Сделать устройство основным выводом (все три роли Windows).</summary>
    public static void Output(string deviceId) => Engine()?.Output(deviceId);

    /// <summary>Уровень канала 15–20 Гц в тему level:&lt;канал&gt;, пока on.</summary>
    public static void WatchLevel(string ch, bool on) => Engine()?.WatchLevel(ch, on);

    /// <summary>Свой поток записи на микрофоне, чтобы уровень был виден, даже когда его не пишет ни одна программа.</summary>
    public static void ListenMic(bool on) => Engine()?.ListenMic(on);

    /// <summary>Команды с ответом (прежний микшер, команды панели): ждут поток звука, null — получилось.</summary>
    // null от потока звука — «получилось», поэтому не «?? Off»: панель выключена — отдельная проверка.
    internal static string MuteNow(string ch, bool on) => Engine() is { } e ? e.MuteNow(ch, on) : Off;
    internal static string OutputNow(string id) => Engine() is { } e ? e.OutputNow(id) : Off;
    internal static string ListenNow(bool on) => Engine() is { } e ? e.ListenNow(on) : Off;
    /// <summary>Мгновенный пик канала для прежнего микшера (опрос страницы раз в 300 мс). Ждёт поток звука до 200 мс.</summary>
    internal static double PeakNow(string ch) => Engine()?.PeakNow(ch) ?? 0;

    /// <summary>Путь exe звучащей программы по имени процесса (из кеша потока звука) или null.</summary>
    internal static string ImageOf(string process) => !string.IsNullOrEmpty(process) && images.TryGetValue(process, out var f) ? f : null;
    internal static void NoteImage(string process, string image) { if (!string.IsNullOrEmpty(process) && !string.IsNullOrEmpty(image)) images[process] = image; }

    /// <summary>Сервер панели запущен: поток звука запустится при первом обращении (подписка, ползунок, State).</summary>
    public static void Start() { lock (Gate) enabled = true; }

    /// <summary>Остановить поток звука и отпустить Core Audio (панель выключена). До Start поток не запускается.</summary>
    public static void Stop()
    {
        AudioEngine e;
        lock (Gate) { e = shared; shared = null; enabled = false; }
        e?.Stop();
    }

    /// <summary>
    /// После перезапуска звуковой службы Windows: подписки на устройства и сеансы старого потока могли умереть. Если поток был
    /// разрешён (панель включена) — останавливает его и разрешает снова; новый соберётся при первом обращении. Иначе ничего.
    /// </summary>
    internal static void Restart()
    {
        // Всё под одним замком (тот же, что у Start/Stop): панель не успеет выключиться между остановкой и запуском.
        lock (Gate)
        {
            if (!enabled) return;
            var old = shared;
            (string[] Levels, bool Listen)? wanted = old?.Wanted();
            shared = null;
            old?.Stop();
            if (wanted == null) return;           // потока не было: новый соберётся при первом обращении
            var e = Engine();                      // enabled остаётся true; новый поток — с теми же уровнями и прослушиванием
            if (e == null) return;
            foreach (var ch in wanted.Value.Levels) e.WatchLevel(ch, true);
            if (wanted.Value.Listen) e.ListenMic(true);
        }
    }

    /// <summary>Стоимость уровней в общем потоке звука (для пробы) или пусто.</summary>
    internal static string Profile() { AudioEngine e; lock (Gate) e = shared; return e?.Profile() ?? ""; }

    /// <summary>Для самопроверки: работает ли общий поток звука.</summary>
    internal static bool Running { get { lock (Gate) return shared != null; } }

    /// <summary>Для самопроверки: подменить общий поток звука (прежний микшер работает через него). Возвращает прежний.</summary>
    internal static AudioEngine UseForTest(AudioEngine e)
    {
        lock (Gate) { var old = shared; shared = e; return old; }
    }

    // ───────────── Панель телефона ─────────────

    /// <summary>Ползунки, команды и темы звука в PanelHub (из его статического конструктора). Поток звука запускается при первом обращении.</summary>
    internal static void Hook()
    {
        lock (Gate) { if (hooked) return; hooked = true; }
        // Поток ползунков только кладёт значение в очередь потока звука и сразу возвращается.
        foreach (var prefix in new[] { "out", "app:", "mic" })
            PanelHub.Slider(prefix, PanelRight.Sound, (ch, v) => { if (ChRx.IsMatch(ch)) Set(ch, v); });
        PanelHub.Command("audio.mute", PanelRight.Sound, (_, a) =>
        {
            string ch = Str(a, "ch");
            if (ch.Length == 0) ch = "mic";
            if (!ChRx.IsMatch(ch)) throw new PanelError(L.T("Нет такого канала."));
            bool on = Bool(a, "on");
            return Done(MuteNow(ch, on), new { ch, on });
        });
        PanelHub.Command("audio.output", PanelRight.Sound, (_, a) => { string id = Str(a, "id"); return Done(OutputNow(id), new { id }); });
        PanelHub.Command("audio.listen", PanelRight.Sound, (_, a) => { bool on = Bool(a, "on"); return Done(ListenNow(on), new { on }); });
        PanelHub.WatchedChanged += () => OnWatched(PanelHub.Watched());
    }

    private static object Done(string error, object ok) => error == null ? ok : throw new PanelError(error);

    private static string Str(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Темы сменились: звук нужен — поток запускается; уровни — по темам level:&lt;канал&gt;.</summary>
    internal static void OnWatched(IReadOnlyCollection<string> w)
    {
        AudioEngine e;
        lock (Gate) e = shared;
        if (e == null)
        {
            if (!w.Any(t => t == "audio" || t.StartsWith("level:", StringComparison.Ordinal))) return;
            e = Engine();           // null, если панель уже выключена: поздняя смена тем поток не воскрешает
            if (e == null) return;
        }
        e.Watch(w);
    }

    /// <summary>State для телефона: кортежи System.Text.Json не пишет — устройства как {id, name}.</summary>
    internal static object Wire(AudioState s) => new
    {
        outputId = s.OutputId,
        outputs = s.Outputs.Select(o => new { id = o.Id, name = o.Name }).ToList(),
        channels = s.Channels,
        micSame = s.MicSame,
    };

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Проверка потока звука на заглушке источника (TestAudioBackend): настоящая громкость, выключение, основное устройство
    /// и микрофон не трогаются, поток записи на настоящем микрофоне не открывается. В конце — справка о настоящем звуке
    /// (только чтение, на итог не влияет).
    /// </summary>
    /// <summary>Перечислитель устройств потока звука — общий способ из AudioDevices (самопроверка AudioDevices берёт его так же).</summary>
    internal static object NewEnumeratorForTest() => (RemoteMixer.IMMDeviceEnumerator)AudioDevices.NewEnumerator();

    public static string SelfTest()
    {
        var fails = new List<string>();
        var info = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        static bool Until(Func<bool> p, int ms = 1000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (p()) return true; Thread.Sleep(5); }
            return p();
        }
        static string Dump(AudioState s) => string.Join(", ", s.Channels.Select(c => FormattableString.Invariant($"{c.Ch}={c.Name}/{c.Device}/{c.Level:0.##}{(c.Muted ? "/выкл" : "")}")));

        var keepLookup = Lookup;
        var keepName = NameOf;
        var keepOpen = ProcessInfo.Open;
        var keepQuiet = AudioEngine.QuietMs;
        var keepGame = AudioEngine.InGameSource;
        var keepProcsMs = AudioEngine.ProcsMs;
        var keepToday = AppMemory.Today;
        AudioEngine e = null, e2 = null, keepShared = null;
        bool swapped = false;
        string memoryFile = Path.Combine(Path.GetTempPath(), "PulsePC-audio-apps-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var opened = new ConcurrentQueue<uint>();
            ProcessInfo.Open = (access, inherit, pid) => { opened.Enqueue(access); return IntPtr.Zero; };
            AudioEngine.InGameSource = () => false;      // настоящая игра на ПК не меняет частоты в проверке
            Lookup = ProcessInfo.ImageAndAumid;
            NameOf = pid => pid switch { 4242 => "game", 5151 => "Discord", _ => null };

            var b = new TestAudioBackend();
            b.AddDevice("o1", "Динамики", false); b.AddDevice("o2", "Наушники", false);
            b.AddDevice("m1", "Веб-камера", true); b.AddDevice("m2", "Гарнитура", true);
            b.OutDefault = "o1"; b.MicConsole = "m1"; b.MicComms = "m2";
            b.AddSession("o1", "s1", 4242, 0.8f);
            b.AddSession("o2", "s2", 5151, 0.5f);

            var topics = new HashSet<string>(StringComparer.Ordinal) { "audio" };
            IReadOnlyCollection<string> Topics() { lock (topics) return topics.ToArray(); }
            var pubs = new ConcurrentQueue<(string Topic, object Data)>();
            int Pubs(string topic) => pubs.Count(p => p.Topic == topic);
            e = new AudioEngine(b, Topics, (t, d) => pubs.Enqueue((t, d)));

            var st = e.State();
            Check("основной и «для связи» микрофоны показываются оба, если разные",
                st.Channels.Any(c => c.Ch == "mic:console" && c.Device == "Веб-камера") && st.Channels.Any(c => c.Ch == "mic:comms" && c.Device == "Гарнитура") && !st.MicSame, Dump(st));
            var apps = st.Channels.Where(c => c.Ch.StartsWith("app:", StringComparison.Ordinal)).ToList();
            Check("программы со всех устройств вывода, с подписью устройства",
                apps.Count == 2 && apps.Any(c => c.Name == "game" && c.Device == "Динамики") && apps.Any(c => c.Name == "Discord" && c.Device == "Наушники"), Dump(st));
            Check("общая громкость — основное устройство вывода", st.OutputId == "o1" && st.Channels.Any(c => c.Ch == "out" && c.Device == "Динамики") && st.Outputs.Count == 2, Dump(st));
            Check("процесс игры не открывается на чтение памяти",
                opened.Count >= 2 && opened.All(a => a == ProcessInfo.QueryLimited), string.Join(",", opened.Select(a => "0x" + a.ToString("X"))));
            string wire = JsonSerializer.Serialize(Wire(st), PanelHub.Wire);
            Check("состояние для телефона: устройства вывода с id и названием", wire.Contains("\"outputs\":[{\"id\":\"o1\",\"name\":\"Динамики\"}") && wire.Contains("\"ch\":\"mic:comms\""), wire);

            string game = apps.FirstOrDefault(c => c.Name == "game")?.Ch ?? "app:?";
            string discord = apps.FirstOrDefault(c => c.Name == "Discord")?.Ch ?? "app:?";

            // Эхо: свой вызов громкости (наш GUID) — заглушка, как Windows, присылает уведомление с тем же GUID.
            Until(() => Pubs("audio") > 0, 500);         // первая рассылка при подписке
            Thread.Sleep(120);
            pubs.Clear();
            int echoes = e.Echoes, sessionSets = b.SessionSets;
            e.Set(game, 0.5);
            Thread.Sleep(300);
            // Своё изменение рассылается один раз (другим телефонам), а отзвук с нашим GUID — нет.
            Check("свой вызов громкости не возвращается эхом",
                b.SessionSets > sessionSets && e.Echoes > echoes && Pubs("audio") == 1, $"вызовов {b.SessionSets - sessionSets}, эхо {e.Echoes - echoes}, рассылок {Pubs("audio")}");
            pubs.Clear();
            b.External("s2", 0.3f);
            bool told = Until(() => Pubs("audio") > 0, 500);
            Check("чужое изменение громкости рассылается", told && Math.Abs((e.State().Channels.FirstOrDefault(c => c.Ch == discord)?.Level ?? 0) - 0.3) < 0.001, Dump(e.State()));
            // Windows передаёт NULL вместо GUID, если программа меняла громкость без контекста.
            var events = new CoreAudioBackend.SessionEvents(e, "s2");
            pubs.Clear();
            events.OnSimpleVolumeChanged(0.21f, false, IntPtr.Zero);
            told = Until(() => Pubs("audio") > 0 && Math.Abs((e.State().Channels.FirstOrDefault(c => c.Ch == discord)?.Level ?? 0) - 0.21) < 0.001, 500);
            Check("изменение громкости без контекста (NULL) рассылается", told, Dump(e.State()));
            IntPtr own = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.StructureToPtr(AudioEngine.Context, own, false);
                echoes = e.Echoes;
                events.OnSimpleVolumeChanged(0.22f, false, own);
                Thread.Sleep(150);
                Check("уведомление с нашим GUID по указателю — эхо, не применяется",
                    e.Echoes == echoes + 1 && Math.Abs((e.State().Channels.FirstOrDefault(c => c.Ch == discord)?.Level ?? 0) - 0.21) < 0.001, Dump(e.State()));
            }
            finally { Marshal.FreeHGlobal(own); }

            // 100 значений за 0,3 с.
            Thread.Sleep(100);
            pubs.Clear();
            int before = b.EndpointSets;
            var sw = Stopwatch.StartNew();
            for (int i = 1; i <= 100; i++)
            {
                while (sw.Elapsed.TotalMilliseconds < i * 3) Thread.SpinWait(50);
                e.Set("out", i / 100.0);
            }
            Until(() => b.Last("o1") == 1f, 500);
            Thread.Sleep(300);
            int calls = b.EndpointSets - before;
            Check("100 Set за 0,3 с — в Core Audio уходит ≤ 10 вызовов и последнее значение",
                calls is >= 3 and <= 10 && b.Last("o1") == 1f && Math.Abs((e.State().Channels.First(c => c.Ch == "out").Level) - 1) < 0.001,
                FormattableString.Invariant($"вызовов {calls}, последнее {b.Last("o1")}"));
            // Перетаскивание видят другие телефоны: рассылка во время движения, не чаще ~5 раз в секунду, последняя — с итогом.
            var drag = pubs.Where(x => x.Topic == "audio").Select(x => JsonSerializer.Serialize(x.Data, PanelHub.Wire)).ToList();
            Check("перетаскивание рассылается раз в 200 мс, последняя рассылка — последнее значение",
                drag.Count is >= 2 and <= 4 && drag[^1].Contains("\"ch\":\"out\",\"name\":\"" + L.T("Общая громкость") + "\",\"device\":\"Динамики\",\"level\":1,"),
                drag.Count + " рассылок; " + (drag.Count > 0 ? drag[^1] : ""));

            // Микрофон: по умолчанию — «для связи».
            pubs.Clear();
            var muteAt = Stopwatch.StartNew();
            e.Mute("mic", true);
            Until(() => b.Mutes.Any(), 500);
            bool fast = Until(() => Pubs("audio") > 0, 500);
            long muteMs = muteAt.ElapsedMilliseconds;
            Check("выключение рассылается сразу (объединение 50 мс)", fast && muteMs < 200, muteMs + " мс");
            Check("выключение микрофона по умолчанию — «для связи»", b.Mutes.Count == 1 && b.Mutes.TryPeek(out var mu) && mu == ("m2", true),
                string.Join(",", b.Mutes.Select(x => x.Id + "=" + x.On)));
            Check("выключенный микрофон виден выключенным", Until(() => e.State().Channels.Any(c => c.Ch == "mic:comms" && c.Muted), 500), Dump(e.State()));

            // Одно устройство для обеих ролей.
            b.MicComms = "m1";
            b.RaiseDefaults();
            Until(() => e.State().MicSame, 1000);
            var same = e.State();
            Check("один микрофон для обеих ролей — один канал", same.MicSame && same.Channels.Count(c => c.Ch.StartsWith("mic", StringComparison.Ordinal)) == 1, Dump(same));
            Check("команда ответом: выключение микрофона", e.MuteNow("mic", false) == null && b.Mutes.Last() == ("m1", false), string.Join(",", b.Mutes.Select(x => x.Id + "=" + x.On)));

            // Исчезнувшее устройство.
            int resets = b.Resets;
            b.ThrowOnce = "SetEndpoint";
            e.Set("out", 0.4);
            bool rebuilt = Until(() => b.Resets > resets, 1500);
            var t0 = Stopwatch.StartNew();
            var after = e.State();
            long stateMs = t0.ElapsedMilliseconds;
            e.Set("out", 0.65);
            bool alive = Until(() => b.Last("o1") == 0.65f, 1000);
            Check("исчезнувшее устройство не роняет поток", rebuilt && after.Channels.Any(c => c.Ch == "out") && stateMs < 50 && alive,
                $"пересборка {rebuilt}, State {stateMs} мс, дальше работает {alive}");

            // Ключ программы — по пути exe, не по PID.
            Lookup = pid => pid is 6001 or 6002 ? (@"D:\Games\Shooter\shooter.exe", null) : pid == 7001 ? (@"C:\Program Files\WindowsApps\x\app.exe", "Contoso.App_abc!App") : ProcessInfo.ImageAndAumid(pid);
            b.AddSession("o1", "s3", 6001, 0.7f);
            b.AddSession("o1", "s4", 7001, 0.7f);
            b.RaiseSessionsOf("o1");
            Until(() => e.State().Channels.Count(c => c.Ch.StartsWith("app:", StringComparison.Ordinal)) == 4, 1000);
            string shooter = e.State().Channels.FirstOrDefault(c => c.IconId == "p:shooter")?.Ch;
            b.EndSession("s3");
            b.AddSession("o1", "s5", 6002, 0.33f);
            b.RaiseSessionsOf("o1");
            Until(() => e.State().Channels.Any(c => c.Ch == shooter && Math.Abs(c.Level - 0.33) < 0.001), 1000);
            var restarted = e.State();
            Check("перезапуск программы не меняет канал (ключ — путь exe, не PID)",
                shooter != null && restarted.Channels.Count(c => c.Ch == shooter) == 1 && !Regex.IsMatch(shooter, "6001|6002"), Dump(restarted));
            Check("программа Магазина — по AUMID", restarted.Channels.Any(c => c.Ch.StartsWith("app:a-", StringComparison.Ordinal)) && shooter?.StartsWith("app:u-", StringComparison.Ordinal) == true, Dump(restarted));

            // Уровни: только пока на них подписаны.
            lock (topics) topics.Clear();
            Thread.Sleep(150);
            int peaks = b.PeakCalls, all = b.Calls;
            Thread.Sleep(300);
            Check("без подписчиков ничего не опрашивается", b.PeakCalls == peaks && b.Calls == all, $"замеров {b.PeakCalls - peaks}, вызовов {b.Calls - all}");
            AudioEngine.QuietMs = 300;
            List<string> LevelPubs() => pubs.Where(x => x.Topic == "level:mic:console").Select(x => x.Data as string ?? JsonSerializer.Serialize(x.Data, PanelHub.Wire)).ToList();
            pubs.Clear();
            int pk0 = b.PeakCalls;
            e.WatchLevel("mic:console", true);
            Thread.Sleep(1000);
            int polls = b.PeakCalls - pk0;
            var silent = LevelPubs();
            Check("уровень опрашивается раз в 50 мс (не чаще 20 раз в секунду)", polls is >= 12 and <= 22, $"{polls} замеров за 1 с");
            Check("тишина: один ноль, потом подсказка «Слушать уровень» — и больше ничего",
                silent.Count == 2 && silent[0] == "{\"v\":0,\"idle\":false,\"listen\":false}" && silent[1] == "{\"v\":0,\"idle\":true,\"listen\":false}", string.Join(" ", silent));
            int step = 0;
            b.PeakSource = () => (Interlocked.Increment(ref step) % 10) / 10f;
            pubs.Clear();
            Thread.Sleep(1000);
            var moving = LevelPubs();
            Check("звук есть — уровень не чаще 10 раз в секунду, шаг 2 %", moving.Count is >= 5 and <= 11 && moving.All(x => x.StartsWith("{\"v\":") && x.Contains("\"idle\":false")),
                moving.Count + ": " + string.Join(" ", moving.Take(3)));
            AudioEngine.InGameSource = () => true;
            Thread.Sleep(1100);                         // игра проверяется раз в секунду
            pubs.Clear();
            Thread.Sleep(1000);
            int inGame = LevelPubs().Count;
            AudioEngine.InGameSource = () => false;
            Check("во время игры уровень — не чаще 5 раз в секунду", inGame is >= 3 and <= 6, inGame + " за 1 с");
            b.PeakSource = () => 0.5f;
            Thread.Sleep(1300);
            pubs.Clear();
            Thread.Sleep(600);
            Check("уровень не изменился — не рассылается", LevelPubs().Count == 0, string.Join(" ", LevelPubs()));
            b.PeakSource = () => 0;
            e.WatchLevel("mic:console", false);
            Thread.Sleep(100);
            peaks = b.PeakCalls;
            Thread.Sleep(250);
            Check("отписались — замеры уровня прекращаются", b.PeakCalls == peaks, $"{b.PeakCalls - peaks} замеров после отписки");

            // Свой поток записи — на микрофоне того канала, чей уровень смотрят.
            b.MicComms = "m2";
            b.RaiseDefaults();
            Until(() => !e.State().MicSame, 1000);
            e.WatchLevel("mic:console", true);
            string lc = e.ListenNow(true);
            Check("«Слушать уровень» основного микрофона — на основном, а не «для связи»", lc == null && b.ListenId == "m1", lc ?? b.ListenId ?? "нет");
            e.WatchLevel("mic:comms", true);
            Check("смотрят оба микрофона — слушаются оба", Until(() => b.ListenId == "m1,m2", 500), b.ListenId ?? "нет");
            e.WatchLevel("mic:console", false);
            Check("уровень основного закрыли — его поток записи закрыт", Until(() => b.ListenId == "m2", 500), b.ListenId ?? "нет");
            e.WatchLevel("mic:comms", false);
            Check("все уровни микрофона закрыты — потоков записи нет", Until(() => b.ListenId == null, 500), b.ListenId ?? "");
            b.MicComms = "m1";
            b.RaiseDefaults();
            Until(() => e.State().MicSame, 1000);

            // Свой поток записи: открывается по команде, закрывается вместе с уровнем.
            e.WatchLevel("mic", true);
            string listen = e.ListenNow(true);
            Check("«Слушать уровень» открывает поток записи на микрофоне", listen == null && b.ListenId == "m1", listen ?? b.ListenId ?? "нет");
            Check("поток записи выбрасывает записанное на замерах", Until(() => b.Drains > 0, 500));
            e.WatchLevel("mic", false);
            Check("поток записи закрывается, когда уровень больше не смотрят", Until(() => b.ListenId == null, 500), b.ListenId ?? "");
            Check("без открытого уровня микрофон не слушается", e.ListenNow(true) != null && b.ListenId == null, b.ListenId ?? "");
            b.ListenError = "Windows не дала открыть микрофон (проверка)";
            e.WatchLevel("mic", true);
            Check("запрет микрофона — причина в ответе", e.ListenNow(true) == b.ListenError && b.ListenId == null);
            e.WatchLevel("mic", false);
            b.ListenError = null;

            // Прежний адрес mix — через AudioWorker.
            keepShared = UseForTest(e);
            swapped = true;
            var old = RemoteMixer.Read();
            Check("прежний микшер: общая громкость, программы, микрофон", old.Master == 65 && old.Apps.Any(a => a.Key == "game" && a.Volume == 50) && old.Mic == "Веб-камера" && old.MicOn && old.Outputs.Count(o => o.Default) == 1,
                JsonSerializer.Serialize(old));
            string r1 = RemoteMixer.Set("master", "", 25, false);
            string r2 = RemoteMixer.Set("app", "game", 40, false);
            string r3 = RemoteMixer.Set("mic", "", 0, false);
            string r4 = RemoteMixer.Set("output", "нет-такого", 0, false);
            bool reached = Until(() => b.Last("o1") == 0.25f && b.Last("s1") == 0.4f && b.Mutes.Last() == ("m1", true), 1000);
            Check("прежний микшер: изменения доходят до звука", r1 == null && r2 == null && r3 == null && r4 != null && reached, $"{r1}|{r2}|{r3}|{r4}|{reached}");
            RemoteMixer.Set("reset", "", 0, false);
            Check("прежний микшер: «вернуть как было»", Until(() => b.Last("o1") == 0.65f, 1000), FormattableString.Invariant($"{b.Last("o1")}"));
            UseForTest(keepShared);
            swapped = false;

            // ── Открытые программы без звука и кто пишет с микрофона ──
            // Discord из двух процессов без сеанса вывода; «game» — был звук, сеанс кончился, процесс открыт; Telegram не запущен.
            AudioEngine.ProcsMs = 60;
            AppMemory.Today = () => new DateTime(2026, 11, 30);
            File.WriteAllText(memoryFile, "[{\"Proc\":\"oldgame\",\"Title\":\"Old\",\"Seen\":\"2026-10-01\"},{\"Proc\":\"notes\",\"Title\":\"Notes\",\"Seen\":\"2026-11-20\"}]");
            const string discordExe = @"C:\Users\x\AppData\Local\Discord\app-1.0.9270\Discord.exe";
            Lookup = pid => pid is 8001 or 8002 or 8003 ? (discordExe, null) : (null, null);
            NameOf = pid => pid switch { 4242 => "game", 8001 or 8002 or 8003 => "Discord", 8200 => "oldgame", 8300 => "notes", _ => null };
            var q = new TestAudioBackend();
            q.AddDevice("o1", "Динамики", false); q.AddDevice("m1", "Гарнитура", true);
            q.OutDefault = "o1"; q.MicConsole = "m1"; q.MicComms = "m1";
            q.AddProcess(8001, "Discord"); q.AddProcess(8002, "Discord"); q.AddProcess(4242, "game"); q.AddProcess(8200, "oldgame"); q.AddProcess(8300, "notes");
            q.AddSession("o1", "g1", 4242, 0.6f);
            var qTopics = new HashSet<string>(StringComparer.Ordinal) { "audio" };
            IReadOnlyCollection<string> QTopics() { lock (qTopics) return qTopics.ToArray(); }
            var qPubs = new ConcurrentQueue<object>();
            e2 = new AudioEngine(q, QTopics, (t, d) => { if (t == "audio") qPubs.Enqueue(d); }, null, memoryFile);
            e2.Watch(new[] { "audio" });
            AudioChannel Row(string name) => e2.State().Channels.FirstOrDefault(c => c.Ch.StartsWith("app:", StringComparison.Ordinal) && c.Name == name);
            Until(() => Row("Discord") != null && Row("notes") != null, 1000);
            var qs = e2.State();
            var dis = Row("Discord");
            Check("открытый Discord без звука — строка «без звука», одна на все процессы",
                dis is { Silent: true, Level: 0 } && qs.Channels.Count(c => c.Name == "Discord") == 1, Dump(qs));
            Check("программа со звуком за 30 дней — строка, пока открыта; старше 30 дней и не запущенные — нет",
                Row("notes") is { Silent: true } && Row("Old") == null && Row("oldgame") == null && Row("Telegram") == null && Row("game") is { Silent: false }, Dump(qs));
            string qWire = JsonSerializer.Serialize(Wire(qs), PanelHub.Wire);
            Check("в JSON silent только у строк без звука, users — только у микрофона",
                qWire.Contains("\"name\":\"Discord\",\"device\":\"\",\"level\":0,\"muted\":false,\"iconId\":\"p:discord\",\"silent\":true}")
                && !qWire.Contains("\"silent\":false") && qWire.Contains("\"ch\":\"mic:console\"") && qWire.Contains("\"users\":[]") && Regex.Matches(qWire, "\"users\"").Count == 1, qWire);
            int sets = q.SessionSets;
            e2.Set(dis?.Ch ?? "app:?", 0.3);
            Check("громкость строки без звука не задаётся, «без звука» — ответ «не звучит»",
                e2.MuteNow(dis?.Ch ?? "app:?", true) == L.T("эта программа сейчас не играет звук") && q.SessionSets == sets && q.Mutes.IsEmpty);
            // Звук появился у третьего процесса Discord — та же строка становится обычной.
            q.AddProcess(8003, "Discord");
            q.AddSession("o1", "d1", 8003, 0.45f);
            q.RaiseSessionsOf("o1");
            bool liveNow = Until(() => Row("Discord") is { Silent: false } r && Math.Abs(r.Level - 0.45) < 0.001, 1000);
            Check("появился сеанс — та же строка Discord обычная, с громкостью и устройством",
                liveNow && Row("Discord")?.Ch == dis?.Ch && Row("Discord")?.Device == "Динамики" && e2.State().Channels.Count(c => c.Name == "Discord") == 1, Dump(e2.State()));
            q.EndSession("d1");
            Check("сеанс кончился, Discord открыт — снова строка без звука", Until(() => Row("Discord") is { Silent: true }, 1000), Dump(e2.State()));
            // «game»: сеанс кончился, процесс открыт — строка остаётся (запомнена); процесс закрыт — строки нет.
            q.EndSession("g1");
            Check("программа со звуком в этом запуске — строка без звука, пока открыта", Until(() => Row("game") is { Silent: true }, 1000), Dump(e2.State()));
            Check("запомненные программы — в файле папки данных", File.ReadAllText(memoryFile).Contains("\"Proc\":\"game\"") && !File.ReadAllText(memoryFile).Contains("oldgame"), File.ReadAllText(memoryFile));
            q.EndProcess(4242); q.EndProcess(8001); q.EndProcess(8002); q.EndProcess(8003);
            Check("программа закрылась — строки нет", Until(() => Row("game") == null && Row("Discord") == null, 1000), Dump(e2.State()));
            // Кто пишет с микрофона: активный сеанс записи — в users, тихий — нет.
            q.AddSession("m1", "c1", 8001, 1f, state: 0);
            q.RaiseSessionsOf("m1");
            Thread.Sleep(150);
            bool idleNone = e2.State().Channels.First(c => c.Ch == "mic:console").Users.Count == 0;
            q.SessionTo("c1", 1);
            bool talking = Until(() => e2.State().Channels.First(c => c.Ch == "mic:console").Users.SequenceEqual(new[] { "Discord" }), 1000);
            Check("микрофон: users — программы с активным сеансом записи (Discord)", idleNone && talking,
                string.Join(",", e2.State().Channels.First(c => c.Ch == "mic:console").Users));
            q.SessionTo("c1", 0);
            Check("микрофон: запись остановлена — users пуст", Until(() => e2.State().Channels.First(c => c.Ch == "mic:console").Users.Count == 0, 1000));
            // Без подписчиков список процессов не смотрится.
            e2.Watch(Array.Empty<string>());
            lock (qTopics) qTopics.Clear();
            Thread.Sleep(150);
            int pc = q.ProcessCalls;
            Thread.Sleep(300);
            Check("без подписчиков список процессов не смотрится", q.ProcessCalls == pc, $"{q.ProcessCalls - pc} снимков");
            // Прежний микшер строк без звука не показывает.
            q.AddProcess(8001, "Discord");
            lock (qTopics) qTopics.Add("audio");
            e2.Watch(new[] { "audio" });
            Until(() => Row("Discord") is { Silent: true }, 1000);
            keepShared = UseForTest(e2);
            swapped = true;
            var oldMix = RemoteMixer.Read();
            Check("прежний микшер: без строк «без звука»", Row("Discord") is { Silent: true } && !oldMix.Apps.Any(a => a.Name == "Discord"), JsonSerializer.Serialize(oldMix));
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            if (swapped) UseForTest(keepShared);
            try { e?.Stop(); } catch { }
            try { e2?.Stop(); } catch { }
            try { File.Delete(memoryFile); File.Delete(memoryFile + ".tmp"); } catch { }
            AudioEngine.ProcsMs = keepProcsMs;
            AppMemory.Today = keepToday;
            Lookup = keepLookup;
            NameOf = keepName;
            ProcessInfo.Open = keepOpen;
            AudioEngine.QuietMs = keepQuiet;
            AudioEngine.InGameSource = keepGame;
        }
        Check("поток звука остановлен", (e == null || e.Stopped) && (e2 == null || e2.Stopped));

        // После остановки панели поздняя смена тем не запускает поток звука заново.
        bool wasRunning = Running;
        if (!wasRunning)
        {
            Stop();
            OnWatched(new[] { "audio", "level:mic" });
            Check("после Stop поздняя подписка не запускает поток звука", !Running && State() == Empty && MuteNow("mic", true) != null);
        }
        else info.Add("  справка: общий поток звука работает (панель включена) — проверка Stop пропущена");

        // Справка о настоящем звуке: только чтение, ничего не меняется и не записывается. На итог не влияет.
        try
        {
            var real = new AudioEngine(new CoreAudioBackend(), Array.Empty<string>, (_, _) => { });
            try
            {
                var sw = Stopwatch.StartNew();
                var s = real.State();
                long first = sw.ElapsedMilliseconds;
                sw.Restart();
                s = real.State();
                double warm = sw.Elapsed.TotalMilliseconds;
                int mics = s.Channels.Count(c => c.Ch.StartsWith("mic", StringComparison.Ordinal));
                info.Add($"  справка: устройств вывода {s.Outputs.Count}, микрофон: {(mics == 0 ? "нет" : s.MicSame ? "есть (один для обеих ролей)" : "есть (основной и «для связи» разные)")}, " +
                         $"программ со звуком {s.Channels.Count(c => c.Ch.StartsWith("app:", StringComparison.Ordinal))}");
                info.Add(FormattableString.Invariant($"  справка: State() — первый {first} мс (запуск потока), дальше {warm:0.00} мс ({(warm < 20 ? "< 20 мс" : "дольше 20 мс")})"));
            }
            finally { real.Stop(); }
        }
        catch (Exception ex) { info.Add("  справка: настоящий звук не прочитался — " + ex.Message); }

        string head = fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
        return head + Environment.NewLine + string.Join(Environment.NewLine, info);
    }
}

/// <summary>
/// Программы, у которых был звук (имя процесса, название, день): за этот запуск и за 30 дней из файла в папке данных.
/// Только поток звука. Файл пишется, когда программа новая или в этот день ещё не отмечалась (атомарно: временный + подмена).
/// </summary>
internal sealed class AppMemory
{
    internal const int Days = 30, Max = 64;
    private sealed record Entry(string Proc, string Title, DateTime Seen);
    private sealed class Row { public string Proc { get; set; } public string Title { get; set; } public string Seen { get; set; } }

    private readonly string file;
    private readonly Dictionary<string, Entry> items = new(StringComparer.OrdinalIgnoreCase);
    private bool loaded;
    /// <summary>Сегодняшний день (подменяется в самопроверке).</summary>
    internal static Func<DateTime> Today = () => DateTime.Today;

    internal AppMemory(string file) => this.file = file;

    internal IEnumerable<string> Names() { Load(); return items.Keys; }

    /// <summary>Отметить программу. true — она новая для этого запуска (стоит пересмотреть открытые программы).</summary>
    internal bool Note(string proc, string title)
    {
        Load();
        var today = Today();
        bool fresh = !items.TryGetValue(proc, out var had);
        if (!fresh && had.Seen >= today && had.Title == title) return false;
        items[proc] = new Entry(proc, title, today);
        if (items.Count > Max) foreach (var old in items.Values.OrderBy(e => e.Seen).Take(items.Count - Max).ToList()) items.Remove(old.Proc);
        Save();
        return fresh;
    }

    private void Load()
    {
        if (loaded) return;
        loaded = true;
        if (file == null || !File.Exists(file)) return;
        try
        {
            var since = Today().AddDays(-Days);
            foreach (var r in JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(file)) ?? new List<Row>())
                if (!string.IsNullOrWhiteSpace(r?.Proc) && DateTime.TryParseExact(r.Seen, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) && d >= since)
                    items[r.Proc] = new Entry(r.Proc, string.IsNullOrWhiteSpace(r.Title) ? r.Proc : r.Title, d);
        }
        catch (Exception ex) { Log.Error("панель: звук, список программ", ex); }
    }

    private void Save()
    {
        if (file == null) return;
        try
        {
            var rows = items.Values.OrderByDescending(e => e.Seen).Select(e => new Row { Proc = e.Proc, Title = e.Title, Seen = e.Seen.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }).ToList();
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(rows));
            File.Move(tmp, file, true);
        }
        catch (Exception ex) { Log.Error("панель: звук, список программ", ex); }
    }
}

/// <summary>Заглушка источника звука для самопроверки: устройства, роли и сеансы в памяти, счётчики вызовов.</summary>
internal sealed class TestAudioBackend : IAudioBackend
{
    private readonly object gate = new();
    private readonly List<(string Id, string Name, bool Capture)> devices = new();
    private readonly Dictionary<string, (float Level, bool Muted)> volumes = new();
    private readonly List<(string Device, AudioSession S)> sessions = new();
    private IAudioSink sink;

    internal volatile string OutDefault, MicConsole, MicComms, ThrowOnce, ListenError;
    private readonly SortedSet<string> listening = new(StringComparer.Ordinal);
    /// <summary>Где открыт свой поток записи: устройства через запятую или null.</summary>
    internal string ListenId { get { lock (gate) return listening.Count == 0 ? null : string.Join(",", listening); } }
    internal int Calls, Resets, PeakCalls, EndpointSets, SessionSets, Drains;
    internal readonly ConcurrentQueue<(string Id, bool On)> Mutes = new();
    private readonly ConcurrentDictionary<string, float> last = new();

    internal void AddDevice(string id, string name, bool capture) { lock (gate) { devices.Add((id, name, capture)); volumes[id] = (0.5f, false); } }
    internal void AddSession(string device, string sid, int pid, float level, int state = 1) { lock (gate) sessions.Add((device, new AudioSession(sid, pid, state, level, false))); }
    /// <summary>Сеанс стал тихим (0) или зазвучал (1) — как OnStateChanged Windows.</summary>
    internal void SessionTo(string sid, int state)
    {
        lock (gate) { int i = sessions.FindIndex(s => s.S.Id == sid); if (i >= 0) sessions[i] = (sessions[i].Device, sessions[i].S with { State = state }); }
        sink.SessionState(sid, state);
    }

    private readonly List<(int Pid, string Name)> procs = new();
    internal int ProcessCalls;
    internal void AddProcess(int pid, string name) { lock (gate) procs.Add((pid, name)); }
    internal void EndProcess(int pid) { lock (gate) procs.RemoveAll(p => p.Pid == pid); }
    public List<(int Pid, string Name)> Processes() { Hit("Processes"); Interlocked.Increment(ref ProcessCalls); lock (gate) return procs.ToList(); }
    internal bool HasSession(string sid) { lock (gate) return sessions.Any(s => s.S.Id == sid); }
    internal float Last(string id) => last.TryGetValue(id, out var v) ? v : float.NaN;

    /// <summary>Другая программа поменяла громкость сеанса (свой GUID контекста).</summary>
    internal void External(string sid, float level)
    {
        lock (gate) { int i = sessions.FindIndex(s => s.S.Id == sid); if (i >= 0) sessions[i] = (sessions[i].Device, sessions[i].S with { Level = level }); }
        sink.Session(sid, Guid.NewGuid(), level, false);
    }
    internal void RaiseDefaults() => sink.Defaults();
    internal void RaiseSessionsOf(string device) => sink.SessionsOf(device);
    internal void EndSession(string sid) { lock (gate) sessions.RemoveAll(s => s.S.Id == sid); sink.SessionState(sid, 2); }

    private void Hit(string what)
    {
        Interlocked.Increment(ref Calls);
        if (ThrowOnce == what) { ThrowOnce = null; throw new COMException("устройство пропало (проверка)", AudioEngine.DeviceInvalidated); }
    }

    public void Start(IAudioSink s) { Hit("Start"); sink = s; }
    public void Stop() { Hit("Stop"); }
    public void Reset() { Hit("Reset"); Interlocked.Increment(ref Resets); lock (gate) listening.Clear(); }
    public List<(string Id, string Name)> Devices(bool capture) { Hit("Devices"); lock (gate) return devices.Where(d => d.Capture == capture).Select(d => (d.Id, d.Name)).ToList(); }
    public string DefaultId(bool capture, int role) { Hit("DefaultId"); return !capture ? OutDefault : role == 2 ? MicComms : MicConsole; }
    public (float Level, bool Muted) Endpoint(string id) { Hit("Endpoint"); lock (gate) return volumes.TryGetValue(id, out var v) ? v : (0, false); }

    public void SetEndpoint(string id, float level, Guid ctx)
    {
        Hit("SetEndpoint");
        Interlocked.Increment(ref EndpointSets);
        bool muted;
        lock (gate) { muted = volumes.TryGetValue(id, out var v) && v.Muted; volumes[id] = (level, muted); }
        last[id] = level;
        sink.Endpoint(id, ctx, level, muted);       // как Windows: уведомление с GUID того, кто менял
    }

    public void MuteEndpoint(string id, bool on, Guid ctx)
    {
        Hit("MuteEndpoint");
        float level;
        lock (gate) { level = volumes.TryGetValue(id, out var v) ? v.Level : 0; volumes[id] = (level, on); }
        Mutes.Enqueue((id, on));
        sink.Endpoint(id, ctx, level, on);
    }

    /// <summary>Пик, который отдают замеры (по умолчанию тишина).</summary>
    internal volatile Func<float> PeakSource = () => 0;
    public float EndpointPeak(string id) { Hit("EndpointPeak"); Interlocked.Increment(ref PeakCalls); return PeakSource(); }

    public List<AudioSession> Sessions(string deviceId) { Hit("Sessions"); lock (gate) return sessions.Where(s => s.Device == deviceId).Select(s => s.S).ToList(); }
    public void DropSession(string sid) { Hit("DropSession"); }

    public void SetSession(string sid, float level, Guid ctx)
    {
        Hit("SetSession");
        Interlocked.Increment(ref SessionSets);
        bool muted = false;
        lock (gate) { int i = sessions.FindIndex(s => s.S.Id == sid); if (i >= 0) { muted = sessions[i].S.Muted; sessions[i] = (sessions[i].Device, sessions[i].S with { Level = level }); } }
        last[sid] = level;
        sink.Session(sid, ctx, level, muted);
    }

    public void MuteSession(string sid, bool on, Guid ctx)
    {
        Hit("MuteSession");
        float level = 0;
        lock (gate) { int i = sessions.FindIndex(s => s.S.Id == sid); if (i >= 0) { level = sessions[i].S.Level; sessions[i] = (sessions[i].Device, sessions[i].S with { Muted = on }); } }
        Mutes.Enqueue((sid, on));
        sink.Session(sid, ctx, level, on);
    }

    public float SessionPeak(string sid) { Hit("SessionPeak"); Interlocked.Increment(ref PeakCalls); return PeakSource(); }
    public string SetDefaultOutput(string id) { Hit("SetDefaultOutput"); OutDefault = id; return null; }

    public string Listen(string captureId, bool on)
    {
        Hit("Listen");
        lock (gate)
        {
            listening.Remove(captureId);
            if (!on) return null;
            if (ListenError != null) return ListenError;
            listening.Add(captureId);
            return null;
        }
    }

    public void Drain() { Hit("Drain"); Interlocked.Increment(ref Drains); }
}

/// <summary>
/// Поток звука: один на программу (и отдельный у самопроверки на заглушке). Владеет источником звука и кешем; всё, что
/// меняет кеш, выполняется только здесь. Снаружи — очередь сообщений, снимок State и ячейки ползунков.
/// Пока ничего не меняется и уровни никто не смотрит, поток спит без таймеров.
/// </summary>
internal sealed class AudioEngine : IAudioSink
{
    internal const int DeviceInvalidated = unchecked((int)0x88890004);     // AUDCLNT_E_DEVICE_INVALIDATED
    /// <summary>Наш GUID контекста: им помечены свои изменения громкости, их уведомления не рассылаются.</summary>
    internal static readonly Guid Context = new("6a1f4e5c-2b7d-4c39-9e0a-5d8b3f2c7a41");
    private const int SetGapMs = 38, PublishMs = 50, DragPublishMs = 200, MeterMs = 50, LevelEveryMs = 100, DefaultsMs = 50, DevicesMs = 200;
    private const long Never = long.MaxValue;
    /// <summary>Сколько уровень микрофона может быть нулём, пока не появится подсказка «Слушать уровень».</summary>
    internal static int QuietMs = 3000;
    /// <summary>Только для пробы (--audio-loud): рассылать уровень на каждом окне, как при непрерывной речи (худший случай).</summary>
    internal static bool LoudProbe;
    /// <summary>Идёт ли игра (проверяется раз в секунду, пока смотрят уровни): в игре уровень — не чаще 5 раз в секунду.</summary>
    internal static Func<bool> InGameSource = () => { try { return Remote.Host?.GameFeed?.Invoke() != null; } catch { return false; } };
    private const int GameLevelEveryMs = 200;
    private bool inGame;
    private long gameCheckedAt = long.MinValue / 2;

    private readonly IAudioBackend backend;
    private readonly Func<IReadOnlyCollection<string>> watched;
    private readonly Action<string, object> publish;
    /// <summary>Готовый JSON темы (уровни: без сборки объекта на каждую рассылку).</summary>
    private readonly Action<string, string> publishJson;
    // Очередь сообщений и будильник: ожидание — WaitOne ядра (без раскрутки SemaphoreSlim на каждом сроке).
    private readonly ConcurrentQueue<Action> queue = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly ManualResetEventSlim ready = new(false);
    private readonly Thread thread;
    private volatile AudioState snap = AudioWorker.Empty;
    private volatile bool stopping, stopped;
    private int echoes;
    private readonly int ownPid = Environment.ProcessId;

    // Ползунки: кладут любые потоки, забирает поток звука.
    private readonly object setGate = new();
    private readonly Dictionary<string, double> incoming = new(StringComparer.Ordinal);
    private bool setPosted;

    // ───── только поток звука ─────
    private sealed class Dev { public string Id, Name; public float Level; public bool Muted; }
    private sealed class Sess { public string Id, Dev; public int Pid, State; public float Level; public bool Muted; public Meta Meta; }
    private sealed class Meta { public string Key, Proc, Title; }
    private sealed class Meter
    {
        public string Topic;
        public float Max;
        public long Since, Sound;
        /// <summary>Последнее разосланное: уровень 0…50 (шаг 2 %), подсказка, свой поток записи. -1 — ещё ничего.</summary>
        public int LastQ = -1;
        public bool LastIdle, LastHeard;
    }

    private List<Dev> outs = new(), mics = new();
    private string outId, micConsole, micComms;
    private readonly Dictionary<string, Sess> sessions = new(StringComparer.Ordinal);
    /// <summary>Сеансы записи на микрофонах: кто сейчас пишет с микрофона (только чтение).</summary>
    private readonly Dictionary<string, Sess> caps = new(StringComparer.Ordinal);
    /// <summary>Открытые программы без сеанса вывода (строка «без звука»): по одному Meta на ключ канала.</summary>
    private List<Meta> silent = new();
    private readonly Dictionary<int, Meta> silentMetas = new();
    private readonly AppMemory memory;
    private long procDue = Never;
    /// <summary>Как часто смотреть список процессов (только пока тему audio кто-то смотрит).</summary>
    internal static int ProcsMs = 5000;

    /// <summary>
    /// Программы для связи и музыки: их строка видна, пока они открыты, даже если звука ещё не было ни разу.
    /// Имена процессов без .exe.
    /// </summary>
    internal static readonly string[] VoiceApps = { "Discord", "Telegram", "Spotify", "Яндекс Музыка", "TeamSpeak" };

    /// <summary>Служебные процессы Windows и сама программа: строкой «без звука» не показываются и не запоминаются.</summary>
    private static readonly HashSet<string> NeverApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "audiodg", "rundll32", "dllhost", "conhost", "explorer", "SystemSettings", "ShellExperienceHost",
        "StartMenuExperienceHost", "SearchHost", "TextInputHost", "PulsePC",
    };
    private readonly Dictionary<int, Meta> metas = new();
    private readonly Dictionary<string, double> want = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> setAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Meter> levels = new(StringComparer.Ordinal);
    private HashSet<string> hubLevels = new(StringComparer.Ordinal);
    private bool audioWatched, changed, listenWanted;
    private readonly HashSet<string> listenIds = new(StringComparer.OrdinalIgnoreCase);
    private long lastPublish = long.MinValue / 2, publishDue = Never, setDue = Never, meterDue = Never, levelAt, defaultsDue = Never, devicesDue = Never, rebuildDue = Never;
    private long lastRebuild = long.MinValue / 2;
    private int streak;

    private static readonly Dictionary<string, string> titles = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="appsFile">Файл программ, у которых был звук (30 дней); null — только память этого запуска.</param>
    internal AudioEngine(IAudioBackend backend, Func<IReadOnlyCollection<string>> watched, Action<string, object> publish, Action<string, string> publishJson = null, string appsFile = null)
    {
        memory = new AppMemory(appsFile);
        this.publishJson = publishJson ?? ((t, j) => publish(t, j));
        this.backend = backend;
        this.watched = watched;
        this.publish = publish;
        thread = new Thread(Run) { IsBackground = true, Name = "Панель: звук" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    internal int Echoes => Volatile.Read(ref echoes);

    // Замер стоимости уровней (проба --panel-probe-server --audio): время в замерах и в рассылках, ЦП самого потока звука.
    private long profTicks, profTickTime, profPubs, profPubTime, profCpu100ns;
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);

    private void NoteThreadCpu()
    {
        if (GetThreadTimes(GetCurrentThread(), out _, out _, out long k, out long u)) Volatile.Write(ref profCpu100ns, k + u);
    }

    internal string Profile()
    {
        double ms(long t) => t * 1000.0 / Stopwatch.Frequency;
        return FormattableString.Invariant($"замеров {Volatile.Read(ref profTicks)}, в замерах {ms(Volatile.Read(ref profTickTime)):0.0} мс, рассылок уровня {Volatile.Read(ref profPubs)}, в рассылках {ms(Volatile.Read(ref profPubTime)):0.0} мс, ЦП потока звука {Volatile.Read(ref profCpu100ns) / 10_000.0:0.0} мс");
    }
    internal bool Stopped => stopped;

    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    // ───────────── снаружи ─────────────

    internal AudioState State()
    {
        if (!ready.IsSet && Thread.CurrentThread != thread) ready.Wait(2000);
        return snap;
    }

    internal void Post(Action a)
    {
        if (stopping) return;
        queue.Enqueue(a);
        wake.Set();
    }

    internal void Set(string ch, double level)
    {
        if (string.IsNullOrEmpty(ch) || !double.IsFinite(level)) return;
        lock (setGate)
        {
            incoming[ch] = Math.Clamp(level, 0, 1);
            if (setPosted) return;
            setPosted = true;
        }
        Post(TakeIncoming);
    }

    internal void Mute(string ch, bool on) => Post(() => MuteOnWorker(ch, on));
    internal void Output(string id) => Post(() => OutputOnWorker(id));
    internal void ListenMic(bool on) => Post(() => ListenOnWorker(on));
    internal void WatchLevel(string ch, bool on) => Post(() => WatchLevelOnWorker(ch, on));
    internal void Watch(IReadOnlyCollection<string> w) { var copy = w.ToArray(); Post(() => WatchOnWorker(copy)); }

    internal string MuteNow(string ch, bool on) => Invoke(() => MuteOnWorker(ch, on), 1000);
    internal string OutputNow(string id) => Invoke(() => OutputOnWorker(id), 2000);
    internal string ListenNow(bool on) => Invoke(() => ListenOnWorker(on), 2000);
    /// <summary>Какие уровни смотрят и слушается ли микрофон (читается в потоке звука) — чтобы повторить это на новом потоке.</summary>
    internal (string[] Levels, bool Listen) Wanted()
    {
        string[] lv = Array.Empty<string>(); bool ls = false;
        Invoke(() => { lv = levels.Keys.ToArray(); ls = listenWanted; return null; }, 1000);
        return (lv, ls);
    }
    internal double PeakNow(string ch)
    {
        double v = 0;
        Invoke(() => { v = Peak(ch); return null; }, 200);
        return v;
    }

    /// <summary>Выполнить в потоке звука и дождаться ответа (команды телефона — в пуле, не в потоке ползунков).</summary>
    private string Invoke(Func<string> f, int ms)
    {
        if (Thread.CurrentThread == thread) return Guard(f);
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => done.TrySetResult(Guard(f)));
        return done.Task.Wait(ms) ? done.Task.Result : L.T("Звук: компьютер не ответил вовремя.");
    }

    private string Guard(Func<string> f)
    {
        try { return f(); }
        catch (Exception ex) { Fault(ex); return L.T("Не получилось — подробности в журнале программы."); }
    }

    internal void Stop()
    {
        if (stopping) return;
        queue.Enqueue(() => stopping = true);
        wake.Set();
        if (Thread.CurrentThread != thread) thread.Join(1000);      // обычно миллисекунды: снять подписки и отпустить COM
    }

    // ───────────── уведомления (чужие потоки: только в очередь) ─────────────

    void IAudioSink.Devices() => Post(() => devicesDue = Math.Min(devicesDue, Now + DevicesMs));
    void IAudioSink.Defaults() => Post(() => defaultsDue = Math.Min(defaultsDue, Now + DefaultsMs));
    void IAudioSink.SessionsOf(string deviceId) => Post(() => Rescan(deviceId));

    void IAudioSink.Endpoint(string id, Guid ctx, float level, bool muted)
    {
        if (ctx == Context) { Interlocked.Increment(ref echoes); return; }
        Post(() =>
        {
            var d = outs.Find(x => x.Id == id) ?? mics.Find(x => x.Id == id);
            if (d == null || (d.Level == level && d.Muted == muted)) return;
            d.Level = level; d.Muted = muted;
            Dirty();
        });
    }

    void IAudioSink.Session(string sid, Guid ctx, float level, bool muted)
    {
        if (ctx == Context) { Interlocked.Increment(ref echoes); return; }
        Post(() =>
        {
            if (!sessions.TryGetValue(sid, out var s) || (s.Level == level && s.Muted == muted)) return;
            s.Level = level; s.Muted = muted;
            Dirty();
        });
    }

    void IAudioSink.SessionState(string sid, int state) => Post(() =>
    {
        var dict = sessions.ContainsKey(sid) ? sessions : caps;
        if (!dict.TryGetValue(sid, out var s)) return;
        if (state == 2) { dict.Remove(sid); backend.DropSession(sid); PruneMetas(); }
        else if (s.State == state) return;
        else s.State = state;
        Dirty();
    });

    // ───────────── поток звука ─────────────

    private void Run()
    {
        try { backend.Start(this); Rebuild(); }
        catch (Exception ex) { Fault(ex); }
        finally { changed = false; snap = Build(); ready.Set(); }
        if (Watching("audio")) procDue = Now;
        while (!stopping)
        {
            try
            {
                long now = Now;
                long due = Math.Min(Math.Min(Math.Min(publishDue, procDue), Math.Min(setDue, meterDue)), Math.Min(Math.Min(defaultsDue, devicesDue), rebuildDue));
                int wait = due == Never ? Timeout.Infinite : (int)Math.Clamp(due - now, 0, int.MaxValue);
                if (queue.IsEmpty) wake.WaitOne(wait);
                while (!stopping && queue.TryDequeue(out var a)) Do(a);
                if (stopping) break;
                Due();
                if (changed) { changed = false; snap = Build(); }
            }
            catch (Exception ex) { Fault(ex); Thread.Sleep(20); }
        }
        foreach (var id in listenIds) { try { backend.Listen(id, false); } catch { } }
        try { backend.Stop(); } catch (Exception ex) { Log.Error("панель: звук, остановка", ex); }
        stopped = true;
    }

    private void Do(Action a)
    {
        try { a(); }
        catch (Exception ex) { Fault(ex); }
    }

    /// <summary>Работа по срокам: пересборка, устройства, ползунки, уровни, рассылка.</summary>
    private void Due()
    {
        long now = Now;
        if (rebuildDue <= now) { rebuildDue = Never; devicesDue = defaultsDue = Never; Rebuild(); }
        if (devicesDue <= now) { devicesDue = Never; defaultsDue = Never; Refresh(); }
        if (defaultsDue <= now) { defaultsDue = Never; ReadDefaults(); }
        if (setDue <= now) ApplyWant();
        if (meterDue <= now) MeterTick();
        if (procDue <= now) ScanProcesses();
        now = Now;
        if (publishDue <= now) { publishDue = Never; PublishAudio(); }
    }

    /// <summary>
    /// Ошибка Core Audio (устройство пропало посреди вызова, «Specified cast is not valid» и т. п.): кеш пересобирается.
    /// Частые пересборки подряд растягиваются (до 30 с), чтобы сломанное устройство не крутило поток.
    /// </summary>
    private void Fault(Exception ex)
    {
        if (ex is COMException or InvalidCastException or InvalidComObjectException or UnauthorizedAccessException or ArgumentException)
        {
            long now = Now;
            long gap = now - lastRebuild < 10_000 ? Math.Min(30_000, 250L << Math.Min(streak, 7)) : 0;
            rebuildDue = Math.Min(rebuildDue, Math.Max(now, lastRebuild + gap));
            if (ex is not COMException { HResult: DeviceInvalidated }) Log.Error("панель: звук", ex);
        }
        else Log.Error("панель: звук", ex);
    }

    private void Dirty()
    {
        changed = true;
        if (publishDue == Never) publishDue = Now + PublishMs;
    }

    /// <summary>
    /// Свой ползунок: снимок обновляется сразу; рассылка — не чаще раза в 200 мс, пока тянут (другие телефоны видят
    /// движение), и последняя — с последним значением. Отзвук своих вызовов (свой GUID) отсекается в уведомлениях.
    /// </summary>
    private void Dragged()
    {
        changed = true;
        if (publishDue == Never) publishDue = Math.Max(Now + PublishMs, lastPublish + DragPublishMs);
    }

    private bool Watching(string topic)
    {
        try { return watched().Contains(topic); } catch { return false; }
    }

    private void PublishAudio()
    {
        if (!Watching("audio")) return;
        if (changed) { changed = false; snap = Build(); }
        lastPublish = Now;
        publish("audio", AudioWorker.Wire(snap));
    }

    // ───── кеш ─────

    private void Rebuild()
    {
        long now = Now;
        streak = now - lastRebuild < 10_000 ? streak + 1 : 0;
        lastRebuild = now;
        backend.Reset();
        listenIds.Clear();
        sessions.Clear(); caps.Clear();
        outs.Clear(); mics.Clear();
        Refresh();
        if (listenWanted) SyncListen();
    }

    /// <summary>Список устройств изменился: открыть новые, забыть пропавшие, перечитать роли и сеансы.</summary>
    private void Refresh()
    {
        outs = Load(backend.Devices(false), outs);
        mics = Load(backend.Devices(true), mics);
        foreach (var sid in sessions.Values.Where(s => !outs.Any(d => d.Id == s.Dev)).Select(s => s.Id).ToList())
        {
            sessions.Remove(sid);
            backend.DropSession(sid);
        }
        foreach (var sid in caps.Values.Where(s => !mics.Any(d => d.Id == s.Dev)).Select(s => s.Id).ToList())
        {
            caps.Remove(sid);
            backend.DropSession(sid);
        }
        ReadDefaults();
        foreach (var d in outs) Rescan(d.Id);
        foreach (var d in mics) Rescan(d.Id);
        PruneMetas();
        Dirty();
    }

    private List<Dev> Load(List<(string Id, string Name)> list, List<Dev> old)
    {
        var result = new List<Dev>();
        foreach (var (id, name) in list)
        {
            var d = old.Find(x => x.Id == id) ?? new Dev { Id = id };
            d.Name = name;
            (d.Level, d.Muted) = backend.Endpoint(id);
            result.Add(d);
        }
        return result;
    }

    private void ReadDefaults()
    {
        string o = backend.DefaultId(false, RemoteMixer.RoleConsole);
        string c = backend.DefaultId(true, RemoteMixer.RoleConsole);
        string m = backend.DefaultId(true, RemoteMixer.RoleCommunications);
        if (o == outId && c == micConsole && m == micComms) return;
        (outId, micConsole, micComms) = (o, c, m);
        if (listenWanted) SyncListen();        // роли сменились — слушать микрофоны, которые теперь за каналами
        Dirty();
    }

    /// <summary>
    /// Сеансы устройства: новые — с именем процесса (один раз на PID), пропавшие — освобождаются. У вывода программа
    /// со звуком запоминается (строка «без звука», пока она открыта); у микрофона — только кто пишет с него.
    /// </summary>
    private void Rescan(string deviceId)
    {
        bool capture = !outs.Any(d => d.Id == deviceId);
        if (capture && !mics.Any(d => d.Id == deviceId)) return;
        var dict = capture ? caps : sessions;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var info in backend.Sessions(deviceId))
        {
            if (info.Pid == ownPid || info.State == 2) continue;
            seen.Add(info.Id);
            if (!dict.TryGetValue(info.Id, out var s))
            {
                dict[info.Id] = s = new Sess { Id = info.Id, Dev = deviceId, Pid = info.Pid, Meta = MetaOf(info.Pid) };
                if (!capture) Remember(s.Meta);
            }
            s.State = info.State; s.Level = info.Level; s.Muted = info.Muted;
        }
        foreach (var sid in dict.Values.Where(s => s.Dev == deviceId && !seen.Contains(s.Id)).Select(s => s.Id).ToList())
        {
            dict.Remove(sid);
            backend.DropSession(sid);
        }
        PruneMetas();
        Dirty();
    }

    /// <summary>
    /// Имя программы по PID — один раз: OpenProcess только с PROCESS_QUERY_LIMITED_INFORMATION (ProcessInfo), описание файла —
    /// с кешем по пути. Ключ канала: AUMID (приложения Магазина), иначе путь exe, иначе имя процесса.
    /// </summary>
    private Meta MetaOf(int pid)
    {
        if (metas.TryGetValue(pid, out var m)) return m;
        if (silentMetas.TryGetValue(pid, out m)) return metas[pid] = m;
        return metas[pid] = LookupMeta(pid);
    }

    private static Meta LookupMeta(int pid)
    {
        var (image, aumid) = AudioWorker.Lookup(pid);
        string proc = !string.IsNullOrEmpty(image) ? Path.GetFileNameWithoutExtension(image) : AudioWorker.NameOf(pid) ?? "pid" + pid;
        string title = proc;
        if (!string.IsNullOrEmpty(image))
        {
            lock (titles)
                if (!titles.TryGetValue(image, out title))
                {
                    try { title = FileVersionInfo.GetVersionInfo(image).FileDescription?.Trim(); } catch { title = null; }
                    if (string.IsNullOrWhiteSpace(title)) title = proc;
                    if (titles.Count > 512) titles.Clear();
                    titles[image] = title;
                }
            AudioWorker.NoteImage(proc, image);
        }
        string key = !string.IsNullOrEmpty(aumid) ? "a-" + AppCatalog.Hash(aumid)
                   : !string.IsNullOrEmpty(image) ? "u-" + AppCatalog.Hash(image)
                   : "n-" + AppCatalog.Hash(proc);
        return new Meta { Key = key, Proc = proc, Title = title.Length > 40 ? title[..40] : title };
    }

    private void PruneMetas()
    {
        if (metas.Count <= sessions.Count + caps.Count + 8) return;
        var live = sessions.Values.Concat(caps.Values).Select(s => s.Pid).ToHashSet();
        foreach (var pid in metas.Keys.Where(p => !live.Contains(p)).ToList()) metas.Remove(pid);
    }

    private static readonly string ownName = SafeOwnName();
    private static string SafeOwnName() { try { using var p = Process.GetCurrentProcess(); return p.ProcessName; } catch { return ""; } }

    /// <summary>Строкой «без звука» показывается и запоминается обычная программа, не служебный процесс и не сама программа.</summary>
    private static bool Listable(string proc) =>
        !string.IsNullOrWhiteSpace(proc) && !NeverApps.Contains(proc) && !string.Equals(proc, ownName, StringComparison.OrdinalIgnoreCase)
        && !(proc.StartsWith("pid", StringComparison.Ordinal) && proc.Length > 3 && proc.Skip(3).All(char.IsDigit));

    /// <summary>У программы появился звук: запомнить её (30 дней), чтобы её строка была видна, пока она открыта.</summary>
    private void Remember(Meta m)
    {
        if (!Listable(m.Proc)) return;
        if (memory.Note(m.Proc, m.Title) && procDue == Never && Watching("audio")) procDue = Now;
    }

    /// <summary>
    /// Открытые программы без сеанса вывода (раз в 5 с, только пока тему audio смотрят): запомненные за 30 дней и программы
    /// для связи и музыки (VoiceApps). По одному процессу на имя открывается только с PROCESS_QUERY_LIMITED_INFORMATION
    /// (путь и AUMID — тот же ключ канала, что у сеанса; Discord из нескольких процессов — одна строка).
    /// </summary>
    private void ScanProcesses()
    {
        procDue = Never;
        if (!Watching("audio")) return;
        procDue = Now + ProcsMs;
        var names = new HashSet<string>(memory.Names(), StringComparer.OrdinalIgnoreCase);
        names.UnionWith(VoiceApps);
        names.RemoveWhere(n => !Listable(n));
        var pick = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, name) in backend.Processes())
        {
            if (pid == ownPid || name == null || !names.Contains(name)) continue;
            // Тот же процесс, что в прошлый раз, — без нового открытия.
            if (!pick.TryGetValue(name, out int had) || (!silentMetas.ContainsKey(had) && (silentMetas.ContainsKey(pid) || metas.ContainsKey(pid)))) pick[name] = pid;
        }
        var next = new List<Meta>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pid in pick.Values)
        {
            if (!silentMetas.TryGetValue(pid, out var m)) silentMetas[pid] = m = metas.TryGetValue(pid, out var known) ? known : LookupMeta(pid);
            if (keys.Add(m.Key)) next.Add(m);
        }
        foreach (var pid in silentMetas.Keys.Where(p => !pick.ContainsValue(p)).ToList()) silentMetas.Remove(pid);
        next.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        if (next.Count == silent.Count && next.Zip(silent).All(x => x.First.Key == x.Second.Key && x.First.Title == x.Second.Title)) return;
        silent = next;
        Dirty();
    }

    private string MicTarget() => micComms != null && !string.Equals(micComms, micConsole, StringComparison.OrdinalIgnoreCase) ? micComms : micConsole;

    /// <summary>Устройство канала или null (у программы — сеансы).</summary>
    private Dev DevOf(string ch) => ch switch
    {
        "out" => Find(outs, outId),
        "mic" => Find(mics, MicTarget()),
        "mic:console" => Find(mics, micConsole ?? micComms),
        "mic:comms" => Find(mics, micComms ?? micConsole),
        _ => null,
    };

    /// <summary>Без лямбды: вызывается на каждом замере уровня.</summary>
    private static Dev Find(List<Dev> list, string id)
    {
        if (id == null) return null;
        foreach (var d in list) if (d.Id == id) return d;
        return null;
    }

    private List<Sess> SessionsOf(string ch)
    {
        if (!ch.StartsWith("app:", StringComparison.Ordinal)) return new List<Sess>();
        string key = ch[4..];
        return sessions.Values.Where(s => s.Meta.Key == key).ToList();
    }

    private AudioState Build()
    {
        var channels = new List<AudioChannel>();
        var o = outs.Find(d => d.Id == outId);
        if (o != null) channels.Add(new AudioChannel("out", L.T("Общая громкость"), o.Name, Math.Round(o.Level, 3), o.Muted, "sys:out"));
        var con = mics.Find(d => d.Id == micConsole);
        var com = mics.Find(d => d.Id == micComms);
        bool same = con == null || com == null || con == com;
        if (same)
        {
            var m = con ?? com;
            if (m != null) channels.Add(new AudioChannel("mic:console", L.T("Микрофон"), m.Name, Math.Round(m.Level, 3), m.Muted, "sys:mic") { Users = UsersOf(m) });
        }
        else
        {
            channels.Add(new AudioChannel("mic:console", L.T("Микрофон: основной"), con.Name, Math.Round(con.Level, 3), con.Muted, "sys:mic") { Users = UsersOf(con) });
            channels.Add(new AudioChannel("mic:comms", L.T("Микрофон для связи"), com.Name, Math.Round(com.Level, 3), com.Muted, "sys:mic") { Users = UsersOf(com) });
        }
        var live = sessions.Values.GroupBy(s => s.Meta.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var list = g.OrderByDescending(s => s.State == 1).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
                var first = list[0];
                string device = string.Join(", ", list.Select(s => outs.Find(d => d.Id == s.Dev)?.Name).Where(x => x != null).Distinct());
                return (Rank: list.Any(s => s.State == 1) ? 0 : 1,
                        Ch: new AudioChannel("app:" + g.Key, first.Meta.Title, device, Math.Round(first.Level, 3), list.All(s => s.Muted), "p:" + first.Meta.Proc.ToLowerInvariant()));
            }).ToList();
        // Открытые программы без звука — после звучащих: строка видна, громкость задать нельзя, пока нет сеанса.
        var liveKeys = sessions.Values.Select(s => s.Meta.Key).ToHashSet(StringComparer.Ordinal);
        var quiet = silent.Where(m => !liveKeys.Contains(m.Key))
            .Select(m => (Rank: 2, Ch: new AudioChannel("app:" + m.Key, m.Title, "", 0, false, "p:" + m.Proc.ToLowerInvariant()) { Silent = true }));
        var apps = live.Concat(quiet)
            .OrderBy(x => x.Rank).ThenBy(x => x.Ch.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(32).Select(x => x.Ch);
        channels.AddRange(apps);
        var outputs = outs.OrderByDescending(d => d.Id == outId).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => (d.Id, d.Name)).ToList();
        return new AudioState(outId ?? "", outputs.AsReadOnly(), channels.AsReadOnly(), same);
    }

    /// <summary>Кто сейчас пишет с микрофона: программы с активным сеансом записи на нём (без своей программы), по имени.</summary>
    private List<string> UsersOf(Dev d) =>
        caps.Values.Where(s => s.Dev == d.Id && s.State == 1).Select(s => s.Meta.Title).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();

    // ───── ползунки и команды ─────

    private void TakeIncoming()
    {
        lock (setGate)
        {
            foreach (var (ch, v) in incoming) want[ch] = v;
            incoming.Clear();
            setPosted = false;
        }
        ApplyWant();
    }

    /// <summary>Применить значения, чьему каналу пора (не чаще раза в 38 мс); остальные ждут — применится последнее.</summary>
    private void ApplyWant()
    {
        setDue = Never;
        long now = Now;
        foreach (var ch in want.Keys.ToList())
        {
            if (setAt.TryGetValue(ch, out long at) && now - at < SetGapMs) { setDue = Math.Min(setDue, at + SetGapMs); continue; }
            double v = want[ch];
            want.Remove(ch);
            setAt[ch] = now;
            try { ApplySet(ch, (float)v); }
            catch (Exception ex) { Fault(ex); }
        }
        if (setAt.Count > 64) foreach (var k in setAt.Where(x => now - x.Value > 1000).Select(x => x.Key).ToList()) setAt.Remove(k);
    }

    private void ApplySet(string ch, float v)
    {
        var d = DevOf(ch);
        if (d != null)
        {
            backend.SetEndpoint(d.Id, v, Context);
            d.Level = v;
            Dragged();
            return;
        }
        var list = SessionsOf(ch);
        foreach (var s in list) { backend.SetSession(s.Id, v, Context); s.Level = v; }
        if (list.Count > 0) Dragged();
    }

    private string MuteOnWorker(string ch, bool on)
    {
        var d = DevOf(ch);
        if (d != null)
        {
            backend.MuteEndpoint(d.Id, on, Context);
            d.Muted = on;
            Dirty();
            return null;
        }
        var list = SessionsOf(ch);
        if (list.Count == 0)
            return ch == "out" ? L.T("нет устройства вывода") : ch.StartsWith("mic", StringComparison.Ordinal) ? L.T("нет микрофона")
                 : ch.StartsWith("app:", StringComparison.Ordinal) ? L.T("эта программа сейчас не играет звук") : L.T("Нет такого канала.");
        foreach (var s in list) { backend.MuteSession(s.Id, on, Context); s.Muted = on; }
        Dirty();
        return null;
    }

    private string OutputOnWorker(string id)
    {
        if (!outs.Any(d => d.Id == id)) return L.T("такого устройства нет");
        string error = backend.SetDefaultOutput(id);
        if (error != null) return error;
        outId = id;
        Dirty();
        return null;
    }

    private bool Listening() => levels.Keys.Any(k => k.StartsWith("mic", StringComparison.Ordinal));

    private string ListenOnWorker(bool on)
    {
        listenWanted = on;
        // Поток записи включает значок «микрофон используется»: только пока открыт уровень микрофона.
        if (on && !Listening()) { listenWanted = false; return L.T("Сначала откройте уровень микрофона."); }
        string error = SyncListen();
        if (on && listenIds.Count == 0) { listenWanted = false; return error ?? L.T("нет микрофона"); }
        return error;
    }

    /// <summary>
    /// Свои потоки записи — на устройствах тех микрофонных каналов, чей уровень смотрят (mic:console — основной,
    /// mic:comms и mic — «для связи»), а не всегда на «для связи». Лишние закрываются.
    /// </summary>
    private string SyncListen()
    {
        var targets = listenWanted
            ? levels.Keys.Where(k => k.StartsWith("mic", StringComparison.Ordinal)).Select(k => DevOf(k)?.Id).Where(id => id != null).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string error = null;
        foreach (var id in listenIds.Where(x => !targets.Contains(x)).ToList())
        {
            listenIds.Remove(id);
            backend.Listen(id, false);
        }
        foreach (var id in targets.Where(x => !listenIds.Contains(x)).ToList())
        {
            string e = backend.Listen(id, true);
            if (e == null) listenIds.Add(id); else error ??= e;
        }
        if (listenIds.Count == 0) listenWanted = false;
        return error;
    }

    // ───── уровни ─────

    private void WatchOnWorker(string[] topics)
    {
        bool audio = topics.Contains("audio");
        if (audio && !audioWatched) publishDue = procDue = Now;     // новый подписчик: сразу полное состояние (и открытые программы без звука)
        audioWatched = audio;
        var now = topics.Where(t => t.StartsWith("level:", StringComparison.Ordinal)).Select(t => t[6..]).ToHashSet(StringComparer.Ordinal);
        foreach (var ch in hubLevels.Where(c => !now.Contains(c)).ToList()) WatchLevelOnWorker(ch, false);
        foreach (var ch in now.Where(c => !hubLevels.Contains(c)).ToList()) WatchLevelOnWorker(ch, true);
        hubLevels = now;
    }

    private void WatchLevelOnWorker(string ch, bool on)
    {
        if (on)
        {
            if (levels.ContainsKey(ch)) return;
            long now = Now;
            levels[ch] = new Meter { Topic = "level:" + ch, Since = now, Sound = now };
            if (meterDue == Never) { meterDue = now; levelAt = now; }
            if (listenWanted) SyncListen();
            return;
        }
        if (!levels.Remove(ch)) return;
        if (levels.Count == 0) meterDue = Never;
        if (listenWanted) SyncListen();      // уровень микрофона больше не смотрят — его поток записи закрыть
    }

    private float Peak(string ch)
    {
        var d = DevOf(ch);
        if (d != null) return Math.Clamp(backend.EndpointPeak(d.Id), 0f, 1f);
        if (!ch.StartsWith("app:", StringComparison.Ordinal)) return 0;
        var key = ch.AsSpan(4);
        float max = 0;
        foreach (var s in sessions.Values)          // без LINQ: на каждом замере
            if (key.SequenceEqual(s.Meta.Key)) max = Math.Max(max, backend.SessionPeak(s.Id));
        return Math.Clamp(max, 0f, 1f);
    }

    /// <summary>JSON уровня по (0…50, подсказка, слушаем) — собирается один раз на значение.</summary>
    private static readonly string[] levelJson = new string[51 * 4];

    private static string LevelJson(int q, bool idle, bool heard)
    {
        int i = q * 4 + (idle ? 2 : 0) + (heard ? 1 : 0);
        return levelJson[i] ??= string.Concat("{\"v\":", (q / 50.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            ",\"idle\":", idle ? "true" : "false", ",\"listen\":", heard ? "true" : "false", "}");
    }

    /// <summary>Замер каждые 25–30 мс, рассылка максимума за окно раз в 50–60 мс (15–20 Гц).</summary>
    private void MeterTick()
    {
        long t0 = Stopwatch.GetTimestamp();
        try { MeterTickCore(); }
        finally { profTicks++; profTickTime += Stopwatch.GetTimestamp() - t0; NoteThreadCpu(); }
    }

    /// <summary>
    /// Замер раз в 50 мс (пик за окно), рассылка не чаще 10 раз в секунду и только если изменилось округлённое значение
    /// (шаг 2 %), подсказка или «слушаем»: в тишине после первого нуля не уходит ничего. Без выделений памяти в такте.
    /// </summary>
    private void MeterTickCore()
    {
        long now = Now;
        if (levels.Count == 0) { meterDue = Never; return; }
        meterDue = now + MeterMs;
        if (listenIds.Count > 0) { try { backend.Drain(); } catch (Exception ex) { Fault(ex); } }
        foreach (var (ch, m) in levels)
        {
            float p;
            try { p = Peak(ch); }
            catch (Exception ex) { Fault(ex); continue; }
            if (p > m.Max) m.Max = p;
            if (p > 0.001f) m.Sound = now;
        }
        if (now - gameCheckedAt >= 1000) { gameCheckedAt = now; inGame = InGameSource(); }
        // Каждое сообщение телефону стоит дороже замера (сокет, пул потоков): в игре уровень реже — бюджет < 0,5 % ядра.
        if (now - levelAt < (inGame ? GameLevelEveryMs : LevelEveryMs) - 5) return;       // -5: такт ожидания плавает на миллисекунды
        levelAt = now;
        foreach (var (ch, m) in levels)
        {
            bool mic = ch.StartsWith("mic", StringComparison.Ordinal);
            var dev = mic ? DevOf(ch) : null;
            bool heard = dev != null && listenIds.Contains(dev.Id);
            bool idle = dev is { Muted: false } && !heard && now - m.Sound > QuietMs;
            int q = (int)Math.Round(Math.Clamp(m.Max, 0f, 1f) * 50);
            m.Max = 0;
            if (q == m.LastQ && idle == m.LastIdle && heard == m.LastHeard && !LoudProbe) continue;
            m.LastQ = q; m.LastIdle = idle; m.LastHeard = heard;
            long p0 = Stopwatch.GetTimestamp();
            publishJson(m.Topic, LevelJson(q, idle, heard));
            profPubs++; profPubTime += Stopwatch.GetTimestamp() - p0;
        }
    }
}

/// <summary>
/// Core Audio: перечислитель устройств с подпиской, на каждом включённом устройстве — громкость с подпиской, у вывода —
/// менеджер сеансов с подпиской на новые сеансы (после одного GetSessionEnumerator), у сеансов — свои события.
/// Только поток звука; объекты COM освобождаются явно (Marshal.ReleaseComObject), обратные вызовы только передают в sink.
/// </summary>
internal sealed class CoreAudioBackend : IAudioBackend
{
    private const int StgmRead = 0;
    private const int VtLpwstr = 31;
    private const int EAccessDenied = unchecked((int)0x80070005);
    private static readonly RemoteMixer.PropertyKey FriendlyName = new("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    private static readonly RemoteMixer.PropertyKey DeviceDesc = new("a45c254e-df1c-4efd-8020-67d146a850e0", 2);

    private sealed class Ep
    {
        public string Id; public bool Capture;
        public RemoteMixer.IMMDevice Dev;
        public RemoteMixer.IAudioEndpointVolume Vol; public VolumeEvents VolCb;
        public RemoteMixer.IAudioMeterInformation Meter;
        public RemoteMixer.IAudioSessionManager2 Mgr; public SessionCreatedEvents MgrCb;
    }

    private sealed class Ses
    {
        public string Id, Dev;
        public RemoteMixer.IAudioSessionControl2 Ctl; public SessionEvents Cb;
        public RemoteMixer.ISimpleAudioVolume Vol; public RemoteMixer.IAudioMeterInformation Meter;
    }

    private RemoteMixer.IMMDeviceEnumerator en;
    private DeviceEvents devCb;
    private IAudioSink sink;
    private readonly Dictionary<string, Ep> eps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Ses> ses = new(StringComparer.Ordinal);
    /// <summary>Свои потоки записи по устройствам.</summary>
    private readonly Dictionary<string, (RemoteMixer.IAudioClient Client, RemoteMixer.IAudioCaptureClient Capture)> listens = new(StringComparer.OrdinalIgnoreCase);

    private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    private static void Release(object o)
    {
        try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
    }

    public void Start(IAudioSink s)
    {
        sink = s;
        Ensure();
    }

    /// <summary>Перечислитель с подпиской на устройства; если служба звука не ответила при запуске — со следующей пересборки.</summary>
    private void Ensure()
    {
        if (en != null) return;
        var e = (RemoteMixer.IMMDeviceEnumerator)AudioWorker.NewEnumeratorForTest();
        var cb = new DeviceEvents(sink);
        int hr = e.RegisterEndpointNotificationCallback(cb);
        if (hr < 0) { Release(e); Marshal.ThrowExceptionForHR(hr); }
        en = e; devCb = cb;
    }

    public void Stop()
    {
        Reset();
        if (en != null && devCb != null) { try { en.UnregisterEndpointNotificationCallback(devCb); } catch { } }
        Release(en);
        en = null; devCb = null;
    }

    public void Reset()
    {
        foreach (var id in listens.Keys.ToList()) Listen(id, false);
        foreach (var sid in ses.Keys.ToList()) DropSession(sid);
        foreach (var ep in eps.Values.ToList()) Close(ep);
        eps.Clear();
    }

    private void Close(Ep ep)
    {
        try { if (ep.Vol != null && ep.VolCb != null) ep.Vol.UnregisterControlChangeNotify(ep.VolCb); } catch { }
        try { if (ep.Mgr != null && ep.MgrCb != null) ep.Mgr.UnregisterSessionNotification(ep.MgrCb); } catch { }
        Release(ep.Meter); Release(ep.Vol); Release(ep.Mgr); Release(ep.Dev);
        ep.Meter = null; ep.Vol = null; ep.Mgr = null; ep.Dev = null;
    }

    private static T Activate<T>(RemoteMixer.IMMDevice dev) where T : class
    {
        var iid = typeof(T).GUID;
        Check(dev.Activate(ref iid, RemoteMixer.ClsctxAll, IntPtr.Zero, out object o));
        if (o is T t) return t;
        Release(o);
        throw new InvalidCastException(typeof(T).Name);
    }

    public List<(string Id, string Name)> Devices(bool capture)
    {
        Ensure();
        var list = new List<(string Id, string Name)>();
        RemoteMixer.IMMDeviceCollection col = null;
        try
        {
            Check(en.EnumAudioEndpoints(capture ? RemoteMixer.FlowCapture : RemoteMixer.FlowRender, RemoteMixer.DeviceStateActive, out col));
            Check(col.GetCount(out uint count));
            for (uint i = 0; i < count; i++)
            {
                RemoteMixer.IMMDevice dev = null;
                bool kept = false;
                try
                {
                    if (col.Item(i, out dev) < 0 || dev == null || dev.GetId(out string id) < 0 || string.IsNullOrEmpty(id)) continue;
                    list.Add((id, NameOf(dev)));
                    if (!eps.ContainsKey(id)) { kept = true; Open(id, dev, capture); }      // устройство теперь у Open (и Close)
                }
                catch (COMException ex) when (ex.HResult == AudioEngine.DeviceInvalidated) { throw; }
                catch (Exception ex) { Log.Error("панель: звук, устройство", ex); }
                finally { if (!kept) Release(dev); }
            }
        }
        finally { Release(col); }
        // Пропавшие устройства этого направления — закрыть.
        foreach (var ep in eps.Values.Where(e => e.Capture == capture && !list.Any(d => string.Equals(d.Id, e.Id, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            foreach (var sid in ses.Values.Where(s => s.Dev == ep.Id).Select(s => s.Id).ToList()) DropSession(sid);
            Close(ep);
            eps.Remove(ep.Id);
        }
        return list;
    }

    private void Open(string id, RemoteMixer.IMMDevice dev, bool capture)
    {
        var ep = new Ep { Id = id, Capture = capture, Dev = dev };
        eps[id] = ep;
        try
        {
            ep.Vol = Activate<RemoteMixer.IAudioEndpointVolume>(dev);
            var cb = new VolumeEvents(sink, id);
            Check(ep.Vol.RegisterControlChangeNotify(cb));
            ep.VolCb = cb;
            if (!capture) { OpenSessions(ep); return; }
            // Микрофон: сеансы только перечисляются (кто пишет с него); без них микрофон остаётся каналом.
            try { OpenSessions(ep); }
            catch (Exception ex)
            {
                try { if (ep.Mgr != null && ep.MgrCb != null) ep.Mgr.UnregisterSessionNotification(ep.MgrCb); } catch { }
                Release(ep.Mgr); ep.Mgr = null; ep.MgrCb = null;
                if (ex is not COMException { HResult: AudioEngine.DeviceInvalidated }) Log.Error("панель: звук, сеансы микрофона", ex);
            }
        }
        catch
        {
            eps.Remove(id);
            Close(ep);
            throw;
        }
    }

    /// <summary>Менеджер сеансов устройства с подпиской на новые сеансы (не открывает потоков звука).</summary>
    private void OpenSessions(Ep ep)
    {
        ep.Mgr = Activate<RemoteMixer.IAudioSessionManager2>(ep.Dev);
        var created = new SessionCreatedEvents(sink, ep.Id);
        Check(ep.Mgr.RegisterSessionNotification(created));
        ep.MgrCb = created;
        // Особенность Windows: OnSessionCreated молчит, пока хотя бы раз не вызван GetSessionEnumerator.
        if (ep.Mgr.GetSessionEnumerator(out var first) >= 0) Release(first);
    }

    public List<(int Pid, string Name)> Processes()
    {
        var list = new List<(int Pid, string Name)>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try { list.Add((p.Id, p.ProcessName)); } catch { }
            }
        return list;
    }

    private static string NameOf(RemoteMixer.IMMDevice dev)
    {
        RemoteMixer.IPropertyStore store = null;
        try
        {
            if (dev.OpenPropertyStore(StgmRead, out store) < 0 || store == null) return L.T("Устройство без названия");
            string name = Read(store, FriendlyName);
            if (string.IsNullOrWhiteSpace(name)) name = Read(store, DeviceDesc);
            return string.IsNullOrWhiteSpace(name) ? L.T("Устройство без названия") : name.Trim();
        }
        catch { return L.T("Устройство без названия"); }
        finally { Release(store); }

        static string Read(RemoteMixer.IPropertyStore store, RemoteMixer.PropertyKey key)
        {
            if (store.GetValue(ref key, out var pv) < 0) return null;
            try { return pv.vt == VtLpwstr && pv.a != IntPtr.Zero ? Marshal.PtrToStringUni(pv.a) : null; }
            finally { RemoteMixer.PropVariantClear(ref pv); }
        }
    }

    public string DefaultId(bool capture, int role)
    {
        Ensure();
        RemoteMixer.IMMDevice dev = null;
        try
        {
            if (en.GetDefaultAudioEndpoint(capture ? RemoteMixer.FlowCapture : RemoteMixer.FlowRender, role, out dev) < 0 || dev == null) return null;
            return dev.GetId(out string id) < 0 ? null : id;
        }
        finally { Release(dev); }
    }

    private Ep Ep_(string id) => eps.TryGetValue(id, out var ep) && ep.Vol != null ? ep : null;

    public (float Level, bool Muted) Endpoint(string id)
    {
        var ep = Ep_(id);
        if (ep == null) return (0, false);
        Check(ep.Vol.GetMasterVolumeLevelScalar(out float level));
        Check(ep.Vol.GetMute(out bool muted));
        return (level, muted);
    }

    public void SetEndpoint(string id, float level, Guid ctx)
    {
        var ep = Ep_(id);
        if (ep != null) Check(ep.Vol.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref ctx));
    }

    public void MuteEndpoint(string id, bool on, Guid ctx)
    {
        var ep = Ep_(id);
        if (ep != null) Check(ep.Vol.SetMute(on, ref ctx));
    }

    public float EndpointPeak(string id)
    {
        var ep = Ep_(id);
        if (ep == null) return 0;
        ep.Meter ??= Activate<RemoteMixer.IAudioMeterInformation>(ep.Dev);
        Check(ep.Meter.GetPeakValue(out float peak));
        return peak;
    }

    public List<AudioSession> Sessions(string deviceId)
    {
        var list = new List<AudioSession>();
        if (!eps.TryGetValue(deviceId, out var ep) || ep.Mgr == null) return list;
        RemoteMixer.IAudioSessionEnumerator e = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            Check(ep.Mgr.GetSessionEnumerator(out e));
            Check(e.GetCount(out int count));
            for (int i = 0; i < count; i++)
            {
                RemoteMixer.IAudioSessionControl2 ctl = null;
                bool kept = false;
                try
                {
                    if (e.GetSession(i, out ctl) < 0 || ctl == null) continue;
                    if (ctl.GetSessionInstanceIdentifier(out string sid) < 0 || string.IsNullOrEmpty(sid)) continue;
                    if (!ses.TryGetValue(sid, out var s))
                    {
                        // «Системные звуки» — это общая громкость, не программа.
                        if (ctl.GetProcessId(out uint p0) < 0 || p0 == 0 || ctl.IsSystemSoundsSession() == 0) continue;
                        if (ctl.GetState(out int st0) >= 0 && st0 == 2) continue;
                        s = new Ses { Id = sid, Dev = deviceId, Ctl = ctl, Vol = ctl as RemoteMixer.ISimpleAudioVolume, Cb = new SessionEvents(sink, sid) };
                        Check(ctl.RegisterAudioSessionNotification(s.Cb));
                        ses[sid] = s;
                        kept = true;
                    }
                    seen.Add(sid);
                    Check(s.Ctl.GetProcessId(out uint pid));
                    Check(s.Ctl.GetState(out int state));
                    float level = 1; bool muted = false;
                    if (s.Vol != null) { Check(s.Vol.GetMasterVolume(out level)); Check(s.Vol.GetMute(out muted)); }
                    list.Add(new AudioSession(sid, (int)pid, state, level, muted));
                }
                catch (COMException ex) when (ex.HResult == AudioEngine.DeviceInvalidated) { throw; }
                catch (Exception ex) { Log.Error("панель: звук, сеанс", ex); }
                finally { if (!kept) Release(ctl); }        // каждая полученная ссылка — одно освобождение; оставленная — при DropSession
            }
        }
        finally { Release(e); }
        foreach (var sid in ses.Values.Where(s => s.Dev == deviceId && !seen.Contains(s.Id)).Select(s => s.Id).ToList()) DropSession(sid);
        return list;
    }

    public void DropSession(string sid)
    {
        if (!ses.Remove(sid, out var s)) return;
        try { s.Ctl?.UnregisterAudioSessionNotification(s.Cb); } catch { }
        Release(s.Ctl);          // Vol и Meter — та же обёртка (QueryInterface), отдельно не освобождаются
        s.Ctl = null; s.Vol = null; s.Meter = null;
    }

    public void SetSession(string sid, float level, Guid ctx)
    {
        if (ses.TryGetValue(sid, out var s) && s.Vol != null) Check(s.Vol.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref ctx));
    }

    public void MuteSession(string sid, bool on, Guid ctx)
    {
        if (ses.TryGetValue(sid, out var s) && s.Vol != null) Check(s.Vol.SetMute(on, ref ctx));
    }

    public float SessionPeak(string sid)
    {
        if (!ses.TryGetValue(sid, out var s) || s.Ctl == null) return 0;
        s.Meter ??= s.Ctl as RemoteMixer.IAudioMeterInformation;
        if (s.Meter == null) return 0;
        Check(s.Meter.GetPeakValue(out float peak));
        return peak;
    }

    public string SetDefaultOutput(string id) => AudioDevices.SetDefault(id, out string error) ? null : error;

    /// <summary>Свой поток записи (общий режим, буфер 200 мс, без событий): Drain на каждом замере уровня выбрасывает данные.</summary>
    public string Listen(string captureId, bool on)
    {
        if (listens.Remove(captureId, out var old))
        {
            try { old.Client.Stop(); } catch { }
            Release(old.Capture); Release(old.Client);
        }
        if (!on) return null;
        if (!eps.TryGetValue(captureId, out var ep) || ep.Dev == null || !ep.Capture) return L.T("нет микрофона");
        IntPtr format = IntPtr.Zero;
        RemoteMixer.IAudioClient client = null;
        RemoteMixer.IAudioCaptureClient capture = null;
        try
        {
            client = Activate<RemoteMixer.IAudioClient>(ep.Dev);
            Check(client.GetMixFormat(out format));
            Check(client.Initialize(0, 0, 2_000_000, 0, format, IntPtr.Zero));
            var iid = typeof(RemoteMixer.IAudioCaptureClient).GUID;
            Check(client.GetService(ref iid, out object svc));
            capture = svc as RemoteMixer.IAudioCaptureClient ?? throw new InvalidCastException("IAudioCaptureClient");
            Check(client.Start());
            listens[captureId] = (client, capture);
            return null;
        }
        catch (Exception ex)
        {
            Release(capture); Release(client);
            return ex.HResult == EAccessDenied || ex is UnauthorizedAccessException
                ? L.T("Windows не дала открыть микрофон: в «Параметрах» → «Конфиденциальность» → «Микрофон» выключен доступ классических приложений.")
                : L.F("Микрофон не открылся (код 0x{0:X8}).", ex.HResult);
        }
        finally { if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format); }
    }

    public void Drain()
    {
        foreach (var (_, l) in listens)
            for (int i = 0; i < 64; i++)
            {
                if (l.Capture.GetNextPacketSize(out uint size) < 0 || size == 0) break;
                if (l.Capture.GetBuffer(out _, out uint frames, out _, out _, out _) < 0) break;
                l.Capture.ReleaseBuffer(frames);
            }
    }

    // ───── обратные вызовы Windows: из чужих потоков, только передать в sink ─────

    [ComVisible(true)]
    private sealed class DeviceEvents : RemoteMixer.IMMNotificationClient
    {
        private readonly IAudioSink sink;
        public DeviceEvents(IAudioSink s) => sink = s;
        public void OnDeviceStateChanged(string id, int state) => sink.Devices();
        public void OnDeviceAdded(string id) => sink.Devices();
        public void OnDeviceRemoved(string id) => sink.Devices();
        public void OnDefaultDeviceChanged(int flow, int role, string id) => sink.Defaults();
        public void OnPropertyValueChanged(string id, RemoteMixer.PropertyKey key) { }      // приходит часто, ничего не меняет
    }

    [ComVisible(true)]
    private sealed class VolumeEvents : RemoteMixer.IAudioEndpointVolumeCallback
    {
        private readonly IAudioSink sink;
        private readonly string id;
        public VolumeEvents(IAudioSink s, string id) { sink = s; this.id = id; }
        public void OnNotify(IntPtr data)
        {
            if (data == IntPtr.Zero) return;
            try
            {
                var ctx = Marshal.PtrToStructure<Guid>(data);
                bool muted = Marshal.ReadInt32(data, 16) != 0;
                float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
                sink.Endpoint(id, ctx, level, muted);
            }
            catch { }
        }
    }

    [ComVisible(true)]
    private sealed class SessionCreatedEvents : RemoteMixer.IAudioSessionNotification
    {
        private readonly IAudioSink sink;
        private readonly string device;
        public SessionCreatedEvents(IAudioSink s, string device) { sink = s; this.device = device; }
        // Сеанс не удерживаем (AddRef не нужен): поток звука перечитает сеансы устройства сам.
        public void OnSessionCreated(IntPtr session) => sink.SessionsOf(device);
    }

    /// <summary>GUID контекста из указателя: NULL (поменяли без контекста) — Guid.Empty.</summary>
    internal static Guid ContextOf(IntPtr ctx) => ctx == IntPtr.Zero ? Guid.Empty : Marshal.PtrToStructure<Guid>(ctx);

    [ComVisible(true)]
    internal sealed class SessionEvents : RemoteMixer.IAudioSessionEvents
    {
        private readonly IAudioSink sink;
        private readonly string sid;
        public SessionEvents(IAudioSink s, string sid) { sink = s; this.sid = sid; }
        public void OnDisplayNameChanged(string name, IntPtr ctx) { }
        public void OnIconPathChanged(string path, IntPtr ctx) { }
        public void OnSimpleVolumeChanged(float level, bool muted, IntPtr ctx)
        {
            try { sink.Session(sid, ContextOf(ctx), level, muted); } catch { }
        }
        public void OnChannelVolumeChanged(uint count, IntPtr levels, uint changed, IntPtr ctx) { }
        public void OnGroupingParamChanged(IntPtr group, IntPtr ctx) { }
        public void OnStateChanged(int state) => sink.SessionState(sid, state);
        public void OnSessionDisconnected(int reason) => sink.SessionState(sid, 2);
    }
}
