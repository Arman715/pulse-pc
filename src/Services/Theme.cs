using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using PulsePC.Blueprint;

namespace PulsePC;

/// <summary>
/// Тема оформления: светлый лист «Чертёж» (бумага и тушь) или тёмный (графитовый лист и светлая тушь).
/// Выбирается кнопкой в заголовке окна и вступает в силу после перезапуска; по умолчанию — как в Windows
/// («Параметры» → «Персонализация» → «Цвета» → режим приложений).
/// Все цвета программы идут из одного места: кисти App.xaml (меняется их цвет до первого окна), Palette (код)
/// и BlueprintPalette (чертежи). Красный остаётся главным акцентом в обеих темах, в тёмной он чуть светлее для контраста.
/// </summary>
public static class Theme
{
    public const string SettingKey = "ui.theme";
    /// <summary>Стиль оформления: blueprint («Чертёж», как было) или один из StyleCatalog (arcade, sakura, volcano, orbit).</summary>
    public const string StyleKey = "ui.style";

    public static bool Dark { get; private set; }
    /// <summary>Выбранный стиль (null — «Чертёж»).</summary>
    public static Styles.StyleInfo Style { get; private set; }
    /// <summary>Название стиля для шапок («ЧЕРТЁЖ», «САКУРА»…).</summary>
    public static string StyleTitle => Style == null ? L.T("ЧЕРТЁЖ") : HeroUpper ? (L.En ? Style.En : Style.Name).ToUpperInvariant() : (L.En ? Style.En : Style.Name);
    public static string Code => Dark ? "dark" : "light";

    private static readonly Dictionary<string, (string Light, string Dark)> Colors = new()
    {
        ["Base"] = ("#F2EEE5", "#1C1B19"),
        ["Raised"] = ("#F8F5EE", "#24231F"),
        ["Track"] = ("#E9E4D8", "#2E2C28"),
        ["Line"] = ("#CFC7B8", "#3E3B35"),
        ["LineStrong"] = ("#A39B8C", "#625D54"),
        ["GridMinor"] = ("#E4DED2", "#282622"),
        ["GridMajor"] = ("#D3CBBB", "#36332E"),
        ["Ink1"] = ("#1A1917", "#EEE9DF"),
        ["Ink2"] = ("#45423C", "#CBC4B7"),
        ["Ink3"] = ("#6F6A60", "#9E978B"),
        ["Ink4"] = ("#A8A194", "#6E685E"),
        ["Accent"] = ("#C23B22", "#E2583B"),
        ["Lime"] = ("#C23B22", "#E2583B"),
        ["RedHover"] = ("#A93219", "#EE6D51"),
        ["RedPressed"] = ("#8F2914", "#C9472D"),
        ["RedTint"] = ("#F3DFD6", "#3D2620"),
        ["Warn"] = ("#95580F", "#DDA24B"),
        ["WarnTint"] = ("#F1E3C8", "#3A2F1D"),
        ["Bad"] = ("#9E1B32", "#EC6479"),
        ["BadTint"] = ("#F1D9DC", "#3E2329"),
        ["Good"] = ("#2E7D4F", "#5BC98A"),
        ["GoodTint"] = ("#DCEBDF", "#1F3227"),
        ["OnRed"] = ("#FBF8F2", "#FFF9F2"),
        ["WindowEdge"] = ("#BDB5A6", "#4A463F"),
        // Чертежи: грани и глубина.
        ["BpSide"] = ("#ECE7DC", "#22211E"),
        ["BpSide2"] = ("#E4DED2", "#292724"),
        ["BpRecess"] = ("#D8D1C2", "#35322D"),
        ["BpDark"] = ("#45423C", "#0E0E0D"),
    };

