using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Наглядные вещи разделов «Системы» группы «Видеокарта / Windows» (Драйвер, NVIDIA, Вентиляторы, Оформление, Файл подкачки,
/// Новые версии): столбики сбоев по дням, линия дат драйвера, полоса из долей, шкала «N из 12», раскладка колонок и липкая
/// панель действий. Всё рисуется по данным в OnRender, цвета — из ресурсов темы; таймеров и анимаций нет.
/// </summary>
internal static class SysLook
{
    public static Brush Res(FrameworkElement e, string key) =>
        e.TryFindResource(key) as Brush ?? (Brush)Application.Current?.TryFindResource(key) ?? Brushes.Gray;

    public static Typeface Face(FrameworkElement e, bool semibold = false) =>
        new(e.TryFindResource("Din") as FontFamily ?? new FontFamily("Bahnschrift"), FontStyles.Normal,
            semibold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);

    public static FormattedText Text(FrameworkElement e, string s, double size, Brush ink, bool semibold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face(e, semibold), size, ink, VisualTreeHelper.GetDpi(e).PixelsPerDip);

    public static Brush Alpha(Brush b, double opacity)
    {
        var c = b is SolidColorBrush s ? s.Color : Colors.Gray;
        var r = new SolidColorBrush(c) { Opacity = opacity };
        r.Freeze();
        return r;
    }

    /// <summary>«17 дней» → («17», « дней»); «772 МБ» → («772», « МБ»). Если в начале не число — всё в первой части.</summary>
    public static (string Num, string Unit) SplitNum(string s)
    {
        s ??= "";
        int sp = s.IndexOfAny(new[] { ' ', ' ', ' ' });
        if (sp <= 0 || !char.IsDigit(s[0]) && s[0] != '<' && s[0] != '~') return (s, "");
        return (s[..sp], " " + s[(sp + 1)..]);
    }

    /// <summary>Ширина страницы раздела: во всю доступную ширину, но не шире max (как «Подсветка»), прижата влево.</summary>
    public static void FitWidth(FrameworkElement owner, FrameworkElement root, double max = 1080)
    {
        root.HorizontalAlignment = HorizontalAlignment.Left;
        void Fit() { if (owner.ActualWidth > 0) root.Width = Math.Min(owner.ActualWidth, max); }
        owner.SizeChanged += (_, _) => Fit();
        Fit();
    }

    /// <summary>
    /// Подписи панели действий: широко — справа от кнопок (как в макете), узко — под ними, чтобы кнопки не обрезались.
    /// </summary>
    public static void DockNotes(StackPanel notes, bool wide)
    {
        DockPanel.SetDock(notes, wide ? Dock.Right : Dock.Bottom);
        notes.Margin = wide ? new Thickness(16, 0, 0, 0) : new Thickness(0, 10, 0, 0);
        notes.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        foreach (var t in notes.Children.OfType<TextBlock>()) t.TextAlignment = wide ? TextAlignment.Right : TextAlignment.Left;
    }

    /// <summary>Косая штриховка цветом ink (шаг step px).</summary>
    public static Brush Hatch(Brush ink, double opacity = 1, double step = 6)
    {
        var pen = new Pen(Alpha(ink, opacity), 1.2);
        pen.Freeze();
        var b = new DrawingBrush(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, step), new Point(step, 0))))
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, step, step), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, step, step), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
        };
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Разложить видимых детей сетки по cols колонкам (веса — weights) с промежутком gap. Используется для «две карточки рядом»,
    /// которые на узком окне складываются в одну колонку.
    /// </summary>
    public static void Flow(Grid g, int cols, double gap = 12, params double[] weights)
    {
        if (g == null) return;
        var kids = g.Children.OfType<FrameworkElement>().Where(k => k.Visibility != Visibility.Collapsed).ToList();
        if (kids.Count > 0 && kids.Count < cols) { cols = kids.Count; weights = null; }     // одна карточка — во всю ширину
        cols = Math.Max(1, cols);
        if (g.ColumnDefinitions.Count != cols || weights is { Length: > 0 })
        {
            g.ColumnDefinitions.Clear();
            for (int c = 0; c < cols; c++)
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weights != null && weights.Length == cols ? weights[c] : 1, GridUnitType.Star) });
        }
        int rows = Math.Max(1, (kids.Count + cols - 1) / cols);
        while (g.RowDefinitions.Count < rows) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (g.RowDefinitions.Count > rows) g.RowDefinitions.RemoveAt(g.RowDefinitions.Count - 1);
        for (int i = 0; i < kids.Count; i++)
        {
            int r = i / cols, c = i % cols;
            Grid.SetRow(kids[i], r); Grid.SetColumn(kids[i], c); Grid.SetColumnSpan(kids[i], 1); Grid.SetRowSpan(kids[i], 1);
            kids[i].Margin = new Thickness(c == 0 ? 0 : gap / 2, r == 0 ? 0 : gap, c == cols - 1 ? 0 : gap / 2, 0);
        }
    }
}

