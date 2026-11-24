using System.Net;
using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Проверки сети на вкладке «Сеть» (под живыми графиками пинга): Wi‑Fi, пинг под нагрузкой, где теряются пакеты, скорость DNS.
/// Wi‑Fi читается при открытии вкладки; остальное — только по кнопке, по одной проверке за раз и не во время игры.
/// Ничего не меняет в системе. Для снимков с готовыми результатами: PULSEPC_NETDIAG_DEMO=1.
/// </summary>
public partial class NetDiagPanel : UserControl, ISystemPanel
{
    public sealed class NoteVm
    {
        public Severity Level { get; init; }
        public string Title { get; init; } = "";
        public string Text { get; init; } = "";
    }

    public sealed class FactVm
    {
        public string Name { get; init; } = "";
        public string Value { get; init; } = "";
        public string Note { get; init; } = "";
    }

    public sealed class HopVm
    {
        public string Ttl { get; init; } = "";
        public string Address { get; init; } = "";
        public string Segment { get; init; } = "";
        public string Ping { get; init; } = "";
        public string Loss { get; init; } = "";
        public Severity LossLevel { get; init; }
        public Visibility MarkVisible { get; init; } = Visibility.Collapsed;
        public double PingFrac { get; init; }
        public string PingFill { get; init; } = "Ink3";
        public bool Silent { get; init; }
        public bool Dest { get; init; }
        public bool Limited { get; init; }
    }

    public sealed class DnsVm
    {
        public string Address { get; init; } = "";
        public string Who { get; init; } = "";
        public string Median { get; init; } = "";
        public string Fails { get; init; } = "";
        public double Frac { get; init; }
        public string Fill { get; init; } = "Ink3";
        public bool Current { get; init; }
        public bool Silent { get; init; }
    }

    /// <summary>Строка «в покое → при скачивании» для одной цели (роутер или 1.1.1.1).</summary>
    public sealed class CmpVm
    {
        public string Name { get; init; } = "";
        public string Head { get; init; } = "";
        public string Rise { get; init; } = "";
        public bool RiseHot { get; init; }
        public string Idle { get; init; } = "";
        public string Load { get; init; } = "";
        public double IdleFrac { get; init; }
        public double LoadFrac { get; init; }
        public double P90Frac { get; init; } = -1;
        public string LoadFill { get; init; } = "Accent";
        public bool IdleEmpty { get; init; }
        public bool LoadEmpty { get; init; }
    }

    private PanelHost host;
    private bool busy;
    private string gameServer, gameName;
    private static bool Demo => Environment.GetEnvironmentVariable("PULSEPC_NETDIAG_DEMO") == "1";

