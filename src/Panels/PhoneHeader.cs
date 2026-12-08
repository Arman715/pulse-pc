using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Шапка раздела «Телефон» над вкладками (макет телефон-2.html, вариант A «Схема связи»): «Телефон: N на связи» с пилюлей,
/// полоса «X управляет мышью — Стоп · Ctrl+Alt+Pause», схема связи (<see cref="PhoneScheme"/>) и четыре цифры — на связи,
/// задержка, нажатий сегодня, управление с переключателем. Телефон выключен — вместо схемы и цифр одна карточка
/// «Включить телефон в домашней сети». Действия (переключатели, «Стоп», переходы на вкладки) — прежние пути программы.
/// </summary>
public sealed class PhoneHeader : StackPanel
{
    /// <summary>Щелчок по телефону на схеме (Id).</summary>
    public event Action<string> PhoneClicked;
    /// <summary>«ещё N» — все телефоны во вкладке «Телефоны и права».</summary>
    public event Action WantRights;
    /// <summary>«Посмотреть» в полосе «просит управление» — вкладка «Телефоны и права».</summary>
    public event Action WantPending;
    /// <summary>QR «новый телефон» — вкладка «Подключение».</summary>
    public event Action WantConnect;
    /// <summary>Переключатель «управление» (тот же путь, что «Управление с телефона» во вкладке «Подключение»).</summary>
    public event Action<bool> ControlToggled;
    /// <summary>Переключатель карточки «Включить телефон в домашней сети» (тот же путь, что «Телефон в домашней сети»).</summary>
    public event Action PageWanted;

    // Источники данных: настоящие, а в снимках раздела (--render-panel --sample) — подставные.
    internal static Func<IReadOnlyList<(string Id, bool Guest, string Via, int Ms)>> LinksSource = PanelHub.Links;
    internal static Func<PhoneServer.State> ServerSource = PhoneServer.Snapshot;
    internal static Func<IReadOnlyList<string>> ControllersSource = PanelInput.Controllers;
    internal static Func<DateTime> ControlSinceSource = PanelInput.ControlSince;

