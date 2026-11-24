using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace PulsePC;

// Наглядные мелочи вкладок «Сессии» и «История» (утверждённый макет a-sessions-history): лёгкие элементы с OnRender,
// цвета — только из кистей темы (FindResource), без таймеров и анимаций.

internal static class SessInk
{
    public static Brush B(FrameworkElement e, string key) => e.TryFindResource(key) as Brush ?? Brushes.Gray;
    public static FontFamily Din(FrameworkElement e) => e.TryFindResource("Din") as FontFamily ?? new FontFamily("Bahnschrift");
    public static FormattedText Text(FrameworkElement e, string s, double size, Brush b, bool semi = true, FontFamily family = null) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(family ?? Din(e), FontStyles.Normal, semi ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(e).PixelsPerDip);
    public static double Radius(FrameworkElement e) => e.TryFindResource("CardCorner") is CornerRadius c ? c.TopLeft : 0;
}

/// <summary>Рамка пунктиром со скруглением карточки стиля: набросок будущего отчёта, строка сети.</summary>
public sealed class DashedFrame : Decorator
{
    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(nameof(Padding), typeof(Thickness), typeof(DashedFrame),
        new FrameworkPropertyMetadata(new Thickness(16), FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty StrokeKeyProperty = DependencyProperty.Register(nameof(StrokeKey), typeof(string), typeof(DashedFrame),
        new FrameworkPropertyMetadata("LineStrong", FrameworkPropertyMetadataOptions.AffectsRender));
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public string StrokeKey { get => (string)GetValue(StrokeKeyProperty); set => SetValue(StrokeKeyProperty, value); }

    protected override Size MeasureOverride(Size c)
    {
        var p = Padding;
        if (Child == null) return new Size(p.Left + p.Right, p.Top + p.Bottom);
        Child.Measure(new Size(Math.Max(0, c.Width - p.Left - p.Right), Math.Max(0, c.Height - p.Top - p.Bottom)));
        return new Size(Child.DesiredSize.Width + p.Left + p.Right, Child.DesiredSize.Height + p.Top + p.Bottom);
    }

    protected override Size ArrangeOverride(Size s)
    {
        var p = Padding;
        Child?.Arrange(new Rect(p.Left, p.Top, Math.Max(0, s.Width - p.Left - p.Right), Math.Max(0, s.Height - p.Top - p.Bottom)));
        return s;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = SessInk.Radius(this);
        if (w < 2 || h < 2) return;
        var pen = new Pen(SessInk.B(this, StrokeKey), 1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
        dc.DrawRoundedRectangle(null, pen, new Rect(0.5, 0.5, w - 1, h - 1), r, r);
    }
}

/// <summary>Разброс FPS одной полосой: «0,1 % — 1 % — среднее» на шкале 0…верх (подбирается по среднему).</summary>
public sealed class FpsLadder : FrameworkElement
{
    private double low01 = double.NaN, low1 = double.NaN, avg = double.NaN;

    public FpsLadder() { Height = 34; SnapsToDevicePixels = true; }

    public void Set(double? low01Fps, double? low1Fps, double? avgFps)
    {
        low01 = low01Fps ?? double.NaN; low1 = low1Fps ?? double.NaN; avg = avgFps ?? double.NaN;
        InvalidateVisual();
    }

    private static double Top(double v)
    {
        foreach (var t in new[] { 60.0, 100, 150, 200, 300, 400, 500, 750, 1000 }) if (v <= t * 0.92) return t;
        return Math.Ceiling(v / 250) * 250;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w <= 0 || !(avg > 0)) return;
        double top = Top(avg), y = 10, h = 6;
        double X(double v) => Math.Round(Math.Clamp(v / top, 0, 1) * w);
        dc.DrawRoundedRectangle(SessInk.B(this, "Track"), null, new Rect(0, y, w, h), 3, 3);
        var acc = SessInk.B(this, "Accent");
        if (low01 > 0)
        {
            var soft = acc.Clone(); soft.Opacity = 0.38;
            dc.DrawRoundedRectangle(soft, null, new Rect(X(low01), y, Math.Max(2, X(avg) - X(low01)), h), 3, 3);
        }
        if (low1 > 0) dc.DrawRoundedRectangle(acc, null, new Rect(X(low1), y, Math.Max(2, X(avg) - X(low1)), h), 3, 3);
        var ink = SessInk.B(this, "Ink1");
        foreach (var v in new[] { low01, low1, avg })
            if (v > 0) dc.DrawRectangle(ink, null, new Rect(X(v) - 1, y - 3, 2, h + 6));
        var ink3 = SessInk.B(this, "Ink3");
        for (int i = 0; i <= 4; i++)
        {
            double v = top * i / 4;
            var t = SessInk.Text(this, i == 4 ? v.ToString("0") + " FPS" : v.ToString("0"), 10.5, ink3, false);
            double x = i == 0 ? 0 : i == 4 ? w - t.Width : X(v) - t.Width / 2;
            dc.DrawText(t, new Point(Math.Round(x), y + h + 4));
        }
    }
}

/// <summary>Полоса доли со скруглением на дорожке темы: Fraction 0..1 кистью Fill (для привязок из шаблонов строк).</summary>
public sealed class FracBar : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(nameof(Fraction), typeof(double), typeof(FracBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(FracBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public FracBar() { Height = 6; SnapsToDevicePixels = true; }

    protected override Size MeasureOverride(Size s) => new(0, double.IsNaN(Height) ? 6 : Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0 || h <= 0) return;
        dc.DrawRoundedRectangle(SessInk.B(this, "Track"), null, new Rect(0, 0, w, h), r, r);
        double f = double.IsNaN(Fraction) ? 0 : Math.Clamp(Fraction, 0, 1);
        if (f > 0) dc.DrawRoundedRectangle(Fill ?? SessInk.B(this, "Ink3"), null, new Rect(0, 0, Math.Max(h, Math.Round(w * f)), h), r, r);
    }
}

/// <summary>Плавность в строке списка сессий: число и короткая шкала (ниже 60 — охрой, у выбранной — акцентом).</summary>
public sealed class SmoothMark : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double?), typeof(SmoothMark),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected), typeof(bool), typeof(SmoothMark),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool Selected { get => (bool)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    protected override Size MeasureOverride(Size s) => Value is double ? new Size(46, 26) : new Size(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        if (Value is not double v) return;
        bool warn = v < 60;
        var t = SessInk.Text(this, v.ToString("0"), 15, SessInk.B(this, warn ? "Warn" : Selected ? "Accent" : "Ink1"));
        dc.DrawText(t, new Point(46 - t.Width, 0));
        dc.DrawRoundedRectangle(SessInk.B(this, "Track"), null, new Rect(0, 20, 46, 3), 1.5, 1.5);
        double f = Math.Clamp(v / 100, 0, 1) * 46;
        dc.DrawRoundedRectangle(SessInk.B(this, warn ? "Warn" : Selected ? "Accent" : "Ink2"), null, new Rect(0, 20, Math.Max(2, f), 3), 1.5, 1.5);
    }
}

/// <summary>Набросок линии будущего графика в пустом отчёте: пунктир, без данных.</summary>
public sealed class GhostWave : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var r = new Random(3);
            for (double x = 0; x <= w; x += 12)
            {
                double y = h * 0.48 + Math.Sin(x / 40) * h * 0.09 + (r.NextDouble() - 0.5) * h * 0.1;
                if (x == 0) c.BeginFigure(new Point(0, y), false, false); else c.LineTo(new Point(x, y), true, true);
            }
        }
        dc.DrawGeometry(null, new Pen(SessInk.B(this, "LineStrong"), 1.5) { DashStyle = new DashStyle(new[] { 2.7, 3.3 }, 0) }, g);
    }
}

