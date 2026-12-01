using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PulsePC.Services;

/// <summary>
/// Файлы страницы панели на телефоне (план 2): Web\panel\* встроены в программу (EmbeddedResource «panel.…») и отдаются
/// сервером с того же адреса. /{ключ}/ и /{ключ}/r — index.html, /{ключ}/p/&lt;файл&gt; — остальные файлы,
/// /{ключ}/editor/ — editor/index.html (редактор раскладок на ПК, PanelEditor), /{ключ}/editor/&lt;файл&gt; — editor/&lt;файл&gt;.
///  • Отдаётся только то, что встроено при сборке: имя ищется в готовом словаре, путь никогда не превращается в имя файла.
///  • У каждого ответа — CSP страницы, ETag (SHA-256 содержимого) и Cache-Control: no-cache: телефон хранит файлы,
///    но каждый раз сверяет ETag; If-None-Match с тем же ETag — 304 без тела.
///  • Web\panel\test\* в программу не встраиваются. Их отдаёт только проверочный сервер (--panel-probe-server, PULSEPC_PROBE=1)
///    с диска — из папки TestRoot (Web\panel\test рабочей копии); в программе TestRoot всегда null.
/// </summary>
public static class PanelWeb
{
    private const string ResourcePrefix = "panel.";
    private const int MaxTestFileBytes = 2 * 1024 * 1024;

