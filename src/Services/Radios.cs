using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace PulsePC.Services;

public enum RadioKind { WiFi, Bluetooth }

/// <summary>
/// Настоящие радио Windows (Wi‑Fi, Bluetooth) для плиток капсулы: состояние и включение через Windows.Devices.Radios.
/// Привязка к WinRT — вручную, как у GSMTC (<see cref="PanelMedia"/>): свои интерфейсы, ожидание IAsyncOperation, свой поток MTA.
/// Состояние читается в фоне и лежит в кэше (State не ждёт систему); любой сбой привязки — State даёт null, Set — false:
/// плитка тогда просто открывает «Параметры», как раньше. Тесты ничего не трогают: StateSource и DryRun.
/// </summary>
public static class Radios
{
    // Windows.Devices.Radios: RadioKind { Other 0, WiFi 1, MobileBroadband 2, Bluetooth 3, FM 4 }, RadioState { Unknown 0, On 1, Off 2, Disabled 3 },
    // RadioAccessStatus { Unspecified 0, Allowed 1, DeniedByUser 2, DeniedBySystem 3 }. IID — из windows.devices.radios.h (SDK 10.0.22621).
    private const string RadioClass = "Windows.Devices.Radios.Radio";
    private const int WaitMs = 8000, FreshMs = 3000;

    /// <summary>Подмена состояния для проверок: не null — системные радио не читаются.</summary>
    internal static Func<RadioKind, bool?> StateSource;

    /// <summary>Не null — Set только дописывает сюда («wifi off», «bluetooth on») и ничего не делает с системой.</summary>
    internal static List<string> DryRun;

    private static readonly bool?[] cache = new bool?[2];
    private static long cacheAt;
    private static int refreshing;
    private static readonly BlockingCollection<Action> work = new();
    private static Thread thread;

    /// <summary>true — включено, false — выключено, null — радио нет, доступ запрещён или привязка не удалась. Не ждёт: устаревший кэш обновляется в фоне.</summary>
    public static bool? State(RadioKind kind)
    {
        if (StateSource != null) return StateSource(kind);
        if (Environment.TickCount64 - Volatile.Read(ref cacheAt) > FreshMs) Refresh();
        lock (cache) return cache[(int)kind];
    }

    /// <summary>Обновить кэш в фоне (если уже не идёт).</summary>
    public static void Refresh()
    {
        if (StateSource != null || DryRun != null) return;
        if (Interlocked.Exchange(ref refreshing, 1) != 0) return;
        Run(() => { Read(); return true; }).ContinueWith(_ => { Volatile.Write(ref cacheAt, Environment.TickCount64); Volatile.Write(ref refreshing, 0); });
    }

    /// <summary>Включить или выключить все радио этого вида. false — нет доступа или привязка не удалась: вызывающий открывает «Параметры».</summary>
    public static Task<bool> Set(RadioKind kind, bool on)
    {
        if (DryRun != null)
        {
            DryRun.Add((kind == RadioKind.WiFi ? "wifi " : "bluetooth ") + (on ? "on" : "off"));
            return Task.FromResult(true);
        }
        return Run(() => SetNow(kind, on));
    }

    /// <summary>Состояние WinRT → вкл/выкл. Unknown и Disabled (отключено системой или переключателем) — null: приложение им не управляет.</summary>
    internal static bool? FromState(int state) => state switch { 1 => true, 2 => false, _ => null };

    internal static RadioKind? FromKind(int kind) => kind switch { 1 => RadioKind.WiFi, 3 => RadioKind.Bluetooth, _ => null };

