using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC.Panels;

// Наглядность разделов группы «Игра» (Питание, Обновления, Память, Монитор, Клавиатура и мышь, Звук, Заряд устройств):
// лёгкие элементы с OnRender по данным, цвета — только кисти темы (FindResource), без таймеров и анимаций.
// Смена стиля перезапускает программу, поэтому кисти читаются при каждой отрисовке и не кэшируются.

/// <summary>Общие мелочи отрисовки: кисти темы, прозрачность, текст.</summary>
internal static class GV
{
    public static Brush B(FrameworkElement e, string key) => e.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Color C(FrameworkElement e, string key) => B(e, key) is SolidColorBrush s ? s.Color : Colors.Gray;

    /// <summary>Цвет темы с прозрачностью (как color-mix(… N%, transparent) в макете).</summary>
    public static Brush A(FrameworkElement e, string key, double alpha)
    {
        var c = C(e, key);
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Clamp(alpha, 0, 1)), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public static Pen P(Brush b, double w, double[] dash = null)
    {
        var p = new Pen(b, w) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        if (dash != null) p.DashStyle = new DashStyle(dash, 0);
        p.Freeze();
        return p;
    }

    public static FontFamily Font(FrameworkElement e, string key) => e.TryFindResource(key) as FontFamily ?? new FontFamily("Segoe UI");

    public static FormattedText Text(FrameworkElement e, string s, double size, Brush b, string font = "TextFont", bool bold = false)
        => new(s ?? "", L.Culture ?? CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Font(e, font), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(e).PixelsPerDip);

    /// <summary>Штриховка 45° цветом кисти: шаг step, толщина w, фон под ней (или прозрачно).</summary>
    public static Brush Hatch(Brush ink, double step = 5, double w = 1.5, Brush back = null)
    {
        var g = new DrawingGroup();
        if (back != null) g.Children.Add(new GeometryDrawing(back, null, new RectangleGeometry(new Rect(0, 0, step, step))));
        var lines = new GeometryGroup();
        lines.Children.Add(new LineGeometry(new Point(-1, step + 1), new Point(step + 1, -1)));
        lines.Children.Add(new LineGeometry(new Point(-1, 1), new Point(1, -1)));
        lines.Children.Add(new LineGeometry(new Point(step - 1, step + 1), new Point(step + 1, step - 1)));
        g.Children.Add(new GeometryDrawing(null, new Pen(ink, w), lines));
        var b = new DrawingBrush(g)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, step, step), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, step, step), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
        };
        b.Freeze();
        return b;
    }

    /// <summary>Первый потомок нужного типа в визуальном дереве (например, панель раскладки ItemsControl).</summary>
    public static T Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (Find<T>(c) is T deeper) return deeper;
        }
        return null;
    }

    /// <summary>Две колонки рядом (широко) или одна под другой (узко). Сетка: две колонки *, две строки Auto.</summary>
    public static void Two(Grid g, FrameworkElement a, FrameworkElement b, bool wide, double gap = 16)
    {
        Grid.SetRow(a, 0); Grid.SetColumn(a, 0);
        Grid.SetRow(b, wide ? 0 : 1); Grid.SetColumn(b, wide ? 1 : 0);
        Grid.SetColumnSpan(a, wide ? 1 : 2); Grid.SetColumnSpan(b, wide ? 1 : 2);
        a.Margin = new Thickness(0, 0, wide ? gap / 2 : 0, 0);
        b.Margin = new Thickness(wide ? gap / 2 : 0, wide ? 0 : gap * 0.75, 0, 0);
    }

    /// <summary>Карточки в UniformGrid: n колонок, зазор gap между ними и снизу.</summary>
    public static void Cols(UniformGrid u, int n, double gap = 10)
    {
        if (u == null) return;
        n = Math.Max(1, n);
        u.Columns = n;
        int i = 0;
        foreach (UIElement child in u.Children)
        {
            if (child is FrameworkElement f)
            {
                int col = i % n;
                f.Margin = new Thickness(col > 0 ? gap / 2 : 0, 0, col < n - 1 ? gap / 2 : 0, gap);
            }
            if (child.Visibility != Visibility.Collapsed) i++;
        }
    }

    /// <summary>Радиус маленьких плашек: у «Чертежа» и «Орбиты» карточки без скруглений — плашки почти прямые.</summary>
    public static double Corner(FrameworkElement e, double round) =>
        e.TryFindResource("CardCorner") is CornerRadius r && r.TopLeft > 0.5 ? round : 2;
}

