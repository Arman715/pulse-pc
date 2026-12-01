using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// Панель по кабелю USB (разбор B5): компьютер пробрасывает порт телефона на сервер панели — adb reverse
/// tcp:&lt;порт&gt; tcp:&lt;фактический порт&gt;. Приложение на телефоне открывает http://127.0.0.1:&lt;порт&gt;/…: соединение приходит
/// на этот компьютер с 127.0.0.1 и считается защищённым каналом (PanelRights.SecureOnly), ключ телефона нужен как всегда.
///  • adb — уже установленный у человека (Android SDK, Android Studio, scrcpy, PATH), иначе своя копия в папке данных.
///    Свою копию Пульс ПК скачивает только по кнопке «Подключать по кабелю»: официальный архив platform-tools с сайта Google,
///    из него — только adb.exe, AdbWinApi.dll и AdbWinUsbApi.dll, и только с действительной подписью Google (Authenticode);
///    подпись своей копии сверяется и перед каждым запуском.
///  • adb запускается без прав администратора (Shell.RunAsUser), только чтобы поднять сервер adb. Дальше — разговор с сервером
///    adb по его протоколу на 127.0.0.1:5037 (то же, что делают adb track-devices и adb -s &lt;serial&gt; reverse): уже работающий
///    сервер другой версии (Android Studio, scrcpy) не перезапускается и не убивается.
///  • host:track-devices: при каждом телефоне в состоянии device проброс ставится заново (он теряется при переподключении
///    кабеля и перезапуске сервера adb), при смене порта сервера панели — тоже.
///  • Состояния: не подключён / разрешите отладку (unauthorized) / нужен драйвер (интерфейс ADB есть, драйвера нет) / работает.
/// </summary>
public static class AdbBridge
{
    public enum Cable { Off, NoAdb, Downloading, NotConnected, Unauthorized, NeedDriver, Working, Failed }

    /// <summary>Что показать в строке «По кабелю USB».</summary>
    public sealed class Status
    {
        public bool Enabled;
        public Cable State;
        /// <summary>Телефон (модель или серийный номер), о котором речь в состоянии.</summary>
        public string Device = "";
        /// <summary>Путь к adb, который будет запущен; пусто — не найден.</summary>
        public string Adb = "";
        /// <summary>adb — своя копия программы (скачанная), а не найденная у человека.</summary>
        public bool Own;
        public string Problem = "";
    }

    public const string OfficialUrl = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";
    /// <summary>Порт телефона, на который приложение стучится по кабелю, — порт панели по умолчанию.</summary>
    public const int PhonePort = PhoneServer.DefaultPort;
    private const long MaxZipBytes = 64L * 1024 * 1024;
    private const long MaxFileBytes = 32L * 1024 * 1024;
    private const int DriverScanMs = 10_000;
    private static readonly string[] Wanted = { "adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll" };
    /// <summary>Подписант файлов platform-tools.</summary>
    internal const string GoogleSigner = "Google LLC";

    // Подмены для самопроверки и пробы.
    internal static string DownloadUrl = OfficialUrl;
    internal static int ServerPort = 5037;
    /// <summary>Только самопроверка: свой путь к adb (null — обычный поиск).</summary>
    internal static string TestAdb;
    /// <summary>Только самопроверка: папка своей копии вместо папки данных.</summary>
    internal static string TestOwnFolder;
    /// <summary>Есть ли подключённый интерфейс ADB без драйвера (подменяется в самопроверке).</summary>
    internal static Func<bool> DriverMissing = AdbInterfaceWithoutDriver;

    /// <summary>Состояние изменилось (из фонового потока).</summary>
    public static event Action Changed;

    private static readonly object Gate = new();
    private static PanelHost host;
    private static bool testOn;
    private static CancellationTokenSource run;
    private static Task loop;
    /// <summary>Порты панели: http и TLS (0 — TLS нет). По кабелю приложение открывает https://127.0.0.1:&lt;TLS&gt; с проверкой отпечатка.</summary>
    private static int pcPort, pcTls, probePort, probeTls;
    private static Cable state = Cable.Off;
    private static string device = "", problem = "";
    private static volatile bool downloading;
    /// <summary>Телефоны, которым проброс поставлен на порт reversedPort (серийный номер).</summary>
    private static readonly HashSet<string> reversed = new(StringComparer.Ordinal);
    private static int reversedPort, reversedTls;
    private static List<(string Serial, string State)> lastDevices = new();
    private static readonly SemaphoreSlim nudge = new(0, 1);

    public static bool Enabled => testOn || (host != null && host.Settings.GetBool("phone.usb"));

    public static void Init(PanelHost panelHost)
    {
        lock (Gate)
        {
            if (host != null || panelHost == null) return;
            host = panelHost;
        }
        // Событие сервера приходит из разных потоков (в том числе на каждое отклонённое устройство) — сверка в пуле.
        PhoneServer.Changed += () => Task.Run(Sync);
        Task.Run(Sync);
    }

    /// <summary>Только снимки раздела (--render-panel … --cable &lt;состояние&gt;[:модель]): готовое состояние вместо настоящего.</summary>
    internal static Status TestStatus;

    public static Status Snapshot()
    {
        if (TestStatus is { } fixedStatus) return fixedStatus;
        lock (Gate)
        {
            string adb = CachedAdb();
            return new Status
            {
                Enabled = Enabled, State = !Enabled ? Cable.Off : downloading ? Cable.Downloading : state == Cable.Off ? Cable.NotConnected : state, Device = device, Problem = problem,
                Adb = adb, Own = adb.Length > 0 && string.Equals(adb, OwnAdb, StringComparison.OrdinalIgnoreCase),
            };
        }
    }

    /// <summary>
    /// «Подключать по кабелю»: настройка включается; если adb нигде нет — скачивается platform-tools (только сейчас, по нажатию),
    /// затем слежение за телефонами. done — в фоновом потоке, когда скачивание закончилось или не понадобилось.
    /// </summary>
    public static void Connect(Action done = null)
    {
        if (host == null) return;
        lock (Gate) problem = "";
        host.Settings.SetBool("phone.usb", true);
        host.Ui(host.Settings.Save);
        Task.Run(async () =>
        {
            try
            {
                // Нет ни одного adb с подписью Google (в том числе своя копия испорчена или подменена) — скачать заново.
                ForgetCachedAdb();
                if (FindAdb() == null)
                {
                    downloading = true;
                    Changed?.Invoke();
                    string error = await Download(CancellationToken.None);
                    lock (Gate) problem = error ?? "";
                    if (error != null) lock (Gate) state = Cable.Failed;
                }
            }
            finally { downloading = false; }
            Sync();
            done?.Invoke();
        });
    }

    /// <summary>«Не подключать по кабелю»: слежение останавливается, проброс снимается.</summary>
    public static void Disconnect()
    {
        if (host == null) return;
        host.Settings.SetBool("phone.usb", false);
        host.Ui(host.Settings.Save);
        Task.Run(Sync);
    }