    /// <summary>Тема из настройки ("light", "dark" или пусто — как в Windows). Один раз при запуске, до первого окна.</summary>
    public static void Init(string setting, string style = null)
    {
        if (Environment.GetEnvironmentVariable("PULSEPC_THEME") is "light" or "dark") setting = Environment.GetEnvironmentVariable("PULSEPC_THEME");
        if (Environment.GetEnvironmentVariable("PULSEPC_STYLE") is { Length: > 0 } forced) style = forced;
        Dark = Resolve(setting) == "dark";
        Style = string.IsNullOrEmpty(style) || style == Styles.StyleCatalog.Blueprint ? null : Styles.StyleCatalog.Get(style);
    }

    /// <summary>
    /// Цвет ключа программы из палитры стиля. В палитре стиля — роли страницы макетов (base, raised, ink1…, accent, tint,
    /// warn, bad, onacc, edge); остальное программа выводит из них (оттенки наведения, подложки предупреждений, грани чертежа).
    /// </summary>
    private static Color? StyleColor(string key)
    {
        if (Style == null) return null;
        Color P(string k, string fb = "#FF00FF") => Styles.StyleCatalog.ColorOf(Style, Dark, k, (Color)ColorConverter.ConvertFromString(fb));
        Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        Color baseC = P("base"), ink1 = P("ink1"), accent = P("accent");
        return key switch
        {
            "Base" => baseC, "Raised" => P("raised"), "Track" => P("track"), "Line" => P("line"), "LineStrong" => P("linestrong"),
            "GridMinor" => P("gridminor"), "GridMajor" => P("gridmajor"),
            "Ink1" => ink1, "Ink2" => P("ink2"), "Ink3" => P("ink3"), "Ink4" => Mix(P("ink3"), baseC, 0.4),
            "Accent" or "Lime" => accent,
            "RedHover" => Mix(accent, Dark ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black, 0.12),
            "RedPressed" => Mix(accent, System.Windows.Media.Colors.Black, 0.2),
            "RedTint" => P("tint"),
            "Warn" => P("warn"), "WarnTint" => Mix(P("warn"), baseC, 0.84),
            "Bad" => P("bad"), "BadTint" => Mix(P("bad"), baseC, 0.84),
            "Good" => Dark ? Mix(Color.FromRgb(0x5B, 0xC9, 0x8A), ink1, 0.1) : Mix(Color.FromRgb(0x2E, 0x7D, 0x4F), ink1, 0.1),
            "GoodTint" => Mix(Dark ? Color.FromRgb(0x5B, 0xC9, 0x8A) : Color.FromRgb(0x2E, 0x7D, 0x4F), baseC, 0.84),
            "OnRed" => P("onacc"), "WindowEdge" => P("edge"),
            "BpSide" => Mix(baseC, ink1, 0.03), "BpSide2" => Mix(baseC, ink1, 0.06), "BpRecess" => Mix(baseC, ink1, 0.12),
            "BpDark" => Dark ? Mix(baseC, System.Windows.Media.Colors.Black, 0.5) : P("ink2"),
            _ => null,
        };
    }

    /// <summary>"light" или "dark": явный выбор или режим приложений Windows.</summary>
    public static string Resolve(string setting)
    {
        if (setting is "light" or "dark") return setting;
        return WindowsDark() ? "dark" : "light";
    }

    public static bool WindowsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static Color ColorOf(string key) => StyleColor(key) ??
        (Color)ColorConverter.ConvertFromString(Colors.TryGetValue(key, out var c) ? (Dark ? c.Dark : c.Light) : "#FF00FF");

    /// <summary>Цвет тёмной темы независимо от выбранной (оверлей поверх игры всегда тёмный).</summary>
    public static Color DarkColorOf(string key) =>
        (Color)ColorConverter.ConvertFromString(Colors.TryGetValue(key, out var c) ? c.Dark : "#FF00FF");