/// <summary>
/// Значок настройки: плашка Track со значком-контуром цвета акцента (как .set > .ic в макете).
/// Kind — имя значка из набора ниже; Geometry — свой контур (например, значок типа устройства в «Заряде»).
/// </summary>
public sealed class GameIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(GameIcon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GeometryProperty = DependencyProperty.Register(nameof(Geometry), typeof(Geometry), typeof(GameIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(PkKind), typeof(GameIcon),
        new FrameworkPropertyMetadata(PkKind.Accent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BoxProperty = DependencyProperty.Register(nameof(Box), typeof(double), typeof(GameIcon),
        new FrameworkPropertyMetadata(36.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Geometry Geometry { get => (Geometry)GetValue(GeometryProperty); set => SetValue(GeometryProperty, value); }
    public PkKind Tone { get => (PkKind)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public double Box { get => (double)GetValue(BoxProperty); set => SetValue(BoxProperty, value); }

    private static readonly Dictionary<string, Geometry> Cache = new();

    /// <summary>Контуры 24×24 (как в макете).</summary>
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["bolt"] = "M13,2 L4,14 H11 L10,22 L19,10 H12 Z",
        ["pause"] = "M6,5 H10 V19 H6 Z M14,5 H18 V19 H14 Z",
        ["restart"] = "M3,12 A9,9 0 1 0 6,5.3 M3,4 V9 H8",
        ["dl"] = "M12,4 V15 M7,10 L12,15 L17,10 M5,20 H19",
        ["broom"] = "M14,4 L9,13 M6,13 H14 L16,20 H4 Z",
        ["squeeze"] = "M4,8 H20 M4,16 H20 M9,4 L12,8 L15,4 M9,20 L12,16 L15,20",
        ["play"] = "M6,6 H18 A4,4 0 0 1 22,10 V14 A4,4 0 0 1 18,18 H6 A4,4 0 0 1 2,14 V10 A4,4 0 0 1 6,6 Z M7,10 V14 M5,12 H9 M15,11 H15.01 M18,13 H18.01",
        ["sync"] = "M3,12 C6,6 9,6 12,12 S18,18 21,12",
        ["win"] = "M4,4 H11 V11 H4 Z M13,4 H20 V11 H13 Z M4,13 H11 V20 H4 Z M13,13 H20 V20 H13 Z",
        ["window"] = "M5,5 H19 A2,2 0 0 1 21,7 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 V7 A2,2 0 0 1 5,5 Z M3,9 H21",
        ["bell"] = "M6,16 V11 A6,6 0 0 1 18,11 V16 L20,18 H4 Z M10,20 A2,2 0 0 0 14,20",
        ["mouse"] = "M6,10 A6,6 0 0 1 18,10 V14 A6,6 0 0 1 6,14 Z M12,4 V10",
        ["kb"] = "M4,6 H20 A2,2 0 0 1 22,8 V16 A2,2 0 0 1 20,18 H4 A2,2 0 0 1 2,16 V8 A2,2 0 0 1 4,6 Z M6,10 H6.01 M10,10 H10.01 M14,10 H14.01 M18,10 H18.01 M7,14 H17",
        ["head"] = "M4,15 V12 A8,8 0 0 1 20,12 V15 M4.5,14 H5.5 A1.5,1.5 0 0 1 7,15.5 V18.5 A1.5,1.5 0 0 1 5.5,20 H4.5 A1.5,1.5 0 0 1 3,18.5 V15.5 A1.5,1.5 0 0 1 4.5,14 Z M18.5,14 H19.5 A1.5,1.5 0 0 1 21,15.5 V18.5 A1.5,1.5 0 0 1 19.5,20 H18.5 A1.5,1.5 0 0 1 17,18.5 V15.5 A1.5,1.5 0 0 1 18.5,14 Z",
        ["monitor"] = "M4.5,4 H19.5 A1.5,1.5 0 0 1 21,5.5 V14.5 A1.5,1.5 0 0 1 19.5,16 H4.5 A1.5,1.5 0 0 1 3,14.5 V5.5 A1.5,1.5 0 0 1 4.5,4 Z M9,20 H15 M12,16 V20",
        ["optical"] = "M6,7 H18 A2,2 0 0 1 20,9 V15 A2,2 0 0 1 18,17 H6 A2,2 0 0 1 4,15 V9 A2,2 0 0 1 6,7 Z M14.5,12 A2.5,2.5 0 1 1 9.5,12 A2.5,2.5 0 1 1 14.5,12 Z M7,10 H7.01",
        ["speaker"] = "M4,9 H8 L13,5 V19 L8,15 H4 Z M17,9 A4,4 0 0 1 17,15 M19.5,6.5 A7.5,7.5 0 0 1 19.5,17.5",
        ["mic"] = "M12,3 A3,3 0 0 1 15,6 V11 A3,3 0 0 1 9,11 V6 A3,3 0 0 1 12,3 Z M5,11 A7,7 0 0 0 19,11 M12,18 V21",
        ["fx"] = "M4,18 V6 M9,18 V10 M14,18 V9 M19,18 V13",
        ["accel"] = "M3,17 C7,17 8,7 12,7 S17,17 21,17 M3,21 H21",
        ["pointer"] = "M5,3 L17,11 L12,12.5 L9.5,18 Z",
        ["plug"] = "M9,3 V8 M15,3 V8 M7,8 H17 V11 A5,5 0 0 1 7,11 Z M12,16 V21",
        ["clock"] = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M12,7 V12 L15,14",
        ["note"] = "M9,17 V5 L20,3 V15 M9,17 A3,3 0 1 1 3,17 A3,3 0 1 1 9,17 Z M20,15 A3,3 0 1 1 14,15 A3,3 0 1 1 20,15 Z",
        ["rec"] = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z",
    };

    public static Geometry Get(string kind)
    {
        if (string.IsNullOrEmpty(kind) || !Paths.TryGetValue(kind, out var data)) return null;
        if (Cache.TryGetValue(kind, out var g)) return g;
        g = System.Windows.Media.Geometry.Parse(data);
        g.Freeze();
        return Cache[kind] = g;
    }

    public GameIcon() { SnapsToDevicePixels = true; VerticalAlignment = VerticalAlignment.Top; }

    protected override Size MeasureOverride(Size s) => new(Box, Box);

    protected override void OnRender(DrawingContext dc)
    {
        double s = Box, r = GV.Corner(this, s * 0.28);
        dc.DrawRoundedRectangle(GV.B(this, "Track"), null, new Rect(0, 0, s, s), r, r);
        var g = Geometry ?? Get(Kind);
        if (g == null) return;
        var ink = GV.B(this, Tone == PkKind.Neutral ? "Ink2" : PkBrushes.Key(Tone));
        // Свой контур (не 24×24) вписываем по его рамке, свой набор — по сетке 24.
        Rect frame = Geometry != null ? g.Bounds : new Rect(0, 0, 24, 24);
        if (frame.IsEmpty || frame.Width <= 0 || frame.Height <= 0) return;
        double icon = s * 0.56, k = icon / Math.Max(frame.Width, frame.Height);
        var pen = new Pen(ink, (Geometry != null ? 1.4 : 1.7) / k) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.PushTransform(new TranslateTransform((s - frame.Width * k) / 2, (s - frame.Height * k) / 2));
        dc.PushTransform(new ScaleTransform(k, k));
        dc.PushTransform(new TranslateTransform(-frame.X, -frame.Y));
        dc.DrawGeometry(null, pen, g);
        dc.Pop(); dc.Pop(); dc.Pop();
    }
}

/// <summary>Слово состояния со знаком: точка «в порядке», треугольник «внимание», квадрат «ошибка», точка акцента, кольцо «нейтрально».</summary>
public sealed class StateWord : DockPanel
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(StateWord),
        new PropertyMetadata("", (d, e) => ((StateWord)d).label.Text = (string)e.NewValue ?? ""));
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(PkKind), typeof(StateWord),
        new PropertyMetadata(PkKind.Neutral, (d, _) => ((StateWord)d).Paint()));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public PkKind Kind { get => (PkKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    private readonly Mark mark = new();
    private readonly TextBlock label = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    public StateWord()
    {
        mark.Margin = new Thickness(0, 4, 6, 0);
        mark.VerticalAlignment = VerticalAlignment.Top;
        SetDock(mark, Dock.Left);
        Children.Add(mark); Children.Add(label);
        Paint();
    }

    private void Paint()
    {
        mark.Kind = Kind;
        mark.InvalidateVisual();
        label.SetResourceReference(TextBlock.ForegroundProperty, Kind == PkKind.Neutral ? "Ink2" : PkBrushes.Key(Kind));
    }

    private sealed class Mark : FrameworkElement
    {
        public PkKind Kind { get; set; }
        protected override Size MeasureOverride(Size s) => new(10, 10);
        protected override void OnRender(DrawingContext dc)
        {
            switch (Kind)
            {
                case PkKind.Good: dc.DrawEllipse(GV.B(this, "Good"), null, new Point(5, 5), 4.5, 4.5); break;
                case PkKind.Accent: dc.DrawEllipse(GV.B(this, "Accent"), null, new Point(5, 5), 4.5, 4.5); break;
                case PkKind.Bad: dc.DrawRectangle(GV.B(this, "Bad"), null, new Rect(0.5, 0.5, 9, 9)); break;
                case PkKind.Warn:
                    var t = new StreamGeometry();
                    using (var c = t.Open()) { c.BeginFigure(new Point(5, 0.5), true, true); c.LineTo(new Point(10, 9.5), true, false); c.LineTo(new Point(0, 9.5), true, false); }
                    t.Freeze();
                    dc.DrawGeometry(GV.B(this, "Warn"), null, t);
                    break;
                default: dc.DrawEllipse(null, GV.P(GV.B(this, "Ink3"), 1.4), new Point(5, 5), 4, 4); break;
            }
        }
    }
}

/// <summary>
/// Карточка-настройка (как .set в макете): значок, заголовок, строка состояния, пояснение и дополнение; справа — переключатель или число.
/// Заголовок и пояснение — обычные TextBlock, поэтому переводятся вместе с разметкой.
/// </summary>
public sealed class SetCard : Border
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(SetCard),
        new PropertyMetadata("", (d, e) => ((SetCard)d).icon.Kind = (string)e.NewValue));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SetCard),
        new PropertyMetadata("", (d, e) => ((SetCard)d).title.Text = (string)e.NewValue ?? ""));
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(SetCard),
        new PropertyMetadata("", (d, e) => ((SetCard)d).ShowText()));
    public static readonly DependencyProperty NumberProperty = DependencyProperty.Register(nameof(Number), typeof(int), typeof(SetCard),
        new PropertyMetadata(0, (d, _) => ((SetCard)d).ShowNumber()));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(PkKind), typeof(SetCard),
        new PropertyMetadata(PkKind.Neutral, (d, _) => ((SetCard)d).Paint()));
    public static readonly DependencyProperty RightProperty = DependencyProperty.Register(nameof(Right), typeof(object), typeof(SetCard),
        new PropertyMetadata(null, (d, e) => ((SetCard)d).right.Content = e.NewValue));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State), typeof(object), typeof(SetCard),
        new PropertyMetadata(null, (d, e) => { var c = (SetCard)d; c.state.Content = e.NewValue; c.state.Visibility = e.NewValue == null ? Visibility.Collapsed : Visibility.Visible; }));
    public static readonly DependencyProperty MoreProperty = DependencyProperty.Register(nameof(More), typeof(object), typeof(SetCard),
        new PropertyMetadata(null, (d, e) => { var c = (SetCard)d; c.more.Content = e.NewValue; c.more.Visibility = e.NewValue == null ? Visibility.Collapsed : Visibility.Visible; }));
    public static readonly DependencyProperty ShowIconProperty = DependencyProperty.Register(nameof(ShowIcon), typeof(bool), typeof(SetCard),
        new PropertyMetadata(true, (d, e) => ((SetCard)d).icon.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Номер в кружке перед заголовком (как метки на схеме клавиатуры); 0 — нет.</summary>
    public int Number { get => (int)GetValue(NumberProperty); set => SetValue(NumberProperty, value); }
    /// <summary>Рамка: Warn — «срабатывает», Accent — «выбрано»; Neutral — обычная.</summary>
    public PkKind Tone { get => (PkKind)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public object Right { get => GetValue(RightProperty); set => SetValue(RightProperty, value); }
    public object State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public object More { get => GetValue(MoreProperty); set => SetValue(MoreProperty, value); }
    public bool ShowIcon { get => (bool)GetValue(ShowIconProperty); set => SetValue(ShowIconProperty, value); }

    public GameIcon IconElement => icon;
    public TextBlock TitleBlock => title;
    public TextBlock Body => text;

    private readonly GameIcon icon = new() { Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBlock title = new();
    private readonly TextBlock text = new() { Margin = new Thickness(0, 3, 0, 0), FontSize = 12.5, LineHeight = 18 };
    private readonly Border badge = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly TextBlock badgeText = new() { FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl right = new() { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 0, 0, 0) };
    private readonly ContentControl state = new() { Focusable = false, IsTabStop = false, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ContentControl more = new() { Focusable = false, IsTabStop = false, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    public SetCard()
    {
        SetResourceReference(StyleProperty, "PkCard");
        Padding = new Thickness(16, 14, 16, 14);
        title.SetResourceReference(StyleProperty, "PkCardTitle");
        text.SetResourceReference(StyleProperty, "Caption");
        text.FontSize = 12.5; text.LineHeight = 18;
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Base");
        badgeText.SetResourceReference(TextBlock.FontFamilyProperty, "Din");
        badge.Child = badgeText;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var head = new DockPanel();
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(badge); head.Children.Add(title);
        var mid = new StackPanel();
        mid.Children.Add(head); mid.Children.Add(state); mid.Children.Add(text); mid.Children.Add(more);
        Grid.SetColumn(mid, 1); Grid.SetColumn(right, 2);
        grid.Children.Add(icon); grid.Children.Add(mid); grid.Children.Add(right);
        Child = grid;
        ShowText();
    }

    private void ShowText()
    {
        text.Text = Text ?? "";
        text.Visibility = string.IsNullOrEmpty(Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowNumber()
    {
        badgeText.Text = Number.ToString(CultureInfo.InvariantCulture);
        badge.Visibility = Number > 0 ? Visibility.Visible : Visibility.Collapsed;
        Paint();
    }

    private void Paint()
    {
        // «Срабатывает» (Warn) — жёлтым только номер и слово состояния, рамка обычная: жёлтая рамка вокруг всех карточек кричит.
        if (Tone is PkKind.Neutral or PkKind.Warn) { SetResourceReference(BorderBrushProperty, "Line"); BorderThickness = new Thickness(1); }
        else { SetResourceReference(BorderBrushProperty, PkBrushes.Key(Tone)); BorderThickness = new Thickness(1); }
        badge.SetResourceReference(Border.BackgroundProperty, Tone == PkKind.Neutral ? "Ink3" : PkBrushes.Key(Tone));
    }
}

/// <summary>Выноска (как .callout): полоса цвета смысла слева, заголовок, текст и место для кнопок.</summary>
public sealed class Callout : Border
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(PkKind), typeof(Callout),
        new PropertyMetadata(PkKind.Neutral, (d, _) => ((Callout)d).Paint()));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(Callout),
        new PropertyMetadata("", (d, e) => { var c = (Callout)d; c.title.Text = (string)e.NewValue ?? ""; c.title.Visibility = string.IsNullOrEmpty(c.title.Text) ? Visibility.Collapsed : Visibility.Visible; }));
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Callout),
        new PropertyMetadata("", (d, e) => { var c = (Callout)d; c.text.Text = (string)e.NewValue ?? ""; c.text.Visibility = string.IsNullOrEmpty(c.text.Text) ? Visibility.Collapsed : Visibility.Visible; }));
    public static readonly DependencyProperty MoreProperty = DependencyProperty.Register(nameof(More), typeof(object), typeof(Callout),
        new PropertyMetadata(null, (d, e) => { var c = (Callout)d; c.more.Content = e.NewValue; c.more.Visibility = e.NewValue == null ? Visibility.Collapsed : Visibility.Visible; }));

    public PkKind Kind { get => (PkKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public object More { get => GetValue(MoreProperty); set => SetValue(MoreProperty, value); }

    private readonly Rectangle strip = new() { Width = 3 };
    private readonly StateWord mark = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 10, 0) };
    private readonly TextBlock title = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 2) };
    private readonly TextBlock text = new() { Visibility = Visibility.Collapsed };
    private readonly ContentControl more = new() { Focusable = false, IsTabStop = false, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };

    public Callout()
    {
        SetResourceReference(BorderBrushProperty, "Line");
        SetResourceReference(CornerRadiusProperty, "CardCorner");
        BorderThickness = new Thickness(1);
        ClipToBounds = true;
        title.SetResourceReference(StyleProperty, "RowTitle");
        title.FontSize = 13.5;
        text.SetResourceReference(StyleProperty, "Body");
        text.FontSize = 13;
        var col = new StackPanel();
        col.Children.Add(title); col.Children.Add(text); col.Children.Add(more);
        var row = new DockPanel { Margin = new Thickness(12, 11, 14, 12) };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark); row.Children.Add(col);
        var dock = new DockPanel();
        DockPanel.SetDock(strip, Dock.Left);
        dock.Children.Add(strip); dock.Children.Add(row);
        Child = dock;
        Paint();
    }

    private void Paint()
    {
        strip.SetResourceReference(Shape.FillProperty, Kind == PkKind.Neutral ? "Ink3" : PkBrushes.Key(Kind));
        mark.Kind = Kind;
        SetResourceReference(BackgroundProperty, Kind switch { PkKind.Warn => "WarnTint", PkKind.Bad => "BadTint", PkKind.Accent => "RedTint", _ => "Raised" });
    }
}

