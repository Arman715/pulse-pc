using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Panels;
using PulsePC.Services;
using Geom = PulsePC.CapsuleCard.Geom;

namespace PulsePC;

/// <summary>
/// Вкладка «Система» (по одобренному макету B): сверху четыре карточки с графиком за последнюю минуту (ЦП, ГП, память, сеть),
/// ниже слева «Место на дисках», справа «Здоровье ПК» (последняя оценка, главные замечания, «Почему тормозит?»).
/// Графики копятся только пока вкладка на экране (по точке в секунду из PanelHost.Live): при открытии они пусты и растут,
/// при уходе с вкладки буфер сбрасывается — разрыв во времени графику не нужен. Диски и оценка читаются в фоне при открытии и
/// раз в 20 с; тяжёлого осмотра нет — оценка берётся из health.json, который считает окно программы.
/// </summary>
internal sealed class TabSystem : ICapsuleTab
{
    public string Id => "system";

    internal const int Points = 60, ProbeEvery = 20;

    /// <summary>Строка диска: имя («C:»), метка тома, объём и свободное.</summary>
    internal sealed record DiskRow(string Name, string Label, long Total, long Free)
    {
        /// <summary>Красный: свободного строго меньше 10 %.</summary>
        public bool Low => Total > 0 && Free < Total / 10;
        public double UsedFrac => Total <= 0 ? 0 : Math.Clamp(1 - Free / (double)Total, 0, 1);
    }

    /// <summary>Что читается в фоне: диски, последняя оценка, тома с ошибками (по последней проверке дисков).</summary>
    internal sealed record Probe(List<DiskRow> Disks, HealthResult Score, List<string> BadDisks);

    /// <summary>Чтение в фоне; в проверках и снимках --sample подменяется.</summary>
    internal static Func<AppSettings, Probe> ProbeSource = ReadProbe;
    /// <summary>Снимок --sample: графики сразу заполнены правдоподобной минутой.</summary>
    internal static bool Sample;

    // ================================================================== логика (проверяется в CapsuleCard.SelfTest)

    /// <summary>Добавить точку в кольцевой буфер: NaN и бесконечности мимо, держится последних <see cref="Points"/>.</summary>
    internal static void Push(List<double> buf, double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return;
        buf.Add(v);
        if (buf.Count > Points) buf.RemoveRange(0, buf.Count - Points);
    }

