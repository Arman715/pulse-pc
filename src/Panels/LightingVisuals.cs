using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Как выглядит эффект подсветки на полоске огней: яркость огонька i из n в момент t (секунды с учётом скорости)
/// и его оттенок (null — выбранный цвет). Только для предпросмотра в разделе «Подсветка» — в устройство не отправляется.
/// </summary>
internal static class LightPreview
{
    private static double Frac(double x) => x - Math.Floor(x);
    private static double Hash(double a, double b) => Frac(Math.Sin(a * 127.1 + b * 311.7) * 43758.5453);

    public static (double B, double? Hue) Led(byte effect, double t, int i, int n)
    {
        switch (effect)
        {
            case 1: return (1, null);                                                                   // статичный
            case 2: return (0.12 + 0.88 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * t / 3)), null);        // дыхание
            case 3: return (Frac(t) < 0.5 ? 1 : 0.05, null);                                           // мигание
            case 4: { double f = Frac(t / 1.4); return ((f < 0.12 || (f > 0.22 && f < 0.34)) ? 1 : 0.05, null); }   // двойное
            case 5: { double k = Math.Floor(t * 12); return (Hash(k, 1) > 0.82 ? 1 : 0.06 + 0.1 * Hash(k, i), null); }  // молния
            case 21: return (0.08 + 0.92 * Math.Exp(-4 * Frac(t / 1.2)), null);                        // пульсация
            case 23: return (0.1 + 0.9 * (0.5 + 0.5 * Math.Sin(2 * Math.PI * ((double)i / n - t / 1.6))), null);   // волна
            case 7: { double p = Frac(t / 1.6) * (n + 4), d = p - i; return (d >= 0 && d < 4 ? 1 - d / 4 : 0.04, null); }   // метеор
            case 27: { double f = Frac(t / 2.2), p = (f < 0.5 ? f * 2 : 2 - f * 2) * (n - 1), d = Math.Abs(p - i); return (d < 2.5 ? 1 - d / 2.5 : 0.05, null); }  // визор
            case 36: { double f = Frac(t / 2.4) * (n + 2); return (i < f ? 1 : 0.05, null); }          // наполнение
            case 19: { double k = Math.Floor(t * 6 + Hash(i, 3) * 6); return (Hash(k, i) > 0.55 ? 1 : 0.15, null); }   // моргание
            case 26: return (1, ((double)i / n * 360 + t * 120) % 360);                                 // радужная волна
            case 22: return (1, t * 60 % 360);                                                          // смена цветов
            case 15: return (1, ((double)i / n * 360 - t * 90 % 360 + 720) % 360);                     // цветное кольцо
            case 17:                                                                                    // двойной метеор
            {
                double p = Frac(t / 1.6) * (n + 3), q = Frac(t / 1.6 + 0.5) * (n + 3);
                double a = Math.Max(p - i >= 0 && p - i < 3 ? 1 - (p - i) / 3 : 0, q - i >= 0 && q - i < 3 ? 1 - (q - i) / 3 : 0);
                return (Math.Max(a, 0.04), (t * 80 + i * 10) % 360);
            }
            case 18: return (0.25 + 0.75 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * t / 2)), (t * 40 + i * 6) % 360);   // энергия
            case 16:                                                                                    // планеты
            {
                double b = 0.05, h = 0;
                for (int k = 0; k < 3; k++)
                {
                    double p = Frac(t / (2 + k) + k / 3.0) * n, d = Math.Min(Math.Abs(p - i), n - Math.Abs(p - i));
                    if (d < 1.2) { b = 1 - d / 1.2; h = k * 120; }
                }
                return (b, (h + t * 20) % 360);
            }
        }
        return (1, null);
    }

    /// <summary>Цвет огонька: выбранный цвет или оттенок радуги, с учётом яркости (тусклый огонёк не гаснет совсем — его видно).</summary>
    public static Color Of(double b, double? hue)
    {
        double k = Math.Clamp(b, 0, 1) * LightClock.Bright;
        var c = hue is double h ? LightingPanel.FromHue(h) : LightClock.Color;
        return Color.FromArgb((byte)(255 * (0.15 + 0.85 * k)), c.R, c.G, c.B);
    }
}

/// <summary>
/// Общие часы предпросмотра подсветки: 20 кадров в секунду, только пока предпросмотр виден, окно впереди и его недавно
/// трогали. Кнопка «Остановить анимацию» главного экрана сюда не относится: предпросмотр — часть настройки, а не украшение.
/// </summary>
internal static class LightClock
{
    public static Color Color = Colors.Red;
    public static double Bright = 1;
    public static double Speed = 1;
    public static double T { get; private set; } = 1.1;
    public static event Action Frame;

    private static readonly HashSet<FrameworkElement> users = new();
    private static DispatcherTimer timer;
    private static long last;
    private static bool hooked;

