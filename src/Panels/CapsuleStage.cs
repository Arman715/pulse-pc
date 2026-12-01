using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PulsePC.Services;
using Path = System.Windows.Shapes.Path;

namespace PulsePC.Panels;

/// <summary>
/// Предпросмотр капсулы в разделе «Капсула» (1.6, по одобренному макету 01.12.2026): подставной рабочий стол из цветов темы
/// и капсула в настоящую величину, собранная теми же частями, что настоящая (<see cref="Look"/>, размеры —
/// <see cref="CapsuleWindow.Sizes"/>). Три вида: язычок в покое, раскрытая при наведении (с тем, что будет в карточке
/// по щелчку) и уведомление. Капсулу можно тянуть мышью или стрелками вдоль верхнего края — <see cref="Dragged"/> отдаёт
/// место как долю ширины 0…1 (как <c>capsule.x</c> при перетаскивании на экране). Ничего не опрашивает: данные подставные.
/// </summary>
public sealed class CapsuleStage : FrameworkElement
{
    /// <summary>Вкладки карточки (шесть, «Главное» всегда видна) — плитки «Что показывать».</summary>
    internal static (string Id, string Title)[] Tabs => Capsule.TabList;

    /// <summary>Показатели (строки сводки при наведении; температуры и память — ещё и в шапке карточки): capsule.sum.*.</summary>
    internal static readonly (string Id, string Title)[] Sums =
    {
        ("sum.temp", "Температуры"), ("sum.mem", "Память"), ("sum.disk", "Место на диске {0}"),
    };

    /// <summary>Отмечена ли плитка «Что показывать» (показатели — capsule.sum.*, вкладки — capsule.tabs.hide).</summary>
    internal static bool IsOn(AppSettings s, string id) => id.StartsWith("sum.") ? Capsule.Sum(s, "capsule." + id) : Capsule.TabShown(s, id);

    /// <summary>Значок плитки из набора программы: Icons.xaml (контур 20×20) или GameIcon (24×24).</summary>
    internal static (string Kind, Geometry Geometry) IconOf(FrameworkElement e, string id) => id switch
    {
        "sum.temp" => (null, e.TryFindResource("IcoTemp") as Geometry),
        "sum.mem" => (null, e.TryFindResource("IcoRam") as Geometry),
        "sum.disk" => (null, e.TryFindResource("IcoDrive") as Geometry),
        "system" => (null, e.TryFindResource("IcoCpu") as Geometry),
        "main" => ("bolt", null), "sound" => ("speaker", null), "play" => ("play", null), "devices" => ("head", null), "events" => ("bell", null),
        _ => (null, null),
    };

