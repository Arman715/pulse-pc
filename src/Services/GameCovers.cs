using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PulsePC.Services;

/// <summary>
/// Обложки игр для вкладки «Играть» капсулы. Порядок: свой файл в &lt;данные&gt;\covers → кэш Steam на этом ПК
/// (appcache\librarycache) → картинка магазина Steam по AppID (CDN) → поиск по названию в магазине Steam, только
/// при уверенном совпадении названия. Сеть — только за картинкой, только при включённом переключателе и не во время игры.
/// Неудача из сети запоминается в covers\misses.txt (ключ|дата): повтор не раньше чем через 7 дней.
/// <see cref="CoverPath"/> — только диск и память, без сети: безопасно звать из потока окна.
/// </summary>
public static class GameCovers
{
    public const string KOnline = "capsule.covers.online";
    public static bool Online(AppSettings s) => s?.GetBool(KOnline, true) ?? true;

    private const int MaxFiles = 200, MaxBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromDays(7);

    /// <summary>Готова обложка для игры (имя игры). Приходит из фонового потока.</summary>
    public static event Action<string> Ready;

    /// <summary>Загрузка (адрес, ожидаемый тип) → тело и тип ответа; Body == null — неудача. Подменяется в проверках.</summary>
    internal static Func<string, string, (byte[] Body, string Type)> Fetch = RealFetch;
    // Подмены для проверок: папка данных, библиотеки и корень Steam, переключатель, список игр (для steam://rungameid/…).
    internal static Func<string> DataFolder = () => SessionStore.Folder;
    internal static Func<List<string>> Libraries = GameLibrary.SteamLibraries;
    internal static Func<string> SteamRoot = GameLibrary.SteamRoot;
    internal static Func<bool> OnlineNow = () => Capsule.Active && Online(AppSettings.Load());   // модуль «Капсула» выключен — в сеть не ходим
    internal static Func<List<GameEntry>> Games = GameLibrary.Load;
    internal static Func<bool> InGameNow = () => GameHooks.InGame;

    private static readonly ConcurrentDictionary<string, string> found = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, bool> none = new(StringComparer.OrdinalIgnoreCase);   // игра без обложки: диск повторно не читаем
    internal static int AcfReads;                                                                          // для проверки: сколько раз читались appmanifest
    private static readonly ConcurrentQueue<string> queue = new();
    private static readonly object fileGate = new();
    private static int worker;

    private static string CoversDir() => Path.Combine(DataFolder(), "covers");

    // ------------------------------------------------------------------ названия

