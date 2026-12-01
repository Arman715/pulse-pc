using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PulsePC;

/// <summary>
/// Чертёжные пометки: перекрестие, штриховка, сетка «плюсов», знак угла, линейка, штамп заголовка листа.
/// Всё рисуется тонкими линиями цвета туши; ни одна пометка не несёт данных — только ритм листа.
/// </summary>
public static class Ink
{
    public static Pen Pen(Brush brush, double width, bool dashed = false)
    {
        var p = new Pen(brush, width) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        if (dashed) p.DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0);
        p.Freeze();
        return p;
    }

    /// <summary>
    /// Разрядка заглавных (в WPF нет межбуквенного интервала): уровень 1 — волосяная шпация между буквами,
    /// уровень 2 — тонкая; между словами — полукруглые шпации.
    /// </summary>
    public static string Track(string text, int level = 1)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = L.T(text);           // штампы и подписи с разрядкой — на языке интерфейса
        string gap = level >= 2 ? " " : " ";
        string word = level >= 2 ? "  " : " ";
        var sb = new System.Text.StringBuilder(text.Length * 3);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == ' ') { sb.Append(word); continue; }
            sb.Append(c);
            if (i < text.Length - 1 && text[i + 1] != ' ') sb.Append(gap);
        }
        return sb.ToString();
    }
}

/// <summary>
/// Подписи разделов, даты и чипы — обычными буквами (как в предложении), а не заглавными с разрядкой: заглавные с разрядкой
/// остаются только в штампе листа («ПРОТОКОЛ · ИГРОВЫЕ СЕССИИ», «ЛИСТ 2/9»). Сокращения (ПК, ГБ, FPS, NVIDIA) не трогаются,
/// названия латиницей (WINDOWS) пишутся с большой буквы. Текст, в котором уже есть строчные слова, остаётся как есть.
/// </summary>
public static class LabelCase
{
    private static readonly HashSet<string> KeepRu = new(StringComparer.Ordinal)
        { "ПК", "ГБ", "МБ", "КБ", "ТБ", "ЦП", "ОЗУ", "ОС", "БП", "ИБП", "SSD", "США", "РФ", "ЖД", "НЖМД" };
    private static readonly Dictionary<string, string> FixRu = new(StringComparer.Ordinal)
        { ["МС"] = "мс", ["ГГЦ"] = "ГГц", ["МГЦ"] = "МГц", ["ГЦ"] = "Гц", ["ВТ"] = "Вт", ["КВТ"] = "кВт", ["ОБ/МИН"] = "об/мин" };
    private static readonly HashSet<string> KeepEn = new(StringComparer.Ordinal)
    {
        "FPS", "OBS", "CPU", "GPU", "RAM", "SSD", "HDD", "NVME", "USB", "HDR", "DNS", "MSI", "ASUS", "AMD", "NVIDIA", "DLSS", "FSR", "BIOS", "UEFI",
        "VRAM", "RGB", "ARGB", "JRGB", "LED", "PC", "ID", "OK", "FG", "AFMF", "XESS", "VRR", "HAGS", "DPC", "ISR", "IP", "GB", "MB", "KB",
        "TB", "QR", "TCP", "UDP", "ETW", "API", "DX", "DX12", "PCIE", "RTX", "GTX", "RX", "ATX", "SATA", "M.2", "PWM", "OS", "UI", "VPN",
        "AI", "AMD64", "CSV", "PDF", "HID", "VID", "PID", "LAN", "WAN", "ISP", "TV", "AC", "DC", "RMB", "LMB", "UTC",
    };
    private static readonly Dictionary<string, string> FixEn = new(StringComparer.Ordinal)
        { ["MS"] = "ms", ["HZ"] = "Hz", ["GHZ"] = "GHz", ["MHZ"] = "MHz", ["WI-FI"] = "Wi‑Fi", ["W"] = "W", ["C"] = "C", ["D"] = "D", ["KWH"] = "kWh", ["WINDOWS"] = "Windows", ["TELEGRAM"] = "Telegram", ["INTEL"] = "Intel", ["REFLEX"] = "Reflex", ["STEAM"] = "Steam", ["DISCORD"] = "Discord" };

