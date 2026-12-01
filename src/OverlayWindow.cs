using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// Окно оверлея: без рамки, прозрачное, поверх всех, не в панели задач и не в Alt+Tab (WS_EX_TOOLWINDOW), не забирает фокус
/// (WS_EX_NOACTIVATE) и пропускает мышь насквозь (WS_EX_TRANSPARENT | WS_EX_LAYERED). Это обычное окно программы
/// «Пульс ПК» — в процесс игры ничего не встраивается. Где стоять и когда быть видимым, решает служба Overlay.
/// </summary>
public sealed class OverlayWindow : Window
{
    public OverlayView View { get; } = new();
    public IntPtr Handle { get; private set; }

    public OverlayWindow()
    {
        Title = L.T("Пульс ПК — оверлей");
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000; Top = -32000;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        // Прозрачное окно Windows рисует без ClearType: сглаживание оттенками серого чище на любой картинке под ним.
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        Content = View;
        SourceInitialized += (_, _) => MakeToolWindow();
    }

    public IntPtr EnsureHandle()
    {
        Handle = new WindowInteropHelper(this).EnsureHandle();
        return Handle;
    }

    private void MakeToolWindow()
    {
        var h = new WindowInteropHelper(this).Handle;
        Handle = h;
        long ex = GetWindowLongPtr(h, GwlExStyle).ToInt64();
        ex |= WsExToolWindow | WsExNoActivate | WsExTransparent | WsExLayered | WsExTopmost;
        ex &= ~WsExAppWindow;
        SetWindowLongPtr(h, GwlExStyle, new IntPtr(ex));
        HwndSource.FromHwnd(h)?.AddHook(Hook);
    }

    // Щелчок не активирует окно, мышь проходит насквозь — даже если Windows всё же спросит.
    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseActivate = 0x21, MaNoActivate = 3, WmNcHitTest = 0x84, HtTransparent = -1;
        if (msg == WmMouseActivate) { handled = true; return new IntPtr(MaNoActivate); }
        if (msg == WmNcHitTest) { handled = true; return new IntPtr(HtTransparent); }
        return IntPtr.Zero;
    }

    private const int GwlExStyle = -20;
    private const long WsExTopmost = 0x8, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}

/// <summary>
/// Табличка оверлея — тот же элемент в окне оверлея, в предпросмотре и в плитках наборов раздела «Оверлей».
/// Вид задают настройки: подложка (нет / плашка / капсула / чипы), подписи (коротко / значки / без), раскладка (строкой /
/// столбиком / компактно), четыре размера, шрифт и цвет цифр, раскраска (только тревога / светофор / без цвета), обводка.
/// Не зависит от темы программы (поверх игры всегда тёмная подложка). Без анимаций; красное всегда со знаком ▼,
/// чтобы читалось не только цветом. Полупрозрачной бывает только подложка, текст — всегда сплошной.
/// </summary>
public sealed class OverlayView : Border
{
    private static readonly Brush LabelBrush = Frozen(Theme.DarkColorOf("Ink2"));
    private static readonly Brush AlarmBrush = Frozen(Theme.DarkColorOf("Accent"));
    // Светофор: обычный и для дальтоников (голубой / жёлтый / оранжевый — различаются и по яркости).
    private static readonly Brush GoodBrush = Frozen(Color.FromRgb(0x5B, 0xE0, 0x8A)), WarnBrush = Frozen(Color.FromRgb(0xF5, 0xC5, 0x42)), BadBrush = Frozen(Color.FromRgb(0xFF, 0x5E, 0x57));
    private static readonly Brush CbGoodBrush = Frozen(Color.FromRgb(0x56, 0xB4, 0xE9)), CbWarnBrush = Frozen(Color.FromRgb(0xF0, 0xE4, 0x42)), CbBadBrush = Frozen(Color.FromRgb(0xFF, 0x8A, 0x3D));

