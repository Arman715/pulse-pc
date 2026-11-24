using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Наглядные части страниц «Очистка», «Оптимизация», «Автозагрузка» и «Установленные программы» (макет c-clean-tune):
/// раскладки, которые складываются в одну колонку на узком окне, полосы-сечения со штриховкой, клетки счёта, конвертеры.
/// Всё рисуется по данным (OnRender), без таймеров; цвета — кисти темы.
/// </summary>
internal static class CInk
{
    public static Brush B(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;

    public static Color C(string key) => B(key) is SolidColorBrush s ? s.Color : Colors.Transparent;

    /// <summary>Смесь двух цветов темы (t — доля второго), замороженная кисть.</summary>
    public static Brush Mix(string a, string b, double t)
    {
        Color x = C(a), y = C(b);
        var brush = new SolidColorBrush(Color.FromRgb((byte)(x.R + (y.R - x.R) * t), (byte)(x.G + (y.G - x.G) * t), (byte)(x.B + (y.B - x.B) * t)));
        brush.Freeze();
        return brush;
    }

    public static Pen Pen(string key, double w)
    {
        var p = new Pen(B(key), w);
        p.Freeze();
        return p;
    }

    /// <summary>
    /// Образец штриховки участка полосы по порядку размера (как SegmentBar.Pattern, но цветом страниц: отмеченное — акцент,
    /// неотмеченное — сильная линия). Тем же образцом рисуется квадратик у карточки категории.
    /// </summary>
    public static Brush Pattern(int index, bool on)
    {
        string key = on ? "Accent" : "LineStrong";
        Brush ink = B(key);
        var pen = new Pen(ink, 1.6);
        var g = new GeometryGroup();
        double s;
        switch (index % 8)
        {
            case 0: return ink;
            case 1: s = 5; g.Children.Add(new LineGeometry(new Point(0, s), new Point(s, 0))); g.Children.Add(new LineGeometry(new Point(-1, 1), new Point(1, -1))); g.Children.Add(new LineGeometry(new Point(s - 1, s + 1), new Point(s + 1, s - 1))); break;
            case 2: s = 5; g.Children.Add(new LineGeometry(new Point(0, 0), new Point(s, s))); break;
            case 3: s = 4; g.Children.Add(new LineGeometry(new Point(1, 0), new Point(1, s))); break;
            case 4: return Mix(on ? "Accent" : "LineStrong", "Track", 0.45);
            case 5: s = 4; g.Children.Add(new LineGeometry(new Point(0, 1), new Point(s, 1))); break;
            case 6: s = 5; g.Children.Add(new EllipseGeometry(new Point(2.5, 2.5), 1.2, 1.2)); break;
            default: s = 3; pen = new Pen(ink, 0.9); g.Children.Add(new LineGeometry(new Point(0, s), new Point(s, 0))); break;
        }
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(B("Track"), null, new RectangleGeometry(new Rect(0, 0, s, s))));
        drawing.Children.Add(new GeometryDrawing(index % 8 == 6 ? ink : null, pen, g));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, s, s), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, s, s), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>Косая штриховка акцентом поверх дорожки — «что добавит очистка» на шкале диска.</summary>
    public static Brush Gain()
    {
        var d = new DrawingGroup();
        d.Children.Add(new GeometryDrawing(B("Track"), null, new RectangleGeometry(new Rect(0, 0, 6, 6))));
        var g = new GeometryGroup();
        g.Children.Add(new LineGeometry(new Point(0, 6), new Point(6, 0)));
        g.Children.Add(new LineGeometry(new Point(-1, 1), new Point(1, -1)));
        g.Children.Add(new LineGeometry(new Point(5, 7), new Point(7, 5)));
        d.Children.Add(new GeometryDrawing(null, new Pen(B("Accent"), 2.2), g));
        var brush = new DrawingBrush(d) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 6, 6), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 6, 6), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Сетка карточек: столько колонок, сколько помещается при ширине колонки не меньше MinColumnWidth (не больше MaxColumns),