    public static string Sentence(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var sb = new System.Text.StringBuilder(text.Length);
        int i = 0;
        bool first = true;
        while (i < text.Length)
        {
            if (!char.IsLetter(text[i])) { if (char.IsDigit(text[i])) first = false; sb.Append(text[i]); i++; continue; }
            int j = i;
            while (j < text.Length && (char.IsLetterOrDigit(text[j]) || ((text[j] == '-' || text[j] == '.' || text[j] == '/') && j + 1 < text.Length && char.IsLetter(text[j + 1])))) j++;
            string w = text.Substring(i, j - i);
            sb.Append(Word(w, first));
            first = false;
            i = j;
        }
        return sb.ToString();
    }

    private static string Word(string w, bool first)
    {
        bool hasLower = false, cyr = false;
        foreach (char c in w) { if (char.IsLower(c)) hasLower = true; if (c >= 'А' && c <= 'я' || c == 'Ё' || c == 'ё') cyr = true; }
        if (hasLower) return w;                               // уже обычными буквами («мс», «Windows»)
        if (cyr)
        {
            if (KeepRu.Contains(w)) return w;
            if (FixRu.TryGetValue(w, out var fr)) return fr;
            string low = w.ToLowerInvariant();
            return first ? char.ToUpperInvariant(low[0]) + low.Substring(1) : low;
        }
        if (KeepEn.Contains(w)) return w;
        if (FixEn.TryGetValue(w, out var fe)) return fe;
        if (w.Length <= 3 && !first && !L.En) return w;     // в русской подписи короткое латинское — сокращение
        string l = w.ToLowerInvariant();
        // В русской подписи длинное латинское слово — название (WINDOWS → Windows); в английской — обычное слово.
        return first || !L.En ? char.ToUpperInvariant(l[0]) + l.Substring(1) : l;
    }


    /// <summary>Подписи со стилем Label — обычными буквами (после перевода). Вызывается один раз при запуске.</summary>
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Hook(s as TextBlock)), true);
        // Loaded доходит до обработчиков класса не всегда; первая раскладка (SizeChanged с нуля) приходит каждому элементу.
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((s, e) =>
        {
            if (e.PreviousSize.Width == 0 && e.PreviousSize.Height == 0) Hook(s as TextBlock);
        }), true);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, object> hooked = new();

    // Тема при запуске подменяет стили копиями (свои шрифты стиля), поэтому запоминаются все встреченные варианты стиля.
    private static readonly HashSet<Style> labels = new(), verdicts = new();

    private static bool Is(TextBlock tb, HashSet<Style> known, string key)
    {
        if (tb is TrackedText) return false;
        if (Application.Current?.TryFindResource(key) is Style cur) known.Add(cur);
        for (var st = tb.Style; st != null; st = st.BasedOn) if (known.Contains(st)) return true;
        return false;
    }

    private static bool IsLabel(TextBlock tb) => Is(tb, labels, "Label");
    private static bool IsVerdict(TextBlock tb) => Is(tb, verdicts, "Verdict");

    /// <summary>Запомнить исходные стили до того, как тема подменит их копиями (вызывается при запуске).</summary>
    public static void Remember()
    {
        if (Application.Current?.TryFindResource("Label") is Style l) labels.Add(l);
        if (Application.Current?.TryFindResource("Verdict") is Style v) verdicts.Add(v);
    }

    /// <summary>Заголовок-вывод из одной фразы — без точки в конце (как у остальных заголовков); из нескольких фраз — как есть.</summary>
    public static string Headline(string t)
    {
        if (string.IsNullOrEmpty(t) || !t.EndsWith('.') || t.EndsWith("..")) return t;
        string body = t[..^1];
        return body.Contains(". ") || body.Contains("! ") || body.Contains("? ") ? t : body;
    }

    private static void Hook(TextBlock tb)
    {
        if (tb == null || !(IsLabel(tb) || IsVerdict(tb))) return;
        Fix(tb);
        if (hooked.TryGetValue(tb, out _)) return;
        hooked.Add(tb, null);
        // Привязка к самой себе, а не DependencyPropertyDescriptor: тот держал бы каждую подпись в памяти до конца работы.
        System.Windows.Data.BindingOperations.SetBinding(tb, WatchProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text))
            { RelativeSource = System.Windows.Data.RelativeSource.Self, Mode = System.Windows.Data.BindingMode.OneWay });
    }

    private static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached("Watch", typeof(string), typeof(LabelCase),
        new PropertyMetadata(null, (d, _) => { if (d is TextBlock tb) Fix(tb); }));

    private static void Fix(TextBlock tb)
    {
        try
        {
            var src = DependencyPropertyHelper.GetValueSource(tb, TextBlock.TextProperty);
            if (src.IsExpression) return;
            if (tb.Text is not { Length: > 0 } t) return;
            L.Translate(tb);                                   // сначала перевод (ключи словаря — заглавными)
            t = tb.Text;
            string s = IsVerdict(tb) ? Headline(t) : Sentence(t);
            if (s != t) tb.SetCurrentValue(TextBlock.TextProperty, s);
        }
        catch { }
    }
}

