using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PulsePC;

/// <summary>Смысл состояния на страницах: в порядке, внимание, ошибка, акцент (выбор/рекомендация), нейтрально.</summary>
public enum PkKind { Neutral, Good, Warn, Bad, Accent }

internal static class PkBrushes
{
    public static string Key(PkKind k) => k switch
    {
        PkKind.Good => "Good", PkKind.Warn => "Warn", PkKind.Bad => "Bad", PkKind.Accent => "Accent", _ => "Ink3",
    };
}

/// <summary>
/// Пилюля состояния рядом с заголовком-вердиктом: кружок цвета смысла + короткий текст.
/// В XAML: &lt;local:StatusPill Text="включено" Kind="Good"/&gt;.
/// </summary>
public sealed class StatusPill : Border
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusPill),
        new PropertyMetadata("", (d, e) => ((StatusPill)d).label.Text = (string)e.NewValue));
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(PkKind), typeof(StatusPill),
        new PropertyMetadata(PkKind.Good, (d, _) => ((StatusPill)d).Paint()));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public PkKind Kind { get => (PkKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    private readonly Ellipse dot = new() { Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock label = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };

    public StatusPill()
    {
        SetResourceReference(BorderBrushProperty, "Line");
        SetResourceReference(BackgroundProperty, "Raised");
        label.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(9, 5, 12, 5);
        VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot); row.Children.Add(label);
        Child = row;
        Paint();
    }

    private void Paint() => dot.SetResourceReference(Shape.FillProperty, PkBrushes.Key(Kind));
}

/// <summary>Метка-чип: мелкие заглавные буквы в рамке цвета смысла («РАЗ В НЕДЕЛЮ», «ПОСЛЕДНЯЯ»).</summary>
public sealed class Chip : Border
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Chip),
        new PropertyMetadata("", (d, e) => ((Chip)d).label.Text = LabelCase.Sentence(L.T((string)e.NewValue ?? ""))));
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(PkKind), typeof(Chip),
        new PropertyMetadata(PkKind.Neutral, (d, _) => ((Chip)d).Paint()));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public PkKind Kind { get => (PkKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    private readonly TextBlock label = new() { FontSize = 11.5, FontWeight = FontWeights.Medium };

    public Chip()
    {
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(9);
        Padding = new Thickness(7, 1, 7, 2);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
        Child = label;
        Paint();
    }

    private void Paint()
    {
        var key = PkBrushes.Key(Kind);
        SetResourceReference(BorderBrushProperty, Kind == PkKind.Neutral ? "Line" : key);
        label.SetResourceReference(TextBlock.ForegroundProperty, key);
    }
}

/// <summary>
/// Подпись раздела страницы: заглавные с разрядкой слева, пояснение справа, тонкая линия снизу.
/// В XAML: &lt;local:SectionHead Title="ЭФФЕКТ" Note="7 из 12"/&gt;. Отступ сверху 26, снизу 12 — как в «Подсветке».
/// </summary>
public sealed class SectionHead : StackPanel
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SectionHead),
        new PropertyMetadata("", (d, e) => ((SectionHead)d).title.Source = (string)e.NewValue ?? ""));
    public static readonly DependencyProperty NoteProperty = DependencyProperty.Register(nameof(Note), typeof(string), typeof(SectionHead),
        new PropertyMetadata("", (d, e) => ((SectionHead)d).note.Text = (string)e.NewValue));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Note { get => (string)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }

    private readonly TrackedText title = new();
    private readonly TextBlock note = new() { HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };

    public SectionHead()
    {
        Margin = new Thickness(0, 26, 0, 12);
        title.SetResourceReference(StyleProperty, "Label");
        note.SetResourceReference(StyleProperty, "Caption");
        note.TextWrapping = TextWrapping.NoWrap;
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(note, 1);
        note.Margin = new Thickness(16, 0, 0, 0);
        row.Children.Add(title); row.Children.Add(note);
        Children.Add(row);
        var line = new Rectangle();
        line.SetResourceReference(StyleProperty, "Hairline");
        Children.Add(line);
    }
}