    private static readonly object SyncGate = new();

    /// <summary>Сверить слежение с настройкой и сервером панели: нужен — запустить (или сменить порт), не нужен — остановить.</summary>
    private static void Sync()
    {
        lock (SyncGate) SyncLocked();
    }

    private static void SyncLocked()
    {
        int port = testOn ? probePort : PhoneServer.Endpoint().Port;
        int tls = testOn ? probeTls : PhoneServer.TlsPort();
        bool want = Enabled && port > 0 && !downloading;
        lock (Gate)
        {
            if (want && run != null && port == pcPort && tls == pcTls) return;
            if (want && run != null) { pcPort = port; pcTls = tls; Poke(); return; }      // сервер переехал на другой порт: проброс заново
            if (!want && run == null) return;
        }
        if (!want) { Halt(); return; }
        lock (Gate)
        {
            pcPort = port; pcTls = tls;
            run = new CancellationTokenSource();
            var ct = run.Token;
            loop = Task.Run(() => Track(ct));
        }
        Changed?.Invoke();
    }

    private static void Halt()
    {
        CancellationTokenSource old; Task was; string[] serials; int port, tls;
        lock (Gate)
        {
            old = run; run = null; was = loop; loop = null;
            serials = reversed.ToArray(); port = reversedPort; tls = reversedTls;
            reversed.Clear(); lastDevices = new(); state = Cable.Off; device = "";
        }
        try { old?.Cancel(); } catch { }
        try { was?.Wait(3000); } catch { }
        // Проброс снимается только свой (порт телефона панели); чужие пробросы сервера adb не трогаются.
        foreach (string s in serials) try { Task.Run(() => Reverse(s, Pairs(port, tls), remove: true, CancellationToken.None)).Wait(3000); } catch { }
        old?.Dispose();
        Changed?.Invoke();
    }

    private static void Poke() { try { nudge.Release(); } catch (SemaphoreFullException) { } }

    private static void Set(Cable s, string dev = null, string why = null)
    {
        bool changed;
        lock (Gate)
        {
            changed = state != s || (dev != null && dev != device) || (why != null && why != problem);
            state = s;
            if (dev != null) device = dev;
            if (why != null) problem = why;
        }
        if (changed) try { Changed?.Invoke(); } catch { }
    }

    // ───────────── Слежение ─────────────

    private static async Task Track(CancellationToken ct)
    {
        int pause = 1000, startPause = 10_000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                string adb = FindAdb();
                if (!await ServerAlive(ct))
                {
                    // Сервер adb не запускается, пока идёт запись игры: запуск процесса — не во время игры.
                    if (host?.Live()?.Recording == true) { await Wait(30_000, ct); continue; }
                    if (adb == null)
                    {
                        // Причина неудачного скачивания (подпись, сеть) остаётся видна, пока человек не нажмёт кнопку снова.
                        string had; lock (Gate) had = problem;
                        Set(Cable.NoAdb, "", had.Length > 0 ? had : L.T("adb не найден."));
                        await Wait(10_000, ct);
                        continue;
                    }
                    string why = StartServer(adb);
                    if (why != null)
                    {
                        // Не запустился — следующая попытка всё реже: 10 с, 20 с, 40 с… до 5 минут.
                        Set(Cable.Failed, "", why);
                        await Wait(startPause, ct);
                        startPause = Math.Min(startPause * 2, 300_000);
                        continue;
                    }
                    startPause = 10_000;
                }
                using var tcp = await Open(ct);
                var s = tcp.GetStream();
                // Новое соединение со списком — возможно, сервер adb перезапускался и пробросы потеряны: ставим заново.
                lock (Gate) reversed.Clear();
                await Say(s, "host:track-devices", ct);
                var (ok, msg) = await Reply(s, ct);
                if (!ok) throw new IOException(L.F("сервер adb отказал: {0}", msg));
                pause = 1000;
                // Первый список сервер присылает сразу. Дальше — по изменениям; раз в 10 с без телефонов — поиск интерфейса
                // без драйвера; Poke (сменился порт панели) — проброс заново.
                Task<string> next = Block(s, ct);
                Task poke = nudge.WaitAsync(ct);
                while (!ct.IsCancellationRequested)
                {
                    var done = await Task.WhenAny(next, poke, Task.Delay(DriverScanMs, ct));
                    if (done == next)
                    {
                        string payload = await next;
                        if (payload == null) break;                         // сервер adb закрылся — подключиться снова
                        lock (Gate) lastDevices = Parse(payload);
                        next = Block(s, ct);
                    }
                    else if (done == poke) { lock (Gate) reversed.Clear(); poke = nudge.WaitAsync(ct); }
                    else { bool none; lock (Gate) none = lastDevices.Count == 0; if (!none) continue; }
                    await Apply(ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;
                lock (Gate) reversed.Clear();
                Set(Cable.NotConnected, "", L.F("Нет связи с adb: {0}", ex.Message));
            }
            await Wait(pause, ct);
            pause = Math.Min(pause * 2, 10_000);
        }
    }

    private static async Task Wait(int ms, CancellationToken ct) { try { await Task.Delay(ms, ct); } catch (OperationCanceledException) { } }

    /// <summary>Пробросы для телефонов в состоянии device и итоговое состояние строки.</summary>
    private static async Task Apply(CancellationToken ct)
    {
        List<(string Serial, string State)> list; int port, tls;
        lock (Gate)
        {
            list = lastDevices; port = pcPort; tls = pcTls;
            if (reversedPort != port || reversedTls != tls) { reversed.Clear(); reversedPort = port; reversedTls = tls; }
            reversed.IntersectWith(list.Where(d => d.State == "device").Select(d => d.Serial));
        }
        string working = null, fail = null;
        foreach (var d in list.Where(d => d.State == "device"))
        {
            bool have; lock (Gate) have = reversed.Contains(d.Serial);
            if (!have)
            {
                string why = await Reverse(d.Serial, Pairs(port, tls), remove: false, ct);
                if (why == null) { lock (Gate) reversed.Add(d.Serial); Log.Info($"панель: кабель — проброс {d.Serial} → порт {port}"); }
                else { fail = why; continue; }
            }
            working ??= d.Serial;
        }
        string names = working != null || list.Count > 0 ? await Models(ct) : "";
        string Name(string serial) => ModelOf(names, serial) ?? serial;
        var decided = Decide(list, working != null, () => list.Count == 0 && host?.Live()?.Recording != true && DriverMissing());
        string about = decided switch
        {
            Cable.Working => Name(working),
            Cable.Unauthorized => Name(list.First(d => d.State is "unauthorized" or "authorizing").Serial),
            _ => list.Count > 0 ? Name(list[0].Serial) : "",
        };
        Set(decided == Cable.NotConnected && fail != null ? Cable.Failed : decided, about, decided == Cable.NotConnected && fail != null ? fail : "");
    }

