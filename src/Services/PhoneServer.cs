using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// «Панель на телефоне»: страница в домашней сети с показаниями во время игры.
/// Маленький HTTP-сервер на TcpListener внутри программы. Отдаёт страницу панели (встроенные файлы Web\panel, PanelWeb),
/// показания и сопряжение; действия — только через WebSocket, доступа к файлам компьютера нет. Правила доступа в сеть программа не создаёт и не меняет: при первом включении
/// Windows сама спрашивает пользователя.
/// Кого пускает: только устройства из подсетей подключений, которые Windows считает частными или доменными (не «общедоступная
/// сеть» в кафе или гостинице) и которые не похожи на VPN или виртуальную сеть; не больше восьми соединений с одного адреса
/// (лишние получают 503 с Retry-After, а не сброс); заголовок запроса — за 1,5 секунды. Панель телефона держит WebSocket
/// /{ключ}/ws (PanelSocket): вход ключом телефона, Origin — только своя страница. Ключ в адресе — 12 знаков из 31 (около 59 бит).
/// Настройки: phone.enabled (по умолчанию выключено), phone.key (случайный ключ в адресе), phone.port (первый порт, 8765).
/// Для проверки без запроса Windows: переменная PULSEPC_PHONE_TEST=127.0.0.1[:порт[:ключ]] — сервер слушает только этот
/// адрес (допускаются лишь адреса 127.x) и считается включённым, настройки при этом не записываются.
/// </summary>
public static class PhoneServer
{
    public const int DefaultPort = 8765;
    private const int PortTries = 20;
    private const int MaxConnections = 32;       // одновременно со всех адресов (с WebSocket телефонов); сверх — ответ 503
    private const int MaxPerAddress = 8;         // одновременно с одного адреса: WebSocket и запросы страницы, значков; сверх — 503
    private const int MaxBusyReplies = 16;       // ответов 503 одновременно; сверх них лишнее соединение сбрасывается
    private const int MaxRequestBytes = 4096;    // строка запроса и заголовки
    private const int MaxBodyBytes = 64 * 1024;  // тело POST (только сопряжение pair; читается и частями после заголовка)
    private const int HeaderTimeoutMs = 1500;    // столько ждём строку запроса и заголовки
    private const int IoTimeoutMs = 4000;        // весь ответ (WebSocket этому не подчиняется)
    private const int HistorySize = 80;          // две минуты при шаге 1,5 с
    private const int GamesShown = 8;            // «Последние игры» на телефоне
    private const string KeyAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";   // без похожих знаков: i, l, o, 0, 1
    private const int KeyLength = 12;            // 31^12 ≈ 2^59: перебором не подобрать

    /// <summary>Что показать в разделе.</summary>
    public sealed class State
    {
        public bool Enabled, Running, Test;
        /// <summary>Старый короткий ключ заменён длинным: QR-код и значок на телефоне нужно получить заново.</summary>
        public bool KeyRenewed;
        public string Url = "", Adapter = "", Problem = "";
        /// <summary>Порт TLS рядом с http (0 — шифрования нет) и отпечаток сертификата программы для QR-кода приложения.</summary>
        public int TlsPort;
        public string Fingerprint = "";
        /// <summary>Компьютер в домашней сети только по кабелю (Wi-Fi на нём нет или выключен).</summary>
        public bool WiredOnly;
        public int Devices;
        public DateTime LastRequest;
        /// <summary>Последнее устройство, которое пыталось открыть страницу, но не было пущено (адрес и когда).</summary>
        public string Rejected = "";
        public DateTime RejectedAt;
        /// <summary>Что мешает телефону открыть страницу на стороне Windows (брандмауэр); пусто — помех не видно.</summary>
        public string Firewall = "";
        /// <summary>
        /// Совет про брандмауэр — снять «Блокировать все входящие подключения» для всей частной сети. Это не разрешение только для
        /// Пульс ПК, и строка «Это безопасно: … только для Пульс ПК» под ним была бы неправдой.
        /// </summary>
        public bool FirewallShield;
        /// <summary>Когда другое устройство, которого не было на связи, последний раз достучалось до сервера (соединение не с этого компьютера).</summary>
        public DateTime LastContact;
        /// <summary>Когда другое устройство, которого не было на связи, открыло страницу (телефоны, уже открывшие её, и этот компьютер не в счёт).</summary>
        public DateTime NewDevice;
        /// <summary>Когда другое устройство последний раз открывало адрес со старым или неверным ключом.</summary>
        public DateTime WrongKeyAt;
    }

    private static readonly object Gate = new();
    private static readonly object StartGate = new();      // запуск и остановка идут строго по одному
    private static PanelHost host;
    private static Instance current;
    private static string adapterText = "", problem = "";
    private static volatile bool wiredOnly;
    private static Timer addressTimer, watchTimer;
    private static (IPAddress Address, int Port, string Key) test;
    private static bool testOn = true;          // в проверочном режиме переключатель живёт только в памяти
    private static bool keyRenewed;
    private static (IPAddress Address, DateTime At) rejected;
    private static DateTime rejectNotified;
    /// <summary>Проверка «телефон не достучался»: последнее соединение с другого устройства и последний адрес со старым ключом (Ticks).</summary>
    private static long contactTicks, wrongKeyTicks;

    /// <summary>Состояние изменилось (вызывается из фонового потока).</summary>
    public static event Action Changed;

    public static bool Enabled => host != null && (test.Address != null ? testOn : host.Settings.GetBool("phone.enabled"));

    /// <summary>Телефон спрашивал показания последние 10 с (тогда показания видеокарты нужны часто).</summary>
    public static bool Watching => current?.LastRequest is DateTime at && (DateTime.Now - at).TotalSeconds < 10;

    // ───────────── Договор службы ─────────────