/// <summary>Содержимое рамки обрезается по её скруглению: сама рамка (Border) обрезает только по прямоугольнику, и заливка вкладки при наведении
/// вылезала квадратом за скруглённый край.</summary>
public static class RoundClip
{
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(RoundClip), new PropertyMetadata(false, Changed));
    public static void SetOn(DependencyObject o, bool v) => o.SetValue(OnProperty, v);
    public static bool GetOn(DependencyObject o) => (bool)o.GetValue(OnProperty);

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Border b || e.NewValue is not true) return;
        b.SizeChanged += (_, _) => Apply(b);
        b.Loaded += (_, _) => Apply(b);
    }

    private static void Apply(System.Windows.Controls.Border b)
    {
        if (b.Child is not FrameworkElement c || c.ActualWidth <= 0) return;
        double r = Math.Max(0, Math.Min(b.CornerRadius.TopLeft - b.BorderThickness.Left, c.ActualHeight / 2));
        var g = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, c.ActualWidth, c.ActualHeight), r, r);
        g.Freeze();
        c.Clip = g;
    }
}

/// <summary>Текст с разрядкой: задаётся через Source, показывается с узкими пробелами между буквами.</summary>
public class TrackedText : TextBlock
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(TrackedText), new PropertyMetadata("", (d, _) => ((TrackedText)d).Update()));
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(int), typeof(TrackedText), new PropertyMetadata(1, (d, _) => ((TrackedText)d).Update()));

    public string Source { get => (string)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public int Spacing { get => (int)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    // Разрядка заглавными — только у штампа листа (Spacing = 2); подписи разделов — обычными буквами.
    private void Update() => Text = Spacing >= 2 ? Ink.Track(Source ?? "", Spacing) : LabelCase.Sentence(L.T(Source ?? ""));
}

/// <summary>
/// Маркер состояния 10×10: ошибка — сплошной кармин, предупреждение — охристая рамка со штриховкой,
/// сведения — кружок, в норме — галочка. Состояние никогда не передаётся одним цветом.
/// </summary>
public class StateMarker : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(Severity), typeof(StateMarker), new FrameworkPropertyMetadata(Severity.Info, FrameworkPropertyMetadataOptions.AffectsRender));
    public Severity Level { get => (Severity)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    protected override Size MeasureOverride(Size s) => new(10, 10);

    protected override void OnRender(DrawingContext dc)
    {
        switch (Level)
        {
            case Severity.Bad:
                dc.DrawRectangle(Palette.Bad, null, new Rect(0, 0, 10, 10));
                break;
            case Severity.Warn:
                var pen = Ink.Pen(Palette.Warn, 1);
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, 10, 10)));
                for (double x = -10; x < 10; x += 3) dc.DrawLine(pen, new Point(x, 10), new Point(x + 10, 0));
                dc.Pop();
                dc.DrawRectangle(null, pen, new Rect(0.5, 0.5, 9, 9));
                break;
            case Severity.Info:
                dc.DrawEllipse(null, Ink.Pen(Palette.Ink2, 1), new Point(5, 5), 4, 4);
                break;
            default:
                var tick = new StreamGeometry();
                using (var c = tick.Open()) { c.BeginFigure(new Point(1, 5.5), false, false); c.LineTo(new Point(4, 8.5), true, false); c.LineTo(new Point(9.5, 1.5), true, false); }
                tick.Freeze();
                dc.DrawGeometry(null, Ink.Pen(Palette.Ink3, 1.3), tick);
                break;
        }
    }
}

