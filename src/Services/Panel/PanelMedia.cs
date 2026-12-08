using System.Runtime.InteropServices;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// «Сейчас играет» на телефоне (план 5б, разбор B8): что играет в любом плеере Windows (Spotify, Яндекс Музыка, браузер) —
/// Windows Media Controls (GSMTC) через ручную привязку WinRT (Gsmtc ниже: RoGetActivationFactory и свои интерфейсы,
/// без Microsoft.Windows.SDK.NET — к сборке +0 МБ). Право PanelRight.Media.
///  • Тема «now» (название, исполнитель, альбом, плеер, состояние, позиция и длина, что умеет плеер) готовится раз в 1 с и только
///    пока на неё подписаны (плитка видна); рассылка — только когда что-то поменялось или позиция ушла от ожидаемой больше чем на 1,5 с
///    (между рассылками телефон двигает позицию сам). Обложка — тема «now:cover» (JPEG до 192 px), читается один раз на трек.
///  • Команды: media.play {act: toggle | play | pause | next | prev}, media.seek {ms}. Плеер не ответил или GSMTC нет — запасной путь:
///    медиаклавиши (играть/пауза, следующий, предыдущий).
///  • Источник и управление подменяются в проверках (Source, CoverSource, Control, MediaKey): настоящий плеер в них не трогается.
/// </summary>
public static class PanelMedia
{
    public const string Topic = "now", CoverTopic = "now:cover";
    internal static int PeriodMs = 1000;

    /// <summary>Что играет: Status 4 — играет, 5 — пауза, прочее — стоит. Время — мс; At — когда ПК прочитал позицию (TickCount64).</summary>
    internal sealed record Snap(string App, string Title, string Artist, string Album, int Status, long PosMs, long DurMs,
        bool CanPlay, bool CanPause, bool CanPrev, bool CanNext, bool CanSeek);

    /// <summary>
    /// Ответ плееру: Done — выполнено; NoPlayer — сеанса нет или GSMTC недоступен (тогда — медиаклавиши); Failed — плеер не ответил
    /// или отказал (медиаклавиш нет: «играть/пауза» могла уже сработать, второе нажатие вернуло бы как было).
    /// </summary>
    internal enum Ctl { Done, NoPlayer, Failed }

    /// <summary>Прежний вызов GSMTC ещё не вернулся (плеер завис): новый не ставится в очередь, а сразу отказывается.</summary>
    internal sealed class BusyException : Exception { public BusyException() : base("GSMTC busy") { } }

    /// <summary>Что играет (null — сеанса нет). Исключение — GSMTC недоступен (на телефон avail:false, кнопки — медиаклавишами).</summary>
    internal static Func<Snap> Source = () => Gsmtc.Read();
    internal static Func<byte[]> CoverSource = () => Gsmtc.Cover();
    internal static Func<string, long, Ctl> Control = (act, ms) => Gsmtc.Control(act, ms);
    internal static Action<int> MediaKey = RemoteActions.MediaKey;
    internal static Func<long> Clock = () => Environment.TickCount64;

    /// <summary>
    /// Плеер сообщил о перемене: пауза или игра, другой трек, другой плеер (события GSMTC PlaybackInfoChanged, MediaPropertiesChanged,
    /// CurrentSessionChanged). Приходит из чужого потока, часто пачкой — подписчик сам решает, когда перечитать.
    /// Подписка на события появляется после первого чтения <see cref="Gsmtc.Read"/>.
    /// </summary>
    internal static event Action Changed;

    /// <summary>Сколько раз плеер сообщал о перемене (для проверок и журнала).</summary>
    internal static int Signals;

    internal static void Signal()
    {
        Interlocked.Increment(ref Signals);
        try { Changed?.Invoke(); } catch (Exception ex) { Log.Info("сейчас играет: событие плеера — " + ex.Message); }
    }

    private static readonly object Gate = new();
    private static Timer timer;
    private static bool running;
    private static int busy, hooked;
    private static Snap last;
    private static long lastAt;
    private static string lastSig, coverKey = "", coverJson, coverRetry = "";
    private static bool avail = true;
    /// <summary>Сколько раз за жизнь программы читался источник (для проверок бюджета).</summary>
    internal static int Reads;

    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.WatchedChanged += Sync;
        PanelHub.Command("media.play", PanelRight.Media, (_, a) => Act(Str(a, "act")));
        PanelHub.Command("media.seek", PanelRight.Media, (_, a) => Seek(a.ValueKind == JsonValueKind.Object && a.TryGetProperty("ms", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : -1));
    }

    private static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Wanted() => PanelHub.Watched().Contains(Topic) || PanelHub.Watched().Contains(CoverTopic);

    private static void Sync()
    {
        bool want = Wanted();
        lock (Gate)
        {
            if (want == running) { if (want) lastSig = null; return; }
            running = want;
            timer ??= new Timer(_ => Tick());
            if (want) { lastSig = null; timer.Change(0, PeriodMs); }
            else timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        // Новый подписчик на обложку — сразу последняя.
        if (want && coverJson != null && PanelHub.Watched().Contains(CoverTopic)) PanelHub.PublishJson(CoverTopic, coverJson);
    }

    private static void Tick()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try { Poll(false); }
        catch (Exception ex) { Log.Error("сейчас играет: чтение", ex); }
        finally { Volatile.Write(ref busy, 0); }
    }