    public static void Init(PanelHost panelHost)
    {
        lock (Gate)
        {
            if (host != null || panelHost == null) return;
            host = panelHost;
            test = TestEndpoint();
            // Недокачанные файлы телефона прошлых запусков (.<номер>.part в папке для телефона) — убрать, в фоне.
            var h0 = panelHost;
            Task.Run(() => PanelFiles.SweepParts(h0));
        }
        // Адрес компьютера может смениться (другая сеть, перезапуск роутера): сервер переезжает на новый.
        try
        {
            NetworkChange.NetworkAddressChanged += (_, _) =>
            {
                categoriesStale = true;          // другая сеть — тип сети спросить у Windows заново
                try { addressTimer?.Change(2500, Timeout.Infinite); } catch { }
            };
        }
        catch { }
        addressTimer = new Timer(_ => { if (Enabled && test.Address == null) Restart(onlyIfMoved: true); }, null, Timeout.Infinite, Timeout.Infinite);
        // Страховка: если панель включена, а сервер не работает (не было сети при запуске, адрес пропадал), пробуем поднять раз в 20 с.
        // Раз в 5 минут работающий сервер сверяет тип сети: сеть могли отметить общедоступной без смены адреса.
        int ticks = 0;
        watchTimer = new Timer(_ =>
        {
            bool down; lock (Gate) down = current == null;
            if (Enabled && down) Restart(onlyIfMoved: false);
            else if (Enabled && test.Address == null && ++ticks % 15 == 0) Restart(onlyIfMoved: true);
        }, null, 20000, 20000);
        try { AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { current?.Dispose(); } catch { } }; } catch { }
        // Кабель USB: проброс adb идёт за сервером (порт, запуск, остановка); в проверочном режиме — только по пробе.
        if (test.Address == null) AdbBridge.Init(panelHost);
        if (Enabled) Task.Run(() => Restart(onlyIfMoved: false));
    }

    /// <summary>Включить или выключить панель. Настройка сохраняется; сервер поднимается и закрывается в фоне.</summary>
    public static void SetEnabled(bool on, Action done = null)
    {
        if (host == null) return;
        if (test.Address != null) testOn = on;
        else
        {
            host.Settings.SetBool("phone.enabled", on);
            host.Ui(host.Settings.Save);
        }
        Task.Run(() =>
        {
            if (on) Restart(onlyIfMoved: false); else Stop();
            done?.Invoke();
        });
    }

    /// <summary>Новый случайный ключ: старый адрес сразу перестаёт открываться.</summary>
    public static void ChangeKey(Action done = null)
    {
        if (host == null) return;
        keyRenewed = false;
        host.Settings.Set("phone.key", NewKey());
        if (test.Address == null) host.Ui(host.Settings.Save);
        Task.Run(() =>
        {
            if (Enabled) Restart(onlyIfMoved: false);
            done?.Invoke();
        });
    }

    /// <summary>Порт и ключ работающего сервера (адрес редактора на ПК); (0, null) — сервер не работает.</summary>
    internal static int TlsPort()
    {
        lock (Gate) return current?.TlsPort ?? 0;
    }

    internal static (int Port, string Key) Endpoint()
    {
        lock (Gate) return current != null ? (current.Port, current.Key) : (0, null);
    }

    /// <summary>Только снимки раздела (--render-panel … --server-on): готовое состояние вместо настоящего.</summary>
    internal static Func<State> RenderState;

    public static State Snapshot()
    {
        if (RenderState is { } fixedState) return fixedState();
        lock (Gate)
        {
            var s = new State { Enabled = Enabled, Test = test.Address != null, Adapter = adapterText, Problem = problem, KeyRenewed = keyRenewed, WiredOnly = wiredOnly,
                                Rejected = rejected.Address?.ToString() ?? "", RejectedAt = rejected.At, Firewall = firewallText ?? "", FirewallShield = firewallShield,
                                LastContact = new DateTime(Interlocked.Read(ref contactTicks)), WrongKeyAt = new DateTime(Interlocked.Read(ref wrongKeyTicks)) };
            if (current != null)
            {
                s.Running = true;
                s.Url = current.Url;
                s.TlsPort = current.TlsPort;
                s.Fingerprint = current.TlsPort > 0 ? PanelTls.Fingerprint : "";
                (s.Devices, s.LastRequest) = current.Clients();
                s.NewDevice = current.NewDeviceAt;
            }
            return s;
        }
    }

    /// <summary>Закрыть сервер (при выключении панели и при выходе из программы).</summary>
    public static void Stop()
    {
        lock (StartGate)
        {
            Instance old;
            lock (Gate) { old = current; current = null; problem = ""; }
            old?.Dispose();
            AppCatalog.Stop();
            AudioWorker.Stop();         // поток звука отпускает Core Audio и уведомления
        }
        Changed?.Invoke();
    }

    private static void Restart(bool onlyIfMoved)
    {
        lock (StartGate) RestartLocked(onlyIfMoved);
        Changed?.Invoke();
    }

    private static void RestartLocked(bool onlyIfMoved)
    {
        try
        {
            IPAddress address; string adapter, trouble;
            if (test.Address != null) (address, adapter, trouble) = (test.Address, L.T("проверка на этом компьютере"), "");
            else (address, adapter, trouble) = FindAddress();

            lock (Gate)
            {
                // Адрес сервера по-прежнему наш и его сеть по-прежнему частная — работающий сервер не трогаем (новый адрес на миг
                // не определился, сеть переподключается, меняются временные адреса): иначе панель гасла от любого сетевого события.
                // Сеть стала общедоступной или адреса больше нет — сервер закрывается, в разделе видна причина.
                if (onlyIfMoved && current != null && StillMine(current.Address) && Volatile.Read(ref trusted).Any(n => n.Contains(current.Address))
                    && (address == null || address.Equals(current.Address))) return;
            }
            Instance old;
            lock (Gate) { old = current; current = null; }
            old?.Dispose();

            Instance fresh = null;
            if (address != null)
            {
                string key = host.Settings.Get("phone.key");
                if (test.Address != null && ValidKey(test.Key) && !ValidKey(key)) host.Settings.Set("phone.key", key = test.Key);
                if (!ValidKey(key))
                {
                    // Ключ из прежних версий (шесть знаков) больше не годится: старые QR-коды и значки перестанут открываться.
                    if (!string.IsNullOrEmpty(key)) keyRenewed = true;
                    key = NewKey();
                    host.Settings.Set("phone.key", key);
                    if (test.Address == null) host.Ui(host.Settings.Save);
                }
                int port = test.Address != null && test.Port > 0 ? test.Port
                    : int.TryParse(host.Settings.Get("phone.port"), out int p) && p is >= 1024 and <= 65000 ? p : DefaultPort;
                fresh = Instance.TryStart(address, port, PortTries, key, host.Live, VramTotalGb, out trouble, host.Sessions);
            }
            lock (Gate)
            {
                // Пока сервер поднимался, панель могли выключить.
                if (fresh != null && !Enabled) { fresh.Dispose(); fresh = null; trouble = ""; }
                current = fresh; adapterText = adapter ?? ""; problem = trouble ?? "";
            }
            // Список программ для кнопок собирается в фоне при запуске сервера (и дальше — по изменениям «Пуска»), не в запросах.
            // Сервера нет — наблюдение за «Пуском» и отложенная пересборка не нужны.
            // Звук — так же: поток запускается при первом обращении, пока сервер работает; без сервера — остановлен.
            if (test.Address == null) { if (fresh != null) { AppCatalog.Start(); AudioWorker.Start(); } else { AppCatalog.Stop(); AudioWorker.Stop(); } }
        }
        catch (Exception ex)
        {
            lock (Gate) problem = L.F("Панель не запустилась: {0}", ex.Message);
        }
    }

    private static double VramTotalGb()
    {
        try { return host?.Hardware()?.MainGpu?.VramGb ?? 0; } catch { return 0; }
    }

    // ───────────── Ключ ─────────────

    private static string NewKey()
    {
        var sb = new StringBuilder(KeyLength);
        for (int i = 0; i < KeyLength; i++) sb.Append(KeyAlphabet[RandomNumberGenerator.GetInt32(KeyAlphabet.Length)]);
        return sb.ToString();
    }

    /// <summary>Ключ не короче 12 знаков и только из алфавита ключей. Шестизначные ключи прежних версий отклоняются и заменяются.</summary>
    private static bool ValidKey(string key) => key is { Length: >= KeyLength and <= 32 } && key.All(c => KeyAlphabet.Contains(c));

    // ───────────── Адрес ─────────────

    private static (IPAddress, int, string) TestEndpoint()
    {
        string raw = Environment.GetEnvironmentVariable("PULSEPC_PHONE_TEST");
        if (string.IsNullOrWhiteSpace(raw)) return (null, 0, null);
        var parts = raw.Trim().Split(':');
        // Только адреса этого же компьютера: проверочный режим не должен открывать панель в сеть.
        if (!IPAddress.TryParse(parts[0], out var address) || !IPAddress.IsLoopback(address)) return (null, 0, null);
        return (address, parts.Length > 1 && int.TryParse(parts[1], out int port) ? port : 0, parts.Length > 2 ? parts[2] : null);
    }

    private static readonly string[] VirtualMarks =
    {
        "radmin", "vpn", "virtual", "hyper-v", "vmware", "virtualbox", "tap-", "wintun", "wireguard", "hamachi", "zerotier", "tailscale", "loopback", "bluetooth",
    };

    private static bool LooksVirtual(NetworkInterface nic)
    {
        string text = (nic.Description + " " + nic.Name).ToLowerInvariant();
        return VirtualMarks.Any(text.Contains);
    }

    /// <summary>Адреса домашних сетей: 10.x, 172.16–31.x, 192.168.x. На других адресах панель не поднимается.</summary>
    public static bool IsHomeAddress(IPAddress a)
    {
        if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    // ───────────── Доверенные сети ─────────────

    /// <summary>Подсеть IPv4: адрес сети и маска.</summary>
    private readonly record struct Subnet(uint Network, uint Mask)
    {
        public bool Contains(IPAddress a) => a != null && a.AddressFamily == AddressFamily.InterNetwork && (ToUint(a) & Mask) == Network;
        public override string ToString() => $"{Network >> 24}.{(Network >> 16) & 255}.{(Network >> 8) & 255}.{Network & 255}/{System.Numerics.BitOperations.PopCount(Mask)}";
    }

    private static uint ToUint(IPAddress a)
    {
        byte[] b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static Subnet MakeSubnet(IPAddress address, int prefix)
    {
        uint mask = prefix <= 0 ? 0 : uint.MaxValue << (32 - prefix);
        return new Subnet(ToUint(address) & mask, mask);
    }

    /// <summary>Адрес a в той же подсети, что и адрес net с длиной префикса prefix (для самопроверки и разбора).</summary>
    public static bool InSubnet(IPAddress a, IPAddress net, int prefix) => MakeSubnet(net, prefix).Contains(a);

    /// <summary>
    /// Подсети частных и доменных подключений (обновляются при каждом выборе адреса). Пусто — с других устройств не пускаем никого.
    /// </summary>
    private static Subnet[] trusted = Array.Empty<Subnet>();

    /// <summary>Адреса этого компьютера в частных (не виртуальных) сетях: подключение, пришедшее на них, — из домашней сети.</summary>
    private static IPAddress[] trustedLocal = Array.Empty<IPAddress>();

    /// <summary>
    /// Пускать ли устройство: только с домашнего адреса (10.x, 172.16–31.x, 192.168.x) и только если оно в подсети частной сети
    /// компьютера или пришло на его адрес в частной сети. Второе нужно для роутеров, у которых Wi-Fi и порты для кабеля —
    /// разные подсети (192.168.0.x и 192.168.1.x): телефон по Wi-Fi и компьютер по кабелю тогда в разных подсетях одного роутера.
    /// VPN и общедоступные сети сюда не попадают: их адреса компьютера не входят в trustedLocal. Этот же компьютер — всегда.
    /// </summary>
    private static bool ClientAllowed(IPAddress remote, IPAddress local = null)
    {
        if (remote == null) return false;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (IPAddress.IsLoopback(remote)) return true;
        if (!IsHomeAddress(remote)) return false;
        var nets = Volatile.Read(ref trusted);
        if (nets.Any(n => n.Contains(remote))) return true;
        if (local == null) return false;
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        return Volatile.Read(ref trustedLocal).Any(a => a.Equals(local));
    }

    // ───────────── Брандмауэр (только чтение) ─────────────

    private static string firewallText;
    private static volatile bool firewallShield;
    private static DateTime firewallAt;
    private static int firewallBusy;

    /// <summary>
    /// Проверить в фоне, не закрывает ли брандмауэр Windows входящие подключения к программе. Программа ничего в брандмауэре
    /// не меняет — только читает правила и, если нужно, подсказывает, где разрешить. Не чаще раза в 2 минуты.
    /// </summary>
    public static void CheckFirewall()
    {
        if (test.Address != null || (DateTime.UtcNow - firewallAt).TotalMinutes < 2) return;
        if (Interlocked.Exchange(ref firewallBusy, 1) == 1) return;
        firewallAt = DateTime.UtcNow;
        Task.Run(() =>
        {
            try
            {
                string exe = Environment.ProcessPath ?? "";
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                string script = Shell.SafeModules +
                    "$p = '" + exe.Replace("'", "''") + "'; " +
                    "$r = Get-NetFirewallApplicationFilter -All | Where-Object { [Environment]::ExpandEnvironmentVariables($_.Program) -ieq $p } | Get-NetFirewallRule | " +
                    "Where-Object { $_.Enabled -eq 'True' -and $_.Direction -eq 'Inbound' }; " +
                    "'BLOCK=' + @($r | Where-Object { $_.Action -eq 'Block' -and $_.Profile.ToString() -match 'Any|Private' }).Count; " +
                    "'ALLOW=' + @($r | Where-Object { $_.Action -eq 'Allow' -and $_.Profile.ToString() -match 'Any|Private' }).Count; " +
                    "'PUB=' + @($r | Where-Object { $_.Action -eq 'Allow' -and $_.Profile.ToString() -match 'Public' -and $_.Profile.ToString() -notmatch 'Any|Private' }).Count; " +
                    "$f = Get-NetFirewallProfile -Profile Private; 'ON=' + $f.Enabled; 'SHIELD=' + $f.AllowInboundRules";
                string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                var (code, output) = Shell.Run(ps, "-NoProfile -NonInteractive -EncodedCommand " + b64, 30000);
                firewallShield = FirewallIsShield(output);
                firewallText = FirewallText(output);
            }
            catch { }
            finally { Volatile.Write(ref firewallBusy, 0); Changed?.Invoke(); }
        });
    }

    /// <summary>
    /// Что сказать о брандмауэре по ответу проверки (строки BLOCK=, ALLOW=, PUB=, ON=, SHIELD=); пусто — помех не видно.
    /// SHIELD=False — в частной сети включено «Блокировать все входящие подключения»: разрешения программ тогда не действуют.
    /// PUB — разрешение есть, но только для общедоступных сетей, а панель работает только в частной.
    /// </summary>
    internal static string FirewallText(string output)
    {
        output ??= "";
        int Num(string key) => System.Text.RegularExpressions.Regex.Match(output, key + @"=(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : -1;
        bool on = output.Contains("ON=True", StringComparison.OrdinalIgnoreCase);
        bool shield = output.Contains("SHIELD=False", StringComparison.OrdinalIgnoreCase);
        int block = Num("BLOCK"), allow = Num("ALLOW"), pub = Num("PUB");
        string where = L.T("«Безопасность Windows» → «Брандмауэр и защита сети» → «Разрешить работу с приложением через брандмауэр» → «Изменить параметры»: в строке «PulsePC» отметьте «Частная».");
        if (on && shield)
            return L.T("В брандмауэре Windows для частной сети включено «Блокировать все входящие подключения» — телефон не достучится ни до одной программы. Выключите сами: «Безопасность Windows» → «Брандмауэр и защита сети» → «Частная сеть» → снимите отметку «Блокирует все входящие подключения».");
        if (block > 0)
            return L.F("Брандмауэр Windows запрещает телефону подключаться к Пульс ПК (правило «Блокировать»; так бывает, если когда-то нажали «Отмена» в окне брандмауэра). Разрешите сами: {0}", where);
        if (on && allow == 0 && pub > 0)
            return L.F("Брандмауэр Windows разрешает Пульс ПК только в общедоступных сетях, а ваша сеть — частная: телефон не достучится. Разрешите сами: {0}", where);
        if (on && allow == 0 && block == 0)
            return L.F("В брандмауэре Windows нет разрешения для Пульс ПК в частной сети: телефон может не достучаться. Разрешите сами: {0}", where);
        return "";
    }

    /// <summary>Мешает «Блокировать все входящие подключения» в частной сети (совет — снять его, а не разрешить программу). Чистая функция.</summary>
    internal static bool FirewallIsShield(string output) =>
        output != null && output.Contains("ON=True", StringComparison.OrdinalIgnoreCase) && output.Contains("SHIELD=False", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Совет про брандмауэр со строкой «почему это безопасно» — только когда совет разрешить Пульс ПК (правило «Блокировать»,
    /// только общедоступные сети, нет разрешения). Для «Блокировать все входящие подключения» её нет: это настройка всей сети.
    /// </summary>
    public static string FirewallAdvice(State s) =>
        s == null || s.Firewall.Length == 0 ? "" : s.FirewallShield ? s.Firewall : s.Firewall + "\n" + FirewallSafe;

    /// <summary>Почему разрешение в брандмауэре безопасно (одна строка под советом про брандмауэр).</summary>
    public static string FirewallSafe => L.T("Это безопасно: разрешение только для домашней (частной) сети и только для Пульс ПК. Управлять компьютером телефон сможет, только когда вы нажмёте «Разрешить» на ПК, а приложение Android соединяется с шифрованием.");

    /// <summary>Сколько секунд проверка «Проверить связь» ждёт телефон.</summary>
    public const int ReachSeconds = 60;

    /// <summary>
    /// Проверка «телефон не достучался» (кнопка «Проверить связь»): с момента since человек открывает адрес на телефоне,
    /// а программа смотрит, что дошло до сервера. Done — ответ готов, Ok — страница открылась. Совет никогда не предлагает
    /// переводить компьютер на Wi-Fi: кабель и Wi-Fi одного роутера — одна сеть, мешают гостевая сеть, изоляция клиентов,
    /// VPN, брандмауэр. Чистая функция.
    /// </summary>
    public static (bool Done, bool Ok, string Text) Reach(DateTime since, DateTime now, State s, int waitSeconds = ReachSeconds)
    {
        if (s == null || !s.Running) return (true, false, L.T("Страница для телефона не работает — сначала включите «Телефон в домашней сети»."));
        if (s.NewDevice >= since && s.NewDevice != default)
            return (true, true, L.T("Телефон достучался: страница открылась. Сеть и брандмауэр в порядке."));
        if (s.Rejected.Length > 0 && s.RejectedAt >= since)
            return (true, false, L.F("Телефон достучался, но с адреса {0} — он не из домашней сети. На телефоне включён VPN или телефон подключён к гостевой сети Wi-Fi. Выключите VPN и подключите телефон к основной сети Wi-Fi.", s.Rejected));
        if (s.WrongKeyAt >= since && s.WrongKeyAt != default)
            return (true, false, L.T("Телефон достучался, но адрес старый: ключ в нём сменился. Наведите камеру на код здесь заново или наберите адрес целиком."));
        if (s.LastContact >= since && s.LastContact != default && (now - s.LastContact).TotalSeconds >= 5)
            return (true, false, L.T("Телефон достучался до компьютера, но страницу не открыл. Наведите камеру на код заново или наберите адрес целиком, вместе с ключом после косой черты."));
        int left = waitSeconds - (int)(now - since).TotalSeconds;
        if (left > 0)
            return (false, false, L.F("Откройте адрес на телефоне сейчас: камерой на код или в браузере. Жду телефон ещё {0} с.", left));
        if (s.Firewall.Length > 0)
            return (true, false, L.T("Телефон не достучался до компьютера. Причина — брандмауэр Windows:") + " " + FirewallAdvice(s));
        string head = L.T("Телефон не достучался до компьютера. Брандмауэр Windows и тип сети («Частная») в порядке — значит, роутер не пропускает телефон к компьютеру.");
        if (s.WiredOnly)
            head += " " + L.T("Компьютер на кабеле, а телефон по Wi-Fi того же роутера — обычно это одна сеть, и так всё работает. Не работает, если роутер отделяет Wi-Fi от остальной сети.");
        return (true, false, head + "\n" + L.T("Проверьте по порядку:") + "\n"
            + "• " + L.T("телефон подключён к основной сети Wi-Fi того же роутера, а не к гостевой и не к мобильному интернету;") + "\n"
            + "• " + L.T("на телефоне выключен VPN;") + "\n"
            + "• " + L.T("в настройках роутера выключена «изоляция клиентов» (AP isolation, «изоляция точки доступа»): она не пускает устройства из Wi-Fi к другим устройствам;") + "\n"
            + "• " + L.T("если стоит антивирус со своим брандмауэром (Касперский, ESET, Dr.Web и другие) — разрешите в нём Пульс ПК в домашней сети."));
    }

    /// <summary>Соединение пришло с другого устройства, а не с этого компьютера (не 127.0.0.1 и не на свой же адрес).</summary>
    private static bool FromOtherDevice(IPAddress remote, IPAddress local)
    {
        if (remote == null) return false;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (local != null && local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        return !IPAddress.IsLoopback(remote) && !remote.Equals(local) && !Volatile.Read(ref trustedLocal).Any(a => a.Equals(remote));
    }

    private static readonly object CategoryGate = new();
    private static Dictionary<int, int> categories;
    private static DateTime categoriesAt, categoriesFailedAt;
    private static volatile bool categoriesStale = true;

    /// <summary>
    /// Тип сети каждого подключения: номер интерфейса → 0 общедоступная, 1 частная, 2 доменная (Get-NetConnectionProfile).
    /// powershell.exe из System32, не чаще раза в 5 минут и заново после смены адресов. null — Windows не ответила.
    /// </summary>
    private static Dictionary<int, int> NetworkCategories()
    {
        lock (CategoryGate)
        {
            var now = DateTime.UtcNow;
            if (!categoriesStale && categories != null && (now - categoriesAt).TotalMinutes < 5) return categories;
            if ((now - categoriesFailedAt).TotalSeconds < 60) return categories;      // недавно не вышло — не дёргаем PowerShell каждые 20 секунд
            string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            const string script = Shell.SafeModules + "Get-NetConnectionProfile | ForEach-Object { '' + $_.InterfaceIndex + ' ' + [int]$_.NetworkCategory }";
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var (code, output) = Shell.Run(ps, "-NoProfile -NonInteractive -EncodedCommand " + b64, 20000);
            var map = new Dictionary<int, int>();
            foreach (string line in (output ?? "").Split('\n'))
            {
                var m = System.Text.RegularExpressions.Regex.Match(line.Trim(), @"^(\d+) (\d)$");
                if (m.Success) map[int.Parse(m.Groups[1].Value)] = int.Parse(m.Groups[2].Value);
            }
            if (code != 0 && map.Count == 0)
            {
                categoriesFailedAt = now;
                return categories;          // прежний ответ (или null)
            }
            categories = map;
            categoriesAt = now;
            categoriesStale = false;
            return map;
        }
    }

    /// <summary>
    /// Адрес этого компьютера на том подключении, через которое Windows ходит в интернет (как в NetMonitor:
    /// сокет ничего не отправляет, система лишь выбирает маршрут). Подходят только подключения, которые Windows считает
    /// частными или доменными, и не виртуальные (Radmin VPN, ZeroTier, Hyper-V…): телефон в них не состоит, а в общедоступной
    /// сети (кафе, гостиница) панель видна чужим. Заодно обновляется список подсетей, из которых сервер пускает устройства.
    /// </summary>
    public static (IPAddress Address, string Adapter, string Problem) FindAddress()
    {
        IPAddress routed = null;
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("1.1.1.1", 53);
            routed = (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch { }

        var cats = NetworkCategories();
        var subnets = new List<Subnet>();
        var locals = new List<IPAddress>();
        var candidates = new List<(IPAddress Address, Subnet Net, bool Wireless, string Text)>();
        (IPAddress, string)? chosen = null, fallback = null;
        bool routedIsPublic = false;
        string publicNet = null;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
                var props = nic.GetIPProperties();
                int index = -1;
                try { index = props.GetIPv4Properties()?.Index ?? -1; } catch { }
                bool virtualNic = LooksVirtual(nic);
                bool privateNet = cats != null && cats.TryGetValue(index, out int cat) && cat is 1 or 2;
                bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (var unicast in props.UnicastAddresses)
                {
                    var a = unicast.Address;
                    if (a.AddressFamily != AddressFamily.InterNetwork) continue;
                    bool isRouted = routed != null && a.Equals(routed);
                    if (isRouted && !IsHomeAddress(a) && !virtualNic) routedIsPublic = true;
                    if (!IsHomeAddress(a) || virtualNic) continue;
                    if (!privateNet) { publicNet ??= nic.Name; continue; }
                    int prefix = unicast.PrefixLength;
                    if (prefix is < 8 or > 32) continue;
                    subnets.Add(MakeSubnet(a, prefix));
                    locals.Add(a);
                    candidates.Add((a, MakeSubnet(a, prefix), nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, Describe(nic)));
                    if (isRouted) chosen ??= (a, Describe(nic));
                    if (hasGateway && fallback == null) fallback = (a, Describe(nic));
                }
            }
        }
        catch { }
        Volatile.Write(ref trusted, subnets.Distinct().ToArray());
        Volatile.Write(ref trustedLocal, locals.Distinct().ToArray());

        wiredOnly = candidates.Count > 0 && !candidates.Any(c => c.Wireless);
        var pick = chosen ?? fallback;     // без маршрута в интернет (VPN или интернета нет) — обычное подключение к роутеру
        if (pick != null)
        {
            // Компьютер в одной сети и кабелем, и по Wi-Fi: в коде — адрес Wi-Fi. Телефон тоже в Wi-Fi, а многие роутеры
            // не пускают устройства из Wi-Fi к компьютерам на кабеле (проверено у пользователя: адрес кабеля не открывался,
            // адрес Wi-Fi — открывался). Сервер слушает все адреса, так что адрес кабеля тоже работает, если роутер пускает.
            var (addr, text) = pick.Value;
            var mine = candidates.FirstOrDefault(c => c.Address.Equals(addr));
            if (mine.Address != null && !mine.Wireless)
            {
                var wifi = candidates.FirstOrDefault(c => c.Wireless && c.Net.Equals(mine.Net));
                if (wifi.Address != null) (addr, text) = (wifi.Address, wifi.Text);
            }
            var others = candidates.Where(c => !c.Address.Equals(addr)).Select(c => c.Address + " (" + (c.Wireless ? "Wi-Fi" : L.T("кабель")) + ")").Distinct().ToList();
            if (others.Count > 0) text += " · " + L.F("другой адрес: {0}", string.Join(", ", others));
            return (addr, text, "");
        }
        if (publicNet != null && cats != null)
            return (null, "", L.F("Windows считает сеть «{0}» общедоступной (как в кафе или гостинице) — в такой сети панель не включается, её увидели бы чужие. Если это ваша домашняя сеть, отметьте её как частную: «Параметры» → «Сеть и Интернет» → свойства подключения → «Частная сеть».", publicNet));
        if (publicNet != null)
            return (null, "", L.T("Windows не сообщила, частная ли это сеть, — на всякий случай панель не включается. Программа попробует снова через минуту."));
        if (routedIsPublic)
            return (null, "", L.T("Компьютер подключён к интернету напрямую, без роутера. Так панель не включается: её было бы видно из интернета."));
        return (null, "", L.T("Компьютер не подключён к домашней сети. Подключите его к роутеру кабелем или по Wi-Fi — панель включится сама."));
    }

    /// <summary>
    /// Адрес по-прежнему принадлежит этому компьютеру. Когда компьютер подключён к роутеру и кабелем, и по Wi-Fi,
    /// Windows то и дело меняет, через что ходит в интернет; адрес в значке на телефоне при этом должен оставаться прежним.
    /// </summary>
    private static bool StillMine(IPAddress a)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Any(u => u.Address.Equals(a));
        }
        catch { return false; }
    }

    private static string Describe(NetworkInterface nic) =>
        (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : L.T("кабель")) + " · " + nic.Description;

    // ───────────── Сервер ─────────────

    private sealed class Instance : IDisposable
    {
        private readonly TcpListener listener;
        /// <summary>Второй слушатель — TLS (PanelTls) на соседнем порту; null — сертификата нет или порты заняты (http работает).</summary>
        private readonly TcpListener tlsListener;
        private readonly CancellationTokenSource stop = new();
        private readonly string key;
        private readonly Func<LiveData> live;
        private readonly Func<double> vramTotal;
        /// <summary>Записанные игры для «Последних игр» на телефоне (новые первыми).</summary>
        private readonly Func<IReadOnlyList<GameSession>> sessions;
        private readonly Dictionary<string, DateTime> clients = new();
        private readonly Dictionary<IPAddress, int> perAddress = new();     // открытые соединения по адресам (под замком perAddress, с active)
        private readonly double[] history = new double[HistorySize];
        private readonly Timer sampler;
        private int historyCount, active, busyReplies;
        private string historyGame = "";
        private DateTime lastRequest, newDevice;

        public IPAddress Address { get; }
        public int Port { get; }
        public int TlsPort { get; }
        public string Url => $"http://{Address}:{Port}/{key}/";
        public string Key => key;

        private Instance(TcpListener listener, TcpListener tlsListener, IPAddress address, int port, string key, Func<LiveData> live, Func<double> vramTotal, Func<IReadOnlyList<GameSession>> sessions)
        {
            this.listener = listener; this.tlsListener = tlsListener; Address = address; Port = port; this.key = key; this.live = live; this.vramTotal = vramTotal; this.sessions = sessions;
            TlsPort = tlsListener != null ? ((IPEndPoint)tlsListener.LocalEndpoint).Port : 0;
            sampler = new Timer(_ => Sample(), null, 0, 1500);
            _ = Task.Run(() => AcceptLoop(listener, false));
            if (tlsListener != null) _ = Task.Run(() => AcceptLoop(tlsListener, true));
        }

        /// <summary>Занять первый свободный порт начиная с заданного. port = 0 — любой свободный (для самопроверки).</summary>
        public static Instance TryStart(IPAddress address, int port, int tries, string key, Func<LiveData> live, Func<double> vramTotal, out string problem,
            Func<IReadOnlyList<GameSession>> sessions = null)
        {
            problem = "";
            for (int i = 0; i < tries; i++)
            {
                // Слушаем все адреса компьютера: при кабеле и Wi-Fi в одной сети значок на телефоне открывается по любому из них.
                // Кого пускать, решает AcceptLoop: только устройства из подсетей частных сетей (общедоступные, VPN и интернет — нет).
                var l = new TcpListener(IPAddress.IsLoopback(address) ? address : IPAddress.Any, port == 0 ? 0 : port + i);
                try
                {
                    l.Server.ExclusiveAddressUse = true;
                    l.Start(16);
                    int actual = ((IPEndPoint)l.LocalEndpoint).Port;
                    return new Instance(l, StartTls(address, port == 0 ? 0 : actual + 1, port == 0 ? 1 : tries, actual), address, actual, key, live, vramTotal, sessions);
                }
                catch (SocketException) { try { l.Stop(); } catch { } }
            }
            problem = L.F("Панель не запустилась: порты с {0} по {1} заняты другими программами.", port, port + tries - 1);
            return null;
        }

        /// <summary>Слушатель TLS на первом свободном порту после http (тот же адрес); null — нет сертификата или все порты заняты.</summary>
        private static TcpListener StartTls(IPAddress address, int port, int tries, int httpPort)
        {
            if (PanelTls.Context() == null) return null;
            for (int i = 0; i < tries; i++)
            {
                if (port != 0 && port + i == httpPort) continue;
                var l = new TcpListener(IPAddress.IsLoopback(address) ? address : IPAddress.Any, port == 0 ? 0 : port + i);
                try
                {
                    l.Server.ExclusiveAddressUse = true;
                    l.Start(16);
                    return l;
                }
                catch (SocketException) { try { l.Stop(); } catch { } }
            }
            return null;
        }

        /// <summary>Телефон с этого адреса на связи: счётчик устройств в разделе считает адреса, отмеченные за последние 6 с.</summary>
        internal void Seen(string ip)
        {
            lock (clients)
            {
                ip ??= "?";
                bool fresh = MarkSeen(clients, ip, DateTime.UtcNow);
                lastRequest = DateTime.Now;
                // Для «Проверить связь»: новый телефон, а не тот, что уже на связи (и не этот компьютер).
                if (fresh && IPAddress.TryParse(ip, out var a) && FromOtherDevice(a, null)) newDevice = DateTime.Now;
            }
        }

        /// <summary>Устройство с этого адреса сейчас на связи (запрос за последние 6 с).</summary>
        private bool OnLine(IPAddress a)
        {
            if (a == null) return false;
            lock (clients) return OnLineAt(clients, a.ToString(), DateTime.UtcNow);
        }

        /// <summary>Адрес на связи в момент nowUtc: последний запрос с него — меньше 6 с назад. Чистая функция (самопроверка).</summary>
        internal static bool OnLineAt(Dictionary<string, DateTime> seen, string ip, DateTime nowUtc) =>
            ip != null && seen.TryGetValue(ip, out var last) && (nowUtc - last).TotalSeconds < 6;

        /// <summary>
        /// Отметить запрос с адреса. true — адрес не был на связи (новый телефон или вернулся после паузы больше 6 с): только тогда
        /// «Проверить связь» считает его ответом нового телефона. Чистая функция над переданным списком (самопроверка).
        /// </summary>
        internal static bool MarkSeen(Dictionary<string, DateTime> seen, string ip, DateTime nowUtc)
        {
            bool fresh = !OnLineAt(seen, ip, nowUtc);
            seen[ip] = nowUtc;
            return fresh;
        }

        public DateTime NewDeviceAt { get { lock (clients) return newDevice; } }

        public DateTime LastRequest { get { lock (clients) return lastRequest; } }

        public (int Devices, DateTime Last) Clients()
        {
            lock (clients)
            {
                var now = DateTime.UtcNow;
                foreach (var gone in clients.Where(c => (now - c.Value).TotalSeconds > 60).Select(c => c.Key).ToList()) clients.Remove(gone);
                return (clients.Count(c => (now - c.Value).TotalSeconds < 6), lastRequest);
            }
        }

        // Ряд FPS копится на компьютере: страница, открытая посреди игры, сразу показывает последние две минуты.
        private void Sample()
        {
            try
            {
                var d = live();
                lock (history)
                {
                    if (d == null || !d.Recording) { historyCount = 0; historyGame = ""; return; }
                    if (d.Game != historyGame) { historyCount = 0; historyGame = d.Game ?? ""; }
                    if (historyCount == history.Length) Array.Copy(history, 1, history, 0, --historyCount);
                    history[historyCount++] = d.Fps;
                }
            }
            catch { }
        }

        private async Task AcceptLoop(TcpListener from, bool tls)
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await from.AcceptTcpClientAsync(stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch { if (stop.IsCancellationRequested) break; await Task.Delay(50); continue; }

                // Только частная домашняя сеть: подключения из общедоступных и виртуальных сетей (кафе, VPN, ZeroTier, Radmin VPN)
                // и из интернета закрываются молча (сбросом), ещё до чтения запроса. Своим устройствам сверх лимита — ответ 503.
                // Адреса соединения, оборванного сразу после приёма, могут не прочитаться: такое соединение просто закрывается —
                // исключение здесь навсегда остановило бы приём, а раздел продолжал бы показывать «работает».
                IPAddress remote = null, local = null;
                try
                {
                    remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                    if (remote != null && remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
                    local = (client.Client.LocalEndPoint as IPEndPoint)?.Address;
                }
                catch { remote = null; }
                // Соединения телефона, который уже на связи, проверке «Проверить связь» ничего не говорят.
                if (FromOtherDevice(remote, local) && !OnLine(remote)) Interlocked.Exchange(ref contactTicks, DateTime.Now.Ticks);
                bool admit = false, busy = false;
                bool allowed = ClientAllowed(remote, local);
                if (!allowed && remote != null)
                {
                    // Перебор портов с чужого адреса не должен дёргать окно на каждое соединение: раздел обновляется,
                    // когда сменился адрес или прошла секунда.
                    var now = DateTime.Now;
                    bool notify = !remote.Equals(rejected.Address) || (now - rejectNotified).TotalSeconds >= 1;
                    rejected = (remote, now);
                    if (notify)
                    {
                        rejectNotified = now;
                        try { Changed?.Invoke(); } catch { }
                    }
                }
                if (allowed)
                {
                    lock (perAddress)
                    {
                        perAddress.TryGetValue(remote, out int mine);
                        if (active < MaxConnections && mine < MaxPerAddress)
                        {
                            active++;
                            perAddress[remote] = mine + 1;
                            admit = true;
                        }
                    }
                    // Лишнее соединение своего устройства — не сброс (страница видела бы обрыв), а «занято, повторите через секунду».
                    // По TLS ответ 503 открытым текстом не прочитать: такое соединение сбрасывается.
                    if (!admit && !tls && Interlocked.Increment(ref busyReplies) <= MaxBusyReplies) busy = true;
                    else if (!admit && !tls) Interlocked.Decrement(ref busyReplies);
                }
                if (busy)
                {
                    _ = Task.Run(() => Busy(client));
                    continue;
                }
                if (!admit)
                {
                    try { client.Client.LingerState = new LingerOption(true, 0); } catch { }
                    try { client.Dispose(); } catch { }
                    continue;
                }
                _ = Task.Run(() => Serve(client, remote, tls));
            }
        }

        /// <summary>Ответ 503 с Retry-After: 1 соединению сверх лимита. Не занимает место в лимите и живёт не дольше секунды.</summary>
        private async Task Busy(TcpClient client)
        {
            try
            {
                using var _ = client;
                using var t = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                t.CancelAfter(1000);
                var stream = client.GetStream();
                byte[] body = Encoding.UTF8.GetBytes(L.T("Компьютер занят другими запросами. Повторите через секунду."));
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 503 Service Unavailable\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                                                                "Connection: close\r\nRetry-After: 1\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n\r\n"), t.Token);
                await stream.WriteAsync(body, t.Token);
                try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                // Дочитать то, что телефон успел прислать: закрытие с непрочитанными данными уходит в сеть сбросом (RST).
                var sink = new byte[4096];
                for (int total = 0; total < MaxRequestBytes * 4;)
                {
                    int read = await stream.ReadAsync(sink, t.Token);
                    if (read == 0) break;
                    total += read;
                }
            }
            catch { }
            finally { Interlocked.Decrement(ref busyReplies); }
        }

        private void Release(IPAddress remote)
        {
            lock (perAddress)
            {
                active--;
                if (perAddress.TryGetValue(remote, out int n) && n > 1) perAddress[remote] = n - 1;
                else perAddress.Remove(remote);
            }
        }

        private async Task Serve(TcpClient client, IPAddress remote, bool tls)
        {
            System.Net.Security.SslStream ssl = null;
            try
            {
                using var _ = client;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(IoTimeoutMs);
                client.NoDelay = true;
                Stream stream = client.GetStream();
                // Порт TLS: сначала рукопожатие (не дольше 2 с), дальше — тот же разбор запроса поверх SslStream.
                if (tls)
                {
                    using var shake = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    shake.CancelAfter(2000);
                    ssl = await PanelTls.Accept(stream, shake.Token);
                    if (ssl == null) return;
                    stream = ssl;
                }

                // Читаем заголовок — не больше 4 КБ и не дольше 1,5 секунды: медленный «запрос по байту» не должен держать
                // соединение. Тело читается только у POST старого пульта (до 64 КБ).
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                headerTimeout.CancelAfter(HeaderTimeoutMs);
                var buffer = new byte[MaxRequestBytes];
                int length = 0, end = -1;
                while (end < 0 && length < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length), headerTimeout.Token);
                    if (read == 0) return;
                    length += read;
                    end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
                }
                if (end < 0) { await Send(stream, 431, "Request Header Fields Too Large", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(L.T("Запрос слишком длинный.")), false, timeout.Token); return; }

                int lineEnd = buffer.AsSpan(0, length).IndexOf("\r\n"u8);
                string[] parts = Encoding.ASCII.GetString(buffer, 0, lineEnd).Split(' ');
                if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
                { await Send(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(L.T("Непонятный запрос.")), false, timeout.Token); return; }

                bool head = parts[0] == "HEAD", post = parts[0] == "POST";
                string path = parts[1];
                int query = path.IndexOf('?');
                if (query >= 0) path = path[..query];
                string headers = Encoding.ASCII.GetString(buffer, 0, end);
                string Header(string name)
                {
                    foreach (var line in headers.Split("\r\n"))
                        if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return line[(name.Length + 1)..].Trim();
                    return "";
                }
                // Host нужен CSP страницы (PanelWeb.Csp проверяет его строго) и проверке WebSocket.
                string host = Header("Host");

                // Пульт (Remote): свои адреса после ключа — pair, pair/<номер>, ic/<номер>, obs/shot. POST принимает только pair;
                // снимок OBS требует ключ телефона в заголовке X-Pulse-Token, а всё решает Remote.Handle.
                string prefix = "/" + key + "/";
                string sub = path.Length > prefix.Length && Same(path[..prefix.Length], prefix) ? path[prefix.Length..] : null;

                // Панель телефона: постоянное соединение. Host — только IP или localhost (защита от перепривязки DNS),
                // Origin — только своя страница (WebSocket не защищён CORS), дальше PanelSocket: 101, вход ключом телефона.
                // Время ответа HTTP (IoTimeoutMs) на него не действует.
                if (sub == "ws" && parts[0] == "GET" && Header("Upgrade").Equals("websocket", StringComparison.OrdinalIgnoreCase)
                    && Header("Connection").Split(',').Any(x => x.Trim().Equals("upgrade", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!PanelSocket.HostOk(host) || !PanelSocket.OriginOk(Header("Origin"), host, tls))
                    { await Send(stream, 403, "Forbidden", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(L.T("Чужая страница.")), false, timeout.Token); return; }
                    string from = remote?.ToString() ?? "?";
                    // С этого компьютера может войти редактор раскладок — он не телефон; телефон с loopback (кабель)
                    // отметит хаб после первого же сообщения.
                    if (remote == null || !IPAddress.IsLoopback(remote)) Seen(from);
                    // Телефон с одним WebSocket не шлёт HTTP-запросов: на связи он, пока PanelHub отмечает его (seen).
                    await PanelSocket.Run(stream, headers, remote, IPAddress.IsLoopback(remote), stop.Token, () => Seen(from), tls, TlsPort);
                    return;
                }
                // Файлы (PanelFiles, план 5а): POST up — файл с телефона потоком (ключ телефона в X-Pulse-Token), GET dl/<ключ> — отданный
                // на ПК файл по одноразовой ссылке. Только по защищённому каналу; время ответа (IoTimeoutMs) на них не действует —
                // у загрузки свой предел тишины.
                bool secureFiles = tls || (remote != null && IPAddress.IsLoopback(remote) && !PanelSocket.TestNotLoopback);
                if (sub == "up" && post)
                {
                    timeout.CancelAfter(Timeout.Infinite);
                    if (Header("Transfer-Encoding").Length > 0)
                    { await Send(stream, 411, "Length Required", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"" + L.T("Нужна длина файла.") + "\"}"), false, stop.Token); return; }
                    long upLen = long.TryParse(Header("Content-Length"), out long ul) ? ul : -1;
                    var (upCode, upJson) = await PanelFiles.Receive(stream, buffer.AsMemory(end + 4, length - (end + 4)), upLen, Header("X-Pulse-Token"), Header("X-Pulse-Name"),
                        Header("X-Pulse-Sha256"), secureFiles, stop.Token);
                    string upIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
                    Seen(upIp);
                    string upReason = upCode switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 408 => "Request Timeout", 411 => "Length Required",
                        413 => "Payload Too Large", 422 => "Unprocessable Content", 429 => "Too Many Requests", 507 => "Insufficient Storage", _ => "Error" };
                    using var upT = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    upT.CancelAfter(IoTimeoutMs);
                    await Send(stream, upCode, upReason, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(upJson), false, upT.Token);
                    return;
                }
                if (PanelFiles.IsLink(sub) && (parts[0] == "GET" || head))
                {
                    timeout.CancelAfter(Timeout.Infinite);
                    await PanelFiles.ServeLink(stream, sub, secureFiles, head, stop.Token);
                    if (stream is System.Net.Security.SslStream dlTls) try { await dlTls.ShutdownAsync(); } catch { }
                    if (stream is NetworkStream dlNs) try { dlNs.Socket.Shutdown(SocketShutdown.Send); } catch { }
                    return;
                }
                // Значки ic/<номер>: g, s — игры и ярлыки, a — приложения Магазина, u — установленные и открытые, c — свои (AppCatalog), p — звучащие программы.
                // Редактор раскладок берёт те же значки по своему адресу editor/ic/<номер> — они не отмечают телефон в счётчике.
                bool editorIcon = sub != null && sub.StartsWith("editor/ic/", StringComparison.Ordinal);
                if (editorIcon) sub = sub[7..];
                bool pult = (!editorIcon && sub is "pair" or "obs/shot")
                           || (sub != null && System.Text.RegularExpressions.Regex.IsMatch(sub, editorIcon ? "^ic/[gspauc]:[A-Za-z0-9._%-]{1,120}$" : "^(pair/[0-9a-f]{16}|ic/[gspauc]:[A-Za-z0-9._%-]{1,120})$"));
                if (pult && (parts[0] == "GET" || post))
                {
                    string body = "";
                    if (post)
                    {
                        if (!int.TryParse(Header("Content-Length"), out int len) || len < 0 || len > MaxBodyBytes)
                        { await Send(stream, 413, "Payload Too Large", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(L.T("Запрос слишком длинный.")), false, timeout.Token); return; }
                        var payload = new byte[len];
                        int have = Math.Min(len, length - (end + 4));
                        Array.Copy(buffer, end + 4, payload, 0, have);
                        while (have < len)
                        {
                            int read = await stream.ReadAsync(payload.AsMemory(have, len - have), timeout.Token);
                            if (read == 0) return;
                            have += read;
                        }
                        body = Encoding.UTF8.GetString(payload);
                    }
                    string ip = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
                    bool secureHere = tls || (remote != null && IPAddress.IsLoopback(remote));
                    var reply = await Task.Run(() => Remote.Handle(parts[0], sub, Header("X-Pulse-Token"), body, ip, secureHere), timeout.Token);
                    if (!editorIcon) Seen(ip);
                    string reason = reply.Code switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 429 => "Too Many Requests", _ => "Error" };
                    string extraHeaders = sub.StartsWith("ic/") && reply.Code == 200 ? "Cache-Control: private, max-age=86400\r\n" : "Cache-Control: no-store\r\n";
                    await Send(stream, reply.Code, reason, reply.Type, reply.Body, false, timeout.Token, extraHeaders);
                    return;
                }

                // Адрес сверяется целиком и за постоянное время; путь никогда не превращается в имя файла.
                // Страница панели (PanelWeb): /{ключ}/ и /{ключ}/r (приложение Android) — index.html, /{ключ}/p/<файл> — встроенные файлы.
                bool page = Same(path, prefix) || sub == "r";
                bool file = sub != null && sub.StartsWith("p/", StringComparison.Ordinal);
                // Редактор раскладок на ПК (PanelEditor): /{ключ}/editor/ и его файлы /{ключ}/editor/<файл>.
                bool editorPage = sub != null && sub.StartsWith("editor/", StringComparison.Ordinal);
                bool bare = Same(path, "/" + key);
                bool data = Same(path, "/" + key + "/d");
                bool games = Same(path, "/" + key + "/s");
                bool icon = Same(path, "/" + key + "/icon.png");
                bool manifest = Same(path, "/" + key + "/manifest.json");
                bool profile = Same(path, "/" + key + "/pulse.mobileconfig");
                PanelWeb.Reply web = page || file || editorPage
                    ? PanelWeb.Get(page ? null : editorPage ? PanelWeb.EditorFile(sub) : sub[2..], Header("If-None-Match"), host, parts[0] == "GET" || head, tls) : null;
                // Чужой адрес (и прежние b, a, apps, mix) — 404 при любом способе запроса; свой, но не GET/HEAD — 405.
                if (web == null && !bare && !data && !games && !icon && !manifest && !profile)
                {
                    // Телефон с прежним QR-кодом или значком (ключ сменили): для проверки «Проверить связь».
                    // Голый адрес без ключа («/») — не старый ключ: о нём скажет «достучался, но страницу не открыл».
                    if (path != "/" && path != "/favicon.ico" && !path.StartsWith("/apple-touch-icon", StringComparison.Ordinal) && !path.StartsWith(prefix, StringComparison.Ordinal)
                        && FromOtherDevice(remote, (client.Client.LocalEndPoint as IPEndPoint)?.Address))
                        Interlocked.Exchange(ref wrongKeyTicks, DateTime.Now.Ticks);
                    await Task.Delay(300, timeout.Token);        // подбор ключа перебором становится бессмысленно долгим
                    await Send(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(L.T("Такой страницы нет.")), head, timeout.Token);
                    return;
                }
                if (parts[0] != "GET" && !head)
                { await Send(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(L.T("Страница только для чтения.")), false, timeout.Token, "Allow: GET, HEAD\r\n"); return; }

                string who = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
                if (!editorPage) Seen(who);     // редактор — не телефон

                // Один экран на телефоне: старые адреса панели и пульта открывают новую страницу — показатели на ней видны без
                // подтверждения (гостем), кнопки — после «Разрешить». QR-коды и значки на главном экране продолжают работать.
                if (web != null) await Send(stream, web.Code, web.Code == 304 ? "Not Modified" : "OK", web.Type, web.Body, head, timeout.Token, web.Headers);
                // Без косой черты относительные адреса p/… вели бы мимо ключа.
                else if (bare) await Send(stream, 301, "Moved Permanently", "text/plain; charset=utf-8", Array.Empty<byte>(), head, timeout.Token, "Location: " + prefix + "\r\n");
                else if (icon) await Send(stream, 200, "OK", "image/png", IconBytes, head, timeout.Token);
                else if (games) await Send(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(GamesJson()), head, timeout.Token);
                else if (manifest) await Send(stream, 200, "OK", "application/manifest+json; charset=utf-8", Encoding.UTF8.GetBytes(Manifest(key)), head, timeout.Token);
                else if (profile) await Send(stream, 200, "OK", "application/x-apple-aspen-config", Profile(Url, key), head, timeout.Token,
                    "Content-Disposition: attachment; filename=\"PulsePC.mobileconfig\"\r\n");
                else await Send(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(Json()), head, timeout.Token);
            }
            catch { }
            finally
            {
                if (ssl != null) try { await ssl.DisposeAsync(); } catch { }
                Release(remote);
            }
        }

        private static bool Same(string a, string b)
        {
            byte[] x = Encoding.UTF8.GetBytes(a), y = Encoding.UTF8.GetBytes(b);
            return x.Length == y.Length && CryptographicOperations.FixedTimeEquals(x, y);
        }

        private static async Task Send(Stream stream, int code, string reason, string type, byte[] body, bool headOnly, CancellationToken ct, string extra = "")
        {
            // Кэш запрещён всему, кроме значков программ пульта и файлов страницы (их ответ передаёт свой Cache-Control).
            string cache = extra.Contains("Cache-Control:", StringComparison.OrdinalIgnoreCase) ? "" : "Cache-Control: no-store\r\n";
            // 304 — без тела и без Content-Length (длина в нём означала бы длину самого файла).
            string length = code == 304 ? "" : $"Content-Length: {body.Length}\r\n";
            string header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\n{length}Connection: close\r\n" +
                            cache + "X-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n" + extra + "\r\n";
            byte[] head = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(head, ct);
            if (!headOnly) await stream.WriteAsync(body, ct);
            await stream.FlushAsync(ct);
            // По TLS — close_notify (сокет закроет Serve), по http — половина сокета: телефон дочитывает ответ до конца, без сброса.
            if (stream is System.Net.Security.SslStream tlsStream) try { await tlsStream.ShutdownAsync(); } catch { }
            if (stream is NetworkStream ns) try { ns.Socket.Shutdown(SocketShutdown.Send); } catch { }
        }

        /// <summary>Показания одной строкой JSON. Чего нет (NaN) — null: страница покажет прочерк.</summary>
        private string Json()
        {
            var d = live() ?? new LiveData();
            double total = 0;
            try { total = vramTotal?.Invoke() ?? 0; } catch { }
            var sb = new StringBuilder(1024);
            sb.Append("{\"rec\":").Append(d.Recording ? "true" : "false");
            sb.Append(",\"game\":").Append(JsonSerializer.Serialize(d.Game ?? ""));
            // Осторожный режим идущей записи (античит уровня ядра или выбор человека) — FPS не считается.
            sb.Append(",\"nofps\":").Append(d.Recording && (CautiousMode.Current?.Cautious ?? SessionRecorder.SkipsFps(d.Game ?? "")) ? "true" : "false");
            sb.Append(",\"sec\":").Append(Num(d.SessionSeconds, 0));
            sb.Append(",\"fps\":").Append(Num(d.Fps, 0));
            sb.Append(",\"cpu\":").Append(Num(d.CpuLoad, 0));
            sb.Append(",\"gpu\":").Append(Num(d.GpuLoad, 0));
            sb.Append(",\"gpuT\":").Append(Num(d.GpuTemp, 0));
            sb.Append(",\"vram\":").Append(Num(d.VramUsedGb, 1));
            sb.Append(",\"vramT\":").Append(total > 0 ? Num(total, 1) : "null");
            sb.Append(",\"ramF\":").Append(Num(d.RamFreeGb, 1));
            sb.Append(",\"ramT\":").Append(Num(d.RamTotalGb, 1));
            sb.Append(",\"ping\":").Append(Num(d.PingMs, 0));
            // Для экрана «Показатели»: худший 1 % за последние 30 с и температура процессора (MSI Afterburner, если запущен).
            double low = double.NaN;
            try { if (d.Recording) low = PhoneServer.host?.GameFeed()?.Frames?.Recent(30, 10, 1).Low1Fps ?? double.NaN; } catch { }
            sb.Append(",\"low\":").Append(Num(low, 0));
            sb.Append(",\"cpuT\":").Append(Num(Afterburner.CpuTempC(), 0));
            sb.Append(",\"pc\":").Append(JsonSerializer.Serialize(Environment.MachineName));
            sb.Append(",\"h\":[");
            lock (history)
                for (int i = 0; i < historyCount; i++) { if (i > 0) sb.Append(','); sb.Append(Num(history[i], 0)); }
            sb.Append("]}");
            return sb.ToString();
        }

        private static string Num(double v, int digits) =>
            double.IsNaN(v) || double.IsInfinity(v) ? "null" : Math.Round(v, digits).ToString(CultureInfo.InvariantCulture);

        /// <summary>Последние игры одной строкой JSON: игра, когда (текстом на языке программы), длительность, FPS, 1 %, плавность.</summary>
        private string GamesJson()
        {
            IReadOnlyList<GameSession> list = Array.Empty<GameSession>();
            try { list = sessions?.Invoke() ?? Array.Empty<GameSession>(); } catch { }
            var sb = new StringBuilder(1024);
            sb.Append("{\"s\":[");
            int n = 0;
            foreach (var s in list.Where(x => x != null).OrderByDescending(x => x.Start).Take(GamesShown))
            {
                if (n++ > 0) sb.Append(',');
                sb.Append("{\"g\":").Append(JsonSerializer.Serialize(s.Game ?? ""));
                sb.Append(",\"w\":").Append(JsonSerializer.Serialize(s.Start.ToString(L.En ? "MMM d, HH:mm" : "d MMM, HH:mm", L.Culture)));
                sb.Append(",\"d\":").Append(JsonSerializer.Serialize(Fmt.Duration(s.Duration)));
                sb.Append(",\"fps\":").Append(Num(s.AvgFps ?? double.NaN, 0));
                sb.Append(",\"low\":").Append(Num(s.Low1Fps ?? double.NaN, 0));
                sb.Append(",\"sm\":").Append(Num(s.Smoothness ?? double.NaN, 0));
                sb.Append(",\"t\":").Append(s.MaxTemp > 0 ? Num(s.MaxTemp, 0) : "null");
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>После закрытия (один раз): проверочный сервер возвращает подменённые список программ и звук.</summary>
        internal event Action Closed;

        public void Dispose()
        {
            try { stop.Cancel(); } catch { }
            try { sampler.Dispose(); } catch { }
            try { listener.Stop(); } catch { }
            try { tlsListener?.Stop(); } catch { }
            var done = Interlocked.Exchange(ref Closed, null);
            try { done?.Invoke(); } catch (Exception ex) { Log.Error("панель: закрытие проверочного сервера", ex); }
        }
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Только чтение: показывает, какой адрес был бы выбран, и на несколько секунд поднимает отдельный сервер
    /// на 127.0.0.1 (свободный порт, свой ключ, выдуманные показания), чтобы проверить ответы. Настройки не трогает.
    /// </summary>
    public static string SelfTest()
    {
        var lines = new List<string>();
        var fails = new List<string>();
        void Check(string name, bool ok, string detail = "")
        {
            lines.Add((ok ? "  да   " : "  НЕТ  ") + name + (detail.Length > 0 ? " — " + detail : ""));
            if (!ok) fails.Add(name);
        }

        var (address, adapter, trouble) = FindAddress();
        lines.Add(address != null ? $"Адрес для панели: {address} ({adapter})" : "Адрес для панели не выбран: " + trouble);
        var nets = Volatile.Read(ref trusted);
        lines.Add("Подсети частных сетей, из которых пускаем: " + (nets.Length == 0 ? "нет" : string.Join(", ", nets)));
        var cats = NetworkCategories();
        lines.Add("Тип сетей по Windows (интерфейс → 0 общедоступная, 1 частная, 2 доменная): "
                  + (cats == null ? "не ответила" : string.Join(", ", cats.Select(c => $"{c.Key} → {c.Value}"))));
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            {
                string ips = string.Join(", ", nic.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork).Select(u => u.Address.ToString()));
                if (ips.Length == 0) continue;
                lines.Add($"  подключение: {nic.Description} [{ips}]{(LooksVirtual(nic) ? " — виртуальное, не берём" : "")}");
            }
            bool busy = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == DefaultPort);
            lines.Add($"Порт {DefaultPort}: {(busy ? "занят, будет взят следующий свободный" : "свободен")}");
        }
        catch (Exception ex) { lines.Add("Список подключений не прочитан: " + ex.Message); }

        lines.Add("Сервер на 127.0.0.1:");
        const string key = "selftest";
        var fake = new LiveData { Recording = true, Game = "Проверка \"<игра>\"", SessionSeconds = 754, Fps = 143.6, CpuLoad = 37.2, GpuLoad = 91, VramUsedGb = 5.44, RamFreeGb = 3.14, RamTotalGb = 15.8 };
        Instance server = null;
        try
        {
            var fakeGames = new List<GameSession>
            {
                new() { Game = "Deadlock", Start = new DateTime(2026, 11, 21, 18, 5, 0), End = new DateTime(2026, 11, 21, 19, 17, 0), AvgFps = 143.4, Low1Fps = 97.6, Smoothness = 82, MaxTemp = 71 },
                new() { Game = "VALORANT", Start = new DateTime(2026, 11, 20, 21, 0, 0), End = new DateTime(2026, 11, 20, 22, 0, 0) },
                new() { Game = "Старая <игра>", Start = new DateTime(2026, 11, 19, 12, 0, 0), End = new DateTime(2026, 11, 19, 12, 30, 0), AvgFps = 60 },
            };
            server = Instance.TryStart(IPAddress.Loopback, 0, 1, key, () => fake, () => 8, out string problem, () => fakeGames);
            Check("сервер поднялся", server != null, server != null ? "порт " + server.Port : problem);
            if (server != null)
            {
                int port = server.Port;
                string Ask(string request, int waitMs = 3000) => Raw(port, Encoding.ASCII.GetBytes(request), waitMs);
                static int Code(string response) => response.Length >= 12 && int.TryParse(response.AsSpan(9, 3), out int c) ? c : 0;
                static string Body(string response) { int i = response.IndexOf("\r\n\r\n", StringComparison.Ordinal); return i < 0 ? "" : response[(i + 4)..]; }

                string page = Ask($"GET /{key}/ HTTP/1.1\r\nHost: x\r\n\r\n");
                Check("страница по ключу", Code(page) == 200 && Body(page).StartsWith("<!doctype html>") && page.Contains("Content-Security-Policy:"), $"{Body(page).Length} знаков");
                Check("страница без внешних ресурсов", !Body(page).Contains("src=\"http") && !Body(page).Contains("href=\"http") && !Body(page).Contains("url(") && !Body(page).Contains("@import"));
                Check("страница не упоминает температуру процессора", !Body(page).Contains("cpuT"));

                Thread.Sleep(200);          // первый замер для ряда FPS
                string json = Ask($"GET /{key}/d HTTP/1.1\r\nHost: x\r\n\r\n");
                bool jsonOk = false; string jsonNote = "";
                try
                {
                    using var doc = JsonDocument.Parse(Body(json));
                    var r = doc.RootElement;
                    jsonOk = Code(json) == 200 && r.GetProperty("rec").GetBoolean() && r.GetProperty("game").GetString() == fake.Game
                             && r.GetProperty("fps").GetDouble() == 144 && r.GetProperty("vram").GetDouble() == 5.4 && r.GetProperty("vramT").GetDouble() == 8
                             && r.GetProperty("gpuT").ValueKind == JsonValueKind.Null && r.GetProperty("ping").ValueKind == JsonValueKind.Null
                             && r.GetProperty("h").GetArrayLength() >= 1;
                    jsonNote = Body(json);
                }
                catch (Exception ex) { jsonNote = ex.Message; }
                Check("показания в JSON, пустые — null", jsonOk, jsonNote);

                string gamesJson = Ask($"GET /{key}/s HTTP/1.1\r\nHost: x\r\n\r\n");
                bool gamesOk = false; string gamesNote = "";
                try
                {
                    using var doc = JsonDocument.Parse(Body(gamesJson));
                    var s = doc.RootElement.GetProperty("s");
                    gamesOk = Code(gamesJson) == 200 && s.GetArrayLength() == 3 && s[0].GetProperty("g").GetString() == "Deadlock"
                              && s[0].GetProperty("fps").GetDouble() == 143 && s[0].GetProperty("low").GetDouble() == 98 && s[0].GetProperty("sm").GetDouble() == 82
                              && s[1].GetProperty("fps").ValueKind == JsonValueKind.Null && s[2].GetProperty("g").GetString() == "Старая <игра>";
                    gamesNote = Body(gamesJson);
                }
                catch (Exception ex) { gamesNote = ex.Message; }
                Check("последние игры в JSON: новые первыми, FPS, 1 %, плавность; без замера — null", gamesOk, gamesNote);
                Check("по ключу открывается новая страница панели (PanelWeb, index.html)", PanelWeb.Files().TryGetValue("index.html", out var index) && Body(page) == Encoding.UTF8.GetString(index.Body));

                Check("без ключа — 404", Code(Ask("GET / HTTP/1.1\r\nHost: x\r\n\r\n")) == 404);
                Check("чужой ключ — 404", Code(Ask("GET /abcdef/ HTTP/1.1\r\nHost: x\r\n\r\n")) == 404 && Code(Ask("GET /abcdef/d HTTP/1.1\r\nHost: x\r\n\r\n")) == 404);
                Check("путь к файлам — 404", Code(Ask($"GET /{key}/../../Windows/win.ini HTTP/1.1\r\nHost: x\r\n\r\n")) == 404
                                             && Code(Ask($"GET /{key}/d/..%2f..%2fsettings.json HTTP/1.1\r\nHost: x\r\n\r\n")) == 404);
                Check("запись запрещена — 405", Code(Ask($"POST /{key}/d HTTP/1.1\r\nHost: x\r\nContent-Length: 0\r\n\r\n")) == 405);
                Check("длинный запрос — 431", Code(Ask($"GET /{key}/ HTTP/1.1\r\nHost: x\r\nX-Pad: {new string('a', 6000)}\r\n\r\n")) == 431);
                Check("мусор вместо запроса — 400", Code(Ask("\x16\x03\x01 мусор\r\n\r\n")) == 400);

                var watch = System.Diagnostics.Stopwatch.StartNew();
                string slow = Ask($"GET /{key}/ HTTP/1.1\r\nHost:", HeaderTimeoutMs + 3000);      // запрос оборван на полуслове
                Check("незаконченный заголовок обрывается за 1,5 с", slow.Length == 0 && watch.ElapsedMilliseconds < HeaderTimeoutMs + 1200, $"{watch.ElapsedMilliseconds} мс");

                // С одного адреса — не больше MaxPerAddress соединений сразу: лишнее получает 503, после их закрытия сервер снова отвечает.
                var idle = new List<TcpClient>();
                try
                {
                    for (int i = 0; i < MaxPerAddress; i++) { var c = new TcpClient(); c.Connect(IPAddress.Loopback, port); idle.Add(c); }
                    Thread.Sleep(300);
                    string extra = Ask($"GET /{key}/d HTTP/1.1\r\nHost: x\r\n\r\n", 1000);
                    Check("лишнее соединение с одного адреса получает 503 с Retry-After, а не сброс", Code(extra) == 503 && extra.Contains("Retry-After: 1\r\n"), $"код {Code(extra)}");
                }
                finally { foreach (var c in idle) c.Dispose(); }
                Thread.Sleep(300);
                Check("после этого сервер отвечает", Code(Ask($"GET /{key}/d HTTP/1.1\r\nHost: x\r\n\r\n")) == 200);

                var (devices, last) = server.Clients();
                Check("счётчик устройств", devices == 1 && (DateTime.Now - last).TotalSeconds < 10, $"устройств: {devices}");

                string url = server.Url;
                var qr = QrCode.Encode(url);
                Check("QR-код адреса собирается и разбирается обратно", qr != null && QrCode.DecodeForTest(qr) == url, qr != null ? $"{url} → {qr.GetLength(0)}×{qr.GetLength(0)}" : url);
                Check("QR-код самого длинного адреса", QrCode.DecodeForTest(QrCode.Encode("http://192.168.255.255:65000/" + new string('z', 32) + "/")) != null);
            }
        }
        catch (Exception ex) { Check("самопроверка сервера", false, ex.Message); }
        finally { server?.Dispose(); }

        Check("после закрытия порт свободен", server == null || Raw(server.Port, "GET / HTTP/1.1\r\n\r\n"u8.ToArray(), 500).Length == 0);
        Check("ключ: двенадцать знаков без похожих", ValidKey(NewKey()) && NewKey().Length == KeyLength && NewKey() != NewKey() && NewKey().All(c => KeyAlphabet.Contains(c)));
        Check("шестизначный ключ прежних версий не принимается (будет заменён)", !ValidKey("abcdef") && !ValidKey("abcdefghjkm") && !ValidKey("ABCDEFGHJKMN") && ValidKey("abcdefghjkmn"));
        Check("подсети: 192.168.1.77 в 192.168.1.5/24, 192.168.2.1 — нет, 10.9.8.7 в 10.0.0.1/8",
            InSubnet(IPAddress.Parse("192.168.1.77"), IPAddress.Parse("192.168.1.5"), 24) && !InSubnet(IPAddress.Parse("192.168.2.1"), IPAddress.Parse("192.168.1.5"), 24)
            && InSubnet(IPAddress.Parse("10.9.8.7"), IPAddress.Parse("10.0.0.1"), 8));
        var saved = Volatile.Read(ref trusted);
        try
        {
            Volatile.Write(ref trusted, new[] { MakeSubnet(IPAddress.Parse("192.168.1.5"), 24) });
            Check("пускаем: этот компьютер и частная подсеть; не пускаем: соседнюю подсеть, VPN 26.x, интернет",
                ClientAllowed(IPAddress.Loopback) && ClientAllowed(IPAddress.Parse("192.168.1.20")) && ClientAllowed(IPAddress.Parse("192.168.1.20").MapToIPv6())
                && !ClientAllowed(IPAddress.Parse("192.168.7.20")) && !ClientAllowed(IPAddress.Parse("10.0.0.5")) && !ClientAllowed(IPAddress.Parse("26.1.2.3")) && !ClientAllowed(IPAddress.Parse("8.8.8.8")));
            // Роутер с разными подсетями для Wi-Fi и кабеля: телефон 192.168.0.x стучится на адрес компьютера в частной сети.
            var oldLocal = Volatile.Read(ref trustedLocal);
            Volatile.Write(ref trustedLocal, new[] { IPAddress.Parse("192.168.1.5") });
            Check("Wi-Fi и кабель в разных подсетях одного роутера: пускаем на адрес частной сети, не пускаем на адрес VPN и с адреса из интернета",
                ClientAllowed(IPAddress.Parse("192.168.0.23"), IPAddress.Parse("192.168.1.5"))
                && ClientAllowed(IPAddress.Parse("192.168.0.23"), IPAddress.Parse("192.168.1.5").MapToIPv6())
                && !ClientAllowed(IPAddress.Parse("10.147.17.4"), IPAddress.Parse("10.147.17.1"))
                && !ClientAllowed(IPAddress.Parse("26.1.2.3"), IPAddress.Parse("192.168.1.5"))
                && !ClientAllowed(IPAddress.Parse("192.168.0.23")));
            Volatile.Write(ref trustedLocal, oldLocal);
            Volatile.Write(ref trusted, Array.Empty<Subnet>());
            Check("в общедоступной сети не пускаем никого, кроме этого компьютера", !ClientAllowed(IPAddress.Parse("192.168.1.20")) && ClientAllowed(IPAddress.Loopback));
        }
        finally { Volatile.Write(ref trusted, saved); }
        Check("домашние адреса", IsHomeAddress(IPAddress.Parse("192.168.1.5")) && IsHomeAddress(IPAddress.Parse("10.1.2.3")) && IsHomeAddress(IPAddress.Parse("172.20.0.1"))
                                 && !IsHomeAddress(IPAddress.Parse("26.10.20.30")) && !IsHomeAddress(IPAddress.Parse("8.8.8.8")) && !IsHomeAddress(IPAddress.Parse("172.32.0.1")) && !IsHomeAddress(IPAddress.Loopback));

        // Брандмауэр: разбор ответа проверки (ничего не запускается).
        Check("брандмауэр: разрешение для частной сети есть — молчим", FirewallText("BLOCK=0 ALLOW=1 PUB=0 ON=True SHIELD=NotConfigured") == "");
        Check("брандмауэр: правило «Блокировать» — совет", FirewallText("BLOCK=1 ALLOW=1 PUB=0 ON=True SHIELD=NotConfigured").Contains("«Блокировать»"));
        Check("брандмауэр: разрешение только для общедоступных сетей — так и сказано",
            FirewallText("BLOCK=0 ALLOW=0 PUB=1 ON=True SHIELD=NotConfigured") is { Length: > 0 } pubText && pubText != FirewallText("BLOCK=0 ALLOW=0 PUB=0 ON=True SHIELD=NotConfigured"));
        Check("брандмауэр: «Блокировать все входящие» в частной сети — совет снять отметку",
            FirewallText("BLOCK=0 ALLOW=1 PUB=0 ON=True SHIELD=False") is { Length: > 0 } shieldText && shieldText != FirewallText("BLOCK=1 ALLOW=1 PUB=0 ON=True SHIELD=NotConfigured"));
        Check("брандмауэр: «это безопасно, только для Пульс ПК» — под разрешением программы, не под «Блокировать все входящие»",
            FirewallIsShield("BLOCK=0 ALLOW=1 PUB=0 ON=True SHIELD=False") && !FirewallIsShield("BLOCK=1 ALLOW=0 PUB=0 ON=True SHIELD=NotConfigured")
            && !FirewallIsShield("BLOCK=0 ALLOW=1 PUB=0 ON=False SHIELD=False")
            && !FirewallAdvice(new State { Firewall = "x", FirewallShield = true }).Contains(FirewallSafe)
            && FirewallAdvice(new State { Firewall = "x" }).Contains(FirewallSafe) && FirewallAdvice(new State()) == "");
        Check("брандмауэр выключен — молчим", FirewallText("BLOCK=0 ALLOW=0 PUB=0 ON=False SHIELD=NotConfigured") == "");
        Check("брандмауэр: PowerShell не ответил — молчим", FirewallText("") == "" && FirewallText(null) == "");

        // «Проверить связь»: что дошло до сервера с начала проверки (чистая функция).
        var t0 = new DateTime(2026, 12, 7, 20, 0, 0);
        State Run(Action<State> set) { var st = new State { Enabled = true, Running = true }; set?.Invoke(st); return st; }
        var waitR = Reach(t0, t0.AddSeconds(10), Run(null));
        Check("связь: ждём телефон — ответа ещё нет", !waitR.Done && waitR.Text.Contains("50"), waitR.Text);
        var okR = Reach(t0, t0.AddSeconds(12), Run(st => st.NewDevice = t0.AddSeconds(8)));
        Check("связь: страница открылась — всё в порядке", okR.Done && okR.Ok);
        Check("связь: прежний запрос до проверки не считается", !Reach(t0, t0.AddSeconds(12), Run(st => st.NewDevice = t0.AddSeconds(-30))).Done);
        Check("связь: «Проверить связь» не смотрит на счётчик устройств и последний запрос — только на отметку нового телефона",
            !Reach(t0, t0.AddSeconds(12), Run(st => { st.Devices = 1; st.LastRequest = t0.AddSeconds(11); })).Done);
        {
            // То, что ставит отметку нового телефона (Seen) и отметку соединения (OnLine перед contactTicks): повторный запрос того же
            // адреса в пределах 6 с — телефон уже на связи, не новый; после паузы больше 6 с — снова новый.
            var seen = new Dictionary<string, DateTime>();
            var u0 = new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc);
            bool first = Instance.MarkSeen(seen, "192.168.1.50", u0);
            bool onlineSoon = Instance.OnLineAt(seen, "192.168.1.50", u0.AddSeconds(3));
            bool repeat = Instance.MarkSeen(seen, "192.168.1.50", u0.AddSeconds(3));
            bool other = Instance.MarkSeen(seen, "192.168.1.51", u0.AddSeconds(4));
            bool offlineLater = !Instance.OnLineAt(seen, "192.168.1.50", u0.AddSeconds(10));
            bool back = Instance.MarkSeen(seen, "192.168.1.50", u0.AddSeconds(10));
            Check("связь: запросы телефона, который уже на связи, — не ответ про новый телефон",
                first && onlineSoon && !repeat && other && offlineLater && back && !Instance.OnLineAt(seen, null, u0) && !Instance.OnLineAt(seen, "10.0.0.9", u0));
        }
        var vpnR = Reach(t0, t0.AddSeconds(12), Run(st => { st.Rejected = "10.8.0.4"; st.RejectedAt = t0.AddSeconds(3); }));
        Check("связь: чужой адрес — VPN или гостевая сеть", vpnR.Done && !vpnR.Ok && vpnR.Text.Contains("10.8.0.4") && vpnR.Text.Contains("VPN"));
        var keyR = Reach(t0, t0.AddSeconds(12), Run(st => st.WrongKeyAt = t0.AddSeconds(4)));
        Check("связь: старый адрес — навести камеру заново", keyR.Done && !keyR.Ok && keyR.Text.Length > 0 && keyR.Text != vpnR.Text);
        Check("связь: соединение есть, страницы нет — через 5 с говорим", Reach(t0, t0.AddSeconds(12), Run(st => st.LastContact = t0.AddSeconds(5))).Done
            && !Reach(t0, t0.AddSeconds(7), Run(st => st.LastContact = t0.AddSeconds(5))).Done);
        var fwR = Reach(t0, t0.AddSeconds(61), Run(st => st.Firewall = "брандмауэр X"));
        Check("связь: не достучался, брандмауэр мешает — причина брандмауэр и почему это безопасно", fwR.Done && fwR.Text.Contains("брандмауэр X") && fwR.Text.Contains(FirewallSafe));
        var isoR = Reach(t0, t0.AddSeconds(61), Run(st => st.WiredOnly = true));
        Check("связь: не достучался — гостевая сеть, изоляция клиентов, VPN; кабель — обычно одна сеть",
            isoR.Done && !isoR.Ok && isoR.Text.Contains("AP isolation") && isoR.Text.Contains("VPN")
            && isoR.Text.Length > Reach(t0, t0.AddSeconds(61), Run(null)).Text.Length);
        Check("связь: совет не предлагает переводить компьютер на Wi-Fi",
            !isoR.Text.Contains("Подключите компьютер") && !isoR.Text.Contains("компьютер ещё и к Wi-Fi"));
        Check("связь: страница выключена — сначала включить", Reach(t0, t0, new State { Enabled = false }).Done);
        Check("соединение с этого компьютера — не телефон", !FromOtherDevice(IPAddress.Loopback, IPAddress.Loopback)
            && !FromOtherDevice(IPAddress.Parse("10.254.77.5"), IPAddress.Parse("10.254.77.5")) && FromOtherDevice(IPAddress.Parse("10.254.77.20"), IPAddress.Parse("10.254.77.5"))
            && !FromOtherDevice(null, null));

        lines.Insert(0, fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Для проверок: отдельный сервер только на 127.0.0.1, свободный порт, свой ключ, пустые показания. Настройки не трогает.
    /// Как настоящий запуск, может поднять список программ и поток звука — только из тестовых источников:
    /// apps — источники AppCatalog (список собирается из них, настоящий компьютер не читается), audio — поток звука на заглушке.
    /// Не заданы — список программ и звук не запускаются (как раньше). Закрыть — Dispose (слушатель и все соединения,
    /// включая WebSocket); прежний список программ и поток звука возвращаются.
    /// </summary>
    internal static IDisposable TestServer(string key, out int port, AppCatalog.Sources apps = null, AudioEngine audio = null)
    {
        var s = Instance.TryStart(IPAddress.Loopback, 0, 1, key, () => new LiveData(), () => 0, out _);
        port = s?.Port ?? 0;
        if (s == null) return null;
        if (apps != null)
        {
            var keepSources = AppCatalog.TestSources;
            var pin = AppCatalog.UseForTest(Array.Empty<AppEntry>());      // настоящий снимок вернётся при закрытии
            AppCatalog.TestSources = apps;
            AppCatalog.RebuildNow();
            AppCatalog.WaitIdle(5000);
            s.Closed += () => { AppCatalog.WaitIdle(5000); AppCatalog.TestSources = keepSources; pin.Dispose(); };
        }
        if (audio != null)
        {
            var keepAudio = AudioWorker.UseForTest(audio);
            AudioWorker.Start();
            s.Closed += () => { AudioWorker.Stop(); AudioWorker.UseForTest(keepAudio); };
        }
        return s;
    }

    /// <summary>Для проверок: счётчик телефонов сервера, поднятого TestServer.</summary>
    internal static (int Devices, DateTime Last) TestClients(IDisposable server) => server is Instance s ? s.Clients() : (0, DateTime.MinValue);

    /// <summary>Для проверок: порт TLS сервера, поднятого TestServer (0 — TLS не поднялся).</summary>
    internal static int TestTlsPort(IDisposable server) => server is Instance s ? s.TlsPort : 0;

    /// <summary>Сырой запрос к 127.0.0.1 и весь ответ текстом (пусто — соединение не удалось или закрыто без ответа).</summary>
    private static string Raw(int port, byte[] request, int waitMs)
    {
        try
        {
            using var client = new TcpClient();
            if (!client.ConnectAsync(IPAddress.Loopback, port).Wait(1000)) return "";
            client.ReceiveTimeout = waitMs; client.SendTimeout = 2000;
            var stream = client.GetStream();
            stream.Write(request);
            using var memory = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) memory.Write(buffer, 0, read);
            return Encoding.UTF8.GetString(memory.ToArray());
        }
        catch { return ""; }
    }

    // ───────────── Значок и установка на iPhone ─────────────
    // Своё приложение для iPhone без Mac и подписи Apple не собрать, поэтому панель ставится как приложение «на экран Домой»:
    // значок на рабочем столе телефона, открывается во весь экран без строки адреса Safari.
    // Профиль .mobileconfig содержит только этот значок (Web Clip) — никаких других настроек телефона.

    private static readonly byte[] IconBytes = LoadIcon();

    private static byte[] LoadIcon()
    {
        try
        {
            using var s = typeof(PhoneServer).Assembly.GetManifestResourceStream("apple-touch-icon.png");
            if (s == null) return Array.Empty<byte>();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return Array.Empty<byte>(); }
    }

    private static string Manifest(string key) =>
        "{\"name\":" + JsonSerializer.Serialize(L.T("Пульс ПК")) + ",\"short_name\":" + JsonSerializer.Serialize(L.T("Пульс ПК")) + ",\"start_url\":\"/" + key + "/\",\"scope\":\"/" + key + "/\"," +
        "\"display\":\"standalone\",\"background_color\":\"#F2EEE5\",\"theme_color\":\"#F2EEE5\"," +
        "\"icons\":[{\"src\":\"/" + key + "/icon.png\",\"sizes\":\"180x180\",\"type\":\"image/png\"}]}";

    /// <summary>Постоянный идентификатор из строки: повторная установка профиля заменяет прежний, а не добавляет второй значок.</summary>
    private static string StableUuid(string seed)
    {
        byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes("PulsePC.phone." + seed));
        h[6] = (byte)((h[6] & 0x0F) | 0x50); h[8] = (byte)((h[8] & 0x3F) | 0x80);
        return new Guid(h.AsSpan(0, 16)).ToString().ToUpperInvariant();
    }

    /// <summary>Профиль для iPhone: один значок «Пульс ПК», открывающий панель во весь экран.</summary>
    public static byte[] Profile(string url, string key)
    {
        static string X(string s) => System.Security.SecurityElement.Escape(s);
        string clip = StableUuid("clip"), root = StableUuid("root");
        string app = X(L.T("Пульс ПК"));
        string clipText = X(L.T("Значок панели «Пульс ПК» на экране «Домой»."));
        string title = X(L.T("Пульс ПК — панель на телефоне"));
        string about = X(L.T("Добавляет значок «Пульс ПК» на экран «Домой». Он открывает показания компьютера во время игры во весь экран. Других настроек телефона профиль не меняет; удалить его можно в «Настройки» → «Основные» → «VPN и управление устройством»."));
        string xml = $"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>PayloadContent</key>
	<array>
		<dict>
			<key>PayloadType</key><string>com.apple.webClip.managed</string>
			<key>PayloadVersion</key><integer>1</integer>
			<key>PayloadIdentifier</key><string>ru.pulsepc.phone.webclip</string>
			<key>PayloadUUID</key><string>{clip}</string>
			<key>PayloadDisplayName</key><string>{app}</string>
			<key>PayloadDescription</key><string>{clipText}</string>
			<key>Label</key><string>{app}</string>
			<key>URL</key><string>{X(url)}</string>
			<key>Icon</key><data>{Convert.ToBase64String(IconBytes)}</data>
			<key>FullScreen</key><true/>
			<key>IgnoreManifestScope</key><true/>
			<key>IsRemovable</key><true/>
			<key>Precomposed</key><true/>
		</dict>
	</array>
	<key>PayloadType</key><string>Configuration</string>
	<key>PayloadVersion</key><integer>1</integer>
	<key>PayloadIdentifier</key><string>ru.pulsepc.phone</string>
	<key>PayloadUUID</key><string>{root}</string>
	<key>PayloadDisplayName</key><string>{title}</string>
	<key>PayloadDescription</key><string>{about}</string>
	<key>PayloadOrganization</key><string>{app}</string>
	<key>PayloadRemovalDisallowed</key><false/>
</dict>
</plist>
""";
        return Encoding.UTF8.GetBytes(xml);
    }

    /// <summary>Профиль для текущего адреса панели (null — панель не запущена).</summary>
    public static byte[] CurrentProfile()
    {
        lock (Gate)
        {
            if (current == null) return null;
            return Profile(current.Url, current.Key);
        }
    }
}