    /// <summary>Порты телефона для проброса: порт панели по умолчанию и фактический порт (если он съехал), оба — на фактический.</summary>
    internal static int[] PortsFor(int port) => port <= 0 ? Array.Empty<int>() : port == PhonePort ? new[] { PhonePort } : new[] { PhonePort, port };

    /// <summary>
    /// Все пробросы «порт телефона → порт панели»: http (8765 и фактический) и TLS (8766 и фактический), если TLS работает.
    /// По кабелю приложение, знающее отпечаток, открывает https://127.0.0.1:&lt;TLS&gt; — подменить его программе на телефоне нельзя.
    /// </summary>
    internal static (int Phone, int Pc)[] Pairs(int port, int tls)
    {
        var list = PortsFor(port).Select(p => (p, port)).ToList();
        if (tls > 0)
            foreach (int p in tls == PhonePort + 1 ? new[] { tls } : new[] { PhonePort + 1, tls })
                if (list.All(x => x.p != p)) list.Add((p, tls));
        return list.ToArray();
    }

    /// <summary>
    /// Итог по списку телефонов сервера adb: проброс есть — работает; телефон ждёт ответа «Разрешить отладку» — разрешите;
    /// телефонов нет, а интерфейс ADB без драйвера есть — нужен драйвер; иначе — не подключён.
    /// </summary>
    internal static Cable Decide(IReadOnlyList<(string Serial, string State)> devices, bool working, Func<bool> driverMissing)
    {
        if (working) return Cable.Working;
        if (devices.Any(d => d.State is "unauthorized" or "authorizing")) return Cable.Unauthorized;
        if (devices.Count == 0 && driverMissing()) return Cable.NeedDriver;
        return Cable.NotConnected;
    }

