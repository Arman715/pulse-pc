using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Сбои драйвера»: установленный драйвер видеокарты (сверка версий — в разделе «Драйверы»), кэш шейдеров (чистится в «Очистке», сюда — ссылка),
/// ошибки драйвера за месяц с той же отметкой «просмотрено», что в «Диагностике».
/// Вид: вердикт с пилюлей, карточка драйвера (возраст крупно, линия дат), карточка кэша (МБ крупно, полоса по папкам),
/// столбики сбоев по дням с отметкой установки нынешнего драйвера.
/// </summary>
public partial class GpuDriverPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private GpuDriverInfo main;
    private int generation;     // номер загрузки: результат устаревшей загрузки отбрасывается

    public GpuDriverPanel()
    {
        InitializeComponent();
        SysLook.FitWidth(this, Root);
        SizeChanged += (_, _) => Layout();
    }

    public void Attach(PanelHost h)
    {
        host = h;
        AdminNote.Visibility = host.Admin ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Shown()
    {
        if (host == null) return;
        int gen = ++generation;
        var sessions = host.Sessions();
        Task.Run(() =>
        {
            // Три шага по возрастанию длительности: быстрое появляется на экране сразу.
            var adapters = Safe(GpuDriver.ReadAdapters) ?? new List<GpuDriverInfo>();
            var first = adapters.FirstOrDefault();
            host.Ui(() => { if (gen == generation) ShowDriver(adapters, null); });

            var caches = Safe(GpuDriver.CacheFolders) ?? new List<ShaderCacheFolder>();
            host.Ui(() => { if (gen == generation) ShowCaches(caches); });

            if (first != null) first.Installed = Safe(() => GpuDriver.InstalledAt(first.Service));
            var seen = LogMarks.Seen(LogMarks.Gpu, host.Settings);
            var report = Safe(() => GpuDriver.ReadEvents(sessions, first?.Installed, seen: seen));
            host.Ui(() =>
            {
                if (gen != generation) return;
                ShowDriver(adapters, report);
                ShowEvents(report);
            });
        });
    }

    private static T Safe<T>(Func<T> read)
    {
        try { return read(); } catch { return default; }
    }

    // ------------------------------------------------------------------ раскладка

    /// <summary>Широко — драйвер рядом с кэшем и «что записано» рядом с «последними случаями»; узко — в одну колонку.</summary>
    private void Layout()
    {
        double w = ActualWidth;
        SysLook.Flow(TopGrid, w >= 820 ? 2 : 1, 12, w >= 820 ? new[] { 1.3, 1.0 } : null);
        SysLook.Flow(DetailGrid, w >= 820 ? 2 : 1, 12);
        SysLook.Flow(StepsGrid, w >= 640 ? 2 : 1, 10);
    }

    // ------------------------------------------------------------------ драйвер

    private void ShowDriver(List<GpuDriverInfo> adapters, DriverEventReport report)
    {
        main = adapters.FirstOrDefault();
        State.Text = main == null ? L.T("Видеокарта с драйвером не найдена")
            : main.Basic ? L.T("Драйвер видеокарты не установлен")
            : report == null ? L.T("Читаю журнал Windows…") : GpuDriver.FailVerdict(report);
        ShowPill(report);
        if (main == null)
        {
            GpuName.Text = L.T("Видеокарта не найдена");
            DriverLine.Text = L.T("Windows не сообщила ни об одной видеокарте с установленным драйвером. Так бывает в виртуальной машине или при удалённом подключении.");
            AgeNum.Text = AgeUnit.Text = AgeLabel.Text = "";
            AgeBox.Visibility = VsBox.Visibility = Dates.Visibility = Visibility.Collapsed;
            return;
        }
        GpuName.Text = main.Name;
        DriverLine.Text = GpuDriver.DriverLine(main);

        // Возраст: число крупно, слово — рядом мельче («17 дней», «3 месяца»).
        string age = main.AgeText;
        var (ageNum, ageUnit) = SysLook.SplitNum(age);
        bool numeric = ageUnit != "";
        AgeNum.Text = ageNum;
        AgeUnit.Text = ageUnit;
        AgeLabel.Text = main.AgeDays < 0 ? "" : L.T("возраст драйвера");
        AgeBox.Visibility = age == "" ? Visibility.Collapsed : Visibility.Visible;
        AgeValue.SetResourceReference(TextBlock.ForegroundProperty, main.AgeDays >= 0 && !main.Fresh ? "Warn" : "Ink1");
        AgeValue.FontSize = numeric ? 52 : 30;

        VsBox.Visibility = Visibility.Visible;
        MineValue.Text = main.Version == "" ? "—" : main.Version;
        MineCaption.Text = main.Date is DateTime built ? L.F("сборка {0}", built.ToString("d", L.Culture)) : "";
        ShowDates();

        var others = adapters.Skip(1).Select(a => a.Name + (a.Version != "" ? " — " + L.F("версия {0}", a.Version) : "")
                                                  + (a.AgeDays >= 0 ? ", " + L.F("драйверу {0}", a.AgeText) : "")).ToList();
        OtherGpus.Text = others.Count > 0 ? L.F("Вторая видеокарта: {0}.", string.Join("; ", others)) : "";
        OtherGpus.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Пилюля у заголовка: сбои на нынешнем драйвере или возраст драйвера.</summary>
    private void ShowPill(DriverEventReport r)
    {
        if (main == null) { Pill.Visibility = Visibility.Collapsed; return; }
        bool trouble = r != null && r.Ok && r.Total > 0 && r.OnCurrentDriver != 0 && !r.Calm;
        Pill.Kind = main.Basic || trouble ? PkKind.Warn : r != null && r.Ok ? PkKind.Good : PkKind.Neutral;
        Pill.Text = L.T("за 30 дней");
        Pill.Visibility = Visibility.Visible;
    }

    /// <summary>Линия дат: сборка → установлен → сегодня (что известно).</summary>
    private void ShowDates()
    {
        var pts = new List<DatePoint>();
        string Short(DateTime d) => d.ToString(L.En ? "MMM d" : "d MMM", L.Culture).TrimEnd('.');
        if (main.Date is DateTime b) pts.Add(new DatePoint(b.Date, Short(b) + " · " + L.T("сборка")));
        if (main.Installed is DateTime inst) pts.Add(new DatePoint(inst, Short(inst) + " · " + L.T("установлен"), Accent: true));
        if (pts.Count > 0 && pts.Max(p => p.Date) < DateTime.Now) pts.Add(new DatePoint(DateTime.Now, L.T("сегодня")));
        Dates.Visibility = pts.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        Dates.SetPoints(pts);
    }

    private void BtnVersions_Click(object sender, RoutedEventArgs e) => host?.Open("sys:" + DriverCheck.SectionTitle);

    // ------------------------------------------------------------------ кэш шейдеров

    private void ShowCaches(List<ShaderCacheFolder> caches)
    {
        CacheRows.ItemsSource = caches.Select(c => new DriverRow { Title = c.Title, Extra = c.Path, Value = Fmt.Size(c.Bytes) }).ToList();
        long total = caches.Sum(c => c.Bytes);
        CacheSummary.Text = caches.Count == 0 ? L.T("Папок кэша шейдеров на этом компьютере нет") : L.T("всего на диске");
        CacheTotal.Text = caches.Count == 0 ? "" : Fmt.Size(total);
        // «772 МБ»: число крупно, единица мельче.
        (CacheNum.Text, CacheUnit.Text) = SysLook.SplitNum(caches.Count == 0 ? "0" : Fmt.Size(total));
        CacheCount.Text = caches.Count == 0 ? "" : Fmt.Plural(caches.Count, "папка", "папки", "папок");
        string[] inks = { "Accent", "Ink3", "Ink2", "LineStrong" };
        CacheBar.SetParts(caches.Select((c, i) => new StackPart(Math.Max(c.Bytes, total / 150 + 1), inks[Math.Min(i, inks.Length - 1)])));
        CacheBar.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnClear.IsEnabled = total > 0;
        if (CacheResult.Text == "")
        {
            string last = host.Settings.Get("gpudriver.lastClear");
            if (DateTime.TryParse(last, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when))
                CacheResult.Text = L.F("Прошлая очистка: {0}.", when.ToString(L.En ? "MMMM d, yyyy" : "d MMMM yyyy", L.Culture));
        }
    }

    // ------------------------------------------------------------------ сбои

    private void ShowEvents(DriverEventReport r)
    {
        EventsLabel.Title = r?.SeenSince != null ? L.F("СБОИ ДРАЙВЕРА {0}", r.Period).ToUpper(L.Culture) : L.T("СБОИ ДРАЙВЕРА ЗА 30 ДНЕЙ");
        bool marked = LogMarks.Seen(LogMarks.Gpu, host.Settings) != null;
        SeenBlock.Visibility = r != null && r.Ok && (r.Total > 0 || marked) ? Visibility.Visible : Visibility.Collapsed;
        BtnSeen.Visibility = r != null && r.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnUnseen.Visibility = marked ? Visibility.Visible : Visibility.Collapsed;
        if (r == null || !r.Ok)
        {
            EventsHeadline.Text = L.T("Журнал Windows прочитать не удалось");
            EventsFacts.ItemsSource = new[]
            {
                (string.IsNullOrEmpty(r?.Error) ? L.T("Windows не дала прочитать журнал «Система».") : L.F("Windows не дала прочитать журнал «Система»: {0}.", r.Error))
                + " " + L.T("Откройте раздел ещё раз через минуту."),
            };
            EventsDetail.Visibility = Visibility.Collapsed;
            EventsBigBox.Visibility = Visibility.Collapsed;
            Bars.Visibility = Visibility.Collapsed;
            return;
        }
        EventsHeadline.Text = r.Headline;
        EventsHeadline.SetResourceReference(TextBlock.ForegroundProperty, r.Total > 0 && !r.Calm ? "Warn" : "Ink1");
        EventsFacts.ItemsSource = r.Facts;

        // Главное число: сколько записей уже на нынешнем драйвере (если день установки известен), иначе — всего за период.
        bool onCurrent = r.OnCurrentDriver >= 0 && r.Total > 0;
        int big = onCurrent ? r.OnCurrentDriver : r.Total;
        EventsBig.Text = big.ToString();
        EventsBig.SetResourceReference(TextBlock.ForegroundProperty, big == 0 ? "Good" : r.Calm ? "Ink1" : "Warn");
        EventsBigLabel.Text = onCurrent ? L.T("на нынешнем драйвере") : r.Period;
        EventsBigBox.Visibility = Visibility.Visible;

        // Столбики по дням: окно — с отметки «просмотрено» или 30 дней.
        int days = r.SeenSince is DateTime since ? Math.Clamp((DateTime.Today - since.Date).Days + 1, 7, r.Days) : r.Days;
        var tips = r.Events.GroupBy(e => e.Time.Date).ToDictionary(g => g.Key, g =>
        {
            DateTime from = g.Min(e => e.Time), to = g.Max(e => e.Time);
            string span = from.ToString("HH:mm") == to.ToString("HH:mm") ? from.ToString("HH:mm") : $"{from:HH:mm}–{to:HH:mm}";
            var games = g.Where(e => e.Game != null).Select(e => e.Game).Distinct().ToList();
            return span + (games.Count > 0 ? " · " + string.Join(", ", games) : "");
        });
        string ver = main?.Version ?? "";
        string mark = main?.Installed == null ? ""
            : r.OnCurrentDriver == 0 ? (ver == "" ? L.T("сбоев нет") : L.F("{0} · сбоев нет", ver))
            : ver == "" ? L.T("установлен") : L.F("{0} · установлен", ver);
        Bars.SetData(r.Events.Select(e => e.Time), days, main?.Installed, mark, tips);
        Bars.Visibility = Visibility.Visible;

        KindRows.ItemsSource = r.Kinds;
        RecentRows.ItemsSource = r.Recent;
        StepsLead.Text = r.StepsLead;
        StepsHead.Note = r.Calm ? L.T("если записи появятся снова") : "";
        BuildSteps(r.Steps);
        EventsDetail.Visibility = r.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
        Layout();
    }

    /// <summary>Шаги «что делать по порядку» — плитками с номером в кружке.</summary>
    private void BuildSteps(List<DriverRow> steps)
    {
        StepsGrid.Children.Clear();
        foreach (var s in steps)
        {
            var num = new TextBlock { Text = s.Value, FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            num.FontFamily = (System.Windows.Media.FontFamily)FindResource("Din");
            num.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
            var ring = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = num, Margin = new Thickness(0, 0, 12, 0) };
            ring.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
            var title = new TextBlock { Text = s.Title, TextWrapping = TextWrapping.Wrap };
            title.SetResourceReference(StyleProperty, "RowTitle");
            var hint = new TextBlock { Text = s.Hint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            hint.SetResourceReference(StyleProperty, "Caption");
            if (s.Hint == "") hint.Visibility = Visibility.Collapsed;
            var text = new StackPanel(); text.Children.Add(title); text.Children.Add(hint);
            var dock = new DockPanel(); DockPanel.SetDock(ring, Dock.Left); dock.Children.Add(ring); dock.Children.Add(text);
            var card = new Border { Child = dock, Padding = new Thickness(14, 12, 14, 12) };
            card.SetResourceReference(StyleProperty, "PkCard");
            card.Padding = new Thickness(14, 12, 14, 12);
            StepsGrid.Children.Add(card);
        }
    }


    /// <summary>Кэш шейдеров чистится в одном месте — в «Очистке»: открыть её с отмеченным только этим пунктом.</summary>
    private void BtnClear_Click(object sender, RoutedEventArgs e) => host?.Open("clean:" + Cleaner.ShaderCacheTitle);

    // Отметка «просмотрено» для ошибок драйвера — общая с «Диагностикой», первичным осмотром и сторожем.
    private void BtnSeen_Click(object sender, RoutedEventArgs e)
    {
        if (host == null) return;
        LogMarks.MarkSeen(new[] { LogMarks.Gpu }, host.Settings);
        Shown();
    }

    private void BtnUnseen_Click(object sender, RoutedEventArgs e)
    {
        if (host == null) return;
        // Здесь снимается только отметка ошибок драйвера; остальные отметки «Диагностики» остаются.
        LogMarks.Unmark(LogMarks.Gpu, host.Settings);
        Shown();
    }
}