    /// <summary>Прочитать источник и разослать, если поменялось (force — разослать в любом случае: после команды).</summary>
    private static void Poll(bool force)
    {
        Snap s;
        bool ok = true;
        try { s = Source(); }
        catch (BusyException) { return; }           // прежнее чтение ещё идёт — это пропускаем
        catch { s = null; ok = false; }
        Interlocked.Increment(ref Reads);
        long now = Clock();
        string sig = (ok ? "" : "x") + (s == null ? "" : string.Join("\u0001", s.App, s.Title, s.Artist, s.Album, s.Status, s.DurMs / 1000, s.CanPlay, s.CanPause, s.CanPrev, s.CanNext, s.CanSeek));
        bool send;
        lock (Gate)
        {
            // Позиция: между рассылками её двигает телефон; рассылаем, если она ушла от ожидаемой больше чем на 1,5 с (перемотка).
            long expect = last != null && last.Status == 4 ? last.PosMs + (now - lastAt) : last?.PosMs ?? 0;
            send = force || sig != lastSig || (s != null && Math.Abs(s.PosMs - expect) > 1500);
            if (send) { lastSig = sig; last = s; lastAt = now; avail = ok; }
        }
        if (send) PanelHub.Publish(Topic, Data(s, ok));
        string key = s == null ? "" : s.App + "\u0001" + s.Title + "\u0001" + s.Artist + "\u0001" + s.Album;
        if (key != coverKey && PanelHub.Watched().Contains(CoverTopic)) ReadCover(key, s != null);
    }

    /// <summary>Данные темы now. avail = false — GSMTC недоступен: телефон управляет медиаклавишами (кнопки не гаснут).</summary>
    private static object Data(Snap s, bool ok = true) => s == null
        ? new { on = false, avail = ok, app = "", title = "", artist = "", album = "", st = "stop", pos = 0L, dur = 0L, prev = !ok, next = !ok, play = !ok, seek = false, cover = "" }
        : new
        {
            on = true, avail = true, app = AppName(s.App), title = s.Title ?? "", artist = s.Artist ?? "", album = s.Album ?? "",
            st = s.Status == 4 ? "play" : s.Status == 5 ? "pause" : "stop", pos = Math.Max(0, s.PosMs), dur = Math.Max(0, s.DurMs),
            prev = s.CanPrev, next = s.CanNext, play = s.CanPlay || s.CanPause, seek = s.CanSeek && s.DurMs > 0,
            cover = CoverId(s),
        };

