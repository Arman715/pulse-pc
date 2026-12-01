using System.Runtime.InteropServices;

namespace PulsePC.Services;

/// <summary>
/// Библиотека драйвера NVIDIA (nvapi64.dll) на ноутбуке с переключаемой графикой (Optimus, Advanced Optimus).
/// Пока библиотека открыта, драйвер считает отдельную видеокарту занятой: она не засыпает, а ноутбук с Advanced Optimus
/// не переключает экран между встроенной и отдельной графикой (жалоба HP Omen 16, 29.11.2026). Поэтому вне игры программа
/// драйвер не трогает, а открытые подключения закрывает (NvAPI_Unload + выгрузка библиотеки).
/// </summary>
public static class NvLib
{
    /// <summary>Сейчас не трогать драйвер NVIDIA: ноутбук с переключаемой графикой, игры нет (или работа от батареи).</summary>
    public static bool Spare => Metrics.HybridLaptop && Metrics.DiscreteAsleep;

    public static string SpareWhy => L.T("Ноутбук с переключаемой графикой: вне игры программа не обращается к драйверу NVIDIA, чтобы видеокарта могла уснуть и графика переключалась.");

    /// <summary>Закрыть свои подключения к драйверу: раздел вентиляторов, настройки по играм.</summary>
    public static event Action Release;

    internal static void ReleaseAll()
    {
        var list = Release;
        if (list == null) return;
        foreach (Action a in list.GetInvocationList())
        {
            try { a(); } catch (Exception ex) { Log.Error("освобождение драйвера NVIDIA", ex); }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr QueryInterface(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Plain();

    /// <summary>
    /// NvAPI_Unload (у драйвера счётчик: закрывает только своё NvAPI_Initialize) и выгрузка библиотеки, открытой через
    /// NativeLibrary.TryLoad. Звать столько же раз, сколько библиотека загружалась. initialized — NvAPI_Initialize прошёл
    /// (иначе NvAPI_Unload не зовётся: он уменьшил бы чужой счётчик).
    /// </summary>
    public static void Unload(IntPtr lib, bool initialized)
    {
        if (lib == IntPtr.Zero) return;
        try
        {
            if (initialized && NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out IntPtr entry))
            {
                var query = Marshal.GetDelegateForFunctionPointer<QueryInterface>(entry);
                IntPtr p = query(0xD22BDD7E);                       // NvAPI_Unload
                if (p != IntPtr.Zero) Marshal.GetDelegateForFunctionPointer<Plain>(p)();
            }
        }
        catch { }
        try { NativeLibrary.Free(lib); } catch { }
    }
}
