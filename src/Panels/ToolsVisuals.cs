using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PulsePC.Panels;

// Наглядные элементы разделов «Приборы» и «Прочее» (Совет по апгрейду, Электричество, Панель на телефоне, Замер до и после,
// Язык, Состояние программы). Всё рисуется по данным в OnRender, цвета — кисти темы (FindResource), без таймеров.

/// <summary>Кисти темы для рисования в коде.</summary>
internal static class ToolsInk
{
    public static Brush Get(FrameworkElement fe, string key) => fe.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Color ColorOf(FrameworkElement fe, string key) => Get(fe, key) is SolidColorBrush b ? b.Color : Colors.Gray;

    /// <summary>Смесь двух цветов: t — доля второго.</summary>
    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Штриховка под 135° (полоса цвета и полоса того же цвета на 35 %): так в макете показана оценка.</summary>
    public static Brush Hatch(Color c)
    {
        var faint = Color.FromArgb((byte)(c.A * 0.35), c.R, c.G, c.B);
        var b = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat,
            StartPoint = new Point(0, 0), EndPoint = new Point(4.25, 4.25),
        };
        b.GradientStops.Add(new GradientStop(c, 0));
        b.GradientStops.Add(new GradientStop(c, 0.5));
        b.GradientStops.Add(new GradientStop(faint, 0.5));
        b.GradientStops.Add(new GradientStop(faint, 1));
        b.Freeze();
        return b;
    }

    public static double Radius(FrameworkElement fe, string key, double max)
    {
        double r = fe.TryFindResource(key) is CornerRadius cr ? cr.TopLeft : 2;
        return Math.Clamp(r, 0, max);
    }

    public static double Dip(Visual v) => VisualTreeHelper.GetDpi(v).PixelsPerDip;
}

/// <summary>Сутки полосой: зоны тарифа своими цветами, под полосой — часы.</summary>
public sealed class DayBar : FrameworkElement
{
    public sealed record Part(List<(int From, int To)> Hours, Color Color);

    private List<Part> parts = new();
    private Color rest;

    public void Set(List<Part> list, Color main) { parts = list; rest = main; InvalidateVisual(); }

    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 400 : available.Width, 46);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, bar = 24;
        if (w < 20) return;
        double r = TryFindResource("BtnCorner") is CornerRadius c ? Math.Min(c.TopLeft, bar / 2) : 2;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, bar), r, r));
        dc.DrawRectangle(new SolidColorBrush(rest) { Opacity = 0.55 }, null, new Rect(0, 0, w, bar));
        foreach (var p in parts)
            foreach (var (from, to) in p.Hours)
                foreach (var (a, b) in from < to ? new[] { (from, to) } : new[] { (from, 1440), (0, to) })
                    if (b > a) dc.DrawRectangle(new SolidColorBrush(p.Color), null, new Rect(a / 1440.0 * w, 0, (b - a) / 1440.0 * w, bar));
        var line = new Pen((Brush)TryFindResource("Base") ?? Brushes.White, 1);
        for (int h = 1; h < 24; h++) dc.DrawLine(line, new Point(Math.Round(w * h / 24) + 0.5, 0), new Point(Math.Round(w * h / 24) + 0.5, bar));
        dc.Pop();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface((FontFamily)TryFindResource("Din") ?? new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        for (int h = 0; h <= 24; h += 6)
        {
            var t = new FormattedText(h.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 12, (Brush)TryFindResource("Ink3") ?? Brushes.Gray, dpi);
            dc.DrawText(t, new Point(h == 0 ? 0 : h == 24 ? w - t.Width : w * h / 24 - t.Width / 2, bar + 4));
        }
    }
}

/// <summary>
/// Две колонки рядом (доли LeftStar : RightStar или правая шириной RightWidth), на узком месте — одна под другой.
/// Скрытые дети не занимают места: если видим один — он на всю ширину.
/// </summary>
public sealed class ToolsSplit : Panel
{
    public static readonly DependencyProperty LeftStarProperty = Reg(nameof(LeftStar), 1.3);
    public static readonly DependencyProperty RightStarProperty = Reg(nameof(RightStar), 1.0);
    public static readonly DependencyProperty RightWidthProperty = Reg(nameof(RightWidth), double.NaN);
    public static readonly DependencyProperty GapProperty = Reg(nameof(Gap), 16.0);
    public static readonly DependencyProperty BreakpointProperty = Reg(nameof(Breakpoint), 760.0);

