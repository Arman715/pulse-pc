using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Служебные режимы для проверки разделов вкладки «Система» без окна программы:
///   PulsePC.exe --render-panel &lt;Класс&gt; &lt;файл.png&gt; [--admin] [--width 780] [--wait 4]
///       создаёт PulsePC.Panels.&lt;Класс&gt;, вызывает Attach и Shown, ждёт фоновую загрузку и сохраняет снимок;
///   PulsePC.exe --feature-test &lt;Класс&gt; &lt;файл.txt&gt;
///       вызывает статический метод string SelfTest() класса PulsePC.Services.&lt;Класс&gt; и записывает результат.
/// Ни один из режимов ничего не меняет в системе.
/// </summary>
public static class PanelHarness
{
    public static bool TryRun(string[] args)
    {
        int t = Array.IndexOf(args, "--feature-test");
        if (t >= 0)
        {
            if (t + 2 < args.Length) FeatureTest(args[t + 1], args[t + 2]);
            else Usage("--feature-test <Класс> <файл.txt>");
            return true;
        }

        // Проба — только при PULSEPC_PROBE=1: без переменной ключ ничего не делает (программа просто закрывается).
        int pr = Array.IndexOf(args, "--panel-probe-server");
        if (pr >= 0)
        {
            if (Environment.GetEnvironmentVariable("PULSEPC_PROBE") == "1" && pr + 2 < args.Length)
                ProbeServer(Number(args, "--panel-probe-server", 120), args[pr + 2], args.Contains("--audio"));
            return true;
        }

        int r = Array.IndexOf(args, "--render-panel");
        if (r < 0) return false;
        if (r + 2 >= args.Length) { Usage("--render-panel <Класс> <файл.png>"); return true; }
        try { Render(args[r + 1], args[r + 2], args.Contains("--admin"), Number(args, "--width", 780), Number(args, "--wait", 4)); }
        catch (Exception ex) { File.WriteAllText(args[r + 2] + ".error.txt", ex.ToString()); }
        return true;
    }

