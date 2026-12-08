using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Вкладка «Подключение»: три способа карточками одной высоты — «Wi-Fi · браузер» (переключатель, QR, адрес, «Скопировать»,
/// «Профиль для iPhone…», «Новый ключ», раскрываемое «Не открывается на телефоне?»), «Приложение Android» (QR, отпечаток
/// сертификата для сверки) и «Кабель USB» (переключатель и шаги с галочками по состояниям AdbBridge). Ниже 2×2: файлы,
/// OBS, погода (город) и ночной режим панели.
/// </summary>
public sealed class PhoneConnectView : StackPanel
{
    private readonly CheckBox pageSwitch = ConnectKit.Toggle(L.T("Телефон в домашней сети"));
    private readonly CheckBox controlSwitch = ConnectKit.Toggle(L.T("Управление с телефона"));
    private readonly CheckBox cableSwitch = ConnectKit.Toggle(L.T("Подключать по кабелю"));
    private readonly TextBlock wifiTitle = PhoneUi.Strong("", 15);
    private readonly TextBlock wifiCaption = PhoneUi.Text("", "Caption");
    private readonly Chip wifiChip = new() { Text = "частная сеть, без VPN", Kind = PkKind.Good, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly QrView qr = new();
    private ConnectKit.QrRow wifiRow;
    private readonly QrView appQr = new();
    private ConnectKit.QrRow appRow;
    private readonly TextBox address = new() { IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
    private readonly Button copyBtn = PhoneUi.Button(L.T("Скопировать"), "Link");
    private readonly Button keyBtn = PhoneUi.Button(L.T("Новый ключ"));
    private readonly Button iphoneBtn = PhoneUi.Button(L.T("Профиль для iPhone…"));
    private readonly StackPanel addressBlock = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock result = PhoneUi.Text("", "Caption");
    private readonly TextBlock trouble = PhoneUi.Text("", "Body");
    private readonly ConnectKit.Fold troubleFold = new(L.T("Не открывается на телефоне?"));
    private readonly TextBlock adminNote = PhoneUi.Text(L.T("Включать и выключать страницу и менять ключ можно, только когда Пульс ПК запущен с правами администратора."), "Caption");
    private readonly Chip appChip = new() { Text = "шифрование", Kind = PkKind.Good, Visibility = Visibility.Collapsed };
    private readonly TextBlock appHint = PhoneUi.Text("", "Caption");
    private readonly TextBlock fingerprint = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel appBlock = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock appCap = PhoneUi.Text(L.T("в коде — отпечаток компьютера"), "Caption");
    private readonly TextBlock fpCap = PhoneUi.Text(L.T("Отпечаток — сверьте на телефоне:"), "Caption");
    private readonly TextBlock encNote = PhoneUi.Text("", "Caption");
    private readonly TextBlock typeHint = PhoneUi.Text(L.T("Наберите адрес в браузере телефона целиком:"), "Caption");
    private string stepsKey = "";
    private readonly TextBlock appWait =PhoneUi.Text(L.T("Код появится, когда включена страница для телефона."), "Caption");
    private readonly StackPanel cableSteps = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock cableState = PhoneUi.Text("", "Caption");
    private readonly TextBlock cableNote = PhoneUi.Text("", "Caption");
    private readonly Grid cableServerRow = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock cableServerText = PhoneUi.Text("", "Caption");
    private readonly Button cableServerBtn = PhoneUi.Button(L.T("Включить"));
    private readonly Button probeBtn = PhoneUi.Button(L.T("Проверить связь с телефоном"));
    private readonly TextBlock probeText = PhoneUi.Text("", "Body");
    /// <summary>Когда нажали «Проверить связь с телефоном» (default — проверки нет).</summary>
    private DateTime probeSince;
    private readonly QrView releaseQr = new();
    private readonly PhoneFilesCard files = new();
    private readonly ObsCard obs = new();
    private readonly PhoneExtrasCard extras = new();
    private readonly WeightedRow top = new() { Gap = 12, Columns = 3 };
    private readonly WeightedRow bottom = new() { Gap = 12, Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
    private bool cableBusy;
    private PanelHost host;
    private string shownUrl = "", shownTls = "", note = "";
    private bool switching;

    /// <summary>«Файлы и телефон»: раздел отдаёт сюда файлы, перетащенные на него.</summary>
    public PhoneFilesCard Files => files;

    public PhoneConnectView()
    {
        Children.Add(HowTo());
        top.Children.Add(WifiCard());
        top.Children.Add(AndroidCard());
        top.Children.Add(CableCard());
        Children.Add(top);
        bottom.Children.Add(files);
        bottom.Children.Add(obs);
        bottom.Children.Add(extras.Weather);
        bottom.Children.Add(extras.Night);
        Children.Add(bottom);
        SizeChanged += (_, e) => { if (e.WidthChanged) Relayout(); };
        Relayout();
    }

    /// <summary>Три способа — в ряд, если места хватает; иначе по одному в строку. Файлы, OBS, погода, ночь — по два.</summary>
    private void Relayout()
    {
        double w = ActualWidth > 0 ? ActualWidth : 1000;
        top.Columns = w >= 700 ? 3 : 1;
        bottom.Columns = w >= 640 ? 2 : 1;
    }

    // ================================================================== карточки
    /// <summary>Как подключить телефон — одна строка над карточками (iPhone — браузер, Android — и приложение, одна сеть).</summary>
    /// iPhone — отдельной строкой (бот 07.12, LkGood: искал «сайт для подключения айфона»): ни сайта, ни приложения нет, адрес даёт сам компьютер.
    internal static string IphoneText => L.T("ставить ничего не нужно и сайт искать не надо: наведите камеру на QR-код в карточке «Wi-Fi · браузер» — панель откроется в Safari. Адрес панели даёт сам компьютер.");
    internal static string AndroidText => L.T("так же камерой на код или приложение: файл .apk из выпуска на GitHub (в Play Маркете его нет), см. «Где взять приложение».");
    internal static string NetText => L.T("Телефон и компьютер — в одной домашней сети (Wi-Fi); компьютер может быть подключён кабелем.");
    internal static string HowToText => "iPhone: " + IphoneText + " Android: " + AndroidText + " " + NetText;

    private static TextBlock HowTo()
    {
        var t = PhoneUi.Text("", "Body");
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 0, 0, 12);
        t.Inlines.Add(new Run(L.T("Как подключить телефон")) { FontWeight = FontWeights.SemiBold });
        t.Inlines.Add(new LineBreak());
        t.Inlines.Add(new Run("iPhone: ") { FontWeight = FontWeights.SemiBold });
        t.Inlines.Add(new Run(IphoneText));
        t.Inlines.Add(new LineBreak());
        t.Inlines.Add(new Run("Android: ") { FontWeight = FontWeights.SemiBold });
        t.Inlines.Add(new Run(AndroidText));
        t.Inlines.Add(new LineBreak());
        t.Inlines.Add(new Run(NetText));
        return t;
    }

    private Border WifiCard()
    {
        var col = new StackPanel();
        col.Children.Add(ConnectKit.Head(L.T("Wi-Fi · браузер"), pageSwitch));

        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        side.Children.Add(wifiTitle);
        wifiCaption.TextWrapping = TextWrapping.Wrap;
        wifiCaption.Margin = new Thickness(0, 2, 0, 0);
        side.Children.Add(wifiCaption);
        side.Children.Add(wifiChip);
        wifiRow = new ConnectKit.QrRow(qr, side) { Margin = new Thickness(0, 12, 0, 0) };
        col.Children.Add(wifiRow);

        // Адрес в рамке (переносится целиком); ниже — «Скопировать», профиль для iPhone и новый ключ.
        address.SetResourceReference(Control.FontFamilyProperty, "Mono");
        address.FontSize = 12.5;
        address.SetResourceReference(Control.ForegroundProperty, "Ink1");
        System.Windows.Automation.AutomationProperties.SetName(address, L.T("Адрес для телефона"));
        var box = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 5, 8, 5) };
        box.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        box.SetResourceReference(Border.BackgroundProperty, "Base");
        address.TextWrapping = TextWrapping.Wrap;
        box.Child = address;
        typeHint.TextWrapping = TextWrapping.Wrap;
        typeHint.Margin = new Thickness(0, 0, 0, 6);
        addressBlock.Children.Add(typeHint);
        addressBlock.Children.Add(box);
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        copyBtn.Click += (_, _) => Copy();
        copyBtn.Margin = new Thickness(0, 0, 8, 6);
        copyBtn.SetResourceReference(StyleProperty, "Outline");
        buttons.Children.Add(copyBtn);
        iphoneBtn.Margin = new Thickness(0, 0, 8, 6);
        iphoneBtn.Click += (_, _) => Iphone();
        iphoneBtn.ToolTip = L.T("Значок панели на экране «Домой» iPhone: профиль сохраняется на рабочий стол.");
        keyBtn.Margin = new Thickness(0, 0, 0, 6);
        keyBtn.Click += (_, _) => NewKey();
        keyBtn.ToolTip = L.T("Прежний адрес и QR-код перестанут открываться: телефоны откроют новый.");
        buttons.Children.Add(iphoneBtn);
        buttons.Children.Add(keyBtn);
        addressBlock.Children.Add(buttons);
        col.Children.Add(addressBlock);

        result.TextWrapping = TextWrapping.Wrap;
        result.Margin = new Thickness(0, 6, 0, 0);
        col.Children.Add(result);
        adminNote.TextWrapping = TextWrapping.Wrap;
        adminNote.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(adminNote);

        // «Управление с телефона» — переключатель с подписью.
        col.Children.Add(PhoneUi.Hairline(new Thickness(0, 12, 0, 0)));
        col.Children.Add(ConnectKit.SwitchRow(L.T("Управление с телефона"), L.T("Кнопки, звук и остальное — по правам каждого телефона"), controlSwitch));
        pageSwitch.Click += (_, _) => SwitchPage(pageSwitch.IsChecked == true);
        controlSwitch.Click += (_, _) => SwitchControl(controlSwitch.IsChecked == true);

        // «Не открывается на телефоне?» — то, что программа видит сама (брандмауэр, VPN, изоляция клиентов).
        col.Children.Add(PhoneUi.Hairline(new Thickness(0)));
        trouble.TextWrapping = TextWrapping.Wrap;
        troubleFold.Body.Children.Add(trouble);
        // «Проверить связь с телефоном»: программа ждёт телефон минуту и говорит, что дошло до компьютера (PhoneServer.Reach).
        probeBtn.Margin = new Thickness(0, 10, 0, 0);
        probeBtn.HorizontalAlignment = HorizontalAlignment.Left;
        probeBtn.ToolTip = L.T("Откройте адрес на телефоне после нажатия: программа увидит, дошёл ли телефон до компьютера, и скажет, что мешает.");
        probeBtn.Click += (_, _) =>
        {
            probeSince = DateTime.Now;
            troubleFold.Open = true;
            PhoneServer.CheckFirewall();
            Refresh();
        };
        troubleFold.Body.Children.Add(probeBtn);
        probeText.TextWrapping = TextWrapping.Wrap;
        probeText.Margin = new Thickness(0, 8, 0, 0);
        probeText.Visibility = Visibility.Collapsed;
        troubleFold.Body.Children.Add(probeText);
        col.Children.Add(troubleFold);
        return ConnectKit.Card(col);
    }

    private Border AndroidCard()
    {
        var col = new StackPanel();
        col.Children.Add(ConnectKit.Head(L.T("Приложение Android"), appChip));

        // Код для приложения: тот же адрес пульта со схемой pulsepc:// — камера телефона откроет его сразу в приложении.
        var side = new StackPanel();
        side.Children.Add(PhoneUi.Strong(L.T("Для приложения"), 15));
        appCap.TextWrapping = TextWrapping.Wrap;
        appCap.Margin = new Thickness(0, 2, 0, 0);
        side.Children.Add(appCap);
        appRow = new ConnectKit.QrRow(appQr, side) { Margin = new Thickness(0, 12, 0, 0) };
        appBlock.Children.Add(appRow);

        fpCap.Margin = new Thickness(0, 14, 0, 0);
        appBlock.Children.Add(fpCap);
        fingerprint.SetResourceReference(TextBlock.FontFamilyProperty, "Mono");
        fingerprint.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        appBlock.Children.Add(fingerprint);
        encNote.TextWrapping = TextWrapping.Wrap;
        encNote.Margin = new Thickness(0, 8, 0, 0);
        appBlock.Children.Add(encNote);
        col.Children.Add(appBlock);

        appWait.TextWrapping = TextWrapping.Wrap;
        appWait.Margin = new Thickness(0, 12, 0, 0);
        col.Children.Add(appWait);

        // Ссылки на APK у программы нет — остаётся прежняя подсказка про приложение.
        appHint.Text = L.T("Если на телефоне стоит приложение «Пульт Пульс ПК», этот код откроет пульт сразу в нём. В приложении есть и кнопка «Включить компьютер» — когда он выключен или спит.");
        appHint.TextWrapping = TextWrapping.Wrap;
        appHint.Margin = new Thickness(0, 14, 0, 0);
        col.Children.Add(appHint);

        // «Где взять приложение»: в Play Маркете его нет — файл .apk в выпуске на GitHub; код ведёт на страницу выпуска.
        col.Children.Add(PhoneUi.Hairline(new Thickness(0, 12, 0, 0)));
        var get = new ConnectKit.Fold(L.T("Где взять приложение"));
        var getSide = new StackPanel();
        var getText = PhoneUi.Text(L.T("В Play Маркете его нет. Наведите камеру телефона на этот код — откроется выпуск Пульс ПК на GitHub. Скачайте файл .apk и установите его (Android спросит разрешение на установку из браузера). Нужен Android 8 или новее."), "Caption");
        getText.TextWrapping = TextWrapping.Wrap;
        getSide.Children.Add(getText);
        var openRelease = PhoneUi.Button(L.T("Открыть на компьютере"));
        openRelease.Margin = new Thickness(0, 8, 0, 0);
        openRelease.HorizontalAlignment = HorizontalAlignment.Left;
        openRelease.Click += (_, _) =>
        {
            try { GameLibrary.OpenAsUser(Portable.ReleasesUrl); }
            catch (Exception ex) { Log.Error("телефон: открыть страницу выпуска", new Exception(ex.GetType().Name)); }
        };
        getSide.Children.Add(openRelease);
        releaseQr.Matrix = QrCode.Encode(Portable.ReleasesUrl);
        var releaseRow = new ConnectKit.QrRow(releaseQr, getSide);
        releaseRow.Frame.Visibility = releaseQr.Matrix != null ? Visibility.Visible : Visibility.Collapsed;
        get.Body.Children.Add(releaseRow);
        col.Children.Add(get);
        return ConnectKit.Card(col);
    }

    private Border CableCard()
    {
        var col = new StackPanel();
        col.Children.Add(ConnectKit.Head(L.T("Кабель USB"), cableSwitch));
        var intro = PhoneUi.Text(L.T("Только Android-приложение. Кабель надёжнее Wi-Fi и нужен для тачпада, файлов и буфера, если приложение ещё не получило ключ шифрования."), "Caption");
        intro.TextWrapping = TextWrapping.Wrap;
        intro.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(intro);
        cableSwitch.Click += (_, _) => CableClick();
        col.Children.Add(cableSteps);
        cableState.TextWrapping = TextWrapping.Wrap;
        cableState.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(cableState);
        // «Телефон в домашней сети» выключен — отдельной строкой, с кнопкой «Включить» (кабель ведёт к той же странице).
        cableServerRow.ColumnDefinitions.Add(new ColumnDefinition());
        cableServerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cableServerText.TextWrapping = TextWrapping.Wrap;
        cableServerText.VerticalAlignment = VerticalAlignment.Center;
        cableServerText.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        cableServerRow.Children.Add(cableServerText);
        cableServerBtn.Margin = new Thickness(10, 0, 0, 0);
        cableServerBtn.VerticalAlignment = VerticalAlignment.Center;
        cableServerBtn.Click += (_, _) => SwitchPage(true);
        System.Windows.Automation.AutomationProperties.SetName(cableServerBtn, L.T("Включить «Телефон в домашней сети»"));
        Grid.SetColumn(cableServerBtn, 1);
        cableServerRow.Children.Add(cableServerBtn);
        col.Children.Add(cableServerRow);
        cableNote.TextWrapping = TextWrapping.Wrap;
        cableNote.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(cableNote);

        // Инструкция «Отладка по USB»: один раз на телефоне.
        col.Children.Add(PhoneUi.Hairline(new Thickness(0, 12, 0, 0)));
        var fold = new ConnectKit.Fold(L.T("Как включить отладку по USB"));
        var steps = PhoneUi.Text(L.T("Один раз на телефоне: «Настройки» → «О телефоне», 7 раз нажать «Номер сборки» — появится раздел «Для разработчиков». В нём включить «Отладка по USB». Подключить кабель и на вопрос «Разрешить отладку по USB?» ответить «Разрешить» (лучше с галочкой «Всегда разрешать с этого компьютера»)."), "Caption");
        steps.TextWrapping = TextWrapping.Wrap;
        fold.Body.Children.Add(steps);
        col.Children.Add(fold);
        return ConnectKit.Card(col);
    }

    // ================================================================== показ
    public void Attach(PanelHost host)
    {
        this.host = host;
        pageSwitch.IsEnabled = keyBtn.IsEnabled = host.Admin;
        adminNote.Visibility = host.Admin ? Visibility.Collapsed : Visibility.Visible;
        files.Attach(host);
    }

    public void Shown()
    {
        note = "";
        obs.Refresh();
        extras.Refresh();
        files.Refresh();
    }

    public void Refresh()
    {
        if (host == null) return;
        var s = PhoneServer.Snapshot();
        if (!switching) SetToggle(pageSwitch, s.Enabled);
        SetToggle(controlSwitch, Remote.Enabled);

        wifiTitle.Text = !s.Enabled ? L.T("Выключено")
            : !s.Running ? (s.Problem.Length > 0 ? L.T("Не запустилась") : L.T("Запускается…"))
            : L.T("Работает");
        wifiCaption.Text = !s.Enabled ? L.T("Только частные сети, без VPN")
            : !s.Running ? (s.Problem.Length > 0 ? L.T("Не запустилась — причина ниже") : "")
            : s.Devices > 0 ? L.F("На связи: {0}", Fmt.Plural(s.Devices, "устройство", "устройства", "устройств"))
            : L.T("камера телефона → код, или адрес в браузере");
        wifiCaption.Visibility = wifiCaption.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        wifiChip.Visibility = s.Running ? Visibility.Visible : Visibility.Collapsed;

        string res = s.Enabled && !s.Running && s.Problem.Length > 0 ? s.Problem
            : note.Length == 0 && s.Running && s.KeyRenewed
                ? L.T("Ключ в адресе стал длиннее (12 знаков вместо 6) — так его не подобрать перебором. Старый QR-код и значок на телефоне больше не открываются: наведите камеру на новый код. Профиль для iPhone тоже нужно сохранить и поставить заново.")
                : note;
        result.Text = res;
        result.SetResourceReference(TextBlock.ForegroundProperty, res == note ? "Ink3" : "Warn");
        result.Visibility = res.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        ShowTrouble(s);
        ShowCable(s);

        // Отпечаток — для сверки глазами: приложение показывает его же, когда впервые подключается кабелем без QR-кода.
        bool tls = s.TlsPort > 0 && s.Running;
        appChip.Visibility = tls ? Visibility.Visible : Visibility.Collapsed;
        fingerprint.Text = tls ? PanelTls.Short(s.Fingerprint) : "";
        fingerprint.Visibility = fpCap.Visibility = appCap.Visibility = encNote.Visibility = tls ? Visibility.Visible : Visibility.Collapsed;
        encNote.Text = L.T("Приложение соединяется с компьютером только с шифрованием — и по Wi-Fi, и по кабелю.");
        addressBlock.Visibility = s.Running ? Visibility.Visible : Visibility.Collapsed;
        if (!s.Running)
        {
            shownUrl = "";
            wifiRow.Frame.Visibility = appBlock.Visibility = Visibility.Collapsed;
            appWait.Visibility = Visibility.Visible;
            return;
        }
        if (s.Url + s.TlsPort + s.Fingerprint != shownUrl + shownTls)
        {
            shownUrl = s.Url;
            shownTls = s.TlsPort + s.Fingerprint;
            address.Text = s.Url;
            qr.Matrix = QrCode.Encode(s.Url);
            // Адрес пульта для приложения — адрес панели + «r», схема pulsepc:// и отпечаток сертификата для шифрования (PhoneSection.AppLink).
            string link = PhoneSection.AppLink(s.Url, s.TlsPort, s.Fingerprint);
            appQr.Matrix = link != null ? QrCode.Encode(link) : null;
        }
        wifiRow.Frame.Visibility = qr.Matrix != null ? Visibility.Visible : Visibility.Collapsed;
        typeHint.Visibility = qr.Matrix != null ? Visibility.Collapsed : Visibility.Visible;
        appRow.Frame.Visibility = appQr.Matrix != null ? Visibility.Visible : Visibility.Collapsed;
        appBlock.Visibility = appQr.Matrix != null ? Visibility.Visible : Visibility.Collapsed;
        appWait.Visibility = Visibility.Collapsed;
        wifiRow.Update();
        appRow.Update();
    }

    private void SetToggle(CheckBox c, bool on)
    {
        c.Tag = on;     // нужное состояние: отложенное включение читает его заново
        if (c.IsChecked == on) return;
        if (on && VisualTreeHelper.GetChildrenCount(c) == 0)
            Dispatcher.BeginInvoke(() => { bool want = c.Tag is true; if (c.IsChecked != want) c.IsChecked = want; }, System.Windows.Threading.DispatcherPriority.Loaded);
        else c.IsChecked = on;
    }

    /// <summary>То, что программа видит сама (брандмауэр, отклонённое устройство, роутер без связи Wi-Fi с кабелем).</summary>
    private void ShowTrouble(PhoneServer.State s)
    {
        if (s.Running && s.Devices == 0) PhoneServer.CheckFirewall();
        var found = new List<string>();
        if (s.Running && s.Firewall.Length > 0) found.Add(PhoneServer.FirewallAdvice(s));
        if (s.Running && s.Rejected.Length > 0 && (DateTime.Now - s.RejectedAt).TotalMinutes < 30)
            found.Add(L.F("Устройство {0} пыталось открыть страницу {1}, но программа его не пустила: его адрес не из домашней сети. Так бывает, если на телефоне включён VPN или телефон подключён к гостевой сети Wi-Fi.", s.Rejected, PhoneUi.Ago(s.RejectedAt)));
        if (s.Running && s.WiredOnly && s.Devices == 0 && (s.LastRequest == default || (DateTime.Now - s.LastRequest).TotalMinutes > 10))
            found.Add(L.T("Компьютер подключён к роутеру кабелем, а телефон — по Wi-Fi. Обычно это одна сеть, и всё работает. Если телефон не открывает страницу, нажмите «Проверить связь с телефоном»: программа подождёт телефон и скажет, что мешает — гостевая сеть, «изоляция клиентов» в роутере, VPN или брандмауэр."));
        trouble.Text = found.Count > 0 ? string.Join("\n\n", found) : L.T("Программа ничего не заметила. Телефон и компьютер должны быть в одной домашней сети (компьютер может быть на кабеле), на телефоне — без VPN. Не открывается — нажмите «Проверить связь с телефоном»: программа подождёт телефон и скажет, что мешает.");

        // Проверка «телефон не достучался»: ответ — по тому, что дошло до сервера с момента нажатия.
        probeBtn.Visibility = s.Running ? Visibility.Visible : Visibility.Collapsed;
        bool probeFailed = false;
        if (probeSince != default && s.Running)
        {
            var r = PhoneServer.Reach(probeSince, DateTime.Now, s);
            probeText.Text = r.Text;
            probeText.SetResourceReference(TextBlock.ForegroundProperty, r.Ok ? "Good" : r.Done ? "Warn" : "Ink2");
            probeText.Visibility = Visibility.Visible;
            probeBtn.IsEnabled = r.Done;
            probeBtn.Content = r.Done ? L.T("Проверить ещё раз") : L.T("Жду телефон…");
            probeFailed = r.Done && !r.Ok;
        }
        else
        {
            probeSince = default;
            probeText.Visibility = Visibility.Collapsed;
            probeBtn.IsEnabled = true;
            probeBtn.Content = L.T("Проверить связь с телефоном");
        }
        troubleFold.Alert = found.Count > 0 || probeFailed;
        // Нашла сама — раскрыть один раз, пока находка не пропадёт.
        if (found.Count > 0 && !troubleFold.Seen) { troubleFold.Seen = true; troubleFold.Open = true; }
        if (found.Count == 0) troubleFold.Seen = false;
    }

    /// <summary>Шаги кабеля с галочками по состояниям AdbBridge: пройденные — Good, текущий — Warn, остальные — нейтрально.</summary>
    private void ShowCable(PhoneServer.State server)
    {
        var c = AdbBridge.Snapshot();
        string dev = c.Device.Length > 0 ? c.Device : L.T("Телефон");
        // Сколько шагов пройдено и какой текущий (cur = -1: текущего нет — кабель выключен, всё работает или ждёт страницу).
        var (done, cur) = CableSteps(c.State, c.Enabled, server.Running, c.Adb.Length > 0);
        var labels = new[]
        {
            done > 0 ? (c.Own ? L.T("adb скачан с сайта Google") : L.T("adb найден")) : L.T("adb найден или скачан"),
            done > 1 ? L.F("{0} найден", dev) : L.T("телефон найден"),
            L.T("отладка по USB разрешена"),
            L.T("приложение открыло пульт по кабелю"),
        };
        string key = done + "|" + cur + "|" + string.Join("|", labels);
        if (key != stepsKey)
        {
        stepsKey = key;
        cableSteps.Children.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(ConnectKit.Mark(i < done ? PkKind.Good : i == cur ? PkKind.Warn : PkKind.Neutral));
            var t = PhoneUi.Text(labels[i], "Body");
            t.TextWrapping = TextWrapping.Wrap;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.SetResourceReference(TextBlock.ForegroundProperty, i < done || i == cur ? "Ink1" : "Ink3");
            if (i == cur) t.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(t, 1);
            row.Children.Add(t);
            var cell = new Border { Padding = new Thickness(0, 8, 0, 8), Child = row, BorderThickness = new Thickness(0, i == 0 ? 1 : 0, 0, 1) };
            cell.SetResourceReference(Border.BorderBrushProperty, "Line");
            cableSteps.Children.Add(cell);
        }
        }

        string text = CableHint(c, server.Running);
        cableState.Text = text;
        cableState.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        cableState.SetResourceReference(TextBlock.ForegroundProperty, c.Enabled && c.State == AdbBridge.Cable.Working ? "Good" : cur >= 0 ? "Warn" : "Ink2");
        var (serverText, serverButton) = CableServerHint(c.Enabled, server, host.Admin);
        cableServerText.Text = serverText;
        cableServerRow.Visibility = serverText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        cableServerBtn.Visibility = serverButton ? Visibility.Visible : Visibility.Collapsed;
        cableServerBtn.IsEnabled = !switching;
        SetToggle(cableSwitch, c.Enabled);
        cableSwitch.IsEnabled = !cableBusy && c.State != AdbBridge.Cable.Downloading;
        cableNote.Text = c.Adb.Length > 0
            ? (c.Own ? L.T("adb — своя копия программы из platform-tools (подпись Google проверена). Запускается без прав администратора.")
                     : L.F("adb найден: {0}. Запускается без прав администратора.", c.Adb))
            : L.T("adb не найден. По нажатию Пульс ПК скачает platform-tools с сайта Google (около 7 МБ), проверит подпись и оставит только adb. Без нажатия ничего не скачивается.");
    }

    /// <summary>
    /// Шаги кабеля по состоянию AdbBridge: сколько пройдено и какой текущий (-1 — нет). Страница для телефона не работает —
    /// слежение за телефонами стоит, и шаг «телефон найден» не подсвечивается (о странице — отдельная строка с «Включить»).
    /// </summary>
    internal static (int Done, int Cur) CableSteps(AdbBridge.Cable state, bool enabled, bool serverRunning, bool hasAdb)
    {
        if (!enabled) return (0, -1);
        return state switch
        {
            AdbBridge.Cable.Downloading or AdbBridge.Cable.NoAdb or AdbBridge.Cable.Failed => (0, 0),
            AdbBridge.Cable.NotConnected or AdbBridge.Cable.NeedDriver => serverRunning ? (1, 1) : (hasAdb ? 1 : 0, -1),
            AdbBridge.Cable.Unauthorized => (2, 2),
            AdbBridge.Cable.Working => (4, -1),
            _ => (0, -1),
        };
    }

    /// <summary>Подсказка по текущему шагу кабеля; пусто — шага нет, пока не работает страница для телефона (см. CableServerHint).</summary>
    internal static string CableHint(AdbBridge.Status c, bool serverRunning)
    {
        string dev = c.Device.Length > 0 ? c.Device : L.T("Телефон");
        if (!c.Enabled) return L.T("Выключено. Включите — и приложение откроет пульт по кабелю.");
        switch (c.State)
        {
            case AdbBridge.Cable.Downloading: return L.T("Скачивается adb (platform-tools с сайта Google)…");
            case AdbBridge.Cable.Failed or AdbBridge.Cable.NoAdb when c.Problem.Length > 0: return c.Problem;
            case AdbBridge.Cable.Unauthorized: return L.T("На телефоне нажмите «Разрешить» в окне «Разрешить отладку по USB?» (нет окна — переподключите кабель).");
            case AdbBridge.Cable.NeedDriver: return L.T("Телефон подключён, но у Windows нет для него драйвера ADB. Поставьте драйвер USB с сайта производителя телефона (Samsung, Xiaomi и другие) и подключите кабель снова.");
            case AdbBridge.Cable.Working: return L.F("{0}: приложение открывает пульт по кабелю, канал защищён.", dev);
        }
        if (!serverRunning) return "";
        return L.T("Подключите телефон кабелем. На телефоне должна быть включена «Отладка по USB» — как включить, ниже.");
    }

    /// <summary>
    /// Строка кабеля про «Телефон в домашней сети»: кабель включён, а страница для телефона не работает. Button — показать «Включить»
    /// (только когда страница выключена и программа с правами администратора).
    /// </summary>
    internal static (string Text, bool Button) CableServerHint(bool cableOn, PhoneServer.State s, bool admin)
    {
        if (!cableOn || s == null || s.Running) return ("", false);
        if (s.Enabled)
            return (s.Problem.Length > 0 ? L.T("Страница для телефона не запустилась — причина в карточке «Wi-Fi · браузер». Кабель заработает, когда она запустится.")
                                         : L.T("Страница для телефона запускается…"), false);
        return admin ? (L.T("Кабель ведёт к той же странице, что и Wi-Fi: включите «Телефон в домашней сети»."), true)
                     : (L.T("Кабель ведёт к той же странице, что и Wi-Fi: нужен «Телефон в домашней сети». Включить его можно, только когда Пульс ПК запущен с правами администратора."), false);
    }

    private void CableClick()
    {
        if (host == null) return;
        if (AdbBridge.Enabled) { AdbBridge.Disconnect(); Refresh(); return; }
        cableBusy = true;
        Refresh();
        AdbBridge.Connect(() => host.Ui(() => { cableBusy = false; Refresh(); }));
    }

    // ================================================================== действия
    /// <summary>«Телефон в домашней сети»: переключатель здесь и карточка «Включить телефон…» в шапке раздела.</summary>
    public void SwitchPage(bool on)
    {
        if (host == null || !host.Admin || switching) { Refresh(); return; }
        SetToggle(pageSwitch, on);
        switching = true;
        pageSwitch.IsEnabled = false;
        note = "";
        host.BeginBusy();
        PhoneServer.SetEnabled(on, () => host.Ui(() =>
        {
            host.EndBusy();
            switching = false;
            pageSwitch.IsEnabled = true;
            Refresh();
        }));
    }

    /// <summary>«Управление с телефона»: переключатель здесь и цифра «управление» в шапке раздела.</summary>
    public void SwitchControl(bool on)
    {
        if (host == null) return;
        Remote.SetEnabled(on);
        // Управление живёт на сервере страницы для телефона: включаем и её, если выключена.
        if (on && !PhoneServer.Enabled && host.Admin) PhoneServer.SetEnabled(true, () => host.Ui(Refresh));
        Refresh();
    }

    private void Copy()
    {
        if (shownUrl.Length == 0) return;
        try { Clipboard.SetText(shownUrl); note = L.T("Адрес скопирован."); }
        catch { note = L.T("Скопировать не получилось: буфер обмена занят другой программой. Попробуйте ещё раз."); }
        Refresh();
    }

    private void NewKey()
    {
        if (host == null || !host.Admin) return;
        keyBtn.IsEnabled = false;
        host.BeginBusy();
        PhoneServer.ChangeKey(() => host.Ui(() =>
        {
            host.EndBusy();
            keyBtn.IsEnabled = true;
            note = L.T("Ключ сменён: прежний адрес больше не открывается. На телефоне откройте новый.");
            Refresh();
        }));
    }

    /// <summary>Профиль для iPhone на рабочий стол: его ставят через iMazing, Apple Configurator или открывают на телефоне.</summary>
    private void Iphone()
    {
        var bytes = PhoneServer.CurrentProfile();
        if (bytes == null) { note = L.T("Сначала включите панель."); Refresh(); return; }
        try
        {
            string name = L.T("Пульс ПК для iPhone.mobileconfig");
            string file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name);
            File.WriteAllBytes(file, bytes);
            note = L.F("Профиль сохранён на рабочем столе: «{0}». Установите его через iMazing («Профили» → «Установить») или откройте на iPhone адрес панели с «pulse.mobileconfig» на конце. На телефоне: «Настройки» → «Профиль загружен» → «Установить».", name);
        }
        catch (Exception ex) { note = L.F("Не удалось сохранить профиль: {0}", ex.Message); }
        Refresh();
    }
}