/// колонки равной ширины, высота строки — по самой высокой карточке. Скрытые элементы места не занимают.
/// </summary>
public sealed class AutoGrid : Panel
{
    public double MinColumnWidth { get; set; } = 320;
    public int MaxColumns { get; set; } = 2;
    public double ColumnGap { get; set; } = 10;
    public double RowGap { get; set; } = 10;
    /// <summary>Строки одинаковой высоты по всей сетке (плитки игр).</summary>
    public bool StretchRows { get; set; } = true;

    private int Columns(double width)
    {
        if (double.IsInfinity(width) || width <= 0) return 1;
        int n = (int)Math.Floor((width + ColumnGap) / (MinColumnWidth + ColumnGap));
        return Math.Clamp(n, 1, Math.Max(1, MaxColumns));
    }

    private List<UIElement> Visible() => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

    protected override Size MeasureOverride(Size available)
    {
        var kids = Visible();
        foreach (UIElement c in InternalChildren) if (c.Visibility == Visibility.Collapsed) c.Measure(new Size(0, 0));
        double width = double.IsInfinity(available.Width) ? MinColumnWidth * MaxColumns : available.Width;
        int cols = Columns(width);
        double colW = Math.Max(0, (width - ColumnGap * (cols - 1)) / cols);
        double h = 0;
        for (int i = 0; i < kids.Count; i += cols)
        {
            double row = 0;
            for (int j = i; j < Math.Min(i + cols, kids.Count); j++)
            {
                kids[j].Measure(new Size(colW, double.PositiveInfinity));
                row = Math.Max(row, kids[j].DesiredSize.Height);
            }
            h += row + (i > 0 ? RowGap : 0);
        }
        return new Size(double.IsInfinity(available.Width) ? width : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = Visible();
        int cols = Columns(final.Width);
        double colW = Math.Max(0, (final.Width - ColumnGap * (cols - 1)) / cols);
        double y = 0;
        for (int i = 0; i < kids.Count; i += cols)
        {
            double row = 0;
            for (int j = i; j < Math.Min(i + cols, kids.Count); j++) row = Math.Max(row, kids[j].DesiredSize.Height);
            for (int j = i; j < Math.Min(i + cols, kids.Count); j++)
                kids[j].Arrange(new Rect((j - i) * (colW + ColumnGap), y, colW, StretchRows ? row : kids[j].DesiredSize.Height));
            y += row + RowGap;
        }
        return final;
    }
}

/// <summary>
/// Две колонки в пропорции Ratio : 1 (левая шире); уже StackBelow — одна под другой. Если правая скрыта, левая — во всю ширину.
/// Третья и следующие дочерние — тоже справа, под второй (так в «Оптимизации» справа «Перед игрой»).
/// </summary>
public sealed class SplitPanel : Panel
{
    public double Ratio { get; set; } = 1.5;
    public double Gap { get; set; } = 18;
    public double StackBelow { get; set; } = 900;
    public double MinRight { get; set; } = 280;

    private bool Stacked(double w) => double.IsInfinity(w) || w < StackBelow;

    private (double L, double R) Widths(double w)
    {
        double right = Math.Max(MinRight, (w - Gap) / (Ratio + 1));
        return (Math.Max(0, w - Gap - right), right);
    }