    public static void Join(FrameworkElement e)
    {
        users.Add(e);
        if (!hooked) { hooked = true; Motion.Changed += Update; }
        Update();
    }

    public static void Leave(FrameworkElement e) { users.Remove(e); Update(); }

    public static void Update()
    {
        bool run = Motion.On && !Motion.Idle && users.Any(u => u.IsVisible);
        if (run && timer == null)
        {
            last = Environment.TickCount64;
            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                long now = Environment.TickCount64;
                T += (now - last) / 1000.0 * Speed;
                last = now;
                Frame?.Invoke();
            };
            timer.Start();
        }
        else if (!run && timer != null) { timer.Stop(); timer = null; }
    }

    /// <summary>Выбор в разделе поменялся — перерисовать неподвижный кадр сразу.</summary>
    public static void Changed() => Frame?.Invoke();
}

/// <summary>Элемент, который перерисовывается по часам предпросмотра.</summary>
internal abstract class LightVisual : FrameworkElement
{
    protected LightVisual()
    {
        Loaded += (_, _) => { LightClock.Frame -= OnFrame; LightClock.Frame += OnFrame; LightClock.Join(this); OnFrame(); };
        Unloaded += (_, _) => { LightClock.Frame -= OnFrame; LightClock.Leave(this); };
        IsVisibleChanged += (_, _) => { LightClock.Update(); OnFrame(); };
    }

    protected virtual void OnFrame() => InvalidateVisual();
}

/// <summary>Полоска из 10 огней на плитке эффекта: показывает сам эффект.</summary>
internal sealed class LedStrip : LightVisual
{
    public byte Fx { get; set; } = 1;
    private const int N = 10;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4) return;
        var track = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)); track.Freeze();
        dc.DrawRoundedRectangle(track, null, new Rect(0, 0, w, h), h / 2, h / 2);
        double step = (w - h) / N, r = Math.Min(step * 0.34, h * 0.28);
        for (int i = 0; i < N; i++)
        {
            var (b, hue) = LightPreview.Led(Fx, LightClock.T, i, N);
            var c = LightPreview.Of(b, hue);
            var center = new Point(h / 2 + step * (i + 0.5), h / 2);
            if (b > 0.6)
            {
                var glow = new RadialGradientBrush(Color.FromArgb((byte)(c.A * 0.55), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
                glow.Freeze();
                dc.DrawEllipse(glow, null, center, r * 2.2, r * 2.2);
            }
            var core = new SolidColorBrush(c); core.Freeze();
            dc.DrawEllipse(core, null, center, r, r);
        }
    }
}

/// <summary>
/// Стенд предпросмотра: 3D-сцена (LightScene), в которой выбранный эффект светит на детали, стену и стол. Светится только то, чем
/// программа управляет и что не выключено переключателем «менять»: плата с вентиляторами и лентами, мышь, гарнитура.
/// Кадр собирается в фоне; одинаковый кадр второй раз не собирается.
/// </summary>
internal sealed class LightStage : LightVisual
{
    public byte Fx { get; set; } = 1;
    public bool BoardOn { get; set; }
    public bool MouseOn { get; set; }
    public bool HeadsetOn { get; set; }

    private WriteableBitmap bmp;
    private byte[] buf;
    private bool busy, again, failed;
    private (double R, double G, double B)[] shown;

