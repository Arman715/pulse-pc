using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Что делает кнопка пульта. Виды и имена — только из списков Remote (проверяются на компьютере).</summary>
public sealed class RemoteDo
{
    /// <summary>pulse, app, keys, url, sound, pc, macro, folder.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Имя действия внутри вида: overlay, mic, lock, timer…</summary>
    public string Name { get; set; } = "";
    /// <summary>Программа или игра — номер из списка компьютера (Remote.Apps), не путь.</summary>
    public string App { get; set; } = "";
    public List<string> Keys { get; set; } = new();
    public string Url { get; set; } = "";
    /// <summary>Громкость программы, 0–100.</summary>
    public int Level { get; set; }
    /// <summary>Таймер выключения, минуты.</summary>
    public int Minutes { get; set; }
    /// <summary>Папка — номер страницы.</summary>
    public string Page { get; set; } = "";
    public List<RemoteDo> Steps { get; set; } = new();
}

public sealed class RemoteButton
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>ink, blue, teal, ochre, red.</summary>
    public string Color { get; set; } = "ink";
    public string Icon { get; set; } = "";
    public RemoteDo Do { get; set; } = new();
    /// <summary>Живая кнопка: fps, gpu, cpu, gputemp, battery:&lt;название&gt; (пусто — обычная).</summary>
    public string Live { get; set; } = "";
}

public sealed class RemotePage
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Игра, при которой пульт сам открывает эту страницу (пусто — обычная).</summary>
    public string Game { get; set; } = "";
    /// <summary>Страница-папка: в нижнем ряду вкладок её нет, открывается кнопкой.</summary>
    public bool Folder { get; set; }
    public List<RemoteButton> Buttons { get; set; } = new();
}

public sealed class RemoteBoard
{
    public int V { get; set; } = 1;
    public List<RemotePage> Pages { get; set; } = new();
}

