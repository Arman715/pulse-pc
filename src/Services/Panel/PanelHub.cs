using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Отказ команды панели: текст уходит телефону в ack.error, Value — в ack.value (например, текущая раскладка).</summary>
public sealed class PanelError : Exception
{
    public object Value { get; }
    public PanelError(string message, object value = null) : base(message) { Value = value; }
}
/// <summary>Кто прислал команду: копия записи телефона (права), защищённый ли канал и соединение (для служб с сеансом на соединение: тачпад; null — не из соединения).</summary>
internal readonly record struct PanelCaller(RemoteDevice Device, bool Secure, object Conn = null);

/// <summary>
/// Обмен с телефоном по WebSocket (разбор B1). Телефон → ПК: sub (какие темы нужны), cmd (команда с номером → ack),
/// set (ползунок: канал, значение, seq → setack). ПК → телефон: state при входе, patch по темам, ack, setack.
///  • У соединения своя очередь отправки (до 256 сообщений); телефон не успевает читать — выбрасываются старые patch
///    той же темы (иначе — любой темы), ответы на команды остаются.
///  • Команды выполняются по очереди соединения в пуле, не в потоке сокета. Нажатия — не больше 5 в секунду на телефон.
///  • Ползунки — без лимита: на канал хранится только последнее значение (LatestCell), один поток применяет его не чаще
///    раза в 40 мс на канал. seq у телефона растёт; меньший или равный уже принятому (и после переподключения) не применяется.
///  • Темы готовятся, только пока на них кто-то подписан (Watched); «pc» — один общий таймер раз в 1 с.
///  • Раскладка: правка (layout.op или редактор на ПК) рассылается patch «layout» всем соединениям телефона-владельца
///    и patch «layout:&lt;телефон&gt;» подписанным на неё (редактору на этом компьютере).
///  • Редактор на ПК (PanelEditor, AttachEditor) — не телефон: только команды PanelEditor и темы layout:*, без press, set и звука;
///    управление с телефона и список телефонов его не закрывают; при изменении списка телефонов ему — patch «devices».
/// </summary>
public static class PanelHub
{
    /// <summary>
    /// JSON для телефона: кириллица как есть (иначе \uXXXX и сообщения в 3–6 раз длиннее). Сообщения идут не в HTML,
    /// поэтому мягкое экранирование безопасно.
    /// </summary>
    internal static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const int QueueMax = 256;
    private const int MaxMessageBytes = 64 * 1024;
    private const int PressesPerSecond = 5, LayoutOpsPerSecond = 10;
    private const int SliderGapMs = 40;
    private const int MaxPendingCommands = 32;
    private const int MaxTopics = 32;
    private const int PcPeriodMs = 1000;
    private const int AppsPage = 50;

    /// <summary>Как часто отмечать телефон на сервере, пока соединение молчит (счётчик сервера забывает адрес через 6 с).</summary>
    internal static int SeenMs = 3000;
    /// <summary>Откуда тема «pc» берёт показатели. Подменяется в самопроверке.</summary>
    internal static Func<LiveData> LiveSource = () => Remote.Host?.Live();
    /// <summary>Худший 1 % за 30 с по кадрам идущей игры (как у /d).</summary>
    internal static Func<double> Low1Source = () => Remote.Host?.GameFeed()?.Frames?.Recent(30, 10, 1).Low1Fps ?? double.NaN;

    /// <summary>Тема: латинские буквы, цифры, «.», «_», «-», до двух уточнений через «:» (level:mic:comms, layout:&lt;телефон&gt;).</summary>
    private static readonly Regex TopicRx = new(@"^[a-z0-9._-]{1,32}(:[A-Za-z0-9._-]{1,40}){0,2}$", RegexOptions.CultureInvariant);
    /// <summary>Канал ползунка: out, app:&lt;ключ&gt;, mic:&lt;устройство&gt;; ключ программы — имя процесса (буквы любого языка).</summary>
    private static readonly Regex ChRx = new(@"^[a-z0-9._-]{1,32}(:[\p{L}\p{N} ._-]{1,80})?$", RegexOptions.CultureInvariant);

    private sealed class Conn
    {
        /// <summary>Копия записи телефона; заменяется целиком при смене прав на компьютере.</summary>
        public volatile RemoteDevice Dev;
        public WebSocket Ws;
        public bool Secure;
        /// <summary>Соединение по TLS (PanelTls); защищённое не по TLS — с этого компьютера (кабель). TlsPort — порт TLS сервера для state.</summary>
        public bool Tls;
        public int TlsPort;
        /// <summary>Гость — телефон без ключа: только тема pc, команды и ползунки — отказ «Нужно разрешение на компьютере».</summary>
        public bool Guest;
        /// <summary>Редактор раскладок на этом компьютере (PanelEditor): не телефон, свои команды, темы только layout:*.</summary>
        public bool Editor;
        public CancellationToken Ct;
        public Action Seen;
        public long SeenAt;
        /// <summary>Подписки. Множество заменяется целиком, читается и пишется под Gate.</summary>
        public HashSet<string> Topics = new(StringComparer.Ordinal);
        /// <summary>
        /// Очередь отправки: тема (null — сообщение, которое нельзя терять: ack, setack, state, rights, layout) и текст.
        /// Под замком самой очереди, как и Dead и Patches.
        /// </summary>
        public readonly LinkedList<(string Topic, string Text)> Out = new();
        /// <summary>Неотправленный patch повторяющейся темы: на тему — не больше одного, новый заменяет его на месте.</summary>
        public readonly Dictionary<string, LinkedListNode<(string Topic, string Text)>> Patches = new(StringComparer.Ordinal);
        public readonly SemaphoreSlim Ready = new(0);
        public bool Dead;
        /// <summary>Компьютер сам закрывает соединение (управление выключено, телефон отключён, телефон не читает): код и причина.</summary>
        public readonly TaskCompletionSource<(int Code, string Reason)> End = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Команды соединения выполняются по очереди (правки раскладки зависят от порядка). Под замком Conn.</summary>
        public Task Chain = Task.CompletedTask;
        public int Pending;
        /// <summary>Телефону уже сказано, почему его ввод {t:"in"} не принят (patch «input»): больше не повторяем до нового сеанса.</summary>
        public volatile bool InputRefused;
        /// <summary>Задержка: номер и время (Stopwatch) последнего ping, последний замер, мс (-1 — ещё нет).</summary>
        public long PingN, PingAt;
        public volatile int LatencyMs = -1;
        /// <summary>Когда пришёл последний pong (Stopwatch); 0 — не приходил. Замер старше двух периодов ping считается устаревшим.</summary>
        public long PongAt;
    }

    private sealed record Cmd(PanelRight Need, bool Limited, Func<PanelCaller, JsonElement, object> Run);
    private sealed record SliderReg(string Prefix, PanelRight Need, Action<string, double> Apply);
    private readonly record struct SetValue(Conn From, double V, SliderReg Slider);

    private static readonly object Gate = new(), TimerGate = new(), LayoutGate = new(), ApplierGate = new();
    private static readonly List<Conn> conns = new();
    private static volatile string[] watched = Array.Empty<string>();
    private static volatile IReadOnlyCollection<string> watchedView = Array.AsReadOnly(Array.Empty<string>());
    /// <summary>Последний patch темы — новому подписчику сразу, не дожидаясь следующего. Только для нужных тем.</summary>
    private static readonly ConcurrentDictionary<string, string> lastPatch = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Cmd> commands = new(StringComparer.Ordinal);
    private static volatile SliderReg[] sliders = Array.Empty<SliderReg>();
    /// <summary>Последний принятый seq: телефон + "\n" + канал. Живёт дольше соединения — старое после переподключения не применится.</summary>
    private static readonly Dictionary<string, long> seqs = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Queue<long>> presses = new(StringComparer.Ordinal);
    /// <summary>Правки раскладки (layout.op) — свой счётчик: не больше LayoutOpsPerSecond в секунду с телефона.</summary>
    private static readonly Dictionary<string, Queue<long>> layoutOps = new(StringComparer.Ordinal);
    private static readonly LatestCell<SetValue> cell = new();
    private static readonly AutoResetEvent wake = new(false);
    private static volatile Thread applier;
    private static Timer pcTimer;
    private static Timer pingTimer;
    private static bool pingOn;
    private static long pingCount;
    /// <summary>Раз в сколько мс телефонам шлётся ping, пока задержка нужна (окно у человека открыто на странице с ней).</summary>
    internal static int PingPeriodMs = 5000;
    private static bool pcOn, pcLogged;
    private static int pcBusy;

    static PanelHub()
    {
        Register("layout.op", PanelRight.Buttons, false, LayoutOp);
        // Право нажатия зависит от плитки (PanelRights.NeedFor) — проверяет сама команда.
        Register("press", PanelRight.None, true, Press);
        Register("apps", PanelRight.Buttons, false, (_, a) => SearchApps(Str(a, "q"), Str(a, "group"), (int)Math.Clamp(Long(a, "skip"), 0, 100_000)));
        PanelLayouts.Changed += OnLayoutChanged;
        Remote.Changed += OnDevicesChanged;
        AudioWorker.Hook();         // ползунки out/app:/mic, команды audio.*, темы audio и level:<канал>
        PanelClip.Hook();           // буфер обмена: clip.set, clip.get (только защищённый канал)
        PanelInput.Hook();          // тачпад и клавиатура: input.start, input.stop и сообщения {t:"in"} (только защищённый канал)
        PanelInput.Ended += OnInputEnded;
        PanelInput.Warned += OnInputWarned;
        PanelTasks.Hook();          // диспетчер задач: тема tasks (раз в 2 с, пока подписаны), tasks.close, tasks.kill
        PanelFiles.Hook();          // файлы: тема files (папка и отданные на ПК), files.link; загрузка — POST up в PhoneServer
        PanelMedia.Hook();          // «Сейчас играет»: темы now, now:cover (раз в 1 с, пока подписаны), media.play, media.seek
        PanelWeather.Hook();        // погода: тема weather (запрос раз в 30 мин, пока подписаны)
        Obs.Hook();                 // OBS: темы obs, obs:stats, obs:audio, obs:meters, obs:shot (соединение — пока видны), obs.stream/record/scene/mute, ползунок obs:
    }

    // ───────────── Регистрация служб ─────────────

    /// <summary>Команда телефона {"t":"cmd","op":op,"args":…}. run выполняется в пуле; PanelError и любое исключение — ack ok:false с текстом.</summary>
    public static void Command(string op, PanelRight need, Func<RemoteDevice, JsonElement, object> run)
    {
        ArgumentException.ThrowIfNullOrEmpty(op);
        ArgumentNullException.ThrowIfNull(run);
        Register(op, need, false, (who, a) => run(who.Device, a));
    }

