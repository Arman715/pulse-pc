using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PulsePC.Services;

/// <summary>Накопительные счётчики пинга: по разнице двух снимков считается статистика за игровую сессию.</summary>
public struct NetCounters
{
    public long Sent, Lost, Received;
    public double SumMs, SumAbsDiff;

    public NetCounters Minus(NetCounters start) => new()
    {
        Sent = Sent - start.Sent, Lost = Lost - start.Lost, Received = Received - start.Received,
        SumMs = SumMs - start.SumMs, SumAbsDiff = SumAbsDiff - start.SumAbsDiff,
    };
}

/// <summary>Один адрес, до которого измеряется задержка. Хранит последние 60 замеров (две минуты).</summary>
public sealed class PingTarget
{
    private const int Capacity = 60;
    private readonly object gate = new();
    private readonly List<double> values = new();    // NaN = пакет потерян
    private NetCounters counters;
    private double lastOk = double.NaN;

    public string Host { get; set; }

    public NetCounters Counters { get { lock (gate) return counters; } }

    /// <summary>
    /// Отметка начала отрезка (игровой сессии). Первый замер после отметки сравнивается с последним замером до неё —
    /// эта разница не принадлежит отрезку и вычитается из разброса (см. End).
    /// </summary>
    public sealed class Mark
    {
        internal NetCounters Start;
        internal bool Anchored, Seen;
        internal double CrossDiff;
    }

    private readonly List<Mark> marks = new();

    public Mark Begin()
    {
        lock (gate)
        {
            var m = new Mark { Start = counters, Anchored = !double.IsNaN(lastOk) };
            marks.Add(m);
            return m;
        }
    }

    /// <summary>Счётчики за отрезок и разница через его начало (0, если её не было).</summary>
    public NetCounters End(Mark m, out double crossDiff)
    {
        lock (gate)
        {
            marks.Remove(m);
            crossDiff = m.Seen && m.Anchored ? m.CrossDiff : 0;
            return counters.Minus(m.Start);
        }
    }

    public void Add(double ms)
    {
        lock (gate)
        {
            values.Add(ms);
            if (values.Count > Capacity) values.RemoveAt(0);
            counters.Sent++;
            if (double.IsNaN(ms)) { counters.Lost++; return; }
            counters.Received++;
            counters.SumMs += ms;
            double diff = double.IsNaN(lastOk) ? 0 : Math.Abs(ms - lastOk);
            if (!double.IsNaN(lastOk)) counters.SumAbsDiff += diff;
            foreach (var m in marks)
                if (!m.Seen) { m.Seen = true; m.CrossDiff = double.IsNaN(lastOk) ? 0 : diff; m.Anchored &= !double.IsNaN(lastOk); }
            lastOk = ms;
        }
    }

    /// <summary>
    /// Забыть последние n потерянных пакетов: выяснилось, что сеть просто не пропускает пинг до этого адреса, — это не потери.
    /// </summary>
    public void Forget(int n)
    {
        lock (gate)
        {
            while (n-- > 0 && values.Count > 0 && double.IsNaN(values[^1]))
            {
                values.RemoveAt(values.Count - 1);
                counters.Sent--; counters.Lost--;
            }
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            values.Clear();
            lastOk = double.NaN;
            // Ряд начат заново: первый новый замер не сравнивается со старым, вычитать нечего.
            foreach (var m in marks) if (!m.Seen) m.Anchored = false;
        }
    }

    public double[] Snapshot() { lock (gate) return values.ToArray(); }

    /// <summary>Последнее значение, среднее, разброс (среднее изменение между соседними замерами) и потери за окно.</summary>
    public (double Last, double Avg, double Jitter, double LossPct, int Count) Stats()
    {
        double[] v = Snapshot();
        if (v.Length == 0) return (double.NaN, double.NaN, double.NaN, double.NaN, 0);
        var ok = v.Where(x => !double.IsNaN(x)).ToArray();
        double jitter = double.NaN;
        if (ok.Length > 1)
        {
            double sum = 0;
            for (int i = 1; i < ok.Length; i++) sum += Math.Abs(ok[i] - ok[i - 1]);
            jitter = sum / (ok.Length - 1);
        }
        return (v[^1], ok.Length > 0 ? ok.Average() : double.NaN, jitter, 100.0 * (v.Length - ok.Length) / v.Length, v.Length);
    }
}

