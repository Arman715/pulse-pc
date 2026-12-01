using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Постоянное соединение телефона с компьютером: WebSocket по адресу /{ключ}/ws (разбор B1).
/// Порядок: PhoneServer пускает адрес (частная сеть, без VPN) и сверяет Origin, здесь — ответ 101, затем телефон
/// за 2 с присылает первым сообщением {"t":"hello","token":…}. Ключ телефона не в адресе: адрес виден в журналах и истории.
/// hello без token — гость (телефон ещё не сопряжён): только показатели, пускается и при выключенном управлении,
/// не больше двух гостей с одного адреса (третий закрывает самого старого, 4409) и восьми на весь сервер
/// (девятый с нового адреса — 4429, страница пробует снова).
/// Не вошёл, неверный ключ — закрытие с кодом 4401. На один телефон — не больше двух соединений: третье закрывает
/// самое старое с кодом 4409 (страница по этому коду не переподключается, иначе две вкладки выбивали бы друг друга).
/// Управление выключили или телефон отключили на ПК — 4403 (тоже без переподключения); телефон не читает — 4408.
/// Защищённый канал — соединение с этого же компьютера (кабель через adb reverse приходит на 127.0.0.1) и TLS (PanelTls):
/// по TLS Origin — https, по http — http.
/// Редактор раскладок на ПК (PanelEditor): hello{editor:ключ} — только с этого компьютера и только ключом этого запуска,
/// иначе 4401; входит и при выключенном управлении; соединений редактора — не больше двух, как у телефона.
/// Все отправки в сокет — через SendText: WebSocket допускает только одну отправку за раз.
/// </summary>
public static class PanelSocket
{
    /// <summary>Телефон не вошёл: нет hello за 2 с или ключ не подходит.</summary>
    public const int CloseNoLogin = 4401;
    /// <summary>Телефон открыл третье соединение — это, самое старое, закрыто.</summary>
    public const int CloseReplaced = 4409;
    /// <summary>Управление с телефона выключено на компьютере или телефон отключён («Отключить»). Страница не переподключается.</summary>
    public const int CloseOff = 4403;
    /// <summary>Телефон не принимал сообщения: в очереди 256 ответов. Страница переподключается и получает полный state.</summary>
    public const int CloseStuck = 4408;
    /// <summary>Гостей на весь сервер уже MaxGuests: новый гость с нового адреса не входит. Страница пробует снова (до 8 с).</summary>
    public const int CloseBusy = 4429;
    /// <summary>
    /// Ключ этого телефона выдан по защищённому каналу (Secured) и по http из сети не принимается: страница не стирает ключ,
    /// входит гостем (показатели) и не переподключается с ключом, пока её не откроют заново по кабелю или с шифрованием.
    /// </summary>
    public const int CloseInsecure = 4412;
    /// <summary>Соединений на телефон и гостевых соединений на адрес.</summary>
    private const int MaxPerDevice = 2;
    /// <summary>Гостевых соединений на весь сервер (со всех адресов): гости не занимают все 32 места сервера.</summary>
    private const int MaxGuests = 8;
    /// <summary>Ключ гостей адреса в списке соединений (номер телефона — 16 шестнадцатеричных знаков, не совпадёт).</summary>
    private const string GuestPrefix = "guest:";
    /// <summary>Ключ соединений редактора в списке соединений (не совпадёт ни с номером телефона, ни с гостем).</summary>
    private const string EditorSlot = "editor";
    private const int HelloMs = 2000;
    /// <summary>Сколько ждём записи ответа 101 и ответов 400/426, и ответного закрывающего кадра телефона.</summary>
    private const int WriteMs = 2000, ByeMs = 2000;
    /// <summary>Причина в закрывающем кадре — не больше 123 байт UTF-8 (RFC 6455), иначе CloseOutputAsync бросает и код теряется.</summary>
    private const int MaxReasonBytes = 123;
    private const int MaxHelloBytes = 4096;
    private const string Rfc6455Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private sealed class Conn
    {
        public string Device = "";
        public CancellationTokenSource Cts;
        public int CloseCode = (int)WebSocketCloseStatus.EndpointUnavailable;     // по умолчанию — компьютер закрыл панель
        public WebSocket Ws;
    }
    private static readonly object Gate = new();
    private static readonly Dictionary<string, List<Conn>> byDevice = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebSocket, SemaphoreSlim> sendGates = new();
    /// <summary>Только проверочный сервер: до этого времени (тики UTC) новые соединения обрываются до ответа 101 — «нет связи».</summary>
    private static long testRefuseUntil;
    /// <summary>Только проверочный сервер: «немые» сокеты — отправки в них молча пропускаются (связь пропала без закрытия).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebSocket, object> testMuted = new();
    private static DateTime badLoginLogged;
    /// <summary>Только самопроверка: соединения считаются пришедшими не с этого компьютера (проверка входа редактора).</summary>
    internal static volatile bool TestNotLoopback;

