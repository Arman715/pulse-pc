using System.Globalization;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Настройки оверлея (ключи overlay.* в настройках программы; система не меняется, права администратора не нужны).
/// Делятся на общие (включён, клавиша, «всегда», привязка, частота, режимы) и «вид» — что и как показывать. Вид бывает
/// общим для всех игр или своим у отдельной игры (overlay.g.&lt;игра&gt;, JSON), если человек сам его создал.
/// Все новые поля по умолчанию дают прежний вид: у тех, кто уже настроил оверлей, ничего не меняется.
/// </summary>
public sealed class OverlayOptions
{
    public const string KOn = "overlay.on", KItems = "overlay.items", KCorner = "overlay.corner", KSize = "overlay.size",
        KLayout = "overlay.layout", KOpacity = "overlay.opacity", KHotkey = "overlay.hotkey", KBattery = "overlay.battery",
        KAlways = "overlay.always", KAnchor = "overlay.anchor", KMonitor = "overlay.monitor",
        KRate = "overlay.rate", KNoCapture = "overlay.nocapture", KColorBlind = "overlay.colorblind", KCycle = "overlay.cycle",
        KGames = "overlay.games", KGamePrefix = "overlay.g.";
    public static readonly OverlayItem[] DefaultItems = { OverlayItem.Fps, OverlayItem.Low1, OverlayItem.Gpu, OverlayItem.Cpu };
    /// <summary>Непрозрачность подложки, %: ниже 50 светлые цифры на светлой картинке читаются плохо.</summary>
    public static readonly int[] OpacitySteps = { 50, 65, 80, 95 };
    public static readonly SoundHotkey DefaultHotkey = new(true, false, true, false, "O");

    public static readonly string[] Corners = { "tl", "tc", "tr", "ml", "mr", "bl", "bc", "br" };
    public static readonly string[] Sizes = { "s", "m", "l", "xl" };
    public static readonly string[] Layouts = { "row", "column", "compact" };
    public static readonly string[] Backings = { "none", "plate", "capsule", "chips" };
    public static readonly string[] LabelModes = { "short", "icons", "none" };
    public static readonly string[] ColorModes = { "alarm", "traffic", "none" };
    public static readonly string[] Outlines = { "auto", "on", "off" };
    public static readonly string[] Graphs = { "line", "fill", "bars" };
    public static readonly string[] Fonts = { "din", "segoe", "mono" };
    public static readonly string[] Inks = { "white", "warm", "green", "cyan", "yellow", "pink" };
    public static readonly int[] Rates = { 1, 2, 4 };
    public static readonly int[] GpuHotSteps = { 80, 85, 90 };
    public static readonly int[] PingBadSteps = { 100, 150, 200 };
    /// <summary>Точный сдвиг от выбранной точки, DIP (перетаскиванием в предпросмотре).</summary>
    public const int MaxOffset = 600;

    // ───────── общие ─────────
    /// <summary>Включён ли оверлей (по умолчанию выключен).</summary>
    public bool Enabled { get; set; }
    public SoundHotkey Hotkey { get; set; } = DefaultHotkey;
    /// <summary>Показывать всегда, а не только поверх игры (1.6, issue #2): без игры — поверх любых окон, с теми показаниями, что есть.</summary>
    public bool Always { get; set; }
    /// <summary>Угол окна игры, а не экрана (1.6, issue #2, как у NVIDIA): у игры в окне табличка стоит в углу её окна.</summary>
    public bool AnchorWindow { get; set; }
    /// <summary>Сколько раз в секунду обновлять числа: 1, 2 или 4 (больше глазу не нужно, а нагрузка растёт).</summary>
    public int Rate { get; set; } = 2;
    /// <summary>
    /// Монитор для оверлея (1.6.1, отчёт nndrc): пусто — тот, где игра (как раньше); иначе имя устройства Windows (\\.\DISPLAY2).
    /// Такого монитора сейчас нет (отключили) — оверлей снова у игры.
    /// </summary>
    public string Monitor { get; set; } = "";
    /// <summary>Не попадать в запись и стрим (SetWindowDisplayAffinity WDA_EXCLUDEFROMCAPTURE, Windows 10 2004+).</summary>
    public bool NoCapture { get; set; }
    /// <summary>Цвета для дальтоников: голубой / жёлтый / оранжево-красный вместо зелёного / жёлтого / красного.</summary>
    public bool ColorBlind { get; set; }
    /// <summary>Клавиша по кругу: всё → только FPS → скрыт (иначе — просто показать / спрятать).</summary>
    public bool Cycle { get; set; }

