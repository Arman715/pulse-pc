using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PulsePC.Panels;

/// <summary>
/// Наглядные части вкладки «Сеть» (и общие с «Диагностикой»): маркер итога, полоска-шкала, схема трассы и график пинга.
/// Всё рисуется в OnRender по данным, цвета — из кистей темы (FindResource), без таймеров.
/// </summary>
internal static class NetDraw
{
    public static Brush B(FrameworkElement e, string key) => (e.TryFindResource(key) as Brush) ?? Brushes.Gray;

    public static FontFamily Font(FrameworkElement e, string key, string fallback) => (e.TryFindResource(key) as FontFamily) ?? new FontFamily(fallback);

    public static FormattedText Text(FrameworkElement e, string s, double size, Brush ink, string fontKey = "Din", FontWeight? weight = null) =>
        new(s ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Font(e, fontKey, fontKey == "Din" ? "Bahnschrift" : "Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, ink, VisualTreeHelper.GetDpi(e).PixelsPerDip);

    public static Brush Fade(Brush b, double opacity)
    {
        var c = (b as SolidColorBrush)?.Color ?? Colors.Gray;
        return new SolidColorBrush(c) { Opacity = opacity };
    }

    public static Pen Pen(Brush b, double w, params double[] dash)
    {
        var p = new Pen(b, w) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Round };
        if (dash.Length > 0) p.DashStyle = new DashStyle(dash, 0);
        return p;
    }

    /// <summary>«Круглая» верхняя граница шкалы: 1, 2, 5, 10, 20, 50, 80, 100…</summary>
    public static double Nice(double max)
    {
        foreach (var c in new[] { 1.0, 2, 5, 10, 20, 50, 80, 100, 150, 200, 300, 500, 1000, 2000 }) if (max <= c * 0.92) return c;
        return 5000;
    }

    public static string Num(double v) => v.ToString(v % 1 != 0 ? "0.#" : "0", L.Culture);
}

/// <summary>Маркер итога 10×10: внимание — треугольник охрой, ошибка — красный квадрат, в норме — зелёная точка, сведения — кольцо.</summary>
public sealed class SevMark : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(Severity), typeof(SevMark),
        new FrameworkPropertyMetadata(Severity.Info, FrameworkPropertyMetadataOptions.AffectsRender));
    public Severity Level { get => (Severity)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    protected override Size MeasureOverride(Size s) => new(10, 10);

    protected override void OnRender(DrawingContext dc)
    {
        switch (Level)
        {
            case Severity.Warn:
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(new Point(5, 0.5), true, true); c.LineTo(new Point(10, 9.5), false, false); c.LineTo(new Point(0, 9.5), false, false); }
                g.Freeze();
                dc.DrawGeometry(NetDraw.B(this, "Warn"), null, g);
                break;
            case Severity.Bad:
                dc.DrawRectangle(NetDraw.B(this, "Bad"), null, new Rect(0, 0, 10, 10));
                break;
            case Severity.Ok:
                dc.DrawEllipse(NetDraw.B(this, "Good"), null, new Point(5, 5), 5, 5);
                break;
            default:
                dc.DrawEllipse(null, NetDraw.Pen(NetDraw.B(this, "Ink3"), 1.5), new Point(5, 5), 4.25, 4.25);
                break;
        }
    }
}