// ============================================================ Питание

/// <summary>Мини-график плитки режима: когда какая схема — вне игры и в игре (полоса «ИГРА» посередине).</summary>
public sealed class ModeSpark : FrameworkElement
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(string), typeof(ModeSpark),
        new FrameworkPropertyMetadata("game", FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>game | always | off</summary>
    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }

    public ModeSpark() { Height = 64; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40) return;
        double k = h / 64, yMax = 20 * k, yBal = 50 * k, x1 = w / 3, x2 = w * 2 / 3;
        dc.DrawRectangle(GV.A(this, "Accent", 0.12), null, new Rect(x1, 2 * k, x2 - x1, h - 4 * k));
        var game = GV.Text(this, L.T("ИГРА"), 10, GV.B(this, "Accent"), "Din", true);
        dc.DrawText(game, new Point((x1 + x2 - game.Width) / 2, 3 * k));
        var grid = GV.P(GV.B(this, "Line"), 1, new[] { 2.0, 4.0 });
        dc.DrawLine(grid, new Point(0, yMax + 0.5), new Point(w, yMax + 0.5));
        dc.DrawLine(grid, new Point(0, yBal + 0.5), new Point(w, yBal + 0.5));
        var ink3 = GV.B(this, "Ink3");
        var top = GV.Text(this, L.T("макс."), 9.5, ink3);
        dc.DrawText(top, new Point(3, yMax - top.Height - 1));
        var bottom = GV.Text(this, L.T("сбаланс."), 9.5, ink3);
        dc.DrawText(bottom, new Point(3, yBal + 2));
        Pen Line(string key, double[] dash = null)
        {
            var p = new Pen(GV.B(this, key), 2.5) { LineJoin = PenLineJoin.Round };
            if (dash != null) p.DashStyle = new DashStyle(dash, 0);
            p.Freeze();
            return p;
        }
        switch (Mode)
        {
            case "always": dc.DrawLine(Line("Warn"), new Point(0, yMax), new Point(w, yMax)); break;
            case "off": dc.DrawLine(Line("Ink3", new[] { 2.4, 2.0 }), new Point(0, yBal), new Point(w, yBal)); break;
            default:
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(0, yBal), false, false);
                    c.LineTo(new Point(x1, yBal), true, true); c.LineTo(new Point(x1, yMax), true, true);
                    c.LineTo(new Point(x2, yMax), true, true); c.LineTo(new Point(x2, yBal), true, true); c.LineTo(new Point(w, yBal), true, true);
                }
                g.Freeze();
                dc.DrawGeometry(null, Line("Accent"), g);
                break;
        }
    }
}

