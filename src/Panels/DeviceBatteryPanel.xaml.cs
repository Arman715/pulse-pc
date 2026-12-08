using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Заряд устройств» (группа «ИГРА»): заряд беспроводных гарнитур, мышей, клавиатур и геймпадов с источником, кнопка «Обновить»,
/// уведомления перед игрой и во время игры, и честно — у каких устройств заряд не читается и где его смотреть.
/// Ничего не меняет ни в системе, ни в устройствах: только читает. Для снимков: PULSEPC_BATTERY_DEMO=1 — подставные устройства.
/// </summary>
public partial class DeviceBatteryPanel : UserControl, ISystemPanel
{
    public sealed class RowVm
    {
        public Geometry Icon { get; init; }
        public Geometry Bolt { get; init; } = DeviceBattery.BoltIcon;
        public Visibility BoltVisibility { get; init; } = Visibility.Collapsed;
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        /// <summary>Пояснение под шкалой (напряжение, «не проверено»); пусто — строки нет.</summary>
        public string Note { get; init; } = "";
        public Visibility NoteVisibility => string.IsNullOrEmpty(Note) ? Visibility.Collapsed : Visibility.Visible;
        public string Value { get; init; } = "";
        public string State { get; init; } = "";
        public double Fill { get; init; }
        public Brush Brush { get; init; }
        /// <summary>Крупное число («≈ 40») и единица («%») — отдельно, как в карточке макета.</summary>
        public string Number { get; init; } = "";
        public string Unit { get; init; } = "";
        public double Percent { get; init; }
        public bool Charging { get; init; }
        public int WarnPct { get; init; } = DeviceBattery.WarnPct;
        public int CritPct { get; init; } = DeviceBattery.CriticalPct;
        public PkKind StateKind { get; init; }
        public Visibility StateVisibility => !string.IsNullOrEmpty(State) ? Visibility.Visible : string.IsNullOrEmpty(Note) ? Visibility.Hidden : Visibility.Collapsed;
        /// <summary>VID:PID для «Предложить» (заряд не читается); null — кнопки нет.</summary>
        public string SuggestHw { get; init; }
        /// <summary>Непроверенная модель: вместо «Предложить» — «Сообщить», в буфер — что показала программа.</summary>
        public DeviceCharge Report { get; init; }
        public string SuggestWord => Report != null ? L.T("Сообщить") : L.T("Предложить");
        public string SuggestTip => Report != null ? L.T("Написать нам, верно ли показан заряд: откроется бот в Telegram") : L.T("Попросить добавить заряд этого устройства: откроется бот в Telegram");
        public Visibility HowVisibility => Report == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SuggestVisibility => SuggestHw != null ? Visibility.Visible : Visibility.Collapsed;
    }

    public sealed class SourceVm
    {
        public string Name { get; init; } = "";
        public string Text { get; init; } = "";
    }

    private PanelHost host;
    private bool loading = true, busy;