/// <summary>
/// Сетевой монитор: раз в две секунды измеряет задержку до роутера и до интернета.
/// Работает только когда это нужно (открыта страница «Сеть» или идёт запись игровой сессии).
/// </summary>
public sealed class NetMonitor : IDisposable
{
    private volatile bool disposed;
    private int loops;

    /// <summary>
    /// Куда меряется задержка до интернета: 1.1.1.1, а если он в этой сети не отвечает ни на пинг, ни на DNS-запрос
    /// (провайдер режет Cloudflare) — 8.8.8.8, затем 77.88.8.8. Иначе программа писала бы «нет выхода в интернет» при живом интернете.
    /// </summary>
    internal static readonly string[] InternetHosts = { "1.1.1.1", "8.8.8.8", "77.88.8.8" };

    public PingTarget Internet { get; } = new() { Host = InternetHosts[0] };
    public PingTarget Router { get; } = new() { Host = null };
    public volatile string AdapterText = "";
    /// <summary>
    /// Мерить сейчас (открыта страница сети или идёт запись игры). Выключено — поток спит до включения, а не просыпается
    /// дважды в секунду проверить флаг.
    /// </summary>
    public bool Active
    {
        get => active;
        set
        {
            if (active == value) return;
            active = value;
            if (value) Signal();
        }
    }
    private volatile bool active;
    private readonly SemaphoreSlim wake = new(0, 1);

