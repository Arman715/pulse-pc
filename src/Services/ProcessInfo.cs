using System.Runtime.InteropServices;
using System.Text;

namespace PulsePC.Services;

/// <summary>Сведения о чужом процессе с минимальными правами (PROCESS_QUERY_LIMITED_INFORMATION): память процесса не читается.</summary>
public static class ProcessInfo
{
    /// <summary>PROCESS_QUERY_LIMITED_INFORMATION — единственное право, с которым открываются чужие процессы.</summary>
    internal const uint QueryLimited = 0x1000;

    /// <summary>Открытие процесса (права, наследование, PID). Подменяется в самопроверке: она проверяет, с какими правами открывают.</summary>
    internal static Func<uint, bool, int, IntPtr> Open = OpenProcess;

    /// <summary>
    /// Путь к exe процесса и его AUMID (есть у приложений Магазина и у программ, которые его задали сами).
    /// Не прочиталось — null в соответствующем поле; процесс не открылся — (null, null).
    /// </summary>
    public static (string Image, string Aumid) ImageAndAumid(int pid)
    {
        IntPtr h = Open(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return (null, null);
        try
        {
            string aumid = null, image = null;
            try
            {
                uint length = 260;
                var id = new StringBuilder((int)length);
                if (GetApplicationUserModelId(h, ref length, id) == 0 && id.Length > 0) aumid = id.ToString();
            }
            catch { }
            try
            {
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                if (QueryFullProcessImageName(h, 0, path, ref size) && path.Length > 0) image = path.ToString();
            }
            catch { }
            return (image, aumid);
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr h, ref uint length, StringBuilder id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
