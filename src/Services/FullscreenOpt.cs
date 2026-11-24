using System.Text.RegularExpressions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace PulsePC.Services;

/// <summary>
/// «Оптимизация во весь экран» Windows. Пока она включена, полноэкранная игра на самом деле выводится через рабочий стол,
/// и оверлей (обычное окно поверх игры) виден. Её выключают двумя способами — тогда игра забирает экран целиком и поверх
/// неё Windows ничего не показывает:
///  • галочка «Отключить оптимизацию во весь экран» в свойствах exe игры — флаг DISABLEDXMAXIMIZEDWINDOWEDMODE в
///    AppCompatFlags\Layers (у себя — HKCU, «для всех пользователей» — HKLM);
///  • общая настройка для всех игр — GameConfigStore: GameDVR_FSEBehavior = 2 или «твик» GameDVR_FSEBehaviorMode = 2
///    вместе с GameDVR_HonorUserFSEBehaviorMode = 1.
/// Программа находит это и по кнопке возвращает как задумано Windows; прежние значения сохраняются (fso.backup), «Вернуть
/// как было» записывает их обратно. В игру ничего не встраивается.
/// </summary>
public static class FullscreenOpt
{
    private const string LayersPath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string GcsPath = @"System\GameConfigStore";
    internal const string Flag = "DISABLEDXMAXIMIZEDWINDOWEDMODE";
    private const string Behavior = "GameDVR_FSEBehavior", Mode = "GameDVR_FSEBehaviorMode", Honor = "GameDVR_HonorUserFSEBehaviorMode";
    public const string KBackup = "fso.backup";

    /// <summary>Программа с отключённой оптимизацией: где записано (AllUsers — HKLM), путь к exe и вся строка флагов.</summary>
    public sealed record AppFlag(bool AllUsers, string Exe, string Data)
    {
        public string Title
        {
            get
            {
                try
                {
                    if (File.Exists(Exe) && FileVersionInfo.GetVersionInfo(Exe).FileDescription is { Length: > 0 and <= 50 } d) return d.Trim();
                }
                catch { }
                return Path.GetFileNameWithoutExtension(Exe);
            }
        }
    }

    public sealed class Status
    {
        /// <summary>Оптимизация выключена для всех игр общей настройкой.</summary>
        public bool GlobalOff;
        public List<AppFlag> Apps = new();
        public bool AnyOff => GlobalOff || Apps.Count > 0;
        public bool NeedsAdmin => Apps.Any(a => a.AllUsers);
    }

    // ───────── чистые функции (самопроверка) ─────────

