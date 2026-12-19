using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Электричество»: расход компьютера и его цена — за сутки, неделю и месяц (прогноз по средним), в играх и без игр,
/// по каждой игре. Видеокарта — измерено её датчиком, процессор и остальное — оценка. Ничего не меняет в системе:
/// тариф и мощность монитора хранятся в настройках программы.
/// </summary>
public partial class PowerCostPanel : UserControl, ISystemPanel
{
    private const string Nb = " ";
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private PanelHost host;
    private PowerReport report;
    private bool loading;
    /// <summary>Расчёт идёт в фоне; again — за это время его попросили снова (сохранили тариф), посчитать ещё раз.</summary>
    private bool recalcBusy, recalcAgain;
    private int ticks;
    private DateTime recalcAt = DateTime.MinValue;
    /// <summary>Сводка пересчитывается раз в минуту (30 тактов по 2 с): статистика пополняется поминутно.</summary>
    private const int RecalcTicks = 30;

    public PowerCostPanel()
    {
        InitializeComponent();
        // Образцы легенды: сплошное — измерено или вписано, штриховка — оценка.
        LegendSolid.Fill = ToolsInk.Get(this, "Ink2");
        LegendHatch.Fill = ToolsInk.Hatch(ToolsInk.ColorOf(this, "Ink2"));
        // Единицы в разметке заданы по-русски; по-английски деньги — без знака валюты (тариф вписывает сам пользователь).
        NowGpu.Unit = NowCpu.Unit = NowRest.Unit = NowTotal.Unit = L.T("Вт");
        DayMain.Unit = WeekMain.Unit = MonthMain.Unit = L.T("кВт·ч");
        tick.Tick += (_, _) => { RefreshNow(); if (++ticks % RecalcTicks == 0) Recalc(); };
        // Окно вернули из трея (там оно скрыто, а не закрыто): сводка за время в трее устарела — пересчитать.
        IsVisibleChanged += (_, _) => { if (IsVisible && host != null) { tick.Start(); RefreshNow(); RecalcIfStale(); } else tick.Stop(); };
    }

    public void Attach(PanelHost h)
    {
        host = h;
        // Тариф и монитор — настройки самой программы, систему они не меняют: права администратора не нужны.
        AdminNote.Visibility = Visibility.Collapsed;
        LoadSaved();
        if (IsVisible) tick.Start();
    }

    public void Shown()
    {
        if (host == null) return;
        LoadSaved();
        RecalcIfStale();
        if (IsVisible) tick.Start();
    }

    // ================================================================== тариф
    private void LoadSaved()
    {
        loading = true;
        FillCurrency();
        TariffBox.Text = PowerCost.Show(PowerCost.Tariff(host.Settings));
        ZoneList.Children.Clear();
        zones.Clear();
        foreach (var z in PowerCost.SavedZones(host.Settings)) AddZoneRow(z.Name, PowerCost.Show(z.Price), PowerCost.ShowHours(z.Hours));
        savedZones = ZonesText();
        ZonesToggle.IsChecked = PowerCost.ZonesOn(host.Settings);
        ShowZones();
        MonitorBox.Text = PowerCost.Show(PowerCost.Monitor(host.Settings));
        PsuBox.Text = PsuSaved();
        // Блок питания — только у настольного ПК: у ноутбука вместо него адаптер, и вывод о запасе не показывается.
        PsuRow.Visibility = IsLaptop() ? Visibility.Collapsed : Visibility.Visible;
        if (IsLaptop()) HowBase.Text = L.T("Плата, память, SSD, вентиляторы и встроенный экран ноутбука — около 15 Вт; ещё около 10 % теряется в адаптере питания. Это тоже оценка.");
        loading = false;
        UpdateSave();
    }

    private string PsuSaved() => int.TryParse(host.Settings.Get(HardwareChecks.PsuKey), out int w) && w > 0 ? w.ToString(CultureInfo.InvariantCulture) : "";

    private static bool IsLaptop() => LaptopCheck.Applies;