    private static string CoverId(Snap s) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(s.App + "\u0001" + s.Title + "\u0001" + s.Artist + "\u0001" + s.Album)))[..10].ToLowerInvariant();

    /// <summary>Обложка — один раз на трек, уменьшенная до 192 px (JPEG). Нет обложки — пустая.</summary>
    private static void ReadCover(string key, bool any)
    {
        byte[] img = null;
        if (any) try { img = Shrink(CoverSource()); } catch { img = null; }
        // Плеер ещё не отдал обложку (новый трек только начался) — одна повторная попытка на следующем чтении.
        if (any && img == null && coverRetry != key) { coverRetry = key; return; }
        string id;
        lock (Gate) { coverKey = key; id = last != null ? CoverId(last) : ""; }
        string json = JsonSerializer.Serialize(new { k = id, img = img == null ? "" : "data:image/jpeg;base64," + Convert.ToBase64String(img) });
        coverJson = json;
        PanelHub.PublishJson(CoverTopic, json);
    }

    /// <summary>Картинка в JPEG не больше 192×192 (WPF). Не картинка — null.</summary>
    internal static byte[] Shrink(byte[] src)
    {
        if (src == null || src.Length == 0 || src.Length > 8 * 1024 * 1024) return null;
        try
        {
            using var ms = new MemoryStream(src);
            var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(ms, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            System.Windows.Media.Imaging.BitmapSource f = dec.Frames[0];
            double k = Math.Min(1, 192.0 / Math.Max(f.PixelWidth, f.PixelHeight));
            if (k < 1) f = new System.Windows.Media.Imaging.TransformedBitmap(f, new System.Windows.Media.ScaleTransform(k, k));
            var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 82 };
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(f));
            using var outMs = new MemoryStream();
            enc.Save(outMs);
            return outMs.ToArray();
        }
        catch { return null; }
    }

    /// <summary>Имя плеера по AppUserModelId: Spotify, Яндекс Музыка, браузеры — по-человечески, прочее — имя без «.exe» и хвостов.</summary>
    internal static string AppName(string aumid)
    {
        string a = aumid ?? "";
        string l = a.ToLowerInvariant();
        if (l.Contains("spotify")) return "Spotify";
        if (l.Contains("yandex.music") || l.Contains("yandexmusic") || l.Contains("яндекс")) return L.T("Яндекс Музыка");
        if (l.Contains("chrome")) return "Chrome";
        if (l.Contains("msedge")) return "Edge";
        if (l.Contains("firefox") || l == "308046b0af4a39cb") return "Firefox";
        if (l.Contains("opera")) return "Opera";
        if (l.Contains("yandex")) return L.T("Яндекс Браузер");
        if (l.Contains("zunemusic") || l.Contains("media.player")) return L.T("Медиаплеер");
        int bang = a.IndexOf('!');
        if (bang > 0) a = a[(bang + 1)..];
        if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a = a[..^4];
        return a.Length > 40 ? a[..40] : a;
    }

    /// <summary>Источник — браузер (YouTube, Shorts, видео на сайтах): капсула на каждое новое видео не выдвигается.</summary>
    internal static bool IsBrowser(string aumid)
    {
        string l = (aumid ?? "").ToLowerInvariant();
        if (l.Length == 0) return false;
        if (l.Contains("yandex") && l.Contains("music")) return false;       // приложение «Яндекс Музыка», не браузер
        return l.Contains("chrome") || l.Contains("msedge") || l.Contains("firefox") || l == "308046b0af4a39cb" || l.Contains("opera")
            || l.Contains("yandex") || l.Contains("brave") || l.Contains("vivaldi") || l.Contains("thebrowsercompany") || l.Contains("browser");
    }

    // ───────────── Команды ─────────────

    private static object Act(string act)
    {
        if (act is not ("toggle" or "play" or "pause" or "next" or "prev")) throw new PanelError(L.T("Такой команды нет."));
        Ctl r = Run(act, 0);
        if (r == Ctl.Failed) throw new PanelError(L.T("Плеер не ответил. Попробуйте ещё раз."));
        // Сеанса нет или GSMTC недоступен — запасной путь: медиаклавиши (их слышит любой плеер, но без ответа).
        if (r == Ctl.NoPlayer) MediaKey(act == "next" ? 0xB0 : act == "prev" ? 0xB1 : 0xB3);
        Task.Run(async () => { await Task.Delay(250).ConfigureAwait(false); try { if (Wanted()) Poll(true); } catch { } });
        return new { ok = true, key = r == Ctl.NoPlayer };
    }

    private static object Seek(double ms)
    {
        if (!(ms >= 0) || ms > 24 * 3600_000.0) throw new PanelError(L.T("Неверное место."));
        if (Run("seek", (long)ms) != Ctl.Done) throw new PanelError(L.T("Плеер не даёт перематывать."));
        Task.Run(async () => { await Task.Delay(250).ConfigureAwait(false); try { if (Wanted()) Poll(true); } catch { } });
        return new { ok = true };
    }

    /// <summary>Команда плееру: зависший прежний вызов или истёкшее ожидание — Failed (без медиаклавиш), прочий сбой — NoPlayer.</summary>
    private static Ctl Run(string act, long ms)
    {
        try { return Control(act, ms); }
        catch (BusyException) { return Ctl.Failed; }
        catch (TimeoutException) { return Ctl.Failed; }
        catch { return Ctl.NoPlayer; }
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// На подставном источнике: без подписки не читается; рассылка по изменению, позиция между рассылками не шлётся, перемотка — шлётся;
    /// обложка один раз на трек; команды и запасные медиаклавиши; перемотка с мс. Настоящий GSMTC — только чтение, строка «сведения».
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        var keep = (Source, CoverSource, Control, MediaKey, Clock, PeriodMs);
        var keepWatched = PanelHub.TestWatched;
        var watch = new List<string>();
        string info;
        try
        {
            long t = 1_000_000;
            var cur = new Snap("Spotify.exe", "Танцевать", "Молчат Дома", "Этажи", 4, 102_000, 195_000, false, true, true, true, true);
            int covers = 0;
            var acts = new List<string>();
            var keys = new List<int>();
            var controlRes = Ctl.Done;
            bool srcFails = false;
            Source = () => srcFails ? throw new COMException("GSMTC", unchecked((int)0x80040154)) : cur;
            bool coverEmpty = false;
            CoverSource = () => { covers++; return coverEmpty ? null : SampleCover(); };
            Control = (a, ms) => { acts.Add(a + (a == "seek" ? ":" + ms : "")); return controlRes; };
            MediaKey = vk => keys.Add(vk);
            Clock = () => t;
            PeriodMs = 60_000;          // таймер — вручную через Poll
            PanelHub.TestWatched = () => watch.ToArray();
            Hook();
            int r0 = Reads;
            PanelHub.TestRaiseWatched();
            Thread.Sleep(150);
            Check("не подписаны — источник не читается", Reads == r0);
            Check("браузер: Chrome, Edge, Firefox, Яндекс Браузер — да; Spotify, Яндекс Музыка, пусто — нет",
                IsBrowser("Chrome") && IsBrowser("MSEdge") && IsBrowser("308046B0AF4A39CB") && IsBrowser("Yandex.ABCDEF") && IsBrowser("Opera.123")
                && !IsBrowser("Spotify.exe") && !IsBrowser("Yandex.Music_abc!App") && !IsBrowser("") && !IsBrowser(null));
            {
                int signals0 = Signals, heard = 0;
                Action on = () => Interlocked.Increment(ref heard);
                Changed += on;
                try
                {
                    Gsmtc.TestInvoke();
                    for (int i = 0; i < 100 && Volatile.Read(ref heard) == 0; i++) Thread.Sleep(10);
                }
                finally { Changed -= on; }
                Check("событие плеера (пауза в браузере) — подписчики узнают сразу", Signals == signals0 + 1 && heard == 1);
            }
            Check("код событий GSMTC совпадает с тем, что считает Windows (pinterface)", Gsmtc.IidsOk());
            Check("имя плеера: Spotify, Firefox, Яндекс Музыка, прочее без .exe",
                AppName("Spotify.exe") == "Spotify" && AppName("308046B0AF4A39CB") == "Firefox" && AppName("Yandex.Music_abc!App") == L.T("Яндекс Музыка") && AppName("C:\\x\\foobar.exe") == "C:\\x\\foobar");
            watch.Add(Topic); watch.Add(CoverTopic);
            PanelHub.TestRaiseWatched();
            Thread.Sleep(200);
            Check("подписались — первое чтение сразу и обложка трека", Reads > r0 && covers == 1 && coverJson != null && coverJson.Contains("data:image/jpeg;base64,"));
            string sig0 = lastSig;
            t += 1000; cur = cur with { PosMs = 103_000 };
            Poll(false);
            Check("позиция идёт как ожидалось — без рассылки", ReferenceEquals(lastSig, sig0) && last.PosMs == 102_000);
            t += 1000; cur = cur with { PosMs = 150_000 };
            Poll(false);
            Check("перемотка (позиция ушла) — рассылка", last.PosMs == 150_000);
            cur = cur with { Status = 5 };
            Poll(false);
            Check("пауза — рассылка", last.Status == 5);
            cur = cur with { Title = "Судно", PosMs = 0 };
            Poll(false);
            Check("новый трек — новая обложка, один раз", covers == 2);
            Poll(false);
            Check("тот же трек — обложка не читается снова", covers == 2);
            coverEmpty = true;
            cur = cur with { Title = "Без обложки" };
            Poll(false); Poll(false); Poll(false);
            Check("обложки нет — одна повторная попытка, дальше не спрашиваем", covers == 4 && coverJson.Contains("\"img\":\"\""));
            coverEmpty = false;
            var d = JsonSerializer.Serialize(Data(cur));
            Check("данные темы: плеер, состояние, позиция, умения", d.Contains("\"app\":\"Spotify\"") && d.Contains("\"st\":\"pause\"") && d.Contains("\"dur\":195000") && d.Contains("\"seek\":true"));
            Act("next");
            Check("кнопка «следующий» — через GSMTC, без медиаклавиш", acts.Contains("next") && keys.Count == 0);
            controlRes = Ctl.NoPlayer;
            Act("toggle");
            Check("сеанса нет — запасная медиаклавиша «играть/пауза»", keys.SequenceEqual(new[] { 0xB3 }));
            Act("prev");
            Check("запасная медиаклавиша «предыдущий»", keys.Last() == 0xB1);
            controlRes = Ctl.Failed;
            bool refused = false;
            try { Act("toggle"); } catch (PanelError) { refused = true; }
            Check("плеер не ответил (таймаут) — отказ без медиаклавиши: второго «играть/пауза» не будет", refused && keys.Count == 2);
            Control = (a, ms) => throw new BusyException();
            refused = false;
            try { Act("toggle"); } catch (PanelError) { refused = true; }
            Check("прежний вызов ещё идёт — отказ сразу, без медиаклавиши", refused && keys.Count == 2);
            Control = (a, ms) => { acts.Add(a + (a == "seek" ? ":" + ms : "")); return controlRes; };
            controlRes = Ctl.Done;
            Seek(61_500);
            Check("перемотка — мс в плеер", acts.Contains("seek:61500"));
            bool bad = false;
            try { Act("format c:"); } catch (PanelError) { bad = true; }
            Check("чужая команда — отказ", bad);
            bad = false;
            try { Seek(-5); } catch (PanelError) { bad = true; }
            Check("перемотка на отрицательное — отказ", bad);
            cur = null;
            Poll(false);
            Check("ничего не играет — «on:false»", last == null && JsonSerializer.Serialize(Data(null)).Contains("\"on\":false"));
            srcFails = true;
            Poll(false);
            string na = JsonSerializer.Serialize(Data(null, false));
            Check("GSMTC недоступен — avail:false, кнопки остаются (медиаклавиши)", !avail && na.Contains("\"avail\":false") && na.Contains("\"play\":true") && na.Contains("\"next\":true"));
            srcFails = false;
            Poll(false);
            Check("GSMTC снова отвечает — avail:true", avail);
            watch.Clear();
            PanelHub.TestRaiseWatched();
            int r1 = Reads;
            Thread.Sleep(150);
            Check("отписались — таймер стоит", Reads == r1 && !running);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            (Source, CoverSource, Control, MediaKey, Clock, PeriodMs) = keep;
            PanelHub.TestWatched = keepWatched;
            PanelHub.TestRaiseWatched();
            lock (Gate) { last = null; lastSig = null; coverKey = ""; coverJson = null; coverRetry = ""; avail = true; }
        }
        // Настоящий GSMTC этого компьютера — только чтение и только факт (что играет, не пишется).
        try
        {
            var task = Task.Run(() => Gsmtc.Read());
            info = !task.Wait(5000) ? "не ответил за 5 с" : task.Result == null ? "сеанса нет (ничего не играет)" : "сеанс есть, плеер: " + AppName(task.Result.App) + ", состояние " + task.Result.Status;
        }
        catch (Exception ex) { info = "недоступно: " + (ex.InnerException ?? ex).Message; }
        return (fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails)) + "\n  сведения: GSMTC на этом компьютере (" + (Shell.IsAdmin() ? "с правами администратора" : "без прав администратора") + ") — " + info;
    }

    private static byte[] SampleCover()
    {
        var px = new byte[64 * 64 * 3];
        for (int i = 0; i < px.Length; i += 3) { px[i] = 0xB4; px[i + 1] = 0x55; px[i + 2] = 0x2F; }
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(64, 64, 96, 96, System.Windows.Media.PixelFormats.Rgb24, null, px, 64 * 3);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // ───────────── GSMTC: ручная привязка WinRT ─────────────

    /// <summary>
    /// Windows.Media.Control без пакета SDK: фабрика через RoGetActivationFactory, интерфейсы объявлены здесь (IID и порядок методов —
    /// из windows.media.control.h, SDK 10.0.22621), асинхронные операции ждём по IAsyncInfo.Status (не дольше 3 с).
    /// Всё — на своём потоке (MTA, RoInitialize); менеджер сеансов создаётся один раз.
    /// </summary>
    internal static class Gsmtc
    {
        private const string ManagerClass = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
        private const int WaitMs = 3000;
        private static readonly System.Collections.Concurrent.BlockingCollection<Action> work = new();
        private static Thread thread;
        private static IManager manager;

        private static int pending;

        // ── события (п. 7 обновления 1.6.1): без них состояние браузера («пауза») доходило только с опросом
        private static readonly Events handler = new();
        private static ISession watched;
        private static long tokInfo, tokProps, tokCurrent;
        private static bool managerHooked, watchFailed;

        /// <summary>
        /// Вызов на потоке GSMTC. Прежний ещё не вернулся (плеер завис) — BusyException сразу, без очереди; поток освобождается сам,
        /// когда зависший вызов вернётся. Любой сбой (HRESULT) сбрасывает менеджер сеансов: следующий вызов создаст его заново.
        /// </summary>
        private static T OnThread<T>(Func<T> f)
        {
            if (Interlocked.CompareExchange(ref pending, 1, 0) != 0) throw new BusyException();
            lock (work)
                if (thread == null)
                {
                    thread = new Thread(() =>
                    {
                        RoInitialize(1);
                        foreach (var a in work.GetConsumingEnumerable()) { try { a(); } catch { } }
                    }) { IsBackground = true, Name = "GSMTC" };
                    thread.SetApartmentState(ApartmentState.MTA);
                    thread.Start();
                }
            var tcs = new TaskCompletionSource<T>();
            work.Add(() =>
            {
                try { tcs.SetResult(f()); }
                catch (Exception ex) { Reset(); tcs.SetException(ex); }
                finally { Volatile.Write(ref pending, 0); }
            });
            if (!tcs.Task.Wait(WaitMs * 3)) throw new TimeoutException("GSMTC");
            return tcs.Task.Result;
        }

        public static Snap Read() => OnThread(ReadNow);
        public static byte[] Cover() => OnThread(CoverNow);
        public static Ctl Control(string act, long ms) => OnThread(() => ControlNow(act, ms));

        /// <summary>Сбросить менеджер сеансов (после сбоя: он мог стать недействительным, например после перезапуска службы).</summary>
        private static void Reset()
        {
            Unwatch();
            var m = manager;
            if (m != null && managerHooked) { try { m.remove_CurrentSessionChanged(tokCurrent); } catch { } }
            managerHooked = false;
            manager = null;
            try { if (m != null) Marshal.ReleaseComObject(m); } catch { }
        }

        /// <summary>Подписаться на смену текущего плеера (один раз на менеджер). Не вышло — остаётся опрос, как раньше.</summary>
        private static void HookManager(IManager m)
        {
            if (managerHooked) return;
            managerHooked = true;
            try { Hr(m.add_CurrentSessionChanged(handler, out tokCurrent)); }
            catch (Exception ex) { Log.Info("сейчас играет: смена плеера без события — " + ex.Message); }
        }

        /// <summary>
        /// Следить за событиями текущего сеанса: пауза/игра (PlaybackInfoChanged) и трек (MediaPropertiesChanged). Сеанс сменился —
        /// прежняя подписка снимается. Объект сеанса держим, пока следим (s — уже наш, вызывающий его отпустит сам).
        /// </summary>
        private static void Watch(ISession s)
        {
            if (watchFailed || ReferenceEquals(s, watched)) return;
            Unwatch();
            try
            {
                // Своя ссылка на тот же объект (тот же RCW, счётчик +1): вызывающий отпускает свою (ReleaseComObject) после чтения.
                watched = Take<ISession>(Marshal.GetIUnknownForObject(s));
                Hr(watched.add_PlaybackInfoChanged(handler, out tokInfo));
                try { Hr(watched.add_MediaPropertiesChanged(handler, out tokProps)); } catch { tokProps = 0; }
            }
            catch (Exception ex)
            {
                // Не вышло — больше не пробуем (без повторов в журнале на каждом опросе): остаётся опрос, как раньше.
                watchFailed = true;
                Log.Info("сейчас играет: события плеера недоступны — " + ex.Message);
                Unwatch();
            }
        }

        private static void Unwatch()
        {
            var w = watched;
            watched = null;
            if (w == null) return;
            try { if (tokInfo != 0) w.remove_PlaybackInfoChanged(tokInfo); } catch { }
            try { if (tokProps != 0) w.remove_MediaPropertiesChanged(tokProps); } catch { }
            tokInfo = tokProps = 0;
            try { Marshal.ReleaseComObject(w); } catch { }
        }

        /// <summary>Для проверки: обработчик событий, как его вызвала бы Windows.</summary>
        internal static void TestInvoke() => ((IInfoHandler)handler).Invoke(IntPtr.Zero, IntPtr.Zero);

        /// <summary>
        /// GUID обработчиков событий — это GUID параметризованных интерфейсов WinRT (TypedEventHandler с нужными типами); их нет
        /// в заголовках, Windows считает их из подписи. Проверка: те же значения из подписи (SHA-1, как у Windows).
        /// </summary>
        internal static bool IidsOk()
        {
            const string Teh = "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};";
            const string Ses = "rc(Windows.Media.Control.GlobalSystemMediaTransportControlsSession;{7148c835-9b14-5ae2-ab85-dc9b1c14e1a8});";
            const string Mgr = "rc(Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;{cace8eac-e86e-504a-ab31-5ff8ff1bce49});";
            return Piid(Teh + Ses + "rc(Windows.Media.Control.PlaybackInfoChangedEventArgs;{786756c2-bc0d-50a5-8807-054291fef139}))") == typeof(IInfoHandler).GUID
                && Piid(Teh + Ses + "rc(Windows.Media.Control.MediaPropertiesChangedEventArgs;{7d3741cb-adf0-5cef-91ba-cfabcdd77678}))") == typeof(IPropsHandler).GUID
                && Piid(Teh + Mgr + "rc(Windows.Media.Control.CurrentSessionChangedEventArgs;{6969cb39-0bfa-5fe0-8d73-09cc5e5408e1}))") == typeof(ICurrentHandler).GUID
                && Piid("pinterface({faa585ea-6214-4217-afda-7f46de5869b3};string)") == new Guid("e2fcc7c1-3bfc-5a0b-b2b0-72e769d1cb7e");    // IIterable<String> — известный
        }

        /// <summary>GUID параметризованного интерфейса WinRT по подписи: SHA-1 от пространства 11f47ad5-… и подписи, версия 5.</summary>
        internal static Guid Piid(string signature)
        {
            byte[] ns = { 0x11, 0xf4, 0x7a, 0xd5, 0x7b, 0x73, 0x42, 0xc0, 0xab, 0xae, 0x87, 0x8b, 0x1e, 0x16, 0xad, 0xee };
            var data = ns.Concat(System.Text.Encoding.UTF8.GetBytes(signature)).ToArray();
            var h = System.Security.Cryptography.SHA1.HashData(data);
            h[6] = (byte)((h[6] & 0x0f) | 0x50);
            h[8] = (byte)((h[8] & 0x3f) | 0x80);
            return new Guid(Convert.ToHexString(h, 0, 16));
        }

        private static IManager Manager()
        {
            if (manager != null) return manager;
            managerHooked = false;
            IntPtr cls = HString(ManagerClass);
            try
            {
                var iid = typeof(IManagerStatics).GUID;
                Hr(RoGetActivationFactory(cls, ref iid, out IntPtr f));
                var statics = Take<IManagerStatics>(f);
                try
                {
                    Hr(statics.RequestAsync(out IntPtr op));
                    manager = Take<IManager>(Await(op));
                    HookManager(manager);
                    return manager;
                }
                finally { Marshal.ReleaseComObject(statics); }
            }
            finally { WindowsDeleteString(cls); }
        }

        private static ISession Current()
        {
            var m = Manager();
            Hr(m.GetCurrentSession(out IntPtr s));
            return s == IntPtr.Zero ? null : Take<ISession>(s);
        }

        private static Snap ReadNow()
        {
            var s = Current();
            if (s == null) { Unwatch(); return null; }
            Watch(s);
            object props = null, tl = null, pi = null, ctl = null;
            try
            {
                Hr(s.get_SourceAppUserModelId(out IntPtr app));
                string appId = Str(app);
                string title = "", artist = "", album = "";
                Hr(s.TryGetMediaPropertiesAsync(out IntPtr op));
                var p = Take<IMediaProperties>(Await(op));
                props = p;
                if (p.get_Title(out IntPtr h1) == 0) title = Str(h1);
                if (p.get_Artist(out IntPtr h2) == 0) artist = Str(h2);
                if (p.get_AlbumTitle(out IntPtr h3) == 0) album = Str(h3);
                if (artist.Length == 0 && p.get_AlbumArtist(out IntPtr h4) == 0) artist = Str(h4);
                Hr(s.GetPlaybackInfo(out IntPtr pip));
                var info = Take<IPlaybackInfo>(pip);
                pi = info;
                info.get_PlaybackStatus(out int status);
                bool cp = false, cpa = false, cpr = false, cn = false, cs = false, ct = false;
                if (info.get_Controls(out IntPtr cptr) == 0 && cptr != IntPtr.Zero)
                {
                    var c = Take<IControls>(cptr);
                    ctl = c;
                    c.get_IsPlayEnabled(out byte b1); c.get_IsPauseEnabled(out byte b2); c.get_IsNextEnabled(out byte b3);
                    c.get_IsPreviousEnabled(out byte b4); c.get_IsPlayPauseToggleEnabled(out byte b5); c.get_IsPlaybackPositionEnabled(out byte b6);
                    cp = b1 != 0 || b5 != 0; cpa = b2 != 0 || b5 != 0; cn = b3 != 0; cpr = b4 != 0; cs = b6 != 0; ct = b5 != 0;
                }
                Hr(s.GetTimelineProperties(out IntPtr tlp));
                var timeline = Take<ITimeline>(tlp);
                tl = timeline;
                timeline.get_StartTime(out long start); timeline.get_EndTime(out long end); timeline.get_Position(out long pos);
                timeline.get_LastUpdatedTime(out long updated);
                long posMs = (pos - start) / 10_000, durMs = Math.Max(0, (end - start) / 10_000);
                // Позиция — на момент LastUpdatedTime: играет — прибавляем, сколько прошло (не дальше конца).
                if (status == 4 && updated > 0)
                {
                    long ago = (DateTime.UtcNow.ToFileTimeUtc() - updated) / 10_000;
                    if (ago is > 0 and < 6 * 3600_000) posMs += ago;
                }
                if (durMs > 0) posMs = Math.Clamp(posMs, 0, durMs);
                return new Snap(appId, title, artist, album, status, Math.Max(0, posMs), durMs, cp, cpa, cpr, cn, cs && durMs > 0);
            }
            finally
            {
                foreach (var o in new[] { props, tl, pi, ctl }) if (o != null) Marshal.ReleaseComObject(o);
                Marshal.ReleaseComObject(s);
            }
        }

        private static byte[] CoverNow()
        {
            var s = Current();
            if (s == null) return null;
            object props = null, sref = null, stream = null;
            IntPtr raw = IntPtr.Zero, ist = IntPtr.Zero;
            try
            {
                Hr(s.TryGetMediaPropertiesAsync(out IntPtr op));
                var p = Take<IMediaProperties>(Await(op));
                props = p;
                if (p.get_Thumbnail(out IntPtr th) != 0 || th == IntPtr.Zero) return null;
                var r = Take<IStreamReference>(th);
                sref = r;
                Hr(r.OpenReadAsync(out IntPtr op2));
                raw = Await(op2);
                var iid = new Guid("0000000c-0000-0000-C000-000000000046");
                Hr(CreateStreamOverRandomAccessStream(raw, ref iid, out ist));
                var cs = (System.Runtime.InteropServices.ComTypes.IStream)Marshal.GetObjectForIUnknown(ist);
                stream = cs;
                using var ms = new MemoryStream();
                var buf = new byte[64 * 1024];
                IntPtr got = Marshal.AllocHGlobal(4);
                try
                {
                    while (ms.Length < 4 * 1024 * 1024)
                    {
                        cs.Read(buf, buf.Length, got);
                        int k = Marshal.ReadInt32(got);
                        if (k <= 0) break;
                        ms.Write(buf, 0, k);
                    }
                }
                finally { Marshal.FreeHGlobal(got); }
                return ms.Length > 0 ? ms.ToArray() : null;
            }
            finally
            {
                foreach (var o in new[] { props, sref, stream }) if (o != null) Marshal.ReleaseComObject(o);
                if (ist != IntPtr.Zero) Marshal.Release(ist);
                if (raw != IntPtr.Zero) Marshal.Release(raw);
                Marshal.ReleaseComObject(s);
            }
        }

        private static Ctl ControlNow(string act, long ms)
        {
            ISession s;
            try { s = Current(); }
            catch { Reset(); return Ctl.NoPlayer; }          // GSMTC не создаётся — медиаклавиши
            if (s == null) return Ctl.NoPlayer;
            try
            {
                IntPtr op;
                int hr = act switch
                {
                    "toggle" => s.TryTogglePlayPauseAsync(out op),
                    "play" => s.TryPlayAsync(out op),
                    "pause" => s.TryPauseAsync(out op),
                    "next" => s.TrySkipNextAsync(out op),
                    "prev" => s.TrySkipPreviousAsync(out op),
                    "seek" => s.TryChangePlaybackPositionAsync(ms * 10_000, out op),
                    _ => throw new ArgumentException(act),
                };
                Hr(hr);
                return AwaitBool(op) ? Ctl.Done : Ctl.Failed;
            }
            finally { Marshal.ReleaseComObject(s); }
        }

        // ── асинхронные операции: IAsyncInfo.Status, затем GetResults (место 8 в таблице IAsyncOperation<T>)
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ResultsPtr(IntPtr self, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ResultsBool(IntPtr self, out byte result);

        private static void Done(IntPtr op)
        {
            var info = (IAsyncInfo)Marshal.GetObjectForIUnknown(op);
            try
            {
                long until = Environment.TickCount64 + WaitMs;
                while (true)
                {
                    Hr(info.get_Status(out int st));
                    if (st == 1) return;
                    if (st is 2 or 3) { info.get_ErrorCode(out int err); throw new COMException("GSMTC: операция не удалась", err); }
                    if (Environment.TickCount64 > until) { info.Cancel(); throw new TimeoutException("GSMTC"); }
                    Thread.Sleep(5);
                }
            }
            finally { Marshal.ReleaseComObject(info); }
        }

        private static IntPtr Await(IntPtr op)
        {
            try
            {
                Done(op);
                var f = Marshal.GetDelegateForFunctionPointer<ResultsPtr>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(op), 8 * IntPtr.Size));
                Hr(f(op, out IntPtr r));
                if (r == IntPtr.Zero) throw new COMException("GSMTC: пустой ответ");
                return r;
            }
            finally { Marshal.Release(op); }
        }

        private static bool AwaitBool(IntPtr op)
        {
            try
            {
                Done(op);
                var f = Marshal.GetDelegateForFunctionPointer<ResultsBool>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(op), 8 * IntPtr.Size));
                Hr(f(op, out byte r));
                return r != 0;
            }
            finally { Marshal.Release(op); }
        }

        /// <summary>Указатель → объект с нужным интерфейсом (свой счётчик ссылок отдаём RCW).</summary>
        private static T Take<T>(IntPtr p) where T : class
        {
            try { return (T)Marshal.GetObjectForIUnknown(p); }
            finally { Marshal.Release(p); }
        }

        private static void Hr(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        private static IntPtr HString(string s) { Hr(WindowsCreateString(s, (uint)s.Length, out IntPtr h)); return h; }

        private static string Str(IntPtr h)
        {
            if (h == IntPtr.Zero) return "";
            try { IntPtr p = WindowsGetStringRawBuffer(h, out uint len); return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p, (int)len); }
            finally { WindowsDeleteString(h); }
        }

        [DllImport("combase.dll")] private static extern int RoInitialize(int type);
        [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, uint len, out IntPtr h);
        [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr h);
        [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr h, out uint len);
        [DllImport("shcore.dll")] private static extern int CreateStreamOverRandomAccessStream(IntPtr stream, ref Guid iid, out IntPtr result);

        // Первые три метода — IInspectable (GetIids, GetRuntimeClassName, GetTrustLevel): только места в таблице, не вызываются.
        [ComImport, Guid("00000036-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAsyncInfo
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int get_Id(out uint id);
            [PreserveSig] int get_Status(out int status);
            [PreserveSig] int get_ErrorCode(out int hr);
            [PreserveSig] int Cancel();
            [PreserveSig] int Close();
        }

        [ComImport, Guid("2050c4ee-11a0-57de-aed7-c97c70338245"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IManagerStatics
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int RequestAsync(out IntPtr op);
        }

        [ComImport, Guid("cace8eac-e86e-504a-ab31-5ff8ff1bce49"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IManager
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int GetCurrentSession(out IntPtr session);
            [PreserveSig] int GetSessions(out IntPtr sessions);
            [PreserveSig] int add_CurrentSessionChanged(ICurrentHandler handler, out long token);
            [PreserveSig] int remove_CurrentSessionChanged(long token);
        }

        [ComImport, Guid("7148c835-9b14-5ae2-ab85-dc9b1c14e1a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISession
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int get_SourceAppUserModelId(out IntPtr value);
            [PreserveSig] int TryGetMediaPropertiesAsync(out IntPtr op);
            [PreserveSig] int GetTimelineProperties(out IntPtr value);
            [PreserveSig] int GetPlaybackInfo(out IntPtr value);
            [PreserveSig] int TryPlayAsync(out IntPtr op);
            [PreserveSig] int TryPauseAsync(out IntPtr op);
            [PreserveSig] int TryStopAsync(out IntPtr op);
            [PreserveSig] int TryRecordAsync(out IntPtr op);
            [PreserveSig] int TryFastForwardAsync(out IntPtr op);
            [PreserveSig] int TryRewindAsync(out IntPtr op);
            [PreserveSig] int TrySkipNextAsync(out IntPtr op);
            [PreserveSig] int TrySkipPreviousAsync(out IntPtr op);
            [PreserveSig] int TryChangeChannelUpAsync(out IntPtr op);
            [PreserveSig] int TryChangeChannelDownAsync(out IntPtr op);
            [PreserveSig] int TryTogglePlayPauseAsync(out IntPtr op);
            [PreserveSig] int TryChangeAutoRepeatModeAsync(int mode, out IntPtr op);
            [PreserveSig] int TryChangePlaybackRateAsync(double rate, out IntPtr op);
            [PreserveSig] int TryChangeShuffleActiveAsync(byte on, out IntPtr op);
            [PreserveSig] int TryChangePlaybackPositionAsync(long position, out IntPtr op);
            [PreserveSig] int add_TimelinePropertiesChanged(IntPtr handler, out long token);
            [PreserveSig] int remove_TimelinePropertiesChanged(long token);
            [PreserveSig] int add_PlaybackInfoChanged(IInfoHandler handler, out long token);
            [PreserveSig] int remove_PlaybackInfoChanged(long token);
            [PreserveSig] int add_MediaPropertiesChanged(IPropsHandler handler, out long token);
            [PreserveSig] int remove_MediaPropertiesChanged(long token);
        }

        // Обработчики событий WinRT — делегаты (IUnknown + Invoke). GUID — параметризованные TypedEventHandler (см. IidsOk).
        [ComImport, Guid("2bdf1426-d41f-5896-897f-efc0b0fa7392"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IInfoHandler { [PreserveSig] int Invoke(IntPtr sender, IntPtr args); }

        [ComImport, Guid("0f2ce2b7-afa7-5ed0-8cb6-8c40cf9b3a5f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropsHandler { [PreserveSig] int Invoke(IntPtr sender, IntPtr args); }

        [ComImport, Guid("228bd0ed-1fa2-5e9b-a6ec-42566173103b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICurrentHandler { [PreserveSig] int Invoke(IntPtr sender, IntPtr args); }

        /// <summary>Один обработчик на все события: только отметить перемену (из потока Windows ничего не читаем — нельзя ждать GSMTC внутри его же события).</summary>
        [ComVisible(true)]
        private sealed class Events : IInfoHandler, IPropsHandler, ICurrentHandler
        {
            public int Invoke(IntPtr sender, IntPtr args)
            {
                try { ThreadPool.QueueUserWorkItem(_ => Signal()); } catch { }
                return 0;
            }
        }

        [ComImport, Guid("68856cf6-adb4-54b2-ac16-05837907acb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMediaProperties
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int get_Title(out IntPtr value);
            [PreserveSig] int get_Subtitle(out IntPtr value);
            [PreserveSig] int get_AlbumArtist(out IntPtr value);
            [PreserveSig] int get_Artist(out IntPtr value);
            [PreserveSig] int get_AlbumTitle(out IntPtr value);
            [PreserveSig] int get_TrackNumber(out int value);
            [PreserveSig] int get_Genres(out IntPtr value);
            [PreserveSig] int get_AlbumTrackCount(out int value);
            [PreserveSig] int get_PlaybackType(out IntPtr value);
            [PreserveSig] int get_Thumbnail(out IntPtr value);
        }

        [ComImport, Guid("94b4b6cf-e8ba-51ad-87a7-c10ade106127"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPlaybackInfo
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int get_Controls(out IntPtr value);
            [PreserveSig] int get_PlaybackStatus(out int value);
        }

        [ComImport, Guid("6501a3e6-bc7a-503a-bb1b-68f158f3fb03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IControls
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int get_IsPlayEnabled(out byte v);
            [PreserveSig] int get_IsPauseEnabled(out byte v);
            [PreserveSig] int get_IsStopEnabled(out byte v);
            [PreserveSig] int get_IsRecordEnabled(out byte v);
            [PreserveSig] int get_IsFastForwardEnabled(out byte v);
            [PreserveSig] int get_IsRewindEnabled(out byte v);
            [PreserveSig] int get_IsNextEnabled(out byte v);
            [PreserveSig] int get_IsPreviousEnabled(out byte v);
            [PreserveSig] int get_IsChannelUpEnabled(out byte v);
            [PreserveSig] int get_IsChannelDownEnabled(out byte v);
            [PreserveSig] int get_IsPlayPauseToggleEnabled(out byte v);
            [PreserveSig] int get_IsShuffleEnabled(out byte v);
            [PreserveSig] int get_IsRepeatEnabled(out byte v);
            [PreserveSig] int get_IsPlaybackRateEnabled(out byte v);
            [PreserveSig] int get_IsPlaybackPositionEnabled(out byte v);
        }

        [ComImport, Guid("ede34136-6f25-588d-8ecf-ea5b6735aaa5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITimeline
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int get_StartTime(out long v);
            [PreserveSig] int get_EndTime(out long v);
            [PreserveSig] int get_MinSeekTime(out long v);
            [PreserveSig] int get_MaxSeekTime(out long v);
            [PreserveSig] int get_Position(out long v);
            [PreserveSig] int get_LastUpdatedTime(out long v);
        }

        [ComImport, Guid("33ee3134-1dd6-4e3a-8067-d1c162e8642b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IStreamReference
        {
            void I0(); void I1(); void I2();
            [PreserveSig] int OpenReadAsync(out IntPtr op);
        }
    }
}