    // ───────── вид (общий или свой у игры) ─────────
    /// <summary>Набор, от которого начат вид: app (как в программе), minimal, pro. Свой ли вид — видно по сравнению с набором.</summary>
    public string Preset { get; set; } = "app";
    /// <summary>Порядок — порядок в табличке. Заряд (Battery) сюда не входит: он отдельной настройкой и всегда последний.</summary>
    public List<OverlayItem> Items { get; set; } = DefaultItems.ToList();
    /// <summary>Точка экрана: tl, tc, tr, ml, mr, bl, bc, br (вертикаль t/m/b + горизонталь l/c/r).</summary>
    public string Corner { get; set; } = "tr";
    /// <summary>Размер: s, m, l, xl.</summary>
    public string Size { get; set; } = "m";
    /// <summary>Раскладка: row (строкой), column (столбиком), compact (одной строкой, подпись рядом с числом).</summary>
    public string Layout { get; set; } = "row";
    public bool Column => Layout == "column";
    public int Opacity { get; set; } = 80;
    /// <summary>Подложка: none, plate, capsule, chips (у каждого показания своя плашка).</summary>
    public string Backing { get; set; } = "plate";
    /// <summary>Подписи: short (коротко), icons (значки), none.</summary>
    public string Labels { get; set; } = "short";
    /// <summary>Раскраска: alarm (только тревога), traffic (светофор), none.</summary>
    public string Colors { get; set; } = "alarm";
    /// <summary>Обводка цифр: auto (сама, если нет подложки), on, off.</summary>
    public string Outline { get; set; } = "auto";
    /// <summary>График времени кадра: line, fill, bars.</summary>
    public string Graph { get; set; } = "line";
    /// <summary>Шрифт цифр: din (Bahnschrift), segoe (Segoe UI), mono (Consolas).</summary>
    public string Font { get; set; } = "din";
    /// <summary>Скруглённые углы подложки.</summary>
    public bool Round { get; set; }
    /// <summary>Рамка подложки.</summary>
    public bool Border { get; set; } = true;
    /// <summary>Цвет цифр: white, warm, green, cyan, yellow, pink.</summary>
    public string Ink { get; set; } = "white";
    /// <summary>Видеокарта: красным с этой температуры, жёлтым — на 10 °C раньше.</summary>
    public int GpuHot { get; set; } = 85;
    /// <summary>Пинг: красным с этого значения, мс.</summary>
    public int PingBad { get; set; } = 150;
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    /// <summary>Показывать только при проблемах (что-то красное) и ещё 5 с после.</summary>
    public bool OnlyProblems { get; set; }
    /// <summary>
    /// Показывать заряд устройств: null — сам (включено, если хотя бы у одного устройства известен заряд), true/false — выбор человека.
    /// Хранится отдельно от Items: «по умолчанию включено» должно работать и у тех, кто уже менял список показаний.
    /// </summary>
    public bool? Battery { get; set; }

    public bool Has(OverlayItem item) => Items.Contains(item);

    /// <summary>Показывать ли заряд, если устройства с зарядом есть (found) — с учётом «сам».</summary>
    public bool BatteryOn(bool found) => Battery ?? found;

    /// <summary>Обводка цифр включена (сама — когда подложки нет: иначе цифры теряются на снегу).</summary>
    public bool OutlineOn => Outline == "on" || (Outline == "auto" && Backing == "none");

    /// <summary>Набор показаний для таблички: заряд — только если он включён и есть что показать (haveCharges); он всегда последний.</summary>
    public OverlayOptions WithBattery(bool haveCharges)
    {
        var o = Clone();
        o.Items = Items.Where(i => i != OverlayItem.Battery).Distinct().ToList();
        if (haveCharges && BatteryOn(true)) o.Items.Add(OverlayItem.Battery);
        return o;
    }