    /// <summary>Мощность блока питания: пусто — 0 (не указана), иначе целое от 200 до 2000 Вт.</summary>
    internal static bool TryParsePsu(string text, out int watts)
    {
        watts = 0;
        text = (text ?? "").Trim();
        if (text.Length == 0) return true;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out watts) && watts >= 200 && watts <= 2000;
    }

    private void UpdateSave()
    {
        if (host == null) return;
        bool same = Norm(TariffBox.Text) == Norm(PowerCost.Show(PowerCost.Tariff(host.Settings)))
                    && (ZonesToggle.IsChecked == true) == PowerCost.ZonesOn(host.Settings) && ZonesText() == savedZones
                    && Norm(MonitorBox.Text) == Norm(PowerCost.Show(PowerCost.Monitor(host.Settings)))
                    && Norm(PsuBox.Text) == Norm(PsuSaved());
        BtnSave.IsEnabled = !same;
        static string Norm(string s) => (s ?? "").Trim().Replace('.', ',');
    }

    // ================================================================== зоны тарифа
    /// <summary>Строка зоны: цвет на полосе суток, название, цена, часы и «Убрать».</summary>
    private sealed class ZoneRow
    {
        public Border Mark;
        public TextBox Name, Price, Hours;
        public bool Empty => Name.Text.Trim().Length == 0 && Price.Text.Trim().Length == 0 && Hours.Text.Trim().Length == 0;
    }

    private const int MaxZones = 6;
    private readonly List<ZoneRow> zones = new();
    private string savedZones = "";

    /// <summary>Что вписано в строки зон, для сравнения с сохранённым; пустые строки не считаются.</summary>
    private string ZonesText() =>
        string.Join("\n", zones.Where(z => !z.Empty).Select(z => z.Name.Text.Trim() + "|" + z.Price.Text.Trim().Replace('.', ',') + "|" + z.Hours.Text.Trim()));

    private void ZonesToggle_Click(object sender, RoutedEventArgs e)
    {
        // Включили впервые — сразу две обычные зоны: остаётся вписать цены.
        if (ZonesToggle.IsChecked == true && zones.Count == 0)
        {
            AddZoneRow(L.T("Ночь"), "", "23–7");
            AddZoneRow(L.T("Пик"), "", "7–10, 17–21");
        }
        ShowZones();
        UpdateSave();
    }

    private void AddZone_Click(object sender, RoutedEventArgs e)
    {
        if (zones.Count >= MaxZones) return;
        AddZoneRow("", "", "");
        ShowZones();
        zones[^1].Name.Focus();
    }

    private void AddZoneRow(string name, string price, string hours)
    {
        var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var w in new[] { new GridLength(22), new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1.2, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var z = new ZoneRow
        {
            Mark = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center },
            Name = Box("TextField", double.NaN, 20, name, L.T("Название зоны")),
            Price = Box("Field", 84, 8, price, L.T("Цена зоны за кВт·ч")),
            Hours = Box("TextField", double.NaN, 40, hours, L.T("Часы зоны")),
        };
        z.Hours.ToolTip = L.T("Например: 23–7 или 7:30–10, 17–21");
        var money = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0) };
        money.Children.Add(z.Price);
        money.Children.Add(new TextBlock { Text = L.F("{0} за кВт·ч", cur), Style = (Style)FindResource("Unit") });
        var remove = new Button { Content = L.T("Убрать"), Style = (Style)FindResource("Link"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        remove.Click += (_, _) => { zones.Remove(z); ZoneList.Children.Remove(row); ShowZones(); UpdateSave(); };
        foreach (var (el, col) in new (FrameworkElement, int)[] { (z.Mark, 0), (z.Name, 1), (money, 2), (z.Hours, 3), (remove, 4) })
        {
            Grid.SetColumn(el, col);
            row.Children.Add(el);
        }
        ZoneList.Children.Add(row);
        zones.Add(z);
    }

    private TextBox Box(string style, double width, int maxLength, string text, string name)
    {
        var box = new TextBox { Style = (Style)FindResource(style), Width = width, MaxLength = maxLength, Text = text };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        box.KeyDown += Box_KeyDown;
        box.TextChanged += Box_TextChanged;
        return box;
    }

    /// <summary>Полоса суток и цвета строк — по тому, что сейчас вписано (и до сохранения): ошибку в часах видно сразу.</summary>
    private void ShowZones()
    {
        ZonesBox.Visibility = ZonesToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BtnAddZone.Visibility = zones.Count < MaxZones ? Visibility.Visible : Visibility.Collapsed;
        double main = PowerCost.TryParseTariff(TariffBox.Text, out double t) ? t : double.NaN;
        Color accent = ToolsInk.ColorOf(this, "Accent"), rest = ToolsInk.ColorOf(this, "LineStrong"), cheap = ToolsInk.ColorOf(this, "Good");
        var parts = new List<DayBar.Part>();
        int dear = 0, low = 0;
        foreach (var z in zones)
        {
            // Дороже основной цены — акцентом, дешевле — зелёным; вторая такая же — бледнее.
            bool known = PowerCost.TryParseTariff(z.Price.Text, out double price);
            bool isCheap = known && !double.IsNaN(main) ? price < main : z.Name.Text.Trim() == L.T("Ночь");
            Color c = isCheap ? ToolsInk.Mix(cheap, rest, Math.Min(0.6, 0.3 * low++)) : ToolsInk.Mix(accent, rest, Math.Min(0.6, 0.3 * dear++));
            z.Mark.Background = new SolidColorBrush(c);
            if (PowerCost.TryParseHours(z.Hours.Text, out var hours)) parts.Add(new DayBar.Part(hours, c));
        }
        RestMark.Background = new SolidColorBrush(rest);
        RestText.Text = double.IsNaN(main) ? L.T("Остальное время — по цене киловатт-часа: впишите её выше.") : L.F("Остальное время — {0} за кВт·ч", Money2(main));
        ZonesBar.Set(parts, rest);
    }

    private static string Money2(double v) => PowerCost.Show(v) + Nb + cur;

    private void Box_TextChanged(object sender, TextChangedEventArgs e) { if (!loading) { UpdateSave(); ShowZones(); } }

    private void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && BtnSave.IsEnabled) { Save_Click(sender, e); e.Handled = true; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (host == null) return;
        string tariffText = TariffBox.Text.Trim();
        double tariff = double.NaN;
        if (tariffText.Length > 0 && !PowerCost.TryParseTariff(tariffText, out tariff))
        {
            ShowResult(L.T("Тариф не понят: впишите число, например 6,43."), true);
            TariffBox.Focus();
            return;
        }
        bool zonesOn = ZonesToggle.IsChecked == true;
        var parsed = new List<TariffZone>();
        if (zonesOn)
        {
            foreach (var z in zones.Where(z => !z.Empty))
            {
                string zoneName = PowerCost.CleanName(z.Name.Text);
                if (zoneName.Length == 0) { Stop(z.Name, L.T("Впишите название зоны, например «Ночь» или «Пик».")); return; }
                if (parsed.Any(x => x.Name == zoneName)) { Stop(z.Name, L.F("Название «{0}» уже занято: у каждой зоны должно быть своё.", zoneName)); return; }
                if (!PowerCost.TryParseTariff(z.Price.Text, out double price)) { Stop(z.Price, L.F("Цена зоны «{0}» не понята: впишите число, например 6,43.", zoneName)); return; }
                if (!PowerCost.TryParseHours(z.Hours.Text, out var hours)) { Stop(z.Hours, L.F("Часы зоны «{0}» не поняты: впишите, например, 23–7 или 7:30–10, 17–21.", zoneName)); return; }
                parsed.Add(new TariffZone { Name = zoneName, Price = price, Hours = hours });
            }
            if (parsed.Count > 0 && double.IsNaN(tariff)) { Stop(TariffBox, L.T("Впишите и основную цену: она действует в часы, не занятые зонами.")); return; }
            if (PowerCost.Overlap(parsed, out string first, out string second))
            {
                ShowResult(first == second ? L.F("У зоны «{0}» часы пересекаются между собой.", first)
                    : L.F("Часы зон «{0}» и «{1}» пересекаются: у каждого часа должна быть одна цена.", first, second), true);
                return;
            }
        }
        if (!PowerCost.TryParseMonitor(MonitorBox.Text, out double monitor))
        {
            ShowResult(L.T("Мощность монитора не понята: впишите число от 5 до 300 или оставьте поле пустым."), true);
            MonitorBox.Focus();
            return;
        }
        if (!TryParsePsu(PsuBox.Text, out int psu))
        {
            ShowResult(L.T("Мощность блока питания не понята: впишите число от 200 до 2000 или оставьте поле пустым."), true);
            PsuBox.Focus();
            return;
        }
        host.Settings.Set(PowerCost.KTariff, double.IsNaN(tariff) ? null : tariff.ToString(CultureInfo.InvariantCulture));
        host.Settings.SetBool(PowerCost.KZonesOn, zonesOn && parsed.Count > 0);
        if (zonesOn) host.Settings.Set(PowerCost.KZones, parsed.Count > 0 ? PowerCost.FormatZones(parsed) : null);
        host.Settings.Set(PowerCost.KMonitor, monitor > 0 ? monitor.ToString(CultureInfo.InvariantCulture) : null);
        host.Settings.Set(HardwareChecks.PsuKey, psu > 0 ? psu.ToString(CultureInfo.InvariantCulture) : null);
        host.Settings.Save();
        // Наклейка блока питания на чертеже «Обзора» — указанная мощность (или без числа).
        Blueprint.BlueprintLabels.Psu = Blueprint.BlueprintLabels.PsuLabel(psu > 0 ? psu.ToString(CultureInfo.InvariantCulture) : null);
        Blueprint.BlueprintLabels.Apply();
        LoadSaved();
        ShowResult(double.IsNaN(tariff) ? L.T("Тариф убран: расход показывается только в киловатт-часах.")
                   : (parsed.Count == 0 ? L.F("Сохранено: {0} за кВт·ч", Money2(tariff))
                      : L.F("Сохранено: {0}", string.Join(", ", parsed.Select(z => z.Name + " " + Money2(z.Price)).Append(PowerCost.TariffName + " " + Money2(tariff)))))
                     + (monitor > 0 ? L.F(", монитор {0:0} Вт.", monitor) : L.T(", без монитора.")), false);
        Recalc();
    }

    private void Stop(TextBox box, string text) { ShowResult(text, true); box.Focus(); }

    private void ShowResult(string text, bool warn)
    {
        Result.Text = text;
        Result.Foreground = warn ? Palette.Warn : Palette.Ink3;
        Result.Visibility = Visibility.Visible;
    }

    // ================================================================== расчёт
    /// <summary>Раздел открыли или окно вернули из трея: пересчитать, если не считали только что (оба события приходят разом).</summary>
    private void RecalcIfStale()
    {
        if (recalcBusy || (DateTime.Now - recalcAt).TotalSeconds < 5) return;
        Recalc();
    }

    private void Recalc()
    {
        if (host == null) return;
        if (recalcBusy) { recalcAgain = true; return; }
        recalcBusy = true;
        recalcAt = DateTime.Now;
        ticks = 0;
        var h = host;
        Task.Run(() =>
        {
            PowerReport r = null;
            try { r = PowerCost.Current(h); } catch { }
            h.Ui(() =>
            {
                recalcBusy = false;
                if (r != null) Show(r);
                if (recalcAgain) { recalcAgain = false; Recalc(); }
            });
        });
    }

    private void Show(PowerReport r)
    {
        report = r;
        var g = r.Game; var i = r.Idle;
        double month = r.KwhDay * 30, gameMonth = (double.IsNaN(g.KwhPerDay) ? 0 : g.KwhPerDay) * 30;

        // ---- вывод
        if (r.HasForecast && r.HasTariff)
            State.Text = gameMonth > 0
                ? L.F("Около {0} в месяц, из них на игры — {1}.", Money(r.RubDay * 30), Money(g.RubPerDay * 30))
                : L.F("Около {0} в месяц. Игр за эти дни не было.", Money(r.RubDay * 30));
        else if (r.HasForecast)
            State.Text = L.F("Около {0} кВт·ч в месяц. Впишите тариф, чтобы перевести это в деньги.", PowerCost.Kwh(month));
        else if (r.Games.Any(x => !double.IsNaN(x.TotalW)))
            State.Text = L.T("Расход по играм уже виден, а прогноз на месяц появится, когда наберётся статистика за день.");
        else
            State.Text = L.T("Данных пока мало: расход появится, когда программа поработает хотя бы час.");

        // Пилюля: какой тариф взят для рублей.
        Pill.Visibility = Visibility.Visible;
        Pill.Kind = r.HasTariff ? PkKind.Good : PkKind.Warn;
        Pill.Text = r.HasTariff && r.HasZones ? L.F("тариф по времени суток · {0}", Fmt.Plural(r.Zones.Count, "зона", "зоны", "зон")) : r.HasTariff ? L.F("тариф {0} за кВт·ч", Money2(PowerCost.Tariff(host.Settings))) : L.T("тариф не вписан");

        // ---- сутки, неделя, месяц
        ForecastBody.Visibility = r.HasForecast ? Visibility.Visible : Visibility.Collapsed;
        ForecastEmpty.Visibility = r.HasForecast ? Visibility.Collapsed : Visibility.Visible;
        ForecastEmpty.Text = L.T("Прогноз строится по тому, сколько часов в сутки работает компьютер и сколько из них идёт игра. Статистика копится, пока программа запущена, в том числе свёрнутая к часам.");
        if (r.HasForecast)
        {
            Period(DayMain, DayRub, DaySub, r, 1, L.T("за сутки"));
            Period(WeekMain, WeekRub, WeekSub, r, 7, L.T("за неделю"));
            Period(MonthMain, MonthRub, MonthSub, r, 30, L.T("за месяц"));
            string days = Fmt.Plural(r.Days, "день", "дня", "дней");
            ForecastHead.Note = L.F("прогноз по средним за {0}", days);
            ForecastNote.Text = r.IdleKnown
                ? L.F("Прогноз по средним за {0}: компьютер работал {1} в сутки, из них игры — {2}.", days, Hours(g.HoursPerDay + i.HoursPerDay), Hours(g.HoursPerDay))
                  + " " + L.T("Время, когда программа была закрыта, не учтено, поэтому настоящий расход может быть больше.")
                : L.F("Время игр — по записанным сессиям за {0}. Сколько компьютер работает без игр, пока неизвестно: в прогнозе только игры.", days);
            if (r.HasTariff && r.ZoneShares.Count > 0)
                ForecastNote.Text += " " + L.F("Средняя цена с учётом зон: {0} за кВт·ч, время по зонам: {1}.", Money2(Math.Round(r.RubDay / r.KwhDay, 2)),
                                               string.Join(", ", r.ZoneShares.Select(z => z.Name + " " + (z.Share * 100).ToString("0", L.Culture) + (L.En ? "%" : Nb + "%"))));

            ModeRow(g, r, GameWhat, GameHours, GameW, GameKwh, GameRub);
            ModeRow(i, r, IdleWhat, IdleHours, IdleW, IdleKwh, IdleRub);
            if (!r.IdleKnown) { IdleWhat.Text = L.T("нет статистики"); IdleHours.Text = IdleKwh.Text = IdleRub.Text = "—"; }
        }

        // ---- из чего складывается
        bool parts = !double.IsNaN(g.GpuW);
        PartsBlock.Visibility = parts ? Visibility.Visible : Visibility.Collapsed;
        if (parts)
        {
            // Цвета частей: видеокарта (измерено) — акцентом, оценки — штриховкой разной силы, монитор (вписан вами) — сплошным.
            Color acc = ToolsInk.ColorOf(this, "Accent"), ink2 = ToolsInk.ColorOf(this, "Ink2"), ink3 = ToolsInk.ColorOf(this, "Ink3"), strong = ToolsInk.ColorOf(this, "LineStrong");
            var list = new List<PartRow>
            {
                new(L.T("Видеокарта"), r.Games.Count > 0 ? L.T("средняя за игры по записанным сессиям") : L.T("средняя за минуты игры"), g.GpuW, L.T("измерено"), acc, false),
                g.CpuMeasured && g.CpuSensorShare >= 0.99
                    ? new PartRow(L.T("Процессор"), L.T("средняя по датчику MSI Afterburner или HWiNFO"), g.CpuW, L.T("измерено"), ink2, false)
                : g.CpuMeasured
                    ? new PartRow(L.T("Процессор"), (r.CpuCalibrated ? L.F("по датчику {0:0} % времени, остальное — по его прошлым замерам", g.CpuSensorShare * 100)
                                                   : L.F("по датчику {0:0} % времени, остальное — паспорт × загрузка", g.CpuSensorShare * 100)), g.CpuW,
                                  g.CpuSensorShare >= 0.5 ? L.T("измерено") : L.T("оценка"), ink2, g.CpuSensorShare < 0.5)
                : r.CpuCalibrated
                    ? new PartRow(L.T("Процессор"), L.F("по прошлым замерам датчика при загрузке {0:0} %", g.CpuLoad), g.CpuW, L.T("оценка"), ink2, true)
                    : new PartRow(L.T("Процессор"), L.F("{0} Вт по паспорту × загрузка {1:0} %", r.Tdp, g.CpuLoad)
                                      + (g.LoadMeasured ? "" : " " + L.T("(принято, нет записей)")) + (r.TdpKnown ? "" : L.T("; модель не узнана")),
                        g.CpuW, L.T("оценка"), ink2, true),
                // У ноутбука постоянная часть — около 15 Вт (PowerCost.LaptopBaseW), а потери — в адаптере питания.
                IsLaptop() ? new PartRow(L.T("Плата, память, SSD, экран ноутбука"), L.T("около 15 Вт"), g.BaseW, L.T("оценка"), ink3, true)
                           : new PartRow(L.T("Плата, память, диски, вентиляторы"), L.T("обычно 40–60 Вт"), g.BaseW, L.T("оценка"), ink3, true),
                new(IsLaptop() ? L.T("Потери в адаптере питания") : L.T("Потери в блоке питания"), LossNote(g, r), g.LossW, L.T("оценка"), strong, true),
            };
            if (g.MonitorW > 0) list.Add(new(L.T("Монитор"), L.T("по вашим данным"), g.MonitorW, L.T("вписано вами"), ToolsInk.Mix(ink3, acc, 0.4), false));
            Bar.SetParts(list.Select(p => new PartsStack.Part(p.W, p.Color, p.Estimate)));
            PartsHead.Note = L.F("≈ {0:0} Вт из розетки", double.IsNaN(g.TotalW) ? list.Where(p => !double.IsNaN(p.W)).Sum(p => p.W) : g.TotalW);
            PartsLegend.Children.Clear();
            foreach (var part in list) PartsLegend.Children.Add(LegendItem(part));
        }

        // ---- по играм
        var rows = r.Games.Select(c => new GameRow
        {
            Game = c.Game,
            Count = Fmt.Plural(c.Sessions, "сессия", "сессии", "сессий") + " · " + Fmt.Duration(TimeSpan.FromHours(c.Hours))
                    + (double.IsNaN(c.TotalW) ? "" : " · " + PowerCost.Kwh(c.Kwh) + KwhUnit + (r.HasTariff ? ", " + Money(c.Rub) : "")),
            Gpu = double.IsNaN(c.GpuW) ? "—" : Watts(c.GpuW),
            Total = double.IsNaN(c.TotalW) ? "—" : Watts(c.TotalW),
            KwhHour = double.IsNaN(c.TotalW) ? "—" : PowerCost.Kwh(c.KwhPerHour),
            RubHour = double.IsNaN(c.TotalW) || !r.HasTariff ? "—" : Money(c.RubPerHour),
        }).ToList();
        GamesBlock.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GameList.ItemsSource = rows;
        GamesNote.Text = (r.HasTariff ? "" : L.T("Впишите тариф, чтобы увидеть рубли.") + " ")
                       + L.T("У сессий без датчика видеокарты расход не считается — там прочерк.");
        GamesNote.Visibility = r.HasTariff && r.Games.All(c => !double.IsNaN(c.GpuW)) ? Visibility.Collapsed : Visibility.Visible;

        // ---- как считается
        // Постоянная часть и потери: при указанном блоке питания потери — по его КПД, а не 10 %.
        if (!IsLaptop())
            HowBase.Text = r.PsuW > 0
                ? L.F("Материнская плата, память, диски и вентиляторы — около 50 Вт. Потери в блоке питания {0} Вт — по его обычному КПД при такой нагрузке: в простое теряется больше, чем в игре. Это тоже оценка.", r.PsuW)
                : L.T("Материнская плата, память, диски и вентиляторы — около 50 Вт; ещё около 10 % теряется в блоке питания. Это тоже оценка.");
        string cpu = ShortCpu(r.CpuName);
        HowCpu.Text = r.CpuCalibrated
            ? L.T("Процессор — по его датчику: мощность берётся из MSI Afterburner или HWiNFO, пока один из них запущен. В строках по играм и там, где датчика не было, — расход по этим замерам при той же загрузке.")
            : g.CpuMeasured || i.CpuMeasured
            ? L.F("Процессор — по его датчику: мощность берётся из MSI Afterburner или HWiNFO, пока один из них запущен. Замеров пока мало, поэтому в строках по играм и там, где датчика не было, — паспортная мощность {0} Вт × загрузка.", r.Tdp)
            : r.TdpKnown
            ? cpu.Length > 0
                ? L.F("Процессор — оценка: паспортная мощность {0} — {1} Вт, умноженная на его среднюю загрузку. Под нагрузкой настоящий расход бывает и больше, и меньше.", cpu, r.Tdp)
                : L.F("Процессор — оценка: паспортная мощность {0} Вт, умноженная на его среднюю загрузку. Под нагрузкой настоящий расход бывает и больше, и меньше.", r.Tdp)
            : cpu.Length > 0
                ? L.F("Процессор — оценка: модель «{0}» программа не знает, поэтому взято {1} Вт, как у обычного настольного процессора, и умножено на среднюю загрузку.", cpu, r.Tdp)
                : L.F("Процессор — оценка: модель программа не знает, поэтому взято {0} Вт, как у обычного настольного процессора, и умножено на среднюю загрузку.", r.Tdp);
        RefreshNow();
    }

    /// <summary>Знак выбранной валюты (раздел «Тариф» → «Валюта»).</summary>
    private static string cur = "₽";

    /// <summary>«1 240 ₽», «1 240 ֏», «1,240 $».</summary>
    private static string Money(double v) => PowerCost.Money(v) + Nb + cur;

    /// <summary>Список валют и подписи со знаком валюты.</summary>
    private void FillCurrency()
    {
        cur = PowerCost.Symbol(host.Settings);
        if (CurrencyBox.Items.Count == 0)
        {
            ComboLook.Ensure();
            CurrencyBox.SetResourceReference(StyleProperty, "KeyList");
            CurrencyBox.Width = 250;
            foreach (var c in PowerCost.Currencies) CurrencyBox.Items.Add(new ComboBoxItem { Content = c.Symbol + " — " + L.T(c.Name), Tag = c.Iso });
        }
        string iso = PowerCost.CurrencyIso(host.Settings);
        CurrencyBox.SelectedIndex = Array.FindIndex(PowerCost.Currencies, c => c.Iso == iso);
        TariffUnit.Text = L.F("{0} за кВт·ч", cur);
        ModeRubHead.Text = L.F("{0} в месяц", cur);
        GameRubHead.Text = L.F("{0} за час игры", cur);
    }

    private void CurrencyBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || host == null || CurrencyBox.SelectedItem is not ComboBoxItem it) return;
        host.Settings.Set(PowerCost.KCurrency, (string)it.Tag);
        host.Settings.Save();
        FillCurrency();
        LoadSaved();
        Recalc();
    }

    private static string KwhUnit => L.Pick(" кВт·ч", " kWh");

    private static string Watts(double w) => L.F("{0:0} Вт", w);

    /// <summary>Крупно — киловатт-часы, под ними акцентом — деньги (если тариф вписан), ниже — за какой срок.</summary>
    private static void Period(NumberText main, TextBlock rub, TextBlock sub, PowerReport r, int days, string when)
    {
        double kwh = r.KwhDay * days;
        main.Unit = L.T("кВт·ч");
        main.Format = kwh < 10 ? "0.00" : kwh < 100 ? "0.0" : "0";
        main.Value = kwh;
        rub.Text = r.HasTariff ? Money(r.RubDay * days) : "";
        rub.Visibility = r.HasTariff ? Visibility.Visible : Visibility.Collapsed;
        sub.Text = when;
    }

    /// <summary>Подпись части под полосой: черта цвета части (пунктир — оценка), ватты, что это и откуда число.</summary>
    private static FrameworkElement LegendItem(PartRow p)
    {
        var s = new StackPanel();
        s.Children.Add(new SegLine { Color = p.Color, Dashed = p.Estimate, Margin = new Thickness(0, 0, 0, 6) });
        var w = ToolsUi.Num(p.Watts, 18);
        w.HorizontalAlignment = HorizontalAlignment.Left;
        w.TextAlignment = TextAlignment.Left;
        s.Children.Add(w);
        var name = ToolsUi.Text(p.Name, "Caption", 2);
        name.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        s.Children.Add(name);
        s.Children.Add(ToolsUi.Text(p.Kind + " · " + p.Note, "Caption"));
        return s;
    }

    private static void ModeRow(PowerMode p, PowerReport r, TextBlock what, TextBlock hours, TextBlock w, TextBlock kwh, TextBlock rub)
    {
        what.Text = double.IsNaN(p.GpuW) ? L.T("видеокарта не сообщает потребление")
                  : L.F("видеокарта {0:0} Вт", p.GpuW) + " · " + (p.GpuMeasured ? L.T("измерено") : L.T("оценка"));
        hours.Text = double.IsNaN(p.HoursPerDay) ? "—" : Hours(p.HoursPerDay);
        w.Text = double.IsNaN(p.TotalW) ? "—" : Watts(p.TotalW);
        kwh.Text = PowerCost.Kwh(p.KwhPerDay);
        rub.Text = r.HasTariff && !double.IsNaN(p.KwhPerDay) ? Money(p.RubPerDay * 30) : "—";
    }

    /// <summary>Подпись потерь: при указанном блоке питания — его КПД при этой нагрузке, иначе «около 10 %».</summary>
    private static string LossNote(PowerMode p, PowerReport r) =>
        r.PsuW > 0 && p.DcW > 0 && !double.IsNaN(p.LossW)
            ? L.F("блок {0} Вт, КПД около {1:0} % при такой нагрузке", r.PsuW, 100 * p.DcW / (p.DcW + p.LossW))
            : L.T("около 10 % от всего остального");

    private static string Hours(double h) => h <= 0 || double.IsNaN(h) ? L.T("0 мин") : Fmt.Duration(TimeSpan.FromHours(h));

    /// <summary>«12th Gen Intel(R) Core(TM) i5-12400F» → «Intel Core i5-12400F».</summary>
    private static string ShortCpu(string name)
    {
        return HardwareInfo.ShortCpu(name, withVendor: true);
    }

    // ================================================================== сейчас
    private void RefreshNow()
    {
        if (host == null || report == null) return;
        var p = PowerCost.Now(host.Live(), report.CpuFloorW, report.CpuWPerLoad, report.MonitorW, report.PsuW, Afterburner.CpuPowerW());
        NowGpu.Value = p.GpuW;
        NowCpu.Value = p.CpuW;
        NowRest.Value = double.IsNaN(p.LossW) ? p.BaseW : p.BaseW + p.LossW + p.MonitorW;
        NowTotal.Value = p.TotalW;
        NowTotal.Prefix = double.IsNaN(p.TotalW) ? "" : "≈ ";
        NowCpuCaption.Text = p.CpuMeasured ? L.T("процессор · датчик") : L.T("процессор · оценка");
        NowNote.Text = double.IsNaN(p.GpuW)
            ? L.T("Видеокарта сейчас не сообщает потребление, поэтому общий расход не посчитан.")
            : p.CpuMeasured ? (double.IsNaN(p.CpuLoad) ? L.F("Процессор по датчику: {0:0} Вт.", p.CpuW) : L.F("Процессор по датчику: {0:0} Вт при загрузке {1:0} %.", p.CpuW, p.CpuLoad))
            : double.IsNaN(p.CpuLoad) ? ""
            : report.CpuCalibrated ? L.F("Процессор загружен на {0:0} %: по прошлым замерам датчика это ≈ {1:0} Вт.", p.CpuLoad, p.CpuW)
            : L.F("Процессор загружен на {0:0} %: {1} Вт × {0:0} % ≈ {2:0} Вт.", p.CpuLoad, report.Tdp, p.CpuW);
        NowNote.Visibility = NowNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================== строки
    private sealed class PartRow
    {
        public PartRow(string name, string note, double w, string kind, Color color, bool estimate) { Name = name; Note = note; W = w; Kind = kind; Color = color; Estimate = estimate; }
        public string Name { get; }
        public string Note { get; }
        public double W { get; }
        public string Watts => double.IsNaN(W) ? "—" : L.F("{0:0} Вт", W);
        public string Kind { get; }
        public Color Color { get; }
        public bool Estimate { get; }
    }

    private sealed class GameRow
    {
        public string Game { get; init; }
        public string Count { get; init; }
        public string Gpu { get; init; }
        public string Total { get; init; }
        public string KwhHour { get; init; }
        public string RubHour { get; init; }
    }
}
