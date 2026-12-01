using Microsoft.Win32;

namespace PulsePC.Services;

/// <summary>
/// Включён ли «Ночной свет» Windows (плитка капсулы). Только чтение: состояние лежит в хранилище CloudStore текущего
/// пользователя, значение Data; байт [18] = 0x15 — включён, 0x13 — выключен. Нет ключа или данные короче — null.
/// Включать и выключать ночной свет программа не умеет: щелчок по плитке открывает «Параметры».
/// </summary>
public static class NightLight
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    /// <summary>Подмена чтения для проверок: не null — реестр не читается.</summary>
    internal static Func<byte[]> DataSource;

    /// <summary>true — включён, false — выключен, null — неизвестно (ключа нет, данные короче 19 байт или байт не 0x15 / 0x13).</summary>
    public static bool? IsOn()
    {
        try { return Parse(DataSource != null ? DataSource() : Read()); }
        catch { return null; }
    }

    internal static bool? Parse(byte[] data)
    {
        if (data == null || data.Length < 19) return null;
        return data[18] switch { 0x15 => true, 0x13 => false, _ => null };
    }

    private static byte[] Read()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key, false);
        return k?.GetValue("Data") as byte[];
    }

    public static string SelfTest()
    {
        var fails = new List<string>();
        var sb = new System.Text.StringBuilder();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        byte[] Data(int len, byte b) { var d = new byte[len]; if (len > 18) d[18] = b; return d; }

        Check("байт [18] = 0x15 — включён", Parse(Data(43, 0x15)) == true);
        Check("байт [18] = 0x13 — выключен", Parse(Data(43, 0x13)) == false);
        Check("ровно 19 байт читается", Parse(Data(19, 0x15)) == true);
        Check("короче 19 байт — null", Parse(Data(18, 0x15)) == null && Parse(new byte[0]) == null);
        Check("нет данных — null", Parse(null) == null);
        Check("незнакомый байт — null, а не «выключен»", Parse(Data(43, 0x42)) == null);

        var keep = DataSource;
        try
        {
            DataSource = () => Data(43, 0x15);
            Check("IsOn читает подставленные данные", IsOn() == true);
            DataSource = () => null;
            Check("нет ключа — IsOn даёт null", IsOn() == null);
            DataSource = () => throw new InvalidOperationException("сбой чтения");
            Check("сбой чтения — null, не исключение", IsOn() == null);
            DataSource = null;
            bool threw = false;
            try { IsOn(); } catch { threw = true; }
            Check("настоящее чтение реестра (только чтение) не бросает исключений", !threw);
        }
        finally { DataSource = keep; }

        return (fails.Count == 0 ? "OK ночной свет" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
