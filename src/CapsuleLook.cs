using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PulsePC.Services;
using PulsePC.Styles;
using Path = System.Windows.Shapes.Path;

namespace PulsePC;

/// <summary>
/// Свой вид капсулы (30.11.2026, по одобренному макету): всегда тёмная, цвета — из тёмной палитры выбранного стиля
/// (Аркада, Сакура, Вулкан, Орбита) или программы. Скругления, плитки, круглые кнопки, свои переключатели и ползунки —
/// обычные кнопки и флажки программы в капсуле выглядели дёшево. Стиль кнопок программы сюда не попадает (пустой Style).
/// </summary>
internal sealed class Look
{
    public readonly Color Base, Raised, Line, Ink1, Ink2, Ink3, Accent, Warn, Bad, Good;
    public readonly Brush BaseB, CardB, TileB, TileHoverB, StrokeB, TrackB, Ink1B, Ink2B, Ink3B, AccentB, AccentSoftB, WarnB, WarnSoftB, BadB, GoodB;
    public readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI"), Display = new("Segoe UI Variable Display, Segoe UI"), Num = new("Bahnschrift, Segoe UI");

    public Look(AppSettings s)
    {
        var style = StyleCatalog.Get(s?.Get(Theme.StyleKey) ?? "");
        Color C(string key) => style != null ? StyleCatalog.ColorOf(style, true, key.ToLowerInvariant(), Theme.DarkColorOf(key)) : Theme.DarkColorOf(key);
        Base = C("Base"); Raised = C("Raised"); Line = C("Line"); Ink1 = C("Ink1"); Ink2 = C("Ink2"); Ink3 = C("Ink3");
        Accent = C("Accent"); Warn = C("Warn"); Bad = C("Bad"); Good = C("Good");
        BaseB = F(Color.FromArgb(246, Base.R, Base.G, Base.B));
        CardB = F(Color.FromArgb(255, Base.R, Base.G, Base.B));                                      // карточка — полностью непрозрачная (BaseB у язычка слегка просвечивает)
        TileB = F(Color.FromArgb(14, 255, 255, 255));
        TileHoverB = F(Color.FromArgb(28, 255, 255, 255));
        StrokeB = F(Color.FromArgb(24, 255, 255, 255));
        TrackB = F(Color.FromArgb(50, 255, 255, 255));        // дорожка колец и полос
        Ink1B = F(Ink1); Ink2B = F(Ink2); Ink3B = F(Ink3); AccentB = F(Accent); WarnB = F(Warn); BadB = F(Bad); GoodB = F(Good);
        AccentSoftB = F(Color.FromArgb(46, Accent.R, Accent.G, Accent.B));
        WarnSoftB = F(Color.FromArgb(46, Warn.R, Warn.G, Warn.B));
    }

