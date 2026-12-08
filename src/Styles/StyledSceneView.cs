using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PulsePC.Blueprint;

namespace PulsePC.Styles;

/// <summary>
/// «Обзор» в выбранном стиле: общий вид (системный блок или ноутбук с персонажем) и подробные виды деталей
/// (процессор, видеокарта, память, накопитель — сцены pc-&lt;стиль&gt;-cpu/gpu/ram/ssd.svg) с выносками к их частям.
/// Повторяет то, чем «Обзор» пользуется у чертежа: выноски SetCallout, подсветка Highlight, наведение и щелчок по детали,
/// рамка детали для «камеры». Анимации сцены идут, только пока она на экране и окно программы впереди.
/// </summary>
public sealed class StyledSceneView : Grid
{
    private readonly Viewbox box = new() { Stretch = Stretch.Uniform };
    private readonly Canvas layer = new() { IsHitTestVisible = false, ClipToBounds = false };
    private SvgScene scene;
    private (string Key, SvgScene Scene) generalCache;
    private string sceneKey;
    private readonly Dictionary<string, (string Label, string Value, bool Warn)> callouts = new(StringComparer.Ordinal);
    private readonly Dictionary<DependencyObject, Part> partOf = new();
    private Part hovered = Part.None, highlight = Part.None;
    private Effect glow;
    /// <summary>Открытая деталь (cpu, gpu, ram, ssd, mb, disk) или null — общий вид.</summary>
    private string detailComp;
    /// <summary>Показан подробный вид детали (а не общий вид).</summary>
    public bool ShowsDetail => detailComp != null && scene != null;
    /// <summary>Показана стопка накопителей из модулей.</summary>
    public bool ShowsDrives => detailComp == "disk" && scene != null;
    private readonly Dictionary<DependencyObject, string> groupOf = new();
    private FrameworkElement hotGroup;

    public event Action<Part> PartHovered;
    public event Action<Part> PartClicked;

    /// <summary>Поля под выноски слева и справа (как у чертежа общего вида).</summary>
    private static readonly Thickness Pad = new(150, 4, 220, 4);
    private static readonly Thickness DetailPad = new(0, 0, 24, 0);

    public StyledSceneView()
    {
        box.Margin = Pad;
        Children.Add(box);
        Children.Add(layer);
        Background = Brushes.Transparent;     // ловить мышь по всему полю
        SizeChanged += (_, _) => { UpdateCacheScale(); Dispatcher.BeginInvoke(new Action(Relayout), System.Windows.Threading.DispatcherPriority.Render); };
        Loaded += (_, _) => { Motion.Changed -= UpdateRunning; Motion.Changed += UpdateRunning; UpdateRunning(); };
        Unloaded += (_, _) => { Motion.Changed -= UpdateRunning; scene?.SetRunning(false); };
        IsVisibleChanged += (_, _) => UpdateRunning();
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => { SetHovered(Part.None); SetHotGroup(null); };
        MouseLeftButtonUp += (_, _) => { if (hovered != Part.None) PartClicked?.Invoke(hovered); };
    }

    /// <summary>Показать сцену стиля (повторный вызов с тем же стилем ничего не перестраивает).</summary>
    public void Show(StyleInfo style, bool dark, bool laptop)
    {
        if (style == null) return;
        Load($"{style.Id}|{dark}|{laptop}", style, dark, null, () => Parse(StyleCatalog.SceneSvg(style.Id, laptop), style, dark));
    }

    /// <summary>
    /// Подробный вид детали в стиле (comp: cpu, gpu, ram, ssd, mb; file — свой вариант сцены, например ram-3).
    /// false — у стиля такой сцены нет (тогда остаётся чертёж).
    /// </summary>
    public bool ShowDetail(StyleInfo style, bool dark, string comp, string file = null)
    {
        file ??= comp;
        if (style == null || !StyleCatalog.HasDetail(style.Id, file)) return false;
        Load($"{style.Id}|{dark}|{file}", style, dark, comp, () => Parse(StyleCatalog.DetailSvg(style.Id, file), style, dark));
        return scene != null;
    }