/// <summary>Панель действий раздела прилипает к низу видимой области, пока её место ниже края (как в «Подсветке»).</summary>
internal sealed class StickyBar
{
    private readonly FrameworkElement owner, bar;
    private readonly TranslateTransform shift = new();
    private ScrollViewer scroller;

    public StickyBar(FrameworkElement owner, FrameworkElement bar)
    {
        this.owner = owner; this.bar = bar;
        bar.RenderTransform = shift;
        owner.Loaded += (_, _) =>
        {
            scroller ??= Find();
            if (scroller != null) { scroller.ScrollChanged -= Stick; scroller.ScrollChanged += Stick; }
            Update();
        };
        owner.Unloaded += (_, _) => { if (scroller != null) scroller.ScrollChanged -= Stick; };
        owner.SizeChanged += (_, _) => Update();
        bar.SizeChanged += (_, _) => Update();
    }

    private void Stick(object sender, ScrollChangedEventArgs e) => Update();

    public void Update()
    {
        if (scroller == null || bar.ActualHeight < 1 || !bar.IsVisible) { shift.Y = 0; return; }
        try
        {
            double y = bar.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y - shift.Y;
            double over = y + bar.ActualHeight - scroller.ViewportHeight;
            shift.Y = over > 0 ? -over : 0;
        }
        catch (InvalidOperationException) { shift.Y = 0; }
    }

    /// <summary>После смены содержимого (разделы раскрылись или скрылись) — пересчитать, когда пройдёт раскладка.</summary>
    public void Later() => owner.Dispatcher.BeginInvoke(new Action(Update), System.Windows.Threading.DispatcherPriority.Loaded);

    private ScrollViewer Find()
    {
        for (DependencyObject d = owner; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv) return sv;
        return null;
    }
}

/// <summary>
/// Сбои драйвера по дням за последние Days дней: столбик на каждый день, отметка дня установки нынешнего драйвера
/// и подсвеченная область «после неё». Подсказка над столбиком — что было в этот день.
/// </summary>
public sealed class CrashBars : FrameworkElement
{
    private const double AxisW = 26, LabelH = 20, TopPad = 6;
    private int[] counts = new int[30];
    private DateTime first = DateTime.Today.AddDays(-29);
    private DateTime? installed;
    private string mark = "";
    private Dictionary<DateTime, string> tips = new();
    private int hoverDay = -1;

    public int Days { get; private set; } = 30;

    public CrashBars()
    {
        Height = 150;
        SnapsToDevicePixels = true;
        ToolTipService.SetInitialShowDelay(this, 150);
        ToolTipService.SetShowDuration(this, 20000);
    }

