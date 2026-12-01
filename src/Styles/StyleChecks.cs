using System.Text;
using System.Windows.Media;

namespace PulsePC.Styles;

/// <summary>Самопроверка стилей оформления: каталог, палитры, сцены и их детали для подсветки. Ничего не меняет.</summary>
public static class StyleChecks
{
    private static readonly string[] Keys = { "base", "raised", "track", "line", "linestrong", "gridminor", "gridmajor", "ink1", "ink2", "ink3", "accent", "tint", "warn", "bad", "onacc", "edge" };
    private static readonly string[] Parts = { "cpu", "gpu", "ram", "disks", "mb", "cooling", "figure" };

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        int fails = 0;
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails++; }

        var all = StyleCatalog.All;
        {
            // «Аркада»: пиксельный шрифт цифр совпадает с нарисованной «6400», и вместо неё встаёт частота этого ПК.
            int was = PixelDigits.RamMts;
            PixelDigits.RamMts = 0;
            string orig = System.Text.RegularExpressions.Regex.Match(StyleCatalog.DetailSvg("arcade", "ram") ?? "", @"d=""(M238\.4,46h[^""]*)""").Groups[1].Value;
            Check("«Аркада»: шрифт цифр повторяет нарисованную «6400»", orig.Length > 0 && PixelDigits.Path(6400) == orig);
            PixelDigits.RamMts = 3200;
            string mine = StyleCatalog.DetailSvg("arcade", "ram") ?? "";
            Check("«Аркада»: на планке частота этого ПК (3200), а не «6400»", mine.Contains("d=\"" + PixelDigits.Path(3200) + "\"") && !mine.Contains(orig));
            PixelDigits.RamMts = was;
        }
        Check("в программе четыре стиля: Аркада, Сакура, Вулкан, Орбита", all.Select(s => s.Id).SequenceEqual(new[] { "arcade", "sakura", "volcano", "orbit" }));
        foreach (var s in all)
        {
            foreach (bool dark in new[] { false, true })
            {
                var p = s.Palette(dark);
                var missing = Keys.Where(k => !p.TryGetValue(k, out var v) || !TryColor(v)).ToList();
                Check($"{s.Name} ({(dark ? "тёмный" : "светлый")}): в палитре все цвета{(missing.Count > 0 ? " — нет " + string.Join(", ", missing) : "")}", missing.Count == 0);
                Check($"{s.Name} ({(dark ? "тёмный" : "светлый")}): текст на фоне читается (контраст ≥ 7)", Contrast(p, "ink1", "base") >= 7);
            }
            foreach (bool laptop in new[] { false, true })
            {
                string svg = StyleCatalog.SceneSvg(s.Id, laptop);
                Check($"{s.Name}: сцена {(laptop ? "ноутбука" : "компьютера")} встроена в программу", svg != null);
                if (svg == null) continue;
                try
                {
                    var scene = SvgScene.Load(svg, StyleCatalog.SceneVars(s, true));
                    var need = laptop ? Parts.Append("battery") : Parts;
                    var lost = need.Where(id => !scene.Groups.ContainsKey(id)).ToList();
                    Check($"{s.Name}, {(laptop ? "ноутбук" : "компьютер")}: детали для подсветки на месте{(lost.Count > 0 ? " — нет " + string.Join(", ", lost) : "")}", lost.Count == 0);
                    Check($"{s.Name}, {(laptop ? "ноутбук" : "компьютер")}: есть анимации ({scene.AnimationCount}) и неподвижное — картинками ({scene.CachedCount})", scene.AnimationCount > 10 && scene.CachedCount > 0);
                    scene.SetRunning(true); scene.SetRunning(false);
                }
                catch (Exception ex) { Check($"{s.Name}: сцена разбирается ({ex.Message})", false); }
            }
        }
        // Подробные виды деталей в стиле: если сцена есть — у неё все части, на которые указывают выноски программы.
        var detailParts = new Dictionary<string, string[]>
        {
            ["cpu"] = new[] { "cpu-cooler", "cpu-fan", "cpu-ihs", "cpu-package", "cpu-socket" },
            ["gpu"] = new[] { "gpu-fan", "gpu-heatsink", "gpu-pcb", "gpu-die", "gpu-vram", "gpu-power" },
            ["ram"] = new[] { "ram-stick1", "ram-stick2", "ram-chips", "ram-contacts" },
            ["ssd"] = new[] { "ssd-heatsink", "ssd-pad", "ssd-controller", "ssd-dram", "ssd-nand", "ssd-slot" },
            ["mb"] = new[] { "mb-pcb", "mb-socket", "mb-ram", "mb-pcie", "mb-m2", "mb-vrm", "mb-chipset", "mb-io", "mb-bios" },
            ["ram-1"] = new[] { "ram-stick1", "ram-chips", "ram-contacts" },
            ["ram-2"] = new[] { "ram-stick1", "ram-stick2", "ram-chips", "ram-contacts" },
            ["ram-3"] = new[] { "ram-stick1", "ram-stick2", "ram-stick3", "ram-chips", "ram-contacts" },
            ["ram-4"] = new[] { "ram-stick1", "ram-stick2", "ram-stick3", "ram-stick4", "ram-chips", "ram-contacts" },
            ["drive-nvme"] = new[] { "drive" },
            ["drive-ssd"] = new[] { "drive" },
            ["drive-hdd"] = new[] { "drive" },
        };
        foreach (var s in all)
            foreach (var (comp, need) in detailParts)
            {
                if (!StyleCatalog.HasDetail(s.Id, comp)) { sb.AppendLine($"  --   {s.Name}: деталь {comp} в стиле не нарисована — будет чертёж в цветах стиля"); continue; }
                try
                {
                    foreach (bool dark in new[] { false, true })
                    {
                        var scene = SvgScene.Load(StyleCatalog.DetailSvg(s.Id, comp), StyleCatalog.SceneVars(s, dark));
                        var lost = need.Where(id => !scene.Groups.ContainsKey(id)).ToList();
                        bool explodes = comp.StartsWith("drive") || scene.Explode.Count > 0;
                        if (comp.StartsWith("drive"))
                            Check($"{s.Name}, {comp} ({(dark ? "тёмный" : "светлый")}): есть поле для модели на табличке (drive-plate-area)",
                                scene.Groups.ContainsKey("drive-plate") && scene.Attrs.TryGetValue("drive-plate-area", out var area)
                                && double.TryParse(area.GetValueOrDefault("width"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var aw) && aw > 0);
                        Check($"{s.Name}, деталь {comp} ({(dark ? "тёмный" : "светлый")}): части для выносок на месте{(lost.Count > 0 ? " — нет " + string.Join(", ", lost) : "")}, анимаций {scene.AnimationCount}, раскрывается частей {scene.Explode.Count}", lost.Count == 0 && scene.ElementCount > 20 && explodes);
                    }
                }
                catch (Exception ex) { Check($"{s.Name}: деталь {comp} разбирается ({ex.Message})", false); }
            }
        // Геймпад «Сессий» в стиле.
        foreach (var s in all)
        {
            string pad = StyleCatalog.PadSvg(s.Id);
            if (pad == null) { sb.AppendLine($"  --   {s.Name}: геймпада «Сессий» в стиле нет — будет чертёжный"); continue; }
            try { var sc = SvgScene.Load(pad, StyleCatalog.SceneVars(s, true)); Check($"{s.Name}: геймпад «Сессий» разбирается (группа pad, анимаций {sc.AnimationCount})", sc.Groups.ContainsKey("pad")); }
            catch (Exception ex) { Check($"{s.Name}: геймпад «Сессий» разбирается ({ex.Message})", false); }
        }
        // Шрифты стилей встроены, с кириллицей и с лицензией OFL рядом.
        foreach (var name in new[] { "Press Start 2P", "Russo One", "Unbounded", "Oswald" })
        {
            bool cyr = false;
            try
            {
                cyr = Theme.StyleFont(name).GetTypefaces().Any(t => t.TryGetGlyphTypeface(out var gt) && gt.CharacterToGlyphMap.ContainsKey('Ж') && gt.CharacterToGlyphMap.ContainsKey('ё'));
            }
            catch { }
            string lic = name.Replace(" ", "") + "-OFL";
            bool ofl = typeof(StyleChecks).Assembly.GetManifestResourceNames().Contains("fonts." + lic + ".txt");
            Check($"шрифт {name}: встроен, есть кириллица, лицензия OFL приложена", cyr && ofl);
        }
        // Разбор контуров SVG: слитные числа, флаги дуги, относительные команды.
        var g = SvgPath.Parse("M10 10l5-5.5.5 2a3 3 0 011.5 1.5zM0 0h4v4H0z", false);
        Check("контуры SVG: слитные числа и флаги дуги разбираются", !g.Bounds.IsEmpty && g.Bounds.Left <= 0 && g.Bounds.Right >= 15.5);
        return (fails == 0 ? "OK" : $"FAIL: {fails}") + Environment.NewLine + sb;
    }

    private static bool TryColor(string v)
    {
        try { ColorConverter.ConvertFromString(v); return true; } catch { return false; }
    }

    private static double Contrast(Dictionary<string, string> p, string a, string b)
    {
        static double Lum(Color c)
        {
            double Ch(byte x) { double v = x / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        if (!p.TryGetValue(a, out var x) || !p.TryGetValue(b, out var y)) return 0;
        double l1 = Lum((Color)ColorConverter.ConvertFromString(x)), l2 = Lum((Color)ColorConverter.ConvertFromString(y));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }
}
