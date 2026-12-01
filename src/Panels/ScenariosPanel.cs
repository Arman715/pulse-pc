using System.Windows;
using System.Windows.Controls;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// «Сценарии» (1.6, по одобренному макету 29.11.2026): что сделать при запуске игры и вернуть после неё — второй монитор,
/// частота основного, «не гасить экран»; для всех игр или только для отмеченных, с исключениями по играм.
/// </summary>
public sealed class ScenariosPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private readonly StackPanel root = new() { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock verdict = Bits.Verdict(L.T("Сценарии: что делать при запуске игры"));
    private readonly StatusPill pill = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly CheckBox screenOn = Bits.Toggle(L.T("Выключить второй монитор"), false);
    private readonly CheckBox hzOn = Bits.Toggle(L.T("Поднять частоту до максимума"), false);
    private readonly CheckBox awakeOn = Bits.Toggle(L.T("Не гасить экран"), false);
    private readonly ComboBox screenBox = Bits.Combo(380, L.T("Какой монитор выключать"));
    private readonly TextBlock hzText = Bits.Body("", 13), screenNote = Bits.Caption(""), last = Bits.Body("", 13.5);
    private readonly StackPanel games = new();
    private RadioButton forAll, onlyMarked;
    private List<ScreenInfo> screens = new();
    private bool loading;
    private readonly WrapPanel pick = new() { Margin = new Thickness(0, 10, 0, 0) };

    public ScenariosPanel()
    {
        var top = new WrapPanel();
        top.Children.Add(verdict); top.Children.Add(pill);
        root.Children.Add(top);
        root.Children.Add(Bits.Sub(L.T("Когда программа узнаёт игру, она делает отмеченное ниже, а после выхода из игры возвращает всё как было. В саму игру ничего не встраивается.")));
        var admin = new Callout { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Text = L.T("Монитор и частоту программа меняет только с правами администратора.") };
        root.Children.Add(admin);

        root.Children.Add(Bits.Head(L.T("При запуске игры"), L.T("после выхода — обратно, через 5 секунд")));
        var cap = Bits.Caption(L.T("Какой выключать")); cap.Margin = new Thickness(0, 0, 10, 0); cap.VerticalAlignment = VerticalAlignment.Center;
        pick.Children.Add(cap); pick.Children.Add(screenBox);
        var screenMore = new StackPanel(); screenMore.Children.Add(pick); screenMore.Children.Add(screenNote);
        root.Children.Add(Bits.Card("monitor", L.T("Выключить второй монитор"),
            L.T("На время игры Windows показывает картинку только на основном экране — так, как вы делаете вручную. После выхода второй монитор включается с прежним разрешением и местом."),
            screenOn, screenMore));
        root.Children.Add(Bits.Card("sync", L.T("Поднять частоту основного монитора до максимума"), "", hzOn, hzText));
        root.Children.Add(Bits.Card("clock", L.T("Не гасить экран"),
            L.T("Пока идёт игра, Windows не выключит экран и не усыпит компьютер по таймеру. Полезно для игр, где долго смотришь, а не жмёшь."), awakeOn));
        var also = Bits.Caption(L.T("Уже работают сами, настраиваются в своих разделах: схема питания на время игры — «Питание», закрыть лишние программы — кнопка «Играть», пауза обновлений Windows — «Обновления Windows»."));
        also.Margin = new Thickness(0, 2, 0, 0);
        root.Children.Add(also);

        root.Children.Add(Bits.Head(L.T("Для каких игр"), L.T("по умолчанию — для всех")));
        var (seg, items) = Bits.Seg("SceneWho", L.T("Для всех игр"), L.T("Только для отмеченных"));
        forAll = items[0]; onlyMarked = items[1];
        seg.Margin = new Thickness(0, 10, 0, 12);
        root.Children.Add(seg);
        root.Children.Add(Bits.CardBox(games, new Thickness(20, 8, 20, 8)));
        var hint = Bits.Caption(L.T("Здесь — игры из «Сессий». «Как для всех» — значит, как выбрано выше."));
        hint.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(hint);

        root.Children.Add(Bits.Head(L.T("Последний раз")));
        last.Margin = new Thickness(0, 10, 0, 0);
        root.Children.Add(last);
        Content = root;

        screenOn.Click += (_, _) => Save();
        hzOn.Click += (_, _) => Save();
        awakeOn.Click += (_, _) => Save();
        screenBox.SelectionChanged += (_, _) => { if (!loading) Save(); };
        forAll.Click += (_, _) => { Save(); FillGames(); };
        onlyMarked.Click += (_, _) => { Save(); FillGames(); };
    }

    public void Attach(PanelHost h)
    {
        host = h;
        foreach (var c in root.Children.OfType<Callout>()) c.Visibility = h.Admin ? Visibility.Collapsed : Visibility.Visible;
        screenOn.IsEnabled = hzOn.IsEnabled = screenBox.IsEnabled = h.Admin;
    }

    public void Shown()
    {
        if (host == null) return;
        Task.Run(() => DisplayCheck.ReadScreens()).ContinueWith(t => host.Ui(() => { screens = t.IsCompletedSuccessfully ? t.Result : new(); Load(); }));
    }