/// <summary>
/// Размерная линия: выносные засечки по краям, линия с залитыми стрелками и число над ней.
/// Пока числа нет — линия пунктирная. Состояние участка (разброс, потери) окрашивает её охрой или кармином.
/// </summary>
public class DimensionLine : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(DimensionLine), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(Severity), typeof(DimensionLine), new FrameworkPropertyMetadata(Severity.Ok, FrameworkPropertyMetadataOptions.AffectsRender));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Severity Level { get => (Severity)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    private static readonly Typeface Face = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    protected override Size MeasureOverride(Size s) => new(0, 34);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30) return;
        Brush ink = Level == Severity.Bad ? Palette.Bad : Level == Severity.Warn ? Palette.Warn : Palette.Ink2;
        bool pending = string.IsNullOrEmpty(Text);
        double y = Math.Round(h - 10) + 0.5;
        var ext = Ink.Pen(Palette.Ink3, 1);
        dc.DrawLine(ext, new Point(0.5, y - 9), new Point(0.5, y + 5));
        dc.DrawLine(ext, new Point(w - 0.5, y - 9), new Point(w - 0.5, y + 5));
        var line = new Pen(ink, Level == Severity.Ok ? 0.8 : 1.5);
        if (pending) line.DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0);
        line.Freeze();
        dc.DrawLine(line, new Point(2, y), new Point(w - 2, y));
        void Arrow(double x, int dir)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(new Point(x, y), true, true); c.LineTo(new Point(x + 8 * dir, y - 3), true, false); c.LineTo(new Point(x + 8 * dir, y + 3), true, false); }
            g.Freeze();
            dc.DrawGeometry(ink, null, g);
        }
        Arrow(1, 1); Arrow(w - 1, -1);
        if (pending) return;
        var t = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 12,
            Level == Severity.Ok ? Palette.Ink1 : ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawRectangle(Palette.Base, null, new Rect((w - t.Width) / 2 - 4, y - t.Height - 3, t.Width + 8, t.Height));
        dc.DrawText(t, new Point((w - t.Width) / 2, y - t.Height - 3));
    }
}

/// <summary>Строительные линии — пунктирные заготовки строк, пока находок ещё нет.</summary>
public class ConstructionLines : FrameworkElement
{
    public int Lines { get; set; } = 6;
    protected override Size MeasureOverride(Size s) => new(0, Lines * 44);
    protected override void OnRender(DrawingContext dc)
    {
        double[] widths = { 1, 0.7, 0.85, 0.6, 0.9, 0.75 };
        var pen = new Pen(Palette.Line, 1) { DashStyle = new DashStyle(new[] { 4.0, 4.0 }, 0) };
        pen.Freeze();
        for (int i = 0; i < Lines; i++)
        {
            double y = 30 + i * 44 + 0.5;
            dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth * widths[i % widths.Length], y));
        }
    }
}

/// <summary>Перекрестие-метка совмещения: окружность и крест, выходящий за неё.</summary>
public class Crosshair : FrameworkElement
{
    public Brush Stroke { get; set; } = Palette.Ink3;
    protected override Size MeasureOverride(Size s) => new(double.IsNaN(Width) ? 22 : Width, double.IsNaN(Height) ? 22 : Height);
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, cx = Math.Round(w / 2) + 0.5, cy = Math.Round(h / 2) + 0.5, r = Math.Min(w, h) * 0.27;
        var pen = Ink.Pen(Stroke, 1);
        dc.DrawEllipse(null, pen, new Point(cx, cy), r, r);
        dc.DrawLine(pen, new Point(cx, 0), new Point(cx, h));
        dc.DrawLine(pen, new Point(0, cy), new Point(w, cy));
    }
}