    private static DependencyProperty Reg(string name, double v) =>
        DependencyProperty.Register(name, typeof(double), typeof(ToolsSplit), new FrameworkPropertyMetadata(v, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double LeftStar { get => (double)GetValue(LeftStarProperty); set => SetValue(LeftStarProperty, value); }
    public double RightStar { get => (double)GetValue(RightStarProperty); set => SetValue(RightStarProperty, value); }
    public double RightWidth { get => (double)GetValue(RightWidthProperty); set => SetValue(RightWidthProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public double Breakpoint { get => (double)GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }

    private List<UIElement> Shown() => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

    private (double L, double R) Widths(double w)
    {
        if (!double.IsNaN(RightWidth)) return (Math.Max(0, w - Gap - RightWidth), RightWidth);
        double l = (w - Gap) * LeftStar / (LeftStar + RightStar);
        return (Math.Max(0, l), Math.Max(0, w - Gap - l));
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? 900 : available.Width;
        foreach (UIElement c in InternalChildren) if (c.Visibility == Visibility.Collapsed) c.Measure(new Size(0, 0));
        var kids = Shown();
        if (kids.Count == 0) return new Size(0, 0);
        if (kids.Count >= 2 && w >= Breakpoint)
        {
            var (l, r) = Widths(w);
            kids[0].Measure(new Size(l, double.PositiveInfinity));
            kids[1].Measure(new Size(r, double.PositiveInfinity));
            for (int i = 2; i < kids.Count; i++) kids[i].Measure(new Size(w, double.PositiveInfinity));
            double h = Math.Max(kids[0].DesiredSize.Height, kids[1].DesiredSize.Height) + kids.Skip(2).Sum(k => k.DesiredSize.Height);
            return new Size(w, h);
        }
        double sum = 0;
        foreach (var k in kids) { k.Measure(new Size(w, double.PositiveInfinity)); sum += k.DesiredSize.Height; }
        return new Size(w, sum);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = Shown();
        double w = final.Width, y = 0;
        foreach (UIElement c in InternalChildren) if (c.Visibility == Visibility.Collapsed) c.Arrange(new Rect(0, 0, 0, 0));
        if (kids.Count >= 2 && w >= Breakpoint)
        {
            var (l, r) = Widths(w);
            double h = Math.Max(kids[0].DesiredSize.Height, kids[1].DesiredSize.Height);
            kids[0].Arrange(new Rect(0, 0, l, h));
            kids[1].Arrange(new Rect(l + Gap, 0, r, h));
            y = h;
            for (int i = 2; i < kids.Count; i++) { kids[i].Arrange(new Rect(0, y, w, kids[i].DesiredSize.Height)); y += kids[i].DesiredSize.Height; }
            return final;
        }
        foreach (var k in kids) { k.Arrange(new Rect(0, y, w, k.DesiredSize.Height)); y += k.DesiredSize.Height; }
        return final;
    }
}

/// <summary>Сетка плиток: столько колонок, сколько помещается при ширине не меньше MinColumn (не больше MaxColumns); плитки ряда — одной высоты.</summary>
public sealed class TileGrid : Panel
{
    public static readonly DependencyProperty MinColumnProperty = DependencyProperty.Register(nameof(MinColumn), typeof(double), typeof(TileGrid),
        new FrameworkPropertyMetadata(240.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(nameof(MaxColumns), typeof(int), typeof(TileGrid),
        new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(TileGrid),
        new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinColumn { get => (double)GetValue(MinColumnProperty); set => SetValue(MinColumnProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    /// <summary>Зазор между рядами; NaN — как между колонками.</summary>
    public static readonly DependencyProperty RowGapProperty = DependencyProperty.Register(nameof(RowGap), typeof(double), typeof(TileGrid),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double RowGap { get => (double)GetValue(RowGapProperty); set => SetValue(RowGapProperty, value); }
    private double Rg => double.IsNaN(RowGap) ? Gap : RowGap;

    private int Cols(double w) => Math.Clamp((int)Math.Floor((w + Gap) / (MinColumn + Gap)), 1, Math.Max(1, MaxColumns));
    private double ColWidth(double w, int n) => Math.Max(0, (w - Gap * (n - 1)) / n);

    private readonly List<double> rows = new();

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? MinColumn * MaxColumns : available.Width;
        int n = Cols(w);
        double cw = ColWidth(w, n);
        rows.Clear();
        int i = 0;
        double row = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) { c.Measure(new Size(0, 0)); continue; }
            c.Measure(new Size(cw, double.PositiveInfinity));
            row = Math.Max(row, c.DesiredSize.Height);
            if (++i % n == 0) { rows.Add(row); row = 0; }
        }
        if (i % n != 0) rows.Add(row);
        double h = rows.Sum() + Rg * Math.Max(0, rows.Count - 1);
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        int n = Cols(final.Width);
        double cw = ColWidth(final.Width, n), y = 0;
        int i = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) { c.Arrange(new Rect(0, 0, 0, 0)); continue; }
            int r = i / n, col = i % n;
            double rh = r < rows.Count ? rows[r] : c.DesiredSize.Height;
            if (col == 0 && r > 0) y += (r - 1 < rows.Count ? rows[r - 1] : 0) + Rg;
            c.Arrange(new Rect(col * (cw + Gap), y, cw, rh));
            i++;
        }
        return final;
    }
}

/// <summary>Слот памяти, вид сверху: занятый — планка с контактами и ключом-вырезом, свободный — пунктирный контур.</summary>
public sealed class RamStick : FrameworkElement
{
    public static readonly DependencyProperty UsedProperty = DependencyProperty.Register(nameof(Used), typeof(bool), typeof(RamStick),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool Used { get => (bool)GetValue(UsedProperty); set => SetValue(UsedProperty, value); }

    public RamStick() { Height = 26; SnapsToDevicePixels = true; }

    protected override Size MeasureOverride(Size s) => new(0, Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 8) return;
        var strong = ToolsInk.Get(this, "LineStrong");
        var body = new Rect(0.5, 0.5, w - 1, h - 1);
        if (!Used)
        {
            var dash = new Pen(strong, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
            dc.DrawRoundedRectangle(null, dash, body, 3, 3);
            return;
        }
        dc.DrawRoundedRectangle(ToolsInk.Get(this, "Track"), null, body, 3, 3);
        // Контакты-микросхемы: светлые полосы через 16 точек.
        var line = ToolsInk.Get(this, "Line");
        dc.PushClip(new RectangleGeometry(body, 3, 3));
        for (double x = 14; x < w - 1; x += 16) dc.DrawRectangle(line, null, new Rect(Math.Round(x), 1, 2, h - 2));
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(strong, 1), body, 3, 3);
        // Ключ-вырез внизу на 46 % длины.
        double kx = Math.Round(w * 0.46) + 0.5;
        dc.DrawRectangle(ToolsInk.Get(this, "Raised"), null, new Rect(kx, h - 6.5, 6, 6.5));
        var p = new Pen(strong, 1);
        dc.DrawLine(p, new Point(kx, h), new Point(kx, h - 6.5));
        dc.DrawLine(p, new Point(kx, h - 6.5), new Point(kx + 6, h - 6.5));
        dc.DrawLine(p, new Point(kx + 6, h - 6.5), new Point(kx + 6, h));
    }
}

/// <summary>Полоска без подложки (как в «было / стало»): доля Fraction от ширины, цвет — кисть темы BrushKey.</summary>
public sealed class PlainBar : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(nameof(Fraction), typeof(double), typeof(PlainBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BrushKeyProperty = DependencyProperty.Register(nameof(BrushKey), typeof(string), typeof(PlainBar),
        new FrameworkPropertyMetadata("Ink2", FrameworkPropertyMetadataOptions.AffectsRender));

    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public string BrushKey { get => (string)GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }

    public PlainBar() { Height = 7; VerticalAlignment = VerticalAlignment.Center; }

    protected override Size MeasureOverride(Size s) => new(0, Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, f = double.IsNaN(Fraction) ? 0 : Math.Clamp(Fraction, 0, 1);
        if (w <= 0 || f <= 0) return;
        double bw = Math.Max(h, w * f);
        dc.DrawRoundedRectangle(ToolsInk.Get(this, BrushKey ?? "Ink2"), null, new Rect(0, 0, bw, h), h / 2, h / 2);
    }
}

/// <summary>
/// Полоса «из чего складывается»: части по ширине пропорционально ваттам, между ними зазор; измеренное — сплошным цветом,
/// оценка — штриховкой того же цвета.
/// </summary>
public sealed class PartsStack : FrameworkElement
{
    public sealed record Part(double W, Color Color, bool Estimate);
    private List<Part> parts = new();

    public PartsStack() { Height = 26; SnapsToDevicePixels = true; }

    public void SetParts(IEnumerable<Part> list)
    {
        parts = list.Where(p => !double.IsNaN(p.W) && p.W > 0).ToList();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size s) => new(0, Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, sum = parts.Sum(p => p.W);
        if (w < 20) return;
        double r = ToolsInk.Radius(this, "BtnCorner", h / 2);
        var outline = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        dc.DrawGeometry(ToolsInk.Get(this, "Track"), null, outline);
        if (sum <= 0) return;
        const double gap = 2;
        double usable = w - gap * (parts.Count - 1), x = 0;
        dc.PushClip(outline);
        foreach (var p in parts)
        {
            double pw = Math.Max(2, usable * p.W / sum);
            dc.DrawRectangle(p.Estimate ? ToolsInk.Hatch(p.Color) : ToolsInk.Frozen(p.Color), null, new Rect(x, 0, pw, h));
            x += pw + gap;
        }
        dc.Pop();
    }
}

/// <summary>Цветная черта над подписью части (сплошная — измерено или вписано, пунктир — оценка).</summary>
public sealed class SegLine : FrameworkElement
{
    public Color Color { get; set; } = Colors.Gray;
    public bool Dashed { get; set; }

    public SegLine() { Height = 3; }

    protected override Size MeasureOverride(Size s) => new(0, Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w <= 0) return;
        var pen = new Pen(ToolsInk.Frozen(Color), 3);
        if (Dashed) pen.DashStyle = new DashStyle(new double[] { 1.4, 1 }, 0);
        dc.DrawLine(pen, new Point(0, 1.5), new Point(w, 1.5));
    }
}

/// <summary>Короткий график значений (FPS на миниатюре телефона): линия цвета акцента.</summary>
public sealed class Sparkline : FrameworkElement
{
    private double[] values = Array.Empty<double>();

    public Sparkline() { Height = 30; }

    public void SetValues(IEnumerable<double> v) { values = v.Where(x => !double.IsNaN(x)).ToArray(); InvalidateVisual(); }

    protected override Size MeasureOverride(Size s) => new(0, Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0) return;
        if (values.Length < 2)
        {
            dc.DrawLine(new Pen(ToolsInk.Get(this, "Line"), 1) { DashStyle = DashStyles.Dash }, new Point(0, h / 2), new Point(w, h / 2));
            return;
        }
        double min = values.Min(), max = values.Max();
        if (max - min < 1) { max += 0.5; min -= 0.5; }
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            for (int i = 0; i < values.Length; i++)
            {
                var p = new Point(w * i / (values.Length - 1), 2 + (h - 4) * (1 - (values[i] - min) / (max - min)));
                if (i == 0) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
            }
        }
        g.Freeze();
        dc.DrawGeometry(null, new Pen(ToolsInk.Get(this, "Accent"), 1.6) { LineJoin = PenLineJoin.Round }, g);
    }
}

/// <summary>Корпус телефона на миниатюре: скруглённый тёмный корпус с рамкой (экран и вырез камеры — отдельными элементами поверх).</summary>
public sealed class PhoneBody : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40) return;
        // Корпус темнее листа (смесь «Base» и чёрного) — в обеих темах читается как телефон.
        var body = ToolsInk.Frozen(ToolsInk.Mix(ToolsInk.ColorOf(this, "Base"), Colors.Black, 0.45));
        dc.DrawRoundedRectangle(body, new Pen(ToolsInk.Get(this, "LineStrong"), 1), new Rect(0.5, 0.5, w - 1, h - 1), 34, 34);
    }
}

