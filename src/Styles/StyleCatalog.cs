using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Styles;

/// <summary>Стиль оформления: палитры светлого и тёмного варианта, шрифты и сцены «Обзора» (ресурсы Styles\Assets).</summary>
public sealed class StyleInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string En { get; init; } = "";
    public string Tag { get; init; } = "";
    public string DefaultVariant { get; init; } = "dark";
    public Dictionary<string, string> Fonts { get; init; } = new();
    public Dictionary<string, string> Light { get; init; } = new();
    public Dictionary<string, string> Dark { get; init; } = new();
    public Dictionary<string, string> Palette(bool dark) => dark ? Dark : Light;
}

/// <summary>
/// Утверждённые стили (Аркада, Сакура, Вулкан, Орбита). Источник — мастерская макетов: tools/export_app.mjs выгружает
/// themes.json и сцены в Styles\Assets, они встроены в программу. «Чертёж» сюда не входит — это стиль программы как был.
/// </summary>
public static class StyleCatalog
{
    public const string Blueprint = "blueprint";
    private static List<StyleInfo> all;

    public static IReadOnlyList<StyleInfo> All => all ??= Load();

    public static StyleInfo Get(string id) => All.FirstOrDefault(s => s.Id == id);

    private static List<StyleInfo> Load()
    {
        try
        {
            using var s = Open("themes.json");
            if (s == null) return new();
            using var doc = JsonDocument.Parse(s);
            var list = new List<StyleInfo>();
            foreach (var t in doc.RootElement.EnumerateArray())
            {
                Dictionary<string, string> Map(string name)
                {
                    var d = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (t.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
                        foreach (var p in o.EnumerateObject()) d[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText();
                    return d;
                }
                list.Add(new StyleInfo
                {
                    Id = t.GetProperty("id").GetString(), Name = t.GetProperty("name").GetString(), En = t.GetProperty("en").GetString(),
                    Tag = t.TryGetProperty("tag", out var tg) ? tg.GetString() : "",
                    DefaultVariant = t.TryGetProperty("defaultVariant", out var dv) ? dv.GetString() : "dark",
                    Fonts = Map("fonts"), Light = Map("light"), Dark = Map("dark"),
                });
            }
            return list;
        }
        catch (Exception ex) { Log.Error("стили: themes.json", ex); return new(); }
    }

    /// <summary>Текст сцены: pc-&lt;id&gt;.svg или pc-&lt;id&gt;-laptop.svg.</summary>
    public static string SceneSvg(string id, bool laptop)
    {
        using var s = Open($"pc-{id}{(laptop ? "-laptop" : "")}.svg");
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Подробный вид детали в стиле (comp: cpu, gpu, ram, ssd) или null, если у стиля его нет.</summary>
    public static string DetailSvg(string id, string comp)
    {
        using var s = Open($"pc-{id}-{comp}.svg");
        if (s == null) return null;
        using var r = new StreamReader(s);
        string svg = r.ReadToEnd();
        // «Аркада»: на табличке планки — частота памяти этого компьютера, а не нарисованная «6400».
        return comp.StartsWith("ram", StringComparison.Ordinal) ? PixelDigits.Apply(svg) : svg;
    }

    /// <summary>Геймпад раздела «Сессии» в стиле или null.</summary>
    public static string PadSvg(string id)
    {
        using var s = Open($"pad-{id}.svg");
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static bool HasDetail(string id, string comp) =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo($"styles.pc-{id}-{comp}.svg") != null;

    private static Stream Open(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream("styles." + name);

    /// <summary>Переменные для сцены: вся палитра варианта (ключи без «--») — как vars() на странице макетов.</summary>
    public static Dictionary<string, string> SceneVars(StyleInfo s, bool dark)
    {
        var p = new Dictionary<string, string>(s.Palette(dark), StringComparer.Ordinal);
        if (!p.ContainsKey("neon2") && p.TryGetValue("accent", out var a)) p["neon2"] = a;
        return p;
    }

    public static Color ColorOf(StyleInfo s, bool dark, string key, Color fallback)
    {
        if (s.Palette(dark).TryGetValue(key, out var v))
            try { return (Color)ColorConverter.ConvertFromString(v); } catch { }
        return fallback;
    }
}
