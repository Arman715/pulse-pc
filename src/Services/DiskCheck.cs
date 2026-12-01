using System.Text;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// «Проверка дисков» (1.6, просьба 29.11.2026). Проверка — средствами Windows (Repair-Volume -Scan, то же, что chkdsk /scan):
/// только читает. Исправление — по кнопке: на обычном диске Windows ненадолго отключает его и чинит записи файловой
/// системы (SpotFix; если нужно больше — OfflineScanAndFix), на системном — назначается на следующую загрузку
/// (fsutil dirty set: Windows проверит диск до входа). Физический износ так не чинится — об этом говорится прямо.
/// Состояние Windows отдаёт словом (NoErrorsFound, SpotFixNeeded…), одинаковым на любом языке системы.
/// </summary>
public static class DiskCheck
{
    public enum State { Unknown, Fine, ScanNeeded, SpotFix, FullRepair, Failed }

    public sealed record Result(State State, DateTime At, string Note = "");

    private static string Key(string letter) => "diskcheck." + Letter(letter);

    public static string SystemLetter => (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\")[..1].ToUpperInvariant();

    /// <summary>Тома для проверки: несъёмные, готовые, NTFS или ReFS.</summary>
    public static List<DriveInfo> Volumes()
    {
        var list = new List<DriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat is "NTFS" or "ReFS") list.Add(d); }
            catch { }
        }
        return list;
    }

    public static State Parse(string output)
    {
        foreach (var line in (output ?? "").Split('\n'))
        {
            string t = line.Trim();
            if (!t.StartsWith("STATE=", StringComparison.Ordinal)) continue;
            return t[6..] switch
            {
                "NoErrorsFound" => State.Fine,
                "ScanNeeded" => State.ScanNeeded,
                "SpotFixNeeded" => State.SpotFix,
                "FullRepairNeeded" => State.FullRepair,
                _ => State.Unknown,
            };
        }
        return State.Failed;
    }

    /// <summary>Проверить том (только чтение). 1–10 минут. Вызывать в фоне, с правами администратора и не во время игры.</summary>
    public static Result Scan(AppSettings s, string letter)
    {
        var (code, output) = Shell.PowerShell($"$ErrorActionPreference='Stop'; 'STATE=' + (Repair-Volume -DriveLetter {Letter(letter)} -Scan)", 30 * 60 * 1000);
        var state = Parse(output);
        var r = new Result(state, DateTime.Now, state == State.Failed ? Tail(output) : "");
        if (state == State.Failed) Log.Info($"проверка диска {letter}: код {code}, {Tail(output)}");
        Save(s, letter, r);
        return r;
    }

    /// <summary>
    /// Исправить: обычный диск — сейчас (он будет недоступен несколько минут); системный — при следующей загрузке.
    /// Возвращает текст для человека. Вызывать в фоне, с правами администратора.
    /// </summary>
    public static (bool Ok, string Text) Repair(AppSettings s, string letter, State found)
    {
        string l = Letter(letter);
        if (l == SystemLetter)
        {
            var (code, output) = Shell.Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "fsutil.exe"), $"dirty set {l}:", 30000);
            if (code != 0) return (false, L.F("Windows не назначила проверку: {0}", Tail(output)));
            Save(s, letter, new Result(State.ScanNeeded, DateTime.Now, "boot"));
            return (true, L.F("Исправление диска {0}: назначено. Windows проверит и исправит его при следующей перезагрузке, до входа в систему — это займёт несколько минут.", l + ":"));
        }
        string how = found == State.FullRepair ? "-OfflineScanAndFix" : "-SpotFix";
        var (c2, o2) = Shell.PowerShell($"$ErrorActionPreference='Stop'; 'STATE=' + (Repair-Volume -DriveLetter {l} {how})", 60 * 60 * 1000);
        var after = Parse(o2);
        if (after == State.Failed) return (false, L.F("Windows не исправила диск: {0}", Tail(o2)));
        var r = Scan(s, letter);
        return r.State == State.Fine ? (true, L.F("Диск {0} исправлен, ошибок нет.", l + ":"))
                                     : (false, L.F("После исправления на диске {0} остались ошибки. Скопируйте важное и попробуйте ещё раз после перезагрузки.", l + ":"));
    }

    public static Result Last(AppSettings s, string letter)
    {
        string v = s?.Get(Key(letter)) ?? "";
        var p = v.Split('|');
        if (p.Length < 2 || !Enum.TryParse<State>(p[0], out var st) || !DateTime.TryParse(p[1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)) return null;
        string note = p.Length > 2 ? p[2] : "";
        // Исправление назначили на перезагрузку, а она уже была: итог неизвестен — пусть проверят ещё раз.
        if (note == "boot" && DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64) > at) return new Result(State.ScanNeeded, at, "");
        return new Result(st, at, note);
    }

    private static void Save(AppSettings s, string letter, Result r)
    {
        if (s == null) return;
        s.Set(Key(letter), $"{r.State}|{r.At:O}|{r.Note.Replace('|', ' ')}");
        s.Save();
    }

    private static string Letter(string l) => (l ?? "C").Trim().TrimEnd(':', '\\')[..1].ToUpperInvariant();

    private static string Tail(string s)
    {
        s = (s ?? "").Trim();
        var last = s.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).LastOrDefault() ?? "";
        return last.Length > 200 ? last[..200] : last;
    }

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        Check("«NoErrorsFound» — ошибок нет", Parse("STATE=NoErrorsFound\r\n") == State.Fine);
        Check("«SpotFixNeeded» и «FullRepairNeeded» — нужно исправить", Parse("STATE=SpotFixNeeded") == State.SpotFix && Parse("x\nSTATE=FullRepairNeeded") == State.FullRepair);
        Check("ошибка PowerShell — «не удалось»", Parse("Repair-Volume : Access denied") == State.Failed);
        var st = new AppSettings();
        Save(st, "d", new Result(State.SpotFix, new DateTime(2026, 11, 29, 21, 0, 0), ""));
        var back = Last(st, "D:");
        Check("итог проверки запоминается по букве диска", back != null && back.State == State.SpotFix && back.At.Hour == 21);
        Check("системный диск определяется", SystemLetter.Length == 1);
        // «Очистка» по дискам: на чужом диске удаляется только кэш шейдеров и временные файлы Steam.
        string other = SystemLetter == "D" ? "E" : "D";
        Check("другой диск: кэш шейдеров и temp Steam — можно", SafeFs.IsSafe(other + @":\SteamLibrary\steamapps\shadercache\730") && SafeFs.IsSafe(other + @":\SteamLibrary\steamapps\temp\x"));
        Check("другой диск: игры, корень, своя папка — нельзя", !SafeFs.IsSafe(other + @":\SteamLibrary\steamapps\common\PUBG") && !SafeFs.IsSafe(other + @":\") && !SafeFs.IsSafe(other + @":\Games") && !SafeFs.IsSafe(other + @":\steamapps\shadercache"));
        var size = new Dictionary<string, long>
        {
            [@"D:\SteamLibrary"] = 260, [@"D:\SteamLibrary\steamapps"] = 260, [@"D:\SteamLibrary\steamapps\common"] = 259,
            [@"D:\SteamLibrary\steamapps\common\COD"] = 212, [@"D:\SteamLibrary\steamapps\common\PUBG"] = 47, [@"D:\Video"] = 39, [@"D:\Downloads"] = 19,
        };
        var rows = Cleaner.Pick(size, 330, 8);
        Check("«что занимает место»: большая библиотека раскрыта до игр, есть «остальное»",
            rows.Count > 0 && rows[0].Path == @"D:\SteamLibrary\steamapps\common\COD" && rows.Any(r => r.Path.EndsWith("PUBG")) && rows.Any(r => r.Rest) && rows.Sum(r => r.Bytes) == 330);
        sb.AppendLine("Тома на этом ПК: " + string.Join(", ", Volumes().Select(v => v.Name + " " + v.DriveFormat)));
        return (fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