/// <summary>Блок диагональной штриховки 45°.</summary>
public class Hatch : FrameworkElement
{
    public Brush Stroke { get; set; } = Palette.Ink3;
    public double Step { get; set; } = 6;
    protected override Size MeasureOverride(Size s) => new(double.IsNaN(Width) ? 90 : Width, double.IsNaN(Height) ? 28 : Height);
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        var pen = Ink.Pen(Stroke, 1);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        for (double x = -h; x < w; x += Step) dc.DrawLine(pen, new Point(x, h), new Point(x + h, 0));
        dc.Pop();
    }
}

/// <summary>Сетка из «плюсов» — метки разбивки листа. Можно задать маску строк для «рваного» края, как на чертеже.</summary>
public class PlusGrid : FrameworkElement
{
    public Brush Stroke { get; set; } = Palette.Ink3;
    public int Rows { get; set; } = 5;
    public int Cols { get; set; } = 4;
    public double Step { get; set; } = 32;
    public string Mask { get; set; } = "";   // строки через «|», «x» — есть плюс, «.» — нет
    protected override Size MeasureOverride(Size s) => new((Cols - 1) * Step + 12, (Rows - 1) * Step + 12);
    protected override void OnRender(DrawingContext dc)
    {
        var pen = Ink.Pen(Stroke, 1);
        var rows = string.IsNullOrEmpty(Mask) ? null : Mask.Split('|');
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Cols; c++)
            {
                if (rows != null && (r >= rows.Length || c >= rows[r].Length || rows[r][c] != 'x')) continue;
                double x = Math.Round(6 + c * Step) + 0.5, y = Math.Round(6 + r * Step) + 0.5;
                dc.DrawLine(pen, new Point(x - 4, y), new Point(x + 5, y));
                dc.DrawLine(pen, new Point(x, y - 4), new Point(x, y + 5));
            }
    }
}

/// <summary>Знак угла: две оси, дуга со стрелкой и подпись.</summary>
public class AngleMark : FrameworkElement
{
    public Brush Stroke { get; set; } = Palette.Ink2;
    private string text = "30°";
    public string Text { get => text; set { text = value; InvalidateVisual(); } }
    protected override Size MeasureOverride(Size s) => new(130, 90);
    protected override void OnRender(DrawingContext dc)
    {
        var pen = Ink.Pen(Stroke, 1);
        var o = new Point(12.5, 78.5);
        dc.DrawLine(pen, new Point(2, o.Y), new Point(124, o.Y));
        dc.DrawLine(pen, new Point(o.X, 70), new Point(o.X, 86));
        var tip = new Point(o.X + 70, o.Y - 70);
        dc.DrawLine(pen, new Point(o.X - 8, o.Y + 8), tip);
        dc.DrawLine(pen, tip, new Point(tip.X - 8, tip.Y + 2));
        dc.DrawLine(pen, tip, new Point(tip.X - 2, tip.Y + 8));
        var arc = new StreamGeometry();
        using (var c = arc.Open())
        {
            c.BeginFigure(new Point(o.X + 46, o.Y), false, false);
            c.ArcTo(new Point(o.X + 46 * Math.Cos(Math.PI / 4), o.Y - 46 * Math.Sin(Math.PI / 4)), new Size(46, 46), 0, false, SweepDirection.Counterclockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, pen, arc);
        var t = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Small, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            13, Stroke, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(t, new Point(o.X + 50, o.Y - 46));
    }
}

/// <summary>Линейка: частые короткие штрихи, каждый пятый длиннее.</summary>
public class Ruler : FrameworkElement
{
    public Brush Stroke { get; set; } = Palette.Ink3;
    public double Step { get; set; } = 9;
    protected override Size MeasureOverride(Size s) => new(double.IsNaN(Width) ? 280 : Width, 18);
    protected override void OnRender(DrawingContext dc)
    {
        var pen = Ink.Pen(Stroke, 1);
        double h = ActualHeight;
        int i = 0;
        for (double x = 0.5; x < ActualWidth; x += Step, i++)
            dc.DrawLine(pen, new Point(Math.Round(x) + 0.5, i % 5 == 0 ? 0 : h * 0.45), new Point(Math.Round(x) + 0.5, h));
    }
}

/// <summary>
/// Штамп листа: крупное название, штриховка, вертикальная черта, две строки с разрядкой,
/// линия до края и перекрестие. При показе линия «прочерчивается» слева направо.
/// </summary>
public class SheetHeader : Grid
{
    private readonly TextBlock title = new();
    private readonly TrackedText line1 = new() { Spacing = 2 }, line2 = new() { Spacing = 2 };
    private readonly Rectangle rule = new() { Height = 1, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
    private readonly Hatch hatch = new() { Width = 72, Height = 36, Step = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 4, 16, 0) };
    private readonly ScaleTransform ruleScale = new(1, 1);