/// <summary>Доли видов рывков одной полосой.</summary>
public sealed class StutterStack : FrameworkElement
{
    private List<(double Count, string Key)> parts = new();

    public StutterStack() { Height = 10; }

    public void Set(IEnumerable<(double Count, string Key)> items) { parts = items.Where(p => p.Count > 0).ToList(); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, total = parts.Sum(p => p.Count);
        if (w <= 0 || total <= 0) return;
        double gap = 2, free = w - gap * (parts.Count - 1), x = 0;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), h / 2, h / 2));
        foreach (var (count, key) in parts)
        {
            double pw = Math.Max(2, free * count / total);
            dc.DrawRectangle(SessInk.B(this, key), null, new Rect(Math.Round(x), 0, Math.Max(1, Math.Round(x + pw) - Math.Round(x)), h));
            x += pw + gap;
        }
        dc.Pop();
    }
}

/// <summary>Значок отметки на графиках: свёрнута / пауза — прямоугольник, пинг — кружок, фоновая программа — ромб, сброс драйвера — треугольник.</summary>
public sealed class EventGlyph : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(EventGlyph),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    protected override Size MeasureOverride(Size s) => new(14, 12);

    protected override void OnRender(DrawingContext dc)
    {
        switch (Kind)
        {
            case "minimized" or "pause":
                dc.DrawRectangle(SessInk.B(this, "Track"), new Pen(SessInk.B(this, "Ink3"), 1), new Rect(1.5, 2.5, 11, 8));
                break;
            case "ping":
                dc.DrawEllipse(null, new Pen(SessInk.B(this, "Ink1"), 1.3), new Point(7, 6.5), 4, 4);
                break;
            case "driver":
                var tri = Geometry.Parse("M7,1.5 L12.5,11 L1.5,11 Z");
                dc.DrawGeometry(SessInk.B(this, "Bad"), null, tri);
                break;
            default:
                var dia = Geometry.Parse("M7,1.5 L12,6.5 L7,11.5 L2,6.5 Z");
                dc.DrawGeometry(null, new Pen(SessInk.B(this, "Warn"), 1.3), dia);
                break;
        }
    }
}