    private void Load()
    {
        loading = true;
        var s = host.Settings;
        string key = s.Get(GameScenario.ScreenKey, "");
        var others = screens.Where(x => !x.Primary).ToList();
        screenBox.Items.Clear();
        foreach (var x in others) screenBox.Items.Add(new ComboBoxItem { Content = L.F("Экран {0} · {1} · {2}×{3}, {4} Гц", x.Number, x.Title, x.Width, x.Height, DisplayCheck.HzText(x.Hz)), Tag = x.Key });
        int at = others.FindIndex(x => x.Key == key);
        screenBox.SelectedIndex = at >= 0 ? at : key.Length > 0 ? -1 : 0;     // сохранённый монитор сейчас не подключён — не подменять чужим
        screenOn.IsChecked = key.Length > 0;
        screenNote.Text = others.Count == 0 ? L.T("Сейчас подключён один монитор — выключать нечего.") : "";
        screenNote.Visibility = screenNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        pick.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        screenOn.IsEnabled = screenBox.IsEnabled = host.Admin && others.Count > 0;

        var main = screens.FirstOrDefault(x => x.Primary);
        hzText.Text = main == null ? L.T("Основной экран не прочитан.")
            : L.F("Сейчас {0} Гц, монитор умеет {1} Гц при этом разрешении. Частота поднимается после того, как второй монитор выключен: при одном экране часто доступно больше. Если не применилась — сразу возвращается прежняя.", DisplayCheck.HzText(main.Hz), main.MaxHz);
        hzOn.IsChecked = s.GetBool(GameScenario.HzKey);
        awakeOn.IsChecked = s.GetBool(GameScenario.AwakeKey);
        (s.GetBool(GameScenario.OnlyMarkedKey) ? onlyMarked : forAll).IsChecked = true;
        loading = false;
        FillGames();
        Status();
        last.Text = GameScenario.LastText.Length > 0 ? GameScenario.LastText : L.T("Сценарий ещё не срабатывал.");
    }

    private void Save()
    {
        if (loading || host == null) return;
        var s = host.Settings;
        string kept = s.Get(GameScenario.ScreenKey, "");
        if (screenOn.IsChecked != true) s.Set(GameScenario.ScreenKey, "");
        else if (screenBox.SelectedItem is ComboBoxItem it) s.Set(GameScenario.ScreenKey, (string)it.Tag);
        else s.Set(GameScenario.ScreenKey, kept);                              // монитор не выбран (отключён) — оставляем прежний
        s.SetBool(GameScenario.HzKey, hzOn.IsChecked == true);
        s.SetBool(GameScenario.AwakeKey, awakeOn.IsChecked == true);
        s.SetBool(GameScenario.OnlyMarkedKey, onlyMarked.IsChecked == true);
        s.Save();
        Status();
    }

    private void Status()
    {
        int n = (screenOn.IsChecked == true ? 1 : 0) + (hzOn.IsChecked == true ? 1 : 0) + (awakeOn.IsChecked == true ? 1 : 0);
        (pill.Text, pill.Kind) = n == 0 ? (L.T("ничего не включено"), PkKind.Neutral) : (L.F("включено действий: {0}", n), PkKind.Good);
    }

    /// <summary>Строки игр: своя настройка второго монитора и частоты — «как для всех», «да» или «нет».</summary>
    private void FillGames()
    {
        games.Children.Clear();
        var names = host.Sessions().Select(x => x.Game).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct().Take(12).ToList();
        if (names.Count == 0) { games.Children.Add(Bits.Body(L.T("Записанных игр пока нет — они появятся здесь после первой игры."), 13)); return; }
        var head = Row(Bits.Caption(L.T("Игра")), Bits.Caption(L.T("Второй монитор")), Bits.Caption(L.T("Частота")));
        games.Children.Add(head);
        string def = onlyMarked.IsChecked == true ? L.T("не трогать") : L.T("как для всех");
        foreach (var g in names)
        {
            var title = Bits.Body(g, 13.5); title.VerticalAlignment = VerticalAlignment.Center;
            games.Children.Add(Row(title, Choice(g, "screen", def, L.T("выключать"), L.T("оставить включённым")), Choice(g, "hz", def, L.T("поднимать"), L.T("не трогать"))));
        }
    }

    private ComboBox Choice(string game, string what, string def, string yes, string no)
    {
        var c = Bits.Combo(200, game + " — " + what);
        c.Items.Add(def); c.Items.Add(yes); c.Items.Add(no);
        c.SelectedIndex = GameScenario.GameValue(host.Settings, game, what) switch { "1" => 1, "0" => 2, _ => 0 };
        c.SelectionChanged += (_, _) => GameScenario.SetGameValue(host.Settings, game, what, c.SelectedIndex switch { 1 => "1", 2 => "0", _ => "" });
        c.IsEnabled = host.Admin;
        return c;
    }

    private static Grid Row(FrameworkElement a, FrameworkElement b, FrameworkElement c)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        Grid.SetColumn(b, 1); Grid.SetColumn(c, 2);
        g.Children.Add(a); g.Children.Add(b); g.Children.Add(c);
        return g;
    }
}