    /// <summary>
    /// Проба пишет журнал и данные (список программ со звуком и т. п.) в папку «&lt;файл пробы&gt;.data», а не в настоящую
    /// папку программы: PULSEPC_DATA для этого процесса. Заданная заранее PULSEPC_DATA не меняется.
    /// </summary>
    internal static void IsolateProbeData(string[] args)
    {
        try
        {
            int pr = Array.IndexOf(args, "--panel-probe-server");
            if (pr < 0 || Environment.GetEnvironmentVariable("PULSEPC_PROBE") != "1" || Environment.GetEnvironmentVariable("PULSEPC_DATA") is { Length: > 0 }) return;
            string dir = pr + 2 < args.Length ? Path.GetFullPath(args[pr + 2]) + ".data" : Path.Combine(Path.GetTempPath(), "PulsePC-probe-data-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("PULSEPC_DATA", dir);
        }
        catch { }
    }

    /// <summary>Ключ есть, а аргументов не хватает: подсказка в stderr и выход — обычный запуск программы не начинается.</summary>
    private static void Usage(string form)
    {
        try { Console.Error.WriteLine("Использование: PulsePC.exe " + form); } catch { }
    }

    private static int Number(string[] args, string name, int fallback)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int v) ? v : fallback;
    }

    /// <summary>
    /// --panel-probe-server &lt;секунд&gt; &lt;файл.json&gt;: проверочный сервер на 127.0.0.1 для внешнего клиента (tools\wsprobe.ps1).
    /// Работает только с переменной окружения PULSEPC_PROBE=1 (без неё ключ ничего не делает).
    /// Папка телефонов и раскладок — временная, настройки и настоящие телефоны не трогаются; показания игры подставные.
    /// Список программ — выдуманный (PanelWeb.SampleApps), звук — заглушка (PanelWeb.SampleAudio): настоящий компьютер не читается.
    /// С ключом --audio вместо заглушки — AudioWorker с настоящим Core Audio (только чтение).
    /// Тестовые страницы /{ключ}/p/test/&lt;файл&gt; — с диска: --web &lt;папка Web\panel&gt; (по умолчанию Web\panel в текущей папке),
    /// только если в ней есть test. В программу они не встроены и вне пробы не отдаются.
    /// В файл пишется порт, ключ адреса, ключ тестового телефона и адрес страницы; через заданное время сервер закрывается
    /// и рядом появляется файл «.done».
    /// </summary>
    private static void ProbeServer(int seconds, string file, bool audio)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-probe-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        IDisposable server = null;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            string token = PanelSocket.TestPhone("Проба");
            probeToken = token; probeDevice = Remote.Devices().Single().Id; probeGame = "Deadlock";
            Remote.SetRights(probeDevice, (int)PanelRight.Sound);
            var started = DateTime.UtcNow;
            PanelHub.LiveSource = () => new LiveData
            {
                Recording = true, Game = probeGame, SessionSeconds = (int)(DateTime.UtcNow - started).TotalSeconds, Fps = 140 + (int)(DateTime.UtcNow - started).TotalSeconds % 10,
                CpuLoad = 40, GpuLoad = 90, VramUsedGb = 5.4, RamFreeGb = 3.1, RamTotalGb = 15.8, PingMs = 14,
            };
            var args = Environment.GetCommandLineArgs();
            int w = Array.IndexOf(args, "--web");
            string web = w >= 0 && w + 1 < args.Length ? args[w + 1] : Path.Combine(Environment.CurrentDirectory, "Web", "panel");
            string testDir = Path.Combine(Path.GetFullPath(web), "test");
            PanelWeb.TestRoot = Directory.Exists(testDir) ? testDir : null;
            PanelWeb.ProbeAction = ProbeAction;
            const string key = "probekey2345";
            // Нажатия кнопок в пробе ничего не выполняют (сон, выключение, программы, клавиши — только запись в DryRun).
            RemoteActions.DryRun = new List<string>();
            // Значки — выдуманные (цветной квадрат), компьютер не читается; do/icons-404 — все значки отвечают 404.
            probeIcon = SamplePng();
            Remote.TestIcon = id => { iconHits.AddOrUpdate(id, 1, (_, n) => n + 1); return iconsOk ? probeIcon : null; };
            // Звук без --audio — заглушка: два вывода, два микрофона и пять выдуманных программ (сеансы с несуществующими PID:
            // имя берётся из таблицы, процессы компьютера не открываются), уровень микрофона — волна (do/quiet — тишина).
            if (!audio)
            {
                AudioWorker.Lookup = _ => (null, null);
                AudioWorker.NameOf = pid => ProbeApps.TryGetValue(pid, out var n) ? n : null;
                AudioEngine.QuietMs = 800;
            }
            // План 5а: тачпад — подставной ввод (настоящий SendInput не вызывается), диспетчер — выдуманный список и подставные
            // «закрыть / завершить» (настоящие процессы не трогаются), файлы — временная папка пробы, буфер — подставной.
            PanelInput.Sink = probeInput;
            PanelInput.KeysGuard = () => probeGuard; PanelInput.PointerGuard = () => null;       // окна не читаются; do/guard-keys — «окно администратора»
            PanelTasks.SelfSession = () => 1;
            PanelTasks.Source = ProbeProcs;
            PanelTasks.SystemSource = () => (41.0, 14_200_000_000, 32_000_000_000);
            PanelTasks.CloseWindows = (pids, img) => { lock (probeClosed) probeClosed.Add(img); return img == "discord.exe" ? 0 : pids.Count; };
            PanelTasks.Terminate = p => { lock (probeKilled) probeKilled.Add(p.Pid); return null; };
            PanelTasks.StillSame = _ => true;          // выдуманные номера — настоящие процессы не открываются
            PanelFiles.TestFolder = Path.Combine(dir, "phone-files");
            probeFilesDir = dir;
            PanelClip.TestRead = () => probeClip;
            PanelClip.TestWrite = t => probeClip = t;
            // План 5б: OBS — подставной сервер obs-websocket v5 (без пароля), «Сейчас играет» — выдуманный плеер (управление
            // и медиаклавиши только записываются), погода — подставные ответы Open-Meteo (сеть не трогается), настройки — в памяти.
            probeObs = new ObsFake();
            Obs.TestEndpoint = () => ("127.0.0.1", probeObs?.Port ?? 1, "");
            PanelMedia.Source = () => probeNowBroken ? throw new System.Runtime.InteropServices.COMException("GSMTC (проба)", unchecked((int)0x80040154)) : ProbeNow();
            PanelMedia.CoverSource = () => probeNowOn ? probeIcon : null;
            PanelMedia.Control = (act, ms) => { if (probeNowBroken) throw new System.Runtime.InteropServices.COMException("GSMTC (проба)", unchecked((int)0x80040154)); lock (probeActs) probeActs.Add(act + (act == "seek" ? ":" + ms : "")); ProbeControl(act, ms); return probeNowOn ? PanelMedia.Ctl.Done : PanelMedia.Ctl.NoPlayer; };
            PanelMedia.MediaKey = vk => { lock (probeActs) probeActs.Add("key:" + vk.ToString("X")); };
            PanelWeather.TestSettings = new AppSettings();
            PanelWeather.Http = (u, _) => { lock (probeUrls) probeUrls.Add(u); return probeWxFail ? Task.FromException<string>(new System.Net.Http.HttpRequestException("нет сети")) : Task.FromResult(u.Contains("geocoding") ? PanelWeather.SampleSearch : PanelWeather.SampleForecast); };
            PanelWeather.SetCity(new PanelWeather.Place("Казань", "Татарстан", "Россия", 55.7887, 49.1221));
            // --audio: поток звука с НАСТОЯЩИМ Core Audio (как в программе). Проба только читает: состояние и уровни, без Set/Mute/вывода/«Слушать».
            server = PhoneServer.TestServer(key, out int port, ProbeSources(), audio ? null : PanelWeb.SampleAudio(b =>
            {
                b.AddSession("o1", "s1", 90001, 0.85f); b.AddSession("o1", "s2", 90002, 0.6f); b.AddSession("o1", "s3", 90003, 0.35f);
                b.AddSession("o1", "s4", 90004, 0.2f); b.AddSession("o1", "s5", 90005, 0.5f);
                // Открытый Telegram без звука (строка «silent») и Discord, который пишет с микрофона «для связи» (users).
                b.AddProcess(90002, "Discord"); b.AddProcess(90006, "Telegram"); b.AddProcess(90007, "Telegram");
                b.AddSession("m2", "c1", 90002, 1f);
                b.PeakSource = () => probeQuiet ? 0f : (float)(0.45 + 0.3 * Math.Sin(Environment.TickCount64 / 160.0));
            }));
            if (audio) AudioWorker.Start();
            // --audio-loud: уровень рассылается на каждом окне (как при непрерывной речи); --audio-game: как во время игры.
            AudioEngine.LoudProbe = audio && args.Contains("--audio-loud");
            if (audio && args.Contains("--audio-game")) AudioEngine.InGameSource = () => true;
            // --adb: кабель как в программе — найденный adb (ANDROID_SDK_ROOT, PATH…), проброс tcp:8765 на порт пробы.
            probePort = port;
            int tlsPort = PhoneServer.TestTlsPort(server);
            probeTls = tlsPort;
            if (args.Contains("--adb")) AdbBridge.StartForProbe(port, tlsPort);
            File.WriteAllText(file, JsonSerializer.Serialize(new { port, key, token, url = $"http://127.0.0.1:{port}/{key}/", test = PanelWeb.TestRoot,
                tlsPort, fp = PanelTls.Fingerprint, link = PhoneSection.AppLink($"http://10.0.2.2:{port}/{key}/", tlsPort, PanelTls.Fingerprint) }));
            Thread.Sleep(seconds * 1000);
            if (audio) File.WriteAllText(file + ".audio.txt", AudioWorker.Profile());
        }
        catch (Exception ex) { File.WriteAllText(file + ".error.txt", ex.ToString()); }
        finally
        {
            try { AdbBridge.StopForProbe(); } catch { }
            try { server?.Dispose(); } catch { }
            try { probeObs?.Dispose(); } catch { }
            PanelWeb.TestRoot = null;
            PanelWeb.ProbeAction = null;
            Remote.TestIcon = null;
            File.WriteAllText(file + ".done", "ok");
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Список программ пробы: выдуманный (PanelWeb.SampleApps) и игра «Елка» — поиск «ёлка» страницы правки (ё = е).</summary>
    private static AppCatalog.Sources ProbeSources()
    {
        var src = PanelWeb.SampleApps();
        var games = src.Games;
        src.Games = () => games().Append(new GameEntry { Title = "Елка", Target = "steam://rungameid/1" });
        return src;
    }

    private static readonly PanelInput.Recorder probeInput = new();
    private static volatile string probeGuard;
    private static readonly List<string> probeClosed = new();
    private static readonly HashSet<int> probeKilled = new();
    private static readonly long probeT0 = Environment.TickCount64;
    private static volatile string probeClip = "connect 185.25.182.77:27015; password vechernyaya", probeFilesDir;

    /// <summary>Выдуманные процессы пробы: время процессора растёт по своей доле, завершённые (подставным завершателем) пропадают.</summary>
    private static List<PanelTasks.Proc> ProbeProcs()
    {
        long t = (Environment.TickCount64 - probeT0) * 10_000L * Environment.ProcessorCount;
        PanelTasks.Proc P(int pid, string img, double share, long mem, int session = 1) => new(pid, img, session, (long)(t * share), mem, 1000 + pid);
        var list = new List<PanelTasks.Proc>
        {
            P(4, "System", 0.01, 0, 0), P(700, "svchost.exe", 0.02, 50_000_000), P(1100, "cs2.exe", 0.18, 2_600_000_000), P(1300, "obs64.exe", 0.06, 600_000_000),
            P(1400, "Discord.exe", 0.03, 400_000_000), P(1500, "steam.exe", 0.01, 400_000_000), P(1600, "Spotify.exe", 0.008, 300_000_000),
            P(Environment.ProcessId, "PulsePC.exe", 0.003, 90_000_000), P(3000, "explorer.exe", 0.005, 120_000_000),
        };
        for (int i = 0; i < 14; i++) list.Add(P(1201 + i, "chrome.exe", 0.0065, 220_000_000));
        lock (probeKilled) list.RemoveAll(p => probeKilled.Contains(p.Pid));
        return list;
    }

    // ── План 5б: подставные OBS, плеер и погода
    private static ObsFake probeObs;
    private static readonly List<string> probeActs = new(), probeUrls = new();
    private static volatile bool probeNowOn = true, probeNowPlay = true, probeWxFail, probeNowBroken;
    private static string probeTitle = "Танцевать";
    private static long probePos = 102_000, probePosAt = Environment.TickCount64;

    /// <summary>Выдуманный плеер пробы: Spotify, позиция идёт, пока «играет».</summary>
    private static PanelMedia.Snap ProbeNow()
    {
        if (!probeNowOn) return null;
        long pos = probePos + (probeNowPlay ? Environment.TickCount64 - probePosAt : 0);
        return new PanelMedia.Snap("Spotify.exe", probeTitle, "Молчат Дома", "Этажи", probeNowPlay ? 4 : 5, Math.Min(pos, 195_000), 195_000, !probeNowPlay, probeNowPlay, true, true, true);
    }

    private static void ProbeControl(string act, long ms)
    {
        long now = Environment.TickCount64;
        long pos = probePos + (probeNowPlay ? now - probePosAt : 0);
        switch (act)
        {
            case "toggle": probePos = pos; probePosAt = now; probeNowPlay = !probeNowPlay; break;
            case "play": probePos = pos; probePosAt = now; probeNowPlay = true; break;
            case "pause": probePos = pos; probePosAt = now; probeNowPlay = false; break;
            case "next": probeTitle = probeTitle == "Танцевать" ? "Судно (Борис Рыжий)" : "Танцевать"; probePos = 0; probePosAt = now; break;
            case "prev": probePos = 0; probePosAt = now; break;
            case "seek": probePos = ms; probePosAt = now; break;
        }
    }

    /// <summary>do/demo5b: страницы «Стрим» (плитки OBS всех размеров), «Работа» (часы, погода, «Сейчас играет») и «Ещё» в начало раскладки.</summary>
    private static object ProbeDemo5b()
    {
        var pages = new[]
        {
            new PanelPage { Id = "p5s", Title = "Стрим", Portrait =
            {
                ProbeTile("live", "obs.live", 0, 0, 2, 1), ProbeTile("rec", "obs.rec", 2, 0),
                ProbeTile("scn", "obs.scenes", 0, 1, 3, 1), ProbeTile("aud", "obs.audio", 0, 2, 3, 2),
                ProbeTile("live1", "obs.live", 0, 4), ProbeTile("scn2", "obs.scenes", 1, 4, 2, 2),
            } },
            new PanelPage { Id = "p5w", Title = "Работа", Portrait =
            {
                ProbeTile("clk", "clock", 0, 0, 2, 1), ProbeTile("wx", "weather", 2, 0),
                ProbeTile("now", "now", 0, 1, 3, 2), ProbeTile("now21", "now", 0, 3, 2, 1), ProbeTile("clk1", "clock", 2, 3),
                ProbeTile("now31", "now", 0, 4, 3, 1), ProbeTile("wx2", "weather", 0, 5, 2, 1),
            } },
            new PanelPage { Id = "p5x", Title = "Ещё", Portrait = { ProbeTile("now22", "now", 0, 0, 2, 2), ProbeTile("rec2", "obs.rec", 2, 0), ProbeTile("aud3", "obs.audio", 0, 2, 2, 2) } },
        };
        var errors = new List<string>();
        int k = 0;
        foreach (var pg in pages)
        {
            var cur = PanelLayouts.Load(probeDevice);
            if (cur.Pages.Any(p => p.Id == pg.Id)) { k++; continue; }
            var r = PanelLayouts.Apply(probeDevice, cur.Rev, new PanelOp { Op = "page.add", PageData = pg, Index = k++ });
            if (!r.Ok) errors.Add(pg.Id + ": " + r.Error + " " + string.Join("; ", r.TileErrors?.Select(e => e.Key + "=" + e.Value) ?? Array.Empty<string>()));
        }
        return new { ok = errors.Count == 0, errors, pages = PanelLayouts.Load(probeDevice).Pages.Select(p => p.Id) };
    }

    private static volatile string probeToken, probeDevice, probeGame = "Deadlock";
    private static int probePort, probeTls;
    private static volatile bool iconsOk = true, probeQuiet;
    private static byte[] probeIcon;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> iconHits = new();
    private static readonly Dictionary<int, string> ProbeApps = new() { [90001] = "CS2", [90002] = "Discord", [90003] = "Spotify", [90004] = "Chrome", [90005] = "OBS", [90006] = "Telegram", [90007] = "Telegram" };

    /// <summary>Значок пробы: 64×64, охра со светлой серединой (PNG).</summary>
    private static byte[] SamplePng()
    {
        const int n = 64;
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int i = (y * n + x) * 4;
                bool mid = x is > 18 and < 46 && y is > 18 and < 46;
                px[i] = (byte)(mid ? 0xD7 : 0x47); px[i + 1] = (byte)(mid ? 0xE7 : 0xA8); px[i + 2] = (byte)(mid ? 0xEE : 0xE6); px[i + 3] = 255;
            }
        var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, px, n * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static PanelTile ProbeTile(string id, string type, int x, int y, int w = 1, int h = 1, RemoteDo d = null, params (string, string)[] opt)
    {
        var t = new PanelTile { Id = id, Type = type, X = x, Y = y, W = w, H = h, Do = d };
        foreach (var (k, v) in opt) t.Opt[k] = v;
        return t;
    }

    /// <summary>
    /// do/demo: страницы «Тест», «Тест 2» и папка «Офис» в раскладке «Пробы» — кнопки всех видов, громкость всех размеров,
    /// микрофон, вывод (как каталог плитки.html). Повторный вызов ничего не меняет.
    /// </summary>
    private static object ProbeDemo()
    {
        var apps = AppCatalog.All();
        string tg = apps.FirstOrDefault(e => e.Name.Contains("Telegram"))?.Id ?? apps.FirstOrDefault()?.Id ?? "";
        string obs = apps.FirstOrDefault(e => e.Name.Contains("OBS"))?.Id ?? tg;
        RemoteDo App(string id) => new() { Kind = "app", App = id };
        RemoteDo Keys(params string[] k) => new() { Kind = "keys", Keys = k.ToList() };
        var pages = new[]
        {
            new PanelPage { Id = "box", Title = "Офис", Portrait =
            {
                ProbeTile("b1", "button", 0, 0, d: App(tg), opt: ("label", "Telegram")), ProbeTile("b2", "button", 1, 0, d: App(obs), opt: ("label", "OBS")),
                ProbeTile("b3", "button", 2, 0, d: new RemoteDo { Kind = "url", Url = "https://www.faceit.com" }, opt: ("label", "FACEIT")),
                ProbeTile("b4", "button", 0, 1, d: Keys("win", "shift", "s"), opt: ("label", "Снимок")),
            } },
            new PanelPage { Id = "demo", Title = "Тест", Portrait =
            {
                ProbeTile("app1", "button", 0, 0, d: App(tg), opt: ("label", "Telegram")),
                ProbeTile("keys", "button", 1, 0, d: Keys("win", "shift", "s"), opt: new[] { ("label", "Снимок"), ("icon", "keys") }),
                ProbeTile("sleep", "button", 2, 0, d: new RemoteDo { Kind = "pc", Name = "sleep" }, opt: new[] { ("label", "Сон ПК"), ("icon", "moon") }),
                ProbeTile("app2", "button", 0, 1, 2, 1, App(obs), ("label", "OBS Studio")),
                ProbeTile("fold", "folder", 2, 1, d: new RemoteDo { Kind = "folder", Page = "box" }, opt: ("label", "Офис")),
                ProbeTile("v1", "vol", 0, 2, opt: ("target", "system")),
                ProbeTile("v12", "vol", 1, 2, 1, 2, null, ("target", "Discord")),
                ProbeTile("mic1", "mic", 2, 2),
                ProbeTile("out1", "output", 0, 3),
                ProbeTile("off", "button", 2, 3, d: new RemoteDo { Kind = "pc", Name = "off" }, opt: new[] { ("label", "Выключить"), ("icon", "power") }),
                ProbeTile("v21", "vol", 0, 4, 2, 1, null, ("target", "CS2")),
                ProbeTile("url", "button", 2, 4, d: new RemoteDo { Kind = "url", Url = "https://www.faceit.com" }, opt: new[] { ("label", "FACEIT"), ("icon", "globe") }),
                ProbeTile("v31", "vol", 0, 5, 3, 1, null, ("target", "system")),
            } },
            new PanelPage { Id = "demo2", Title = "Тест 2", Portrait =
            {
                ProbeTile("mic2", "mic", 0, 0, 2, 1),
                ProbeTile("tmr", "button", 2, 0, d: new RemoteDo { Kind = "pc", Name = "timer", Minutes = 60 }, opt: new[] { ("label", "Таймер"), ("icon", "timer") }),
                ProbeTile("out2", "output", 0, 1, 2, 1),
                ProbeTile("chain", "button", 2, 1, d: new RemoteDo { Kind = "macro", Steps = { App(tg), Keys("ctrl", "alt", "m"), new RemoteDo { Kind = "url", Url = "https://www.twitch.tv" }, App(obs) } },
                          opt: ("label", "Старт игры")),
                ProbeTile("v21b", "vol", 0, 2, 2, 1, null, ("target", "Spotify")),
                ProbeTile("lock", "button", 2, 2, d: new RemoteDo { Kind = "pc", Name = "lock" }, opt: new[] { ("label", "Заблокировать"), ("icon", "lock") }),
            } },
        };
        var errors = new List<string>();
        foreach (var pg in pages)
        {
            var cur = PanelLayouts.Load(probeDevice);
            if (cur.Pages.Any(p => p.Id == pg.Id)) continue;
            var r = PanelLayouts.Apply(probeDevice, cur.Rev, new PanelOp { Op = "page.add", PageData = pg, Index = pg.Id == "demo" ? 0 : pg.Id == "demo2" ? 1 : -1 });
            if (!r.Ok) errors.Add(pg.Id + ": " + r.Error + " " + string.Join("; ", r.TileErrors?.Select(e => e.Key + "=" + e.Value) ?? Array.Empty<string>()));
        }
        return new { ok = errors.Count == 0, errors, pages = PanelLayouts.Load(probeDevice).Pages.Select(p => p.Id) };
    }

    /// <summary>
    /// Действия тестовых страниц за «компьютер» (/{ключ}/p/test/do/&lt;действие&gt;): pending — коды и имена ждущих запросов,
    /// approve / deny — «Разрешить» / «Отклонить» всем ждущим, off / on — выключить / включить управление,
    /// drop — оборвать все соединения, mute — открытые соединения замолкают без закрытия, close-4408 — закрыть с 4408, refuse-&lt;мс&gt; — столько не пускать новые соединения.
    /// token — ключ тестового телефона «Проба»; game / nogame — игра «Deadlock» идёт / не идёт (тема pc);
    /// bind-&lt;страница&gt; / unbind-&lt;страница&gt; — привязать страницу раскладки «Пробы» к игре «Deadlock» / снять привязку (patch layout).
    /// demo — страницы с кнопками и звуком (ProbeDemo); presses — что «нажалось» (DryRun, ничего не выполняется);
    /// icons-404 / icons-ok — значки отвечают 404 / отдаются, icons — сколько раз спрашивали каждый; quiet / loud — микрофон молчит / звучит;
    /// rights-&lt;n&gt; — права телефона «Проба»; reset — всё как после запуска (раскладка по шаблонам, права «Звук», игры нет, значки есть).
    /// </summary>
    private static object ProbeAction(string a)
    {
        var wait = Remote.Pending().Where(p => p.State == "wait").ToList();
        switch (a)
        {
            case "pending": return new { codes = wait.Select(p => p.Code), names = wait.Select(p => p.Name) };
            case "approve": foreach (var p in wait) Remote.Approve(p.Id); return new { n = wait.Count };
            case "deny": foreach (var p in wait) Remote.Reject(p.Id); return new { n = wait.Count };
            case "off": Remote.TestEnable(false); return new { on = false };
            case "on": Remote.TestEnable(true); return new { on = true };
            case "drop": PanelSocket.TestDrop(-1); return new { drop = true };
            case "close-4408": PanelSocket.TestDrop(PanelSocket.CloseStuck); return new { code = PanelSocket.CloseStuck };
            case "mute": PanelSocket.TestMute(); return new { mute = true };
            case "token": return new { token = probeToken };
            case "game": probeGame = "Deadlock"; return new { game = probeGame };
            case "nogame": probeGame = ""; return new { game = "" };
            case "demo": return probeDevice == null ? null : ProbeDemo();
            case "presses": lock (RemoteActions.DryRun) return new { list = RemoteActions.DryRun.ToArray() };
            case "icons-404": iconsOk = false; return new { icons = false };
            case "icons-ok": iconsOk = true; return new { icons = true };
            case "icons": return new { hits = iconHits.ToDictionary(k => k.Key, k => k.Value) };
            case "quiet": probeQuiet = true; return new { quiet = true };
            case "loud": probeQuiet = false; return new { quiet = false };
            case "reset": return ProbeReset();
            // Редактор раскладок (план 3): ключ редактора этого запуска — тест открывает /{ключ}/editor/#e=<ключ>. Только в пробе.
            case "editor": return new { key = PanelEditor.Token() };
            // Второй сопряжённый телефон «Второй» (переключение телефона в редакторе); повторный вызов ничего не добавляет.
            // План 4: соединения телефонов и их канал (cable / tls / wifi), кабель (adb) — состояние, выключить и включить.
            case "channels": return new { list = PanelHub.TestChannels() };
            case "adb": { var c = AdbBridge.Snapshot(); return new { state = c.State.ToString(), device = c.Device, adb = c.Adb, problem = c.Problem }; }
            case "adb-off": AdbBridge.StopForProbe(); return new { adb = false };
            case "adb-on": AdbBridge.StartForProbe(probePort, probeTls); return new { adb = true };
            case "rights-all":
                foreach (var d in Remote.Devices()) Remote.SetRights(d.Id, (int)(PanelRight.Buttons | PanelRight.Sound | PanelRight.Clipboard | PanelRight.Input));
                return new { n = Remote.Devices().Count };
            // План 5а: что «ввёл» тачпад (подставной ввод; список очищается), «Стоп» на ПК, что «закрыл / завершил» диспетчер,
            // какие файлы легли во временную папку пробы, отдать телефону файл, буфер ПК (подставной).
            case "inputs": return new { list = probeInput.Take() };
            case "input-stop": return new { n = PanelInput.StopAll() };
            case "tasks-done": lock (probeClosed) lock (probeKilled) return new { closed = probeClosed.ToArray(), killed = probeKilled.ToArray() };
            case "tasks-reset": lock (probeClosed) lock (probeKilled) { probeClosed.Clear(); probeKilled.Clear(); } return new { reset = true };
            case "files":
            {
                string fd = PanelFiles.Folder();
                return new { list = Directory.Exists(fd) ? Directory.GetFiles(fd).Select(Path.GetFileName).ToArray() : Array.Empty<string>() };
            }
            case "offer":
            {
                string src = Path.Combine(probeFilesDir ?? Path.GetTempPath(), "для телефона");
                Directory.CreateDirectory(src);
                File.WriteAllText(Path.Combine(src, "autoexec.cfg"), "bind q +jump\r\nfps_max 0\r\n");
                File.WriteAllBytes(Path.Combine(src, "Чек, видеокарта.pdf"), new byte[1_800_000]);
                return new { a = PanelFiles.Give(Path.Combine(src, "autoexec.cfg")), b = PanelFiles.Give(Path.Combine(src, "Чек, видеокарта.pdf")), n = PanelFiles.Offers().Count };
            }
            case "clip": return new { text = probeClip };
            case "guard-keys": probeGuard = L.T("Окно программы с правами администратора с телефона не управляется — ввод в него пропущен."); return new { guard = true };
            case "guard-off": probeGuard = null; return new { guard = false };
            // Снимки в headless Edge идут в виртуальном времени: настоящая пауза 0,5 с — запросом к пробе.
            case "sleep": Thread.Sleep(500); return new { slept = 500 };
            case "demo5":
            {
                if (probeDevice == null) return null;
                var cur = PanelLayouts.Load(probeDevice);
                if (cur.Pages.Any(p => p.Id == "p5")) return new { ok = true };
                var pg = new PanelPage { Id = "p5", Title = "Управление", Portrait =
                {
                    ProbeTile("pad", "touchpad", 0, 0), ProbeTile("fls", "files", 1, 0, 2, 1), ProbeTile("tsk", "tasks", 0, 1, 2, 2),
                } };
                var r = PanelLayouts.Apply(probeDevice, cur.Rev, new PanelOp { Op = "page.add", PageData = pg, Index = 0 });
                return new { ok = r.Ok, error = r.Error, tiles = r.TileErrors };
            }
            // План 5б: страницы с новыми плитками; OBS — что делает человек в самом OBS и что у OBS спросили; плеер; погода; ночь.
            case "demo5b": return probeDevice == null ? null : ProbeDemo5b();
            case "obs-live": probeObs?.SetStream(true); return new { live = true };
            case "obs-nolive": probeObs?.SetStream(false); return new { live = false };
            case "obs-rec": probeObs?.SetRecord(true); return new { rec = true };
            case "obs-norec": probeObs?.SetRecord(false); return new { rec = false };
            case "obs-studio": probeObs?.SetStudio(true); return new { studio = true };
            case "obs-nostudio": probeObs?.SetStudio(false); return new { studio = false };
            case "obs-down": { var f = probeObs; probeObs = null; f?.Dispose(); return new { down = true }; }
            case "obs-up": probeObs ??= new ObsFake(); return new { port = probeObs.Port };
            case "obs-calls":
            {
                var f = probeObs;
                if (f == null) return new { down = true, connects = Obs.Connects };
                return new
                {
                    streamStatus = f.Count("GetStreamStatus"), recordStatus = f.Count("GetRecordStatus"), shots = f.Count("GetSourceScreenshot"), sceneList = f.Count("GetSceneList"),
                    connections = f.Connections, connects = Obs.Connects, subs = f.Subscriptions, streaming = f.Streaming, recording = f.Recording, program = f.Program, preview = f.Preview,
                    micMuted = f.Muted("Микрофон"), micVol = f.Volume("Микрофон"), studio = f.Studio,
                };
            }
            case "now-on": probeNowOn = true; return new { on = true };
            case "now-reset": probeNowBroken = false; probeNowOn = true; probeNowPlay = true; probeTitle = "Танцевать"; probePos = 102_000; probePosAt = Environment.TickCount64; return new { on = true };
            case "now-off": probeNowOn = false; return new { on = false };
            case "now-broken": probeNowBroken = true; return new { broken = true };
            case "now-fixed": probeNowBroken = false; return new { broken = false };
            case "now-acts": lock (probeActs) { var l = probeActs.ToArray(); probeActs.Clear(); return new { list = l, reads = PanelMedia.Reads }; }
            case "wx-calls": lock (probeUrls) return new { n = probeUrls.Count, last = probeUrls.LastOrDefault() ?? "", fetches = PanelWeather.Fetches };
            case "wx-fail": probeWxFail = true; return new { fail = true };
            case "wx-ok": probeWxFail = false; return new { fail = false };
            case "wx-nocity": PanelWeather.SetCity(null); return new { city = "" };
            case "wx-city": PanelWeather.SetCity(new PanelWeather.Place("Казань", "Татарстан", "Россия", 55.7887, 49.1221)); return new { city = "Казань" };
            case "night-off": PanelNight.Save(new PanelNight.Prefs(PanelNight.Off, "23:00", "08:00", false)); return PanelNight.Data();
            case "night-on": PanelNight.Save(new PanelNight.Prefs(PanelNight.On, "23:00", "08:00", false)); return PanelNight.Data();
            case "night-dim": PanelNight.Save(new PanelNight.Prefs(PanelNight.Off, "23:00", "08:00", true)); return PanelNight.Data();
            case "phone2":
                if (!Remote.Devices().Any(d => d.Name == "Второй")) PanelSocket.TestPhone("Второй");
                return new { id = Remote.Devices().Single(d => d.Name == "Второй").Id };
        }
        // rights-<n>: права «Пробы» и всех сопряжённых в пробе телефонов (число PanelRight: 1 — кнопки, 2 — звук…), телефону уходит patch rights.
        if (a.StartsWith("rights-", StringComparison.Ordinal) && int.TryParse(a[7..], out int rights) && rights is >= 0 and <= 255 && probeDevice != null)
        { foreach (var dv in Remote.Devices()) Remote.SetRights(dv.Id, rights); return new { rights }; }
        if ((a.StartsWith("bind-", StringComparison.Ordinal) || a.StartsWith("unbind-", StringComparison.Ordinal)) && probeDevice != null)
        {
            bool bind = a[0] == 'b';
            string page = a[(bind ? 5 : 7)..];
            var cur = PanelLayouts.Load(probeDevice);
            var pg = cur.Pages.FirstOrDefault(p => p.Id == page);
            if (pg == null) return null;
            var r = PanelLayouts.Apply(probeDevice, cur.Rev, new PanelOp
            {
                Op = "page.update", Page = page,
                PageData = new PanelPage { Id = page, Title = pg.Title, Game = bind ? "Deadlock" : "", LandscapeAuto = pg.LandscapeAuto },
            });
            return new { ok = r.Ok, rev = r.Layout?.Rev, error = r.Error };
        }
        // night-sched-ЧЧММ-ЧЧММ: ночь по расписанию (телефон считает по своим часам).
        if (a.StartsWith("night-sched-", StringComparison.Ordinal) && a.Length == "night-sched-0000-0000".Length)
        { PanelNight.Save(new PanelNight.Prefs(PanelNight.Schedule, a[12..14] + ":" + a[14..16], a[17..19] + ":" + a[19..21], false)); return PanelNight.Data(); }
        if (a.StartsWith("refuse-", StringComparison.Ordinal) && int.TryParse(a[7..], out int ms) && ms is > 0 and <= 60000)
        { PanelSocket.TestDrop(0, ms); return new { refuse = ms }; }
        return null;
    }

    /// <summary>
    /// do/reset: проба как после запуска — раскладка по шаблонам (страницы demo/demo2 и правки уходят), права «Звук», игры нет, значки отдаются,
    /// микрофон звучит. Каждая тестовая страница начинает с него и не зависит от того, что делали прежние.
    /// </summary>
    private static object ProbeReset()
    {
        if (probeDevice == null) return null;
        foreach (var dv in Remote.Devices()) PanelLayouts.Forget(dv.Id);         // и «Второй» (do/phone2) — с шаблонов
        PanelLayouts.Load(probeDevice);
        foreach (var dv in Remote.Devices()) Remote.SetRights(dv.Id, (int)PanelRight.Sound);
        probeGame = ""; iconsOk = true; probeQuiet = false;
        return new { reset = true, rev = PanelLayouts.Load(probeDevice).Rev };
    }

    private static void FeatureTest(string name, string file)
    {
        string text;
        try
        {
            // Классы проверок — в PulsePC.Services; карточка капсулы (CapsuleCard) — в PulsePC; рисованные части разделов (PhoneHeader) — в PulsePC.Panels.
            var type = typeof(PanelHarness).Assembly.GetType("PulsePC.Services." + name) ?? typeof(PanelHarness).Assembly.GetType("PulsePC." + name)
                       ?? typeof(PanelHarness).Assembly.GetType("PulsePC.Panels." + name, true);
            var method = type.GetMethod("SelfTest", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
                         ?? throw new MissingMethodException(name, "SelfTest");
            text = method.Invoke(null, null) as string ?? "";
        }
        catch (Exception ex) { text = "ОШИБКА\n" + (ex is TargetInvocationException t && t.InnerException != null ? t.InnerException : ex); }
        File.WriteAllText(file, text);
    }

    /// <summary>Контекст-заглушка: настройки по умолчанию, показания как во время игры.</summary>
    public static PanelHost FakeHost(bool admin) => new()
    {
        Admin = admin,
        Settings = new AppSettings(),
        Live = () => new LiveData
        {
            Recording = true, Game = "Deadlock", SessionSeconds = 2520, Fps = 148, CpuLoad = 61, CpuGhz = 4.1,
            GpuLoad = 93, GpuTemp = 67, VramUsedGb = 5.4, RamFreeGb = 3.1, RamTotalGb = 15.8, PingMs = 14, GpuName = L.T("Видеокарта"),
        },
        Ui = a => Application.Current.Dispatcher.BeginInvoke(a),
        // Сессии — только из отдельной папки проверки (PULSEPC_DATA), настоящие в снимок не попадают.
        Sessions = () => Environment.GetEnvironmentVariable("PULSEPC_DATA") is { Length: > 0 } ? SessionStore.Load() : Array.Empty<GameSession>(),
    };

    /// <summary>Идёт снимок раздела (--render-panel): разделы не создают окон поверх (WebView2) и не сохраняют настройки.</summary>
    internal static bool Rendering { get; private set; }

    private static void Render(string name, string file, bool admin, int width, int waitSeconds)
    {
        Rendering = true;
        // --sample: подставные телефоны, журнал и запрос на управление (раздел «Телефон»), настоящие не читаются;
        // --sample7 — семь телефонов и два гостя (схема связи: 4 на схеме и «ещё 3»).
        if (Environment.GetCommandLineArgs().Contains("--sample")) SamplePhones(false);
        else if (Environment.GetCommandLineArgs().Contains("--sample7")) SamplePhones(true);
        // --cable Working:Pixel_7 — строка «По кабелю USB» в заданном состоянии (AdbBridge не запускается).
        int cable = Array.IndexOf(Environment.GetCommandLineArgs(), "--cable");
        if (cable >= 0 && cable + 1 < Environment.GetCommandLineArgs().Length)
        {
            var v = Environment.GetCommandLineArgs()[cable + 1].Split(':', 2);
            if (Enum.TryParse<AdbBridge.Cable>(v[0], out var st))
                AdbBridge.TestStatus = new AdbBridge.Status { Enabled = st != AdbBridge.Cable.Off, State = st, Device = v.Length > 1 ? v[1].Replace('_', ' ') : "",
                    Adb = st == AdbBridge.Cable.Off ? "" : @"C:\Users\Имя\AppData\Local\Android\Sdk\platform-tools\adb.exe" };
        }
        // --server-on — страница для телефона «работает» с шифрованием (адрес и отпечаток выдуманные).
        if (Environment.GetCommandLineArgs().Contains("--server-on"))
            PhoneServer.RenderState = () => new PhoneServer.State { Enabled = true, Running = true, Url = "http://192.168.1.9:8765/k7Qm2xVb9TzA/", TlsPort = 8766, Fingerprint = "152ef2969359417f" + new string('a', 48), Devices = 2 };
        var type = typeof(PanelHarness).Assembly.GetType("PulsePC.Panels." + name, true);
        var panel = (FrameworkElement)Activator.CreateInstance(type);
        var page = new Border
        {
            Background = (Brush)Application.Current.Resources["Base"],
            Padding = new Thickness(32, 24, 32, 24),
            Width = width + 64,
            Child = panel,
        };
        TextElement(page);
        var host = FakeHost(admin);
        // --set ключ=значение (можно несколько): настройки раздела для снимка, например --set fan.mode=curve
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--set" && args[i + 1].Split('=', 2) is { Length: 2 } kv) host.Settings.Set(kv[0], kv[1]);
        if (name.StartsWith("Capsule") && args.Contains("--sample")) host = SampleCapsule(host);
        if (panel is ISystemPanel p) { p.Attach(host); p.Shown(); }

        // Разделы читают состояние в фоне: даём им время и прокачиваем очередь интерфейса.
        Layout(page);
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, waitSeconds)) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        // Раздел не в окне — Loaded не приходит, и тексты разметки не переводятся сами (L.HookWindows): переводим здесь.
        TranslateTree(page);
        Layout(page);
        // Проверка перевода: тексты раздела, оставшиеся на русском, — в файл рядом со снимком.
        if (L.En)
        {
            var left = new List<string>();
            CollectRussian(page, left);
            File.WriteAllLines(file + ".ru.txt", left.Distinct());
        }
        const double scale = 1.25;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(page.ActualWidth * scale), (int)Math.Ceiling(Math.Max(1, page.ActualHeight) * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(page);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    /// <summary>
    /// Подставные данные капсулы для снимков (--render-panel Capsule… --sample): три последние игры (сегодня, вчера, 4 дня
    /// назад) с FPS и худшим 1 %, показатели шапки (ЦП 34 %, 52°; ГП 61 %, 67°; память 11,2 из 32 ГБ; пинг 24 мс),
    /// заряд двух устройств и три непрочитанных события. Музыку подставляет сам предпросмотр (CapsuleWindow.Samples).
    /// Настоящие сессии, датчики и устройства не читаются; обычная работа программы не меняется.
    /// </summary>
    private static IDisposable sampleCatalog;

    private static PanelHost SampleCapsule(PanelHost h)
    {
        var now = DateTime.Now;
        GameSession S(string game, DateTime end, double avg, double low) =>
            new() { Game = game, Start = end.AddMinutes(-70), End = end, AvgFps = avg, Low1Fps = low };
        var sessions = new List<GameSession>
        {
            S("Deadlock", now.AddMinutes(-90), 144, 97),
            S("PUBG: BATTLEGROUNDS", now.Date.AddDays(-1).AddHours(21), 141, 92),
            S("REMATCH", now.Date.AddDays(-4).AddHours(20), 165, 118),
        };
        DeviceBattery.TestSet(new[]
        {
            new DeviceCharge { Name = "Logitech G305", Kind = DeviceKind.Mouse, Percent = 18, Charging = false, Source = "HID" },
            new DeviceCharge { Name = "Logitech G435", Kind = DeviceKind.Headset, Percent = 72, Charging = false, Source = "Logitech HID++" },
        });
        CapsuleCard.CpuTemp = () => 52;
        // Главное: радио, сеть, ночной свет, тишина, память и громкость плеера — подставные, настоящая система не читается.
        Radios.StateSource = _ => true;
        TabMain.WifiName = () => "Home-5G";
        NightLight.DataSource = () => { var d = new byte[43]; d[18] = 0x13; return d; };
        bool eventsTab = h.Settings.Get(Capsule.KTab) == "events";
        if (!eventsTab) Capsule.SilenceFor(TimeSpan.FromMinutes(42));      // на «Событиях» тишина выключена
        TabMain.VolumeOf = _ => ("YandexMusic", 55);
        TabMain.BeforeSource = _ => (3.1, new List<string> { "Chrome", "Telegram", "OneDrive" });
        SampleEvents();
        // Играть: библиотека игр, питание и оверлей — подставные (значок без обложки берётся с настоящего exe из SAMPLE_EXE или paint).
        string sampleExe = Environment.GetEnvironmentVariable("PULSEPC_SAMPLE_EXE") is { Length: > 0 } e && File.Exists(e) ? e : File.Exists(@"C:\Program Files (x86)\Steam\steam.exe") ? @"C:\Program Files (x86)\Steam\steam.exe" : Path.Combine(Environment.SystemDirectory, "notepad.exe");
        TabPlay.Library = () => new List<GameEntry> { new() { Title = "Deadlock", Target = "steam://rungameid/1422450" }, new() { Title = "PUBG: BATTLEGROUNDS", Target = "steam://rungameid/578080" }, new() { Title = "REMATCH", Target = sampleExe } };
        GameCovers.SteamRoot = () => null; GameCovers.Libraries = () => new List<string>(); GameCovers.OnlineNow = () => false;   // обложки — только из <данные>\covers
        TabPlay.PowerSet = (_, _) => "";
        TabPlay.OverlaySet = (_, _) => { };
        // Звук: четыре программы (Chrome молчит), два выхода, микрофон с уровнем и «слушает: Discord»; поток звука и реестр не трогаются.
        TabSound.Sample = true;
        TabSound.MixerSource = () => new RemoteMixer.State(64, false, new List<RemoteMixer.Channel>
        {
            new("discord", "Discord", 70, false, "p:discord"), new("chrome", "Chrome", 40, false, "p:chrome"),
            new("spotify", "Spotify", 55, false, "p:spotify"), new("cs2", "Counter-Strike 2", 85, false, "p:cs2"),
        }, new List<RemoteMixer.Output> { new("a", "Speakers (Realtek Audio)", true), new("b", "Headphones (Logitech G435)", false) },
            "Microphone (Logitech G435)", true, 0.42, false);
        TabSound.PeakSource = ch => ch switch { "out" => 0.6, "app:discord" => 0.35, "app:spotify" => 0.7, "app:cs2" => 0.5, _ => 0 };
        TabSound.ListeningSource = () => new (string, long)[] { ("C:#Users#me#AppData#Local#Discord#app-1.0#Discord.exe", 0), ("C:#Old#Zoom.exe", 5) };
        TabSound.HotkeySource = () => "Ctrl + Alt + F10";
        TabSound.IconSource = _ => null;
        // Устройства: заряд (мышь 82 %, наушники 14 %, геймпад заряжается), телефон по Wi-Fi 18 мс, два монитора, ночной свет; ничего настоящего.
        DeviceBattery.TestSet(new[]
        {
            new DeviceCharge { Name = "Logitech G Pro Superlight", Kind = DeviceKind.Mouse, Percent = 82, Charging = false, Source = "Logitech HID++" },
            new DeviceCharge { Name = "G435 Headset", Kind = DeviceKind.Headset, Percent = 14, Charging = false, Source = "Logitech HID++" },
            new DeviceCharge { Name = "Xbox Controller", Kind = DeviceKind.Gamepad, Percent = 55, Charging = true, Source = "Xbox (XInput)" },
        });
        // PULSEPC_SAMPLE_DEVICES=owner: как у владельца — одно устройство заряда, один монитор (яркость 70 %, HDR есть).
        bool ownerDevices = Environment.GetEnvironmentVariable("PULSEPC_SAMPLE_DEVICES") == "owner";
        if (ownerDevices)
            DeviceBattery.TestSet(new[] { new DeviceCharge { Name = "Logitech G Pro Superlight", Kind = DeviceKind.Mouse, Percent = 79, Charging = false, Source = "Logitech HID++" } });
        TabDevices.ChargeSource = () => DeviceBattery.Current;
        TabDevices.PhoneOn = () => true;
        TabDevices.GiveFile = _ => null;
        TabDevices.NightSource = () => true;
        TabDevices.ScreensSource = () => ownerDevices ? new List<ScreenInfo> { new() { Key = "SAM1", Number = 1, Model = "Odyssey G52A", Primary = true, Width = 2560, Height = 1440, Hz = 164.96, Rates = new[] { 60, 100, 120, 144, 165 }, HdrKnown = true, HdrSupported = true, HdrOn = false } } : new List<ScreenInfo>
        {
            new() { Key = "SAM1", Number = 1, Model = "Odyssey G52A", Primary = true, Width = 2560, Height = 1440, Hz = 164.96, Rates = new[] { 60, 120, 144, 165 }, HdrKnown = true, HdrSupported = true, HdrOn = false },
            new() { Key = "DEL2", Number = 2, Model = "DELL U2419H", Width = 1920, Height = 1080, Hz = 60, Rates = new[] { 50, 60, 75 }, HdrKnown = true, HdrSupported = false },
        };
        // Яркость, HDR и перезапуск звука — подставные: настоящие мониторы, HDR и служба Audiosrv в снимках не трогаются.
        TabDevices.BrightnessSource = () => ownerDevices
            ? new List<MonitorBrightness.Item> { new("SAM1", "DISPLAY1", 0, 100, 70) }
            : new List<MonitorBrightness.Item> { new("SAM1", "DISPLAY1", 0, 100, 70), new("DEL2", "DISPLAY2", 0, 100, 40) };
        TabDevices.BrightnessWrite = (_, _) => { };
        MonitorBrightness.WriteFn = (_, _) => true;
        TabDevices.HdrSetFn = (_, _) => (true, "");
        AudioRestart.DryRun = new List<string>();
        TabDevices.RestartFn = () => Task.FromResult((true, L.T("Готово")));
        TabDevices.SetRateFn = (_, hz) => hz;
        TabDevices.BackFn = () => 0;
        // Система: графики заполнены правдоподобной минутой, три диска (E: почти полон — красный), оценка 86; диски и оценка настоящие не читаются.
        TabSystem.Sample = true;
        const long Gb = 1L << 30;
        // PULSEPC_SAMPLE_NOSCORE=1: осмотра ещё не было (оценки нет), диски в порядке — проверка вида «Осмотр ещё не делался».
        if (Environment.GetEnvironmentVariable("PULSEPC_SAMPLE_NOSCORE") == "1")
            TabSystem.ProbeSource = _ => new TabSystem.Probe(TabSystem.DiskRows(new[] { ("C:\\", "система", 1000 * Gb, 520 * Gb), ("D:\\", "игры", 2000 * Gb, 900 * Gb) }), null, new List<string>());
        else
        TabSystem.ProbeSource = _ => new TabSystem.Probe(
            TabSystem.DiskRows(new[] { ("C:\\", "система", 1000 * Gb, 120 * Gb), ("D:\\", "игры", 2000 * Gb, 400 * Gb), ("E:\\", "архив", 500 * Gb, 8 * Gb) }),
            new HealthResult { Score = 86, At = DateTime.Now, Penalties = { new HealthPenalty { Title = "Не включены игровые настройки", Source = "diag" } } },
            new List<string>());
        // PULSEPC_SAMPLE_PINS=7: семь закреплённых программ (подставной каталог) — как у владельца.
        if (Environment.GetEnvironmentVariable("PULSEPC_SAMPLE_PINS") == "7")
        {
            string sys = Environment.SystemDirectory;
            var names = new[] { "Discord", "Telegram", "Visual Studio Code", "Steam", "OBS Studio", "Google Chrome", "Яндекс Музыка" };
            var icons = new[] { "notepad.exe", "calc.exe", "mspaint.exe", "mstsc.exe", "charmap.exe", "taskmgr.exe", "cmd.exe" };
            var list = names.Select((n, i) => new AppEntry("u:sample" + i, n, "installed", Path.Combine(sys, icons[i]), "", "") { Icon = Path.Combine(sys, icons[i]) }).ToList();
            sampleCatalog = AppCatalog.UseForTest(list);
            Capsule.SetPins(h.Settings, list.Select(e => e.Id));
        }
        return new PanelHost
        {
            Admin = h.Admin, Settings = h.Settings, Ui = h.Ui,
            Live = () => new LiveData { CpuLoad = 34, CpuGhz = 4.6, GpuLoad = 61, GpuTemp = 67, RamFreeGb = 20.8, RamTotalGb = 32, PingMs = 24, GpuName = "GeForce RTX 4070" },
            Sessions = () => sessions,
        };
    }

    /// <summary>
    /// События для снимков: одно долгое дело (проверка диска D: 42 %), одна загрузка Steam, восемь событий истории разных видов и
    /// групп (старые — первыми), три из них непрочитанные. «Сейчас» у капсулы подменяется только на время записи.
    /// </summary>
    private static void SampleEvents()
    {
        var t0 = DateTime.Now;
        Capsule.SampleJobs(new[] { new Capsule.Job("disk:D", L.F("Проверка диска {0}", "D:"), 0.42, L.T("ещё около 3 минут")) },
            new[] { new Capsule.SteamJob("Counter-Strike 2", 3436000000, 8375000000, 20e6) });
        var keep = Capsule.Now;
        Capsule.ResetHistory();
        void Ev(double minutesAgo, string title, string text, bool warn, string group, bool click)
        {
            Capsule.Now = () => t0.AddMinutes(-minutesAgo);
            Capsule.Deliver(title, text, warn, click ? () => { } : null, group, false, false, true);
        }
        string tune = L.F("Для {0} есть {1} по настройкам графики. Нажмите, чтобы посмотреть.", "Deadlock", Fmt.Plural(3, "рекомендация", "рекомендации", "рекомендаций"));
        Ev(60 * 24 * 3, L.T("Как пользоваться программой"), L.T("Справка — кнопка «?» вверху окна или клавиша F1. Нажмите, чтобы открыть."), false, "system", true);
        Ev(60 * 24 * 2 + 90, L.T("Пульс ПК продолжает работать"), L.T("Значок — у часов, игры записываются в фоне. Чтобы выйти, нажмите на значок правой кнопкой мыши."), false, "system", false);
        Ev(60 * 26, L.T("Настройки игр"), tune, false, "games", true);
        Ev(60 * 5, L.T("Плановая очистка"), L.F("Удалены временные файлы и старые журналы: освобождено {0}.", Capsule.Bytes((long)(1.4 * (1L << 30)))), false, "system", false);
        Ev(60 * 3, L.T("Сторож: с прошлой проверки есть изменения"), L.T("Windows вернула одну из настроек — вернём как было."), true, "system", true);
        Capsule.MarkRead();
        Ev(130, L.T("Найдена новая игра"), L.F("«{0}» больше минуты работала на весь экран и нагружала видеокарту — теперь она записывается как игра. Если это не игра, отметьте это на вкладке «Сессии».", "REMATCH"), false, "games", true);
        Ev(55, L.F("Мало памяти для {0}", "Cyberpunk 2077"), L.F("Свободно {0:0.0} ГБ.{1} Нажмите, чтобы выбрать, что закрыть.", 2.1, ""), true, "games", true);
        Ev(8, L.T("Сессия записана"), L.F("{0}, {1}. Отчёт — на вкладке «Сессии».", "Cyberpunk 2077", Fmt.Duration(TimeSpan.FromMinutes(112))), false, "games", true);
        Capsule.Now = keep;
        TabEvents.Sample = true;
    }

    /// <summary>
    /// Подставные данные раздела «Телефон» для снимков (--sample): три телефона с правами, журнал нажатий и ждущий запрос;
    /// для шапки — страница запущена, Pixel 7 на связи по Wi-Fi (TLS) и кабелю и водит мышью 2 мин, iPhone 13 — по Wi-Fi,
    /// планшет не на связи. seven (--sample7): ещё четыре телефона, на связи три, и два гостя.
    /// Всё — во временной папке (Remote.TestFolder, PanelLayouts.TestFolder), она удаляется при выходе.
    /// </summary>
    private static void SamplePhones(bool seven)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-render-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(dir, true); } catch { } };
        Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices(); Remote.ClearRecent();
        PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
        var now = DateTime.Now;
        Remote.TestAddDevice(new RemoteDevice
        {
            Id = "sample1", Name = "Pixel 7", Kind = "android", TokenHash = "-", Added = now.Date.AddDays(-6), LastSeen = now, Exposed = false,
            Rights = (int)(PanelRight.Buttons | PanelRight.Sound | PanelRight.Media | PanelRight.Obs | PanelRight.Input | PanelRight.Files),
        });
        Remote.TestAddDevice(new RemoteDevice
        {
            Id = "sample2", Name = "iPhone 13", Kind = "browser", TokenHash = "-", Added = now.Date.AddDays(-20), LastSeen = now.AddMinutes(-1), Exposed = false,
            Rights = (int)(PanelRight.Buttons | PanelRight.Sound | PanelRight.Input),
        });
        Remote.TestAddDevice(new RemoteDevice { Id = "sample3", Name = "Galaxy Tab S6 Lite", Kind = "android", TokenHash = "-", Added = now.Date.AddDays(-30), LastSeen = now.Date.AddDays(-1).AddHours(22).AddMinutes(40), Rights = 0 });
        var links = new List<(string Id, bool Guest, string Via, int Ms)> { ("sample1", false, "tls", 9), ("sample1", false, "cable", 3), ("sample2", false, "wifi", 12) };
        if (seven)
        {
            string[] more = { "Redmi Note 12", "Galaxy S23", "iPad", "Мой старый" };
            for (int i = 0; i < more.Length; i++)
                Remote.TestAddDevice(new RemoteDevice { Id = "sample" + (4 + i), Name = more[i], Kind = i == 1 ? "android" : "browser", TokenHash = "-", Added = now.Date.AddDays(-40 - i),
                    LastSeen = i == 0 ? now : now.AddDays(-(i + 1) * 4), Rights = i == 0 ? (int)PanelRight.Buttons : 0 });
            links.Add(("sample4", false, "wifi", 21));
            links.Add(("", true, "wifi", 30));
            links.Add(("", true, "wifi", -1));
        }
        PhoneHeader.LinksSource = () => links;
        PhoneHeader.ServerSource = () => new PhoneServer.State { Enabled = true, Running = true, Url = "http://192.168.1.9:8765/k7Qm2xVb9TzA/", Devices = links.Count };
        PhoneHeader.ControllersSource = () => seven ? Array.Empty<string>() : new[] { "Pixel 7" };
        PhoneHeader.ControlSinceSource = () => seven ? default : now.AddMinutes(-2);
        // Журнал: вчерашние и сегодняшние записи по порядку времени (подменяем «сейчас» у журнала), потом свежие — по-настоящему.
        var keepNow = Remote.Now;
        var yesterday = now.Date.AddDays(-1);
        void At(DateTime t, string who, string what, string result, Remote.EntryKind kind, Remote.ActKind act)
        { Remote.Now = () => t; Remote.Note(who, what, result, kind, act); }
        At(yesterday.AddHours(21).AddMinutes(2), "Galaxy Tab S6 Lite", L.F("Запрос управления «{0}» с {1}", "Galaxy Tab S6 Lite", "192.168.1.52"), L.T("отклонён на ПК"), Remote.EntryKind.Rejected, Remote.ActKind.Request);
        At(yesterday.AddHours(21).AddMinutes(40), "iPhone 13", "«Громкость Discord»", "45 %", Remote.EntryKind.Done, Remote.ActKind.Sound);
        At(yesterday.AddHours(22).AddMinutes(14), "Pixel 7", "«Сон ПК»", "", Remote.EntryKind.Done, Remote.ActKind.Power);
        // Сегодня — доли времени от полуночи до «сейчас».
        DateTime Hm(double f) => now.Date.AddTicks((long)((now - now.Date).Ticks * f));
        At(Hm(0.08), "Pixel 7", "«Перед игрой»", "", Remote.EntryKind.Done, Remote.ActKind.Button);
        At(Hm(0.14), "Pixel 7", "«Перед игрой»", "", Remote.EntryKind.Done, Remote.ActKind.Button);
        At(Hm(0.22), "Pixel 7", L.F("Запрос управления «{0}» с {1}", "Pixel 7", "192.168.1.40"), L.T("разрешён на ПК"), Remote.EntryKind.Allowed, Remote.ActKind.Request);
        At(Hm(0.31), "Pixel 7", L.T("Тачпад открыт"), L.T("по защищённому каналу"), Remote.EntryKind.Done, Remote.ActKind.Touchpad);
        At(Hm(0.4), "iPhone 13", "«Перед игрой»", "", Remote.EntryKind.Done, Remote.ActKind.Button);
        At(Hm(0.47), "iPhone 13", "«Следующий трек»", "", Remote.EntryKind.Done, Remote.ActKind.Media);
        At(Hm(0.58), "Pixel 7", L.F("Файл с телефона: «{0}»", "фото.jpg"), "2,4 МБ", Remote.EntryKind.Received, Remote.ActKind.File);
        At(Hm(0.66), "Pixel 7", L.F("Диспетчер: «{0}»", "Steam"), L.T("закрыта"), Remote.EntryKind.Done, Remote.ActKind.Tasks);
        At(Hm(0.78), "iPhone 13", "«Сон ПК»", "", Remote.EntryKind.Done, Remote.ActKind.Power);
        Remote.Now = keepNow;
        Remote.Note("Galaxy Tab S6 Lite", L.T("«Word»"), L.T("программа не найдена"), Remote.EntryKind.Refused, Remote.ActKind.Button);
        Remote.Note("iPhone 13", L.T("«Эфир»"), L.T("эфир OBS начат"), Remote.EntryKind.Done, Remote.ActKind.Obs);
        Remote.Note("iPhone 13", L.T("«Тачпад»"), L.T("отказано: браузер по Wi-Fi, нужен кабель или приложение"), Remote.EntryKind.Refused, Remote.ActKind.Touchpad);
        Remote.Note("Pixel 7", L.T("«Диспетчер задач»"), L.T("нет права «Диспетчер задач»"), Remote.EntryKind.Refused, Remote.ActKind.Tasks);
        Remote.Note("Pixel 7", L.T("«Громкость Discord»"), "60 %", Remote.EntryKind.Done, Remote.ActKind.Sound);
        Remote.Note("Pixel 7", L.T("«Steam»"), L.T("запущена с обычными правами"), Remote.EntryKind.Done, Remote.ActKind.Button);
        string reject = Remote.RequestPair("Redmi Note 12", "browser", "192.168.1.77");
        Remote.Reject(reject);
        Remote.RequestPair("Galaxy Tab S6 Lite", "android", "192.168.1.52");
    }

    /// <summary>Шрифт и цвет текста как у окна программы.</summary>
    private static void TextElement(Border page)
    {
        System.Windows.Documents.TextElement.SetFontFamily(page, (FontFamily)Application.Current.Resources["TextFont"]);
        System.Windows.Documents.TextElement.SetFontSize(page, 13.5);
        System.Windows.Documents.TextElement.SetForeground(page, (Brush)Application.Current.Resources["Ink1"]);
        page.UseLayoutRounding = true;
        page.SnapsToDevicePixels = true;
    }

    /// <summary>Тексты разметки на языке программы — как при загрузке элементов в окне.</summary>
    private static void TranslateTree(DependencyObject d)
    {
        if (d == null || !L.En) return;
        L.Translate(d);
        if (d is Visual or System.Windows.Media.Media3D.Visual3D)
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) TranslateTree(VisualTreeHelper.GetChild(d, i));
    }

    private static void CollectRussian(DependencyObject d, List<string> into)
    {
        if (d == null) return;
        string text = d switch
        {
            TextBlock tb => tb.Text,
            TextBox box => box.Text,
            ContentControl { Content: string s } => s,
            _ => null,
        };
        if (text != null && System.Text.RegularExpressions.Regex.IsMatch(text, "[А-Яа-яЁё]")) into.Add(text.Replace("\n", " ⏎ "));
        if (d is FrameworkElement { ToolTip: string tip } && System.Text.RegularExpressions.Regex.IsMatch(tip, "[А-Яа-яЁё]")) into.Add("[tooltip] " + tip);
        if (d is Visual or System.Windows.Media.Media3D.Visual3D)
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) CollectRussian(VisualTreeHelper.GetChild(d, i), into);
    }

    private static void Layout(FrameworkElement page)
    {
        page.Measure(new Size(page.Width, double.PositiveInfinity));
        page.Arrange(new Rect(page.DesiredSize));
        page.UpdateLayout();
    }
}
