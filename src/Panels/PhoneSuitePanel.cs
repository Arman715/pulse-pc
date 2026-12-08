using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PulsePC.Services;
using Path = System.Windows.Shapes.Path;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Система → Телефон» (план 3): шапка (PhoneHeader — «Телефон: N на связи», схема связи, четыре цифры; телефон
/// выключен — карточка «Включить телефон в домашней сети»), выбор телефона у вкладок и четыре вкладки — «Раскладка» (редактор в WebView2, PhoneEditorHost), «Телефоны и права» (PhoneRightsView),
/// «Подключение» (QR-код, адрес, включение, OBS — PhoneConnectView), «Журнал» (PhoneLogView). Макет — дизайн\стойка\программа.html.
/// Открытая вкладка запоминается (phone.tab: layout, rights, connect, log); для снимков — --set phone.tab=rights.
/// </summary>
public sealed class PhoneSuitePanel : UserControl, ISystemPanel
{
    internal const string KTab = "phone.tab";
    private static readonly string[] TabIds = { "layout", "rights", "connect", "log" };

    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly PhoneHeader header = new() { Margin = new Thickness(0, 0, 0, 20) };
    private readonly ComboBox picker = Bits.Combo(230, L.T("Телефон"));
    private readonly RadioButton[] tabs = new RadioButton[4];
    private readonly ContentControl body = new() { Focusable = false };
    private readonly PhoneEditorHost editor = new();
    private readonly PhoneRightsView rights = new();
    private readonly PhoneConnectView connect = new();
    private readonly PhoneLogView log = new();
    private PanelHost host;
    private int tab = -1;
    private bool filling;
    private Window window;
    private ScrollViewer scroller;
    private bool scrollLocked;
    private ScrollBarVisibility scrollWas = ScrollBarVisibility.Auto;
    private TimeSpan lastCpu;
    private DateTime lastCpuAt;
    private double cpuShare = double.NaN;

    public PhoneSuitePanel()
    {
        var root = new StackPanel { MaxWidth = 1180, HorizontalAlignment = HorizontalAlignment.Stretch };

        header.SizeChanged += (_, _) => FitEditor();         // шапка меняет высоту — редактор ниже и короче
        header.PhoneClicked += id => { tabs[1].IsChecked = true; rights.Select(id); };
        header.WantRights += () => tabs[1].IsChecked = true;
        header.WantPending += () => tabs[1].IsChecked = true;
        header.WantConnect += () => tabs[2].IsChecked = true;
        header.ControlToggled += on => { connect.SwitchControl(on); Refresh(); };
        header.PageWanted += () => { connect.SwitchPage(true); Refresh(); };
        root.Children.Add(header);

        // Вкладки слева, выбор телефона (для «Телефонов и прав», «Подключения», «Журнала») — справа на той же строке.
        var tabRow = new Grid();
        tabRow.ColumnDefinitions.Add(new ColumnDefinition());
        tabRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        picker.VerticalAlignment = VerticalAlignment.Top;
        picker.Margin = new Thickness(16, -6, 0, 6);
        picker.SelectionChanged += (_, _) =>
        {
            if (filling || picker.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            rights.Select(id);
        };
        Grid.SetColumn(picker, 1);
        tabRow.Children.Add(picker);
        var strip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        string[] names = { L.T("Раскладка"), L.T("Телефоны и права"), L.T("Подключение"), L.T("Журнал") };
        for (int i = 0; i < tabs.Length; i++)
        {
            int at = i;
            tabs[i] = new RadioButton { Content = names[i], GroupName = "phone-tabs-" + GetHashCode(), Style = PhoneUi.SubTabStyle };
            tabs[i].Checked += (_, _) => Open(at);
            strip.Children.Add(tabs[i]);
        }
        tabRow.Children.Add(strip);
        root.Children.Add(tabRow);
        root.Children.Add(PhoneUi.Hairline(new Thickness(0, -1, 0, 20)));
        root.Children.Add(body);
        Content = root;

        // Файлы, перетащенные на раздел, отдаются телефону (PanelFiles): он заберёт их на экране «Файлы и буфер».
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
            e.Handled = true;
            tabs[2].IsChecked = true;
            connect.Files.Give(paths);
        };

        rights.SelectionChanged += FillPicker;
        rights.WantConnect += header.NewPhone;            // «Подключить телефон»: страница выключена — предложить включить
        editor.WantConnect += () => tabs[2].IsChecked = true;
        editor.WantReopen += () => { reopened = true; UpdateEditor(); };

        tick.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && host != null) { tick.Start(); Refresh(); } else tick.Stop();
            if (IsVisible) AcceptShellDrops(true);
            UpdateEditor();
            UpdatePing();
        };
        Loaded += (_, _) =>
        {
            window = Window.GetWindow(this);
            if (window != null) { window.StateChanged += OnWindowState; window.IsVisibleChanged += OnWindowShown; }
            scroller = FindScroller();
            if (scroller != null) scroller.SizeChanged += OnScrollerSize;
            FitEditor();
            UpdateEditor();
            AcceptShellDrops(true);
            UpdatePing();
        };
        Unloaded += (_, _) =>
        {
            AcceptShellDrops(false);
            // Раздел закрыли (другой раздел или вкладка программы): WebView2 освобождается, его процессы закрываются.
            if (window != null) { window.StateChanged -= OnWindowState; window.IsVisibleChanged -= OnWindowShown; }
            if (scroller != null) scroller.SizeChanged -= OnScrollerSize;
            UnlockScroll();
            window = null; scroller = null;
            tick.Stop();
            editor.Close();
            UpdatePing();                                       // раздел закрыт — задержку больше не меряем
        };
    }

    // ───── Перетаскивание из Проводника в программу с правами администратора ─────
    // Проводник работает с обычными правами, и UIPI не пускает его OLE-перетаскивание в повышенное окно. Пока раздел открыт,
    // окно принимает старый WM_DROPFILES (DragAcceptFiles) и пропускает его через фильтр сообщений; без прав администратора
    // работает обычное перетаскивание WPF (Drop выше).
    private System.Windows.Interop.HwndSource dropSource;

    private void AcceptShellDrops(bool on)
    {
        try
        {
            if (on)
            {
                if (dropSource != null || host?.Admin != true) return;
                dropSource = PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                if (dropSource == null) return;
                ElevatedDrop.Enable(dropSource.Handle);
                dropSource.AddHook(DropHook);
            }
            else if (dropSource != null)
            {
                // Фильтр сообщений — как был до раздела: окно снова не принимает их от программ без прав администратора.
                ElevatedDrop.Disable(dropSource.Handle);
                dropSource.RemoveHook(DropHook);
                dropSource = null;
            }
        }
        catch (Exception ex) { Log.Error("телефон: перетаскивание файлов", ex); }
    }

    private IntPtr DropHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != ElevatedDrop.WmDropFiles) return IntPtr.Zero;
        // WM_DROPFILES теперь пропускается и от программ без прав: HDROP проверяется (число файлов читается), иначе сообщение
        // не наше — его не трогаем и не освобождаем.
        if (ElevatedDrop.Count(wParam) == 0) return IntPtr.Zero;
        handled = true;
        var paths = new List<string>();
        bool over = false;
        try
        {
            if (ElevatedDrop.TryPoint(wParam, hwnd, out var scr))
            {
                var at = PointFromScreen(scr);
                over = IsVisible && at.X >= 0 && at.Y >= 0 && at.X <= ActualWidth && at.Y <= ActualHeight;
            }
            if (over) paths = ElevatedDrop.Read(wParam);
        }
        finally { ElevatedDrop.Finish(wParam); }
        if (over && paths.Count > 0) { tabs[2].IsChecked = true; connect.Files.Give(paths); }
        return IntPtr.Zero;
    }

    public void Attach(PanelHost host)
    {
        this.host = host;
        Remote.Init(host);
        PhoneServer.Init(host);                 // обычно уже вызван при запуске; повторный вызов ничего не делает
        Obs.Init(host);
        editor.Attach(host);
        rights.Attach(host);
        connect.Attach(host);
        log.Attach(host);
        Remote.Changed += () => host.Ui(Refresh);
        PhoneServer.Changed += () => host.Ui(Refresh);
        AdbBridge.Changed += () => host.Ui(Refresh);
        PanelInput.Changed += () => host.Ui(Refresh);       // полоса «… управляет мышью» в шапке
        int index = Array.IndexOf(TabIds, host.Settings.Get(KTab));
        tabs[index < 0 ? 0 : index].IsChecked = true;
        if (PanelHarness.Rendering && host.Settings.Get("phone.select") is { Length: > 0 } pick) rights.Select(pick);   // снимки: выбранный телефон
        FitEditor();
    }

    public void Shown()
    {
        connect.Shown();
        if (IsVisible) tick.Start();
        Refresh();
        UpdateEditor();
        UpdatePing();
    }

    private void Open(int index)
    {
        tab = index;
        header.HidePending = index == 1;
        body.Content = index switch { 0 => editor, 1 => rights, 2 => connect, _ => log };
        // На «Раскладке» выбор телефона — метки в строке над редактором (PhoneEditorHost); здесь он нужен только вкладке «Телефоны и права».
        picker.Visibility = index != 1 || picker.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (host != null && host.Settings.Get(KTab) != TabIds[index])
        {
            host.Settings.Set(KTab, TabIds[index]);
            if (!PanelHarness.Rendering) host.Settings.Save();
        }
        Refresh();
        FitEditor();
        UpdateEditor();
    }

    private void Refresh()
    {
        if (host == null || (!IsVisible && !PanelHarness.Rendering)) return;       // раздел не на экране — ничего не обновляется
        if (!InGame) reopened = false;
        var server = PhoneHeader.ServerSource();
        bool control = Remote.Enabled;
        string load = "";
        // Нагрузка — вся программа целиком (процессорное время между обновлениями), в долях одного ядра.
        using (var me = Process.GetCurrentProcess())
        {
            var cpu = me.TotalProcessorTime;
            var at = DateTime.UtcNow;
            if (lastCpuAt == default || (at - lastCpuAt).TotalSeconds >= 1)
            {
                if (lastCpuAt != default) cpuShare = (cpu - lastCpu).TotalMilliseconds / (at - lastCpuAt).TotalMilliseconds * 100;
                lastCpu = cpu; lastCpuAt = at;
            }
        }
        if (!double.IsNaN(cpuShare) && (server.Running || control) && !PanelHarness.Rendering)
            load = L.F("Пульс ПК сейчас берёт {0} % одного ядра.", cpuShare.ToString(cpuShare < 10 ? "0.0" : "0", L.Culture));
        header.Refresh(host, load);

        rights.Refresh();
        FillPicker(rights.SelectedId);
        if (EditorWanted) editor.Refresh();
        else if (GameCover) editor.ShowGame();
        if (tab == 2) connect.Refresh();
        if (tab == 3) log.Refresh();
    }

    private void FillPicker(string selected)
    {
        filling = true;
        try
        {
            var devices = Remote.Devices();
            var have = picker.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag + "\n" + i.Content).ToList();
            var want = devices.Select(d => d.Id + "\n" + d.Name).ToList();
            if (!have.SequenceEqual(want))
            {
                picker.Items.Clear();
                foreach (var d in devices) picker.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Id });
            }
            picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == selected);
            picker.IsEnabled = devices.Count > 0;
            picker.Visibility = tab == 1 && devices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { filling = false; }
    }

    // ================================================================== редактор: создать и освободить
    private void OnWindowState(object sender, EventArgs e) { UpdateEditor(); UpdatePing(); }

    private void OnWindowShown(object sender, DependencyPropertyChangedEventArgs e) => UpdatePing();

    /// <summary>
    /// Задержка до телефонов (PanelHub ping/pong раз в 5 с) меряется, только пока раздел на экране и окно программы видно:
    /// не свёрнуто и не спрятано в трей. Раздел закрыт (другой раздел, вкладка программы) — выключается.
    /// </summary>
    private void UpdatePing()
    {
        if (host == null || PanelHarness.Rendering) return;
        bool shown = IsVisible && IsLoaded && window is { IsVisible: true };
        PanelHub.SetPingWanted(PingWanted(true, shown, window != null && window.WindowState == WindowState.Minimized));
    }

    /// <summary>Нужна ли задержка: раздел подключён, на экране и окно не свёрнуто.</summary>
    internal static bool PingWanted(bool hasHost, bool shown, bool minimized) => hasHost && shown && !minimized;

    /// <summary>WebView2 живёт, только пока раздел на экране, открыта «Раскладка» и окно не свёрнуто.</summary>
    private void UpdateEditor()
    {
        if (EditorWanted) editor.Open();
        else if (GameCover) editor.ShowGame();
        else editor.Close();
    }

    /// <summary>Идёт запись игры (в снимках раздела — нет: там заглушка рамки).</summary>
    private bool InGame => host != null && !PanelHarness.Rendering && host.Live().Recording;
    /// <summary>Игра идёт и редактор не открывали снова: вместо него заглушка.</summary>
    private bool GameCover => host != null && tab == 0 && IsVisible && InGame && !reopened;
    private bool reopened;

    private bool EditorWanted => Wanted(host != null, tab, IsVisible || PanelHarness.Rendering, window != null && window.WindowState == WindowState.Minimized, InGame && !reopened);

    /// <summary>WebView2 нужен: раздел на экране, открыта «Раскладка», окно не свёрнуто и не идёт игра (кроме «Открыть снова»).</summary>
    internal static bool Wanted(bool hasHost, int tab, bool shown, bool minimized, bool gameBlocks) => hasHost && tab == 0 && shown && !minimized && !gameBlocks;

    private ScrollViewer FindScroller()
    {
        DependencyObject d = this;
        while (d != null && d is not ScrollViewer) d = VisualTreeHelper.GetParent(d);
        return d as ScrollViewer;
    }

    private void OnScrollerSize(object sender, SizeChangedEventArgs e) => FitEditor();

    /// <summary>
    /// WebView2 — отдельное окно поверх WPF: прокрутка страницы не обрезала бы его, и оно легло бы на шапку и вкладки.
    /// Поэтому, пока открыта «Раскладка», страница раздела не прокручивается (наверх и без полосы), а редактор занимает ровно
    /// остаток видимой высоты; прокрутку внутри даёт сама страница редактора. На других вкладках прокрутка прежняя.
    /// </summary>
    private void FitEditor()
    {
        // Снимок раздела (--render-panel): окна и прокрутки нет — высота заглушки. До загрузки в окно высота не задаётся (NaN).
        if (scroller == null) { if (PanelHarness.Rendering) editor.Height = 640; return; }
        if (tab != 0) { UnlockScroll(); header.Compact = false; compactSaves = 0; return; }
        if (!scrollLocked)
        {
            scrollWas = scroller.VerticalScrollBarVisibility;
            scroller.ScrollToTop();
            scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scrollLocked = true;
        }
        // Место редактора известно после разметки.
        Dispatcher.BeginInvoke(() =>
        {
            if (scroller == null || tab != 0 || !editor.IsVisible) return;
            double top = editor.TranslatePoint(new Point(0, 0), scroller).Y;
            double bottom = scroller.Content is FrameworkElement c ? c.Margin.Bottom : 0;
            double h = Math.Floor(scroller.ViewportHeight - top - bottom);
            // Окно низкое: схема и цифры шапки уступают место редактору и возвращаются, когда места снова хватает.
            if (!header.Compact && h < MinEditor && header.CompactSaves > 0) { compactSaves = header.CompactSaves; header.Compact = true; FitEditor(); return; }
            if (header.Compact && h - compactSaves >= MinEditor) { header.Compact = false; compactSaves = 0; FitEditor(); return; }
            // Height ещё не задан (NaN) — сравнение с NaN всегда ложно, поэтому проверяется отдельно.
            if (h > 0 && (double.IsNaN(editor.Height) || Math.Abs(editor.Height - h) >= 1)) editor.Height = h;
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Проверка (PhoneSection.SelfTest) пути с настоящей прокруткой, которого нет в снимках раздела: раздел без host (WebView2 не
    /// создаётся) в окне за пределами экрана, внутри ScrollViewer известной высоты, с тем же нижним отступом, что у страницы
    /// «Системы». На «Раскладке» редактор доходит ровно до низа видимой части и прокрутка выключена; на «Журнале» — прокрутка снова есть.
    /// "" — всё верно.
    /// </summary>
    internal static string TestFit()
    {
        Window w = null;
        try
        {
            var panel = new PhoneSuitePanel();
            var page = new StackPanel { Margin = new Thickness(0, 6, 32, 32) };
            page.Children.Add(panel);
            var sv = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            w = new Window
            {
                Content = sv, Width = 1300, Height = 900, Left = SystemParameters.VirtualScreenLeft - 1500, Top = SystemParameters.VirtualScreenTop, WindowStartupLocation = WindowStartupLocation.Manual,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            };
            panel.tabs[0].IsChecked = true;
            w.Show();
            Pump();
            if (!panel.IsLoaded || sv.ViewportHeight <= 0) return $"окно проверки не разметилось (загружен {panel.IsLoaded}, видно {sv.ViewportHeight:0.#}, окно {w.ActualHeight:0.#}, редактор {panel.editor.IsVisible})";
            if (double.IsNaN(panel.editor.Height)) return "высота редактора не задана (NaN)";
            double bottom = panel.editor.TranslatePoint(new Point(0, panel.editor.ActualHeight), sv).Y;
            if (Math.Abs(bottom + 32 - sv.ViewportHeight) > 1.5) return $"редактор кончается на {bottom:0.#}, а видно {sv.ViewportHeight:0.#} (отступ 32)";
            if (sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled) return "на «Раскладке» прокрутка раздела не выключена";
            w.Height = 700;
            Pump();
            bottom = panel.editor.TranslatePoint(new Point(0, panel.editor.ActualHeight), sv).Y;
            if (Math.Abs(bottom + 32 - sv.ViewportHeight) > 1.5) return $"после смены высоты окна редактор кончается на {bottom:0.#}, видно {sv.ViewportHeight:0.#}";
            panel.tabs[3].IsChecked = true;
            Pump();
            if (sv.VerticalScrollBarVisibility != ScrollBarVisibility.Auto) return "на «Журнале» прокрутка не вернулась";
            return "";
        }
        catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message + " @ " + string.Join(" < ", (ex.StackTrace ?? "").Split('\n').Take(3).Select(l => l.Trim())); }
        finally { try { w?.Close(); } catch { } }

        void Pump()
        {
            // Окно появляется и размечается в цикле сообщений: даём ему 300 мс (как снимки разделов ждут фоновую загрузку).
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
            w?.UpdateLayout();
        }
    }

    /// <summary>Меньше этого редактору раскладки тесно: шапка прячет схему и цифры (PhoneHeader.Compact).</summary>
    private const double MinEditor = 460;
    private double compactSaves;

    private void UnlockScroll()
    {
        if (!scrollLocked || scroller == null) { scrollLocked = false; return; }
        scroller.VerticalScrollBarVisibility = scrollWas;
        scrollLocked = false;
    }
}

/// <summary>Общие детали вкладок раздела «Телефон»: стили программы, значки макета, сроки «был …».</summary>
internal static class PhoneUi
{
    public static TextBlock Text(string text, string style, double size = 0)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, style);
        if (size > 0) t.FontSize = size;
        return t;
    }

    public static TextBlock Strong(string text, double size = 14)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = size, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        return t;
    }

    public static Rectangle Hairline(Thickness margin, string brush = "Line")
    {
        var r = new Rectangle { Height = 1, Margin = margin, SnapsToDevicePixels = true };
        r.SetResourceReference(Shape.FillProperty, brush);
        return r;
    }

    public static Button Button(string text, string style = "Outline")
    {
        var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        return b;
    }

    // Значки макета (вид 24 × 24), тонкое перо туши.
    public const string IcoPhone = "M8.5,2.5 H15.5 A2,2 0 0 1 17.5,4.5 V19.5 A2,2 0 0 1 15.5,21.5 H8.5 A2,2 0 0 1 6.5,19.5 V4.5 A2,2 0 0 1 8.5,2.5 Z M10.5,18.5 H13.5";
    public const string IcoLock = "M5,10.5 H19 V20.5 H5 Z M8,10.5 V8 A4,4 0 0 1 16,8 V10.5";
    public const string IcoPlus = "M12,5 V19 M5,12 H19";

    public static Path Icon(string data, double size, string brush = "Ink2", double thickness = 1.6)
    {
        var p = new Path
        {
            Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center,
        };
        p.SetResourceReference(Shape.StrokeProperty, brush);
        return p;
    }

    /// <summary>Метка «только по кабелю или в приложении»: пунктирная рамка и замок (права Input, Files, Clipboard).</summary>
    public static FrameworkElement LockChip()
    {
        var g = new Grid { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var frame = new Rectangle { StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 }, SnapsToDevicePixels = true };
        frame.SetResourceReference(Shape.StrokeProperty, "Ink2");
        g.Children.Add(frame);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 1, 7, 2) };
        row.Children.Add(Icon(IcoLock, 10, "Ink2", 1.5));
        var t = Text(L.T("только по кабелю или в приложении"), "Caption");
        t.Margin = new Thickness(5, 0, 0, 0);
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        row.Children.Add(t);
        g.Children.Add(row);
        g.ToolTip = L.T("По Wi-Fi в браузере это право не работает, даже если включено: нужен кабель или Android-приложение с шифрованием.");
        return g;
    }

    public static string Ago(DateTime at) => Ago(at, DateTime.Now);

    /// <summary>«сейчас», «5 мин назад», «вчера в 22:10»… относительно now (схема связи считает от одного «сейчас»).</summary>
    public static string Ago(DateTime at, DateTime now)
    {
        if (at == default) return L.T("ещё не был на связи");
        var passed = now - at;
        if (passed.TotalMinutes < 2) return L.T("сейчас");
        if (passed.TotalMinutes < 60) return L.F("{0} мин назад", (int)passed.TotalMinutes);
        if (at.Date == now.Date) return L.F("сегодня в {0:HH:mm}", at);
        if (at.Date == now.Date.AddDays(-1)) return L.F("вчера в {0:HH:mm}", at);
        // Дата — форматом, а не L.F("{0:d MMMM}"): ключ из одной подстановки L.Match применял бы к себе бесконечно.
        int days = (now.Date - at.Date).Days;
        return days < 7 ? L.F("{0} назад", Fmt.Plural(days, "день", "дня", "дней")) : at.ToString(L.Pick("d MMMM", "MMMM d"), L.Culture);
    }

    public static bool Online(RemoteDevice d) => (DateTime.Now - d.LastSeen).TotalMinutes < 2;

    public static string Kind(string kind) => kind == "android" ? L.T("приложение") : L.T("браузер");

    private static Style subTab, plainButton;

    /// <summary>Вкладка раздела: подпись, у выбранной — красная тушь и красная черта снизу (как вкладки окна).</summary>
    public static Style SubTabStyle => subTab ??= (Style)XamlReader.Parse(
        """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RadioButton">
          <Setter Property="Foreground" Value="{DynamicResource Ink2}"/>
          <Setter Property="FontFamily" Value="{DynamicResource TextFont}"/>
          <Setter Property="FontSize" Value="14"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Margin" Value="0,0,26,0"/>
          <Setter Property="FocusVisualStyle" Value="{DynamicResource FocusDash}"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="RadioButton">
                <Grid Background="Transparent">
                  <Grid Margin="0,0,0,9">
                    <TextBlock Text="{TemplateBinding Content}" FontWeight="Medium" Visibility="Hidden"/>
                    <TextBlock x:Name="t" Text="{TemplateBinding Content}" Foreground="{TemplateBinding Foreground}"/>
                  </Grid>
                  <Rectangle x:Name="u" Height="2" VerticalAlignment="Bottom" Fill="{DynamicResource Accent}" Visibility="Hidden"/>
                </Grid>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsChecked" Value="True">
                    <Setter TargetName="u" Property="Visibility" Value="Visible"/>
                    <Setter TargetName="t" Property="FontWeight" Value="Medium"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
          <Style.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter Property="Foreground" Value="{DynamicResource Ink1}"/></Trigger>
            <Trigger Property="IsChecked" Value="True"><Setter Property="Foreground" Value="{DynamicResource RedHover}"/></Trigger>
          </Style.Triggers>
        </Style>
        """);

    /// <summary>Кнопка без своего вида: строка списка телефонов (рамку и заливку рисует содержимое).</summary>
    public static Style PlainButton => plainButton ??= (Style)XamlReader.Parse(
        """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="FocusVisualStyle" Value="{DynamicResource FocusDash}"/>
          <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="Button"><ContentPresenter HorizontalAlignment="Stretch"/></ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);
}
