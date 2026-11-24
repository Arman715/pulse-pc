using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Память в игре»: из чего сейчас складывается память (занято, кэш ожидания, пусто), кто её занимает,
/// кнопка и авторежим «Освободить память» (служба MemoryBoost) и сколько памяти оставалось в записанных играх.
/// При открытии только читает; освобождает — по кнопке или по включённому авторежиму, с правами администратора.
/// </summary>
public partial class MemoryPanel : UserControl, ISystemPanel
{
    private const string Nb = " ";
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private PanelHost host;
    private int tickCount;
    private volatile bool reading;
    private bool loading;

    public MemoryPanel()
    {
        InitializeComponent();
        // Единица у чисел — на языке программы (перевод разметки до частей NumberText не доходит).
        foreach (var n in new[] { NowUsed, NowStandby, NowFree, NowAvail, WorstMin, AvgMin }) n.Unit = Fmt.GbUnit;
        foreach (int gb in MemoryBoost.Thresholds)
        {
            var rb = new RadioButton { Style = (Style)FindResource("PkSeg"), GroupName = "MemThreshold", Content = $"{gb}{Nb}{Fmt.GbUnit}", Tag = gb, FontSize = 12.5 };
            rb.Checked += Threshold_Checked;
            ThresholdChoice.Children.Add(rb);
        }
        tick.Tick += (_, _) => Refresh(++tickCount % 3 == 0);
        IsVisibleChanged += (_, _) => { if (IsVisible && host != null) { tick.Start(); Refresh(true); } else tick.Stop(); };
        MemoryBoost.Done += r => host?.Ui(() => ShowResult(r));
        SizeChanged += (_, _) => Layout();
    }

    /// <summary>Широко — «доступно» рядом с полосой, процессы в две колонки, советы в ряд; узко — в одну колонку.</summary>
    private void Layout()
    {
        double w = Root.ActualWidth > 0 ? Root.ActualWidth : ActualWidth;
        if (w <= 0) return;
        GV.Two(LeadGrid, HeroCard, BarCard, w >= 820, 16);
        if (GV.Find<System.Windows.Controls.Primitives.UniformGrid>(ProcList) is { } g) g.Columns = w >= 900 ? 2 : 1;
        GV.Cols(TipGrid, w >= 760 ? 3 : 1, 10);
    }

    public void Attach(PanelHost h)
    {
        host = h;
        MemoryBoost.Init(h);        // обычно уже вызван при запуске; повторный вызов ничего не делает
        foreach (var c in new Control[] { TrimToggle, AutoToggle, ExcludeBox, BtnBoost })
            c.IsEnabled = h.Admin;
        foreach (RadioButton rb in ThresholdChoice.Children) rb.IsEnabled = h.Admin;
        AdminNote.Visibility = h.Admin ? Visibility.Collapsed : Visibility.Visible;
        LoadSaved();
        if (IsVisible) tick.Start();
    }

    public void Shown()
    {
        if (host == null) return;
        LoadSaved();
        Refresh(true);
        FillGames();
        if (IsVisible) tick.Start();
    }