    /// <summary>Sec-WebSocket-Accept по RFC 6455: base64(SHA1(ключ + GUID)).</summary>
    public static string AcceptKey(string secWebSocketKey) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA1.HashData(Encoding.ASCII.GetBytes((secWebSocketKey ?? "").Trim() + Rfc6455Guid)));

    /// <summary>
    /// Host — адрес IP (IPv4 или [IPv6], с портом или без) или localhost. В QR-коде и значке всегда IP, а имя в Host значит,
    /// что страницу открыли по чужому домену: так работает перепривязка DNS (DNS rebinding) — домен злоумышленника
    /// указывает на компьютер, и Origin тогда совпадает с Host. Такие соединения не пускаем ещё до перехода на WebSocket.
    /// </summary>
    public static bool HostOk(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (!Uri.TryCreate("http://" + host.Trim() + "/", UriKind.Absolute, out var h) || h.AbsolutePath != "/" || h.UserInfo.Length > 0) return false;
        if (h.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6) return true;
        return h.HostNameType == UriHostNameType.Dns && string.Equals(h.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Причина закрытия, обрезанная до 123 байт UTF-8 по границе знака (длинный перевод не должен сорвать закрытие с кодом).</summary>
    internal static string ClampReason(string reason)
    {
        reason ??= "";
        if (Encoding.UTF8.GetByteCount(reason) <= MaxReasonBytes) return reason;
        int bytes = 0, i = 0;
        while (i < reason.Length)
        {
            int step = char.IsSurrogatePair(reason, i) ? 2 : 1;
            int size = Encoding.UTF8.GetByteCount(reason.AsSpan(i, step));
            if (bytes + size > MaxReasonBytes) break;
            bytes += size; i += step;
        }
        return reason[..i];
    }

    /// <summary>
    /// Origin — та же страница: схема http (по TLS — https), хост и порт совпадают с заголовком Host. WebSocket не защищён CORS:
    /// без этой проверки к панели подключилась бы любая страница, открытая в браузере телефона. Пустой Origin и "null" — нет:
    /// браузер его шлёт всегда, а страница из file:// в WebView сюда подключаться не должна.
    /// </summary>
    public static bool OriginOk(string origin, string host, bool tls = false)
    {
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(host)) return false;
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var o) || o.Scheme != (tls ? Uri.UriSchemeHttps : Uri.UriSchemeHttp)) return false;
        if (o.AbsolutePath != "/" || o.Query.Length > 0 || o.UserInfo.Length > 0) return false;
        if (!Uri.TryCreate((tls ? "https://" : "http://") + host.Trim() + "/", UriKind.Absolute, out var h) || h.AbsolutePath != "/" || h.UserInfo.Length > 0) return false;
        return string.Equals(o.IdnHost, h.IdnHost, StringComparison.OrdinalIgnoreCase) && o.Port == h.Port;
    }

    /// <summary>
    /// Ответ 101 и жизнь соединения: вход по hello, затем PanelHub.Attach до закрытия. Origin уже проверен сервером.
    /// Не подчиняется времени ответа HTTP: живёт, пока открыт телефон или пока сервер не остановлен (stop).
    /// seen — отметка «телефон на связи» в счётчике сервера; PanelHub зовёт её, пока соединение живо.
    /// tls — соединение пришло на порт TLS (защищённый канал, но не «этот компьютер»: редактор по нему не входит);
    /// tlsPort — порт TLS этого сервера для state (0 — TLS нет).
    /// </summary>
    public static async Task Run(Stream stream, string headers, IPAddress remote, bool loopback, CancellationToken stop, Action seen = null, bool tls = false, int tlsPort = 0)
    {
        if (DateTime.UtcNow.Ticks < Volatile.Read(ref testRefuseUntil)) return;
        if (TestNotLoopback) loopback = false;
        string wsKey = Header(headers, "Sec-WebSocket-Key");
        bool keyOk;
        try { keyOk = Convert.FromBase64String(wsKey).Length == 16; } catch { keyOk = false; }
        if (!keyOk) { await Plain(stream, "400 Bad Request", "", stop); return; }
        if (Header(headers, "Sec-WebSocket-Version") != "13") { await Plain(stream, "426 Upgrade Required", "Sec-WebSocket-Version: 13\r\n", stop); return; }
        using (var t = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            t.CancelAfter(WriteMs);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "
                                                            + AcceptKey(wsKey) + "\r\n\r\n"), t.Token);
        }
        // Страница не шлёт кадров до ответа 101, поэтому после заголовка в буфере сервера ничего не остаётся.
        using var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(15) });
        try
        {
            // Вход. Ожидание hello не отменяется токеном: отмена приёма обрывает сокет, и код 4401 уже не отправить.
            var hello = ReadText(ws, MaxHelloBytes);
            var first = await Task.WhenAny(hello, Task.Delay(HelloMs, stop));
            if (first != hello)
            {
                await Close(ws, stop.IsCancellationRequested ? (int)WebSocketCloseStatus.EndpointUnavailable : CloseNoLogin, L.T("нет входа"));
                await Task.WhenAny(hello, Task.Delay(1000));
                return;
            }
            var (text, tooBig) = await hello;
            if (text == null)
            {
                if (tooBig) await Close(ws, (int)WebSocketCloseStatus.MessageTooBig, "");
                else if (ws.State == WebSocketState.CloseReceived) await Close(ws, (int)WebSocketCloseStatus.NormalClosure, "");
                return;
            }
            // Гость: hello без ключа (телефон ещё не сопряжён). Только показатели (тема pc), команды — отказ. Пускается и при
            // выключенном управлении: показатели видны всегда, как у прежней панели. С одного адреса — не больше двух гостей.
            // Редактор на ПК: свой ключ на запуск программы и только loopback. Проверяется раньше гостя: в hello редактора нет token.
            string editorKey = EditorHello(text);
            bool editor = editorKey != null;
            if (editor && !PanelEditor.Accept(editorKey, loopback))
            {
                var now = DateTime.Now;
                if ((now - badLoginLogged).TotalSeconds >= 10) { badLoginLogged = now; Log.Info($"панель: неверный вход редактора с {remote}"); }
                await Task.Delay(300, CancellationToken.None);
                await Close(ws, CloseNoLogin, L.T("ключ редактора не подходит"));
                await Task.WhenAny(ReadText(ws, MaxHelloBytes), Task.Delay(1000));
                return;
            }
            bool guest = !editor && IsGuestHello(text);
            RemoteDevice device = null;
            string rotated = null;
            if (!guest && !editor)
            {
                // Управление выключено — отдельный код 4403, а не «ключ не подходит»: телефону не нужно заново подключаться.
                if (!Remote.Enabled)
                {
                    await Close(ws, CloseOff, L.T("управление с телефона выключено"));
                    await Task.WhenAny(ReadText(ws, MaxHelloBytes), Task.Delay(1000));
                    return;
                }
                string presented = TokenOf(text);
                device = Login(text);
                if (device == null)
                {
                    var now = DateTime.Now;
                    if ((now - badLoginLogged).TotalSeconds >= 10) { badLoginLogged = now; Log.Info($"панель: неверный ключ телефона с {remote}"); }
                    await Task.Delay(300, CancellationToken.None);       // подбор ключа перебором — бессмысленно долгий
                    await Close(ws, CloseNoLogin, L.T("ключ не подходит"));
                    await Task.WhenAny(ReadText(ws, MaxHelloBytes), Task.Delay(1000));
                    return;
                }
                // Ключ привязан к каналу. По http из сети (не этот компьютер, не TLS): ключ телефона, получившего его по
                // защищённому каналу, не принимается (его могли подсмотреть в сети); иначе телефон помечается Exposed —
                // опасные права не действуют. Первый вход по кабелю или TLS заменяет ключ: новый уходит только по этому
                // соединению ({t:"token"}), прежний (возможно, подсмотренный) сразу перестаёт подходить.
                bool plainNetwork = !loopback && !tls;
                if (plainNetwork && device.Secured)
                {
                    await Close(ws, CloseInsecure, L.T("нужен защищённый канал"));
                    await Task.WhenAny(ReadText(ws, MaxHelloBytes), Task.Delay(1000));
                    return;
                }
                if (plainNetwork && device.Exposed != true) { Remote.MarkExposed(device.Id); device.Exposed = true; }
                if (!plainNetwork && !device.Secured)
                {
                    // Замена по TLS из сети снимает опасные права телефона, чей ключ мог быть подсмотрен (их включают заново на ПК).
                    rotated = Remote.Rotate(device.Id, presented, overNetwork: !loopback);
                    if (rotated == null)
                    {
                        // Ключ уже заменили другим входом (тот же ключ дважды) — этот вход больше не годится.
                        await Close(ws, CloseNoLogin, L.T("ключ не подходит"));
                        await Task.WhenAny(ReadText(ws, MaxHelloBytes), Task.Delay(1000));
                        return;
                    }
                    device = Remote.Devices().FirstOrDefault(d => d.Id == device.Id) ?? device;
                }
            }

            // Гости одного адреса считаются как один «телефон»: третий закрывает самого старого (4409).
            var conn = Register(editor ? EditorSlot : guest ? GuestPrefix + (remote?.ToString() ?? "?") : device.Id, stop);
            if (conn == null)
            {
                await Close(ws, CloseBusy, L.T("слишком много гостей, подождите"));
                await Task.WhenAny(ReadText(ws, MaxHelloBytes), Task.Delay(1000));
                return;
            }
            conn.Ws = ws;
            try
            {
                // Новый ключ — первым сообщением, до state: страница сохраняет его (и приложение — через мост saveToken).
                if (rotated != null) await SendText(ws, JsonSerializer.Serialize(new { t = "token", token = rotated }), conn.Cts.Token);
                // Редактор — не телефон: в счётчик телефонов сервера (seen) не попадает.
                var hub = editor ? PanelHub.AttachEditor(ws, conn.Cts.Token)
                    : guest ? PanelHub.AttachGuest(ws, loopback || tls, conn.Cts.Token, seen, tls, tlsPort)
                    : PanelHub.Attach(device, ws, loopback || tls, conn.Cts.Token, seen, tls, tlsPort);
                await Task.WhenAny(hub, Task.Delay(Timeout.Infinite, conn.Cts.Token));
                if (ws.State == WebSocketState.Open)
                {
                    // Выбит новым соединением, сервер остановлен или панель сама закончила: прощальный кадр,
                    // ответный закрывающий ждём не дольше ByeMs.
                    bool cut = conn.Cts.IsCancellationRequested;
                    if (cut && conn.CloseCode < 0) { ws.Abort(); try { await hub; } catch { } return; }     // проба: обрыв без кадра
                    var (hubCode, hubReason) = hub.IsCompletedSuccessfully ? hub.Result : (0, "");
                    int code = cut ? conn.CloseCode : hubCode != 0 ? hubCode : (int)WebSocketCloseStatus.NormalClosure;
                    string reason = cut ? (conn.CloseCode == CloseReplaced ? L.T("открыто новое соединение") : "") : hubReason ?? "";
                    await Close(ws, code, reason);
                    if (await Task.WhenAny(hub, Task.Delay(ByeMs)) != hub) ws.Abort();
                }
                else if (ws.State == WebSocketState.CloseReceived) await Close(ws, (int)WebSocketCloseStatus.NormalClosure, "");
                try { await hub; } catch { }
            }
            finally { Unregister(conn); }
        }
        catch { try { ws.Abort(); } catch { } }
    }

    /// <summary>Отправить текст: по одной отправке за раз на сокет (так требует WebSocket). false — не отправлено.</summary>
    public static async Task<bool> SendText(WebSocket ws, string text, CancellationToken ct)
    {
        var gate = sendGates.GetValue(ws, _ => new SemaphoreSlim(1, 1));
        try { await gate.WaitAsync(ct); }
        catch { return false; }
        try
        {
            if (ws.State != WebSocketState.Open) return false;
            if (testMuted.TryGetValue(ws, out _)) return true;
            await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
            return true;
        }
        catch { return false; }
        finally { gate.Release(); }
    }

    private static async Task Close(WebSocket ws, int code, string reason)
    {
        var gate = sendGates.GetValue(ws, _ => new SemaphoreSlim(1, 1));
        using var t = new CancellationTokenSource(1000);
        try { await gate.WaitAsync(t.Token); }
        catch { ws.Abort(); return; }
        try
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await ws.CloseOutputAsync((WebSocketCloseStatus)code, ClampReason(reason), t.Token);
        }
        catch { try { ws.Abort(); } catch { } }
        finally { gate.Release(); }
    }

    /// <summary>Одно текстовое сообщение целиком; null — закрытие, двоичный кадр, обрыв или больше max байт (tooBig).</summary>
    private static async Task<(string Text, bool TooBig)> ReadText(WebSocket ws, int max)
    {
        var buf = new byte[max];
        int have = 0;
        try
        {
            while (true)
            {
                if (have == buf.Length) return (null, true);
                var r = await ws.ReceiveAsync(buf.AsMemory(have), CancellationToken.None);
                if (r.MessageType != WebSocketMessageType.Text) return (null, false);
                have += r.Count;
                if (r.EndOfMessage) return (Encoding.UTF8.GetString(buf, 0, have), false);
            }
        }
        catch { return (null, false); }
    }

    /// <summary>hello без ключа: поля token нет, null или пустая строка. Любое другое сообщение — не гость (4401).</summary>
    private static bool IsGuestHello(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != "hello") return false;
            if (!r.TryGetProperty("token", out var tok)) return true;
            return tok.ValueKind == JsonValueKind.Null || (tok.ValueKind == JsonValueKind.String && tok.GetString().Length == 0);
        }
        catch { return false; }
    }

    /// <summary>Ключ редактора из hello{editor:…}; null — это не вход редактора. Поле editor не строкой — "" (вход не пройдёт).</summary>
    private static string EditorHello(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != "hello") return null;
            if (!r.TryGetProperty("editor", out var e)) return null;
            return e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
        }
        catch { return null; }
    }

    /// <summary>Телефон по hello или null. Права и имя — из копии в списке телефонов, не из живой записи Remote.</summary>
    /// <summary>Ключ из hello (без проверки) или null.</summary>
    private static string TokenOf(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        }
        catch { return null; }
    }

    private static RemoteDevice Login(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != "hello") return null;
            if (!r.TryGetProperty("token", out var tok) || tok.ValueKind != JsonValueKind.String) return null;
            var live = Remote.Authorize(tok.GetString());
            if (live == null) return null;
            string id = live.Id;
            return Remote.Devices().FirstOrDefault(d => d.Id == id);
        }
        catch { return null; }
    }

    /// <summary>
    /// Записать соединение телефона; лишние сверх двух (самые старые) получают отмену с кодом 4409.
    /// null — гость не пущен: гостей на сервере уже MaxGuests, а у его адреса нет своего соединения на замену.
    /// </summary>
    private static Conn Register(string device, CancellationToken stop)
    {
        var evicted = new List<Conn>();
        Conn conn;
        lock (Gate)
        {
            if (device.StartsWith(GuestPrefix, StringComparison.Ordinal))
            {
                int guests = byDevice.Where(kv => kv.Key.StartsWith(GuestPrefix, StringComparison.Ordinal)).Sum(kv => kv.Value.Count);
                int mine = byDevice.TryGetValue(device, out var own) ? own.Count : 0;
                if (guests >= MaxGuests && mine < MaxPerDevice) return null;
            }
            conn = new Conn { Device = device, Cts = CancellationTokenSource.CreateLinkedTokenSource(stop) };
            if (!byDevice.TryGetValue(device, out var list)) byDevice[device] = list = new List<Conn>();
            list.Add(conn);
            while (list.Count > MaxPerDevice)
            {
                list[0].CloseCode = CloseReplaced;
                evicted.Add(list[0]);
                list.RemoveAt(0);
            }
        }
        // Отмена — вне замка: продолжения отменённых задач могут выполниться сразу в этом потоке и зайти в Unregister.
        foreach (var c in evicted) { try { c.Cts.Cancel(); } catch { } }
        return conn;
    }

    /// <summary>
    /// Только проверочный сервер (тестовые страницы): закрыть все соединения с кодом code (меньше 0 — оборвать без
    /// закрывающего кадра, как пропавший Wi-Fi; 0 — никого не закрывать); refuseMs — столько не пускать новые.
    /// </summary>
    internal static void TestDrop(int code, int refuseMs = 0)
    {
        if (refuseMs > 0) Volatile.Write(ref testRefuseUntil, DateTime.UtcNow.AddMilliseconds(refuseMs).Ticks);
        if (code == 0) return;
        List<Conn> all;
        lock (Gate) { all = byDevice.Values.SelectMany(l => l).ToList(); foreach (var c in all) c.CloseCode = code; }
        foreach (var c in all) { try { c.Cts.Cancel(); } catch { } }
    }

    /// <summary>Только проверочный сервер: все открытые сейчас соединения замолкают (не закрываются) — как Wi-Fi, пропавший без звука.</summary>
    internal static void TestMute()
    {
        lock (Gate) foreach (var c in byDevice.Values.SelectMany(l => l)) if (c.Ws != null) testMuted.AddOrUpdate(c.Ws, null);
    }

    private static void Unregister(Conn conn)
    {
        lock (Gate)
        {
            if (byDevice.TryGetValue(conn.Device, out var list))
            {
                list.Remove(conn);
                if (list.Count == 0) byDevice.Remove(conn.Device);
            }
        }
        conn.Cts.Dispose();
    }

    private static string Header(string headers, string name)
    {
        foreach (var line in (headers ?? "").Split("\r\n"))
            if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return line[(name.Length + 1)..].Trim();
        return "";
    }

    private static async Task Plain(Stream stream, string status, string extra, CancellationToken stop)
    {
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
            t.CancelAfter(WriteMs);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n{extra}\r\n"), t.Token);
            await stream.FlushAsync(t.Token);
            if (stream is System.Net.Security.SslStream ssl) try { await ssl.ShutdownAsync(); } catch { }
            if (stream is NetworkStream ns) try { ns.Socket.Shutdown(SocketShutdown.Send); } catch { }
        }
        catch { }
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Поднимает отдельный сервер на 127.0.0.1 (свободный порт, свой ключ, телефоны — во временной папке) и подключается
    /// к нему как телефон. Настройки и настоящий список телефонов не трогает; сервер закрывается в конце.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-socket-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = PanelLayouts.AppExists;
        IDisposable server = null;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PanelLayouts.AppExists = _ => true;

            Check("ключ ответа по RFC 6455", AcceptKey("dGhlIHNhbXBsZSBub25jZQ==") == "s3pPLMBiTxaQ9kYGzzhZRbK+xOo=");
            Check("Origin: свой адрес и порт — да, а пустой, null, чужой хост, другой порт или схема — нет",
                OriginOk("http://127.0.0.1:8765", "127.0.0.1:8765") && OriginOk("http://192.168.1.5", "192.168.1.5:80") && OriginOk("HTTP://PC.local:8765", "pc.local:8765")
                && !OriginOk("", "127.0.0.1:8765") && !OriginOk(null, "127.0.0.1:8765") && !OriginOk("null", "127.0.0.1:8765")
                && !OriginOk("http://evil.test", "127.0.0.1:8765") && !OriginOk("http://127.0.0.1:8766", "127.0.0.1:8765")
                && !OriginOk("https://127.0.0.1:8765", "127.0.0.1:8765") && !OriginOk("http://127.0.0.1:8765", "")
                && OriginOk("https://192.168.1.5:8766", "192.168.1.5:8766", tls: true) && !OriginOk("http://192.168.1.5:8766", "192.168.1.5:8766", tls: true)
                && OriginOk("https://192.168.1.5", "192.168.1.5:443", tls: true) && !OriginOk("https://evil.test:8766", "192.168.1.5:8766", tls: true));

            Check("Host для WebSocket: IP или localhost — да; имя домена (перепривязка DNS), пустой — нет",
                HostOk("127.0.0.1:8765") && HostOk("192.168.1.5") && HostOk("[::1]:8765") && HostOk("LOCALHOST:8765")
                && !HostOk("evil.test:8765") && !HostOk("pc.local") && !HostOk("") && !HostOk(null) && !HostOk("a@127.0.0.1"));
            string longReason = new string('я', 100) + "😀";
            Check("причина закрытия не длиннее 123 байт UTF-8, знак не разрезан",
                Encoding.UTF8.GetByteCount(ClampReason(longReason)) <= 123 && ClampReason(longReason) == new string('я', 61)
                && ClampReason(new string('a', 122) + "😀") == new string('a', 122) && ClampReason("нет входа") == "нет входа" && ClampReason(null) == "");

            // Два одобренных телефона: первый держит соединение всю проверку, второй открывает три соединения подряд.
            string tokenA = TestPhone("Телефон А"), tokenB = TestPhone("Телефон Б");
            string idA = Remote.Devices().Single(d => d.Name == "Телефон А").Id;
            Remote.SetRights(idA, (int)PanelRight.Sound);

            const string key = "wstestkey234";
            server = PhoneServer.TestServer(key, out int port);
            Check("сервер поднялся", server != null);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://127.0.0.1:{port}";

            Task.Run(async () =>
            {
                Task<ClientWebSocket> Open(string org) => TestOpen(uri, org);
                Task<string> Hear(ClientWebSocket c, int ms) => TestHear(c, ms);
                Task<ClientWebSocket> Login(string token) => TestLogin(uri, origin, token);
                static string T(string json) { try { using var d = JsonDocument.Parse(json); return d.RootElement.GetProperty("t").GetString(); } catch { return ""; } }

                // Вход телефона А: первым приходит снимок state с правами и раскладкой.
                var a = await Login(tokenA);
                var loggedAt = DateTime.UtcNow;
                string state = await Hear(a, 3000) ?? "";
                bool stateOk = false;
                try
                {
                    using var d = JsonDocument.Parse(state);
                    var r = d.RootElement;
                    stateOk = r.GetProperty("t").GetString() == "state" && r.GetProperty("rights").GetInt32() == (int)PanelRight.Sound
                              && r.GetProperty("layout").GetProperty("pages").GetArrayLength() > 0;
                }
                catch { }
                Check("верный ключ — приходит state", stateOk, state.Length > 200 ? state[..200] : state);
                Check("в снимке кириллица без \\u-экранирования", state.Contains(L.T("Игра")) && !state.Contains("\\u04"));
                var aPending = a.ReceiveAsync(new byte[4096], CancellationToken.None);

                // Чужая страница в браузере телефона не должна подключиться.
                var evil = new ClientWebSocket();
                evil.Options.CollectHttpResponseDetails = true;
                evil.Options.SetRequestHeader("Origin", "http://evil.test");
                bool refused = false;
                try { using var t = new CancellationTokenSource(3000); await evil.ConnectAsync(uri, t.Token); }
                catch (WebSocketException) { refused = evil.HttpStatusCode == HttpStatusCode.Forbidden; }
                Check("чужой Origin — 403 без перехода", refused, "код " + (int)evil.HttpStatusCode);
                evil.Dispose();
                var bare = new ClientWebSocket();
                bare.Options.CollectHttpResponseDetails = true;
                refused = false;
                try { using var t = new CancellationTokenSource(3000); await bare.ConnectAsync(uri, t.Token); }
                catch (WebSocketException) { refused = bare.HttpStatusCode == HttpStatusCode.Forbidden; }
                Check("без Origin — 403", refused, "код " + (int)bare.HttpStatusCode);
                bare.Dispose();

                // Молчание: без hello за 2 с сервер закрывает с 4401.
                var quiet = await Open(origin);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(2500);
                string got = await Hear(quiet, 2000);
                Check("без hello за 2 с — закрытие 4401", got == null && quiet.CloseStatus == (WebSocketCloseStatus)4401, $"{quiet.CloseStatus} через {watch.ElapsedMilliseconds} мс");
                quiet.Dispose();

                var wrong = await Login("x");
                got = await Hear(wrong, 3000);
                Check("неверный ключ — закрытие 4401", got == null && wrong.CloseStatus == (WebSocketCloseStatus)4401, $"{wrong.CloseStatus}");
                wrong.Dispose();

                // Три соединения телефона Б: третье закрывает самое старое, второе живёт.
                var b1 = await Login(tokenB);
                bool b1State = T(await Hear(b1, 3000) ?? "") == "state";
                var b2 = await Login(tokenB);
                bool b2State = T(await Hear(b2, 3000) ?? "") == "state";
                var b2Pending = b2.ReceiveAsync(new byte[4096], CancellationToken.None);
                var b3 = await Login(tokenB);
                bool b3State = T(await Hear(b3, 3000) ?? "") == "state";
                got = await Hear(b1, 3000);
                await Task.Delay(200);
                Check("третье соединение того же телефона закрывает первое",
                    b1State && b2State && b3State && got == null && b1.CloseStatus == (WebSocketCloseStatus)4409 && !b2Pending.IsCompleted && b2.State == WebSocketState.Open,
                    $"state {b1State}/{b2State}/{b3State}, первое: {b1.CloseStatus}, второе: {b2.State}");
                foreach (var c in new[] { b1, b2, b3 }) { c.Abort(); c.Dispose(); }

                // WebSocket не обрывается через 4 с, как обычный ответ.
                var wait = TimeSpan.FromMilliseconds(4600) - (DateTime.UtcNow - loggedAt);
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                Check("WebSocket живёт дольше 4 с (не подчиняется времени ответа)", !aPending.IsCompleted && a.State == WebSocketState.Open, $"{a.State}");
                a.Abort(); a.Dispose();

                // Управление выключено: верный ключ получает 4403 «управление выключено», а не 4401 «ключ не подходит».
                Remote.TestEnable(false);
                try
                {
                    var off = await Login(tokenA);
                    got = await Hear(off, 3000);
                    Check("управление выключено — вход закрывается 4403 с причиной, а не 4401",
                        got == null && off.CloseStatus == (WebSocketCloseStatus)CloseOff && off.CloseStatusDescription == L.T("управление с телефона выключено"),
                        $"{off.CloseStatus} «{off.CloseStatusDescription}»");
                    off.Dispose();
                }
                finally { Remote.TestEnable(true); }

                // Гостей на весь сервер — не больше 8 (по 2 с адреса): девятый с нового адреса получает 4429 и пробует позже;
                // третий с уже занятого адреса заменяет своего самого старого (4409), а не ждёт; место освободилось — новый входит.
                var guests = new List<ClientWebSocket>();
                for (int i = 0; i < 8; i++) guests.Add(await TestGuestFrom(uri, origin, "127.0.0." + (20 + i / 2)));
                int guestStates = 0;
                foreach (var g in guests) if (T(await Hear(g, 3000) ?? "") == "state") guestStates++;
                var ninth = await TestGuestFrom(uri, origin, "127.0.0.40");
                got = await Hear(ninth, 3000);
                Check("гостей на сервер не больше 8: девятый с нового адреса — 4429",
                    guestStates == 8 && got == null && ninth.CloseStatus == (WebSocketCloseStatus)CloseBusy,
                    $"state у {guestStates} из 8, девятый: {ninth.CloseStatus} «{got}»");
                ninth.Dispose();
                var same = await TestGuestFrom(uri, origin, "127.0.0.20");
                bool sameState = T(await Hear(same, 3000) ?? "") == "state";
                got = await Hear(guests[0], 3000);
                Check("при 8 гостях третий с того же адреса заменяет своего старого (4409)",
                    sameState && got == null && guests[0].CloseStatus == (WebSocketCloseStatus)CloseReplaced, $"state {sameState}, старый: {guests[0].CloseStatus}");
                guests[1].Abort(); guests[1].Dispose();
                await Task.Delay(300);
                var tenth = await TestGuestFrom(uri, origin, "127.0.0.41");
                Check("место освободилось — новый гость входит", T(await Hear(tenth, 3000) ?? "") == "state", $"{tenth.State} {tenth.CloseStatus}");
                foreach (var g in guests.Skip(2).Append(same).Append(tenth)) { g.Abort(); g.Dispose(); }
                guests[0].Dispose();
            }).GetAwaiter().GetResult();

            Thread.Sleep(300);          // сервер освобождает места закрытых соединений

            // POST больше 4 КБ (заголовок и тело приходят разными частями) читается целиком — на сопряжении pair, единственном POST.
            byte[] body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { name = "Телефон с очень длинным именем " + new string('ж', 3200), kind = "browser" }));
            string post = Raw(port, Encoding.ASCII.GetBytes($"POST /{key}/pair HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n").Concat(body).ToArray(), 4000);
            string bigPair = "";
            try { using var d = JsonDocument.Parse(Tail(post)); bigPair = d.RootElement.GetProperty("id").GetString(); } catch { }
            Check("POST 6 КБ принимается", body.Length >= 6000 && Code(post) == 200 && bigPair.Length == 16, $"{body.Length} байт → {Code(post)} {Tail(post)}");
            if (bigPair.Length > 0) Remote.Reject(bigPair);

            // Значки программ из каталога (a:, u:, c:, как g:, s:, p:) доходят до обработчика значков: «no icon» — его ответ,
            // а не «Такой страницы нет.» сервера. Чужая буква — мимо.
            string IconReply(string id) => Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/ic/{id} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"), 3000);
            var icons = new[] { "a:0123456789ab", "u:0123456789ab", "c:0123456789ab", "g:0123456789ab", "s:0123456789ab" }.Select(IconReply).ToList();
            string iconX = IconReply("x:0123456789ab");
            Check("значки a:/u:/c: (и g:/s:) идут в обработчик значков, чужая буква — нет",
                icons.All(r => Code(r) == 404 && Tail(r) == "no icon") && Code(iconX) == 404 && Tail(iconX) != "no icon",
                string.Join(" | ", icons.Select(r => Code(r) + " " + Tail(r))) + " | x: " + Tail(iconX));

            // Двенадцать соединений сразу с одного адреса: лишние получают 503 с Retry-After, а не сброс.
            var socks = new List<TcpClient>();
            var codes = new List<string>();
            try
            {
                for (int i = 0; i < 12; i++) { var c = new TcpClient(); c.Connect(IPAddress.Loopback, port); c.ReceiveTimeout = 3000; socks.Add(c); }
                foreach (var c in socks) { try { c.GetStream().Write(Encoding.ASCII.GetBytes($"GET /{key}/d HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n")); } catch { } }
                foreach (var c in socks) codes.Add(ReadAll(c));
            }
            finally { foreach (var c in socks) c.Dispose(); }
            int ok = codes.Count(r => Code(r) == 200), busy = codes.Count(r => Code(r) == 503 && r.Contains("Retry-After: 1\r\n"));
            Check("12 одновременных HTTP с одного адреса — не сброс, а 200 или 503", ok + busy == 12 && ok >= 1, $"200: {ok}, 503: {busy}, прочие: {string.Join(", ", codes.Select(Code).Where(x => x is not 200 and not 503))}");

            // Ключ из примера RFC 6455 — base64 от «the sample nonce»; ответ на него в RFC: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=.
            string rfcNonce = Convert.ToBase64String(Encoding.ASCII.GetBytes("the sample nonce"));
            // Перепривязка DNS: Host — чужой домен, Origin с ним совпадает. Отказ 403 до перехода на WebSocket.
            string rebind = Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/ws HTTP/1.1\r\nHost: evil.test:{port}\r\nOrigin: http://evil.test:{port}\r\nUpgrade: websocket\r\n" +
                                                              "Connection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: " + rfcNonce + "\r\n\r\n"), 3000);
            Check("Host — имя домена при совпадающем Origin — 403", Code(rebind) == 403, $"код {Code(rebind)}");
            string own = Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/ws HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nOrigin: http://127.0.0.1:{port}\r\nUpgrade: websocket\r\n" +
                                                           "Connection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: " + rfcNonce + "\r\n\r\n"), 3000);
            Check("тот же запрос со своим Host — 101 с ключом по RFC", Code(own) == 101 && own.Contains("Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n"), $"код {Code(own)}");

            // CSP страницы разрешает WebSocket своего адреса.
            string page2 = Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/ HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"), 3000);
            Check("CSP страницы: connect-src 'self' ws://<Host>", Code(page2) == 200 && page2.Contains($"connect-src 'self' ws://127.0.0.1:{port};"));
            string evilHost = Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/ HTTP/1.1\r\nHost: x; script-src *\r\n\r\n"), 3000);
            Check("CSP: непроверенный Host не попадает в заголовок", Code(evilHost) == 200 && !evilHost.Contains("script-src *") && evilHost.Contains("connect-src 'self';"));

            // Закрытие сервера закрывает и WebSocket.
            Task.Run(async () =>
            {
                var c = new ClientWebSocket();
                c.Options.SetRequestHeader("Origin", origin);
                using (var t = new CancellationTokenSource(3000)) await c.ConnectAsync(uri, t.Token);
                await c.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t = "hello", token = tokenA })), WebSocketMessageType.Text, true, CancellationToken.None);
                var buf = new byte[256 * 1024];
                using (var t = new CancellationTokenSource(3000)) { WebSocketReceiveResult r; do r = await c.ReceiveAsync(buf, t.Token); while (!r.EndOfMessage); }
                var pending = c.ReceiveAsync(buf, CancellationToken.None);
                server.Dispose();
                bool closed = await Task.WhenAny(pending, Task.Delay(3000)) == pending;
                Check("остановка сервера закрывает WebSocket", closed && (pending.IsFaulted || pending.Result.MessageType == WebSocketMessageType.Close), $"{c.State} {c.CloseStatus}");
                c.Abort(); c.Dispose();
            }).GetAwaiter().GetResult();
            Check("после остановки порт свободен", Raw(port, "GET / HTTP/1.1\r\n\r\n"u8.ToArray(), 500).Length == 0);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            try { server?.Dispose(); } catch { }
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.AppExists = keepApps; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }

    // ───────────── Телефон для проверок (и для PanelHub.SelfTest) ─────────────

    /// <summary>Одобренный телефон в проверочном списке (Remote.TestFolder): его ключ.</summary>
    /// <summary>secure = false — ключ выдан как по http из сети (телефон помечается Exposed).</summary>
    internal static string TestPhone(string name, bool secure = true)
    {
        string id = Remote.RequestPair(name, "android", "127.0.0.1");
        Remote.Approve(id);
        return Remote.PairState(id, secure).Token;
    }

    /// <summary>WebSocket к проверочному серверу; org — заголовок Origin (null — без него).</summary>
    internal static async Task<ClientWebSocket> TestOpen(Uri uri, string org)
    {
        var c = new ClientWebSocket();
        c.Options.CollectHttpResponseDetails = true;
        if (org != null) c.Options.SetRequestHeader("Origin", org);
        using var t = new CancellationTokenSource(3000);
        await c.ConnectAsync(uri, t.Token);
        return c;
    }

    /// <summary>Гость (hello без ключа) с заданного адреса 127.0.0.x — так проверка видит гостей с разных адресов.</summary>
    internal static async Task<ClientWebSocket> TestGuestFrom(Uri uri, string origin, string ip)
    {
        var c = new ClientWebSocket();
        c.Options.SetRequestHeader("Origin", origin);
        // Обработчик не освобождается: соединение WebSocket остаётся его потоком до конца проверки.
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try { s.Bind(new IPEndPoint(IPAddress.Parse(ip), 0)); await s.ConnectAsync(ctx.DnsEndPoint, ct); return new NetworkStream(s, true); }
                catch { s.Dispose(); throw; }
            },
        };
        using var t = new CancellationTokenSource(3000);
        await c.ConnectAsync(uri, new HttpMessageInvoker(handler), t.Token);
        await TestSay(c, "{\"t\":\"hello\"}");
        return c;
    }

    internal static async Task TestSay(ClientWebSocket c, string text)
    {
        using var t = new CancellationTokenSource(2000);
        await c.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, t.Token);
    }

    /// <summary>Одно сообщение текстом или null; закрытие — null, код закрытия потом в c.CloseStatus. Через ms приём обрывает сокет.</summary>
    internal static async Task<string> TestHear(ClientWebSocket c, int ms)
    {
        var buf = new byte[256 * 1024];
        int have = 0;
        try
        {
            using var t = new CancellationTokenSource(ms);
            while (true)
            {
                var r = await c.ReceiveAsync(buf.AsMemory(have), t.Token);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                have += r.Count;
                if (r.EndOfMessage) return Encoding.UTF8.GetString(buf, 0, have);
            }
        }
        catch { return null; }
    }

    /// <summary>Соединение и вход ключом телефона (hello); первый ответ (state) читает вызывающий.</summary>
    internal static async Task<ClientWebSocket> TestLogin(Uri uri, string origin, string token)
    {
        var c = await TestOpen(uri, origin);
        await TestSay(c, JsonSerializer.Serialize(new { t = "hello", token }));
        return c;
    }

    internal static int Code(string response) => response.Length >= 12 && int.TryParse(response.AsSpan(9, 3), out int c) ? c : 0;

    internal static string Tail(string response) { int i = response.IndexOf("\r\n\r\n", StringComparison.Ordinal); return i < 0 ? "" : response[(i + 4)..]; }

    /// <summary>Сырой запрос к 127.0.0.1 и весь ответ текстом (пусто — соединение не удалось или сброшено).</summary>
    internal static string Raw(int port, byte[] request, int waitMs)
    {
        try
        {
            using var client = new TcpClient();
            if (!client.ConnectAsync(IPAddress.Loopback, port).Wait(1000)) return "";
            client.ReceiveTimeout = waitMs; client.SendTimeout = 2000;
            client.GetStream().Write(request);
            return ReadAll(client);
        }
        catch { return ""; }
    }

    private static string ReadAll(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            using var memory = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) memory.Write(buffer, 0, read);
            return Encoding.UTF8.GetString(memory.ToArray());
        }
        catch { return ""; }
    }
}
