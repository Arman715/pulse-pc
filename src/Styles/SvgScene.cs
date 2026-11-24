using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Xml.Linq;
using WPath = System.Windows.Shapes.Path;

namespace PulsePC.Styles;

/// <summary>
/// Сцена «Обзора» в стиле (Аркада, Сакура, Вулкан, Орбита): SVG из ресурсов программы превращается в родные фигуры WPF,
/// CSS-анимации — в анимации WPF с теми же ключевыми кадрами и кривыми. Браузерный движок не нужен.
/// Поддерживается ровно то, чем нарисованы сцены: path, rect, circle, ellipse, polygon, g, use, линейные и радиальные
/// градиенты, clipPath, размытие (feGaussianBlur), классы CSS и переменные var(--…) из палитры стиля, анимации transform
/// (translate / rotate / scale), opacity и stroke-dashoffset, transform-box и transform-origin.
/// </summary>
public sealed class SvgScene
{
    public Canvas Root { get; } = new() { Width = 900, Height = 720, ClipToBounds = false, SnapsToDevicePixels = false };
    /// <summary>Группы с id (cpu, gpu, ram, disks, mb, cooling, figure, battery) — для подсветки и выбора детали.</summary>
    public Dictionary<string, FrameworkElement> Groups { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Разнесение деталей: у части (группы с id) — data-explode="dx dy", на сколько она сдвинута из собранного положения.
    /// Программа показывает деталь собранной и разносит её, как чертёж.
    /// </summary>
    public List<(FrameworkElement Element, Vector Offset)> Explode { get; } = new();
    /// <summary>Атрибуты элементов с id (x, y, width, height, data-*) — для подписей, которые программа добавляет сама.</summary>
    public Dictionary<string, Dictionary<string, string>> Attrs { get; } = new(StringComparer.Ordinal);
    /// <summary>Линии сборки (class="explode-guide"): в собранном виде их не видно.</summary>
    public List<FrameworkElement> Guides { get; } = new();
    /// <summary>Сколько анимаций в сцене (для самопроверки).</summary>
    public int AnimationCount => anims.Count;
    public int ElementCount { get; private set; }
    /// <summary>Сколько неподвижных кусков рисунка хранятся готовыми картинками.</summary>
    public int CachedCount { get; private set; }

    private sealed record AnimSlot(DependencyObject Target, DependencyProperty Prop, AnimationTimeline Timeline, double SeekSeconds);
    private readonly List<AnimSlot> anims = new();
    private readonly HashSet<UIElement> animated = new();
    /// <summary>Элементы, у которых анимация меняет сам рисунок (бегущий пунктир) — их картинкой не закешировать.</summary>
    private readonly HashSet<DependencyObject> repaint = new();
    private bool running;

    /// <summary>
    /// Неподвижные куски рисунка — готовые картинки (BitmapCache): на каждом кадре перерисовываются только движущиеся
    /// мелочи. Масштаб картинок — под размер на экране (SetCacheScale), иначе они были бы мыльными.
    /// </summary>
    private readonly BitmapCache cache = new() { RenderAtScale = 1.5, SnapsToDevicePixels = false, EnableClearType = false };

    /// <summary>Во сколько раз рисунок крупнее своих 900×720 на экране (с учётом масштаба Windows).</summary>
    public void SetCacheScale(double scale)
    {
        foreach (var (part, k) in parts) part.SetCacheScale(scale * k);
        scale = Math.Clamp(Math.Round(scale * 4) / 4, 0.5, 3);
        if (Math.Abs(cache.RenderAtScale - scale) > 0.01) cache.RenderAtScale = scale;
    }

    private readonly List<(SvgScene Part, double Scale)> parts = new();

    /// <summary>
    /// Сцена из модулей (стопка накопителей): модули одного размера (moduleW × moduleH единиц) друг под другом по центру
    /// поля 900×720, каждый — группа «prefix-номер» для выносок; при разнесении стопка «расходится» от середины.
    /// </summary>
    public static SvgScene Compose(IReadOnlyList<SvgScene> modules, string prefix, double moduleW = 600, double moduleH = 220)
    {
        var c = new SvgScene();
        int n = modules.Count;
        if (n == 0) return c;
        const double gap = 10;
        double k = Math.Min(1.0, Math.Min(660 / (n * moduleH + (n - 1) * gap), 720 / moduleW));
        double total = (n * moduleH + (n - 1) * gap) * k;
        double y0 = (720 - total) / 2;
        for (int i = 0; i < n; i++)
        {
            var m = modules[i];
            var wrap = new Canvas { Width = moduleW, Height = moduleH };
            wrap.Children.Add(m.Root);
            var mt = new MatrixTransform(k, 0, 0, k, 450 - moduleW * k / 2, y0 + i * (moduleH + gap) * k);
            mt.Freeze();
            wrap.RenderTransform = mt;
            c.Root.Children.Add(wrap);
            c.Groups[$"{prefix}-{i}"] = wrap;
            c.Explode.Add((wrap, new Vector(0, (i - (n - 1) / 2.0) * 46)));
            c.anims.AddRange(m.anims);
            c.ElementCount += m.ElementCount;
            c.CachedCount += m.CachedCount;
            c.parts.Add((m, k));
        }
        return c;
    }

    /// <summary>
    /// Запустить или остановить все анимации (окно на заднем плане, вкладка скрыта — стоят). Остановка снимает анимации
    /// совсем: рисунок возвращается к исходной позе и ничего не пересчитывается.
    /// </summary>
    public void SetRunning(bool on, int fps = 0)
    {
        if (on == running && (!on || fps == runningFps)) return;
        // Смена частоты кадров на ходу (спокойный режим): анимации продолжаются с того же места, без рывка.
        double elapsed = running ? (Environment.TickCount64 - startedAt) / 1000.0 : 0;
        if (!running || !on) startedAt = Environment.TickCount64;
        else startedAt = Environment.TickCount64 - (long)(elapsed * 1000);
        running = on;
        runningFps = on ? fps : 0;
        for (int i = 0; i < anims.Count; i++)
        {
            var a = anims[i];
            if (!on)
            {
                if (a.Target is Animatable an) an.ApplyAnimationClock(a.Prop, null);
                else if (a.Target is UIElement ue) ue.ApplyAnimationClock(a.Prop, null);
                continue;
            }
            var clock = TimelineAt(a, fps).CreateClock();
            if (a.Target is Animatable t) t.ApplyAnimationClock(a.Prop, clock);
            else if (a.Target is UIElement u) u.ApplyAnimationClock(a.Prop, clock);
            double seek = a.SeekSeconds + elapsed;
            if (seek > 0) clock.Controller?.Seek(TimeSpan.FromSeconds(seek), TimeSeekOrigin.BeginTime);
        }
    }

    private int runningFps;
    private long startedAt;
    private readonly Dictionary<(int, int), AnimationTimeline> byFps = new();

    /// <summary>Та же анимация с другой частотой кадров (fps 0 — как загружена).</summary>
    private AnimationTimeline TimelineAt(AnimSlot a, int fps)
    {
        if (fps <= 0) return a.Timeline;
        int i = anims.IndexOf(a);
        if (byFps.TryGetValue((i, fps), out var t)) return t;
        t = a.Timeline.Clone();
        Timeline.SetDesiredFrameRate(t, fps);
        t.Freeze();
        byFps[(i, fps)] = t;
        return t;
    }

    /// <summary>Подряд идущие неподвижные элементы контейнера с анимацией — в общий слой-картинку (порядок рисования тот же).</summary>
    private bool Optimize(Panel panel)
    {
        bool any = false;
        var flags = new List<bool>();
        foreach (UIElement ch in panel.Children)
        {
            bool a = animated.Contains(ch) || (ch is Panel p && HasAnimated(p));
            flags.Add(a); any |= a;
        }
        if (!any) return false;
        var kids = panel.Children.Cast<UIElement>().ToList();
        panel.Children.Clear();
        var run = new List<UIElement>();
        void Flush()
        {
            if (run.Count == 0) return;
            if (run.Count == 1 && run[0] is FrameworkElement single && single.Effect == null) { single.CacheMode = cache; panel.Children.Add(single); }
            else
            {
                var wrap = new Canvas { CacheMode = cache, IsHitTestVisible = true };
                foreach (var r in run) wrap.Children.Add(r);
                panel.Children.Add(wrap);
            }
            CachedCount++;
            run.Clear();
        }
        for (int i = 0; i < kids.Count; i++)
        {
            if (!flags[i]) { run.Add(kids[i]); continue; }
            Flush();
            var kid = kids[i];
            if (kid is Panel inner && HasAnimated(inner)) Optimize(inner);
            // Движется только целиком (поворот, сдвиг, масштаб, прозрачность), внутри ничего не меняется — тоже картинка:
            // видеокарта сдвигает и поворачивает готовую картинку, рисунок каждый кадр не пересчитывается.
            else if (animated.Contains(kid) && !repaint.Contains(kid) && kid is FrameworkElement fe && fe.CacheMode == null) { fe.CacheMode = cache; CachedCount++; }
            panel.Children.Add(kid);
        }
        Flush();
        return true;
    }

    private bool HasAnimated(Panel p)
    {
        foreach (UIElement ch in p.Children)
            if (animated.Contains(ch) || (ch is Panel q && HasAnimated(q))) return true;
        return false;
    }

    // ───────────────────────────── загрузка ─────────────────────────────

    /// <summary>Служебный замер нагрузки (PULSEPC_SCENE_EXP): nodash, noopacity, notransform, noblur, fps=N.</summary>
    internal static readonly string Exp = Environment.GetEnvironmentVariable("PULSEPC_SCENE_EXP") ?? "";

    public static SvgScene Load(string svg, IReadOnlyDictionary<string, string> vars, bool animate = true, double frameRate = 24)
    {
        if (System.Text.RegularExpressions.Regex.Match(Exp, @"fps=(\d+)") is { Success: true } fm) frameRate = int.Parse(fm.Groups[1].Value);
        var scene = new SvgScene();
        new Builder(scene, vars, animate, frameRate).Build(XDocument.Parse(svg).Root);
        if (animate) scene.Optimize(scene.Root);
        return scene;
    }

    private sealed class Rule { public List<List<Compound>> Selectors; public Dictionary<string, string> Decls; public int Order; }
    private sealed class Compound { public string Tag; public string Id; public string[] Classes; }
    private sealed class KeyFrame { public double At; public Dictionary<string, string> Decls; }

    private sealed class Builder
    {
        private readonly SvgScene scene;
        private readonly IReadOnlyDictionary<string, string> vars;
        private readonly bool animate;
        private readonly double fps;
        private readonly List<Rule> rules = new();
        private readonly Dictionary<string, List<KeyFrame>> keyframes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Brush> gradients = new(StringComparer.Ordinal);
        private static readonly XNamespace Xl = "http://www.w3.org/1999/xlink";

        public Builder(SvgScene s, IReadOnlyDictionary<string, string> v, bool a, double f) { scene = s; vars = v; animate = a; fps = f; }

        public void Build(XElement svg)
        {
            foreach (var e in svg.Descendants()) { var id = (string)e.Attribute("id"); if (id != null) byId[id] = e; }
            foreach (var st in svg.Descendants().Where(e => e.Name.LocalName == "style")) ParseCss(st.Value);
            var rootStyle = new Dictionary<string, string>(StringComparer.Ordinal) { ["fill"] = "#000000" };
            foreach (var child in svg.Elements())
            {
                var el = Node(child, rootStyle, new List<XElement> { svg }, 1);
                if (el != null) scene.Root.Children.Add(el);
            }
        }

        // ───────── CSS ─────────

        private void ParseCss(string css)
        {
            css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
            int i = 0, order = rules.Count;
            while (i < css.Length)
            {
                int open = css.IndexOf('{', i);
                if (open < 0) break;
                string head = css[i..open].Trim();
                int close = Match(css, open);
                string body = css[(open + 1)..close];
                i = close + 1;
                if (head.StartsWith("@keyframes"))
                {
                    string name = head["@keyframes".Length..].Trim();
                    var frames = new List<KeyFrame>();
                    int j = 0;
                    while (j < body.Length)
                    {
                        int o = body.IndexOf('{', j);
                        if (o < 0) break;
                        int c = body.IndexOf('}', o);
                        var decls = Decls(body[(o + 1)..c]);
                        foreach (var sel in body[j..o].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            double at = sel == "from" ? 0 : sel == "to" ? 1 : double.Parse(sel.TrimEnd('%'), CultureInfo.InvariantCulture) / 100;
                            frames.Add(new KeyFrame { At = at, Decls = decls });
                        }
                        j = c + 1;
                    }
                    keyframes[name] = frames.OrderBy(f => f.At).ToList();
                    continue;
                }
                if (head.StartsWith("@media"))
                {
                    // «Меньше движения» программа решает сама (окно не впереди — сцена стоит): блок «reduce» пропускаем,
                    // а правила для «no-preference» (анимации «Орбиты») действуют всегда.
                    if (head.Contains("no-preference")) ParseCss(body);
                    continue;
                }
                var r = new Rule { Decls = Decls(body), Order = order++, Selectors = new() };
                foreach (var sel in head.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    r.Selectors.Add(sel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ParseCompound).ToList());
                rules.Add(r);
            }
        }

        private static int Match(string s, int open)
        {
            int depth = 0;
            for (int k = open; k < s.Length; k++)
            {
                if (s[k] == '{') depth++;
                else if (s[k] == '}' && --depth == 0) return k;
            }
            return s.Length - 1;
        }

        private static Compound ParseCompound(string s)
        {
            var c = new Compound();
            var m = Regex.Match(s, @"^([\w*-]+)?((?:[.#][\w-]+)*)$");
            c.Tag = m.Groups[1].Success && m.Groups[1].Value != "*" ? m.Groups[1].Value : null;
            var parts = Regex.Matches(m.Groups[2].Value, @"([.#])([\w-]+)");
            c.Classes = parts.Where(p => p.Groups[1].Value == ".").Select(p => p.Groups[2].Value).ToArray();
            c.Id = parts.FirstOrDefault(p => p.Groups[1].Value == "#")?.Groups[2].Value;
            return c;
        }

        private static Dictionary<string, string> Decls(string body)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in SplitDecls(body))
            {
                int k = part.IndexOf(':');
                if (k <= 0) continue;
                d[part[..k].Trim()] = part[(k + 1)..].Trim().Replace("!important", "").Trim();
            }
            return d;
        }