    /// <summary>Сдвинуть показание на delta позиций (−1 — раньше, +1 — позже). true — порядок изменился.</summary>
    public bool Move(OverlayItem item, int delta)
    {
        int from = Items.IndexOf(item);
        if (from < 0 || item == OverlayItem.Battery) return false;
        int to = Math.Clamp(from + delta, 0, Items.Count - 1);
        if (to == from) return false;
        Items.RemoveAt(from);
        Items.Insert(to, item);
        return true;
    }

    /// <summary>Поставить показание на место index (перетаскивание). true — порядок изменился.</summary>
    public bool MoveTo(OverlayItem item, int index)
    {
        int from = Items.IndexOf(item);
        if (from < 0) return false;
        int to = Math.Clamp(index, 0, Items.Count - 1);
        if (to == from) return false;
        Items.RemoveAt(from);
        Items.Insert(to, item);
        return true;
    }

    /// <summary>Галочка: новое показание — в конец, снятое — убирается, порядок остальных не меняется.</summary>
    public void SetChecked(OverlayItem item, bool on)
    {
        if (item == OverlayItem.Battery) { Battery = on; return; }
        if (!on) Items.Remove(item);
        else if (!Has(item)) Items.Add(item);
    }

    public OverlayOptions Clone()
    {
        var o = (OverlayOptions)MemberwiseClone();
        o.Items = Items.ToList();
        return o;
    }

    // ───────────────────────── наборы ─────────────────────────

    /// <summary>Готовые наборы вида. «Как в программе» — прежний вид оверлея (подложка тёмного листа «Чертежа»).</summary>
    public static readonly string[] Presets = { "app", "minimal", "pro" };

    public static string PresetName(string id) => id switch
    {
        "minimal" => L.T("Минимал"),
        "pro" => L.T("Профи"),
        // При выбранном стиле оформления табличка «как в программе» — в его цветах (OverlayView.SkinOf).
        _ => Theme.Style == null ? L.T("Как в программе") : L.F("Как в программе · {0}", L.En ? Theme.Style.En : Theme.Style.Name),
    };

    /// <summary>Вид набора (общие настройки не трогаются).</summary>
    public static OverlayOptions PresetLook(string id)
    {
        var o = new OverlayOptions { Preset = Presets.Contains(id) ? id : "app" };
        switch (o.Preset)
        {
            case "minimal":
                o.Items = new() { OverlayItem.Fps, OverlayItem.Low1 };
                o.Corner = "tl"; o.Size = "l"; o.Layout = "compact"; o.Backing = "none"; o.Labels = "short";
                o.Outline = "auto"; o.Colors = "alarm";
                break;
            case "pro":
                o.Items = new() { OverlayItem.Fps, OverlayItem.Low1, OverlayItem.FrameGraph, OverlayItem.Gpu, OverlayItem.Cpu, OverlayItem.Vram, OverlayItem.Ping };
                o.Corner = "tl"; o.Size = "s"; o.Layout = "column"; o.Backing = "plate"; o.Opacity = 65;
                o.Colors = "traffic"; o.Graph = "bars"; o.Font = "mono"; o.Ink = "green"; o.Border = false;
                break;
        }
        return o;
    }

    /// <summary>Применить набор к виду (порядок, раскраска, подложка…). Заряд, «только при проблемах» и сдвиг сохраняются.</summary>
    public void ApplyPreset(string id)
    {
        var p = PresetLook(id);
        var keep = (Battery, OnlyProblems, OffsetX, OffsetY, GpuHot, PingBad);
        string corner = Corner;
        ReadLook(p.LookMap());
        (Battery, OnlyProblems, OffsetX, OffsetY, GpuHot, PingBad) = keep;
        // Сдвиг отсчитывается от точки: другая точка — сдвиг сначала.
        if (Corner != corner) { OffsetX = 0; OffsetY = 0; }
    }

    /// <summary>Вид совпадает с набором Preset — иначе это «Свой (на основе …)».</summary>
    public bool IsCustom
    {
        get
        {
            var a = LookMap(); var b = PresetLook(Preset).LookMap();
            foreach (var k in PresetKeys) if (a.GetValueOrDefault(k) != b.GetValueOrDefault(k)) return true;
            return false;
        }
    }