    /// <summary>Цвета цифр на выбор (сплошные, хорошо читаются на тёмной подложке и с обводкой).</summary>
    public static Color InkColor(string ink) => ink switch
    {
        "warm" => Color.FromRgb(0xF6, 0xE7, 0xCF),
        "green" => Color.FromRgb(0x7C, 0xFC, 0x9A),
        "cyan" => Color.FromRgb(0x7F, 0xE3, 0xF0),
        "yellow" => Color.FromRgb(0xFF, 0xE2, 0x7A),
        "pink" => Color.FromRgb(0xFF, 0x9C, 0xCF),
        _ => Theme.DarkColorOf("Ink1"),
    };

    /// <summary>Размер: число, подпись, поля, промежуток между показаниями, график.</summary>
    private readonly record struct Metrics(double Value, double Label, double PadX, double PadY, double Gap, double GraphW, double GraphH);

    private static Metrics For(string size) => size switch
    {
        "s" => new(14, 9, 8, 5, 12, 72, 15),
        "l" => new(26, 12, 14, 10, 22, 132, 28),
        "xl" => new(34, 14, 18, 12, 28, 170, 36),
        _ => new(18, 10, 10, 7, 16, 96, 20),
    };

    /// <summary>
    /// Табличка в стиле оформления (набор «Как в программе» при выбранном стиле, как на утверждённой странице стилей):
    /// подложка и рамка стиля, цвет подписей, у «Аркады» — мятные цифры FPS, у «Вулкана» — тлеющая нижняя кромка,
    /// у «Сакуры» — скругление, у «Орбиты» — угловые скобки. Цвета тревоги и светофора — общие, как у всех наборов.
    /// </summary>
    private sealed record Skin(Color Base, Color Line, double LineAlpha, Color Label, Color? Fps, double Round, Color? Bottom, bool Brackets);

    private static Skin SkinOf(OverlayOptions o)
    {
        if (o.Preset != "app" || Theme.Style == null) return null;
        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        return Theme.Style.Id switch
        {
            "arcade" => new Skin(C("#140F1F"), C("#5FE3C4"), 0.45, C("#A194B7"), C("#5FE3C4"), 0, null, false),
            "sakura" => new Skin(C("#1D1519"), C("#F07AA6"), 0.4, C("#AA919B"), null, 12, null, false),
            "volcano" => new Skin(C("#151112"), C("#382F2E"), 1, C("#A6958A"), null, 4, C("#FF7A3A"), false),
            "orbit" => new Skin(C("#0A0F15"), C("#3A4856"), 0, C("#7F91A0"), null, 0, null, true),
            _ => null,
        };
    }

    private Skin skin;
    private Brush labelBrush = LabelBrush, fpsBrush;

    private string built;
    private Metrics m;
    private OverlayOptions look = new();
    private Brush ink, unit, good, warn, bad;
    private FontFamily font;
    private FontWeight weight;
    private readonly List<(OverlayItem Item, TextBlock Value)> values = new();
    private FrameGraph graph;
    private BatteryStrip battery;

