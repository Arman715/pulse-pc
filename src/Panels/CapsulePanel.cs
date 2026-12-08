using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// «Капсула» (1.6, новый вид по одобренному макету 01.12.2026): заголовок с пилюлей состояния, живой предпросмотр
/// (<see cref="CapsuleStage"/>), карточки «Вид» и «Как открывается и когда прячется», «Что показывать» (вкладки карточки и показатели) и «Уведомления».
/// Всё применяется сразу, без перезапуска. Модуль выключен — вместо настроек одна карточка со ссылкой на «Модули программы».
/// </summary>
public sealed class CapsulePanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private readonly StackPanel root = new() { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Left };
    private StatusPill pill;
    private CapsuleStage stage;
    private TextBlock count;
    private StackPanel keyCaps;
    private Button keyChange, keyOff, keyDefault;
    private TextBlock keyNote;
    private bool capturing;
    private bool builtOn;                  // страница построена для включённой капсулы (иначе — карточка «выключена»)

    public CapsulePanel()
    {
        Content = root;
        Unloaded += (_, _) => StopCapture(null);
        // Страница — во всю ширину раздела (до 1080): иначе карточка «модуль выключен» сжималась бы по тексту.
        SizeChanged += (_, e) => root.Width = Math.Min(e.NewSize.Width, root.MaxWidth);
    }

    public void Attach(PanelHost h) { host = h; Build(); }

    public void Shown()
    {
        if (host == null) return;
        // Капсулу включили или выключили в «Модулях программы», пока раздел был закрыт (теперь это без перезапуска): страница — заново.
        if (Modules.On(S, Modules.Capsule) != builtOn) { Build(); return; }
        ShowPill();
        stage?.Refresh();                     // стиль или тема могли смениться, пока раздел был закрыт
        stage?.MoveTo(Capsule.X(S));          // капсулу могли передвинуть на экране, пока раздел был закрыт
        if (keyCaps != null && !capturing) ShowKey(null);
    }

    private AppSettings S => host.Settings;

    private void Build()
    {
        root.Children.Clear();
        AppsChanged = null;
        builtOn = Modules.On(S, Modules.Capsule);
        var top = new WrapPanel();
        top.Children.Add(Bits.Verdict(L.T("Капсула у верхнего края экрана")));
        pill = new StatusPill { Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(pill);
        root.Children.Add(top);
        root.Children.Add(Bits.Sub(L.T("Уведомления, музыка, загрузки Steam и быстрые действия — в маленьком язычке у края экрана. В игре прячется.")));
        ShowPill();
        if (!Modules.On(S, Modules.Capsule)) { root.Children.Add(OffCard()); return; }

        root.Children.Add(StageCard());
        root.Children.Add(TwoCards());
        root.Children.Add(AppsCard());
        root.Children.Add(TilesCard());
        root.Children.Add(NotesCard());
        root.Children.Add(TurnOffCard());
    }

    /// <summary>«включена · по центру» / «включена · своё место» / «выключена».</summary>
    private void ShowPill()
    {
        if (pill == null) return;
        if (!Modules.On(S, Modules.Capsule)) { pill.Kind = PkKind.Neutral; pill.Text = L.T("выключена"); return; }
        if (!Capsule.Active && !PanelHarness.Rendering) { pill.Kind = PkKind.Warn; pill.Text = L.T("не запущена"); return; }
        pill.Kind = PkKind.Good;
        pill.Text = L.T("включена") + " · " + (Math.Abs(Capsule.X(S) - 0.5) < 0.005 ? L.T("по центру") : L.T("своё место"));
    }

    /// <summary>После любой настройки: окно капсулы перестраивается, предпросмотр — тоже.</summary>
    private void Apply()
    {
        Capsule.Changed();
        stage?.Refresh();
    }

    // ================================================================== модуль выключен
    private Border OffCard()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new GameIcon { Kind = "bell", Tone = PkKind.Neutral, Box = 44, Margin = new Thickness(0, 0, 16, 0) };
        g.Children.Add(icon);
        var col = new StackPanel();
        var title = new TextBlock { Text = L.T("Капсула выключена") };
        title.SetResourceReference(StyleProperty, "RowTitle");
        col.Children.Add(title);
        var body = Bits.Body(L.T("Модуль «Капсула» выключен в «Модулях программы» — уведомления идут в трей, как раньше."));
        body.Margin = new Thickness(0, 4, 0, 0);
        col.Children.Add(body);
        var open = Bits.Button(L.T("Модули программы"), primary: true);
        open.Margin = new Thickness(0, 14, 0, 0);
        open.Click += (_, _) => host.Open("sys:Модули программы");
        col.Children.Add(open);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        var card = Bits.CardBox(g, new Thickness(20, 18, 20, 18));
        card.Margin = new Thickness(0, 20, 0, 0);
        return card;
    }

    // ================================================================== как выглядит
    private Border StageCard()
    {
        var col = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Label(L.T("Как выглядит"));
        label.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(label);
        var (seg, items) = Bits.Seg("cap-preview", L.T("язычок"), L.T("раскрыта"), L.T("уведомление"));
        Grid.SetColumn(seg, 1);
        head.Children.Add(seg);
        col.Children.Add(head);

        stage = new CapsuleStage(S) { Margin = new Thickness(0, 12, 0, 0) };
        stage.Dragged += x => { Capsule.SetX(S, x); Capsule.Changed(); ShowPill(); };
        col.Children.Add(stage);
        string[] modes = { "mini", "open", "note" };
        for (int i = 0; i < items.Length; i++)
        {
            string m = modes[i];
            items[i].IsChecked = m == stage.Mode;
            items[i].Checked += (_, _) => stage.Mode = m;
        }
        var note = Bits.Caption(L.T("Предпросмотр сразу меняется от размера, прозрачности и анимации; язычок можно тянуть мышью прямо здесь — так же, как на экране."));
        note.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(note);
        var card = Bits.CardBox(col, new Thickness(16, 14, 16, 14));
        card.Margin = new Thickness(0, 20, 0, 0);
        return card;
    }

    // ================================================================== вид + как открывается
    private Grid TwoCards()
    {
        var look = Card(L.T("Вид"),
            Row(L.T("Размер"), L.T("крупный — для 2K и 4K"),
                Seg("cap-size", Capsule.KSize, Capsule.Size(S), Apply, ("s", L.T("компакт")), ("m", L.T("обычный")), ("l", L.T("крупный")))),
            Row(L.T("Прозрачность"), null,
                Seg("cap-op", Capsule.KOpacity, S.Get(Capsule.KOpacity) is "90" or "80" ? S.Get(Capsule.KOpacity) : "100", Apply, ("100", "100 %"), ("90", "90 %"), ("80", "80 %"))),
            Row(L.T("Анимация"), null,
                Seg("cap-anim", Capsule.KAnim, S.Get(Capsule.KAnim) is "fast" or "off" ? S.Get(Capsule.KAnim) : "smooth", () => { Capsule.Changed(); stage?.Replay(); },
                    ("smooth", L.T("плавная")), ("fast", L.T("быстрая")), ("off", L.T("без")))),
            Row(L.T("Место"), L.T("тяните язычок мышью вдоль края"), Center()));

        var open = Card(L.T("Как открывается и когда прячется"),
            Row(L.T("Раскрываться при наведении мыши"), null, Flag(L.T("Раскрываться при наведении мыши"), Capsule.KHover)),
            Row(L.T("Карточка открывается"), null,
                Seg("cap-open", Capsule.KOpen, Capsule.DoubleClick(S) ? "double" : "click", Apply, ("click", L.T("щелчком")), ("double", L.T("двойным")))),
            HotkeyRow(),
            Row(L.T("Прятать в полноэкранных окнах"), L.T("В игре капсула прячется всегда. Включено — прячется и над окном на весь экран на своём мониторе; окно на другом мониторе её не прячет."), Flag(L.T("Прятать в полноэкранных окнах"), Capsule.KFull)),
            Row(L.T("Переходить на монитор с мышью"), null, Flag(L.T("Переходить на монитор с мышью"), Capsule.KFollow)));

        var g = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(open, 2);
        g.Children.Add(look); g.Children.Add(open);
        return g;
    }

    private Button Center()
    {
        var b = Bits.Button(L.T("В центр"));
        b.Margin = new Thickness(0);
        b.Click += (_, _) => { Capsule.SetX(S, 0.5); Capsule.Changed(); stage?.MoveTo(0.5); ShowPill(); };
        return b;
    }

    // ================================================================== сочетание клавиш
    private Border HotkeyRow()
    {
        keyCaps = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        keyChange = Link(L.T("изменить"), accent: true);
        keyChange.Click += (_, _) => StartCapture();
        keyChange.PreviewKeyDown += Capture;
        keyChange.LostKeyboardFocus += (_, _) => StopCapture(null);
        keyOff = Link(L.T("выключить"));
        keyOff.Click += (_, _) => Save("-");
        keyDefault = Link(L.T("сбросить"));
        keyDefault.ToolTip = "Ctrl + Alt + P";
        keyDefault.Click += (_, _) => Save("");
        var links = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        links.Children.Add(keyChange); links.Children.Add(keyOff); links.Children.Add(keyDefault);
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(keyCaps); right.Children.Add(links);
        keyNote = Bits.Caption("");
        keyNote.Margin = new Thickness(0, 4, 0, 0);
        var row = Row(L.T("Сочетание клавиш"), null, right, keyNote);
        ShowKey(null);
        return row;
    }

    private void ShowKey(string error)
    {
        var hk = Capsule.Hotkey(S);
        keyCaps.Children.Clear();
        if (capturing) keyCaps.Children.Add(Plain(L.T("Нажмите сочетание…")));
        else if (hk.IsEmpty) keyCaps.Children.Add(Plain(L.T("не задано")));
        else
        {
            var parts = hk.Text.Split(" + ");
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) keyCaps.Children.Add(Plain("+", 5));
                keyCaps.Children.Add(Cap(parts[i]));
            }
        }
        string saved = S.Get(Capsule.KHotkey) ?? "";
        keyOff.Visibility = saved == "-" ? Visibility.Collapsed : Visibility.Visible;
        keyDefault.Visibility = saved == "" ? Visibility.Collapsed : Visibility.Visible;
        keyNote.Text = error ?? (hk.IsEmpty ? L.T("Сочетание выключено: карточка открывается только щелчком по капсуле.") : "");
        keyNote.Visibility = string.IsNullOrEmpty(keyNote.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Border Cap(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        var b = new Border { Child = t, BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(7, 1, 7, 2), MinWidth = 24, CornerRadius = new CornerRadius(4) };
        b.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        b.SetResourceReference(Border.BackgroundProperty, "Track");
        return b;
    }

    private static TextBlock Plain(string text, double gap = 0)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(gap, 0, gap, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        return t;
    }

    private void StartCapture()
    {
        if (capturing) return;
        capturing = true;
        Capsule.SuspendHotkey(true);
        ShowKey(null);
        keyChange.Focus();
    }

    private void StopCapture(string error)
    {
        if (!capturing) return;
        capturing = false;
        Capsule.SuspendHotkey(false);
        if (keyCaps != null) ShowKey(error);
    }

    private void Capture(object sender, KeyEventArgs e)
    {
        if (!capturing) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { StopCapture(null); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;   // ждём основную клавишу
        int vk = KeyInterop.VirtualKeyFromKey(key);
        var token = SoundHotkey.Keys.FirstOrDefault(k => k.Vk == vk).Token;
        if (token == null) { keyNote.Text = L.T("Эту клавишу назначить нельзя: подойдут F1–F12, буквы, цифры и цифровой блок."); keyNote.Visibility = Visibility.Visible; return; }
        var m = Keyboard.Modifiers;
        bool win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
        var hk = new SoundHotkey(m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Alt), m.HasFlag(ModifierKeys.Shift), win, token);
        if (hk.Problem() is { } problem) { keyNote.Text = problem; keyNote.Visibility = Visibility.Visible; return; }
        Save(hk.ToString());
    }

    private void Save(string value)
    {
        bool was = capturing;
        capturing = false;
        if (was) Capsule.SuspendHotkey(false);
        S.Set(Capsule.KHotkey, value);
        S.Save();
        ShowKey(Capsule.ApplyHotkey());
    }

    // ================================================================== что показывать
    private Border TilesCard()
    {
        var col = new StackPanel();
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(Label(L.T("Что показывать")));
        count = Bits.Caption("");
        count.TextWrapping = TextWrapping.NoWrap;
        count.TextTrimming = TextTrimming.CharacterEllipsis;
        count.HorizontalAlignment = HorizontalAlignment.Right;
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        col.Children.Add(head);

        var tabs = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -8, 0) };
        foreach (var (id, title) in CapsuleStage.Tabs) tabs.Children.Add(Tile(id, L.T(title)));
        col.Children.Add(Sub(L.T("Вкладки карточки — «Главное» есть всегда")));
        col.Children.Add(tabs);
        var sums = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -8, 0) };
        foreach (var (id, title) in CapsuleStage.Sums)
            sums.Children.Add(Tile(id, id == "sum.disk" ? L.F(title, CapsuleStage.SystemDrive()) : L.T(title)));
        col.Children.Add(Sub(L.T("Показатели — в шапке карточки и при наведении на капсулу")));
        col.Children.Add(sums);
        var note = Bits.Caption(L.T("Свои программы в карточке: «+ Добавить программу» в блоке «Перед игрой» на «Главном», а когда программы уже закреплены — «+» в их ряду; убрать — правой кнопкой мыши по значку."));
        note.Margin = new Thickness(0, 4, 0, 0);
        col.Children.Add(note);
        ShowCount();
        var card = Bits.CardBox(col, new Thickness(16, 14, 16, 14));
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    private void ShowCount()
    {
        int n = CapsuleStage.Tabs.Count(t => CapsuleStage.IsOn(S, t.Id));
        count.Text = L.F("щелчок — включить или выключить · вкладок {0} из {1}", n, CapsuleStage.Tabs.Length);
    }

    private static TextBlock Sub(string text)
    {
        var t = Bits.Caption(text);
        t.Margin = new Thickness(0, 2, 0, 8);
        return t;
    }

    /// <summary>Плитка-флажок (стиль PkTileCheck): значок и название; отмеченная — рамка и значок акцентом, снятая — приглушена.</summary>
    private CheckBox Tile(string id, string title)
    {
        var (kind, geo) = CapsuleStage.IconOf(this, id);
        var icon = new GameIcon { Box = 26, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (geo != null) icon.Geometry = geo; else icon.Kind = kind;
        var text = new TextBlock { Text = title, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var face = new DockPanel { MinHeight = 26 };
        DockPanel.SetDock(icon, Dock.Left);
        face.Children.Add(icon); face.Children.Add(text);
        var t = new CheckBox { Content = face, IsChecked = CapsuleStage.IsOn(S, id), Margin = new Thickness(0, 0, 8, 8) };
        t.SetResourceReference(StyleProperty, "PkTileCheck");
        System.Windows.Automation.AutomationProperties.SetName(t, title);
        if (id == "main") { t.IsEnabled = false; t.ToolTip = L.T("«Главное» есть всегда"); }
        void Paint()
        {
            bool c = t.IsChecked == true;
            icon.Tone = c ? PkKind.Accent : PkKind.Neutral;
            text.SetResourceReference(TextBlock.ForegroundProperty, c ? "Ink1" : "Ink3");
        }
        Paint();
        void Set(bool v)
        {
            Paint();
            if (id.StartsWith("sum.")) { S.SetBool("capsule." + id, v); S.Save(); }
            else Capsule.SetTabShown(S, id, v);
            ShowCount();
            Apply();
        }
        t.Checked += (_, _) => Set(true);
        t.Unchecked += (_, _) => Set(false);
        return t;
    }

    // ================================================================== уведомления
    private Border NotesCard()
    {
        var card = Card(L.T("Уведомления"),
            Row(L.T("Сколько держится уведомление"), L.T("Потом капсула сворачивается. Важное остаётся отметкой, пока его не откроют."),
                Seg("cap-note", Capsule.KNoteSec, Capsule.NoteSeconds(S).ToString(), Apply, ("3", L.T("3 с")), ("6", L.T("6 с")), ("10", L.T("10 с")))),
            Row(L.T("Загрузки Steam"), L.T("Сколько осталось скачать и примерно сколько ждать."), Flag(L.T("Загрузки Steam"), Capsule.KSteam)),
            Row(L.T("Музыка: новая песня"), L.T("Что играет и кнопки плеера."), Flag(L.T("Музыка: новая песня"), Capsule.KMusic)),
            Row(L.T("Выдвигать при новой песне"), L.T("«Реже» — из браузера не чаще раза в 10 минут: YouTube Shorts не выдвигают капсулу на каждое видео."),
                Seg("cap-musicpop", Capsule.KMusicPop, Capsule.MusicPop(S), Apply, ("calm", L.T("реже")), ("on", L.T("всегда")), ("off", L.T("нет")))),
            Row(L.T("Тихие часы"), L.T("С 23:00 до 8:00 — только важное."), Flag(L.T("Тихие часы"), Capsule.KQuiet)),
            Row(L.T("Загружать обложки игр из интернета"), L.T("Только картинки из магазина Steam по названию игры. Без этого — обложки из Steam на этом ПК и значки игр."), Flag(L.T("Загружать обложки игр из интернета"), GameCovers.KOnline)));
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    // ================================================================== свои программы: где показывать, где прятать
    private Border AppsCard()
    {
        var card = Card(L.T("Свои программы"),
            AppsRow(Capsule.KShowOver, L.T("Всегда показывать над"), L.T("Капсула видна над этими программами, даже на весь экран: браузер, офис.")),
            AppsRow(Capsule.KHideIn, L.T("Прятать в"), L.T("Капсула прячется, пока такая программа впереди, — как в игре. Для игр, которые Пульс ПК не узнал.")));
        if (card.Child is StackPanel col)
        {
            var note = Bits.Caption(L.T("«Добавить текущее окно» берёт окно, которое было впереди перед Пульс ПК: откройте нужную программу, вернитесь сюда и нажмите."));
            note.Margin = new Thickness(0, 0, 0, 12);
            col.Children.Add(note);
            col.Children.Add(PlayHiddenRow());
        }
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    /// <summary>Игры, скрытые крестиком на плитке «Играть»: × у названия возвращает игру.</summary>
    private Border PlayHiddenRow()
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Fill()
        {
            chips.Children.Clear();
            var list = Capsule.PlayHidden(S);
            if (list.Count == 0) chips.Children.Add(Plain(L.T("пусто")));
            foreach (var game in list) chips.Children.Add(Chip(game, () => { if (Capsule.ShowPlay(S, game)) S.Save(); Fill(); }));
        }
        Fill();
        // Строка встаёт после пояснения карточки, когда Card уже снял линию у последней: линия — сверху, снизу её нет.
        var row = Row(L.T("Скрытые в «Играть»"), L.T("Игры, убранные крестиком с плитки во вкладке «Играть». × — вернуть игру. Сессии и отчёты остаются."), new Border(), chips);
        row.BorderThickness = new Thickness(0, 1, 0, 0);
        return row;
    }

    /// <summary>Строка списка: название, пояснение, программы (× — убрать) и кнопка «Добавить текущее окно».</summary>
    private Border AppsRow(string key, string title, string sub)
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var note = Bits.Caption("");
        note.Margin = new Thickness(0, 4, 0, 0);
        note.Visibility = Visibility.Collapsed;
        var extra = new StackPanel();
        extra.Children.Add(chips); extra.Children.Add(note);
        var add = Bits.Button(L.T("Добавить текущее окно"));
        add.Margin = new Thickness(0);
        add.VerticalAlignment = VerticalAlignment.Center;
        void Fill()
        {
            chips.Children.Clear();
            var list = Capsule.Apps(S, key);
            if (list.Count == 0) chips.Children.Add(Plain(L.T("пусто")));
            foreach (var exe in list) chips.Children.Add(Chip(exe, () => { Capsule.RemoveApp(S, key, exe); Fill(); Apply(); }));
        }
        add.Click += (_, _) =>
        {
            string exe = Capsule.LastWindowExe;
            note.Visibility = Visibility.Visible;
            if (string.IsNullOrEmpty(exe)) { note.Text = L.T("Окна ещё не было: откройте нужную программу, вернитесь сюда и нажмите снова."); return; }
            if (Capsule.Apps(S, key).Contains(exe)) { note.Text = L.F("{0} уже в списке.", exe); return; }
            if (!Capsule.AddApp(S, key, exe)) { note.Text = L.F("Список полон: не больше {0} программ.", Capsule.AppsMax); return; }
            note.Text = L.F("Добавлено: {0}.", exe);
            AppsChanged?.Invoke();
            Apply();
        };
        AppsChanged += Fill;
        Fill();
        return Row(title, sub, add, extra);
    }

    /// <summary>Списки поменялись (программа могла переехать из одного в другой): обе строки перерисовываются.</summary>
    private event Action AppsChanged;

    private static Border Chip(string text, Action remove)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var t = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        row.Children.Add(t);
        var x = new Button { Content = "×", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("Убрать") };
        x.SetResourceReference(StyleProperty, "Link");
        System.Windows.Automation.AutomationProperties.SetName(x, L.F("Убрать {0}", text));
        x.Click += (_, _) => remove();
        row.Children.Add(x);
        var b = new Border { Child = row, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 2, 8, 2), Margin = new Thickness(0, 0, 6, 6) };
        b.SetResourceReference(Border.BorderBrushProperty, "Line");
        b.SetResourceReference(Border.BackgroundProperty, "Track");
        return b;
    }

    // ================================================================== выключить
    /// <summary>«Выключить капсулу» прямо здесь (п. 42: люди не находили «Модули программы»).</summary>
    private Border TurnOffCard()
    {
        var off = Bits.Button(L.T("Выключить капсулу"));
        off.Margin = new Thickness(0);
        off.VerticalAlignment = VerticalAlignment.Center;
        off.Click += (_, _) =>
        {
            Capsule.TurnOff(S);
            Build();
        };
        var card = Card(L.T("Выключить"),
            Row(L.T("Выключить капсулу"), L.T("Уведомления снова пойдут в трей. Включить обратно — «Система» → «Модули программы» → «Капсула»."), off));
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    // ================================================================== детали
    private static TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(StyleProperty, "Label");
        return t;
    }

    private static Button Link(string text, bool accent = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(StyleProperty, "Link");
        if (accent) b.SetResourceReference(ForegroundProperty, "Accent");
        return b;
    }

    /// <summary>Карточка с подписью сверху и строками настроек через тонкую линию.</summary>
    private static Border Card(string label, params Border[] rows)
    {
        var col = new StackPanel();
        var l = Label(label);
        l.Margin = new Thickness(0, 0, 0, 2);
        col.Children.Add(l);
        foreach (var r in rows) col.Children.Add(r);
        if (rows.Length > 0) rows[^1].BorderThickness = new Thickness(0);
        return Bits.CardBox(col, new Thickness(18, 14, 18, 4));
    }

    /// <summary>Строка настройки: слева название (и пояснение), справа переключатель; узко — переключатель под названием.</summary>
    private static Border Row(string title, string sub, UIElement control, UIElement extra = null)
    {
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = title };
        t.SetResourceReference(StyleProperty, "RowTitle");
        t.FontSize = 13.5;
        left.Children.Add(t);
        if (!string.IsNullOrEmpty(sub))
        {
            var c = Bits.Caption(sub);
            c.Margin = new Thickness(0, 2, 0, 0);
            left.Children.Add(c);
        }
        if (extra != null) left.Children.Add(extra);
        var row = new SetRow();
        row.Children.Add(left); row.Children.Add(control);
        var b = new Border { Child = row, Padding = new Thickness(0, 11, 0, 11), BorderThickness = new Thickness(0, 0, 0, 1) };
        b.SetResourceReference(Border.BorderBrushProperty, "Line");
        return b;
    }

    private Border Seg(string group, string key, string current, Action changed, params (string Value, string Text)[] options)
    {
        var (box, items) = Bits.Seg(group, options.Select(o => o.Text).ToArray());
        for (int i = 0; i < items.Length; i++)
        {
            string v = options[i].Value;
            items[i].IsChecked = v == current;
            items[i].Checked += (_, _) => { S.Set(key, v); S.Save(); changed(); };
        }
        return box;
    }

    private CheckBox Flag(string name, string key)
    {
        var t = Bits.Toggle(name, S.GetBool(key, true));
        t.VerticalAlignment = VerticalAlignment.Center;
        // Bits.Toggle включает флажок после загрузки (событие Checked): одинаковое значение не пишется.
        void Set(bool v) { if (S.GetBool(key, true) == v) return; S.SetBool(key, v); S.Save(); Apply(); }
        t.Checked += (_, _) => Set(true);
        t.Unchecked += (_, _) => Set(false);
        return t;
    }

    /// <summary>
    /// Две части строки: [0] — название, [1] — переключатель справа. Если переключателю рядом с названием тесно
    /// (половинная карточка на узком окне), он уходит под название — подписи не обрезаются.
    /// </summary>
    private sealed class SetRow : Panel
    {
        private const double Gap = 16, MinLeft = 120;
        private bool stacked;

        protected override Size MeasureOverride(Size available)
        {
            if (InternalChildren.Count < 2) return new Size(0, 0);
            UIElement left = InternalChildren[0], right = InternalChildren[1];
            right.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = double.IsInfinity(available.Width) ? 600 : available.Width;
            double rw = right.DesiredSize.Width;
            stacked = w - rw - Gap < MinLeft;
            if (stacked)
            {
                left.Measure(new Size(w, double.PositiveInfinity));
                right.Measure(new Size(w, double.PositiveInfinity));
                return new Size(w, left.DesiredSize.Height + 8 + right.DesiredSize.Height);
            }
            left.Measure(new Size(w - rw - Gap, double.PositiveInfinity));
            return new Size(w, Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            if (InternalChildren.Count < 2) return final;
            UIElement left = InternalChildren[0], right = InternalChildren[1];
            double rw = Math.Min(right.DesiredSize.Width, final.Width), rh = right.DesiredSize.Height, lh = left.DesiredSize.Height;
            if (stacked)
            {
                left.Arrange(new Rect(0, 0, final.Width, lh));
                right.Arrange(new Rect(0, lh + 8, rw, rh));
                return final;
            }
            double h = Math.Max(lh, rh);
            left.Arrange(new Rect(0, (h - lh) / 2, Math.Max(0, final.Width - rw - Gap), lh));
            right.Arrange(new Rect(final.Width - rw, (h - rh) / 2, rw, rh));
            return final;
        }
    }
}