    /// <summary>Что задаёт набор (заряд, пороги, сдвиг и «только при проблемах» к набору не относятся).</summary>
    private static readonly string[] PresetKeys = { "items", "corner", "size", "layout", "opacity", "backing", "labels", "colors", "outline", "graph", "font", "round", "border", "ink" };

    // ───────────────────────── хранение ─────────────────────────

    private static string Inv(int v) => v.ToString(CultureInfo.InvariantCulture);
    private static string Pick(string v, string[] allowed, string fallback) => v != null && allowed.Contains(v) ? v : fallback;
    private static int Near(string v, int[] steps, int fallback) =>
        int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ? steps.OrderBy(s => Math.Abs(s - x)).First() : fallback;

    /// <summary>Вид как набор «ключ → значение» (ключи без префикса overlay.).</summary>
    public Dictionary<string, string> LookMap()
    {
        var items = Items.Where(i => i != OverlayItem.Battery).Distinct().ToList();
        var m = new Dictionary<string, string>
        {
            ["preset"] = Preset,
            ["items"] = items.Count == 0 ? "none" : string.Join(",", items),
            ["corner"] = Corner, ["size"] = Size, ["layout"] = Layout, ["opacity"] = Inv(Opacity),
            ["backing"] = Backing, ["labels"] = Labels, ["colors"] = Colors, ["outline"] = Outline, ["graph"] = Graph,
            ["font"] = Font, ["round"] = Round ? "1" : "0", ["border"] = Border ? "1" : "0", ["ink"] = Ink,
            ["gpuhot"] = Inv(GpuHot), ["pingbad"] = Inv(PingBad), ["offx"] = Inv(OffsetX), ["offy"] = Inv(OffsetY),
            ["problems"] = OnlyProblems ? "1" : "0",
        };
        if (Battery != null) m["battery"] = Battery.Value ? "1" : "0";
        return m;
    }