/// <summary>Столбики «насколько схема держит частоту» (1–4); у включённой схемы — акцентом.</summary>
public sealed class SchemeGauge : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(int), typeof(SchemeGauge),
        new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OnProperty = DependencyProperty.Register(nameof(On), typeof(bool), typeof(SchemeGauge),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public int Level { get => (int)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool On { get => (bool)GetValue(OnProperty); set => SetValue(OnProperty, value); }

    protected override Size MeasureOverride(Size s) => new(40, 22);

    protected override void OnRender(DrawingContext dc)
    {
        var fill = GV.B(this, On ? "Accent" : "Ink2");
        var track = GV.B(this, "Track");
        for (int i = 1; i <= 4; i++)
        {
            double hh = 5 + i * 4;
            dc.DrawRectangle(i <= Level ? fill : track, null, new Rect((i - 1) * 10, 22 - hh, 7, hh));
        }
    }
}

// ============================================================ Обновления

/// <summary>
/// Сутки 00–24: период активности (Windows в эти часы не перезагружает), прежний период до игры — штриховкой снизу,
/// игра — полосой акцента, «сейчас» — вертикалью. Подписи часов под шкалой.
/// </summary>
public sealed class DayScale : FrameworkElement
{
    private int? from, to, wasFrom, wasTo;
    private double now = double.NaN, gameFrom = double.NaN;

    /// <summary>Период (часы 0–23, конец не включён); null — не задан.</summary>
    public void Set(int? start, int? end, int? prevStart, int? prevEnd, double nowHour, double gameStartHour)
    {
        from = start; to = end; wasFrom = prevStart; wasTo = prevEnd; now = nowHour; gameFrom = gameStartHour;
        InvalidateVisual();
    }

    public DayScale() { Height = 54; SnapsToDevicePixels = true; }

    private static IEnumerable<(double A, double B)> Spans(double a, double b)
    {
        if (a < b) { yield return (a, b); yield break; }
        if (a > b || a == b) { yield return (a, 24); if (b > 0) yield return (0, b); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w < 60) return;
        const double barH = 34;
        double r = GV.Corner(this, 6);
        double X(double hh) => Math.Round(w * Math.Clamp(hh, 0, 24) / 24);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, barH), r, r));
        dc.DrawRectangle(GV.B(this, "Track"), null, new Rect(0, 0, w, barH));
        var accent = GV.B(this, "Accent");
        if (wasFrom is int pa && wasTo is int pb)
        {
            var hatch = GV.Hatch(GV.B(this, "Ink3"), 5, 1.4);
            foreach (var (a, b) in Spans(pa, pb)) dc.DrawRectangle(hatch, null, new Rect(X(a), barH - 8, X(b) - X(a), 8));
        }
        if (from is int fa && to is int fb)
        {
            var tint = GV.A(this, "Accent", 0.26);
            foreach (var (a, b) in Spans(fa, fb))
            {
                dc.DrawRectangle(tint, null, new Rect(X(a), 0, X(b) - X(a), barH));
                if (a > 0) dc.DrawRectangle(accent, null, new Rect(X(a), 0, 2, barH));
                if (b < 24) dc.DrawRectangle(accent, null, new Rect(X(b) - 2, 0, 2, barH));
            }
        }
        if (!double.IsNaN(gameFrom) && !double.IsNaN(now))
            foreach (var (a, b) in Spans(gameFrom, now)) dc.DrawRectangle(accent, null, new Rect(X(a), 8, Math.Max(2, X(b) - X(a)), barH - 16));
        dc.Pop();
        if (!double.IsNaN(now)) dc.DrawRectangle(GV.B(this, "Ink1"), null, new Rect(X(now) - 1, -2, 2, barH + 4));

        var ink3 = GV.B(this, "Ink3");
        for (int hh = 0; hh <= 24; hh += 3)
        {
            var t = GV.Text(this, hh.ToString("00"), 11, ink3, "Din");
            double x = hh == 0 ? 0 : hh == 24 ? w - t.Width : X(hh) - t.Width / 2;
            dc.DrawText(t, new Point(x, barH + 4));
        }
    }
}

/// <summary>Образец для подписи под шкалой: прямоугольник, штриховка, полоска или вертикаль.</summary>
public sealed class LegendSwatch : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(LegendSwatch),
        new FrameworkPropertyMetadata("tint", FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>tint | hatch | accent | now | used | cache | free | warn | good | lock</summary>
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public LegendSwatch() { VerticalAlignment = VerticalAlignment.Center; Margin = new Thickness(0, 0, 6, 0); }

    protected override Size MeasureOverride(Size s) => new(Kind == "now" ? 2 : 14, 10);

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(0, 0, 14, 10);
        switch (Kind)
        {
            case "tint": dc.DrawRectangle(GV.A(this, "Accent", 0.26), GV.P(GV.B(this, "Accent"), 1), new Rect(0.5, 0.5, 13, 9)); break;
            case "hatch": dc.DrawRectangle(GV.Hatch(GV.B(this, "LineStrong"), 5, 1.2), null, new Rect(0, 4, 14, 6)); break;
            case "accent": dc.DrawRectangle(GV.B(this, "Accent"), null, rect); break;
            case "now": dc.DrawRectangle(GV.B(this, "Ink1"), null, new Rect(0, 0, 2, 10)); break;
            case "used": dc.DrawRectangle(GV.B(this, "Raised"), null, rect); dc.DrawRectangle(GV.A(this, "Ink1", 0.62), null, rect); break;
            case "cache": dc.DrawRectangle(MemStack.CacheBrush(this), null, rect); break;
            case "free": dc.DrawRectangle(GV.B(this, "Accent"), null, rect); break;
            case "warn": dc.DrawRectangle(GV.B(this, "Warn"), null, rect); break;
            case "good": dc.DrawRectangle(GV.B(this, "Good"), null, rect); break;
            case "lock": dc.DrawRectangle(GV.B(this, "Accent"), null, rect); break;
        }
    }
}