    private static Brush F(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    // ================================================================== текст
    public TextBlock Text(string s, double size = 13, Brush ink = null, FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = s ?? "", FontSize = size, Foreground = ink ?? Ink1B, FontFamily = Font, FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TextOptions.SetTextFormattingMode(t, TextFormattingMode.Display);
        return t;
    }

    public TextBlock Number(string s, double size) { var t = Text(s, size, Ink1B, FontWeights.SemiBold); t.FontFamily = Num; return t; }

    /// <summary>Подпись плитки: маленькие буквы разрядкой, приглушённо.</summary>
    public TextBlock Label(string s) { var t = Text(s.ToUpper(L.Culture), 11, Ink3B, FontWeights.SemiBold); t.Margin = new Thickness(0, 0, 0, 12); return t; }

    // ================================================================== плитки и кнопки
    public Border Tile(UIElement child, Thickness? pad = null) =>
        new() { Child = child, Background = TileB, CornerRadius = new CornerRadius(16), Padding = pad ?? new Thickness(16, 14, 16, 16) };

    public Border Section(string title, UIElement content)
    {
        var col = new StackPanel();
        col.Children.Add(Label(title));
        col.Children.Add(content);
        return Tile(col);
    }

    private static Style plain;

    /// <summary>Кнопка без оформления программы: всё рисует лицо (face). Наведение подсвечивает, нажатие чуть сжимает.</summary>
    public Button Press(FrameworkElement face, Action click, string name, Brush normal, Brush hover)
    {
        if (plain == null)
        {
            var border = new FrameworkElementFactory(typeof(ContentPresenter));
            plain = new Style(typeof(Button));
            plain.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = border }));
            plain.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            plain.Seal();
        }
        var b = new Button { Content = face, Style = plain, Cursor = Cursors.Hand, ToolTip = name, RenderTransformOrigin = new Point(0.5, 0.5) };
        var scale = new ScaleTransform(1, 1);
        b.RenderTransform = scale;
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        if (face is Border f && normal != null) f.Background = normal;
        b.MouseEnter += (_, _) => { if (face is Border fb && hover != null) fb.Background = hover; };
        b.MouseLeave += (_, _) => { if (face is Border fb && normal != null) fb.Background = normal; Squeeze(scale, 1); };
        b.PreviewMouseLeftButtonDown += (_, _) => Squeeze(scale, 0.96);
        b.PreviewMouseLeftButtonUp += (_, _) => Squeeze(scale, 1);
        b.Click += (_, _) => { try { click(); } catch (Exception ex) { Log.Error("капсула: " + name, ex); } };
        return b;
    }

    private static void Squeeze(ScaleTransform s, double to)
    {
        var a = Anim(s.ScaleX, to, 120);
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>Кнопка с надписью: скруглённая, плитка или акцент.</summary>
    public Button Pill(string text, Action click, bool accent = false, double height = 34, double fontSize = 13)
    {
        var t = Text(text, fontSize, accent ? F(OnAccent()) : Ink1B, FontWeights.SemiBold);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        var face = new Border { Child = t, Height = height, CornerRadius = new CornerRadius(height / 2), Padding = new Thickness(16, 0, 16, 0) };
        return Press(face, click, text, accent ? AccentB : TileHoverB, accent ? F(Lighter(Accent)) : F(Color.FromArgb(44, 255, 255, 255)));
    }

    /// <summary>Круглая кнопка со значком (контур, или заливка — для треугольников плеера).</summary>
    public Button Round(string geometry, string name, Action click, double size = 36, bool filled = false, bool accent = false)
    {
        var p = new Path { Data = Geometry.Parse(geometry), Width = size * 0.42, Height = size * 0.42, Stretch = Stretch.Uniform, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var ink = accent ? F(OnAccent()) : Ink1B;
        p.Stroke = ink;
        if (filled) p.Fill = ink;
        var face = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Child = p };
        return Press(face, click, name, accent ? AccentB : Brushes.Transparent, accent ? F(Lighter(Accent)) : TileHoverB);
    }

    public Path Icon(string geometry, double size, Brush stroke)
    {
        var p = new Path { Data = Geometry.Parse(geometry), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = 1.6, Stroke = stroke, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        return p;
    }

    /// <summary>Переключатель-«таблетка» с плавно съезжающим кругом.</summary>
    public FrameworkElement Switch(bool on, Action<bool> changed, string name)
    {
        bool state = on;
        var knobMove = new TranslateTransform(on ? 16 : 0, 0);
        var knob = new Ellipse { Width = 16, Height = 16, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 0, 0), RenderTransform = knobMove };
        var track = new Border { Width = 38, Height = 22, CornerRadius = new CornerRadius(11), Child = knob, Background = on ? AccentB : F(Color.FromArgb(60, 255, 255, 255)) };
        var b = Press(track, () => { }, name, null, null);
        b.Click += (_, _) =>
        {
            state = !state;
            knobMove.BeginAnimation(TranslateTransform.XProperty, Anim(knobMove.X, state ? 16 : 0, 160));
            track.Background = state ? AccentB : F(Color.FromArgb(60, 255, 255, 255));
            try { changed(state); } catch (Exception ex) { Log.Error("капсула: " + name, ex); }
        };
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>Свой ползунок: тонкая дорожка, заливка акцентом, круглая ручка. Значение 0…100 уходит после отпускания и при перетаскивании раз в 80 мс.</summary>
    public FrameworkElement Slider(int value, Action<int> set, string name)
    {
        var g = new Grid { Height = 22, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = F(Color.FromArgb(50, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
        var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = AccentB, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        var knob = new Ellipse { Width = 14, Height = 14, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(track); g.Children.Add(fill); g.Children.Add(knob);
        int v = Math.Clamp(value, 0, 100);
        DateTime sent = DateTime.MinValue;
        int pending = -1; bool sending = false;
        // Значения уходят по одному и по порядку; во время отправки копится только последнее — громкость не «откатится».
        void Send(int x)
        {
            lock (g) { pending = x; if (sending) return; sending = true; }
            Task.Run(() =>
            {
                while (true)
                {
                    int now;
                    lock (g) { now = pending; pending = -1; if (now < 0) { sending = false; return; } }
                    try { set(now); } catch { }
                }
            });
        }
        void Draw() { double w = Math.Max(0, g.ActualWidth - 14); fill.Width = 7 + w * v / 100; knob.Margin = new Thickness(w * v / 100, 0, 0, 0); }
        void At(Point p, bool final)
        {
            double w = Math.Max(1, g.ActualWidth - 14);
            v = (int)Math.Round(Math.Clamp((p.X - 7) / w, 0, 1) * 100);
            Draw();
            if (final || DateTime.Now - sent > TimeSpan.FromMilliseconds(80)) { sent = DateTime.Now; Send(v); }
        }
        g.SizeChanged += (_, _) => Draw();
        g.MouseLeftButtonDown += (_, e) => { g.CaptureMouse(); At(e.GetPosition(g), false); e.Handled = true; };
        g.MouseMove += (_, e) => { if (g.IsMouseCaptured) At(e.GetPosition(g), false); };
        g.MouseLeftButtonUp += (_, e) => { if (g.IsMouseCaptured) { g.ReleaseMouseCapture(); At(e.GetPosition(g), true); } };
        System.Windows.Automation.AutomationProperties.SetName(g, name);
        return g;
    }

    /// <summary>Строка-выбор (устройство вывода, схема питания): точка акцента у выбранной, подсветка при наведении.</summary>
    public Button Choice(string text, bool on, Func<string> act, Action<Button> picked)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Fill = on ? AccentB : Brushes.Transparent, Stroke = on ? AccentB : Ink3B, StrokeThickness = 1.2, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);
        row.Children.Add(Text(text, 13, on ? Ink1B : Ink2B, on ? FontWeights.SemiBold : FontWeights.Normal));
        var face = new Border { Child = row, Height = 34, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 0, 10, 0) };
        Button b = null;
        b = Press(face, () =>
        {
            string err = act();
            if (err != null) { b.ToolTip = err; return; }
            picked(b);
        }, text, on ? TileB : Brushes.Transparent, TileHoverB);
        b.Tag = (dot, row);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    /// <summary>Отметить выбранную строку в списке выбора.</summary>
    public void Mark(Panel list, Button chosen)
    {
        foreach (var b in list.Children.OfType<Button>())
        {
            if (b.Tag is not (Ellipse dot, DockPanel row)) continue;
            bool on = b == chosen;
            dot.Fill = on ? AccentB : Brushes.Transparent; dot.Stroke = on ? AccentB : Ink3B;
            if (row.Children.Count > 1 && row.Children[1] is TextBlock t) { t.Foreground = on ? Ink1B : Ink2B; t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
            if (b.Content is Border f) f.Background = on ? TileB : Brushes.Transparent;
        }
    }

    public FrameworkElement Bar(double frac, double width, double height = 4, Brush fillBrush = null)
    {
        var g = new Grid { Width = width, Height = height, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = F(Color.FromArgb(50, 255, 255, 255)) });
        g.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = fillBrush ?? AccentB, HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(height, width * Math.Clamp(frac, 0, 1)) });
        return g;
    }

    /// <summary>Кольцо долгого дела: доля акцентом, NaN — четверть (идёт, сколько осталось — неизвестно).</summary>
    public FrameworkElement Ring(double frac, double size) => Arc(double.IsNaN(frac) ? 0.25 : frac, size, 3, AccentB);

    /// <summary>Кольцо доли frac цветом color (заряд, загрузка). От 30 px — с числом в центре: процентами или своим текстом center.</summary>
    public FrameworkElement Ring(double frac, double size, Brush color, string center = null, double numSize = 0)
    {
        double f = double.IsNaN(frac) ? 0 : Math.Clamp(frac, 0, 1);
        var g = Arc(f, size, size < 30 ? Math.Max(2.5, size * 0.17) : Math.Max(3.5, size * 0.09), color ?? AccentB);
        if (size >= 30)
        {
            var t = Number(center ?? L.F("{0:0}%", f * 100), numSize > 0 ? numSize : Math.Round(size * 0.24));
            t.HorizontalAlignment = HorizontalAlignment.Center; t.TextTrimming = TextTrimming.None;
            g.Children.Add(t);
        }
        return g;
    }

    private Grid Arc(double frac, double size, double thick, Brush color)
    {
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Ellipse { StrokeThickness = thick, Stroke = TrackB });
        if (frac >= 0.999) { g.Children.Add(new Ellipse { StrokeThickness = thick, Stroke = color }); return g; }
        if (frac <= 0) return g;
        double f = Math.Max(frac, 0.001);
        double r = (size - thick) / 2, c = size / 2, a = f * 2 * Math.PI;
        var fig = new PathFigure { StartPoint = new Point(c, c - r) };
        fig.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, f > 0.5, SweepDirection.Clockwise, true));
        g.Children.Add(new Path { Data = new PathGeometry(new[] { fig }), StrokeThickness = thick, Stroke = color, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        return g;
    }

    /// <summary>Полоса места (диски, «перед игрой»): высота 6, скругление; width = NaN — во всю ширину ячейки.</summary>
    public FrameworkElement Bar(double frac, double width, Brush color)
    {
        const double h = 6;
        double f = double.IsNaN(frac) ? 0 : Math.Clamp(frac, 0, 1);
        var g = new Grid { Height = h, VerticalAlignment = VerticalAlignment.Center };
        if (!double.IsNaN(width)) g.Width = width;
        g.Children.Add(new Border { CornerRadius = new CornerRadius(h / 2), Background = TrackB });
        var fill = new Border { CornerRadius = new CornerRadius(h / 2), Background = color ?? AccentB, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        g.Children.Add(fill);
        g.SizeChanged += (_, e) => fill.Width = f <= 0 ? 0 : Math.Max(h, e.NewSize.Width * f);
        return g;
    }

    /// <summary>График за последнее время: линия цветом color и заливка под ней (15 %). Меньше двух точек — пусто.</summary>
    public FrameworkElement Spark(double[] values, double w, double h, Brush color)
    {
        var g = new Grid { Width = w, Height = h, VerticalAlignment = VerticalAlignment.Center };
        var v = (values ?? Array.Empty<double>()).Where(x => !double.IsNaN(x) && !double.IsInfinity(x)).ToArray();
        if (v.Length < 2) return g;
        double lo = v.Min(), hi = v.Max(), span = Math.Max(hi - lo, Math.Max(Math.Abs(hi) * 0.2, 1));
        lo = (hi + lo) / 2 - span / 2;
        const double pad = 2;
        Point P(int i) => new(i * w / (v.Length - 1), pad + (h - 2 * pad) * (1 - (v[i] - lo) / span));
        var line = new PathFigure { StartPoint = P(0) };
        var area = new PathFigure { StartPoint = new Point(0, h), IsClosed = true };
        area.Segments.Add(new LineSegment(P(0), false));
        for (int i = 1; i < v.Length; i++) { line.Segments.Add(new LineSegment(P(i), true)); area.Segments.Add(new LineSegment(P(i), false)); }
        area.Segments.Add(new LineSegment(new Point(w, h), false));
        var c = color ?? AccentB;
        var soft = c.Clone(); soft.Opacity = 0.15; soft.Freeze();
        g.Children.Add(new Path { Data = new PathGeometry(new[] { area }), Fill = soft });
        g.Children.Add(new Path { Data = new PathGeometry(new[] { line }), Stroke = c, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        return g;
    }

    /// <summary>
    /// Плитка быстрого действия: значок, подпись и строка состояния; включённое — подсветка акцентом
    /// (warn — предупреждающим цветом: «Тишина», отложенное выключение).
    /// </summary>
    public Button ActionTile(string geom, string title, string state, bool on, Action click, bool warn = false)
    {
        var tint = warn ? WarnB : AccentB;
        var soft = warn ? F(Color.FromArgb(46, Warn.R, Warn.G, Warn.B)) : AccentSoftB;
        var strong = warn ? F(Color.FromArgb(70, Warn.R, Warn.G, Warn.B)) : F(Color.FromArgb(70, Accent.R, Accent.G, Accent.B));
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = Icon(geom, 20, on ? tint : Ink2B);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        col.Children.Add(icon);
        var t = Text(title, 12, Ink1B, on ? FontWeights.SemiBold : FontWeights.Normal);
        t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 7, 0, 0);
        col.Children.Add(t);
        if (!string.IsNullOrEmpty(state))
        {
            var s = Text(state, 11, on ? tint : Ink3B);
            s.HorizontalAlignment = HorizontalAlignment.Center; s.Margin = new Thickness(0, 1, 0, 0);
            col.Children.Add(s);
        }
        var face = new Border { Child = col, Height = 80, CornerRadius = new CornerRadius(14), Padding = new Thickness(6, 0, 6, 0) };
        var b = Press(face, click, string.IsNullOrEmpty(state) ? title : title + " · " + state, on ? soft : TileB, on ? strong : TileHoverB);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    /// <summary>
    /// Полоса вкладок: пилюли, открытая — светлая с тёмным текстом (как в макете), остальные — плитки; число у вкладки —
    /// акцентный кружок. Щелчок по закрытой вкладке — pick(id).
    /// </summary>
    /// <summary>Память полосы вкладок между пересборками: подложка выделения (откуда ехать) и прежняя выбранная вкладка.</summary>
    public sealed class StripMemo { public Border Pill; public string Id; }

    /// <summary>
    /// Полоса вкладок. Выделение — одна подложка-«пилюля» под выбранной вкладкой: при смене вкладки она плавно (~220 мс) переезжает
    /// с прежнего места (позиция и ширина), цвет подписей перетекает следом. Полоса пересобирается при каждом выборе: откуда ехать,
    /// берётся из <paramref name="memo"/> (текущее, в том числе недоанимированное, положение прежней подложки).
    /// </summary>
    public FrameworkElement TabStrip(IEnumerable<(string Id, string Title, int Badge)> tabs, string current, Action<string> pick, StripMemo memo = null)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, -6) };
        var pill = new Border { Height = 34, CornerRadius = new CornerRadius(17), Background = Ink1B, Tag = "tabpill", Opacity = 0, HorizontalAlignment = HorizontalAlignment.Left };
        var canvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(pill);
        var grid = new Grid();
        grid.Children.Add(canvas);
        grid.Children.Add(row);

        string prevId = memo?.Id;
        bool animate = Speed > 0 && memo?.Pill != null && prevId != null && prevId != current;
        Button selected = null; Border selFace = null;
        foreach (var (id, title, badge) in tabs)
        {
            bool on = id == current;
            var r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var label = Text(title, 13.5, on ? F(Base) : Ink2B, on ? FontWeights.SemiBold : FontWeights.Normal);
            // Подпись переходит между цветами вместе с подложкой: новая выбранная темнеет, прежняя светлеет.
            if (animate && (on || id == prevId) && Ink2B is SolidColorBrush ink)
            {
                var from = on ? ink.Color : Base; var to = on ? Base : ink.Color;
                var brush = new SolidColorBrush(from);
                label.Foreground = brush;
                brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(from, to, TimeSpan.FromMilliseconds(220 * Speed)) { EasingFunction = Smooth });
            }
            r.Children.Add(label);
            if (badge > 0)
            {
                var n = Number(badge > 99 ? "99+" : badge.ToString(), 11); n.Foreground = F(OnAccent());
                n.HorizontalAlignment = HorizontalAlignment.Center; n.TextTrimming = TextTrimming.None;
                r.Children.Add(new Border { Child = n, Background = AccentB, CornerRadius = new CornerRadius(9), MinWidth = 18, Height = 18, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(8, 0, 0, 0) });
            }
            var face = new Border { Child = r, Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(16, 0, 16, 0) };
            var b = Press(face, () => { if (!on) pick(id); }, badge > 0 ? title + " · " + badge : title, on ? Brushes.Transparent : TileB, on ? Brushes.Transparent : TileHoverB);
            b.Margin = new Thickness(0, 0, 6, 6);
            row.Children.Add(b);
            if (on) { selected = b; selFace = face; face.Background = Ink1B; }    // пока подложка не встала на место — сплошная пилюля, как раньше
        }
        if (memo != null) memo.Id = current;
        if (selected == null) return grid;

        // Откуда ехать: текущее положение прежней подложки (читается и у недоанимированной).
        double fromX = double.NaN, fromW = double.NaN;
        if (animate)
        {
            fromX = (double)memo.Pill.GetValue(Canvas.LeftProperty); fromW = memo.Pill.Width;
            if (double.IsNaN(fromX) || double.IsNaN(fromW) || fromW <= 0) animate = false;
        }
        bool placed = false;
        EventHandler place = null;
        place = (_, _) =>
        {
            if (placed || selected.ActualWidth <= 0) return;
            placed = true;
            grid.LayoutUpdated -= place;
            var at = selected.TransformToAncestor(grid).Transform(new Point(0, 0));
            double w = selected.ActualWidth;
            Canvas.SetTop(pill, at.Y);
            pill.Opacity = 1;
            selFace.Background = Brushes.Transparent;
            Canvas.SetLeft(pill, at.X); pill.Width = w;
            if (animate && (Math.Abs(fromX - at.X) > 0.5 || Math.Abs(fromW - w) > 0.5))
            {
                pill.BeginAnimation(Canvas.LeftProperty, Anim(fromX, at.X, 220));
                pill.BeginAnimation(FrameworkElement.WidthProperty, Anim(fromW, w, 220));
            }
            if (memo != null) memo.Pill = pill;
        };
        grid.LayoutUpdated += place;
        grid.Loaded += (_, _) => place(null, null);
        return grid;
    }

    public FrameworkElement Dot(Brush b, double size = 8) => new Ellipse { Width = size, Height = size, Fill = b, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Пульс — знак программы: ломаная линия.</summary>
    public Path Pulse(double w, double h, double thick = 1.6)
    {
        var p = new Path
        {
            Data = Geometry.Parse(FormattableString.Invariant($"M0,{h / 2} L{w * .34},{h / 2} L{w * .44},{h * .1} L{w * .56},{h * .9} L{w * .66},{h / 2} L{w},{h / 2}")),
            Width = w, Height = h, StrokeThickness = thick, Stroke = AccentB, StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
        };
        return p;
    }

    public Color OnAccent() => Accent.R * 0.299 + Accent.G * 0.587 + Accent.B * 0.114 > 150 ? Color.FromRgb(0x14, 0x12, 0x10) : Colors.White;

    private static Color Lighter(Color c) => Color.FromRgb((byte)Math.Min(255, c.R + 22), (byte)Math.Min(255, c.G + 22), (byte)Math.Min(255, c.B + 22));

    /// <summary>Скорость анимаций из настроек: 1 — плавно, 0,55 — быстро, 0 — без анимации.</summary>
    public static double Speed = 1;

    public static DoubleAnimation Anim(double from, double to, int ms, IEasingFunction ease = null) =>
        new(from, to, TimeSpan.FromMilliseconds(ms * Speed)) { EasingFunction = ease ?? Smooth };

    /// <summary>Мягкое замедление к концу (как у системных панелей Windows и iOS): быстро трогается, долго и плавно доходит, без отскока.</summary>
    public static IEasingFunction Smooth { get; } = Freeze(new ExponentialEase { Exponent = 6, EasingMode = EasingMode.EaseOut });

    public static IEasingFunction Spring => Smooth;

    private static IEasingFunction Freeze(ExponentialEase e) { e.Freeze(); return e; }
}