    protected override Size MeasureOverride(Size available)
    {
        var kids = InternalChildren.Cast<UIElement>().ToList();
        if (kids.Count == 0) return new Size();
        double w = available.Width;
        bool rightShown = kids.Skip(1).Any(k => k.Visibility != Visibility.Collapsed);
        if (Stacked(w) || !rightShown)
        {
            double h = 0; int n = 0;
            foreach (var k in kids)
            {
                k.Measure(new Size(w, double.PositiveInfinity));
                if (k.Visibility == Visibility.Collapsed) continue;
                h += k.DesiredSize.Height + (n++ > 0 ? Gap : 0);
            }
            return new Size(double.IsInfinity(w) ? kids.Max(k => k.DesiredSize.Width) : w, h);
        }
        var (lw, rw) = Widths(w);
        kids[0].Measure(new Size(lw, double.PositiveInfinity));
        double rh = 0; int m = 0;
        foreach (var k in kids.Skip(1))
        {
            k.Measure(new Size(rw, double.PositiveInfinity));
            if (k.Visibility == Visibility.Collapsed) continue;
            rh += k.DesiredSize.Height + (m++ > 0 ? Gap : 0);
        }
        return new Size(w, Math.Max(kids[0].DesiredSize.Height, rh));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = InternalChildren.Cast<UIElement>().ToList();
        if (kids.Count == 0) return final;
        double w = final.Width;
        bool rightShown = kids.Skip(1).Any(k => k.Visibility != Visibility.Collapsed);
        if (Stacked(w) || !rightShown)
        {
            double y = 0;
            foreach (var k in kids)
            {
                if (k.Visibility == Visibility.Collapsed) continue;
                k.Arrange(new Rect(0, y, w, k.DesiredSize.Height));
                y += k.DesiredSize.Height + Gap;
            }
            return final;
        }
        var (lw, rw) = Widths(w);
        // Карточки верхнего ряда одной высоты (как в макете), если справа одна карточка.
        bool single = kids.Count == 2;
        double top = single ? Math.Max(kids[0].DesiredSize.Height, kids[1].DesiredSize.Height) : kids[0].DesiredSize.Height;
        kids[0].Arrange(new Rect(0, 0, lw, single && Stretch ? top : kids[0].DesiredSize.Height));
        double ry = 0;
        foreach (var k in kids.Skip(1))
        {
            if (k.Visibility == Visibility.Collapsed) continue;
            k.Arrange(new Rect(lw + Gap, ry, rw, single && Stretch ? top : k.DesiredSize.Height));
            ry += k.DesiredSize.Height + Gap;
        }
        return final;
    }

    /// <summary>Две карточки рядом — одной высоты.</summary>
    public bool Stretch { get; set; }
}

/// <summary>Полоса-сечение: участки по весу, у каждого своя заливка (штриховка, цвет). Пустая — штриховка по дорожке.</summary>
public sealed class HatchBar : FrameworkElement
{
    private List<(double Weight, Brush Fill)> parts = new();
    public double Gap { get; set; } = 2;
    public double Radius { get; set; } = 3;
    /// <summary>Рамка тонкой линией (шкала диска и памяти).</summary>
    public bool Framed { get; set; }

    public HatchBar() { Height = 16; SnapsToDevicePixels = true; }

    public void SetParts(IEnumerable<(double Weight, Brush Fill)> items)
    {
        parts = items.Where(p => p.Weight > 0 && !double.IsNaN(p.Weight)).ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), Radius, Radius);
        dc.PushClip(clip);
        dc.DrawRectangle(CInk.B("Track"), null, new Rect(0, 0, w, h));
        if (parts.Count == 0)
        {
            var hatch = CInk.Pen("Line", 1);
            for (double x = -h; x < w; x += 7) dc.DrawLine(hatch, new Point(x, h), new Point(x + h, 0));
        }
        else
        {
            double total = parts.Sum(p => p.Weight);
            double gaps = Gap * (parts.Count - 1);
            double avail = Math.Max(1, w - gaps), x = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                double pw = i == parts.Count - 1 ? w - x : Math.Max(3, avail * parts[i].Weight / total);
                dc.DrawRectangle(parts[i].Fill, null, new Rect(Math.Round(x), 0, Math.Max(1, Math.Round(pw)), h));
                x += pw + Gap;
                if (x >= w) break;
            }
        }
        dc.Pop();
        if (Framed) dc.DrawRoundedRectangle(null, CInk.Pen("Line", 1), new Rect(0.5, 0.5, w - 1, h - 1), Radius, Radius);
    }
}

/// <summary>Клетки счёта: 1 — включено (тушью), 2 — сброшено обновлением (охра со штриховкой), 0 — пусто. Переносятся на новую строку.</summary>
public sealed class StateCells : FrameworkElement
{
    private int[] states = Array.Empty<int>();
    private const double W = 16, H = 10, G = 4;

    public void SetStates(IEnumerable<int> s) { states = s.ToArray(); InvalidateMeasure(); InvalidateVisual(); }

    private int PerRow(double width) => double.IsInfinity(width) ? Math.Max(1, states.Length) : Math.Max(1, (int)((width + G) / (W + G)));