    private void Signal()
    {
        try { if (wake.CurrentCount == 0) wake.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
    }
    /// <summary>В интернет Windows ходит через VPN (имя подключения — VpnName). Роутер тогда берётся из обычного подключения.</summary>
    public volatile bool Vpn;
    public volatile string VpnName = "";
    /// <summary>
    /// Пинг до 1.1.1.1 не проходит (многие VPN не пропускают ICMP), а DNS-запрос к тому же 1.1.1.1 — проходит: задержка до
    /// интернета меряется им. Иначе программа писала бы «нет выхода в интернет», когда интернет есть.
    /// </summary>
    public volatile bool InternetByDns;
    private int icmpMisses, backOk;

    /// <summary>Пришёл новый замер (вызывается из фонового потока).</summary>
    public event Action Sampled;

    public void Start() => Task.Run(Loop);

    private async Task Loop()
    {
        using var pingA = new Ping();
        using var pingB = new Ping();
        while (!disposed)
        {
            if (!active) { try { await wake.WaitAsync(TimeSpan.FromMinutes(1)); } catch (ObjectDisposedException) { break; } continue; }
            try
            {
                if (loops++ % 30 == 0) RefreshAdapter();
                var started = DateTime.UtcNow;
                var internet = InternetByDns ? DnsPing(Internet.Host) : Send(pingA, Internet.Host);
                var router = Router.Host != null ? Send(pingB, Router.Host) : Task.FromResult(double.NaN);
                double inet = await internet;
                icmpMisses = double.IsNaN(inet) ? icmpMisses + 1 : 0;
                if (icmpMisses >= 3)
                {
                    // Три замера подряд без ответа — ищем, что отвечает: пинг или DNS-запрос к 1.1.1.1, 8.8.8.8, 77.88.8.8.
                    // Ответил — интернет есть, а пинг режет VPN, провайдер или роутер. Никто — интернета нет; следующий поиск через ~30 с.
                    var found = await FindInternet(h => Send(pingA, h), DnsPing);
                    bool fresh = icmpMisses == 3;
                    icmpMisses = found == null ? -12 : 0;
                    backOk = 0;
                    if (found is { } f && (f.Host != Internet.Host || f.Dns != InternetByDns))
                    {
                        if (fresh) Internet.Forget(2);      // этот замер ещё не записан, записаны два до него
                        Internet.Host = f.Host; InternetByDns = f.Dns; Internet.Reset();
                        inet = f.Dns ? await DnsPing(f.Host) : await Send(pingA, f.Host);
                    }
                }
                else if (loops % 30 == 0 && (InternetByDns || Internet.Host != InternetHosts[0]))
                {
                    // Раз в минуту проверка: пинг до 1.1.1.1 прошёл три раза подряд — обычный замер (один случайный ответ — ещё не повод).
                    double direct = await Send(pingA, InternetHosts[0]);
                    backOk = double.IsNaN(direct) ? 0 : backOk + 1;
                    if (backOk >= 3)
                    {
                        Internet.Host = InternetHosts[0]; InternetByDns = false; icmpMisses = 0; backOk = 0; Internet.Reset();
                        inet = direct;
                    }
                }
                Internet.Add(inet);
                if (Router.Host != null) Router.Add(await router);
                Sampled?.Invoke();
                int rest = 2000 - (int)(DateTime.UtcNow - started).TotalMilliseconds;
                if (rest > 0) await Task.Delay(rest);
            }
            catch { await Task.Delay(2000); }
        }
    }

    /// <summary>
    /// Первый отвечающий адрес из InternetHosts: сначала пингом, потом DNS-запросом (Dns = true). null — не ответил никто.
    /// </summary>
    internal static async Task<(string Host, bool Dns)?> FindInternet(Func<string, Task<double>> ping, Func<string, Task<double>> dns)
    {
        foreach (var host in InternetHosts)
        {
            if (!double.IsNaN(await ping(host))) return (host, false);
            if (!double.IsNaN(await dns(host))) return (host, true);
        }
        return null;
    }

    /// <summary>Кто держит адрес замера — для подписи: «Google», «Яндекс»; у 1.1.1.1 — пусто.</summary>
    internal static string HostOwner(string host) => host switch { "8.8.8.8" => "Google", "77.88.8.8" => L.T("Яндекс"), _ => "" };

    /// <summary>
    /// Задержка DNS-запросом (UDP 53): вопрос «cloudflare.com, A» и время до ответа. Проходит там, где ICMP закрыт
    /// (многие VPN), и показывает настоящий путь до сервера. NaN — ответа нет за секунду.
    /// </summary>
    internal static async Task<double> DnsPing(string host)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(host, 53);
            var q = DnsQuery((ushort)Random.Shared.Next(1, 65535), "cloudflare.com");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await udp.SendAsync(q, q.Length);
            using var cts = new CancellationTokenSource(1000);
            var res = await udp.ReceiveAsync(cts.Token);
            double ms = sw.Elapsed.TotalMilliseconds;
            return res.Buffer.Length >= 12 && res.Buffer[0] == q[0] && res.Buffer[1] == q[1] && (res.Buffer[2] & 0x80) != 0 ? Math.Max(ms, 0.5) : double.NaN;
        }
        catch { return double.NaN; }
    }

    /// <summary>DNS-запрос типа A: заголовок (рекурсия), одно имя. Публичный ради самопроверки.</summary>
    internal static byte[] DnsQuery(ushort id, string name)
    {
        var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.'))
        {
            b.Add((byte)label.Length);
            b.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        b.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        return b.ToArray();
    }

    /// <summary>
    /// Подключение VPN: тип «туннель»/PPP или известные имена (WireGuard, OpenVPN, Outline, AmneziaWG, WARP…).
    /// Radmin VPN и Hamachi — тоже VPN, но через них интернет обычно не идёт; сюда они попадают, только если через них
    /// Windows действительно выходит к 1.1.1.1.
    /// </summary>
    internal static bool IsVpn(NetworkInterface nic) =>
        nic.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel || IsVpnName(nic.Description + " " + nic.Name);

    internal static bool IsVpnName(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text ?? "",
            @"\b(VPN|TAP-Windows|TAP-|Wintun|WireGuard|OpenVPN|Outline|Amnezia|AmneziaWG|ZeroTier|Tailscale|Radmin|Hamachi|WARP|Cloudflare|NordLynx|Proton|Mullvad|Hiddify|sing-?box|v2ray|Clash|TUN)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static async Task<double> Send(Ping ping, string host)
    {
        try
        {
            var reply = await ping.SendPingAsync(host, 1000);
            return reply.Status == IPStatus.Success ? Math.Max(reply.RoundtripTime, 0.5) : double.NaN;
        }
        catch { return double.NaN; }
    }

    /// <summary>
    /// Адрес этого компьютера на том подключении, через которое Windows на самом деле ходит в интернет.
    /// Сокет ничего не отправляет: система лишь выбирает маршрут. Так виртуальные сети (Radmin VPN и подобные),
    /// у которых тоже есть свой шлюз, не принимаются за домашний роутер.
    /// </summary>
    internal static IPAddress LocalAddressToInternet()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("1.1.1.1", 53);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch { return null; }
    }

    /// <summary>Активное подключение и адрес роутера.</summary>
    private void RefreshAdapter()
    {
        try
        {
            var local = LocalAddressToInternet();
            var nics = NetworkInterface.GetAllNetworkInterfaces();
            // Через VPN: адаптер выхода в интернет — туннель, у него нет настоящего роутера (или «роутер» — адрес внутри
            // туннеля, отсюда пинг 1 мс). Роутер берётся из обычного подключения (кабель, Wi-Fi), а в строке — «через VPN».
            var exit = local == null ? null : nics.FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                && n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(local)));
            bool vpn = exit != null && IsVpn(exit);
            Vpn = vpn; VpnName = vpn ? exit.Description : "";
            foreach (var nic in nics)
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = nic.GetIPProperties();
                // Нужен именно тот адаптер, чей адрес система выбрала для выхода в интернет; через VPN — обычный, не VPN.
                if (vpn) { if (IsVpn(nic) || nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)) continue; }
                else if (local != null && !props.UnicastAddresses.Any(u => u.Address.Equals(local))) continue;
                var gateway = props.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gateway == null) continue;

                string host = gateway.ToString();
                if (Router.Host != host) { Router.Host = host; Router.Reset(); }
                string kind = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : L.T("кабель");
                string speed = nic.Speed >= 1_000_000_000 ? L.F("{0:0.#} Гбит/с", nic.Speed / 1e9) : L.F("{0:0} Мбит/с", nic.Speed / 1e6);
                AdapterText = (vpn ? L.F("через VPN «{0}»", exit.Description) + " · " : "") + $"{kind} · {nic.Description} · {speed} · " + L.F("роутер {0}", host);
                return;
            }
            // Шлюза больше нет: старый роутер не пингуется и не рисуется, пока не появится новый.
            if (Router.Host != null) { Router.Host = null; Router.Reset(); }
            AdapterText = vpn ? L.F("через VPN «{0}»", exit.Description) : L.T("нет подключения к сети");
        }
        catch { }
    }

    /// <summary>
    /// Подключение, через которое Windows ходит в интернет, и его шлюз (роутер). Тот же выбор, что у замера пинга:
    /// по адресу, который система выбрала для выхода к 1.1.1.1. null — подключения нет.
    /// </summary>
    internal static NetworkInterface InternetAdapter(out IPAddress gateway)
    {
        gateway = null;
        try
        {
            var local = LocalAddressToInternet();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = nic.GetIPProperties();
                if (local != null && !props.UnicastAddresses.Any(u => u.Address.Equals(local))) continue;
                var gw = props.GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gw == null) continue;
                gateway = gw;
                return nic;
            }
        }
        catch { }
        return null;
    }

    public void Dispose() { disposed = true; Signal(); }
}