    private static Brush Frozen(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    /// <summary>Для самопроверки: текст всех значений таблички и их кусочки (Run).</summary>
    internal (string Text, List<Run> Runs) TestValues() =>
        (string.Join(" | ", values.Select(v => string.Concat(v.Value.Inlines.OfType<Run>().Select(r => r.Text)))),
         values.SelectMany(v => v.Value.Inlines.OfType<Run>()).ToList());

    /// <summary>Показать числа. Табличка пересобирается, только если поменялись настройки вида или язык.</summary>
    public void Show(OverlayReading r, OverlayOptions o)
    {
        var map = o.LookMap();
        string key = string.Join("|", map.Select(kv => kv.Key + "=" + kv.Value)) + "|" + string.Join(",", o.Items) + "|" + o.ColorBlind + "|" + L.Code + "|" + r.Note;
        if (key != built) Build(o, key, r.Note);
        foreach (var (item, tb) in values) Fill(tb, Overlay.Segments(item, r, look), m.Value, fps: item == OverlayItem.Fps);
        graph?.SetData(r.FrameMs);
        battery?.SetData(r.Charges);
    }

    private void Build(OverlayOptions o, string key, string note)
    {
        built = key;
        look = o.Clone();
        m = For(o.Size);
        values.Clear();
        graph = null;
        battery = null;
        skin = SkinOf(o);
        labelBrush = skin != null ? Frozen(skin.Label) : LabelBrush;
        ink = Frozen(InkColor(o.Ink));
        unit = o.Ink == "white" ? labelBrush : Frozen(Mix(InkColor(o.Ink), Theme.DarkColorOf("Ink2"), 0.45));
        fpsBrush = skin?.Fps is Color fc && o.Ink == "white" ? Frozen(fc) : null;
        (good, warn, bad) = o.ColorBlind ? (CbGoodBrush, CbWarnBrush, CbBadBrush) : (GoodBrush, WarnBrush, o.Colors == "traffic" ? BadBrush : AlarmBrush);
        (font, weight) = o.Font switch
        {
            "segoe" => (new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.SemiBold),
            "mono" => (new FontFamily("Consolas"), FontWeights.Bold),
            _ => (new FontFamily("Bahnschrift"), FontWeights.SemiBold),
        };

        double alpha = Math.Clamp(o.Opacity, 30, 100) / 100.0;
        bool plate = o.Backing is "plate" or "capsule";
        Background = plate ? Frozen(skin?.Base ?? Theme.DarkColorOf("Base"), alpha) : Brushes.Transparent;
        BorderBrush = plate && o.Border ? Frozen(skin?.Line ?? Theme.DarkColorOf("LineStrong"), alpha * (skin?.LineAlpha ?? 1)) : null;
        BorderThickness = plate && o.Border ? new Thickness(1, 1, 1, skin?.Bottom != null ? 2 : 1) : new Thickness(0);
        if (plate && o.Border && skin?.Bottom is Color bottom)
        {
            // Нижняя кромка своим цветом: рамка — градиентом с резкой границей у самого низа.
            double h = 1.0 - 2.0 / Math.Max(24, m.Value * 2 + m.PadY * 2);
            var edge = Frozen(skin.Line, alpha);
            BorderBrush = new LinearGradientBrush(new GradientStopCollection
            {
                new(((SolidColorBrush)edge).Color, 0), new(((SolidColorBrush)edge).Color, h), new(bottom, h), new(bottom, 1),
            }, 90);
            BorderBrush.Freeze();
        }
        CornerRadius = new CornerRadius(o.Backing == "capsule" ? Math.Min(m.Value * 0.9 + m.PadY, 24) : plate && skin != null ? skin.Round : o.Round && plate ? 8 : 0);
        Padding = o.Backing == "plate" || o.Backing == "capsule"
            ? new Thickness(o.Backing == "capsule" ? m.PadX * 1.6 : m.PadX, m.PadY, o.Backing == "capsule" ? m.PadX * 1.6 : m.PadX, m.PadY)
            : new Thickness(2);
        SnapsToDevicePixels = true;

        var items = o.Items.Distinct().ToList();
        var cells = items.Select(i => (Item: i, Label: MakeLabel(i), Value: MakeValue(i, o.Column ? HorizontalAlignment.Right : HorizontalAlignment.Left))).ToList();

        if (o.Column)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < cells.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var row = Chip(Pair(cells[i].Label, cells[i].Value, column: true), i, cells.Count, vertical: true);
                Grid.SetRow(row, i); Grid.SetColumnSpan(row, 2);
                grid.Children.Add(row);
            }
            Child = grid;
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < cells.Count; i++)
                row.Children.Add(Chip(o.Layout == "compact" ? Inline(cells[i].Label, cells[i].Value) : Stack(cells[i].Label, cells[i].Value), i, cells.Count, vertical: false));
            Child = row;
        }
        if (!string.IsNullOrEmpty(note) && Child != null) { var table = Child; Child = null; Child = WithNote(table, note); }
        if (o.OutlineOn && o.Backing == "none" && Child != null) Child.Effect = HaloEffect;
        if (skin?.Brackets == true && plate && Child != null) { var inner = Child; Child = null; Child = Brackets(inner, Frozen(skin.Line)); }
    }

    /// <summary>Табличка и строка пояснения под ней: ширина — не больше, чем у широкой таблички, длинный текст переносится.</summary>
    private FrameworkElement WithNote(UIElement table, string note)
    {
        var tb = new TextBlock
        {
            Text = note, TextWrapping = TextWrapping.Wrap, MaxWidth = m.Value * 13,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontWeight = FontWeights.SemiBold, FontSize = m.Label + 2,
            Foreground = labelBrush, HorizontalAlignment = HorizontalAlignment.Left,
        };
        FrameworkElement line = tb;
        if (look.Backing == "chips")
        {
            double alpha = Math.Clamp(look.Opacity, 30, 100) / 100.0;
            line = new Border
            {
                Child = tb, HorizontalAlignment = HorizontalAlignment.Left, Background = Frozen(Theme.DarkColorOf("Base"), alpha),
                BorderBrush = look.Border ? Frozen(Theme.DarkColorOf("LineStrong"), alpha) : null, BorderThickness = new Thickness(look.Border ? 1 : 0),
                CornerRadius = new CornerRadius(look.Round ? 6 : 2), Padding = new Thickness(m.PadX * 0.8, m.PadY * 0.6, m.PadX * 0.8, m.PadY * 0.6),
            };
        }
        else Outline(tb);
        line.Margin = new Thickness(0, m.PadY, 0, 0);
        var p = new StackPanel();
        p.Children.Add(table);
        p.Children.Add(line);
        return p;
    }

    /// <summary>Угловые скобки «Орбиты»: по уголку слева сверху и справа снизу, на краю подложки (поверх отступа).</summary>
    private FrameworkElement Brackets(UIElement content, Brush stroke)
    {
        var g = new Grid();
        g.Children.Add(content);
        foreach (bool first in new[] { true, false })
        {
            var corner = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(first ? "M0,7 L0,0 L7,0" : "M0,7 L7,7 L7,0"), Stroke = stroke, StrokeThickness = 1.2,
                Width = 7, Height = 7, Stretch = Stretch.None, SnapsToDevicePixels = true,
                HorizontalAlignment = first ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = first ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                Margin = first ? new Thickness(-Padding.Left + 1, -Padding.Top + 1, 0, 0) : new Thickness(0, 0, -Padding.Right + 1, -Padding.Bottom + 1),
                IsHitTestVisible = false,
            };
            g.Children.Add(corner);
        }
        return g;
    }

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Обёртка показания: у «чипов» — своя плашка, у остальных — отступ между показаниями.</summary>
    private FrameworkElement Chip(FrameworkElement content, int index, int count, bool vertical)
    {
        double gap = look.Backing == "chips" ? m.Gap * 0.4 : m.Gap;
        var margin = vertical
            ? new Thickness(0, index == 0 ? 0 : (look.Backing == "chips" ? gap : m.Value * 0.12), 0, 0)
            : new Thickness(index == 0 ? 0 : gap, 0, 0, 0);
        if (look.Backing != "chips") { content.Margin = margin; if (look.OutlineOn) content.Effect = CellEffect; return content; }
        double alpha = Math.Clamp(look.Opacity, 30, 100) / 100.0;
        return new Border
        {
            Child = content, Margin = margin,
            Background = Frozen(Theme.DarkColorOf("Base"), alpha),
            BorderBrush = look.Border ? Frozen(Theme.DarkColorOf("LineStrong"), alpha) : null,
            BorderThickness = new Thickness(look.Border ? 1 : 0),
            CornerRadius = new CornerRadius(look.Round ? 6 : 2),
            Padding = new Thickness(m.PadX * 0.8, m.PadY * 0.6, m.PadX * 0.8, m.PadY * 0.6),
            SnapsToDevicePixels = true,
        };
    }

    /// <summary>Строкой: подпись над числом.</summary>
    private static FrameworkElement Stack(FrameworkElement label, FrameworkElement value)
    {
        var cell = new StackPanel();
        if (label != null) cell.Children.Add(label);
        cell.Children.Add(value);
        return cell;
    }

    /// <summary>Компактно: подпись слева от числа, в одну строку.</summary>
    private FrameworkElement Inline(FrameworkElement label, FrameworkElement value)
    {
        var cell = new StackPanel { Orientation = Orientation.Horizontal };
        if (label != null)
        {
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, m.Label * 0.5, 0);
            cell.Children.Add(label);
        }
        value.VerticalAlignment = VerticalAlignment.Center;
        cell.Children.Add(value);
        return cell;
    }

    /// <summary>Столбиком: подпись слева, число справа.</summary>
    private FrameworkElement Pair(FrameworkElement label, FrameworkElement value, bool column)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "L" });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (label != null)
        {
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, m.Gap, 0);
            g.Children.Add(label);
        }
        Grid.SetColumn(value, 1);
        g.Children.Add(value);
        Grid.SetIsSharedSizeScope(g, false);
        return g;
    }

    private FrameworkElement MakeLabel(OverlayItem item)
    {
        if (look.Labels == "none") return null;
        if (look.Labels == "icons")
        {
            if (item == OverlayItem.Battery) return null;      // у заряда значки устройств уже есть
            var icon = new System.Windows.Shapes.Path
            {
                Data = Overlay.Icon(item), Stroke = labelBrush, StrokeThickness = 1.5, Stretch = Stretch.Uniform,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Width = m.Label * 1.45, Height = m.Label * 1.45, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, m.Label * 0.2),
            };
            Outline(icon);
            return icon;
        }
        var tb = new TextBlock
        {
            Text = Overlay.Label(item),
            FontFamily = new FontFamily("Bahnschrift"), FontWeight = FontWeights.SemiBold, FontSize = m.Label,
            Foreground = labelBrush,
            Margin = new Thickness(0, 0, 0, m.Label * 0.1),
        };
        Outline(tb);
        return tb;
    }

    /// <summary>Обводка: тёмный ореол вокруг цифр и подписей — без подложки цифры не теряются на снегу и небе.</summary>
    private void Outline(UIElement e)
    {
        if (!look.OutlineOn) return;
        e.Effect = OutlineEffect;
    }

    // Обводка в три слоя (тени складываются): у надписи и у ячейки — плотный тёмный край, у всей таблички — мягкий ореол.
    // Одна тень WPF с маленьким размытием получается слишком бледной, на снегу цифры всё равно терялись.
    private static readonly System.Windows.Media.Effects.DropShadowEffect OutlineEffect = MakeOutline(2, 1);
    private static readonly System.Windows.Media.Effects.DropShadowEffect CellEffect = MakeOutline(2.5, 1);
    private static readonly System.Windows.Media.Effects.DropShadowEffect HaloEffect = MakeOutline(7, 0.7);
    private static System.Windows.Media.Effects.DropShadowEffect MakeOutline(double blur, double opacity)
    {
        var fx = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = blur, Opacity = opacity, RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality };
        fx.Freeze();
        return fx;
    }

    private FrameworkElement MakeValue(OverlayItem item, HorizontalAlignment align)
    {
        if (item == OverlayItem.FrameGraph)
        {
            graph = new FrameGraph(look.Graph, InkColor(look.Ink), look.Colors == "none" ? InkColor(look.Ink) : ((SolidColorBrush)bad).Color)
            { Width = m.GraphW, Height = m.Value * 1.05, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };
            Outline(graph);
            return graph;
        }
        if (item == OverlayItem.Battery)
        {
            battery = new BatteryStrip(m.Value, ink, unit, look.Colors == "none" ? ink : bad, font, weight) { HorizontalAlignment = align };
            Outline(battery);
            return battery;
        }
        var tb = new TextBlock
        {
            FontFamily = font, FontWeight = weight, FontSize = m.Value, Foreground = ink,
            HorizontalAlignment = align, TextAlignment = align == HorizontalAlignment.Right ? TextAlignment.Right : TextAlignment.Left,
        };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        // Ширина — по самому широкому значению (со знаком ▼, если показание бывает красным): цифры меняются, а табличка не «прыгает».
        Fill(tb, Overlay.Widest(item), m.Value, widest: CanBeRed(item));
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        tb.MinWidth = Math.Ceiling(tb.DesiredSize.Width);
        Outline(tb);
        values.Add((item, tb));
        return tb;
    }

    private bool CanBeRed(OverlayItem item) => item is OverlayItem.Fps or OverlayItem.Gpu or OverlayItem.Ping
        || (item == OverlayItem.Low1 && look.Colors == "traffic");

    private Brush ColorOf(Overlay.Seg s) => look.Colors switch
    {
        "traffic" => s.Level switch { Overlay.Lv.Good => good, Overlay.Lv.Warn => warn, Overlay.Lv.Bad => bad, _ => ink },
        "none" => ink,
        _ => s.Alarm ? bad : ink,
    };

    private bool Down(Overlay.Seg s) => look.Colors == "traffic" ? s.Level == Overlay.Lv.Bad : s.Alarm;

    /// <summary>Один кусок строки таблички: текст, размер (NaN — как у строки), цвет (null — как у строки), по центру строки или по базовой линии.</summary>
    private readonly record struct Piece(string Text, double Size, Brush Brush, bool Center);

    private readonly List<Piece> pieces = new();

    /// <summary>
    /// Значения таблички — раз в 500 мс. Кусочки текста (Run) не создаются заново, если их столько же и они так же выровнены:
    /// меняются только текст, размер и цвет (разбор Михаила, P-05).
    /// </summary>
    private void Fill(TextBlock tb, Overlay.Seg[] segs, double size, bool widest = false, bool fps = false)
    {
        pieces.Clear();
        for (int i = 0; i < segs.Length; i++)
        {
            var s = segs[i];
            var brush = ColorOf(s);
            if (fps && i == 0 && fpsBrush != null && brush == ink) brush = fpsBrush;     // «Аркада»: FPS как на табло
            if (i > 0) pieces.Add(new Piece(" ", double.NaN, null, false));
            if (Down(s) || (widest && i == 0))
                pieces.Add(new Piece("▼ ", size * 0.55, widest && !Down(s) ? Brushes.Transparent : brush, true));
            pieces.Add(new Piece(s.Text, double.NaN, brush, false));
            if (s.Unit.Length > 0)
                pieces.Add(new Piece(" " + s.Unit, size * 0.62, brush == ink ? unit : brush, false));
        }

        var runs = tb.Inlines.OfType<Run>().ToList();
        bool same = runs.Count == tb.Inlines.Count && runs.Count == pieces.Count;
        for (int i = 0; same && i < pieces.Count; i++)
            same = (runs[i].BaselineAlignment == BaselineAlignment.Center) == pieces[i].Center;
        if (!same)
        {
            tb.Inlines.Clear();
            runs.Clear();
            foreach (var p in pieces)
            {
                var r = new Run();
                if (p.Center) r.BaselineAlignment = BaselineAlignment.Center;
                tb.Inlines.Add(r);
                runs.Add(r);
            }
        }
        for (int i = 0; i < pieces.Count; i++)
        {
            var (text, sz, brush, _) = pieces[i];
            var r = runs[i];
            if (r.Text != text) r.Text = text;
            if (double.IsNaN(sz)) { if (r.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue) r.ClearValue(TextElement.FontSizeProperty); }
            else if (r.FontSize != sz) r.FontSize = sz;
            if (brush == null) { if (r.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue) r.ClearValue(TextElement.ForegroundProperty); }
            else if (!ReferenceEquals(r.Foreground, brush)) r.Foreground = brush;
        }
    }
}

