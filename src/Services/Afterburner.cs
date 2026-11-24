using System.IO.MemoryMappedFiles;
using System.Text;

namespace PulsePC.Services;

/// <summary>
/// Температура процессора из MSI Afterburner. Своего драйвера у Пульс ПК нет, и Windows температуру процессора надёжно
/// не отдаёт. Afterburner (бесплатный, работает на любых ПК, не только MSI) читает её сам и выкладывает показания
/// в общую память «MAHMSharedMemory» — оттуда же их берёт RivaTuner. Мы её только читаем; Afterburner не запущен —
/// температуры нет (NaN), и программа о ней молчит.
/// В Afterburner в «Настройки → Мониторинг» должна быть отмечена «Температура ЦП» (по умолчанию она отмечена).
/// </summary>
public static class Afterburner
{
    private const string MapName = "MAHMSharedMemory";
    private const uint Signature = 0x4D41484D;      // 'MAHM'
    private const int MaxPath = 260;                   // MAX_PATH: длина строковых полей записи
    private const uint CpuTempId = 0x80;            // MONITORING_SOURCE_ID_CPU_TEMPERATURE

    private static readonly object gate = new();
    private static DateTime readAt = DateTime.MinValue;
    private static double last = double.NaN;
    private static bool seen;

    /// <summary>Температура процессора, °C (NaN — Afterburner не запущен или не следит за ней). Читается не чаще раза в секунду.</summary>
    public static double CpuTempC()
    {
        lock (gate)
        {
            if ((DateTime.UtcNow - readAt).TotalSeconds < 1) return last;
            readAt = DateTime.UtcNow;
            last = Read();
            if (!double.IsNaN(last)) seen = true;
            return last;
        }
    }

    /// <summary>Afterburner запущен и отдаёт температуру процессора.</summary>
    public static bool HasCpuTemp => !double.IsNaN(CpuTempC());

    /// <summary>
    /// Температура пропала: с запуска Пульс ПК Afterburner её уже отдавал, а сейчас — нет (Afterburner закрыли или он упал).
    /// Тогда об этом говорится прямо в оверлее и на «Обзоре», а не только уведомлением Windows: у многих они выключены.
    /// </summary>
    public static bool Lost => double.IsNaN(CpuTempC()) && seen;

    /// <summary>Для самопроверки: сбросить «уже видели температуру».</summary>
    internal static void ForgetSeen() { lock (gate) { seen = false; } }

