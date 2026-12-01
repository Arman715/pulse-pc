using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace PulsePC.Services;

/// <summary>
/// Значки программ и игр для кнопок пульта: картинка из самого файла (.exe или ярлыка «Пуска») или элемента оболочки
/// («shell:AppsFolder\AUMID» — так рисуются и приложения Магазина), 96×96 PNG, как её рисует Проводник.
/// Оболочке нужен поток STA: значки рисует один свой фоновый поток STA, запрос ждёт его не дольше 5 с.
/// Файлы не запускаются и не меняются. Готовые картинки помнятся до перезапуска программы.
/// </summary>
public static class RemoteIcons
{
    private static readonly Dictionary<string, byte[]> Cache = new(StringComparer.OrdinalIgnoreCase);
    private const int Size = 96;

    /// <summary>Очередь значков с ограничением: при зависшей оболочке запросы не копятся без конца.</summary>
    private const int QueueLimit = 32, WaitMs = 5000;
    private static readonly BlockingCollection<(string File, TaskCompletionSource<byte[]> Done)> Queue = new(QueueLimit);
    private static readonly object WorkerGate = new();
    private static Thread worker;

    /// <summary>PNG значка файла или элемента оболочки (shell:…) или null (файла нет, значок не прочитался, поток занят дольше 5 с).</summary>
    public static byte[] Png(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        bool shell = file.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
        if (!shell && !(File.Exists(file) || Directory.Exists(file))) return null;
        lock (Cache) if (Cache.TryGetValue(file, out var hit)) return hit;
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return Draw(file);
        lock (WorkerGate)
        {
            // Поток мог умереть — создаётся заново (зависший жив и разбирает очередь дальше, когда отвиснет).
            if (worker == null || !worker.IsAlive)
            {
                worker = new Thread(Work) { IsBackground = true, Name = "PulsePC: значки панели" };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
        }
        var job = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Queue.TryAdd((file, job))) return null;                  // очередь полна — значка пока нет (404), запрос не ждёт
        if (job.Task.Wait(WaitMs)) return job.Task.Result;
        job.TrySetCanceled();                                         // ждать перестали: поток пропустит эту работу
        return null;
    }

    private static void Work()
    {
        foreach (var (f, done) in Queue.GetConsumingEnumerable())
        {
            if (done.Task.IsCompleted) continue;                      // запрос уже ушёл без значка
            try { done.TrySetResult(Draw(f)); } catch { done.TrySetResult(null); }
        }
    }

    private static byte[] Draw(string file)
    {
        lock (Cache) if (Cache.TryGetValue(file, out var hit)) return hit;
        byte[] png = null;
        IntPtr bmp = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out var factory) == 0 && factory != null)
            {
                // SIIGBF_ICONONLY (4): значок, а не миниатюра содержимого; BIGGERSIZEOK (1).
                if (factory.GetImage(new NativeSize { Cx = Size, Cy = Size }, 0x4 | 0x1, out bmp) == 0 && bmp != IntPtr.Zero)
                {
                    var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    // У HBITMAP из оболочки альфа уже умножена — WPF читает его как Bgr32 без прозрачности; берём пиксели как Pbgra32.
                    var px = new byte[src.PixelWidth * src.PixelHeight * 4];
                    src.CopyPixels(px, src.PixelWidth * 4, 0);
                    var fixedSrc = BitmapSource.Create(src.PixelWidth, src.PixelHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, px, src.PixelWidth * 4);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(fixedSrc));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    png = ms.ToArray();
                }
                Marshal.ReleaseComObject(factory);
            }
        }
        catch (Exception ex) { Log.Error("пульт: значок " + (file.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? file : Path.GetFileName(file)), ex); }
        finally { if (bmp != IntPtr.Zero) DeleteObject(bmp); }
        lock (Cache) Cache[file] = png;
        return png;
    }

    /// <summary>
    /// Самопроверка на файлах Windows (и на списке из PULSEPC_ICON_TEST через «;», например ярлыки «Пуска»): значок —
    /// настоящий PNG 96×96 с прозрачностью. Картинки кладутся в папку данных (icons-test) — для снимков страницы пульта.
    /// </summary>
    public static string SelfTest()
    {
        var lines = new List<string>();
        int failed = 0;
        var files = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                                       Path.Combine(Environment.SystemDirectory, "notepad.exe") };
        string extra = Environment.GetEnvironmentVariable("PULSEPC_ICON_TEST");
        if (!string.IsNullOrEmpty(extra)) files.AddRange(extra.Split(';', StringSplitOptions.RemoveEmptyEntries));
        string dir = Path.Combine(SessionStore.Folder, "icons-test");
        Directory.CreateDirectory(dir);
        foreach (var f in files)
        {
            var png = Png(f);
            bool ok = png != null && png.Length > 200 && png[0] == 0x89 && png[1] == 0x50;
            int w = 0;
            if (ok) { var d = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); w = d.Frames[0].PixelWidth; ok = w == Size; }
            if (ok) File.WriteAllBytes(Path.Combine(dir, Path.GetFileNameWithoutExtension(f) + ".png"), png);
            lines.Add($"  {(ok ? "ok  " : "FAIL")} {Path.GetFileName(f)}: {(png == null ? "нет значка" : png.Length + " байт, " + w + " px")}");
            if (!ok) failed++;
        }
        return (failed == 0 ? "OK" : $"FAIL {failed}") + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Cx, Cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItemImageFactory item);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
}