    /// <summary>Типы файлов, которые страница может получить. Файл другого типа не отдаётся, даже если встроен.</summary>
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".woff2"] = "font/woff2",
    };

    /// <summary>Имя файла после /p/: одна папка не глубже (fonts/…), знаки — латиница, цифры, «.», «_», «-», начало — буква или цифра.</summary>
    private static readonly Regex NameRx = new(@"^([A-Za-z0-9][A-Za-z0-9._-]{0,63}/)?[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex TestNameRx = new(@"^test/[A-Za-z0-9][A-Za-z0-9_-]{0,63}\.(html|js|css|json)$", RegexOptions.CultureInvariant);
    /// <summary>Host для connect-src: имя или IP с портом. Иначе — только 'self' (через Host в заголовок нельзя дописать свои правила).</summary>
    private static readonly Regex HostRx = new(@"^([A-Za-z0-9-]{1,63}(\.[A-Za-z0-9-]{1,63}){0,8}|\[[0-9A-Fa-f:.]{2,45}\])(:[0-9]{1,5})?$", RegexOptions.CultureInvariant);

    internal sealed record WebFile(byte[] Body, string Type, string ETag);
    /// <summary>Ответ сервера: код, тип, тело и дополнительные заголовки (CSP, ETag, Cache-Control).</summary>
    internal sealed record Reply(int Code, string Type, byte[] Body, string Headers);

    private static Dictionary<string, WebFile> files;
    private static readonly object Gate = new();

    /// <summary>Папка Web\panel\test для проверочного сервера; null — тестовые страницы не отдаются (так в программе всегда).</summary>
    internal static volatile string TestRoot;

    /// <summary>
    /// Действия тестовых страниц за «компьютер» (одобрить сопряжение, выключить управление, оборвать связь):
    /// /{ключ}/p/test/do/&lt;действие&gt; → JSON. Задаёт только проверочный сервер (вместе с TestRoot); в программе null.
    /// null из действия — неизвестное действие (404).
    /// </summary>
    internal static volatile Func<string, object> ProbeAction;
    private static readonly Regex ProbeRx = new(@"^test/do/([a-z0-9-]{1,32})$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Имя встроенного файла по адресу после ключа «editor/…»: «editor/» — editor/index.html, «editor/&lt;файл&gt;» — он сам,
    /// «editor/p/&lt;файл&gt;» — общий файл страницы телефона (tiles.js, плитки, шрифты): редактор берёт их по своему адресу,
    /// чтобы 127.0.0.1 не попадал в счётчик телефонов сервера. Глубже одной папки и чужие знаки отсекает NameRx в Get.
    /// </summary>
    internal static string EditorFile(string sub) => sub == "editor/" ? "editor/index.html" : sub.StartsWith("editor/p/", StringComparison.Ordinal) ? sub[9..] : sub;

    /// <summary>
    /// CSP страницы (общие ограничения плана 2). WebSocket своего адреса — явно: старые Safari не считали ws: частью 'self'.
    /// Страница, пришедшая по TLS (PanelTls), подключается по wss.
    /// </summary>
    public static string Csp(string host, bool tls = false)
    {
        string connect = host != null && HostRx.IsMatch(host) ? "connect-src 'self' " + (tls ? "wss://" : "ws://") + host : "connect-src 'self'";
        return "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' data: blob:; " + connect
               + "; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'self'";
    }

    /// <summary>Встроенные файлы страницы: имя («index.html», «fonts/geologica-latin.woff2») → содержимое, тип, ETag.</summary>
    internal static IReadOnlyDictionary<string, WebFile> Files()
    {
        lock (Gate)
        {
            if (files != null) return files;
            var map = new Dictionary<string, WebFile>(StringComparer.Ordinal);
            var asm = typeof(PanelWeb).Assembly;
            foreach (var res in asm.GetManifestResourceNames())
            {
                if (!res.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
                string name = res[ResourcePrefix.Length..].Replace('\\', '/');
                if (!NameRx.IsMatch(name) || name.StartsWith("test/", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Types.TryGetValue(Path.GetExtension(name), out var type)) continue;
                using var s = asm.GetManifestResourceStream(res);
                if (s == null) continue;
                using var m = new MemoryStream();
                s.CopyTo(m);
                map[name] = Make(m.ToArray(), type);
            }
            return files = map;
        }
    }

    private static WebFile Make(byte[] body, string type) => new(body, type, "\"" + Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant() + "\"");

    /// <summary>
    /// Ответ на /{ключ}/ и /{ключ}/r (name = null — index.html) и на /{ключ}/p/&lt;name&gt;. null — такого файла нет (сервер ответит 404).
    /// ifNoneMatch — заголовок If-None-Match, host — заголовок Host (для CSP), readOnly — метод GET/HEAD (действия проверочного сервера на POST и прочее не выполняются).
    /// </summary>
    internal static Reply Get(string name, string ifNoneMatch, string host, bool readOnly = true, bool tls = false)
    {
        name ??= "index.html";
        if (TestRoot != null && readOnly && ProbeAction is { } act && ProbeRx.Match(name) is { Success: true } pm)
        {
            object r;
            try { r = act(pm.Groups[1].Value); } catch (Exception ex) { r = new { error = ex.Message }; }
            return r == null ? null : new Reply(200, "application/json; charset=utf-8", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(r),
                                                "Content-Security-Policy: " + Csp(host, tls) + "\r\nCache-Control: no-store\r\n");
        }
        WebFile f = null;
        bool test = TestNameRx.IsMatch(name);
        if (test) f = TestFile(name);
        else if (NameRx.IsMatch(name)) Files().TryGetValue(name, out f);
        if (f == null) return null;
        // Тестовая страница открывает настоящую во фрейме своего же адреса, редактор — вид телефона (editor/phone.html):
        // им (и только им) — frame-src 'self'.
        string headers = "Content-Security-Policy: " + Csp(host, tls) + (test || name == "editor/index.html" ? "; frame-src 'self'" : "") + "\r\nETag: " + f.ETag + "\r\nCache-Control: no-cache\r\n";
        if (Matches(ifNoneMatch, f.ETag)) return new Reply(304, f.Type, Array.Empty<byte>(), headers);
        return new Reply(200, f.Type, f.Body, headers);
    }

    /// <summary>If-None-Match: один ETag, список через запятую или «*»; слабые (W/) сравниваются так же.</summary>
    private static bool Matches(string ifNoneMatch, string etag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatch)) return false;
        foreach (var raw in ifNoneMatch.Split(','))
        {
            string t = raw.Trim();
            if (t == "*") return true;
            if (t.StartsWith("W/", StringComparison.Ordinal)) t = t[2..];
            if (t == etag) return true;
        }
        return false;
    }

    /// <summary>Тестовая страница с диска (только проверочный сервер): файл прямо в TestRoot, без подпапок, не больше 2 МБ.</summary>
    private static WebFile TestFile(string name)
    {
        string root = TestRoot;
        if (root == null) return null;
        try
        {
            string full = Path.GetFullPath(Path.Combine(root, name["test/".Length..]));
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(root).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return null;
            var info = new FileInfo(full);
            if (!info.Exists || info.Length > MaxTestFileBytes) return null;
            return Types.TryGetValue(info.Extension, out var type) ? Make(File.ReadAllBytes(full), type) : null;
        }
        catch { return null; }
    }

    // ───────────── Тестовые источники для проверочного сервера ─────────────

    /// <summary>Выдуманный список программ (настоящий компьютер не читается): игры, ярлыки «Пуска», приложения Магазина.</summary>
    internal static AppCatalog.Sources SampleApps() => new()
    {
        AppsFolder = () => new List<AppCatalog.ShellApp>
        {
            new("Калькулятор", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ""),
            new("Discord", "com.squirrel.Discord.Discord", @"C:\Test\Discord\Update.exe"),
        },
        StartMenu = () => new List<AppCatalog.StartLink>
        {
            new(@"C:\Test\Start\OBS Studio.lnk", @"C:\Test\OBS\obs64.exe", ""),
            new(@"C:\Test\Start\Telegram.lnk", @"C:\Test\Telegram\Telegram.exe", ""),
        },
        Games = () => new List<GameEntry> { new() { Title = "PUBG", Target = "steam://rungameid/578080" }, new() { Title = "Deadlock", Target = "steam://rungameid/1422450" } },
        Installed = () => new List<InstalledProgram>(),
        Windows = () => new List<AppCatalog.OpenWindow>(),
        Exists = p => p != null && p.StartsWith(@"C:\Test\", StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>
    /// Поток звука на заглушке (TestAudioBackend): два вывода и два микрофона, программ нет (more может добавить сеансы
    /// и уровень — проба страницы). Настоящий звук не трогается.
    /// </summary>
    internal static AudioEngine SampleAudio(Action<TestAudioBackend> more = null)
    {
        var b = new TestAudioBackend();
        b.AddDevice("o1", "Динамики", false); b.AddDevice("o2", "Наушники", false);
        b.AddDevice("m1", "Веб-камера", true); b.AddDevice("m2", "Гарнитура", true);
        b.OutDefault = "o1"; b.MicConsole = "m1"; b.MicComms = "m2";
        more?.Invoke(b);
        return new AudioEngine(b, PanelHub.Watched, PanelHub.Publish, PanelHub.PublishJson);
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Отдельный сервер на 127.0.0.1 со своим ключом, телефоны и раскладки — во временной папке, список программ и звук —
    /// тестовые (SampleApps, SampleAudio). Настройки, настоящие телефоны, программы и звук не трогаются.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-web-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = PanelLayouts.AppExists;
        var keepRoot = TestRoot;
        IDisposable server = null;
        var pairs = new List<string>();
        int appsBefore = AppCatalog.All().Count;
        bool audioBefore = AudioWorker.Running;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PanelLayouts.AppExists = _ => true;
            RemoteActions.DryRun = new List<string>();
            TestRoot = null;

            string token = PanelSocket.TestPhone("Телефон Web");
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "Телефон Web").Id, (int)(PanelRight.Buttons | PanelRight.Sound));

            const string key = "webtestkey23";
            server = PhoneServer.TestServer(key, out int port, SampleApps(), SampleAudio());
            Check("сервер поднялся", server != null);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            string hostHdr = "127.0.0.1:" + port;
            string Ask(string method, string path, string extra = "", string body = null)
            {
                byte[] b = body == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
                string head = $"{method} {path} HTTP/1.1\r\nHost: {hostHdr}\r\n{extra}" + (body != null ? $"Content-Type: application/json\r\nContent-Length: {b.Length}\r\n" : "") + "\r\n";
                return PanelSocket.Raw(port, Encoding.ASCII.GetBytes(head).Concat(b).ToArray(), 3000);
            }
            static string H(string response, string name)
            {
                int end = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                foreach (var line in (end < 0 ? response : response[..end]).Split("\r\n"))
                    if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return line[(name.Length + 1)..].Trim();
                return null;
            }
            static int Code(string r) => PanelSocket.Code(r);
            static string Body(string r) => PanelSocket.Tail(r);
            string csp = $"default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' data: blob:; connect-src 'self' ws://{hostHdr}; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'self'";

            // ── Страница и файлы ──
            string page = Ask("GET", $"/{key}/");
            string etag = H(page, "ETag");
            Check("страница /{ключ}/ — index.html с CSP, ETag и no-cache",
                Code(page) == 200 && H(page, "Content-Type") == "text/html; charset=utf-8" && H(page, "Content-Security-Policy") == csp
                && etag is { Length: 66 } && H(page, "Cache-Control") == "no-cache" && Body(page).StartsWith("<!doctype html>", StringComparison.OrdinalIgnoreCase),
                $"{Code(page)} CSP «{H(page, "Content-Security-Policy")}» ETag {etag} Cache {H(page, "Cache-Control")}");
            Check("страница подключает стили и скрипты файлами, встроенных скриптов и стилей нет",
                Body(page).Contains("href=\"p/panel.css\"") && Body(page).Contains("src=\"p/link.js\"") && Body(page).Contains("src=\"p/app.js\"")
                && !Body(page).Contains("<style") && !Regex.IsMatch(Body(page), @"<script(?![^>]*\bsrc=)") && !Body(page).Contains("http"));
            string r = Ask("GET", $"/{key}/r");
            Check("/{ключ}/r (приложение Android) — та же страница", Code(r) == 200 && H(r, "ETag") == etag && Body(r) == Body(page));
            string bare = Ask("GET", $"/{key}");
            Check("/{ключ} без косой черты — переход на /{ключ}/ (иначе p/… не найдутся)", Code(bare) == 301 && H(bare, "Location") == $"/{key}/", $"{Code(bare)} {H(bare, "Location")}");
            string again = Ask("GET", $"/{key}/", $"If-None-Match: {etag}\r\n");
            Check("If-None-Match с тем же ETag — 304 без тела", Code(again) == 304 && Body(again).Length == 0 && H(again, "ETag") == etag, $"{Code(again)}");
            Check("If-None-Match с чужим ETag — 200", Code(Ask("GET", $"/{key}/", "If-None-Match: \"abc\"\r\n")) == 200);
            string headPage = Ask("HEAD", $"/{key}/");
            Check("HEAD страницы — заголовки без тела", Code(headPage) == 200 && Body(headPage).Length == 0 && H(headPage, "ETag") == etag);

            string font = Ask("GET", $"/{key}/p/fonts/geologica-latin.woff2");
            Files().TryGetValue("fonts/geologica-latin.woff2", out var fontFile);
            Check("шрифт — font/woff2 с CSP и ETag по SHA-256",
                Code(font) == 200 && H(font, "Content-Type") == "font/woff2" && H(font, "Content-Security-Policy") == csp && fontFile != null
                && H(font, "ETag") == "\"" + Convert.ToHexString(SHA256.HashData(fontFile.Body)).ToLowerInvariant() + "\"" && H(font, "Cache-Control") == "no-cache"
                && H(font, "Content-Length") == fontFile.Body.Length.ToString(),
                $"{Code(font)} {H(font, "Content-Type")} {H(font, "ETag")}");
            string font304 = Ask("GET", $"/{key}/p/fonts/geologica-latin.woff2", $"If-None-Match: {H(font, "ETag")}\r\n");
            Check("шрифт с If-None-Match — 304", Code(font304) == 304 && Body(font304).Length == 0);
            Check("плитки показателей (tiles/metrics.js) встроены и отдаются; своих папок глубже одной по-прежнему нет", Files().ContainsKey("tiles/metrics.js") && Code(Ask("GET", $"/{key}/p/tiles/metrics.js")) == 200 && Files().Keys.All(k => k.Count(ch => ch == '/') <= 1));
            Check("кириллица шрифта и лицензия встроены", Files().ContainsKey("fonts/geologica-cyrillic.woff2") && Files().ContainsKey("fonts/Geologica-OFL.txt"));
            Check("тестовые страницы в программу не встроены", !Files().Keys.Any(k => k.StartsWith("test/", StringComparison.OrdinalIgnoreCase)), string.Join(", ", Files().Keys));

            var bad = new[] { "nope.js", "fonts/nope.woff2", "../index.html", "fonts/../index.html", "..%2findex.html", "fonts%2fgeologica-latin.woff2", "a/b/c.js", ".hidden", "test/x.html" };
            var badCodes = bad.Select(x => (x, Code(Ask("GET", $"/{key}/p/{x}")))).ToList();
            Check("чужое имя файла, путь и тестовая страница вне проверочного режима — 404", badCodes.All(x => x.Item2 == 404), string.Join(", ", badCodes.Select(x => $"{x.x}→{x.Item2}")));
            Check("файлы по чужому ключу — 404", Code(Ask("GET", "/abcdefghjkmn/p/fonts/geologica-latin.woff2")) == 404 && Code(Ask("GET", "/abcdefghjkmn/r")) == 404);

            // Тестовые страницы — только когда задан TestRoot (проверочный сервер), только файлы прямо в нём.
            string testDir = Path.Combine(dir, "webtest");
            Directory.CreateDirectory(testDir);
            File.WriteAllText(Path.Combine(testDir, "link-test.html"), "<!doctype html><title>t</title>");
            File.WriteAllText(Path.Combine(dir, "secret.json"), "{}");
            TestRoot = testDir;
            string tp = Ask("GET", $"/{key}/p/test/link-test.html");
            // Тестовая страница открывает настоящую во фрейме: ей одной добавлен frame-src 'self'.
            Check("проверочный режим: тестовая страница с диска, с CSP и frame-src 'self'",
                Code(tp) == 200 && H(tp, "Content-Security-Policy") == csp + "; frame-src 'self'" && Body(tp).StartsWith("<!doctype html>"), $"{Code(tp)} {H(tp, "Content-Security-Policy")}");
            Check("проверочный режим: выше папки test и неизвестный тип — 404",
                Code(Ask("GET", $"/{key}/p/test/..%2fsecret.json")) == 404 && Code(Ask("GET", $"/{key}/p/test/../secret.json")) == 404
                && Code(Ask("GET", $"/{key}/p/test/nope.html")) == 404);
            // Действия «компьютера» для тестовых страниц (test/do/…) — только с ProbeAction (его задаёт лишь проверочный сервер).
            Check("действие тестовой страницы без ProbeAction — 404", Code(Ask("GET", $"/{key}/p/test/do/approve")) == 404);
            var keepAction = ProbeAction;
            ProbeAction = a => a == "ping" ? new { pong = true } : null;
            try
            {
                string pong = Ask("GET", $"/{key}/p/test/do/ping");
                Check("действие тестовой страницы с ProbeAction — JSON; неизвестное и чужие знаки — 404",
                    Code(pong) == 200 && Body(pong) == "{\"pong\":true}" && Code(Ask("GET", $"/{key}/p/test/do/nope")) == 404
                    && Code(Ask("GET", $"/{key}/p/test/do/PING")) == 404 && Code(Ask("GET", $"/{key}/p/test/do/a/b")) == 404, $"{Code(pong)} {Body(pong)}");
            }
            finally { ProbeAction = keepAction; }
            TestRoot = null;
            ProbeAction = a => new { pong = true };
            try { Check("действие тестовой страницы без TestRoot (в программе) — 404", Code(Ask("GET", $"/{key}/p/test/do/ping")) == 404); }
            finally { ProbeAction = keepAction; }

            // ── Старый пульт убран: b, a, apps, mix — 404 и GET, и POST (даже с верным ключом телефона) ──
            var old = new List<string>();
            foreach (var sub in new[] { "b", "a", "apps", "mix" })
            {
                old.Add($"GET {sub}→{Code(Ask("GET", $"/{key}/{sub}", $"X-Pulse-Token: {token}\r\n"))}");
                old.Add($"POST {sub}→{Code(Ask("POST", $"/{key}/{sub}", $"X-Pulse-Token: {token}\r\n", "{\"set\":\"none\",\"button\":\"pre\"}"))}");
            }
            Check("старые адреса b/a/apps/mix — 404", old.All(x => x.EndsWith("→404")), string.Join(", ", old));
            Check("ничего не выполнено", RemoteActions.DryRun.Count == 0, string.Join(",", RemoteActions.DryRun));

            // ── Сопряжение: POST pair отдаёт и код из 4 цифр, тот же — в запросе «Разрешить» на компьютере ──
            var codes = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                string pr = Ask("POST", $"/{key}/pair", "", JsonSerializer.Serialize(new { name = "Pixel " + i, kind = "browser" }));
                string id = "", code = "";
                try { using var d = JsonDocument.Parse(Body(pr)); id = d.RootElement.GetProperty("id").GetString(); code = d.RootElement.GetProperty("code").GetString(); } catch { }
                pairs.Add(id);
                var pending = Remote.Pending().FirstOrDefault(p => p.Id == id);
                Check($"POST pair №{i + 1}: id и код из 4 цифр, тот же код в Remote.Pending()",
                    Code(pr) == 200 && Regex.IsMatch(code, "^[0-9]{4}$") && pending?.Code == code, Body(pr));
                codes.Add(code);
            }
            Check("коды ждущих запросов не повторяются", codes.Distinct().Count() == codes.Count, string.Join(",", codes));
            string ps = Ask("GET", $"/{key}/pair/{pairs[0]}");
            Check("GET pair/<id> — ждёт", Code(ps) == 200 && Body(ps).Contains("\"state\":\"wait\""), Body(ps));

            // ── Гость: hello без ключа ──
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://{hostHdr}";
            Task.Run(async () =>
            {
                static string S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                static bool IsState(JsonElement e) => S(e, "t") == "state";
                static bool Patch(JsonElement e, string topic) => S(e, "t") == "patch" && S(e, "topic") == topic;
                static string Short(JsonElement? e) { string s = e?.GetRawText() ?? "нет ответа"; return s.Length > 300 ? s[..300] : s; }

                var g = await PanelHub.TestClient.Hello(uri, origin, new { t = "hello", caps = new { v = 1 } });
                var st = await g.Wait(IsState, 3000);
                bool stOk = false;
                try
                {
                    var s = st.Value;
                    stOk = s.GetProperty("guest").GetBoolean() && s.GetProperty("rights").GetInt32() == 0 && s.GetProperty("layout").ValueKind == JsonValueKind.Null
                           && s.GetProperty("lang").GetString() == L.Code;
                }
                catch { }
                Check("гость: state{guest:true, rights:0, layout:null, lang}", stOk, Short(st));

                await g.Say(new { t = "sub", topics = new[] { "pc", "audio", "layout", "level:mic", "rights" } });
                var pc = await g.Wait(e => Patch(e, "pc"), 3000);
                await Task.Delay(400);
                Check("гость: patch pc приходит, audio/layout/level — нет",
                    pc != null && g.All(e => S(e, "t") == "patch" && S(e, "topic") != "pc").Count == 0,
                    $"pc: {pc != null}, прочие: {string.Join(",", g.All(e => S(e, "t") == "patch").Select(e => S(e, "topic")).Distinct())}");

                await g.Say(new { t = "cmd", id = 1, op = "press", args = new { tile = "pre" } });
                await g.Say(new { t = "cmd", id = 2, op = "apps", args = new { } });
                await g.Say(new { t = "set", ch = "out", v = 0.1, seq = 1 });
                var a1 = await g.Wait(e => S(e, "t") == "ack" && e.TryGetProperty("id", out var i) && i.GetInt32() == 1, 3000);
                var a2 = await g.Wait(e => S(e, "t") == "ack" && e.TryGetProperty("id", out var i) && i.GetInt32() == 2, 3000);
                var sa = await g.Wait(e => S(e, "t") == "setack", 3000);
                string need = L.T("Нужно разрешение на компьютере");
                Check("гость не может press и прочие команды: ack ok:false «Нужно разрешение на компьютере»",
                    a1 is { } x1 && !x1.GetProperty("ok").GetBoolean() && S(x1, "error") == need && a2 is { } x2 && !x2.GetProperty("ok").GetBoolean() && S(x2, "error") == need
                    && RemoteActions.DryRun.Count == 0, Short(a1) + " | " + Short(a2));
                Check("гость не двигает ползунки: setack с ошибкой", sa is { } y && S(y, "error") == need, Short(sa));

                // Неверный ключ — по-прежнему 4401 (страница забудет ключ и войдёт гостем).
                var wrong = await PanelSocket.TestLogin(uri, origin, "x");
                await PanelSocket.TestHear(wrong, 3000);
                Check("неверный ключ — 4401, а не гость", wrong.CloseStatus == (WebSocketCloseStatus)PanelSocket.CloseNoLogin, $"{wrong.CloseStatus}");
                wrong.Dispose();

                // Телефон с ключом видит то, на что у него права; его state — guest:false.
                var dev = await PanelHub.TestClient.Login(uri, origin, token);
                var dst = await dev.Wait(IsState, 3000);
                bool devOk = false;
                try { devOk = !dst.Value.GetProperty("guest").GetBoolean() && dst.Value.GetProperty("layout").ValueKind == JsonValueKind.Object && dst.Value.GetProperty("lang").GetString() == L.Code; } catch { }
                Check("телефон с ключом: state guest:false с раскладкой", devOk, Short(dst));

                // Тестовый сервер: список программ из тестовых источников, звук — тестовый движок.
                await dev.Say(new { t = "cmd", id = 5, op = "apps", args = new { } });
                var apps = await dev.Wait(e => S(e, "t") == "ack" && e.TryGetProperty("id", out var i) && i.GetInt32() == 5, 5000);
                int count = 0;
                try { count = apps.Value.GetProperty("value").GetProperty("items").GetArrayLength(); } catch { }
                Check("тестовый сервер: apps — непустой список из тестовых источников",
                    count > 0 && apps.Value.GetRawText().Contains("PUBG") && apps.Value.GetRawText().Contains("Telegram"), Short(apps));
                await dev.Say(new { t = "sub", topics = new[] { "audio" } });
                var audio = await dev.Wait(e => Patch(e, "audio"), 3000);
                Check("тестовый сервер: тема audio — тестовые устройства", audio != null && audio.Value.GetRawText().Contains("Динамики") && audio.Value.GetRawText().Contains("Гарнитура"), Short(audio));
                Check("гость тему audio так и не получил", g.All(e => Patch(e, "audio")).Count == 0);

                // Управление выключили: телефон с ключом закрывается 4403, гость остаётся и получает показатели.
                Remote.TestEnable(false);
                try
                {
                    bool devClosed = await dev.WaitClosed(3000);
                    int before = g.All(e => Patch(e, "pc")).Count;
                    await Task.Delay(1500);
                    Check("управление выключено: телефон с ключом — 4403, гость остаётся на связи и получает pc",
                        devClosed && dev.Ws.CloseStatus == (WebSocketCloseStatus)PanelSocket.CloseOff && !g.Closed && g.All(e => Patch(e, "pc")).Count > before,
                        $"телефон: {dev.Ws.CloseStatus}, гость закрыт: {g.Closed}, pc {before}→{g.All(e => Patch(e, "pc")).Count}");

                    var g2 = await PanelHub.TestClient.Hello(uri, origin, new { t = "hello" });
                    var st2 = await g2.Wait(IsState, 3000);
                    await g2.Say(new { t = "sub", topics = new[] { "pc" } });
                    var pc2 = await g2.Wait(e => Patch(e, "pc"), 3000);
                    Check("гость пускается и при выключенном управлении", st2 != null && st2.Value.GetProperty("guest").GetBoolean() && pc2 != null, Short(st2));

                    // Третий гость с того же адреса закрывает самого старого (4409), второй живёт.
                    var g3 = await PanelHub.TestClient.Hello(uri, origin, new { t = "hello", token = "" });
                    var st3 = await g3.Wait(IsState, 3000);
                    bool firstClosed = await g.WaitClosed(3000);
                    await Task.Delay(200);
                    Check("гостей с одного адреса — не больше двух: третий закрывает самого старого (4409)",
                        st3 != null && firstClosed && g.Ws.CloseStatus == (WebSocketCloseStatus)PanelSocket.CloseReplaced && !g2.Closed,
                        $"третий вошёл: {st3 != null}, первый: {g.Ws.CloseStatus}, второй закрыт: {g2.Closed}");
                    foreach (var c in new[] { g, g2, g3, dev }) c.Drop();
                }
                finally { Remote.TestEnable(true); }
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            try { server?.Dispose(); } catch { }
            foreach (var id in pairs) if (!string.IsNullOrEmpty(id)) Remote.Reject(id);
            TestRoot = keepRoot;
            RemoteActions.DryRun = null;
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.AppExists = keepApps; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        Check("после остановки тестового сервера список программ и звук — прежние", AppCatalog.All().Count == appsBefore && AudioWorker.Running == audioBefore,
            $"программ {appsBefore}→{AppCatalog.All().Count}, звук {audioBefore}→{AudioWorker.Running}");
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
