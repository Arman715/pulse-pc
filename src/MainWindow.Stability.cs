using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Panels;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// Вкладка «Диагностика», блок «Проверки Windows» (версия 1.5): целостность Windows (DISM /CheckHealth — только чтение),
/// задержки драйверов (30 секунд трассировки ядра) и проверка памяти средством Windows (после подтверждения; перезагрузку
/// человек выбирает в окне Windows). Без прав администратора кнопки выключены.
/// </summary>
public partial class MainWindow
{
    private bool stabLoaded, stabBusy;
    /// <summary>Проверка «Диагностики» уже запускалась: счёт и списки находок заполнены.</summary>
    private bool diagRan;
    private CancellationTokenSource dpcCancel;

    private sealed class DpcRowVm
    {
        public string Name { get; init; } = "";
        public string Role { get; init; } = "";
        public string Value { get; init; } = "";
        public Brush ValueBrush { get; init; }
        /// <summary>Доля шкалы 0–3 мс с засечками порогов 0,5 и 2 мс.</summary>
        public double Frac { get; init; }
        public string Fill { get; init; } = "Ink3";
        public string Ticks { get; init; } = "";
    }

    private const double DpcScaleUs = 3000;

    /// <summary>При первом открытии вкладки: прошлые итоги проверок и итог проверки памяти из журнала (в фоне).</summary>
    private void LoadStability()
    {
        StabAdminNote.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
        BtnStabDism.IsEnabled = BtnStabDpc.IsEnabled = BtnStabMem.IsEnabled = admin && !stabBusy;
        if (stabLoaded) return;
        stabLoaded = true;
        // Служебные снимки окна (--window-shots с подставной папкой данных): вкладка сразу в состоянии «после проверки».
        if (Environment.GetEnvironmentVariable("PULSEPC_SHOTS_DIAG") == "1" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PULSEPC_DATA")))
            _ = RunDiagAsync();
        bool demo = StabilityChecks.Demo;     // PULSEPC_TEST_STABILITY=1 — подставные итоги для снимков
        var dism = demo ? StabilityChecks.DemoDism() : StabilityChecks.LastDism(settings);
        if (dism != null) ShowDism(dism);
        // После «повреждено» DISM запускали снова (человек выполнил /RestoreHealth) — проверить заново, не дожидаясь нажатия.
        if (!demo && admin && !GameHooks.InGame && StabilityChecks.DismStale(dism)) BtnStabDism_Click(BtnStabDism, null);
        var dpc = demo ? StabilityChecks.DemoDpc() : DpcLatency.Last(settings);
        if (dpc != null) ShowDpc(dpc);
        Task.Run(() =>
        {
            MemTestResult r = null;
            try { r = demo ? StabilityChecks.DemoMemTest() : StabilityChecks.ReadMemTest(); } catch { }
            OnUi(() => ShowMemTest(r));
        });
    }

    private void ShowMemTest(MemTestResult r)
    {
        string asked = settings.Get(StabilityChecks.MemAskedKey);
        bool pending = DateTime.TryParse(asked, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                       && (r == null || r.Time < at) && (DateTime.Now - at).TotalDays < 7;
        string text = r == null
            ? (pending ? L.T("Проверка назначена — итог появится здесь после перезагрузки.") : "")
            : (r.Errors ? L.F("Последняя проверка ({0:d MMMM}) нашла ошибки памяти — подробности в списке находок.", r.Time)
                        : L.F("Последняя проверка ({0:d MMMM}): ошибок нет.", r.Time)) + (pending ? " " + L.T("Новая проверка назначена — итог появится после перезагрузки.") : "");
        StabMemResult.Text = text;
        StabMemMark.Level = r?.Errors == true ? Severity.Bad : r == null ? Severity.Info : Severity.Ok;
        StabMemResult.Foreground = r?.Errors == true ? Palette.Bad : (Brush)FindResource("Ink2");
        StabMemResult.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ целостность
    private async void BtnStabDism_Click(object sender, RoutedEventArgs e)
    {
        if (stabBusy || !admin) return;
        stabBusy = true;
        SetStabButtons(false);
        BtnStabDism.Content = L.T("Проверяю…");
        StabDismResult.Visibility = Visibility.Visible;
        StabDismResult.Text = L.T("DISM проверяет хранилище компонентов Windows. Обычно это меньше минуты.");
        StabDismMark.Level = Severity.Info;
        StabDismFix.Visibility = Visibility.Collapsed;
        BeginBusy();
        try
        {
            var r = await Task.Run(StabilityChecks.RunDism);
            StabilityChecks.SaveDism(settings, r);
            ShowDism(r);
            UpsertDiag(StabilityChecks.DismFinding(r), x => x.Title == L.T("Целостность Windows в порядке") || x.Title == L.T("Файлы Windows повреждены") || x.Title == L.T("Целостность Windows: проверьте заново"));
        }
        finally
        {
            EndBusy();
            BtnStabDism.Content = L.T("Проверить целостность");
            stabBusy = false;
            SetStabButtons(true);
        }
    }

    private void ShowDism(DismResult r)
    {
        StabDismResult.Visibility = Visibility.Visible;
        StabDismResult.Text = StabilityChecks.DismText(r);
        bool broken = r.State is DismState.Repairable or DismState.NotRepairable;
        StabDismMark.Level = broken ? (r.State == DismState.NotRepairable ? Severity.Bad : Severity.Warn) : r.State == DismState.Healthy ? Severity.Ok : Severity.Info;
        StabDismResult.Foreground = (Brush)FindResource(broken ? "Ink1" : "Ink2");
        StabDismCommands.Text = StabilityChecks.RepairCommands;
        StabDismFix.Visibility = broken ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnStabCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(StabilityChecks.RepairCommands); StabDismResult.Text = StabilityChecks.DismText(StabilityChecks.LastDism(settings) ?? new DismResult()) + " " + L.T("Команды скопированы."); }
        catch { }
    }

    // ------------------------------------------------------------------ задержки драйверов
    private async void BtnStabDpc_Click(object sender, RoutedEventArgs e)
    {
        if (stabBusy || !admin) return;
        if (GameHooks.InGame)
        {
            StabDpcResult.Visibility = Visibility.Visible;
            StabDpcResult.Text = L.T("Идёт игра — проверку лучше сделать, когда игра закрыта.");
            StabDpcMark.Level = Severity.Info;
            return;
        }
        stabBusy = true;
        SetStabButtons(false);
        dpcCancel = new CancellationTokenSource();
        int seconds = DpcLatency.DefaultSeconds;
        StabDpcResult.Visibility = Visibility.Visible;
        StabDpcResult.Foreground = (Brush)FindResource("Ink2");
        StabDpcResult.Text = L.F("Слежу за драйверами: осталось {0} с. Пока идёт проверка, пользуйтесь компьютером как обычно — так задержки виднее.", seconds);
        StabDpcList.ItemsSource = null;
        StabDpcAxisRow.Visibility = Visibility.Collapsed;
        StabDpcMark.Level = Severity.Info;
        BeginBusy();
        try
        {
            var token = dpcCancel.Token;
            var r = await Task.Run(() => DpcLatency.Run(seconds, token, s => OnUi(() =>
            {
                if (stabBusy) StabDpcResult.Text = L.F("Слежу за драйверами: осталось {0} с. Пока идёт проверка, пользуйтесь компьютером как обычно — так задержки виднее.", Math.Max(0, seconds - s));
            })));
            DpcLatency.Save(settings, r);
            ShowDpc(r);
            if (r.Error == null) UpsertDiag(DpcLatency.Finding(r), x => x.Title.StartsWith(L.T("Задержки драйверов"), StringComparison.Ordinal));
        }
        finally
        {
            EndBusy();
            stabBusy = false;
            SetStabButtons(true);
        }
    }

    private void ShowDpc(DpcResult r)
    {
        StabDpcResult.Visibility = Visibility.Visible;
        if (r.Error != null)
        {
            StabDpcResult.Text = r.Error;
            StabDpcResult.Foreground = (Brush)FindResource("Ink2");
            StabDpcList.ItemsSource = null;
            StabDpcAxisRow.Visibility = Visibility.Collapsed;
            StabDpcMark.Level = Severity.Info;
            return;
        }
        double worst = r.WorstUs;
        // Здесь — коротко; что это за драйвер и что делать — строкой в списке находок (тот же вывод, что в «Диагностике»).
        StabDpcResult.Text = r.Drivers.Count == 0 ? L.T("Задержек не замечено.")
            : L.F("Худшая задержка — {0} ({1}), проверка {2:d MMMM, HH:mm}.", DpcLatency.Us(worst), r.Drivers[0].Name, r.At) + " " +
              (worst < DpcLatency.WarnUs ? L.T("Это норма.") : L.T("Что делать — в списке находок."));
        StabDpcResult.Foreground = (Brush)FindResource("Ink2");
        StabDpcMark.Level = r.Drivers.Count == 0 || worst < DpcLatency.WarnUs ? Severity.Ok : Severity.Warn;
        string ticks = FormattableString.Invariant($"{DpcLatency.WarnUs / DpcScaleUs:0.####} {DpcLatency.BadUs / DpcScaleUs:0.####}");
        StabDpcList.ItemsSource = r.Drivers.Take(5).Select(d => new DpcRowVm
        {
            Name = d.Name,
            Role = DriverNames.Describe(d.Name).Role + (d.MaxIsIsr ? " · " + L.T("прерывание") : ""),
            Value = DpcLatency.Us(d.MaxUs),
            ValueBrush = d.MaxUs >= DpcLatency.BadUs ? Palette.Warn : (Brush)FindResource("Ink1"),
            Frac = Math.Clamp(d.MaxUs / DpcScaleUs, 0, 1),
            Fill = d.MaxUs >= DpcLatency.BadUs ? "Warn" : "Ink3",
            Ticks = ticks,
        }).ToList();
        StabDpcAxis.Set(new[] { (DpcLatency.WarnUs / DpcScaleUs, L.Pick("0,5", "0.5")), (DpcLatency.BadUs / DpcScaleUs, L.Pick("2 мс", "2 ms")) });
        StabDpcAxisRow.Visibility = r.Drivers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ проверка памяти
    private void BtnStabMem_Click(object sender, RoutedEventArgs e)
    {
        if (stabBusy || !admin) return;
        if (GameHooks.InGame)
        {
            StabMemResult.Visibility = Visibility.Visible;
            StabMemResult.Text = L.T("Идёт игра — проверку памяти назначайте, когда закончите играть.");
            StabMemMark.Level = Severity.Info;
            return;
        }
        var answer = MessageBox.Show(this,
            L.T("Откроется «Средство проверки памяти Windows».\n\nВ нём выберите:\n• «Выполнить перезагрузку и проверку» — компьютер сразу перезагрузится, проверка займёт 10–20 минут, потом Windows запустится сама;\n• или «Выполнить проверку при следующем включении».\n\nПеред перезагрузкой сохраните работу и закройте игры. Итог проверки появится здесь и в уведомлении."),
            L.T("Проверка памяти"), MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        string err = StabilityChecks.StartMemTest(settings);
        StabMemResult.Visibility = Visibility.Visible;
        StabMemResult.Foreground = (Brush)FindResource("Ink2");
        StabMemResult.Text = err == null ? L.T("Проверка назначена — итог появится здесь после перезагрузки.") : L.F("Не удалось открыть средство проверки памяти: {0}", err);
        StabMemMark.Level = err == null ? Severity.Info : Severity.Warn;
    }

    /// <summary>
    /// Свежий итог проверки — сразу в список находок справа (если «Диагностика» уже запускалась): старая строка того же вида
    /// заменяется. Иначе он появится при следующей проверке — Diagnostics.Run читает сохранённый итог.
    /// </summary>
    private void UpsertDiag(DiagFinding f, Func<DiagItem, bool> same)
    {
        if (!diagRan) return;
        foreach (var list in new[] { diagAttention, diagInfo, diagOk })
            foreach (var old in list.Where(same).ToList()) list.Remove(old);
        if (f != null)
            (f.Level <= Severity.Warn ? diagAttention : f.Level == Severity.Info ? diagInfo : diagOk).Insert(0, f);
        ShowDiagTally();
    }

    /// <summary>
    /// Счёт «замечания / сведения / в норме», полоса долей, пилюля и подписи разделов — по текущим спискам находок
    /// (после проверки и после свежего итога проверки Windows).
    /// </summary>
    private void ShowDiagTally()
    {
        int bad = diagAttention.Count(x => x.Level == Severity.Bad), att = diagAttention.Count;
        TallyAttention.Value = att;
        TallyAttention.Foreground = bad > 0 ? Palette.Bad : att > 0 ? Palette.Warn : Palette.Ink1;
        TallyInfo.Value = diagInfo.Count;
        TallyInfo.Foreground = Palette.Ink1;
        TallyOk.Value = diagOk.Count;
        TallyOk.SetResourceReference(ForegroundProperty, "Good");
        TallyAttention.Opacity = TallyInfo.Opacity = TallyOk.Opacity = 1;
        DiagShare.Severe = bad > 0;
        DiagShare.Set(att, diagInfo.Count, diagOk.Count);
        DiagHdrAttention.Visibility = att > 0 ? Visibility.Visible : Visibility.Collapsed;
        DiagHdrAttention.Note = att.ToString(L.Culture);
        DiagHdrInfo.Visibility = diagInfo.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DiagHdrInfo.Note = diagInfo.Count.ToString(L.Culture);
        DiagHdrOk.Visibility = diagOk.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DiagHdrOk.Note = diagOk.Count.ToString(L.Culture);
        if (bad > 0) { DiagPill.Text = Fmt.Plural(bad, "серьёзная проблема", "серьёзные проблемы", "серьёзных проблем"); DiagPill.Kind = PkKind.Bad; }
        else if (att > 0) { DiagPill.Text = Fmt.Plural(att, "замечание", "замечания", "замечаний"); DiagPill.Kind = PkKind.Warn; }
        else { DiagPill.Text = L.T("всё в норме"); DiagPill.Kind = PkKind.Good; }
    }

    // ------------------------------------------------------------------ раскладка вкладки
    /// <summary>Широко — находки слева, проверки Windows и сторож справа; узко (окно ~1100) — правая колонка уходит вниз.</summary>
    private void DiagBody_SizeChanged(object sender, SizeChangedEventArgs e) => DiagLayout();

    private void BootChart_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => DiagLayout();

    private void DiagLayout()
    {
        double w = DiagBody.ActualWidth;
        if (w <= 0) return;
        bool wide = w >= 1100;
        Grid.SetColumn(DiagRail, wide ? 2 : 0); Grid.SetRow(DiagRail, wide ? 0 : 1);
        Grid.SetColumnSpan(DiagMain, wide ? 1 : 3); Grid.SetColumnSpan(DiagRail, wide ? 1 : 3);
        DiagRail.Margin = new Thickness(0, wide ? 0 : 26, 0, 0);
        double main = wide ? w - 24 - 390 : w;
        DiagOk.Tag = main >= 640 ? 2 : 1;
        // Загрузка Windows: число и список слева, столбики справа; узко или без графика — одна колонка.
        bool chart = BootChart.Visibility == Visibility.Visible;
        bool side = chart && main >= 600;
        Grid.SetColumn(BootChart, side ? 2 : 0); Grid.SetRow(BootChart, side ? 0 : 1);
        Grid.SetColumnSpan(BootLeft, side || !chart ? (side ? 1 : 3) : 3);
        Grid.SetColumnSpan(BootChart, side ? 1 : 3);
        BootChart.Margin = new Thickness(0, side ? 0 : 16, 0, 0);
    }

    private void SetStabButtons(bool on)
    {
        bool can = on && admin;
        BtnStabDism.IsEnabled = BtnStabDpc.IsEnabled = BtnStabMem.IsEnabled = can;
    }
}