    // ================================================================== свой поток MTA
    private static Task<T> Run<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        lock (work)
            if (thread == null)
            {
                thread = new Thread(() =>
                {
                    RoInitialize(1);
                    foreach (var a in work.GetConsumingEnumerable()) { try { a(); } catch { } }
                }) { IsBackground = true, Name = "Radios" };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
            }
        work.Add(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { Log.Info("радио: " + ex.Message); tcs.SetResult(default); }
        });
        return tcs.Task;
    }

    private static void Read()
    {
        bool? wifi = null, bt = null;
        try
        {
            foreach (var (kind, state, r) in Enumerate())
            {
                Marshal.ReleaseComObject(r);
                var v = FromState(state);
                if (v == null) continue;
                if (kind == RadioKind.WiFi) wifi = (wifi ?? false) || v.Value;
                else bt = (bt ?? false) || v.Value;
            }
        }
        catch (Exception ex) { Log.Info("радио: чтение — " + ex.Message); }
        lock (cache) { cache[0] = wifi; cache[1] = bt; }
    }

    private static bool SetNow(RadioKind kind, bool on)
    {
        var statics = Statics();
        try
        {
            Hr(statics.RequestAccessAsync(out IntPtr op));
            if (AwaitInt(op) != 1) return false;
        }
        finally { Marshal.ReleaseComObject(statics); }
        bool any = false, ok = true;
        foreach (var (k, _, r) in Enumerate())
        {
            try
            {
                if (k != kind) continue;
                any = true;
                Hr(r.SetStateAsync(on ? 1 : 2, out IntPtr op));
                if (AwaitInt(op) != 1) ok = false;
            }
            finally { Marshal.ReleaseComObject(r); }
        }
        Read();
        Volatile.Write(ref cacheAt, Environment.TickCount64);
        return any && ok;
    }

    private static IRadioStatics Statics()
    {
        IntPtr cls = HString(RadioClass);
        try
        {
            var iid = typeof(IRadioStatics).GUID;
            Hr(RoGetActivationFactory(cls, ref iid, out IntPtr f));
            return Take<IRadioStatics>(f);
        }
        finally { WindowsDeleteString(cls); }
    }

    /// <summary>Все радио Wi‑Fi и Bluetooth: вид, состояние и сам объект (вызывающий отпускает).</summary>
    private static List<(RadioKind Kind, int State, IRadio Radio)> Enumerate()
    {
        var list = new List<(RadioKind, int, IRadio)>();
        var statics = Statics();
        IntPtr vec = IntPtr.Zero;
        try
        {
            Hr(statics.GetRadiosAsync(out IntPtr op));
            vec = AwaitPtr(op);
            var vt = Marshal.ReadIntPtr(vec);
            // IVectorView<T>: IInspectable (0–5), GetAt — 6, get_Size — 7.
            var size = Marshal.GetDelegateForFunctionPointer<SizePtr>(Marshal.ReadIntPtr(vt, 7 * IntPtr.Size));
            var getAt = Marshal.GetDelegateForFunctionPointer<GetAtPtr>(Marshal.ReadIntPtr(vt, 6 * IntPtr.Size));
            Hr(size(vec, out uint n));
            for (uint i = 0; i < n && i < 32; i++)
            {
                Hr(getAt(vec, i, out IntPtr item));
                var r = Take<IRadio>(item);
                if (r.get_Kind(out int k) != 0 || r.get_State(out int s) != 0 || FromKind(k) is not { } kk) { Marshal.ReleaseComObject(r); continue; }
                list.Add((kk, s, r));
            }
        }
        finally
        {
            if (vec != IntPtr.Zero) Marshal.Release(vec);
            Marshal.ReleaseComObject(statics);
        }
        return list;
    }

    // ── асинхронные операции: IAsyncInfo.Status, затем GetResults (место 8 в таблице IAsyncOperation<T>)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ResultsPtr(IntPtr self, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ResultsInt(IntPtr self, out int result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SizePtr(IntPtr self, out uint size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetAtPtr(IntPtr self, uint index, out IntPtr item);

    private static void Done(IntPtr op)
    {
        var info = (IAsyncInfo)Marshal.GetObjectForIUnknown(op);
        try
        {
            long until = Environment.TickCount64 + WaitMs;
            while (true)
            {
                Hr(info.get_Status(out int st));
                if (st == 1) return;
                if (st is 2 or 3) { info.get_ErrorCode(out int err); throw new COMException("радио: операция не удалась", err); }
                if (Environment.TickCount64 > until) { info.Cancel(); throw new TimeoutException("радио"); }
                Thread.Sleep(5);
            }
        }
        finally { Marshal.ReleaseComObject(info); }
    }

    private static IntPtr AwaitPtr(IntPtr op)
    {
        try
        {
            Done(op);
            var f = Marshal.GetDelegateForFunctionPointer<ResultsPtr>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(op), 8 * IntPtr.Size));
            Hr(f(op, out IntPtr r));
            if (r == IntPtr.Zero) throw new COMException("радио: пустой ответ");
            return r;
        }
        finally { Marshal.Release(op); }
    }

    private static int AwaitInt(IntPtr op)
    {
        try
        {
            Done(op);
            var f = Marshal.GetDelegateForFunctionPointer<ResultsInt>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(op), 8 * IntPtr.Size));
            Hr(f(op, out int r));
            return r;
        }
        finally { Marshal.Release(op); }
    }

    private static T Take<T>(IntPtr p) where T : class
    {
        try { return (T)Marshal.GetObjectForIUnknown(p); }
        finally { Marshal.Release(p); }
    }

    private static void Hr(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    private static IntPtr HString(string s) { Hr(WindowsCreateString(s, (uint)s.Length, out IntPtr h)); return h; }

    [DllImport("combase.dll")] private static extern int RoInitialize(int type);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, uint len, out IntPtr h);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr h);

    // Первые три метода — IInspectable (GetIids, GetRuntimeClassName, GetTrustLevel): только места в таблице, не вызываются.
    [ComImport, Guid("00000036-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAsyncInfo
    {
        void I0(); void I1(); void I2();
        [PreserveSig] int get_Id(out uint id);
        [PreserveSig] int get_Status(out int status);
        [PreserveSig] int get_ErrorCode(out int hr);
        [PreserveSig] int Cancel();
        [PreserveSig] int Close();
    }

    [ComImport, Guid("5fb6a12e-67cb-46ae-aae9-65919f86eff4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRadioStatics
    {
        void I0(); void I1(); void I2();
        [PreserveSig] int GetRadiosAsync(out IntPtr op);
        [PreserveSig] int GetDeviceSelector(out IntPtr value);
        [PreserveSig] int FromIdAsync(IntPtr id, out IntPtr op);
        [PreserveSig] int RequestAccessAsync(out IntPtr op);
    }

    [ComImport, Guid("252118df-b33e-416a-875f-1cf38ae2d83e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRadio
    {
        void I0(); void I1(); void I2();
        [PreserveSig] int SetStateAsync(int state, out IntPtr op);
        [PreserveSig] int add_StateChanged(IntPtr handler, out long token);
        [PreserveSig] int remove_StateChanged(long token);
        [PreserveSig] int get_State(out int value);
        [PreserveSig] int get_Name(out IntPtr value);
        [PreserveSig] int get_Kind(out int value);
    }

    // ================================================================== самопроверка (без системных радио)
    public static string SelfTest()
    {
        var fails = new List<string>();
        var sb = new System.Text.StringBuilder();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        var keepSource = StateSource; var keepDry = DryRun;
        try
        {
            Check("состояние WinRT: Вкл — true, Выкл — false, Неизвестно и Отключено — null",
                FromState(1) == true && FromState(2) == false && FromState(0) == null && FromState(3) == null);
            Check("вид WinRT: 1 — Wi‑Fi, 3 — Bluetooth, остальные не берём",
                FromKind(1) == RadioKind.WiFi && FromKind(3) == RadioKind.Bluetooth && FromKind(0) == null && FromKind(2) == null && FromKind(4) == null);

            StateSource = k => k == RadioKind.WiFi ? true : null;
            Check("подставленное состояние: Wi‑Fi включён, Bluetooth — нет радио (null)", State(RadioKind.WiFi) == true && State(RadioKind.Bluetooth) == null);
            var (on, text) = PulsePC.TabMain.RadioView(RadioKind.WiFi, null);
            Check("плитка Wi‑Fi: включена, подпись «вкл»", on && text == L.T("вкл"));
            (on, text) = PulsePC.TabMain.RadioView(RadioKind.WiFi, "Home-5G");
            Check("плитка Wi‑Fi с известной сетью: подпись — имя сети", on && text == "Home-5G");
            StateSource = k => false;
            (on, text) = PulsePC.TabMain.RadioView(RadioKind.WiFi, "Home-5G");
            Check("плитка Wi‑Fi выключена: подпись «выкл», имя сети не показывается", !on && text == L.T("выкл"));
            Check("плитка Wi‑Fi: при включённой панели телефона — подсказка «выключит и связь с телефоном», иначе нет",
                PulsePC.TabMain.WifiHint(true, true) is { Length: > 0 } && PulsePC.TabMain.WifiHint(true, false) == null && PulsePC.TabMain.WifiHint(false, true) == null);
            StateSource = k => null;
            (on, text) = PulsePC.TabMain.RadioView(RadioKind.Bluetooth, null);
            Check("нет радио (null): плитка без подписи", !on && text == "");

            StateSource = k => throw new InvalidOperationException("системное радио не должно читаться через Set");
            DryRun = new List<string>();
            bool a = Set(RadioKind.WiFi, false).Result, b = Set(RadioKind.Bluetooth, true).Result;
            Check("Set в DryRun: пишет «wifi off» и «bluetooth on», возвращает true, систему не трогает",
                a && b && DryRun.SequenceEqual(new[] { "wifi off", "bluetooth on" }));
        }
        finally { StateSource = keepSource; DryRun = keepDry; }

        // Настоящее чтение (только чтение, ничего не включает): привязка WinRT не падает; что нашлось — в отчёт, не в проверку.
        try
        {
            if (StateSource == null && DryRun == null)
            {
                var t = Run(() => { var l = Enumerate(); foreach (var x in l) Marshal.ReleaseComObject(x.Radio); return l.Select(x => x.Kind + ":" + FromState(x.State)).ToList(); });
                bool done = t.Wait(WaitMs + 2000);
                Check("настоящее чтение радио завершается без сбоя" + (done ? " (" + (t.Result == null ? "ошибка привязки" : string.Join(", ", t.Result)) + ")" : ""), done);
            }
        }
        catch (Exception ex) { Check("настоящее чтение радио: " + ex.Message, false); }

        return (fails.Count == 0 ? "OK радио" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