    /// <summary>Заполнить: время каждой записи, когда установлен нынешний драйвер, подпись отметки и подсказки по дням.</summary>
    public void SetData(IEnumerable<DateTime> events, int days, DateTime? installedAt, string markLabel, Dictionary<DateTime, string> dayTips)
    {
        Days = Math.Clamp(days, 7, 60);
        first = DateTime.Today.AddDays(-(Days - 1));
        counts = new int[Days];
        foreach (var t in events ?? Array.Empty<DateTime>())
        {
            int i = (t.Date - first).Days;
            if (i >= 0 && i < Days) counts[i]++;
        }
        installed = installedAt;
        mark = markLabel ?? "";
        tips = dayTips ?? new();
        InvalidateVisual();
    }

    private Rect Plot => new(AxisW, TopPad, Math.Max(10, ActualWidth - AxisW), Math.Max(10, ActualHeight - TopPad - LabelH));

    private static int Nice(int v)
    {
        if (v <= 5) return 5;
        double p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (double m in new[] { 1.0, 2, 5, 10 }) if (m * p >= v) return (int)(m * p);
        return v;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var p = Plot;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Brush line = SysLook.Res(this, "Line"), strong = SysLook.Res(this, "LineStrong"), ink3 = SysLook.Res(this, "Ink3"),
              accent = SysLook.Res(this, "Accent"), ink2 = SysLook.Res(this, "Ink2");
        int max = counts.Length == 0 ? 0 : counts.Max();
        int top = Nice(Math.Max(1, max));
        double scale = p.Height / (top * 1.12);
        double bw = p.Width / Days;

        // Ось: ноль и «потолок» пунктиром.
        double y0 = Math.Round(p.Bottom) + 0.5, yTop = Math.Round(p.Bottom - top * scale) + 0.5;
        dc.DrawLine(new Pen(line, 1), new Point(p.Left, y0), new Point(p.Right, y0));
        dc.DrawLine(new Pen(line, 1) { DashStyle = new DashStyle(new double[] { 2, 4 }, 0) }, new Point(p.Left, yTop), new Point(p.Right, yTop));
        Label(dc, top.ToString(CultureInfo.InvariantCulture), 0, yTop - 7, ink3);
        Label(dc, "0", 0, y0 - 7, ink3);

        // После установки нынешнего драйвера — подсвеченная область и отметка.
        double mx = double.NaN;
        if (installed is DateTime at)
        {
            double f = (at - first).TotalDays;
            if (f >= 0 && f <= Days) mx = p.Left + f * bw;
            else if (f < 0) mx = p.Left;
        }
        if (!double.IsNaN(mx))
        {
            dc.DrawRectangle(SysLook.Alpha(accent, 0.12), null, new Rect(mx, p.Top, Math.Max(0, p.Right - mx), p.Bottom - p.Top));
            if (mx > p.Left + 0.5) dc.DrawLine(new Pen(accent, 1.5), new Point(mx, p.Top), new Point(mx, p.Bottom));
        }

        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 0) continue;
            double h = Math.Max(2, counts[i] * scale);
            double w = Math.Max(2, bw - Math.Min(6, bw * 0.3));
            var r = new Rect(p.Left + i * bw + (bw - w) / 2, p.Bottom - h, w, h);
            var fill = i == hoverDay ? ink2 : counts[i] * 2 > top ? ink3 : strong;
            dc.DrawRoundedRectangle(fill, null, r, 1.5, 1.5);
        }

        if (!double.IsNaN(mx) && mark != "")
        {
            var ft = SysLook.Text(this, mark, 12, accent, true);
            double x = mx + 8;
            if (x + ft.Width > p.Right - 4) x = Math.Max(p.Left, mx - 8 - ft.Width);
            dc.DrawText(ft, new Point(x, p.Top + 4));
        }

        // Даты под осью: каждую неделю и сегодня.
        var marks = new List<int>();
        for (int i = 0; i < Days - 3; i += 7) marks.Add(i);
        marks.Add(Days - 1);
        double lastRight = double.NegativeInfinity;
        foreach (int i in marks)
        {
            var d = first.AddDays(i);
            var ft = SysLook.Text(this, d.ToString(L.En ? "MMM d" : "d MMM", L.Culture).TrimEnd('.'), 11, ink3);
            double cx = p.Left + i * bw + bw / 2;
            double x = i == 0 ? p.Left : i == Days - 1 ? p.Right - ft.Width : cx - ft.Width / 2;
            if (x < lastRight + 8) continue;
            dc.DrawText(ft, new Point(x, p.Bottom + 4));
            lastRight = x + ft.Width;
        }
    }

    private void Label(DrawingContext dc, string s, double x, double y, Brush ink) => dc.DrawText(SysLook.Text(this, s, 11, ink), new Point(x, y));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = Plot;
        double x = e.GetPosition(this).X;
        int day = x < p.Left ? -1 : (int)((x - p.Left) / (p.Width / Days));
        if (day >= Days) day = -1;
        if (day == hoverDay) return;
        hoverDay = day;
        InvalidateVisual();
        if (day < 0) { ToolTip = null; return; }
        var d = first.AddDays(day);
        string head = d.ToString(L.En ? "MMMM d" : "d MMMM", L.Culture);
        ToolTip = counts[day] == 0 ? head + ": " + L.T("записей нет")
            : head + ": " + Fmt.Plural(counts[day], "запись", "записи", "записей") + (tips.TryGetValue(d, out var t) && t != "" ? "\n" + t : "");
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hoverDay = -1;
        ToolTip = null;
        InvalidateVisual();
    }
}

