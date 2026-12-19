using System.IO.MemoryMappedFiles;
using System.Text;

namespace PulsePC.Services;

/// <summary>
/// Температура и мощность процессора из HWiNFO — запасной источник, когда MSI Afterburner их не отдаёт (просьба пользователя, 24.11.2026).
/// HWiNFO выкладывает показания в общую память «HWiNFO_SENS_SM2», если в его настройках включена «Shared Memory Support».
/// Мы её только читаем: своего драйвера у Пульс ПК нет. В бесплатном HWiNFO общая память сама выключается через 12 часов —
/// тогда температуры нет, и программа подсказывает включить её снова.
/// </summary>
public static class HwInfo
{
    private const uint Signature = 0x53695748;      // 'HWiS'
    private const int HeaderSize = 44;
    private const int LabelLen = 128, UnitLen = 16;
    private const uint TypeTemp = 1, TypePower = 5;

    /// <summary>Подписи общей температуры процессора у Intel и AMD — по порядку предпочтения.</summary>
    private static readonly string[] CpuLabels = { "CPU Package", "CPU (Tctl/Tdie)", "CPU Die (average)", "CPU (Tdie)", "CPU (Tctl)", "Core Max" };

    /// <summary>Подписи мощности всего процессора: у Intel и AMD «CPU Package Power», у старых Ryzen — «CPU PPT».</summary>
    private static readonly string[] PowerLabels = { "CPU Package Power", "CPU PPT" };

    /// <summary>Температура процессора, °C (NaN — HWiNFO не запущен или общая память выключена).</summary>
    public static double CpuTempC() => Read().Temp;

    /// <summary>Температура (°C) и мощность (Вт) процессора за одно чтение; NaN — показания нет.</summary>
    public static (double Temp, double Power) Read()
    {
        foreach (string name in new[] { @"Global\HWiNFO_SENS_SM2", "HWiNFO_SENS_SM2" })
        {
            try
            {
                using var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                using var view = map.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
                int len = (int)Math.Min(view.Length, 8 * 1024 * 1024);
                var buf = new byte[len];
                int got = 0;
                while (got < len) { int n = view.Read(buf, got, len - got); if (n <= 0) break; got += n; }
                return ParseAll(buf.AsSpan(0, got));
            }
            catch { }      // нет такой общей памяти — HWiNFO не запущен или «Shared Memory Support» выключена
        }
        return (double.NaN, double.NaN);
    }

    /// <summary>Разобрать общую память HWiNFO (заголовок и записи показаний). Публичный ради самопроверки.</summary>
    public static double Parse(ReadOnlySpan<byte> b) => ParseAll(b).Temp;

    /// <summary>Температура и мощность процессора из общей памяти HWiNFO.</summary>
    public static (double Temp, double Power) ParseAll(ReadOnlySpan<byte> b)
    {
        var none = (double.NaN, double.NaN);
        if (b.Length < HeaderSize || BitConverter.ToUInt32(b[..4]) != Signature) return none;   // 'DEAD' — HWiNFO закрывается
        uint offReadings = BitConverter.ToUInt32(b.Slice(32, 4)), size = BitConverter.ToUInt32(b.Slice(36, 4)), count = BitConverter.ToUInt32(b.Slice(40, 4));
        int need = 12 + LabelLen * 2 + UnitLen + 8;
        if (size < need || count == 0 || count > 20000 || offReadings >= b.Length) return none;
        var temps = new double[CpuLabels.Length];
        var powers = new double[PowerLabels.Length];
        Array.Fill(temps, double.NaN);
        Array.Fill(powers, double.NaN);
        for (long i = 0; i < count; i++)
        {
            long at = offReadings + i * size;
            if (at + need > b.Length) break;
            var r = b.Slice((int)at, need);
            uint type = BitConverter.ToUInt32(r[..4]);
            if (type != TypeTemp && type != TypePower) continue;
            string label = Text(r.Slice(12, LabelLen));
            var (labels, found, max) = type == TypeTemp ? (CpuLabels, temps, 150.0) : (PowerLabels, powers, 1000.0);
            int k = Array.FindIndex(labels, x => x.Equals(label, StringComparison.OrdinalIgnoreCase));
            if (k < 0 || !double.IsNaN(found[k])) continue;
            double v = BitConverter.ToDouble(r.Slice(12 + LabelLen * 2 + UnitLen, 8));
            if (v > 0 && v < max) found[k] = v;
        }
        return (First(temps), First(powers));
        static double First(double[] a) { foreach (double v in a) if (!double.IsNaN(v)) return v; return double.NaN; }
    }

