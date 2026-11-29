using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Пульт»: выключатель управления с телефона, запросы на подключение («Разрешить» / «Отклонить»), подключённые
/// телефоны («Отключить»), последние нажатия и адрес пульта с QR-кодом. Пульт работает поверх «Панели на телефоне».
/// </summary>
public partial class RemotePanel : UserControl, ISystemPanel
{
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(2) };
    private PanelHost host;
    private string shownUrl = "";

    public RemotePanel()
    {
        InitializeComponent();
        tick.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => { if (IsVisible && host != null) { tick.Start(); Refresh(); } else tick.Stop(); };
    }

    public void Attach(PanelHost host)
    {
        this.host = host;
        Remote.Init(host);
        PhoneServer.Init(host);
        Remote.Changed += () => host.Ui(Refresh);
        PhoneServer.Changed += () => host.Ui(Refresh);
        if (IsVisible) tick.Start();
        Refresh();
    }

    public void Shown() { if (IsVisible) tick.Start(); Refresh(); }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        bool on = Switch.IsChecked == true;
        Remote.SetEnabled(on);
        // Пульт живёт на сервере «Панели на телефоне»: включаем и её, если выключена.
        if (on && !PhoneServer.Enabled) PhoneServer.SetEnabled(true, () => host?.Ui(Refresh));
        Refresh();
    }

    private void Refresh()
    {
        if (host == null) return;
        bool on = Remote.Enabled;
        var phone = PhoneServer.Snapshot();
        Switch.IsChecked = on;
        var devices = Remote.Devices();
        var pending = Remote.Pending();

        State.Text = !on ? L.T("Управление выключено.")
            : pending.Count > 0 ? L.T("Телефон просит управление — подтвердите ниже.")
            : devices.Count > 0 ? L.F("Управление включено, телефонов: {0}.", devices.Count)
            : L.T("Управление включено, телефон пока не подключён.");
        Pill.Kind = !on ? PkKind.Neutral : pending.Count > 0 ? PkKind.Warn : devices.Count > 0 ? PkKind.Good : PkKind.Neutral;
        Pill.Text = !on ? L.T("выключено") : pending.Count > 0 ? L.T("ждёт решения") : devices.Count > 0 ? L.T("работает") : L.T("ждёт телефон");

        PhoneNote.Text = on && !phone.Running ? (phone.Problem.Length > 0 ? phone.Problem : L.T("Запускается «Панель на телефоне»…")) : "";
        PhoneNote.Visibility = PhoneNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Запросы на подключение
        PendingBlock.Visibility = on && pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PendingList.Children.Clear();
        foreach (var p in pending)
        {
            var card = new Border { Style = (Style)FindResource("PkCard"), BorderBrush = Palette.Bad, Margin = new Thickness(0, 0, 0, 8) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new TextBlock
            {
                Style = (Style)FindResource("Body"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                Text = L.F("«{0}» ({1}, {2}) просит управление: оверлей, звук, запуск программ и игр, выключение компьютера. Разрешить?",
                           p.Name, p.Kind == "android" ? L.T("приложение") : L.T("браузер"), p.Ip),
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0) };
            var no = new Button { Content = L.T("Отклонить"), Margin = new Thickness(0, 0, 8, 0) };
            var yes = new Button { Content = L.T("Разрешить"), Style = (Style)FindResource("Primary") };
            string id = p.Id;
            no.Click += (_, _) => { Remote.Reject(id); Refresh(); };
            yes.Click += (_, _) => { Remote.Approve(id); Refresh(); };
            buttons.Children.Add(no); buttons.Children.Add(yes);
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(text); grid.Children.Add(buttons);
            card.Child = grid;
            PendingList.Children.Add(card);
        }

        // Подключённые телефоны
        DeviceList.Children.Clear();
        foreach (var d in devices)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var forget = new Button { Content = L.T("Отключить"), Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(forget, Dock.Right);
            string id = d.Id;
            forget.Click += (_, _) => { Remote.Forget(id); Refresh(); };
            row.Children.Add(forget);
            row.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Body"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Text = L.F("{0} · {1} · был {2}", d.Name, d.Kind == "android" ? L.T("приложение") : L.T("браузер"), Ago(d.LastSeen)),
            });
            DeviceList.Children.Add(row);
        }
        NoDevices.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Последние нажатия
        var recent = Remote.Recent();
        RecentList.Children.Clear();
        foreach (var (at, what) in recent.Take(8))
            RecentList.Children.Add(new TextBlock { Style = (Style)FindResource("Caption"), Foreground = Palette.Ink1, Margin = new Thickness(0, 0, 0, 4), Text = $"{at:HH:mm}  {what}" });
        NoRecent.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Адрес пульта: адрес панели + «r».
        string url = phone.Running && phone.Url.Length > 0 ? phone.Url.TrimEnd('/') + "/r" : "";
        if (url != shownUrl)
        {
            shownUrl = url;
            Url.Text = url.Length > 0 ? url : L.T("Адрес появится, когда заработает «Панель на телефоне».");
            var code = url.Length > 0 ? QrCode.Encode(url) : null;
            Qr.Matrix = code;
            QrFrame.Visibility = code != null ? Visibility.Visible : Visibility.Collapsed;
            // Код для приложения: тот же адрес со схемой pulsepc:// — камера Android откроет сразу приложение.
            var appCode = url.Length > 0 ? QrCode.Encode("pulsepc://" + url["http://".Length..]) : null;
            AppQr.Matrix = appCode;
            AppBlock.Visibility = appCode != null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static string Ago(DateTime at)
    {
        var passed = DateTime.Now - at;
        if (passed.TotalSeconds < 60) return L.T("только что");
        if (passed.TotalMinutes < 60) return L.F("{0} мин назад", (int)passed.TotalMinutes);
        return at.Date == DateTime.Today ? L.F("сегодня в {0:HH:mm}", at) : L.F("{0:d MMM} в {0:HH:mm}", at);
    }
}