    internal static string Norm(string title)
    {
        var sb = new StringBuilder();
        foreach (char c in (title ?? "").ToLowerInvariant())
        {
            if (c is '™' or '®' or '©') continue;
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    internal static bool SameGame(string a, string b)
    {
        string x = Norm(a), y = Norm(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        var (shortS, longS) = x.Length <= y.Length ? (x, y) : (y, x);
        // Длинное название — короткое плюс только слова издания: «Skyrim» = «Skyrim Special Edition», но «Minecraft» ≠ «Minecraft Dungeons»,
        // «Portal» ≠ «Portal 2», «Rust» ≠ «Rusty Lake».
        if (!longS.StartsWith(shortS + " ", StringComparison.Ordinal)) return false;
        string rest = " " + longS[shortS.Length..].Trim() + " ";
        rest = Regex.Replace(rest, @" (game of the year|director s cut|directors cut) ", " ");
        return rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => EditionWords.Contains(w));
    }

    private static readonly HashSet<string> EditionWords = new(StringComparer.Ordinal)
    {
        "edition", "goty", "remastered", "remaster", "definitive", "enhanced", "complete", "deluxe", "ultimate", "anniversary", "special", "редакция",
    };

    private static string HashKey(string game)
    {
        byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes(Norm(game)));
        return Convert.ToHexString(h)[..16].ToLowerInvariant();
    }

    // ------------------------------------------------------------------ Steam AppID

    private static int? AcfId(string game)
    {
        try
        {
            foreach (string lib in Libraries())
            {
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (string f in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                {
                    Interlocked.Increment(ref AcfReads);
                    string text;
                    try { text = File.ReadAllText(f); } catch { continue; }
                    var (name, _, _) = Capsule.ReadAcf(text);
                    if (name == null || !string.Equals(name, game, StringComparison.OrdinalIgnoreCase)) continue;
                    var m = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int id)) return id;
                    m = Regex.Match(Path.GetFileName(f), @"appmanifest_(\d+)\.acf");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out id)) return id;
                }
            }
        }
        catch { }
        return null;
    }

    public static int? SteamAppId(string game)
    {
        if (string.IsNullOrWhiteSpace(game)) return null;
        if (AcfId(game) is int id) return id;
        try
        {
            var g = Games()?.FirstOrDefault(e => string.Equals(e.Title, game, StringComparison.OrdinalIgnoreCase));
            var m = Regex.Match(g?.Target ?? "", @"^steam://rungameid/(\d+)", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out id)) return id;
        }
        catch { }
        return null;
    }

    // ------------------------------------------------------------------ готовые файлы (диск, без сети)

    private static string OwnFile(string key)
    {
        string dir = CoversDir();
        foreach (string ext in new[] { ".jpg", ".png" })
        {
            string p = Path.Combine(dir, key + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string SteamCache(int appId)
    {
        try
        {
            string root = SteamRoot();
            if (string.IsNullOrEmpty(root)) return null;
            string cache = Path.Combine(root, "appcache", "librarycache");
            string dir = Path.Combine(cache, appId.ToString(CultureInfo.InvariantCulture));
            if (Directory.Exists(dir))
                foreach (string name in new[] { "library_header.jpg", "header.jpg" })
                    foreach (string f in Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories)) return f;
            string old = Path.Combine(cache, appId.ToString(CultureInfo.InvariantCulture) + "_header.jpg");
            if (File.Exists(old)) return old;
        }
        catch { }
        return null;
    }

    private static int? MappedId(string game)
    {
        try
        {
            string f = Path.Combine(CoversDir(), "ids.txt");
            if (!File.Exists(f)) return null;
            string key = HashKey(game);
            foreach (string line in File.ReadAllLines(f))
            {
                var p = line.Split('|');
                if (p.Length == 2 && p[0] == key && int.TryParse(p[1], out int id)) return id;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Путь к готовой обложке или null. Только память и собственная папка covers (+ ids.txt): ни сети, ни библиотек Steam
    /// (спящий второй диск не должен вешать окно) — их читает фоновая <see cref="Process"/> и сообщает через <see cref="Ready"/>.
    /// </summary>
    public static string CoverPath(string game)
    {
        if (string.IsNullOrWhiteSpace(game)) return null;
        try
        {
            if (found.TryGetValue(game, out string cached) && File.Exists(cached)) return cached;
            if (none.ContainsKey(game)) return null;
            string p = OwnFile(HashKey(game));
            if (p == null && MappedId(game) is int i) p = OwnFile(i.ToString(CultureInfo.InvariantCulture));
            if (p != null) found[game] = p; else none[game] = true;
            return p;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ очередь

    /// <summary>Поставить игру в фоновую очередь: одна задача за раз, не во время игры.</summary>
    public static void Want(string game)
    {
        if (string.IsNullOrWhiteSpace(game)) return;
        queue.Enqueue(game);
        Kick();
    }

    private static void Kick()
    {
        if (Interlocked.Exchange(ref worker, 1) == 1) return;
        Task.Run(async () =>
        {
            try
            {
                while (queue.TryDequeue(out string g))
                {
                    while (InGameNow()) await Task.Delay(30_000).ConfigureAwait(false);
                    try { Process(g); } catch (Exception ex) { Log.Info("обложка " + g + ": " + ex.Message); }
                }
            }
            finally { Interlocked.Exchange(ref worker, 0); if (!queue.IsEmpty) Kick(); }
        });
    }

    /// <summary>Найти или загрузить обложку (синхронно, в фоновом потоке). true — файл готов.</summary>
    internal static bool Process(string game)
    {
        none.TryRemove(game, out _);
        if (CoverPath(game) != null) { try { Ready?.Invoke(game); } catch { } return true; }   // файл уже лежит (например, положили руками): окно перерисуется
        string hash = HashKey(game);
        // Библиотеки и кэш Steam — только здесь, в фоне: игра из Steam запоминается (название → AppID в ids.txt), чтобы удалённая игра
        // и без сети нашла свою сохранённую обложку, а окно больше не читало acf.
        int? id = SteamAppId(game);
        if (id is int steamId)
        {
            if (MappedId(game) != steamId) Map(hash, steamId);
            string local = OwnFile(steamId.ToString(CultureInfo.InvariantCulture)) ?? SteamCache(steamId);
            if (local != null) { found[game] = local; none.TryRemove(game, out _); try { Ready?.Invoke(game); } catch { } return true; }
        }
        if (!OnlineNow()) return false;
        id ??= MappedId(game);
        string missKey = id?.ToString(CultureInfo.InvariantCulture) ?? hash;
        if (RecentMiss(missKey)) return false;

        if (id == null)
        {
            try { id = Search(game); }
            catch { return false; }
            if (id == null) { Miss(missKey); return false; }
            Map(hash, id.Value);
            missKey = id.Value.ToString(CultureInfo.InvariantCulture);
            if (RecentMiss(missKey)) return false;
        }

        string key = id.Value.ToString(CultureInfo.InvariantCulture);
        (byte[] body, string type) r;
        try { r = Fetch($"https://cdn.cloudflare.steamstatic.com/steam/apps/{key}/header.jpg", "image/jpeg"); }
        catch { return false; }   // сеть недоступна/5xx/таймаут: ничего не помечаем, пробуем при следующем Want
        var (body, type) = r;
        if (!ValidImage(body, type)) { Miss(missKey); return false; }
        string path = Save(key, body);
        if (path == null) return false;
        found[game] = path;
        try { Ready?.Invoke(game); } catch { }
        return true;
    }

    private static int? Search(string game)
    {
        var (body, type) = Fetch("https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(game) + "&cc=us&l=english", "application/json");
        if (body == null || body.Length > MaxBytes || !(type ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
            // Сначала точное совпадение названия («Portal»), потом вхождение («Portal 2» — только если точного нет).
            for (int pass = 0; pass < 2; pass++)
                foreach (var it in items.EnumerateArray())
                    if (it.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int id)
                        && it.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        && (pass == 0 ? Norm(n.GetString()) == Norm(game) : SameGame(n.GetString(), game)))
                        return id;
        }
        catch { }
        return null;
    }

    private static bool ValidImage(byte[] body, string type)
    {
        if (body == null || body.Length < 16 || body.Length > MaxBytes) return false;
        type = (type ?? "").Trim().ToLowerInvariant();
        bool jpg = type.StartsWith("image/jpeg") && body[0] == 0xFF && body[1] == 0xD8;
        bool png = type.StartsWith("image/png") && body[0] == 0x89 && body[1] == 0x50 && body[2] == 0x4E && body[3] == 0x47;
        return jpg || png;
    }

    // ------------------------------------------------------------------ файлы

    private static string Save(string key, byte[] body)
    {
        try
        {
            lock (fileGate)
            {
                string dir = CoversDir();
                Directory.CreateDirectory(dir);
                string ext = body[0] == 0x89 ? ".png" : ".jpg";
                string path = Path.Combine(dir, key + ext), tmp = path + ".tmp";
                File.WriteAllBytes(tmp, body);
                File.Move(tmp, path, true);
                none.Clear();
                var files = new DirectoryInfo(dir).GetFiles().Where(f => f.Extension is ".jpg" or ".png").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
                foreach (var old in files.Skip(MaxFiles)) { try { old.Delete(); } catch { } }
                return path;
            }
        }
        catch (Exception ex) { Log.Info("обложка не сохранена: " + ex.Message); return null; }
    }

    private static bool RecentMiss(string key)
    {
        try
        {
            string f = Path.Combine(CoversDir(), "misses.txt");
            if (!File.Exists(f)) return false;
            foreach (string line in File.ReadAllLines(f))
            {
                var p = line.Split('|');
                if (p.Length == 2 && p[0] == key && DateTime.TryParse(p[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && DateTime.Now - d < RetryAfter) return true;
            }
        }
        catch { }
        return false;
    }

    private static void Miss(string key)
    {
        try
        {
            lock (fileGate)
            {
                Directory.CreateDirectory(CoversDir());
                string f = Path.Combine(CoversDir(), "misses.txt");
                var lines = File.Exists(f) ? File.ReadAllLines(f).Where(l => !l.StartsWith(key + "|")).ToList() : new List<string>();
                lines.Add(key + "|" + DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
                File.WriteAllLines(f, lines.TakeLast(1000));
            }
        }
        catch { }
    }

    private static void Map(string hash, int id)
    {
        try
        {
            lock (fileGate)
            {
                Directory.CreateDirectory(CoversDir());
                string f = Path.Combine(CoversDir(), "ids.txt");
                var lines = File.Exists(f) ? File.ReadAllLines(f).Where(l => !l.StartsWith(hash + "|")).ToList() : new List<string>();
                lines.Add(hash + "|" + id.ToString(CultureInfo.InvariantCulture));
                File.WriteAllLines(f, lines.TakeLast(1000));
            }
        }
        catch { }
    }

    // ------------------------------------------------------------------ сеть

    private static HttpClient client;

    private static (byte[] Body, string Type) RealFetch(string url, string expected)
    {
        try
        {
            var u = new Uri(url);
            if (u.Scheme != "https" || (u.Host != "cdn.cloudflare.steamstatic.com" && u.Host != "store.steampowered.com")) return (null, null);
            client ??= new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8), AutomaticDecompression = DecompressionMethods.All })
            { Timeout = TimeSpan.FromSeconds(8) };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Get, u);
            req.Headers.UserAgent.ParseAdd("PulsePC/" + Installer.Version);
            using var resp = client.Send(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            string type = resp.Content.Headers.ContentType?.MediaType ?? "";
            int code = (int)resp.StatusCode;
            if (code >= 300 && code != 404 && (code < 400 || code >= 500)) throw new HttpRequestException("временная ошибка " + code);   // редирект, 5xx — пробуем позже
            if (resp.StatusCode != HttpStatusCode.OK || !type.Equals(expected, StringComparison.OrdinalIgnoreCase)) return (null, type);
            if (resp.Content.Headers.ContentLength is long len && len > MaxBytes) return (null, type);
            using var s = resp.Content.ReadAsStream(cts.Token);
            var ms = new MemoryStream();
            var buf = new byte[16 * 1024];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > MaxBytes) return (null, type);
            }
            return (ms.ToArray(), type);
        }
        catch (Exception ex) when (ex is not HttpRequestException) { throw new HttpRequestException(ex.Message); }   // таймаут, обрыв: временная ошибка
    }

    // ------------------------------------------------------------------ проверка

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        Check("SameGame: одинаковые названия", SameGame("Deadlock", "Deadlock"));
        Check("SameGame: PUBG с двоеточием и без", SameGame("PUBG: BATTLEGROUNDS", "PUBG BATTLEGROUNDS"));
        Check("SameGame: Rust и Rusty Lake — нет", !SameGame("Rust", "Rusty Lake"));
        Check("SameGame: Dota и Dota 2 Underlords Soundtrack — нет", !SameGame("Dota", "Dota 2 Underlords Soundtrack"));
        Check("SameGame: Minecraft и Minecraft Dungeons — нет", !SameGame("Minecraft", "Minecraft Dungeons") && !SameGame("Minecraft Dungeons", "Minecraft"));
        Check("SameGame: Portal и Portal 2 — нет, DOOM и DOOM Eternal — нет", !SameGame("Portal", "Portal 2") && !SameGame("Doom", "DOOM Eternal"));
        Check("SameGame: Skyrim и Skyrim Special Edition — да (и наоборот)", SameGame("Skyrim", "Skyrim Special Edition") && SameGame("The Elder Scrolls V: Skyrim Special Edition", "The Elder Scrolls V Skyrim"));
        Check("SameGame: только слова издания (GOTY, Enhanced, Definitive, Director's Cut) не мешают",
            SameGame("The Witcher 3 Wild Hunt", "The Witcher 3: Wild Hunt - Game of the Year Edition") && SameGame("Metro Exodus", "Metro Exodus Enhanced Edition")
            && SameGame("Mafia", "Mafia: Definitive Edition") && SameGame("Control", "Control Ultimate Edition") && SameGame("Death Stranding", "Death Stranding Director's Cut"));
        Check("SameGame: слово не из списка изданий — нет", !SameGame("Hades", "Hades II") && !SameGame("Metro Exodus", "Metro Exodus Sam's Story"));
        Check("Norm: знаки и пробелы", Norm("  Hades™:  II ®") == "hades ii");

        string root = Path.Combine(Path.GetTempPath(), "pulsepc-covers-" + Guid.NewGuid().ToString("N")[..8]);
        int ready = 0; Action<string> onReady = _ => ready++;
        var (oData, oLib, oRoot, oOnline, oGames, oInGame, oFetch) = (DataFolder, Libraries, SteamRoot, OnlineNow, Games, InGameNow, Fetch);
        try
        {
            string data = Path.Combine(root, "data"), steam = Path.Combine(root, "Steam");
            Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
            Directory.CreateDirectory(data);
            DataFolder = () => data; Libraries = () => new List<string> { steam }; SteamRoot = () => steam;
            Games = () => new List<GameEntry>(); InGameNow = () => false;
            bool online = true; OnlineNow = () => online;
            int calls = 0; var urls = new List<string>();
            byte[] jpg = new byte[2000]; jpg[0] = 0xFF; jpg[1] = 0xD8; jpg[2] = 0xFF;
            Func<string, string, (byte[], string)> store = (url, exp) =>
            {
                calls++; urls.Add(url);
                if (url.Contains("storesearch"))
                    return (Encoding.UTF8.GetBytes(url.Contains("term=Rust") && !url.Contains("Rusty")
                        ? "{\"items\":[{\"id\":252490,\"name\":\"Rust\"}]}" : "{\"items\":[{\"id\":1,\"name\":\"Rusty Lake\"}]}"), "application/json");
                return (jpg, "image/jpeg");
            };
            Fetch = store;
            string covers = Path.Combine(data, "covers");

            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_1422450.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1422450\"\n\t\"name\"\t\t\"Deadlock\"\n}");
            string cacheFile = Path.Combine(steam, @"appcache\librarycache\1422450\abc\library_header.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile));
            File.WriteAllBytes(cacheFile, jpg);
            // Окно (CoverPath) библиотек и acf не трогает; их читает фоновая Process и сообщает через Ready.
            int libCalls = 0; Ready += onReady;
            Libraries = () => { libCalls++; return new List<string> { steam }; };
            AcfReads = 0;
            Check("CoverPath: Steam-игра без своей обложки — пусто, библиотеки и acf не читаются (счётчик 0)", CoverPath("deadlock") == null && CoverPath("Нет обложки А") == null && AcfReads == 0 && libCalls == 0);
            Check("Steam на ПК: фоновая Process находит кэш Steam без сети и сообщает Ready", Process("Deadlock") && calls == 0 && ready == 1 && AcfReads > 0);
            Check("Steam на ПК: после Process CoverPath указывает на кэш Steam", string.Equals(CoverPath("deadlock"), cacheFile, StringComparison.OrdinalIgnoreCase));
            Check("Steam на ПК: название → AppID записано в ids.txt", File.ReadAllText(Path.Combine(covers, "ids.txt")).Contains(HashKey("Deadlock") + "|1422450"));
            Libraries = () => new List<string> { steam };
            Check("SteamAppId по acf", SteamAppId("Deadlock") == 1422450);

            File.Delete(cacheFile); found.Clear();
            Check("без кэша Steam: CoverPath пуст", CoverPath("Deadlock") == null);
            Check("без кэша Steam: одна загрузка с CDN", Process("Deadlock") && calls == 1 && urls[0].EndsWith("/1422450/header.jpg"));
            Check("без кэша Steam: файл covers\\1422450.jpg", File.Exists(Path.Combine(covers, "1422450.jpg")) && CoverPath("Deadlock") == Path.Combine(covers, "1422450.jpg"));

            calls = 0; urls.Clear();
            Check("не из Steam: поиск находит Rust → 252490", Process("Rust") && File.Exists(Path.Combine(covers, "252490.jpg")) && calls == 2 && urls[0].Contains("storesearch"));
            found.Clear(); Check("не из Steam: CoverPath находит ту же обложку позже", CoverPath("Rust") == Path.Combine(covers, "252490.jpg"));
            calls = 0; Fetch = (u, e) => { calls++; return (Encoding.UTF8.GetBytes("{\"items\":[{\"id\":1,\"name\":\"Rusty Lake\"}]}"), "application/json"); };
            found.Clear();
            File.Delete(Path.Combine(covers, "252490.jpg")); File.Delete(Path.Combine(covers, "ids.txt"));
            calls = 0; Check("поиск вернул Rusty Lake: файла нет", !Process("Rust") && CoverPath("Rust") == null);
            string misses = File.Exists(Path.Combine(covers, "misses.txt")) ? File.ReadAllText(Path.Combine(covers, "misses.txt")) : "";
            Check("misses.txt содержит ключ", misses.StartsWith(HashKey("Rust") + "|"));
            int before = calls;
            Process("Rust");
            Check("повтор в тот же день: сети нет", calls == before);

            Fetch = (u, e) => { calls++; return (Encoding.UTF8.GetBytes("<html>"), "text/html"); };
            Check("text/html: файла нет", !Process("Hades") && !File.Exists(Path.Combine(covers, "Hades.jpg")) && CoverPath("Hades") == null);
            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_5.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"5\"\n\t\"name\"\t\t\"Big\"\n}");
            byte[] big = new byte[3 * 1024 * 1024]; big[0] = 0xFF; big[1] = 0xD8;
            Fetch = (u, e) => { calls++; return (big, "image/jpeg"); };
            Check("3 МБ: файла нет", !Process("Big") && !File.Exists(Path.Combine(covers, "5.jpg")));

            online = false; calls = 0; Fetch = (u, e) => { calls++; return (jpg, "image/jpeg"); };
            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_6.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"6\"\n\t\"name\"\t\t\"Offline\"\n}");
            Check("Online=false: сети нет", !Process("Offline") && calls == 0);
            Check("Online по умолчанию — включено", Online(new AppSettings()));
            online = true;

            for (int i = 0; i < 205; i++)
            {
                string f = Path.Combine(covers, "old" + i + ".jpg");
                File.WriteAllBytes(f, jpg);
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-400 + i));
            }
            Fetch = store;
            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_7.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"7\"\n\t\"name\"\t\t\"Fresh\"\n}");
            bool ok = Process("Fresh");
            var left = Directory.GetFiles(covers, "*.jpg");
            Check("205 файлов: после записи 200, самые старые удалены", ok && left.Length == 200 && File.Exists(Path.Combine(covers, "7.jpg")) && !File.Exists(Path.Combine(covers, "old0.jpg")) && File.Exists(Path.Combine(covers, "old204.jpg")));

            // замечание 2: в выдаче «Portal 2», потом «Portal» → берётся «Portal»
            Fetch = (u, e) => u.Contains("storesearch")
                ? (Encoding.UTF8.GetBytes("{\"items\":[{\"id\":620,\"name\":\"Portal 2\"},{\"id\":400,\"name\":\"Portal\"}]}"), "application/json")
                : (jpg, "image/jpeg");
            Check("Portal не получает Portal 2", Process("Portal") && File.Exists(Path.Combine(covers, "400.jpg")) && !File.Exists(Path.Combine(covers, "620.jpg")));
            // замечание 3: исключение сети — не промах
            string missBefore = File.ReadAllText(Path.Combine(covers, "misses.txt"));
            Fetch = (u, e) => throw new HttpRequestException("нет соединения");
            Check("исключение в Fetch: false и misses.txt без записи", !Process("Ghost Runner") && File.ReadAllText(Path.Combine(covers, "misses.txt")) == missBefore);
            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_9.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"9\"\n\t\"name\"\t\t\"Gone\"\n}");
            Check("исключение на CDN: тоже без записи", !Process("Gone") && File.ReadAllText(Path.Combine(covers, "misses.txt")) == missBefore);
            Fetch = (u, e) => (null, "text/html");
            Check("окончательный ответ (не картинка): промах записан", !Process("Gone") && File.ReadAllText(Path.Combine(covers, "misses.txt")).Contains("9|"));
            // поиск по названию: только то же название или с «изданием» («Skyrim» → «Skyrim Special Edition»), чужое продолжение — нет
            Fetch = (u, e) => u.Contains("storesearch")
                ? (Encoding.UTF8.GetBytes("{\"items\":[{\"id\":489830,\"name\":\"The Elder Scrolls V: Skyrim Special Edition\"}]}"), "application/json")
                : (jpg, "image/jpeg");
            Check("поиск: «Skyrim» находит «…Skyrim Special Edition»", Process("The Elder Scrolls V Skyrim") && File.Exists(Path.Combine(covers, "489830.jpg")));
            Fetch = (u, e) => u.Contains("storesearch")
                ? (Encoding.UTF8.GetBytes("{\"items\":[{\"id\":1672970,\"name\":\"Minecraft Dungeons\"}]}"), "application/json")
                : (jpg, "image/jpeg");
            Check("поиск: «Minecraft» не получает «Minecraft Dungeons» (промах записан, файла нет)", !Process("Minecraft") && !File.Exists(Path.Combine(covers, "1672970.jpg")) && CoverPath("Minecraft") == null
                && File.ReadAllText(Path.Combine(covers, "misses.txt")).Contains(HashKey("Minecraft") + "|"));

            // I2: сохранённая обложка Steam-игры находится без Steam и без библиотек (по ids.txt), CoverPath их не читает
            Fetch = store;
            File.WriteAllText(Path.Combine(steam, @"steamapps\appmanifest_11.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"11\"\n\t\"name\"\t\t\"Hollow\"\n}");
            Check("Steam-игра: Process загружает и записывает название → AppID в ids.txt",
                Process("Hollow") && File.Exists(Path.Combine(covers, "11.jpg")) && File.ReadAllText(Path.Combine(covers, "ids.txt")).Contains(HashKey("Hollow") + "|11"));
            Libraries = () => { libCalls++; return new List<string>(); }; SteamRoot = () => null; found.Clear(); none.Clear(); libCalls = 0; AcfReads = 0;
            Check("игра удалена, Steam убран, сети нет: CoverPath находит сохранённый covers\\11.jpg по ids.txt, ничего не читая в Steam",
                CoverPath("Hollow") == Path.Combine(covers, "11.jpg") && AcfReads == 0 && libCalls == 0);
            online = false; Fetch = (u, e) => throw new InvalidOperationException("сеть не нужна");
            Check("то же без сети: Process сразу «готово»", Process("Hollow"));
            Check("без Steam и сети: CoverPath не падает", CoverPath("Нет такой игры") == null && CoverPath(null) == null && AcfReads == 0 && libCalls == 0);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            (DataFolder, Libraries, SteamRoot, OnlineNow, Games, InGameNow, Fetch) = (oData, oLib, oRoot, oOnline, oGames, oInGame, oFetch);
            Ready -= onReady;
            found.Clear();
            try { Directory.Delete(root, true); } catch { }
        }
        return (fails.Count == 0 ? "OK обложки игр" : "FAIL " + string.Join("; ", fails)) + "\n" + sb;
    }
}
