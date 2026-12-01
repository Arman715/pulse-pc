using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// «Время в программах» (идея из отзыва HotFox 87, 25.11.2026): раз в 5 секунд — какая программа впереди. Записывается только
/// имя программы и секунды; заголовки окон, сайты и файлы — никогда. Хранится в папке данных 90 дней, никуда не отправляется.
/// Время без мыши и клавиатуры дольше 5 минут не считается, кроме игры и окна во весь экран (фильм, трансляция).
/// Выключено по умолчанию (модуль «Время в программах»).
/// </summary>
public static class AppTime
{
    public const string Games = "games", Browser = "browser", Chat = "chat", Work = "work", Other = "other";
    public static readonly string[] Groups = { Games, Browser, Chat, Work, Other };
    private const int TickSeconds = 5, IdleLimitSeconds = 300, KeepDays = 90;

    private static readonly string[] BrowserExe = { "chrome", "msedge", "firefox", "opera", "opera_gx", "browser", "yandex", "brave", "vivaldi", "arc", "iexplore" };
    private static readonly string[] ChatExe = { "discord", "telegram", "whatsapp", "teamspeak", "ts3client_win64", "skype", "zoom", "slack", "viber", "vk messenger", "vkmessenger", "ms-teams", "teams" };
    private static readonly string[] WorkExe = { "code", "devenv", "rider64", "idea64", "pycharm64", "blender", "photoshop", "illustrator", "afterfx", "premiere", "resolve", "obs64", "winword", "excel", "powerpnt", "onenote", "notepad++", "figma", "notion", "obsidian", "unity", "unrealeditor", "godot" };

    /// <summary>Записи одного дня: программа (имя файла без .exe, в нижнем регистре) → секунды; и понятные имена.</summary>
    public sealed class Day
    {
        public Dictionary<string, int> Seconds { get; set; } = new();
        public Dictionary<string, string> Names { get; set; } = new();
        public Dictionary<string, string> Paths { get; set; } = new();
    }

    public sealed record Row(string Exe, string Name, string Group, int Seconds);

    private static PanelHost host;
    private static readonly object gate = new();
    private static Day today = new();
    private static DateTime todayDate = DateTime.Today;
    private static DateTime lastSave = DateTime.MinValue;
    private static readonly Dictionary<int, (string Exe, string Name, string Path, DateTime At)> byPid = new();

    public static string Folder => Path.Combine(SessionStore.Folder, "apptime");
    private static string FileOf(DateTime d) => Path.Combine(Folder, d.ToString("yyyy-MM-dd") + ".json");
    private static string GroupKey(string exe) => "apptime.group." + exe;

    public static bool Enabled => host != null && Modules.On(host.Settings, Modules.AppTime);

    public static void Init(PanelHost h)
    {
        host = h;
        today = Load(DateTime.Today);
        try { Prune(); } catch { }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Save();
        new Thread(Loop) { IsBackground = true, Name = "PulsePC app time", Priority = ThreadPriority.BelowNormal }.Start();
    }

    private static void Loop()
    {
        while (true)
        {
            Thread.Sleep(TickSeconds * 1000);
            try { if (Enabled) Tick(); }
            catch (Exception ex) { Log.Error("время в программах", ex); Thread.Sleep(60000); }
        }
    }