    /// <summary>
    /// Несколько накопителей: стопка из модулей стиля (drive-nvme / drive-ssd / drive-hdd) в порядке списка дисков.
    /// false — у стиля нет модулей.
    /// </summary>
    public bool ShowDrives(StyleInfo style, bool dark, IReadOnlyList<string> kinds, IReadOnlyList<string> labels = null)
    {
        if (style == null || kinds.Count == 0 || kinds.Any(k => !StyleCatalog.HasDetail(style.Id, "drive-" + k))) return false;
        Load($"{style.Id}|{dark}|drives:{string.Join(",", kinds)}|{string.Join(",", labels ?? Array.Empty<string>())}", style, dark, "disk",
            () => SvgScene.Compose(kinds.Select((k, i) =>
            {
                var m = SvgScene.Load(StyleCatalog.DetailSvg(style.Id, "drive-" + k), StyleCatalog.SceneVars(style, dark));
                if (labels != null && i < labels.Count) PrintLabel(m, labels[i], style, dark);
                return m;
            }).ToList(), "disk"));
        return scene != null;
    }

    /// <summary>
    /// Модель диска на табличке модуля: поле drive-plate-area внутри группы drive-plate, чьё преобразование кладёт его на корпус —
    /// надпись ляжет в плоскость крышки или грани. Цвет — ключ палитры data-ink, шрифт — data-font (din или head).
    /// </summary>
    private static void PrintLabel(SvgScene m, string text, StyleInfo style, bool dark)
    {
        if (string.IsNullOrWhiteSpace(text) || !m.Groups.TryGetValue("drive-plate", out var g) || g is not Panel plate
            || !m.Attrs.TryGetValue("drive-plate-area", out var a)) return;
        double N(string k) => a.TryGetValue(k, out var v) && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
        double x = N("x"), y = N("y"), w = N("width"), h = N("height");
        if (w <= 0 || h <= 0) return;
        m.Attrs.TryGetValue("drive-plate", out var pa);
        string ink = pa != null && pa.TryGetValue("data-ink", out var ik) ? ik : "ink1";
        string font = pa != null && pa.TryGetValue("data-font", out var fk) ? fk : "din";
        var family = font == "head" && Theme.HeadFontName is string hf ? Theme.StyleFont(hf) : new FontFamily("Bahnschrift");
        var tb = new TextBlock
        {
            Text = text, FontFamily = family, FontWeight = FontWeights.SemiBold, FontSize = 40,
            Foreground = new SolidColorBrush(StyleCatalog.ColorOf(style, dark, ink, Colors.Black)),
        };
        // Надпись по высоте поля, а если длинная — ужимается по ширине (Viewbox сохраняет пропорции букв).
        var vb = new Viewbox { Child = tb, Stretch = Stretch.Uniform, Width = w * 0.9, Height = h * 0.72, IsHitTestVisible = false };
        Canvas.SetLeft(vb, x + w * 0.05);
        Canvas.SetTop(vb, y + h * 0.14);
        plate.Children.Add(vb);
    }

    private static SvgScene Parse(string svg, StyleInfo style, bool dark) => svg == null ? null : SvgScene.Load(svg, StyleCatalog.SceneVars(style, dark));