    internal static string SystemDrive()
    {
        try { return (System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\'); }
        catch { return "C:"; }
    }

    private readonly AppSettings settings;
    private readonly Border shell = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private string mode = "open";
    private double x;                       // середина капсулы: доля ширины 0…1
    private bool dragging;
    private double grab;
    private double downX;                   // где нажали: сдвиг меньше DragPx — это щелчок, капсула остаётся на месте
    private bool moved;                     // мышь сдвинулась дальше DragPx: настоящее перетаскивание
    private System.Windows.Threading.DispatcherTimer keyTimer;    // стрелки: сохранить после паузы, а не на каждое нажатие
    internal const double DragPx = 3;
    private const double Edge = 10;           // у края «экрана» капсула не наезжает на его скруглённую рамку
    private Size was = Size.Empty;           // прежний размер капсулы — от него идёт переход
    private double wasR;
    private int morph;

    /// <summary>Капсулу отпустили после перетаскивания (или сдвинули стрелками): новое место, доля ширины 0…1.</summary>
    public event Action<double> Dragged;

    /// <summary>«mini» — язычок в покое, «open» — раскрыта при наведении, «note» — уведомление.</summary>
    public string Mode
    {
        get => mode;
        set { if (value is "mini" or "open" or "note" && value != mode) { mode = value; Rebuild(true); } }
    }

    public CapsuleStage(AppSettings s)
    {
        settings = s;
        x = Capsule.X(s);
        Height = 236;
        ClipToBounds = true;
        Focusable = true;
        SnapsToDevicePixels = true;
        System.Windows.Automation.AutomationProperties.SetName(this, L.T("Предпросмотр капсулы: тяните мышью или стрелками влево и вправо"));
        SetResourceReference(FocusVisualStyleProperty, "FocusDash");
        shell.Cursor = Cursors.SizeWE;
        AddVisualChild(shell);
        AddLogicalChild(shell);
        Rebuild(false);
    }

    /// <summary>Настройки поменялись: капсула перестраивается (размер — с переходом, как на экране).</summary>
    public void Refresh() => Rebuild(true);

    /// <summary>Сменили анимацию: показать её — капсула заново раскрывается (или сворачивается в язычок).</summary>
    public void Replay()
    {
        var m = CapsuleWindow.Sizes(Capsule.Size(settings));
        if (mode == "mini") { was = new Size(m.MiniW * 2.6, m.Font * 2.6); wasR = m.Radius; }
        else { was = new Size(m.MiniW, m.MiniH); wasR = m.MiniH * 0.8; }
        Rebuild(true, force: true);
    }

    /// <summary>Поставить капсулу на место (кнопка «В центр»).</summary>
    public void MoveTo(double frac) { x = Math.Clamp(frac, 0, 1); InvalidateArrange(); }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => shell;

    protected override Size MeasureOverride(Size available)
    {
        shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(double.IsInfinity(available.Width) ? shell.DesiredSize.Width : available.Width, Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (left, w) = Span(final.Width);
        shell.Arrange(new Rect(left, 0, w, shell.DesiredSize.Height));
        return final;
    }

    /// <summary>Левый край и ширина капсулы: середина — на доле x, но капсула не уходит за края «экрана».</summary>
    private (double Left, double Width) Span(double total)
    {
        double w = shell.DesiredSize.Width, inset = Math.Min(Edge, Math.Max(0, (total - w) / 2));
        double c = Math.Clamp(x * total, Math.Min(w / 2 + inset, total / 2), Math.Max(total - w / 2 - inset, total / 2));
        return (Math.Round(c - w / 2), w);
    }

    // ================================================================== рабочий стол
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double r = GV.Corner(this, 8);
        var desk = new LinearGradientBrush(GV.C(this, "Track"), GV.C(this, "GridMajor"), new Point(0, 0), new Point(1, 1));
        desk.Freeze();
        dc.DrawRoundedRectangle(desk, GV.P(GV.B(this, "Line"), 1), new Rect(0.5, 0.5, w - 1, h - 1), r, r);
        // Два окна на «экране» — чтобы капсула читалась как полоса поверх рабочего стола.
        Window(dc, new Rect(w * 0.05, h * 0.27, w * 0.42, h * 0.52), r);
        Window(dc, new Rect(w * 0.63, h * 0.2, w * 0.31, h * 0.56), r);
        var tag = GV.Text(this, TagText(), 11.5, GV.B(this, "Ink3"), "SmallFont");
        tag.MaxTextWidth = Math.Max(10, w - 24);
        tag.MaxLineCount = 1;
        tag.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(tag, new Point(12, h - tag.Height - 9));
    }

    private void Window(DrawingContext dc, Rect rc, double r)
    {
        var line = GV.P(GV.B(this, "LineStrong"), 1);
        dc.DrawRoundedRectangle(GV.A(this, "Raised", 0.55), line, rc, r, r);
        dc.DrawLine(GV.P(GV.B(this, "Line"), 1), new Point(rc.Left, rc.Top + 18.5), new Point(rc.Right, rc.Top + 18.5));
    }

    private string TagText()
    {
        string size = Capsule.Size(settings) switch { "s" => L.T("компакт"), "l" => L.T("крупный"), _ => L.T("обычный") };
        string text = L.F("ваш экран (подставной) · капсула в настоящую величину, размер «{0}»", size);
        if (mode == "note") text += " · " + L.F("уведомление держится {0} с", Capsule.NoteSeconds(settings));
        return text;
    }

    // ================================================================== капсула
    private void Rebuild(bool animate, bool force = false)
    {
        var look = new Look(settings);
        var m = CapsuleWindow.Sizes(Capsule.Size(settings));
        bool mini = mode == "mini";
        UIElement view = mode switch { "mini" => look.Pulse(m.MiniW * 0.3, m.MiniH * 0.6, 1.3), "note" => NoteView(look, m.Font), _ => OpenView(look, m.Font) };
        if (view is FrameworkElement fe) { fe.IsHitTestVisible = false; if (mini) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; } }
        var box = new Border { Child = view, Padding = mini ? new Thickness(0) : m.Pad, IsHitTestVisible = false };
        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = mini ? m.MiniW : Math.Ceiling(box.DesiredSize.Width) + 2;
        double h = mini ? m.MiniH : Math.Ceiling(box.DesiredSize.Height) + 1;
        double r = mini ? m.MiniH * 0.8 : m.Radius;
        box.Width = w; box.Height = h;

        shell.Background = look.BaseB;
        shell.Opacity = Capsule.Opacity(settings);
        shell.CornerRadius = new CornerRadius(0, 0, r, r);
        shell.BorderBrush = look.StrokeB;
        shell.BorderThickness = new Thickness(1, 0, 1, 1);
        shell.Child = box;

        double speed = Capsule.AnimSpeed(settings);
        bool resized = was.IsEmpty || Math.Abs(was.Width - w) > 0.5 || Math.Abs(was.Height - h) > 0.5;
        var from = was;
        double fromR = wasR;
        was = new Size(w, h); wasR = r;
        int id = ++morph;
        if (!animate || speed <= 0 || from.IsEmpty || (!resized && !force))
        {
            Settle(w, h);
            InvalidateVisual();
            return;
        }
        // Как в окне капсулы: итоговый размер сразу, а раскрывается скруглённая маска; верх маски уходит за край «экрана».
        const double overhang = 40;
        double W = Math.Max(w, from.Width), H = Math.Max(h, from.Height);
        shell.Width = W; shell.Height = H;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.VerticalAlignment = VerticalAlignment.Top;
        shell.CornerRadius = new CornerRadius(0);
        var a = new Rect((W - from.Width) / 2, -overhang, from.Width, from.Height + overhang);
        var b = new Rect((W - w) / 2, -overhang, w, h + overhang);
        var clip = new RectangleGeometry(a, fromR, fromR);
        shell.Clip = clip;
        int ms = (int)((from.Width < w ? 460 : 300) * speed);
        var ease = Look.Smooth;
        var ra = new RectAnimation(a, b, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        ra.Completed += (_, _) => { if (id == morph) { Settle(w, h); shell.CornerRadius = new CornerRadius(0, 0, r, r); } };
        clip.BeginAnimation(RectangleGeometry.RectProperty, ra);
        clip.BeginAnimation(RectangleGeometry.RadiusXProperty, new DoubleAnimation(fromR, r, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        clip.BeginAnimation(RectangleGeometry.RadiusYProperty, new DoubleAnimation(fromR, r, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds((mini ? 160 : 260) * speed)) { EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds((mini ? 40 : 110) * speed) };
        box.Opacity = 0;
        box.BeginAnimation(OpacityProperty, fade);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Settle(double w, double h)
    {
        shell.Clip = null;
        shell.Width = w; shell.Height = h;
        InvalidateMeasure();
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    private static Border Gap(double w) => new() { Width = w };

    /// <summary>Раскрытая при наведении: музыка, строка о компьютере (показатели capsule.sum.*) и вкладки карточки по щелчку.</summary>
    private UIElement OpenView(Look look, double font)
    {
        var col = new StackPanel();
        if (Capsule.ShowMusic(settings)) col.Children.Add(MusicRow(look, font));

        var sum = Row();
        sum.Children.Add(look.Pulse(22, 12));
        sum.Children.Add(Gap(12));
        if (IsOn(settings, "sum.temp")) { Pair(look, font, sum, "CPU", L.F("{0:0}°", 52)); Pair(look, font, sum, "GPU", L.F("{0:0}°", 46)); }
        if (IsOn(settings, "sum.mem")) Pair(look, font, sum, L.T("память"), L.F("{0:0.0} ГБ", 9.3));
        if (IsOn(settings, "sum.disk")) Pair(look, font, sum, SystemDrive(), Capsule.Bytes(120L << 30));
        if (col.Children.Count > 0) sum.Margin = new Thickness(0, font * 0.8, 0, 0);
        col.Children.Add(sum);

        var card = Row();
        card.Margin = new Thickness(0, font * 0.7, 0, 0);
        card.Children.Add(look.Text(L.T("по щелчку — карточка:"), font - 2, look.Ink3B));
        card.Children.Add(Gap(8));
        foreach (var (id, _) in Tabs)
        {
            if (!IsOn(settings, id)) continue;
            var (kind, geo) = IconOf(this, id);
            geo ??= GameIcon.Get(kind);
            if (geo == null) continue;
            var p = new Path { Data = geo, Width = font + 1, Height = font + 1, Stretch = Stretch.Uniform, Stroke = look.Ink2B, StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Margin = new Thickness(0, 0, font * 0.7, 0) };
            card.Children.Add(p);
        }
        var rule = new Border { BorderBrush = look.StrokeB, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, font * 0.7, 0, 0), Padding = new Thickness(0, font * 0.6, 0, 0), Child = card };
        card.Margin = new Thickness(0);
        col.Children.Add(rule);
        return col;
    }

    private static void Pair(Look look, double font, StackPanel row, string label, string value)
    {
        row.Children.Add(look.Text(label, font - 1.5, look.Ink3B));
        row.Children.Add(Gap(5));
        row.Children.Add(look.Number(value, font));
        row.Children.Add(Gap(14));
    }

    /// <summary>Музыка — как в окне капсулы: обложка, название и плеер, кнопки.</summary>
    private static UIElement MusicRow(Look look, double font)
    {
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        double art = font * 2.6;
        var cover = new Border { Width = art, Height = art, CornerRadius = new CornerRadius(8), Background = look.AccentSoftB, Margin = new Thickness(0, 0, 12, 0) };
        if (GameIcon.Get("note") is { } note)
            cover.Child = new Path { Data = note, Width = art * 0.45, Height = art * 0.45, Stretch = Stretch.Uniform, Stroke = look.AccentB, StrokeThickness = 1.4 };
        g.Children.Add(cover);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var t = look.Text(L.T("Ночной город"), font, look.Ink1B, FontWeights.SemiBold); t.MaxWidth = 240;
        var a = look.Text(L.T("Северный свет") + " · " + L.T("Яндекс Музыка"), font - 2, look.Ink3B); a.MaxWidth = 240;
        var bar = look.Bar(0.43, font * 11, 3);
        bar.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Margin = new Thickness(0, font * 0.6, 0, 0);
        col.Children.Add(t); col.Children.Add(a); col.Children.Add(bar);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        var keys = Row();
        double b = font * 2.3;
        keys.Children.Add(look.Round(CapsuleWindow.Geo.Prev, L.T("Предыдущий трек"), () => { }, b, true));
        keys.Children.Add(look.Round(CapsuleWindow.Geo.Pause, L.T("Пауза"), () => { }, b + 4, true, true));
        keys.Children.Add(look.Round(CapsuleWindow.Geo.Next, L.T("Следующий трек"), () => { }, b, true));
        Grid.SetColumn(keys, 2);
        g.Children.Add(keys);
        return g;
    }

    /// <summary>Уведомление — как в окне капсулы: точка, заголовок, текст, «Открыть» и «Убрать».</summary>
    private static UIElement NoteView(Look look, double font)
    {
        var row = Row();
        row.Children.Add(look.Dot(look.AccentB, 8));
        row.Children.Add(Gap(10));
        row.Children.Add(look.Text(L.T("Сессия записана"), font, look.Ink1B, FontWeights.SemiBold));
        row.Children.Add(Gap(10));
        var t = look.Text(L.T("Cyberpunk 2077, 1 ч 52 мин. Отчёт — на вкладке «Сессии»."), font - 1, look.Ink2B); t.MaxWidth = 420;
        row.Children.Add(t);
        row.Children.Add(Gap(12));
        row.Children.Add(look.Pill(L.T("Открыть"), () => { }, true, font * 2.1));
        row.Children.Add(Gap(4));
        row.Children.Add(look.Round(CapsuleWindow.Geo.Close, L.T("Убрать"), () => { }, font * 2.1));
        return row;
    }

    // ================================================================== мышь и клавиши
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        var (left, w) = Span(ActualWidth);
        if (p.X < left || p.X > left + w || p.Y > shell.ActualHeight + 6) return;
        grab = p.X - (left + w / 2);
        downX = p.X; moved = false;
        dragging = CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging || ActualWidth <= 0) return;
        double px = e.GetPosition(this).X;
        if (!moved && !IsDrag(px - downX)) return;
        moved = true;
        x = DropAt(px, grab, ActualWidth);       // без прижима к «экрану»: он только для рисовки, место сохраняется как есть
        InvalidateArrange();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!dragging) return;
        dragging = false;
        ReleaseMouseCapture();
        if (moved) Dragged?.Invoke(x);          // щелчок без движения настоящую капсулу не двигает
        moved = false;
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); dragging = false; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is not (Key.Left or Key.Right)) return;
        x = Nudge(x, e.Key == Key.Left);
        InvalidateArrange();
        keyTimer ??= MakeKeyTimer();
        keyTimer.Stop(); keyTimer.Start();      // сохранение — через 400 мс после последнего нажатия
        e.Handled = true;
    }

    private System.Windows.Threading.DispatcherTimer MakeKeyTimer()
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        t.Tick += (_, _) => FlushKeys();
        Unloaded += (_, _) => FlushKeys();
        return t;
    }

    private void FlushKeys()
    {
        if (keyTimer is not { IsEnabled: true }) return;
        keyTimer.Stop();
        Dragged?.Invoke(x);
    }

    /// <summary>Сдвиг больше трёх пикселей — это перетаскивание, меньше — щелчок.</summary>
    internal static bool IsDrag(double dx) => Math.Abs(dx) > DragPx;

    /// <summary>Место после перетаскивания: доля ширины по положению мыши, без прижима к «экрану» предпросмотра.</summary>
    internal static double DropAt(double mouseX, double grab, double width) => width <= 0 ? 0.5 : Snap((mouseX - grab) / width);

    /// <summary>Шаг стрелкой от сохранённого места (а не от прижатого к краю предпросмотра).</summary>
    internal static double Nudge(double x, bool left) => Snap(x + (left ? -0.02 : 0.02));

    /// <summary>Рядом с серединой — ровно середина: «по центру» легко вернуть рукой.</summary>
    private static double Snap(double v) => Math.Abs(v - 0.5) < 0.015 ? 0.5 : Math.Clamp(v, 0, 1);
}