    protected override Size MeasureOverride(Size available)
    {
        if (states.Length == 0) return new Size(0, H);
        int per = PerRow(available.Width), rows = (states.Length + per - 1) / per;
        return new Size(Math.Min(states.Length, per) * (W + G) - G, rows * (H + G) - G);
    }

    protected override void OnRender(DrawingContext dc)
    {
        int per = PerRow(ActualWidth);
        var strong = CInk.Pen("LineStrong", 1);
        var warn = CInk.Pen("Warn", 1);
        var ink = CInk.B("Ink1");
        for (int i = 0; i < states.Length; i++)
        {
            double x = i % per * (W + G), y = i / per * (H + G);
            var r = new Rect(x + 0.5, y + 0.5, W - 1, H - 1);
            switch (states[i])
            {
                case 1: dc.DrawRoundedRectangle(ink, null, new Rect(x, y, W, H), 1.5, 1.5); break;
                case 2:
                    dc.PushClip(new RectangleGeometry(new Rect(x, y, W, H)));
                    for (double k = -H; k < W; k += 4) dc.DrawLine(warn, new Point(x + k, y + H), new Point(x + k + H, y));
                    dc.Pop();
                    dc.DrawRoundedRectangle(null, warn, r, 1.5, 1.5);
                    break;
                default: dc.DrawRoundedRectangle(null, strong, r, 1.5, 1.5); break;
            }
        }
    }
}

/// <summary>Пиктограммы (контур 24×24, как в макете).</summary>
internal static class Glyphs
{
    public const string Temp = "M4 7h16M4 12h16M4 17h10";
    public const string Cal = "M5 5h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2ZM3 10h18M8 3v4M16 3v4M8 15l2.5 2.5L16 13";
    public const string Rec = "M12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16ZM12 9a3 3 0 1 1 0 6a3 3 0 1 1 0-6Z";
    public const string Pad = "M7.5 7h9a5.5 5.5 0 0 1 0 11h-9a5.5 5.5 0 0 1 0-11ZM7 11v3M5.5 12.5h3M15 12h.01M18 13h.01";
    public const string Chip = "M7 6h10a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H7a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1ZM9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4";
    public const string Win = "M4.5 5h15A1.5 1.5 0 0 1 21 6.5v11a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5v-11A1.5 1.5 0 0 1 4.5 5ZM3 9h18M8 14l2 2 4-4";
    public const string Ads = "M4 9v6h3l6 4V5L7 9ZM4 4l16 16";
    public const string Net = "M2 9a15 15 0 0 1 20 0M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 18.5a1 1 0 1 1 0 2a1 1 0 1 1 0-2Z";
    public const string Gear = "M12 8a4 4 0 1 1 0 8a4 4 0 1 1 0-8ZM12 2v3M12 19v3M2 12h3M19 12h3";

    public static Geometry Get(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }
}

/// <summary>Значок настройки «Оптимизации» по её названию (ключ — русское название из Tweaks).</summary>
public sealed class TweakIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string t = value as string ?? "";
        return Glyphs.Get(t.StartsWith("Фоновая запись") ? Glyphs.Rec : t.StartsWith("Игровой режим") ? Glyphs.Pad : t.Contains("HAGS") ? Glyphs.Chip
            : t.StartsWith("Оптимизации оконных") ? Glyphs.Win : t.StartsWith("Реклама") ? Glyphs.Ads : t.Contains("сетевой") ? Glyphs.Net : Glyphs.Gear);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Настройки, сброшенные обновлением Windows (заполняет MainWindow.UpdateRevertedBar): «True», если название в списке.</summary>
