using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace PulsePC.Services;

/// <summary>
/// Раскладки панели телефона: у каждого телефона свои страницы и плитки (panel-&lt;номер&gt;.json в защищённой папке).
/// Правит раскладку только компьютер: каждая правка идёт с номером ревизии (rev), устаревшая получает отказ «stale»
/// вместе с текущей раскладкой. Проверяется только то, что правят, поэтому плитка с пропавшей программой
/// не мешает сохранять остальные. Действие кнопки проверяется теми же правилами, что в пульте (Remote.CheckDo).
/// </summary>
public static class PanelLayouts
{
    /// <summary>
    /// Есть ли программа с таким номером на компьютере. Подменяется; по умолчанию — каталог программ (AppCatalog.Known:
    /// и прежние номера s:/g:, а до первой сборки списка плитки не помечаются пропавшими).
    /// </summary>
    public static Func<string, bool> AppExists = AppCatalog.Known;

    internal static string TestFolder;
    /// <summary>Версия файла раскладки: 4 — один набор плиток на оба поворота (PhoneLayout.V).</summary>
    public const int Version = 4;
    /// <summary>Сколько строк в вертикальной раскладке и сколько можно в горизонтальной (3 видны, остальные — ниже, прокруткой).</summary>
    public const int PortraitRows = 6, LandscapeRows = 12;
    private const int MaxPages = 24, MaxTiles = 40, MaxOpt = 12;
    private static readonly Regex IdRx = new("^[a-z0-9_-]{1,24}$"), DevRx = new("^[A-Za-z0-9_-]{1,48}$");
    private static readonly object Gate = new();
    private static readonly Dictionary<string, PhoneLayout> cache = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Хранение и копии: без «missing» у плиток — пометка считается заново при каждой отдаче и на диск не попадает.</summary>
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                ti =>
                {
                    if (ti.Type != typeof(PanelTile)) return;
                    for (int i = ti.Properties.Count - 1; i >= 0; i--)
                        if (ti.Properties[i].Name == "missing") ti.Properties.RemoveAt(i);
                }
            }
        }
    };

    /// <summary>Раскладка изменилась: номер телефона и новый rev. Приходит после записи, вне замка.</summary>
    public static event Action<string, long> Changed;

    /// <summary>Допустимые размеры (ширина × высота в клетках) по типам плиток — по каталогу «стойка/плитки».</summary>
    public static readonly IReadOnlyDictionary<string, (int W, int H)[]> Sizes = new Dictionary<string, (int W, int H)[]>
    {
        ["fps"] = new[] { (1, 1), (2, 1), (2, 2), (3, 2) },
        ["gpu"] = new[] { (1, 1), (2, 1), (2, 2) },
        ["cpu"] = new[] { (1, 1), (2, 1), (2, 2) },
        ["ram"] = new[] { (1, 1), (2, 1), (2, 2) },
        ["net"] = new[] { (1, 1), (2, 1) },
        ["disk"] = new[] { (1, 1), (2, 1) },
        ["button"] = new[] { (1, 1), (2, 1) },
        ["folder"] = new[] { (1, 1) },
        ["vol"] = new[] { (1, 1), (1, 2), (2, 1), (3, 1) },
        ["mic"] = new[] { (1, 1), (2, 1) },
        ["output"] = new[] { (1, 1), (2, 1) },
        ["now"] = new[] { (2, 1), (3, 1), (2, 2), (3, 2) },
        ["tasks"] = new[] { (2, 2), (3, 2) },
        ["obs.live"] = new[] { (1, 1), (2, 1) },
        ["obs.rec"] = new[] { (1, 1) },
        ["obs.scenes"] = new[] { (3, 1), (2, 2) },
        ["obs.audio"] = new[] { (2, 2), (3, 2) },
        ["clock"] = new[] { (1, 1), (2, 1) },
        ["weather"] = new[] { (1, 1), (2, 1) },
        ["touchpad"] = new[] { (1, 1) },
        ["files"] = new[] { (1, 1), (2, 1) },
    };

    // ================================================================== хранение
    internal static string PathFor(string deviceId)
    {
        string name = "panel-" + deviceId + ".json";
        return TestFolder != null ? Path.Combine(TestFolder, name) : SecureStore.PathOf(name);
    }

    private static T Clone<T>(T v) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Json), Json);

    /// <summary>
    /// Порядок в раскладке после чтения: без пустых элементов, у плитки один номер на странице, горизонтальная — те же
    /// плитки, что вертикальная (Sync). Файл до версии 4 (списки поворотов независимы) переводится — см. Sync(legacy);
    /// true — был перевод (вызывающий записывает файл).
    /// </summary>
    private static bool Normalize(PhoneLayout l)
    {
        l.Pages ??= new();
        l.Pages.RemoveAll(p => p == null);
        if (l.Cols < 3) l.Cols = 3;
        bool legacy = l.V < Version;
        foreach (var p in l.Pages)
        {
            p.Portrait ??= new(); p.Landscape ??= new();
            p.Portrait.RemoveAll(t => t == null); p.Landscape.RemoveAll(t => t == null);
            p.Id ??= ""; p.Title ??= ""; p.Game ??= "";
            foreach (var t in p.Portrait.Concat(p.Landscape)) { t.Opt ??= new(); t.Id ??= ""; t.Type ??= ""; t.Missing = false; }
            var seen = new HashSet<string>();
            p.Portrait.RemoveAll(t => !seen.Add(t.Id));
            foreach (var t in p.Portrait) t.LPinned = false;
            Sync(p, l.Cols, legacy);
        }
        l.V = Version;
        return legacy;
    }

    /// <summary>Для проверки: забыть кеш, чтобы следующая загрузка читала файл.</summary>
    internal static void ResetCache() { lock (Gate) cache.Clear(); }

    /// <summary>Раскладка из кеша или файла; нет файла (или он испорчен) — шаблоны, записанные сразу, rev = 1. Вызывать под замком.</summary>
    private static PhoneLayout LoadLocked(string deviceId)
    {
        string path = PathFor(deviceId);
        if (cache.TryGetValue(path, out var hit)) return hit;
        PhoneLayout l = null;
        bool migrated = false;
        if (File.Exists(path) || File.Exists(path + ".bak"))
        {
            // Файл есть. Занят (IOException) — не трогаем: отдаём шаблоны из памяти, не записывая и не запоминая.
            // Не разбирается — оставляем его как .bad и берём копию .bak, а если и её нет — шаблоны.
            foreach (string p in new[] { path, path + ".bak" })
            {
                if (!File.Exists(p)) continue;
                string text;
                try { text = AtomicFile.ReadRetrying(p); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Error("панель: раскладка занята, отдаю шаблоны без записи", ex);
                    return NewDefault();
                }
                try
                {
                    var v = JsonSerializer.Deserialize<PhoneLayout>(text, Json);
                    if (v != null) migrated = Normalize(v);
                    if (v?.Pages == null || v.Pages.Count == 0) throw new InvalidDataException("пустая раскладка");
                    l = v;
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error("панель: раскладка испорчена", ex);
                    if (p == path) { try { File.Copy(p, path + ".bad", true); } catch { } }
                }
            }
        }
        if (l == null)
        {
            l = NewDefault();
            Save(path, l);
        }
        Normalize(l);
        if (migrated)
        {
            // Перевод на один набор плиток: записать сразу и поднять rev — телефон с прежней раскладкой получит новую («stale»).
            l.Rev++;
            Save(path, l);
            Log.Info("панель: раскладка " + Path.GetFileName(path) + " переведена на один набор плиток для обоих поворотов");
        }
        cache[path] = l;
        return l;
    }

    private static bool Save(string path, PhoneLayout l)
    {
        try { AtomicFile.WriteAllText(path, JsonSerializer.Serialize(l, Json)); return true; }
        catch (Exception ex) { Log.Error("панель: сохранение раскладки", ex); return false; }
    }

    /// <summary>Копия для отдачи наружу: кеш не отдаём, у плиток с пропавшей программой — Missing.</summary>
    private static PhoneLayout Out(PhoneLayout l) => Clone(l);

    /// <summary>Пометить плитки с пропавшей программой. Вне замка; каждый номер программы спрашивается один раз.</summary>
    private static PhoneLayout Mark(PhoneLayout c)
    {
        if (c == null) return null;
        var known = new Dictionary<string, bool>();
        bool Exists(string id)
        {
            if (known.TryGetValue(id, out bool v)) return v;
            try { v = AppExists(id); } catch { v = true; }
            return known[id] = v;
        }
        bool Missing(RemoteDo d) => d != null && ((d.Kind == "app" && !Exists(d.App ?? "")) || (d.Steps != null && d.Steps.Any(Missing)));
        foreach (var t in c.Pages.SelectMany(p => p.Portrait.Concat(p.Landscape)))
            t.Missing = Missing(t.Do);
        return c;
    }

    private static PhoneLayout NewDefault()
    {
        var l = new PhoneLayout { Rev = 1, Cols = 3 };
        foreach (var nm in new[] { "game", "stream", "work" }) l.Pages.AddRange(Template(nm, 3).Pages);
        return l;
    }

    /// <summary>Раскладка телефона. Нового телефона ещё нет — он получает «Игру», «Стрим» и «Работу» и сразу сохраняется (rev = 1).</summary>
    public static PhoneLayout Load(string deviceId)
    {
        if (!DevRx.IsMatch(deviceId ?? "")) return NewDefault();
        // Телефон, подключённый до обновления и ещё без своей раскладки, начинает со старой доски кнопок, а не с шаблонов.
        bool fresh;
        lock (Gate) { string p = PathFor(deviceId); fresh = !cache.ContainsKey(p) && !File.Exists(p) && !File.Exists(p + ".bak"); }
        if (fresh && PanelRights.IsLegacy(deviceId)) MigrateOldBoard(deviceId);
        PhoneLayout snap;
        lock (Gate) snap = Out(LoadLocked(deviceId));
        return Mark(snap);
    }

    /// <summary>Телефон отключён на компьютере («Отключить», Remote.Forget): его раскладка (и .bak, .bad) удаляется, кеш забывается.</summary>
    public static void Forget(string deviceId)
    {
        if (!DevRx.IsMatch(deviceId ?? "")) return;
        lock (Gate)
        {
            string path = PathFor(deviceId);
            cache.Remove(path);
            foreach (string p in new[] { path, path + ".bak", path + ".bad" })
            {
                try { if (File.Exists(p)) File.Delete(p); }
                catch (Exception ex) { Log.Error("панель: удаление раскладки отключённого телефона", ex); }
            }
        }
    }

    /// <summary>Новый телефон начинает с копии раскладки другого. Раскладка получателя заменяется, rev = 1.</summary>
    public static void CopyFrom(string fromDevice, string toDevice)
    {
        if (!DevRx.IsMatch(fromDevice ?? "") || !DevRx.IsMatch(toDevice ?? "") || fromDevice == toDevice) return;
        long rev;
        lock (Gate)
        {
            var copy = Clone(LoadLocked(fromDevice));
            copy.Rev = 1;
            string path = PathFor(toDevice);
            if (!Save(path, copy)) return;
            cache[path] = copy;
            rev = copy.Rev;
        }
        Changed?.Invoke(toDevice, rev);
    }

    /// <summary>
    /// Перенос старой доски кнопок (remote.json) в раскладку телефона, у которого ещё нет своей. Старый файл не трогается.
    /// false — у телефона уже есть раскладка или старой доски нет.
    /// </summary>
    public static bool MigrateOldBoard(string deviceId)
    {
        if (!DevRx.IsMatch(deviceId ?? "")) return false;
        long rev;
        lock (Gate)
        {
            string path = PathFor(deviceId);
            if (cache.ContainsKey(path) || File.Exists(path) || !File.Exists(Remote.BoardPath)) return false;
            var l = FromBoard(Remote.Board());
            l.Rev = 1;
            if (!Save(path, l)) return false;
            cache[path] = l;
            rev = l.Rev;
        }
        Changed?.Invoke(deviceId, rev);
        return true;
    }

    // ================================================================== правки
    public static (bool Ok, PhoneLayout Layout, string Error, Dictionary<string, string> TileErrors) Apply(string deviceId, long rev, PanelOp op)
    {
        var r = ApplyCore(deviceId, rev, op);
        return (r.Ok, Mark(r.Layout), r.Error, r.TileErrors);
    }

    private static (bool Ok, PhoneLayout Layout, string Error, Dictionary<string, string> TileErrors) ApplyCore(string deviceId, long rev, PanelOp op)
    {
        var errs = new Dictionary<string, string>();
        if (!DevRx.IsMatch(deviceId ?? "")) return (false, null, L.T("Неверный номер телефона."), errs);
        if (op == null) { lock (Gate) return (false, Out(LoadLocked(deviceId)), L.T("Нет правки."), errs); }
        // «missing» с телефона не принимаем: пометку ставит только компьютер (Mark).
        if (op.Tile != null) op.Tile.Missing = false;
        if (op.PageData != null)
            foreach (var t in (op.PageData.Portrait ?? new()).Concat(op.PageData.Landscape ?? new())) if (t != null) t.Missing = false;
        long newRev; PhoneLayout result;
        lock (Gate)
        {
            var cur = LoadLocked(deviceId);
            if (rev != cur.Rev) return (false, Out(cur), "stale", errs);
            var next = Clone(cur);
            string why;
            try { why = Run(next, op, errs); }
            catch (Exception ex) { Log.Error("панель: правка раскладки", ex); why = L.T("Правка не принята."); }
            if (why != null) return (false, Out(cur), why, errs);
            next.Rev = cur.Rev + 1;
            string path = PathFor(deviceId);
            if (!Save(path, next)) return (false, Out(cur), L.T("Не удалось сохранить раскладку на компьютере."), errs);
            cache[path] = next;
            newRev = next.Rev;
            result = Out(next);
        }
        Changed?.Invoke(deviceId, newRev);
        return (true, result, null, errs);
    }

    private static PanelPage FindPage(PhoneLayout l, string id) => l.Pages.FirstOrDefault(p => p.Id == id);

    private static string Run(PhoneLayout l, PanelOp op, Dictionary<string, string> errs)
    {
        var pageIds = new HashSet<string>(l.Pages.Select(p => p.Id));
        switch (op.Op)
        {
            case "tile.add": case "tile.update": case "tile.move": case "tile.remove":
            {
                var page = FindPage(l, op.Page);
                if (page == null) return L.T("Нет такой страницы.");
                bool land = op.Orient == "l";
                if (!land && op.Orient != "p") return L.T("Неизвестный поворот.");
                var t = op.Tile;
                if (t == null) return L.T("Нет плитки.");
                string why = land ? TileLand(page, op.Op, Clone(t), l.Cols, pageIds, errs) : TilePortrait(page, op.Op, Clone(t), l.Cols, pageIds, errs);
                if (why != null) return why;
                Sync(page, l.Cols);
                return null;
            }
            case "page.add":
            {
                var d = op.PageData;
                if (d == null) return L.T("Нет страницы.");
                if (l.Pages.Count >= MaxPages) return L.F("Страниц больше {0}.", MaxPages);
                var page = new PanelPage { Id = d.Id ?? "", Title = d.Title ?? "", Game = d.Game ?? "", LandscapeAuto = d.LandscapeAuto };
                if (page.Id == "") page.Id = NewId("p", pageIds);
                string pg = CheckPageHead(page);
                if (pg != null) return pg;
                if (!pageIds.Add(page.Id)) return L.T("Страница с таким номером уже есть.");
                string a = FillTiles(page.Portrait, d.Portrait, l.Cols, PortraitRows, pageIds, errs);
                if (a != null) return a;
                // Горизонтальная — те же плитки; из присланной берутся только места (с отметкой lPinned, а без отметок —
                // отличные от собранных, как при переводе старой раскладки).
                if (!d.LandscapeAuto && d.Landscape != null)
                    page.Landscape = d.Landscape.Where(x => x != null).Select(x => new PanelTile { Id = x.Id ?? "", X = x.X, Y = x.Y, LPinned = x.LPinned }).ToList();
                Sync(page, l.Cols, legacy: !d.LandscapeAuto && !page.Landscape.Any(x => x.LPinned));
                int idx = op.Index < 0 || op.Index > l.Pages.Count ? l.Pages.Count : op.Index;
                l.Pages.Insert(idx, page);
                return null;
            }
            case "page.update":
            {
                var d = op.PageData;
                var page = FindPage(l, string.IsNullOrEmpty(op.Page) ? d?.Id : op.Page);
                if (d == null || page == null) return L.T("Нет такой страницы.");
                var upd = new PanelPage { Id = page.Id, Title = d.Title ?? "", Game = d.Game ?? "" };
                string pg = CheckPageHead(upd);
                if (pg != null) return pg;
                page.Title = upd.Title; page.Game = upd.Game;
                // «Собрать из вертикальной»: ручные места в горизонтальной снимаются. Обратное (false) само ничего не значит:
                // ручными места становятся, когда плитку переставят в горизонтальной.
                if (d.LandscapeAuto && !page.LandscapeAuto)
                {
                    foreach (var x in page.Landscape) x.LPinned = false;
                    Sync(page, l.Cols);
                }
                return null;
            }
            case "page.remove":
            {
                var page = FindPage(l, op.Page);
                if (page == null) return L.T("Нет такой страницы.");
                if (l.Pages.Count <= 1) return L.T("Последнюю страницу убрать нельзя.");
                if (l.Pages.Any(p => p != page && p.Portrait.Concat(p.Landscape).Any(t => t.Do?.Kind == "folder" && t.Do.Page == page.Id)))
                    return L.T("Эта страница открывается кнопкой-папкой.");
                l.Pages.Remove(page);
                return null;
            }
            case "page.move":
            {
                var page = FindPage(l, string.IsNullOrEmpty(op.Page) ? op.PageData?.Id : op.Page);
                if (page == null) return L.T("Нет такой страницы.");
                l.Pages.Remove(page);
                l.Pages.Insert(Math.Clamp(op.Index, 0, l.Pages.Count), page);
                return null;
            }
            default: return L.T("Неизвестная правка.");
        }
    }

    private static string Fail(Dictionary<string, string> errs, string id, string why)
    {
        errs[string.IsNullOrEmpty(id) ? "?" : id] = why;
        return L.T("Плитка не принята.");
    }

    private static string NewId(string prefix, IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken);
        string id;
        do id = prefix + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        while (!set.Add(id));
        return id;
    }

    private static string CheckPageHead(PanelPage p)
    {
        if (!IdRx.IsMatch(p.Id ?? "")) return L.T("Неверный номер страницы.");
        if ((p.Title ?? "").Length is 0 or > 24) return L.T("Название страницы — от 1 до 24 знаков.");
        if ((p.Game ?? "").Length > 80) return L.T("Слишком длинное название игры.");
        return null;
    }

    /// <summary>Плитки новой страницы: каждая проверяется и не налезает на прежние.</summary>
    private static string FillTiles(List<PanelTile> into, List<PanelTile> from, int cols, int rows, HashSet<string> pageIds, Dictionary<string, string> errs)
    {
        foreach (var src in from ?? new())
        {
            if (src == null) return L.T("Нет плитки.");
            var t = Clone(src);
            if (into.Count >= MaxTiles) return Fail(errs, t.Id, L.F("На странице больше {0} плиток.", MaxTiles));
            string c = CheckTileCore(t, cols, rows, pageIds, _ => true);
            if (c == null && into.Any(x => x.Id == t.Id)) c = L.T("Плитка с таким номером уже есть.");
            if (c == null && into.Any(x => Overlap(x, t))) c = L.T("Плитка налезает на соседнюю.");
            if (c != null) return Fail(errs, t.Id, c);
            into.Add(t);
        }
        return null;
    }

    private static bool Overlap(PanelTile a, PanelTile b) =>
        a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    // ================================================================== проверка плитки
    private static string CheckGeom(PanelTile t, int cols, int rows)
    {
        if (!Sizes.TryGetValue(t.Type ?? "", out var sizes)) return L.T("Неизвестный вид плитки.");
        if (!sizes.Contains((t.W, t.H))) return L.F("Размер {0}×{1} для этой плитки не предусмотрен.", t.W, t.H);
        if (t.X < 0 || t.Y < 0 || t.X + t.W > cols || t.Y + t.H > rows) return L.T("Плитка выходит за край сетки.");
        return null;
    }

    /// <summary>
    /// Проверка плитки: null — можно сохранять, иначе причина по-русски. cols — ширина сетки (3 вертикально, 6 горизонтально),
    /// maxRows — высота (0: 6 для узкой сетки, 12 для широкой), pages — номера страниц для кнопки-папки.
    /// </summary>
    public static string CheckTile(PanelTile t, int cols, int maxRows = 0, HashSet<string> pages = null) => CheckTileCore(t, cols, maxRows, pages, AppExists);

    private static string CheckTileCore(PanelTile t, int cols, int maxRows, HashSet<string> pages, Func<string, bool> appExists)
    {
        if (t == null) return L.T("Нет плитки.");
        if (!IdRx.IsMatch(t.Id ?? "")) return L.T("Неверный номер плитки.");
        string g = CheckGeom(t, cols, maxRows > 0 ? maxRows : cols <= 4 ? PortraitRows : LandscapeRows);
        if (g != null) return g;
        if (t.Opt != null)
        {
            if (t.Opt.Count > MaxOpt) return L.T("Слишком много настроек у плитки.");
            foreach (var kv in t.Opt)
                if ((kv.Key ?? "").Length is 0 or > 24 || (kv.Value ?? "").Length > 120) return L.T("Слишком длинная настройка плитки.");
            if (t.Opt.TryGetValue("label", out var lab) && lab.Length > 40) return L.T("Название плитки — до 40 знаков.");
        }
        if (t.Type is "button" or "folder")
        {
            string why = Remote.CheckDo(t.Do, appExists, pages ?? new HashSet<string>(), top: true);
            if (why != null) return why;
            if (t.Type == "folder" && t.Do.Kind != "folder") return L.T("папка открывает страницу");
        }
        else if (t.Do != null) return L.T("У этой плитки нет действия.");
        return null;
    }

    // ================================================================== один набор плиток на оба поворота
    private static PanelTile Moved(PanelTile old, PanelTile t) => new()
    {
        // Двигается и меняет размер, содержимое остаётся прежним: пропавшая программа не мешает.
        Id = old.Id, Type = old.Type, X = t.X, Y = t.Y, W = t.W > 0 ? t.W : old.W, H = t.H > 0 ? t.H : old.H, Do = old.Do, Opt = old.Opt,
    };

    private static bool InGrid(PanelTile t, int cols, int rows) => t.X >= 0 && t.Y >= 0 && t.X + t.W <= cols && t.Y + t.H <= rows;

    /// <summary>Первая свободная клетка «сверху вниз, слева направо» для плитки w×h (skip — сама плитка); null — места нет.</summary>
    private static (int X, int Y)? FreeSpot(List<PanelTile> list, int w, int h, int cols, int rows, string skip)
    {
        for (int y = 0; y + h <= rows; y++)
            for (int x = 0; x + w <= cols; x++)
            {
                var probe = new PanelTile { X = x, Y = y, W = w, H = h };
                if (!list.Any(o => o.Id != skip && Overlap(o, probe))) return (x, y);
            }
        return null;
    }

    /// <summary>Убрать плитку — из обоих поворотов.</summary>
    private static string TileRemove(PanelPage page, PanelTile t, Dictionary<string, string> errs)
    {
        int at = page.Portrait.FindIndex(x => x.Id == t.Id);
        if (at < 0) return Fail(errs, t.Id, L.T("Такой плитки нет."));
        page.Portrait.RemoveAt(at);
        page.Landscape.RemoveAll(x => x.Id == t.Id);
        return null;
    }

    private static string TileNew(PanelPage page, PanelTile t, Dictionary<string, string> errs)
    {
        if (string.IsNullOrEmpty(t.Id)) t.Id = NewId("t", page.Portrait.Select(x => x.Id));
        else if (page.Portrait.Any(x => x.Id == t.Id)) return Fail(errs, t.Id, L.T("Плитка с таким номером уже есть."));
        if (page.Portrait.Count >= MaxTiles) return Fail(errs, t.Id, L.F("На странице больше {0} плиток.", MaxTiles));
        return null;
    }

    /// <summary>
    /// Правка в вертикальной: координаты — вертикальной сетки. Горизонтальную потом пересобирает Sync; ручное место
    /// плитки в горизонтальной остаётся, если плитка нового размера там помещается.
    /// </summary>
    private static string TilePortrait(PanelPage page, string op, PanelTile t, int cols, HashSet<string> pageIds, Dictionary<string, string> errs)
    {
        t.LPinned = false;
        if (op == "tile.remove") return TileRemove(page, t, errs);
        var P = page.Portrait;
        if (op == "tile.add")
        {
            string e = TileNew(page, t, errs);
            if (e != null) return e;
            string c = CheckTile(t, cols, PortraitRows, pageIds);
            if (c != null) return Fail(errs, t.Id, c);
            if (P.Any(x => Overlap(x, t))) return Fail(errs, t.Id, L.T("Плитка налезает на соседнюю."));
            P.Add(t);
            return null;
        }
        int at = P.FindIndex(x => x.Id == t.Id);
        if (at < 0) return Fail(errs, t.Id, L.T("Такой плитки нет."));
        var old = P[at];
        var n = op == "tile.move" ? Moved(old, t) : t;
        string g = op == "tile.move" ? CheckGeom(n, cols, PortraitRows) : CheckTile(n, cols, PortraitRows, pageIds);
        if (g != null) return Fail(errs, n.Id, g);
        if (P.Any(x => x.Id != n.Id && Overlap(x, n))) return Fail(errs, n.Id, L.T("Плитка налезает на соседнюю."));
        P[at] = n;
        if (n.W != old.W || n.H != old.H)
        {
            var pin = page.Landscape.FirstOrDefault(x => x.Id == n.Id && x.LPinned);
            var probe = pin == null ? null : new PanelTile { Id = n.Id, X = pin.X, Y = pin.Y, W = n.W, H = n.H };
            if (pin != null && (!InGrid(probe, cols * 2, LandscapeRows) || page.Landscape.Any(x => x.LPinned && x.Id != n.Id && Overlap(x, probe))))
                pin.LPinned = false;
        }
        return null;
    }

    /// <summary>
    /// Правка в горизонтальной: координаты — горизонтальной сетки. Новая или переставленная плитка встаёт на своё место
    /// и отмечается (LPinned); в вертикальной она получает первое свободное место (новая) или остаётся на прежнем, а если
    /// новый размер там не помещается — тоже первое свободное. Размер один на оба поворота.
    /// </summary>
    private static string TileLand(PanelPage page, string op, PanelTile t, int cols, HashSet<string> pageIds, Dictionary<string, string> errs)
    {
        t.LPinned = false;
        if (op == "tile.remove") return TileRemove(page, t, errs);
        var P = page.Portrait;
        int lc = cols * 2;
        if (op == "tile.add")
        {
            string e = TileNew(page, t, errs);
            if (e != null) return e;
            string c = CheckTile(t, lc, LandscapeRows, pageIds);
            if (c != null) return Fail(errs, t.Id, c);
            if (page.Landscape.Any(x => Overlap(x, t))) return Fail(errs, t.Id, L.T("Плитка налезает на соседнюю."));
            var spot = FreeSpot(P, t.W, t.H, cols, PortraitRows, null);
            if (spot == null) return Fail(errs, t.Id, L.T("В вертикальной раскладке нет места для этой плитки."));
            var pt = Clone(t);
            (pt.X, pt.Y) = spot.Value;
            P.Add(pt);
            t.LPinned = true;
            page.Landscape.Add(t);
            return null;
        }
        int at = P.FindIndex(x => x.Id == t.Id);
        if (at < 0) return Fail(errs, t.Id, L.T("Такой плитки нет."));
        var old = P[at];
        var cur = page.Landscape.FirstOrDefault(x => x.Id == t.Id);
        var n = op == "tile.move" ? Moved(old, t) : t;
        // Переставили — плитка встаёт сюда сама, и мешать ей не должна ни одна; только сменили размер или содержимое —
        // ручное место остаётся ручным (мешают лишь другие ручные), а собранное пересоберётся (тогда и край сетки
        // на прежнем месте не важен: плитка большего размера встанет туда, где помещается).
        bool moved = cur == null || cur.X != n.X || cur.Y != n.Y, pinned = moved || cur.LPinned;
        var gn = n;
        if (!pinned) { gn = Clone(n); gn.X = 0; gn.Y = 0; }
        string g = op == "tile.move" ? CheckGeom(gn, lc, LandscapeRows) : CheckTile(gn, lc, LandscapeRows, pageIds);
        if (g != null) return Fail(errs, n.Id, g);
        if (pinned && page.Landscape.Any(x => x.Id != n.Id && (moved || x.LPinned) && Overlap(x, n)))
            return Fail(errs, n.Id, L.T("Плитка налезает на соседнюю."));
        var pn = Clone(n);
        pn.X = old.X; pn.Y = old.Y;
        if (!InGrid(pn, cols, PortraitRows) || P.Any(x => x.Id != pn.Id && Overlap(x, pn)))
        {
            var spot = FreeSpot(P, pn.W, pn.H, cols, PortraitRows, pn.Id);
            if (spot == null) return Fail(errs, n.Id, L.T("В вертикальной раскладке нет места для плитки такого размера."));
            (pn.X, pn.Y) = spot.Value;
        }
        P[at] = pn;
        page.Landscape.RemoveAll(x => x.Id == n.Id);
        if (pinned) { n.LPinned = true; page.Landscape.Add(n); }
        return null;
    }

    /// <summary>
    /// Горизонтальная раскладка страницы из вертикальной: те же плитки (номер, вид, размер, настройки — из вертикальной).
    /// Отмеченные (LPinned) остаются на своих местах, если помещаются; остальные кладутся по порядку вертикальной
    /// «сверху вниз, слева направо» в первую свободную клетку — без дыр. Плитки, которых нет в вертикальной, отбрасываются.
    /// legacy — раскладка до версии 4 (отметок нет): если горизонтальная была своя (LandscapeAuto = false), ручными
    /// считаются места плиток, которые есть в обоих списках и стоят не там, куда их поставила бы сборка.
    /// </summary>
    private static void Sync(PanelPage page, int cols, bool legacy = false)
    {
        int lc = cols * 2;
        var pins = new Dictionary<string, (int X, int Y)>();
        if (legacy)
        {
            if (!page.LandscapeAuto)
            {
                var old = new Dictionary<string, PanelTile>();
                foreach (var x in page.Landscape) old.TryAdd(x.Id ?? "", x);
                foreach (var a in Place(page.Portrait, lc, pins))
                    if (old.TryGetValue(a.Id, out var o) && (o.X != a.X || o.Y != a.Y)) pins[a.Id] = (o.X, o.Y);
            }
        }
        else foreach (var x in page.Landscape) if (x.LPinned) pins.TryAdd(x.Id ?? "", (x.X, x.Y));
        page.Landscape = Place(page.Portrait, lc, pins);
        page.LandscapeAuto = !page.Landscape.Any(x => x.LPinned);
    }

    /// <summary>Раскладка в широкой сетке lCols × LandscapeRows: сначала отмеченные места (pins), потом остальные — в первую свободную клетку.</summary>
    private static List<PanelTile> Place(List<PanelTile> portrait, int lCols, IReadOnlyDictionary<string, (int X, int Y)> pins)
    {
        int rows = LandscapeRows;
        var busy = new bool[lCols, rows];
        bool Free(int x, int y, int w, int h)
        {
            if (x < 0 || y < 0 || x + w > lCols || y + h > rows) return false;
            for (int dy = 0; dy < h; dy++)
                for (int dx = 0; dx < w; dx++) if (busy[x + dx, y + dy]) return false;
            return true;
        }
        var order = (portrait ?? new()).OrderBy(t => t.Y).ThenBy(t => t.X).DistinctBy(t => t.Id).ToList();
        var at = new Dictionary<string, PanelTile>();
        void Put(PanelTile src, int x, int y, int w, bool pin)
        {
            for (int dy = 0; dy < src.H; dy++)
                for (int dx = 0; dx < w; dx++) busy[x + dx, y + dy] = true;
            var c = Clone(src);
            c.X = x; c.Y = y; c.W = w; c.LPinned = pin;
            at[src.Id] = c;
        }
        // Размер один на оба поворота; шире широкой сетки плиток нет (самая широкая — 3), но на всякий случай — по краю.
        int W(PanelTile t) => Math.Min(Math.Max(1, t.W), lCols);
        foreach (var src in order)
            if (pins.TryGetValue(src.Id, out var p) && Free(p.X, p.Y, W(src), src.H)) Put(src, p.X, p.Y, W(src), true);
        foreach (var src in order)
        {
            if (at.ContainsKey(src.Id)) continue;
            bool placed = false;
            for (int y = 0; y + src.H <= rows && !placed; y++)
                for (int x = 0; x + W(src) <= lCols && !placed; x++)
                    if (Free(x, y, W(src), src.H)) { Put(src, x, y, W(src), false); placed = true; }
        }
        return order.Where(t => at.ContainsKey(t.Id)).Select(t => at[t.Id]).ToList();
    }

    /// <summary>
    /// Горизонтальную раскладку собирает программа: плитки вертикальной по порядку «сверху вниз, слева направо»
    /// кладутся в первую свободную клетку широкой сетки, размер сохраняется. Что не уместилось в 3 ряда — ниже,
    /// на следующих рядах страницы (в горизонтальном виде их листают).
    /// </summary>
    public static List<PanelTile> AutoLandscape(List<PanelTile> portrait, int pCols, int lCols = 6, int lRows = 3) =>
        Place(portrait, lCols, new Dictionary<string, (int X, int Y)>());

    // ================================================================== шаблоны
    private static PanelTile Tl(string id, string type, int x, int y, int w, int h, RemoteDo d = null, params (string, string)[] opt)
    {
        var t = new PanelTile { Id = id, Type = type, X = x, Y = y, W = w, H = h, Do = d };
        foreach (var (k, v) in opt) t.Opt[k] = v;
        return t;
    }
    private static PanelTile Btn(string id, int x, int y, string label, string color, string icon, RemoteDo d, int w = 1) =>
        Tl(id, "button", x, y, w, 1, d, ("label", label), ("color", color), ("icon", icon));

    /// <summary>Готовая страница: game, stream или work — по макету «стойка/страницы» (сетка 3×6 вертикально, горизонтальная — сама).</summary>
    public static PhoneLayout Template(string name, int cols)
    {
        var p = name switch
        {
            "stream" => new PanelPage
            {
                Id = "stream", Title = L.T("Стрим"), Portrait =
                {
                    Tl("live", "obs.live", 0, 0, 2, 1), Tl("rec", "obs.rec", 2, 0, 1, 1),
                    Tl("scn", "obs.scenes", 0, 1, 3, 1), Tl("aud", "obs.audio", 0, 2, 3, 2),
                    Tl("fps", "fps", 0, 4, 1, 1), Tl("mic", "mic", 1, 4, 1, 1),
                    Btn("clip", 2, 4, L.T("Повтор"), "ochre", "keys", new RemoteDo { Kind = "obs", Name = "clip" }),
                    Btn("chat", 0, 5, L.T("Чат"), "blue", "globe", new RemoteDo { Kind = "url", Url = "https://www.twitch.tv" }),
                    Btn("mark", 1, 5, L.T("Отметка"), "ink", "keys", new RemoteDo { Kind = "keys", Keys = new() { "ctrl", "alt", "m" } }),
                    Tl("dvol", "vol", 2, 5, 1, 1, null, ("target", "Discord")),
                },
            },
            "work" => new PanelPage
            {
                Id = "work", Title = L.T("Работа"), Portrait =
                {
                    Tl("clk", "clock", 0, 0, 2, 1), Tl("wth", "weather", 2, 0, 1, 1),
                    Tl("now", "now", 0, 1, 3, 2),
                    Btn("shot", 0, 3, L.T("Снимок"), "ink", "keys", new RemoteDo { Kind = "keys", Keys = new() { "win", "shift", "s" } }),
                    Btn("lock", 1, 3, L.T("Заблокировать"), "ink", "lock", new RemoteDo { Kind = "pc", Name = "lock" }),
                    Btn("tmr", 2, 3, L.T("Выключить через час"), "ochre", "timer", new RemoteDo { Kind = "pc", Name = "timer", Minutes = 60 }),
                    Tl("fil", "files", 0, 4, 1, 1), Tl("pad", "touchpad", 1, 4, 1, 1), Tl("svol", "vol", 2, 4, 1, 1, null, ("target", "system")),
                },
            },
            _ => new PanelPage
            {
                Id = "game", Title = L.T("Игра"), Portrait =
                {
                    Tl("fps", "fps", 0, 0, 3, 2),
                    Tl("gpu", "gpu", 0, 2, 1, 1), Tl("cpu", "cpu", 1, 2, 1, 1), Tl("net", "net", 2, 2, 1, 1),
                    Tl("mic", "mic", 0, 3, 1, 1), Tl("dvol", "vol", 1, 3, 2, 1, null, ("target", "Discord")),
                    Tl("now", "now", 0, 4, 3, 1),
                    Btn("pre", 0, 5, L.T("Перед игрой"), "ink", "broom", new RemoteDo { Kind = "pulse", Name = "beforegame" }),
                    Btn("clip", 1, 5, L.T("Повтор"), "ochre", "keys", new RemoteDo { Kind = "obs", Name = "clip" }),
                    Btn("sleep", 2, 5, L.T("Сон ПК"), "ink", "moon", new RemoteDo { Kind = "pc", Name = "sleep" }),
                },
            },
        };
        p.Landscape = AutoLandscape(p.Portrait, cols, cols * 2);
        return new PhoneLayout { Cols = cols, Pages = { p } };
    }

    // ================================================================== перенос старой доски
    /// <summary>Старая доска кнопок → раскладка: кнопка становится плиткой 1×1, страница — страницей (по 18 плиток, лишнее — на следующей).</summary>
    public static PhoneLayout FromBoard(RemoteBoard b)
    {
        var l = new PhoneLayout { Cols = 3 };
        int perPage = l.Cols * PortraitRows;
        foreach (var rp in b?.Pages ?? new())
        {
            var buttons = rp.Buttons ?? new();
            int parts = Math.Max(1, (buttons.Count + perPage - 1) / perPage);
            for (int part = 0; part < parts; part++)
            {
                string suffix = part == 0 ? "" : "-" + (part + 1);
                string id = (rp.Id ?? "page"); if (id.Length + suffix.Length > 24) id = id[..(24 - suffix.Length)];
                string title = (rp.Title ?? ""); string tsuf = part == 0 ? "" : " " + (part + 1);
                if (title.Length + tsuf.Length > 24) title = title[..(24 - tsuf.Length)];
                var page = new PanelPage { Id = id + suffix, Title = title + tsuf, Game = part == 0 ? rp.Game ?? "" : "" };
                int i = 0;
                foreach (var x in buttons.Skip(part * perPage).Take(perPage))
                {
                    var t = new PanelTile
                    {
                        Id = (x.Id ?? "b" + i), Type = "button", X = i % l.Cols, Y = i / l.Cols, W = 1, H = 1,
                        Do = Clone(x.Do ?? new RemoteDo { Kind = "none" }),
                    };
                    t.Opt["label"] = x.Label ?? "";
                    if (!string.IsNullOrEmpty(x.Color)) t.Opt["color"] = x.Color;
                    if (!string.IsNullOrEmpty(x.Icon)) t.Opt["icon"] = x.Icon;
                    if (!string.IsNullOrEmpty(x.Live)) t.Opt["live"] = x.Live;
                    page.Portrait.Add(t);
                    i++;
                }
                page.Landscape = AutoLandscape(page.Portrait, l.Cols, l.Cols * 2);
                l.Pages.Add(page);
            }
        }
        if (l.Pages.Count == 0) return NewDefault();
        return l;
    }

    // ================================================================== проверка
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-panel-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = AppExists;
        try
        {
            TestFolder = dir;
            ResetCache();
            AppExists = id => id == "s:abc";
            PanelTile Btn(string id, int x, int y, RemoteDo d = null) => new()
            {
                Id = id, Type = "button", X = x, Y = y, W = 1, H = 1,
                Do = d ?? new RemoteDo { Kind = "pulse", Name = "overlay" }, Opt = new() { ["label"] = "Тест" },
            };
            // Шаблон «Игра» занят целиком; в «Работе» нижний ряд свободен (клетки 0,5 / 1,5 / 2,5) — проверки идут там.
            PanelOp Add(PanelTile t, string page = "work", string orient = "p") => new() { Op = "tile.add", Page = page, Orient = orient, Tile = t };
            PanelOp Rm(string id, string page = "work") => new() { Op = "tile.remove", Page = page, Orient = "p", Tile = new PanelTile { Id = id } };
            List<PanelTile> Work(PhoneLayout l) => l.Pages.Single(p => p.Id == "work").Portrait;

            var l1 = Load("dev1");
            Check("новый телефон получает шаблон «Игра»", l1.Pages[0].Id == "game" && l1.Rev == 1 && Load("dev1").Rev == 1);
            var game = Template("game", 3).Pages[0].Portrait;
            Check("шаблон «Игра» как на макете: FPS 3×2 и три кнопки внизу", game.Single(t => t.Type == "fps") is { W: 3, H: 2 } && game.Count(t => t.Type == "button" && t.Y == 5) == 3);
            Check("шаблоны проходят собственную проверку", new[] { "game", "stream", "work" }.All(nm =>
                Template(nm, 3).Pages.All(p => p.Portrait.All(t => CheckTile(t, 3, 0, new HashSet<string>()) == null) && p.Landscape.All(t => CheckTile(t, 6, 12, new HashSet<string>()) == null))));
            Check("клетки шаблонов не налезают друг на друга", new[] { "game", "stream", "work" }.All(nm =>
            {
                var tl = Template(nm, 3).Pages[0].Portrait;
                return !tl.Any(a => tl.Any(b => a != b && Overlap(a, b)));
            }));

            var r1 = Apply("dev1", 1, Add(Btn("nb1", 0, 5)));
            Check("плитка добавляется, rev растёт", r1.Ok && Load("dev1").Rev == 2 && Work(Load("dev1")).Any(t => t.Id == "nb1"));
            var r2 = Apply("dev1", 1, Add(Btn("nb2", 1, 5)));
            Check("устаревший rev — отказ stale и текущая раскладка", !r2.Ok && r2.Error == "stale" && r2.Layout.Rev == 2);
            var r3 = Apply("dev1", 2, Add(Btn("nb3", 0, 5)));
            Check("наложение плиток не принимается", !r3.Ok && r3.TileErrors.Count == 1 && Load("dev1").Rev == 2);
            Check("плитка за краем сетки не принимается", CheckTile(new PanelTile { Id = "a", Type = "fps", X = 2, W = 2, H = 1 }, 3) != null
                && CheckTile(new PanelTile { Id = "a", Type = "gpu", X = 0, Y = 6, W = 1, H = 1 }, 3) != null);
            Check("размер не из таблицы не принимается", CheckTile(new PanelTile { Id = "a", Type = "fps", W = 1, H = 3 }, 3) != null
                && CheckTile(new PanelTile { Id = "a", Type = "fps", W = 3, H = 2 }, 3) == null
                && CheckTile(new PanelTile { Id = "a", Type = "nonsense", W = 1, H = 1 }, 3) != null);
            Check("путь к программе не принимается", CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "app", App = @"C:\Windows\System32\cmd.exe" }), 3) != null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "app", App = "s:abc" }), 3) == null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "url", Url = "file:///C:/x" }), 3) != null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "notakey" } }), 3) != null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "macro", Steps = new() { new RemoteDo { Kind = "pc", Name = "off" } } }), 3) != null);
            // Кнопки, которые даёт редактор 1.6.1: «Выключить ПК», «Клавиши» (обозначения строчными, как их собирает editor.js),
            // новая «Клавиши» ещё без сочетания (пустое действие).
            Check("кнопки редактора 1.6.1: «Выключить ПК», клавиши строчными, пустая — принимаются",
                CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "pc", Name = "off" }), 3) == null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "ctrl", "shift", "win", "s" } }), 3) == null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "alt", "f13" } }), 3) == null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "num5" } }), 3) == null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "pgdn", "prtscr", "left" } }), 3) == null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "none" }), 3) == null);
            Check("клавиши: одни модификаторы и больше 4 — не принимаются",
                CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "ctrl", "shift" } }), 3) != null
                && CheckTile(Btn("a", 0, 0, new RemoteDo { Kind = "keys", Keys = new() { "ctrl", "alt", "shift", "win", "s" } }), 3) != null);

            // Пропавшая программа: помечается ровно её плитка, остальное работает. Телефон dm — три кнопки в нижнем ряду «Работы».
            AppExists = _ => true;
            long rv = Load("dm").Rev;
            Apply("dm", rv, Add(Btn("keep1", 0, 5, new RemoteDo { Kind = "app", App = "s:keep" })));
            Apply("dm", rv + 1, Add(Btn("gone1", 1, 5, new RemoteDo { Kind = "app", App = "s:gone" })));
            Apply("dm", rv + 2, Add(Btn("plain", 2, 5)));
            AppExists = id => id != "s:gone";
            var lm = Load("dm");
            var missing = lm.Pages.SelectMany(p => p.Portrait.Concat(p.Landscape)).Where(t => t.Missing).Select(t => t.Id).Distinct().ToList();
            Check("пропавшая программа: раскладка грузится, помечена ровно её плитка", Work(lm).Count == Template("work", 3).Pages[0].Portrait.Count + 3 && missing.Count == 1 && missing[0] == "gone1");
            var upd = Btn("plain", 2, 5); upd.Opt["label"] = "Новое";
            Check("пропавшая программа не мешает сохранить другую плитку", Apply("dm", lm.Rev, new PanelOp { Op = "tile.update", Page = "work", Orient = "p", Tile = upd }).Ok);
            Apply("dm", Load("dm").Rev, Rm("plain"));
            var addGone = Apply("dm", Load("dm").Rev, Add(Btn("gone2", 2, 5, new RemoteDo { Kind = "app", App = "s:gone" })));
            Check("новую плитку с пропавшей программой не добавить", !addGone.Ok && addGone.TileErrors.ContainsKey("gone2"));
            var pgMissing = new PanelPage { Id = "mp", Title = "М", Portrait = { Btn("m1", 0, 0, new RemoteDo { Kind = "app", App = "s:gone" }), Btn("m2", 1, 0) } };
            var pa = Apply("dm", Load("dm").Rev, new PanelOp { Op = "page.add", PageData = pgMissing });
            Check("страница с пропавшей программой добавляется, плитка помечена", pa.Ok && pa.Layout.Pages.Single(p => p.Id == "mp").Portrait.Single(t => t.Id == "m1").Missing
                && !pa.Layout.Pages.Single(p => p.Id == "mp").Portrait.Single(t => t.Id == "m2").Missing);
            var pgBad = new PanelPage { Id = "mb", Title = "Б", Portrait = { Btn("b1", 0, 0, new RemoteDo { Kind = "url", Url = "file:///x" }) } };
            Check("страница с настоящей ошибкой в плитке не принимается", !Apply("dm", Load("dm").Rev, new PanelOp { Op = "page.add", PageData = pgBad }).Ok);
            AppExists = id => id == "s:abc";

            // Удаление, движение, страницы (телефон dev1; в «Работе» занята клетка 0,5).
            var cur = Load("dev1");
            Check("горизонтальная раскладка страницы пересобирается при правке вертикальной",
                cur.Pages[2].LandscapeAuto && cur.Pages[2].Landscape.Count == cur.Pages[2].Portrait.Count);
            Check("плитка убирается", Apply("dev1", cur.Rev, Rm("nb1")).Ok && Work(Load("dev1")).All(t => t.Id != "nb1"));
            Apply("dev1", Load("dev1").Rev, Add(Btn("mv1", 0, 5)));
            var mv = Btn("mv1", 1, 5);
            Check("плитка двигается", Apply("dev1", Load("dev1").Rev, new PanelOp { Op = "tile.move", Page = "work", Orient = "p", Tile = mv }).Ok && Work(Load("dev1")).Single(t => t.Id == "mv1").X == 1);
            Apply("dev1", Load("dev1").Rev, Rm("mv1"));
            cur = Load("dev1");
            Check("страница добавляется", Apply("dev1", cur.Rev, new PanelOp { Op = "page.add", PageData = new PanelPage { Title = "Моя" } }).Ok
                && Load("dev1").Pages.Count == cur.Pages.Count + 1);
            cur = Load("dev1");
            string newId = cur.Pages[^1].Id;
            Check("страница убирается", Apply("dev1", cur.Rev, new PanelOp { Op = "page.remove", Page = newId }).Ok && Load("dev1").Pages.Count == cur.Pages.Count - 1);
            // Страницу, которую открывает кнопка-папка, не убрать (редактор 1.6.1 показывает этот отказ как есть); без папки — убирается.
            Apply("dev1", Load("dev1").Rev, new PanelOp { Op = "page.add", PageData = new PanelPage { Id = "fold", Title = "Папка" } });
            var fadd = Apply("dev1", Load("dev1").Rev, Add(new PanelTile { Id = "fb1", Type = "folder", X = 0, Y = 5, W = 1, H = 1, Do = new RemoteDo { Kind = "folder", Page = "fold" } }));
            var frm = Apply("dev1", Load("dev1").Rev, new PanelOp { Op = "page.remove", Page = "fold" });
            Check("страницу, которую открывает папка, не убрать", fadd.Ok && !frm.Ok && frm.Error == L.T("Эта страница открывается кнопкой-папкой.") && Load("dev1").Pages.Any(p => p.Id == "fold"));
            Apply("dev1", Load("dev1").Rev, Rm("fb1"));
            Check("папку убрали — страница убирается", Apply("dev1", Load("dev1").Rev, new PanelOp { Op = "page.remove", Page = "fold" }).Ok && Load("dev1").Pages.All(p => p.Id != "fold"));
            Load("dev3");
            Check("последнюю страницу убрать нельзя", Load("dev3").Pages.Select(p => p.Id).ToList().Aggregate(Load("dev3"), (acc, id) =>
                { var rr = Apply("dev3", acc.Rev, new PanelOp { Op = "page.remove", Page = id }); return rr.Layout ?? acc; }).Pages.Count == 1);

            // Размер тела: настоящая раскладка телефона из Load — 3 страницы по 18 плиток (вся сетка), длинные подписи и адреса.
            Load("big");
            for (int p = 0; p < 3; p++)
            {
                string pid = "bp" + p;
                Apply("big", Load("big").Rev, new PanelOp { Op = "page.add", PageData = new PanelPage { Id = pid, Title = "Страница " + p } });
                for (int i = 0; i < 18; i++)
                {
                    var bt = Btn("t" + i, i % 3, i / 3, new RemoteDo { Kind = "url", Url = "https://example.com/" + new string('a', 60) });
                    bt.Opt["label"] = new string('я', 24); bt.Opt["color"] = "ink"; bt.Opt["icon"] = "bolt";
                    Apply("big", Load("big").Rev, Add(bt, pid));
                }
            }
            var bigLoad = Load("big");
            int bigTiles = bigLoad.Pages.Where(p => p.Id.StartsWith("bp")).Sum(p => p.Portrait.Count);
            Check("тело раскладки (3 страницы по 18 плиток в Load) помещается", bigTiles == 54 && JsonSerializer.Serialize(bigLoad).Length < 64 * 1024);

            // Хранение: перечитывание с диска, испорченный файл, пустые элементы.
            string before = JsonSerializer.Serialize(Load("dev1"));
            ResetCache();
            Check("после перезагрузки с диска раскладка и rev те же", JsonSerializer.Serialize(Load("dev1")) == before && Load("dev1").Rev > 1);
            Load("dev9");
            File.WriteAllText(PathFor("dev9"), "{ not json");
            ResetCache();
            var d9 = Load("dev9");
            Check("испорченный файл: шаблоны и копия .bad", d9.Pages[0].Id == "game" && d9.Rev == 1 && File.Exists(PathFor("dev9") + ".bad")
                && File.ReadAllText(PathFor("dev9") + ".bad") == "{ not json");
            File.WriteAllText(PathFor("dev8"), "{\"pages\":[null,{\"id\":\"x\",\"title\":\"X\",\"portrait\":[null,{\"id\":\"q\",\"type\":\"gpu\",\"w\":1,\"h\":1}]}]}");
            ResetCache();
            var d8 = Load("dev8");
            Check("пустые страницы и плитки в файле отбрасываются", d8.Pages.Count == 1 && d8.Pages[0].Portrait.Count == 1 && d8.Pages[0].Id == "x");

            // Старая доска.
            Remote.TestFolder = dir;
            var apps = AppCatalog.UseForTest(new[] { new AppEntry("g:1", "Игра", "game", "x", "", "") });
            try
            {
                var board = Remote.DefaultBoard();
                int nb = board.Pages.Sum(p => p.Buttons.Count);
                var fb = FromBoard(board);
                Check("старая доска переносится: кнопка → плитка 1×1", nb > 0 && fb.Pages.SelectMany(p => p.Portrait).Count(t => t.Type == "button" && t.W == 1 && t.H == 1) == nb);
                var ids = new HashSet<string>(fb.Pages.Select(x => x.Id));
                AppExists = id => id == "g:1";
                Check("перенесённая раскладка проходит проверку", fb.Pages.All(p => p.Portrait.All(t => CheckTile(t, fb.Cols, 0, ids) == null)));
                Check("доска без файла не переносится", !MigrateOldBoard("dev7") && !File.Exists(PathFor("dev7")));
                Check("доска сохранена для проверки", Remote.SaveBoard(board) == null && File.Exists(Remote.BoardPath));
                Check("MigrateOldBoard переводит remote.json в раскладку", MigrateOldBoard("dev7") && Load("dev7").Pages.Count == fb.Pages.Count
                    && Load("dev7").Rev == 1 && File.Exists(Remote.BoardPath) && !MigrateOldBoard("dev7"));
            }
            finally { apps.Dispose(); Remote.TestFolder = null; AppExists = id => id == "s:abc"; }

            // Один набор плиток на оба поворота (телефон one, страница «Игра»: занята целиком).
            {
                PanelPage G(string dev = "one") => Load(dev).Pages.Single(p => p.Id == "game");
                PanelOp Op(string kind, string orient, PanelTile t) => new() { Op = kind, Page = "game", Orient = orient, Tile = t };
                bool Ap(string kind, string orient, PanelTile t) => Apply("one", Load("one").Rev, Op(kind, orient, t)).Ok;
                string Cells(IEnumerable<PanelTile> ts) => string.Join(" ", ts.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => $"{t.Id}:{t.X},{t.Y},{t.W}x{t.H}"));
                // те же плитки, тот же вид, размер и настройки, без наложений
                bool Same(PanelPage p) => p.Portrait.Count == p.Landscape.Count
                    && p.Portrait.All(t => p.Landscape.SingleOrDefault(x => x.Id == t.Id) is { } q && q.W == t.W && q.H == t.H && q.Type == t.Type
                        && JsonSerializer.Serialize(q.Opt) == JsonSerializer.Serialize(t.Opt) && JsonSerializer.Serialize(q.Do) == JsonSerializer.Serialize(t.Do))
                    && !p.Landscape.Any(a => p.Landscape.Any(b => a != b && Overlap(a, b)));
                bool Compact(PanelPage p) => Cells(p.Landscape) == Cells(AutoLandscape(p.Portrait, 3)) && p.LandscapeAuto && !p.Landscape.Any(t => t.LPinned);
                PanelTile LT(string id) => G().Landscape.Single(t => t.Id == id);
                PanelTile PT(string id) => G().Portrait.Single(t => t.Id == id);

                Load("one");
                Check("поворот: убрали в горизонтальной — пропала и в вертикальной, дыры нет",
                    Ap("tile.remove", "l", new PanelTile { Id = "clip" }) && G().Portrait.All(t => t.Id != "clip") && G().Landscape.All(t => t.Id != "clip") && Same(G()) && Compact(G()));
                Check("поворот: добавили в вертикальной — есть и в горизонтальной, собранной заново",
                    Ap("tile.add", "p", Btn("np", 1, 5)) && G().Landscape.Any(t => t.Id == "np") && Same(G()) && Compact(G()));
                var sp = PT("sleep");
                Check("поворот: перенос в горизонтальной отмечает место, вертикальная не меняется",
                    Ap("tile.move", "l", new PanelTile { Id = "sleep", X = 0, Y = 4, W = 1, H = 1 }) && LT("sleep") is { X: 0, Y: 4, LPinned: true }
                    && !G().LandscapeAuto && PT("sleep").X == sp.X && PT("sleep").Y == sp.Y && Same(G()));
                bool rmGpu = Ap("tile.remove", "l", new PanelTile { Id = "gpu" });
                var g1 = G();
                Check("поворот: после переноса убрали другую — ручное место на месте, остальные пересобраны без дыр",
                    rmGpu && g1.Portrait.All(t => t.Id != "gpu") && LT("sleep") is { X: 0, Y: 4, LPinned: true } && Same(g1)
                    && Cells(g1.Landscape.Where(t => !t.LPinned)) == Cells(AutoLandscape(g1.Portrait.Where(t => t.Id != "sleep").ToList(), 3)));
                Check("поворот: перенос в вертикальной ручное место в горизонтальной не трогает",
                    Ap("tile.move", "p", new PanelTile { Id = "sleep", X = 0, Y = 2, W = 1, H = 1 }) && PT("sleep") is { X: 0, Y: 2 } && LT("sleep") is { X: 0, Y: 4, LPinned: true });
                Check("поворот: добавили в горизонтальной — встала на своё место там и в свободную клетку вертикальной",
                    Ap("tile.add", "l", Btn("nl", 5, 5)) && LT("nl") is { X: 5, Y: 5, LPinned: true } && PT("nl") is { X: 2, Y: 5 } && Same(G()));
                var mic = LT("mic");
                var full = Apply("one", Load("one").Rev, Op("tile.move", "l", new PanelTile { Id = "mic", X = mic.X, Y = mic.Y, W = 2, H = 1 }));
                Check("поворот: размер, которому нет места в вертикальной, не принимается", !full.Ok && full.TileErrors.ContainsKey("mic") && PT("mic").W == 1);
                Ap("tile.remove", "p", new PanelTile { Id = "nl" }); Ap("tile.remove", "p", new PanelTile { Id = "np" });
                mic = LT("mic");
                var rz = Apply("one", Load("one").Rev, Op("tile.move", "l", new PanelTile { Id = "mic", X = mic.X, Y = mic.Y, W = 2, H = 1 }));
                Check("поворот: размер из горизонтальной — один на оба, в вертикальной плитка уходит на свободное место" + (rz.Ok ? "" : ": " + string.Join(",", rz.TileErrors.Values)),
                    rz.Ok && PT("mic") is { X: 1, Y: 5, W: 2 } && LT("mic").W == 2 && !LT("mic").LPinned && Same(G()));
                var upd1 = PT("pre"); upd1.Opt["label"] = "Своя"; upd1.Missing = false;
                var lp = LT("pre");
                upd1.X = lp.X; upd1.Y = lp.Y;
                Check("поворот: подпись из горизонтальной — в обоих, место не отмечается",
                    Ap("tile.update", "l", upd1) && PT("pre").Opt["label"] == "Своя" && LT("pre").Opt["label"] == "Своя" && !LT("pre").LPinned);
                Check("поворот: «Собрать из вертикальной» снимает ручные места",
                    Apply("one", Load("one").Rev, new PanelOp { Op = "page.update", Page = "game", PageData = new PanelPage { Id = "game", Title = G().Title, LandscapeAuto = true } }).Ok && Compact(G()));

                // Перевод раскладки версии 3: вертикальная — правда о наборе плиток.
                var tg = Template("game", 3).Pages[0];
                var oldLand = tg.Landscape.Where(t => t.Id != "clip").ToList();       // «Повтор» убран только в горизонтальной
                var ghost = Btn("ghost", 5, 5); oldLand.Add(ghost);                     // плитка, которой нет в вертикальной
                var v3 = new PhoneLayout { V = 3, Rev = 5, Cols = 3, Pages = { new PanelPage { Id = "game", Title = "Игра", Portrait = tg.Portrait, Landscape = oldLand, LandscapeAuto = false } } };
                File.WriteAllText(PathFor("mig"), JsonSerializer.Serialize(v3, Json));
                ResetCache();
                var m1 = Load("mig").Pages[0];
                Check("перевод v3: убранная только в горизонтальной вернулась, лишняя отброшена, дыр нет, rev вырос, файл v4",
                    m1.Landscape.Any(t => t.Id == "clip") && m1.Portrait.Any(t => t.Id == "clip") && m1.Landscape.All(t => t.Id != "ghost") && Same(m1) && Compact(m1)
                    && Load("mig").Rev == 6 && File.ReadAllText(PathFor("mig")).Contains("\"v\":4"));
                var moved = tg.Landscape.Select(t => { var c = Clone(t); if (c.Id == "sleep") { c.X = 0; c.Y = 4; } return c; }).ToList();
                v3.Pages[0].Landscape = moved;
                File.WriteAllText(PathFor("mig2"), JsonSerializer.Serialize(v3, Json));
                ResetCache();
                var m2 = Load("mig2").Pages[0];
                Check("перевод v3: переставленная в горизонтальной остаётся на месте (отмечена), остальные собраны",
                    m2.Landscape.Single(t => t.Id == "sleep") is { X: 0, Y: 4, LPinned: true } && m2.Landscape.Count(t => t.LPinned) == 1 && !m2.LandscapeAuto && Same(m2));
                v3.Pages[0].LandscapeAuto = true; v3.Pages[0].Landscape = new();
                File.WriteAllText(PathFor("mig3"), JsonSerializer.Serialize(v3, Json));
                ResetCache();
                Check("перевод v3: собранная сама горизонтальная — собирается заново", Compact(Load("mig3").Pages[0]) && Same(Load("mig3").Pages[0]));
                Check("в шаблонах обе раскладки — один набор", new[] { "game", "stream", "work" }.All(nm => Same(Template(nm, 3).Pages[0])));
            }

            var auto = AutoLandscape(Template("game", 3).Pages[0].Portrait, 3);
            bool overlap = false;
            for (int i = 0; i < auto.Count; i++)
                for (int j = i + 1; j < auto.Count; j++)
                    if (Overlap(auto[i], auto[j])) overlap = true;
            Check("горизонтальная раскладка собирается сама без наложений", auto.Count == Template("game", 3).Pages[0].Portrait.Count && !overlap
                && auto.All(t => t.X >= 0 && t.X + t.W <= 6 && t.Y >= 0)
                && auto.Single(t => t.Type == "fps").W == 3 && auto.Single(t => t.Type == "fps").H == 2);

            Check("кнопка для копии добавлена", Apply("dev1", Load("dev1").Rev, Add(Btn("cp1", 0, 5))).Ok);
            CopyFrom("dev1", "dev2");
            Check("копия раскладки другого телефона", Load("dev2").Pages.Count == Load("dev1").Pages.Count && Load("dev2").Rev == 1);
            Check("плитки копии независимы от исходной", Apply("dev2", 1, Add(Btn("cp9", 1, 5))).Ok && !Work(Load("dev1")).Any(t => t.Id == "cp9"));

            int seen = 0; string ev = null;
            Action<string, long> h = (d, r) => { seen++; ev = d + r; };
            Changed += h;
            Apply("dev2", Load("dev2").Rev, Rm("cp1"));
            Changed -= h;
            Check("событие Changed приходит с номером телефона и rev", seen == 1 && ev == "dev2" + Load("dev2").Rev);

            Check("плохой номер телефона не принимается", !Apply("..\\x", 1, Add(Btn("q", 0, 0))).Ok);

            // «Отключить» на компьютере: раскладка телефона удаляется вместе с .bak и .bad; чужие раскладки не трогаются.
            Remote.TestFolder = dir; Remote.ResetDevices();
            try
            {
                Remote.TestAddDevice(new RemoteDevice { Id = "gone1", Name = "Г", Kind = "android", TokenHash = "H", Rights = 0 });
                Load("gone1");
                string gp = PathFor("gone1");
                File.WriteAllText(gp + ".bak", "{}"); File.WriteAllText(gp + ".bad", "{}");
                bool had = File.Exists(gp);
                Remote.Forget("gone1");
                bool cached; lock (Gate) cached = cache.ContainsKey(gp);
                Check("«Отключить» удаляет раскладку телефона, .bak и .bad, кеш забыт", had && !File.Exists(gp) && !File.Exists(gp + ".bak") && !File.Exists(gp + ".bad") && !cached);
                Remote.Forget("dev1");
                Check("отключение неизвестного телефона чужую раскладку не удаляет", File.Exists(PathFor("dev1")));
            }
            finally { Remote.TestFolder = null; Remote.ResetDevices(); }

            string was = TestFolder;
            TestFolder = null;
            string real = PathFor("dev1");
            TestFolder = was;
            Check("раскладка лежит в защищённой папке", real == SecureStore.PathOf("panel-dev1.json") && PathFor("dev1") == Path.Combine(dir, "panel-dev1.json"));
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            TestFolder = null; AppExists = keepApps; Remote.TestFolder = null;
            ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