/// <summary>Вырез камеры на экране миниатюры телефона.</summary>
public sealed class PhoneNotch : FrameworkElement
{
    public PhoneNotch() { Width = 64; Height = 16; }

    protected override void OnRender(DrawingContext dc) =>
        dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(0, 0, ActualWidth, ActualHeight), ActualHeight / 2, ActualHeight / 2);
}

/// <summary>
/// Рисунок QR-кода: всегда чёрные модули на белом (иначе камеры телефона код не находят), поле в четыре модуля вокруг.
/// Модуль — целое число точек экрана, поэтому края не размываются.
/// </summary>
public sealed class QrView : FrameworkElement
{
    /// <summary>Точек экрана на модуль (целое число: края не размываются). По умолчанию 4.</summary>
    public int ModuleSize { get; set; } = 4;
    private const int Quiet = 4;
    private static readonly Brush Paper = ToolsInk.Frozen(Colors.White);
    private static readonly Brush Dot = ToolsInk.Frozen(Color.FromRgb(0x11, 0x11, 0x11));
    private bool[,] matrix;

    public QrView()
    {
        SnapsToDevicePixels = true;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    /// <summary>Модули [строка, столбец]; null — кода нет, элемент занимает ноль места.</summary>
    public bool[,] Matrix
    {
        get => matrix;
        set { matrix = value; InvalidateMeasure(); InvalidateVisual(); }
    }

    /// <summary>Сторона рисунка с полем, в точках экрана; 0 — кода нет.</summary>
    public double Side => matrix == null ? 0 : (matrix.GetLength(0) + 2 * Quiet) * ModuleSize;

    protected override Size MeasureOverride(Size availableSize) => new(Side, Side);

    protected override void OnRender(DrawingContext dc)
    {
        if (matrix == null) return;
        int n = matrix.GetLength(0);
        dc.DrawRectangle(Paper, null, new Rect(0, 0, Side, Side));
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                if (!matrix[y, x]) continue;
                int from = x;
                while (x + 1 < n && matrix[y, x + 1]) x++;          // соседние тёмные модули — одним прямоугольником, без швов
                dc.DrawRectangle(Dot, null, new Rect((from + Quiet) * ModuleSize, (y + Quiet) * ModuleSize, (x - from + 1) * ModuleSize, ModuleSize));
            }
    }
}

