using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Оверлей»: включатель и клавиша, для каких игр настройка (общая или своя у игры), наборы вида с живыми
/// миниатюрами, что показывать и в каком порядке, где стоять (8 точек и точный сдвиг перетаскиванием), раскраска,
/// подложка и подписи, «ещё настройки вида», полезные режимы и предпросмотр на тёмной, светлой и пёстрой сцене.
/// Это настройки самой программы (overlay.*): система не меняется, права администратора не нужны.
/// Настройки сохраняются только по действию пользователя, при открытии раздела ничего не пишется.
/// </summary>
public partial class OverlayPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    /// <summary>Общие настройки и вид для всех игр.</summary>
    private OverlayOptions options = new();
    /// <summary>Вид, который сейчас правится: общий (тот же объект, что options) или свой у игры editGame.</summary>
    private OverlayOptions look = new();
    private string editGame;
    private bool loading, alarm, moreOpen;
    private string scene = "dark";

    public OverlayPanel()
    {
        InitializeComponent();
        KeyBox.ItemsSource = SoundHotkey.Keys.Select(k => k.Title).ToList();
        Loaded += (_, _) => HookScroll();
        SizeChanged += (_, _) => Arrange();
    }

    public void Attach(PanelHost panelHost)
    {
        host = panelHost;
        // Оверлей включили или выключили в меню значка у часов, пока раздел открыт, — переключатель следует за ним.
        Overlay.Changed += () => host.Ui(() =>
        {
            if (Overlay.Ready && options.Enabled != Overlay.Enabled)
            {
                options.Enabled = Overlay.Enabled;
                loading = true;
                try { OnToggle.IsChecked = options.Enabled; } finally { loading = false; }
            }
            ShowState();
            if (antiCheatGame != (host.GameFeed?.Invoke()?.Game ?? "")) ShowAntiCheat();
        });
        // Выбор поменяли здесь, в отчёте или в «Установленных программах» — строки следуют за ним.
        CautiousMode.Changed += () => host.Ui(ShowAntiCheat);
        // Опрос заряда закончился: «сам» — галочка следует за тем, нашлось ли устройство с зарядом.
        DeviceBattery.Changed += () => host.Ui(() =>
        {
            if (look.Battery == null) BuildItems();
            UpdatePreview();
            ShowState();
        });
    }

    public void Shown()
    {
        if (host == null) return;
        // Служба знает текущие настройки (в том числе после переключения в меню у часов); без неё (снимок раздела) — из настроек.
        options = Overlay.Ready ? Overlay.Current : OverlayOptions.Load(host.Settings);
        editGame = null;
        look = options;
        loading = true;
        try
        {
            OnToggle.IsChecked = options.Enabled;
            AlwaysToggle.IsChecked = options.Always;
            var hk = options.Hotkey;
            ModCtrl.IsChecked = hk.Ctrl; ModAlt.IsChecked = hk.Alt; ModShift.IsChecked = hk.Shift; ModWin.IsChecked = hk.Win;
            SelectKey(hk.Key);
        }
        finally { loading = false; }
        FpsNote.Text = host.Admin
            ? L.T("FPS, 1 % и график времени кадра есть, только когда программа записывает кадры: включено «Записывать FPS в играх» в меню значка у часов и игра не в осторожном режиме. Иначе в их ячейках будет «—».")
            : L.T("Программа запущена без прав администратора: кадры не записываются, поэтому FPS, 1 % и график времени кадра будут «—». Остальное оверлей покажет.");
        BuildAll();
        ShowState();
        AntiCheatResult.Visibility = Visibility.Collapsed;
        ShowAntiCheat();
        FsoResult.Visibility = Visibility.Collapsed;
        UpdateFso();
    }

    /// <summary>Перестроить все выборы под текущий вид (после смены игры, набора или открытия раздела).</summary>
    private void BuildAll()
    {
        loading = true;
        try
        {
            BuildProfiles();
            BuildPresets();
            BuildItems();
            BuildPoints();
            BuildChoices();
            BuildModes();
        }
        finally { loading = false; }
        UpdatePreview();
    }

    // ───────── оптимизация во весь экран ─────────

    private FullscreenOpt.Status fso = new();

    /// <summary>Выключена ли «оптимизация во весь экран» (тогда поверх полноэкранной игры оверлей не виден) и есть ли что вернуть.</summary>
    private void UpdateFso()
    {
        fso = FullscreenOpt.Read();
        // Снимок раздела (--window-shots с подставной папкой данных): пример, как выглядит блок, без изменения реестра.
        if (Environment.GetEnvironmentVariable("PULSEPC_DATA") != null && Environment.GetEnvironmentVariable("PULSEPC_FSO_DEMO") == "1")
            fso = new FullscreenOpt.Status { Apps = { new FullscreenOpt.AppFlag(false, @"C:\Games\Counter-Strike Global Offensive\csgo.exe", "~ DISABLEDXMAXIMIZEDWINDOWEDMODE") } };
        bool backup = FullscreenOpt.HasBackup(host.Settings);
        FsoBlock.Visibility = fso.AnyOff || backup ? Visibility.Visible : Visibility.Collapsed;
        BtnFsoRestore.Visibility = backup ? Visibility.Visible : Visibility.Collapsed;
        BtnFso.Visibility = fso.AnyOff ? Visibility.Visible : Visibility.Collapsed;
        FsoMarker.Level = fso.AnyOff ? Severity.Warn : Severity.Ok;
        if (!fso.AnyOff)
        {
            FsoText.Text = L.T("«Оптимизация во весь экран» включена — оверлей виден и в полноэкранных играх. Программа включала её обратно; прежние настройки сохранены.");
            return;
        }
        var where = new List<string>();
        if (fso.GlobalOff) where.Add(L.T("для всех игр (настройка Windows)"));
        if (fso.Apps.Count > 0) where.Add(L.F("в свойствах: {0}", string.Join(", ", fso.Apps.Select(a => "«" + a.Title + "»").Distinct())));
        FsoText.Text = L.F("Выключена «оптимизация во весь экран» — {0}. Тогда игра в полноэкранном режиме забирает экран целиком, и поверх неё Windows оверлей не показывает. Программа может включить оптимизацию обратно: FPS от этого не меняется, прежние настройки сохранятся, вернуть их можно здесь же.",
            string.Join("; ", where));
        BtnFso.Content = !fso.GlobalOff && fso.Apps.Select(a => a.Exe.ToLowerInvariant()).Distinct().Count() == 1
            ? L.F("Показывать оверлей в «{0}»", fso.Apps[0].Title)
            : L.T("Показывать оверлей в этих играх");
        BtnFso.IsEnabled = host.Admin || !fso.NeedsAdmin;
    }

    private void Fso_Click(object sender, RoutedEventArgs e)
    {
        bool global = fso.GlobalOff;
        string error = FullscreenOpt.Fix(fso, host.Settings, host.Admin);
        UpdateFso();
        FsoResult.Text = error != null ? L.F("Не всё удалось изменить: {0}", error)
            : global ? L.T("Готово. Перезапустите игру; для всех игр настройка заработает после выхода из Windows и входа снова.")
            : L.T("Готово. Перезапустите игру — оверлей будет виден и в полноэкранном режиме.");
        FsoResult.Visibility = Visibility.Visible;
    }

    private void FsoRestore_Click(object sender, RoutedEventArgs e)
    {
        string error = FullscreenOpt.Restore(host.Settings, host.Admin);
        UpdateFso();
        FsoResult.Text = error != null ? L.F("Не всё удалось вернуть: {0}", error) : L.T("Вернул как было. Изменения заработают после перезапуска игры.");
        FsoResult.Visibility = Visibility.Visible;
    }

    // ───────── состояние ─────────

    private void ShowState()
    {
        var state = Overlay.State;
        // Служба не запущена (снимок раздела) — по настройке.
        if (state == OverlayState.Off && options.Enabled) state = OverlayState.NoGame;
        State.Text = Overlay.StateText(state, Overlay.Game, options.Hotkey, Overlay.Exclusive);
        var exclusiveGames = Overlay.ExclusiveGames;
        ExclusiveNote.Visibility = exclusiveGames.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (exclusiveGames.Count > 0)
            ExclusiveText.Text = L.F("Мог быть не виден в {0}: игра шла в исключительном полноэкранном режиме, а поверх него Windows может не показывать другие окна. Если оверлея не было видно, включите в настройках игры режим экрана «Без рамки» или «Полноэкранный в окне». Встраиваться в саму игру программа не будет: это риск для античитов.",
                string.Join(", ", exclusiveGames.Select(g => "«" + g + "»")));
        string problem = Overlay.HotkeyProblem;
        HotkeyNow.Text = problem ?? (options.Cycle
            ? L.F("Сейчас: {0}. Во время игры по кругу: всё → только FPS → спрятан. Настройку не выключает. Сочетание занято, только пока окно игры на переднем плане — в других программах оно свободно.", options.Hotkey.Text)
            : L.F("Сейчас: {0}. Показывает и прячет оверлей во время игры, настройку не выключает. Сочетание занято, только пока окно игры на переднем плане — в других программах оно свободно.", options.Hotkey.Text));
        HotkeyNow.Foreground = (Brush)FindResource(problem != null ? "Warn" : "Ink2");
        NothingChosen.Visibility = look.WithBattery(BatteryShown).Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var known = DeviceBattery.ForOverlay();
        BatteryNote.Text = known.Length > 0
            ? L.F("Заряд: до трёх устройств, самые разряженные первыми. Сейчас найдено с зарядом: {0}.", string.Join(", ", known.Select(d => d.Name + " — " + DeviceBattery.PercentText(d))))
            : DeviceBattery.LastScan == DateTime.MinValue
                ? L.T("Заряд: до трёх устройств, самые разряженные первыми. Показывается, только если заряд хоть одного устройства известен.")
                : L.T("Заряд: сейчас ни одно устройство не сообщает заряд — ячейки не будет. Подробности — в разделе «Заряд устройств».");
    }

    /// <summary>Заряд в табличке: «сам» — если программа уже нашла устройство с зарядом.</summary>
    private bool BatteryShown => look.BatteryOn(DeviceBattery.AnyKnown);

    // ───────── FPS в играх с античитом ─────────

    private string antiCheatGame = "";
    private string confirmFor;

    /// <summary>Идущая игра и записанные, где FPS не пишется из-за осторожного режима (или его разрешил человек): по строке с кнопкой.</summary>
    private void ShowAntiCheat()
    {
        if (host == null) return;
        string now = host.GameFeed?.Invoke()?.Game ?? "";
        antiCheatGame = now;
        // Снимок раздела: как выглядит подтверждение.
        if (Environment.GetEnvironmentVariable("PULSEPC_DATA") != null && Environment.GetEnvironmentVariable("PULSEPC_OVERLAY_CONFIRM") is { Length: > 0 } c) confirmFor = c;
        var names = new List<string>();
        if (now.Length > 0) names.Add(now);
        foreach (var s in host.Sessions()) if (!string.IsNullOrWhiteSpace(s.Game)) names.Add(s.Game);
        AntiCheatRows.Children.Clear();
        foreach (string game in names.GroupBy(AntiCheat.Norm).Select(g => g.First()))
        {
            // У идущей игры — решение самой записи: античит мог найтись по её папке.
            bool running = now.Length > 0 && game == now;
            var d = running && CautiousMode.Current is { } cur && cur.Game.Length > 0 ? cur : CautiousMode.For(game);
            var chosen = CautiousMode.For(game);
            if (chosen.By != d.By) d = chosen;
            if (!d.Cautious && d.By == "auto") continue;
            AntiCheatRows.Children.Add(AntiCheatRow(game, d, running));
            if (confirmFor == game && d.Cautious) AntiCheatRows.Children.Add(AntiCheatConfirm(game, running));
            if (AntiCheatRows.Children.Count >= 12) break;
        }
        AntiCheatBlock.Visibility = AntiCheatRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement AntiCheatRow(string game, CautiousDecision d, bool running)
    {
        var row = new Border { Style = (Style)FindResource("ChoiceRow") };
        var g = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = running ? L.F("{0} · идёт сейчас", game) : game, Style = (Style)FindResource("RowTitle"), TextWrapping = TextWrapping.Wrap });
        string ac = d.AntiCheat?.Name ?? "";
        string state = d.Cautious
            ? d.By == "manual" || ac == "" ? L.T("FPS не записывается — вы выключили его для этой игры. В оверлее «—».")
                                           : L.F("Античит {0}: FPS не записывается, в оверлее «—».", ac)
            : ac != "" ? L.F("Античит {0}. FPS записывается — вы разрешили.", ac) : L.T("FPS записывается — вы разрешили.");
        text.Children.Add(new TextBlock { Text = state, Style = (Style)FindResource("Body"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        g.Children.Add(text);
        var b = new Button
        {
            Content = d.Cautious ? L.T("Записывать FPS в этой игре") : L.T("Не записывать FPS"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 2, 0),
        };
        if (!d.Cautious) b.Style = (Style)FindResource("Link");
        AutomationProperties.SetName(b, b.Content + ": " + game);
        b.Click += (_, _) =>
        {
            if (d.Cautious) { confirmFor = confirmFor == game ? null : game; ShowAntiCheat(); return; }
            CautiousMode.Choose(game, true);
            Say(running ? L.F("«{0}»: FPS больше не записывается, запись остановится через несколько секунд.", game) : L.F("«{0}»: FPS не будет записываться.", game));
        };
        Grid.SetColumn(b, 1);
        g.Children.Add(b);
        row.Child = g;
        return row;

        void Say(string t) { confirmFor = null; ShowAntiCheat(); AntiCheatResult.Text = t; AntiCheatResult.Visibility = Visibility.Visible; }
    }

    private FrameworkElement AntiCheatConfirm(string game, bool running)
    {
        var box = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 8, 0, 10) };
        box.SetResourceReference(Border.BackgroundProperty, "Raised");
        box.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        box.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
        var panel = new StackPanel();
        var t = new TextBlock { Text = CautiousMode.ConfirmFullText(game), Style = (Style)FindResource("Body"), TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        panel.Children.Add(t);
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = L.T("Записывать FPS"), Margin = new Thickness(0, 0, 10, 0) };
        ok.Click += (_, _) =>
        {
            confirmFor = null;
            CautiousMode.Choose(game, false);
            ShowAntiCheat();
            AntiCheatResult.Text = !host.Admin ? L.F("«{0}»: FPS разрешён. Чтобы он записывался, запустите Пульс ПК от имени администратора.", game)
                : !host.Settings.RecordFps ? L.F("«{0}»: FPS разрешён, но запись FPS выключена целиком — включите «Записывать FPS в играх» в меню значка у часов.", game)
                : running ? L.F("«{0}»: FPS появится в оверлее через несколько секунд.", game)
                : L.F("«{0}»: FPS будет записываться со следующего запуска игры.", game);
            AntiCheatResult.Visibility = Visibility.Visible;
        };
        var cancel = new Button { Content = L.T("Отмена") };
        cancel.Click += (_, _) => { confirmFor = null; ShowAntiCheat(); };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        box.Child = panel;
        return box;
    }

    // ───────── для каких игр ─────────

    private void BuildProfiles()
    {
        ProfilePills.Children.Clear();
        AddPill(ProfilePills, "OvProfile", "", L.T("всех игр"), editGame == null, _ => SelectGame(null));
        foreach (var g in OverlayOptions.GamesWithLook(host.Settings))
            AddPill(ProfilePills, "OvProfile", g, g, editGame != null && OverlayOptions.GameKey(g) == OverlayOptions.GameKey(editGame), t => SelectGame(t));
        // Игры, которые можно настроить отдельно: из записанных сессий и идущая сейчас.
        var have = OverlayOptions.GamesWithLook(host.Settings).Select(OverlayOptions.GameKey).ToHashSet();
        var games = new List<string>();
        if (Overlay.Game is { Length: > 0 } now) games.Add(now);
        foreach (var s in host.Sessions()) if (!string.IsNullOrWhiteSpace(s.Game)) games.Add(s.Game);
        var list = games.Where(g => !have.Contains(OverlayOptions.GameKey(g))).GroupBy(OverlayOptions.GameKey).Select(g => g.First()).Take(40).ToList();
        AddGameBox.ItemsSource = new[] { L.T("Свой вид для игры…") }.Concat(list).ToList();
        AddGameBox.SelectedIndex = 0;
        AddGameBox.IsEnabled = list.Count > 0;
        BtnResetGame.Visibility = editGame != null ? Visibility.Visible : Visibility.Collapsed;
        ProfileNote.Text = editGame != null
            ? L.F("Ниже — вид оверлея только для «{0}». Клавиша, «показывать всегда», привязка, частота и полезные режимы — общие для всех игр.", editGame)
            : list.Count == 0 && have.Count == 0
                ? L.T("Свой вид можно сделать для любой игры, которую программа уже записывала. Пока таких игр нет.")
                : L.T("Свой вид для отдельной игры — только если сами его создали. «Сбросить к общим» возвращает как у всех.");
    }

    private void SelectGame(string game)
    {
        if (loading) return;
        editGame = string.IsNullOrEmpty(game) ? null : game;
        look = editGame == null ? options : OverlayOptions.ForGame(host.Settings, options, editGame);
        if (editGame != null && ReferenceEquals(look, options)) look = options.Clone();
        BuildAll();
        ShowState();
    }

    private void AddGame_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || AddGameBox.SelectedIndex <= 0 || host == null) return;
        string game = AddGameBox.SelectedItem as string;
        // Свой вид начинается с общего: дальше его можно менять, не задевая остальные игры.
        OverlayOptions.SaveForGame(host.Settings, game, options);
        SaveSettings();
        Overlay.Apply(options);
        SelectGame(game);
        Say(L.F("У «{0}» теперь свой вид оверлея. Пока он такой же, как у всех, — меняйте ниже.", game));
    }

    private void ResetGame_Click(object sender, RoutedEventArgs e)
    {
        if (editGame == null) return;
        string game = editGame;
        OverlayOptions.ResetGame(host.Settings, game);
        SaveSettings();
        Overlay.Apply(options);
        SelectGame(null);
        Say(L.F("У «{0}» снова вид как у всех игр.", game));
    }

    // ───────── наборы ─────────

    private void BuildPresets()
    {
        PresetTiles.Children.Clear();
        bool custom = look.IsCustom;
        foreach (string id in OverlayOptions.Presets)
            PresetTiles.Children.Add(PresetTile(id, OverlayOptions.PresetName(id), OverlayOptions.PresetLook(id), !custom && look.Preset == id));
        if (custom)
            PresetTiles.Children.Add(PresetTile("custom", L.F("Свой (на основе «{0}»)", OverlayOptions.PresetName(look.Preset)), look, true));
    }

    private RadioButton PresetTile(string id, string name, OverlayOptions o, bool selected)
    {
        var p = o.Clone();
        p.ColorBlind = options.ColorBlind;
        var view = new OverlayView { IsHitTestVisible = false };
        view.Show(OverlayReading.Sample(3), p.WithBattery(false));
        var scene = new Grid { Width = 176, Height = 74, ClipToBounds = true, Background = SceneBrush("dark") };
        scene.Children.Add(new Viewbox { Child = view, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
        var label = new TextBlock { Text = name, Style = (Style)FindResource("Body"), Foreground = (Brush)FindResource("Ink1"), Margin = new Thickness(2, 6, 2, 0), MaxWidth = 176, TextTrimming = TextTrimming.CharacterEllipsis };
        var stack = new StackPanel();
        stack.Children.Add(scene);
        stack.Children.Add(label);
        var rb = new RadioButton { Style = (Style)FindResource("PresetTile"), GroupName = "OvPreset", Content = stack, IsChecked = selected, Tag = id };
        AutomationProperties.SetName(rb, name);
        rb.Click += (_, _) =>
        {
            if (loading || id == "custom") return;
            look.ApplyPreset(id);
            Commit();
            BuildAll();
        };
        return rb;
    }

    // ───────── что показывать ─────────

    private static string ItemTitle(OverlayItem i) => i switch
    {
        OverlayItem.Fps => L.T("FPS сейчас"),
        OverlayItem.Low1 => L.T("Худший 1 % кадров за последние 30 с"),
        OverlayItem.FrameGraph => L.T("График времени кадра за 10 с"),
        OverlayItem.Gpu => L.T("Видеокарта: загрузка и температура"),
        OverlayItem.Cpu => L.T("Процессор: загрузка и температура (если запущен MSI Afterburner или HWiNFO)"),
        OverlayItem.Vram => L.T("Видеопамять: сколько занято"),
        OverlayItem.Ping => L.T("Пинг: до сервера игры, если он известен, иначе до интернета"),
        OverlayItem.Clock => L.T("Время"),
        _ => L.T("Заряд устройств: гарнитура, мышь, клавиатура, геймпад"),
    };

    /// <summary>Строки: сначала отмеченные в своём порядке, потом остальные; заряд — всегда последний.</summary>
    private void BuildItems()
    {
        ItemsList.Children.Clear();
        var order = look.Items.Where(i => i != OverlayItem.Battery).ToList();
        order.AddRange(Enum.GetValues<OverlayItem>().Where(i => i != OverlayItem.Battery && !order.Contains(i)));
        foreach (var item in order) ItemsList.Children.Add(ItemRow(item, look.Has(item), movable: look.Has(item)));
        ItemsList.Children.Add(ItemRow(OverlayItem.Battery, BatteryShown, movable: false));
    }

    private FrameworkElement ItemRow(OverlayItem item, bool on, bool movable)
    {
        var grid = new Grid { Background = Brushes.Transparent, Focusable = true, FocusVisualStyle = (Style)FindResource("FocusDash"), Tag = item };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var handle = new TextBlock
        {
            Text = movable ? "⋮⋮" : "", Foreground = (Brush)FindResource("Ink3"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            Cursor = movable ? Cursors.SizeNS : null, Background = Brushes.Transparent, ToolTip = movable ? L.T("Перетащите, чтобы поменять порядок") : null,
        };
        var cb = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 0) };
        AutomationProperties.SetName(cb, ItemTitle(item));
        cb.Click += (_, _) => { look.SetChecked(item, cb.IsChecked == true); Commit(); BuildItems(); BuildPresets(); ShowState(); };
        var name = new TextBlock { Text = ItemTitle(item), Style = (Style)FindResource("Body"), Foreground = (Brush)FindResource("Ink1"), Margin = new Thickness(10, 0, 0, 0), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        name.MouseLeftButtonUp += (_, _) => { cb.IsChecked = cb.IsChecked != true; look.SetChecked(item, cb.IsChecked == true); Commit(); BuildItems(); BuildPresets(); ShowState(); };
        Grid.SetColumn(cb, 1); Grid.SetColumn(name, 2);
        grid.Children.Add(handle); grid.Children.Add(cb); grid.Children.Add(name);
        if (movable)
        {
            var arrows = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            arrows.Children.Add(ArrowButton("▲", L.T("Выше"), () => MoveItem(item, -1)));
            arrows.Children.Add(ArrowButton("▼", L.T("Ниже"), () => MoveItem(item, +1)));
            Grid.SetColumn(arrows, 3);
            grid.Children.Add(arrows);
            handle.MouseLeftButtonDown += (_, e) => { dragItem = item; DragDrop.DoDragDrop(handle, item.ToString(), DragDropEffects.Move); dragItem = null; e.Handled = true; };
            grid.AllowDrop = true;
            grid.DragOver += (_, e) => { e.Effects = dragItem != null ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            grid.Drop += (_, e) =>
            {
                if (dragItem is not { } from || from == item) return;
                int to = look.Items.IndexOf(item);
                if (to >= 0 && look.MoveTo(from, to)) { Commit(); BuildItems(); BuildPresets(); FocusRow(from); }
                e.Handled = true;
            };
            grid.KeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Alt) return;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Up) { MoveItem(item, -1); e.Handled = true; }
                else if (key == Key.Down) { MoveItem(item, +1); e.Handled = true; }
            };
        }
        return new Border { Style = (Style)FindResource("ChoiceRow"), Child = new Border { Padding = new Thickness(0, 7, 0, 7), Child = grid } };
    }

    private OverlayItem? dragItem;

    private Button ArrowButton(string text, string name, Action act)
    {
        var b = new Button { Style = (Style)FindResource("Link"), Content = text, Margin = new Thickness(10, 0, 0, 0), FontSize = 11, ToolTip = name };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => act();
        return b;
    }

    private void MoveItem(OverlayItem item, int delta)
    {
        if (!look.Move(item, delta)) return;
        Commit();
        BuildItems();
        BuildPresets();
        FocusRow(item);
    }

    private void FocusRow(OverlayItem item)
    {
        foreach (var row in ItemsList.Children.OfType<Border>())
            if (row.Child is Border inner && inner.Child is Grid g && g.Tag is OverlayItem i && i == item) { g.Focus(); return; }
    }

    // ───────── расположение ─────────

    private static string PointTitle(string c) => c switch
    {
        "tl" => L.T("слева сверху"), "tc" => L.T("сверху по центру"), "tr" => L.T("справа сверху"),
        "ml" => L.T("слева посередине"), "mr" => L.T("справа посередине"),
        "bl" => L.T("слева снизу"), "bc" => L.T("снизу по центру"), _ => L.T("справа снизу"),
    };

    private void BuildPoints()
    {
        PointGrid.Children.Clear();
        foreach (string c in new[] { "tl", "tc", "tr", "ml", "", "mr", "bl", "bc", "br" })
        {
            if (c.Length == 0) { PointGrid.Children.Add(new Border { Width = 30, Height = 20 }); continue; }
            var rb = new RadioButton { Style = (Style)FindResource("PointDot"), GroupName = "OvPoint", IsChecked = look.Corner == c, ToolTip = PointTitle(c), Tag = c };
            AutomationProperties.SetName(rb, PointTitle(c));
            rb.Click += (_, _) => { if (loading) return; look.Corner = c; look.OffsetX = 0; look.OffsetY = 0; Commit(); ShowPoint(); BuildPresets(); };
            PointGrid.Children.Add(rb);
        }
        ShowPoint();
    }

    private void ShowPoint()
    {
        PointName.Text = PointTitle(look.Corner);
        bool moved = look.OffsetX != 0 || look.OffsetY != 0;
        OffsetText.Text = moved
            ? L.F("Сдвиг от точки: {0}, {1} пикселей. Двигайте табличку мышью в предпросмотре.", Signed(look.OffsetX), Signed(look.OffsetY))
            : L.T("Точный сдвиг — перетащите табличку мышью в предпросмотре.");
        BtnResetOffset.Visibility = moved ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Signed(int v) => v > 0 ? "+" + v : v < 0 ? "−" + (-v) : "0";

    private void ResetOffset_Click(object sender, RoutedEventArgs e) { look.OffsetX = 0; look.OffsetY = 0; Commit(); ShowPoint(); }

    // ───────── выборы-«диапазоны» ─────────

    private void AddPill(WrapPanel panel, string group, string tag, string text, bool on, Action<string> act)
    {
        var rb = new RadioButton { Style = (Style)FindResource("Range"), GroupName = group, Tag = tag, Content = text, IsChecked = on };
        rb.Click += (_, _) => { if (!loading) act(tag); };
        panel.Children.Add(rb);
    }

    private void Choices(WrapPanel panel, string group, (string Tag, string Text)[] items, string current, Action<string> set)
    {
        panel.Children.Clear();
        foreach (var (tag, text) in items)
            AddPill(panel, group, tag, text, tag == current, t => { set(t); Commit(); BuildChoices(); BuildPresets(); });
    }

    private static string Inv(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Монитор для оверлея (общая настройка, не вид игры): «где игра» или конкретный монитор. Строка видна, только если мониторов
    /// больше одного (или выбран монитор, который сейчас отключён, — чтобы выбор можно было вернуть).
    /// </summary>
    private void BuildMonitors()
    {
        var mons = Overlay.Monitors();
        string cur = options.Monitor ?? "";
        bool missing = cur.Length > 0 && !mons.Any(m => string.Equals(m.Device, cur, StringComparison.OrdinalIgnoreCase));
        MonitorRow.Visibility = mons.Count >= 2 || cur.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var items = new List<(string, string)> { ("", L.T("где игра")) };
        items.AddRange(mons.Select(m => (m.Device, Overlay.MonitorTitle(m))));
        if (missing) items.Add((cur, L.T("выбранный (сейчас не подключён)")));
        string selected = mons.FirstOrDefault(m => string.Equals(m.Device, cur, StringComparison.OrdinalIgnoreCase)).Device ?? cur;
        Choices(MonitorChoices, "OvMonitor", items.ToArray(), selected, t => options.Monitor = t);
        MonitorNote.Text = missing
            ? L.T("Выбранный монитор сейчас не подключён — оверлей стоит на мониторе игры.")
            : L.T("Если поверх игры на весь экран оверлей не виден, поставьте его на другой монитор. Точка и сдвиг — те же.");
    }

    private void BuildChoices()
    {
        bool was = loading;
        loading = true;
        try
        {
            Choices(AnchorChoices, "OvAnchor", new[] { ("screen", L.T("к экрану")), ("window", L.T("к окну игры")) }, options.AnchorWindow ? "window" : "screen", t => options.AnchorWindow = t == "window");
            BuildMonitors();
            Choices(LayoutChoices, "OvLayout", new[] { ("row", L.T("строкой")), ("column", L.T("столбиком")), ("compact", L.T("компактно")) }, look.Layout, t => look.Layout = t);
            Choices(SizeChoices, "OvSize", new[] { ("s", "S"), ("m", "M"), ("l", "L"), ("xl", "XL") }, look.Size, t => look.Size = t);
            Choices(ColorChoices, "OvColors", new[] { ("alarm", L.T("только тревога")), ("traffic", L.T("светофор")), ("none", L.T("без цвета")) }, look.Colors, t => look.Colors = t);
            ColorNote.Text = look.Colors switch
            {
                "traffic" => L.F("FPS — от частоты монитора: зелёный от 90 %, жёлтый от 60 %, красный ниже. Видеокарта: жёлтый с {0} °C, красный с {1} °C. Пинг: жёлтый с 60 мс, красный с {2} мс. Красное всегда со знаком ▼, чтобы читалось не только цветом.", look.GpuHot - 10, look.GpuHot, look.PingBad),
                "none" => L.T("Все числа одного цвета. Тревога всё равно отмечается знаком ▼."),
                _ => L.F("Красным — только тревога: FPS упал заметно ниже обычного, видеокарта нагрелась до {0} °C, пинг от {1} мс, заряд устройства 15 % и ниже. Красное всегда со знаком ▼. Температуру процессора программа берёт у MSI Afterburner, если он запущен: Windows не отдаёт её без стороннего драйвера, а такие драйверы программа не ставит.", look.GpuHot, look.PingBad),
            };
            Choices(BackingChoices, "OvBacking", new[] { ("none", L.T("без подложки")), ("plate", L.T("плашка")), ("capsule", L.T("капсула")), ("chips", L.T("чипы")) }, look.Backing, t => look.Backing = t);
            Choices(OpacityChoices, "OvOpacity", OverlayOptions.OpacitySteps.Select(o => (Inv(o), o + L.Pick(" %", "%"))).ToArray(), Inv(look.Opacity), t => look.Opacity = int.Parse(t));
            OpacityChoices.IsEnabled = look.Backing != "none";
            BackingNote.Text = look.Backing == "none"
                ? (look.OutlineOn ? L.T("Без подложки обводка цифр включается сама — иначе они теряются на снегу и небе.") : L.T("Без подложки и без обводки цифры будут теряться на светлой картинке."))
                : L.T("Непрозрачность подложки. Чем светлее картинка игры, тем плотнее нужна подложка. Сами цифры всегда сплошные.");
            Choices(LabelChoices, "OvLabels", new[] { ("short", L.T("коротко")), ("icons", L.T("значки")), ("none", L.T("без подписей")) }, look.Labels, t => look.Labels = t);
            Choices(FontChoices, "OvFont", new[] { ("din", "Bahnschrift"), ("segoe", "Segoe UI"), ("mono", "Consolas") }, look.Font, t => look.Font = t);
            Choices(CornerChoices, "OvRound", new[] { ("0", L.T("прямые углы")), ("1", L.T("скруглённые")) }, look.Round ? "1" : "0", t => look.Round = t == "1");
            Choices(BorderChoices, "OvBorder", new[] { ("1", L.T("с рамкой")), ("0", L.T("без рамки")) }, look.Border ? "1" : "0", t => look.Border = t == "1");
            Choices(OutlineChoices, "OvOutline", new[] { ("auto", L.T("сама, без подложки")), ("on", L.T("всегда")), ("off", L.T("никогда")) }, look.Outline, t => look.Outline = t);
            OutlineWarn.Visibility = look.Backing == "none" && !look.OutlineOn ? Visibility.Visible : Visibility.Collapsed;
            Choices(GraphChoices, "OvGraph", new[] { ("line", L.T("линия")), ("fill", L.T("с заливкой")), ("bars", L.T("столбики")) }, look.Graph, t => look.Graph = t);
            Choices(GpuHotChoices, "OvGpuHot", OverlayOptions.GpuHotSteps.Select(v => (Inv(v), v + " °C")).ToArray(), Inv(look.GpuHot), t => look.GpuHot = int.Parse(t));
            Choices(PingChoices, "OvPing", OverlayOptions.PingBadSteps.Select(v => (Inv(v), v + " " + L.T("мс"))).ToArray(), Inv(look.PingBad), t => look.PingBad = int.Parse(t));
            Choices(RateChoices, "OvRate", OverlayOptions.Rates.Select(v => (Inv(v), v switch { 1 => L.T("раз в секунду"), 2 => L.T("2 раза в секунду"), _ => L.T("4 раза в секунду") })).ToArray(), Inv(options.Rate), t => options.Rate = int.Parse(t));
            BuildInks();
            Choices(SceneChoices, "OvScene", new[] { ("dark", L.T("тёмная сцена")), ("light", L.T("светлая")), ("busy", L.T("пёстрая")) }, scene, t => scene = t);
            AlarmToggle.IsChecked = alarm;
            MoreBox.Visibility = moreOpen ? Visibility.Visible : Visibility.Collapsed;
            BtnMore.Content = moreOpen ? L.T("Ещё настройки вида ▾") : L.T("Ещё настройки вида ▸");
        }
        finally { loading = was; }
    }

    private static string InkTitle(string ink) => ink switch
    {
        "warm" => L.T("тёплый белый"), "green" => L.T("зелёный"), "cyan" => L.T("голубой"), "yellow" => L.T("жёлтый"), "pink" => L.T("розовый"), _ => L.T("белый"),
    };

    private void BuildInks()
    {
        InkChoices.Children.Clear();
        foreach (string ink in OverlayOptions.Inks)
        {
            var swatch = new Border { Width = 22, Height = 22, Background = new SolidColorBrush(OverlayView.InkColor(ink)), BorderBrush = (Brush)FindResource("Ink1"), BorderThickness = new Thickness(look.Ink == ink ? 2 : 0) };
            var outer = new Border { Width = 30, Height = 30, Background = new SolidColorBrush(Theme.DarkColorOf("Base")), Child = swatch, Margin = new Thickness(0, 0, 8, 0) };
            var rb = new RadioButton { GroupName = "OvInk", IsChecked = look.Ink == ink, Content = outer, ToolTip = InkTitle(ink), Cursor = Cursors.Hand, FocusVisualStyle = (Style)FindResource("FocusDash") };
            rb.Template = new ControlTemplate(typeof(RadioButton)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
            AutomationProperties.SetName(rb, InkTitle(ink));
            string i = ink;
            rb.Click += (_, _) => { if (loading) return; look.Ink = i; Commit(); BuildInks(); BuildPresets(); };
            InkChoices.Children.Add(rb);
        }
    }

    private void More_Click(object sender, RoutedEventArgs e) { moreOpen = !moreOpen; BuildChoices(); }

    // ───────── полезные режимы ─────────

    private void BuildModes()
    {
        ModesList.Children.Clear();
        ModesList.Children.Add(ModeRow(L.T("Не попадать в запись и стрим"),
            L.T("Табличку видите только вы: программы записи и трансляции (OBS, Xbox Game Bar, Discord) её не захватывают. Нужна Windows 10 версии 2004 или новее. Для всех игр."),
            options.NoCapture, v => options.NoCapture = v));
        ModesList.Children.Add(ModeRow(L.T("Показывать только при проблемах"),
            editGame != null ? L.F("Только для «{0}». Табличка появляется, когда что-то стало красным, и прячется через {1} с после того, как всё снова в порядке.", editGame, Inv((int)Overlay.ProblemHoldSeconds))
                : L.F("Табличка появляется, когда что-то стало красным, и прячется через {0} с после того, как всё снова в порядке.", Inv((int)Overlay.ProblemHoldSeconds)),
            look.OnlyProblems, v => look.OnlyProblems = v));
        ModesList.Children.Add(ModeRow(L.T("Цвета для дальтоников"),
            L.T("Голубой, жёлтый и оранжевый вместо зелёного, жёлтого и красного — их различают при самых частых видах цветовой слепоты. Для всех игр."),
            options.ColorBlind, v => options.ColorBlind = v));
        ModesList.Children.Add(ModeRow(L.T("Клавиша по кругу"),
            L.T("Нажатия по очереди: всё → только FPS → спрятан → всё. Выключено — клавиша просто показывает и прячет. Для всех игр."),
            options.Cycle, v => options.Cycle = v));
    }

    private FrameworkElement ModeRow(string title, string text, bool on, Action<bool> set)
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("RowTitle") });
        stack.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Body"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        var toggle = new CheckBox { Style = (Style)FindResource("Toggle"), IsChecked = on, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 3, 2, 0) };
        AutomationProperties.SetName(toggle, title);
        toggle.Click += (_, _) => { if (loading) return; set(toggle.IsChecked == true); Commit(); BuildPresets(); ShowState(); };
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(stack); grid.Children.Add(toggle);
        return new Border { Style = (Style)FindResource("ChoiceRow"), Child = grid };
    }

    // ───────── предпросмотр ─────────

    /// <summary>Фон «экрана» предпросмотра: тёмная ночная сцена, светлая (снег и небо) и пёстрая (проверка читаемости).</summary>
    private static Brush SceneBrush(string kind)
    {
        Brush b = kind switch
        {
            "light" => new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xCF, 0xE3, 0xF2), 0), new(Color.FromRgb(0xF4, 0xF1, 0xE8), 0.46), new(Color.FromRgb(0xEE, 0xEC, 0xE6), 0.47),
                new(Color.FromRgb(0xD9, 0xD6, 0xCC), 0.7), new(Color.FromRgb(0xB9, 0xB2, 0xA4), 1),
            }, 90),
            "busy" => new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0x2E, 0x6B, 0x3A), 0), new(Color.FromRgb(0xE8, 0xC5, 0x5A), 0.2), new(Color.FromRgb(0x6F, 0xB6, 0xE8), 0.38),
                new(Color.FromRgb(0xF2, 0xF0, 0xEA), 0.52), new(Color.FromRgb(0xB0, 0x3A, 0x2E), 0.68), new(Color.FromRgb(0x24, 0x2A, 0x36), 0.84), new(Color.FromRgb(0xD8, 0x8C, 0x3C), 1),
            }, new Point(0, 0), new Point(1, 1)),
            _ => new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0x14, 0x1B, 0x2A), 0), new(Color.FromRgb(0x2A, 0x33, 0x45), 0.55), new(Color.FromRgb(0x3A, 0x34, 0x2C), 0.56), new(Color.FromRgb(0x1C, 0x19, 0x15), 1),
            }, 90),
        };
        b.Freeze();
        return b;
    }

    /// <summary>Что будет в табличке; в предпросмотре заряд подставной, поэтому «есть что показать».</summary>
    private OverlayOptions PreviewLook()
    {
        var p = look.Clone();
        p.ColorBlind = options.ColorBlind;
        return p.WithBattery(look.BatteryOn(true) && BatteryShown);
    }

    private void UpdatePreview()
    {
        Screen.Background = SceneBrush(scene);
        var shown = PreviewLook();
        PreviewBox.HorizontalAlignment = look.Corner[1] switch { 'l' => HorizontalAlignment.Left, 'c' => HorizontalAlignment.Center, _ => HorizontalAlignment.Right };
        PreviewBox.VerticalAlignment = look.Corner[0] switch { 't' => VerticalAlignment.Top, 'm' => VerticalAlignment.Center, _ => VerticalAlignment.Bottom };
        PreviewBox.RenderTransform = new TranslateTransform(look.OffsetX, look.OffsetY);
        PreviewBox.Visibility = shown.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var sample = OverlayReading.Sample(3, alarm);
        // Снимок раздела (--render-panel с подставной папкой данных): как выглядит пояснение под табличкой.
        if (Environment.GetEnvironmentVariable("PULSEPC_DATA") != null && Environment.GetEnvironmentVariable("PULSEPC_OVERLAY_NOTE") is { Length: > 0 } why)
        {
            sample.Fps = sample.Low1 = double.NaN; sample.FrameMs = Array.Empty<float>();
            sample.Note = Overlay.NoteText(why, false, host.Admin);
        }
        Preview.Show(sample, shown);
    }

    private void Alarm_Click(object sender, RoutedEventArgs e) { alarm = AlarmToggle.IsChecked == true; UpdatePreview(); }
    private void AlarmName_Click(object sender, MouseButtonEventArgs e) { AlarmToggle.IsChecked = AlarmToggle.IsChecked != true; Alarm_Click(AlarmToggle, null); }

    // Перетаскивание таблички в предпросмотре — точный сдвиг (в настоящую величину, DIP).
    private Point dragStart;
    private (int X, int Y) dragFrom;
    private bool dragging;

    private void Preview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        dragging = true;
        dragStart = e.GetPosition(ScreenGrid);
        dragFrom = (look.OffsetX, look.OffsetY);
        PreviewBox.CaptureMouse();
        e.Handled = true;
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        var p = e.GetPosition(ScreenGrid);
        look.OffsetX = Math.Clamp(dragFrom.X + (int)Math.Round(p.X - dragStart.X), -OverlayOptions.MaxOffset, OverlayOptions.MaxOffset);
        look.OffsetY = Math.Clamp(dragFrom.Y + (int)Math.Round(p.Y - dragStart.Y), -OverlayOptions.MaxOffset, OverlayOptions.MaxOffset);
        PreviewBox.RenderTransform = new TranslateTransform(look.OffsetX, look.OffsetY);
        ShowPoint();
    }

    private void Preview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        PreviewBox.ReleaseMouseCapture();
        if ((look.OffsetX, look.OffsetY) != dragFrom) Commit();
    }

    // ───────── две колонки на широком окне, предпросмотр едет вместе с прокруткой ─────────

    private ScrollViewer scroll;
    private bool wide;

    private void HookScroll()
    {
        if (scroll != null) return;
        DependencyObject d = this;
        while (d != null && d is not ScrollViewer) d = VisualTreeHelper.GetParent(d);
        scroll = d as ScrollViewer;
        if (scroll != null) { scroll.ScrollChanged += (_, _) => Stick(); scroll.SizeChanged += (_, _) => Arrange(); }
        Arrange();
    }

    /// <summary>Ширина раздела → одна или две колонки и размер предпросмотра (16:9). Всё растёт и сжимается вместе с окном.</summary>
    private void Arrange()
    {
        double width = Math.Min(ActualWidth, 1500);
        if (width <= 0) return;
        bool w = width >= 900;
        if (w != wide || PreviewBlock.Parent != (w ? (DependencyObject)Root : PreviewHomeLeft))
        {
            wide = w;
            if (PreviewBlock.Parent is Panel old) old.Children.Remove(PreviewBlock);
            if (wide)
            {
                Grid.SetColumn(PreviewBlock, 1);
                Root.Children.Add(PreviewBlock);
            }
            else
            {
                PreviewShift.Y = 0;
                PreviewHomeLeft.Children.Add(PreviewBlock);
            }
        }
        Root.Width = width;
        double gap = wide ? 32 : 0;
        double right = wide ? Math.Clamp(width * 0.46, 400, 700) : 0;
        RightCol.Width = new GridLength(right);
        PreviewBlock.Margin = new Thickness(gap, 0, 0, 0);
        double sw = Math.Floor(wide ? right - gap : Math.Min(width, 700));
        double sh = Math.Round(sw * 9 / 16);
        // Выше окна предпросмотр не бывает: иначе низ, куда ставят табличку, не виден.
        if (wide && scroll is { ViewportHeight: > 320 } && sh > scroll.ViewportHeight - 170)
        {
            sh = Math.Round(scroll.ViewportHeight - 170);
            sw = Math.Round(sh * 16 / 9);
        }
        Screen.Width = sw;
        Screen.Height = sh;
        PreviewNote.MaxWidth = Math.Max(sw, 260);
        Stick();
    }

    /// <summary>На широком окне предпросмотр остаётся в поле зрения, пока прокручиваются настройки слева.</summary>
    private void Stick()
    {
        if (!wide || scroll == null || !IsLoaded) { PreviewShift.Y = 0; return; }
        try
        {
            double top = PreviewBlock.TransformToAncestor(scroll).Transform(new Point(0, 0)).Y - PreviewShift.Y;
            double want = Math.Max(0, -top + 8);
            double max = Math.Max(0, Settings.ActualHeight - PreviewBlock.ActualHeight);
            PreviewShift.Y = Math.Min(want, max);
        }
        catch (InvalidOperationException) { PreviewShift.Y = 0; }
    }

    // ───────── сохранение ─────────

    private void SaveSettings()
    {
        try { host.Settings.Save(); } catch (Exception ex) { Log.Error("оверлей: сохранение настроек", ex); }
    }

    /// <summary>Сохранить выбор (только по действию пользователя) и передать службе.</summary>
    private void Commit()
    {
        if (loading || host == null) return;
        try
        {
            options.Save(host.Settings);
            if (editGame != null) OverlayOptions.SaveForGame(host.Settings, editGame, look);
            host.Settings.Save();
        }
        catch (Exception ex) { Log.Error("оверлей: сохранение настроек", ex); }
        Overlay.Apply(options);
        UpdatePreview();
        ShowState();
    }

    private void OnToggle_Click(object sender, RoutedEventArgs e)
    {
        options.Enabled = OnToggle.IsChecked == true;
        Commit();
        Say(options.Enabled
            ? L.T("Оверлей включён. Запустите игру — табличка появится в выбранном месте.")
            : L.T("Оверлей выключен."));
    }

    private void Always_Click(object sender, RoutedEventArgs e)
    {
        options.Always = AlwaysToggle.IsChecked == true;
        Commit();
        Say(options.Always
            ? (options.Enabled ? L.T("Оверлей будет виден всегда, поверх любых окон.") : L.T("Включите «Показывать поверх игры» — тогда оверлей будет виден всегда."))
            : L.T("Оверлей снова показывается только поверх игры."));
    }

    // ───────────────────────── горячая клавиша ─────────────────────────

    private string SelectedKey
    {
        get
        {
            string title = KeyBox.SelectedItem as string;
            foreach (var k in SoundHotkey.Keys) if (k.Title == title) return k.Token;
            return null;
        }
    }

    private void SelectKey(string token)
    {
        foreach (var k in SoundHotkey.Keys)
            if (string.Equals(k.Token, token, StringComparison.OrdinalIgnoreCase)) { KeyBox.SelectedItem = k.Title; return; }
    }

    private void ModName_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is CheckBox cb && cb.IsEnabled) cb.IsChecked = cb.IsChecked != true;
    }

    private void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        if (host == null) return;
        var hotkey = new SoundHotkey(ModCtrl.IsChecked == true, ModAlt.IsChecked == true, ModShift.IsChecked == true, ModWin.IsChecked == true, SelectedKey);
        if (Overlay.TrySetHotkey(hotkey, host.Settings, out string error))
        {
            options.Hotkey = hotkey;
            SayHotkey(L.F("Сочетание {0} сохранено.", hotkey.Text));
        }
        else SayHotkey(error);
        ShowState();
    }

    private void SayHotkey(string text)
    {
        HotkeyResult.Text = text ?? "";
        HotkeyResult.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Say(string text)
    {
        Result.Text = text ?? "";
        Result.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