/// <summary>Кольцо плавности «лучших условий»: внешняя дуга — лучшая сессия (акцент), внутренняя — эта.</summary>
public sealed class SmoothRing : FrameworkElement
{
    private double best = double.NaN, mine = double.NaN;

    public SmoothRing() { Width = 76; Height = 76; }

    public void Set(double? bestSmooth, double? thisSmooth) { best = bestSmooth ?? double.NaN; mine = thisSmooth ?? double.NaN; InvalidateVisual(); }

    private static void Arc(DrawingContext dc, Brush b, double r, double frac, double width, bool round)
    {
        var c = new Point(38, 38);
        if (frac >= 0.999) { dc.DrawEllipse(null, new Pen(b, width), c, r, r); return; }
        if (frac <= 0) return;
        double a = frac * 2 * Math.PI;
        var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
            ctx.ArcTo(end, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true, false);
        }
        var pen = new Pen(b, width);
        if (round) pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
        dc.DrawGeometry(null, pen, g);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawEllipse(null, new Pen(SessInk.B(this, "Track"), 6), new Point(38, 38), 32, 32);
        if (best > 0) Arc(dc, SessInk.B(this, "Accent"), 32, best / 100, 6, true);
        if (mine > 0) Arc(dc, SessInk.B(this, "LineStrong"), 23, mine / 100, 3, false);
        if (best > 0)
        {
            var t = SessInk.Text(this, best.ToString("0"), 20, SessInk.B(this, "Ink1"));
            dc.DrawText(t, new Point(38 - t.Width / 2, 38 - t.Height / 2));
        }
    }
}

/// <summary>Образец штриховки для пояснения «разрыв линии — программа не была запущена».</summary>
public sealed class HatchSwatch : FrameworkElement
{
    public HatchSwatch() { Width = 22; Height = 12; }

    protected override void OnRender(DrawingContext dc)
    {
        var line = new Pen(SessInk.B(this, "LineStrong"), 1);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, 22, 12)));
        for (double x = -12; x < 22; x += 5) dc.DrawLine(line, new Point(x, 12), new Point(x + 12, 0));
        dc.Pop();
        dc.DrawRectangle(null, new Pen(SessInk.B(this, "Line"), 1), new Rect(0.5, 0.5, 21, 11));
    }
}

/// <summary>Подпись дня над сессиями в списке: «24 НОЯБРЯ».</summary>
public sealed class SessionDayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime t ? t.ToString(L.Pick("d MMMM", "MMMM d"), L.Culture).ToUpper(L.Culture) : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
