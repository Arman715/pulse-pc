using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Вкладка «Телефоны и права»: слева телефоны (и ждущие запросы), справа — права выбранного: восемь переключателей
/// (у опасных — замок «только по кабелю или в приложении»), «Переименовать», «Скопировать раскладку с…» и «Отключить телефон».
/// Каждое изменение сразу уходит подключённому телефону (Remote.Changed → PanelHub, patch «rights»).
/// </summary>
public sealed class PhoneRightsView : StackPanel
{
    /// <summary>Выбранный телефон сменился (шапка раздела показывает его в списке).</summary>
    public event Action<string> SelectionChanged;
    /// <summary>«Подключить телефон» — открыть вкладку «Подключение».</summary>
    public event Action WantConnect;

    private static readonly string[] Icons = { "win", "speaker", "note", "rec", "kb", "fx", "dl", "window" };

    private readonly StackPanel pendingList = new();
    private readonly Grid body = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly Border leftCard = new() { Padding = new Thickness(12, 12, 12, 12), VerticalAlignment = VerticalAlignment.Top };
    private readonly Border rightCard = new() { Padding = new Thickness(18, 16, 18, 16), VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel list = new();
    private readonly TextBlock listCount = PhoneUi.Text("", "Caption");
    private readonly StackPanel detail = new();
    private readonly StackPanel empty = new() { MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ContentControl avatarHost = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 14, 0), IsTabStop = false };
    private readonly TextBlock name = PhoneUi.Strong("", 18);
    private readonly TextBox nameBox = new() { FontSize = 16, Padding = new Thickness(6, 2, 6, 2), MaxLength = 40, Visibility = Visibility.Collapsed };
    private readonly TextBlock since = PhoneUi.Text("", "Caption");
    private readonly Button rename = PhoneUi.Button(L.T("Переименовать"));
    private readonly Button copy = PhoneUi.Button(L.T("Скопировать раскладку с…"));
    private readonly Button forget = PhoneUi.Button(L.T("Отключить телефон"), "Destructive");
    private readonly TextBlock rightsCount = PhoneUi.Text("", "Caption");
    private readonly WeightedRow tiles = new() { Gap = 10, Columns = 2 };
    private readonly Tile[] tile = new Tile[PhoneSection.RightRows.Length];
    /// <summary>Почему опасные права не включаются: ключ телефона видели в открытой сети.</summary>
    private readonly TextBlock exposedNote = PhoneUi.Text("", "Caption");
    private readonly CheckBox cautiousInput = Bits.Toggle(L.T("Тачпад и клавиатура и во время игры с античитом ядра"), false);
    private PanelHost host;
    private string shownList = "", shownPending = "";
    private bool setting, wide = true;

    private sealed class Tile
    {
        public Border Box; public GameIcon Icon; public CheckBox Toggle; public TextBlock Text; public StackPanel Lock; public TextBlock LockText;
    }

    public string SelectedId { get; private set; }

