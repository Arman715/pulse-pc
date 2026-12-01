using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace PulsePC.Services;

/// <summary>
/// Окна программы без видеокарты (WPF SoftwareOnly) — обход для драйверов, которые рисуют окно с ошибками: переключатели
/// пропадают после наведения мыши, картинки на плитках подменяются. Включается в меню у часов; при запуске — в App.OnStartup.
/// </summary>
public static class SoftwareRender
{
    /// <summary>Переключить сразу: весь процесс и уже открытые окна (новые окна возьмут режим процесса).</summary>
    public static void Apply(bool on)
    {
        try
        {
            RenderOptions.ProcessRenderMode = on ? RenderMode.SoftwareOnly : RenderMode.Default;
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                foreach (Window w in app.Windows)
                {
                    if (PresentationSource.FromVisual(w) is HwndSource src && src.CompositionTarget != null)
                        src.CompositionTarget.RenderMode = on ? RenderMode.SoftwareOnly : RenderMode.Default;
                }
            });
        }
        catch (Exception ex) { Log.Error("отрисовка без видеокарты", ex); }
    }
}