    public string Title { get => title.Text; set => title.Text = value; }
    public string Line1 { get => line1.Source; set => line1.Source = value; }
    public string Line2 { get => line2.Source; set => line2.Source = value; }

    public SheetHeader()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        title.SetResourceReference(StyleProperty, "SheetTitle");
        Children.Add(title);

        SetColumn(hatch, 1);
        Children.Add(hatch);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        line1.SetResourceReference(StyleProperty, "Tracked");
        line2.SetResourceReference(StyleProperty, "Tracked");
        text.Children.Add(line1);
        text.Children.Add(line2);
        var block = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(16, 1, 18, 1), Child = text, VerticalAlignment = VerticalAlignment.Center, MinHeight = 36 };
        block.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        SetColumn(block, 2);
        Children.Add(block);

        // Стиль оформления: своя линия под шапкой (пиксельный пунктир, тлеющая трещина) и мягкая подсветка листа за заголовком.
        if (Theme.HeaderRule != null)
        {
            rule.Fill = Theme.HeaderRule;
            rule.Height = Theme.HeaderRuleHeight;
            if (Theme.HeaderRuleGlow is Color glow) rule.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = glow, BlurRadius = 10, ShadowDepth = 0, Opacity = 1 };
        }
        else rule.SetResourceReference(Shape.FillProperty, "LineStrong");
        if (Theme.Style != null)
        {
            // Подсветка листа за шапкой: шире самой шапки (до краёв поля) и плавно гаснет сверху и снизу — без резких краёв.
            var band = new Border { Margin = new Thickness(-40, -22, -40, -16), IsHitTestVisible = false };
            band.SetResourceReference(Border.BackgroundProperty, "HeaderBand");
            var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.3));
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.6));
            fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
            fade.Freeze();
            band.OpacityMask = fade;
            SetColumnSpan(band, 5);
            Children.Insert(0, band);
        }
        rule.RenderTransform = ruleScale;
        SetColumn(rule, 3);
        Children.Add(rule);

        var cross = new Crosshair { Width = 26, Height = 26, Stroke = Palette.Ink2, VerticalAlignment = VerticalAlignment.Center };
        SetColumn(cross, 4);
        Children.Add(cross);
    }

    /// <summary>Показ штампа: линия прочерчивается, текст проявляется.</summary>
    public void Play(string newTitle = null, string newLine1 = null, string newLine2 = null)
    {
        if (newTitle != null) Title = newTitle;
        if (newLine1 != null) Line1 = newLine1;
        if (newLine2 != null) Line2 = newLine2;
        if (!Motion.On) { ruleScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); ruleScale.ScaleX = 1; return; }
        var grow = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Motion.Data + 200)) { EasingFunction = Motion.Out, FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(grow, 60);
        ruleScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        Motion.Reveal(title, 0, 6);
        Motion.Reveal(line1, 60, 4);
        Motion.Reveal(line2, 110, 4);
    }
}