    public LightStage()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { Tick(); return; }
            // Ушли из раздела: картинка остаётся, тяжёлые слои — нет.
            if (busy) leave = true; else Free();
        };
    }

    private bool leave;

    private void Free()
    {
        leave = false;
        if (IsVisible) return;
        LightScene.Unload();
        buf = null;
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? LightScene.W : available.Width;
        return new Size(w, w * LightScene.H / LightScene.W);
    }

    private (double R, double G, double B)[] Lights()
    {
        var l = new (double R, double G, double B)[LightScene.Count];
        static Color Hue(double? h) => h is double v ? LightingPanel.FromHue(v) : LightClock.Color;
        if (BoardOn)
            for (int i = 0; i < LightScene.Rings; i++)
            {
                var (b, h) = LightPreview.Led(Fx, LightClock.T, i, LightScene.Rings);
                l[i] = LightScene.Linear(Hue(h), b * LightClock.Bright);
            }
        var (eb, eh) = LightPreview.Led(Fx, LightClock.T, 0, 1);
        // Мышь держит только цвет (у радужных эффектов меняет его по кругу) и светит в полную силу; у гарнитуры один огонь.
        if (MouseOn) l[LightScene.Mouse] = LightScene.Linear(Hue(eh), 1);
        if (HeadsetOn) l[LightScene.Headset] = LightScene.Linear(Hue(eh), eb * LightClock.Bright);
        return l;
    }

    protected override void OnFrame() => Tick();

    private void Tick()
    {
        // Первый кадр — сразу, дальше — только пока сцена на экране.
        if (failed || shown != null && !IsVisible) return;
        if (busy) { again = true; return; }
        var light = Lights();
        if (shown != null && light.AsSpan().SequenceEqual(shown)) return;
        busy = true;
        buf ??= new byte[LightScene.W * LightScene.H * 4];
        var frame = buf;
        Task.Run(() =>
        {
            bool ok = false;
            try { LightScene.Load(); LightScene.Render(light, frame); ok = true; }
            catch (Exception ex) { Log.Error("сцена подсветки", ex); }
            Dispatcher.BeginInvoke(() =>
            {
                busy = false;
                if (leave) { Free(); if (!IsVisible) { again = false; return; } }
                if (!ok) { failed = true; InvalidateVisual(); return; }
                bmp ??= new WriteableBitmap(LightScene.W, LightScene.H, 96, 96, PixelFormats.Bgr32, null);
                bmp.WritePixels(new Int32Rect(0, 0, LightScene.W, LightScene.H), frame, LightScene.W * 4, 0);
                bool first = shown == null;
                shown = light;
                if (first) InvalidateVisual();
                if (again) { again = false; Tick(); }
            }, DispatcherPriority.Render);
        });
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(0, 0, ActualWidth, ActualHeight);
        double r = TryFindResource("CardCorner") is CornerRadius c ? c.TopLeft : 0;
        dc.PushClip(new RectangleGeometry(rect, r, r));
        dc.DrawRectangle(Brushes.Black, null, rect);
        if (bmp != null) dc.DrawImage(bmp, rect);
        else Tick();
        dc.Pop();
    }
}

/// <summary>Круг оттенков: щелчок или протяжка по кольцу выбирает чистый оттенок; в середине — выбранный цвет со свечением.</summary>
internal sealed class HueRing : FrameworkElement
{
    public event Action<double> HuePicked;
    private Color color = Colors.Red;
    private static Drawing ring;

    public Color Color { get => color; set { color = value; InvalidateVisual(); } }

    public HueRing()
    {
        Width = 168; Height = 168;
        Cursor = Cursors.Cross;
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); Pick(e.GetPosition(this)); };
        MouseMove += (_, e) => { if (IsMouseCaptured) Pick(e.GetPosition(this)); };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
    }

    private void Pick(Point p)
    {
        double h = Math.Atan2(p.Y - 84, p.X - 84) * 180 / Math.PI;
        HuePicked?.Invoke((h + 360) % 360);
    }

    private static Drawing Ring()
    {
        if (ring != null) return ring;
        var g = new DrawingGroup();
        const int seg = 120;
        for (int i = 0; i < seg; i++)
        {
            double a0 = i * 360.0 / seg - 0.6, a1 = (i + 1) * 360.0 / seg + 0.6;
            Point P(double a, double r) => new(84 + Math.Cos(a * Math.PI / 180) * r, 84 + Math.Sin(a * Math.PI / 180) * r);
            var f = new PathFigure { StartPoint = P(a0, 84), IsClosed = true };
            f.Segments.Add(new ArcSegment(P(a1, 84), new Size(84, 84), 0, false, SweepDirection.Clockwise, true));
            f.Segments.Add(new LineSegment(P(a1, 62), true));
            f.Segments.Add(new ArcSegment(P(a0, 62), new Size(62, 62), 0, false, SweepDirection.Counterclockwise, true));
            var br = new SolidColorBrush(LightingPanel.FromHue(i * 360.0 / seg + 1.5));
            br.Freeze();
            g.Children.Add(new GeometryDrawing(br, null, new PathGeometry(new[] { f })));
        }
        g.Freeze();
        return ring = g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawDrawing(Ring());
        var glow = new RadialGradientBrush(Color.FromArgb(150, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B));
        glow.Freeze();
        dc.DrawEllipse(glow, null, new Point(84, 84), 52, 52);
        var disc = new SolidColorBrush(color); disc.Freeze();
        dc.DrawEllipse(disc, null, new Point(84, 84), 38, 38);
        // ручка — на оттенке выбранного цвета
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0, mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
        if (d > 0.05)
        {
            double h = mx == r ? (g - b) / d % 6 : mx == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h = (h * 60 + 360) % 360;
            var p = new Point(84 + Math.Cos(h * Math.PI / 180) * 73, 84 + Math.Sin(h * Math.PI / 180) * 73);
            var knobPen = new Pen(Brushes.White, 3); knobPen.Freeze();
            var shadow = new Pen(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), 1); shadow.Freeze();
            dc.DrawEllipse(disc, knobPen, p, 7, 7);
            dc.DrawEllipse(null, shadow, p, 9, 9);
        }
    }
}
