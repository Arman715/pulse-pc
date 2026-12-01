using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Редактор раскладок на ПК (план 3): страница Web\panel\editor\ в разделе «Телефон» программы (WebView2) или в браузере
/// этого же компьютера. Подключается к тому же /{ключ панели}/ws, что и телефон, но входит не ключом телефона, а ключом
/// редактора — случайным на каждый запуск программы, и только с этого компьютера (loopback).
///
/// Договор с страницей (задача 2):
///  • Адрес — Url(): http://127.0.0.1:&lt;порт&gt;/&lt;ключ панели&gt;/editor/#e=&lt;ключ редактора&gt;. Ключ — во фрагменте (#):
///    браузер не шлёт его серверу и не пишет в журналы; страница берёт его из location.hash.
///  • Файлы: /{ключ}/editor/ — editor/index.html, /{ключ}/editor/&lt;файл&gt; — Web\panel\editor\&lt;файл&gt; (без подпапок);
///    общие файлы страницы телефона (tiles.js, grid.js, плитки, шрифты) — как у неё, /{ключ}/p/&lt;файл&gt;.
///  • Вход: первым сообщением {"t":"hello","editor":"&lt;ключ&gt;"}. Не с loopback, неверный ключ, ключ не строкой — закрытие 4401.
///    Управление с телефона выключено — редактор всё равно входит (раскладку готовят и до включения).
///    Соединений редактора — не больше двух (окно программы и вкладка браузера); третье закрывает самое старое (4409).
///  • Ответ на вход: {"t":"state","editor":true,"guest":false,"rights":0,"layout":null,"devices":[…],"data":{},"seq":0,"lang","host"}.
///    devices — [{id, name, kind, rights, lastSeen}], rights — число PanelRight.
///  • Подписка {"t":"sub","topics":["layout:&lt;телефон&gt;"]} — только темы layout:*; на новую тему сразу приходит
///    {"t":"patch","topic":"layout:&lt;телефон&gt;","data":&lt;раскладка&gt;}, дальше — после каждой правки (своей, с телефона, другого редактора).
///  • Список телефонов изменился (новый, удалён, переименован, права) — {"t":"patch","topic":"devices","data":[…]} без подписки.
///  • Команды {"t":"cmd","id":n,"op":…,"args":{…}} → {"t":"ack","id":n,"ok":…,"value"|"error"}:
///      layout.op {device, rev, op} — правка раскладки любого телефона (как layout.op телефона: value {rev}; отказ "stale" —
///        в value текущая раскладка и ошибки плиток); не чаще 10 в секунду на все редакторы;
///      devices {} — список телефонов (как в state);
///      rights.set {device, rights} — права телефона; подключённый телефон сразу получает patch «rights»;
///      apps {q, group, skip} — программы для кнопки, как у телефона (первая страница без поиска пересобирает каталог, если он устарел).
///  • Нельзя: press, ползунки set (setack с ошибкой), звук audio.* и любые другие команды телефона; apps.add {path} — тоже:
///    путь к своей программе выбирается только в окне программы (диалог WPF → AppCatalog.AddCustom).
/// </summary>
public static class PanelEditor
{
    /// <summary>Ключ редактора на этот запуск: 32 случайных байта, 64 шестнадцатеричных знака. На диск не пишется.</summary>
    private static readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Что может редактор (остальное — отказ без выполнения).</summary>
    private static readonly HashSet<string> Ops = new(StringComparer.Ordinal) { "layout.op", "devices", "rights.set", "apps" };

    /// <summary>Все известные права: rights.set с другими битами — отказ.</summary>
    private const int AllRights = (int)(PanelRight.Buttons | PanelRight.Sound | PanelRight.Media | PanelRight.Obs | PanelRight.Input
                                        | PanelRight.Tasks | PanelRight.Files | PanelRight.Clipboard);

    public static string Token() => token;

    /// <summary>Адрес редактора для WebView2 или браузера; null — сервер панели не работает.</summary>
    public static string Url()
    {
        var (port, key) = PhoneServer.Endpoint();
        return port > 0 && !string.IsNullOrEmpty(key) ? Url(port, key) : null;
    }