// ============================================================ Память

/// <summary>Полоса всей памяти: занято — тушь, кэш ожидания — штриховка акцента, пусто — акцент; порог авторежима — пунктир с подписью.</summary>
public sealed class MemStack : FrameworkElement
{
    private double total, used, standby, free, threshold = double.NaN;

    public void Set(double totalGb, double usedGb, double standbyGb, double freeGb)
    {
        total = totalGb; used = Math.Max(0, usedGb); standby = Math.Max(0, standbyGb); free = Math.Max(0, freeGb);
        InvalidateVisual();
    }

    /// <summary>Порог авторежима, ГБ доступной памяти; NaN — авторежим выключен.</summary>
    public double Threshold { get => threshold; set { threshold = value; InvalidateVisual(); } }

    public MemStack() { Height = 72; SnapsToDevicePixels = true; }

    public static Brush CacheBrush(FrameworkElement e)
    {
        var ac = GV.C(e, "Accent"); var rs = GV.C(e, "Raised");
        var back = new SolidColorBrush(Color.FromRgb((byte)(ac.R * 0.3 + rs.R * 0.7), (byte)(ac.G * 0.3 + rs.G * 0.7), (byte)(ac.B * 0.3 + rs.B * 0.7)));
        back.Freeze();
        return GV.Hatch(GV.B(e, "Accent"), 6, 2, back);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w < 60 || total <= 0) return;
        const double top = 22, barH = 26;
        double r = GV.Corner(this, 6);
        double sum = Math.Max(total, used + standby + free);
        double X(double gb) => Math.Round(w * gb / sum);
        dc.PushClip(new RectangleGeometry(new Rect(0, top, w, barH), r, r));
        dc.DrawRectangle(GV.B(this, "Track"), null, new Rect(0, top, w, barH));
        double xu = X(used), xs = X(used + standby), xf = X(used + standby + free);
        if (xu > 0) { dc.DrawRectangle(GV.B(this, "Raised"), null, new Rect(0, top, xu, barH)); dc.DrawRectangle(GV.A(this, "Ink1", 0.62), null, new Rect(0, top, xu, barH)); }
        if (xs > xu) dc.DrawRectangle(CacheBrush(this), null, new Rect(xu, top, xs - xu, barH));
        if (xf > xs) dc.DrawRectangle(GV.B(this, "Accent"), null, new Rect(xs, top, xf - xs, barH));
        dc.Pop();

        if (!double.IsNaN(threshold) && threshold < total)
        {
            double x = X(total - threshold) + 0.5;
            dc.DrawLine(GV.P(GV.B(this, "Ink1"), 2, new[] { 2.0, 1.5 }), new Point(x, 0), new Point(x, top + barH + 6));
            var t = GV.Text(this, L.F("порог авторежима: доступно {0} ГБ", threshold.ToString("0.#", L.Culture)), 11.5, GV.B(this, "Ink2"));
            double tx = x - 6 - t.Width;
            if (tx < 0) tx = Math.Min(x + 6, w - t.Width);
            dc.DrawText(t, new Point(Math.Max(0, tx), 2));
        }

        var ink3 = GV.B(this, "Ink3");
        double y = top + barH + 6;
        var last = GV.Text(this, total.ToString("0.0", L.Culture) + " " + Fmt.GbUnit, 11, ink3, "Din");
        double limit = w - last.Width - 10;
        for (int g = 0; g < total; g += total > 24 ? 8 : 4)
        {
            var t = GV.Text(this, g.ToString(CultureInfo.InvariantCulture), 11, ink3, "Din");
            double x = g == 0 ? 0 : X(g) - t.Width / 2;
            if (x + t.Width > limit) break;
            dc.DrawText(t, new Point(x, y));
        }
        dc.DrawText(last, new Point(w - last.Width, y));
    }
}

// ============================================================ Монитор

