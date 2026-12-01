using System.Runtime.InteropServices;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Диспетчер задач на телефоне (план 5а, разбор B6). Право PanelRight.Tasks.
///  • Список — NtQuerySystemInformation(SystemProcessInformation): время процессора, личная память, имя и сеанс из снимка ядра,
///    без открытия процессов (игру под античитом не трогаем). Процессы с одним именем — одной строкой (Chrome — 14 процессов).
///    Тема «tasks» готовится раз в 2 с и только пока на неё кто-то подписан (экран открыт). Значок и имя — из списка программ
///    (AppCatalog) по имени exe.
///  • Скрыты: сеанс 0 (службы и система) и системные процессы по имени (csrss, wininit, smss, services, lsass, winlogon, dwm,
///    svchost…). Сам Пульс ПК — в списке с замком.
///  • tasks.close {id} — WM_CLOSE видимым окнам программы (как крестик); у проводника — только окнам папок, не панели задач.
///    Ответ {windows} — сколько окон попросили закрыться (0 — окон нет, телефон предлагает «Завершить»).
///  • tasks.kill {id, confirm, explorer} — TerminateProcess только с подтверждением (без confirm — value {confirm:true}); проводник —
///    второе подтверждение (explorer:true). Перед завершением процесс открывается: время создания сверяется со снимком (номер
///    не переиспользован), IsProcessCritical — отказ (иначе синий экран), служба — отказ.
///  • Игра в осторожном режиме (античит ядра) не закрывается и не завершается с телефона.
/// </summary>
public static class PanelTasks
{
    public const string Topic = "tasks";
    internal static int PeriodMs = 2000;
    private const int MaxRows = 80;

    /// <summary>Процесс из снимка: номер, имя образа, сеанс, время процессора (100 нс), личная память (байт), время создания.</summary>
    public readonly record struct Proc(int Pid, string Image, int Session, long Cpu, long Memory, long Created);