    /// <summary>Список track-devices / devices: строки «серийный\tсостояние».</summary>
    internal static List<(string Serial, string State)> Parse(string payload)
    {
        var list = new List<(string, string)>();
        foreach (var line in (payload ?? "").Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 2 || parts[0].Length == 0 || parts[0].Length > 128) continue;
            list.Add((parts[0], parts[1].Trim()));
        }
        return list;
    }

    /// <summary>Модель телефона из ответа host:devices-l («serial  device product:… model:Pixel_7 …»): «Pixel 7»; null — нет.</summary>
    internal static string ModelOf(string devicesL, string serial)
    {
        foreach (var line in (devicesL ?? "").Split('\n'))
        {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0] != serial) continue;
            var m = parts.FirstOrDefault(p => p.StartsWith("model:", StringComparison.Ordinal));
            if (m == null || m.Length <= 6) return null;
            string name = m[6..].Replace('_', ' ');
            return Regex.IsMatch(name, @"^[\p{L}\p{N} .()+-]{1,60}$") ? name : null;
        }
        return null;
    }

    // ───────────── Протокол сервера adb (127.0.0.1:5037) ─────────────

    private static async Task<TcpClient> Open(CancellationToken ct)
    {
        var c = new TcpClient { NoDelay = true };
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(1500);
            await c.ConnectAsync(IPAddress.Loopback, ServerPort, t.Token);
            return c;
        }
        catch { c.Dispose(); throw; }
    }

    /// <summary>Запрос: длина четырьмя шестнадцатеричными цифрами и сама команда.</summary>
    internal static byte[] Frame(string command) => Encoding.ASCII.GetBytes(command.Length.ToString("x4") + command);

    private static async Task Say(Stream s, string command, CancellationToken ct) => await s.WriteAsync(Frame(command), ct);

    private static async Task<bool> Exactly(Stream s, byte[] buf, CancellationToken ct)
    {
        int have = 0;
        while (have < buf.Length)
        {
            int read = await s.ReadAsync(buf.AsMemory(have), ct);
            if (read == 0) return false;
            have += read;
        }
        return true;
    }

    /// <summary>OKAY — да; FAIL и текст — нет; обрыв — исключение.</summary>
    private static async Task<(bool Ok, string Message)> Reply(Stream s, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await Exactly(s, head, ct)) throw new IOException(L.T("сервер adb закрыл соединение"));
        string h = Encoding.ASCII.GetString(head);
        if (h == "OKAY") return (true, "");
        if (h != "FAIL") throw new IOException(L.T("непонятный ответ сервера adb"));
        return (false, await Block(s, ct) ?? "");
    }

    /// <summary>Блок: длина четырьмя шестнадцатеричными цифрами и данные (не больше 64 КБ). null — соединение закрыто.</summary>
    private static async Task<string> Block(Stream s, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await Exactly(s, head, ct)) return null;
        if (!int.TryParse(Encoding.ASCII.GetString(head), System.Globalization.NumberStyles.HexNumber, null, out int len) || len < 0 || len > 65535)
            throw new IOException(L.T("непонятный ответ сервера adb"));
        var body = new byte[len];
        if (!await Exactly(s, body, ct)) return null;
        return Encoding.UTF8.GetString(body);
    }

    private static async Task<string> Query(string command, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(3000);
        using var c = await Open(t.Token);
        var s = c.GetStream();
        await Say(s, command, t.Token);
        var (ok, msg) = await Reply(s, t.Token);
        return ok ? await Block(s, t.Token) : throw new IOException(msg);
    }

    private static async Task<bool> ServerAlive(CancellationToken ct)
    {
        try { return await Query("host:version", ct) != null; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    private static async Task<string> Models(CancellationToken ct)
    {
        try { return await Query("host:devices-l", ct) ?? ""; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return ""; }
    }

    /// <summary>
    /// adb -s serial reverse tcp:&lt;порт телефона&gt; tcp:&lt;порт панели&gt; (или снять: reverse --remove) по протоколу сервера:
    /// host:transport:&lt;serial&gt;, затем reverse:forward:… — ответ OKAY (служба открыта) и OKAY (проброс поставлен). null — получилось.
    /// </summary>
    private static async Task<string> Reverse(string serial, (int Phone, int Pc)[] pairs, bool remove, CancellationToken ct)
    {
        foreach (var (phone, port) in pairs)
        {
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(4000);
                using var c = await Open(t.Token);
                var s = c.GetStream();
                await Say(s, "host:transport:" + serial, t.Token);
                var (ok, msg) = await Reply(s, t.Token);
                if (!ok) return msg.Length > 0 ? msg : L.T("телефон недоступен");
                await Say(s, remove ? $"reverse:killforward:tcp:{phone}" : $"reverse:forward:tcp:{phone};tcp:{port}", t.Token);
                (ok, msg) = await Reply(s, t.Token);
                if (ok) (ok, msg) = await Reply(s, t.Token);
                if (!ok && !remove) return msg.Length > 0 ? msg : L.T("проброс не поставлен");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { if (!remove) return ex.Message; }
        }
        return null;
    }

    // ───────────── Запуск adb без прав администратора ─────────────

    /// <summary>adb start-server обычным пользователем. null — сервер поднят.</summary>
    private static string StartServer(string adb)
    {
        if (string.Equals(adb, OwnAdb, StringComparison.OrdinalIgnoreCase) && !OwnFilesSigned())
            return L.T("Подпись своей копии adb не прошла проверку — скачайте её заново кнопкой «Подключать по кабелю».");
        var (code, error) = RunUser(adb, "start-server", 20000);
        if (code == 0) return null;
        // Тексты Shell.RunAsUser — русские ключи перевода («оболочка Windows не запущена», «ошибка Windows {0}»…).
        return L.F("adb не запустился: {0}", error.Length > 0 ? L.T(error) : L.F("код {0}", code));
    }

    /// <summary>
    /// Запуск с правами обычного пользователя: из программы с правами администратора — через Shell.RunAsUser (маркер оболочки),
    /// без них — обычным запуском (и так без прав). Не удалось без прав — не запускаем вовсе.
    /// </summary>
    private static (int Code, string Error) RunUser(string exe, string args, int timeoutMs)
    {
        if (Shell.IsAdmin()) return Shell.RunAsUser(exe, args, timeoutMs);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            if (p == null) return (-2, L.T("не запустился"));
            if (!p.WaitForExit(timeoutMs)) return (-1, L.T("команда не завершилась вовремя"));
            return (p.ExitCode, "");
        }
        catch (Exception ex) { return (-2, ex.Message); }
    }

    // ───────────── Где взять adb ─────────────

    private static string OwnFolder => TestOwnFolder ?? Path.Combine(SessionStore.Folder, "adb");
    private static string OwnAdb => Path.Combine(OwnFolder, "adb.exe");

    private static (string Path, long At) adbCache = (null, long.MinValue);

    /// <summary>FindAdb для показа в разделе: не чаще раза в 5 с (поиск проходит PATH и папки WinGet).</summary>
    private static string CachedAdb()
    {
        var c = adbCache;
        if (Environment.TickCount64 - c.At < 5000 && c.At != long.MinValue) return c.Path ?? "";
        string found = FindAdb();
        adbCache = (found, Environment.TickCount64);
        return found ?? "";
    }

    internal static void ForgetCachedAdb() => adbCache = (null, long.MinValue);

    /// <summary>
    /// Найденный adb: сначала у человека, потом своя копия, — и только если adb.exe, AdbWinApi.dll и AdbWinUsbApi.dll рядом
    /// с ним подписаны Google (папка из PATH или C:\platform-tools может быть чьей угодно). null — такого нет.
    /// </summary>
    internal static string FindAdb()
    {
        if (TestAdb != null) return File.Exists(TestAdb) ? TestAdb : null;
        try
        {
            return Candidates(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                              Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), OwnFolder)
                   .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).FirstOrDefault(GoogleSet);
        }
        catch { return null; }
    }

    /// <summary>adb.exe и обе dll в его папке подписаны Google.</summary>
    internal static bool GoogleSet(string adb)
    {
        string dir = Path.GetDirectoryName(adb);
        return dir != null && Wanted.All(w => SignedBy(Path.Combine(dir, w), GoogleSigner, out _));
    }

    /// <summary>
    /// Где искать adb.exe по порядку: Android SDK из переменных ANDROID_HOME и ANDROID_SDK_ROOT, SDK Android Studio
    /// (%LOCALAPPDATA%\Android\Sdk), scrcpy (Scoop, WinGet, Chocolatey), C:\platform-tools, папки PATH и последней — своя копия.
    /// </summary>
    internal static IEnumerable<string> Candidates(Func<string, string> env, string localAppData, string userProfile, string programData, string own)
    {
        foreach (var name in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            if (env(name) is { Length: > 0 } sdk && Path.IsPathRooted(sdk)) yield return Path.Combine(sdk, "platform-tools", "adb.exe");
        if (!string.IsNullOrEmpty(localAppData)) yield return Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe");
        if (!string.IsNullOrEmpty(userProfile)) yield return Path.Combine(userProfile, "scoop", "apps", "scrcpy", "current", "adb.exe");
        foreach (var dir in Glob(Path.Combine(localAppData ?? "", "Microsoft", "WinGet", "Packages"), "Genymobile.scrcpy_*", "scrcpy-win64-*"))
            yield return Path.Combine(dir, "adb.exe");
        foreach (var dir in Glob(Path.Combine(programData ?? "", "chocolatey", "lib", "scrcpy", "tools"), "scrcpy-win64-*", null))
            yield return Path.Combine(dir, "adb.exe");
        yield return @"C:\platform-tools\adb.exe";
        foreach (var raw in (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dir = raw.Trim('"');
            if (Path.IsPathRooted(dir) && dir.IndexOfAny(Path.GetInvalidPathChars()) < 0) yield return Path.Combine(dir, "adb.exe");
        }
        if (!string.IsNullOrEmpty(own)) yield return Path.Combine(own, "adb.exe");
    }

    private static IEnumerable<string> Glob(string root, string first, string second)
    {
        string[] level1;
        try { level1 = Directory.Exists(root) ? Directory.GetDirectories(root, first) : Array.Empty<string>(); } catch { level1 = Array.Empty<string>(); }
        foreach (var d in level1.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (second == null) { yield return d; continue; }
            string[] level2;
            try { level2 = Directory.GetDirectories(d, second); } catch { level2 = Array.Empty<string>(); }
            foreach (var e in level2.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase)) yield return e;
        }
    }

    // ───────────── Скачивание platform-tools ─────────────

    /// <summary>
    /// Скачать архив platform-tools (только https://dl.google.com, в самопроверке — подставной адрес на 127.0.0.1), вынуть
    /// adb.exe, AdbWinApi.dll и AdbWinUsbApi.dll во временную папку, сверить подпись Google у всех трёх и только тогда
    /// положить в свою папку. null — получилось, иначе понятная причина.
    /// </summary>
    internal static async Task<string> Download(CancellationToken ct)
    {
        if (!Uri.TryCreate(DownloadUrl, UriKind.Absolute, out var uri)) return L.T("Неверный адрес загрузки.");
        bool official = uri.Scheme == Uri.UriSchemeHttps && uri.Host == "dl.google.com";
        bool local = uri.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip) && DownloadUrl != OfficialUrl;
        if (!official && !local) return L.T("Скачивать можно только с сайта Google.");
        string temp = Path.Combine(Path.GetDirectoryName(OwnFolder)!, "adb-new-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            byte[] zip;
            using (var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = !local }) { Timeout = TimeSpan.FromMinutes(3) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("PulsePC");
                using var r = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!r.IsSuccessStatusCode) return L.F("Сайт Google ответил: {0}.", (int)r.StatusCode);
                if (r.Content.Headers.ContentLength is long len && len > MaxZipBytes) return L.T("Архив слишком большой — это не platform-tools.");
                await using var body = await r.Content.ReadAsStreamAsync(ct);
                using var memory = new MemoryStream();
                var buf = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buf, ct)) > 0)
                {
                    memory.Write(buf, 0, read);
                    if (memory.Length > MaxZipBytes) return L.T("Архив слишком большой — это не platform-tools.");
                }
                zip = memory.ToArray();
            }
            Directory.CreateDirectory(temp);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                foreach (var e in archive.Entries)
                {
                    // Только три файла и только из корня platform-tools: «../», вложенные папки и прочее не распаковываются вовсе.
                    string name = e.FullName.Replace('\\', '/');
                    string want = Wanted.FirstOrDefault(w => string.Equals(name, "platform-tools/" + w, StringComparison.OrdinalIgnoreCase));
                    if (want == null || !found.Add(want)) continue;
                    if (e.Length > MaxFileBytes) return L.T("Архив повреждён.");
                    await using var src = e.Open();
                    await using var dst = File.Create(Path.Combine(temp, want));
                    await src.CopyToAsync(dst, ct);
                }
            }
            if (found.Count != Wanted.Length) return L.T("В архиве нет adb — это не platform-tools.");
            foreach (var w in Wanted)
                if (!SignedBy(Path.Combine(temp, w), GoogleSigner, out string why))
                    return L.F("Файл {0} не прошёл проверку подписи Google ({1}) — ничего не установлено.", w, why);
            // Подпись в порядке — заменяем свою копию целиком.
            string own = OwnFolder;
            if (Directory.Exists(own)) Directory.Delete(own, true);
            Directory.Move(temp, own);
            ForgetCachedAdb();
            Log.Info("панель: кабель — adb из platform-tools установлен в " + own);
            return null;
        }
        catch (OperationCanceledException) { return L.T("Скачивание прервано."); }
        catch (HttpRequestException ex) { return L.F("Не удалось скачать: {0}", ex.Message); }
        catch (InvalidDataException) { return L.T("Архив повреждён."); }
        catch (Exception ex) { return L.F("Не удалось установить adb: {0}", ex.Message); }
        finally { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { } }
    }

    /// <summary>Своя копия на месте и все три файла подписаны Google.</summary>
    private static bool OwnFilesSigned() => GoogleSet(OwnAdb);

    // ───────────── Подпись Authenticode ─────────────

    /// <summary>
    /// У файла действительная подпись Authenticode (WinVerifyTrust, без сети: отзыв не проверяется) и подписант — организация
    /// signer (CN и O сертификата). why — причина отказа.
    /// </summary>
    internal static bool SignedBy(string path, string signer, out string why)
    {
        why = "";
        if (!File.Exists(path)) { why = L.T("файла нет"); return false; }
        int code = VerifyTrust(path);
        if (code != 0) { why = L.F("подпись недействительна, код 0x{0:X8}", code); return false; }
        try
        {
#pragma warning disable SYSLIB0057
            using var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            string cn = c.GetNameInfo(X509NameType.SimpleName, false) ?? "";
            bool org = Regex.IsMatch(c.Subject, @"(^|,\s*)O=""?" + Regex.Escape(signer) + @"""?(,|$)");
            if (cn == signer && org) return true;
            why = L.F("подписал «{0}»", cn);
            return false;
        }
        catch (Exception ex) { why = ex.Message; return false; }
    }

    private static int VerifyTrust(string path)
    {
        IntPtr pathPtr = Marshal.StringToCoTaskMemUni(path);
        var file = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = pathPtr };
        IntPtr filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(), dwUIChoice = 2 /* WTD_UI_NONE */, fdwRevocationChecks = 0 /* WTD_REVOKE_NONE */,
                dwUnionChoice = 1 /* WTD_CHOICE_FILE */, pFile = filePtr, dwStateAction = 0 /* WTD_STATEACTION_IGNORE */,
                dwProvFlags = 0x10 | 0x1000,          // WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL: без обращений в сеть
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");      // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(new IntPtr(-1) /* INVALID_HANDLE_VALUE: без окон */, ref action, ref data);
        }
        finally { Marshal.FreeHGlobal(filePtr); Marshal.FreeCoTaskMem(pathPtr); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo { public uint cbStruct; public IntPtr pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice; public uint fdwRevocationChecks;
        public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference;
        public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    // ───────────── Драйвер: интерфейс ADB без драйвера ─────────────

    /// <summary>
    /// Подключён интерфейс ADB (совместимый код USB\Class_ff&amp;SubClass_42&amp;Prot_01), а драйвера у него нет (код проблемы
    /// устройства не 0): телефон по USB виден, но adb его не видит — нужен драйвер производителя. Только чтение (SetupAPI).
    /// </summary>
    private static bool AdbInterfaceWithoutDriver()
    {
        IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, 0x2 | 0x4);       // подключённые устройства всех классов
        if (set == new IntPtr(-1)) return false;
        try
        {
            for (uint i = 0; ; i++)
            {
                var info = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref info)) break;
                var ids = Prop(set, ref info, DeviceKey, 4, out uint type);          // DEVPKEY_Device_CompatibleIds
                if (ids == null || type != 0x2012 || !IsAdbInterface(Encoding.Unicode.GetString(ids))) continue;
                var problem = Prop(set, ref info, ProblemKey, 3, out type);       // DEVPKEY_Device_ProblemCode
                if (problem is { Length: >= 4 } && type == 0x7 && BitConverter.ToUInt32(problem, 0) != 0) return true;
            }
        }
        catch { }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return false;
    }

    /// <summary>В списке совместимых кодов есть интерфейс ADB (класс FF, подкласс 42, протокол 01).</summary>
    internal static bool IsAdbInterface(string compatibleIds) =>
        (compatibleIds ?? "").Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(x => x.Equals(@"USB\Class_ff&SubClass_42&Prot_01", StringComparison.OrdinalIgnoreCase));

    private static readonly Guid DeviceKey = new("a45c254e-df1c-4efd-8020-67d146a850e0"), ProblemKey = new("4340a6c5-93fa-4706-972c-7b648008a5a7");

    private static byte[] Prop(IntPtr set, ref SpDevinfoData info, Guid g, uint pid, out uint type)
    {
        var key = new DevPropKey { fmtid = g, pid = pid };
        var buf = new byte[2048];
        if (!SetupDiGetDeviceProperty(set, ref info, ref key, out type, buf, (uint)buf.Length, out uint size, 0)) return null;
        return buf[..(int)Math.Min(size, (uint)buf.Length)];
    }

    [StructLayout(LayoutKind.Sequential)] private struct DevPropKey { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] private struct SpDevinfoData { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevinfoData data);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", SetLastError = true)]
    private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SpDevinfoData data, ref DevPropKey key, out uint type, byte[] buffer, uint size, out uint required, uint flags);

    // ───────────── Проба (--panel-probe-server --adb) ─────────────

    /// <summary>Проба: следить за телефонами и пробрасывать на порт проверочного сервера (настройки программы не трогаются).</summary>
    internal static void StartForProbe(int port, int tls = 0)
    {
        lock (Gate) { testOn = true; probePort = port; probeTls = tls; }
        Sync();
    }

    internal static void StopForProbe()
    {
        lock (Gate) testOn = false;
        Sync();
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Без настоящего телефона и без сети: подставной сервер adb (протокол на 127.0.0.1) — состояния, проброс на фактический
    /// порт, повтор после переподключения и смены порта, снятие проброса; подставной сервер загрузки — архив с неподписанными
    /// файлами и с чужой подписью не ставится, лишние файлы и «../» не распаковываются, с подписью Google (файлы adb, уже
    /// стоящие на этом ПК, если есть) — ставятся только три файла; проверка подписи — на файле Microsoft и неподписанном.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        var notes = new List<string>();
        string trace = Environment.GetEnvironmentVariable("PULSEPC_TRACE_ADB");
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); if (trace != null) File.AppendAllText(trace, DateTime.Now.ToString("HH:mm:ss.fff ") + (ok ? "ok " : "FAIL ") + what + " " + detail + Environment.NewLine); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-adb-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepDriver = DriverMissing;
        string keepUrl = DownloadUrl;
        int keepPort = ServerPort;
        string realAdb = FindAdb();
        FakeAdb fake = null;
        FakeHttp web = null;
        try
        {
            // Чистые части
            Check("запрос сервера adb: длина четырьмя hex-цифрами", Encoding.ASCII.GetString(Frame("host:version")) == "000chost:version");
            var parsed = Parse("emulator-5554\tdevice\nR58N\tunauthorized\r\n\nплохая строка\n");
            Check("разбор списка телефонов", parsed.Count == 2 && parsed[0] == ("emulator-5554", "device") && parsed[1] == ("R58N", "unauthorized"));
            Check("модель из devices -l", ModelOf("emulator-5554          device product:sdk model:Pixel_7 device:emu64 transport_id:1\n", "emulator-5554") == "Pixel 7"
                && ModelOf("R58N unauthorized usb:1-1 transport_id:2", "R58N") == null && ModelOf("x device model:<b>", "x") == null);
            var none = new List<(string, string)>();
            Check("состояния: работает / разрешите / драйвер / не подключён",
                Decide(new[] { ("a", "device") }, true, () => true) == Cable.Working
                && Decide(new[] { ("a", "unauthorized") }, false, () => true) == Cable.Unauthorized
                && Decide(new[] { ("a", "authorizing") }, false, () => false) == Cable.Unauthorized
                && Decide(none, false, () => true) == Cable.NeedDriver && Decide(none, false, () => false) == Cable.NotConnected
                && Decide(new[] { ("a", "offline") }, false, () => true) == Cable.NotConnected);
            Check("порты проброса: 8765 и фактический", PortsFor(8765).SequenceEqual(new[] { 8765 }) && PortsFor(8770).SequenceEqual(new[] { 8765, 8770 }) && PortsFor(0).Length == 0);
            Check("пробросы TLS: 8766 и фактический порт TLS",
                Pairs(8765, 8766).SequenceEqual(new[] { (8765, 8765), (8766, 8766) }) && Pairs(8765, 0).SequenceEqual(new[] { (8765, 8765) })
                && Pairs(8770, 8771).SequenceEqual(new[] { (8765, 8770), (8770, 8770), (8766, 8771), (8771, 8771) }));
            Check("интерфейс ADB по совместимому коду", IsAdbInterface("USB\\Class_ff&SubClass_42&Prot_01\0USB\\Class_ff&SubClass_42\0USB\\Class_ff\0")
                && !IsAdbInterface("USB\\Class_ff&SubClass_42&Prot_03\0") && !IsAdbInterface(null));
            var env = new Dictionary<string, string> { ["ANDROID_HOME"] = @"D:\sdk", ["PATH"] = @"C:\Windows;relative\dir;""C:\Tools"";" };
            var cand = Candidates(k => env.TryGetValue(k, out var v) ? v : null, @"C:\Users\u\AppData\Local", @"C:\Users\u", @"C:\ProgramData", @"C:\own").ToList();
            Check("поиск adb: сначала SDK, потом Android Studio, scrcpy, PATH, своя копия последней",
                cand[0] == @"D:\sdk\platform-tools\adb.exe" && cand[1] == @"C:\Users\u\AppData\Local\Android\Sdk\platform-tools\adb.exe"
                && cand.Contains(@"C:\Users\u\scoop\apps\scrcpy\current\adb.exe") && cand.Contains(@"C:\Windows\adb.exe") && cand.Contains(@"C:\Tools\adb.exe")
                && !cand.Any(c => c.StartsWith("relative")) && cand[^1] == @"C:\own\adb.exe", string.Join(" | ", cand));

            // Подпись Authenticode: файл Microsoft, неподписанный, испорченный
            string ms = new[]
            {
                typeof(object).Assembly.Location,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"),
            }.FirstOrDefault(f => !string.IsNullOrEmpty(f) && File.Exists(f) && SignedBy(f, "Microsoft Corporation", out _));
            Check("файл с подписью Microsoft найден для проверки", ms != null);
            if (ms != null)
            {
                notes.Add("подписанный файл: " + Path.GetFileName(ms));
                Check("подпись Microsoft — не Google", !SignedBy(ms, GoogleSigner, out string why) && why.Contains("Microsoft"), why);
                string bent = Path.Combine(dir, "bent" + Path.GetExtension(ms));
                var bytes = File.ReadAllBytes(ms);
                bytes[bytes.Length / 3] ^= 0x5A;
                File.WriteAllBytes(bent, bytes);
                Check("испорченный подписанный файл — подпись недействительна", !SignedBy(bent, "Microsoft Corporation", out why) && why.Contains("0x"), why);
            }
            string plain = Path.Combine(dir, "plain.exe");
            File.WriteAllBytes(plain, System.Security.Cryptography.RandomNumberGenerator.GetBytes(4096));
            Check("неподписанный файл — отказ", !SignedBy(plain, GoogleSigner, out _) && !SignedBy(plain, "Microsoft Corporation", out _) && !SignedBy(Path.Combine(dir, "нет.exe"), GoogleSigner, out _));
            string googleDir = realAdb != null ? Path.GetDirectoryName(realAdb) : null;
            Check("найденный adb — только с подписью Google у adb.exe и обеих dll", realAdb == null || GoogleSet(realAdb));
            Check("неподписанный «adb.exe» не считается найденным", !GoogleSet(plain));
            notes.Add(googleDir != null ? "adb с подписью Google на этом ПК: " + realAdb : "adb с подписью Google на этом ПК не найден — установка подписанного архива пропущена");

            // Загрузка с подставного сервера
            TestOwnFolder = Path.Combine(dir, "data", "adb");
            Directory.CreateDirectory(Path.Combine(dir, "data"));
            web = new FakeHttp();
            byte[] Zip(Action<ZipArchive> fill)
            {
                using var m = new MemoryStream();
                using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) fill(z);
                return m.ToArray();
            }
            void Put(ZipArchive z, string name, byte[] data) { using var e = z.CreateEntry(name).Open(); e.Write(data); }
            byte[] Junk() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(2048);
            web.Files["/unsigned.zip"] = Zip(z =>
            {
                foreach (var w in Wanted) Put(z, "platform-tools/" + w, Junk());
                Put(z, "platform-tools/fastboot.exe", Junk()); Put(z, "../evil.exe", Junk()); Put(z, "platform-tools/sub/adb.exe", Junk());
            });
            if (ms != null)
                web.Files["/foreign.zip"] = Zip(z => { foreach (var w in Wanted) Put(z, "platform-tools/" + w, File.ReadAllBytes(ms)); });
            web.Files["/noadb.zip"] = Zip(z => Put(z, "platform-tools/fastboot.exe", Junk()));
            web.Files["/notzip.zip"] = Junk();
            // Самопроверка идёт в потоке окна: Download — в пуле, иначе его продолжения ждали бы занятый поток окна.
            string Get(string path) { DownloadUrl = $"http://127.0.0.1:{web.Port}{path}"; return Task.Run(() => Download(CancellationToken.None)).GetAwaiter().GetResult(); }
            bool Clean() => !Directory.Exists(TestOwnFolder) && !Directory.EnumerateFiles(dir, "evil.exe", SearchOption.AllDirectories).Any()
                            && !Directory.EnumerateDirectories(Path.Combine(dir, "data"), "adb-new-*").Any();
            string r1 = Get("/unsigned.zip");
            Check("архив с неподписанными файлами не ставится", r1 != null && r1.Contains("adb.exe") && r1.Contains("Google") && Clean(), r1);
            if (ms != null)
            {
                string r2 = Get("/foreign.zip");
                Check("архив с подписью не Google не ставится", r2 != null && r2.Contains("Google") && Clean(), r2);
            }
            string r3 = Get("/noadb.zip");
            Check("архив без adb — отказ", r3 != null && Clean(), r3);
            string r4 = Get("/notzip.zip");
            Check("не архив — отказ", r4 != null && Clean(), r4);
            string r5 = Get("/missing.zip");
            Check("404 — понятный отказ", r5 != null && r5.Contains("404") && Clean(), r5);
            string r6 = Get("/big.zip");
            Check("архив больше 64 МБ — отказ без скачивания", r6 != null && Clean(), r6);
            foreach (var bad in new[] { "http://example.com/platform-tools.zip", "https://dl.google.com.evil.example/x.zip", "ftp://dl.google.com/x.zip", "http://dl.google.com/android/repository/platform-tools-latest-windows.zip" })
            {
                DownloadUrl = bad;
                int before = web.Hits;
                string r = Task.Run(() => Download(CancellationToken.None)).GetAwaiter().GetResult();
                Check("скачивание только с https://dl.google.com: " + bad, r != null && r.Contains("Google") && web.Hits == before, r);
            }
            if (googleDir != null)
            {
                web.Files["/signed.zip"] = Zip(z =>
                {
                    foreach (var w in Wanted) Put(z, "platform-tools/" + w, File.ReadAllBytes(Path.Combine(googleDir, w)));
                    Put(z, "platform-tools/fastboot.exe", Junk()); Put(z, "../evil.exe", Junk()); Put(z, "platform-tools/NOTICE.txt", Junk());
                });
                string r7 = Get("/signed.zip");
                var put = Directory.Exists(TestOwnFolder) ? Directory.GetFiles(TestOwnFolder).Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray() : Array.Empty<string>();
                Check("архив с подписью Google: ставятся ровно три файла", r7 == null && put.SequenceEqual(Wanted.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)
                    && OwnFilesSigned() && !Directory.EnumerateFiles(dir, "evil.exe", SearchOption.AllDirectories).Any(), (r7 ?? "") + " " + string.Join(",", put));
                File.WriteAllBytes(Path.Combine(TestOwnFolder, "AdbWinApi.dll"), Junk());
                Check("подменённая своя копия — запуск отклоняется", StartServer(OwnAdb) is string refuse && refuse.Contains("adb"));
                Check("подменённая своя копия не считается найденной — «Подключать по кабелю» скачает заново", !GoogleSet(OwnAdb));
                Directory.Delete(TestOwnFolder, true);
            }

            // Слежение на подставном сервере adb
            fake = new FakeAdb();
            ServerPort = fake.Port;
            TestAdb = plain;            // «найденный» adb; сервер уже работает, поэтому он не запускается
            bool driver = false;
            DriverMissing = () => driver;
            Task.Run(async () =>
            {
                async Task<bool> Until(Func<bool> p, int ms = 5000)
                {
                    var w = Stopwatch.StartNew();
                    while (!p()) { if (w.ElapsedMilliseconds > ms) return false; await Task.Delay(30); }
                    return true;
                }
                Cable Now() => Snapshot().State;
                int Count(string s) => fake.Log.Count(x => x == s);

                StartForProbe(47001);
                Check("без телефонов — «не подключён»", await Until(() => Now() == Cable.NotConnected), Now().ToString());
                driver = true; fake.Push("");
                Check("интерфейс ADB без драйвера — «нужен драйвер»", await Until(() => Now() == Cable.NeedDriver), Now().ToString());
                driver = false;
                fake.Push("emulator-5554\tunauthorized\n");
                Check("телефон ждёт ответа — «разрешите отладку»", await Until(() => Now() == Cable.Unauthorized && Snapshot().Device == "emulator-5554"), Now() + " " + Snapshot().Device);
                Check("пока не разрешено — проброса нет", !fake.Log.Any(x => x.Contains("reverse:forward")));
                fake.DevicesL = "emulator-5554          device product:sdk model:Pixel_7 device:emu64 transport_id:1\n";
                fake.Push("emulator-5554\tdevice\n");
                Check("разрешено — проброс tcp:8765 на фактический порт и «работает»",
                    await Until(() => Now() == Cable.Working && Count("emulator-5554 reverse:forward:tcp:8765;tcp:47001") == 1 && Count("emulator-5554 reverse:forward:tcp:47001;tcp:47001") == 1),
                    Now() + " " + string.Join(" | ", fake.Log));
                Check("в состоянии — модель телефона", Snapshot().Device == "Pixel 7", Snapshot().Device);
                fake.Push("emulator-5554\tdevice\n");
                await Task.Delay(300);
                Check("тот же список — проброс не повторяется", Count("emulator-5554 reverse:forward:tcp:8765;tcp:47001") == 1);
                fake.Push("");
                Check("кабель вынут — «не подключён»", await Until(() => Now() == Cable.NotConnected));
                fake.Push("emulator-5554\tdevice\n");
                Check("кабель снова — проброс заново", await Until(() => Count("emulator-5554 reverse:forward:tcp:8765;tcp:47001") == 2 && Now() == Cable.Working));
                StartForProbe(47002, 47003);
                Check("порт панели сменился — проброс на новый порт и на порт TLS",
                    await Until(() => Count("emulator-5554 reverse:forward:tcp:8765;tcp:47002") == 1 && Count("emulator-5554 reverse:forward:tcp:8766;tcp:47003") == 1
                                      && Count("emulator-5554 reverse:forward:tcp:47003;tcp:47003") == 1 && Now() == Cable.Working),
                    string.Join(" | ", fake.Log.TakeLast(4)));
                int tracks = Count("host:track-devices");
                fake.DropTrackers();
                Check("сервер adb перезапустился — слежение и проброс восстановлены",
                    await Until(() => Count("host:track-devices") > tracks && Count("emulator-5554 reverse:forward:tcp:8765;tcp:47002") == 2, 8000), string.Join(" | ", fake.Log.TakeLast(4)));
                fake.Refuse = "device offline";
                fake.Push("emulator-5555\tdevice\n");
                Check("проброс не поставился — состояние с причиной", await Until(() => Now() == Cable.Failed && Snapshot().Problem.Contains("device offline")), Now() + " " + Snapshot().Problem);
                fake.Refuse = null;
                fake.Push("emulator-5554\tdevice\n");
                await Until(() => Now() == Cable.Working);
                StopForProbe();
                Check("выключено — проброс снят, «выключено»", await Until(() => Now() == Cable.Off && fake.Log.Any(x => x == "emulator-5554 reverse:killforward:tcp:8765")),
                    string.Join(" | ", fake.Log.TakeLast(3)));
            }).Wait(60000);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            try { StopForProbe(); } catch { }
            fake?.Dispose(); web?.Dispose();
            DriverMissing = keepDriver; DownloadUrl = keepUrl; ServerPort = keepPort; TestAdb = null; TestOwnFolder = null;
            ForgetCachedAdb();
            lock (Gate) { problem = ""; device = ""; state = Cable.Off; }
            try { Directory.Delete(dir, true); } catch { }
        }
        string info = notes.Count > 0 ? " [" + string.Join("; ", notes) + "]" : "";
        return fails.Count == 0 ? $"OK ({n} проверок){info}" : "FAIL: " + string.Join("; ", fails) + info;
    }

    /// <summary>Подставной сервер adb: host:version, host:track-devices (список по Push), host:devices-l, transport + reverse.</summary>
    private sealed class FakeAdb : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> trackers = new();
        private readonly CancellationTokenSource stop = new();
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Log = new();
        public volatile string Devices = "", DevicesL = "", Refuse;
        public int Port { get; }

        public FakeAdb()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync(stop.Token); } catch { return; }
                _ = Task.Run(() => Serve(c));
            }
        }

        private static async Task<string> Read(Stream s)
        {
            var head = new byte[4];
            if (!await Exactly(s, head, CancellationToken.None)) return null;
            var body = new byte[int.Parse(Encoding.ASCII.GetString(head), System.Globalization.NumberStyles.HexNumber)];
            return await Exactly(s, body, CancellationToken.None) ? Encoding.ASCII.GetString(body) : null;
        }

        private static byte[] Okay(string block = null) => Encoding.ASCII.GetBytes("OKAY" + (block == null ? "" : Encoding.UTF8.GetByteCount(block).ToString("x4") + block));

        private async Task Serve(TcpClient c)
        {
            bool keep = false;
            try
            {
                var s = c.GetStream();
                string cmd = await Read(s);
                if (cmd == null) return;
                Log.Enqueue(cmd);
                if (cmd == "host:version") await s.WriteAsync(Okay("0029"));
                else if (cmd == "host:devices-l") await s.WriteAsync(Okay(DevicesL));
                else if (cmd == "host:track-devices")
                {
                    lock (trackers) { trackers.Add(c); keep = true; }
                    await s.WriteAsync(Okay(Devices));
                }
                else if (cmd.StartsWith("host:transport:", StringComparison.Ordinal))
                {
                    string serial = cmd[15..];
                    await s.WriteAsync(Okay());
                    string next = await Read(s);
                    if (next == null) return;
                    Log.Enqueue(serial + " " + next);
                    string why = Refuse;
                    if (why != null && next.StartsWith("reverse:forward")) await s.WriteAsync(Encoding.ASCII.GetBytes("OKAYFAIL" + why.Length.ToString("x4") + why));
                    else await s.WriteAsync(Encoding.ASCII.GetBytes("OKAYOKAY"));
                }
                else await s.WriteAsync(Encoding.ASCII.GetBytes("FAIL0007unknown"));
            }
            catch { }
            finally { if (!keep) c.Dispose(); }
        }

        public void Push(string list)
        {
            Devices = list;
            TcpClient[] now;
            lock (trackers) now = trackers.ToArray();
            byte[] block = Encoding.ASCII.GetBytes(Encoding.UTF8.GetByteCount(list).ToString("x4") + list);
            foreach (var t in now) try { t.GetStream().Write(block); } catch { }
        }

        public void DropTrackers()
        {
            TcpClient[] now;
            lock (trackers) { now = trackers.ToArray(); trackers.Clear(); }
            foreach (var t in now) try { t.Dispose(); } catch { }
        }

        public void Dispose()
        {
            stop.Cancel();
            try { listener.Stop(); } catch { }
            DropTrackers();
        }
    }

    /// <summary>Подставной сервер загрузки на 127.0.0.1: файлы по пути, /big.zip — заголовок «100 МБ» без тела, прочее — 404.</summary>
    private sealed class FakeHttp : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files = new();
        public int Port { get; }
        public int Hits;

        public FakeHttp()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    TcpClient c;
                    try { c = await listener.AcceptTcpClientAsync(stop.Token); } catch { return; }
                    _ = Task.Run(async () =>
                    {
                        using var _ = c;
                        try
                        {
                            Interlocked.Increment(ref Hits);
                            var s = c.GetStream();
                            var buf = new byte[4096];
                            int have = 0;
                            while (have < buf.Length)
                            {
                                int r = await s.ReadAsync(buf.AsMemory(have));
                                if (r == 0) break;
                                have += r;
                                if (Encoding.ASCII.GetString(buf, 0, have).Contains("\r\n\r\n")) break;
                            }
                            string path = Encoding.ASCII.GetString(buf, 0, have).Split(' ').ElementAtOrDefault(1) ?? "";
                            if (path == "/big.zip")
                                await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: 100000000\r\nConnection: close\r\n\r\n"));
                            else if (Files.TryGetValue(path, out var body))
                            {
                                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                                await s.WriteAsync(body);
                            }
                            else await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                            c.Client.Shutdown(SocketShutdown.Send);
                        }
                        catch { }
                    });
                }
            });
        }

        public void Dispose() { stop.Cancel(); try { listener.Stop(); } catch { } }
    }
}
