using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PulsePC.Services;

/// <summary>
/// Яркость внешних мониторов по DDC/CI (dxva2.dll: GetMonitorBrightness / SetMonitorBrightness). Монитор без DDC/CI в списке не появляется.
/// Чтение медленное (до сотен мс на монитор) — звать только из фона. Запись из ползунка идёт через <see cref="Request"/>:
/// не чаще раза в 150 мс на монитор, последнее значение всегда уходит.
/// Встроенный экран ноутбука (eDP) DDC/CI не отдаёт — его яркость идёт через драйвер дисплея: \\.\LCD и
/// IOCTL_VIDEO_QUERY_SUPPORTED_BRIGHTNESS / QUERY_DISPLAY_BRIGHTNESS / SET_DISPLAY_BRIGHTNESS (как в Monitorian), без новых пакетов.
/// Драйвер не поддерживает — ползунка нет.
/// </summary>
public static class MonitorBrightness
{
    /// <summary>Ключ — тот же, что у <see cref="ScreenInfo.Key"/>; Device — «\\.\DISPLAYn»; Min…Max — настоящие границы монитора, Current — в них.
    /// Panel — встроенный экран ноутбука (яркость через драйвер, уровни — из <see cref="PanelLevelsFn"/>).</summary>
    public sealed record Item(string Key, string Device, int Min, int Max, int Current, bool Panel = false);

    /// <summary>Запись значения (подменяется в проверках и снимках: настоящая яркость не трогается).</summary>
    internal static Func<string, int, bool> WriteFn = Set;
    /// <summary>Минимальный промежуток между записями одного монитора, мс.</summary>
    internal static int MinGapMs = 150;

    // ================================================================== чистые функции
    internal static int Clamp(int value, int min, int max) => max < min ? min : Math.Clamp(value, min, max);

    /// <summary>Значение монитора → проценты 0…100 для ползунка.</summary>
    internal static int ToPercent(Item i) => i == null || i.Max <= i.Min ? 0 : (int)Math.Round(100.0 * (Clamp(i.Current, i.Min, i.Max) - i.Min) / (i.Max - i.Min));

    /// <summary>Проценты ползунка → значение монитора (с обрезкой до Min…Max).</summary>
    internal static int FromPercent(Item i, int percent) => i == null ? 0 : Clamp(i.Min + (int)Math.Round((i.Max - i.Min) * Math.Clamp(percent, 0, 100) / 100.0), i.Min, i.Max);

    // ================================================================== запись с «последнее побеждает»
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> pending = new();
    private static readonly HashSet<string> running = new();

    /// <summary>Поставить значение в очередь: возвращается сразу; на мониторе остаётся последнее из присланных, записей не чаще раза в <see cref="MinGapMs"/>.</summary>
    internal static void Request(string key, int value)
    {
        lock (Gate)
        {
            pending[key] = value;
            if (!running.Add(key)) return;
        }
        _ = Task.Run(async () =>
        {
            while (true)
            {
                int v;
                lock (Gate)
                {
                    if (!pending.Remove(key, out v)) { running.Remove(key); return; }
                }
                try { if (!WriteFn(key, v)) Log.Info("яркость: монитор не принял значение"); } catch (Exception ex) { Log.Info("яркость: запись — " + ex.Message); }
                await Task.Delay(MinGapMs).ConfigureAwait(false);
            }
        });
    }

    /// <summary>Записи ещё идут или ждут (для проверок).</summary>
    internal static bool Busy { get { lock (Gate) return running.Count > 0; } }

    // ================================================================== Windows
    private static readonly object CacheGate = new();
    /// <summary>
    /// Один обмен по DDC/CI за раз: чтение и запись по одной шине I2C мешают друг другу, и монитор перестаёт отвечать
    /// (07.12.2026: чтение при открытии вкладки и записи ползунка шли одновременно — не проходило ни то, ни другое).
    /// </summary>
    private static readonly object Ddc = new();
    private static Dictionary<string, Item> cache = new();

    /// <summary>Последняя прочитанная яркость (без обращения к мониторам) — чтобы ползунок был виден сразу, пока идёт новое чтение.</summary>
    public static IReadOnlyList<Item> Cached() { lock (CacheGate) return cache.Values.ToList(); }