    public NetDiagPanel()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Layout();
    }

    /// <summary>Широко — проверки в две колонки (Wi‑Fi и нагрузка слева, трассировка справа), DNS — текст рядом с полосами; узко — одна колонка.</summary>
    private void Layout()
    {
        bool wide = ActualWidth >= 1100;
        Grid.SetColumn(TraceCard, wide ? 2 : 0); Grid.SetRow(TraceCard, wide ? 0 : 1);
        Grid.SetColumnSpan(ColA, wide ? 1 : 3); Grid.SetColumnSpan(TraceCard, wide ? 1 : 3);
        TraceCard.Margin = new Thickness(0, wide ? 0 : 12, 0, 0);
        bool dnsWide = ActualWidth >= 760;
        Grid.SetColumn(DnsRight, dnsWide ? 2 : 0); Grid.SetRow(DnsRight, dnsWide ? 0 : 1);
        Grid.SetColumnSpan(DnsLeft, dnsWide ? 1 : 3); Grid.SetColumnSpan(DnsRight, dnsWide ? 1 : 3);
        DnsRight.Margin = new Thickness(0, dnsWide ? 0 : 14, 0, 0);
    }

    /// <summary>Метка итога рядом с заголовком проверки.</summary>
    private static void SetChip(PulsePC.Chip chip, string text, PkKind kind)
    {
        chip.Text = L.T(text);
        chip.Kind = kind;
        chip.Visibility = Visibility.Visible;
    }

    private static PkKind KindOf(Severity s) => s switch { Severity.Bad => PkKind.Bad, Severity.Warn => PkKind.Warn, Severity.Ok => PkKind.Good, _ => PkKind.Neutral };

    public void Attach(PanelHost h) => host = h;

    public void Shown()
    {
        if (host == null) return;
        FindGameServer();
        if (Demo) { ShowDemo(); return; }
        Task.Run(() =>
        {
            NetDiag.WifiInfo w = null;
            try { w = NetDiag.ReadWifi(); } catch { }
            host.Ui(() => ShowWifi(w));
        });
    }

    // ================================================================== Wi‑Fi
    private void ShowWifi(NetDiag.WifiInfo w)
    {
        if (w == null || !w.Present) { WifiBlock.Visibility = Visibility.Collapsed; return; }
        WifiBlock.Visibility = Visibility.Visible;
        if (!w.Connected)
        {
            WifiState.Text = L.F("Адаптер {0} к Wi‑Fi не подключён — компьютер в сети по кабелю или сети нет.", w.Adapter);
            SetChip(WifiChip, "не подключён", PkKind.Neutral);
            WifiFacts.ItemsSource = null;
            WifiNotes.ItemsSource = null;
            WifiFacts.Visibility = Visibility.Collapsed;
            return;
        }
        WifiFacts.Visibility = Visibility.Visible;
        double band = w.Band;
        WifiState.Text = w.Ssid != "" ? L.F("Подключено к сети «{0}» · {1}", w.Ssid, w.Adapter) : w.Adapter;
        var facts = new List<FactVm>
        {
            new() { Name = L.T("Диапазон"), Value = NetDiag.BandText(band), Note = band == 2.4 ? L.T("больше помех, чем на 5 ГГц") : "" },
            new() { Name = L.T("Канал"), Value = w.Channel > 0 ? w.Channel.ToString() : "—",
                    Note = w.ListDenied ? L.T("соседние сети не видны") : w.SameChannel + w.Overlapping > 0
                        ? L.F("сетей на этом и соседних каналах: {0}", w.SameChannel + w.Overlapping) : L.T("соседей на канале нет") },
            new() { Name = L.T("Сигнал"), Value = w.Rssi != 0 ? NetDiag.Signed(w.Rssi) + " " + L.Pick("дБм", "dBm") : w.Quality + " %",
                    Note = w.Rssi != 0 ? L.F("качество {0} %", w.Quality) + " · " + SignalWord(w.Rssi) : "" },
            new() { Name = L.T("Стандарт"), Value = NetDiag.Standard(w.Phy, band) },
            new() { Name = L.T("Скорость соединения"), Value = w.RxMbps > 0 || w.TxMbps > 0 ? L.F("{0} / {1} Мбит/с", w.RxMbps, w.TxMbps) : "—",
                    Note = L.T("приём / отдача; это скорость до роутера, а не тариф") },
        };
        WifiFacts.ItemsSource = facts;
        var advice = NetDiag.WifiAdvice(w);
        WifiNotes.ItemsSource = advice.Select(Note).ToList();
        var worst = advice.Count > 0 ? advice.Min(n => n.Level) : Severity.Ok;
        SetChip(WifiChip, NetDiag.BandText(band), worst <= Severity.Warn ? KindOf(worst) : PkKind.Good);
    }

    private static string SignalWord(int rssi) => rssi >= -60 ? L.T("сильный") : rssi >= -67 ? L.T("хороший") : rssi >= -75 ? L.T("средний") : L.T("слабый");

    private static NoteVm Note(NetNote n) => new() { Level = n.Level, Title = n.Title, Text = n.Text };

    // ================================================================== общее
    /// <summary>Можно ли начать проверку: одна за раз и не во время игры (проверка нагружает сеть).</summary>
    private bool CanStart(TextBlock status)
    {
        if (busy) return false;
        if (GameHooks.InGame || host?.Live().Recording == true)
        {
            status.Text = L.T("Во время игры проверки не запускаются: они нагружают сеть и мешают игре.");
            return false;
        }
        return true;
    }

    private void SetBusy(bool on)
    {
        busy = on;
        BtnLoad.IsEnabled = BtnDns.IsEnabled = BtnTraceInet.IsEnabled = BtnTraceGame.IsEnabled = !on;
        if (on) host?.BeginBusy(); else host?.EndBusy();
    }

    private Progress<string> Progress(TextBlock status) => new(s => status.Text = s);

    // ================================================================== пинг под нагрузкой
    private async void BtnLoad_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStart(LoadStatus)) return;
        SetBusy(true);
        LoadBody.Visibility = Visibility.Collapsed; LoadNotes.ItemsSource = null; LoadChip.Visibility = Visibility.Collapsed;
        NetDiag.LoadResult r = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var prog = Progress(LoadStatus); r = await Task.Run(() => NetDiag.RunLoad(prog, cts.Token));
        }
        catch (Exception ex) { r = new NetDiag.LoadResult { Error = ex.Message }; }
        SetBusy(false);
        ShowLoad(r);
        LoadStatus.Text = L.F("проверено в {0:HH:mm}", DateTime.Now);
    }

    private void ShowLoad(NetDiag.LoadResult r)
    {
        var notes = NetDiag.LoadVerdict(r);
        LoadNotes.ItemsSource = notes.Select(Note).ToList();
        // Метка: насколько растёт пинг до 1.1.1.1 при скачивании (те же пороги, что в выводе NetDiag.LoadVerdict).
        double rise = r.InLoaded - r.InIdle;
        if (r.Cancelled) SetChip(LoadChip, "прервана", PkKind.Neutral);
        else if (double.IsNaN(r.InIdle) || (r.Error != "" && r.Bytes < 5_000_000)) SetChip(LoadChip, "не удалась", PkKind.Neutral);
        else if (double.IsNaN(rise)) SetChip(LoadChip, "нет ответа", PkKind.Warn);
        else SetChip(LoadChip, rise < 10 ? "почти не растёт" : rise < 30 ? "растёт немного" : rise < 100 ? "растёт заметно" : "растёт сильно", rise < 30 ? PkKind.Good : PkKind.Warn);

        bool hasNumbers = !double.IsNaN(r.InIdle) || !double.IsNaN(r.GwIdle);
        LoadBody.Visibility = hasNumbers ? Visibility.Visible : Visibility.Collapsed;
        if (!hasNumbers) return;
        // Общая шкала для обеих целей: до самого большого значения (с учётом худших 10 %).
        var all = new[] { r.GwIdle, r.GwLoaded, r.GwLoadedHigh, r.InIdle, r.InLoaded, r.InLoadedHigh }.Where(v => !double.IsNaN(v)).ToList();
        double max = NetDraw.Nice(all.Count > 0 ? Math.Max(all.Max(), 1) : 1);
        double F(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v / max, 0, 1);
        CmpVm Row(string name, double idle, double loaded, double high)
        {
            double d = loaded - idle;
            bool hot = !double.IsNaN(d) && d >= 30;
            return new CmpVm
            {
                Name = name,
                Head = $"{NetDiag.Ms(idle)} → {NetDiag.Ms(loaded)}",
                Rise = double.IsNaN(d) ? "" : (d >= 0 ? "+" : "−") + NetDiag.Ms(Math.Abs(d)),
                RiseHot = hot,
                Idle = NetDiag.Ms(idle), Load = NetDiag.Ms(loaded),
                IdleFrac = F(idle), LoadFrac = F(loaded),
                IdleEmpty = double.IsNaN(idle), LoadEmpty = double.IsNaN(loaded),
                P90Frac = double.IsNaN(high) ? -1 : F(high),
                LoadFill = hot ? "Warn" : "Accent",
            };
        }
        var rows = new List<CmpVm>();
        if (r.Gateway != "") rows.Add(Row(L.F("Роутер {0}", r.Gateway), r.GwIdle, r.GwLoaded, double.NaN));
        rows.Add(Row(L.T("Интернет · 1.1.1.1").Replace(NetMonitor.InternetHosts[0], r.Host), r.InIdle, r.InLoaded, r.InLoadedHigh));
        LoadCmp.ItemsSource = rows;
        LoadAxis.Set(Enumerable.Range(0, 5).Select(i => (i / 4.0, NetDraw.Num(max * i / 4) + (i == 4 ? "\u202F" + L.Pick("мс", "ms") : ""))));
        FactP90Box.Visibility = double.IsNaN(r.InLoadedHigh) ? Visibility.Collapsed : Visibility.Visible;
        FactP90.Text = NetDiag.Ms(r.InLoadedHigh);
        FactBytesBox.Visibility = r.Bytes > 0 ? Visibility.Visible : Visibility.Collapsed;
        FactBytes.Text = L.F("{0:0} МБ", r.Bytes / 1e6);
        FactSpeedBox.Visibility = r.Mbps > 0 ? Visibility.Visible : Visibility.Collapsed;
        FactSpeed.Text = L.F("около {0:0} Мбит/с", r.Mbps);
    }

    // ================================================================== трассировка
    private void FindGameServer()
    {
        gameServer = null;
        try
        {
            var s = host.Sessions().FirstOrDefault(x => !string.IsNullOrEmpty(x.Server) && (DateTime.Now - x.Start).TotalDays <= 30 && IPAddress.TryParse(x.Server, out _));
            if (s != null)
            {
                gameServer = s.Server;
                gameName = s.Game;
                TraceTarget.Text = L.F("Сервер последней игры: {0} · {1} ({2:d}). Игровые серверы часто не отвечают на пинг — тогда вывод делается по последнему ответившему узлу.", s.Game, s.Server, s.Start);
            }
            else TraceTarget.Text = L.T("Сервер игры программа узнаёт во время записи игры (нужны права администратора). Пока проверка идёт до 1.1.1.1.");
        }
        catch { }
        BtnTraceGame.Visibility = gameServer != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnTrace_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStart(TraceStatus)) return;
        bool game = sender == BtnTraceGame && gameServer != null;
        var target = IPAddress.Parse(game ? gameServer : "1.1.1.1");
        string title = game ? L.F("до сервера игры {0}", gameServer) : L.T("до 1.1.1.1 (Cloudflare)");
        SetBusy(true);
        TraceBody.Visibility = Visibility.Collapsed; TraceChip.Visibility = Visibility.Collapsed;
        NetDiag.TraceResult r;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var prog = Progress(TraceStatus); r = await Task.Run(() => NetDiag.RunTrace(target, title, prog, cts.Token));
        }
        catch (Exception ex) { r = new NetDiag.TraceResult { Target = target.ToString(), Title = title, Error = ex.Message }; }
        SetBusy(false);
        NetMonitor.InternetAdapter(out var gw);
        ShowTrace(r, gw?.ToString() ?? "", game);
        TraceStatus.Text = L.F("проверено в {0:HH:mm}", DateTime.Now);
    }

    private void ShowTrace(NetDiag.TraceResult r, string gateway, bool game)
    {
        var notes = NetDiag.TraceVerdict(r, gateway);   // заодно размечает участки
        TraceTitle.Text = L.F("Путь {0}: {1}", r.Title, Fmt.Plural(r.Hops.Count, "узел", "узла", "узлов"));
        TraceEnd.Text = game && !string.IsNullOrEmpty(gameName) ? L.F("сервер {0}", gameName) : r.Target;
        var first = notes.FirstOrDefault();
        if (first != null)
            SetChip(TraceChip, first.Level == Severity.Ok ? "без потерь" : first.Level <= Severity.Warn ? "есть потери" : "не завершена", KindOf(first.Level));
        var answered = r.Hops.Where(h => h.Received > 0 && !double.IsNaN(h.Avg)).ToList();
        double max = NetDraw.Nice(answered.Count > 0 ? Math.Max(answered.Max(h => h.Avg), 1) : 1);
        var last = r.Hops.Count > 0 ? r.Hops[^1] : null;
        Hops.ItemsSource = r.Hops.Select(h => new HopVm
        {
            Ttl = h.Ttl.ToString(),
            Address = h.Address == "" ? L.T("не отвечает") : h.Address,
            Segment = NetDiag.SegmentName(h.Segment),
            Ping = h.Received > 0 ? NetDiag.Ms(h.Avg) : "—",
            Loss = h.Sent > 0 && h.Received > 0 ? h.LossPct.ToString("0", L.Culture) + " %" : "—",
            LossLevel = h.LossPct >= 5 ? Severity.Warn : Severity.Info,
            MarkVisible = h.Received > 0 && h.LossPct >= 5 ? Visibility.Visible : Visibility.Collapsed,
            Silent = h.Received == 0 || double.IsNaN(h.Avg),
            PingFrac = h.Received > 0 && !double.IsNaN(h.Avg) ? Math.Clamp(h.Avg / max, 0, 1) : 0,
            PingFill = h == last ? "Ink1" : "Ink3",
            Dest = h == last && h.Received > 0,
            Limited = h.Received > 0 && h.LossPct >= 5,
        }).ToList();
        BuildStrip(r.Hops);
        TraceNotes.ItemsSource = notes.Select(Note).ToList();
        TraceBody.Visibility = Visibility.Visible;
    }

    /// <summary>Полоса «у вас дома · у провайдера · дальше»: ширина участка — по числу узлов, ближе к дому — насыщеннее акцентом.</summary>
    private void BuildStrip(List<NetDiag.Hop> hops)
    {
        TraceStrip.Children.Clear();
        TraceStrip.ColumnDefinitions.Clear();
        int col = 0;
        foreach (var (seg, tint) in new[] { ("home", 0.34), ("isp", 0.18), ("far", 0.0) })
        {
            int n = hops.Count(h => h.Segment == seg);
            if (n == 0) continue;
            TraceStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(n, GridUnitType.Star) });
            var cell = new Grid { Margin = new Thickness(col > 0 ? 3 : 0, 0, 0, 0), ClipToBounds = true };
            var bg = new Border();
            bg.SetResourceReference(Border.BackgroundProperty, "Track");
            bg.SetResourceReference(Border.CornerRadiusProperty, "BtnCorner");
            cell.Children.Add(bg);
            if (tint > 0)
            {
                var t = new Border { Opacity = tint };
                t.SetResourceReference(Border.BackgroundProperty, "Accent");
                t.SetResourceReference(Border.CornerRadiusProperty, "BtnCorner");
                cell.Children.Add(t);
            }
            var label = new TextBlock { Text = NetDiag.SegmentName(seg), FontSize = 12, Margin = new Thickness(9, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
            cell.Children.Add(label);
            Grid.SetColumn(cell, col++);
            TraceStrip.Children.Add(cell);
        }
        TraceStrip.Visibility = col > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================== DNS
    private async void BtnDns_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStart(DnsStatus)) return;
        SetBusy(true);
        DnsRows.ItemsSource = null; DnsNotes.ItemsSource = null; DnsChip.Visibility = Visibility.Collapsed; DnsAxisRow.Visibility = Visibility.Collapsed;
        List<NetDiag.DnsServer> servers;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var prog = Progress(DnsStatus); servers = await Task.Run(() => NetDiag.RunDns(prog, cts.Token));
        }
        catch { servers = new List<NetDiag.DnsServer>(); }
        SetBusy(false);
        ShowDns(servers);
        DnsStatus.Text = L.F("проверено в {0:HH:mm}", DateTime.Now);
    }

    private void ShowDns(List<NetDiag.DnsServer> servers)
    {
        var answered = servers.Where(s => s.Times.Count > 0).ToList();
        double max = NetDraw.Nice(answered.Count > 0 ? Math.Max(answered.Max(s => s.MedianMs), 1) : 1);
        double best = answered.Where(s => !s.Current).Select(s => s.MedianMs).DefaultIfEmpty(double.NaN).Min();
        DnsRows.ItemsSource = servers.Select(s => new DnsVm
        {
            Address = s.Address,
            Who = (s.Current ? L.T("текущий") + (s.Name != "" ? " · " + s.Name : "") : s.Name),
            Median = s.Times.Count > 0 ? NetDiag.Ms(s.MedianMs) : "—",
            Fails = s.Fail > 0 ? L.F("без ответа: {0} из {1}", s.Fail, s.Fail + s.Times.Count) : L.T("ответил на все"),
            Current = s.Current,
            Silent = s.Times.Count == 0,
            Frac = s.Times.Count > 0 ? Math.Clamp(s.MedianMs / max, 0, 1) : 0,
            Fill = s.Current ? "Ink1" : s.Times.Count > 0 && s.MedianMs == best ? "Good" : "Ink3",
        }).ToList();
        DnsAxis.Set(new[] { (0.0, "0"), (0.5, NetDraw.Num(max / 2)), (1.0, NetDraw.Num(max) + "\u202F" + L.Pick("мс", "ms")) });
        DnsAxisRow.Visibility = servers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var notes = NetDiag.DnsVerdict(servers);
        DnsNotes.ItemsSource = notes.Select(Note).ToList();
        var first = notes.FirstOrDefault();
        if (first == null) return;
        if (first.Level == Severity.Ok && notes.Any(n => n.Level <= Severity.Warn)) SetChip(DnsChip, "бывают сбои", PkKind.Warn);
        else SetChip(DnsChip, first.Level == Severity.Ok ? "текущий быстрый" : first.Level == Severity.Info ? "текущий медленнее" : "текущий не отвечает",
            first.Level == Severity.Info ? PkKind.Neutral : KindOf(first.Level));
    }

    // ================================================================== снимки
    /// <summary>Готовые результаты на подставных данных — только для снимков вида (PULSEPC_NETDIAG_DEMO=1).</summary>
    private void ShowDemo()
    {
        gameName ??= "CS2";
        ShowWifi(new NetDiag.WifiInfo
        {
            Present = true, Connected = true, CarriesInternet = true, Adapter = "Intel(R) Wi-Fi 6E AX211 160MHz", Ssid = "Home-2G",
            FreqMhz = 2437, Channel = 6, Rssi = -71, Quality = 58, Phy = 10, RxMbps = 144, TxMbps = 173, SameChannel = 3, Overlapping = 2,
        });
        ShowLoad(new NetDiag.LoadResult
        {
            Gateway = "192.168.1.1", GwIdle = 1.8, GwLoaded = 3.1, InIdle = 12, InLoaded = 148, InLoadedHigh = 212, Bytes = 118_000_000, Mbps = 92, InSent = 36,
        });
        LoadStatus.Text = L.F("проверено в {0:HH:mm}", DateTime.Now);
        NetDiag.Hop H(int ttl, string a, int recv, double avg, bool dest = false) => new() { Ttl = ttl, Address = a, Sent = 10, Received = recv, Avg = avg, Destination = dest };
        ShowTrace(new NetDiag.TraceResult
        {
            Target = "185.25.182.77", Title = L.F("до сервера игры {0}", "185.25.182.77"), Reached = true,
            Hops = new() { H(1, "192.168.1.1", 10, 2), H(2, "100.70.0.1", 8, 5), H(3, "", 0, double.NaN), H(4, "95.167.10.4", 8, 7), H(5, "188.254.2.1", 4, 9), H(6, "185.25.182.1", 8, 24), H(7, "185.25.182.77", 8, 25, true) },
        }, "192.168.1.1", true);
        TraceStatus.Text = L.F("проверено в {0:HH:mm}", DateTime.Now);
        var dns = new List<NetDiag.DnsServer>
        {
            new() { Address = "192.168.1.1", Current = true }, new() { Address = "1.1.1.1", Name = "Cloudflare" },
            new() { Address = "8.8.8.8", Name = "Google" }, new() { Address = "77.88.8.8", Name = L.T("Яндекс") },
        };
        dns[0].Times.AddRange(new double[] { 64, 71, 58, 80, 66 }); dns[0].Fail = 1;
        dns[1].Times.AddRange(new double[] { 9, 8, 11, 10 });
        dns[2].Times.AddRange(new double[] { 21, 19, 24 });
        dns[3].Times.AddRange(new double[] { 14, 13, 15 });
        ShowDns(dns);
        DnsStatus.Text = L.F("проверено в {0:HH:mm}", DateTime.Now);
    }
}