/// <summary>
/// Полоска-шкала со скруглением: доля Value (0..1) кистью Fill; Marker (0..1, &lt;0 — нет) — вертикальная отметка (худшие 10 %);
/// Ticks — тонкие засечки порогов (доли через пробел, например «0.1667 0.6667»).
/// </summary>
public sealed class HBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(HBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(string), typeof(HBar),
        new FrameworkPropertyMetadata("Ink3", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MarkerProperty = DependencyProperty.Register(nameof(Marker), typeof(double), typeof(HBar),
        new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TicksProperty = DependencyProperty.Register(nameof(Ticks), typeof(string), typeof(HBar),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EmptyProperty = DependencyProperty.Register(nameof(Empty), typeof(bool), typeof(HBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>Ключ кисти темы: Ink1, Ink3, Warn, Accent, Good…</summary>
    public string Fill { get => (string)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public double Marker { get => (double)GetValue(MarkerProperty); set => SetValue(MarkerProperty, value); }
    public string Ticks { get => (string)GetValue(TicksProperty); set => SetValue(TicksProperty, value); }
    /// <summary>Значения нет (узел не ответил): только дорожка.</summary>
    public bool Empty { get => (bool)GetValue(EmptyProperty); set => SetValue(EmptyProperty, value); }

    public HBar() { Height = 10; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0 || h <= 0) return;
        dc.DrawRoundedRectangle(NetDraw.B(this, "Track"), null, new Rect(0, 0, w, h), r, r);
        if (!string.IsNullOrWhiteSpace(Ticks))
        {
            var pen = NetDraw.Pen(NetDraw.B(this, "LineStrong"), 1);
            foreach (var part in Ticks.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double t))
                {
                    double x = Math.Round(Math.Clamp(t, 0, 1) * w) + 0.5;
                    dc.DrawLine(pen, new Point(x, -3), new Point(x, h + 3));
                }
        }
        if (!Empty && !double.IsNaN(Value))
        {
            double v = Math.Max(Math.Clamp(Value, 0, 1) * w, 3);
            dc.DrawRoundedRectangle(NetDraw.B(this, Fill), null, new Rect(0, 0, v, h), Math.Min(r, v / 2), r);
        }
        if (Marker >= 0)
        {
            double x = Math.Clamp(Marker, 0, 1) * w;
            dc.DrawRectangle(NetDraw.B(this, "Warn"), null, new Rect(Math.Round(x) - 1, -4, 2, h + 8));
        }
    }
}

/// <summary>Подписи шкалы под полосками: значения в долях ширины (0 — слева, 1 — справа).</summary>
public sealed class ScaleLabels : FrameworkElement
{
    private (double At, string Text)[] labels = Array.Empty<(double, string)>();

    public void Set(IEnumerable<(double At, string Text)> items) { labels = items.ToArray(); InvalidateVisual(); }

    protected override Size MeasureOverride(Size s) => new(0, 14);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w <= 0) return;
        var ink = NetDraw.B(this, "Ink3");
        foreach (var (at, text) in labels)
        {
            var t = NetDraw.Text(this, text, 11, ink, "Din", FontWeights.Medium);
            double x = at * w - t.Width / 2;
            x = Math.Clamp(x, 0, Math.Max(0, w - t.Width));
            dc.DrawText(t, new Point(x, 0));
        }
    }
}

/// <summary>Состояние участка трассы: ещё меряется, в норме, разброс, потери.</summary>
public enum RouteLevel { Wait, Ok, Warn, Bad }

/// <summary>
/// Схема трассы «этот компьютер → роутер → интернет»: узлы-пиктограммы, над участками размерные линии со средним пингом,
/// под ними — состояние. Виновный участок окрашен: охра — разброс, красный — потери; пока замеров нет — пунктир.
/// </summary>
public sealed class NetRoute : FrameworkElement
{
    private string routerVal = "", inetVal = "", routerSub = "", inetSub = "", routerCap = "", inetCap = "", pcCap = "";
    private RouteLevel routerLv = RouteLevel.Wait, inetLv = RouteLevel.Wait;

    public NetRoute() { Height = 150; }

    public void Set(string rVal, string rSub, RouteLevel rLv, string iVal, string iSub, RouteLevel iLv, string rCap, string iCap, string pc)
    {
        if (rVal == routerVal && rSub == routerSub && rLv == routerLv && iVal == inetVal && iSub == inetSub && iLv == inetLv && rCap == routerCap && iCap == inetCap && pc == pcCap) return;
        routerVal = rVal; routerSub = rSub; routerLv = rLv; inetVal = iVal; inetSub = iSub; inetLv = iLv; routerCap = rCap; inetCap = iCap; pcCap = pc;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w < 300) return;
        const double y = 64;
        var ink1 = NetDraw.B(this, "Ink1");
        var ink3 = NetDraw.B(this, "Ink3");
        var track = NetDraw.B(this, "Track");
        var nd = NetDraw.Pen(ink1, 1.5);
        double pcX = 70, rX = Math.Round(w / 2), iX = w - 70;

        // этот компьютер: микросхема
        dc.PushTransform(new TranslateTransform(pcX, y));
        dc.DrawRoundedRectangle(track, nd, new Rect(-24, -24, 48, 48), 4, 4);
        dc.DrawRectangle(null, nd, new Rect(-11, -11, 22, 22));
        foreach (double k in new[] { -14.0, -4, 6, 14 })
        {
            dc.DrawLine(nd, new Point(k, -31), new Point(k, -24)); dc.DrawLine(nd, new Point(k, 24), new Point(k, 31));
            dc.DrawLine(nd, new Point(-31, k), new Point(-24, k)); dc.DrawLine(nd, new Point(24, k), new Point(31, k));
        }
        dc.Pop();
        // роутер: антенны, корпус, огоньки
        dc.PushTransform(new TranslateTransform(rX, y));
        dc.DrawLine(nd, new Point(-44, -6), new Point(-52, -44)); dc.DrawLine(nd, new Point(-16, -6), new Point(-19, -50));
        dc.DrawLine(nd, new Point(16, -6), new Point(19, -50)); dc.DrawLine(nd, new Point(44, -6), new Point(52, -44));
        dc.DrawRoundedRectangle(track, nd, new Rect(-62, -8, 124, 34), 6, 6);
        var good = NetDraw.B(this, "Good");
        dc.DrawEllipse(good, null, new Point(-44, 9), 2.6, 2.6); dc.DrawEllipse(good, null, new Point(-34, 9), 2.6, 2.6);
        dc.DrawLine(nd, new Point(-14, 9), new Point(26, 9));
        dc.Pop();
        // интернет: глобус
        dc.PushTransform(new TranslateTransform(iX, y));
        dc.DrawEllipse(track, nd, new Point(0, 0), 26, 26);
        dc.DrawEllipse(null, nd, new Point(0, 0), 11, 26);
        dc.DrawLine(nd, new Point(-26, 0), new Point(26, 0)); dc.DrawLine(nd, new Point(-22, -13), new Point(22, -13)); dc.DrawLine(nd, new Point(-22, 13), new Point(22, 13));
        dc.Pop();

        void Cap(string s, double x)
        {
            var t = NetDraw.Text(this, s, 13, ink3, "TextFont", FontWeights.Medium);
            double left = Math.Clamp(x - t.Width / 2, 0, Math.Max(0, w - t.Width));
            dc.DrawText(t, new Point(left, y + 58 - t.Height + 3));
        }
        Cap(pcCap, pcX); Cap(routerCap, rX); Cap(inetCap, iX);

        Segment(dc, 118, rX - 80, routerVal, routerSub, routerLv, y);
        Segment(dc, rX + 80, w - 118, inetVal, inetSub, inetLv, y);
    }

    private void Segment(DrawingContext dc, double x1, double x2, string val, string sub, RouteLevel lv, double y)
    {
        if (x2 - x1 < 40) return;
        Brush stroke = lv switch { RouteLevel.Warn => NetDraw.B(this, "Warn"), RouteLevel.Bad => NetDraw.B(this, "Bad"), RouteLevel.Ok => NetDraw.B(this, "LineStrong"), _ => NetDraw.B(this, "Line") };
        Brush valInk = lv switch { RouteLevel.Warn => NetDraw.B(this, "Warn"), RouteLevel.Bad => NetDraw.B(this, "Bad"), RouteLevel.Ok => NetDraw.B(this, "Ink1"), _ => NetDraw.B(this, "Ink2") };
        Brush subInk = lv switch { RouteLevel.Warn => NetDraw.B(this, "Warn"), RouteLevel.Bad => NetDraw.B(this, "Bad"), _ => NetDraw.B(this, "Ink3") };
        Brush dot = lv switch { RouteLevel.Warn => NetDraw.B(this, "Warn"), RouteLevel.Bad => NetDraw.B(this, "Bad"), RouteLevel.Ok => NetDraw.B(this, "Good"), _ => NetDraw.B(this, "Ink3") };
        var pen = lv == RouteLevel.Wait ? NetDraw.Pen(stroke, 1.5, 3.3, 3.3) : NetDraw.Pen(stroke, 1.5);
        var solid = NetDraw.Pen(stroke, 1.5);
        dc.DrawLine(solid, new Point(x1, y - 9), new Point(x1, y + 9));
        dc.DrawLine(solid, new Point(x2, y - 9), new Point(x2, y + 9));
        dc.DrawLine(pen, new Point(x1, y), new Point(x2, y));
        var arrows = new StreamGeometry();
        using (var c = arrows.Open())
        {
            c.BeginFigure(new Point(x1 + 10, y - 5), false, false); c.LineTo(new Point(x1, y), true, true); c.LineTo(new Point(x1 + 10, y + 5), true, true);
            c.BeginFigure(new Point(x2 - 10, y - 5), false, false); c.LineTo(new Point(x2, y), true, true); c.LineTo(new Point(x2 - 10, y + 5), true, true);
        }
        arrows.Freeze();
        dc.DrawGeometry(null, solid, arrows);
        double cx = (x1 + x2) / 2;
        if (!string.IsNullOrEmpty(val))
        {
            var t = NetDraw.Text(this, val, 26, valInk, "Din", FontWeights.SemiBold);
            dc.DrawRectangle(NetDraw.B(this, "Raised"), null, new Rect(cx - t.Width / 2 - 10, y - 40, t.Width + 20, 30));
            dc.DrawText(t, new Point(cx - t.Width / 2, y - 12 - t.Height));
        }
        if (!string.IsNullOrEmpty(sub))
        {
            var s = NetDraw.Text(this, sub, 12.5, subInk, "TextFont", FontWeights.Medium);
            double total = s.Width + 14, left = cx - total / 2;
            dc.DrawEllipse(dot, null, new Point(left + 4, y + 24), 4, 4);
            dc.DrawText(s, new Point(left + 14, y + 24 - s.Height / 2));
        }
    }
}

/// <summary>
/// Живой график пинга за две минуты (60 замеров раз в 2 с, последний справа): линия с заливкой, пунктир среднего,
/// красные отметки потерянных пакетов (NaN), шкала подбирается по данным (роутер — 1 мс, интернет — 80 мс).
/// </summary>
public sealed class PingChart : FrameworkElement
{
    public int Capacity { get; set; } = 60;
    private double[] data = Array.Empty<double>();

    public PingChart() { Height = 150; }

    public void SetLive(double[] values)
    {
        data = values ?? Array.Empty<double>();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 60) return;
        double xL = 40, xR = w - 8, yT = 10, yB = h - 22;
        var ink1 = NetDraw.B(this, "Ink1");
        var ink3 = NetDraw.B(this, "Ink3");
        var line = NetDraw.B(this, "Line");
        var strong = NetDraw.B(this, "LineStrong");
        var bad = NetDraw.B(this, "Bad");
        int n = Math.Min(data.Length, Capacity);
        var vals = data.Skip(data.Length - n).ToArray();
        var ok = vals.Where(v => !double.IsNaN(v)).ToArray();
        double max = NetDraw.Nice(ok.Length > 0 ? Math.Max(ok.Max(), 0.1) : 1);
        double X(int k) => xL + (xR - xL) * (Capacity - n + k) / (Capacity - 1);
        double Y(double v) => yB - (yB - yT) * Math.Min(v, max) / max;

        foreach (double g in new[] { 0, max / 2, max })
        {
            double yy = Math.Round(Y(g)) + 0.5;
            dc.DrawLine(NetDraw.Pen(g == 0 ? strong : line, 1), new Point(xL, yy), new Point(xR, yy));
            var t = NetDraw.Text(this, NetDraw.Num(g), 11, ink3);
            dc.DrawText(t, new Point(xL - 8 - t.Width, yy - t.Height / 2));
        }
        var ms = NetDraw.Text(this, L.Pick("мс", "ms"), 11, ink3);
        dc.DrawText(ms, new Point(xL - 8 - ms.Width, yB + 6));
        dc.DrawText(NetDraw.Text(this, L.T("−2 мин"), 11, ink3), new Point(xL, yB + 6));
        var now = NetDraw.Text(this, L.T("сейчас"), 11, ink3);
        dc.DrawText(now, new Point(xR - now.Width, yB + 6));
        if (n == 0) return;

        // непрерывные участки без потерь: заливка и линия
        var area = NetDraw.Fade(ink1, 0.07);
        var pen = NetDraw.Pen(ink1, 1.75);
        var run = new List<Point>();
        void Flush()
        {
            if (run.Count > 1)
            {
                var a = new StreamGeometry();
                using (var c = a.Open())
                {
                    c.BeginFigure(new Point(run[0].X, yB), true, true);
                    foreach (var p in run) c.LineTo(p, false, true);
                    c.LineTo(new Point(run[^1].X, yB), false, false);
                }
                a.Freeze();
                dc.DrawGeometry(area, null, a);
                var l = new StreamGeometry();
                using (var c = l.Open())
                {
                    c.BeginFigure(run[0], false, false);
                    for (int i = 1; i < run.Count; i++) c.LineTo(run[i], true, true);
                }
                l.Freeze();
                dc.DrawGeometry(null, pen, l);
            }
            else if (run.Count == 1) dc.DrawEllipse(ink1, null, run[0], 1.5, 1.5);
            run.Clear();
        }
        for (int k = 0; k < n; k++)
        {
            if (double.IsNaN(vals[k])) { Flush(); continue; }
            run.Add(new Point(X(k), Y(vals[k])));
        }
        Flush();

        var band = NetDraw.Pen(NetDraw.Fade(bad, 0.3), 1);
        var loss = NetDraw.Pen(bad, 2);
        for (int k = 0; k < n; k++)
        {
            if (!double.IsNaN(vals[k])) continue;
            double x = Math.Round(X(k)) + 0.5;
            dc.DrawLine(band, new Point(x, yT), new Point(x, yB));
            dc.DrawLine(loss, new Point(x, yB - 14), new Point(x, yB));
        }
        if (ok.Length >= 5)
        {
            double avg = ok.Average(), yy = Math.Round(Y(avg)) + 0.5;
            dc.DrawLine(NetDraw.Pen(NetDraw.B(this, "Ink2"), 1, 3, 4), new Point(X(0), yy), new Point(xR, yy));
        }
        int last = Array.FindLastIndex(vals, v => !double.IsNaN(v));
        if (last >= 0) dc.DrawEllipse(ink1, NetDraw.Pen(NetDraw.B(this, "Raised"), 2), new Point(X(last), Y(vals[last])), 3.5, 3.5);
    }
}