        /// <summary>Разделить по «;», не разрывая скобки (var(--a, #fff) и т. п.).</summary>
        private static IEnumerable<string> SplitDecls(string body)
        {
            int depth = 0, start = 0;
            for (int k = 0; k < body.Length; k++)
            {
                if (body[k] == '(') depth++;
                else if (body[k] == ')') depth--;
                else if (body[k] == ';' && depth == 0) { yield return body[start..k]; start = k + 1; }
            }
            if (start < body.Length) yield return body[start..];
        }

        private static bool Matches(Compound c, XElement e)
        {
            if (c.Tag != null && e.Name.LocalName != c.Tag) return false;
            if (c.Id != null && (string)e.Attribute("id") != c.Id) return false;
            if (c.Classes.Length > 0)
            {
                var cls = ((string)e.Attribute("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var x in c.Classes) if (!cls.Contains(x)) return false;
            }
            return true;
        }

        private static bool Matches(List<Compound> sel, XElement e, List<XElement> ancestors)
        {
            if (!Matches(sel[^1], e)) return false;
            int a = ancestors.Count - 1;
            for (int k = sel.Count - 2; k >= 0; k--)
            {
                while (a >= 0 && !Matches(sel[k], ancestors[a])) a--;
                if (a < 0) return false;
                a--;
            }
            return true;
        }

        private static int Specificity(List<Compound> sel) =>
            sel.Sum(c => (c.Id != null ? 100 : 0) + c.Classes.Length * 10 + (c.Tag != null ? 1 : 0));

        private static readonly string[] Inherited = { "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-dasharray", "fill-rule", "fill-opacity", "stroke-opacity", "stroke-miterlimit" };
        private static readonly string[] PresAttrs = { "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-dasharray", "stroke-dashoffset", "fill-rule", "fill-opacity", "stroke-opacity", "opacity", "clip-path", "filter", "vector-effect", "stroke-miterlimit" };

        private Dictionary<string, string> Style(XElement e, Dictionary<string, string> parent, List<XElement> ancestors)
        {
            var s = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var k in Inherited) if (parent.TryGetValue(k, out var v)) s[k] = v;
            foreach (var k in PresAttrs) { var v = (string)e.Attribute(k); if (v != null) s[k] = v; }
            var hits = new List<(int Spec, int Order, Dictionary<string, string> D)>();
            foreach (var r in rules)
                foreach (var sel in r.Selectors)
                    if (Matches(sel, e, ancestors)) { hits.Add((Specificity(sel), r.Order, r.Decls)); break; }
            foreach (var h in hits.OrderBy(h => h.Spec).ThenBy(h => h.Order))
                foreach (var (k, v) in h.D) Assign(s, k, v);
            var inline = (string)e.Attribute("style");
            if (inline != null) foreach (var (k, v) in Decls(inline)) Assign(s, k, v);
            if (s.TryGetValue("fill", out var f) && f == "inherit" && parent.TryGetValue("fill", out var pf)) s["fill"] = pf;
            return s;
        }

        private static void Assign(Dictionary<string, string> s, string k, string v)
        {
            if (k == "animation") { s.Remove("animation-name"); s["animation"] = v; return; }
            s[k] = v;
        }

        // ───────── значения ─────────

        private string Var(string v)
        {
            if (v == null) return null;
            for (int guard = 0; guard < 8 && v.Contains("var(", StringComparison.Ordinal); guard++)
            {
                int i = v.IndexOf("var(", StringComparison.Ordinal);
                int depth = 0, j = i + 3, comma = -1;
                for (; j < v.Length; j++)
                {
                    if (v[j] == '(') depth++;
                    else if (v[j] == ')') { if (--depth == 0) break; }
                    else if (v[j] == ',' && depth == 1 && comma < 0) comma = j;
                }
                string inner = v[(i + 4)..j];
                string name = (comma < 0 ? inner : v[(i + 4)..comma]).Trim().TrimStart('-');
                string fallback = comma < 0 ? "" : v[(comma + 1)..j].Trim();
                string value = vars.TryGetValue(name, out var x) ? x : fallback;
                v = v[..i] + value + v[(j + 1)..];
            }
            return v.Trim();
        }

        private static double Num(string v, double fallback = 0)
        {
            if (string.IsNullOrWhiteSpace(v)) return fallback;
            v = v.Trim();
            if (v.EndsWith("%")) return double.TryParse(v[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p / 100 : fallback;
            v = Regex.Replace(v, "(px|deg)$", "");
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : fallback;
        }

        private double Attr(XElement e, string name, double fallback = 0) => Num(Var((string)e.Attribute(name)), fallback);

        private static Color? ParseColor(string v)
        {
            if (string.IsNullOrWhiteSpace(v) || v == "none" || v == "transparent") return null;
            v = v.Trim();
            var m = Regex.Match(v, @"^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*(?:,\s*([\d.]+)\s*)?\)$");
            if (m.Success)
                return Color.FromArgb((byte)Math.Round(255 * (m.Groups[4].Success ? Num(m.Groups[4].Value, 1) : 1)), (byte)Num(m.Groups[1].Value), (byte)Num(m.Groups[2].Value), (byte)Num(m.Groups[3].Value));
            if (v.StartsWith('#') && v.Length == 4) v = "#" + v[1] + v[1] + v[2] + v[2] + v[3] + v[3];
            try { return (Color)ColorConverter.ConvertFromString(v); } catch { return null; }
        }

        private Brush Paint(string v, double opacity)
        {
            v = Var(v);
            if (string.IsNullOrEmpty(v) || v == "none") return null;
            var u = Regex.Match(v, @"url\(\s*#([\w-]+)\s*\)");
            if (u.Success)
            {
                var g = Gradient(u.Groups[1].Value);
                if (g == null) return null;
                if (opacity >= 0.999) return g;
                var c = g.CloneCurrentValue(); c.Opacity = opacity; c.Freeze(); return c;
            }
            var col = ParseColor(v);
            if (col == null) return null;
            var b = new SolidColorBrush(col.Value) { Opacity = Math.Clamp(opacity, 0, 1) };
            b.Freeze();
            return b;
        }

        private Brush Gradient(string id)
        {
            if (gradients.TryGetValue(id, out var cached)) return cached;
            if (!byId.TryGetValue(id, out var e)) return null;
            // Ссылка на другой градиент (href) — стопы берутся оттуда.
            var stopsOwner = e;
            for (int k = 0; k < 4 && !stopsOwner.Elements().Any(x => x.Name.LocalName == "stop"); k++)
            {
                var href = ((string)stopsOwner.Attribute("href") ?? (string)stopsOwner.Attribute(Xl + "href"))?.TrimStart('#');
                if (href == null || !byId.TryGetValue(href, out stopsOwner)) break;
            }
            var stops = new GradientStopCollection();
            foreach (var s in (stopsOwner ?? e).Elements().Where(x => x.Name.LocalName == "stop"))
            {
                var st = Decls((string)s.Attribute("style") ?? "");
                string col = st.TryGetValue("stop-color", out var sc) ? sc : (string)s.Attribute("stop-color") ?? "#000";
                string op = st.TryGetValue("stop-opacity", out var so) ? so : (string)s.Attribute("stop-opacity") ?? "1";
                var c = ParseColor(Var(col)) ?? Colors.Black;
                c.A = (byte)Math.Round(c.A * Math.Clamp(Num(Var(op), 1), 0, 1));
                stops.Add(new GradientStop(c, Math.Clamp(Num((string)s.Attribute("offset"), 0), 0, 1)));
            }
            bool user = (string)e.Attribute("gradientUnits") == "userSpaceOnUse";
            GradientBrush brush;
            if (e.Name.LocalName == "linearGradient")
            {
                double x1 = Attr(e, "x1", 0), y1 = Attr(e, "y1", 0), x2 = Attr(e, "x2", user ? 0 : 1), y2 = Attr(e, "y2", 0);
                brush = new LinearGradientBrush(stops, new Point(x1, y1), new Point(x2, y2));
            }
            else
            {
                double cx = Attr(e, "cx", 0.5), cy = Attr(e, "cy", 0.5), r = Attr(e, "r", 0.5);
                brush = new RadialGradientBrush(stops)
                {
                    Center = new Point(cx, cy), RadiusX = r, RadiusY = r,
                    GradientOrigin = new Point(Attr(e, "fx", cx), Attr(e, "fy", cy)),
                };
            }
            brush.MappingMode = user ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox;
            brush.Freeze();
            gradients[id] = brush;
            return brush;
        }

        // ───────── преобразования ─────────

        private static Matrix ParseTransform(string t)
        {
            var m = Matrix.Identity;
            if (string.IsNullOrWhiteSpace(t)) return m;
            foreach (Match f in Regex.Matches(t, @"(\w+)\s*\(([^)]*)\)"))
            {
                var a = Regex.Split(f.Groups[2].Value.Trim(), @"[\s,]+").Where(x => x.Length > 0).Select(x => Num(x)).ToArray();
                var k = Matrix.Identity;
                switch (f.Groups[1].Value)
                {
                    case "matrix" when a.Length == 6: k = new Matrix(a[0], a[1], a[2], a[3], a[4], a[5]); break;
                    case "translate": k.Translate(a.ElementAtOrDefault(0), a.Length > 1 ? a[1] : 0); break;
                    case "scale": k.Scale(a.ElementAtOrDefault(0), a.Length > 1 ? a[1] : a.ElementAtOrDefault(0)); break;
                    case "rotate":
                        if (a.Length >= 3) k.RotateAt(a[0], a[1], a[2]); else k.Rotate(a.ElementAtOrDefault(0));
                        break;
                    case "skewX": k.Skew(a.ElementAtOrDefault(0), 0); break;
                    case "skewY": k.Skew(0, a.ElementAtOrDefault(0)); break;
                }
                // SVG: transform="A B" — сначала B, потом A (матрицы умножаются справа налево).
                m = k * m;
            }
            return m;
        }

        // ───────── элементы ─────────

        private UIElement Node(XElement e, Dictionary<string, string> parentStyle, List<XElement> ancestors, double scaleAcc)
        {
            string tag = e.Name.LocalName;
            if (tag is "defs" or "style" or "title" or "desc" or "linearGradient" or "radialGradient" or "clipPath" or "filter" or "metadata") return null;
            var style = Style(e, parentStyle, ancestors);
            var m = ParseTransform((string)e.Attribute("transform"));
            double scale = scaleAcc * Math.Sqrt(Math.Abs(m.Determinant));
            FrameworkElement el;
            var chain = new List<XElement>(ancestors) { e };

            switch (tag)
            {
                case "g":
                case "svg":
                {
                    var c = new Canvas();
                    foreach (var child in e.Elements())
                    {
                        var x = Node(child, style, chain, scale);
                        if (x != null) c.Children.Add(x);
                    }
                    el = c;
                    break;
                }
                case "use":
                {
                    var href = ((string)e.Attribute("href") ?? (string)e.Attribute(Xl + "href"))?.TrimStart('#');
                    if (href == null || !byId.TryGetValue(href, out var target)) return null;
                    var c = new Canvas();
                    var x = Node(target, style, chain, scale);
                    if (x != null) c.Children.Add(x);
                    double ux = Attr(e, "x"), uy = Attr(e, "y");
                    if (ux != 0 || uy != 0) m = new Matrix(1, 0, 0, 1, ux, uy) * m;
                    el = c;
                    break;
                }
                default:
                {
                    var geo = ShapeGeometry(e);
                    if (geo == null) return null;
                    var p = new WPath { Data = geo };
                    ApplyPaint(p, style, scale);
                    el = p;
                    break;
                }
            }
            scene.ElementCount++;

            if (style.TryGetValue("opacity", out var op)) el.Opacity = Math.Clamp(Num(Var(op), 1), 0, 1);
            if (style.TryGetValue("clip-path", out var cp) && Regex.Match(Var(cp), @"url\(\s*#([\w-]+)\s*\)") is { Success: true } cm)
                el.Clip = ClipGeometry(cm.Groups[1].Value);
            if (style.TryGetValue("filter", out var fl) && Regex.Match(Var(fl), @"url\(\s*#([\w-]+)\s*\)") is { Success: true } fm
                && byId.TryGetValue(fm.Groups[1].Value, out var filter))
            {
                var blur = filter.Descendants().FirstOrDefault(x => x.Name.LocalName == "feGaussianBlur");
                if (blur != null && !Exp.Contains("noblur")) el.Effect = new BlurEffect { Radius = Num((string)blur.Attribute("stdDeviation"), 2) * 2.2, RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian };
            }
            var id = (string)e.Attribute("id");
            if (id != null && tag == "g") scene.Groups[id] = el;
            if (id != null) scene.Attrs[id] = e.Attributes().Where(a => a.Name.Namespace == XNamespace.None).ToDictionary(a => a.Name.LocalName, a => a.Value, StringComparer.Ordinal);
            if (tag == "g" && (string)e.Attribute("data-explode") is { Length: > 0 } ex)
            {
                var v = Regex.Split(ex.Trim(), @"[\s,]+").Select(x => Num(x)).ToArray();
                if (v.Length >= 2 && (Math.Abs(v[0]) > 0.01 || Math.Abs(v[1]) > 0.01)) scene.Explode.Add((el, new Vector(v[0], v[1])));
            }
            if (((string)e.Attribute("class") ?? "").Split(' ').Contains("explode-guide")) scene.Guides.Add(el);

            int before = scene.anims.Count;
            bool animated = animate && Animate(el, style, e, m);
            if (scene.anims.Count > before) scene.animated.Add(el);
            if (!animated && !m.IsIdentity) el.RenderTransform = new MatrixTransform(m) { };
            return el;
        }

        private static Geometry ShapeGeometry(XElement e)
        {
            string tag = e.Name.LocalName;
            double A(string n, double f = 0) => Num((string)e.Attribute(n), f);
            Geometry g = tag switch
            {
                "path" => SvgPath.Parse((string)e.Attribute("d") ?? "", (string)e.Attribute("fill-rule") == "evenodd"),
                "rect" => new RectangleGeometry(new Rect(A("x"), A("y"), Math.Max(0, A("width")), Math.Max(0, A("height"))),
                    e.Attribute("rx") != null ? A("rx") : A("ry"), e.Attribute("ry") != null ? A("ry") : A("rx")),
                "circle" => new EllipseGeometry(new Point(A("cx"), A("cy")), A("r"), A("r")),
                "ellipse" => new EllipseGeometry(new Point(A("cx"), A("cy")), A("rx"), A("ry")),
                "polygon" or "polyline" => Poly((string)e.Attribute("points"), tag == "polygon"),
                "line" => new LineGeometry(new Point(A("x1"), A("y1")), new Point(A("x2"), A("y2"))),
                _ => null,
            };
            g?.Freeze();
            return g;
        }

        private static Geometry Poly(string points, bool closed)
        {
            var n = Regex.Split((points ?? "").Trim(), @"[\s,]+").Where(x => x.Length > 0).Select(x => Num(x)).ToArray();
            if (n.Length < 4) return null;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(n[0], n[1]), true, closed);
                var pts = new List<Point>();
                for (int i = 2; i + 1 < n.Length; i += 2) pts.Add(new Point(n[i], n[i + 1]));
                c.PolyLineTo(pts, true, true);
            }
            return g;
        }

        private void ApplyPaint(WPath p, Dictionary<string, string> s, double scale)
        {
            double fo = s.TryGetValue("fill-opacity", out var fov) ? Num(Var(fov), 1) : 1;
            double so = s.TryGetValue("stroke-opacity", out var sov) ? Num(Var(sov), 1) : 1;
            p.Fill = Paint(s.TryGetValue("fill", out var f) ? f : "#000", fo);
            p.Stroke = s.TryGetValue("stroke", out var st) ? Paint(st, so) : null;
            if (p.Data is StreamGeometry sg && s.TryGetValue("fill-rule", out var fr) && Var(fr) == "evenodd" && !sg.IsFrozen) sg.FillRule = FillRule.EvenOdd;
            if (p.Stroke == null) return;
            double w = s.TryGetValue("stroke-width", out var sw) ? Num(Var(sw), 1) : 1;
            // Толщина, не зависящая от масштаба (vector-effect: non-scaling-stroke): делим на накопленный масштаб.
            if (s.TryGetValue("vector-effect", out var ve) && ve == "non-scaling-stroke" && scale > 1e-6) w /= scale;
            p.StrokeThickness = w;
            string cap = s.TryGetValue("stroke-linecap", out var lc) ? Var(lc) : "butt";
            p.StrokeStartLineCap = p.StrokeEndLineCap = p.StrokeDashCap = cap switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat };
            p.StrokeLineJoin = (s.TryGetValue("stroke-linejoin", out var lj) ? Var(lj) : "miter") switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter };
            if (s.TryGetValue("stroke-miterlimit", out var ml)) p.StrokeMiterLimit = Num(Var(ml), 4);
            if (s.TryGetValue("stroke-dasharray", out var da) && Var(da) is { Length: > 0 } dav && dav != "none" && w > 0)
            {
                // В WPF длины штрихов — в толщинах линии, в SVG — в единицах рисунка.
                var parts = Regex.Split(dav, @"[\s,]+").Where(x => x.Length > 0).Select(x => Num(x) / w).ToList();
                if (parts.Count % 2 == 1) parts.AddRange(parts.ToList());
                p.StrokeDashArray = new DoubleCollection(parts);
                if (s.TryGetValue("stroke-dashoffset", out var dof)) p.StrokeDashOffset = Num(Var(dof)) / w;
            }
        }

        private Geometry ClipGeometry(string id)
        {
            if (!byId.TryGetValue(id, out var cp)) return null;
            var group = new GeometryGroup();
            foreach (var child in cp.Elements())
            {
                Geometry g = child.Name.LocalName == "use"
                    && byId.TryGetValue(((string)child.Attribute("href") ?? (string)child.Attribute(Xl + "href") ?? "").TrimStart('#'), out var t)
                    ? ShapeGeometry(t) : ShapeGeometry(child);
                if (g == null) continue;
                var m = ParseTransform((string)child.Attribute("transform"));
                if (!m.IsIdentity) { g = g.Clone(); g.Transform = new MatrixTransform(m); }
                group.Children.Add(g);
            }
            var outer = ParseTransform((string)cp.Attribute("transform"));
            if (!outer.IsIdentity) group.Transform = new MatrixTransform(outer);
            group.Freeze();
            return group;
        }

        // ───────── анимации ─────────

        private sealed class Anim { public string Name; public double Duration = 0, Delay; public string Timing = "ease"; public bool Infinite, Alternate; public double Count = 1; }

        private Anim ReadAnim(Dictionary<string, string> s)
        {
            var a = new Anim();
            if (s.TryGetValue("animation", out var sh))
            {
                var times = new List<double>();
                foreach (var tok in Regex.Matches(Var(sh), @"cubic-bezier\([^)]*\)|steps\([^)]*\)|\S+").Select(x => x.Value))
                {
                    if (Regex.IsMatch(tok, @"^-?[\d.]+m?s$")) times.Add(tok.EndsWith("ms") ? Num(tok[..^2]) / 1000 : Num(tok[..^1]));
                    else if (tok is "linear" or "ease" or "ease-in" or "ease-out" or "ease-in-out" || tok.StartsWith("cubic-bezier")) a.Timing = tok;
                    else if (tok == "infinite") a.Infinite = true;
                    else if (tok is "alternate" or "alternate-reverse") a.Alternate = true;
                    else if (tok is "normal" or "forwards" or "backwards" or "both" or "running" or "paused" or "reverse") { }
                    else if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out double cnt)) a.Count = cnt;
                    else a.Name = tok;
                }
                if (times.Count > 0) a.Duration = times[0];
                if (times.Count > 1) a.Delay = times[1];
            }
            if (s.TryGetValue("animation-name", out var n)) a.Name = Var(n);
            if (s.TryGetValue("animation-duration", out var d)) a.Duration = Seconds(Var(d));
            if (s.TryGetValue("animation-delay", out var dl)) a.Delay = Seconds(Var(dl));
            if (s.TryGetValue("animation-timing-function", out var tf)) a.Timing = Var(tf);
            if (s.TryGetValue("animation-iteration-count", out var ic)) { if (Var(ic) == "infinite") a.Infinite = true; else a.Count = Num(Var(ic), 1); }
            if (s.TryGetValue("animation-direction", out var dir) && Var(dir).StartsWith("alternate")) a.Alternate = true;
            return a.Name == null || a.Name == "none" || a.Duration <= 0 ? null : a;
        }

        private static double Seconds(string v) => v.EndsWith("ms") ? Num(v[..^2]) / 1000 : Num(v.TrimEnd('s'));

        private static (double, double, double, double) Bezier(string t) => t switch
        {
            "linear" => (0, 0, 1, 1),
            "ease-in" => (0.42, 0, 1, 1),
            "ease-out" => (0, 0, 0.58, 1),
            "ease-in-out" => (0.42, 0, 0.58, 1),
            _ when t != null && t.StartsWith("cubic-bezier") =>
                Regex.Matches(t, @"-?[\d.]+").Select(x => Num(x.Value)).ToArray() is { Length: 4 } b ? (b[0], b[1], b[2], b[3]) : (0.25, 0.1, 0.25, 1),
            _ => (0.25, 0.1, 0.25, 1),
        };

        private sealed class Fn { public string Kind; public double A, B; }

        private static List<Fn> ParseFns(string t)
        {
            var list = new List<Fn>();
            if (string.IsNullOrWhiteSpace(t) || t == "none") return list;
            foreach (Match f in Regex.Matches(t, @"(\w+)\s*\(([^)]*)\)"))
            {
                var a = Regex.Split(f.Groups[2].Value.Trim(), @"[\s,]+").Where(x => x.Length > 0).Select(x => Num(x)).ToArray();
                double x0 = a.ElementAtOrDefault(0);
                switch (f.Groups[1].Value)
                {
                    case "translate": list.Add(new Fn { Kind = "t", A = x0, B = a.Length > 1 ? a[1] : 0 }); break;
                    case "translateX": list.Add(new Fn { Kind = "t", A = x0, B = 0 }); break;
                    case "translateY": list.Add(new Fn { Kind = "t", A = 0, B = x0 }); break;
                    case "rotate": list.Add(new Fn { Kind = "r", A = x0 }); break;
                    case "scale": list.Add(new Fn { Kind = "s", A = x0, B = a.Length > 1 ? a[1] : x0 }); break;
                    case "scaleX": list.Add(new Fn { Kind = "s", A = x0, B = 1 }); break;
                    case "scaleY": list.Add(new Fn { Kind = "s", A = 1, B = x0 }); break;
                }
            }
            return list;
        }

        /// <summary>Повесить анимацию из CSS. true — у элемента анимируется transform (свой transform атрибута тогда не действует, как в браузере).</summary>
        private bool Animate(FrameworkElement el, Dictionary<string, string> s, XElement e, Matrix attr)
        {
            var a = ReadAnim(s);
            if (a == null || !keyframes.TryGetValue(a.Name, out var frames) || frames.Count == 0) return false;
            bool hasTransform = frames.Any(f => f.Decls.ContainsKey("transform"));
            bool hasOpacity = frames.Any(f => f.Decls.ContainsKey("opacity"));
            bool hasDash = frames.Any(f => f.Decls.ContainsKey("stroke-dashoffset"));

            if (hasTransform)
            {
                // Шаблон функций — из кадра, где их больше всего; недостающие в других кадрах — тождественные.
                var parsed = frames.Select(f => f.Decls.TryGetValue("transform", out var t) ? ParseFns(Var(t)) : null).ToList();
                var template = parsed.Where(p => p != null).OrderByDescending(p => p.Count).First().Select(f => f.Kind).ToList();
                var origin = Origin(el, s, e);
                var group = new TransformGroup();
                group.Children.Add(new TranslateTransform(-origin.X, -origin.Y));
                // CSS «translate rotate» — сначала поворот, потом сдвиг: в TransformGroup — в обратном порядке.
                var parts = new List<(string Kind, Transform T)>();
                for (int k = template.Count - 1; k >= 0; k--)
                {
                    Transform t = template[k] switch { "r" => new RotateTransform(), "s" => new ScaleTransform(), _ => new TranslateTransform() };
                    parts.Add((template[k], t));
                    group.Children.Add(t);
                }
                group.Children.Add(new TranslateTransform(origin.X, origin.Y));
                el.RenderTransform = group;
                for (int k = 0; k < template.Count; k++)
                {
                    var (kind, tr) = parts[template.Count - 1 - k];
                    int index = k;
                    double Get(int frame, bool second)
                    {
                        var fns = parsed[frame];
                        if (fns == null) return kind == "s" ? 1 : 0;
                        // k-я функция этого вида в кадре (если кадр короче шаблона — по порядку вида)
                        int nth = template.Take(index + 1).Count(x => x == kind) - 1;
                        var same = fns.Where(f => f.Kind == kind).ToList();
                        if (nth >= same.Count) return kind == "s" ? 1 : 0;
                        return second ? same[nth].B : same[nth].A;
                    }
                    switch (kind)
                    {
                        case "r": Run(tr, RotateTransform.AngleProperty, frames, i => Get(i, false), a, 0); break;
                        case "s":
                            Run(tr, ScaleTransform.ScaleXProperty, frames, i => Get(i, false), a, 1);
                            Run(tr, ScaleTransform.ScaleYProperty, frames, i => Get(i, true), a, 1);
                            break;
                        default:
                            Run(tr, TranslateTransform.XProperty, frames, i => Get(i, false), a, 0);
                            Run(tr, TranslateTransform.YProperty, frames, i => Get(i, true), a, 0);
                            break;
                    }
                }
            }
            if (hasOpacity)
            {
                double baseOp = el.Opacity;
                Run(el, UIElement.OpacityProperty, frames, i => frames[i].Decls.TryGetValue("opacity", out var o) ? Num(Var(o), baseOp) : double.NaN, a, baseOp);
            }
            if (hasDash && el is WPath p && p.StrokeThickness > 0)
            {
                double w = p.StrokeThickness, baseDash = p.StrokeDashOffset;
                Run(p, WPath.StrokeDashOffsetProperty, frames, i => frames[i].Decls.TryGetValue("stroke-dashoffset", out var o) ? Num(Var(o)) / w : double.NaN, a, baseDash);
            }
            return hasTransform;
        }

        /// <summary>Точка, вокруг которой крутится и масштабируется элемент (transform-box + transform-origin).</summary>
        private Point Origin(FrameworkElement el, Dictionary<string, string> s, XElement e)
        {
            string box = s.TryGetValue("transform-box", out var b) ? Var(b) : "view-box";
            string org = s.TryGetValue("transform-origin", out var o) ? Var(o) : (box == "fill-box" ? "50% 50%" : "0 0");
            org = org.Replace("center", "50%").Replace("left", "0%").Replace("right", "100%").Replace("top", "0%").Replace("bottom", "100%");
            var parts = org.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string ox = parts.ElementAtOrDefault(0) ?? "50%", oy = parts.ElementAtOrDefault(1) ?? ox;
            if (box != "fill-box")
                return new Point(ox.EndsWith('%') ? 900 * Num(ox) : Num(ox), oy.EndsWith('%') ? 720 * Num(oy) : Num(oy));
            var r = Bounds(el);
            double X(string v, double start, double size) => v.EndsWith('%') ? start + size * Num(v) : start + Num(v);
            return new Point(X(ox, r.X, r.Width), X(oy, r.Y, r.Height));
        }

        /// <summary>Рамка геометрии элемента в его собственных координатах (без его transform, с transform детей).</summary>
        private static Rect Bounds(UIElement el)
        {
            switch (el)
            {
                case WPath p: return p.Data?.Bounds ?? Rect.Empty;
                case Panel c:
                {
                    var r = Rect.Empty;
                    foreach (UIElement ch in c.Children)
                    {
                        var b = Bounds(ch);
                        if (b.IsEmpty) continue;
                        if (ch.RenderTransform is { } t && !t.Value.IsIdentity) b = t.TransformBounds(b);
                        r.Union(b);
                    }
                    return r.IsEmpty ? new Rect(0, 0, 0, 0) : r;
                }
                default: return Rect.Empty;
            }
        }

        private void Run(DependencyObject target, DependencyProperty prop, List<KeyFrame> frames, Func<int, double> value, Anim a, double baseValue)
        {
            if (Exp.Contains("nodash") && prop == WPath.StrokeDashOffsetProperty) return;
            if (Exp.Contains("noopacity") && prop == UIElement.OpacityProperty) return;
            if (Exp.Contains("notransform") && prop != UIElement.OpacityProperty && prop != WPath.StrokeDashOffsetProperty) return;
            var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(a.Duration) };
            var known = new List<(double At, double V, string Timing)>();
            for (int i = 0; i < frames.Count; i++)
            {
                double v = value(i);
                if (double.IsNaN(v)) continue;
                string timing = frames[i].Decls.TryGetValue("animation-timing-function", out var t) ? Var(t) : a.Timing;
                known.Add((frames[i].At, v, timing));
            }
            if (known.Count == 0) return;
            if (known[0].At > 0) known.Insert(0, (0, baseValue, a.Timing));
            if (known[^1].At < 1) known.Add((1, baseValue, a.Timing));
            for (int i = 0; i < known.Count; i++)
            {
                var kt = KeyTime.FromPercent(Math.Clamp(known[i].At, 0, 1));
                if (i == 0) { anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(known[i].V, kt)); continue; }
                // Кривая отрезка — из кадра, с которого отрезок начинается (как в CSS).
                var (x1, y1, x2, y2) = Bezier(known[i - 1].Timing);
                anim.KeyFrames.Add(new SplineDoubleKeyFrame(known[i].V, kt, new KeySpline(Math.Clamp(x1, 0, 1), Math.Clamp(y1, 0, 1), Math.Clamp(x2, 0, 1), Math.Clamp(y2, 0, 1))));
            }
            anim.AutoReverse = a.Alternate;
            anim.RepeatBehavior = a.Infinite ? RepeatBehavior.Forever : new RepeatBehavior(Math.Max(1, a.Count));
            anim.FillBehavior = FillBehavior.HoldEnd;
            if (a.Delay > 0) anim.BeginTime = TimeSpan.FromSeconds(a.Delay);
            Timeline.SetDesiredFrameRate(anim, (int)fps);
            anim.Freeze();
            // Отрицательная задержка в CSS — анимация уже идёт: начать с нужного места цикла.
            double seek = a.Delay < 0 ? -a.Delay % (a.Duration * (a.Alternate ? 2 : 1)) : 0;
            scene.anims.Add(new AnimSlot(target, prop, anim, seek));
            if (prop == WPath.StrokeDashOffsetProperty) scene.repaint.Add(target);
        }
    }
}