/// <summary>
/// Заряд устройств в табличке: значок типа (гарнитура, мышь, клавиатура, геймпад), проценты и молния «заряжается».
/// Красным — 15 % и ниже, если устройство не на зарядке. Перестраивается, только когда меняются сами числа.
/// </summary>
public sealed class BatteryStrip : StackPanel
{
    private readonly double size;
    private readonly Brush value, unit, alarm;
    private readonly FontFamily font;
    private readonly FontWeight weight;
    private string shown;

    public BatteryStrip(double size, Brush value, Brush unit, Brush alarm, FontFamily font = null, FontWeight? weight = null)
    {
        this.size = size; this.value = value; this.unit = unit; this.alarm = alarm;
        this.font = font ?? new FontFamily("Bahnschrift");
        this.weight = weight ?? FontWeights.SemiBold;
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        SnapsToDevicePixels = true;
    }

    public void SetData(DeviceCharge[] charges)
    {
        charges ??= Array.Empty<DeviceCharge>();
        string sig = string.Join(";", charges.Select(c => $"{c.Kind}:{c.Percent}:{c.Charging}:{c.Approx}"));
        if (sig == shown) return;
        shown = sig;
        Children.Clear();
        if (charges.Length == 0)
        {
            Children.Add(Text(Overlay.Dash, value));
            return;
        }
        for (int i = 0; i < charges.Length; i++)
        {
            var c = charges[i];
            bool low = DeviceBattery.IsLow(c);
            var brush = low ? alarm : value;
            Children.Add(new System.Windows.Shapes.Path
            {
                Data = DeviceBattery.Icon(c.Kind), Stroke = brush, StrokeThickness = Math.Max(1.1, size / 13),
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.Uniform, Width = size * 0.92, Height = size * 0.92, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(i == 0 ? 0 : size * 0.6, 0, size * 0.22, 0),
            });
            var tb = Text((low ? "▼ " : "") + (c.Approx ? "≈" : "") + Overlay.Whole(c.Percent ?? double.NaN), brush);
            tb.Inlines.Add(new Run(" %") { FontSize = size * 0.62, Foreground = low ? alarm : unit });
            Children.Add(tb);
            if (c.Charging == true)
                Children.Add(new System.Windows.Shapes.Path
                {
                    Data = DeviceBattery.BoltIcon, Fill = unit, Stretch = Stretch.Uniform, Width = size * 0.5, Height = size * 0.62,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(size * 0.12, 0, 0, 0),
                });
        }
    }

