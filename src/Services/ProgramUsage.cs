using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PulsePC.Services;

/// <summary>
/// Когда программу запускали последний раз (1.6, «Установленные программы»: давно не открывали — можно удалить). Только чтение того,
/// что Windows и так записывает сама:
///   • Prefetch (C:\Windows\Prefetch\ИМЯ.EXE-ХЭШ.pf): Windows обновляет файл при каждом запуске программы — время изменения
///     файла и есть последний запуск. Нужны права администратора; если служба SysMain выключена, папка пуста.
///   • UserAssist (HKCU\…\Explorer\UserAssist\…\Count): запуски из «Пуска», с рабочего стола и из Проводника — путь (ROT13)
///     и время последнего запуска.
/// Программа сопоставляется по папке установки: её exe-файлы (кроме деинсталляторов, обновлялок и служебных) и пути внутри неё.
/// Нет сведений — «нет данных», а не «не запускалась»: Windows помнит не всё.
/// </summary>
public static class ProgramUsage
{
    /// <summary>Последние запуски: полный путь exe (нижний регистр) и имя exe для Prefetch («steam.exe»).</summary>
    public sealed class Runs
    {
        public Dictionary<string, DateTime> ByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DateTime> ByExe { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool PrefetchRead { get; set; }

        public void Add(Dictionary<string, DateTime> map, string key, DateTime at)
        {
            if (string.IsNullOrEmpty(key) || at.Year < 2000 || at > DateTime.Now.AddDays(1)) return;
            if (!map.TryGetValue(key, out var was) || at > was) map[key] = at;
        }
    }

    // Папки Windows, которыми UserAssist записывает начало пути (KNOWNFOLDERID).
    private static readonly Dictionary<string, Environment.SpecialFolder> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.SpecialFolder.ProgramFiles,
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.SpecialFolder.ProgramFilesX86,
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.SpecialFolder.Windows,
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.SpecialFolder.System,
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.SpecialFolder.SystemX86,
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = Environment.SpecialFolder.LocalApplicationData,
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = Environment.SpecialFolder.ApplicationData,
    };

