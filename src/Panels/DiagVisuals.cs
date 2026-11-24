using System.Windows;
using System.Windows.Media;

namespace PulsePC.Panels;

/// <summary>
/// Полоса долей «замечания / сведения / в норме» под счётом «Диагностики»: три отрезка с промежутком 3 px.
/// Пока проверки не было — пустая дорожка.
/// </summary>
public sealed class ShareBar : FrameworkElement
{
    private int warn, info, ok;

    public ShareBar() { Height = 8; SnapsToDevicePixels = true; }

    public void Set(int attention, int infos, int oks)
    {
        warn = Math.Max(0, attention); info = Math.Max(0, infos); ok = Math.Max(0, oks);
        InvalidateVisual();
    }

    /// <summary>Цвет отрезка замечаний: красный, если среди них есть серьёзные.</summary>
    public bool Severe { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0) return;
        int total = warn + info + ok;
        if (total == 0) { dc.DrawRoundedRectangle(NetDraw.B(this, "Track"), null, new Rect(0, 0, w, h), r, r); return; }
        var parts = new List<(int N, string Key)> { (warn, Severe ? "Bad" : "Warn"), (info, "Ink3"), (ok, "Good") }.Where(p => p.N > 0).ToList();
        double gap = 3, free = w - gap * (parts.Count - 1), x = 0;
        foreach (var (n, key) in parts)
        {
            double pw = Math.Max(free * n / total, h);
            dc.DrawRoundedRectangle(NetDraw.B(this, key), null, new Rect(x, 0, Math.Min(pw, w - x), h), r, r);
            x += pw + gap;
        }
    }
}

/// <summary>
/// Длительность последних загрузок Windows столбиками (старые слева, последняя — тушью справа) с пунктиром среднего.
/// SetData — тот же вызов, что был у прежнего графика (MainWindow.Insights.ShowBoot).
/// </summary>
public sealed class BootBars : FrameworkElement
{
    public static readonly DependencyProperty CountTextProperty = DependencyProperty.Register(nameof(CountText), typeof(string), typeof(BootBars), new PropertyMetadata(""));
    /// <summary>«12 замеров» — для подписи раздела.</summary>
    public string CountText { get => (string)GetValue(CountTextProperty); set => SetValue(CountTextProperty, value); }

    private double[] boots = Array.Empty<double>();

    public BootBars() { Height = 160; }

    public void SetData(double[] seconds)
    {
        boots = seconds ?? Array.Empty<double>();
        CountText = boots.Length > 0 ? Fmt.Plural(boots.Length, "замер", "замера", "замеров") : "";
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || boots.Length == 0) return;
        double x0 = 28, x1 = w - 4, y0 = 12, y1 = h - 26;
        double top = Math.Max(30, Math.Ceiling(boots.Max() * 1.08 / 30) * 30);
        double Y(double v) => y1 - (y1 - y0) * Math.Min(v, top) / top;
        var ink3 = NetDraw.B(this, "Ink3");
        var gl = NetDraw.Pen(NetDraw.B(this, "Line"), 1);
        foreach (double g in new[] { 0, top / 2, top })
        {
            double yy = Math.Round(Y(g)) + 0.5;
            dc.DrawLine(gl, new Point(x0, yy), new Point(x1, yy));
            var t = NetDraw.Text(this, NetDraw.Num(g), 11, ink3);
            dc.DrawText(t, new Point(x0 - 6 - t.Width, yy - t.Height / 2));
        }
        double bw = (x1 - x0) / boots.Length, pad = Math.Min(3, bw * 0.15);
        var strong = NetDraw.B(this, "LineStrong");
        var ink1 = NetDraw.B(this, "Ink1");
        for (int k = 0; k < boots.Length; k++)
        {
            double y = Y(boots[k]);
            var rect = new Rect(x0 + k * bw + pad, y, Math.Max(1, bw - 2 * pad), Math.Max(1, y1 - y));
            dc.DrawRoundedRectangle(k == boots.Length - 1 ? ink1 : strong, null, rect, 1.5, 1.5);
        }
        double avg = boots.Average(), ya = Math.Round(Y(avg)) + 0.5;
        dc.DrawLine(NetDraw.Pen(NetDraw.B(this, "Ink2"), 1, 3, 4), new Point(x0, ya), new Point(x1, ya));
        var at = NetDraw.Text(this, L.F("среднее {0:0} с", avg), 11, ink3);
        dc.DrawText(at, new Point(x1 - at.Width, ya - 3 - at.Height));
        dc.DrawText(NetDraw.Text(this, L.T("с · старые"), 11, ink3), new Point(x0, h - 15));
        var last = NetDraw.Text(this, L.T("последняя"), 11, ink3);
        dc.DrawText(last, new Point(x1 - last.Width, h - 15));
    }
}

/// <summary>Пунктирная рамка со скруглением карточки стиля — для «что проверяется» и «отметить как просмотренные».</summary>
public sealed class DashFrame : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        double r = TryFindResource("CardCorner") is CornerRadius c ? c.TopLeft : 0;
        dc.DrawRoundedRectangle(null, NetDraw.Pen(NetDraw.B(this, "LineStrong"), 1, 4, 3), new Rect(0.5, 0.5, w - 1, h - 1), r, r);
    }
}