/// <summary>Точка на линии дат: дата, подпись, выделена ли акцентом (от неё до конца линия — акцентом).</summary>
public sealed record DatePoint(DateTime Date, string Label, bool Accent = false);

/// <summary>Линия дат драйвера: «сборка → на сайте → установлен → сегодня»; расстояния — по настоящим датам.</summary>
public sealed class DateLine : FrameworkElement
{
    private List<DatePoint> points = new();

    public DateLine() { SnapsToDevicePixels = true; }

    public void SetPoints(IEnumerable<DatePoint> list)
    {
        points = list.Where(p => p != null).OrderBy(p => p.Date).ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (points.Count < 2 || ActualWidth < 40) return;
        Brush line = SysLook.Res(this, "Line"), strong = SysLook.Res(this, "LineStrong"), accent = SysLook.Res(this, "Accent"),
              raised = SysLook.Res(this, "Raised"), ink3 = SysLook.Res(this, "Ink3");
        double l = 6, r = ActualWidth - 6, y = 8;
        double span = Math.Max(1, (points[^1].Date - points[0].Date).TotalDays);
        double X(DateTime d) => l + (d - points[0].Date).TotalDays / span * (r - l);

        dc.DrawLine(new Pen(line, 2), new Point(l, y), new Point(r, y));
        var acc = points.FirstOrDefault(p => p.Accent);
        if (acc != null) dc.DrawLine(new Pen(accent, 2), new Point(X(acc.Date), y), new Point(r, y));

        // Подписи: первая — от левого края, последняя — к правому, остальные — по центру. Если подпись налезает на соседнюю,
        // она уходит во вторую строку; если и там тесно — не рисуется (дата остаётся точкой на линии).
        int n = points.Count;
        var texts = points.Select(p => SysLook.Text(this, p.Label, 11.5, ink3)).ToList();
        var xs = new double[n];
        for (int i = 0; i < n; i++)
        {
            double cx = X(points[i].Date);
            xs[i] = i == 0 ? 0 : i == n - 1 ? ActualWidth - texts[i].Width : Math.Clamp(cx - texts[i].Width / 2, 0, Math.Max(0, ActualWidth - texts[i].Width));
        }
        var rowRight = new[] { double.NegativeInfinity, double.NegativeInfinity };
        var rowOf = new int[n];
        // последняя («сегодня») — главная после первой: её место занято заранее
        double lastLeft = xs[n - 1];
        for (int i = 0; i < n; i++)
        {
            double right = xs[i] + texts[i].Width;
            bool clashLast = i < n - 1 && right + 10 > lastLeft;
            rowOf[i] = -1;
            if (xs[i] >= rowRight[0] + 10 && !clashLast) rowOf[i] = 0;
            else if (xs[i] >= rowRight[1] + 10) rowOf[i] = 1;
            if (i == n - 1) rowOf[i] = xs[i] >= rowRight[0] + 10 ? 0 : 1;
            if (rowOf[i] >= 0) rowRight[rowOf[i]] = right;
        }
        for (int i = 0; i < n; i++)
        {
            double cx = X(points[i].Date);
            if (points[i].Accent) dc.DrawEllipse(accent, null, new Point(cx, y), 5, 5);
            else dc.DrawEllipse(raised, new Pen(strong, 2), new Point(cx, y), 4, 4);
            if (rowOf[i] >= 0) dc.DrawText(texts[i], new Point(xs[i], y + 12 + rowOf[i] * 15));
        }
    }