    /// <summary>Собрать последние запуски (Prefetch — если читается, и UserAssist). Только чтение.</summary>
    public static Runs Collect()
    {
        var r = new Runs();
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.pf"))
            {
                r.PrefetchRead = true;
                if (PrefetchExe(f.Name) is { } exe) r.Add(r.ByExe, exe, f.LastWriteTime);
            }
        }
        catch { }       // без прав администратора папка закрыта — остаётся UserAssist
        try
        {
            using var ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            foreach (var g in ua?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var count = ua.OpenSubKey(g + @"\Count");
                if (count == null) continue;
                foreach (var name in count.GetValueNames())
                {
                    if (count.GetValue(name) is not byte[] data || UserAssistTime(data) is not DateTime at) continue;
                    if (ExpandPath(Rot13(name)) is { } path && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        r.Add(r.ByPath, path, at);
                        r.Add(r.ByExe, Path.GetFileName(path), at);
                    }
                }
            }
        }
        catch { }
        return r;
    }

    /// <summary>«STEAM.EXE-1A2B3C4D.pf» → «steam.exe»; не exe — null.</summary>
    internal static string PrefetchExe(string file)
    {
        var m = Regex.Match(file ?? "", @"^(.+\.exe)-[0-9A-F]{8}\.pf$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>Время последнего запуска из записи UserAssist (Windows 7 и новее: 72 байта, FILETIME со смещения 60).</summary>
    internal static DateTime? UserAssistTime(byte[] data)
    {
        if (data == null || data.Length < 68) return null;
        long ft = BitConverter.ToInt64(data, 60);
        if (ft <= 0) return null;
        try { return DateTime.FromFileTime(ft); } catch { return null; }
    }

    internal static string Rot13(string s) => new(s.Select(c =>
        c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26) : c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c).ToArray());

    /// <summary>«{KNOWNFOLDERID}\Steam\steam.exe» → полный путь; обычный путь — как есть; иначе null.</summary>
    internal static string ExpandPath(string p)
    {
        if (string.IsNullOrEmpty(p)) return null;
        if (p.Length > 2 && p[1] == ':') return p;
        int slash = p.IndexOf('\\');
        if (p.StartsWith('{') && slash > 0 && KnownFolders.TryGetValue(p[..slash], out var folder))
        {
            string root = Environment.GetFolderPath(folder);
            return string.IsNullOrEmpty(root) ? null : Path.Combine(root, p[(slash + 1)..]);
        }
        return null;
    }

    /// <summary>Служебные exe, которые запускаются сами (обновления, сбои, удаление), — по ним «пользовались» не считается.</summary>
    internal static bool ServiceExe(string exe) =>
        Regex.IsMatch(exe ?? "", @"unins|uninst|setup|install|update|updater|crash|report|helper|service|svc|elevat|bootstrap|launcherpatcher|notification|agent|daemon|watchdog|telemetry|sentry",
            RegexOptions.IgnoreCase);

    /// <summary>Слишком общие имена: по одному имени из Prefetch нельзя понять, чей это exe.</summary>
    private static readonly HashSet<string> GenericExe = new(StringComparer.OrdinalIgnoreCase)
    {
        "launcher.exe", "app.exe", "main.exe", "game.exe", "start.exe", "run.exe", "client.exe", "server.exe", "program.exe", "bin.exe",
        "electron.exe", "node.exe", "python.exe", "pythonw.exe", "java.exe", "javaw.exe", "cmd.exe", "powershell.exe", "rundll32.exe", "msiexec.exe",
    };

    /// <summary>Папка программы: место установки, иначе папка значка или деинсталлятора (если это не папка Windows).</summary>
    internal static string FolderOf(InstalledProgram p)
    {
        string Clean(string s)
        {
            s = (s ?? "").Trim().Trim('"');
            var m = Regex.Match(s, "^\"?([A-Za-z]:\\\\[^\"]+?\\.exe)", RegexOptions.IgnoreCase);
            return m.Success ? Path.GetDirectoryName(m.Groups[1].Value) : null;
        }
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var dir in new[] { p.InstallLocation?.Trim().Trim('"').TrimEnd('\\'), Clean(p.DisplayIcon), Clean(p.UninstallString) })
        {
            if (string.IsNullOrEmpty(dir) || dir.Length < 4) continue;
            if (dir.StartsWith(win, StringComparison.OrdinalIgnoreCase) || dir.Contains("Package Cache", StringComparison.OrdinalIgnoreCase)) continue;
            return dir;
        }
        return null;
    }

    /// <summary>Последний запуск программы по собранным запускам; null — Windows об этом не помнит.</summary>
    public static DateTime? LastUsed(InstalledProgram p, Runs runs)
    {
        string dir = FolderOf(p);
        if (dir == null || runs == null) return null;
        DateTime? best = null;
        void Take(DateTime at) { if (best == null || at > best) best = at; }
        string prefix = dir.TrimEnd('\\') + "\\";
        foreach (var (path, at) in runs.ByPath)
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !ServiceExe(Path.GetFileName(path))) Take(at);
        try
        {
            if (Directory.Exists(dir))
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
                foreach (var exe in Directory.EnumerateFiles(dir, "*.exe", opts).Take(80))
                {
                    string name = Path.GetFileName(exe);
                    if (ServiceExe(name) || GenericExe.Contains(name)) continue;
                    if (runs.ByExe.TryGetValue(name, out var at)) Take(at);
                }
            }
        }
        catch { }
        return best;
    }

    /// <summary>«сегодня», «вчера», «5 дней назад», «3 месяца назад», «2 года назад».</summary>
    public static string Ago(DateTime at, DateTime now)
    {
        int days = (int)(now.Date - at.Date).TotalDays;
        if (days <= 0) return L.T("сегодня");
        if (days == 1) return L.T("вчера");
        if (days < 31) return L.F("{0} назад", Fmt.Plural(days, "день", "дня", "дней"));
        if (days < 365) return L.F("{0} назад", Fmt.Plural(days / 30, "месяц", "месяца", "месяцев"));
        return L.F("{0} назад", Fmt.Plural(days / 365, "год", "года", "лет"));
    }

    /// <summary>Порог «давно не запускали» — три месяца.</summary>
    public const int StaleDays = 90;

    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }
        Check("Prefetch: имя exe из имени файла", PrefetchExe("STEAM.EXE-1A2B3C4D.pf") == "steam.exe" && PrefetchExe("NTOSBOOT-B00DFAAD.pf") == null && PrefetchExe("x.txt") == null);
        Check("ROT13 туда и обратно", Rot13("P:\\Cebtenz Svyrf\\Fgrnz\\fgrnz.rkr") == "C:\\Program Files\\Steam\\steam.exe" && Rot13(Rot13("Abc-123")) == "Abc-123");
        var data = new byte[72];
        var when = new DateTime(2026, 8, 12, 15, 30, 0);
        BitConverter.GetBytes(when.ToFileTime()).CopyTo(data, 60);
        Check("UserAssist: время последнего запуска", UserAssistTime(data) == when && UserAssistTime(new byte[16]) == null && UserAssistTime(new byte[72]) == null);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Check("путь {ProgramFiles}\\… разворачивается", ExpandPath("{6D809377-6AF0-444B-8957-A3773F02200E}\\Steam\\steam.exe") == Path.Combine(pf, "Steam", "steam.exe")
              && ExpandPath("D:\\Games\\x.exe") == "D:\\Games\\x.exe" && ExpandPath("Microsoft.Windows.Explorer") == null);
        Check("служебные exe не считаются запуском", ServiceExe("unins000.exe") && ServiceExe("SteamService.exe") && ServiceExe("Update.exe") && !ServiceExe("steam.exe") && !ServiceExe("Discord.exe"));
        var prog = new InstalledProgram { Name = "X", InstallLocation = "", DisplayIcon = "\"C:\\Program Files\\Tool\\tool.exe\",0", UninstallString = "C:\\Windows\\SysWOW64\\msiexec.exe /x {1}" };
        Check("папка программы: из значка, если места установки нет; папка Windows — нет", FolderOf(prog) == "C:\\Program Files\\Tool"
              && FolderOf(new InstalledProgram { UninstallString = "MsiExec.exe /X{ABC}" }) == null);
        var runs = new Runs();
        runs.Add(runs.ByPath, "C:\\Program Files\\Tool\\tool.exe", when);
        runs.Add(runs.ByPath, "C:\\Program Files\\Tool\\ToolUpdate.exe", DateTime.Now);
        Check("последний запуск: по пути в папке программы, обновлялка не считается", LastUsed(prog, runs) == when);
        var now = new DateTime(2026, 11, 23);
        Check("«давно»: вчера, 5 дней, 3 месяца, 2 года", Ago(now.AddDays(-1), now) == L.T("вчера") && Ago(now.AddDays(-5), now).Contains('5')
              && Ago(now.AddDays(-95), now).Contains('3') && Ago(now.AddDays(-800), now).Contains('2'));
        return fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails);
    }
}
