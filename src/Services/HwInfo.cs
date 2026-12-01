using System.IO.MemoryMappedFiles;
using System.Text;

namespace PulsePC.Services;

/// <summary>
/// Температура процессора из HWiNFO — запасной источник, когда MSI Afterburner не запущен (просьба пользователя, 24.11.2026).
/// HWiNFO выкладывает показания в общую память «HWiNFO_SENS_SM2», если в его настройках включена «Shared Memory Support».
/// Мы её только читаем: своего драйвера у Пульс ПК нет. В бесплатном HWiNFO общая память сама выключается через 12 часов —
/// тогда температуры нет, и программа подсказывает включить её снова.
/// </summary>
public static class HwInfo
{
    private const uint Signature = 0x53695748;      // 'HWiS'
    private const int HeaderSize = 44;
    private const int LabelLen = 128, UnitLen = 16;
    private const uint TypeTemp = 1;

    /// <summary>Подписи общей температуры процессора у Intel и AMD — по порядку предпочтения.</summary>
    private static readonly string[] CpuLabels = { "CPU Package", "CPU (Tctl/Tdie)", "CPU Die (average)", "CPU (Tdie)", "CPU (Tctl)", "Core Max" };

    /// <summary>Температура процессора, °C (NaN — HWiNFO не запущен или общая память выключена).</summary>
    public static double CpuTempC()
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
                return Parse(buf.AsSpan(0, got));
            }
            catch { }      // нет такой общей памяти — HWiNFO не запущен или «Shared Memory Support» выключена
        }
        return double.NaN;
    }

    /// <summary>Разобрать общую память HWiNFO (заголовок и записи показаний). Публичный ради самопроверки.</summary>
    public static double Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < HeaderSize || BitConverter.ToUInt32(b[..4]) != Signature) return double.NaN;   // 'DEAD' — HWiNFO закрывается
        uint offReadings = BitConverter.ToUInt32(b.Slice(32, 4)), size = BitConverter.ToUInt32(b.Slice(36, 4)), count = BitConverter.ToUInt32(b.Slice(40, 4));
        int need = 12 + LabelLen * 2 + UnitLen + 8;
        if (size < need || count == 0 || count > 20000 || offReadings >= b.Length) return double.NaN;
        var found = new double[CpuLabels.Length];
        Array.Fill(found, double.NaN);
        for (long i = 0; i < count; i++)
        {
            long at = offReadings + i * size;
            if (at + need > b.Length) break;
            var r = b.Slice((int)at, need);
            if (BitConverter.ToUInt32(r[..4]) != TypeTemp) continue;
            string label = Text(r.Slice(12, LabelLen));
            int k = Array.FindIndex(CpuLabels, x => x.Equals(label, StringComparison.OrdinalIgnoreCase));
            if (k < 0 || !double.IsNaN(found[k])) continue;
            double v = BitConverter.ToDouble(r.Slice(12 + LabelLen * 2 + UnitLen, 8));
            if (v > 0 && v < 150) found[k] = v;
        }
        foreach (double v in found) if (!double.IsNaN(v)) return v;
        return double.NaN;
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
        double now = CpuTempC();
        sb.AppendLine("На этом ПК: " + (double.IsNaN(now) ? "HWiNFO не отдаёт температуру" : $"{now:0} °C"));
        return (fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