public sealed class RevertedConverter : IValueConverter
{
    public static HashSet<string> Titles { get; } = new(StringComparer.Ordinal);
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool on = value is string s && Titles.Contains(s);
        return targetType == typeof(Visibility) ? (on ? Visibility.Visible : Visibility.Collapsed) : on;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Размер категории очистки по частям: parameter «num» — число («2,8»), «unit» — единица («ГБ»), «word» — слово вместо числа
/// («считаю…», «заранее неизвестно»), «isnum»/«isword» — видимость.
/// </summary>
public sealed class SizePartConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string s = value as string ?? "";
        // Между числом и единицей — неразрывный пробел (Fmt.Size).
        int sp = s.LastIndexOfAny(new[] { ' ', (char)0xA0, (char)0x202F });
        bool num = s.Length > 0 && char.IsDigit(s[0]) && sp > 0;
        return (parameter as string) switch
        {
            "num" => num ? s[..sp] : "",
            "unit" => num ? s[(sp + 1)..] : "",
            "word" => num ? "" : s,
            "isnum" => num ? Visibility.Visible : Visibility.Collapsed,
            "isword" => num ? Visibility.Collapsed : Visibility.Visible,
            "nonempty" => s.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            _ => s,
        };
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Первая буква названия — значок карточки автозагрузки.</summary>
public sealed class InitialConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string s = value as string ?? "";
        var c = s.FirstOrDefault(char.IsLetter);
        return c == default ? "·" : char.ToUpper(c, culture).ToString();
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Пометка совета автозагрузки: «lock» — защита Windows, «gone» — программа удалена, «keep» — лучше оставить,
/// «» — можно выключить (без значка).
/// </summary>
public sealed class StartupMarkConverter : IValueConverter
{
    public static string Kind(StartupItem s)
    {
        if (s == null) return "";
        if (s.Locked) return "lock";
        if (StartupView.IsGone(s)) return "gone";
        string a = s.Advice ?? "";
        if (a.Length == 0 || a.Contains(L.T("можно выключить"))) return "";
        return "keep";
    }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string k = Kind(value as StartupItem);
        if (parameter as string == "any") return k.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return parameter is string p ? (k == p ? Visibility.Visible : Visibility.Collapsed) : k;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Цвет программы в «Перед игрой»: по порядку в списке оттенки акцента, неотмеченная — сильная линия.</summary>
public sealed class AppInkConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        int i = values.Length > 0 && values[0] is int n ? n : 0;
        bool on = values.Length > 1 && values[1] is true;
        return AppInk(i, on);
    }
    public static Brush AppInk(int i, bool on) => !on ? CInk.B("LineStrong") : (i % 4) switch
    {
        0 => CInk.B("Accent"), 1 => CInk.Mix("Accent", "Track", 0.35), 2 => CInk.Mix("Accent", "Track", 0.62), _ => CInk.Mix("Accent", "Track", 0.78),
    };
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => null;
}

/// <summary>Есть ли у игры рекомендации (число в чипе) или «всё в порядке» (зелёная точка).</summary>
public sealed class TuneMarkConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not GameTune t) return parameter as string == "count" ? "" : Visibility.Collapsed;
        return (parameter as string) switch
        {
            "count" => t.Changes.Count.ToString(culture),
            "hascount" => t.Changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
            "ok" => t.CanEdit && t.Changes.Count == 0 ? Visibility.Visible : Visibility.Collapsed,
            _ => Visibility.Collapsed,
        };
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Группа карточек автозагрузки: «Запускаются вместе с Windows», «Выключены», «Записи удалённых программ».</summary>
public sealed class StartupGroup
{
    public string Title { get; init; } = "";
    public string Note { get; init; } = "";
    public List<StartupItem> Items { get; init; } = new();
}

public static class StartupView
{
    public static bool IsGone(StartupItem s) => s.Advice == L.T("программа удалена — запись ни на что не влияет");

    public static List<StartupGroup> Group(IEnumerable<StartupItem> all)
    {
        var list = all.ToList();
        var on = list.Where(s => s.Enabled && !IsGone(s)).ToList();
        var off = list.Where(s => !s.Enabled && !IsGone(s)).ToList();
        var gone = list.Where(IsGone).ToList();
        var groups = new List<StartupGroup>();
        if (on.Count > 0) groups.Add(new StartupGroup { Title = L.T("Запускаются вместе с Windows"), Note = on.Count.ToString(L.Culture), Items = on });
        if (off.Count > 0) groups.Add(new StartupGroup { Title = L.T("Выключены"), Note = off.Count.ToString(L.Culture), Items = off });
        if (gone.Count > 0) groups.Add(new StartupGroup { Title = L.T("Записи удалённых программ"), Note = gone.Count.ToString(L.Culture), Items = gone });
        return groups;
    }
}