    // ================================================================== настройки
    private void LoadSaved()
    {
        loading = true;
        var s = host.Settings;
        TrimToggle.IsChecked = s.GetBool(MemoryBoost.KTrim);
        AutoToggle.IsChecked = s.GetBool(MemoryBoost.KAuto);
        ExcludeBox.Text = s.Get(MemoryBoost.KExclude, MemoryBoost.DefaultExclude);
        ExcludeBlock.Visibility = TrimToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        int t = MemoryBoost.Threshold(s);
        foreach (RadioButton rb in ThresholdChoice.Children) rb.IsChecked = (int)rb.Tag == t;
        loading = false;

        // Последний итог (кнопкой или авторежимом) — если был недавно.
        if (DateTime.TryParse(s.Get(MemoryBoost.KLastAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            && (DateTime.Now - at).TotalDays < 2 && s.Get(MemoryBoost.KLast) is { Length: > 0 } last)
        {
            Result.Text = $"{When(at)}: {last}";
            Result.Visibility = Visibility.Visible;
        }

        // Сколько было доступно в момент запуска прошлой игры: по этому числу выбирают порог.
        if (double.TryParse(s.Get(MemoryBoost.KStartGb), NumberStyles.Float, CultureInfo.InvariantCulture, out double startGb)
            && DateTime.TryParse(s.Get(MemoryBoost.KStartAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startAt))
        {
            string game = s.Get(MemoryBoost.KStartGame);
            StartNote.Text = game.Length > 0
                ? L.F("При запуске прошлой игры ({0}, {1}) было доступно {2}.", game, When(startAt).ToLower(L.Culture), MemoryBoost.Gb(startGb))
                : L.F("При запуске прошлой игры было доступно {0}.", MemoryBoost.Gb(startGb));
            StartNote.Visibility = Visibility.Visible;
        }
        UpdateThresholdKey();
    }

    private static string When(DateTime t) =>
        t.Date == DateTime.Today ? L.F("Сегодня в {0:HH:mm}", t) : t.Date == DateTime.Today.AddDays(-1) ? L.F("Вчера в {0:HH:mm}", t)
        : t.ToString(L.Pick("d MMMM, HH:mm", "MMMM d, HH:mm"), L.Culture);

    private void Trim_Click(object sender, RoutedEventArgs e)
    {
        if (loading || host == null || !host.Admin) return;
        host.Settings.SetBool(MemoryBoost.KTrim, TrimToggle.IsChecked == true);
        host.Settings.Save();
        ExcludeBlock.Visibility = TrimToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (loading || host == null || !host.Admin) return;
        host.Settings.SetBool(MemoryBoost.KAuto, AutoToggle.IsChecked == true);
        host.Settings.Save();
        UpdateThresholdKey();
    }

    private void Threshold_Checked(object sender, RoutedEventArgs e)
    {
        if (loading || host == null || !host.Admin || sender is not RadioButton { Tag: int gb }) return;
        host.Settings.Set(MemoryBoost.KAutoGb, gb.ToString(CultureInfo.InvariantCulture));
        host.Settings.Save();
        UpdateThresholdKey();
    }

    private void Exclude_Changed(object sender, RoutedEventArgs e) => SaveExclude();
    private void Exclude_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SaveExclude(); }

    private void SaveExclude()
    {
        if (loading || host == null || !host.Admin) return;
        var names = MemoryBoost.ParseExclude(ExcludeBox.Text);
        string text = string.Join(", ", names);
        host.Settings.Set(MemoryBoost.KExclude, text);
        host.Settings.Save();
        ExcludeBox.Text = text;
    }

    private void UpdateThresholdKey()
    {
        if (host == null) return;
        bool on = host.Settings.GetBool(MemoryBoost.KAuto);
        int t = MemoryBoost.Threshold(host.Settings);
        Bar.Threshold = on ? t : double.NaN;
    }

    // ================================================================== сейчас
    private void Refresh(bool withProcesses)
    {
        if (host == null || reading) return;
        reading = true;
        Task.Run(() =>
        {
            try
            {
                var st = MemoryBoost.Read();
                var top = withProcesses ? MemoryBoost.Top(8) : null;
                host.Ui(() => { ShowState(st); if (top != null) ShowTop(top); });
            }
            finally { reading = false; }
        });
    }

    private void ShowState(MemState st)
    {
        if (!st.Ok) { State.Text = L.T("Память не читается."); return; }
        double avail = st.AvailGb, total = st.TotalGb;
        (Pill.Text, Pill.Kind) = avail < 1.5 ? (L.T("мало"), PkKind.Bad) : avail < 3 ? (L.T("впритык"), PkKind.Warn) : (L.T("хватает"), PkKind.Good);
        Pill.Visibility = Visibility.Visible;
        State.Text = avail < 1.5 ? L.F("Памяти мало: программам доступно {0} из {1}.", MemoryBoost.Num(avail), MemoryBoost.Gb(total))
                   : avail < 3 ? L.F("Памяти впритык: доступно {0} из {1}.", MemoryBoost.Num(avail), MemoryBoost.Gb(total))
                   : L.F("Сейчас программам доступно {0} из {1}.", MemoryBoost.Num(avail), MemoryBoost.Gb(total));

        NowUsed.Value = st.UsedGb;
        NowAvail.Value = avail;
        NowStandby.Value = st.HasLists ? st.StandbyGb : double.NaN;
        NowFree.Value = st.HasLists ? st.FreeGb : double.NaN;
        NowAvail.SetResourceReference(ForegroundProperty, avail < 1.5 ? "Bad" : avail < 3 ? "Warn" : "Ink1");
        TotalLabel.Source = L.T("ВСЯ ПАМЯТЬ") + " · " + MemoryBoost.Num(total) + " " + Fmt.GbUnit.ToUpper(L.Culture);

        if (st.HasLists)
        {
            // Кэш и пусто вместе — это и есть «доступно»; если счётчики разошлись с Windows, верим Windows.
            double standby = Math.Clamp(st.StandbyGb, 0, avail), free = Math.Clamp(avail - standby, 0, avail);
            Bar.Set(total, st.UsedGb, standby, free);
            NowNote.Text = st.StandbyGb >= st.FreeGb
                ? L.F("Почти всё доступное сейчас — кэш ожидания ({0}): это файлы, которые недавно читались с диска. Windows держит их про запас и отдаёт программам сразу, как только память понадобится, — поэтому кэш считается доступной памятью.", MemoryBoost.Gb(st.StandbyGb))
                : L.F("Пустой памяти {0}, кэша ожидания {1}. Кэш — файлы, которые недавно читались с диска: Windows отдаёт его программам по первому требованию.", MemoryBoost.Gb(st.FreeGb), MemoryBoost.Gb(st.StandbyGb));
        }
        else
        {
            Bar.Set(total, st.UsedGb, 0, avail);
            NowNote.Text = L.T("Счётчики Windows не отдали разбивку на кэш и пустую память — видно только, сколько доступно.");
        }
    }

    private sealed class ProcItem
    {
        public string Name { get; init; }
        public string Count { get; init; }
        public string Note { get; init; }
        public string CountGap => string.IsNullOrEmpty(Count) ? "" : " ";
        public string NoteGap => string.IsNullOrEmpty(Note) ? "" : "  ";
        public PkKind Kind { get; init; }
        public double Share { get; init; }
        public string Size { get; init; }
    }

    private void ShowTop(List<(string Name, int Count, long Bytes)> top)
    {
        long max = top.Count > 0 ? Math.Max(1, top[0].Bytes) : 1;
        ProcList.ItemsSource = top.Select(t => new ProcItem
        {
            Name = ProcessMemory.Pretty(t.Name),
            Count = t.Count > 1 ? "×" + t.Count : "",
            Note = t.Name.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase) ? L.T("сжатая память Windows")
                 : MemoryBoost.IsSystem(t.Name) ? L.T("системное, не сжимается") : "",
            Share = (double)t.Bytes / max,
            Kind = MemoryBoost.IsSystem(t.Name) ? PkKind.Neutral : PkKind.Accent,
            Size = t.Bytes >= 1000L << 20 ? MemoryBoost.Gb(t.Bytes / Fmt.Gib) : Fmt.Size(t.Bytes).Replace(" ", Nb),
        }).ToList();
    }

    // ================================================================== действие
    private void Boost_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin || MemoryBoost.Running) return;
        BtnBoost.IsEnabled = false;
        BtnBoost.Content = L.T("Освобождаю…");
        host.BeginBusy();
        bool trim = TrimToggle.IsChecked == true;
        int pid = GameHooks.InGame ? GameHooks.Pid : 0;
        Task.Run(() =>
        {
            var r = MemoryBoost.Boost(trim, pid, "", false);
            MemoryBoost.Remember(host.Settings, r);
            host.Ui(() =>
            {
                host.EndBusy();
                BtnBoost.Content = L.T("Освободить память");
                BtnBoost.IsEnabled = host.Admin;
                Refresh(true);
            });
        });
    }

    private void ShowResult(BoostResult r)
    {
        Result.Text = $"{When(r.At)}: {MemoryBoost.Describe(r)}";
        Result.Foreground = r.Ok ? Palette.Ink2 : Palette.Warn;
        Result.Visibility = Visibility.Visible;
    }

    // ================================================================== в играх
    private sealed class GameItem
    {
        public string Game { get; init; }
        public string Count { get; init; }
        public string Short { get; init; }
        public Brush ShortInk { get; init; }
        public Visibility MarkVisible { get; init; }
        public string Worst { get; init; }
        public Brush WorstInk { get; init; }
    }

    private void FillGames()
    {
        var all = host.Sessions().Where(s => s.MinRamGb > 0).ToList();
        var sh = MemoryBoost.Shortage(all);
        GamesEmpty.Visibility = sh.Measured == 0 ? Visibility.Visible : Visibility.Collapsed;
        GamesBody.Visibility = sh.Measured == 0 ? Visibility.Collapsed : Visibility.Visible;
        GamesHead.Note = "";
        if (sh.Measured == 0) return;

        ShortCount.Text = L.Pick($"{sh.Short} из {sh.Measured}", $"{sh.Short} of {sh.Measured}");
        ShortCount.Foreground = sh.Short > 0 && sh.Short * 5 >= sh.Measured ? Palette.Warn : Palette.Ink1;
        WorstMin.Value = sh.Worst;
        WorstMin.Foreground = sh.Worst < MemoryBoost.ShortGb ? Palette.Warn : Palette.Ink1;
        AvgMin.Value = sh.AvgMin;

        var chrono = all.OrderBy(s => s.Start).TakeLast(MinRamStrip.MaxBars).ToList();
        Strip.SetData(chrono.Select(s => s.MinRamGb).ToArray(), MemoryBoost.ShortGb);
        string day = L.Pick("d MMMM", "MMMM d");
        if (all.Count > 0)
            GamesHead.Note = Fmt.Plural(all.Count, "сессия", "сессии", "сессий") + " · " + L.F("с {0}", all.Min(s => s.Start).ToString(day, L.Culture));
        StripFrom.Text = chrono.Count > 0 ? chrono[0].Start.ToString(day, L.Culture) : "";
        StripTo.Text = chrono.Count > 0 ? chrono[^1].Start.ToString(day, L.Culture) + (all.Count > chrono.Count ? L.F(" · последние {0} из {1}", chrono.Count, all.Count) : "") : "";

        GameList.ItemsSource = all.GroupBy(s => s.Game)
            .Select(g =>
            {
                int n = g.Count(), bad = g.Count(s => s.MinRamGb < MemoryBoost.ShortGb);
                double worst = g.Min(s => s.MinRamGb);
                return new GameItem
                {
                    Game = g.Key,
                    Count = Fmt.Plural(n, "сессия", "сессии", "сессий") + " · " + Fmt.Duration(TimeSpan.FromSeconds(g.Sum(s => s.Duration.TotalSeconds))),
                    Short = L.Pick($"{bad} из {n}", $"{bad} of {n}"),
                    MarkVisible = bad > 0 ? Visibility.Visible : Visibility.Collapsed,
                    ShortInk = bad > 0 ? Palette.Warn : Palette.Ink1,
                    // 0,95 не округляется до «1,0»: иначе число выглядит выше порога, хотя ниже.
                    Worst = worst < MemoryBoost.ShortGb ? worst.ToString("0.00", L.Culture) + Nb + Fmt.GbUnit : MemoryBoost.Gb(worst),
                    WorstInk = worst < MemoryBoost.ShortGb ? Palette.Warn : Palette.Ink1,
                };
            })
            .OrderByDescending(x => x.MarkVisible == Visibility.Visible).ThenBy(x => x.Game)
            .ToList();
        UpgradeLink.Visibility = sh.Short > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpgradeLink_Click(object sender, RoutedEventArgs e) => host?.Open("sys:Совет по апгрейду");
}