    public PhoneRightsView()
    {
        Children.Add(pendingList);
        Children.Add(body);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ── Левая карточка: телефоны
        leftCard.SetResourceReference(StyleProperty, "PkCard");
        var left = new StackPanel();
        var lh = new Grid { Margin = new Thickness(4, 0, 4, 10) };
        lh.ColumnDefinitions.Add(new ColumnDefinition());
        lh.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lh.Children.Add(PhoneUi.Text(L.T("Телефоны"), "Label"));
        Grid.SetColumn(listCount, 1);
        lh.Children.Add(listCount);
        left.Children.Add(lh);
        left.Children.Add(list);
        var add = PhoneUi.Button("");
        var addRow = new StackPanel { Orientation = Orientation.Horizontal };
        addRow.Children.Add(PhoneUi.Icon(PhoneUi.IcoPlus, 12, "Ink1", 1.8));
        addRow.Children.Add(new TextBlock { Text = L.T("Подключить телефон"), Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
        add.Content = addRow;
        add.Padding = new Thickness(14, 0, 16, 0);
        add.Margin = new Thickness(0, 8, 0, 0);
        add.Click += (_, _) => WantConnect?.Invoke();
        left.Children.Add(add);
        var note = PhoneUi.Text(L.T("У каждого телефона своя раскладка и свои права. Новый телефон начинает со всеми правами выключенными."), "Caption");
        note.Margin = new Thickness(4, 12, 4, 0);
        left.Children.Add(note);
        leftCard.Child = left;
        body.Children.Add(leftCard);

        // ── Правая карточка: выбранный телефон
        rightCard.SetResourceReference(StyleProperty, "PkCard");
        var right = new Grid();
        right.Children.Add(detail);
        right.Children.Add(empty);
        rightCard.Child = right;
        body.Children.Add(rightCard);
        SizeChanged += (_, e) => { if (e.WidthChanged) Relayout(); };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(avatarHost);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(name);
        nameBox.SetResourceReference(Control.ForegroundProperty, "Ink1");
        nameBox.SetResourceReference(Control.BackgroundProperty, "Base");
        nameBox.SetResourceReference(Control.BorderBrushProperty, "LineStrong");
        nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) EndRename(true); else if (e.Key == Key.Escape) EndRename(false); };
        // Ушли из поля — сохранить; на «Сохранить» — сохранит сама кнопка (иначе она сразу открыла бы правку снова).
        nameBox.LostKeyboardFocus += (_, e) => { if (nameBox.Visibility == Visibility.Visible && e.NewFocus != rename) EndRename(true); };
        System.Windows.Automation.AutomationProperties.SetName(nameBox, L.T("Имя телефона"));
        names.Children.Add(nameBox);
        since.Margin = new Thickness(0, 2, 0, 0);
        since.TextWrapping = TextWrapping.Wrap;
        names.Children.Add(since);
        Grid.SetColumn(names, 1);
        head.Children.Add(names);
        rename.Margin = new Thickness(12, 0, 0, 0);
        rename.VerticalAlignment = VerticalAlignment.Top;
        rename.Click += (_, _) => { if (nameBox.Visibility == Visibility.Visible) EndRename(true); else BeginRename(); };
        Grid.SetColumn(rename, 2);
        head.Children.Add(rename);
        detail.Children.Add(head);

        var label = new Grid { Margin = new Thickness(0, 18, 0, 8) };
        label.ColumnDefinitions.Add(new ColumnDefinition());
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.Children.Add(PhoneUi.Text(L.T("Что разрешено этому телефону"), "Label"));
        Grid.SetColumn(rightsCount, 1);
        label.Children.Add(rightsCount);
        detail.Children.Add(label);
        exposedNote.TextWrapping = TextWrapping.Wrap;
        exposedNote.Margin = new Thickness(0, 0, 0, 8);
        exposedNote.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        detail.Children.Add(exposedNote);
        for (int i = 0; i < tile.Length; i++) { tile[i] = MakeTile(i); tiles.Children.Add(tile[i].Box); }
        detail.Children.Add(tiles);

        // Для всех телефонов: тачпад и клавиатура во время игры с античитом ядра (осторожный режим) — по умолчанию нет.
        detail.Children.Add(PhoneUi.Hairline(new Thickness(0, 6, 0, 14)));
        var cg = new Grid();
        cg.ColumnDefinitions.Add(new ColumnDefinition());
        cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ct = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        ct.Children.Add(PhoneUi.Strong(L.T("Тачпад и клавиатура и во время игры с античитом ядра"), 13.5));
        var cn = PhoneUi.Text(L.T("для всех телефонов") + " · " + L.T("обычно выключено: античит может счесть ввод с телефона подозрительным, а часть игр его не принимает"), "Caption");
        cn.TextWrapping = TextWrapping.Wrap;
        cn.Margin = new Thickness(0, 2, 0, 0);
        ct.Children.Add(cn);
        cg.Children.Add(ct);
        Grid.SetColumn(cautiousInput, 1);
        cautiousInput.VerticalAlignment = VerticalAlignment.Center;
        cautiousInput.Click += (_, _) =>
        {
            if (host == null) return;
            host.Settings.SetBool(PanelInput.KCautious, cautiousInput.IsChecked == true);
            host.Settings.Save();
        };
        cg.Children.Add(cautiousInput);
        detail.Children.Add(cg);

        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        copy.Click += (_, _) => CopyMenu();
        forget.Click += (_, _) => Forget();
        buttons.Children.Add(copy);
        buttons.Children.Add(forget);
        detail.Children.Add(buttons);

        empty.Children.Add(PhoneUi.Strong(L.T("Телефонов пока нет"), 18));
        var e1 = PhoneUi.Text(L.T("Подключите телефон во вкладке «Подключение»: наведите камеру телефона на QR-код и нажмите «Разрешить» здесь, когда телефон попросит управление. Права у нового телефона выключены — включите нужные здесь."), "Body");
        e1.Margin = new Thickness(0, 6, 0, 0);
        empty.Children.Add(e1);
        Relayout();
    }

