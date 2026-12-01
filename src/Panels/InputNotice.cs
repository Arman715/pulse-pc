using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Пока телефон управляет мышью (PanelInput): значок у часов с красной точкой и уведомление справа внизу
/// «Телефон X управляет мышью» с кнопками «Стоп» и «Открыть Пульс ПК» (макет — дизайн\стойка\программа.html), горячая клавиша
/// Ctrl+Alt+Pause — тот же «Стоп». Окно уведомления не забирает фокус (WS_EX_NOACTIVATE) и не видно на панели задач.
/// </summary>
public static class InputNotice
{
    private static TrayIcon tray;
    private static Action openApp;
    private static Window toast;
    private static TextBlock title;
    private static HwndSource source;
    private static bool hotkeys;

    private const int WmHotkey = 0x0312, HotkeyPause = 0x5051, HotkeyCancel = 0x5052;
    private const uint ModAlt = 1, ModControl = 2, ModNoRepeat = 0x4000;
    private const int GwlExStyle = -20, WsExNoActivate = 0x08000000, WsExToolWindow = 0x80;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    /// <summary>Следить за сеансами тачпада (из окна программы после создания значка у часов).</summary>
    public static void Watch(TrayIcon trayIcon, Action open)
    {
        tray = trayIcon;
        openApp = open;
        PanelInput.Changed += () => Application.Current?.Dispatcher.BeginInvoke(Update);
    }

    private static void Update()
    {
        var names = PanelInput.Controllers();
        bool on = names.Count > 0;
        string who = on ? string.Join(", ", names) : "";
        try { tray?.SetAlert(on, on ? L.F("{0} управляет мышью", who) : null); } catch (Exception ex) { Log.Error("тачпад: значок у часов", ex); }
        if (!on) { Hide(); return; }
        try
        {
            if (toast == null) Build();
            title.Text = L.F("{0} управляет мышью", who);
            if (!toast.IsVisible) { toast.Show(); Place(); }
            RegisterKeys();
        }
        catch (Exception ex) { Log.Error("тачпад: уведомление на ПК", ex); }
    }

    private static void Hide()
    {
        UnregisterKeys();
        try { toast?.Hide(); } catch { }
    }

    /// <summary>«Стоп»: кнопка уведомления, Ctrl+Alt+Pause и полоса «… управляет мышью» в разделе «Телефон».</summary>
    internal static void Stop()
    {
        int n = PanelInput.StopAll();
        Log.Info($"тачпад: «Стоп» на компьютере, право снято у телефонов: {n}");
    }

    private static Button Btn(string text, string bg)
    {
        var b = new Button
        {
            Content = text, Height = 32, Margin = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
            Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI"), FontSize = 13, Focusable = false,
        };
        var bgBrush = (Brush)new BrushConverter().ConvertFromString(bg);
        // Своя простая разметка кнопки: стиль программы рассчитан на её окно и тему, здесь — уведомление Windows.
        var tpl = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.BackgroundProperty, bgBrush);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        tpl.VisualTree = border;
        b.Template = tpl;
        return b;
    }

    private static void Build()
    {
        var panel = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M2 13h4l2.5-6 4 11 3-8 1.5 3H22"), Stroke = new SolidColorBrush(Color.FromRgb(0xE2, 0x58, 0x3B)), StrokeThickness = 2,
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(0, 0, 8, 0),
        };
        head.Children.Add(mark);
        head.Children.Add(new TextBlock { Text = L.T("Пульс ПК"), Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(head);
        title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Brushes.White, Margin = new Thickness(0, 10, 0, 2), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock
        {
            Text = L.T("Тачпад и клавиатура с телефона. Остановить можно здесь или клавишами Ctrl+Alt+Pause."), FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0xDA, 0xDA, 0xDA)), LineHeight = 18,
        });
        var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var stop = Btn(L.T("Стоп"), "#C42B1C");
        stop.Click += (_, _) => Stop();
        var open = Btn(L.T("Открыть Пульс ПК"), "#3A3A3A");
        open.Click += (_, _) => { try { openApp?.Invoke(); } catch { } };
        Grid.SetColumn(open, 2);
        row.Children.Add(stop);
        row.Children.Add(open);
        panel.Children.Add(row);
        System.Windows.Automation.AutomationProperties.SetName(stop, L.T("Стоп: телефон больше не управляет мышью"));

        toast = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, Width = 364, SizeToContent = SizeToContent.Height, Title = L.T("Телефон управляет мышью"),
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 14, 16, 14),
                Child = panel, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.4 }, Margin = new Thickness(0, 0, 0, 0),
            },
        };
        toast.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(toast).Handle;
            SetWindowLong(h, GwlExStyle, GetWindowLong(h, GwlExStyle) | WsExNoActivate | WsExToolWindow);
            source = HwndSource.FromHwnd(h);
            source?.AddHook(WndProc);
        };
        toast.SizeChanged += (_, _) => Place();
    }

    private static void Place()
    {
        if (toast == null) return;
        var area = SystemParameters.WorkArea;
        toast.Left = area.Right - toast.ActualWidth - 12;
        toast.Top = area.Bottom - toast.ActualHeight - 12;
    }

    private static void RegisterKeys()
    {
        if (hotkeys || source == null) return;
        // Ctrl+Pause приходит как VK_CANCEL (Break): ловим оба.
        bool a = RegisterHotKey(source.Handle, HotkeyPause, ModControl | ModAlt | ModNoRepeat, 0x13);
        bool b = RegisterHotKey(source.Handle, HotkeyCancel, ModControl | ModAlt | ModNoRepeat, 0x03);
        hotkeys = a || b;
        if (!hotkeys) Log.Info("тачпад: Ctrl+Alt+Pause занято другой программой — «Стоп» только кнопкой");
    }

    private static void UnregisterKeys()
    {
        if (!hotkeys || source == null) return;
        UnregisterHotKey(source.Handle, HotkeyPause);
        UnregisterHotKey(source.Handle, HotkeyCancel);
        hotkeys = false;
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && (wParam.ToInt64() == HotkeyPause || wParam.ToInt64() == HotkeyCancel)) { handled = true; Stop(); }
        return IntPtr.Zero;
    }
}