    protected override Size MeasureOverride(Size available) => new(0, 52);
}

/// <summary>Кусок полосы: доля, ключ кисти темы, прозрачность, штриховка.</summary>
public sealed record StackPart(double Value, string Brush, double Opacity = 1, bool Hatched = false);

/// <summary>Полоса из долей (кэш шейдеров по папкам, память и файл подкачки). Между кусками — зазор 2 px.</summary>
public sealed class StackBar : FrameworkElement
{
    private List<StackPart> parts = new();
    /// <summary>Радиус скругления; меньше 0 — половина высоты (пилюля).</summary>
    public double Radius { get; set; } = -1;

    public StackBar() { Height = 14; SnapsToDevicePixels = true; }

    public void SetParts(IEnumerable<StackPart> list) { parts = list.Where(p => p.Value > 0).ToList(); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double rad = Radius < 0 ? h / 2 : Radius;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), rad, rad));
        dc.DrawRectangle(SysLook.Res(this, "Track"), null, new Rect(0, 0, w, h));
        double sum = parts.Sum(p => p.Value);
        if (sum > 0)
        {
            const double gap = 2;
            double avail = w - gap * Math.Max(0, parts.Count - 1), x = 0;
            foreach (var p in parts)
            {
                double pw = Math.Max(2, p.Value / sum * avail);
                var ink = SysLook.Res(this, p.Brush);
                if (p.Hatched)
                {
                    dc.DrawRectangle(SysLook.Alpha(ink, 0.35 * p.Opacity), null, new Rect(x, 0, pw, h));
                    dc.DrawRectangle(SysLook.Hatch(ink, p.Opacity), null, new Rect(x, 0, pw, h));
                }
                else dc.DrawRectangle(p.Opacity < 1 ? SysLook.Alpha(ink, p.Opacity) : ink, null, new Rect(x, 0, pw, h));
                x += pw + gap;
            }
        }
        dc.Pop();
    }
}

/// <summary>Шкала «N из Total»: Total клеток, первые N закрашены.</summary>
public sealed class FxMeter : FrameworkElement
{
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(nameof(Count), typeof(int), typeof(FxMeter),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public int Total { get; set; } = 12;

    public FxMeter() { Height = 6; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || Total <= 0) return;
        Brush on = SysLook.Res(this, "Ink2"), off = SysLook.Res(this, "Track");
        const double gap = 3;
        double cw = (ActualWidth - gap * (Total - 1)) / Total;
        for (int i = 0; i < Total; i++)
            dc.DrawRoundedRectangle(i < Count ? on : off, null, new Rect(i * (cw + gap), 0, Math.Max(1, cw), ActualHeight), 1, 1);
    }
}