/// <summary>
/// Строка меню на выбранном языке (плитка «Язык»): первый пункт — акцентом, остальные — серым.
/// Рисуется сама, поэтому перевод интерфейса её не трогает: пункты всегда на языке плитки.
/// </summary>
public sealed class MenuStrip : FrameworkElement
{
    private string[] items = Array.Empty<string>();

    public string[] Items { get => items; set { items = value ?? Array.Empty<string>(); InvalidateVisual(); } }

    public MenuStrip() { Height = 16; ClipToBounds = true; }

    protected override Size MeasureOverride(Size s) => new(0, Height);

    protected override void OnRender(DrawingContext dc)
    {
        var face = new Typeface(TryFindResource("TextFont") as FontFamily ?? new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double x = 0, dip = ToolsInk.Dip(this);
        for (int i = 0; i < items.Length && x < ActualWidth; i++)
        {
            var ft = new FormattedText(items[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 12,
                ToolsInk.Get(this, i == 0 ? "Accent" : "Ink3"), dip);
            dc.DrawText(ft, new Point(x, (ActualHeight - ft.Height) / 2));
            x += ft.WidthIncludingTrailingWhitespace + 12;
        }
    }
}

/// <summary>Круглая отметка выбора: кольцо, выбранная — кольцо и точка акцентом.</summary>
public sealed class RadioDot : FrameworkElement
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(nameof(IsOn), typeof(bool), typeof(RadioDot),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    public RadioDot() { Width = 16; Height = 16; }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = Math.Min(ActualWidth, ActualHeight) / 2 - 0.5;
        dc.DrawEllipse(null, new Pen(ToolsInk.Get(this, IsOn ? "Accent" : "LineStrong"), 1), c, r, r);
        if (IsOn) dc.DrawEllipse(ToolsInk.Get(this, "Accent"), null, c, 4, 4);
    }
}

/// <summary>Контурная пиктограмма 24×24 (видеокарта, процессор, память, диск, галочка, предупреждение), масштаб — по размеру элемента.</summary>
public sealed class ToolIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(ToolIcon),
        new FrameworkPropertyMetadata("gpu", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BrushKeyProperty = DependencyProperty.Register(nameof(BrushKey), typeof(string), typeof(ToolIcon),
        new FrameworkPropertyMetadata("Ink2", FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string BrushKey { get => (string)GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }

    private static readonly Dictionary<string, Geometry> Shapes = new()
    {
        ["gpu"] = Group(new RectangleGeometry(new Rect(2, 6, 20, 12), 2, 2), new EllipseGeometry(new Point(9, 12), 3, 3), Geometry.Parse("M15,10 h4 M15,14 h4")),
        ["cpu"] = Group(new RectangleGeometry(new Rect(6, 6, 12, 12), 1, 1), new RectangleGeometry(new Rect(9.5, 9.5, 5, 5)),
            Geometry.Parse("M9,2 v4 M15,2 v4 M9,18 v4 M15,18 v4 M2,9 h4 M2,15 h4 M18,9 h4 M18,15 h4")),
        ["ram"] = Group(new RectangleGeometry(new Rect(2, 7, 20, 10), 1, 1), Geometry.Parse("M6,10 v4 M10,10 v4 M14,10 v4 M18,10 v4 M5,17 v2 M19,17 v2")),
        ["disk"] = Group(new RectangleGeometry(new Rect(3, 5, 18, 14), 2, 2), Geometry.Parse("M7,15 h0.01 M11,15 h6")),
        ["check"] = Geometry.Parse("M5,12.5 L9.2,16.7 L19,7"),
        ["warn"] = Geometry.Parse("M12,3.5 L21.5,20.5 H2.5 Z M12,10 v4.5 M12,17.5 h0.01"),
    };

    private static Geometry Group(params Geometry[] parts)
    {
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var p in parts) g.Children.Add(p);
        g.Freeze();
        return g;
    }

    public ToolIcon() { Width = 20; Height = 20; }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Shapes.TryGetValue(Kind ?? "", out var g)) return;
        double k = Math.Min(ActualWidth, ActualHeight) / 24;
        if (k <= 0) return;
        var pen = new Pen(ToolsInk.Get(this, BrushKey ?? "Ink2"), 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new ScaleTransform(k, k));
        dc.DrawGeometry(null, pen, g);
        dc.Pop();
    }
}