    /// <summary>Адрес для WebView2: без ключа (он не попадает ни в адрес, ни в папку данных, ни в историю) — ключ страница получает по мосту.</summary>
    public static string UrlNoKey()
    {
        var (port, key) = PhoneServer.Endpoint();
        return port > 0 && !string.IsNullOrEmpty(key) ? $"http://127.0.0.1:{port}/{key}/editor/" : null;
    }

    internal static string Url(int port, string key) => $"http://127.0.0.1:{port}/{key}/editor/#e={token}";

    /// <summary>Вход редактора: соединение с этого компьютера и ключ этого запуска (сравнение за постоянное время).</summary>
    internal static bool Accept(string key, bool loopback)
    {
        if (!loopback || string.IsNullOrEmpty(key)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(token));
    }

    internal static bool Allows(string op) => op != null && Ops.Contains(op);

    /// <summary>Отказ на команду, которой у редактора нет.</summary>
    internal static string Refusal(string op) => op == "apps.add" ? L.T("Свою программу добавляют в окне программы.") : L.T("Редактор раскладки этого не делает.");

    /// <summary>Телефоны для редактора: номер, имя, вид, права числом, когда был на связи.</summary>
    internal static object Devices() =>
        Remote.Devices().Select(d => new { id = d.Id, name = d.Name, kind = d.Kind, rights = (int)PanelRights.Of(d), lastSeen = d.LastSeen }).ToList();

    internal static bool Known(string deviceId) => !string.IsNullOrEmpty(deviceId) && Remote.Devices().Any(d => d.Id == deviceId);