/// <summary>Разбор атрибута d из SVG (M L H V C S Q T A Z, относительные и абсолютные) в геометрию WPF.</summary>
internal static class SvgPath
{
    public static Geometry Parse(string d, bool evenOdd)
    {
        var g = new StreamGeometry { FillRule = evenOdd ? FillRule.EvenOdd : FillRule.Nonzero };
        using (var c = g.Open())
        {
            var tk = Tokens(d);
            int i = 0;
            char cmd = ' ';
            Point cur = default, start = default, lastCtrl = default;
            char prev = ' ';
            bool open = false;
            double N() => i < tk.Count && !tk[i].IsCmd ? tk[i++].Num : 0;
            while (i < tk.Count)
            {
                if (tk[i].IsCmd) cmd = tk[i++].Cmd;
                else if (cmd == ' ') break;
                bool rel = char.IsLower(cmd);
                char C = char.ToUpperInvariant(cmd);
                Point P(double x, double y) => rel ? new Point(cur.X + x, cur.Y + y) : new Point(x, y);
                switch (C)
                {
                    case 'M':
                        if (open) { } // предыдущая фигура остаётся незамкнутой
                        cur = P(N(), N()); start = cur;
                        c.BeginFigure(cur, true, false); open = true;
                        cmd = rel ? 'l' : 'L';   // дальнейшие пары — как L
                        prev = 'M';
                        continue;
                    case 'L': cur = P(N(), N()); c.LineTo(cur, true, true); break;
                    case 'H': cur = new Point(rel ? cur.X + N() : N(), cur.Y); c.LineTo(cur, true, true); break;
                    case 'V': cur = new Point(cur.X, rel ? cur.Y + N() : N()); c.LineTo(cur, true, true); break;
                    case 'C':
                    {
                        var p1 = P(N(), N()); var p2 = P(N(), N()); var p = P(N(), N());
                        c.BezierTo(p1, p2, p, true, true); lastCtrl = p2; cur = p; break;
                    }
                    case 'S':
                    {
                        var p1 = prev is 'C' or 'S' ? new Point(2 * cur.X - lastCtrl.X, 2 * cur.Y - lastCtrl.Y) : cur;
                        var p2 = P(N(), N()); var p = P(N(), N());
                        c.BezierTo(p1, p2, p, true, true); lastCtrl = p2; cur = p; break;
                    }
                    case 'Q':
                    {
                        var p1 = P(N(), N()); var p = P(N(), N());
                        c.QuadraticBezierTo(p1, p, true, true); lastCtrl = p1; cur = p; break;
                    }
                    case 'T':
                    {
                        var p1 = prev is 'Q' or 'T' ? new Point(2 * cur.X - lastCtrl.X, 2 * cur.Y - lastCtrl.Y) : cur;
                        var p = P(N(), N());
                        c.QuadraticBezierTo(p1, p, true, true); lastCtrl = p1; cur = p; break;
                    }
                    case 'A':
                    {
                        double rx = N(), ry = N(), rot = N();
                        bool large = N() != 0, sweep = N() != 0;
                        var p = P(N(), N());
                        c.ArcTo(p, new Size(Math.Abs(rx), Math.Abs(ry)), rot, large, sweep ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, true);
                        cur = p; break;
                    }
                    case 'Z':
                        // StreamGeometry не замыкает уже начатую фигуру задним числом — замыкаем линией к началу.
                        if (open && cur != start) c.LineTo(start, true, true);
                        cur = start; prev = 'Z';
                        cmd = ' ';      // после Z числа без команды — ошибка в данных: дальше не разбираем
                        continue;
                    default: i++; break;
                }
                prev = C;
            }
        }
        g.Freeze();
        return g;
    }