    /// <summary>Прочитать вид из набора значений; чего нет или что испорчено — по умолчанию (прежний вид).</summary>
    public void ReadLook(IReadOnlyDictionary<string, string> m)
    {
        string G(string k, string fb) => m.TryGetValue(k, out var v) && v != null ? v : fb;
        var d = new OverlayOptions();
        Preset = Pick(G("preset", "app"), Presets, "app");
        string items = G("items", null);
        Items = items == null ? DefaultItems.ToList()
            : items.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => Enum.TryParse(x, true, out OverlayItem i) && Enum.IsDefined(i) ? (OverlayItem?)i : null)
                .Where(x => x != null && x != OverlayItem.Battery).Select(x => x.Value).Distinct().ToList();
        Battery = G("battery", "") switch { "1" => true, "0" => false, _ => null };
        Corner = Pick(G("corner", "tr"), Corners, "tr");
        Size = Pick(G("size", "m"), Sizes, "m");
        Layout = Pick(G("layout", "row"), Layouts, "row");
        Opacity = Near(G("opacity", "80"), OpacitySteps, 80);
        Backing = Pick(G("backing", d.Backing), Backings, d.Backing);
        Labels = Pick(G("labels", d.Labels), LabelModes, d.Labels);
        Colors = Pick(G("colors", d.Colors), ColorModes, d.Colors);
        Outline = Pick(G("outline", d.Outline), Outlines, d.Outline);
        Graph = Pick(G("graph", d.Graph), Graphs, d.Graph);
        Font = Pick(G("font", d.Font), Fonts, d.Font);
        Round = G("round", "0") == "1";
        Border = G("border", "1") == "1";
        Ink = Pick(G("ink", d.Ink), Inks, d.Ink);
        GpuHot = Near(G("gpuhot", "85"), GpuHotSteps, 85);
        PingBad = Near(G("pingbad", "150"), PingBadSteps, 150);
        OffsetX = int.TryParse(G("offx", "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ox) ? Math.Clamp(ox, -MaxOffset, MaxOffset) : 0;
        OffsetY = int.TryParse(G("offy", "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int oy) ? Math.Clamp(oy, -MaxOffset, MaxOffset) : 0;
        OnlyProblems = G("problems", "0") == "1";
    }

    public static OverlayOptions Load(AppSettings s)
    {
        var o = new OverlayOptions();
        if (s == null) return o;
        o.Enabled = s.GetBool(KOn);
        // Вид для всех игр — ключи overlay.<имя>; раньше раскладка писалась как row/column, это совместимо.
        var m = new Dictionary<string, string>();
        foreach (var k in o.LookMap().Keys.Append("battery"))
        {
            string v = s.Get("overlay." + k, null);
            if (v != null) m[k] = v;
        }
        o.ReadLook(m);
        var hk = SoundHotkey.Parse(s.Get(KHotkey, null));
        o.Hotkey = hk.IsEmpty || hk.Problem() != null ? DefaultHotkey : hk;
        o.Always = s.GetBool(KAlways);
        o.AnchorWindow = s.Get(KAnchor, "screen") == "window";
        o.Rate = Near(s.Get(KRate, "2"), Rates, 2);
        o.Monitor = s.Get(KMonitor, "") ?? "";
        o.NoCapture = s.GetBool(KNoCapture);
        o.ColorBlind = s.GetBool(KColorBlind);
        o.Cycle = s.GetBool(KCycle);
        return o;
    }

    /// <summary>Записать в настройки общие настройки и вид для всех игр (файл сохраняет вызывающий — Settings.Save()).</summary>
    public void Save(AppSettings s)
    {
        if (s == null) return;
        s.SetBool(KOn, Enabled);
        foreach (var (k, v) in LookMap()) s.Set("overlay." + k, v);
        if (Battery == null) s.Set(KBattery, null);
        s.Set(KHotkey, Hotkey.ToString());
        s.SetBool(KAlways, Always);
        s.Set(KAnchor, AnchorWindow ? "window" : "screen");
        s.Set(KRate, Inv(Rate));
        s.Set(KMonitor, string.IsNullOrEmpty(Monitor) ? null : Monitor);
        s.SetBool(KNoCapture, NoCapture);
        s.SetBool(KColorBlind, ColorBlind);
        s.SetBool(KCycle, Cycle);
    }

    // ───────────────────────── свой вид у отдельной игры ─────────────────────────

    /// <summary>Ключ игры: название без регистра.</summary>
    public static string GameKey(string game) => (game ?? "").Trim().ToLowerInvariant();

    /// <summary>Игры, у которых человек создал свой вид (названия как показываются).</summary>
    public static List<string> GamesWithLook(AppSettings s)
    {
        try { return JsonSerializer.Deserialize<List<string>>(s?.Get(KGames, "[]") ?? "[]") ?? new(); }
        catch { return new(); }
    }

    /// <summary>Вид для игры: свой, если он есть, иначе общий (общие настройки — всегда из common).</summary>
    public static OverlayOptions ForGame(AppSettings s, OverlayOptions common, string game)
    {
        if (s == null || string.IsNullOrWhiteSpace(game)) return common;
        string json = s.Get(KGamePrefix + GameKey(game), null);
        if (json == null) return common;
        try
        {
            var m = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (m == null) return common;
            var o = common.Clone();
            o.ReadLook(m);
            return o;
        }
        catch { return common; }
    }

    /// <summary>Сохранить вид этой игры (создаёт её «свой вид», если его не было).</summary>
    public static void SaveForGame(AppSettings s, string game, OverlayOptions look)
    {
        if (s == null || string.IsNullOrWhiteSpace(game)) return;
        s.Set(KGamePrefix + GameKey(game), JsonSerializer.Serialize(look.LookMap()));
        var list = GamesWithLook(s);
        if (!list.Any(g => GameKey(g) == GameKey(game))) { list.Add(game.Trim()); s.Set(KGames, JsonSerializer.Serialize(list)); }
    }

    /// <summary>«Сбросить к общим»: у игры снова вид как у всех.</summary>
    public static void ResetGame(AppSettings s, string game)
    {
        if (s == null || string.IsNullOrWhiteSpace(game)) return;
        s.Set(KGamePrefix + GameKey(game), null);
        var list = GamesWithLook(s).Where(g => GameKey(g) != GameKey(game)).ToList();
        s.Set(KGames, list.Count == 0 ? null : JsonSerializer.Serialize(list));
    }
}