/// <summary>Общие детали карточек вкладки «Подключение»: карточка, шапка «подпись — справа элемент», раскрываемый блок, метка шага, QR.</summary>
internal static class ConnectKit
{
    public static Border Card(UIElement child)
    {
        var b = new Border { Child = child, Padding = new Thickness(16, 14, 16, 14), VerticalAlignment = VerticalAlignment.Stretch };
        b.SetResourceReference(FrameworkElement.StyleProperty, "PkCard");
        return b;
    }

    public static CheckBox Toggle(string name)
    {
        var c = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        c.SetResourceReference(FrameworkElement.StyleProperty, "Toggle");
        System.Windows.Automation.AutomationProperties.SetName(c, name);
        return c;
    }

    /// <summary>Шапка карточки: подпись слева, переключатель или метка справа.</summary>
    public static Grid Head(string label, UIElement right)
    {
        var g = new Grid { MinHeight = 26 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = PhoneUi.Text(label, "Label");
        l.VerticalAlignment = VerticalAlignment.Center;
        l.TextTrimming = TextTrimming.CharacterEllipsis;
        g.Children.Add(l);
        if (right is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(8, 0, 0, 0); }
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    public static FrameworkElement SwitchRow(string title, string caption, CheckBox toggle)
    {
        var g = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var col = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        col.Children.Add(PhoneUi.Strong(title, 14));
        var c = PhoneUi.Text(caption, "Caption");
        c.TextWrapping = TextWrapping.Wrap;
        c.Margin = new Thickness(0, 2, 0, 0);
        col.Children.Add(c);
        g.Children.Add(col);
        Grid.SetColumn(toggle, 1);
        g.Children.Add(toggle);
        return g;
    }

    /// <summary>
    /// QR-код и текст рядом, а если рядом тесно — текст под кодом. Код рисуется целым числом точек на модуль (не меньше 3,
    /// без масштабирования Viewbox: края не размываются); чёрный по белому — для контраста, как в схеме связи.
    /// </summary>
    public sealed class QrRow : Grid
    {
        public Border Frame { get; } = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true, Visibility = Visibility.Collapsed };
        private readonly QrView code;
        private readonly FrameworkElement side;
        private int mode = -1;

        public QrRow(QrView code, FrameworkElement side)
        {
            this.code = code;
            this.side = side;
            code.ModuleSize = 3;
            Frame.Child = code;
            Frame.IsVisibleChanged += (_, _) => Update();
            Children.Add(Frame);
            Children.Add(side);
            SizeChanged += (_, e) => { if (e.WidthChanged) Update(); };
            Update();
        }

        /// <summary>Рядом — если справа от кода остаётся не меньше 120 точек, иначе текст под кодом.</summary>
        public void Update()
        {
            double w = ActualWidth > 0 ? ActualWidth : 1000;
            int want = Frame.Visibility != Visibility.Visible || w - code.Side - 14 >= 120 ? 0 : 1;
            if (want == mode) return;
            mode = want;
            ColumnDefinitions.Clear();
            RowDefinitions.Clear();
            if (want == 0)
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ColumnDefinitions.Add(new ColumnDefinition());
                SetRow(Frame, 0); SetColumn(Frame, 0); Frame.Margin = new Thickness(0, 0, 14, 0);
                SetRow(side, 0); SetColumn(side, 1); side.Margin = new Thickness(0);
            }
            else
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                SetRow(Frame, 0); SetColumn(Frame, 0); Frame.Margin = new Thickness(0);
                SetRow(side, 1); SetColumn(side, 0); side.Margin = new Thickness(0, 10, 0, 0);
            }
        }
    }
    /// <summary>Метка шага: пройден — галочка (Good), текущий — точка (Warn), остальные — пустой кружок.</summary>
    public static FrameworkElement Mark(PkKind kind)
    {
        string brush = kind == PkKind.Good ? "Good" : kind == PkKind.Warn ? "Warn" : "Ink3";
        var b = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BorderBrushProperty, kind == PkKind.Neutral ? "LineStrong" : brush);
        if (kind != PkKind.Neutral) b.SetResourceReference(Border.BackgroundProperty, kind == PkKind.Good ? "GoodTint" : "WarnTint");
        if (kind == PkKind.Good)
        {
            var tick = PhoneUi.Icon("M5.5,12.5 L10,17 L18.5,7.5", 11, brush, 2);
            tick.HorizontalAlignment = HorizontalAlignment.Center;
            b.Child = tick;
        }
        else if (kind == PkKind.Warn)
        {
            var dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, brush);
            b.Child = dot;
        }
        return b;
    }

    /// <summary>Раскрываемый блок: заголовок со стрелкой, под ним — содержимое.</summary>
    public sealed class Fold : StackPanel
    {
        private readonly TextBlock title;
        private readonly System.Windows.Shapes.Path arrow = PhoneUi.Icon("M7,10 L12,15 L17,10", 14, "Ink2", 1.6);
        public StackPanel Body { get; } = new() { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
        /// <summary>Программа уже раскрывала блок сама (раскрывает один раз, пока находка не пропадёт).</summary>
        public bool Seen;

        public Fold(string text)
        {
            title = PhoneUi.Text(text, "Body");
            title.VerticalAlignment = VerticalAlignment.Center;
            var head = new Grid { Margin = new Thickness(0, 10, 0, 10), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, Focusable = true };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(title);
            arrow.RenderTransformOrigin = new Point(0.5, 0.5);
            Grid.SetColumn(arrow, 1);
            head.Children.Add(arrow);
            head.MouseLeftButtonUp += (_, _) => Open = !Open;
            head.KeyDown += (_, e) => { if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) { Open = !Open; e.Handled = true; } };
            System.Windows.Automation.AutomationProperties.SetName(head, text);
            Children.Add(head);
            Children.Add(Body);
            Alert = false;
        }

        public bool Open
        {
            get => Body.Visibility == Visibility.Visible;
            set
            {
                Body.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                arrow.RenderTransform = new RotateTransform(value ? 180 : 0);
            }
        }

        /// <summary>Программа что-то нашла: заголовок Warn.</summary>
        public bool Alert
        {
            set => title.SetResourceReference(TextBlock.ForegroundProperty, value ? "Warn" : "Ink1");
        }
    }
}
