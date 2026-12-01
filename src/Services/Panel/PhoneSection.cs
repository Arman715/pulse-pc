using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Раздел «Система → Телефон» без окна: что делают его переключатели и кнопки (права телефона, «Переименовать»,
/// «Отключить телефон», «Скопировать раскладку с…») и правила встроенного редактора раскладки (WebView2):
/// куда ему можно переходить и какие сообщения страницы принимаются. Окно раздела — Panels\PhoneSuitePanel и его вкладки.
/// </summary>
public static class PhoneSection
{
    /// <summary>Права в порядке вкладки «Телефоны и права»: право, название, что оно открывает. Строки — русские, переводятся при показе.</summary>
    public static readonly (PanelRight Right, string Title, string Text)[] RightRows =
    {
        (PanelRight.Buttons, "Кнопки", "Запуск программ и сайтов (всегда с обычными правами), сочетания клавиш, цепочки, сон"),
        (PanelRight.Sound, "Звук", "Громкость, микрофон, вывод"),
        (PanelRight.Media, "Медиа", "«Сейчас играет»: пауза, перемотка"),
        (PanelRight.Obs, "OBS", "Эфир, запись, сцены, звук источников"),
        (PanelRight.Input, "Тачпад и клавиатура", "Мышь и ввод текста"),
        (PanelRight.Tasks, "Диспетчер задач", "Список тяжёлых программ, «Завершить» с подтверждением"),
        (PanelRight.Files, "Файлы", "С телефона — в Загрузки\\Пульс ПК, без перезаписи"),
        (PanelRight.Clipboard, "Буфер обмена", "С ПК — только по нажатию «Забрать» на телефоне"),
    };

    /// <summary>
    /// Ссылка для QR-кода «Для приложения на Android»: адрес панели + «r» со схемой pulsepc:// и, если работает шифрование,
    /// #fp=&lt;отпечаток сертификата, base64url&gt;&amp;tls=&lt;порт TLS&gt;. Приложение запоминает отпечаток и по Wi-Fi открывает
    /// пульт только по https с этим сертификатом. null — адрес не http (QR-кода для приложения нет).
    /// </summary>
    public static string AppLink(string url, int tlsPort, string fingerprint)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http://", StringComparison.Ordinal)) return null;
        string link = "pulsepc://" + url["http://".Length..].TrimEnd('/') + "/r";
        string fp = PanelTls.LinkForm(fingerprint);
        if (tlsPort is > 0 and <= 65535 && fp.Length > 0) link += "#fp=" + fp + "&tls=" + tlsPort;
        return link;
    }

    /// <summary>Переключатель права: включить или выключить одно право телефона. false — такого телефона нет.</summary>
    public static bool SetRight(string deviceId, PanelRight right, bool on)
    {
        // Только этот бит и под замком списка: параллельная правка другого права не затирается; ключ видели в открытой сети —
        // опасное не включается (GrantRefusal — там же, под замком). Remote.Changed → PanelHub: телефону patch «rights».
        return Remote.ChangeRights(deviceId, right, on ? right : PanelRight.None) == null;
    }

    /// <summary>«Отключить телефон»: телефон забывается (его ключ больше не подходит), его раскладка удаляется.</summary>
    public static void Forget(string deviceId) => Remote.Forget(deviceId);

    /// <summary>«Скопировать раскладку с…»: раскладка телефона to заменяется копией раскладки from. false — телефона нет или это он сам.</summary>
    public static bool CopyLayout(string from, string to)
    {
        if (string.IsNullOrEmpty(from) || from == to) return false;
        var list = Remote.Devices();
        if (list.All(d => d.Id != from) || list.All(d => d.Id != to)) return false;
        PanelLayouts.CopyFrom(from, to);
        return true;
    }

    // ================================================================== редактор в WebView2
    /// <summary>
    /// Можно ли встроенному редактору перейти по адресу: только тот же адрес, что выдал PanelEditor.Url() (схема, узел, порт
    /// и путь; фрагмент #e= и запрос не сравниваются). Вложенной рамке (вид телефона editor/phone.html) — любой файл папки editor/.
    /// Всё остальное (другие сайты, другие страницы этого же сервера, about:, file:, data:) — отмена.
    /// </summary>
    public static bool EditorNavigationAllowed(string uri, string editorUrl, bool frame)
    {
        if (string.IsNullOrEmpty(uri) || string.IsNullOrEmpty(editorUrl)) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !Uri.TryCreate(editorUrl, UriKind.Absolute, out var e)) return false;
        if (u.Scheme != Uri.UriSchemeHttp || e.Scheme != Uri.UriSchemeHttp || u.UserInfo.Length > 0) return false;
        if (!string.Equals(u.Host, e.Host, StringComparison.OrdinalIgnoreCase) || u.Port != e.Port) return false;
        string root = e.AbsolutePath;
        return frame ? u.AbsolutePath.StartsWith(root, StringComparison.Ordinal) : u.AbsolutePath == root;
    }

    /// <summary>Сообщение страницы редактора — просьба «Добавить свою программу…» ({"t":"addApp"} и ничего другого по смыслу).</summary>
    public static bool IsAddApp(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > 256) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return r.ValueKind == JsonValueKind.Object && r.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "addApp";
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Сообщение страницы редактора — просьба выдать ключ ({"t":"key?"}) по мосту WebView2.</summary>
    public static bool IsKeyRequest(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > 256) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return r.ValueKind == JsonValueKind.Object && r.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "key?";
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Сообщение страницы редактора — что она показывает сейчас ({"t":"shown","device":"…","orient":"p"|"l"}): строка над
    /// редактором отмечает этот телефон и поворот. device — пусто, если телефонов нет.
    /// </summary>
    public static bool EditorShown(string json, out string device, out string orient)
    {
        device = null; orient = null;
        if (string.IsNullOrEmpty(json) || json.Length > 256) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != "shown") return false;
            if (!r.TryGetProperty("device", out var d) || d.ValueKind != JsonValueKind.String || !r.TryGetProperty("orient", out var o) || o.ValueKind != JsonValueKind.String) return false;
            string dev = d.GetString(), or = o.GetString();
            if (dev.Length > 64 || or is not ("p" or "l")) return false;
            device = dev; orient = or;
            return true;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// То же, но только настоящий выбор страницы: с пустым телефоном она шлёт «shown» при загрузке (поворот «p» там по умолчанию,
    /// не выбор пользователя) — такое сообщение не принимается, иначе горизонтальный поворот терялся бы при каждом открытии.
    /// </summary>
    public static bool EditorShownChoice(string json, out string device, out string orient) =>
        EditorShown(json, out device, out orient) && device.Length > 0;

    /// <summary>Переменные темы, которые редактор берёт для обвязки (editor.css): имя переменной → ключ кисти программы.</summary>
    public static readonly (string Var, string Key)[] EditorThemeKeys =
    {
        ("base", "Base"), ("raised", "Raised"), ("line", "Line"), ("ink1", "Ink1"), ("ink2", "Ink2"), ("ink3", "Ink3"), ("ink4", "Ink4"),
        ("accent", "Accent"), ("good", "Good"), ("warn", "Warn"), ("bad", "Bad"),
    };

    /// <summary>
    /// Цвета темы программы для страницы редактора: {"t":"theme","vars":{"base":"#1C1B19",…},"scheme":"dark"|"light"}.
    /// color — цвет кисти по ключу (нет кисти — null, переменная не передаётся: у страницы остаётся своё значение).
    /// Прозрачность не передаётся: обвязка непрозрачная.
    /// </summary>
    public static string EditorTheme(Func<string, System.Windows.Media.Color?> color, bool dark)
    {
        var vars = new Dictionary<string, string>();
        foreach (var (v, key) in EditorThemeKeys)
            if (color(key) is { } c) vars[v] = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        return JsonSerializer.Serialize(new { t = "theme", vars, scheme = dark ? "dark" : "light" });
    }

    // ================================================================== проверка
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-phone-section-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = PanelLayouts.AppExists;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices(); Remote.ClearRecent();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PanelLayouts.AppExists = _ => true;
            const string a = "aaaa000011112222", b = "bbbb000011112222";
            Remote.TestAddDevice(new RemoteDevice { Id = a, Name = "Pixel 7", Kind = "android", TokenHash = "H1", Rights = 0, Exposed = false });
            Remote.TestAddDevice(new RemoteDevice { Id = b, Name = "iPhone 13", Kind = "browser", TokenHash = "H2", Rights = (int)PanelRight.Sound });
            PanelRight Of(string id) => PanelRights.Of(Remote.Devices().Single(d => d.Id == id));

            // Переключатели прав
            int changed = 0;
            Action count = () => changed++;
            Remote.Changed += count;
            try
            {
                Check("переключатель включает право", SetRight(a, PanelRight.Buttons, true) && Of(a) == PanelRight.Buttons);
                Check("включение права — событие для PanelHub (patch rights)", changed > 0);
                Check("второе право добавляется к первому", SetRight(a, PanelRight.Files, true) && Of(a) == (PanelRight.Buttons | PanelRight.Files));
                Check("переключатель выключает только своё право", SetRight(a, PanelRight.Buttons, false) && Of(a) == PanelRight.Files);
                Check("права другого телефона не тронуты", Of(b) == PanelRight.Sound);
                Remote.ResetDevices();
                Check("права переживают перечитывание", Of(a) == PanelRight.Files);
                Check("право неизвестного телефона — false", !SetRight("net-takogo", PanelRight.Sound, true) && Remote.Devices().All(d => d.Id != "net-takogo"));
                Remote.TestAddDevice(new RemoteDevice { Id = "eeee000011112222", Name = "Открытый", Kind = "browser", TokenHash = "H3", Rights = (int)PanelRight.Buttons, Exposed = true });
                Check("ключ видели в открытой сети — тачпад не включается, кнопки выключаются",
                    !SetRight("eeee000011112222", PanelRight.Input, true) && SetRight("eeee000011112222", PanelRight.Buttons, false)
                    && PanelRights.Of(Remote.Devices().Single(x => x.Id == "eeee000011112222")) == PanelRight.None);
                Remote.Forget("eeee000011112222");
                Check("в списке все восемь прав, опасные — Input, Tasks, Files, Clipboard",
                    RightRows.Length == 8 && RightRows.Select(r => r.Right).Distinct().Count() == 8
                    && RightRows.Where(r => (r.Right & PanelRights.SecureOnly) != 0).Select(r => r.Right).SequenceEqual(new[] { PanelRight.Input, PanelRight.Tasks, PanelRight.Files, PanelRight.Clipboard }));
            }
            finally { Remote.Changed -= count; }

            // Переименовать
            Check("переименование", Remote.Rename(b, "  Мой iPhone  ") && Remote.Devices().Single(d => d.Id == b).Name == "Мой iPhone");
            Check("пустое имя не принимается", !Remote.Rename(b, "   ") && Remote.Devices().Single(d => d.Id == b).Name == "Мой iPhone");
            Check("имя без угловых скобок и не длиннее 40", Remote.Rename(b, "<b>" + new string('я', 60)) && Remote.Devices().Single(d => d.Id == b).Name is { Length: 40 } nm && !nm.Contains('<'));

            // Скопировать раскладку
            var la = PanelLayouts.Load(a);
            var pa = PanelLayouts.Apply(a, la.Rev, new PanelOp { Op = "page.remove", Page = la.Pages.Last().Id });
            Check("для проверки раскладка A отличается от шаблона", pa.Ok && PanelLayouts.Load(a).Pages.Count == la.Pages.Count - 1);
            PanelLayouts.Load(b);
            Check("скопировать с самого себя нельзя", !CopyLayout(a, a));
            Check("скопировать с неизвестного телефона нельзя", !CopyLayout("ghost", b));
            Check("скопировать раскладку A в B",
                CopyLayout(a, b) && PanelLayouts.Load(b).Pages.Select(p => p.Id).SequenceEqual(PanelLayouts.Load(a).Pages.Select(p => p.Id)));

            // Отключить телефон
            string pathA = PanelLayouts.PathFor(a);
            Check("у телефона A есть файл раскладки", File.Exists(pathA));
            Forget(a);
            Check("«Отключить телефон» убирает телефон", Remote.Devices().All(d => d.Id != a));
            Check("«Отключить телефон» удаляет его раскладку", !File.Exists(pathA) && !File.Exists(pathA + ".bak"));
            Check("раскладка другого телефона осталась", File.Exists(PanelLayouts.PathFor(b)));

            // Журнал: запрос, разрешение, отказ
            string p1 = Remote.RequestPair("Galaxy", "android", "192.168.1.52", out string code);
            Check("код запроса — 4 цифры", code is { Length: 4 } && code.All(char.IsDigit));
            Remote.Approve(p1);
            string p2 = Remote.RequestPair("Чужой", "browser", "192.168.1.77");
            Remote.Reject(p2);
            var log = Remote.Recent();
            Check("журнал: отказ на ПК — первым и кармином", log.Count >= 2 && log[0].Kind == Remote.EntryKind.Rejected && log[0].What.Contains("192.168.1.77"));
            Check("журнал: разрешение записано", log.Any(e => e.Kind == Remote.EntryKind.Allowed && e.Act == Remote.ActKind.Request && e.What.Contains("Galaxy")));

            // Окна проверок ниже закрываются; если они последние окна приложения, WPF начал бы выход из программы
            // (ShutdownMode.OnLastWindowClose), и следующее окно уже не показалось бы. На время проверок — выход только явный.
            var app = System.Windows.Application.Current;
            var keepMode = app?.ShutdownMode ?? System.Windows.ShutdownMode.OnLastWindowClose;
            bool ui = app?.Dispatcher.CheckAccess() == true;
            if (ui) app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            try
            {
            // Окно «Разрешить»: решение закрывает окно ровно один раз (наблюдатель Remote.Changed тоже закрывает его)
            if (ui)
            {
                string w1 = Remote.RequestPair("Окно да", "android", "192.168.1.60");
                string yes = PulsePC.Panels.PhonePairWindow.TestDecide(w1, approve: true);
                Check("окно «Разрешить»: «Разрешить» закрывает окно один раз и разрешает" + (yes.Length > 0 ? " — " + yes : ""), yes.Length == 0 && Remote.Devices().Any(d => d.Id == w1));
                string w2 = Remote.RequestPair("Окно нет", "browser", "192.168.1.61");
                string no = PulsePC.Panels.PhonePairWindow.TestDecide(w2, approve: false);
                Check("окно «Разрешить»: «Отклонить» закрывает окно один раз" + (no.Length > 0 ? " — " + no : ""), no.Length == 0 && Remote.Devices().All(d => d.Id != w2));
            }

            // Раздел в настоящей прокрутке: редактор ровно по видимой высоте, прокрутка выключена только на «Раскладке»
            if (ui)
            {
                string fit = PulsePC.Panels.PhoneSuitePanel.TestFit();
                Check("«Раскладка» в прокрутке: высота редактора" + (fit.Length > 0 ? " — " + fit : ""), fit.Length == 0);
            }
            }
            finally { if (ui) app.ShutdownMode = keepMode; }

            // Перевод: ключ из одних подстановок («{0:d MMMM}») не зацикливает L.Match
            string guard = L.LoopGuardTest();
            Check("перевод: шаблон из одной подстановки не зацикливается" + (guard.Length > 0 ? " — " + guard : ""), guard.Length == 0);

            // Ссылка для приложения: отпечаток и порт TLS — только когда шифрование работает; влезает в QR-код
            string fpHex = new string('a', 64);
            string link = AppLink("http://192.168.100.100:8765/xgkpdnzta79c/", 8766, fpHex);
            Check("ссылка приложения: адрес, отпечаток base64url и порт TLS",
                link == "pulsepc://192.168.100.100:8765/xgkpdnzta79c/r#fp=" + PanelTls.LinkForm(fpHex) + "&tls=8766" && QrCode.Encode(link) != null);
            Check("ссылка приложения без шифрования — без #fp",
                AppLink("http://192.168.1.9:8765/xgkpdnzta79c/", 0, fpHex) == "pulsepc://192.168.1.9:8765/xgkpdnzta79c/r"
                && AppLink("http://192.168.1.9:8765/xgkpdnzta79c/", 8766, "") == "pulsepc://192.168.1.9:8765/xgkpdnzta79c/r"
                && AppLink("https://192.168.1.9:8765/k/", 8766, fpHex) == null && AppLink(null, 0, null) == null);

            // Редактор: навигация
            const string url = "http://127.0.0.1:47780/abcdefghjkmn/editor/#e=0123";
            Check("редактор: свой адрес", EditorNavigationAllowed(url, url, false) && EditorNavigationAllowed("http://127.0.0.1:47780/abcdefghjkmn/editor/", url, false));
            Check("редактор: чужой сайт, порт, путь, схема — нельзя",
                !EditorNavigationAllowed("https://example.com/", url, false) && !EditorNavigationAllowed("http://127.0.0.1:47781/abcdefghjkmn/editor/", url, false)
                && !EditorNavigationAllowed("http://127.0.0.1:47780/abcdefghjkmn/", url, false) && !EditorNavigationAllowed("http://127.0.0.1:47780/abcdefghjkmn/editor/phone.html", url, false)
                && !EditorNavigationAllowed("file:///C:/Windows/", url, false) && !EditorNavigationAllowed("about:blank", url, false)
                && !EditorNavigationAllowed("http://user@127.0.0.1:47780/abcdefghjkmn/editor/", url, false)
                && !EditorNavigationAllowed("http://localhost:47780/abcdefghjkmn/editor/", url, false) && !EditorNavigationAllowed(null, url, false));
            Check("редактор: рамка — только файлы папки editor/",
                EditorNavigationAllowed("http://127.0.0.1:47780/abcdefghjkmn/editor/phone.html", url, true)
                && !EditorNavigationAllowed("http://127.0.0.1:47780/abcdefghjkmn/p/", url, true)
                && !EditorNavigationAllowed("http://127.0.0.1:47780/abcdefghjkmn/editor/../p/", url, true));
            Check("редактор: мост принимает просьбу о ключе только {t:'key?'}",
                IsKeyRequest("{\"t\":\"key?\"}") && !IsKeyRequest("{\"t\":\"key\"}") && !IsKeyRequest("{\"t\":\"addApp\"}") && !IsKeyRequest("не json") && !IsKeyRequest(""));
            Check("редактор: идёт игра — WebView2 не нужен, «Открыть снова» возвращает",
                PulsePC.Panels.PhoneSuitePanel.Wanted(true, 0, true, false, false) && !PulsePC.Panels.PhoneSuitePanel.Wanted(true, 0, true, false, true)
                && !PulsePC.Panels.PhoneSuitePanel.Wanted(true, 1, true, false, false) && !PulsePC.Panels.PhoneSuitePanel.Wanted(true, 0, false, false, false)
                && !PulsePC.Panels.PhoneSuitePanel.Wanted(true, 0, true, true, false) && !PulsePC.Panels.PhoneSuitePanel.Wanted(false, 0, true, false, false));
            Check("адрес для WebView2: без ключа", !(PanelEditor.UrlNoKey() ?? "").Contains("#") && !(PanelEditor.UrlNoKey() ?? "").Contains(PanelEditor.Token()));
            Check("редактор: «что показано» — телефон и поворот p/l, остальное мимо",
                EditorShown("{\"t\":\"shown\",\"device\":\"aaaa000011112222\",\"orient\":\"l\"}", out var sd, out var so) && sd == "aaaa000011112222" && so == "l"
                && EditorShown("{\"t\":\"shown\",\"device\":\"\",\"orient\":\"p\"}", out sd, out _) && sd == ""
                && !EditorShownChoice("{\"t\":\"shown\",\"device\":\"\",\"orient\":\"p\"}", out _, out _)
                && EditorShownChoice("{\"t\":\"shown\",\"device\":\"aaaa000011112222\",\"orient\":\"l\"}", out _, out var so2) && so2 == "l"
                && !EditorShown("{\"t\":\"shown\",\"device\":\"a\",\"orient\":\"x\"}", out _, out _) && !EditorShown("{\"t\":\"shown\",\"device\":1,\"orient\":\"p\"}", out _, out _)
                && !EditorShown("{\"t\":\"addApp\"}", out _, out _) && !EditorShown("не json", out _, out _)
                && !EditorShown("{\"t\":\"shown\",\"device\":\"" + new string('a', 80) + "\",\"orient\":\"p\"}", out _, out _));
            {
                string th = EditorTheme(k => k switch
                {
                    "Base" => System.Windows.Media.Color.FromRgb(0x1C, 0x1B, 0x19),
                    "Accent" => System.Windows.Media.Color.FromArgb(0x80, 0xE2, 0x58, 0x3B),
                    _ => null,
                }, true);
                using var td = JsonDocument.Parse(th);
                var tv = td.RootElement.GetProperty("vars");
                Check("редактор: цвета темы — #RRGGBB по ключам кистей, нет кисти — нет переменной, схема",
                    td.RootElement.GetProperty("t").GetString() == "theme" && td.RootElement.GetProperty("scheme").GetString() == "dark"
                    && tv.GetProperty("base").GetString() == "#1C1B19" && tv.GetProperty("accent").GetString() == "#E2583B" && !tv.TryGetProperty("ink1", out _)
                    && EditorThemeKeys.Length == 11 && EditorTheme(_ => null, false).Contains("\"scheme\":\"light\""));
            }
            Check("редактор: мост принимает только addApp",
                IsAddApp("{\"t\":\"addApp\"}") && !IsAddApp("{\"t\":\"addapp\"}") && !IsAddApp("\"addApp\"") && !IsAddApp("{\"t\":1}")
                && !IsAddApp("{\"path\":\"C:\\\\x.exe\"}") && !IsAddApp("не json") && !IsAddApp("") && !IsAddApp("{\"t\":\"addApp\",\"x\":\"" + new string('a', 300) + "\"}"));
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices(); Remote.ClearRecent();
            PanelLayouts.TestFolder = null; PanelLayouts.AppExists = keepApps; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