/// <summary>
/// Столбики «сколько памяти оставалось доступно» по сессиям, старые слева. Порог (1 ГБ) — пунктир цвета предупреждения;
/// столбики ниже порога — штриховка тем же цветом (состояние не передаётся одним цветом).
/// </summary>
public sealed class MinRamStrip : FrameworkElement
{
    public const int MaxBars = 40;
    private double[] values = Array.Empty<double>();
    private double limit = 1;

    public void SetData(double[] v, double threshold)
    {
        values = v ?? Array.Empty<double>();
        limit = threshold;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size s) => new(0, double.IsNaN(Height) ? 120 : Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 40 || h <= 20) return;
        const double left = 34, top = 6, bottom = 1;
        double plotW = w - left, plotH = h - top - bottom;
        double max = Math.Max(4, Math.Ceiling(values.DefaultIfEmpty(0).Max()));
        double Y(double gb) => Math.Round(top + plotH * (1 - Math.Clamp(gb, 0, max) / max));

        // Сетка по гигабайтам (через 1 или 2 ГБ) и подписи слева; у порога — «1 ГБ».
        int step = max > 8 ? 2 : 1;
        var grid = GV.P(GV.B(this, "Line"), 1);
        var ink3 = GV.B(this, "Ink3");
        for (int g = step; g <= max; g += step)
        {
            double y = Y(g) + 0.5;
            if (Math.Abs(g - limit) > 0.01) dc.DrawLine(grid, new Point(left, y), new Point(w, y));
            var t = GV.Text(this, g.ToString(CultureInfo.CurrentCulture) + (Math.Abs(g - limit) < 0.01 ? " " + Fmt.GbUnit : ""), 11, ink3, "Din");
            dc.DrawText(t, new Point(0, y - t.Height / 2));
        }
        double yl = Y(limit) + 0.5;
        dc.DrawLine(GV.P(GV.B(this, "Warn"), 1, new[] { 4.0, 4.0 }), new Point(left, yl), new Point(w, yl));

        // Столбики.
        int n = values.Length;
        if (n > 0)
        {
            double slot = plotW / Math.Max(n, 12);
            double bw = Math.Max(3, Math.Min(28, Math.Round(slot - 6)));
            double x0 = w - n * slot;     // прижаты вправо: справа — последние
            var bar = GV.A(this, "Ink1", 0.55);
            var hatch = GV.Hatch(GV.B(this, "Warn"), 6, 2, GV.A(this, "Warn", 0.22));
            double r = GV.Corner(this, 1.5);
            for (int i = 0; i < n; i++)
            {
                double x = Math.Round(x0 + i * slot + (slot - bw) / 2);
                double y = Y(values[i]), yb = Y(0);
                if (yb - y < 1) y = yb - 1;
                var rect = new Rect(x, y, bw, yb - y);
                dc.DrawRoundedRectangle(values[i] < limit ? hatch : bar, null, rect, r, r);
            }
        }
        // Ось.
        dc.DrawRectangle(GV.B(this, "LineStrong"), null, new Rect(left, Y(0), plotW, 1));
    }
}