    public DeviceBatteryPanel()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Layout();
    }

    private int knownCount;

    /// <summary>Широко — батареи рядом (до двух в ряд) и пороги справа, источники в ряд; узко — всё в одну колонку.</summary>
    private void Layout()
    {
        double w = Root.ActualWidth > 0 ? Root.ActualWidth : ActualWidth;
        if (w <= 0) return;
        bool wide = w >= 820;
        Grid.SetColumn(Aside, wide ? 1 : 0); Grid.SetRow(Aside, wide ? 0 : 1);
        Grid.SetColumnSpan(BatLeft, wide ? 1 : 2); Grid.SetColumnSpan(Aside, wide ? 1 : 2);
        BatGrid.ColumnDefinitions[1].Width = wide ? new GridLength(280) : new GridLength(0);
        Aside.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        Aside.MinWidth = wide ? 0 : 280;
        if (GV.Find<System.Windows.Controls.Primitives.UniformGrid>(Known) is { } k) k.Columns = Math.Max(1, Math.Min(knownCount, w >= 640 ? 2 : 1));
        // Одно устройство — карточка не растягивается во всю ширину (как в макете).
        double left = wide ? w - 280 - 12 : w;
        Known.Width = knownCount == 1 ? Math.Max(0, Math.Min(584, left)) + 12 : double.NaN;
        Known.HorizontalAlignment = knownCount == 1 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        BatLeft.Margin = new Thickness(0, 0, wide ? 12 : 0, 0);
        GV.Cols(NotifyGrid, w >= 760 ? 2 : 1, 10);
        if (GV.Find<System.Windows.Controls.Primitives.UniformGrid>(Sources) is { } g) g.Columns = w >= 900 ? 3 : w >= 560 ? 2 : 1;
    }

    public void Attach(PanelHost h)
    {
        host = h;
        Remind.IsChecked = h.Settings.GetBool(DeviceBattery.KRemind, true);
        InGame.IsChecked = h.Settings.GetBool(DeviceBattery.KInGame, true);
        Summary.IsChecked = h.Settings.GetBool(DeviceBattery.KSummary, false);
        Remind.IsEnabled = InGame.IsEnabled = h.Admin;
        Summary.IsEnabled = h.Admin && Remind.IsChecked == true;
        AdminNote.Visibility = h.Admin ? Visibility.Collapsed : Visibility.Visible;
        // «20, 15, 10 и 5»
        var gs = DeviceBattery.GameSteps;
        string steps = string.Join(", ", gs[..^1]) + L.Pick(" и ", " and ") + gs[^1];
        WarnKey.Text = L.F("{0} % и меньше — напомнит перед игрой", DeviceBattery.WarnPct);
        CritKey.Text = L.F("{0} % — предупредит во время игры", steps);
        RemindCard.Text = L.F("При запуске игры — уведомление у часов, только если у какого-то устройства {0} % и меньше: «подзарядите мышь». Один раз за игру.", DeviceBattery.WarnPct);
        InGameCard.Text = L.F("Во время игры — уведомление, когда заряд опустится до {0} %: на каждой отметке один раз за игру.", steps);
        SummaryCard.Text = L.T("При каждом запуске игры — заряд всех устройств, даже если его хватает. Работает, только когда включено напоминание перед игрой.");
        Sources.ItemsSource = new List<SourceVm>
        {
            new() { Name = L.T("Windows"), Text = L.T("заряд Bluetooth-устройств, который показывают «Параметры» Windows (наушники, мыши, клавиатуры, геймпады)") },
            new() { Name = "HID", Text = L.T("устройства, которые сами сообщают заряд стандартным способом (Battery Strength) — по USB-приёмнику или Bluetooth") },
            new() { Name = "Logitech", Text = L.T("мыши, клавиатуры и гарнитуры на приёмниках Lightspeed, Unifying, Bolt и по Bluetooth — открытый протокол HID++, только запросы чтения, те же, что делает G HUB") },
            new() { Name = L.T("Марки"), Text = L.F("мыши, гарнитуры и геймпады со своим протоколом ({0}) — программа задаёт им тот же вопрос о заряде, что и фирменная программа (геймпады PlayStation только слушает), и настроек в них не меняет", VendorBattery.BrandsText) },
            new() { Name = "Xbox", Text = L.T("геймпады Xbox — только уровень (пусто, мало, средне, полный), поэтому проценты примерные") },
            new() { Name = L.T("По напряжению"), Text = L.T("гарнитуры, которые сообщают только напряжение батареи (Logitech G435, HyperX Cloud Flight и Cloud Stinger Core Wireless) — проценты пересчитаны из напряжения, поэтому примерные, со знаком ≈") },
        };
        HowNote.Text = L.F("Программа спрашивает заряд раз в {0} минуты (в игре — раз в 6 минут, если беспроводных устройств нет — раз в полчаса, на батарее ноутбука вне игры — вдвое реже): заряд меняется медленно, а частые запросы будили бы мышь и гарнитуру. Ничего не ставится и в настройках устройств ничего не меняется. Спящая мышь или выключенная гарнитура не отвечает — тогда полчаса показывается последний известный заряд. Гарнитура Logitech G435 читается реже — не чаще раза в 20 минут и только в тишине или при запуске игры: при чтении её звук прерывается на долю секунды. Между чтениями у неё показывается последний прочитанный заряд.", DeviceBattery.PollMinutes);
        loading = false;
        DeviceBattery.Changed += () => host.Ui(() => Show(DeviceBattery.Current));
    }

    public void Shown()
    {
        if (host == null) return;
        // Опрос уже был (служба спрашивает раз в несколько минут) — показываем его; нет — спрашиваем в фоне.
        if (DeviceBattery.LastScan != DateTime.MinValue && !DeviceBattery.Demo) Show(DeviceBattery.Current);
        else Refresh();
    }

    private void Refresh()
    {
        if (busy) return;
        busy = true;
        BtnRefresh.IsEnabled = false;
        host.BeginBusy();
        Task.Run(() =>
        {
            IReadOnlyList<DeviceCharge> list = null;
            try { list = DeviceBattery.ScanNow(); } catch (Exception ex) { Log.Error("заряд устройств: раздел", ex); }
            host.Ui(() =>
            {
                busy = false;
                BtnRefresh.IsEnabled = true;
                host.EndBusy();
                Show(list ?? DeviceBattery.Current);
            });
        });
    }

    private void Show(IReadOnlyList<DeviceCharge> list)
    {
        list ??= Array.Empty<DeviceCharge>();
        bool scanned = DeviceBattery.LastScan != DateTime.MinValue;
        State.Text = DeviceBattery.Verdict(list, scanned);
        var known = list.Where(d => d.Known).OrderBy(d => d.Percent).ToList();
        // Пилюля: пора ли заряжать и сколько устройств отвечает.
        var lowest = known.FirstOrDefault(d => d.Charging != true);
        bool crit = lowest?.Percent is int lp && lp <= DeviceBattery.CriticalPct;
        bool warn = lowest != null && DeviceBattery.IsLow(lowest);
        (Pill.Text, Pill.Kind) = !scanned ? ("", PkKind.Neutral)
            : known.Count == 0 ? (L.T("нет устройств"), PkKind.Neutral)
            : crit ? (L.T("скоро выключится"), PkKind.Bad)
            : warn ? (L.T("пора зарядить"), PkKind.Warn)
            : known.Count > 1 ? (Fmt.Plural(known.Count, "устройство отвечает", "устройства отвечают", "устройств отвечают"), PkKind.Good)
            : (L.T("заряда хватит"), PkKind.Good);
        Pill.Visibility = Pill.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DevHead.Note = known.Count > 0 ? L.F("{0} с зарядом", known.Count) : "";
        knownCount = known.Count;
        Known.ItemsSource = known.Select(d => new RowVm
        {
            Icon = DeviceBattery.Icon(d.Kind),
            Name = d.Name,
            Detail = d.Source, Note = d.Note,
            Value = DeviceBattery.PercentText(d),
            Number = (d.Approx ? "≈\u00A0" : "") + (d.Percent ?? 0).ToString(L.Culture),
            Unit = "%",
            Percent = Math.Clamp(d.Percent ?? 0, 0, 100),
            Charging = d.Charging == true,
            Fill = Math.Clamp((d.Percent ?? 0) / 100.0, 0, 1),
            Brush = (Brush)FindResource(d.Charging == true ? "Ink1" : d.Percent <= DeviceBattery.CriticalPct ? "Bad" : d.Percent <= DeviceBattery.WarnPct ? "Warn" : "Ink1"),
            BoltVisibility = d.Charging == true ? Visibility.Visible : Visibility.Collapsed,
            State = d.Charging == true ? L.T("заряжается") : DeviceBattery.IsLow(d) ? L.T("пора зарядить") : d.Approx ? L.T("примерно") : "",
            Report = d.Untested ? d : null, SuggestHw = d.Untested ? DeviceBattery.SuggestHwOf(d) : null,
            StateKind = d.Charging == true ? PkKind.Good : DeviceBattery.IsLow(d) ? PkKind.Warn : PkKind.Neutral,
        }).ToList();
        NoneKnown.Visibility = scanned && known.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Layout();
        var unknown = list.Where(d => !d.Known).Select(d => new RowVm
        {
            Icon = DeviceBattery.Icon(d.Kind), Name = d.Name,
            Detail = d.Note.Length > 0 ? d.Note : d.Source,
            SuggestHw = DeviceBattery.SuggestHwOf(d), Report = d.Untested ? d : null,
        })
        // Незнакомые устройства (1.6): марка не известна — программа видит устройство, но не знает, как спросить заряд.
        .Concat(DeviceBattery.Unrecognized.Select(u => new RowVm
        {
            Icon = DeviceBattery.Icon(u.Kind), Name = u.Name, SuggestHw = u.Hw,
            Detail = u.Note.Length > 0 ? u.Hw + " · " + u.Note
                : L.F("{0} · программа не знает, как спросить у этого устройства заряд, и наугад команды не шлёт.", u.Hw),
        })).ToList();
        Unknown.ItemsSource = unknown;
        UnknownBlock.Visibility = unknown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Checked.Text = scanned
            ? L.F("Проверено в {0}. Сама программа спрашивает раз в {1} минуты.", DeviceBattery.LastScan.ToString("HH:mm", L.Culture), DeviceBattery.PollMinutes)
            : "";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void Remind_Click(object sender, RoutedEventArgs e)
    {
        if (loading || host?.Admin != true) return;
        host.Settings.SetBool(DeviceBattery.KRemind, Remind.IsChecked == true);
        host.Settings.Save();
        Summary.IsEnabled = Remind.IsChecked == true;
    }

    private void Summary_Click(object sender, RoutedEventArgs e)
    {
        if (loading || host?.Admin != true) return;
        host.Settings.SetBool(DeviceBattery.KSummary, Summary.IsChecked == true);
        host.Settings.Save();
    }

    private void InGame_Click(object sender, RoutedEventArgs e)
    {
        if (loading || host?.Admin != true) return;
        host.Settings.SetBool(DeviceBattery.KInGame, InGame.IsChecked == true);
        host.Settings.Save();
    }

    private void Overlay_Click(object sender, RoutedEventArgs e) => host?.Open("sys:Оверлей");

    /// <summary>«Предложить»: описание устройства — в буфер обмена, наш бот — в Telegram (там вставить и отправить).</summary>
    /// <summary>Справка «Как помочь добавить устройство»: как записать обмен фирменной программы с устройством.</summary>
    private void HowToHelp_Click(object sender, RoutedEventArgs e) => host?.Open("help:Как помочь добавить устройство");

    private void Suggest_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RowVm r || r.SuggestHw == null) return;
        bool copied = false;
        try { Clipboard.SetText(r.Report != null ? DeviceBattery.ReportText(r.Report) : DeviceBattery.SuggestText(r.Name, r.SuggestHw)); copied = true; } catch { }
        try { Feedback.OpenTelegram(); }
        catch (Exception ex)
        {
            Log.Error("заряд устройств: предложить", ex);
            SuggestResult.Text = L.T("Не удалось открыть Telegram. Найдите в нём бота @pulsepc_official_bot и отправьте описание туда.");
            SuggestResult.Visibility = Visibility.Visible;
            return;
        }
        SuggestResult.Text = copied && r.Report != null
            ? L.F("Открываю бота в Telegram. Описание «{0}» уже в буфере обмена — вставьте его в чат (Ctrl+V), допишите, сколько показывает фирменная программа, и отправьте.", r.Name)
            : copied
            ? L.F("Открываю бота в Telegram. Описание «{0}» уже в буфере обмена — вставьте его в чат (Ctrl+V), допишите, как подключено устройство, и отправьте.", r.Name)
            : L.T("Открываю бота в Telegram. Напишите там модель устройства и как оно подключено.");
        SuggestResult.Visibility = Visibility.Visible;
        Motion.Reveal(SuggestResult, 0, 4);
    }
}