/// <summary>Телефон, которому разрешено управление. Хранится только отпечаток ключа.</summary>
public sealed class RemoteDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>browser или android.</summary>
    public string Kind { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime Added { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// Пульт с телефона: подключение телефонов, кнопки и их проверка, ответы серверу «Панели на телефоне» (PhoneServer).
/// Устройство и правила — «Оптимизация/Пульт — устройство.md». Главное:
///  • управление выключено по умолчанию (remote.enabled); панель показаний работает как раньше;
///  • телефон получает свой ключ только после «Разрешить» на компьютере; на компьютере — только SHA-256 ключа;
///  • кнопки сохраняются на компьютере и проверяются здесь: виды действий — из списка, программа — номер из списка
///    компьютера (путь с телефона не принимается), сайт — http/https, клавиши — из списка, без ввода текста.
/// </summary>
public static class Remote
{
    public const string KEnabled = "remote.enabled";
    private const string DevicesName = "remote-devices.json";
    private const int MaxDevices = 8, MaxPending = 4, MaxPages = 12, MaxButtons = 24, MaxSteps = 8;
    private static readonly TimeSpan PairLife = TimeSpan.FromMinutes(2);
    private static PanelHost host;
    private static readonly object Gate = new();

    public static event Action Changed;
    /// <summary>Переключить запись FPS (подключает окно программы: тот же путь, что у меню у часов).</summary>
    public static Action<bool> SetRecordFps;

    public static void Init(PanelHost h) { host ??= h; }
    internal static PanelHost Host => host;

    public static bool Enabled => host?.Settings.GetBool(KEnabled) == true || testOn;
    internal static bool testOn;

    public static void SetEnabled(bool on)
    {
        if (host == null) return;
        host.Settings.Set(KEnabled, on ? "1" : "0");
        host.Settings.Save();
        lock (Gate) if (!on) pending.Clear();
        Log.Info("пульт: управление с телефона " + (on ? "включено" : "выключено"));
        Changed?.Invoke();
    }

    // ================================================================== телефоны
    internal static string TestFolder;
    private static string DevicesPath => TestFolder != null ? Path.Combine(TestFolder, DevicesName) : SecureStore.PathOf(DevicesName);
    private static List<RemoteDevice> devices;

    public static List<RemoteDevice> Devices()
    {
        lock (Gate)
        {
            devices ??= AtomicFile.Read(DevicesPath, t => JsonSerializer.Deserialize<List<RemoteDevice>>(t)) ?? new List<RemoteDevice>();
            return devices.Select(d => new RemoteDevice { Id = d.Id, Name = d.Name, Kind = d.Kind, Added = d.Added, LastSeen = d.LastSeen }).ToList();
        }
    }

    private static void SaveDevices()
    {
        try { AtomicFile.WriteAllText(DevicesPath, JsonSerializer.Serialize(devices)); }
        catch (Exception ex) { Log.Error("пульт: сохранение телефонов", ex); }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")));

    /// <summary>Телефон по ключу или null. Сравнение за постоянное время.</summary>
    public static RemoteDevice Authorize(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100 || !Enabled) return null;
        byte[] h = Encoding.ASCII.GetBytes(Hash(token));
        lock (Gate)
        {
            Devices();
            foreach (var d in devices)
                if (CryptographicOperations.FixedTimeEquals(h, Encoding.ASCII.GetBytes(d.TokenHash ?? "")))
                {
                    if ((DateTime.Now - d.LastSeen).TotalMinutes >= 1) { d.LastSeen = DateTime.Now; SaveDevices(); }
                    return d;
                }
        }
        return null;
    }

    public static void Forget(string id)
    {
        lock (Gate) { Devices(); if (devices.RemoveAll(d => d.Id == id) > 0) SaveDevices(); }
        Log.Info("пульт: телефон отключён");
        Changed?.Invoke();
    }

    // ================================================================== подключение
    public sealed class Pair
    {
        public string Id = "", Name = "", Kind = "", Ip = "", Token;
        public DateTime At;
        /// <summary>wait, ok, no.</summary>
        public string State = "wait";
    }
    private static readonly List<Pair> pending = new();

    public static IReadOnlyList<Pair> Pending()
    {
        lock (Gate) { Expire(); return pending.Where(p => p.State == "wait").ToList(); }
    }

    private static void Expire() => pending.RemoveAll(p => DateTime.Now - p.At > PairLife);

    private static string Clean(string s, int max) =>
        new string((s ?? "").Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(max).ToArray()).Trim();

    public static string RequestPair(string name, string kind, string ip)
    {
        if (!Enabled) return null;
        var p = new Pair
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
            Name = Clean(name, 40) is { Length: > 0 } n ? n : L.T("Телефон"), Kind = kind == "android" ? "android" : "browser", Ip = ip, At = DateTime.Now,
        };
        lock (Gate)
        {
            Expire();
            if (pending.Count(x => x.State == "wait") >= MaxPending) return null;
            pending.Add(p);
        }
        Log.Info($"пульт: запрос на подключение «{p.Name}» с {ip}");
        try { host?.Notify(L.T("Пульт: телефон просит управление"), L.F("«{0}» хочет управлять компьютером. Разрешить можно в разделе «Пульт с телефона».", p.Name), true, () => host.Open("sys:Пульт с телефона")); } catch { }
        Changed?.Invoke();
        return p.Id;
    }

    public static (string State, string Token) PairState(string id)
    {
        lock (Gate)
        {
            Expire();
            var p = pending.FirstOrDefault(x => x.Id == id);
            if (p == null) return ("gone", null);
            if (p.State == "ok")
            {
                string t = p.Token; p.Token = null;          // ключ отдаётся один раз
                pending.Remove(p);
                return ("ok", t);
            }
            if (p.State == "no") { pending.Remove(p); return ("no", null); }
            return ("wait", null);
        }
    }

    public static bool Approve(string id)
    {
        Pair p;
        lock (Gate)
        {
            Expire();
            p = pending.FirstOrDefault(x => x.Id == id && x.State == "wait");
            if (p == null) return false;
            Devices();
            if (devices.Count >= MaxDevices) devices.RemoveAt(0);
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            devices.Add(new RemoteDevice { Id = p.Id, Name = p.Name, Kind = p.Kind, TokenHash = Hash(token), Added = DateTime.Now, LastSeen = DateTime.Now });
            SaveDevices();
            p.Token = token; p.State = "ok";
        }
        Log.Info($"пульт: телефону «{p.Name}» разрешено управление");
        Changed?.Invoke();
        return true;
    }

    public static void Reject(string id)
    {
        lock (Gate) { var p = pending.FirstOrDefault(x => x.Id == id); if (p != null) p.State = "no"; }
        Changed?.Invoke();
    }

    // ================================================================== журнал нажатий
    private static readonly List<(DateTime At, string Text)> recent = new();
    public static IReadOnlyList<(DateTime At, string Text)> Recent() { lock (recent) return recent.ToList(); }
    internal static void Note(string who, string what)
    {
        lock (recent) { recent.Insert(0, (DateTime.Now, $"{who} — {what}")); if (recent.Count > 20) recent.RemoveAt(recent.Count - 1); }
        Log.Info($"пульт: {who} — {what}");
        Changed?.Invoke();
    }

    // Не больше 5 нажатий в секунду с телефона.
    private static readonly Dictionary<string, Queue<DateTime>> presses = new();
    private static bool Allow(string device)
    {
        lock (presses)
        {
            if (!presses.TryGetValue(device, out var q)) presses[device] = q = new Queue<DateTime>();
            var now = DateTime.UtcNow;
            while (q.Count > 0 && (now - q.Peek()).TotalSeconds > 1) q.Dequeue();
            if (q.Count >= 5) return false;
            q.Enqueue(now);
            return true;
        }
    }

    // ================================================================== кнопки
    private static string BoardPath => TestFolder != null ? Path.Combine(TestFolder, "remote.json") : Path.Combine(SessionStore.Folder, "remote.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public static RemoteBoard Board()
    {
        try
        {
            var b = AtomicFile.Read(BoardPath, t => JsonSerializer.Deserialize<RemoteBoard>(t, Json));
            if (b != null && Validate(b) == null) return b;
        }
        catch (Exception ex) { Log.Error("пульт: чтение кнопок", ex); }
        return DefaultBoard();
    }

    /// <summary>Сохранить кнопки. Возвращает null или причину отказа.</summary>
    public static string SaveBoard(RemoteBoard b)
    {
        string why = Validate(b);
        if (why != null) return why;
        try { AtomicFile.WriteAllText(BoardPath, JsonSerializer.Serialize(b, Json)); }
        catch (Exception ex) { Log.Error("пульт: сохранение кнопок", ex); return L.T("Не удалось сохранить кнопки на компьютере."); }
        Changed?.Invoke();
        return null;
    }

    public static readonly string[] Colors = { "ink", "blue", "teal", "ochre", "red" };
    public static readonly string[] PulseNames = { "overlay", "record", "beforegame", "freemem", "powermax" };
    public static readonly string[] SoundNames = { "mic", "mute", "volup", "voldown", "output", "play", "next", "prev", "appvol" };
    public static readonly string[] PcNames = { "lock", "sleep", "off", "timer", "timercancel" };
    private static readonly Regex IdRx = new("^[a-z0-9_-]{1,24}$"), IconRx = new("^[a-z0-9-]{0,20}$"), ProcRx = new(@"^[\p{L}\p{N} ._-]{1,60}$");

    /// <summary>Клавиши для сочетаний: модификаторы, F1–F24, буквы, цифры, цифровой блок и служебные.</summary>
    public static readonly IReadOnlyDictionary<string, int> KeyCodes = BuildKeys();
    private static Dictionary<string, int> BuildKeys()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B,
            ["prtscr"] = 0x2C, ["pause"] = 0x13, ["space"] = 0x20, ["tab"] = 0x09, ["esc"] = 0x1B, ["enter"] = 0x0D,
            ["home"] = 0x24, ["end"] = 0x23, ["pgup"] = 0x21, ["pgdn"] = 0x22, ["ins"] = 0x2D, ["del"] = 0x2E,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        };
        foreach (var (token, _, vk) in SoundHotkey.Keys) d[token] = vk;
        for (int i = 13; i <= 24; i++) d["F" + i] = 0x70 + i - 1;
        return d;
    }

    /// <summary>Проверка кнопок: null — можно сохранять, иначе причина.</summary>
    public static string Validate(RemoteBoard b)
    {
        if (b?.Pages == null || b.Pages.Count == 0) return L.T("Нет ни одной страницы.");
        if (b.Pages.Count > MaxPages) return L.F("Страниц больше {0}.", MaxPages);
        var pageIds = new HashSet<string>();
        foreach (var p in b.Pages)
        {
            if (p == null || !IdRx.IsMatch(p.Id ?? "") || !pageIds.Add(p.Id)) return L.T("Неверный номер страницы.");
            if ((p.Title ?? "").Length is 0 or > 24) return L.T("Название страницы — от 1 до 24 знаков.");
            if ((p.Game ?? "").Length > 80) return L.T("Слишком длинное название игры.");
            if ((p.Buttons?.Count ?? 0) > MaxButtons) return L.F("На странице больше {0} кнопок.", MaxButtons);
        }
        var apps = new HashSet<string>(Apps().Select(a => a.Id));
        foreach (var p in b.Pages)
        {
            var ids = new HashSet<string>();
            foreach (var x in p.Buttons ?? new())
            {
                if (x == null || !IdRx.IsMatch(x.Id ?? "") || !ids.Add(x.Id)) return L.T("Неверный номер кнопки.");
                if ((x.Label ?? "").Length is 0 or > 40) return L.T("Название кнопки — от 1 до 40 знаков.");
                if (!Colors.Contains(x.Color ?? "")) return L.T("Неизвестный цвет кнопки.");
                if (!IconRx.IsMatch(x.Icon ?? "")) return L.T("Неизвестный значок кнопки.");
                if (!string.IsNullOrEmpty(x.Live) && !(x.Live is "fps" or "gpu" or "cpu" or "gputemp" || (x.Live.StartsWith("battery:") && x.Live.Length <= 70)))
                    return L.T("Неизвестное живое значение.");
                string why = CheckDo(x.Do, apps, pageIds, top: true);
                if (why != null) return $"«{x.Label}»: {why}";
            }
        }
        return null;
    }

    private static string CheckDo(RemoteDo d, HashSet<string> apps, HashSet<string> pages, bool top)
    {
        if (d == null) return L.T("не задано действие");
        switch (d.Kind)
        {
            case "none": return null;      // живая кнопка: только показывает значение
            case "pulse": return PulseNames.Contains(d.Name) ? null : L.T("неизвестная функция");
            case "sound":
                if (!SoundNames.Contains(d.Name)) return L.T("неизвестное действие со звуком");
                if (d.Name == "appvol" && (!ProcRx.IsMatch(d.App ?? "") || d.Level is < 0 or > 100)) return L.T("громкость программы: имя и уровень 0–100");
                return null;
            case "pc":
                if (!top) return L.T("выключение и сон нельзя ставить в цепочку");
                if (!PcNames.Contains(d.Name)) return L.T("неизвестное действие с компьютером");
                if (d.Name == "timer" && d.Minutes is < 1 or > 600) return L.T("таймер — от 1 до 600 минут");
                return null;
            case "app": return apps.Contains(d.App ?? "") ? null : L.T("программы нет в списке компьютера");
            case "keys":
                if (d.Keys == null || d.Keys.Count is 0 or > 4) return L.T("от 1 до 4 клавиш");
                if (d.Keys.Any(k => !KeyCodes.ContainsKey(k ?? ""))) return L.T("неизвестная клавиша");
                if (d.Keys.All(k => k is "ctrl" or "alt" or "shift" or "win")) return L.T("нужна хотя бы одна обычная клавиша");
                return null;
            case "url":
                return Uri.TryCreate(d.Url ?? "", UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") && d.Url.Length <= 300 ? null : L.T("адрес сайта — http или https");
            case "folder":
                if (!top) return L.T("папку нельзя ставить в цепочку");
                return pages.Contains(d.Page ?? "") ? null : L.T("нет такой страницы");
            case "macro":
                if (!top) return L.T("цепочку нельзя вложить в цепочку");
                if (d.Steps == null || d.Steps.Count is 0 or > MaxSteps) return L.F("в цепочке от 1 до {0} шагов", MaxSteps);
                foreach (var s in d.Steps) { string w = CheckDo(s, apps, pages, top: false); if (w != null) return w; }
                return null;
            default: return L.T("неизвестный вид действия");
        }
    }

    public static RemoteBoard DefaultBoard()
    {
        RemoteButton B(string id, string label, string color, string icon, RemoteDo d, string live = "") =>
            new() { Id = id, Label = label, Color = color, Icon = icon, Do = d, Live = live };
        RemoteDo P(string n) => new() { Kind = "pulse", Name = n };
        RemoteDo S(string n) => new() { Kind = "sound", Name = n };
        RemoteDo C(string n, int min = 0) => new() { Kind = "pc", Name = n, Minutes = min };
        var games = new List<RemoteButton>();
        int gi = 0;
        foreach (var a in Apps().Where(a => a.From == "game").Take(8))
            games.Add(B("g" + gi++, a.Name.Length > 40 ? a.Name[..40] : a.Name, "blue", "game", new RemoteDo { Kind = "app", App = a.Id }));
        return new RemoteBoard
        {
            Pages = new()
            {
                new RemotePage { Id = "game", Title = L.T("Игра"), Buttons = new()
                {
                    B("pre", L.T("Перед игрой"), "ink", "broom", P("beforegame")),
                    B("ovl", L.T("Оверлей"), "ink", "layers", P("overlay")),
                    B("rec", L.T("Запись FPS"), "ink", "rec", P("record")),
                    B("mem", L.T("Освободить память"), "ink", "chip", P("freemem")),
                    B("pwr", L.T("Питание: максимум"), "ochre", "bolt", P("powermax")),
                    B("mic", L.T("Микрофон"), "teal", "mic", S("mic")),
                    B("fps", "FPS", "ink", "gauge", new RemoteDo { Kind = "none" }, "fps"),
                    B("tmp", L.T("Видеокарта"), "ink", "temp", new RemoteDo { Kind = "none" }, "gputemp"),
                    B("mut", L.T("Без звука"), "teal", "mute", S("mute")),
                } },
                new RemotePage { Id = "sound", Title = L.T("Звук"), Buttons = new()
                {
                    B("mic2", L.T("Микрофон"), "teal", "mic", S("mic")),
                    B("mut2", L.T("Без звука"), "teal", "mute", S("mute")),
                    B("out", L.T("Устройство вывода"), "teal", "phones", S("output")),
                    B("vd", L.T("Тише"), "teal", "vdown", S("voldown")),
                    B("vu", L.T("Громче"), "teal", "vup", S("volup")),
                    B("pp", L.T("Пауза"), "teal", "play", S("play")),
                    B("nx", L.T("Дальше"), "teal", "next", S("next")),
                } },
                new RemotePage { Id = "games", Title = L.T("Игры"), Buttons = games },
                new RemotePage { Id = "pc", Title = L.T("ПК"), Buttons = new()
                {
                    B("lock", L.T("Заблокировать"), "ink", "lock", C("lock")),
                    B("sleep", L.T("Сон"), "ink", "moon", C("sleep")),
                    B("off", L.T("Выключить"), "red", "power", C("off")),
                    B("t60", L.T("Выключить через час"), "ochre", "timer", C("timer", 60)),
                    B("tx", L.T("Отменить таймер"), "ochre", "timer", C("timercancel")),
                } },
            },
        };
    }

    // ================================================================== программы для кнопок
    public sealed record AppItem(string Id, string Name, string From, string Target, string Args, bool Game);
    private static List<AppItem> appsCache;
    private static DateTime appsAt;
    internal static List<AppItem> TestApps;

    /// <summary>Программы и игры, которые пульт может запускать: меню «Пуск» и игры библиотеки. Номер — по пути, не путь.</summary>
    public static List<AppItem> Apps()
    {
        if (TestApps != null) return TestApps;
        lock (Gate) if (appsCache != null && (DateTime.Now - appsAt).TotalSeconds < 60) return appsCache;
        var list = new List<AppItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var g in GameLibrary.Load())
            {
                if (string.IsNullOrEmpty(g.Target) || !seen.Add("g" + g.Title)) continue;
                list.Add(new AppItem("g:" + Short(g.Title + "|" + g.Target), g.Title, "game", g.Target, g.Arguments ?? "", true));
            }
        }
        catch (Exception ex) { Log.Error("пульт: игры для кнопок", ex); }
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).Take(800))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (Regex.IsMatch(name, @"uninstall|удал|readme|help|справк|license|лиценз|website|сайт", RegexOptions.IgnoreCase)) continue;
                    if (!seen.Add("s" + name)) continue;
                    list.Add(new AppItem("s:" + Short(f), name, "start", f, "", false));
                }
            }
            catch (Exception ex) { Log.Error("пульт: меню «Пуск»", ex); }
        }
        list = list.OrderBy(a => a.Game ? 0 : 1).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        lock (Gate) { appsCache = list; appsAt = DateTime.Now; }
        return list;
    }

    private static string Short(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..12].ToLowerInvariant();

    // ================================================================== запросы сервера
    public sealed record Reply(int Code, string Type, byte[] Body);
    private static Reply JsonReply(object o, int code = 200) => new(code, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(o, Json));
    private static Reply Error(int code, string text) => JsonReply(new { error = text }, code);

    /// <summary>
    /// Запросы пульта к серверу «Панели на телефоне» после ключа адреса: r, pair, pair/&lt;id&gt;, b, apps, a.
    /// method — GET или POST; token — заголовок X-Pulse-Token; body — тело POST (не больше 4 КБ, его уже прочитал сервер).
    /// </summary>
    public static Reply Handle(string method, string sub, string token, string body, string ip)
    {
        try
        {
            if (sub == "r") return new Reply(200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(RemoteHtml.Html()));
            if (!Enabled) return Error(403, L.T("Управление с телефона выключено. Включите его на компьютере: «Система» → «Пульт с телефона»."));
            if (sub == "pair" && method == "POST")
            {
                var req = Parse<Dictionary<string, string>>(body) ?? new();
                string id = RequestPair(req.GetValueOrDefault("name"), req.GetValueOrDefault("kind"), ip);
                return id == null ? Error(429, L.T("Слишком много запросов на подключение. Подождите пару минут.")) : JsonReply(new { id });
            }
            if (sub.StartsWith("pair/") && method == "GET")
            {
                var (state, tok) = PairState(sub[5..]);
                return JsonReply(new { state, token = tok });
            }
            var dev = Authorize(token);
            if (dev == null) { Thread.Sleep(300); return Error(401, L.T("Телефон не подключён к этому компьютеру.")); }
            if (sub == "b" && method == "GET") return JsonReply(State(dev));
            if (sub == "b" && method == "POST")
            {
                var b = Parse<RemoteBoard>(body);
                string why = b == null ? L.T("Непонятные кнопки.") : SaveBoard(b);
                if (why != null) return Error(400, why);
                Note(dev.Name, L.T("кнопки изменены"));
                return JsonReply(new { ok = true });
            }
            if (sub == "apps" && method == "GET") return JsonReply(Apps().Select(a => new { id = a.Id, name = a.Name, from = a.From }));
            if (sub == "a" && method == "POST")
            {
                if (!Allow(dev.Id)) return Error(429, L.T("Слишком часто."));
                var req = Parse<Dictionary<string, JsonElement>>(body) ?? new();
                string button = req.TryGetValue("button", out var bv) && bv.ValueKind == JsonValueKind.String ? bv.GetString() : "";
                bool confirmed = req.TryGetValue("confirm", out var cv) && cv.ValueKind == JsonValueKind.True;
                var btn = Board().Pages.SelectMany(p => p.Buttons).FirstOrDefault(x => x.Id == button);
                if (btn == null) return Error(404, L.T("Такой кнопки нет."));
                var result = RemoteActions.Run(btn, dev, confirmed);
                return JsonReply(new { ok = result.Ok, text = result.Text, confirm = result.NeedConfirm }, result.Ok || result.NeedConfirm ? 200 : 400);
            }
            return Error(404, L.T("Такой команды нет."));
        }
        catch (Exception ex) { Log.Error("пульт: запрос " + sub, ex); return Error(500, L.T("Ошибка на компьютере.")); }
    }

    private static T Parse<T>(string body) where T : class
    {
        try { return string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<T>(body, Json); } catch { return null; }
    }

    /// <summary>Кнопки, живые значения, состояния переключателей, игра, адрес для Wake-on-LAN.</summary>
    private static object State(RemoteDevice dev)
    {
        var live = host?.Live() ?? new LiveData();
        var bat = DeviceBattery.Current.Where(c => c.Percent != null).Select(c => new { name = c.Name, pct = c.Percent, charging = c.Charging == true }).ToList();
        var (mac, broadcast) = WakeTarget();
        return new
        {
            board = Board(),
            game = live.Recording ? live.Game : "",
            live = new { fps = Num(live.Fps), gpu = Num(live.GpuLoad), cpu = Num(live.CpuLoad), gputemp = Num(live.GpuTemp), batteries = bat },
            on = RemoteActions.States(),
            timer = RemoteActions.TimerLeftMinutes(),
            wol = mac == null ? null : new { mac, broadcast },
            device = dev.Name,
        };
    }

    private static double? Num(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : Math.Round(v, 1);

    /// <summary>MAC и широковещательный адрес подключения, через которое работает панель (для «Включить ПК» в приложении).</summary>
    public static (string Mac, string Broadcast) WakeTarget()
    {
        try
        {
            var (address, _, _) = PhoneServer.FindAddress();
            if (address == null) return (null, null);
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var u in nic.GetIPProperties().UnicastAddresses)
                    if (u.Address.Equals(address))
                    {
                        string mac = string.Join(":", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                        byte[] ip = address.GetAddressBytes(), mask = u.IPv4Mask?.GetAddressBytes() ?? new byte[] { 255, 255, 255, 0 };
                        var bc = new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
                        return (mac.Length == 17 ? mac : null, bc.ToString());
                    }
        }
        catch (Exception ex) { Log.Error("пульт: адрес для включения", ex); }
        return (null, null);
    }
}