    /// <summary>Наименьшее и наибольшее за минуту (NaN мимо); нет значений — оба NaN.</summary>
    internal static (double Min, double Max) Range(IEnumerable<double> values)
    {
        double lo = double.NaN, hi = double.NaN;
        foreach (var v in values ?? Array.Empty<double>())
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
            if (double.IsNaN(lo) || v < lo) lo = v;
            if (double.IsNaN(hi) || v > hi) hi = v;
        }
        return (lo, hi);
    }

    /// <summary>Диски по имени; тома без объёма пропускаются.</summary>
    internal static List<DiskRow> DiskRows(IEnumerable<(string Name, string Label, long Total, long Free)> drives) =>
        (drives ?? Array.Empty<(string, string, long, long)>())
            .Where(d => d.Total > 0)
            .Select(d => new DiskRow(d.Name.TrimEnd('\\', '/'), d.Label ?? "", d.Total, Math.Clamp(d.Free, 0, d.Total)))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Что требует внимания, не больше трёх: диски с ошибками, мало места, перегрев видеокарты без игры; если места в списке
    /// осталось — главное замечание из оценки здоровья. Нет ничего — пусто.
    /// </summary>
    internal static List<(string Text, string Link, string Go)> Remarks(IEnumerable<DiskRow> disks, IEnumerable<string> badDisks, double gpuTemp, HealthResult score)
    {
        var r = new List<(string, string, string)>();
        foreach (var n in badDisks ?? Array.Empty<string>())
            r.Add((L.F("Диск {0} — ошибки в записях о файлах", n), "sys:Проверка дисков", L.T("Открыть")));
        foreach (var d in (disks ?? Array.Empty<DiskRow>()).Where(d => d.Low))
            r.Add((L.F("Мало места на {0} — {1}", d.Name, Size(d.Free)), "tab:Очистка", L.T("Очистить")));
        if (!double.IsNaN(gpuTemp) && gpuTemp >= 85)
            r.Add((L.F("Видеокарта {0:0}° без игры", gpuTemp), "tab:Диагностика", L.T("Что нагружает")));
        var top = score?.Penalties?.FirstOrDefault();
        if (top != null && r.Count < 3)
            r.Add((top.Title, top.Link != "" ? top.Link : top.Source == "games" ? "tab:Сессии" : "tab:Диагностика", L.T("Открыть")));
        return r.Take(3).ToList();
    }

    /// <summary>Объём: от терабайта (по паспорту диска) — «1,8 ТБ», иначе гигабайты целыми, мелкое — мегабайты.</summary>
    internal static string Size(long bytes) =>
        bytes >= 900_000_000_000L ? L.F("{0:0.0} ТБ", bytes / 1e12)   // диск «1 ТБ» — это 931 ГиБ
        : bytes >= 1L << 30 ? L.F("{0:0} ГБ", bytes / (double)(1L << 30))
        : Capsule.Bytes(bytes);

    private static Probe ReadProbe(AppSettings s)
    {
        var drives = new List<(string, string, long, long)>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string label = ""; try { label = d.VolumeLabel; } catch { }
                    drives.Add((d.Name, label, d.TotalSize, d.AvailableFreeSpace));
                }
                catch { }
            }
        }
        catch { }
        HealthResult score = null;
        try { score = HealthScore.Load()?.Last; } catch { }
        var bad = new List<string>();
        try
        {
            foreach (var d in DiskCheck.Volumes())
                if (DiskCheck.Last(s, d.Name)?.State is DiskCheck.State.SpotFix or DiskCheck.State.FullRepair) bad.Add(d.Name.TrimEnd('\\'));
        }
        catch { }
        return new Probe(DiskRows(drives), score, bad);
    }

    // ================================================================== состояние
    private sealed class Card
    {
        public string Unit = "";
        public readonly List<double> Buf = new();
        public TextBlock Value, Range;
        public ContentControl Spark;
        public Brush Color;
    }

    private Look K;
    private PanelHost host;
    private CapsuleWindow w;
    private bool built;
    private int ticks, probeBusy;
    private string probeSig = "";
    private Probe last;

    private Card cpu, gpu, mem, net;
    private Grid lower;
    private Border placeTile;
    private StackPanel placeList, healthBody;
    private TextBlock healthRight;

    // ================================================================== сборка
    public FrameworkElement Build(PanelHost h, CapsuleWindow win)
    {
        host = h; w = win; K = win.Look;
        built = false; ticks = 0; probeBusy = 0; probeSig = ""; last = null;

        var root = new StackPanel();
        var top = new Grid();
        cpu = new Card { Unit = " %", Color = K.AccentB }; gpu = new Card { Unit = " %", Color = K.WarnB };
        mem = new Card { Unit = " %", Color = K.BadB }; net = new Card { Unit = " " + L.T("мс"), Color = K.GoodB };
        var cards = new[] { (cpu, L.T("процессор")), (gpu, L.T("видеокарта")), (mem, L.T("память")), (net, L.T("сеть")) };
        for (int i = 0; i < cards.Length; i++)
        {
            if (i > 0) top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 0 });
            var t = CardTile(cards[i].Item1, cards[i].Item2);
            Grid.SetColumn(t, i * 2);
            top.Children.Add(t);
        }
        root.Children.Add(top);

        lower = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 0 });
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 0 });
        placeTile = PlaceTile(); placeTile.Visibility = Visibility.Collapsed;
        Grid.SetColumn(placeTile, 0); lower.Children.Add(placeTile);
        var health = HealthTile(); Grid.SetColumn(health, 2); lower.Children.Add(health);
        root.Children.Add(lower);

        if (Sample) Seed();
        built = true;
        Feed();
        Poll();
        return root;
    }

    private FrameworkElement CardTile(Card c, string title)
    {
        var col = new StackPanel();
        col.Children.Add(K.Text(title, 12, K.Ink3B));
        c.Value = K.Number("—", 22); c.Value.Margin = new Thickness(0, 3, 0, 6); c.Value.HorizontalAlignment = HorizontalAlignment.Left;
        col.Children.Add(c.Value);
        c.Spark = new ContentControl { Height = 34, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Left };
        col.Children.Add(c.Spark);
        c.Range = K.Text(L.T("идёт замер"), 11.5, K.Ink3B); c.Range.Margin = new Thickness(0, 6, 0, 0);
        col.Children.Add(c.Range);
        return K.Tile(col, new Thickness(14, 12, 14, 12));
    }

    private Border PlaceTile()
    {
        var col = new StackPanel();
        col.Children.Add(K.Label(L.T("Место на дисках")));
        placeList = new StackPanel();
        col.Children.Add(placeList);
        var clean = K.Pill(L.T("Найти мусор"), () => { w.CloseCard(); CardParts.OpenApp(host, "tab:Очистка"); }, false, 30);
        clean.HorizontalAlignment = HorizontalAlignment.Left; clean.Margin = new Thickness(0, 12, 0, 0);
        col.Children.Add(clean);
        var t = K.Tile(col);
        t.VerticalAlignment = VerticalAlignment.Top;
        return t;
    }

    private Border HealthTile()
    {
        var col = new StackPanel();
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = K.Label(L.T("Здоровье ПК")); l.Margin = new Thickness(0);
        healthRight = K.Text("", 12, K.Ink3B);
        Grid.SetColumn(healthRight, 1);
        head.Children.Add(l); head.Children.Add(healthRight);
        col.Children.Add(head);
        healthBody = new StackPanel();
        col.Children.Add(healthBody);
        var why = K.Pill(L.T("Почему тормозит?"), () => { w.CloseCard(); CardParts.OpenApp(host, "whyslow"); }, false, 30);
        why.HorizontalAlignment = HorizontalAlignment.Left; why.Margin = new Thickness(0, 12, 0, 0);
        col.Children.Add(why);
        var t = K.Tile(col);
        t.VerticalAlignment = VerticalAlignment.Top;
        return t;
    }

    /// <summary>Снимок --sample: правдоподобная минута (ЦП 20–45 %, ГП 50–70 %, память около 35 %, пинг 18–30 мс).</summary>
    private void Seed()
    {
        for (int i = 0; i < Points - 1; i++)
        {
            Push(cpu.Buf, 32 + 11 * Math.Sin(i / 4.0) + 3 * Math.Sin(i * 1.7));
            Push(gpu.Buf, 60 + 8 * Math.Sin(i / 6.0 + 1) + 2 * Math.Sin(i * 2.3));
            Push(mem.Buf, 34.5 + 1.2 * Math.Sin(i / 9.0));
            Push(net.Buf, 24 + 5 * Math.Sin(i / 3.0 + 2) + 1.5 * Math.Sin(i * 1.9));
        }
    }

    // ================================================================== опрос
    public void Tick()
    {
        if (K == null || !built) return;
        Feed();
        if (++ticks % ProbeEvery == 0) Poll();
    }

    /// <summary>Пользователь ушёл с вкладки: график, который не копился, показывать нельзя — буфер сбрасывается.</summary>
    public void Hidden()
    {
        if (!built) return;
        foreach (var c in new[] { cpu, gpu, mem, net }) c.Buf.Clear();
        Show();
    }

    public void Closed() { built = false; }

    private void Feed()
    {
        LiveData live = null;
        try { live = host.Live(); } catch { }
        Push(cpu.Buf, live?.CpuLoad ?? double.NaN);
        Push(gpu.Buf, live?.GpuLoad ?? double.NaN);
        double total = live?.RamTotalGb ?? double.NaN, free = live?.RamFreeGb ?? double.NaN;
        Push(mem.Buf, total > 0 && !double.IsNaN(free) ? Math.Clamp((total - free) / total * 100, 0, 100) : double.NaN);
        Push(net.Buf, live?.PingMs ?? double.NaN);
        double cpuT = double.NaN;
        try { cpuT = CapsuleCard.CpuTemp(); } catch { }
        Show(live, cpuT);
    }

    private void Show(LiveData live = null, double cpuT = double.NaN)
    {
        string Now(Card c, string fmt) => c.Buf.Count == 0 ? "—" : string.Format(L.Culture, fmt, c.Buf[^1]);
        string Deg(double t) => double.IsNaN(t) || t <= 0 ? "" : " · " + t.ToString("0", L.Culture) + "°";
        cpu.Value.Text = live == null && cpu.Buf.Count == 0 ? "—" : Now(cpu, "{0:0} %") + Deg(cpuT);
        gpu.Value.Text = live == null && gpu.Buf.Count == 0 ? "—" : Now(gpu, "{0:0} %") + Deg(live?.GpuTemp ?? double.NaN);
        double total = live?.RamTotalGb ?? double.NaN, free = live?.RamFreeGb ?? double.NaN;
        mem.Value.Text = total > 0 && !double.IsNaN(free) ? L.F("{0:0.0} / {1:0} ГБ", total - free, total) : Now(mem, "{0:0} %");
        net.Value.Text = Now(net, "{0:0} " + L.T("мс"));
        foreach (var c in new[] { cpu, gpu, mem, net })
        {
            var (lo, hi) = Range(c.Buf);
            c.Range.Text = c.Buf.Count < 2 ? L.T("идёт замер")
                : L.F("мин {0} · макс {1}", lo.ToString("0", L.Culture) + c.Unit, hi.ToString("0", L.Culture) + c.Unit);
            double width = c.Spark.ActualWidth > 20 ? c.Spark.ActualWidth : 190;
            c.Spark.Content = K.Spark(c.Buf.ToArray(), width, 34, c.Color);
        }
    }

    private void Poll()
    {
        if (probeBusy != 0) return;
        probeBusy = 1;
        var settings = host.Settings;
        System.Threading.Tasks.Task.Run(() => { try { return ProbeSource(settings); } catch { return null; } }).ContinueWith(t =>
        {
            var d = placeList?.Dispatcher;
            if (d == null) { probeBusy = 0; return; }
            d.BeginInvoke(() =>
            {
                probeBusy = 0;
                if (!built || !t.IsCompletedSuccessfully || t.Result == null) return;
                try { Apply(t.Result); } catch (Exception ex) { Log.Error("капсула: система", ex); }
            });
        });
    }

    private void Apply(Probe p)
    {
        double gpuT = double.NaN;
        try { gpuT = host.Live()?.GpuTemp ?? double.NaN; } catch { }
        string sig = string.Join("|", p.Disks.Select(d => d.Name + ":" + d.Free / (1L << 28) + ":" + d.Total))
            + "#" + p.Score?.Score + ":" + p.Score?.At.Ticks + "#" + string.Join(",", p.BadDisks) + "#" + (gpuT >= 85);
        if (sig == probeSig) return;
        probeSig = sig; last = p;
        ShowPlace(p.Disks);
        ShowHealth(p, gpuT);
    }

    // ================================================================== диски
    private void ShowPlace(List<DiskRow> disks)
    {
        placeList.Children.Clear();
        placeTile.Visibility = disks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(placeTile, 1);
        foreach (var d in disks.Take(6))
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = CardParts.Row();
            name.Children.Add(K.Icon(Geom.Disk, 15, K.Ink2B));
            name.Children.Add(CardParts.Spacer(8));
            var n = K.Text(d.Label != "" ? d.Name + " " + d.Label : d.Name, 13.5, K.Ink1B);
            name.Children.Add(n);
            var free = K.Text(L.F("свободно {0} из {1}", Size(d.Free), Size(d.Total)), 12, d.Low ? K.BadB : K.Ink2B);
            free.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(free, 1);
            var bar = K.Bar(d.UsedFrac, double.NaN, d.Low ? K.BadB : d.Free < d.Total / 5 ? K.WarnB : K.GoodB);
            bar.Margin = new Thickness(0, 7, 0, 0);
            Grid.SetRow(bar, 1); Grid.SetColumnSpan(bar, 2);
            g.Children.Add(name); g.Children.Add(free); g.Children.Add(bar);
            placeList.Children.Add(g);
        }
    }

    /// <summary>Что сказать, когда замечаний нет: оценка есть — «ничего не требует внимания»; оценки нет (осмотр не делался) — не успокаиваем, а зовём осмотреть.</summary>
    internal static (string Text, string Go, string Link) Quiet(HealthResult score) =>
        score == null ? (L.T("Осмотр ещё не делался"), L.T("Осмотреть"), "scan") : (L.T("Ничего не требует внимания"), null, null);

    // ================================================================== здоровье
    private void ShowHealth(Probe p, double gpuT)
    {
        healthBody.Children.Clear();
        var rem = Remarks(p.Disks, p.BadDisks, gpuT, p.Score);
        if (p.Score != null)
        {
            int s = p.Score.Score;
            var lvl = HealthScore.LevelOf(s);
            var color = lvl is Severity.Ok or Severity.Info ? K.GoodB : lvl == Severity.Warn ? K.WarnB : K.BadB;
            healthRight.Text = L.F("оценка {0} из 100", s);
            var head = CardParts.Row();
            var ring = K.Ring(s / 100.0, 56, color, s.ToString(L.Culture));
            head.Children.Add(ring);
            head.Children.Add(CardParts.Spacer(14));
            var v = K.Text(HealthScore.Verdict(s), 14, K.Ink1B, FontWeights.SemiBold);
            v.TextWrapping = TextWrapping.Wrap; v.TextTrimming = TextTrimming.None; v.MaxWidth = 300;
            head.Children.Add(v);
            healthBody.Children.Add(head);
        }
        else healthRight.Text = "";
        if (rem.Count == 0)
        {
            var (quiet, go, link) = Quiet(p.Score);
            var ok = CardParts.Row();
            ok.Margin = new Thickness(0, p.Score == null ? 0 : 12, 0, 0);
            ok.Children.Add(K.Dot(go == null ? K.GoodB : K.Ink3B, 8));
            ok.Children.Add(CardParts.Spacer(8));
            ok.Children.Add(K.Text(quiet, 13, K.Ink1B));
            if (go == null) healthBody.Children.Add(ok);
            else healthBody.Children.Add(CardParts.Line(ok, K.Pill(go, () => { w.CloseCard(); CardParts.OpenApp(host, link); }, false, 28)));
            return;
        }
        var list = new StackPanel { Margin = new Thickness(0, p.Score != null ? 10 : 0, 0, 0) };
        foreach (var (text, link, go) in rem)
        {
            var left = CardParts.Row();
            left.Children.Add(K.Dot(K.WarnB, 7));
            left.Children.Add(CardParts.Spacer(8));
            var tx = K.Text(text, 13, K.Ink1B); tx.TextWrapping = TextWrapping.Wrap; tx.TextTrimming = TextTrimming.None; tx.MaxWidth = 250;
            left.Children.Add(tx);
            list.Children.Add(CardParts.Line(left, K.Pill(go, () => { w.CloseCard(); CardParts.OpenApp(host, link); }, false, 28)));
        }
        healthBody.Children.Add(list);
    }
}