    public void Attach(PanelHost host)
    {
        this.host = host;
        SetToggle(cautiousInput, host?.Settings.GetBool(PanelInput.KCautious) == true);
    }

    /// <summary>Стиль рисует «включено» по событию Checked: пока шаблона нет, включаем после разметки (как Bits.Toggle).</summary>
    private void SetToggle(CheckBox t, bool on)
    {
        t.Tag = on;     // нужное состояние: отложенное включение ниже читает его заново (телефон мог смениться до разметки)
        if (on && t.IsChecked != true && VisualTreeHelper.GetChildrenCount(t) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                bool want = t.Tag is true;
                if (t.IsChecked == want) return;
                setting = true; try { t.IsChecked = want; } finally { setting = false; }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        else if (t.IsChecked != on) t.IsChecked = on;
    }

    /// <summary>Широко — телефоны слева, права справа; узко — одно под другим, плитки в один столбец.</summary>
    private void Relayout()
    {
        double w = ActualWidth > 0 ? ActualWidth : 1000;
        wide = w >= 720;
        body.ColumnDefinitions[0].Width = wide ? new GridLength(250) : new GridLength(1, GridUnitType.Star);
        body.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(leftCard, 0); Grid.SetColumn(leftCard, 0);
        Grid.SetRow(rightCard, wide ? 0 : 1); Grid.SetColumn(rightCard, wide ? 1 : 0);
        leftCard.Margin = new Thickness(0, 0, wide ? 7 : 0, 0);
        rightCard.Margin = new Thickness(wide ? 7 : 0, wide ? 0 : 12, 0, 0);
        double cardW = wide ? w - 250 - 14 : w;
        tiles.Columns = cardW >= 480 ? 2 : 1;
    }

    private Tile MakeTile(int i)
    {
        var (right, title, text) = PhoneSection.RightRows[i];
        var t = new Tile { Box = new Border { Padding = new Thickness(12, 11, 12, 11), BorderThickness = new Thickness(1) } };
        t.Box.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        t.Icon = new GameIcon { Kind = Icons[i], Box = 32, Margin = new Thickness(0, 0, 11, 0) };
        g.Children.Add(t.Icon);
        var col = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        col.Children.Add(PhoneUi.Strong(L.T(title), 14));
        t.Text = PhoneUi.Text(L.T(text), "Caption");
        t.Text.FontSize = 12.5;
        t.Text.TextWrapping = TextWrapping.Wrap;
        t.Text.Margin = new Thickness(0, 2, 0, 0);
        col.Children.Add(t.Text);
        t.Lock = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed };
        t.Lock.Children.Add(PhoneUi.Icon(PhoneUi.IcoLock, 11, "Warn", 1.5));
        t.LockText = PhoneUi.Text("", "Caption");
        t.LockText.FontSize = 12;
        t.LockText.TextWrapping = TextWrapping.Wrap;
        t.LockText.Margin = new Thickness(5, 0, 0, 0);
        t.LockText.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        t.Lock.Children.Add(t.LockText);
        col.Children.Add(t.Lock);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        t.Toggle = new CheckBox { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        t.Toggle.SetResourceReference(FrameworkElement.StyleProperty, "Toggle");
        System.Windows.Automation.AutomationProperties.SetName(t.Toggle, L.T(title));
        t.Toggle.Click += (_, _) =>
        {
            if (setting || SelectedId == null) return;
            if (!PhoneSection.SetRight(SelectedId, right, t.Toggle.IsChecked == true)) Refresh();
        };
        Grid.SetColumn(t.Toggle, 2);
        g.Children.Add(t.Toggle);
        t.Box.Child = g;
        Paint(t, false);
        return t;
    }

    private static void Paint(Tile t, bool on)
    {
        t.Box.SetResourceReference(Border.BackgroundProperty, on ? "GoodTint" : "Raised");
        t.Box.SetResourceReference(Border.BorderBrushProperty, on ? "Good" : "Line");
        t.Icon.Tone = on ? PkKind.Good : PkKind.Neutral;
    }

    /// <summary>Канал телефона сейчас: надёжный ли (кабель или TLS), и подпись «браузер · без шифрования».</summary>
    private static (bool Secure, string Text) Channel(RemoteDevice d)
    {
        var own = PhoneHeader.LinksSource().Where(l => !l.Guest && l.Id == d.Id).ToList();
        string kind = PhoneUi.Kind(d.Kind);
        if (own.Count == 0) return (false, kind + " · " + L.F("был на связи {0}", PhoneUi.Ago(d.LastSeen)));
        bool cable = own.Any(l => l.Via == "cable"), air = own.Any(l => l.Via != "cable"), secure = own.Any(l => l.Via is "tls" or "cable");
        var parts = new List<string> { kind };
        if (cable && !air) parts.Add(L.T("кабель"));
        parts.Add(secure ? L.T("защищено") : L.T("без шифрования"));
        return (secure, string.Join(" · ", parts));
    }

    private static string Initials(string n)
    {
        var w = (n ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 0) return "?";
        if (w.Length >= 2) return char.ToUpperInvariant(w[0][0]).ToString() + char.ToUpperInvariant(w[1][0]);
        return w[0].Length == 1 ? w[0].ToUpperInvariant() : char.ToUpperInvariant(w[0][0]).ToString() + w[0][1];
    }

    private static FrameworkElement Avatar(RemoteDevice d, double size, bool online)
    {
        var g = new Grid { Width = size, Height = size };
        var disc = new Ellipse();
        disc.SetResourceReference(Shape.FillProperty, "Track");
        g.Children.Add(disc);
        var t = new TextBlock { Text = Initials(d.Name), FontSize = size * 0.34, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, online ? "Ink1" : "Ink3");
        g.Children.Add(t);
        if (online)
        {
            var dot = new Ellipse { Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, StrokeThickness = 2, Margin = new Thickness(0, 0, -2, -2) };
            dot.SetResourceReference(Shape.FillProperty, "Good");
            dot.SetResourceReference(Shape.StrokeProperty, "Raised");
            g.Children.Add(dot);
        }
        return g;
    }

    public void Select(string id)
    {
        if (id == SelectedId) return;
        if (nameBox.Visibility == Visibility.Visible) EndRename(false);
        SelectedId = id;
        shownList = "";
        Refresh();
        SelectionChanged?.Invoke(SelectedId);
    }

    public void Refresh()
    {
        var devices = Remote.Devices();
        var pending = Remote.Pending();
        string before = SelectedId;
        if (SelectedId == null || devices.All(d => d.Id != SelectedId)) SelectedId = devices.FirstOrDefault()?.Id;

        // Запросы: перестраиваются, только когда набор поменялся.
        string psig = string.Join("|", pending.Select(p => p.Id + "/" + p.Code));
        if (psig != shownPending)
        {
            shownPending = psig;
            pendingList.Children.Clear();
            foreach (var p in pending) pendingList.Children.Add(PendingRow(p));
        }

        // Список: перестраивается, только когда что-то в нём поменялось (иначе мигает фокус клавиатуры).
        string sig = string.Join("|", devices.Select(d => $"{d.Id}/{d.Name}/{d.Kind}/{PhoneUi.Ago(d.LastSeen)}/{PhoneUi.Online(d)}")) + "#" + SelectedId;
        if (sig != shownList)
        {
            shownList = sig;
            list.Children.Clear();
            foreach (var d in devices) list.Children.Add(PhoneRow(d));
            listCount.Text = devices.Count.ToString();
        }

        var dev = devices.FirstOrDefault(d => d.Id == SelectedId);
        detail.Visibility = dev != null ? Visibility.Visible : Visibility.Collapsed;
        empty.Visibility = dev == null ? Visibility.Visible : Visibility.Collapsed;
        if (dev != null)
        {
            if (nameBox.Visibility != Visibility.Visible) name.Text = dev.Name;
            avatarHost.Content = Avatar(dev, 46, PhoneUi.Online(dev));
            var ch = Channel(dev);
            since.Text = L.F("Подключён {0:d MMMM}", dev.Added) + " · " + ch.Text;
            var have = PanelRights.Of(dev);
            int count = 0;
            setting = true;
            try
            {
                for (int i = 0; i < tile.Length; i++)
                {
                    var right = PhoneSection.RightRows[i].Right;
                    bool on = (have & right) != 0, secureOnly = (right & PanelRights.SecureOnly) != 0;
                    if (on) count++;
                    var t = tile[i];
                    SetToggle(t.Toggle, on);
                    // Ключ видели в открытой сети — опасное право не включить (выключить можно).
                    t.Toggle.IsEnabled = !(dev.Exposed == true && !on && secureOnly);
                    // Замок: опасное право не действует, пока канал не защищён (кабель, TLS) или ключ не заменён.
                    // Правило сервера (PanelRights.Allowed): опасное право — только по защищённому каналу и с чистым ключом.
                    bool locked = secureOnly && !PanelRights.Allowed(new RemoteDevice { Id = dev.Id, Rights = (int)right, Exposed = dev.Exposed }, right, ch.Secure);
                    t.Lock.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
                    t.LockText.Text = on ? L.T("заработает по кабелю или в приложении") : L.T("только по кабелю или в приложении");
                    Paint(t, on);
                }
            }
            finally { setting = false; }
            rightsCount.Text = L.F("{0} из {1}", count, tile.Length);
            exposedNote.Text = dev.Exposed == true ? L.T("Тачпад, диспетчер, файлы и буфер не включаются") + ": " + PanelRights.ExposedReason + "." : "";
            exposedNote.Visibility = dev.Exposed == true ? Visibility.Visible : Visibility.Collapsed;
            copy.IsEnabled = devices.Count > 1;
        }
        if (before != SelectedId) SelectionChanged?.Invoke(SelectedId);
    }

    private FrameworkElement PhoneRow(RemoteDevice d)
    {
        bool on = d.Id == SelectedId, online = PhoneUi.Online(d);
        var box = new Border { Padding = new Thickness(10, 9, 10, 9), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 6) };
        box.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
        box.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "Line");
        if (on) box.SetResourceReference(Border.BackgroundProperty, "RedTint");
        else box.Background = Brushes.Transparent;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var av = Avatar(d, 34, online);
        av.Margin = new Thickness(0, 0, 12, 0);
        g.Children.Add(av);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var n = new TextBlock { Text = d.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        n.SetResourceReference(TextBlock.ForegroundProperty, online || on ? "Ink1" : "Ink2");
        text.Children.Add(n);
        text.Children.Add(PhoneUi.Text(PhoneUi.Kind(d.Kind) + " · " + PhoneUi.Ago(d.LastSeen), "Caption"));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        box.Child = g;
        var b = new Button { Content = box, Style = PhoneUi.PlainButton };
        System.Windows.Automation.AutomationProperties.SetName(b, d.Name);
        string id = d.Id;
        b.Click += (_, _) => Select(id);
        return b;
    }