    private void Load(string key, StyleInfo style, bool dark, string comp, Func<SvgScene> build)
    {
        detailComp = comp;
        // Сцены деталей сами оставляют поля под подписи (~150 px слева, ~200 справа) — лишних полей не нужно, рисунок крупнее.
        box.Margin = comp == null ? Pad : DetailPad;
        SetHotGroup(null);
        if (key == sceneKey) return;
        sceneKey = key;
        scene?.SetRunning(false);
        // Общий вид держим разобранным: к нему возвращаются после каждой детали (разбор SVG — до 0,2 с).
        if (comp == null && generalCache.Key == key) scene = generalCache.Scene;
        else
        {
            scene = build();
            if (comp == null && scene != null) generalCache = (key, scene);
        }
        if (scene == null) { box.Child = null; return; }
        box.Child = scene.Root;
        partOf.Clear();
        groupOf.Clear();
        foreach (var (id, el) in scene.Groups)
        {
            if (comp == null && PartOfGroup(id) is Part p and not Part.None) partOf[el] = p;
            if (comp != null && id.StartsWith(comp + "-", StringComparison.Ordinal)) groupOf[el] = id;
        }
        var accent = StyleCatalog.ColorOf(style, dark, "accent", Colors.OrangeRed);
        glow = new DropShadowEffect { Color = accent, BlurRadius = 26, ShadowDepth = 0, Opacity = 0.95, RenderingBias = RenderingBias.Performance };
        glow.Freeze();
        UpdateRunning();
        Dispatcher.BeginInvoke(new Action(() => { UpdateCacheScale(); Relayout(); }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static Part? PartOfGroup(string id) => id switch
    {
        "cpu" => Part.Cpu, "gpu" => Part.Gpu, "ram" => Part.Ram, "disks" => Part.Storage, "mb" => Part.Motherboard, _ => null,
    };

    private static string GeneralGroup(string anchor) => anchor switch
    {
        "pc.cpu" => "cpu", "pc.gpu" => "gpu", "pc.ram" => "ram", "pc.storage" => "disks", "pc.board" => "mb", _ => null,
    };

    /// <summary>Группа сцены для выноски: на общем виде pc.cpu → cpu…, в детали cpu.ihs → cpu-ihs (как у чертежа, только через дефис).</summary>
    private string GroupOfAnchor(string anchor)
    {
        if (detailComp == null) return GeneralGroup(anchor);
        // Плата: у чертежа якоря board.*, у сцен стилей группы mb-*.
        string id = anchor.StartsWith("board.", StringComparison.Ordinal) ? "mb-" + anchor[6..] : anchor.Replace('.', '-');
        return scene != null && scene.Groups.ContainsKey(id) ? id : null;
    }

    private void UpdateRunning() => scene?.SetRunning(IsVisible && IsLoaded && Motion.Ambient, Motion.AmbientFps);

    /// <summary>Картинки неподвижных кусков — в масштабе экрана: размер рисунка в окне × масштаб Windows.</summary>
    private void UpdateCacheScale()
    {
        if (scene == null || box.ActualWidth < 1) return;
        double dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double fit = Math.Min(box.ActualWidth / 900, box.ActualHeight / 720);
        scene.SetCacheScale(fit * dpi);
    }

    // ───────── выноски ─────────

    public void ClearCallouts() { callouts.Clear(); Relayout(); }

    public void SetCallout(string anchor, string label, string value, bool warn = false)
    {
        // На общем виде — только пять деталей; в подробном виде выноска без своей части сцены встаёт в список справа.
        if (detailComp == null && GeneralGroup(anchor) == null) return;
        var v = (label, value ?? "", warn);
        // Те же подписи приходят каждые полторы секунды: без изменений ничего не перерисовываем (выноски лежат поверх сцены).
        if (callouts.TryGetValue(anchor, out var old) && old == v) return;
        callouts[anchor] = v;
        Relayout();
    }

    /// <summary>Детали слева (процессор, видеокарта, диски) и справа (память, плата); подписи не налезают друг на друга.</summary>
    private void Relayout()
    {
        layer.Children.Clear();
        if (scene == null || ActualWidth < 10 || callouts.Count == 0) return;
        var ink1 = (Brush)TryFindResource("Ink1") ?? Brushes.Black;
        var ink3 = (Brush)TryFindResource("Ink3") ?? Brushes.Gray;
        var accent = (Brush)TryFindResource("Accent") ?? Brushes.OrangeRed;
        var warnB = (Brush)TryFindResource("Warn") ?? Brushes.Orange;
        var lineB = (Brush)TryFindResource("LineStrong") ?? Brushes.Gray;
        var items = new List<(string Anchor, Rect Target, bool Left)>();
        var loose = new List<string>();
        foreach (var (anchor, _) in callouts)
        {
            if (GroupOfAnchor(anchor) is not string gid || !scene.Groups.TryGetValue(gid, out var g)) { if (detailComp != null) loose.Add(anchor); continue; }
            var r = BoundsOf(g);
            if (r.IsEmpty) continue;
            // Подпись — с той стороны, где деталь: линия не пересекает всю сцену.
            // В детали — относительно середины самого рисунка (он в центре сцены), на общем виде — середины поля.
            double mid = detailComp != null && scene.Root.IsArrangeValid ? BoundsOf(scene.Root) is { IsEmpty: false } all ? all.X + all.Width / 2 : ActualWidth / 2 : ActualWidth * 0.5 + (Pad.Left - Pad.Right) / 2;
            bool left = r.X + r.Width / 2 < mid;
            items.Add((anchor, r, left));
        }
        double rightEnd = 8;
        foreach (bool left in new[] { true, false })
        {
            double minY = 8;
            foreach (var (anchor, target, _) in items.Where(i => i.Left == left).OrderBy(i => i.Target.Y + i.Target.Height / 2))
            {
                var p = PartOfGroup(GroupOfAnchor(anchor)) ?? Part.None;
                bool hot = p != Part.None && p == highlight || hotGroup != null && groupOf.TryGetValue(hotGroup, out var hg) && hg == GroupOfAnchor(anchor);
                var text = Label(anchor, hot, accent, ink1, ink3, warnB);
                var size = text.DesiredSize;
                double cy = target.Y + target.Height / 2;
                double y = Math.Max(minY, cy - size.Height / 2);
                minY = y + size.Height + 14;
                if (!left) rightEnd = Math.Max(rightEnd, minY);
                double x = left ? 12 : ActualWidth - 12 - size.Width;
                Canvas.SetLeft(text, x); Canvas.SetTop(text, y);
                layer.Children.Add(text);
                // Линия: от подписи до края детали, конец — точкой.
                double ly = y + 9;
                // Деталь ниже 8 px: «верх + 4» больше «низа − 4», Math.Clamp бросал исключение при смене стиля (п. 3) — тогда середина детали.
                double endY = target.Height >= 8 ? Math.Clamp(ly, target.Y + 4, target.Bottom - 4) : target.Y + target.Height / 2;
                var end = new Point(left ? target.X + Math.Min(18, target.Width / 3) : target.Right - Math.Min(18, target.Width / 3), endY);
                var start = new Point(left ? x + size.Width + 8 : x - 8, ly);
                var line = new Polyline { Stroke = hot ? accent : lineB, StrokeThickness = hot ? 1.6 : 1, Points = { start, new Point(left ? Math.Min(end.X - 14, Math.Max(start.X + 20, end.X - 40)) : Math.Max(end.X + 14, Math.Min(start.X - 20, end.X + 40)), ly), end } };
                layer.Children.Add(line);
                var dot = new Ellipse { Width = 5, Height = 5, Fill = hot ? accent : lineB };
                Canvas.SetLeft(dot, end.X - 2.5); Canvas.SetTop(dot, end.Y - 2.5);
                layer.Children.Add(dot);
            }
        }
        // Выноски без своей части на рисунке (третья и дальше планки памяти и т. п.) — списком справа, без линий.
        double ly2 = Math.Max(rightEnd, ActualHeight * 0.55);
        foreach (var anchor in loose)
        {
            var text = Label(anchor, false, accent, ink1, ink3, warnB);
            if (ly2 + text.DesiredSize.Height > ActualHeight - 4) break;
            Canvas.SetLeft(text, ActualWidth - 12 - text.DesiredSize.Width); Canvas.SetTop(text, ly2);
            layer.Children.Add(text);
            ly2 += text.DesiredSize.Height + 10;
        }
    }

    /// <summary>Подпись выноски: «А  Процессор» (буква — акцентом) и значение под ней.</summary>
    private StackPanel Label(string anchor, bool hot, Brush accent, Brush ink1, Brush ink3, Brush warnB)
    {
        var (label, value, warn) = callouts[anchor];
        var text = new StackPanel();
        var title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = hot ? accent : ink1 };
        var parts = label.Split("  ", 2);
        if (parts.Length == 2) { title.Inlines.Add(new System.Windows.Documents.Run(parts[0] + "  ") { Foreground = warn ? warnB : accent }); title.Inlines.Add(new System.Windows.Documents.Run(parts[1])); }
        else title.Text = label;
        text.Children.Add(title);
        if (value.Length > 0) text.Children.Add(new TextBlock { Text = value, FontSize = 12, Foreground = warn ? warnB : ink3, FontFamily = (FontFamily)TryFindResource("Din") ?? new FontFamily("Bahnschrift") });
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return text;
    }

    private Rect BoundsOf(FrameworkElement g)
    {
        try
        {
            var b = VisualTreeHelper.GetDescendantBounds(g);
            if (b.IsEmpty) return Rect.Empty;
            return g.TransformToAncestor(this).TransformBounds(b);
        }
        catch (InvalidOperationException) { return Rect.Empty; }
    }

    /// <summary>Рамка детали в координатах вида (для «камеры» при переходе к детали).</summary>
    public Rect PartBounds(Part part)
    {
        var g = partOf.FirstOrDefault(kv => kv.Value == part).Key as FrameworkElement;
        return g == null ? Rect.Empty : BoundsOf(g);
    }

    // ───────── наведение и подсветка ─────────

    public Part Highlight
    {
        get => highlight;
        set
        {
            if (value == highlight) return;
            foreach (var (el, p) in partOf) if (el is UIElement u) u.Effect = p == value && value != Part.None ? glow : null;
            highlight = value;
            Relayout();
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (scene == null) return;
        if (detailComp != null) { SetHotGroup(GroupAt(e)); return; }
        Part found = Part.None;
        var pos = e.GetPosition(scene.Root);
        VisualTreeHelper.HitTest(scene.Root, null, r =>
        {
            for (DependencyObject d = r.VisualHit; d != null && d != scene.Root; d = VisualTreeHelper.GetParent(d))
                if (partOf.TryGetValue(d, out var p)) { found = p; return HitTestResultBehavior.Stop; }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(pos));
        SetHovered(found);
    }

    /// <summary>Часть детали под мышью (в подробном виде): у неё есть выноска или хотя бы своя группа.</summary>
    private FrameworkElement GroupAt(MouseEventArgs e)
    {
        FrameworkElement found = null;
        VisualTreeHelper.HitTest(scene.Root, null, r =>
        {
            for (DependencyObject d = r.VisualHit; d != null && d != scene.Root; d = VisualTreeHelper.GetParent(d))
                if (groupOf.ContainsKey(d)) { found = d as FrameworkElement; return HitTestResultBehavior.Stop; }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(e.GetPosition(scene.Root)));
        return found;
    }

    /// <summary>Служебные снимки: подсветить часть детали, как при наведении мыши.</summary>
    internal void DebugHot(string id) => SetHotGroup(scene != null && scene.Groups.TryGetValue(id, out var g) ? g : null);

    /// <summary>Подсветка части детали под мышью: свечение акцентом и выделенная выноска.</summary>
    private void SetHotGroup(FrameworkElement g)
    {
        if (g == hotGroup) return;
        if (hotGroup != null) hotGroup.Effect = null;
        hotGroup = g;
        if (g != null) g.Effect = glow;
        Relayout();
    }

    /// <summary>Уход кадра при смене детали или возврате: разнесённая деталь собирается, сцена гаснет, затем then.</summary>
    public void Collapse(Action then)
    {
        SetHotGroup(null);
        if (!Motion.On) { then(); return; }
        void Fade()
        {
            var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            a.Completed += (_, _) => then();
            BeginAnimation(OpacityProperty, a);
        }
        if (detailComp != null && scene?.Explode.Count > 0) { layer.Children.Clear(); AnimateExplode(1, 0, 380, 0, Fade); }
        else Fade();
    }

    // ───────── разнесение детали ─────────
    private readonly List<TranslateTransform> explodeShift = new();
    private SvgScene explodeScene;

    /// <summary>Сдвиги частей «к сборке»: к каждой части-группе — свой перенос поверх её собственного преобразования.</summary>
    private void PrepareExplode()
    {
        if (scene == null || explodeScene == scene) return;
        explodeScene = scene;
        explodeShift.Clear();
        foreach (var (el, _) in scene.Explode)
        {
            var t = new TranslateTransform();
            var own = el.RenderTransform;
            if (own == null || own == Transform.Identity || (own is MatrixTransform mt && mt.Matrix.IsIdentity)) el.RenderTransform = t;
            else el.RenderTransform = new TransformGroup { Children = { own, t } };
            explodeShift.Add(t);
        }
    }

    /// <summary>Доля разнесения: 0 — деталь собрана, 1 — части на своих местах рисунка.</summary>
    private void SetExplode(double k)
    {
        for (int i = 0; i < explodeShift.Count; i++)
        {
            var v = scene.Explode[i].Offset * -(1 - k);
            explodeShift[i].BeginAnimation(TranslateTransform.XProperty, null);
            explodeShift[i].BeginAnimation(TranslateTransform.YProperty, null);
            explodeShift[i].X = v.X; explodeShift[i].Y = v.Y;
        }
        foreach (var g in scene.Guides) { g.BeginAnimation(OpacityProperty, null); g.Opacity = k >= 1 ? 1 : 0; }
    }

    /// <summary>Разнесение (from 0 → to 1) или сборка (1 → 0): части едут с небольшим сдвигом во времени, дальние — дольше.</summary>
    private void AnimateExplode(double from, double to, int ms, int delay, Action done = null)
    {
        if (scene == null || explodeShift.Count == 0) { done?.Invoke(); return; }
        double far = scene.Explode.Max(x => x.Offset.Length);
        var ease = to > from ? (IEasingFunction)new CubicEase { EasingMode = EasingMode.EaseOut } : new QuadraticEase { EasingMode = EasingMode.EaseIn };
        int last = 0;
        for (int i = 0; i < explodeShift.Count; i++)
        {
            var v = scene.Explode[i].Offset;
            // Чем дальше часть отнесена, тем позже и дольше она едет: сначала отходит верхняя, затем остальные — как у чертежа.
            double share = far > 0 ? v.Length / far : 1;
            int d = delay + (to > from ? (int)(140 * (1 - share)) : (int)(120 * share));
            int len = (int)(ms * (0.75 + 0.25 * share));
            last = Math.Max(last, d + len);
            Animation(explodeShift[i], TranslateTransform.XProperty, -v.X * (1 - from), -v.X * (1 - to), len, d, ease);
            Animation(explodeShift[i], TranslateTransform.YProperty, -v.Y * (1 - from), -v.Y * (1 - to), len, d, ease);
        }
        foreach (var g in scene.Guides)
        {
            var a = new DoubleAnimation(to > from ? 0 : 1, to > from ? 1 : 0, TimeSpan.FromMilliseconds(220)) { BeginTime = TimeSpan.FromMilliseconds(to > from ? delay + ms * 0.7 : 0) };
            Timeline.SetDesiredFrameRate(a, 30);
            g.BeginAnimation(OpacityProperty, a);
        }
        if (done != null)
        {
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(last + 20) };
            t.Tick += (_, _) => { t.Stop(); done(); };
            t.Start();
        }
    }

    private static void Animation(Animatable target, DependencyProperty p, double from, double to, int ms, int delay, IEasingFunction ease)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease };
        Timeline.SetDesiredFrameRate(a, 60);
        target.BeginAnimation(p, a);
    }

    /// <summary>Показ подробного вида: деталь появляется собранной и разносится на части (без анимации — сразу разнесённой).</summary>
    public void PlayExplode()
    {
        if (detailComp == null || scene == null) { Play(); return; }
        PrepareExplode();
        if (!Motion.On || explodeShift.Count == 0) { SetExplode(1); Play(); return; }
        SetExplode(0);
        layer.Visibility = Visibility.Hidden;          // выноски — когда части встанут на места
        Play();
        AnimateExplode(0, 1, 700, 260, () => { layer.Visibility = Visibility.Visible; Relayout(); });
    }

    private void SetHovered(Part p)
    {
        if (p == hovered) return;
        hovered = p;
        Cursor = p != Part.None ? Cursors.Hand : null;
        PartHovered?.Invoke(p);
    }

    /// <summary>Появление: сцена проявляется (без анимации — сразу).</summary>
    public void Play()
    {
        if (!Motion.On) { BeginAnimation(OpacityProperty, null); Opacity = 1; return; }
        var a = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = Motion.Out };
        BeginAnimation(OpacityProperty, a);
    }
}