/// <summary>Самопроверка счётчиков пинга и сохранения сессий (на выдуманных данных, сеть и настоящие сессии не трогаются).</summary>
public static class SessionChecks
{
    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }

        // VPN (отзыв из бота 24.11: «с VPN сети нет, пинг 1»): имена VPN-подключений узнаются, обычные адаптеры — нет.
        Check("VPN: WireGuard, OpenVPN TAP, Outline, AmneziaWG, WARP узнаются",
            NetMonitor.IsVpnName("WireGuard Tunnel") && NetMonitor.IsVpnName("TAP-Windows Adapter V9") && NetMonitor.IsVpnName("Outline-TAP0901")
            && NetMonitor.IsVpnName("AmneziaWG Tunnel") && NetMonitor.IsVpnName("Cloudflare WARP Interface Tunnel") && NetMonitor.IsVpnName("Wintun Userspace Tunnel"));
        Check("обычные адаптеры не VPN: Realtek, Intel Wi-Fi",
            !NetMonitor.IsVpnName("Realtek Gaming 2.5GbE Family Controller") && !NetMonitor.IsVpnName("Intel(R) Wi-Fi 6E AX211 160MHz"));
        // DNS-замер: запрос A для cloudflare.com — заголовок 12 байт, рекурсия, одно имя, тип A, класс IN.
        var dq = NetMonitor.DnsQuery(0x1234, "cloudflare.com");

        // Провайдер режет 1.1.1.1 целиком (отзыв из бота 24.11: «без VPN тоже нет соединения»): замер уходит на 8.8.8.8 или 77.88.8.8.
        static Task<double> Answer(bool ok) => Task.FromResult(ok ? 20.0 : double.NaN);
        var allIcmp = NetMonitor.FindInternet(h => Answer(true), h => Answer(true)).GetAwaiter().GetResult();
        var cfDns = NetMonitor.FindInternet(h => Answer(false), h => Answer(h == "1.1.1.1")).GetAwaiter().GetResult();
        var noCf = NetMonitor.FindInternet(h => Answer(h != "1.1.1.1"), h => Answer(h != "1.1.1.1")).GetAwaiter().GetResult();
        var yaDns = NetMonitor.FindInternet(h => Answer(false), h => Answer(h == "77.88.8.8")).GetAwaiter().GetResult();
        var none = NetMonitor.FindInternet(h => Answer(false), h => Answer(false)).GetAwaiter().GetResult();
        Check("интернет: пинг до 1.1.1.1 → 1.1.1.1; только DNS → 1.1.1.1 по DNS", allIcmp == ("1.1.1.1", false) && cfDns == ("1.1.1.1", true));
        Check("интернет: 1.1.1.1 закрыт → 8.8.8.8; отвечает только DNS Яндекса → 77.88.8.8 по DNS; никто → нет",
            noCf == ("8.8.8.8", false) && yaDns == ("77.88.8.8", true) && none == null);
        Check("DNS-запрос собран по стандарту", dq.Length == 12 + 1 + 10 + 1 + 3 + 1 + 4 && dq[0] == 0x12 && dq[1] == 0x34 && dq[2] == 0x01 && dq[5] == 1
              && dq[12] == 10 && dq[23] == 3 && dq[^5] == 0 && dq[^3] == 1 && dq[^1] == 1);

        var fg = new PingTarget();
        fg.Add(20); var fm = fg.Begin(); fg.Add(double.NaN); fg.Add(double.NaN); fg.Forget(2); fg.Add(30);
        var fd = fg.End(fm, out _);
        Check("потери до смены адреса в сессию не идут", fd.Sent == 1 && fd.Lost == 0 && fd.Received == 1);

        // Разброс внутри сессии: до записи 100 мс, в игре десять замеров по 10 мс — разброс 0, а не 10.
        var t = new PingTarget();
        t.Add(100);
        var mark = t.Begin();
        for (int i = 0; i < 10; i++) t.Add(10);
        var d = t.End(mark, out double cross);
        double jitter = Math.Max(0, d.SumAbsDiff - cross) / (d.Received - 1);
        Check($"разброс без замера до сессии (получено {jitter:0.##})", d.Received == 10 && Math.Abs(jitter) < 1e-9);

        // Без замера до сессии вычитать нечего: 10, 20, 10 → разброс 10.
        var t2 = new PingTarget();
        var m2 = t2.Begin();
        foreach (var v in new double[] { 10, 20, 10 }) t2.Add(v);
        var d2 = t2.End(m2, out double cross2);
        Check("разброс сессии с первого замера", Math.Abs((d2.SumAbsDiff - cross2) / (d2.Received - 1) - 10) < 1e-9);

        // Потерянный первый пакет не ломает подсчёт: 50 | потеря, 30, 30 → разница 50→30 не в сессии.
        var t3 = new PingTarget();
        t3.Add(50);
        var m3 = t3.Begin();
        t3.Add(double.NaN); t3.Add(30); t3.Add(30);
        var d3 = t3.End(m3, out double cross3);
        Check("потеря в начале сессии", d3.Received == 2 && Math.Abs(d3.SumAbsDiff - cross3) < 1e-9);

        // Пауза в кадрах (игра свёрнута 30 с): после неё FPS «сейчас» и ряд — по кадрам после паузы, а не «около 0».
        var cap = new FpsCapture();
        cap.Feed("Application,ProcessID,TimeInSeconds,msBetweenPresents");
        double clock = 0;
        void Frame(double ms) { clock += ms / 1000; cap.Feed(FormattableString.Invariant($"game.exe,1,{clock:0.0000},{ms:0.000}")); }
        for (int i = 0; i < 700; i++) Frame(10);
        Frame(30000);
        for (int i = 0; i < 150; i++) Frame(10);
        var fr = cap.Result();
        Check($"FPS после паузы в кадрах (сейчас {cap.LiveFps:0.#}, ряд {(fr == null ? "-" : string.Join("/", fr.Series.Select(v => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))))})",
            cap.LiveFps > 90 && cap.LiveFps < 110 && fr != null && fr.Frames == 850 && fr.Series.Length >= 1 && fr.Series.All(v => v > 80));

        // Сохранение сессии в папку, где на месте файла сессий — папка: Add должен вернуть причину, а не молчать.
        string old = Environment.GetEnvironmentVariable("PULSEPC_DATA");
        string box = Path.Combine(Path.GetTempPath(), "PulsePC-sessions-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(box, "sessions.json"));
            Environment.SetEnvironmentVariable("PULSEPC_DATA", box);
            string error = SessionStore.Add(new GameSession { Game = "проверка", Start = DateTime.Now, End = DateTime.Now });
            Check("ошибка записи сессии возвращается", !string.IsNullOrEmpty(error));
            Directory.Delete(Path.Combine(box, "sessions.json"));
            Check("успешная запись сессии — без ошибки", SessionStore.Add(new GameSession { Game = "проверка", Start = DateTime.Now, End = DateTime.Now }) == null);
            SessionStore.Add(new GameSession { Game = "другая", Start = DateTime.Now.AddDays(-100), End = DateTime.Now.AddDays(-100) });
            var (removed, removeError) = SessionStore.Remove(s => (DateTime.Now - s.Start).TotalDays > 90);
            var left = SessionStore.Load();
            Check($"удаление старых сессий (удалено {removed}, осталось {left.Count})", removeError == null && removed == 1 && left.Count == 1 && left[0].Game == "проверка");
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            Environment.SetEnvironmentVariable("PULSEPC_DATA", old);
            try { Directory.Delete(box, true); } catch { }
        }
        // Выключенный замер не крутится: поток ждёт включения, а не просыпается дважды в секунду (сеть не трогается — замер не включается).
        {
            var nm = new NetMonitor();
            int samples = 0;
            nm.Sampled += () => Interlocked.Increment(ref samples);
            nm.Start();
            nm.Active = false;
            Thread.Sleep(1200);
            nm.Dispose();
            Check("выключенный замер ничего не мерит и закрывается", Volatile.Read(ref samples) == 0 && !nm.Active);
        }
        return fails.Count == 0 ? "OK (14 проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