    private TextBlock Text(string text, Brush brush)
    {
        var tb = new TextBlock { FontFamily = font, FontWeight = weight, FontSize = size, Foreground = brush, VerticalAlignment = VerticalAlignment.Center };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        tb.Inlines.Add(new Run(text));
        return tb;
    }
}

/// <summary>
/// Мини-график времени кадра за ~10 с: в каждом отрезке — самый долгий кадр. Пунктир — обычное время кадра,
/// отметки цветом тревоги — рывки (кадр вдвое дольше обычного и дольше хотя бы на 8 мс, как в отчёте о сессии).
/// Вид: линия, линия с заливкой или столбики.
/// </summary>
public sealed class FrameGraph : FrameworkElement
{
    private readonly Pen linePen, normalPen, spikePen;
    private readonly Brush fill, bars, spikeBars;
    private readonly string style;
    private float[] data = Array.Empty<float>();
    private float[] work = Array.Empty<float>();      // разбор Михаила, P-04: без LINQ и новых массивов на каждом обновлении

    public FrameGraph() : this("line", Theme.DarkColorOf("Ink1"), Theme.DarkColorOf("Accent")) { }

    public FrameGraph(string style, Color ink, Color spike)
    {
        this.style = style ?? "line";
        linePen = MakePen(ink, 1.2);
        normalPen = MakePen(Theme.DarkColorOf("Ink4"), 1, dashed: true);
        spikePen = MakePen(spike, 1.6);
        fill = Freeze(new SolidColorBrush(Color.FromArgb(0x55, ink.R, ink.G, ink.B)));
        bars = Freeze(new SolidColorBrush(ink));
        spikeBars = Freeze(new SolidColorBrush(spike));
    }

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private static Pen MakePen(Color c, double w, bool dashed = false)
    {
        var p = new Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Round };
        if (dashed) p.DashStyle = new DashStyle(new double[] { 2, 2 }, 0);
        p.Freeze();
        return p;
    }

    public void SetData(float[] frameMs)
    {
        frameMs ??= Array.Empty<float>();
        if (frameMs.AsSpan().SequenceEqual(data)) return;      // то же самое (кадров не было) — не перерисовывать
        data = frameMs;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (work.Length < data.Length) work = new float[data.Length];
        int valid = 0;
        foreach (float v in data) if (!float.IsNaN(v) && v > 0) work[valid++] = v;
        if (valid < 2)
        {
            dc.DrawLine(normalPen, new Point(0, h / 2), new Point(w, h / 2));
            return;
        }
        Array.Sort(work, 0, valid);
        double normal = work[valid / 2];
        double top = Math.Max(work[valid - 1], normal * 2.5) * 1.05;
        double Y(double v) => h - Math.Min(v, top) / top * (h - 1) - 0.5;
        double step = data.Length > 1 ? w / (data.Length - 1) : w;

        if (style == "bars")
        {
            double bw = Math.Max(1, w / data.Length - 1);
            for (int i = 0; i < data.Length; i++)
            {
                float v = data[i];
                if (float.IsNaN(v) || v <= 0) continue;
                double x = i * (w / data.Length), y = Y(v);
                dc.DrawRectangle(FpsCapture.IsStutter(v, normal) ? spikeBars : bars, null, new Rect(x, y, bw, Math.Max(1, h - y)));
            }
            dc.DrawLine(normalPen, new Point(0, Y(normal)), new Point(w, Y(normal)));
            return;
        }

        dc.DrawLine(normalPen, new Point(0, Y(normal)), new Point(w, Y(normal)));
        var geo = new StreamGeometry();
        var area = style == "fill" ? new StreamGeometry() : null;
        using (var g = geo.Open())
        using (var a = area?.Open())
        {
            bool open = false;
            Point last = default;
            for (int i = 0; i < data.Length; i++)
            {
                float v = data[i];
                if (float.IsNaN(v) || v <= 0)
                {
                    if (open && a != null) { a.LineTo(new Point(last.X, h), false, false); }
                    open = false;
                    continue;
                }
                var p = new Point(i * step, Y(v));
                if (!open)
                {
                    g.BeginFigure(p, false, false);
                    if (a != null) { a.BeginFigure(new Point(p.X, h), true, true); a.LineTo(p, false, false); }
                    open = true;
                }
                else { g.LineTo(p, true, true); a?.LineTo(p, false, false); }
                last = p;
            }
            if (open && a != null) a.LineTo(new Point(last.X, h), false, false);
        }
        geo.Freeze();
        if (area != null) { area.Freeze(); dc.DrawGeometry(fill, null, area); }
        dc.DrawGeometry(null, linePen, geo);
        for (int i = 0; i < data.Length; i++)
        {
            float v = data[i];
            if (!float.IsNaN(v) && FpsCapture.IsStutter(v, normal))
                dc.DrawLine(spikePen, new Point(i * step, Y(normal)), new Point(i * step, Y(v)));
        }
    }
}