    private static double Read()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            int len = (int)Math.Min(view.Length, 4 * 1024 * 1024);
            var buf = new byte[len];
            int got = 0;
            while (got < len) { int n = view.Read(buf, got, len - got); if (n <= 0) break; got += n; }
            return Parse(buf.AsSpan(0, got));
        }
        catch { return double.NaN; }      // Afterburner не запущен (общей памяти нет) или закрывается
    }

    /// <summary>
    /// Разобрать общую память Afterburner (заголовок MAHM 2.x и записи показаний). Публичный ради самопроверки.
    /// Берётся общая «CPU temperature»; если её нет — самая горячая из «CPU1 temperature», «CPU2 temperature»…
    /// </summary>
    public static double Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 24) return double.NaN;
        uint sig = BitConverter.ToUInt32(b[..4]);
        if (sig != Signature) return double.NaN;                 // 0xDEAD — Afterburner закрывается
        uint headerSize = BitConverter.ToUInt32(b.Slice(8, 4));
        uint count = BitConverter.ToUInt32(b.Slice(12, 4));
        uint entrySize = BitConverter.ToUInt32(b.Slice(16, 4));
        if (headerSize < 24 || entrySize < 5 * MaxPath + 16 || count > 512) return double.NaN;
        double total = double.NaN, cores = double.NaN;
        for (uint i = 0; i < count; i++)
        {
            long at = headerSize + (long)i * entrySize;
            if (at + entrySize > b.Length) break;
            var e = b.Slice((int)at, (int)entrySize);
            string name = Ascii(e[..MaxPath]);
            float data = BitConverter.ToSingle(e.Slice(5 * MaxPath, 4));
            uint id = entrySize >= 5 * MaxPath + 24 ? BitConverter.ToUInt32(e.Slice(5 * MaxPath + 20, 4)) : uint.MaxValue;
            if (float.IsNaN(data) || data <= 0 || data > 150 || data == float.MaxValue) continue;
            // У Afterburner один и тот же id (0x80) и у общей температуры, и у каждого ядра («CPU1 temperature»…) — различаем по имени.
            bool core = name.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) && name.Length > 3 && char.IsDigit(name[3]);
            if (core && (id == CpuTempId || name.EndsWith(" temperature", StringComparison.OrdinalIgnoreCase)))
                cores = double.IsNaN(cores) ? data : Math.Max(cores, data);
            else if (name.Equals("CPU temperature", StringComparison.OrdinalIgnoreCase) || (id == CpuTempId && double.IsNaN(total)))
                total = data;
        }
        return !double.IsNaN(total) ? total : cores;
    }

    private static string Ascii(ReadOnlySpan<byte> s)
    {
        int z = s.IndexOf((byte)0);
        return Encoding.ASCII.GetString(z < 0 ? s : s[..z]);
    }

    /// <summary>Самопроверка разбора на подставной памяти (сам Afterburner не нужен).</summary>
    public static string SelfTest()
    {
        var sb = new StringBuilder();
        int failed = 0;
        void Check(string name, bool ok) { sb.AppendLine((ok ? "  ok   " : "  FAIL ") + name); if (!ok) failed++; }

        byte[] Build(params (string Name, float Data, uint Id)[] entries)
        {
            const int header = 32, entry = 5 * MaxPath + 24;
            var buf = new byte[header + entries.Length * entry];
            BitConverter.GetBytes(Signature).CopyTo(buf, 0);
            BitConverter.GetBytes(0x00020000u).CopyTo(buf, 4);
            BitConverter.GetBytes((uint)header).CopyTo(buf, 8);
            BitConverter.GetBytes((uint)entries.Length).CopyTo(buf, 12);
            BitConverter.GetBytes((uint)entry).CopyTo(buf, 16);
            for (int i = 0; i < entries.Length; i++)
            {
                int at = header + i * entry;
                Encoding.ASCII.GetBytes(entries[i].Name).CopyTo(buf, at);
                BitConverter.GetBytes(entries[i].Data).CopyTo(buf, at + 5 * MaxPath);
                BitConverter.GetBytes(entries[i].Id).CopyTo(buf, at + 5 * MaxPath + 20);
            }
            return buf;
        }

        Check("общая температура процессора", Parse(Build(("GPU temperature", 61, 0), ("CPU temperature", 67, CpuTempId), ("CPU usage", 30, 0x81))) == 67);
        Check("нет общей — самое горячее ядро", Parse(Build(("CPU1 temperature", 58, 0x400), ("CPU2 temperature", 71, 0x401))) == 71);
        Check("ядра с тем же id 0x80, что и общая (как в Afterburner 4.6.6), — берётся общая", Parse(Build(("CPU1 temperature", 37, CpuTempId), ("CPU7 temperature", 41, CpuTempId), ("CPU temperature", 41, CpuTempId))) == 41);
        Check("ядра с id 0x80 без общей — самое горячее", Parse(Build(("CPU1 temperature", 37, CpuTempId), ("CPU7 temperature", 44, CpuTempId))) == 44);
        Check("без температуры процессора — NaN", double.IsNaN(Parse(Build(("GPU temperature", 61, 0)))));
        var dead = Build(("CPU temperature", 67, CpuTempId)); BitConverter.GetBytes(0xDEADu).CopyTo(dead, 0);
        Check("Afterburner закрывается (0xDEAD) — NaN", double.IsNaN(Parse(dead)));
        Check("пустое значение (FLT_MAX) пропускается", double.IsNaN(Parse(Build(("CPU temperature", float.MaxValue, CpuTempId)))));
        Check("мусор вместо памяти — NaN", double.IsNaN(Parse(new byte[10])));
        return (failed == 0 ? "OK" : $"FAIL {failed}") + Environment.NewLine + sb;
    }
}