    /// <summary>Ждущий запрос: имя, код для сверки с экраном телефона, «Отказать» и «Разрешить…» (окно с кодом — прежний путь).</summary>
    private FrameworkElement PendingRow(Remote.Pair p)
    {
        var box = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 12, 12), Margin = new Thickness(0, 14, 0, 0) };
        box.SetResourceReference(Border.BackgroundProperty, "RedTint");
        box.SetResourceReference(Border.BorderBrushProperty, "Accent");
        box.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var q = new TextBlock { Text = "?", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        q.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        row.Children.Add(q);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(PhoneUi.Strong(L.F("«{0}» просит управление", p.Name), 14));
        var code = new TextBlock { Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        code.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        code.Inlines.Add(L.T("код на телефоне:") + " ");
        var digits = new Run(string.Join(" ", (p.Code ?? "").ToCharArray())) { FontWeight = FontWeights.Bold, FontSize = 15 };
        digits.SetResourceReference(TextElement.ForegroundProperty, "Ink1");
        code.Inlines.Add(digits);
        code.Inlines.Add(" " + L.T("— совпадает с этим?") + "  " + PhoneUi.Kind(p.Kind) + ", " + p.Ip);
        col.Children.Add(code);
        Grid.SetColumn(col, 1);
        row.Children.Add(col);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        string id = p.Id;
        var no = PhoneUi.Button(L.T("Отказать"));
        no.Margin = new Thickness(0, 0, 10, 0);
        no.Click += (_, _) => { Remote.Reject(id); Refresh(); };
        var yes = PhoneUi.Button(L.T("Разрешить…"), "Primary");
        yes.Margin = new Thickness(0);
        yes.Click += (_, _) => PhonePairWindow.ShowFor(id);
        btns.Children.Add(no);
        btns.Children.Add(yes);
        Grid.SetColumn(btns, 2);
        row.Children.Add(btns);
        box.Child = row;
        return box;
    }

    // ================================================================== действия
    private void BeginRename()
    {
        nameBox.Text = name.Text;
        name.Visibility = Visibility.Collapsed;
        nameBox.Visibility = Visibility.Visible;
        rename.Content = L.T("Сохранить");
        nameBox.Focus();
        nameBox.SelectAll();
    }

    private void EndRename(bool save)
    {
        if (nameBox.Visibility != Visibility.Visible) return;
        nameBox.Visibility = Visibility.Collapsed;
        name.Visibility = Visibility.Visible;
        rename.Content = L.T("Переименовать");
        if (save && SelectedId != null && nameBox.Text.Trim() != name.Text) Remote.Rename(SelectedId, nameBox.Text);
        shownList = "";
        Refresh();
    }

    private void CopyMenu() => CopyLayoutMenu(copy, SelectedId);

    /// <summary>
    /// «Скопировать раскладку с…»: меню других телефонов под кнопкой target, подтверждение и PhoneSection.CopyLayout в телефон toId.
    /// Общее для «Телефонов и прав» и строки над редактором раскладки («Скопировать с…»).
    /// </summary>
    internal static void CopyLayoutMenu(FrameworkElement target, string toId)
    {
        if (toId == null) return;
        var to = Remote.Devices().FirstOrDefault(d => d.Id == toId);
        if (to == null) return;
        var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var from in Remote.Devices().Where(d => d.Id != to.Id))
        {
            var item = new MenuItem { Header = from.Name };
            string fromId = from.Id, fromName = from.Name;
            item.Click += (_, _) =>
            {
                string text = L.F("Раскладка «{0}» заменится копией раскладки «{1}»: все страницы и плитки «{0}» пропадут. Продолжить?", to.Name, fromName);
                if (MessageBox.Show(Window.GetWindow(target), text, L.T("Скопировать раскладку"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                PhoneSection.CopyLayout(fromId, to.Id);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }

    private void Forget()
    {
        var d = Remote.Devices().FirstOrDefault(x => x.Id == SelectedId);
        if (d == null) return;
        string text = L.F("Отключить «{0}»? Телефон больше не сможет управлять компьютером, его раскладка удалится. Чтобы вернуть его, телефон нужно подключить заново.", d.Name);
        if (MessageBox.Show(Window.GetWindow(this), text, L.T("Отключить телефон"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        PhoneSection.Forget(d.Id);
        SelectedId = null;
        shownList = "";
        Refresh();
    }
}