/// <summary>Мелкие строители разметки для разделов, которые собирают карточки в коде.</summary>
internal static class ToolsUi
{
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Text(string text, string style, double top = 0)
    {
        var t = new TextBlock { Text = text ?? "", Style = Style(style), Margin = new Thickness(0, top, 0, 0) };
        return t;
    }

    /// <summary>Число шрифтом цифр (Din), полужирное.</summary>
    public static TextBlock Num(string text, double size, string brush = "Ink1")
    {
        var t = new TextBlock
        {
            Text = text ?? "", FontFamily = (FontFamily)Application.Current.FindResource("Din"), FontWeight = FontWeights.SemiBold, FontSize = size,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    /// <summary>Пиктограмма в плашке 40×40 (как в карточках макета).</summary>
    public static Border IconBox(string kind, string brush = "Ink2", double size = 40)
    {
        var b = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top,
            Child = new ToolIcon { Kind = kind, BrushKey = brush, Width = size * 0.55, Height = size * 0.55, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.SetResourceReference(Border.BackgroundProperty, "Track");
        return b;
    }

    public static Border Card(UIElement child, bool on = false, Thickness? padding = null)
    {
        var b = new Border { Style = Style(on ? "PkCardOn" : "PkCard"), Child = child };
        if (padding is Thickness p) b.Padding = on ? new Thickness(p.Left - 1, p.Top - 1, p.Right - 1, p.Bottom - 1) : p;
        return b;
    }

    public static void Col(Grid g, params GridLength[] widths)
    {
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
    }

    public static T At<T>(T e, int col, int row = 0) where T : UIElement
    {
        Grid.SetColumn(e, col);
        Grid.SetRow(e, row);
        return e;
    }

    public static readonly GridLength Auto = GridLength.Auto;
    public static GridLength Px(double v) => new(v);
    public static GridLength Star(double v = 1) => new(v, GridUnitType.Star);
}