/// <summary>Шкала-полоска 6 px со скруглением: доля Value (0..1) цвета смысла; Marker (0..1, &lt;0 — нет) — тонкая отметка порога.</summary>
public sealed class Meter : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Meter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MarkerProperty = DependencyProperty.Register(nameof(Marker), typeof(double), typeof(Meter),
        new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(PkKind), typeof(Meter),
        new FrameworkPropertyMetadata(PkKind.Accent, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Marker { get => (double)GetValue(MarkerProperty); set => SetValue(MarkerProperty, value); }
    public PkKind Kind { get => (PkKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public Meter() { Height = 6; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0) return;
        dc.DrawRoundedRectangle((Brush)FindResource("Track"), null, new Rect(0, 0, w, h), r, r);
        double v = Math.Clamp(Value, 0, 1) * w;
        if (v > 0.5) dc.DrawRoundedRectangle((Brush)FindResource(Kind == PkKind.Neutral ? "Ink3" : PkBrushes.Key(Kind)), null, new Rect(0, 0, Math.Max(v, h), h), r, r);
        if (Marker >= 0)
        {
            double x = Math.Round(Math.Clamp(Marker, 0, 1) * w) + 0.5;
            dc.DrawLine(new Pen((Brush)FindResource("Ink1"), 1.5), new Point(x, -3), new Point(x, h + 3));
        }
    }
}

/// <summary>
/// Ряд плиток с ритмом: в один ряд — по весам (Weights="1.3,1,1,1,1.3": плитки со шкалой шире, простые числа уже),
/// а когда колонок меньше, чем плиток (узкое окно), — ровной сеткой по Columns.
/// </summary>
public sealed class WeightedRow : Panel
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(WeightedRow),
        new FrameworkPropertyMetadata(5, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty WeightsProperty = DependencyProperty.Register(nameof(Weights), typeof(string), typeof(WeightedRow),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(WeightedRow),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    /// <summary>Зазор между плитками и рядами (0 — плитки сами держат отступ).</summary>
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public string Weights { get => (string)GetValue(WeightsProperty); set => SetValue(WeightsProperty, value); }

    private List<UIElement> Visible() => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

    private double[] Widths(double total, int n)
    {
        var w = (Weights ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 1).ToList();
        while (w.Count < n) w.Add(1);
        double sum = w.Take(n).Sum();
        return w.Take(n).Select(x => total * x / sum).ToArray();
    }

    protected override Size MeasureOverride(Size available)
    {
        var kids = Visible();
        if (kids.Count == 0) return new Size(0, 0);
        double total = double.IsInfinity(available.Width) ? 1000 : available.Width;
        int cols = Math.Max(1, Columns);
        double rowH = 0, height = 0;
        if (cols >= kids.Count)
        {
            var ws = Widths(total - Gap * (kids.Count - 1), kids.Count);
            for (int i = 0; i < kids.Count; i++) { kids[i].Measure(new Size(ws[i], double.PositiveInfinity)); rowH = Math.Max(rowH, kids[i].DesiredSize.Height); }
            return new Size(total, rowH);
        }
        double cw = (total - Gap * (cols - 1)) / cols;
        for (int i = 0; i < kids.Count; i++)
        {
            kids[i].Measure(new Size(cw, double.PositiveInfinity));
            rowH = Math.Max(rowH, kids[i].DesiredSize.Height);
            if (i % cols == cols - 1 || i == kids.Count - 1) { height += rowH + (i < kids.Count - 1 ? Gap : 0); rowH = 0; }
        }
        return new Size(total, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = Visible();
        if (kids.Count == 0) return final;
        int cols = Math.Max(1, Columns);
        if (cols >= kids.Count)
        {
            var ws = Widths(final.Width - Gap * (kids.Count - 1), kids.Count);
            double h = kids.Max(k => k.DesiredSize.Height), x = 0;
            for (int i = 0; i < kids.Count; i++) { kids[i].Arrange(new Rect(x, 0, ws[i], h)); x += ws[i] + Gap; }
            return final;
        }
        double cw = (final.Width - Gap * (cols - 1)) / cols, y = 0;
        for (int r = 0; r * cols < kids.Count; r++)
        {
            var row = kids.Skip(r * cols).Take(cols).ToList();
            double h = row.Max(k => k.DesiredSize.Height);
            for (int i = 0; i < row.Count; i++) row[i].Arrange(new Rect(i * (cw + Gap), y, cw, h));
            y += h + Gap;
        }
        return final;
    }
}
