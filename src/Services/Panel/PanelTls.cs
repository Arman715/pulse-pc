using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Шифрование канала телефона (разбор B6, вариант 1): самоподписанный сертификат программы (ECDSA P-256, 10 лет)
/// и второй слушатель PhoneServer рядом с http — SslStream поверх того же разбора запросов. Сертификат никому не
/// доверен: Android-приложение сверяет его отпечаток SHA-256 с тем, что пришёл в QR-коде (pulsepc://…#fp=…&amp;tls=…)
/// или подтверждён человеком при первом подключении кабелем, и только тогда продолжает (onReceivedSslError).
/// Соединения по TLS — защищённый канал (PanelRights.SecureOnly).
/// Закрытый ключ — один постоянный именованный ключ CNG (KeyName), неэкспортируемый: у программы с правами администратора —
/// ключ компьютера (MachineKey: доступ только администраторам и SYSTEM, хранится Windows под DPAPI компьютера), без прав —
/// ключ пользователя с тем же именем. Ключ создаётся один раз и открывается при каждом запуске — временных контейнеров нет
/// (SChannel не принимает ключи «только в памяти»). В файле panel-tls.json в защищённой папке (SecureStore) — только
/// сертификат и имя ключа; в журнал ключ не попадает.
/// </summary>
public static class PanelTls
{
    private const string FileName = "panel-tls.json";
    private const string KeyNameMain = "PulsePC-PanelTLS-v1";
    private const int Years = 10;
    /// <summary>Сертификат, которому осталось жить меньше этого, создаётся заново (отпечаток сменится — QR-код получить снова).</summary>
    private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);
    private static readonly object Gate = new();
    private static X509Certificate2 cert;
    private static SslStreamCertificateContext context;
    private static string fingerprint = "";
    private static bool failed;
    private static CngKeyOpenOptions scope;

    /// <summary>Только самопроверка: своя папка вместо SecureStore и своё имя ключа (удаляется после проверки).</summary>
    internal static string TestFolder, TestKeyName;

    private static string FilePath => Path.Combine(TestFolder ?? SecureStore.Folder, FileName);
    private static string KeyName => TestKeyName ?? KeyNameMain;

    /// <summary>Отпечаток сертификата программы: SHA-256 от DER, 64 строчные шестнадцатеричные цифры. Пусто — TLS недоступен.</summary>
    public static string Fingerprint
    {
        get { Context(); lock (Gate) return fingerprint; }
    }

    /// <summary>Отпечаток сертификата: SHA-256 от DER, строчными шестнадцатеричными.</summary>
    public static string FingerprintOf(byte[] der) => der == null ? "" : Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant();

    /// <summary>
    /// Отпечаток для ссылки приложения и state: те же 32 байта в base64url без «=» (43 знака). QR-код программы вмещает
    /// не больше 106 байт, а 64 шестнадцатеричные цифры с адресом туда не помещаются. Пусто — отпечаток неверного вида.
    /// </summary>
    public static string LinkForm(string fp) =>
        ValidFingerprint(fp) ? Convert.ToBase64String(Convert.FromHexString(fp)).TrimEnd('=').Replace('+', '-').Replace('/', '_') : "";

    /// <summary>Отпечаток для сверки глазами (раздел «Подключение» и вопрос приложения): первые 16 цифр группами по 4, прописными.</summary>
    public static string Short(string fp) =>
        ValidFingerprint(fp) ? string.Join(" ", Enumerable.Range(0, 4).Select(i => fp.Substring(i * 4, 4).ToUpperInvariant())) : "";

    /// <summary>Верный вид отпечатка: ровно 64 шестнадцатеричные цифры.</summary>
    public static bool ValidFingerprint(string fp) => fp is { Length: 64 } && fp.All(Uri.IsHexDigit);

    /// <summary>Сертификат собеседника совпадает с отпечатком (без учёта регистра; сравнение за постоянное время).</summary>
    public static bool Matches(X509Certificate certificate, string fp)
    {
        if (certificate == null || !ValidFingerprint(fp)) return false;
        byte[] a = Encoding.ASCII.GetBytes(FingerprintOf(certificate.GetRawCertData())), b = Encoding.ASCII.GetBytes(fp.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>Сертификат для SslStream; null — создать или прочитать не удалось (тогда TLS-слушатель не поднимается, http работает).</summary>
    internal static SslStreamCertificateContext Context()
    {
        lock (Gate)
        {
            if (context != null || failed) return context;
            CngKey key = null;
            try
            {
                key = OpenOrCreateKey(out bool fresh);
                byte[] der = fresh ? null : LoadCert(key);
                der ??= CreateCert(key);
                using var pub = X509CertificateLoader.LoadCertificate(der);
                cert = pub.CopyWithPrivateKey(new ECDsaCng(key));
                context = SslStreamCertificateContext.Create(cert, null, offline: true);
                fingerprint = FingerprintOf(cert.RawData);
            }
            catch (Exception ex)
            {
                // Только тип и текст ошибки: ни ключ, ни содержимое файла в журнал не попадают.
                failed = true;
                key?.Dispose();
                try { Log.Info("панель: шифрование недоступно — " + ex.GetType().Name + ": " + ex.Message); } catch { }
            }
            return context;
        }
    }

    /// <summary>Забыть загруженный сертификат (самопроверка; следующий Context() читает файл и ключ заново).</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            try { cert?.Dispose(); } catch { }
            cert = null; context = null; fingerprint = ""; failed = false;
        }
    }

    /// <summary>
    /// Постоянный ключ: у программы с правами администратора — ключ компьютера, без прав — ключ пользователя с тем же именем.
    /// Нет — создаётся (неэкспортируемый); fresh = true — сертификат нужен новый.
    /// </summary>
    private static CngKey OpenOrCreateKey(out bool fresh)
    {
        fresh = false;
        var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
        // С правами администратора — только ключ компьютера (ключ пользователя с тем же именем мог оставить запуск без прав).
        bool admin = Shell.IsAdmin();
        var opens = admin ? new[] { CngKeyOpenOptions.MachineKey } : new[] { CngKeyOpenOptions.UserKey };
        foreach (var opt in opens)
        {
            try
            {
                if (!CngKey.Exists(KeyName, provider, opt)) continue;
                var k = CngKey.Open(KeyName, provider, opt);
                if (k.Algorithm == CngAlgorithm.ECDsaP256) { scope = opt; return k; }
                k.Delete();                     // чужой алгоритм под нашим именем — заменить
            }
            catch (CryptographicException) { }
        }
        fresh = true;
        var creates = admin ? new[] { (CngKeyCreationOptions.MachineKey, CngKeyOpenOptions.MachineKey) } : new[] { (CngKeyCreationOptions.None, CngKeyOpenOptions.UserKey) };
        foreach (var (create, opt) in creates)
        {
            try
            {
                var k = CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters
                {
                    Provider = provider, KeyCreationOptions = create | CngKeyCreationOptions.OverwriteExistingKey, ExportPolicy = CngExportPolicies.None,
                    KeyUsage = CngKeyUsages.Signing,
                });
                scope = opt;
                return k;
            }
            catch (CryptographicException) { }
        }
        throw new CryptographicException("ключ не создан");
    }

    /// <summary>Сертификат из файла, если он от этого ключа и срок не кончается; иначе null (будет новый).</summary>
    private static byte[] LoadCert(CngKey key)
    {
        try
        {
            string path = FilePath;
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var r = doc.RootElement;
            if (r.TryGetProperty("key", out var kn) && kn.ValueKind == JsonValueKind.String && kn.GetString() != KeyName) return null;
            byte[] der = Convert.FromBase64String(r.GetProperty("cert").GetString() ?? "");
            using var c = X509CertificateLoader.LoadCertificate(der);
            using var pub = c.GetECDsaPublicKey();
            using var mine = new ECDsaCng(key);
            bool pair = pub != null && pub.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(mine.ExportSubjectPublicKeyInfo());
            return pair && c.NotAfter.ToUniversalTime() - DateTime.UtcNow > RenewBefore ? der : null;
        }
        catch { return null; }
    }

    private static byte[] CreateCert(CngKey key)
    {
        using var ec = new ECDsaCng(key);
        var req = new CertificateRequest("CN=Pulse PC, O=Pulse PC", ec, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));   // проверка сервера
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        using var c = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(Years));
        byte[] der = c.RawData;
        string path = FilePath;
        string json = JsonSerializer.Serialize(new { v = 2, cert = Convert.ToBase64String(der), key = KeyName, machine = scope == CngKeyOpenOptions.MachineKey, made = now.ToString("O") });
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, true);
        return der;
    }

    /// <summary>Только самопроверка: удалить проверочный ключ (TestKeyName).</summary>
    private static void DeleteTestKey()
    {
        if (TestKeyName == null) return;
        foreach (var opt in new[] { CngKeyOpenOptions.MachineKey, CngKeyOpenOptions.UserKey })
            try { if (CngKey.Exists(TestKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, opt)) using (var k = CngKey.Open(TestKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, opt)) k.Delete(); } catch { }
    }

    // ───────────── Соединение ─────────────

    /// <summary>Рукопожатие TLS на стороне сервера (TLS 1.2 и 1.3, без сертификата клиента). null — не удалось или нет сертификата.</summary>
    internal static async Task<SslStream> Accept(Stream inner, CancellationToken ct)
    {
        var ctx = Context();
        if (ctx == null) return null;
        var ssl = new SslStream(inner, leaveInnerStreamOpen: true);
        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = ctx,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, ct);
            return ssl;
        }
        catch { await ssl.DisposeAsync(); return null; }
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Сертификат во временной папке (настоящий в SecureStore не трогается), ключ зашифрован, переживает перечитывание;
    /// проверочный сервер: TLS-клиент с верным отпечатком получает страницу, с неверным — отказ; защищённый канал —
    /// у TLS и у соединения с этого компьютера, но не у http из сети.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        var notes = new List<string>();
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-tls-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        IDisposable server = null;
        const string probeOp = "tls.test";
        try
        {
            Reset();
            TestFolder = dir;
            TestKeyName = "PulsePC-PanelTLS-test-" + Guid.NewGuid().ToString("N")[..8];
            string fp = Fingerprint;
            Check("сертификат создан, отпечаток — 64 знака", ValidFingerprint(fp) && fp == fp.ToLowerInvariant(), fp);
            string text = File.Exists(Path.Combine(dir, FileName)) ? File.ReadAllText(Path.Combine(dir, FileName)) : "";
            Check("файл сертификата в защищённой папке", text.Length > 0);
            notes.Add(scope == CngKeyOpenOptions.MachineKey ? "ключ компьютера" : "ключ пользователя (без прав администратора)");
            try
            {
                using var doc = JsonDocument.Parse(text);
                Check("в файле — только сертификат и имя ключа, закрытого ключа нет",
                    doc.RootElement.GetProperty("key").GetString() == TestKeyName && !text.Contains("PRIVATE") && !doc.RootElement.TryGetProperty("pkcs8", out _));
                using (var k = CngKey.Open(TestKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, scope))
                {
                    bool exported = true;
                    try { k.Export(CngKeyBlobFormat.EccPrivateBlob); } catch (CryptographicException) { exported = false; }
                    Check("ключ постоянный, именованный и неэкспортируемый", !exported && k.ExportPolicy == CngExportPolicies.None && k.KeyName == TestKeyName);
                }
                byte[] der = Convert.FromBase64String(doc.RootElement.GetProperty("cert").GetString());
                using var c = X509CertificateLoader.LoadCertificate(der);
                using var ec = c.GetECDsaPublicKey();
                double years = (c.NotAfter - c.NotBefore).TotalDays / 365.25;
                Check("ECDSA P-256 на 10 лет", ec != null && ec.KeySize == 256 && years is > 9.9 and < 10.1, $"{ec?.KeySize} бит, {years:0.0} лет");
                Check("отпечаток — SHA-256 сертификата", FingerprintOf(der) == fp);
                Check("отпечаток для ссылки — 43 знака base64url тех же байт",
                    LinkForm(fp) is { Length: 43 } lf && !lf.Contains('=') && !lf.Contains('+') && !lf.Contains('/')
                    && Convert.FromBase64String(lf.Replace('-', '+').Replace('_', '/') + "=").AsSpan().SequenceEqual(SHA256.HashData(der)) && LinkForm("xyz") == "");
                Check("короткий отпечаток для сверки глазами", Short(fp) is { Length: 19 } sh && sh.Replace(" ", "") == fp[..16].ToUpperInvariant() && Short("x") == "");
                Check("сверка отпечатка: свой совпадает, чужой нет", Matches(c, fp) && Matches(c, fp.ToUpperInvariant()) && !Matches(c, new string('0', 64)) && !Matches(c, fp[..63]) && !Matches(null, fp));
            }
            catch (Exception ex) { Check("файл сертификата читается", false, ex.Message); }

            Reset();
            Check("после перезапуска — тот же ключ и отпечаток", Fingerprint == fp);
            File.WriteAllText(Path.Combine(dir, FileName), "{\"cert\":\"испорчено\"}");
            Reset();
            string fresh = Fingerprint;
            Check("испорченный файл — новый сертификат на том же ключе", ValidFingerprint(fresh) && fresh != fp);
            fp = fresh;

            // Проверочный сервер: http и TLS на 127.0.0.1.
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            string token = PanelSocket.TestPhone("Телефон TLS");
            string id = Remote.Devices().Single().Id;
            Remote.SetRights(id, (int)(PanelRight.Input | PanelRight.Sound));
            PanelHub.Command(probeOp, PanelRight.Input, (_, _) => "да");
            const string key = "tlstestkey23";
            server = PhoneServer.TestServer(key, out int port);
            int tlsPort = PhoneServer.TestTlsPort(server);
            Check("сервер поднял и TLS рядом с http", server != null && tlsPort > 0 && tlsPort != port, $"http {port}, tls {tlsPort}");
            if (server == null || tlsPort <= 0) throw new InvalidOperationException("TLS-слушатель не поднялся");

            string page = Https(tlsPort, $"GET /{key}/r HTTP/1.1\r\nHost: 127.0.0.1:{tlsPort}\r\n\r\n", fp, out string handshake);
            Check("TLS с верным отпечатком — страница 200", PanelSocket.Code(page) == 200, handshake);
            Check("CSP по TLS разрешает wss своего адреса", page.Contains($"connect-src 'self' wss://127.0.0.1:{tlsPort};"));
            string bad = Https(tlsPort, $"GET /{key}/r HTTP/1.1\r\nHost: 127.0.0.1:{tlsPort}\r\n\r\n", new string('a', 64), out string badShake);
            Check("TLS с неверным отпечатком — отказ, страница не получена", bad.Length == 0 && badShake.Contains("отпечаток"), badShake);
            string plain = PanelSocket.Raw(tlsPort, Encoding.ASCII.GetBytes($"GET /{key}/r HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"), 2000);
            Check("http на порт TLS — без страницы", PanelSocket.Code(plain) != 200);

            Task.Run(async () =>
            {
                var wss = new Uri($"wss://127.0.0.1:{tlsPort}/{key}/ws");
                var ws = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
                string issued = null;            // ключ, присланный компьютером при замене ({t:"token"})
                async Task<string> Try(Uri uri, string origin, string pin, string tok)
                {
                    using var c = new ClientWebSocket();
                    c.Options.SetRequestHeader("Origin", origin);
                    if (pin != null) c.Options.RemoteCertificateValidationCallback = (_, cer, _, _) => Matches(cer, pin);
                    try
                    {
                        using (var t = new CancellationTokenSource(3000)) await c.ConnectAsync(uri, t.Token);
                    }
                    catch (Exception ex) { return "нет соединения: " + ex.GetType().Name; }
                    await PanelSocket.TestSay(c, JsonSerializer.Serialize(new { t = "hello", token = tok }));
                    string st = await PanelSocket.TestHear(c, 3000) ?? "";
                    string got = "";
                    if (st.Contains("\"t\":\"token\""))
                    {
                        using (var d = JsonDocument.Parse(st)) issued = d.RootElement.GetProperty("token").GetString();
                        got = "новый ключ, ";
                        st = await PanelSocket.TestHear(c, 3000) ?? "";
                    }
                    if (st.Length == 0) return got + "закрыто " + (int?)c.CloseStatus;
                    await PanelSocket.TestSay(c, JsonSerializer.Serialize(new { t = "cmd", id = 7, op = probeOp }));
                    for (int i = 0; i < 5; i++)
                    {
                        string m = await PanelSocket.TestHear(c, 3000);
                        if (m == null) return got + "закрыто " + (int?)c.CloseStatus;
                        if (m.Contains("\"ack\"")) return got + (m.Contains("\"ok\":true") ? "ok" : "отказ") + (st.Contains("\"secure\":true") ? " secure" : " open");
                    }
                    return got + "нет ответа";
                }
                PanelSocket.TestNotLoopback = true;         // соединения считаются пришедшими из сети
                try
                {
                    // Телефон сопряжён по защищённому каналу (Secured): по TLS — всё, по http из сети ключ не принимается.
                    string viaTls = await Try(wss, $"https://127.0.0.1:{tlsPort}", fp, token);
                    Check("wss с верным отпечатком: опасное право работает (защищённый канал)", viaTls == "ok secure", viaTls);
                    string viaHttp = await Try(ws, $"http://127.0.0.1:{port}", null, token);
                    Check("ключ, выданный по защищённому каналу, по http из сети — не принимается (4412)", viaHttp == "закрыто 4412", viaHttp);
                    string wrongOrigin = await Try(wss, $"http://127.0.0.1:{tlsPort}", fp, token);
                    Check("wss с Origin http — не пускается", wrongOrigin.StartsWith("нет соединения"), wrongOrigin);
                    string wrongPin = await Try(wss, $"https://127.0.0.1:{tlsPort}", new string('b', 64), token);
                    Check("wss с неверным отпечатком — нет соединения", wrongPin.StartsWith("нет соединения"), wrongPin);

                    // Телефон, получивший ключ по http (браузер iPhone по Wi-Fi): кнопки — да, опасное — нет даже по TLS,
                    // пока ключ не заменён; первый вход по TLS заменяет ключ, прежний (подсмотренный) больше не подходит.
                    string sniffed = PanelSocket.TestPhone("По Wi-Fi", secure: false);
                    string wid = Remote.Devices().Single(d => d.Name == "По Wi-Fi").Id;
                    Remote.SetRights(wid, (int)(PanelRight.Input | PanelRight.Sound));
                    var w = Remote.Devices().Single(d => d.Id == wid);
                    Check("ключ выдан по http — телефон помечен (Exposed), не Secured", w.Exposed == true && !w.Secured);
                    string plainWifi = await Try(ws, $"http://127.0.0.1:{port}", null, sniffed);
                    Check("по http из сети: вход есть, опасное — отказ", plainWifi == "отказ open", plainWifi);
                    string upgrade = await Try(wss, $"https://127.0.0.1:{tlsPort}", fp, sniffed);
                    w = Remote.Devices().Single(d => d.Id == wid);
                    Check("первый вход по TLS из сети: новый ключ первым сообщением; опасные права сняты (включить заново на ПК), прочие остались",
                        upgrade == "новый ключ, отказ secure" && issued is { Length: > 20 } && issued != sniffed
                        && w.Exposed == false && w.Secured && PanelRights.Of(w) == PanelRight.Sound, upgrade + " / " + PanelRights.Of(w));
                    string replay = await Try(wss, $"https://127.0.0.1:{tlsPort}", fp, sniffed);
                    Check("подсмотренный прежний ключ по TLS — 4401", replay == "закрыто 4401", replay);
                    string newOverHttp = await Try(ws, $"http://127.0.0.1:{port}", null, issued);
                    Check("новый ключ по http из сети — 4412", newOverHttp == "закрыто 4412", newOverHttp);
                    Check("после замены ключа опасное право снова включается на ПК", PhoneSection.SetRight(wid, PanelRight.Input, true));
                    string newOverTls = await Try(wss, $"https://127.0.0.1:{tlsPort}", fp, issued);
                    Check("новый ключ по TLS — без повторной замены, опасное работает", newOverTls == "ok secure", newOverTls);

                    // Замена атомарна: прежний ключ второй раз не меняется (два входа с одним ключом).
                    string twice = PanelSocket.TestPhone("Дважды", secure: false);
                    string tid = Remote.Devices().Single(d => d.Name == "Дважды").Id;
                    Check("замена ключа — один раз: второй вход с тем же ключом не получает новый",
                        Remote.Rotate(tid, twice, false) is { Length: > 20 } && Remote.Rotate(tid, twice, false) == null && Remote.Rotate(tid, "чужой", false) == null);
                }
                finally { PanelSocket.TestNotLoopback = false; }
                // По кабелю (этот компьютер) замена ключа права не снимает.
                string cable = PanelSocket.TestPhone("По кабелю", secure: false);
                string cid = Remote.Devices().Single(d => d.Name == "По кабелю").Id;
                Remote.SetRights(cid, (int)(PanelRight.Input | PanelRight.Sound));
                string viaCable = await Try(ws, $"http://127.0.0.1:{port}", null, cable);
                var cd = Remote.Devices().Single(d => d.Id == cid);
                Check("замена ключа по кабелю: опасные права остаются", viaCable == "новый ключ, ok secure" && cd.Secured && PanelRights.Of(cd) == (PanelRight.Input | PanelRight.Sound), viaCable);
                string viaLoopback = await Try(ws, $"http://127.0.0.1:{port}", null, token);
                Check("ws с этого компьютера (кабель): защищённый канал", viaLoopback == "ok secure", viaLoopback);
            }).Wait(40000);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            try { server?.Dispose(); } catch { }
            PanelHub.ForgetCommand(probeOp);
            PanelSocket.TestNotLoopback = false;
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.ResetCache();
            Reset();
            DeleteTestKey();
            TestFolder = null; TestKeyName = null;
            try { Directory.Delete(dir, true); } catch { }
        }
        string info = notes.Count > 0 ? " [" + string.Join("; ", notes) + "]" : "";
        return fails.Count == 0 ? $"OK ({n} проверок){info}" : "FAIL: " + string.Join("; ", fails) + info;
    }

    /// <summary>Запрос по TLS к 127.0.0.1 с проверкой отпечатка; ответ текстом или пусто (how — что случилось при рукопожатии).</summary>
    private static string Https(int port, string request, string pin, out string how)
    {
        how = "";
        bool pinned = true;
        try
        {
            using var client = new TcpClient();
            if (!client.ConnectAsync(IPAddress.Loopback, port).Wait(1000)) { how = "нет соединения"; return ""; }
            using var ssl = new SslStream(client.GetStream(), false, (_, c, _, _) => pinned = Matches(c, pin));
            ssl.ReadTimeout = 3000; ssl.WriteTimeout = 3000;
            ssl.AuthenticateAsClient(new SslClientAuthenticationOptions { TargetHost = "pulse-pc", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 });
            how = ssl.SslProtocol.ToString();
            ssl.Write(Encoding.ASCII.GetBytes(request));
            using var memory = new MemoryStream();
            var buf = new byte[8192];
            int read;
            try { while ((read = ssl.Read(buf, 0, buf.Length)) > 0) memory.Write(buf, 0, read); } catch (IOException) { }
            return Encoding.UTF8.GetString(memory.ToArray());
        }
        catch (Exception ex) { how = (pinned ? "" : "отпечаток не совпал; ") + ex.GetType().Name; return ""; }
    }
}