/// <summary>Монитор-миниатюра: рамка, стекло с разрешением и подписью «16:9 · РОДНОЕ», подставка.</summary>
public sealed class MonitorPic : FrameworkElement
{
    public static readonly DependencyProperty ResolutionProperty = DependencyProperty.Register(nameof(Resolution), typeof(string), typeof(MonitorPic),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(nameof(Caption), typeof(string), typeof(MonitorPic),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Resolution { get => (string)GetValue(ResolutionProperty); set => SetValue(ResolutionProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    private string res => Resolution ?? "";
    private string sub => Caption ?? "";

    protected override Size MeasureOverride(Size s)
    {
        double w = double.IsInfinity(s.Width) ? 230 : Math.Min(230, s.Width);
        return new Size(w, w * 170 / 230);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w < 40) return;
        double k = w / 230;
        dc.PushTransform(new ScaleTransform(k, k));
        var strong = GV.P(GV.B(this, "LineStrong"), 1 / k);
        double r = GV.Corner(this, 6);
        dc.DrawRoundedRectangle(GV.B(this, "Base"), strong, new Rect(4, 4, 222, 128), r, r);
        dc.DrawRectangle(GV.B(this, "Base"), null, new Rect(12, 12, 206, 112));
        dc.DrawRectangle(GV.A(this, "Accent", 0.10), null, new Rect(12, 12, 206, 112));
        var stand = new StreamGeometry();
        using (var c = stand.Open()) { c.BeginFigure(new Point(100, 132), true, true); c.LineTo(new Point(130, 132), true, false); c.LineTo(new Point(136, 156), true, false); c.LineTo(new Point(94, 156), true, false); }
        stand.Freeze();
        dc.DrawGeometry(GV.B(this, "Track"), strong, stand);
        dc.DrawRoundedRectangle(GV.B(this, "Track"), strong, new Rect(76, 156, 78, 8), 3, 3);
        var t = GV.Text(this, res, 22, GV.B(this, "Ink1"), "Din", true);
        dc.DrawText(t, new Point(115 - t.Width / 2, 70 - t.Height + 4));
        if (sub.Length > 0)
        {
            var s = GV.Text(this, sub, 11, GV.B(this, "Ink3"), "Din");
            dc.DrawText(s, new Point(115 - s.Width / 2, 80));
        }
        dc.Pop();
    }

    /// <summary>«16:9» по разрешению; пусто — необычное соотношение.</summary>
    public static string Aspect(int w, int h)
    {
        if (w <= 0 || h <= 0) return "";
        double a = (double)w / h;
        (double V, string T)[] known = { (16.0 / 9, "16:9"), (16.0 / 10, "16:10"), (4.0 / 3, "4:3"), (5.0 / 4, "5:4"), (21.0 / 9, "21:9"), (2.37, "21:9"), (2.4, "21:9"), (32.0 / 9, "32:9"), (3.0 / 2, "3:2") };
        foreach (var (v, t) in known) if (Math.Abs(a - v) < 0.02) return t;
        return "";
    }
}

/// <summary>
/// Линейка частот монитора: засечки всех частот, которые предлагает драйвер, наибольшая — тушью; «сейчас» — кружок с подписью.
/// Если частота ниже возможной, промежуток до наибольшей заштрихован охрой.
/// </summary>
public sealed class RateRuler : FrameworkElement
{
    public static readonly DependencyProperty RatesProperty = DependencyProperty.Register(nameof(Rates), typeof(IEnumerable<int>), typeof(RateRuler),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty HzProperty = DependencyProperty.Register(nameof(Hz), typeof(double), typeof(RateRuler),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LowProperty = DependencyProperty.Register(nameof(Low), typeof(bool), typeof(RateRuler),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty HzTextProperty = DependencyProperty.Register(nameof(HzText), typeof(string), typeof(RateRuler),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Частоты, которые предлагает драйвер при текущем разрешении.</summary>
    public IEnumerable<int> Rates { get => (IEnumerable<int>)GetValue(RatesProperty); set => SetValue(RatesProperty, value); }
    public double Hz { get => (double)GetValue(HzProperty); set => SetValue(HzProperty, value); }
    public bool Low { get => (bool)GetValue(LowProperty); set => SetValue(LowProperty, value); }
    public string HzText { get => (string)GetValue(HzTextProperty); set => SetValue(HzTextProperty, value); }

    public RateRuler() { Height = 64; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        var rates = (Rates ?? Array.Empty<int>()).Where(r => r > 0).Distinct().OrderBy(r => r).ToArray();
        double now = Hz; bool low = Low; string nowText = HzText ?? "";
        if (w < 80 || rates.Length == 0) return;
        double lo = Math.Min(40, rates[0] - 8), hi = Math.Max(rates[^1], double.IsNaN(now) ? 0 : now) + 10;
        const double pad = 10;
        double X(double r) => Math.Round(pad + (w - 2 * pad) * (r - lo) / (hi - lo));
        const double y = 30;
        dc.DrawRectangle(GV.B(this, "Line"), null, new Rect(0, y, w, 2));
        int max = rates[^1];
        if (low && !double.IsNaN(now))
            dc.DrawRectangle(GV.Hatch(GV.B(this, "Warn"), 6, 2), null, new Rect(X(now), y - 3, Math.Max(0, X(max) - X(now)), 8));
        var strong = GV.B(this, "LineStrong");
        // Подписи — справа налево приоритетом наибольшей: она всегда видна.
        var labels = new List<(double X, FormattedText T)>();
        for (int i = rates.Length - 1; i >= 0; i--)
        {
            double x = X(rates[i]);
            dc.DrawRectangle(strong, null, new Rect(x - 1, y - 6, 2, 14));
            var t = GV.Text(this, rates[i].ToString(CultureInfo.InvariantCulture), 11, GV.B(this, rates[i] == max ? "Ink1" : "Ink3"), "Din", rates[i] == max);
            labels.Add((x, t));
        }
        double leftEdge = double.PositiveInfinity;
        foreach (var (x, t) in labels)
        {
            double tx = Math.Clamp(x - t.Width / 2, 0, Math.Max(0, w - t.Width));
            if (tx + t.Width + 6 > leftEdge) continue;
            dc.DrawText(t, new Point(tx, y + 12));
            leftEdge = tx;
        }
        if (double.IsNaN(now)) return;
        double cx = X(Math.Clamp(now, lo, hi));
        var ink = GV.B(this, low ? "Warn" : "Accent");
        dc.DrawEllipse(GV.B(this, "Raised"), null, new Point(cx, y + 1), 10, 10);
        dc.DrawEllipse(ink, null, new Point(cx, y + 1), 7, 7);
        var label = GV.Text(this, L.F("сейчас {0}", nowText), 12, ink, "Din", true);
        dc.DrawText(label, new Point(Math.Clamp(cx - label.Width / 2, 0, Math.Max(0, w - label.Width)), y - 12 - label.Height + 2));
    }
}

// ============================================================ Клавиатура и мышь

/// <summary>
/// Схема клавиатуры: клавиши, которые выбивают из игры, с номерами как у карточек ниже. 1 — левый Shift (залипание),
/// 2 — правый Shift (фильтрация), 3 — Num Lock (озвучивание), 4 — Win. Срабатывает — охрой, отключено — зелёным,
/// заблокирована в игре — акцентом; не прочитано — без цвета. Щелчок по клавише (если <see cref="Clickable"/>) —
/// событие <see cref="KeyClicked"/>: раздел отмечает её как блокируемую в игре. Fn не нажимается: её видит только клавиатура.
/// </summary>
public sealed class KeyboardMap : FrameworkElement
{
    private bool? sticky, filter, toggle;
    private bool winLock;
    private IReadOnlySet<KeyId> blocked = new HashSet<KeyId>();
    private readonly List<(Rect R, KeyId Key)> hits = new();

    /// <summary>Щелчок по клавише схемы.</summary>
    public event Action<KeyId> KeyClicked;

    /// <summary>Клавиши можно выбирать щелчком (без прав администратора блокировка в игре не работает — тогда нельзя).</summary>
    public bool Clickable { get; set; }

    public void Set(bool? stickyOn, bool? filterOn, bool? toggleOn, bool winLocked)
    {
        sticky = stickyOn; filter = filterOn; toggle = toggleOn; winLock = winLocked;
        InvalidateVisual();
    }

    /// <summary>Клавиши, которые в игре не срабатывают (набор, который сейчас показан в разделе).</summary>
    public void SetBlocked(IReadOnlySet<KeyId> keys)
    {
        blocked = keys ?? new HashSet<KeyId>();
        InvalidateVisual();
    }

    private const double U = 30, Gap = 3, FRow = 8 + U + 10;
    private static readonly double VbW = 4 + 19 * U + 22, VbH = FRow + 5 * U + 4;

    // Sc — скан-код набора 1; E | код — «расширенная» клавиша (E0); 0 — без клавиши (Fn, пустое место); -1 — промежуток.
    private const int E = 0x100;
    private static readonly (string T, double W, string Id, int Sc)[] FKeys =
    {
        ("Esc", 1.0, "", 0x01), ("", 1, "", -1), ("F1", 1, "", 0x3B), ("F2", 1, "", 0x3C), ("F3", 1, "", 0x3D), ("F4", 1, "", 0x3E), ("", 0.5, "", -1),
        ("F5", 1, "", 0x3F), ("F6", 1, "", 0x40), ("F7", 1, "", 0x41), ("F8", 1, "", 0x42), ("", 0.5, "", -1),
        ("F9", 1, "", 0x43), ("F10", 1, "", 0x44), ("F11", 1, "", 0x57), ("F12", 1, "", 0x58),
    };
    private static readonly (string T, double W, string Id, int Sc)[][] Main =
    {
        new[] { ("`", 1.0, "", 0x29), ("1", 1, "", 0x02), ("2", 1, "", 0x03), ("3", 1, "", 0x04), ("4", 1, "", 0x05), ("5", 1, "", 0x06), ("6", 1, "", 0x07), ("7", 1, "", 0x08), ("8", 1, "", 0x09), ("9", 1, "", 0x0A), ("0", 1, "", 0x0B), ("-", 1, "", 0x0C), ("=", 1, "", 0x0D), ("Bksp", 2, "", 0x0E) },
        new[] { ("Tab", 1.5, "", 0x0F), ("Q", 1, "", 0x10), ("W", 1, "", 0x11), ("E", 1, "", 0x12), ("R", 1, "", 0x13), ("T", 1, "", 0x14), ("Y", 1, "", 0x15), ("U", 1, "", 0x16), ("I", 1, "", 0x17), ("O", 1, "", 0x18), ("P", 1, "", 0x19), ("[", 1, "", 0x1A), ("]", 1, "", 0x1B), ("\\", 1.5, "", 0x2B) },
        new[] { ("Caps", 1.75, "", 0x3A), ("A", 1, "", 0x1E), ("S", 1, "", 0x1F), ("D", 1, "", 0x20), ("F", 1, "", 0x21), ("G", 1, "", 0x22), ("H", 1, "", 0x23), ("J", 1, "", 0x24), ("K", 1, "", 0x25), ("L", 1, "", 0x26), (";", 1, "", 0x27), ("'", 1, "", 0x28), ("Enter", 2.25, "", 0x1C) },
        new[] { ("Shift", 2.25, "ls", 0x2A), ("Z", 1, "", 0x2C), ("X", 1, "", 0x2D), ("C", 1, "", 0x2E), ("V", 1, "", 0x2F), ("B", 1, "", 0x30), ("N", 1, "", 0x31), ("M", 1, "", 0x32), (",", 1, "", 0x33), (".", 1, "", 0x34), ("/", 1, "", 0x35), ("Shift", 2.75, "rs", 0x36) },
        new[] { ("Ctrl", 1.25, "", 0x1D), ("Win", 1.25, "win", E | 0x5B), ("Alt", 1.25, "", 0x38), ("", 6.25, "", 0x39), ("Alt", 1.25, "", E | 0x38), ("Fn", 1.25, "", 0), ("Menu", 1.25, "", E | 0x5D), ("Ctrl", 1.25, "", E | 0x1D) },
    };
    private static readonly (string T, double W, string Id, int Sc)[][] Pad =
    {
        new[] { ("Num", 1.0, "nl", E | 0x45), ("/", 1, "", E | 0x35), ("*", 1, "", 0x37), ("−", 1, "", 0x4A) },
        new[] { ("7", 1.0, "", 0x47), ("8", 1, "", 0x48), ("9", 1, "", 0x49), ("+", 1, "", 0x4E) },
        new[] { ("4", 1.0, "", 0x4B), ("5", 1, "", 0x4C), ("6", 1, "", 0x4D), ("", 1, "", 0) },
        new[] { ("1", 1.0, "", 0x4F), ("2", 1, "", 0x50), ("3", 1, "", 0x51), ("Ent", 1, "", E | 0x1C) },
        new[] { ("0", 2.0, "", 0x52), (".", 1, "", 0x53), ("", 1, "", 0) },
    };

    private static KeyId? IdOf(int sc) => sc <= 0 ? null : new KeyId(sc & 0xFF, (sc & E) != 0);

    /// <summary>Все клавиши схемы, которые можно выбрать (для проверок).</summary>
    public static IEnumerable<KeyId> AllKeys()
    {
        foreach (var k in FKeys) if (IdOf(k.Sc) is { } id) yield return id;
        foreach (var row in Main.Concat(Pad))
            foreach (var k in row) if (IdOf(k.Sc) is { } id) yield return id;
    }

    /// <summary>Название клавиши для строки «Заблокировано в игре: …»: правые, левые и цифровой блок — с пометкой.</summary>
    public static string TitleOf(KeyId key)
    {
        if (key == BlockedKeys.LWin || key == BlockedKeys.RWin) return "Win";
        foreach (var k in FKeys) if (IdOf(k.Sc) == key) return k.T;
        foreach (var row in Main)
            foreach (var k in row)
                if (IdOf(k.Sc) == key)
                    return k.T.Length == 0 ? L.T("Пробел")
                         : k.T is "Shift" or "Ctrl" or "Alt" ? (key.Ext || key.Scan == 0x36 ? L.F("{0} справа", k.T) : L.F("{0} слева", k.T)) : k.T;
        foreach (var row in Pad)
            foreach (var k in row)
                if (IdOf(k.Sc) == key) return k.Id == "nl" ? "Num Lock" : L.F("{0} цифр.", k.T);
        return key.Token;
    }

    protected override Size MeasureOverride(Size s)
    {
        double w = double.IsInfinity(s.Width) ? 760 : Math.Min(760, s.Width);
        return new Size(w, w * VbH / VbW);
    }

    private string Cls(string id) => id switch
    {
        "ls" => sticky == null ? "" : sticky.Value ? "hot" : "safe",
        "rs" => filter == null ? "" : filter.Value ? "hot" : "safe",
        "nl" => toggle == null ? "" : toggle.Value ? "hot" : "safe",
        "win" => winLock ? "lock" : "hot",
        _ => "",
    };

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        hits.Clear();
        if (w < 100) return;
        double k = w / VbW;
        dc.PushTransform(new ScaleTransform(k, k));
        var line = GV.P(GV.B(this, "Line"), 1 / k);
        var faint = GV.P(GV.A(this, "Line", 0.6), 1 / k, new[] { 2.0, 2.0 });
        var baseB = GV.B(this, "Base");
        double r = GV.Corner(this, 4);
        var badges = new List<(double X, double Y, string Cls, int N)>();
        void Key(string t, double kw, string id, int sc, double x, double y)
        {
            double kwid = kw * U - Gap;
            var keyId = IdOf(sc);
            bool isBlocked = keyId is { } kid && blocked.Contains(kid);
            string c = isBlocked ? "lock" : id.Length > 0 ? Cls(id) : "";
            string key = c switch { "hot" => "Warn", "safe" => "Good", "lock" => "Accent", _ => "" };
            var rect = new Rect(x, y, kwid, U - Gap);
            bool dim = sc == 0 && t.Length > 0;                     // Fn: не выбирается
            if (key.Length > 0)
            {
                dc.DrawRoundedRectangle(baseB, null, rect, r, r);
                dc.DrawRoundedRectangle(GV.A(this, key, c == "safe" ? 0.12 : 0.18), GV.P(GV.B(this, key), 1.6), rect, r, r);
            }
            else dc.DrawRoundedRectangle(baseB, dim ? faint : line, rect, r, r);
            if (t.Length > 0)
            {
                var ft = GV.Text(this, t, 10, key.Length > 0 ? GV.B(this, key) : dim ? GV.A(this, "Ink3", 0.5) : GV.B(this, "Ink3"), "TextFont", key.Length > 0);
                dc.DrawText(ft, new Point(x + kwid / 2 - ft.Width / 2, y + (U - Gap) / 2 - ft.Height / 2));
            }
            // Номер сочетания остаётся на своей клавише; у заблокированной клавиши номер не нужен (кроме Win — она и есть «4»).
            if (id.Length > 0 && c.Length > 0 && (!isBlocked || id == "win")) badges.Add((x + kwid - 2, y + 2, key, id switch { "ls" => 1, "rs" => 2, "nl" => 3, _ => 4 }));
            if (keyId is { } hit) hits.Add((new Rect(x * k, y * k, kwid * k, (U - Gap) * k), hit));
        }
        void Draw((string T, double W, string Id, int Sc)[][] rows, double ox, double oy)
        {
            for (int ri = 0; ri < rows.Length; ri++)
            {
                double x = ox;
                foreach (var (t, kw, id, sc) in rows[ri])
                {
                    if (sc >= 0) Key(t, kw, id, sc, x, oy + ri * U);
                    x += kw * U;
                }
            }
        }
        Draw(new[] { FKeys }, 4, 8);
        Draw(Main, 4, FRow);
        Draw(Pad, 4 + 15 * U + 14, FRow);
        foreach (var (x, y, key, n) in badges)
        {
            dc.DrawEllipse(GV.B(this, key), null, new Point(x, y), 8, 8);
            var t = GV.Text(this, n.ToString(CultureInfo.InvariantCulture), 10, baseB, "Din", true);
            dc.DrawText(t, new Point(x - t.Width / 2, y - t.Height / 2));
        }
        dc.Pop();
    }

    private KeyId? HitAt(Point p)
    {
        foreach (var (rect, key) in hits) if (rect.Contains(p)) return key;
        return null;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = Clickable && HitAt(e.GetPosition(this)) != null ? System.Windows.Input.Cursors.Hand : null;
    }

    private KeyId? pressed;

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        pressed = Clickable ? HitAt(e.GetPosition(this)) : null;
        if (pressed != null) { CaptureMouse(); e.Handled = true; }
    }

    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var down = pressed;
        pressed = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        // Щелчок — нажали и отпустили на одной клавише; отпускание после перетаскивания полосы прокрутки не считается.
        if (!Clickable || down == null || HitAt(e.GetPosition(this)) != down) return;
        e.Handled = true;
        KeyClicked?.Invoke(down.Value);
    }

    /// <summary>Мышь ловится по всей схеме, а не только по нарисованным линиям.</summary>
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);
}

/// <summary>
/// Шкала частоты опроса мыши (логарифмическая, 100–8000 Гц): мало / терпимо / хорошо / на любителя; булавка — последний замер.
/// </summary>
public sealed class PollScale : FrameworkElement
{
    public static readonly DependencyProperty RateProperty = DependencyProperty.Register(nameof(Rate), typeof(int), typeof(PollScale),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Последний замер, Гц; 0 — замера нет.</summary>
    public int Rate { get => (int)GetValue(RateProperty); set => SetValue(RateProperty, value); }

    public PollScale() { Height = 92; SnapsToDevicePixels = true; }

    private static double Lp(double hz) => Math.Log(hz / 100) / Math.Log(80);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w < 120) return;
        double X(double hz) => Math.Round(w * Math.Clamp(Lp(hz), 0, 1));
        const double top = 26, h = 12;
        double[] cuts = { 100, 200, 400, 1200, 8000 };
        var track = GV.B(this, "Track");
        Brush[] fills =
        {
            GV.B(this, "Warn"),
            null,
            GV.B(this, "Good"),
            GV.B(this, "LineStrong"),
        };
        dc.PushClip(new RectangleGeometry(new Rect(0, top, w, h), h / 2, h / 2));
        for (int i = 0; i < 4; i++)
        {
            double a = X(cuts[i]) + (i > 0 ? 1 : 0), b = X(cuts[i + 1]) - (i < 3 ? 1 : 0);
            var rect = new Rect(a, top, Math.Max(0, b - a), h);
            if (i == 1) { dc.DrawRectangle(track, null, rect); dc.DrawRectangle(GV.A(this, "Warn", 0.4), null, rect); }
            else dc.DrawRectangle(fills[i], null, rect);
        }
        dc.Pop();

        var ink3 = GV.B(this, "Ink3");
        foreach (int hz in new[] { 125, 250, 500, 1000, 2000, 4000, 8000 })
        {
            var t = GV.Text(this, hz.ToString(CultureInfo.InvariantCulture), 11, ink3, "Din");
            dc.DrawText(t, new Point(Math.Clamp(X(hz) - t.Width / 2, 0, Math.Max(0, w - t.Width)), top + h + 5));
        }
        string[] names = { L.T("мало"), L.T("терпимо"), L.T("хорошо · 500–1000"), L.T("на любителя: процессор нагружается сильнее") };
        for (int i = 0; i < 4; i++)
        {
            double a = X(cuts[i]), b = X(cuts[i + 1]);
            var t = GV.Text(this, names[i], 11.5, ink3);
            t.MaxTextWidth = Math.Max(10, b - a - 6);
            t.MaxLineCount = 1;
            t.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(t, new Point(a, top + h + 24));
        }

        if (Rate > 0)
        {
            double x = X(Rate);
            var ink = GV.B(this, "Ink1");
            var t = GV.Text(this, Rate.ToString(CultureInfo.InvariantCulture), 12, ink, "Din", true);
            dc.DrawText(t, new Point(Math.Clamp(x - t.Width / 2, 0, Math.Max(0, w - t.Width)), 0));
            dc.DrawRectangle(ink, null, new Rect(Math.Clamp(x - 1, 0, Math.Max(0, w - 2)), 16, 2, top + h - 14));
        }
    }
}

/// <summary>Скорость указателя: 20 делений, до текущего — тушью, текущее — акцентом.</summary>
public sealed class SpeedCells : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(SpeedCells),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public SpeedCells() { Height = 14; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        if (w < 40) return;
        double cell = (w - 19 * 3) / 20;
        for (int i = 0; i < 20; i++)
        {
            string key = Value <= 0 ? "Track" : i < Value - 1 ? "Ink2" : i == Value - 1 ? "Accent" : "Track";
            dc.DrawRectangle(GV.B(this, key), null, new Rect(Math.Round(i * (cell + 3)), 0, Math.Round(cell), ActualHeight));
        }
    }
}

// ============================================================ Заряд устройств

/// <summary>
/// Батарея-шкала: уровень заряда, отметки 10 % и 20 % (пороги уведомлений), подписи под ней.
/// Зелёный — норма, охра — 20 % и меньше, красный — 10 % и меньше; заряжается — сегментами.
/// </summary>
public sealed class BatteryCell : FrameworkElement
{
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(nameof(Percent), typeof(double), typeof(BatteryCell),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ChargingProperty = DependencyProperty.Register(nameof(Charging), typeof(bool), typeof(BatteryCell),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty WarnPctProperty = DependencyProperty.Register(nameof(WarnPct), typeof(int), typeof(BatteryCell),
        new FrameworkPropertyMetadata(20, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CritPctProperty = DependencyProperty.Register(nameof(CritPct), typeof(int), typeof(BatteryCell),
        new FrameworkPropertyMetadata(10, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public bool Charging { get => (bool)GetValue(ChargingProperty); set => SetValue(ChargingProperty, value); }
    /// <summary>Порог «напомнит перед игрой», %.</summary>
    public int WarnPct { get => (int)GetValue(WarnPctProperty); set => SetValue(WarnPctProperty, value); }
    /// <summary>Порог «предупредит во время игры», %.</summary>
    public int CritPct { get => (int)GetValue(CritPctProperty); set => SetValue(CritPctProperty, value); }

    public BatteryCell() { Height = 50; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 8;
        if (w < 60) return;
        const double h = 30;
        var strong = GV.B(this, "LineStrong");
        double r = GV.Corner(this, 6);
        dc.DrawRoundedRectangle(null, GV.P(strong, 2), new Rect(1, 1, w - 2, h - 2), r, r);
        dc.DrawRoundedRectangle(strong, null, new Rect(w + 2, 9, 5, 12), 1.5, 1.5);
        double inner = w - 10;
        double percent = Math.Clamp(Percent, 0, 100);
        bool charging = Charging;
        int warn = WarnPct, crit = CritPct;
        string key = charging ? "Good" : percent <= crit ? "Bad" : percent <= warn ? "Warn" : "Good";
        double lw = Math.Round(inner * percent / 100);
        if (lw > 0)
        {
            var fill = GV.B(this, key);
            if (charging)
            {
                var dim = GV.A(this, key, 0.7);
                for (double x = 0; x < lw; x += 12)
                {
                    dc.DrawRectangle(fill, null, new Rect(5 + x, 5, Math.Min(10, lw - x), h - 10));
                    if (x + 10 < lw) dc.DrawRectangle(dim, null, new Rect(5 + x + 10, 5, Math.Min(2, lw - x - 10), h - 10));
                }
            }
            else dc.DrawRoundedRectangle(fill, null, new Rect(5, 5, lw, h - 10), Math.Min(3, r), Math.Min(3, r));
        }
        var tick = GV.P(GV.B(this, "Ink3"), 1, new[] { 2.0, 2.0 });
        var ink3 = GV.B(this, "Ink3");
        foreach (int p in new[] { crit, warn })
        {
            double x = Math.Round(5 + inner * p / 100) + 0.5;
            dc.DrawLine(tick, new Point(x, -5), new Point(x, h + 5));
            var t = GV.Text(this, p.ToString(CultureInfo.InvariantCulture), 10.5, ink3, "Din");
            dc.DrawText(t, new Point(x - t.Width / 2, h + 5));
        }
        var end = GV.Text(this, "100 %", 10.5, ink3, "Din");
        dc.DrawText(end, new Point(w - end.Width, h + 5));
    }
}