    private static string[] Tokens(string data) => (data ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    internal static bool HasFlag(string data) => Tokens(data).Any(t => t.Equals(Flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>Строка флагов без отключения оптимизации; null — других флагов не осталось (значение удаляется).</summary>
    internal static string WithoutFlag(string data)
    {
        var rest = Tokens(data).Where(t => !t.Equals(Flag, StringComparison.OrdinalIgnoreCase)).ToList();
        return rest.All(t => t is "~" or "$") ? null : string.Join(" ", rest);
    }

    internal static bool GlobalOffBy(int? behavior, int? mode, int? honor) => behavior == 2 || (mode == 2 && honor == 1);

    // ───────── чтение ─────────

    public static Status Read()
    {
        var s = new Status();
        foreach (var (hive, all) in new[] { (Registry.CurrentUser, false), (Registry.LocalMachine, true) })
        {
            try
            {
                using var k = hive.OpenSubKey(LayersPath);
                if (k == null) continue;
                foreach (var name in k.GetValueNames())
                    if (k.GetValue(name) is string data && HasFlag(data) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        s.Apps.Add(new AppFlag(all, name, data));
            }
            catch (Exception ex) { Log.Error("оптимизация во весь экран: чтение флагов", ex); }
        }
        try
        {
            using var g = Registry.CurrentUser.OpenSubKey(GcsPath);
            s.GlobalOff = g != null && GlobalOffBy(g.GetValue(Behavior) as int?, g.GetValue(Mode) as int?, g.GetValue(Honor) as int?);
        }
        catch { }
        return s;
    }

    // ───────── копия прежних значений ─────────

    private sealed class Backup
    {
        public List<AppFlag> Apps { get; set; } = new();
        /// <summary>Значения общей настройки до изменения (null — значения не было).</summary>
        public Dictionary<string, int?> Global { get; set; }
    }

    private static Backup LoadBackup(AppSettings st)
    {
        try { return JsonSerializer.Deserialize<Backup>(st.Get(KBackup, "")) ?? new(); } catch { return new(); }
    }

    public static bool HasBackup(AppSettings st) { var b = LoadBackup(st); return b.Apps.Count > 0 || b.Global != null; }

    // ───────── изменение ─────────

    /// <summary>Включить оптимизацию обратно везде, где она выключена. Возвращает текст ошибки или null.</summary>
    public static string Fix(Status s, AppSettings st, bool admin)
    {
        var backup = LoadBackup(st);
        var errors = new List<string>();
        // Копия — до первого изменения и на диск: сбой посреди работы не оставит без прежних значений. Самое первое значение не затирается.
        foreach (var a in s.Apps.Where(a => !a.AllUsers || admin))
            if (!backup.Apps.Any(b => b.AllUsers == a.AllUsers && b.Exe.Equals(a.Exe, StringComparison.OrdinalIgnoreCase))) backup.Apps.Add(a);
        if (s.GlobalOff && backup.Global == null)
            using (var g = Registry.CurrentUser.OpenSubKey(GcsPath))
                backup.Global = new Dictionary<string, int?> { [Behavior] = g?.GetValue(Behavior) as int?, [Mode] = g?.GetValue(Mode) as int?, [Honor] = g?.GetValue(Honor) as int? };
        st.Set(KBackup, JsonSerializer.Serialize(backup));
        st.Save();
        foreach (var a in s.Apps)
        {
            if (a.AllUsers && !admin) { errors.Add(L.F("{0}: нужны права администратора", a.Title)); continue; }
            try
            {
                using var k = (a.AllUsers ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(LayersPath, true);
                if (k == null) continue;
                string rest = WithoutFlag(a.Data);
                if (rest == null) k.DeleteValue(a.Exe, false); else k.SetValue(a.Exe, rest, RegistryValueKind.String);
            }
            catch (Exception ex) { errors.Add(a.Title + ": " + ex.Message); }
        }
        if (s.GlobalOff)
        {
            try
            {
                using var g = Registry.CurrentUser.CreateSubKey(GcsPath, true);
                if (g.GetValue(Behavior) as int? == 2) g.SetValue(Behavior, 0, RegistryValueKind.DWord);
                if (g.GetValue(Honor) as int? == 1) g.SetValue(Honor, 0, RegistryValueKind.DWord);
            }
            catch (Exception ex) { errors.Add(L.T("общая настройка") + ": " + ex.Message); }
        }
        Log.Info($"оптимизация во весь экран включена обратно: программ {s.Apps.Count}, общая {(s.GlobalOff ? "да" : "нет")}" + (errors.Count > 0 ? "; ошибки: " + string.Join("; ", errors) : ""));
        return errors.Count > 0 ? string.Join("; ", errors) : null;
    }

    /// <summary>Записать обратно сохранённые значения. Возвращает текст ошибки или null.</summary>
    public static string Restore(AppSettings st, bool admin)
    {
        var backup = LoadBackup(st);
        var errors = new List<string>();
        var left = new List<AppFlag>();
        foreach (var a in backup.Apps)
        {
            if (a.AllUsers && !admin) { errors.Add(L.F("{0}: нужны права администратора", a.Title)); left.Add(a); continue; }
            try
            {
                using var k = (a.AllUsers ? Registry.LocalMachine : Registry.CurrentUser).CreateSubKey(LayersPath, true);
                // Настройки лежат в папке пользователя, их могла поправить любая программа: принимается только обычный путь к exe,
                // и возвращается только сам флаг — остальные флаги совместимости остаются такими, какие сейчас.
                if (!Regex.IsMatch(a.Exe ?? "", @"^[A-Za-z]:\\[^<>|""*?]+\.exe$", RegexOptions.IgnoreCase) || !HasFlag(a.Data)) continue;
                string now = k.GetValue(a.Exe) as string ?? "";
                if (!HasFlag(now)) k.SetValue(a.Exe, (now.Trim().Length == 0 ? "~" : now.Trim()) + " " + Flag, RegistryValueKind.String);
            }
            catch (Exception ex) { errors.Add(a.Title + ": " + ex.Message); left.Add(a); }
        }
        bool globalLeft = false;
        if (backup.Global != null)
        {
            try
            {
                using var g = Registry.CurrentUser.CreateSubKey(GcsPath, true);
                foreach (var (name, value) in backup.Global)
                {
                    if (name is not (Behavior or Mode or Honor)) continue;
                    // Вернуть только то, что обнулила программа: другое значение — уже чьё-то новое решение.
                    if (g.GetValue(name) as int? is int cur && cur != 0) continue;
                    if (value is int v) g.SetValue(name, v, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex) { errors.Add(L.T("общая настройка") + ": " + ex.Message); globalLeft = true; }
        }
        backup.Apps = left;
        if (!globalLeft) backup.Global = null;
        st.Set(KBackup, left.Count > 0 || backup.Global != null ? JsonSerializer.Serialize(backup) : "");
        st.Save();
        Log.Info("оптимизация во весь экран: возвращено как было" + (errors.Count > 0 ? "; ошибки: " + string.Join("; ", errors) : ""));
        return errors.Count > 0 ? string.Join("; ", errors) : null;
    }

    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }
        Check("флаг находится в строке «~ DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE»", HasFlag("~ DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE") && !HasFlag("~ HIGHDPIAWARE"));
        Check("без флага остаются другие: «~ HIGHDPIAWARE»", WithoutFlag("~ DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE") == "~ HIGHDPIAWARE");
        Check("только флаг — значение удаляется", WithoutFlag("~ DISABLEDXMAXIMIZEDWINDOWEDMODE") == null && WithoutFlag("DISABLEDXMAXIMIZEDWINDOWEDMODE") == null);
        Check("общая настройка: FSEBehavior 2 или Mode 2 + Honor 1 — выключена; по умолчанию — нет",
              GlobalOffBy(2, null, null) && GlobalOffBy(0, 2, 1) && !GlobalOffBy(null, 0, 0) && !GlobalOffBy(0, 2, 0));
        return fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails);
    }
}