    /// <summary>Команда редактора (op уже проверен Allows). PanelError — ack ok:false с текстом.</summary>
    internal static object Run(string op, JsonElement a)
    {
        switch (op)
        {
            case "layout.op":
            {
                string device = Str(a, "device");
                if (!Known(device)) throw new PanelError(L.T("Такого телефона нет."));
                return PanelHub.ApplyLayoutOp(device, a);
            }
            case "devices": return Devices();
            case "rights.set":
            {
                string device = Str(a, "device");
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("rights", out var r) || r.ValueKind != JsonValueKind.Number
                    || !r.TryGetInt32(out int rights) || rights < 0 || (rights & ~AllRights) != 0)
                    throw new PanelError(L.T("Неверные права."));
                // mask (не обязательно) — какие права меняются, по умолчанию все. Запись по маске и под замком списка; ключ телефона
                // видели в открытой сети — опасные права не включаются (PanelRights.GrantRefusal там же).
                int mask = a.TryGetProperty("mask", out var mk) && mk.ValueKind == JsonValueKind.Number && mk.TryGetInt32(out int mm) ? mm & AllRights : AllRights;
                // Remote.Changed → PanelHub: подключённый телефон сразу получает patch «rights», редакторы — patch «devices».
                if (Remote.ChangeRights(device, (PanelRight)mask, (PanelRight)rights) is string why)
                    throw new PanelError(why.Length == 0 ? L.T("Такого телефона нет.") : why);
                return new { device, rights };
            }
            case "apps":
                return PanelHub.SearchApps(Str(a, "q"), Str(a, "group"), (int)Math.Clamp(Long(a, "skip"), 0, 100_000));
            default: throw new PanelError(Refusal(op));
        }
    }

    private static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
    private static long Long(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long x) ? x : 0;
    private static long TN(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long x) ? x : long.MinValue;
    private static bool TOk(JsonElement? e) => e is { } x && x.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    private static string Short(JsonElement? e) { string s = e?.GetRawText() ?? "нет ответа"; return s.Length > 200 ? s[..200] : s; }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Отдельный сервер на 127.0.0.1 (свой ключ, телефоны и раскладки — во временной папке, программы — SampleApps).
    /// Нажатия — DryRun, ползунок и команда — проверочные: звук и настоящие действия не трогаются.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-editor-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = PanelLayouts.AppExists;
        var keepDry = RemoteActions.DryRun;
        IDisposable server = null;
        int slid = 0, ran = 0;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PanelLayouts.AppExists = _ => true;
            RemoteActions.DryRun = new List<string>();
            PanelHub.Slider("edtest:", PanelRight.None, (_, _) => Interlocked.Increment(ref slid));
            PanelHub.Command("edtest.cmd", PanelRight.None, (_, _) => { Interlocked.Increment(ref ran); return null; });

            string t1 = Token();
            Check("ключ редактора: 32 байта (64 знака), один на запуск", t1.Length == 64 && t1.All(Uri.IsHexDigit) && Token() == t1);
            string near = t1[..63] + (t1[63] == '0' ? '1' : '0');
            Check("ключ редактора: только с этого компьютера и только точный",
                Accept(t1, true) && !Accept(t1, false) && !Accept(near, true) && !Accept(t1[..63], true) && !Accept("", true) && !Accept(null, true));
            Check("адрес редактора: 127.0.0.1, ключ панели, editor/, ключ во фрагменте", Url(8765, "abc") == "http://127.0.0.1:8765/abc/editor/#e=" + t1);

            string tokenA = PanelSocket.TestPhone("Телефон А");
            PanelSocket.TestPhone("Телефон Б");
            string idA = Remote.Devices().Single(d => d.Name == "Телефон А").Id, idB = Remote.Devices().Single(d => d.Name == "Телефон Б").Id;
            Remote.SetRights(idA, (int)PanelRight.Buttons);

            const string key = "edtestkey234";
            server = PhoneServer.TestServer(key, out int port, PanelWeb.SampleApps());
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://127.0.0.1:{port}";

            // Страница редактора: встроенный файл с CSP; глубже одной папки — нет.
            string Get(string path) => PanelSocket.Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/{path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"), 3000);
            string page = Get("editor/");
            Check("страница редактора /editor/ — встроенная, с CSP", PanelSocket.Code(page) == 200 && page.Contains("Content-Security-Policy:")
                  && PanelSocket.Tail(page).StartsWith("<!doctype html>", StringComparison.OrdinalIgnoreCase), $"код {PanelSocket.Code(page)}");
            Check("страница редактора: тот же файл по /editor/index.html, подпапки и чужие имена — 404",
                PanelSocket.Code(Get("editor/index.html")) == 200 && PanelSocket.Code(Get("editor/a/index.html")) == 404 && PanelSocket.Code(Get("editor/..%2Findex.html")) == 404
                && PanelSocket.Code(Get("editor/nofile.js")) == 404);
            // Вид телефона в редакторе — фрейм editor/phone.html: странице редактора (и только ей) — frame-src 'self'.
            Check("странице редактора можно фрейм своего адреса", page.Contains("frame-src 'self'"));
            // Общие файлы страницы телефона редактор берёт через editor/p/… и значки через editor/ic/…: это не телефон,
            // 127.0.0.1 не попадает в счётчик телефонов сервера (иначе в разделе «Телефон» появлялся бы лишний).
            Check("общие файлы через editor/p/: tiles.js, плитки, шрифты; глубже — 404",
                PanelSocket.Code(Get("editor/p/tiles.js")) == 200 && PanelSocket.Code(Get("editor/p/tiles/controls.js")) == 200
                && PanelSocket.Code(Get("editor/p/fonts/geologica-latin.woff2")) == 200 && PanelSocket.Code(Get("editor/p/panel.css")) == 200
                && PanelSocket.Code(Get("editor/p/a/b/c.js")) == 404 && PanelSocket.Code(Get("editor/phone.html")) == 200);
            Get("editor/ic/s:abc");
            Check("файлы и значки редактора не считаются телефоном", PhoneServer.TestClients(server).Devices == 0, PhoneServer.TestClients(server).Devices.ToString());
            Get("p/tiles.js");
            Check("а файлы страницы телефона — считаются", PhoneServer.TestClients(server).Devices == 1, PhoneServer.TestClients(server).Devices.ToString());
            Check("странице телефона фреймы нельзя", PanelSocket.Code(Get("")) == 200 && !Get("").Contains("frame-src"));

            Task.Run(async () =>
            {
                long nextId = 1;
                async Task<JsonElement?> Cmd(PanelHub.TestClient c, string op, object args)
                {
                    long id = nextId++;
                    await c.Say(new { t = "cmd", id, op, args });
                    return await c.Wait(e => Str(e, "t") == "ack" && TN(e, "id") == id, 3000);
                }
                static bool IsState(JsonElement e) => Str(e, "t") == "state";
                async Task<bool> Refused(object hello)
                {
                    var c = await PanelHub.TestClient.Hello(uri, origin, hello);
                    bool closed = await c.WaitClosed(3000);
                    bool ok = closed && c.Ws.CloseStatus == (System.Net.WebSockets.WebSocketCloseStatus)PanelSocket.CloseNoLogin && c.All(IsState).Count == 0;
                    c.Drop();
                    return ok;
                }

                Check("неверный ключ редактора — 4401", await Refused(new { t = "hello", editor = near }));
                Check("ключ редактора не строкой — 4401, а не гость", await Refused(new { t = "hello", editor = 5 }));
                PanelSocket.TestNotLoopback = true;
                try { Check("верный ключ редактора не с этого компьютера — 4401", await Refused(new { t = "hello", editor = t1 })); }
                finally { PanelSocket.TestNotLoopback = false; }

                var ed = await PanelHub.TestClient.Hello(uri, origin, new { t = "hello", editor = t1 });
                var st = await ed.Wait(IsState, 3000);
                bool stOk = false;
                try
                {
                    var s = st.Value;
                    var devs = s.GetProperty("devices").EnumerateArray().ToList();
                    stOk = s.GetProperty("editor").GetBoolean() && s.GetProperty("layout").ValueKind == JsonValueKind.Null && devs.Count == 2
                           && devs.Any(d => Str(d, "id") == idA && TN(d, "rights") == (int)PanelRight.Buttons) && devs.Any(d => Str(d, "id") == idB);
                }
                catch { }
                Check("вход редактора — state{editor:true} со списком телефонов и правами", stOk, Short(st));

                var a = await PanelHub.TestClient.Login(uri, origin, tokenA);
                var aSt = await a.Wait(IsState, 3000);
                long rev0 = -1;
                try { rev0 = aSt.Value.GetProperty("layout").GetProperty("rev").GetInt64(); } catch { }

                // Подписка на раскладку чужого телефона — сразу текущая раскладка.
                await ed.Say(new { t = "sub", topics = new[] { "layout:" + idA, "pc", "audio" } });
                bool Rev(JsonElement e, long rev) { try { return e.GetProperty("data").GetProperty("rev").GetInt64() == rev; } catch { return false; } }
                var first = await ed.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "layout:" + idA && Rev(e, rev0), 3000);
                Check("sub layout:<телефон> — редактору сразу текущая раскладка", rev0 >= 0 && first != null, $"rev {rev0}");

                // Правка раскладки телефона А из редактора: телефон получает patch layout, редактор — patch layout:<id>.
                var done = await Cmd(ed, "layout.op", new { device = idA, rev = rev0, op = new { op = "tile.remove", page = "game", orient = "p", tile = new { id = "sleep" } } });
                var phonePatch = await a.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "layout" && Rev(e, rev0 + 1), 3000);
                var edPatch = await ed.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "layout:" + idA && Rev(e, rev0 + 1), 3000);
                Check("редактор правит раскладку чужого телефона — тот получает patch layout",
                    TOk(done) && TN(done.Value.GetProperty("value"), "rev") == rev0 + 1 && phonePatch != null && edPatch != null,
                    $"{Short(done)} | телефон: {phonePatch != null}, редактор: {edPatch != null}");
                var stale = await Cmd(ed, "layout.op", new { device = idA, rev = rev0, op = new { op = "tile.remove", page = "game", orient = "p", tile = new { id = "pre" } } });
                Check("редактор: старый rev — stale с текущей раскладкой", stale != null && !TOk(stale) && Str(stale.Value, "error") == "stale"
                      && stale.Value.GetProperty("value").GetProperty("layout").ValueKind == JsonValueKind.Object, Short(stale));
                var noPhone = await Cmd(ed, "layout.op", new { device = "0123456789abcdef", rev = 0, op = new { op = "tile.remove", page = "game", orient = "p", tile = new { id = "pre" } } });
                Check("редактор: раскладка несуществующего телефона — отказ", noPhone != null && !TOk(noPhone), Short(noPhone));

                // Нельзя: нажатия, ползунки, команды телефона, своя программа по пути.
                var press = await Cmd(ed, "press", new { tile = "pre" });
                var other = await Cmd(ed, "edtest.cmd", new { });
                var add = await Cmd(ed, "apps.add", new { path = @"C:\Test\x.exe" });
                await ed.Say(new { t = "set", ch = "edtest:x", v = 0.5, seq = 1 });
                var setAck = await ed.Wait(e => Str(e, "t") == "setack" && Str(e, "ch") == "edtest:x", 3000);
                await Task.Delay(150);
                Check("редактор не может press/set/команды телефона — отказ без выполнения",
                    press != null && !TOk(press) && other != null && !TOk(other) && setAck != null && Str(setAck.Value, "error").Length > 0
                    && RemoteActions.DryRun.Count == 0 && Volatile.Read(ref slid) == 0 && Volatile.Read(ref ran) == 0,
                    $"{Short(press)} | {Short(other)} | {Short(setAck)} | нажатий {RemoteActions.DryRun.Count}, ползунок {slid}, команда {ran}");
                Check("apps.add из редактора — отказ (путь выбирается только в окне программы)",
                    add != null && !TOk(add) && Str(add.Value, "error") == L.T("Свою программу добавляют в окне программы."), Short(add));
                Check("редактор подписан только на layout:* (pc и audio отброшены)", ed.All(e => Str(e, "topic") is "pc" or "audio").Count == 0);

                var apps = await Cmd(ed, "apps", new { });
                long total = -1;
                try { total = apps.Value.GetProperty("value").GetProperty("total").GetInt64(); } catch { }
                Check("apps из редактора — список программ", TOk(apps) && total > 0, Short(apps));
                var devices = await Cmd(ed, "devices", new { });
                Check("devices — список телефонов", TOk(devices) && devices.Value.GetProperty("value").GetArrayLength() == 2, Short(devices));

                // Права: меняются из редактора, подключённый телефон сразу получает patch rights, редактор — patch devices.
                const int want = (int)(PanelRight.Buttons | PanelRight.Sound);
                var set = await Cmd(ed, "rights.set", new { device = idA, rights = want });
                var rightsPatch = await a.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "rights" && TN(e, "data") == want, 3000);
                var devPatch = await ed.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "devices"
                                                  && e.GetProperty("data").EnumerateArray().Any(d => Str(d, "id") == idA && TN(d, "rights") == want), 3000);
                Check("rights.set меняет права — телефон сразу получает patch rights, редактор — patch devices",
                    TOk(set) && rightsPatch != null && devPatch != null && Remote.Devices().Single(d => d.Id == idA).Rights == want,
                    $"{Short(set)} | телефон: {rightsPatch != null}, редактор: {devPatch != null}");
                var badBits = await Cmd(ed, "rights.set", new { device = idA, rights = 1 << 12 });
                var badDev = await Cmd(ed, "rights.set", new { device = "0123456789abcdef", rights = 1 });
                Check("rights.set: неизвестные права и несуществующий телефон — отказ, права не меняются",
                    badBits != null && !TOk(badBits) && badDev != null && !TOk(badDev) && Remote.Devices().Single(d => d.Id == idA).Rights == want,
                    $"{Short(badBits)} | {Short(badDev)}");

                // Телефон команд редактора не получает.
                var phoneRights = await Cmd(a, "rights.set", new { device = idA, rights = AllRights });
                var phoneDevices = await Cmd(a, "devices", new { });
                Check("телефон не может rights.set и devices", phoneRights != null && !TOk(phoneRights) && phoneDevices != null && !TOk(phoneDevices)
                      && Remote.Devices().Single(d => d.Id == idA).Rights == want, $"{Short(phoneRights)} | {Short(phoneDevices)}");

                // Управление с телефона выключено: телефоны закрываются, редактор остаётся и входит заново.
                Remote.TestEnable(false);
                try
                {
                    bool phoneOff = await a.WaitClosed(3000);
                    await Task.Delay(200);
                    var ed2 = await PanelHub.TestClient.Hello(uri, origin, new { t = "hello", editor = t1 });
                    var st2 = await ed2.Wait(IsState, 3000);
                    var offOp = await Cmd(ed2, "devices", new { });
                    Check("управление выключено — телефон закрыт, редактор работает и входит",
                        phoneOff && !ed.Closed && st2 != null && TOk(offOp), $"телефон закрыт: {phoneOff}, редактор закрыт: {ed.Closed}, {Short(offOp)}");
                    ed2.Drop();
                }
                finally { Remote.TestEnable(true); }
                ed.Drop(); a.Drop();
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            try { server?.Dispose(); } catch { }
            PanelSocket.TestNotLoopback = false;
            PanelHub.ForgetSlider("edtest:");
            PanelHub.ForgetCommand("edtest.cmd");
            RemoteActions.DryRun = keepDry;
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.AppExists = keepApps; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