    private static string Text(ReadOnlySpan<byte> s)
    {
        int end = s.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? s[..end] : s).Trim();
    }

    // ================================================================== самопроверка
    /// <summary>Подставная общая память: заголовок и записи (тип, подпись, значение).</summary>
    internal static byte[] BuildFake(params (uint Type, string Label, double Value)[] readings)
    {
        const int size = 12 + LabelLen * 2 + UnitLen + 32;
        var b = new byte[HeaderSize + size * readings.Length];
        BitConverter.GetBytes(Signature).CopyTo(b, 0);
        BitConverter.GetBytes((uint)HeaderSize).CopyTo(b, 32);
        BitConverter.GetBytes((uint)size).CopyTo(b, 36);
        BitConverter.GetBytes((uint)readings.Length).CopyTo(b, 40);
        for (int i = 0; i < readings.Length; i++)
        {
            int at = HeaderSize + i * size;
            BitConverter.GetBytes(readings[i].Type).CopyTo(b, at);
            Encoding.Latin1.GetBytes(readings[i].Label).CopyTo(b, at + 12);
            BitConverter.GetBytes(readings[i].Value).CopyTo(b, at + 12 + LabelLen * 2 + UnitLen);
        }
        return b;
    }

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        Check("Intel: «CPU Package», а не мощность с тем же именем и не отдельное ядро",
            Parse(BuildFake((5, "CPU Package Power", 65), (1, "Core #0", 58), (1, "CPU Package", 64))) == 64);
        Check("AMD: «CPU (Tctl/Tdie)»", Parse(BuildFake((1, "CPU (Tctl/Tdie)", 71.5), (1, "CPU CCD1 (Tdie)", 69))) == 71.5);
        Check("общей нет — «Core Max»", Parse(BuildFake((1, "Core Max", 77), (1, "GPU Temperature", 60))) == 77);
        Check("нет температуры процессора — NaN", double.IsNaN(Parse(BuildFake((1, "GPU Temperature", 60)))));
        var dead = BuildFake((1, "CPU Package", 64));
        Encoding.ASCII.GetBytes("DEAD").CopyTo(dead, 0);
        Check("HWiNFO закрывается («DEAD») — NaN", double.IsNaN(Parse(dead)));
        Check("обрезанная память — NaN, без падения", double.IsNaN(Parse(BuildFake((1, "CPU Package", 64)).AsSpan(0, 60))));
        var both = ParseAll(BuildFake((1, "CPU Package", 64), (5, "IA Cores Power", 40), (5, "CPU Package Power", 182.5)));
        Check("мощность: «CPU Package Power» (182,5 Вт, выше предела температуры), а не мощность ядер", both.Temp == 64 && both.Power == 182.5);
        Check("старый Ryzen: «CPU PPT»", ParseAll(BuildFake((5, "CPU PPT", 88))).Power == 88);
        Check("нет мощности процессора — NaN", double.IsNaN(ParseAll(BuildFake((1, "CPU Package", 64))).Power));
        double now = CpuTempC();
        sb.AppendLine("На этом ПК: " + (double.IsNaN(now) ? "HWiNFO не отдаёт температуру" : $"{now:0} °C"));
        return (fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