    // Подмены для проверок: список, система, окна, завершение. Настоящая система в проверках не трогается.
    internal static Func<List<Proc>> Source = Snapshot;
    internal static Func<(double Cpu, long Used, long Total)> SystemSource = SystemNow;
    internal static Func<IReadOnlyCollection<int>, string, int> CloseWindows = PostClose;
    /// <summary>Процесс из снимка всё тот же (время создания совпадает; не открылся или не прочиталось — нет). В проверках — подставной.</summary>
    internal static Func<Proc, bool> StillSame = SameProcess;
    internal static Func<Proc, string> Terminate = TerminateReal;
    internal static Func<long> Clock = () => Environment.TickCount64;
    /// <summary>Сеанс Windows самого Пульс ПК: список и действия — только в нём (не чужие сеансы на этом ПК). В проверках — подставной.</summary>
    internal static Func<int> SelfSession = () => ProcessIdToSessionId((uint)Environment.ProcessId, out uint s) ? (int)s : -1;
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);

    /// <summary>Системные процессы по имени: скрыты и не закрываются (в сеансе пользователя тоже бывают).</summary>
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "secure system", "memory compression", "memcompression", "smss.exe", "csrss.exe", "wininit.exe",
        "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe", "dwm.exe", "fontdrvhost.exe", "svchost.exe", "sihost.exe",
        "taskhostw.exe", "conhost.exe", "ctfmon.exe", "audiodg.exe", "spoolsv.exe", "wudfhost.exe", "dllhost.exe", "searchindexer.exe",
    };

    private static readonly object Gate = new();
    private static Timer timer;
    private static bool running;
    private static int busy;
    private static Dictionary<(int, long), long> prevCpu = new();
    private static long prevAt;

    private static int hooked;

    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.WatchedChanged += Sync;
        PanelHub.CommandFor("tasks.close", PanelRight.Tasks, (who, a) => Close(who.Device, Id(a)));
        PanelHub.CommandFor("tasks.kill", PanelRight.Tasks, (who, a) => Kill(who.Device, Id(a), Flag(a, "confirm"), Flag(a, "explorer")));
    }

    private static string Id(JsonElement a) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static bool Flag(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    // ───────────── Тема ─────────────

    /// <summary>Тема нужна — таймер раз в PeriodMs; не нужна — стоит (при закрытом экране ПК ничего не считает).</summary>
    private static void Sync()
    {
        bool want = PanelHub.Watched().Contains(Topic);
        lock (Gate)
        {
            if (want == running) return;
            running = want;
            // Первый замер — только опора для процентов (без рассылки); первая рассылка через 0,6 с уже с процентами.
            if (want) { timer ??= new Timer(_ => Tick()); Task.Run(() => { try { Build(); } catch { } }); timer.Change(Math.Min(600, PeriodMs), PeriodMs); }
            else { timer?.Change(Timeout.Infinite, Timeout.Infinite); prevCpu = new(); prevAt = 0; }
        }
    }

    private static void Tick()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try { PanelHub.Publish(Topic, Build()); }
        catch (Exception ex) { Log.Error("диспетчер: список процессов", ex); }
        finally { Volatile.Write(ref busy, 0); }
    }

    /// <summary>Строка списка: программа (процессы одного имени).</summary>
    public sealed record Row(string Id, string Name, string Icon, double Cpu, long Mem, int N, bool Lock, bool Explorer, bool Game);

    /// <summary>Данные темы: процессор всего, память занята и всего, строки (тяжёлые по процессору сверху).</summary>
    internal static object Build()
    {
        var procs = Source() ?? new List<Proc>();
        long now = Clock();
        Dictionary<(int, long), long> prev;
        long was;
        lock (Gate) { prev = prevCpu; was = prevAt; }
        double span = was > 0 ? Math.Max(1, now - was) * 10_000.0 * Environment.ProcessorCount : 0;     // 100 нс на все ядра
        var next = new Dictionary<(int, long), long>(procs.Count);
        var groups = new Dictionary<string, (double Cpu, long Mem, int N, bool Lock, bool Game)>(StringComparer.OrdinalIgnoreCase);
        int self = Environment.ProcessId;
        foreach (var p in procs)
        {
            next[(p.Pid, p.Created)] = p.Cpu;
            if (Hidden(p)) continue;
            double cpu = span > 0 && prev.TryGetValue((p.Pid, p.Created), out long c0) ? Math.Max(0, (p.Cpu - c0) * 100.0 / span) : 0;
            groups.TryGetValue(p.Image, out var g);
            groups[p.Image] = (g.Cpu + cpu, g.Mem + p.Memory, g.N + 1, g.Lock || p.Pid == self || IsPulse(p.Image), g.Game || CautiousMode.Protects(p.Pid));
        }
        lock (Gate) { prevCpu = next; prevAt = now; }
        var apps = AppsByExe();
        var rows = groups.Select(kv =>
        {
            apps.TryGetValue(kv.Key, out var app);
            string name = app?.Name ?? Pretty(kv.Key);
            return new Row(kv.Key.ToLowerInvariant(), name, app?.Id ?? "", Math.Round(kv.Value.Cpu, 1), kv.Value.Mem, kv.Value.N, kv.Value.Lock,
                kv.Key.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase), kv.Value.Game);
        }).OrderByDescending(r => r.Cpu).ThenByDescending(r => r.Mem).Take(MaxRows).ToList();
        var sys = SystemSource();
        return new { cpu = Math.Round(sys.Cpu, 1), used = sys.Used, total = sys.Total, list = rows };
    }

    private static bool IsPulse(string image) => image.Equals("PulsePC.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Скрыт из списка и не закрывается: сеанс 0 (службы, система), системное имя, процесс без имени.</summary>
    internal static bool Hidden(Proc p) => p.Pid <= 4 || p.Session == 0 || p.Session != SelfSession() || string.IsNullOrEmpty(p.Image) || SystemNames.Contains(p.Image);

    private static string Pretty(string image)
    {
        string n = image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image[..^4] : image;
        return n.Length > 0 ? char.ToUpperInvariant(n[0]) + n[1..] : image;
    }

    private static IReadOnlyList<AppEntry> appsSeen;
    private static Dictionary<string, AppEntry> appsByExe = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Программы из списка (AppCatalog) по имени exe: значок и понятное имя. Перестраивается, когда список поменялся.</summary>
    private static Dictionary<string, AppEntry> AppsByExe()
    {
        var all = AppCatalog.All();
        if (ReferenceEquals(all, appsSeen)) return appsByExe;
        var d = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in all ?? Array.Empty<AppEntry>())
        {
            string t = e.Target ?? "";
            if (!t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            string exe;
            try { exe = Path.GetFileName(t); } catch { continue; }
            d.TryAdd(exe, e);
        }
        appsSeen = all; appsByExe = d;
        return d;
    }

    // ───────────── Закрыть и завершить ─────────────

    /// <summary>Процессы строки id, которые можно трогать с телефона (иначе PanelError с причиной).</summary>
    private static List<Proc> Targets(string id, bool forKill)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 260) throw new PanelError(L.T("Такой программы нет."));
        if (SystemNames.Contains(id)) throw new PanelError(L.T("Системные процессы с телефона не закрываются."));
        if (IsPulse(id)) throw new PanelError(L.T("Пульс ПК с телефона не закрывается."));
        var all = (Source() ?? new List<Proc>()).Where(p => p.Image.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (all.Count == 0) throw new PanelError(L.T("Программа уже закрыта."));
        if (all.Any(p => p.Pid == Environment.ProcessId)) throw new PanelError(L.T("Пульс ПК с телефона не закрывается."));
        if (all.Any(p => CautiousMode.Protects(p.Pid)))
            throw new PanelError(L.T("Это игра с античитом: с телефона её не закрыть — выйдите из неё в самой игре."));
        var mine = all.Where(p => !Hidden(p)).ToList();
        if (mine.Count == 0) throw new PanelError(L.T("Системные процессы с телефона не закрываются."));
        return mine;
    }

    internal static object Close(RemoteDevice d, string id)
    {
        var procs = Targets(id, false);
        // Номер мог достаться другому процессу после снимка: окна — только тем, у кого время создания то же (как при «Завершить»).
        var live = procs.Where(p => { try { return StillSame(p); } catch { return false; } }).Select(p => p.Pid).ToHashSet();
        if (live.Count == 0) throw new PanelError(L.T("Программа уже закрыта."));
        int n = CloseWindows(live, id);
        Remote.Note(d?.Name, L.F("Диспетчер: «{0}»", Pretty(id)), n > 0 ? L.T("закрыта") : L.T("окон нет"), Remote.EntryKind.Done, Remote.ActKind.Tasks);
        return new { windows = n };
    }

    internal static object Kill(RemoteDevice d, string id, bool confirm, bool explorerConfirmed)
    {
        var procs = Targets(id, true);
        string name = AppsByExe().TryGetValue(id, out var app) ? app.Name : Pretty(id);
        bool explorer = id.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        if (!confirm) return new { confirm = true, explorer = false, text = L.F("Завершить {0}?", name) };
        if (explorer && !explorerConfirmed)
            return new { confirm = true, explorer = true, text = L.T("Это проводник: пропадут панель задач, «Пуск» и окна папок. Windows обычно запускает его снова сама. Точно завершить?") };
        int done = 0;
        string last = null;
        foreach (var p in procs)
        {
            string err = Terminate(p);
            if (err == null) done++; else last = err;
        }
        Remote.Note(d?.Name, L.F("Диспетчер: «{0}»", name), done > 0 ? L.T("завершена") : last ?? "", done > 0 ? Remote.EntryKind.Done : Remote.EntryKind.Refused, Remote.ActKind.Tasks);
        if (done == 0) throw new PanelError(last ?? L.T("Не получилось завершить."));
        return new { killed = done, of = procs.Count };
    }

    // ───────────── Система (только чтение) ─────────────

    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
    [StructLayout(LayoutKind.Sequential)] private struct MemStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemStatus m);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private static int bufSize = 512 * 1024;

    /// <summary>Снимок процессов ядра — без открытия процессов. 64-битный процесс (смещения SYSTEM_PROCESS_INFORMATION x64).</summary>
    private static List<Proc> Snapshot()
    {
        var list = new List<Proc>(256);
        if (IntPtr.Size != 8) return list;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(bufSize);
            try
            {
                int st = NtQuerySystemInformation(5, buf, bufSize, out int need);
                if (st == unchecked((int)0xC0000004)) { bufSize = Math.Max(bufSize * 2, need + 64 * 1024); continue; }
                if (st != 0) return list;
                long off = 0;
                while (true)
                {
                    IntPtr e = buf + (int)off;
                    int next = Marshal.ReadInt32(e, 0);
                    long privateWs = Marshal.ReadInt64(e, 8);
                    long created = Marshal.ReadInt64(e, 32);
                    long user = Marshal.ReadInt64(e, 40), kernel = Marshal.ReadInt64(e, 48);
                    int nameLen = Marshal.ReadInt16(e, 56) & 0xFFFF;
                    IntPtr namePtr = Marshal.ReadIntPtr(e, 64);
                    int pid = (int)Marshal.ReadInt64(e, 80);
                    int session = Marshal.ReadInt32(e, 100);
                    string image = pid == 0 ? "Idle" : namePtr != IntPtr.Zero && nameLen > 0 ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : "";
                    list.Add(new Proc(pid, image, session, user + kernel, privateWs, created));
                    if (next == 0) break;
                    off += next;
                    if (off >= bufSize) break;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }

    private static long sIdle, sKernel, sUser;

    private static (double, long, long) SystemNow()
    {
        double cpu = 0;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long di = idle - sIdle, dk = kernel - sKernel, du = user - sUser;
            if (sKernel != 0 && dk + du > 0) cpu = Math.Clamp((dk + du - di) * 100.0 / (dk + du), 0, 100);
            sIdle = idle; sKernel = kernel; sUser = user;
        }
        var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
        return GlobalMemoryStatusEx(ref m) ? (cpu, (long)(m.TotalPhys - m.AvailPhys), (long)m.TotalPhys) : (cpu, 0, 0);
    }

    // ───────────── Окна и завершение (только по команде телефона) ─────────────

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lp);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder sb, int max);

    /// <summary>WM_CLOSE видимым окнам верхнего уровня без владельца; у проводника — только окнам папок (CabinetWClass).</summary>
    private static int PostClose(IReadOnlyCollection<int> pids, string image)
    {
        bool explorer = image.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        var set = pids as HashSet<int> ?? pids.ToHashSet();
        var hits = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out int pid);
            if (!set.Contains(pid) || !IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            if (explorer)
            {
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() != "CabinetWClass") return true;
            }
            hits.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (var h in hits) PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        return hits.Count;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(IntPtr h, out bool critical);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exit, out long kernel, out long user);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern IntPtr OpenSCManager(string machine, string db, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool EnumServicesStatusEx(IntPtr sc, int level, uint type, uint state, IntPtr buf, int size, out int need, out int count, ref int resume, string group);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr h);

    /// <summary>Номера процессов запущенных служб (SCM, без открытия процессов).</summary>
    private static HashSet<int> ServicePids()
    {
        var set = new HashSet<int>();
        IntPtr sc = OpenSCManager(null, null, 0x0004 /* SC_MANAGER_ENUMERATE_SERVICE */);
        if (sc == IntPtr.Zero) return set;
        try
        {
            int resume = 0;
            EnumServicesStatusEx(sc, 0, 0x30 /* WIN32 */, 1 /* ACTIVE */, IntPtr.Zero, 0, out int need, out _, ref resume, null);
            if (need <= 0) return set;
            IntPtr buf = Marshal.AllocHGlobal(need);
            try
            {
                resume = 0;
                if (!EnumServicesStatusEx(sc, 0, 0x30, 1, buf, need, out _, out int count, ref resume, null)) return set;
                // ENUM_SERVICE_STATUS_PROCESS (x64): два указателя (16 байт), SERVICE_STATUS_PROCESS (36 байт, pid по смещению 28) → 56 байт.
                for (int i = 0; i < count; i++) set.Add(Marshal.ReadInt32(buf, i * 56 + 16 + 28));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { CloseServiceHandle(sc); }
        return set;
    }

    private static bool SameProcess(Proc p)
    {
        IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED */, false, p.Pid);
        if (h == IntPtr.Zero) return false;
        try { return GetProcessTimes(h, out long created, out _, out _, out _) && created == p.Created; }
        finally { CloseHandle(h); }
    }

    private static string TerminateReal(Proc p)
    {
        if (ServicePids().Contains(p.Pid)) return L.T("Это служба Windows: с телефона не завершается.");
        IntPtr h = OpenProcess(0x0001 /* TERMINATE */ | 0x1000 /* QUERY_LIMITED */, false, p.Pid);
        if (h == IntPtr.Zero) return L.T("Процесс не открылся: его уже нет или нет доступа.");
        try
        {
            // Время создания не прочиталось или другое — номер мог достаться другому процессу: не завершаем.
            if (!GetProcessTimes(h, out long created, out _, out _, out _) || created != p.Created) return L.T("Программа уже закрыта.");
            if (IsProcessCritical(h, out bool critical) && critical) return L.T("Это системный процесс: его завершение остановит Windows.");
            return TerminateProcess(h, 1) ? null : L.T("Windows не дала завершить процесс.");
        }
        finally { CloseHandle(h); }
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Подставной список и подставные «закрыть / завершить» (настоящие процессы не трогаются): группировка и проценты, скрытые
    /// системные и сеанс 0, Пульс ПК с замком, тема только пока подписаны, подтверждение и проводник, отказы. Плюс одно чтение
    /// настоящего снимка — только сведения (сколько процессов видно), ничего не закрывается.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        var keepSource = Source; var keepSys = SystemSource; var keepClose = CloseWindows; var keepTerm = Terminate; var keepClock = Clock; int keepPeriod = PeriodMs; var keepSession = SelfSession; var keepSame = StillSame;
        string info = "";
        IDisposable apps = null;
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-tasks-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        IDisposable server = null;
        try
        {
            // Только чтение: настоящий снимок ядра открывается без открытия процессов.
            var real = Snapshot();
            Check("настоящий снимок читается (только чтение)", real.Count > 10 && real.Any(p => p.Pid == Environment.ProcessId), real.Count.ToString());
            info = $"снимок: {real.Count} процессов, видно в списке: {real.Count(p => !Hidden(p))}";

            long clock = 1_000_000;
            var procs = new List<Proc>();
            Proc P(int pid, string img, long cpu, long mem, int session = 1) => new(pid, img, session, cpu, mem, 1000 + pid);
            void Set(long chromeCpu) => procs = new List<Proc>
            {
                P(4, "System", 0, 0, 0), P(600, "csrss.exe", 0, 1, 1), P(700, "svchost.exe", 5_000_000, 1), P(800, "spooler-like.exe", 1, 1, 0), P(900, "other-user.exe", 1, 1, 2),
                P(1001, "chrome.exe", chromeCpu, 1_000_000_000), P(1002, "chrome.exe", chromeCpu, 2_000_000_000),
                P(2000, "Discord.exe", 0, 500_000_000), P(Environment.ProcessId, "PulsePC.exe", 0, 90_000_000), P(3000, "explorer.exe", 0, 100_000_000),
            };
            Set(0);
            Source = () => procs; SystemSource = () => (41.0, 14_200_000_000, 32_000_000_000); Clock = () => clock; SelfSession = () => 1;
            var closed = new List<string>(); var killed = new List<int>();
            CloseWindows = (pids, img) => { closed.Add(img + ":" + string.Join(",", pids.OrderBy(x => x))); return img == "discord.exe" ? 0 : pids.Count; };
            Terminate = p => { killed.Add(p.Pid); return null; };
            var reused = new HashSet<int>();
            StillSame = p => !reused.Contains(p.Pid);
            apps = AppCatalog.UseForTest(new[] { new AppEntry("u:chrome", "Google Chrome", "installed", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "", "") });
            lock (Gate) { prevCpu = new(); prevAt = 0; }

            Build();
            clock += 2000;
            Set(2000L * 10_000 * Environment.ProcessorCount / 10);       // каждый процесс Chrome — 10 % всех ядер за 2 с
            string json = JsonSerializer.Serialize(Build(), PanelHub.Wire);
            using (var doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                var list = root.GetProperty("list").EnumerateArray().ToList();
                string Ids() => string.Join(",", list.Select(e => e.GetProperty("id").GetString()));
                var chrome = list.FirstOrDefault(e => e.GetProperty("id").GetString() == "chrome.exe");
                Check("процессы одного имени — одной строкой, проценты от всех ядер, имя и значок из списка программ",
                    chrome.ValueKind == JsonValueKind.Object && chrome.GetProperty("n").GetInt32() == 2 && Math.Abs(chrome.GetProperty("cpu").GetDouble() - 20) < 0.6
                    && chrome.GetProperty("mem").GetInt64() == 3_000_000_000 && chrome.GetProperty("name").GetString() == "Google Chrome" && chrome.GetProperty("icon").GetString() == "u:chrome", json.Length > 300 ? json[..300] : json);
                Check("тяжёлые по процессору — сверху", list.Count > 0 && list[0].GetProperty("id").GetString() == "chrome.exe", Ids());
                Check("системные, сеанс 0 и чужой сеанс скрыты", !Ids().Contains("csrss") && !Ids().Contains("svchost") && !Ids().Contains("system") && !Ids().Contains("spooler") && !Ids().Contains("other-user"), Ids());
                var me = list.FirstOrDefault(e => e.GetProperty("id").GetString() == "pulsepc.exe");
                Check("Пульс ПК — с замком", me.ValueKind == JsonValueKind.Object && me.GetProperty("lock").GetBoolean());
                Check("итог: процессор и память", Math.Abs(root.GetProperty("cpu").GetDouble() - 41) < 0.01 && root.GetProperty("total").GetInt64() == 32_000_000_000);
            }

            var dev = new RemoteDevice { Id = "t1", Name = "Тест", Rights = (int)PanelRight.Tasks };
            object R(Func<object> f) { try { return f(); } catch (PanelError e) { return "ERR:" + e.Message; } }
            string S(object o) => o is string s ? s : JsonSerializer.Serialize(o, PanelHub.Wire);
            string c1 = S(R(() => Close(dev, "chrome.exe")));
            Check("«Закрыть» — WM_CLOSE окнам всех процессов программы", c1.Contains("\"windows\":2") && closed.Contains("chrome.exe:1001,1002"), c1);
            closed.Clear(); reused.Add(1002);
            string c2 = S(R(() => Close(dev, "chrome.exe")));
            Check("«Закрыть»: номер достался другому процессу — его окна не трогаются", c2.Contains("\"windows\":1") && closed.SequenceEqual(new[] { "chrome.exe:1001" }), c2);
            reused.Add(1001); closed.Clear();
            Check("«Закрыть»: все номера чужие — «уже закрыта», окна не трогаются", S(R(() => Close(dev, "chrome.exe"))).StartsWith("ERR:") && closed.Count == 0);
            reused.Clear();
            Check("окон нет — ответ 0 (телефон предложит «Завершить»)", S(R(() => Close(dev, "discord.exe"))).Contains("\"windows\":0"));
            string k0 = S(R(() => Kill(dev, "chrome.exe", false, false)));
            Check("«Завершить» без подтверждения — только вопрос", k0.Contains("\"confirm\":true") && killed.Count == 0, k0);
            string k1 = S(R(() => Kill(dev, "chrome.exe", true, false)));
            Check("«Завершить» с подтверждением — все процессы программы", k1.Contains("\"killed\":2") && killed.OrderBy(x => x).SequenceEqual(new[] { 1001, 1002 }), k1);
            killed.Clear();
            string e1 = S(R(() => Kill(dev, "explorer.exe", true, false)));
            Check("проводник — второе подтверждение", e1.Contains("\"explorer\":true") && killed.Count == 0, e1);
            Check("проводник после второго подтверждения — завершается", S(R(() => Kill(dev, "explorer.exe", true, true))).Contains("\"killed\":1") && killed.SequenceEqual(new[] { 3000 }));
            killed.Clear(); closed.Clear();
            Check("Пульс ПК не закрывается и не завершается", S(R(() => Close(dev, "pulsepc.exe"))).StartsWith("ERR:") && S(R(() => Kill(dev, "PulsePC.exe", true, true))).StartsWith("ERR:"));
            Check("системные (csrss, svchost) и сеанс 0 — отказ", S(R(() => Kill(dev, "csrss.exe", true, true))).StartsWith("ERR:") && S(R(() => Kill(dev, "svchost.exe", true, true))).StartsWith("ERR:")
                && S(R(() => Close(dev, "spooler-like.exe"))).StartsWith("ERR:"));
            Check("уже закрытая программа — отказ", S(R(() => Kill(dev, "nothere.exe", true, false))).StartsWith("ERR:"));
            Check("программа чужого сеанса Windows — отказ", S(R(() => Kill(dev, "other-user.exe", true, true))).StartsWith("ERR:") && S(R(() => Close(dev, "other-user.exe"))).StartsWith("ERR:"));
            Check("ничего настоящего не закрыто и не завершено", killed.Count == 0 && closed.Count == 0);

            // Через проверочный сервер: тема только пока подписаны, без права — отказ.
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PeriodMs = 200;
            string with = PanelSocket.TestPhone("С диспетчером"), without = PanelSocket.TestPhone("Без диспетчера"), wifi = PanelSocket.TestPhone("По Wi-Fi", secure: false);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "С диспетчером").Id, (int)PanelRight.Tasks);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "По Wi-Fi").Id, (int)PanelRight.Tasks);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "Без диспетчера").Id, (int)PanelRight.Buttons);
            const string key = "taskstestkey";
            server = PhoneServer.TestServer(key, out int port);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://127.0.0.1:{port}";
            Task.Run(async () =>
            {
                var c = await PanelHub.TestClient.Login(uri, origin, with);
                try
                {
                    await c.Wait(e => e.GetProperty("t").GetString() == "state", 3000);
                    Check("пока никто не подписан — таймер стоит", !running);
                    await c.Say(new { t = "sub", topics = new[] { Topic } });
                    var p = await c.Wait(e => e.GetProperty("t").GetString() == "patch" && e.GetProperty("topic").GetString() == Topic, 3000);
                    Check("подписан — тема приходит", p != null && running);
                    await c.Say(new { t = "sub", topics = Array.Empty<string>() });
                    await Task.Delay(300);
                    Check("отписался — таймер остановлен", !running);
                    await c.Say(new { t = "cmd", id = 3, op = "tasks.kill", args = new { id = "chrome.exe" } });
                    var ack = await c.Wait(e => e.GetProperty("t").GetString() == "ack", 3000);
                    Check("команда по соединению: без подтверждения — вопрос", ack?.GetRawText().Contains("\"confirm\":true") == true, ack?.GetRawText() ?? "");
                }
                finally { c.Drop(); }
                var w = await PanelHub.TestClient.Login(uri, origin, without);
                try
                {
                    await w.Wait(e => e.GetProperty("t").GetString() == "state", 3000);
                    await w.Say(new { t = "cmd", id = 4, op = "tasks.kill", args = new { id = "chrome.exe", confirm = true } });
                    var ack = await w.Wait(e => e.GetProperty("t").GetString() == "ack", 3000);
                    Check("без права «Диспетчер задач» — отказ, ничего не завершено", ack?.GetRawText().Contains("\"ok\":false") == true && killed.Count == 0, ack?.GetRawText() ?? "");
                    await w.Say(new { t = "sub", topics = new[] { Topic } });
                    await Task.Delay(400);
                    Check("без права тема не подписывается", !running);
                }
                finally { w.Drop(); }
                // Диспетчер — опасное право: по Wi-Fi без шифрования не действует даже при праве.
                PanelSocket.TestNotLoopback = true;
                try
                {
                    var f = await PanelHub.TestClient.Login(uri, origin, wifi);
                    try
                    {
                        await f.Wait(e => e.GetProperty("t").GetString() == "state", 3000);
                        await f.Say(new { t = "cmd", id = 5, op = "tasks.kill", args = new { id = "chrome.exe", confirm = true } });
                        var ack = await f.Wait(e => e.GetProperty("t").GetString() == "ack", 3000);
                        Check("по Wi-Fi без шифрования — отказ, ничего не завершено", ack?.GetRawText().Contains("\"ok\":false") == true && killed.Count == 0, ack?.GetRawText() ?? "");
                        await f.Say(new { t = "sub", topics = new[] { Topic } });
                        await Task.Delay(400);
                        Check("по Wi-Fi без шифрования тема не подписывается", !running);
                    }
                    finally { f.Drop(); }
                }
                finally { PanelSocket.TestNotLoopback = false; }
            }).Wait(30000);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            try { server?.Dispose(); } catch { }
            Thread.Sleep(300);
            PanelSocket.TestNotLoopback = false;
            Source = keepSource; SystemSource = keepSys; CloseWindows = keepClose; Terminate = keepTerm; Clock = keepClock; PeriodMs = keepPeriod; SelfSession = keepSession; StillSame = keepSame;
            lock (Gate) { prevCpu = new(); prevAt = 0; }
            apps?.Dispose();
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок; {info})" : "FAIL: " + string.Join("; ", fails);
    }
}