    private readonly struct Tok { public readonly bool IsCmd; public readonly char Cmd; public readonly double Num; public Tok(char c) { IsCmd = true; Cmd = c; Num = 0; } public Tok(double n) { IsCmd = false; Cmd = ' '; Num = n; } }

    /// <summary>Числа в SVG пишут слитно: «1.5.5» — это 1.5 и .5, «-1-2» — −1 и −2, флаги дуги — «01».</summary>
    private static List<Tok> Tokens(string d)
    {
        var list = new List<Tok>();
        int i = 0;
        char lastCmd = ' ';
        int argIndex = 0;
        while (i < d.Length)
        {
            char ch = d[i];
            if (char.IsLetter(ch) && ch != 'e' && ch != 'E') { list.Add(new Tok(ch)); lastCmd = char.ToUpperInvariant(ch); argIndex = 0; i++; continue; }
            if (char.IsWhiteSpace(ch) || ch == ',') { i++; continue; }
            // флаги дуги (4-й и 5-й аргумент) — одиночные цифры 0/1, могут идти слитно
            if (lastCmd == 'A' && (argIndex % 7 == 3 || argIndex % 7 == 4) && (ch == '0' || ch == '1'))
            {
                list.Add(new Tok(ch - '0')); argIndex++; i++; continue;
            }
            int s = i;
            if (d[i] is '+' or '-') i++;
            bool dot = false, exp = false;
            while (i < d.Length)
            {
                char c = d[i];
                if (char.IsDigit(c)) { i++; continue; }
                if (c == '.' && !dot && !exp) { dot = true; i++; continue; }
                if ((c == 'e' || c == 'E') && !exp) { exp = true; i++; if (i < d.Length && d[i] is '+' or '-') i++; continue; }
                break;
            }
            if (i == s) { i++; continue; }
            list.Add(new Tok(double.Parse(d[s..i], NumberStyles.Float, CultureInfo.InvariantCulture)));
            argIndex++;
        }
        return list;
    }
}