    /// <summary>Замороженная кисть цвета темы (для кода; можно пользоваться из любого потока).</summary>
    public static Brush Brush(string key)
    {
        var b = new SolidColorBrush(ColorOf(key));
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Перекрасить кисти App.xaml под тему. Меняется цвет самих кистей, а не записи словаря: стили App.xaml уже держат
    /// ссылки на эти кисти, поэтому и они получают новый цвет. Плюс палитра чертежей.
    /// </summary>
    public static void Apply(ResourceDictionary resources)
    {
        if (!Dark && Style == null) return;      // светлый «Чертёж» — цвета App.xaml как есть
        foreach (var (key, _) in Colors)
        {
            if (!resources.Contains(key))
            {
                if (!key.StartsWith("Bp")) resources[key] = new SolidColorBrush(ColorOf(key));
                continue;
            }
            if (resources[key] is SolidColorBrush brush)
            {
                if (brush.IsFrozen) resources[key] = new SolidColorBrush(ColorOf(key));
                else brush.Color = ColorOf(key);
            }
        }
        // Стиль пиктограмм берёт цвет из привязки с запасным значением — запасное в разметке не может быть «живым»,
        // поэтому стиль пересобирается с кистью темы.
        if (resources["Icon"] is Style icon)
        {
            var fresh = new Style(icon.TargetType, icon.BasedOn);
            foreach (var setter in icon.Setters.OfType<Setter>())
            {
                if (setter.Property == System.Windows.Shapes.Shape.StrokeProperty && setter.Value is System.Windows.Data.Binding b)
                {
                    var nb = new System.Windows.Data.Binding(b.Path.Path) { RelativeSource = b.RelativeSource, FallbackValue = resources["Ink1"] };
                    fresh.Setters.Add(new Setter(setter.Property, nb));
                }
                else fresh.Setters.Add(new Setter(setter.Property, setter.Value, setter.TargetName));
            }
            foreach (var t in icon.Triggers) fresh.Triggers.Add(t);
            resources["Icon"] = fresh;
        }

        ApplyFonts(resources);
        ApplyMaterials(resources);

        BlueprintPalette.Paper = ColorOf("Base");
        BlueprintPalette.Side = ColorOf("BpSide");
        BlueprintPalette.Side2 = ColorOf("BpSide2");
        BlueprintPalette.Recess = ColorOf("BpRecess");
        BlueprintPalette.Dark = ColorOf("BpDark");
        BlueprintPalette.Ink1 = ColorOf("Ink1");
        BlueprintPalette.Ink2 = ColorOf("Ink2");
        BlueprintPalette.Ink3 = ColorOf("Ink3");
        BlueprintPalette.Ink4 = ColorOf("Ink4");
        BlueprintPalette.Red = ColorOf("Accent");
        BlueprintPalette.RedTint = ColorOf("RedTint");
        BlueprintPalette.Warn = ColorOf("Warn");
        BlueprintPalette.Apply();
    }

    /// <summary>Шрифты стиля: крупное название листа (SheetTitle) и заголовки (DisplayFont). Только для стилей; «Чертёж» — как в App.xaml.</summary>
    private record StyleFonts(string Hero, FontWeight HeroWeight, double HeroSize, bool HeroUpper, string Head, FontWeight? HeadWeight);

    private static readonly Dictionary<string, StyleFonts> Fonts = new()
    {
        // Размеры — по макетам (крупная шапка 34 px макета = 44 px программы).
        ["arcade"] = new("Press Start 2P", FontWeights.Normal, 32, true, "Russo One", FontWeights.Normal),
        ["sakura"] = new("Unbounded", FontWeights.SemiBold, 38, false, "Unbounded", FontWeights.SemiBold),
        ["volcano"] = new("Oswald", FontWeights.SemiBold, 46, true, null, null),
        ["orbit"] = new("Segoe UI Variable Display, Segoe UI", FontWeights.Light, 44, true, null, null),
    };

    private static readonly Uri FontBase = new("pack://application:,,,/");

    /// <summary>Семейство из шрифтов стиля (встроены в программу) или системное.</summary>
    public static FontFamily StyleFont(string name) =>
        name is "Press Start 2P" or "Russo One" or "Unbounded" or "Oswald" ? new FontFamily(FontBase, "./Styles/Fonts/#" + name) : new FontFamily(name);

    /// <summary>Цвет «Чертежа» (светлого или тёмного) — для миниатюр в выборе оформления.</summary>
    public static Color BlueprintColor(string key, bool dark) =>
        (Color)ColorConverter.ConvertFromString(Colors.TryGetValue(key, out var c) ? (dark ? c.Dark : c.Light) : "#808080");

    /// <summary>Шрифт крупного названия стиля (для карточек выбора оформления).</summary>
    public static (FontFamily Font, FontWeight Weight, bool Upper) HeroFontOf(string styleId) =>
        Fonts.TryGetValue(styleId ?? "", out var f) ? (StyleFont(f.Hero), f.HeroWeight, f.HeroUpper) : (new FontFamily("Bahnschrift"), FontWeights.Bold, true);

    /// <summary>Крупное название листа в верхнем регистре или как есть (у «Сакуры» по макету — как есть).</summary>
    public static bool HeroUpper => Style == null || !Fonts.TryGetValue(Style.Id, out var f) || f.HeroUpper;

    /// <summary>Шрифт заголовков выбранного стиля (для самопроверки и кода, который рисует сам).</summary>
    public static string HeadFontName => Style != null && Fonts.TryGetValue(Style.Id, out var f) ? f.Head : null;
    public static string HeroFontName => Style != null && Fonts.TryGetValue(Style.Id, out var f) ? f.Hero : null;

    private static void ApplyFonts(ResourceDictionary resources)
    {
        if (Style == null || !Fonts.TryGetValue(Style.Id, out var f)) return;
        if (resources["SheetTitle"] is Style sheet)
        {
            var fresh = Clone(sheet, null);
            Set(fresh, System.Windows.Controls.TextBlock.FontFamilyProperty, StyleFont(f.Hero));
            Set(fresh, System.Windows.Controls.TextBlock.FontWeightProperty, f.HeroWeight);
            Set(fresh, System.Windows.Controls.TextBlock.FontSizeProperty, f.HeroSize);
            Set(fresh, System.Windows.Controls.TextBlock.LineHeightProperty, Math.Max(44, f.HeroSize));
            resources["SheetTitle"] = fresh;
        }
        if (f.Head == null || resources["DisplayFont"] is not FontFamily old) return;
        var head = StyleFont(f.Head);
        resources["DisplayFont"] = head;
        // Стили App.xaml взяли DisplayFont через StaticResource ещё при разборе — пересобираются с новым шрифтом
        // (окна ещё не созданы, их разметка возьмёт уже новые стили).
        foreach (var key in resources.Keys.Cast<object>().ToList())
        {
            if (resources[key] is not Style st) continue;
            if (!st.Setters.OfType<Setter>().Any(s => s.Property == System.Windows.Controls.TextBlock.FontFamilyProperty && ReferenceEquals(s.Value, old))) continue;
            var fresh = Clone(st, old, head);
            if (f.HeadWeight is { } w && st.Setters.OfType<Setter>().Any(s => s.Property == System.Windows.Controls.TextBlock.FontWeightProperty))
                Set(fresh, System.Windows.Controls.TextBlock.FontWeightProperty, w);
            resources[key] = fresh;
        }
        // Широкий Unbounded: длинные названия деталей («Материнская плата») в заголовке панели — чуть мельче.
        if (f.Head == "Unbounded" && resources["PanelTitle"] is Style pt)
        {
            var small = Clone(pt, null);
            Set(small, System.Windows.Controls.TextBlock.FontSizeProperty, 21.0);
            resources["PanelTitle"] = small;
        }
    }

    // ───────── материал окна по стилю (из style.css утверждённых макетов) ─────────

    /// <summary>Шапка листа: линия под заголовком (у «Аркады» — пиксельный пунктир, у «Вулкана» — тлеющая трещина).</summary>
    public static Brush HeaderRule { get; private set; }
    public static double HeaderRuleHeight { get; private set; } = 1;
    public static Color? HeaderRuleGlow { get; private set; }

    private static void ApplyMaterials(ResourceDictionary r)
    {
        if (Style == null) return;
        Color P(string k) => Styles.StyleCatalog.ColorOf(Style, Dark, k, System.Windows.Media.Colors.Magenta);
        static Color Mix(Color a, Color b, double t) => Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        static Color A(Color c, double a) => Color.FromArgb((byte)(255 * a), c.R, c.G, c.B);
        static Color H(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        static Brush V(params (Color C, double At)[] stops)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            foreach (var (c, at) in stops) b.GradientStops.Add(new GradientStop(c, at));
            b.Freeze(); return b;
        }
        static Brush Hz(params (Color C, double At)[] stops)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0.4), EndPoint = new Point(1, 0.6) };
            foreach (var (c, at) in stops) b.GradientStops.Add(new GradientStop(c, at));
            b.Freeze(); return b;
        }
        static Brush S(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Effect Shadow(Color c, double opacity, double blur, double depth)
        {
            var e = new DropShadowEffect { Color = c, Opacity = opacity, BlurRadius = blur, ShadowDepth = depth, Direction = 270, RenderingBias = RenderingBias.Performance };
            e.Freeze(); return e;
        }
        Color white = System.Windows.Media.Colors.White, black = System.Windows.Media.Colors.Black, clear = System.Windows.Media.Colors.Transparent;
        Color bas = P("base"), raised = P("raised"), line = P("line"), strong = P("linestrong"), accent = P("accent"), tint = P("tint");
        var transparent = A(bas, 0);

        void Common(double btn, double pri, double item, double toggle, double thumb, double card)
        {
            r["BtnCorner"] = new CornerRadius(btn); r["BtnRadius"] = btn; r["PriCorner"] = new CornerRadius(pri);
            r["ItemCorner"] = new CornerRadius(item); r["ToggleRadius"] = toggle; r["ThumbRadius"] = thumb;
            r["CardCorner"] = new CornerRadius(card); r["CardMargin"] = new Thickness(5, 4, 5, 4); r["StripSepOpacity"] = 0.0;
            r["FootBand"] = S(Mix(raised, bas, 0.5));
            r["RailBand"] = V((A(raised, 0.7), 0), (transparent, 0.6));
        }

        switch (Style.Id)
        {
            case "arcade":
                // Лакированный пластик автомата: светлый кант сверху, мягкая тень, мятная кромка, пиксельная рамка главной кнопки.
                Common(6, 0, 6, 3, 2, 6);
                r["CardFace"] = V((Mix(raised, white, Dark ? 0.06 : 0.12), 0), (raised, Dark ? 0.45 : 0.4), (Mix(raised, bas, Dark ? 0.15 : 0.08), 1));
                r["CardEdge"] = S(A(line, 0.8));
                r["CardShadow"] = Shadow(Dark ? black : H("#3B2245"), Dark ? 0.55 : 0.3, 22, 6);
                r["BtnSheen"] = V((Dark ? A(white, 0.06) : A(white, 0.6), 0), (A(white, 0), 0.5));
                r["PrimaryPixel"] = S(Dark ? Mix(accent, P("ink1"), 0.25) : accent);
                r["ItemBar"] = S(accent);
                r["TitleBand"] = V((Mix(raised, bas, 0.2), 0), (bas, 1));
                r["HeaderBand"] = new RadialGradientBrush(Dark ? A(H("#FFC94D"), 0.12) : A(H("#FFD68C"), 0.55), A(bas, 0)) { Center = new Point(0.12, 0), GradientOrigin = new Point(0.12, 0), RadiusX = 0.6, RadiusY = 1.4 };
                r["SceneBand"] = Glow(Dark ? A(H("#3A2370"), 0.35) : A(H("#F6D6B0"), 0.45), 0.5, 0.42);
                HeaderRule = PixelDash(A(accent, 0.55)); HeaderRuleHeight = 4;
                break;
            case "sakura":
                // Матовый перламутр: мягкие скругления, кнопки-пилюли, тёплый верхний блик, сливовая тень.
                Common(18, 18, 14, 9, 6, 14);
                r["CardFace"] = V((Mix(raised, white, Dark ? 0.07 : 0.14), 0), (raised, Dark ? 0.6 : 0.55), (Mix(raised, tint, Dark ? 0.15 : 0.1), 1));
                r["CardEdge"] = S(A(line, 0.75));
                r["CardShadow"] = Shadow(Dark ? black : H("#5B2440"), Dark ? 0.55 : 0.3, 22, 6);
                r["BtnSheen"] = V((Dark ? A(white, 0.07) : A(white, 0.5), 0), (A(white, 0), 0.5));
                r["TitleBand"] = V((Mix(raised, bas, 0.3), 0), (bas, 1));
                r["HeaderBand"] = Dark
                    ? Hz((bas, 0), (tint, 0.38), (Mix(tint, H("#2E2440"), 0.3), 0.6), (bas, 1))
                    : Hz((bas, 0), (tint, 0.36), (Mix(tint, H("#DCCDF2"), 0.38), 0.58), (Mix(tint, bas, 0.5), 0.78), (bas, 1));
                r["RailBand"] = V((A(tint, 0.7), 0), (A(tint, 0), 0.42));
                r["SceneBand"] = Glow(A(tint, Dark ? 0.35 : 0.5), 0.5, 0.62);
                SetPrimary(r, V((Mix(accent, white, 0.12), 0), (accent, 1)));
                break;
            case "volcano":
                // Матовый базальт: плиты с фаской и тяжёлой тенью; тёплый отсвет лавы — трещина в шапке, выбранный пункт, главная кнопка.
                Common(8, 8, 8, 6, 4, 10);
                r["CardFace"] = Dark
                    ? V((Mix(raised, white, 0.08), 0), (raised, 0.45), (Mix(raised, black, 0.12), 1))
                    : V((H("#FBF6F1"), 0), (raised, 0.5), (Mix(raised, H("#C9A890"), 0.08), 1));
                r["CardEdge"] = S(A(line, 0.85));
                r["CardShadow"] = Shadow(Dark ? black : H("#462414"), Dark ? 0.55 : 0.28, 24, 7);
                r["BtnSheen"] = V((Dark ? A(H("#FFECDE"), 0.06) : A(white, 0.6), 0), (A(white, 0), 0.45));
                r["ItemBar"] = S(accent);
                r["TitleBand"] = V((Mix(raised, bas, 0.25), 0), (bas, 1));
                r["HeaderBand"] = V((Mix(raised, bas, 0.4), 0), (A(bas, 0), 1));
                r["SceneBand"] = Glow(Dark ? A(accent, 0.12) : A(H("#F6D9BE"), 0.55), 0.45, 0.6);
                SetPrimary(r, Dark ? V((Mix(accent, H("#FFD36A"), 0.15), 0), (accent, 0.55), (Mix(accent, H("#7A1E04"), 0.2), 1))
                                   : V((Mix(accent, H("#F08A3A"), 0.12), 0), (accent, 1)));
                var hot = Dark ? H("#FFC46A") : H("#E0701E");
                HeaderRule = Hz((A(accent, 0), 0), (A(accent, 0.7), 0.18), (hot, 0.3), (A(accent, 0.8), 0.42), (A(accent, 0.3), 0.7), (A(accent, 0), 1));
                HeaderRuleHeight = 2; HeaderRuleGlow = A(accent, Dark ? 0.55 : 0.3);
                break;
            case "orbit":
                // Стекло и сталь станции: прозрачные карточки с угловыми скобками, сетка точек на поле сцены.
                Common(2, 2, 3, 0, 0, 0);
                r["CardFace"] = Dark ? S(A(raised, 0.86)) : new LinearGradientBrush(H("#F6F8FA"), H("#E2E8EC"), 30);
                r["CardEdge"] = S(A(line, 0.8));
                r["CardBracket"] = S(strong);
                r["CardShadow"] = Shadow(Dark ? black : H("#14283C"), Dark ? 0.6 : 0.35, 30, 10);
                r["BtnSheen"] = V((Dark ? A(white, 0.09) : A(white, 0.7), 0), (A(white, 0), 0.35));
                r["FootBand"] = S(A(bas, 0));
                r["SceneBand"] = DotGrid(Dark ? P("gridmajor") : A(strong, 0.25));
                break;
        }
        foreach (var key in new[] { "CardFace", "HeaderBand", "SceneBand" })
            if (r[key] is Freezable { CanFreeze: true } f) f.Freeze();
    }

    /// <summary>Свечение фона сцены: пятно, которое гаснет до краёв поля (у поля нет видимых границ).</summary>
    private static Brush Glow(Color c, double x, double y)
    {
        var b = new RadialGradientBrush { Center = new Point(x, y), GradientOrigin = new Point(x, y), RadiusX = Math.Min(x, 1 - x) * 0.98, RadiusY = Math.Min(y, 1 - y) * 0.98 };
        b.GradientStops.Add(new GradientStop(c, 0));
        b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(c.A * 0.45), c.R, c.G, c.B), 0.55));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
        b.Freeze();
        return b;
    }

    /// <summary>Главная кнопка стиля: своя заливка (перламутр «Сакуры», раскалённый камень «Вулкана»).</summary>
    private static void SetPrimary(ResourceDictionary r, Brush face)
    {
        if (r["Primary"] is not Style st) return;
        var fresh = Clone(st, null);
        Set(fresh, System.Windows.Controls.Control.BackgroundProperty, face);
        r["Primary"] = fresh;
    }

    /// <summary>Пиксельный пунктир в две строки (как полоса под шапкой автомата).</summary>
    private static Brush PixelDash(Color c)
    {
        var g = new DrawingGroup();
        var b = new SolidColorBrush(c);
        g.Children.Add(new GeometryDrawing(b, null, new RectangleGeometry(new Rect(0, 0, 4, 2))));
        g.Children.Add(new GeometryDrawing(b, null, new RectangleGeometry(new Rect(4, 2, 4, 2))));
        var brush = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 4), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
        brush.Freeze();
        return brush;
    }

    /// <summary>Сетка точек «Орбиты» с шагом 24.</summary>
    private static Brush DotGrid(Color c)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Colors.Transparent), null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(c), null, new EllipseGeometry(new Point(12, 12), 1, 1)));
        var brush = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
        brush.Freeze();
        return brush;
    }

    private static Style Clone(Style st, FontFamily from, FontFamily to = null)
    {
        var fresh = new Style(st.TargetType, st.BasedOn);
        foreach (var s in st.Setters.OfType<Setter>())
            fresh.Setters.Add(new Setter(s.Property, from != null && ReferenceEquals(s.Value, from) ? to : s.Value, s.TargetName));
        foreach (var t in st.Triggers) fresh.Triggers.Add(t);
        return fresh;
    }

    private static void Set(Style st, DependencyProperty p, object value)
    {
        var old = st.Setters.OfType<Setter>().FirstOrDefault(s => s.Property == p);
        if (old != null) st.Setters.Remove(old);
        st.Setters.Add(new Setter(p, value));
    }

    /// <summary>Сколько кистей App.xaml оказались замороженными (их стили не перекрасятся) — для самопроверки.</summary>
    public static int FrozenCount(ResourceDictionary resources) =>
        Colors.Keys.Count(k => resources.Contains(k) && resources[k] is Freezable { IsFrozen: true });
}