    private readonly TextBlock title = Bits.Verdict(L.T("Телефон"));
    private readonly StatusPill pill = new() { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock sub = Bits.Sub("");
    private readonly Border banner = new() { BorderThickness = new Thickness(1), Padding = new Thickness(14, 8, 10, 8), Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Border pendingBanner = new() { BorderThickness = new Thickness(1), Padding = new Thickness(14, 8, 10, 8), Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock pendingText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, FontWeight = FontWeights.SemiBold };
    private readonly Border schemeCard = new() { Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(0), ClipToBounds = true, Visibility = Visibility.Collapsed };
    private readonly PhoneScheme scheme = new();
    private readonly WeightedRow kpis = new() { Gap = 12, Columns = 4, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Border offCard = new() { Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
    private readonly CheckBox controlToggle = Bits.Toggle(L.T("Управление с телефона"), false);
    private readonly CheckBox pageToggle = Bits.Toggle(L.T("Телефон в домашней сети"), false);
    private readonly TextBlock adminNote = Bits.Caption(L.T("Включать и выключать страницу и менять ключ можно, только когда Пульс ПК запущен с правами администратора."));
    private (TextBlock Num, TextBlock Unit, TextBlock Sub) kOnline, kLatency, kPresses;
    private TextBlock kControl, kControlSub;
    private string shownUrl;
    private bool compact;
    /// <summary>Программа запущена с правами администратора (из последнего Refresh): включать страницу можно только так.</summary>
    private bool admin;

    public PhoneHeader()
    {
        var top = new WrapPanel();
        title.Margin = new Thickness(0, 0, 14, 6);
        top.Children.Add(title);
        top.Children.Add(pill);
        Children.Add(top);
        Children.Add(sub);

        // ── «X управляет мышью»
        banner.SetResourceReference(Border.BackgroundProperty, "WarnTint");
        banner.SetResourceReference(Border.BorderBrushProperty, "Warn");
        banner.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new GameIcon { Kind = "pointer", Tone = PkKind.Warn, Box = 28, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        bannerText.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        Grid.SetColumn(bannerText, 1);
        row.Children.Add(bannerText);
        var stop = PhoneUi.Button(L.T("Стоп") + " · Ctrl+Alt+Pause");
        stop.Margin = new Thickness(12, 0, 0, 0);
        stop.VerticalAlignment = VerticalAlignment.Center;
        stop.Click += (_, _) => InputNotice.Stop();
        System.Windows.Automation.AutomationProperties.SetName(stop, L.T("Стоп: телефон больше не управляет мышью"));
        Grid.SetColumn(stop, 2);
        row.Children.Add(stop);
        banner.Child = row;
        Children.Add(banner);

        // ── «Телефон просит управление» (тот же вид полосы, цвета Accent/RedTint)
        pendingBanner.SetResourceReference(Border.BackgroundProperty, "RedTint");
        pendingBanner.SetResourceReference(Border.BorderBrushProperty, "Accent");
        pendingBanner.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
        var prow = new Grid();
        prow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        prow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pendingText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        prow.Children.Add(pendingText);
        var look = PhoneUi.Button(L.T("Посмотреть"));
        look.Margin = new Thickness(12, 0, 0, 0);
        look.VerticalAlignment = VerticalAlignment.Center;
        look.Click += (_, _) => WantPending?.Invoke();
        Grid.SetColumn(look, 1);
        prow.Children.Add(look);
        pendingBanner.Child = prow;
        Children.Add(pendingBanner);

        // ── Схема: сетка на всю карточку, подписи сверху поверх неё
        schemeCard.SetResourceReference(StyleProperty, "PkCard");
        var holder = new Grid();
        holder.Children.Add(scheme);
        var head = new Grid { Margin = new Thickness(18, 12, 18, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(PhoneUi.Text(L.T("Схема"), "Label"));
        var hint = PhoneUi.Text(L.T("щелчок по телефону — его права и раскладка"), "Caption");
        hint.TextWrapping = TextWrapping.NoWrap;
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        hint.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(hint, 1);
        head.Children.Add(hint);
        holder.Children.Add(head);
        schemeCard.Child = holder;
        scheme.PhoneClicked += id => PhoneClicked?.Invoke(id);
        scheme.MoreClicked += () => WantRights?.Invoke();
        scheme.AddClicked += NewPhone;
        Children.Add(schemeCard);

        // ── Четыре цифры
        kOnline = Kpi(L.T("на связи"), out var c1);
        kLatency = Kpi(L.T("задержка до телефона"), out var c2);
        kPresses = Kpi(L.T("нажатий сегодня"), out var c3);
        kpis.Children.Add(c1); kpis.Children.Add(c2); kpis.Children.Add(c3);
        kpis.Children.Add(ControlKpi());
        Children.Add(kpis);
        SizeChanged += (_, e) => { if (e.WidthChanged) kpis.Columns = e.NewSize.Width >= 720 ? 4 : 2; };

        offCard.SetResourceReference(StyleProperty, "PkCard");
        offCard.Padding = new Thickness(24, 20, 24, 22);
        offCard.Child = OffContent();
        Children.Add(offCard);
    }

    private static (TextBlock, TextBlock, TextBlock) Kpi(string label, out Border card)
    {
        var col = new StackPanel();
        var l = PhoneUi.Text(label, "Caption");
        l.TextWrapping = TextWrapping.NoWrap; l.TextTrimming = TextTrimming.CharacterEllipsis;
        col.Children.Add(l);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var num = PhoneUi.Text("—", "PkNum");
        var unit = PhoneUi.Text("", "PkUnit");
        unit.VerticalAlignment = VerticalAlignment.Bottom;
        unit.Margin = new Thickness(6, 0, 0, 3);
        line.Children.Add(num); line.Children.Add(unit);
        col.Children.Add(line);
        var s = PhoneUi.Text("", "Caption");
        s.Margin = new Thickness(0, 4, 0, 0);
        s.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        col.Children.Add(s);
        card = Bits.CardBox(col, new Thickness(16, 12, 16, 14));
        return (num, unit, s);
    }

    private Border ControlKpi()
    {
        var col = new StackPanel();
        var l = PhoneUi.Text(L.T("управление"), "Caption");
        l.TextWrapping = TextWrapping.NoWrap; l.TextTrimming = TextTrimming.CharacterEllipsis;
        col.Children.Add(l);
        var line = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        kControl = PhoneUi.Text("", "PkNum");
        kControl.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(kControl);
        controlToggle.VerticalAlignment = VerticalAlignment.Center;
        controlToggle.Margin = new Thickness(10, 0, 0, 0);
        controlToggle.Click += (_, _) => ControlToggled?.Invoke(controlToggle.IsChecked == true);
        Grid.SetColumn(controlToggle, 1);
        line.Children.Add(controlToggle);
        col.Children.Add(line);
        kControlSub = PhoneUi.Text(L.T("по правам каждого телефона"), "Caption");
        kControlSub.Margin = new Thickness(0, 4, 0, 0);
        kControlSub.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        col.Children.Add(kControlSub);
        return Bits.CardBox(col, new Thickness(16, 12, 16, 14));
    }

    /// <summary>«Включить телефон в домашней сети»: картинка телефона, три шага и переключатель.</summary>
    private UIElement OffContent()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new PhoneSketch { Margin = new Thickness(4, 2, 28, 0), VerticalAlignment = VerticalAlignment.Top });
        var col = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        col.Children.Add(PhoneUi.Text(L.T("Включить телефон в домашней сети"), "PanelSection"));
        var intro = Bits.Body(L.T("Телефон станет панелью из плиток: показатели игры, кнопки, звук, OBS, а если разрешите — и управление компьютером. Всё внутри домашней сети, без облака и учётных записей."));
        intro.Margin = new Thickness(0, 6, 0, 4);
        col.Children.Add(intro);
        string[] steps =
        {
            L.T("Включите переключатель ниже — компьютер откроет страницу для телефона в домашней сети."),
            L.T("iPhone и любой телефон: наведите камеру на QR-код — панель откроется в браузере, ставить ничего не нужно. Android: можно и приложение — файл .apk из выпуска на GitHub."),
            L.T("Когда телефон попросит управление, нажмите здесь «Разрешить» и выберите, что ему можно."),
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var step = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            step.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            step.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var badge = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            var ring = new Ellipse { StrokeThickness = 1.5 };
            ring.SetResourceReference(Shape.StrokeProperty, i == 0 ? "Accent" : "LineStrong");
            badge.Children.Add(ring);
            var n = PhoneUi.Text((i + 1).ToString(), "Label");
            n.HorizontalAlignment = HorizontalAlignment.Center; n.VerticalAlignment = VerticalAlignment.Center;
            n.SetResourceReference(TextBlock.ForegroundProperty, i == 0 ? "Accent" : "Ink2");
            badge.Children.Add(n);
            step.Children.Add(badge);
            var t = Bits.Body(steps[i]);
            t.Margin = new Thickness(0, 2, 0, 0);
            Grid.SetColumn(t, 1);
            step.Children.Add(t);
            col.Children.Add(step);
        }
        var sw = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sw.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pageToggle.Margin = new Thickness(0, 2, 12, 0);
        pageToggle.Click += (_, _) => { if (pageToggle.IsChecked == true) PageWanted?.Invoke(); };
        sw.Children.Add(pageToggle);
        var swText = new StackPanel();
        swText.Children.Add(PhoneUi.Text(L.T("Телефон в домашней сети"), "RowTitle"));
        swText.Children.Add(PhoneUi.Text(L.T("Только частные сети, без VPN"), "Caption"));
        Grid.SetColumn(swText, 1);
        sw.Children.Add(swText);
        col.Children.Add(sw);
        var net = Bits.Caption(L.T("Телефон и компьютер — в одной домашней сети. Компьютер может быть подключён к роутеру кабелем, а телефон — по Wi-Fi."));
        net.Margin = new Thickness(0, 10, 0, 0);
        col.Children.Add(net);
        adminNote.Margin = new Thickness(0, 10, 0, 0);
        col.Children.Add(adminNote);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        return g;
    }

    /// <summary>Что делает «+» (новый телефон) при таком состоянии страницы для телефона.</summary>
    internal enum NewPhoneStep { Connect, OfferPage, NeedAdmin }

    /// <summary>
    /// «+» нажимается всегда: страница работает или запускается — вкладка «Подключение» (там код или причина); выключена —
    /// предложить включить «Телефон в домашней сети», а без прав администратора — сказать, почему не включить.
    /// </summary>
    internal static NewPhoneStep NewPhoneAction(PhoneServer.State s, bool admin) =>
        s != null && (s.Running || s.Enabled) ? NewPhoneStep.Connect : admin ? NewPhoneStep.OfferPage : NewPhoneStep.NeedAdmin;

    /// <summary>Подпись под «+», когда кода нет: без прав администратора «включить» не обещаем.</summary>
    internal static string AddHintText(NewPhoneStep step) => step switch
    {
        NewPhoneStep.Connect => L.T("вкладка «Подключение»"),
        NewPhoneStep.OfferPage => L.T("щелчок — включить"),
        _ => L.T("щелчок — подробнее"),
    };

    /// <summary>«+» на схеме и «Подключить телефон» во вкладке «Телефоны и права».</summary>
    public void NewPhone()
    {
        var step = NewPhoneAction(ServerSource(), admin);
        if (step != NewPhoneStep.Connect)
        {
            var owner = Window.GetWindow(this);
            string title = L.T("Новый телефон");
            if (step == NewPhoneStep.NeedAdmin)
            {
                string text = L.T("Чтобы подключить телефон, нужен «Телефон в домашней сети». Включить его можно, только когда Пульс ПК запущен с правами администратора: закройте программу и запустите её снова от имени администратора.");
                if (owner != null) MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Information);
                else MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                string text = L.T("Чтобы подключить телефон, включите «Телефон в домашней сети»: компьютер откроет страницу для телефона в домашней сети, и появится QR-код. Включить сейчас?");
                var answer = owner != null ? MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes)
                                           : MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
                if (answer == MessageBoxResult.Yes) PageWanted?.Invoke();
            }
        }
        WantConnect?.Invoke();
    }

    /// <summary>
    /// Мало места по высоте (вкладка «Раскладка» с редактором на весь остаток окна): схема и цифры прячутся, остаются
    /// заголовок, пилюля и полоса «управляет мышью». Высота, которую они занимали, — чтобы знать, когда вернуть.
    /// </summary>
    public bool Compact
    {
        get => compact;
        set { if (compact == value) return; compact = value; Apply(); }
    }

    /// <summary>Вкладка «Телефоны и права» показывает запрос сама — полосу в шапке прячем.</summary>
    public bool HidePending
    {
        get => hidePending;
        set { if (hidePending == value) return; hidePending = value; pendingBanner.Visibility = !hidePending && Remote.Pending().Count > 0 ? Visibility.Visible : Visibility.Collapsed; }
    }
    private bool hidePending;

    public double CompactSaves => (schemeCard.IsVisible ? schemeCard.ActualHeight + schemeCard.Margin.Top : 0) + (kpis.IsVisible ? kpis.ActualHeight + kpis.Margin.Top : 0);

    private bool off = true;

    private void Apply()
    {
        schemeCard.Visibility = kpis.Visibility = !off && !compact ? Visibility.Visible : Visibility.Collapsed;
        offCard.Visibility = off && !compact ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Перечитать всё (раз в 2 с, пока раздел на экране). extra — строка о нагрузке программы под заголовком.</summary>
    public void Refresh(PanelHost host, string extra)
    {
        var server = ServerSource();
        bool control = Remote.Enabled;
        var devices = Remote.Devices();
        var links = LinksSource() ?? Array.Empty<(string, bool, string, int)>();
        off = !server.Enabled && !control;
        int online = OnlineCount(devices, links);

        title.Text = off ? L.T("Телефон") : online > 0 ? L.F("Телефон: {0} на связи", online) : L.T("Телефон: никого на связи");
        var (kind, text) = Pill(server, off, links);
        pill.Kind = kind; pill.Text = text; pill.Visibility = Visibility.Visible;
        sub.Text = L.T("Панель из плиток на телефоне: показатели игры, кнопки, звук, OBS и управление компьютером.") + (string.IsNullOrEmpty(extra) ? "" : " " + extra);

        var who = ControllersSource() ?? Array.Empty<string>();
        banner.Visibility = who.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (who.Count > 0)
        {
            bannerText.Inlines.Clear();
            var bold = new Run(L.F("{0} управляет мышью", string.Join(", ", who))) { FontWeight = FontWeights.SemiBold };
            bold.SetResourceReference(TextElement.ForegroundProperty, "Warn");
            bannerText.Inlines.Add(bold);
            var since = ControlSinceSource();
            if (since != default) bannerText.Inlines.Add(new Run(" · " + L.F("тачпад открыт {0}", PhoneUi.Ago(since))));
        }

        var waiting = Remote.Pending();
        pendingBanner.Visibility = waiting.Count > 0 && !hidePending ? Visibility.Visible : Visibility.Collapsed;
        if (waiting.Count > 0)
            pendingText.Text = waiting.Count == 1 ? L.F("«{0}» просит управление", waiting[0].Name)
                : L.F("{0} просят управление", Fmt.Plural(waiting.Count, "телефон", "телефона", "телефонов"));

        admin = host.Admin;
        scheme.AddHint = AddHintText(NewPhoneAction(server, admin));
        Apply();
        if (off)
        {
            SetToggle(pageToggle, false);
            pageToggle.IsEnabled = host.Admin;
            adminNote.Visibility = host.Admin ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        // ── Схема
        var live = host.Live();
        string fps = live.Recording && live.Fps > 0 ? Math.Round(live.Fps).ToString("0", L.Culture) : "";
        scheme.Set(Build(devices, links, Address(server.Url), fps, DateTime.Now));
        string url = server.Running ? server.Url : "";
        if (url != shownUrl) { shownUrl = url; scheme.Qr = url.Length > 0 ? QrCode.Encode(url) : null; }

        // ── Цифры
        var onNames = devices.Where(d => links.Any(l => !l.Guest && l.Id == d.Id)).Select(d => d.Name).ToList();
        int guests = links.Count(l => l.Guest);
        kOnline.Num.Text = online.ToString(L.Culture);
        kOnline.Unit.Text = L.F("из {0}", devices.Count);
        kOnline.Sub.Text = onNames.Count > 0 ? string.Join(", ", onNames) + (guests > 0 ? " · " + L.F("гости: {0}", guests) : "")
            : devices.Count > 0 ? L.T("телефоны не на связи") : L.T("телефонов пока нет");

        var lat = links.Where(l => !l.Guest && l.Ms >= 0).GroupBy(l => l.Via == "cable" ? "cable" : "wifi")
            .Select(gr => (Via: gr.Key, Ms: gr.Min(x => x.Ms))).OrderBy(x => x.Via == "cable" ? 1 : 0).ToList();
        if (lat.Count > 0)
        {
            kLatency.Num.Text = lat.Min(x => x.Ms).ToString(L.Culture);
            kLatency.Unit.Text = L.T("мс");
            kLatency.Sub.Text = string.Join(" · ", lat.Select(x => (x.Via == "cable" ? L.T("кабель") : "Wi-Fi") + " " + L.F("{0:0} мс", x.Ms)));
        }
        else
        {
            kLatency.Num.Text = "—"; kLatency.Unit.Text = "";
            kLatency.Sub.Text = online > 0 ? L.T("замер раз в 5 с, пока раздел открыт") : L.T("нет телефонов на связи");
        }

        var day = Remote.Today();
        kPresses.Num.Text = day.Presses.ToString(L.Culture);
        kPresses.Unit.Text = "";
        kPresses.Sub.Text = day.Top.Length > 0 ? L.F("чаще всего {0}", day.Top) : L.T("пока ни одного");

        kControl.Text = control ? L.T("включено") : L.T("выключено");
        kControl.SetResourceReference(TextBlock.ForegroundProperty, control ? "Ink1" : "Ink3");
        SetToggle(controlToggle, control);
    }

    private static (PkKind, string) Pill(PhoneServer.State s, bool off, IReadOnlyList<(string Id, bool Guest, string Via, int Ms)> links)
    {
        if (off) return (PkKind.Neutral, L.T("выключено"));
        if (s.Enabled && !s.Running) return s.Problem.Length > 0 ? (PkKind.Bad, L.T("не запустилась")) : (PkKind.Warn, L.T("запускается…"));
        if (!s.Running) return (PkKind.Warn, L.T("страница для телефона выключена"));
        bool cable = links.Any(l => l.Via == "cable") || (!PanelHarness.Rendering && AdbBridge.Snapshot().State == AdbBridge.Cable.Working);
        return (PkKind.Good, cable ? L.T("Wi-Fi и кабель работают") : L.T("Wi-Fi работает"));
    }

    /// <summary>«192.168.1.9:8765» из адреса страницы (ключ в пути не показывается).</summary>
    internal static string Address(string url) =>
        Uri.TryCreate(url ?? "", UriKind.Absolute, out var u) ? u.Host + ":" + u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    private static void SetToggle(CheckBox c, bool on)
    {
        c.Tag = on;     // нужное состояние: отложенное включение читает его заново
        if (c.IsChecked == on) return;
        if (on && VisualTreeHelper.GetChildrenCount(c) == 0)
            c.Dispatcher.BeginInvoke(() => { bool want = c.Tag is true; if (c.IsChecked != want) c.IsChecked = want; }, System.Windows.Threading.DispatcherPriority.Loaded);
        else c.IsChecked = on;
    }

    // ================================================================== данные схемы (чистые функции)

    /// <summary>Сколько телефонов (не гостей) на связи: у телефона может быть несколько соединений — считается один раз.</summary>
    public static int OnlineCount(IReadOnlyList<RemoteDevice> devices, IReadOnlyList<(string Id, bool Guest, string Via, int Ms)> links) =>
        devices.Count(d => links.Any(l => !l.Guest && l.Id == d.Id));

    private static readonly (PanelRight Right, string Name)[] ShortRights =
    {
        (PanelRight.Buttons, "кнопки"), (PanelRight.Sound, "звук"), (PanelRight.Media, "медиа"), (PanelRight.Obs, "OBS"),
        (PanelRight.Input, "тачпад"), (PanelRight.Tasks, "диспетчер"), (PanelRight.Files, "файлы"), (PanelRight.Clipboard, "буфер"),
    };

    /// <summary>
    /// Что нарисовать на схеме: до 4 телефонов — сначала на связи (в порядке списка), потом недавние (по «был на связи»);
    /// остальные — MoreCount. Соединения одного телефона (Wi-Fi и кабель) — одна запись с несколькими Links, по каналу одна
    /// линия (несколько вкладок по одному каналу — меньшая задержка). Гости (соединения без ключа) — только числом.
    /// </summary>
    public static SchemeData Build(IReadOnlyList<RemoteDevice> devices, IReadOnlyList<(string Id, bool Guest, string Via, int Ms)> links,
        string pcAddress, string pcFps, DateTime now)
    {
        devices ??= Array.Empty<RemoteDevice>();
        links ??= Array.Empty<(string, bool, string, int)>();
        var byId = links.Where(l => !l.Guest && !string.IsNullOrEmpty(l.Id)).GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.ToList());
        var ordered = devices.Where(d => byId.ContainsKey(d.Id))
            .Concat(devices.Where(d => !byId.ContainsKey(d.Id)).OrderByDescending(d => d.LastSeen)).ToList();
        var phones = new List<SchemePhone>();
        foreach (var d in ordered.Take(4))
        {
            bool online = byId.TryGetValue(d.Id, out var own);
            var lk = online
                ? own.GroupBy(l => l.Via).OrderBy(g => ViaOrder(g.Key))
                    .Select(g => (Via: g.Key, Ms: g.Any(x => x.Ms >= 0) ? (int?)g.Where(x => x.Ms >= 0).Min(x => x.Ms) : null)).ToList()
                : new List<(string Via, int? Ms)>();
            bool secure = lk.Any(l => l.Via is "tls" or "cable");
            var rights = ShortRights.Where(r => (PanelRights.Of(d) & r.Right) == r.Right)
                .Select(r => (L.T(r.Name), PanelRights.Allowed(d, r.Right, secure))).ToList();
            phones.Add(new SchemePhone(d.Id, d.Name, online, lk, Channel(d, lk), rights, online ? "" : Seen(d.LastSeen, now)));
        }
        return new SchemeData(pcAddress ?? "", pcFps ?? "", phones, Math.Max(0, ordered.Count - 4), links.Count(l => l.Guest));
    }

    private static int ViaOrder(string via) => via switch { "wifi" => 0, "tls" => 1, "cable" => 2, _ => 3 };

    /// <summary>
    /// «браузер · без шифрования», «приложение · кабель · защищено»; по Wi-Fi и кабелю сразу — «приложение · защищено»
    /// (какие каналы — видно по линиям схемы).
    /// </summary>
    private static string Channel(RemoteDevice d, List<(string Via, int? Ms)> links)
    {
        string kind = PhoneUi.Kind(d.Kind);
        if (links.Count == 0) return kind;
        bool cable = links.Any(l => l.Via == "cable"), air = links.Any(l => l.Via != "cable");
        bool secure = links.Any(l => l.Via is "tls" or "cable");
        var parts = new List<string> { kind };
        if (cable && !air) parts.Add(L.T("кабель"));
        parts.Add(secure ? L.T("защищено") : L.T("без шифрования"));
        return string.Join(" · ", parts);
    }

    private static string Seen(DateTime at, DateTime now) => at == default ? PhoneUi.Ago(at, now) : L.F("был {0}", PhoneUi.Ago(at, now));

    /// <summary>
    /// Проверка (--feature-test PhoneHeader): 7 телефонов — на схеме 4, MoreCount 3, на связи первыми; телефон по Wi-Fi и кабелю —
    /// одна запись с двумя Links, на связи считается один раз; гости — в Guests; задержка по каналу; права метками;
    /// задержка нужна, только пока раздел виден и окно не свёрнуто. Чистые функции, ничего не читается и не пишется.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        try
        {
            var now = new DateTime(2026, 12, 1, 20, 0, 0);
            RemoteDevice D(string id, string name, double hoursAgo, PanelRight rights = PanelRight.None, string kind = "browser", bool exposed = false) =>
                new() { Id = id, Name = name, Kind = kind, LastSeen = now.AddHours(-hoursAgo), Rights = (int)rights, Exposed = exposed };
            var devices = new List<RemoteDevice>
            {
                D("a", "Старый", 300), D("b", "Планшет", 2), D("c", "iPhone", 0.01, PanelRight.Buttons | PanelRight.Input), D("d", "Вчерашний", 20),
                D("e", "Pixel 7", 0.01, PanelRight.Buttons | PanelRight.Sound | PanelRight.Input, "android"), D("f", "Давний", 100), D("g", "Третий", 0.01),
            };
            var links = new List<(string Id, bool Guest, string Via, int Ms)>
            {
                ("c", false, "wifi", 12), ("e", false, "wifi", 14), ("e", false, "cable", 3), ("g", false, "tls", -1),
                ("", true, "wifi", 30), ("", true, "wifi", -1),
            };
            var s = Build(devices, links, "192.168.1.9:8765", "144", now);
            Check("7 телефонов — на схеме 4", s.Phones.Count == 4, s.Phones.Count.ToString());
            Check("остальные — MoreCount 3", s.MoreCount == 3, s.MoreCount.ToString());
            Check("на связи идут первыми (в порядке списка)", s.Phones.Take(3).Select(p => p.Id).SequenceEqual(new[] { "c", "e", "g" }) && s.Phones.Take(3).All(p => p.Online),
                string.Join(",", s.Phones.Select(p => p.Id + (p.Online ? "+" : "-"))));
            Check("за ними — самый недавний не на связи", s.Phones[3].Id == "b" && !s.Phones[3].Online && s.Phones[3].Links.Count == 0, s.Phones[3].Id);
            var pixel = s.Phones.Single(p => p.Id == "e");
            Check("Wi-Fi и кабель — одна запись с двумя линиями (Wi-Fi первой)", pixel.Links.Count == 2 && pixel.Links[0].Via == "wifi" && pixel.Links[1].Via == "cable",
                string.Join(",", pixel.Links));
            Check("у каждой линии своя задержка", pixel.Links[0].Ms == 14 && pixel.Links[1].Ms == 3);
            Check("нет замера — Ms null", s.Phones.Single(p => p.Id == "g").Links.Single().Ms == null);
            Check("на связи считается один раз (3, не 4)", OnlineCount(devices, links) == 3, OnlineCount(devices, links).ToString());
            Check("гости — в Guests", s.Guests == 2, s.Guests.ToString());
            Check("гости не попадают в телефоны", s.Phones.All(p => p.Id.Length > 0));
            Check("адрес и FPS компьютера — как переданы", s.PcAddress == "192.168.1.9:8765" && s.PcFps == "144");
            Check("канал: браузер по Wi-Fi — без шифрования", s.Phones[0].Channel == L.T("браузер") + " · " + L.T("без шифрования"), s.Phones[0].Channel);
            Check("канал: Wi-Fi и кабель — «приложение · защищено»", pixel.Channel == L.T("приложение") + " · " + L.T("защищено"), pixel.Channel);
            var cableOnly = Build(new[] { D("k", "Кабельный", 0, kind: "android") }, new List<(string, bool, string, int)> { ("k", false, "cable", 2) }, "", "", now);
            Check("канал: только кабель — «приложение · кабель · защищено»", cableOnly.Phones[0].Channel == L.T("приложение") + " · " + L.T("кабель") + " · " + L.T("защищено"), cableOnly.Phones[0].Channel);
            var iphone = s.Phones[0];
            Check("тачпад по Wi-Fi без шифрования — охра (не действует)", iphone.Rights.Count == 2 && iphone.Rights[0].On && !iphone.Rights[1].On,
                string.Join(",", iphone.Rights));
            Check("тачпад по кабелю с чистым ключом — действует", pixel.Rights.Count == 3 && pixel.Rights.All(r => r.On), string.Join(",", pixel.Rights));
            Check("не на связи — «был …», на связи — пусто", s.Phones[3].LastSeen.Length > 0 && iphone.LastSeen.Length == 0, s.Phones[3].LastSeen);
            var two = Build(devices.Take(2).ToList(), Array.Empty<(string, bool, string, int)>(), "", "", now);
            Check("2 телефона не на связи — оба, недавний первым, MoreCount 0", two.Phones.Count == 2 && two.Phones[0].Id == "b" && two.MoreCount == 0 && two.Guests == 0);
            var empty = Build(Array.Empty<RemoteDevice>(), new List<(string, bool, string, int)> { ("", true, "wifi", 5) }, "", "", now);
            Check("телефонов нет, гость есть — пустой список и Guests 1", empty.Phones.Count == 0 && empty.Guests == 1 && empty.MoreCount == 0);
            Check("соединение неизвестного телефона не считается", OnlineCount(devices, new List<(string, bool, string, int)> { ("zzz", false, "wifi", 1) }) == 0);
            Check("подпись линии: «Wi-Fi · 12 мс», кабель, без замера", PhoneScheme.LinkText("wifi", 12) == "Wi-Fi · " + L.F("{0:0} мс", 12)
                && PhoneScheme.LinkText("cable", null) == L.T("кабель") && PhoneScheme.LinkText("tls", 7).StartsWith("Wi-Fi"));
            Check("адрес без ключа", Address("http://192.168.1.9:8765/abcdef123456/") == "192.168.1.9:8765" && Address("") == "");
            Check("задержка нужна: раздел виден, окно не свёрнуто", PhoneSuitePanel.PingWanted(true, true, false));
            Check("задержка не нужна: окно свёрнуто", !PhoneSuitePanel.PingWanted(true, true, true));
            Check("задержка не нужна: раздел скрыт или окно в трее", !PhoneSuitePanel.PingWanted(true, false, false));
            Check("задержка не нужна: раздел не подключён", !PhoneSuitePanel.PingWanted(false, true, false));

            // «+» (новый телефон) нажимается всегда (п. 29 списка 1.6.1).
            var offS = new PhoneServer.State();
            Check("«+»: страница выключена — предложить включить", NewPhoneAction(offS, true) == NewPhoneStep.OfferPage);
            Check("«+»: страница выключена, нет прав администратора — сказать почему", NewPhoneAction(offS, false) == NewPhoneStep.NeedAdmin);
            Check("«+»: страница работает или запускается — вкладка «Подключение»",
                NewPhoneAction(new PhoneServer.State { Enabled = true, Running = true }, false) == NewPhoneStep.Connect && NewPhoneAction(new PhoneServer.State { Enabled = true }, true) == NewPhoneStep.Connect);

            Check("«+»: без прав администратора подпись не обещает «включить»",
                AddHintText(NewPhoneStep.NeedAdmin) != AddHintText(NewPhoneStep.OfferPage) && AddHintText(NewPhoneStep.NeedAdmin).Length > 0);

            // Кабель USB: подсказка по текущему шагу, про страницу — отдельной строкой (п. 32).
            AdbBridge.Status Cab(AdbBridge.Cable st, string dev = "", string why = "") => new() { Enabled = true, State = st, Device = dev, Problem = why, Adb = "adb.exe" };
            Check("кабель: ждёт «Разрешить» — шаг 3 текущий", PhoneConnectView.CableSteps(AdbBridge.Cable.Unauthorized, true, true, true) == (2, 2));
            string unauth = PhoneConnectView.CableHint(Cab(AdbBridge.Cable.Unauthorized, "Pixel 7"), true);
            Check("кабель: ждёт «Разрешить» — подсказка про окно на телефоне и переподключение",
                unauth == L.T("На телефоне нажмите «Разрешить» в окне «Разрешить отладку по USB?» (нет окна — переподключите кабель)."), unauth);
            Check("кабель: страница выключена — шаг «телефон найден» не подсвечен, подсказка шага пуста",
                PhoneConnectView.CableSteps(AdbBridge.Cable.NotConnected, true, false, true) == (1, -1) && PhoneConnectView.CableHint(Cab(AdbBridge.Cable.NotConnected), false) == "");
            Check("кабель: страница работает, телефона нет — текущий шаг «телефон найден»", PhoneConnectView.CableSteps(AdbBridge.Cable.NotConnected, true, true, true) == (1, 1)
                && PhoneConnectView.CableHint(Cab(AdbBridge.Cable.NotConnected), true) == L.T("Подключите телефон кабелем. На телефоне должна быть включена «Отладка по USB» — как включить, ниже."));
            Check("кабель выключен — шагов нет", PhoneConnectView.CableSteps(AdbBridge.Cable.Off, false, true, true) == (0, -1));
            var srvOff = PhoneConnectView.CableServerHint(true, new PhoneServer.State(), true);
            Check("кабель: страница выключена — отдельная строка с «Включить»", srvOff.Text.Length > 0 && srvOff.Button);
            Check("кабель: без прав администратора — строка без кнопки", PhoneConnectView.CableServerHint(true, new PhoneServer.State(), false) is { Button: false, Text.Length: > 0 });
            Check("кабель: страница работает или кабель выключен — строки нет",
                PhoneConnectView.CableServerHint(true, new PhoneServer.State { Enabled = true, Running = true }, true).Text == "" && PhoneConnectView.CableServerHint(false, new PhoneServer.State(), true).Text == "");
            Check("кабель: страница не запустилась — без кнопки, причина в «Wi-Fi · браузер»",
                PhoneConnectView.CableServerHint(true, new PhoneServer.State { Enabled = true, Problem = "x" }, true) is { Button: false } nr && nr.Text.Contains("Wi-Fi"));
            Check("как подключить: iPhone — браузер, Android — .apk с GitHub, одна сеть",
                PhoneConnectView.HowToText.Contains("iPhone") && PhoneConnectView.HowToText.Contains(".apk") && PhoneConnectView.HowToText.Contains("GitHub") && PhoneConnectView.HowToText.Contains("Wi-Fi"));
            Check("брандмауэр: почему безопасно — домашняя сеть, только программа, «Разрешить», шифрование",
                PhoneServer.FirewallSafe.Length > 0 && PhoneServer.FirewallSafe.Contains("Android"));
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
