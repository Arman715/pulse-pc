using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace PulsePC.Services;

/// <summary>
/// Приём файлов из Проводника в окно программы с правами администратора. Проводник работает без них, и UIPI не пускает его
/// OLE-перетаскивание (AllowDrop) в повышенное окно. Окно принимает старый WM_DROPFILES (DragAcceptFiles) и пропускает
/// WM_DROPFILES / WM_COPYDATA / WM_COPYGLOBALDATA через фильтр сообщений; без прав работает обычное перетаскивание WPF.
/// </summary>
internal static class ElevatedDrop
{
    internal const int WmDropFiles = 0x0233, WmCopyData = 0x004A, WmCopyGlobalData = 0x0049;

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder file, uint size);
    [DllImport("shell32.dll")] private static extern bool DragQueryPoint(IntPtr drop, out NativePoint pt);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr info);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint pt);

    /// <summary>Сколько раз окну включали приём (для самопроверки).</summary>
    internal static int Enabled;

    /// <summary>Подмена системного вызова в проверках: (окно, включить).</summary>
    internal static Action<IntPtr, bool> Accept = (h, on) => DragAcceptFiles(h, on);

    /// <summary>Подмена фильтра сообщений в проверках: (окно, пропускать).</summary>
    internal static Action<IntPtr, bool> Filter = (h, allow) =>
    {
        foreach (uint m in new uint[] { WmDropFiles, WmCopyData, WmCopyGlobalData }) ChangeWindowMessageFilterEx(h, m, allow ? 1u /* MSGFLT_ALLOW */ : 0u /* MSGFLT_RESET */, IntPtr.Zero);
    };

    /// <summary>Окно начинает принимать WM_DROPFILES от Проводника без прав.</summary>
    public static void Enable(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        Filter(hwnd, true);
        Accept(hwnd, true);
        Enabled++;
    }

    /// <summary>Приём выключается; фильтр сообщений — как был до включения.</summary>
    public static void Disable(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        Accept(hwnd, false);
        Filter(hwnd, false);
    }

    /// <summary>Сколько файлов в HDROP (0 — сообщение не наше или пусто).</summary>
    public static uint Count(IntPtr drop)
    {
        try { return drop == IntPtr.Zero ? 0 : DragQueryFile(drop, 0xFFFFFFFF, null, 0); } catch { return 0; }
    }

    /// <summary>Точка броска в экранных координатах; false — не получилось.</summary>
    public static bool TryPoint(IntPtr drop, IntPtr hwnd, out Point screen)
    {
        screen = default;
        try
        {
            if (!DragQueryPoint(drop, out var pt) || !ClientToScreen(hwnd, ref pt)) return false;
            screen = new Point(pt.X, pt.Y);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Пути из HDROP (не больше max).</summary>
    public static List<string> Read(IntPtr drop, int max = 200)
    {
        var paths = new List<string>();
        uint n = (uint)Math.Min(Count(drop), max);
        for (uint i = 0; i < n; i++)
        {
            var sb = new StringBuilder(1024);
            if (DragQueryFile(drop, i, sb, (uint)sb.Capacity) > 0) paths.Add(sb.ToString());
        }
        return paths;
    }

    /// <summary>Освободить HDROP после разбора.</summary>
    public static void Finish(IntPtr drop) { try { DragFinish(drop); } catch { } }
}