    /// <summary>
    /// Одно чтение в фоне через 20 с после запуска (капсула включена): DDC/CI отвечает секунду-две, и без этого ползунок яркости
    /// появлялся во вкладке «Устройства» с задержкой (замечание владельца 01.12.2026). Дальше значение обновляется при открытии вкладки.
    /// </summary>
    public static void Warm() => Task.Delay(20000).ContinueWith(_ => { try { Read(); } catch { } });

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size; public int L1, T1, R1, B1, L2, T2, R2, B2; public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr physical, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr physical, uint value);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);

    private static List<(IntPtr Handle, string Device)> Monitors()
    {
        var list = new List<(IntPtr, string)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
        {
            var mi = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfo(m, ref mi)) list.Add((m, mi.Device ?? ""));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Физические мониторы одного HMONITOR; вызывающий обязан вернуть их через <see cref="DestroyPhysicalMonitors"/>.</summary>
    private static PhysicalMonitor[] Physical(IntPtr monitor)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint n) || n == 0) return Array.Empty<PhysicalMonitor>();
        var arr = new PhysicalMonitor[n];
        return GetPhysicalMonitorsFromHMONITOR(monitor, n, arr) ? arr : Array.Empty<PhysicalMonitor>();
    }

    /// <summary>Яркость всех мониторов с DDC/CI и встроенного экрана ноутбука. МЕДЛЕННО — только в фоне. Ничего не меняет.</summary>
    public static IReadOnlyList<Item> Read()
    {
        IReadOnlyList<ScreenInfo> screens;
        try { screens = ScreensFn(); } catch { screens = Array.Empty<ScreenInfo>(); }
        return ReadFrom(screens, ddc: true);
    }

    /// <summary>Экраны Windows (подменяются в проверках).</summary>
    internal static Func<IReadOnlyList<ScreenInfo>> ScreensFn = () => DisplayCheck.ReadScreens();

    /// <summary>Сколько чтений подряд монитор не ответил по DDC/CI; после <see cref="MaxSilentKeeps"/> его прежнее значение не держится.</summary>
    private static readonly Dictionary<string, int> Misses = new(StringComparer.OrdinalIgnoreCase);
    internal const int MaxSilentKeeps = 3;

    internal static IReadOnlyList<Item> ReadFrom(IReadOnlyList<ScreenInfo> screens, bool ddc)
    {
        var result = new List<Item>();
        var silent = new List<string>();
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var s in screens) if (s.Gdi != "") keys.TryAdd(s.Gdi, s.Key);
            if (ddc) lock (Ddc) foreach (var (h, device) in Monitors())
            {
                var phys = Physical(h);
                try
                {
                    foreach (var p in phys)
                    {
                        // DDC/CI капризен: монитор отвечает не с первого раза (занят, только что проснулся или сменил частоту) — до трёх попыток.
                        uint min = 0, cur = 0, max = 0; bool ok = false;
                        for (int attempt = 0; attempt < 3 && !ok; attempt++)
                        {
                            if (attempt > 0) System.Threading.Thread.Sleep(120);
                            ok = GetMonitorBrightness(p.Handle, out min, out cur, out max) && max > min;
                        }
                        if (!ok) { Log.Info("яркость: " + device + " не ответил по DDC/CI (3 попытки)"); silent.Add(device); continue; }
                        result.Add(new Item(keys.TryGetValue(device, out var k) ? k : device, device, (int)min, (int)max, (int)Math.Clamp(cur, min, max)));
                        break;   // у «зеркальных» экранов физических мониторов несколько — берём первый, отвечающий по DDC/CI
                    }
                }
                finally { if (phys.Length > 0) DestroyPhysicalMonitors((uint)phys.Length, phys); }
            }
        }
        catch (Exception ex) { Log.Info("яркость: чтение — " + ex.Message); }
        try { AddPanel(result, screens); }
        catch (Exception ex) { Log.Info("яркость встроенного экрана: чтение — " + ex.Message); }
        Dictionary<string, Item> before; lock (CacheGate) before = cache;
        // Держим значение только у монитора, который молчит недолго: выключенный DDC/CI в меню монитора или дежурный режим
        // иначе держали бы ползунок вечно, и каждое его движение тратило бы по три попытки записи.
        lock (Misses)
        {
            foreach (var i in result) Misses.Remove(i.Device ?? "");
            foreach (var dev in silent) Misses[dev] = Misses.TryGetValue(dev, out int n) ? n + 1 : 1;
            silent.RemoveAll(dev => Misses[dev] > MaxSilentKeeps);
        }
        KeepSilent(result, silent, before, keys.Count == 0 ? null : new HashSet<string>(keys.Values, StringComparer.OrdinalIgnoreCase));
        var fresh = new Dictionary<string, Item>();
        foreach (var i in result) fresh.TryAdd(i.Key, i);      // на случай одинаковых ключей: первый, без исключения
        lock (CacheGate) cache = fresh;
        return result;
    }

    /// <summary>
    /// Монитор, который сейчас не ответил по DDC/CI, но раньше отвечал, остаётся с прежним значением: ползунок не пропадает,
    /// а запись идёт по известному адресу (некоторые мониторы отвечают через раз, особенно сразу после записи — 07.12.2026).
    /// Экран, которого больше нет среди экранов Windows (<paramref name="screenKeys"/>), не держится; null — экраны не прочитаны.
    /// </summary>
    internal static void KeepSilent(List<Item> result, IEnumerable<string> silentDevices, IReadOnlyDictionary<string, Item> before, ISet<string> screenKeys)
    {
        if (before == null) return;
        foreach (var dev in silentDevices)
        {
            var old = before.Values.FirstOrDefault(i => !i.Panel && string.Equals(i.Device, dev, StringComparison.OrdinalIgnoreCase));
            if (old == null || (screenKeys != null && !screenKeys.Contains(old.Key))) continue;
            if (!result.Any(i => string.Equals(i.Key, old.Key, StringComparison.OrdinalIgnoreCase))) result.Add(old);
        }
    }

    // ================================================================== встроенный экран ноутбука
    /// <summary>Уровни яркости, которые поддерживает драйвер встроенного экрана (0…100); null — не поддерживает. Подменяется в проверках.</summary>
    internal static Func<byte[]> PanelLevelsFn = QueryPanelLevels;
    /// <summary>Яркость встроенного экрана сейчас (для текущего питания: от сети или от батареи); −1 — не прочитать.</summary>
    internal static Func<int> PanelReadFn = QueryPanelBrightness;
    /// <summary>Записать яркость встроенного экрана (уровень из поддерживаемых).</summary>
    internal static Func<int, bool> PanelWriteFn = SetPanelBrightness;
    private static byte[] panelLevels;

    /// <summary>Встроенный экран без DDC/CI: если драйвер отдаёт уровни яркости — запись с Panel = true.</summary>
    internal static void AddPanel(List<Item> result, IReadOnlyList<ScreenInfo> screens)
    {
        var panel = screens?.FirstOrDefault(s => s.Internal);
        if (panel == null || result.Any(i => string.Equals(i.Key, panel.Key, StringComparison.OrdinalIgnoreCase))) return;
        var levels = PanelLevelsFn();
        if (levels == null || levels.Length == 0) return;
        int min = levels.Min(), max = levels.Max();
        if (max <= min) return;
        int cur = PanelReadFn();
        if (cur < 0) return;
        panelLevels = levels;
        result.Add(new Item(panel.Key, panel.Gdi, min, max, Clamp(cur, min, max), Panel: true));
    }

    /// <summary>Ближайший уровень из поддерживаемых драйвером (у многих ноутбуков их 11 или 101).</summary>
    internal static int Snap(int value, byte[] levels)
    {
        if (levels == null || levels.Length == 0) return value;
        int best = levels[0];
        foreach (var l in levels) if (Math.Abs(l - value) < Math.Abs(best - value)) best = l;
        return best;
    }

    // IOCTL видеоустройства (ntddvdeo.h): CTL_CODE(FILE_DEVICE_VIDEO = 0x23, функция, METHOD_BUFFERED, FILE_ANY_ACCESS).
    internal static uint VideoIoctl(uint function) => (0x23u << 16) | (function << 2);
    internal static readonly uint IoctlQuerySupported = VideoIoctl(0x125), IoctlQueryBrightness = VideoIoctl(0x126), IoctlSetBrightness = VideoIoctl(0x127);
    private const byte PolicyAc = 1, PolicyDc = 2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    private static SafeFileHandle OpenLcd() => CreateFile(@"\\.\LCD", 0x80000000 | 0x40000000, 0x1 | 0x2, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);

    private static byte[] QueryPanelLevels()
    {
        using var h = OpenLcd();
        if (h.IsInvalid) return null;
        var buf = new byte[256];
        if (!DeviceIoControl(h, IoctlQuerySupported, null, 0, buf, buf.Length, out int got, IntPtr.Zero) || got <= 0) return null;
        return buf.Take(Math.Min(got, buf.Length)).Where(b => b <= 100).Distinct().OrderBy(b => b).ToArray();
    }

    private static int QueryPanelBrightness()
    {
        using var h = OpenLcd();
        if (h.IsInvalid) return -1;
        var b = new byte[3];      // DISPLAY_BRIGHTNESS: политика, от сети, от батареи
        if (!DeviceIoControl(h, IoctlQueryBrightness, null, 0, b, b.Length, out _, IntPtr.Zero)) return -1;
        return BatteryInfo.Read().OnBattery ? b[2] : b[1];
    }

    private static bool SetPanelBrightness(int value)
    {
        using var h = OpenLcd();
        if (h.IsInvalid) return false;
        byte v = (byte)Math.Clamp(value, 0, 100);
        // Меняется яркость для текущего питания (от сети или от батареи) — вторую Windows хранит отдельно, её не трогаем.
        var b = BatteryInfo.Read().OnBattery ? new byte[] { PolicyDc, 0, v } : new byte[] { PolicyAc, v, 0 };
        return DeviceIoControl(h, IoctlSetBrightness, b, b.Length, null, 0, out _, IntPtr.Zero);
    }

    /// <summary>Записать яркость (значение монитора; за пределами Min…Max обрезается). Медленно — из фона. Получилось ли.</summary>
    public static bool Set(string key, int value)
    {
        Item known;
        lock (CacheGate) cache.TryGetValue(key ?? "", out known);
        if (known == null) { Read(); lock (CacheGate) cache.TryGetValue(key ?? "", out known); }
        if (known == null) return false;
        if (known.Panel) return PanelWriteFn(Snap(Clamp(value, known.Min, known.Max), panelLevels));
        uint v = (uint)Clamp(value, known.Min, known.Max);
        lock (Ddc)
        {
            // Как и при чтении, монитор может не ответить с первого раза — до трёх попыток.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(100);
                foreach (var (h, device) in Monitors())
                {
                    if (!string.Equals(device, known.Device, StringComparison.OrdinalIgnoreCase)) continue;
                    var phys = Physical(h);
                    try
                    {
                        foreach (var p in phys) if (SetMonitorBrightness(p.Handle, v)) return true;
                    }
                    finally { if (phys.Length > 0) DestroyPhysicalMonitors((uint)phys.Length, phys); }
                }
            }
        }
        return false;
    }

    // ================================================================== самопроверка (--feature-test MonitorBrightness)
    public static string SelfTest()
    {
        var fails = new List<string>();
        var sb = new System.Text.StringBuilder();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        Check("обрезка: ниже Min, выше Max, внутри", Clamp(-5, 0, 100) == 0 && Clamp(150, 0, 100) == 100 && Clamp(42, 0, 100) == 42 && Clamp(3, 10, 90) == 10 && Clamp(95, 10, 90) == 90);
        Check("обрезка: перевёрнутые границы не бросают", Clamp(5, 50, 20) == 50);
        var it = new Item("K", "\\\\.\\DISPLAY1", 10, 90, 50);
        Check("проценты: 50 из 10…90 — 50 %, обратно — 50", ToPercent(it) == 50 && FromPercent(it, 50) == 50);
        Check("проценты: 0 и 100 — границы, за пределами обрезается", FromPercent(it, 0) == 10 && FromPercent(it, 100) == 90 && FromPercent(it, 250) == 90 && FromPercent(it, -4) == 10);
        Check("проценты: пустой диапазон и null — 0", ToPercent(new Item("K", "d", 5, 5, 5)) == 0 && ToPercent(null) == 0);

        var keepFn = WriteFn; var keepGap = MinGapMs;
        try
        {
            var written = new List<int>();
            WriteFn = (_, v) => { lock (written) written.Add(v); return true; };
            MinGapMs = 60;
            for (int i = 1; i <= 10; i++) Request("A", i * 10);
            var t0 = DateTime.UtcNow;
            while (Busy && DateTime.UtcNow - t0 < TimeSpan.FromSeconds(3)) Thread.Sleep(10);
            int n; int last;
            lock (written) { n = written.Count; last = written.Count > 0 ? written[^1] : -1; }
            Check($"серия из 10 быстрых Request: ушло записей {n} (не больше 3), последняя — 100", n is >= 1 and <= 3 && last == 100);
            lock (written) written.Clear();
            Request("A", 30); Thread.Sleep(5); Request("B", 70);
            t0 = DateTime.UtcNow;
            while (Busy && DateTime.UtcNow - t0 < TimeSpan.FromSeconds(3)) Thread.Sleep(10);
            lock (written) Check("два монитора пишутся независимо", written.Contains(30) && written.Contains(70));
            WriteFn = (_, _) => throw new InvalidOperationException("сбой");
            Request("A", 5);
            t0 = DateTime.UtcNow;
            while (Busy && DateTime.UtcNow - t0 < TimeSpan.FromSeconds(3)) Thread.Sleep(10);
            Check("сбой записи не роняет очередь", !Busy);
        }
        finally { WriteFn = keepFn; MinGapMs = keepGap; }

        Check("запись в неизвестный ключ — false, без исключения", !Set("нет-такого-ключа", 50));

        // Монитор не ответил по DDC/CI один раз — ползунок остаётся с прежним значением (07.12.2026).
        var prev = new Dictionary<string, Item> { ["SAM"] = new("SAM", "\\\\.\\DISPLAY1", 0, 100, 60), ["DEL"] = new("DEL", "\\\\.\\DISPLAY2", 0, 100, 30) };
        var now = new List<Item> { new("DEL", "\\\\.\\DISPLAY2", 0, 100, 35) };
        KeepSilent(now, new[] { "\\\\.\\DISPLAY1" }, prev, new HashSet<string> { "SAM", "DEL" });
        Check("не ответил — остаётся прежнее значение, ответивший — новое", now.Count == 2 && now.Any(i => i.Key == "SAM" && i.Current == 60) && now.Any(i => i.Key == "DEL" && i.Current == 35));
        var gone = new List<Item>();
        KeepSilent(gone, new[] { "\\\\.\\DISPLAY1" }, prev, new HashSet<string> { "DEL" });
        var never = new List<Item>();
        KeepSilent(never, new[] { "\\\\.\\DISPLAY3" }, prev, null);
        Check("экрана больше нет или монитор раньше не отвечал — не держится", gone.Count == 0 && never.Count == 0);

        // Встроенный экран ноутбука (L-6): подставные экраны и подставной драйвер — настоящая яркость не трогается.
        Check("коды IOCTL яркости: 0x230494, 0x230498, 0x23049C",
            IoctlQuerySupported == 0x230494 && IoctlQueryBrightness == 0x230498 && IoctlSetBrightness == 0x23049C);
        Check("ближайший уровень: 60 из 0/25/50/75/100 — 50, 63 — 75, без уровней — как есть",
            Snap(60, new byte[] { 0, 25, 50, 75, 100 }) == 50 && Snap(63, new byte[] { 0, 25, 50, 75, 100 }) == 75 && Snap(42, null) == 42);
        var keepLevels = PanelLevelsFn; var keepRead = PanelReadFn; var keepWrite = PanelWriteFn; var keepScreens = ScreensFn;
        try
        {
            var written = new List<int>();
            PanelWriteFn = v => { written.Add(v); return true; };
            PanelReadFn = () => 40;
            var laptop = new List<ScreenInfo> { new() { Key = "LAPTOP-EDP", Gdi = "\\\\.\\DISPLAY1", Internal = true }, new() { Key = "EXT", Gdi = "\\\\.\\DISPLAY2" } };
            PanelLevelsFn = () => new byte[] { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };
            var items = ReadFrom(laptop, ddc: false);
            var p = items.FirstOrDefault(i => i.Key == "LAPTOP-EDP");
            Check("ноутбук: у встроенного экрана есть ползунок (0…100, сейчас 40), у внешнего без DDC/CI — нет",
                p != null && p.Panel && p.Min == 0 && p.Max == 100 && p.Current == 40 && items.Count == 1);
            Check("ноутбук: запись идёт через драйвер, к ближайшему уровню (57 → 60)", Set("LAPTOP-EDP", 57) && written.Count == 1 && written[0] == 60);
            PanelLevelsFn = () => null;
            Check("драйвер не поддерживает яркость — ползунка нет", ReadFrom(laptop, ddc: false).Count == 0);
            PanelLevelsFn = () => new byte[] { 0, 50, 100 };
            Check("настольный (встроенного экрана нет) — драйвер не спрашивается", ReadFrom(new List<ScreenInfo> { new() { Key = "EXT", Gdi = "\\\\.\\DISPLAY2" } }, ddc: false).Count == 0);
        }
        finally
        {
            PanelLevelsFn = keepLevels; PanelReadFn = keepRead; PanelWriteFn = keepWrite; ScreensFn = keepScreens;
            lock (CacheGate) cache = new();
        }
        return (fails.Count == 0 ? "OK яркость мониторов" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