    private static void Tick()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0 || !IsWindowVisible(fg)) return;
        bool game = GameHooks.InGame && GameHooks.Pid == pid;
        if (!game && IdleSeconds() > IdleLimitSeconds && !Fullscreen(fg)) return;
        var (exe, name, path) = Who((int)pid);
        if (exe.Length == 0) return;
        lock (gate)
        {
            if (DateTime.Today != todayDate) { Save(); today = new Day(); todayDate = DateTime.Today; }
            today.Seconds[exe] = today.Seconds.GetValueOrDefault(exe) + TickSeconds;
            today.Names[exe] = name;
            if (path.Length > 0) today.Paths[exe] = path;
            if ((DateTime.UtcNow - lastSave).TotalSeconds >= 60) Save();
        }
    }

    /// <summary>Имя файла, понятное имя (описание из файла) и путь процесса; кэш по номеру процесса.</summary>
    private static (string Exe, string Name, string Path) Who(int pid)
    {
        // Windows быстро отдаёт освободившийся номер другой программе: запись кэша живёт минуту.
        if (byPid.TryGetValue(pid, out var hit) && DateTime.Now - hit.At < TimeSpan.FromMinutes(1)) return (hit.Exe, hit.Name, hit.Path);
        string path = "", exe = "", name = "";
        try
        {
            using var p = Process.GetProcessById(pid);
            exe = p.ProcessName.ToLowerInvariant();
            path = ProcessPath(pid);
            if (path.Length > 0)
            {
                try { name = (FileVersionInfo.GetVersionInfo(path).FileDescription ?? "").Trim(); } catch { }
            }
            if (name.Length == 0 || name.Length > 60) name = p.ProcessName;
        }
        catch { }
        if (GameHooks.InGame && GameHooks.Pid == pid && GameHooks.Game.Length > 0) name = GameHooks.Game;
        if (byPid.Count > 500) byPid.Clear();
        var r = (exe, name, path);
        if (exe.Length > 0) byPid[pid] = (exe, name, path, DateTime.Now);
        return r;
    }

    /// <summary>Группа программы: своя (выбрана человеком) или по списку; игры — по библиотекам и найденным программой.</summary>
    public static string GroupOf(string exe, string path, AppSettings s = null)
    {
        string own = (s ?? host?.Settings)?.Get(GroupKey(exe), "") ?? "";
        if (Groups.Contains(own)) return own;
        if (BrowserExe.Contains(exe)) return Browser;
        if (ChatExe.Contains(exe)) return Chat;
        if (WorkExe.Contains(exe)) return Work;
        try { if (path.Length > 0 && GameDetector.LooksLikeGame(path)) return Games; } catch { }
        return Other;
    }

    /// <summary>Сменить группу программы (по нажатию на неё в разделе): по кругу.</summary>
    public static string NextGroup(string exe, string current)
    {
        string next = Groups[(Array.IndexOf(Groups, current) + 1) % Groups.Length];
        host?.Settings.Set(GroupKey(exe), next);
        host?.Settings.Save();
        return next;
    }

    /// <summary>Сводка за последние days дней (1 — сегодня), самые долгие первыми.</summary>
    public static List<Row> Summary(int days)
    {
        var sum = new Dictionary<string, (string Name, string Path, int Sec)>();
        for (int i = 0; i < days; i++)
        {
            var date = DateTime.Today.AddDays(-i);
            Day d;
            lock (gate) d = date == todayDate && host != null ? Clone(today) : null;     // служба не запущена — из файла
            d ??= Load(date);
            foreach (var (exe, sec) in d.Seconds)
            {
                var was = sum.GetValueOrDefault(exe);
                sum[exe] = (d.Names.GetValueOrDefault(exe, was.Name ?? exe), d.Paths.GetValueOrDefault(exe, was.Path ?? ""), was.Sec + sec);
            }
        }
        return sum.Select(kv => new Row(kv.Key, kv.Value.Name, GroupOf(kv.Key, kv.Value.Path), kv.Value.Sec))
                  .Where(r => r.Seconds >= 60).OrderByDescending(r => r.Seconds).ToList();
    }

    /// <summary>Удалить всё записанное (кнопка в разделе).</summary>
    public static void Clear()
    {
        lock (gate) { today = new Day(); }
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch (Exception ex) { Log.Error("время в программах: удаление", ex); }
    }

    /// <summary>Записать сегодняшнее (раз в минуту и при выходе из программы).</summary>
    public static void Save()
    {
        lock (gate)
        {
            if (today.Seconds.Count == 0) return;
            try { Directory.CreateDirectory(Folder); AtomicFile.WriteAllText(FileOf(todayDate), JsonSerializer.Serialize(today)); lastSave = DateTime.UtcNow; }
            catch (Exception ex) { Log.Error("время в программах: запись", ex); }
        }
    }

    private static Day Load(DateTime d)
    {
        try { string f = FileOf(d); return File.Exists(f) ? JsonSerializer.Deserialize<Day>(File.ReadAllText(f)) ?? new Day() : new Day(); }
        catch { return new Day(); }
    }

    private static Day Clone(Day d) => new() { Seconds = new(d.Seconds), Names = new(d.Names), Paths = new(d.Paths) };

    private static void Prune()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var f in Directory.GetFiles(Folder, "*.json"))
            if (DateTime.TryParse(Path.GetFileNameWithoutExtension(f), out var d) && d < DateTime.Today.AddDays(-KeepDays)) File.Delete(f);
    }

    /// <summary>«6 ч 42 мин», «58 мин».</summary>
    public static string Duration(int seconds)
    {
        int m = seconds / 60, h = m / 60;
        return h > 0 ? L.F("{0} ч {1} мин", h, m % 60) : L.F("{0} мин", m);
    }

    public static string GroupTitle(string g) => g switch
    {
        Games => L.T("Игры"), Browser => L.T("Браузер"), Chat => L.T("Общение"), Work => L.T("Работа"), _ => L.T("Прочее"),
    };

    // ================================================================== Windows
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size; public uint Time; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput li);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr w, out Rect r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo mi);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr p, uint flags, StringBuilder name, ref uint size);

    private static double IdleSeconds()
    {
        var li = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref li) ? (uint)Environment.TickCount - li.Time : 0;
    }

    private static bool Fullscreen(IntPtr w)
    {
        if (!GetWindowRect(w, out var r)) return false;
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(w, 2), ref mi)) return false;
        return r.L <= mi.Monitor.L && r.T <= mi.Monitor.T && r.R >= mi.Monitor.R && r.B >= mi.Monitor.B;
    }

    private static string ProcessPath(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, (uint)pid);      // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024); uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        var s = new AppSettings();
        Check("браузер, общение, работа — по имени программы", GroupOf("msedge", "", s) == Browser && GroupOf("discord", "", s) == Chat && GroupOf("blender", "", s) == Work);
        Check("игра — по библиотеке Steam", GroupOf("valorant", @"C:\Program Files (x86)\Steam\steamapps\common\Deadlock\game\bin\win64\deadlock.exe", s) == Games);
        Check("незнакомая программа — «Прочее»", GroupOf("calc", @"C:\Windows\System32\calc.exe", s) == Other);
        s.Set(GroupKey("calc"), Work);
        Check("своя группа главнее списка", GroupOf("calc", "", s) == Work);
        Check("длительность: «6 ч 42 мин» и «58 мин»", (L.En || Duration(6 * 3600 + 42 * 60 + 30) == "6 ч 42 мин") && (L.En || Duration(58 * 60) == "58 мин"));
        Check("выключено по умолчанию", !Modules.On(new AppSettings(), Modules.AppTime));
        return (fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