    /// <summary>Как Command, но службе нужен и канал, и соединение (PanelCaller: защищён ли, какое соединение).</summary>
    internal static void CommandFor(string op, PanelRight need, Func<PanelCaller, JsonElement, object> run) => Register(op, need, false, run);

    private static void Register(string op, PanelRight need, bool limited, Func<PanelCaller, JsonElement, object> run) => commands[op] = new Cmd(need, limited, run);

    /// <summary>Для проверок: убрать команду, зарегистрированную самопроверкой.</summary>
    internal static void ForgetCommand(string op) => commands.TryRemove(op, out _);

    /// <summary>Каналы ползунков по префиксу (out, app:, mic:): apply(канал, значение) вызывается в потоке ползунков.</summary>
    public static void Slider(string prefix, PanelRight need, Action<string, double> apply)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentNullException.ThrowIfNull(apply);
        lock (Gate) sliders = sliders.Where(s => s.Prefix != prefix).Append(new SliderReg(prefix, need, apply)).ToArray();
    }

    internal static void ForgetSlider(string prefix) { lock (Gate) sliders = sliders.Where(s => s.Prefix != prefix).ToArray(); }

    /// <summary>Какие темы сейчас кому-то нужны. Службы готовят только их.</summary>
    public static IReadOnlyCollection<string> Watched() => TestWatched?.Invoke() ?? watchedView;

    /// <summary>Только самопроверка служб (OBS, «Сейчас играет», погода): какие темы «нужны» без телефонов. null — настоящие подписки.</summary>
    internal static Func<IReadOnlyCollection<string>> TestWatched;
    /// <summary>Только самопроверка: как будто набор нужных тем изменился.</summary>
    internal static void TestRaiseWatched() { try { WatchedChanged?.Invoke(); } catch (Exception ex) { Log.Error("панель: смена нужных тем (проверка)", ex); } }

    /// <summary>
    /// Набор нужных тем изменился (после подписки, отписки или закрытия соединения; вне замков). Обработчик только
    /// ставит работу в свою очередь: он выполняется в потоке соединения.
    /// </summary>
    internal static event Action WatchedChanged;

    /// <summary>Разослать patch темы подписанным на неё. Никто не подписан — ничего не делается (даже JSON не собирается).</summary>
    public static void Publish(string topic, object data)
    {
        if (string.IsNullOrEmpty(topic) || Array.IndexOf(watched, topic) < 0) return;
        Send(topic, JsonSerializer.Serialize(new { t = "patch", topic, data }, Wire));
    }

    /// <summary>
    /// Как Publish, но данные — готовый JSON (частые маленькие темы, например уровень звука: без сборки объекта и
    /// сериализации на каждую рассылку). dataJson должен быть правильным JSON — его собирает сама служба.
    /// </summary>
    internal static void PublishJson(string topic, string dataJson)
    {
        if (string.IsNullOrEmpty(topic) || Array.IndexOf(watched, topic) < 0) return;
        Send(topic, string.Concat("{\"t\":\"patch\",\"topic\":", JsonSerializer.Serialize(topic, Wire), ",\"data\":", dataJson, "}"));
    }

    /// <summary>
    /// Настройка для всех телефонов (не тема: подписка не нужна, например ночной режим) — patch topic всем соединениям телефонов
    /// и гостей, без редакторов. Не теряется в очереди.
    /// </summary>
    internal static void Notice(string topic, object data)
    {
        Conn[] to;
        lock (Gate) to = conns.Where(c => !c.Editor).ToArray();
        if (to.Length == 0) return;
        string json = JsonSerializer.Serialize(new { t = "patch", topic, data }, Wire);
        foreach (var c in to) Enqueue(c, null, json);
    }

    private static void Send(string topic, string json)
    {
        lastPatch[topic] = json;
        var to = new List<Conn>(2);
        lock (Gate) foreach (var c in conns) if (c.Topics.Contains(topic)) to.Add(c);
        foreach (var c in to) Enqueue(c, topic, json);
    }

    /// <summary>Какие права нужны теме. Темы новых служб — сюда же; неизвестная тема прав не требует.</summary>
    internal static PanelRight NeedForTopic(string topic) => topic.Split(':')[0] switch
    {
        "audio" or "level" or "mix" => PanelRight.Sound,
        "obs" => PanelRight.Obs,
        "now" or "media" => PanelRight.Media,
        "tasks" => PanelRight.Tasks,
        "files" => PanelRight.Files,
        "clipboard" => PanelRight.Clipboard,
        _ => PanelRight.None,
    };

    // ───────────── Соединение ─────────────

    /// <summary>
    /// Обслуживать вошедший телефон, пока он не закроет соединение. Договор с PanelSocket.Run:
    ///  • d — копия записи телефона (права читаются отсюда, при смене прав на ПК — новая копия), secure — защищённый канал;
    ///  • отправки — только через PanelSocket.SendText; после отмены ct ничего не отправлять;
    ///  • приём — без токена (отмена приёма обрывает сокет): закрывающий кадр шлёт Run, ответный приходит сюда и завершает задачу;
    ///  • seen — отметка «на связи» в счётчике сервера: на каждое сообщение (не чаще раза в секунду) и раз в SeenMs в тишине;
    ///  • результат — код и причина закрытия, если соединение закрывает компьютер (0 — обычное закрытие): управление с телефона
    ///    выключено или телефон отключён — PanelSocket.CloseOff, телефон не читает — PanelSocket.CloseStuck.
    /// </summary>
    public static Task<(int Code, string Reason)> Attach(RemoteDevice d, WebSocket ws, bool secure, CancellationToken ct, Action seen = null, bool tls = false, int tlsPort = 0) =>
        Run(new Conn { Dev = d, Ws = ws, Secure = secure, Tls = tls, TlsPort = tlsPort, Ct = ct, Seen = seen });

    /// <summary>
    /// Гость — телефон без ключа (ещё не сопряжён): state{guest:true, rights:0, layout:null}, из тем — только «pc»,
    /// команды и ползунки — отказ. Управление с телефона и список телефонов на гостя не действуют: показатели видны всегда.
    /// Договор — как у Attach.
    /// </summary>
    public static Task<(int Code, string Reason)> AttachGuest(WebSocket ws, bool secure, CancellationToken ct, Action seen = null, bool tls = false, int tlsPort = 0) =>
        Run(new Conn { Dev = new RemoteDevice { Id = "", Name = "", Rights = 0 }, Guest = true, Ws = ws, Secure = secure, Tls = tls, TlsPort = tlsPort, Ct = ct, Seen = seen });

    /// <summary>
    /// Редактор раскладок на этом компьютере (вход проверил PanelSocket: loopback и ключ PanelEditor). state{editor:true, devices},
    /// команды — только PanelEditor.Allows, темы — только layout:*. Договор — как у Attach (без seen: редактор не телефон).
    /// </summary>
    public static Task<(int Code, string Reason)> AttachEditor(WebSocket ws, CancellationToken ct) =>
        Run(new Conn { Dev = new RemoteDevice { Id = "", Name = "", Rights = 0 }, Editor = true, Ws = ws, Secure = true, Ct = ct });

    private static async Task<(int Code, string Reason)> Run(Conn c)
    {
        Enqueue(c, null, StateJson(c));
        lock (Gate) conns.Add(c);
        // Управление выключили или телефон забыли, пока он входил: событие Remote.Changed уже прошло мимо этого соединения.
        if (!c.Guest && !c.Editor && !Live(c.Dev.Id)) Finish(c, PanelSocket.CloseOff, OffReason());
        _ = SendLoop(c);
        try { return await ReceiveLoop(c); }
        finally
        {
            // Отправку не ждём: если телефон перестал читать, она висит, пока Run не закроет сокет.
            lock (c.Out) { c.Dead = true; c.Out.Clear(); c.Patches.Clear(); }
            c.Ready.Release();
            lock (Gate) conns.Remove(c);
            PanelInput.Stop(c);         // обрыв или закрытие: всё нажатое с этого телефона отпускается
            Rewatch();
        }
    }

    /// <summary>Управление с телефона включено и телефон есть в списке.</summary>
    private static bool Live(string deviceId)
    {
        if (!Remote.Enabled) return false;
        try { return Remote.Devices().Any(x => x.Id == deviceId); } catch { return false; }
    }

    private static string OffReason() => Remote.Enabled ? L.T("телефон отключён на компьютере") : L.T("управление с телефона выключено");

    /// <summary>Снимок при входе: права, раскладка, data (темы приходят patch после sub), seq — последний принятый номер ползунка этого телефона.</summary>
    /// <remarks>
    /// guest — вошёл без ключа (тогда rights 0, layout null), lang — язык программы (ru, en): на нём страница пишет свои строки;
    /// host — имя компьютера (страница пишет «Пульс ПК на …» и показывает его сверху); night — ночной режим (PanelNight).
    /// secure — канал защищён (опасные права работают), via — как пришло соединение: cable (этот компьютер, кабель через adb),
    /// tls или wifi; tls — отпечаток сертификата и порт TLS: приложение Android запоминает их, только если страница пришла по кабелю.
    /// </remarks>
    private static string StateJson(Conn c)
    {
        var d = c.Dev;
        if (c.Editor)
            return JsonSerializer.Serialize(new { t = "state", editor = true, guest = false, rights = 0, layout = (object)null, devices = PanelEditor.Devices(), data = new Dictionary<string, object>(), seq = 0, lang = L.Code, host = System.Net.Dns.GetHostName() }, Wire);
        string via = c.Tls ? "tls" : c.Secure ? "cable" : "wifi";
        string fp = c.TlsPort > 0 ? PanelTls.Fingerprint : "";
        object tls = fp.Length > 0 ? new { fp, port = c.TlsPort } : null;
        object wake = c.Guest && !c.Secure ? null : WakeInfo();
        return c.Guest
            ? JsonSerializer.Serialize(new { t = "state", guest = true, rights = 0, layout = (object)null, data = new Dictionary<string, object>(), seq = 0, lang = L.Code, host = System.Net.Dns.GetHostName(), secure = c.Secure, via, tls, wake, night = PanelNight.Data() }, Wire)
            : JsonSerializer.Serialize(new { t = "state", guest = false, rights = (int)PanelRights.Of(d), layout = PanelLayouts.Load(d.Id), data = new Dictionary<string, object>(), seq = MaxSeq(d.Id), lang = L.Code, host = System.Net.Dns.GetHostName(), secure = c.Secure, via, tls, wake, night = PanelNight.Data() }, Wire);
    }

    private static object wakeInfo; private static long wakeAt;

    /// <summary>MAC и широковещательный адрес для кнопки «Включить компьютер» в приложении Android (null — не определились). Не чаще раза в минуту.</summary>
    private static object WakeInfo()
    {
        lock (Gate)
        {
            if (Environment.TickCount64 - wakeAt < 60_000 && wakeAt != 0) return wakeInfo;
            wakeAt = Environment.TickCount64;
            var (mac, bc) = Remote.WakeTarget();
            return wakeInfo = mac != null && bc != null ? new { mac, broadcast = bc } : null;
        }
    }

    /// <summary>Только проверочный сервер: открытые соединения телефонов и как они пришли (номер, гость, secure, via).</summary>
    internal static object[] TestChannels()
    {
        lock (Gate)
            return conns.Where(c => !c.Editor).Select(c => (object)new { id = c.Dev.Id, guest = c.Guest, secure = c.Secure, via = c.Tls ? "tls" : c.Secure ? "cable" : "wifi" }).ToArray();
    }

    /// <summary>Ответ гостю на команду или ползунок.</summary>
    private static string GuestRefusal() => L.T("Нужно разрешение на компьютере");

    /// <summary>
    /// Поставить сообщение в очередь соединения. topic — повторяющаяся тема (pc, уровни…): её неотправленный patch заменяется
    /// новым на месте, и телефон, который читает медленно, получает свежее, а не очередь старого. topic = null — сообщение,
    /// которое не теряется никогда (ack, setack, state, rights, layout); если в очереди их уже 256, телефон не читает —
    /// соединение закрывается (CloseStuck), страница переподключится и получит полный state.
    /// </summary>
    private static void Enqueue(Conn c, string topic, string text)
    {
        bool stuck = false;
        lock (c.Out)
        {
            if (c.Dead) return;
            if (topic != null && c.Patches.TryGetValue(topic, out var pending)) { pending.Value = (topic, text); return; }
            if (c.Out.Count >= QueueMax) stuck = true;
            else
            {
                var added = c.Out.AddLast((topic, text));
                if (topic != null) c.Patches[topic] = added;
            }
        }
        if (stuck) { Finish(c, PanelSocket.CloseStuck, L.T("телефон не успевает принимать")); return; }
        c.Ready.Release();
    }

    /// <summary>Закрыть соединение со стороны компьютера: ReceiveLoop заканчивается, PanelSocket.Run шлёт закрывающий кадр с этим кодом.</summary>
    private static void Finish(Conn c, int code, string reason)
    {
        lock (c.Out) { c.Dead = true; c.Out.Clear(); c.Patches.Clear(); }
        c.End.TrySetResult((code, reason));
        c.Ready.Release();
    }

    private static async Task SendLoop(Conn c)
    {
        try
        {
            while (true)
            {
                await c.Ready.WaitAsync(c.Ct);
                while (true)
                {
                    string text;
                    lock (c.Out)
                    {
                        if (c.Dead) return;
                        if (c.Out.Count == 0) break;
                        var first = c.Out.First;
                        text = first.Value.Text;
                        if (first.Value.Topic != null) c.Patches.Remove(first.Value.Topic);
                        c.Out.RemoveFirst();
                    }
                    // Идущую отправку токеном не прерываем (это оборвало бы сокет до закрывающего кадра) — только не начинаем новую.
                    if (c.Ct.IsCancellationRequested || !await PanelSocket.SendText(c.Ws, text, CancellationToken.None))
                    {
                        lock (c.Out) { c.Dead = true; c.Out.Clear(); c.Patches.Clear(); }
                        return;
                    }
                }
            }
        }
        catch { }       // отмена ct: соединение закрывает PanelSocket
    }

    private sealed class Reader { public byte[] Buf = new byte[4096]; }

    /// <summary>Одно сообщение: текст; "" — двоичный кадр (пока пропускается); null — закрытие, обрыв или больше 64 КБ.</summary>
    private static async Task<string> Read(WebSocket ws, Reader r)
    {
        int have = 0;
        try
        {
            while (true)
            {
                if (have == r.Buf.Length)
                {
                    if (r.Buf.Length >= MaxMessageBytes) return null;
                    Array.Resize(ref r.Buf, Math.Min(r.Buf.Length * 2, MaxMessageBytes));
                }
                var res = await ws.ReceiveAsync(r.Buf.AsMemory(have), CancellationToken.None);
                if (res.MessageType == WebSocketMessageType.Close) return null;
                have += res.Count;
                if (!res.EndOfMessage) continue;
                return res.MessageType == WebSocketMessageType.Text ? Encoding.UTF8.GetString(r.Buf, 0, have) : "";
            }
        }
        catch { return null; }
    }

    /// <summary>Читать до закрытия телефоном (0, "") или до Finish (код компьютера). Приём не отменяется: его завершает Run, закрыв сокет.</summary>
    private static async Task<(int Code, string Reason)> ReceiveLoop(Conn c)
    {
        var reader = new Reader();
        var recv = Read(c.Ws, reader);
        var tick = Task.Delay(SeenMs);
        while (true)
        {
            var done = await Task.WhenAny(recv, tick, c.End.Task);
            if (done == c.End.Task) return c.End.Task.Result;
            if (done == tick) { MarkSeen(c, true); tick = Task.Delay(SeenMs); continue; }
            string text = await recv;
            if (text == null) return c.End.Task.IsCompleted ? c.End.Task.Result : (0, "");
            MarkSeen(c, false);
            if (text.Length > 0)
            {
                try { Handle(c, text); }
                catch (Exception ex) { Log.Error("панель: сообщение телефона", ex); }
            }
            recv = Read(c.Ws, reader);
        }
    }

    private static void MarkSeen(Conn c, bool idle)
    {
        if (c.Seen == null) return;
        long now = Environment.TickCount64;
        if (!idle && now - c.SeenAt < 1000) return;
        c.SeenAt = now;
        try { c.Seen(); } catch { }
    }

    private static void Handle(Conn c, string text)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return; }
        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return;
            switch (Str(r, "t"))
            {
                case "sub": OnSub(c, r); break;
                case "cmd": OnCmd(c, r); break;
                case "set": OnSet(c, r); break;
                case "in": OnInput(c, r); break;
                case "pong": OnPong(c, r); break;
            }
        }
    }

    private static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
    private static long Long(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long x) ? x : 0;
    private static bool Bool(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

    // ───────────── Подписки и темы ─────────────

    /// <summary>{"t":"sub","topics":[…]} — полный список нужных тем (не добавка). Темы без права пропускаются.</summary>
    private static void OnSub(Conn c, JsonElement r)
    {
        if (!r.TryGetProperty("topics", out var list) || list.ValueKind != JsonValueKind.Array) return;
        var want = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in list.EnumerateArray())
        {
            if (want.Count >= MaxTopics) break;
            if (e.ValueKind == JsonValueKind.String && e.GetString() is { } t && TopicRx.IsMatch(t) && TopicAllowed(c, t)) want.Add(t);
        }
        SubRace?.Invoke();
        HashSet<string> old;
        lock (Gate)
        {
            // Права могли урезать между проверкой выше и замком (OnDevicesChanged сначала меняет c.Dev, потом под Gate
            // снимает лишние темы): проверяем ещё раз по текущей записи, иначе снятая тема вернулась бы.
            want.RemoveWhere(t => !TopicAllowed(c, t));
            old = c.Topics; c.Topics = want;
        }
        Rewatch();
        foreach (var t in want)
            if (!old.Contains(t) && lastPatch.TryGetValue(t, out var json)) Enqueue(c, t, json);
        // Редактору — сразу текущая раскладка новой темы layout:<телефон>. Под LayoutGate: следующая рассылка правки
        // (OnLayoutChanged) встанет в очередь после снимка и будет не старее его.
        if (c.Editor)
            foreach (var t in want)
            {
                string dev = t["layout:".Length..];
                if (old.Contains(t) || !PanelEditor.Known(dev)) continue;
                lock (LayoutGate) Enqueue(c, null, JsonSerializer.Serialize(new { t = "patch", topic = t, data = PanelLayouts.Load(dev) }, Wire));
            }
    }

    /// <summary>Для проверки: вызывается в OnSub между первой проверкой тем и записью под замком.</summary>
    internal static Action SubRace;

    private static bool TopicAllowed(Conn c, string topic)
    {
        // Раскладку чужого телефона видит только редактор на этом компьютере (защищённый канал).
        if (c.Guest) return topic == "pc";      // гость видит только показатели
        if (c.Editor) return topic.StartsWith("layout:", StringComparison.Ordinal);     // редактор — только раскладки
        // Телефон — только своя раскладка, даже по защищённому каналу: чужие раскладки смотрит редактор на этом компьютере.
        if (topic.StartsWith("layout:", StringComparison.Ordinal)) return topic == "layout:" + c.Dev.Id;
        return PanelRights.Allowed(c.Dev, NeedForTopic(topic), c.Secure);
    }

    private static void Rewatch()
    {
        string[] now;
        lock (Gate)
        {
            var all = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in conns) all.UnionWith(c.Topics);
            now = all.ToArray();
            watched = now;
            watchedView = Array.AsReadOnly(now);
        }
        foreach (var k in lastPatch.Keys) if (Array.IndexOf(now, k) < 0) lastPatch.TryRemove(k, out _);
        SyncPcTimer();
        try { WatchedChanged?.Invoke(); } catch (Exception ex) { Log.Error("панель: смена нужных тем", ex); }
    }

    // ───────────── Задержка ─────────────

    /// <summary>
    /// Нужна ли задержка до телефонов (включают, пока открыта страница, где её показывают): пока on, раз в 5 с каждому соединению
    /// уходит {"t":"ping","n":число}, телефон отвечает {"t":"pong","n":…}. Выключено — ничего не шлётся.
    /// </summary>
    public static void SetPingWanted(bool on) => SetPingWanted("phone", on);

    private static readonly HashSet<string> pingOwners = new();

    /// <summary>Замер идёт, пока он нужен хотя бы одному владельцу («phone» — раздел окна программы, «capsule» — вкладка капсулы).</summary>
    public static void SetPingWanted(string owner, bool on)
    {
        lock (TimerGate)
        {
            if (on) pingOwners.Add(owner ?? ""); else pingOwners.Remove(owner ?? "");
            on = pingOwners.Count > 0;
            if (on == pingOn) return;
            pingOn = on;
            if (on) { pingTimer ??= new Timer(_ => PingTick(), null, Timeout.Infinite, Timeout.Infinite); pingTimer.Change(0, PingPeriodMs); }
            else
            {
                pingTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                lock (Gate) foreach (var c in conns) { c.LatencyMs = -1; Interlocked.Exchange(ref c.PongAt, 0); }
            }
        }
    }

    /// <summary>Задержка соединения или -1: замера нет или последний pong старше двух периодов ping (телефон замолчал).</summary>
    private static int FreshMs(Conn c)
    {
        int ms = c.LatencyMs;
        long at = Interlocked.Read(ref c.PongAt);
        if (ms < 0 || at == 0) return -1;
        return System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds > 2.0 * PingPeriodMs ? -1 : ms;
    }

    private static void PingTick()
    {
        try
        {
            Conn[] to;
            lock (Gate) to = conns.Where(c => !c.Editor).ToArray();
            foreach (var c in to)
            {
                long n = Interlocked.Increment(ref pingCount);
                c.PingAt = System.Diagnostics.Stopwatch.GetTimestamp();
                c.PingN = n;
                Enqueue(c, "ping", "{\"t\":\"ping\",\"n\":" + n + "}");
            }
        }
        catch (Exception ex) { Log.Error("панель: ping", ex); }
    }

    private static void OnPong(Conn c, JsonElement r)
    {
        long n = Long(r, "n");
        if (n == 0 || n != c.PingN) return;
        c.LatencyMs = (int)Math.Max(0, System.Diagnostics.Stopwatch.GetElapsedTime(c.PingAt).TotalMilliseconds);
        Interlocked.Exchange(ref c.PongAt, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    /// <summary>Последняя задержка до каждого соединения телефона: имя, канал (wifi / tls / cable), мс. Без замера — не попадает.</summary>
    public static IReadOnlyList<(string Device, string Via, int Ms)> Latency()
    {
        lock (Gate)
            return conns.Where(c => !c.Editor && FreshMs(c) >= 0)
                .Select(c => (c.Dev.Name ?? "", c.Tls ? "tls" : c.Secure ? "cable" : "wifi", FreshMs(c))).ToList();
    }

    /// <summary>
    /// Открытые соединения телефонов для схемы связи в разделе «Телефон»: номер телефона (у гостя пусто), гость, канал
    /// (wifi / tls / cable) и последняя задержка, мс (-1 — замера ещё нет). Редактор раскладок на ПК не входит.
    /// </summary>
    public static IReadOnlyList<(string Id, bool Guest, string Via, int Ms)> Links()
    {
        lock (Gate)
            return conns.Where(c => !c.Editor).Select(c => (c.Guest ? "" : c.Dev.Id ?? "", c.Guest, c.Tls ? "tls" : c.Secure ? "cable" : "wifi", FreshMs(c))).ToList();
    }

    internal static bool PingOn { get { lock (TimerGate) return pingOn; } }

    internal static bool PcTimerOn { get { lock (TimerGate) return pcOn; } }

    /// <summary>Один таймер на все соединения; решение — по текущему watched, поэтому последний вызов всегда прав.</summary>
    private static void SyncPcTimer()
    {
        lock (TimerGate)
        {
            bool on = Array.IndexOf(watched, "pc") >= 0;
            if (on == pcOn) return;
            pcOn = on;
            if (on) { pcTimer ??= new Timer(_ => PcTick(), null, Timeout.Infinite, Timeout.Infinite); pcTimer.Change(0, PcPeriodMs); }
            else pcTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private static void PcTick()
    {
        if (Interlocked.Exchange(ref pcBusy, 1) == 1) return;
        try { if (Array.IndexOf(watched, "pc") >= 0) Publish("pc", PcData()); }
        catch (Exception ex) { if (!pcLogged) { pcLogged = true; Log.Error("панель: показатели для телефона", ex); } }
        finally { Volatile.Write(ref pcBusy, 0); }
    }

    /// <summary>Показатели темы «pc» — те же поля, что у /d (null — показания нет).</summary>
    private static object PcData()
    {
        var d = LiveSource?.Invoke() ?? new LiveData();
        var disk = SystemDrive();
        double low = double.NaN;
        try { if (d.Recording) low = Low1Source?.Invoke() ?? double.NaN; } catch { }
        // Осторожный режим идущей записи (античит уровня ядра или выбор человека) — FPS не считается.
        bool nofps = d.Recording && (CautiousMode.Current?.Cautious ?? SessionRecorder.SkipsFps(d.Game ?? ""));
        return new
        {
            rec = d.Recording, game = d.Game ?? "", nofps, sec = Num(d.SessionSeconds, 0),
            fps = Num(d.Fps, 0), low = Num(low, 0),
            cpu = Num(d.CpuLoad, 0), cpuT = Num(Afterburner.CpuTempC(), 0),
            gpu = Num(d.GpuLoad, 0), gpuT = Num(d.GpuTemp, 0),
            vram = Num(d.VramUsedGb, 1), ramF = Num(d.RamFreeGb, 1), ramT = Num(d.RamTotalGb, 1),
            ping = Num(d.PingMs, 0),
            diskF = disk.F, diskT = disk.T,
        };
    }

    private static readonly object DiskGate = new();
    private static long diskAt;
    private static (double? F, double? T) diskCache;

    /// <summary>Свободно и всего на системном диске, ГБ (DriveInfo, без обхода папок), раз в 30 с; нет — null.</summary>
    private static (double? F, double? T) SystemDrive()
    {
        lock (DiskGate)
        {
            long now = Environment.TickCount64;
            if (diskAt != 0 && now - diskAt < 30000) return diskCache;
            diskAt = now;
            try
            {
                var di = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                diskCache = di.IsReady ? (Math.Round(di.AvailableFreeSpace / 1073741824.0, 1), Math.Round(di.TotalSize / 1073741824.0, 1)) : (null, null);
            }
            catch { diskCache = (null, null); }
            return diskCache;
        }
    }

    private static double? Num(double v, int digits) => double.IsFinite(v) ? Math.Round(v, digits) : null;

    /// <summary>Правка раскладки (с телефона или из редактора на ПК): всем соединениям владельца и подписанным на layout:&lt;телефон&gt;.</summary>
    private static void OnLayoutChanged(string deviceId, long rev)
    {
        string editor = "layout:" + deviceId;
        lock (Gate) if (!conns.Any(c => IsOwner(c, deviceId) || c.Topics.Contains(editor))) return;
        // Раскладка читается не в потоке правки (это может быть поток интерфейса редактора).
        Task.Run(() =>
        {
            try
            {
                // Под замком по очереди: каждая следующая рассылка читает раскладку не старее предыдущей.
                lock (LayoutGate)
                {
                    Conn[] owners, editors;
                    lock (Gate)
                    {
                        owners = conns.Where(c => IsOwner(c, deviceId)).ToArray();
                        editors = conns.Where(c => c.Topics.Contains(editor)).ToArray();
                    }
                    if (owners.Length == 0 && editors.Length == 0) return;
                    var layout = PanelLayouts.Load(deviceId);
                    if (owners.Length > 0)
                    {
                        string json = JsonSerializer.Serialize(new { t = "patch", topic = "layout", data = layout }, Wire);
                        foreach (var c in owners) Enqueue(c, null, json);
                    }
                    if (editors.Length > 0)
                    {
                        string json = JsonSerializer.Serialize(new { t = "patch", topic = editor, data = layout }, Wire);
                        foreach (var c in editors) Enqueue(c, null, json);
                    }
                }
            }
            catch (Exception ex) { Log.Error("панель: рассылка раскладки", ex); }
        });
    }

    private static bool IsOwner(Conn c, string deviceId) => !c.Guest && !c.Editor && c.Dev.Id == deviceId;

    /// <summary>
    /// Список телефонов или настройка поменялись на ПК. Управление с телефона выключено или телефон отключён («Отключить») —
    /// соединение закрывается с кодом CloseOff, страница не переподключается. Иначе — новая копия записи; если права другие,
    /// лишние подписки снимаются и телефону уходит patch «rights».
    /// </summary>
    private static void OnDevicesChanged()
    {
        Conn[] list, editors;
        // Гостей ни настройка, ни список телефонов не касаются; редакторы получают новый список телефонов.
        lock (Gate) { list = conns.Where(c => !c.Guest && !c.Editor).ToArray(); editors = conns.Where(c => c.Editor).ToArray(); }
        if (list.Length == 0 && editors.Length == 0) return;
        List<RemoteDevice> devs;
        try { devs = Remote.Devices(); } catch { devs = null; }
        if (editors.Length > 0 && devs != null)
        {
            string json;
            try { json = JsonSerializer.Serialize(new { t = "patch", topic = "devices", data = PanelEditor.Devices() }, Wire); }
            catch (Exception ex) { Log.Error("панель: список телефонов для редактора", ex); json = null; }
            if (json != null) foreach (var c in editors) Enqueue(c, null, json);
        }
        if (list.Length == 0) return;
        bool on = Remote.Enabled, rewatch = false;
        if (devs == null && on) return;         // список не прочитался — ничего не решаем
        foreach (var c in list)
        {
            var old = c.Dev;
            var fresh = devs?.FirstOrDefault(x => x.Id == old.Id);
            if (!on || fresh == null)
            {
                c.Dev = new RemoteDevice { Id = old.Id, Name = old.Name, Kind = old.Kind, Rights = 0 };
                Finish(c, PanelSocket.CloseOff, on ? L.T("телефон отключён на компьютере") : L.T("управление с телефона выключено"));
                continue;
            }
            c.Dev = fresh;
            // Ключ телефона заменён по защищённому каналу: его соединения по http из сети закрываются (ключ там больше не годится).
            if (fresh.Secured && !c.Secure && !c.Guest) { Finish(c, PanelSocket.CloseInsecure, L.T("нужен защищённый канал")); continue; }
            if (PanelRights.Of(fresh) == PanelRights.Of(old) && fresh.Exposed == old.Exposed) continue;
            PanelInput.Revalidate(c, fresh, c.Secure);      // право «Тачпад» сняли — сеанс кончается, всё отпускается
            lock (Gate) c.Topics = new HashSet<string>(c.Topics.Where(t => TopicAllowed(c, t)), StringComparer.Ordinal);
            rewatch = true;
            Enqueue(c, null, JsonSerializer.Serialize(new { t = "patch", topic = "rights", data = (int)PanelRights.Of(fresh) }, Wire));
        }
        if (rewatch) Rewatch();
    }

    // ───────────── Тачпад и клавиатура ─────────────

    /// <summary>{"t":"in", …} — ввод тачпада (PanelInput), без ответа. Не принят — один раз patch «input» {on:false, reason}.</summary>
    private static void OnInput(Conn c, JsonElement r)
    {
        if (c.Guest || c.Editor) return;
        string refusal = PanelInput.Handle(c, c.Dev, c.Secure, r);
        if (refusal == null || c.InputRefused) return;
        c.InputRefused = true;
        Enqueue(c, null, JsonSerializer.Serialize(new { t = "patch", topic = "input", data = new { on = false, reason = refusal } }, Wire));
    }

    /// <summary>Компьютер закончил сеанс тачпада (Стоп, право сняли, игра с античитом): телефону причина.</summary>
    private static void OnInputEnded(object conn, string reason)
    {
        if (conn is not Conn c) return;
        c.InputRefused = true;
        Enqueue(c, null, JsonSerializer.Serialize(new { t = "patch", topic = "input", data = new { on = false, reason } }, Wire));
    }

    /// <summary>Часть ввода не пропущена (окно администратора или Пульс ПК): сеанс идёт, телефону — заметка.</summary>
    private static void OnInputWarned(object conn, string note)
    {
        if (conn is not Conn c) return;
        Enqueue(c, null, JsonSerializer.Serialize(new { t = "patch", topic = "input", data = new { on = true, note } }, Wire));
    }

    // ───────────── Команды ─────────────

    private static void OnCmd(Conn c, JsonElement r)
    {
        long id = Long(r, "id");
        string op = Str(r, "op");
        if (c.Guest) { Ack(c, id, false, null, GuestRefusal()); return; }
        Cmd cmd;
        // Редактор: только свои команды (PanelEditor), без права телефона; press, звук и прочее — отказ без выполнения.
        if (c.Editor)
        {
            if (!PanelEditor.Allows(op)) { Ack(c, id, false, null, PanelEditor.Refusal(op)); return; }
            cmd = new Cmd(PanelRight.None, false, (_, a) => PanelEditor.Run(op, a));
        }
        else if (!commands.TryGetValue(op, out cmd)) { Ack(c, id, false, null, L.T("Такой команды нет.")); return; }
        if (cmd.Limited && !AllowPress(c.Dev.Id)) { Ack(c, id, false, null, L.T("Слишком часто.")); return; }
        // Каждая правка раскладки пишет файл и рассылается всем соединениям владельца — не чаще 10 в секунду (редакторы — один счётчик).
        if (op == "layout.op" && !Allow(layoutOps, c.Editor ? "editor" : c.Dev.Id, LayoutOpsPerSecond)) { Ack(c, id, false, null, L.T("Слишком часто.")); return; }
        if (Interlocked.Increment(ref c.Pending) > MaxPendingCommands)
        {
            Interlocked.Decrement(ref c.Pending);
            Ack(c, id, false, null, L.T("Компьютер занят: слишком много команд подряд."));
            return;
        }
        var args = r.TryGetProperty("args", out var a) ? a.Clone() : default;
        lock (c)
            c.Chain = c.Chain.ContinueWith(_ =>
            {
                try { Exec(c, id, op, cmd, args); }
                finally { Interlocked.Decrement(ref c.Pending); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private static void Exec(Conn c, long id, string op, Cmd cmd, JsonElement args)
    {
        lock (c.Out) if (c.Dead) return;
        // Вторая линия защиты: управление выключили, а событие ещё не закрыло соединение. Редактора это не касается.
        if (!c.Editor && !Remote.Enabled) { Ack(c, id, false, null, L.T("управление с телефона выключено")); return; }
        var who = new PanelCaller(c.Dev, c.Secure, c);
        if (op == "input.start") c.InputRefused = false;        // новый сеанс тачпада: о новом отказе снова скажем
        if (PanelRights.Refusal(who.Device, cmd.Need, who.Secure) is { } refused) { Ack(c, id, false, null, refused); return; }
        object value;
        try { value = cmd.Run(who, args); }
        catch (PanelError e) { Ack(c, id, false, e.Value, e.Message); return; }
        catch (Exception e) { Log.Error("панель: команда " + op, e); Ack(c, id, false, null, e.Message); return; }
        Ack(c, id, true, value, null);
    }

    private static void Ack(Conn c, long id, bool ok, object value, string error)
    {
        string json;
        try
        {
            json = ok ? JsonSerializer.Serialize(new { t = "ack", id, ok, value }, Wire)
                : value != null ? JsonSerializer.Serialize(new { t = "ack", id, ok, error, value }, Wire)
                : JsonSerializer.Serialize(new { t = "ack", id, ok, error }, Wire);
        }
        catch (Exception ex)
        {
            Log.Error("панель: ответ на команду", ex);
            json = JsonSerializer.Serialize(new { t = "ack", id, ok = false, error = L.T("Не получилось — подробности в журнале программы.") }, Wire);
        }
        Enqueue(c, null, json);
    }

    /// <summary>Не больше 5 нажатий в секунду с телефона — свой счётчик, ползунки его не тратят.</summary>
    private static bool AllowPress(string device) => Allow(presses, device, PressesPerSecond);

    /// <summary>Скользящее окно в 1 с: не больше max событий на телефон.</summary>
    private static bool Allow(Dictionary<string, Queue<long>> table, string device, int max)
    {
        lock (table)
        {
            if (!table.TryGetValue(device, out var q)) table[device] = q = new Queue<long>();
            long now = Environment.TickCount64;
            while (q.Count > 0 && now - q.Peek() >= 1000) q.Dequeue();
            if (q.Count >= max) return false;
            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>press {tile, page?, confirm?}: действие плитки-кнопки через RemoteActions. Сон и выключение — сначала value.confirm.</summary>
    private static object Press(PanelCaller who, JsonElement a)
    {
        string id = Str(a, "tile"), page = Str(a, "page");
        var layout = PanelLayouts.Load(who.Device.Id);
        // Номер плитки уникален на странице; страница из запроса — первой.
        var tile = layout.Pages.OrderBy(p => p.Id == page ? 0 : 1).SelectMany(p => p.Portrait.Concat(p.Landscape)).FirstOrDefault(t => t.Id == id);
        if (tile == null) throw new PanelError(L.T("Такой плитки нет."));
        if (!PanelRights.Allowed(who.Device, PanelRights.NeedFor(tile), who.Secure)) throw new PanelError(L.T("Нет права на это действие."));
        if (tile.Type != "button" || tile.Do == null) throw new PanelError(L.T("Плитка не нажимается."));
        if (tile.Missing) throw new PanelError(L.T("Программы нет на компьютере — выберите её заново."));
        var button = new RemoteButton { Id = tile.Id, Label = tile.Opt.GetValueOrDefault("label") ?? tile.Id, Do = tile.Do };
        var r = RemoteActions.Run(button, who.Device, Bool(a, "confirm"));
        if (!r.Ok && !r.NeedConfirm) throw new PanelError(r.Text);
        return new { text = r.Text, confirm = r.NeedConfirm };
    }

    /// <summary>layout.op {rev, op}: правка раскладки своего телефона → value {rev}. Отказ — ack ok:false (error "stale" при старом rev), в value текущая раскладка и ошибки плиток.</summary>
    private static object LayoutOp(PanelCaller who, JsonElement a) => ApplyLayoutOp(who.Device.Id, a);

    /// <summary>Правка раскладки телефона deviceId по args {rev, op} — общая для телефона (свой) и редактора на ПК (любой).</summary>
    internal static object ApplyLayoutOp(string deviceId, JsonElement a)
    {
        PanelOp op = null;
        try { if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.Object) op = o.Deserialize<PanelOp>(Wire); }
        catch (Exception) { op = null; }
        var r = PanelLayouts.Apply(deviceId, Long(a, "rev"), op);
        if (!r.Ok) throw new PanelError(r.Error, new { layout = r.Layout, tileErrors = r.TileErrors });
        return new { rev = r.Layout.Rev };      // сама раскладка приходит patch «layout» всем соединениям владельца
    }

    /// <summary>
    /// apps {q, group, skip}: программы для кнопки, по 50 — из готового снимка AppCatalog (запрос список не собирает).
    /// Поиск по имени без учёта регистра, ё = е; group: games, apps, open, store, start, installed, custom или все.
    /// Первая страница без поиска — это открытый выбор программы: каталог пересобирается в фоне, если он старше 10 минут.
    /// </summary>
    internal static object SearchApps(string q, string group, int skip)
    {
        if (skip == 0 && q.Length == 0) AppCatalog.Rebuild();
        var (items, total) = AppCatalog.Search(q, group, skip, AppsPage);
        return new
        {
            total, skip,
            items = items.Select(x => new { id = x.Id, name = x.Name, from = x.Group, game = x.Group == "game", open = x.IsOpen, icon = x.Icon != "" }).ToList(),
        };
    }

    // ───────────── Ползунки ─────────────

    /// <summary>{"t":"set","ch":…,"v":…,"seq":…}: значение кладётся в ячейку канала, применяет поток ползунков.</summary>
    private static void OnSet(Conn c, JsonElement r)
    {
        string ch = Str(r, "ch");
        long seq = Long(r, "seq");
        if (!ChRx.IsMatch(ch) || !r.TryGetProperty("v", out var vv) || vv.ValueKind != JsonValueKind.Number || !vv.TryGetDouble(out double v) || !double.IsFinite(v)) return;
        SliderReg s = null;
        foreach (var x in sliders)
            if (ch.StartsWith(x.Prefix, StringComparison.Ordinal) && (s == null || x.Prefix.Length > s.Prefix.Length)) s = x;
        if (c.Guest) { SetAck(c, ch, seq, v, GuestRefusal()); return; }
        if (c.Editor) { SetAck(c, ch, seq, v, PanelEditor.Refusal("set")); return; }
        if (s == null) { SetAck(c, ch, seq, v, L.T("Нет такого ползунка.")); return; }
        if (!PanelRights.Allowed(c.Dev, s.Need, c.Secure)) { SetAck(c, ch, seq, v, L.T("Нет права на это действие.")); return; }
        if (!Remote.Enabled) { SetAck(c, ch, seq, v, L.T("управление с телефона выключено")); return; }
        string key = c.Dev.Id + "\n" + ch;
        // Проверка seq и запись в ячейку — одним шагом: иначе второе соединение того же телефона со старым seq
        // могло бы записать своё значение поверх более нового.
        lock (seqs)
        {
            if (seqs.TryGetValue(key, out long last) && seq <= last) return;     // опоздавшее или старое после переподключения
            seqs[key] = seq;
            cell.Put(ch, new SetValue(c, v, s), seq);
        }
        StartApplier();
        wake.Set();
    }

    private static long MaxSeq(string device)
    {
        string head = device + "\n";
        long max = 0;
        lock (seqs) foreach (var (k, v) in seqs) if (v > max && k.StartsWith(head, StringComparison.Ordinal)) max = v;
        return max;
    }

    private static void SetAck(Conn c, string ch, long seq, double v, string error) =>
        Enqueue(c, null, error == null ? JsonSerializer.Serialize(new { t = "setack", ch, seq, v }, Wire)
                                       : JsonSerializer.Serialize(new { t = "setack", ch, seq, v, error }, Wire));

    private static void StartApplier()
    {
        if (applier != null) return;
        lock (ApplierGate)
        {
            if (applier != null) return;
            var t = new Thread(ApplyLoop) { IsBackground = true, Name = "Панель: ползунки" };
            t.Start();
            applier = t;
        }
    }

    /// <summary>
    /// Поток ползунков: спит, пока ячейки пусты. Канал, применённый меньше 40 мс назад, ждёт своей очереди;
    /// за это время его значение может смениться — применится последнее. setack — тому соединению, чьё значение применено.
    /// Поток не умирает: любая ошибка прохода пишется в журнал (не чаще раза в минуту), и поток продолжает после паузы.
    /// </summary>
    private static void ApplyLoop()
    {
        long loggedAt = -120_000;
        while (true)
        {
            try { ApplyPass(); }
            catch (Exception ex)
            {
                // Взятые, но не применённые значения — обратно в ячейки (если новых не пришло): последнее положение не теряется.
                while (work.TryDequeue(out var w)) cell.PutBack(w.Ch, w.S, w.Seq);
                long now = Environment.TickCount64;
                if (now - loggedAt > 60_000) { loggedAt = now; Log.Error("панель: поток ползунков", ex); }
                Thread.Sleep(SliderGapMs);       // не крутиться, если ошибка повторяется
            }
        }
    }

    /// <summary>Для самопроверки: вызывается в начале прохода потока ползунков (бросает — проверка, что поток живёт дальше).</summary>
    internal static Action SliderFault;

    // Только поток ползунков.
    private static readonly Dictionary<string, long> lastAt = new(StringComparer.Ordinal);
    private static readonly Queue<(string Ch, SetValue S, long Seq)> work = new();

    /// <summary>Один проход: применить всё, чему пора, и уснуть до следующего значения или срока.</summary>
    private static void ApplyPass()
    {
        long gap = Stopwatch.Frequency * SliderGapMs / 1000;
        while (cell.TryTake(out var tch, out var tv, out long tseq)) work.Enqueue((tch, tv, tseq));
        SliderFault?.Invoke();
        long next = long.MaxValue;
        while (work.TryDequeue(out var w))
        {
            var (ch, sv, seq) = w;
            if (lastAt.TryGetValue(ch, out long at) && Stopwatch.GetTimestamp() - at < gap)
            {
                cell.PutBack(ch, sv, seq);
                next = Math.Min(next, at + gap);
                continue;
            }
            string err = null;
            try { sv.Slider.Apply(ch, sv.V); }
            catch (Exception ex) { Log.Error("панель: ползунок " + ch, ex); err = L.T("Не получилось — подробности в журнале программы."); }
            lastAt[ch] = Stopwatch.GetTimestamp();
            SetAck(sv.From, ch, seq, sv.V, err);
        }
        if (lastAt.Count > 256)
        {
            long old = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
            foreach (var k in lastAt.Where(x => x.Value < old).Select(x => x.Key).ToList()) lastAt.Remove(k);
        }
        int wait = next == long.MaxValue ? Timeout.Infinite : (int)Math.Clamp((next - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency + 1, 1, SliderGapMs);
        wake.WaitOne(wait);
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>Телефон для проверки: всё, что пришло от компьютера, копится в списке; приём — без токена (иначе сокет оборвётся).</summary>
    internal sealed class TestClient
    {
        public ClientWebSocket Ws;
        private readonly List<JsonElement> got = new();

        /// <summary>Компьютер закрыл соединение (пришёл закрывающий кадр или обрыв); код — в Ws.CloseStatus.</summary>
        public volatile bool Closed;

        /// <summary>listen = false — «медленный телефон»: ничего не читает, пока не вызван Listen().</summary>
        public static async Task<TestClient> Login(Uri uri, string origin, string token, bool listen = true)
        {
            var c = new TestClient { Ws = await PanelSocket.TestLogin(uri, origin, token) };
            if (listen) _ = c.Listen();
            return c;
        }

        /// <summary>Вход своим hello (например, гостем — без token).</summary>
        public static async Task<TestClient> Hello(Uri uri, string origin, object hello)
        {
            var ws = await PanelSocket.TestOpen(uri, origin);
            await PanelSocket.TestSay(ws, JsonSerializer.Serialize(hello));
            var c = new TestClient { Ws = ws };
            _ = c.Listen();
            return c;
        }

        public async Task Listen()
        {
            var buf = new byte[256 * 1024];
            try
            {
                while (true)
                {
                    int have = 0;
                    ValueWebSocketReceiveResult r;
                    do
                    {
                        r = await Ws.ReceiveAsync(buf.AsMemory(have), CancellationToken.None);
                        have += r.Count;
                    } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close && have < buf.Length);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    using var d = JsonDocument.Parse(Encoding.UTF8.GetString(buf, 0, have));
                    lock (got) got.Add(d.RootElement.Clone());
                }
            }
            catch { }
            finally { Closed = true; }
        }

        public async Task<bool> WaitClosed(int ms)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!Closed && watch.ElapsedMilliseconds < ms) await Task.Delay(20);
            return Closed;
        }

        public Task Say(object o) => PanelSocket.TestSay(Ws, JsonSerializer.Serialize(o));
        public List<JsonElement> All(Func<JsonElement, bool> p) { lock (got) return got.Where(p).ToList(); }

        public async Task<JsonElement?> Wait(Func<JsonElement, bool> p, int ms)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                lock (got) foreach (var e in got) if (p(e)) return e;
                if (watch.ElapsedMilliseconds > ms) return null;
                await Task.Delay(20);
            }
        }

        public void Drop() { try { Ws.Abort(); } catch { } Ws.Dispose(); }
    }

    private static long TN(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long x) ? x : long.MinValue;
    private static bool TOk(JsonElement? e) => e is { } x && x.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    private static string Short(JsonElement? e) { string s = e?.GetRawText() ?? "нет ответа"; return s.Length > 200 ? s[..200] : s; }

    /// <summary>
    /// Отдельный сервер на 127.0.0.1 (как в PanelSocket.SelfTest), телефоны и раскладки — во временной папке, нажатия — DryRun
    /// (ничего не выполняется), показатели — подставные, ползунок — проверочный канал «test:». Настоящее не трогается.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-hub-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = PanelLayouts.AppExists;
        IDisposable apps = null;
        var keepLive = LiveSource;
        var keepLow = Low1Source;
        int keepSeen = SeenMs;
        IDisposable server = null;
        var applied = new List<(string Ch, double V)>();
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PanelLayouts.AppExists = _ => true;
            apps = AppCatalog.UseForTest(new[]
            {
                new AppEntry("g:1", "Ёлка", "game", "x", "", ""),
                new AppEntry("s:2", "Блокнот", "start", "y", "", ""),
                new AppEntry("s:3", "Новогодняя ёлка", "start", "z", "", ""),
            });
            RemoteActions.DryRun = new List<string>();
            LiveSource = () => new LiveData { Recording = true, Game = "Проверка", Fps = 120, CpuLoad = 40, GpuLoad = 90, GpuTemp = 66 };
            Low1Source = () => 90;
            SeenMs = 300;

            // Ячейка «последнее значение».
            var cell = new LatestCell<int>();
            cell.Put("a", 1, 1); cell.Put("a", 2, 2); cell.Put("b", 3, 3);
            var taken = new List<(string, int, long)>();
            while (cell.TryTake(out var tch, out var tv, out var tseq)) taken.Add((tch, tv, tseq));
            Check("LatestCell: на канал хранится только последнее", taken.Count == 2 && taken.Contains(("a", 2, 2L)) && taken.Contains(("b", 3, 3L)) && !cell.TryTake(out _, out _, out _),
                string.Join(", ", taken));

            // Очередь отправки без сокета: повторяющаяся тема — один patch на месте, ответы не теряются, переполнение ответами — закрытие.
            var q = new Conn { Dev = new RemoteDevice { Id = "q" } };
            Enqueue(q, null, "ack1");
            Enqueue(q, "pc", "pc1");
            Enqueue(q, null, "ack2");
            Enqueue(q, "pc", "pc2");
            Enqueue(q, "level:mic", "lvl1");
            string[] queued;
            lock (q.Out) queued = q.Out.Select(x => x.Text).ToArray();
            Check("очередь: patch темы заменяется на месте, ответы остаются по порядку", queued.SequenceEqual(new[] { "ack1", "pc2", "ack2", "lvl1" }), string.Join(",", queued));
            for (int i = 0; queued.Length + i < QueueMax; i++) Enqueue(q, null, "ack");
            bool openAtMax = !q.End.Task.IsCompleted;
            Enqueue(q, "pc", "pc3");
            bool patchKept = !q.End.Task.IsCompleted;
            Enqueue(q, null, "лишний ответ");
            Check("очередь: 256 ответов и ещё один — телефон не читает, соединение закрывается (4408), ответы не выбрасываются молча",
                openAtMax && patchKept && q.End.Task.IsCompleted && q.End.Task.Result.Code == PanelSocket.CloseStuck,
                $"до предела открыто: {openAtMax}, после patch: {patchKept}, закрыто: {q.End.Task.IsCompleted}");

            Check("тема без подписчиков не готовится (до подключений)", !Watched().Contains("pc") && !PcTimerOn);

            Slider("test:", PanelRight.Sound, (ch, v) => { lock (applied) applied.Add((ch, v)); });

            string tokenA = PanelSocket.TestPhone("Телефон А"), tokenB = PanelSocket.TestPhone("Телефон Б");
            string idA = Remote.Devices().Single(d => d.Name == "Телефон А").Id, idB = Remote.Devices().Single(d => d.Name == "Телефон Б").Id;
            Remote.SetRights(idA, (int)(PanelRight.Buttons | PanelRight.Sound));
            Remote.SetRights(idB, (int)PanelRight.Buttons);

            const string key = "hubtestkey23";
            server = PhoneServer.TestServer(key, out int port);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://127.0.0.1:{port}";

            Task.Run(async () =>
            {
                long nextId = 1;
                async Task<JsonElement?> Cmd(TestClient c, string op, object args)
                {
                    long id = nextId++;
                    await c.Say(new { t = "cmd", id, op, args });
                    return await c.Wait(e => Str(e, "t") == "ack" && TN(e, "id") == id, 3000);
                }
                static bool IsState(JsonElement e) => Str(e, "t") == "state";

                var a1 = await TestClient.Login(uri, origin, tokenA);
                var st = await a1.Wait(IsState, 3000);
                long rev0 = 0;
                bool stOk = false;
                try
                {
                    var s = st.Value;
                    rev0 = s.GetProperty("layout").GetProperty("rev").GetInt64();
                    stOk = s.GetProperty("rights").GetInt32() == (int)(PanelRight.Buttons | PanelRight.Sound) && s.GetProperty("layout").GetProperty("pages").GetArrayLength() > 0
                           && s.GetProperty("data").ValueKind == JsonValueKind.Object;
                }
                catch { }
                Check("при входе — state с правами, раскладкой и data", stOk, Short(st));
                bool wakeOk = false;
                try
                {
                    var (wm, wb) = Remote.WakeTarget();
                    var s = st.Value;
                    bool has = s.TryGetProperty("wake", out var w) && w.ValueKind == JsonValueKind.Object;
                    wakeOk = wm == null || wb == null ? !has
                        : has && w.GetProperty("mac").GetString() == wm && w.GetProperty("broadcast").GetString() == wb && System.Text.RegularExpressions.Regex.IsMatch(wm, "^([0-9A-F]{2}:){5}[0-9A-F]{2}$");
                }
                catch { }
                Check("state несёт MAC и широковещательный адрес для «Включить компьютер» (если определились)", wakeOk, Short(st));
                var b = await TestClient.Login(uri, origin, tokenB);
                Check("второй телефон тоже получает state", await b.Wait(IsState, 3000) != null);

                // Телефон с одним WebSocket не пропадает из счётчика сервера: хаб отмечает его и без сообщений.
                await Task.Delay(1500);
                var (_, last) = PhoneServer.TestClients(server);
                Check("открытый WebSocket отмечается на сервере и без HTTP-запросов", (DateTime.Now - last).TotalMilliseconds < 1000, $"{(DateTime.Now - last).TotalMilliseconds:0} мс назад");

                // 100 значений ползунка за 0,5 с.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 1; i <= 100; i++)
                {
                    long wait = i * 5 - watch.ElapsedMilliseconds;
                    if (wait > 0) await Task.Delay((int)wait);
                    await a1.Say(new { t = "set", ch = "test:vol", v = i / 100.0, seq = i });
                }
                long sentMs = watch.ElapsedMilliseconds;
                // Под нагрузкой ПК (сборка, игра) последнее значение применяется позже: ждём его, а не фиксированное время.
                var ack100 = await a1.Wait(e => Str(e, "t") == "setack" && TN(e, "seq") == 100, 10000);
                for (int w = 0; w < 50; w++)
                {
                    lock (applied) if (applied.Count > 0 && Math.Abs(applied[^1].V - 1.0) < 1e-9) break;
                    await Task.Delay(100);
                }
                await Task.Delay(150);
                var setacks = a1.All(e => Str(e, "t") == "setack" && Str(e, "ch") == "test:vol");
                List<(string Ch, double V)> got;
                lock (applied) got = applied.ToList();
                Check("100 значений ползунка за 0,5 с — применено последнее, setack с последним seq",
                    ack100 != null && got.Count is > 0 and <= 15 && Math.Abs(got[^1].V - 1.0) < 1e-9 && setacks.Count > 0 && TN(setacks[^1], "seq") == 100,
                    $"отправлено за {sentMs} мс, применено {got.Count} раз, последнее {(got.Count > 0 ? got[^1].V : double.NaN)}, setack: {setacks.Count}, последний seq {(setacks.Count > 0 ? TN(setacks[^1], "seq") : -1)}");

                // Ползунки не тратят лимит нажатий.
                RemoteActions.DryRun.Clear();
                var press = await Cmd(a1, "press", new { tile = "pre" });
                Check("ползунок не ограничен лимитом нажатий", TOk(press) && RemoteActions.DryRun.Contains("pulse:beforegame"), Short(press));

                // Без права.
                var noRight = await Cmd(b, "press", new { tile = "dvol" });
                Check("команда без права — ack ok:false", noRight != null && !TOk(noRight) && Str(noRight.Value, "error").Length > 0, Short(noRight));
                int before; lock (applied) before = applied.Count;
                await b.Say(new { t = "set", ch = "test:vol", v = 0.5, seq = 1 });
                var bAck = await b.Wait(e => Str(e, "t") == "setack", 2000);
                await Task.Delay(100);
                int after; lock (applied) after = applied.Count;
                Check("ползунок без права не применяется, setack с ошибкой", bAck != null && Str(bAck.Value, "error").Length > 0 && after == before, Short(bAck));
                var unknown = await Cmd(a1, "net.takoy", new { });
                Check("неизвестная команда — ack ok:false", unknown != null && !TOk(unknown), Short(unknown));

                // Нажатия — не больше 5 в секунду.
                await Task.Delay(1100);
                var presses = new List<JsonElement?>();
                for (int i = 0; i < 6; i++) presses.Add(await Cmd(a1, "press", new { tile = "pre" }));
                Check("нажатия — не больше 5 в секунду на телефон", presses.Take(5).All(TOk) && presses[5] != null && !TOk(presses[5]),
                    string.Join(" ", presses.Select(p => TOk(p) ? "ok" : "нет")));

                // Список программ: поиск без учёта регистра и ё, группы, страницы.
                var apps = await Cmd(a1, "apps", new { q = "ЕЛК" });
                var games = await Cmd(a1, "apps", new { group = "games" });
                var paged = await Cmd(a1, "apps", new { skip = 1 });
                long Total(JsonElement? e) { try { return e.Value.GetProperty("value").GetProperty("total").GetInt64(); } catch { return -1; } }
                int Items(JsonElement? e) { try { return e.Value.GetProperty("value").GetProperty("items").GetArrayLength(); } catch { return -1; } }
                Check("apps: поиск по имени без учёта регистра и ё/е, группа «игры», skip",
                    Total(apps) == 2 && Total(games) == 1 && Total(paged) == 3 && Items(paged) == 2, $"{Short(apps)} | {Total(games)} | {Total(paged)}/{Items(paged)}");

                // Тема pc — только подписанным.
                await a1.Say(new { t = "sub", topics = new[] { "pc" } });
                var pc = await a1.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "pc", 2500);
                bool pcData = false;
                try { pcData = pc.Value.GetProperty("data").GetProperty("fps").GetDouble() == 120 && pc.Value.GetProperty("data").GetProperty("low").GetDouble() == 90; } catch { }
                Check("тема pc: показатели из Live(), с худшим 1 %", pcData, Short(pc));
                Check("пока есть подписчик, тема pc нужна", Watched().Contains("pc") && PcTimerOn);
                await Task.Delay(1300);
                Check("patch приходит только подписанным", b.All(e => Str(e, "topic") == "pc").Count == 0 && a1.All(e => Str(e, "topic") == "pc").Count >= 2,
                    $"у второго: {b.All(e => Str(e, "topic") == "pc").Count}, у подписанного: {a1.All(e => Str(e, "topic") == "pc").Count}");
                await a1.Say(new { t = "sub", topics = Array.Empty<string>() });
                await Task.Delay(200);
                Check("тема без подписчиков не готовится", !Watched().Contains("pc") && !PcTimerOn, string.Join(",", Watched()));

                Check("телефон подписан только на свою раскладку, даже по защищённому каналу",
                    TopicAllowed(new Conn { Dev = new RemoteDevice { Id = "aa" }, Secure = true }, "layout:aa") && !TopicAllowed(new Conn { Dev = new RemoteDevice { Id = "aa" }, Secure = true }, "layout:bb")
                    && !TopicAllowed(new Conn { Dev = new RemoteDevice { Id = "aa" } }, "layout:bb") && TopicAllowed(new Conn { Dev = new RemoteDevice { Id = "", Rights = 0 }, Editor = true, Secure = true }, "layout:bb"));

                // Раскладка: устаревший rev.
                var stale = await Cmd(a1, "layout.op", new { rev = rev0 + 50, op = new { op = "tile.remove", page = "game", orient = "p", tile = new { id = "sleep" } } });
                bool staleOk = false;
                try { staleOk = !TOk(stale) && Str(stale.Value, "error") == "stale" && stale.Value.GetProperty("value").GetProperty("layout").GetProperty("rev").GetInt64() == rev0; } catch { }
                Check("layout.op со старым rev — ack ok:false error stale", staleOk, Short(stale));

                // Раскладка: правка рассылается второму соединению владельца и редактору (подписка layout:<телефон>).
                var a2 = await TestClient.Login(uri, origin, tokenA);
                await a2.Wait(IsState, 3000);
                // Подписаться на раскладку телефона А может только редактор на ПК; телефон Б — даже по защищённому каналу — нет.
                await b.Say(new { t = "sub", topics = new[] { "layout:" + idA } });
                var edc = await TestClient.Hello(uri, origin, new { t = "hello", editor = PanelEditor.Token() });
                await edc.Wait(IsState, 3000);
                await edc.Say(new { t = "sub", topics = new[] { "layout:" + idA } });
                await Task.Delay(200);
                var done = await Cmd(a1, "layout.op", new { rev = rev0, op = new { op = "tile.remove", page = "game", orient = "p", tile = new { id = "sleep" } } });
                long rev1 = rev0 + 1;
                bool Rev(JsonElement e) { try { return e.GetProperty("data").GetProperty("rev").GetInt64() == rev1; } catch { return false; } }
                var ownerPatch = await a2.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "layout" && Rev(e), 3000);
                var editorPatch = await edc.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "layout:" + idA && Rev(e), 3000);
                bool otherPhone = b.All(e => Str(e, "topic") == "layout:" + idA).Count == 0;
                Check("изменение раскладки рассылается patch layout телефону-владельцу и редактору",
                    TOk(done) && TN(done.Value.GetProperty("value"), "rev") == rev1 && ownerPatch != null && editorPatch != null && b.All(e => Str(e, "topic") == "layout").Count == 0 && otherPhone,
                    $"{Short(done)} | владелец: {ownerPatch != null}, редактор: {editorPatch != null}");

                edc.Drop();
                await Task.Delay(200);

                // Обрыв и переподключение: полный state, старые seq не применяются.
                a1.Drop();
                var a3 = await TestClient.Login(uri, origin, tokenA);
                var st3 = await a3.Wait(IsState, 3000);
                bool full = false;
                try
                {
                    full = st3.Value.GetProperty("rights").GetInt32() == (int)(PanelRight.Buttons | PanelRight.Sound)
                           && st3.Value.GetProperty("layout").GetProperty("rev").GetInt64() == rev1 && st3.Value.GetProperty("seq").GetInt64() >= 100;
                }
                catch { }
                lock (applied) before = applied.Count;
                await a3.Say(new { t = "set", ch = "test:vol", v = 0.3, seq = 50 });
                await Task.Delay(400);
                lock (applied) after = applied.Count;
                await a3.Say(new { t = "set", ch = "test:vol", v = 0.7, seq = 101 });
                var ack101 = await a3.Wait(e => Str(e, "t") == "setack" && TN(e, "seq") == 101, 2000);
                double lastV; lock (applied) lastV = applied.Count > 0 ? applied[^1].V : double.NaN;
                Check("после переподключения — полный state, старые seq не применяются",
                    full && after == before && a3.All(e => Str(e, "t") == "setack" && TN(e, "seq") == 50).Count == 0 && ack101 != null && Math.Abs(lastV - 0.7) < 1e-9,
                    $"{Short(st3)} | применено после seq 50: {after - before}, seq 101: {ack101 != null}");

                // Ошибка потока ползунков вне Apply не убивает его: взятое значение возвращается и применяется.
                int faults = 0;
                SliderFault = () => { if (Interlocked.Increment(ref faults) == 1) throw new InvalidOperationException("проверка"); };
                await a3.Say(new { t = "set", ch = "test:vol", v = 0.4, seq = 102 });
                var ack102 = await a3.Wait(e => Str(e, "t") == "setack" && TN(e, "seq") == 102, 3000);
                SliderFault = null;
                await a3.Say(new { t = "set", ch = "test:vol", v = 0.45, seq = 103 });
                var ack103 = await a3.Wait(e => Str(e, "t") == "setack" && TN(e, "seq") == 103, 3000);
                Check("ошибка в потоке ползунков не убивает его, значение не теряется", faults >= 1 && ack102 != null && ack103 != null, $"сбоев {faults}, seq 102: {ack102 != null}, seq 103: {ack103 != null}");

                // Пропавшая программа: «missing»: true доходит до телефона в state, с телефона не принимается и в файл не пишется.
                JsonElement? Tile(JsonElement? layout, string tid)
                {
                    try
                    {
                        foreach (var pg in layout.Value.GetProperty("pages").EnumerateArray())
                            foreach (var t in pg.GetProperty("portrait").EnumerateArray())
                                if (Str(t, "id") == tid) return t;
                    }
                    catch { }
                    return null;
                }
                static bool HasMissing(JsonElement? t) => t is { } x && x.TryGetProperty("missing", out var m) && m.ValueKind == JsonValueKind.True;
                long rev2 = rev1 + 1;
                var addGone = await Cmd(a3, "layout.op", new { rev = rev1, op = new { op = "tile.add", page = "game", orient = "p",
                    tile = new { id = "gone", type = "button", x = 2, y = 5, w = 1, h = 1, missing = true, @do = new { kind = "app", app = "g:1" }, opt = new { label = "Ёлка" } } } });
                var gonePatch = await a3.Wait(e => Str(e, "t") == "patch" && Str(e, "topic") == "layout" && TN(e.GetProperty("data"), "rev") == rev2, 3000);
                var goneTile = Tile(gonePatch?.GetProperty("data"), "gone");
                Check("missing с телефона не принимается: программа есть — плитка без missing", TOk(addGone) && goneTile != null && !HasMissing(goneTile), $"{Short(addGone)} | {goneTile?.GetRawText()}");
                PanelLayouts.AppExists = x => x != "g:1";
                a3.Drop();
                a3 = await TestClient.Login(uri, origin, tokenA);
                var stGone = await a3.Wait(IsState, 3000);
                var layoutGone = stGone?.GetProperty("layout");
                var preTile = Tile(layoutGone, "pre");
                bool fileClean = !File.ReadAllText(PanelLayouts.PathFor(idA)).Contains("missing", StringComparison.OrdinalIgnoreCase);
                Check("программа пропала — state.layout несёт missing:true у её плитки, у остальных поля нет, в файле его нет",
                    HasMissing(Tile(layoutGone, "gone")) && preTile != null && !preTile.Value.TryGetProperty("missing", out _) && fileClean,
                    $"{Tile(layoutGone, "gone")?.GetRawText()} | файл чистый: {fileClean}");
                PanelLayouts.AppExists = _ => true;

                // Правки раскладки — не больше 10 в секунду с телефона (устаревший rev ничего не пишет, но счётчик тратит).
                await Task.Delay(1100);
                for (int i = 0; i < 11; i++)
                    await a3.Say(new { t = "cmd", id = 500 + i, op = "layout.op", args = new { rev = rev2 + 100, op = new { op = "tile.remove", page = "game", orient = "p", tile = new { id = "pre" } } } });
                var opAcks = new List<JsonElement?>();
                for (int i = 0; i < 11; i++) { long want = 500 + i; opAcks.Add(await a3.Wait(e => Str(e, "t") == "ack" && TN(e, "id") == want, 3000)); }
                string tooOften = L.T("Слишком часто.");
                Check("layout.op — не больше 10 в секунду: одиннадцатая получает «Слишком часто.»",
                    opAcks.Take(10).All(x => x != null && Str(x.Value, "error") == "stale") && opAcks[10] != null && Str(opAcks[10].Value, "error") == tooOften,
                    string.Join(" ", opAcks.Select(x => x == null ? "нет" : Str(x.Value, "error"))));
                await Task.Delay(1100);

                // Права урезали между проверкой тем и записью подписки: снятая тема не возвращается.
                SubRace = () => { SubRace = null; Remote.SetRights(idA, (int)PanelRight.Buttons); };
                await a3.Say(new { t = "sub", topics = new[] { "mix:test" } });
                await Task.Delay(300);
                bool raceSafe = !Watched().Contains("mix:test");
                SubRace = null;
                Remote.SetRights(idA, (int)(PanelRight.Buttons | PanelRight.Sound));
                await a3.Say(new { t = "sub", topics = new[] { "mix:test" } });
                await Task.Delay(300);
                bool backOn = Watched().Contains("mix:test");
                await a3.Say(new { t = "sub", topics = Array.Empty<string>() });
                await Task.Delay(200);
                Check("права урезаны во время подписки — тема без права не остаётся (и с правом подписка работает)", raceSafe && backOn, $"после урезания: {!raceSafe}, с правом: {backOn}");

                // Медленный телефон: не читает, пока идёт поток patch одной темы; ответ на команду после потока всё равно приходит.
                var slow = await TestClient.Login(uri, origin, tokenB, listen: false);
                await Task.Delay(300);
                await slow.Say(new { t = "sub", topics = new[] { "test:flood" } });
                for (int i = 0; i < 50 && !Watched().Contains("test:flood"); i++) await Task.Delay(20);
                string pad = new string('x', 16 * 1024);
                for (int i = 0; i < 1000; i++) Publish("test:flood", new { i, pad });
                await slow.Say(new { t = "cmd", id = 777, op = "apps", args = new { q = "блок" } });
                await Task.Delay(300);
                _ = slow.Listen();
                var slowAck = await slow.Wait(e => Str(e, "t") == "ack" && TN(e, "id") == 777, 5000);
                await Task.Delay(300);
                var floods = slow.All(e => Str(e, "topic") == "test:flood");
                long lastI = floods.Count > 0 ? TN(floods[^1].GetProperty("data"), "i") : -1;
                Check("медленный телефон: ответ на команду после потока patch приходит, последний patch темы — свежий",
                    TOk(slowAck) && lastI == 999 && !slow.Closed, $"ack: {slowAck != null}, patch получено {floods.Count} из 1000, последний {lastI}, закрыто: {slow.Closed}");
                slow.Drop();
                b.Drop();
                await Task.Delay(300);

                // Управление с телефона выключили: открытые соединения закрываются 4403, нажатие не выполняется.
                RemoteActions.DryRun.Clear();
                Remote.TestEnable(false);
                bool sent = true;
                try { await a3.Say(new { t = "cmd", id = 888, op = "press", args = new { tile = "pre" } }); } catch { sent = false; }
                bool closedOff = await a3.WaitClosed(3000) && await a2.WaitClosed(3000);
                await Task.Delay(200);
                Check("управление выключено — нажатие не выполняется, соединения закрываются (4403)",
                    closedOff && a3.Ws.CloseStatus == (WebSocketCloseStatus)PanelSocket.CloseOff && a2.Ws.CloseStatus == (WebSocketCloseStatus)PanelSocket.CloseOff
                    && !a3.All(e => Str(e, "t") == "ack" && TN(e, "id") == 888 && TOk(e)).Any() && RemoteActions.DryRun.Count == 0,
                    $"нажатие отправлено: {sent}, закрыто: {closedOff}, коды {a3.Ws.CloseStatus}/{a2.Ws.CloseStatus}, выполнено: {RemoteActions.DryRun.Count}");
                Remote.TestEnable(true);

                // Задержка: ping/pong включаются по SetPingWanted.
                {
                    var p1 = await TestClient.Login(uri, origin, tokenA);
                    await p1.Wait(IsState, 3000);
                    await Task.Delay(500);
                    Check("задержка: пока не нужна — ping не приходят", p1.All(e => Str(e, "t") == "ping").Count == 0 && Latency().Count == 0);
                    SetPingWanted(true);
                    var pg = await p1.Wait(e => Str(e, "t") == "ping", 3000);
                    Check("задержка: после SetPingWanted(true) приходит ping с числом", pg != null && TN(pg.Value, "n") > 0, Short(pg));
                    if (pg != null) await p1.Say(new { t = "pong", n = TN(pg.Value, "n") });
                    await Task.Delay(300);
                    var lat = Latency();
                    Check("задержка: после pong — в Latency с мс ≥ 0 и каналом cable (локальный сервер)", lat.Count >= 1 && lat.All(x => x.Ms >= 0 && x.Via == "cable" && x.Device == "Телефон А"), string.Join(",", lat));
                    await p1.Say(new { t = "pong", n = 987654 });
                    // Замер устаревает: pong старше двух периодов ping — задержки нет (-1).
                    int keepPeriod = PingPeriodMs;
                    PingPeriodMs = 100;
                    await Task.Delay(400);
                    bool latGone = Latency().Count == 0 && Links().All(x => x.Ms == -1);
                    PingPeriodMs = keepPeriod;
                    Check("задержка: pong старше двух периодов ping — Latency пуст, в Links -1", latGone, string.Join(",", Latency()));
                    SetPingWanted(false);
                    await Task.Delay(300);
                    int pingsBefore = p1.All(e => Str(e, "t") == "ping").Count;
                    await Task.Delay(6000);
                    Check("задержка: после SetPingWanted(false) ping не приходят 6 с", p1.All(e => Str(e, "t") == "ping").Count == pingsBefore);
                    p1.Drop();
                    await Task.Delay(300);
                }

                // Телефон отключили на компьютере («Отключить»): его соединение закрывается.
                var b2 = await TestClient.Login(uri, origin, tokenB);
                bool b2In = await b2.Wait(IsState, 3000) != null;
                Remote.Forget(idB);
                bool b2Closed = await b2.WaitClosed(3000);
                Check("телефон отключён на компьютере — соединение закрывается (4403)", b2In && b2Closed && b2.Ws.CloseStatus == (WebSocketCloseStatus)PanelSocket.CloseOff,
                    $"вошёл: {b2In}, закрыто: {b2Closed}, код {b2.Ws.CloseStatus}");

                foreach (var c in new[] { a2, a3, b2 }) c.Drop();
                await Task.Delay(400);
                Check("после отключения всех тем не остаётся", Watched().Count == 0 && !PcTimerOn, string.Join(",", Watched()));
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            try { server?.Dispose(); } catch { }
            ForgetSlider("test:");
            SetPingWanted(false);
            SliderFault = null;
            SubRace = null;
            RemoteActions.DryRun = null;
            LiveSource = keepLive; Low1Source = keepLow; SeenMs = keepSeen;
            Remote.testOn = false; Remote.TestFolder = null; apps?.Dispose(); Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.AppExists = keepApps; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
