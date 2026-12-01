using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Клавиатура и мышь»: сочетания специальных возможностей, блокировка клавиши Win в игре,
/// замер частоты опроса мыши и ускорение указателя (переключатель перенесён сюда с вкладки «Оптимизация»).
/// </summary>
public partial class InputPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private bool busy;
    private HotkeyState hotkeys;

    // Замер мыши: живёт только между нажатием «Измерить» и итогом.
    private HwndSource measureSource;
    private DispatcherTimer measureTimer;
    private long measureStart;
    private readonly List<(long Ticks, IntPtr Device)> reports = new(32768);

    public InputPanel()
    {
        InitializeComponent();
        Unloaded += (_, _) => StopMeasure();
        SizeChanged += (_, _) => Layout();
    }

    /// <summary>Широко — карточки сочетаний в ряд, мыши и указатель по две; узко — в одну колонку.</summary>
    private void Layout()
    {
        double w = Root.ActualWidth > 0 ? Root.ActualWidth : ActualWidth;
        if (w <= 0) return;
        GV.Cols(HotGrid, w >= 820 ? 3 : 1, 10);
        GV.Cols(PointerGrid, w >= 760 ? 2 : 1, 10);
        if (GV.Find<System.Windows.Controls.Primitives.UniformGrid>(MiceList) is { } g) g.Columns = w >= 680 ? 2 : 1;
    }

    public void Attach(PanelHost panelHost)
    {
        host = panelHost;
        AdminNote.Visibility = host.Admin ? Visibility.Collapsed : Visibility.Visible;
        WinLock.IsChecked = host.Settings.GetBool(InputTuning.WinLockKey);
        WinLock.IsEnabled = host.Admin;
        Keys.Clickable = host.Admin;
        Keys.KeyClicked += OnKeyClicked;
    }

    public void Shown()
    {
        if (host == null || busy) return;
        Task.Run(() =>
        {
            HotkeyState hot = null;
            (bool Ok, int Speed, bool Acceleration) pointer = default;
            try { hot = InputTuning.ReadHotkeys(); pointer = InputTuning.ReadPointer(); } catch { }
            bool backup = InputTuning.HasHotkeyBackup;
            List<InputTuning.MouseDevice> found = new();
            try { found = InputTuning.ListMice(); } catch { }
            host.Ui(() => { Show(hot, pointer, backup); mice = found; ShowMouse(); });
        });
    }

    private void Show(HotkeyState hot, (bool Ok, int Speed, bool Acceleration) pointer, bool backup)
    {
        hotkeys = hot;
        bool readable = hot != null && hot.Readable;
        SetMark(StickyCard, StickyWord, readable, hot?.Sticky == true);
        SetMark(FilterCard, FilterWord, readable, hot?.Filter == true);
        SetMark(ToggleCard, ToggleWord, readable, hot?.Toggle == true);
        BtnHotOff.IsEnabled = host.Admin && !busy && readable && hot.Count > 0;
        BtnHotRestore.IsEnabled = host.Admin && !busy && backup;
        if (!readable) HotResult.Text = L.T("Windows не отдала настройки специальных возможностей. Откройте раздел ещё раз.");

        SpeedValue.Text = pointer.Ok ? L.F("{0} из 20", pointer.Speed) : "—";
        SpeedCells.Value = pointer.Ok ? pointer.Speed : 0;
        if (!accelBusy)
        {
            AccelOff.IsChecked = pointer.Ok && !pointer.Acceleration;
            AccelOff.IsEnabled = host.Admin && pointer.Ok;
        }

        WinLock.IsChecked = host.Settings.GetBool(InputTuning.WinLockKey);
        ShowState();
    }

    /// <summary>Состояние сочетания на карточке: срабатывает — охрой (рамка и номер), отключено — зелёным.</summary>
    private static void SetMark(SetCard card, StateWord word, bool readable, bool active)
    {
        word.Kind = !readable ? PkKind.Neutral : active ? PkKind.Warn : PkKind.Good;
        word.Text = !readable ? "—" : active ? L.T("срабатывает") : L.T("отключено");
        card.Tone = readable && active ? PkKind.Warn : PkKind.Neutral;
    }

    /// <summary>Фраза вверху раздела и подпись под переключателем клавиши Win.</summary>
    private void ShowState()
    {
        bool winLock = WinLock.IsChecked == true;
        bool readable = hotkeys != null && hotkeys.Readable;
        // Схема клавиатуры и пилюля: сколько клавиш может выбить из игры.
        Keys.Set(readable ? hotkeys.Sticky : null, readable ? hotkeys.Filter : null, readable ? hotkeys.Toggle : null,
                 keyGame == null ? winLock : CurrentSet().Contains(BlockedKeys.LWin));
        ShowKeys();
        int hits = (readable ? hotkeys.Count : 0) + (winLock ? 0 : 1);
        (Pill.Text, Pill.Kind) = hits > 0 ? (Fmt.Plural(hits, "помеха", "помехи", "помех"), PkKind.Warn) : (L.T("в игре ничего не выбьет"), PkKind.Good);
        Pill.Visibility = readable ? Visibility.Visible : Visibility.Collapsed;
        HotHead.Note = !readable ? "" : hotkeys.Count == 0 ? L.T("все отключены") : Fmt.Plural(hotkeys.Count, "срабатывает", "срабатывают", "срабатывают");
        WinCard.Tone = winLock ? PkKind.Accent : PkKind.Warn;
        if (hotkeys == null || !hotkeys.Readable) State.Text = L.T("Сочетания прочитать не удалось");
        else if (hotkeys.Count > 0)
        {
            string count = Fmt.Plural(hotkeys.Count, "сочетание", "сочетания", "сочетаний");
            State.Text = hotkeys.Count == 1
                ? (winLock ? L.F("В игре может помешать {0}", count) : L.F("В игре может помешать {0} и клавиша Win", count))
                : (winLock ? L.F("В игре могут помешать {0}", count) : L.F("В игре могут помешать {0} и клавиша Win", count));
        }
        else State.Text = winLock ? L.T("Сочетания отключены, клавиша Win в игре блокируется") : L.T("Сочетания отключены, клавиша Win в игре работает");

        WinNote.Text = !winLock ? L.T("Сейчас блокировка выключена: клавиша Win работает везде.")
            : InputTuning.WinBlockedNow ? (GameHooks.Game.Length > 0 ? L.F("Клавиша Win заблокирована: идёт игра «{0}».", GameHooks.Game) : L.T("Клавиша Win заблокирована: идёт игра."))
            : GameHooks.InGame && BlockedKeys.GamesWithSet(host.Settings).Any(g => OverlayOptions.GameKey(g) == OverlayOptions.GameKey(GameHooks.Game))
                ? L.F("У «{0}» свой набор клавиш без Win: в этой игре клавиша Win работает.", GameHooks.Game)
            : GameHooks.InGame ? L.T("Блокировка включена, но заблокировать клавишу не удалось. Выключите и снова включите переключатель.")
            : L.T("Блокировка включена. Клавиша Win заблокируется, когда программа увидит запущенную игру, и снова заработает, когда игра закроется.");
    }

    // ---------- Сочетания ----------

    private void HotOff_Click(object sender, RoutedEventArgs e) => RunHotkeys(L.T("Отключаю…"), InputTuning.DisableHotkeys);
    private void HotRestore_Click(object sender, RoutedEventArgs e) => RunHotkeys(L.T("Возвращаю…"), InputTuning.RestoreHotkeys);

    private void RunHotkeys(string progress, Func<(bool Ok, string Message)> action)
    {
        if (busy || host?.Admin != true) return;
        busy = true;
        HotResult.Text = progress;
        BtnHotOff.IsEnabled = BtnHotRestore.IsEnabled = false;
        host.BeginBusy();
        Task.Run(() =>
        {
            string message;
            HotkeyState hot = null;
            (bool Ok, int Speed, bool Acceleration) pointer = default;
            try { message = action().Message; }
            catch (Exception ex) { message = L.F("Не удалось: {0}", ex.Message); }
            try { hot = InputTuning.ReadHotkeys(); pointer = InputTuning.ReadPointer(); } catch { }
            bool backup = InputTuning.HasHotkeyBackup;
            host.Ui(() =>
            {
                host.EndBusy();
                busy = false;
                Show(hot, pointer, backup);
                HotResult.Text = message;
            });
        });
    }

    // ---------- Ускорение мыши ----------

    private bool accelBusy;

    /// <summary>
    /// Та же настройка, что раньше была на вкладке «Оптимизация» («Ускорение мыши выключено»): то же название для сторожа,
    /// поэтому выключенное раньше ускорение он и дальше возвращает, если его включит обновление Windows.
    /// </summary>
    private void AccelOff_Click(object sender, RoutedEventArgs e)
    {
        if (host?.Admin != true || accelBusy) return;
        bool off = AccelOff.IsChecked == true;
        accelBusy = true;
        AccelOff.IsEnabled = false;
        Task.Run(() =>
        {
            var item = Tweaks.MouseAccel();
            string message;
            bool applied = false;
            try
            {
                if (off) item.Apply(); else item.Revert();
                applied = item.Check();
                message = off == applied ? (off ? L.T("Ускорение выключено.") : L.T("Ускорение включено, как в Windows по умолчанию."))
                                         : L.T("Windows не приняла изменение. Попробуйте ещё раз.");
            }
            catch (Exception ex) { message = L.F("Не удалось: {0}", ex.Message); }
            // Сторож следит только за тем, что выключено по выбору пользователя.
            Tweaks.Remember(host.Settings, Tweaks.MouseTitle, off && applied);
            var values = host.Settings.Values;
            if (values != null) lock (values) host.Settings.Save(); else host.Settings.Save();
            (bool Ok, int Speed, bool Acceleration) pointer = default;
            try { pointer = InputTuning.ReadPointer(); } catch { }
            host.Ui(() =>
            {
                accelBusy = false;
                AccelOff.IsChecked = pointer.Ok ? !pointer.Acceleration : applied;
                AccelOff.IsEnabled = host.Admin;
                PointerNote.Text = message + L.T(" Если обновление Windows снова включит ускорение, программа выключит его сама.");
            });
        });
    }

    // ---------- Свои клавиши в игре ----------

    private string keyGame;          // null — общий набор для всех игр, иначе — свой набор этой игры
    private bool keysLoading;

    private HashSet<KeyId> CurrentSet() =>
        host == null ? new HashSet<KeyId>() : keyGame == null ? BlockedKeys.Common(host.Settings) : BlockedKeys.ForGame(host.Settings, keyGame);

    private void ShowKeys()
    {
        if (host == null) return;
        var set = CurrentSet();
        Keys.SetBlocked(set);
        BuildKeyProfiles();
        // В порядке клавиатуры: F-ряд, ряды слева направо, цифровой блок.
        var order = KeyboardMap.AllKeys().ToList();
        var names = set.Where(k => k != BlockedKeys.RWin).OrderBy(k => order.IndexOf(k) is int i && i >= 0 ? i : int.MaxValue)
                       .Select(KeyboardMap.TitleOf).ToList();
        string list = string.Join(", ", names);
        KeyList.Text = names.Count == 0
            ? (keyGame == null ? L.T("Ни одна клавиша не заблокирована.")
                               : L.F("У «{0}» свой набор, пока пустой: в этой игре не блокируется ничего.", keyGame))
            : (keyGame == null ? L.F("Заблокировано во всех играх: {0} ({1})", list, names.Count)
                               : L.F("Заблокировано в «{0}»: {1} ({2})", keyGame, list, names.Count));
        BtnKeysClear.IsEnabled = host.Admin && set.Count > 0;
    }

    private void BuildKeyProfiles()
    {
        keysLoading = true;
        try
        {
            KeyProfiles.Children.Clear();
            var mine = BlockedKeys.GamesWithSet(host.Settings);
            AddKeyPill(L.T("всех игр"), null);
            foreach (var g in mine) AddKeyPill(g, g);
            // Игры, для которых можно собрать свой набор: идущая сейчас и записанные раньше.
            var have = mine.Select(OverlayOptions.GameKey).ToHashSet();
            var games = new List<string>();
            if (GameHooks.InGame && GameHooks.Game.Length > 0) games.Add(GameHooks.Game);
            foreach (var s in host.Sessions()) if (!string.IsNullOrWhiteSpace(s.Game)) games.Add(s.Game);
            var list = games.Where(g => !have.Contains(OverlayOptions.GameKey(g))).GroupBy(OverlayOptions.GameKey).Select(g => g.First()).Take(40).ToList();
            KeyGameBox.ItemsSource = new[] { L.T("Свой набор для игры…") }.Concat(list).ToList();
            KeyGameBox.SelectedIndex = 0;
            KeyGameBox.IsEnabled = host.Admin && list.Count > 0;
            BtnKeyResetGame.Visibility = keyGame != null ? Visibility.Visible : Visibility.Collapsed;
            BtnKeyResetGame.IsEnabled = host.Admin;
        }
        finally { keysLoading = false; }
    }

    private void AddKeyPill(string text, string game)
    {
        bool on = game == null ? keyGame == null : keyGame != null && OverlayOptions.GameKey(game) == OverlayOptions.GameKey(keyGame);
        var rb = new RadioButton { Style = (Style)FindResource("Range"), GroupName = "KeyProfile", Content = text, IsChecked = on };
        rb.Click += (_, _) => { if (!keysLoading) { keyGame = game; ShowState(); } };
        KeyProfiles.Children.Add(rb);
    }

    private void OnKeyClicked(KeyId key)
    {
        if (host?.Admin != true) return;
        var set = CurrentSet();
        if (key == BlockedKeys.LWin || key == BlockedKeys.RWin)
        {
            // На схеме одна Win — она отвечает за обе.
            if (set.Contains(BlockedKeys.LWin)) { set.Remove(BlockedKeys.LWin); set.Remove(BlockedKeys.RWin); }
            else { set.Add(BlockedKeys.LWin); set.Add(BlockedKeys.RWin); }
        }
        else if (!set.Remove(key)) set.Add(key);
        SaveKeys(set);
    }

    private void SaveKeys(HashSet<KeyId> set)
    {
        if (keyGame == null)
        {
            BlockedKeys.SetCommon(host.Settings, set);
            WinLock.IsChecked = set.Contains(BlockedKeys.LWin);
        }
        else BlockedKeys.SetForGame(host.Settings, keyGame, set);
        ShowState();
        // Новый набор действует сразу, даже посреди игры. Постановка перехвата ждёт свой поток — не в потоке интерфейса.
        Task.Run(() => { try { InputTuning.ApplyBlocked(); } catch { } host.Ui(ShowState); });
    }

    private void KeysClear_Click(object sender, RoutedEventArgs e)
    {
        if (host?.Admin != true) return;
        SaveKeys(new HashSet<KeyId>());
    }

    private void KeyGame_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (keysLoading || host?.Admin != true || KeyGameBox.SelectedIndex <= 0 || KeyGameBox.SelectedItem is not string game) return;
        // Свой набор начинается с общего: дальше его можно менять, не задевая остальные игры.
        keyGame = game;
        SaveKeys(BlockedKeys.Common(host.Settings));
    }

    private void KeyResetGame_Click(object sender, RoutedEventArgs e)
    {
        if (host?.Admin != true || keyGame == null) return;
        BlockedKeys.ResetGame(host.Settings, keyGame);
        keyGame = null;
        ShowState();
        Task.Run(() => { try { InputTuning.ApplyBlocked(); } catch { } host.Ui(ShowState); });
    }

    // ---------- Клавиша Win ----------

    private void WinLock_Click(object sender, RoutedEventArgs e)
    {
        if (host?.Admin != true) return;
        bool on = WinLock.IsChecked == true;
        WinLock.IsEnabled = false;
        // Постановка перехвата ждёт свой поток, запись настроек — диск: не в потоке интерфейса.
        Task.Run(() =>
        {
            try { InputTuning.SetWinLock(host.Settings, on); } catch { }
            host.Ui(() => { WinLock.IsEnabled = true; ShowState(); });
        });
    }

    // ---------- Частота опроса мыши ----------

    private void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (measureSource != null) return;
        if (GameHooks.InGame)
        {
            RateNote.Text = L.T("Идёт игра. Замер сделайте после неё: он на три секунды забирает мышь на себя.");
            return;
        }
        var source = PresentationSource.FromVisual(this) as HwndSource;
        if (source == null || source.Handle == IntPtr.Zero)
        {
            RateNote.Text = L.T("Замер недоступен: раздел не подключён к окну программы.");
            return;
        }
        if (!InputTuning.BeginMouseCapture(source.Handle))
        {
            RateNote.Text = L.T("Windows не разрешила читать отчёты мыши. Попробуйте ещё раз.");
            return;
        }

        reports.Clear();
        measureSource = source;
        measureSource.AddHook(MouseHook);
        measureStart = Stopwatch.GetTimestamp();
        BtnMeasure.IsEnabled = false;
        ShowRate(null);
        RateWhen.Visibility = RateCompare.Visibility = Visibility.Collapsed;
        RateEmpty.Text = L.T("идёт замер");
        RateNote.Text = L.F("Водите мышью кругами, быстро и без остановок… {0:0}\u00A0с", InputTuning.MeasureSeconds);
        measureTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        measureTimer.Tick += (_, _) =>
        {
            double left = InputTuning.MeasureSeconds - Stopwatch.GetElapsedTime(measureStart).TotalSeconds;
            if (left > 0) RateNote.Text = L.F("Водите мышью кругами, быстро и без остановок… {0:0}\u00A0с", Math.Ceiling(left));
            else FinishMeasure();
        };
        measureTimer.Start();
    }

    /// <summary>Отчёт мыши: только записать метку времени. Вся обработка — после замера.</summary>
    private IntPtr MouseHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x00FF /* WM_INPUT */)
        {
            long now = Stopwatch.GetTimestamp();
            if (InputTuning.IsMouseReport(msg, lParam, out IntPtr device)) reports.Add((now, device));
        }
        return IntPtr.Zero;
    }

    /// <summary>Снять регистрацию отчётов и перехват сообщений окна.</summary>
    private void StopMeasure()
    {
        measureTimer?.Stop();
        measureTimer = null;
        if (measureSource == null) return;
        try { InputTuning.EndMouseCapture(); } catch { }
        try { measureSource.RemoveHook(MouseHook); } catch { }
        measureSource = null;
        BtnMeasure.IsEnabled = true;
    }

    private void FinishMeasure()
    {
        StopMeasure();
        // Отчёты, пришедшие после трёх секунд (таймер мог опоздать), в расчёт не идут.
        long end = measureStart + (long)(InputTuning.MeasureSeconds * Stopwatch.Frequency);
        var rate = InputTuning.Estimate(reports.Where(r => r.Ticks <= end).ToList());
        IntPtr device = InputTuning.MainDevice(reports.Where(r => r.Ticks <= end).ToList());
        reports.Clear();
        if (!rate.Enough)
        {
            ShowMouse();                      // прежний замер остаётся на месте
            RateNote.Text = rate.Reports == 0
                ? L.T("Мышь не прислала ни одного отчёта. Окно программы должно быть активным; нажмите «Измерить» и сразу водите мышью.")
                : L.T("Мало данных: мышь двигалась слишком мало. Нажмите «Измерить» и все три секунды водите мышью без остановок.");
            return;
        }
        // Какая мышь прислала отчёты: по ней — марка, совет и сравнение с прошлым замером.
        InputTuning.MouseDevice measured = null;
        try { measured = InputTuning.Describe(device); } catch { }
        if (measured != null && measured.Vid >= 0 && !mice.Any(m => m.Id == measured.Id)) mice.Insert(0, measured);
        string id = measured?.Id ?? "";
        var before = InputTuning.LastMeasure(host?.Settings);
        string compare = InputTuning.CompareText(before.Hz, before.At, before.Id, rate.Rounded, id, DateTime.Now);
        if (host != null)
        {
            InputTuning.RememberMeasure(host.Settings, rate.Rounded, DateTime.Now, id);
            var settings = host.Settings;
            Task.Run(() => { var values = settings.Values; if (values != null) lock (values) settings.Save(); else settings.Save(); });
        }
        ShowMouse();
        RateCompare.Text = compare;
        RateCompare.Visibility = compare.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RateNote.Text = InputTuning.RateVerdict(rate.Rounded) + L.F(" Получено отчётов: {0}. Если водить мышью медленно, число выйдет заниженным.", rate.Reports);
    }

    // ---------- Модель мыши, последний замер, совет ----------

    private List<InputTuning.MouseDevice> mice = new();

    private sealed record MouseRow(string Title, string Caption, string Mark)
    {
        public bool Measured => Mark.Length > 0;
        public Visibility MarkVisibility => Mark.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Список мышей, последний сохранённый замер и совет, если частота низкая.</summary>
    private void ShowMouse()
    {
        if (host == null) return;
        var last = InputTuning.LastMeasure(host.Settings);
        bool many = mice.Count(m => m.Vid >= 0) > 1;
        MiceList.ItemsSource = mice.Select(m => new MouseRow(m.Title, m.Caption.Length > 0 ? m.Caption : L.T("кодов производителя нет"),
            many && last.Id.Length > 0 && m.Id == last.Id ? L.T("замер по ней") : "")).ToList();
        MiceNote.Visibility = many ? Visibility.Visible : Visibility.Collapsed;

        Poll.Rate = last.Hz > 0 ? last.Hz : 0;
        Layout();
        if (measureSource != null) return;          // идёт замер: число и совет покажет его итог
        if (last.Hz <= 0)
        {
            ShowRate(null);
            RateWhen.Visibility = Visibility.Collapsed;
            RaiseBlock.Visibility = Visibility.Collapsed;
            BtnMeasure.Content = L.T("Измерить");
            return;
        }
        ShowRate(L.F("около {0}\u00A0Гц", last.Hz));
        RateWhen.Text = last.At == default ? "" : last.At.Date == DateTime.Today ? L.F("сегодня, {0:HH:mm}", last.At)
            : last.At.ToString(L.Pick("d MMMM, HH:mm", "MMMM d, HH:mm"), L.Culture);
        RateWhen.Visibility = RateWhen.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnMeasure.Content = L.T("Измерить ещё раз");

        if (last.Hz > InputTuning.LowRate) { RaiseBlock.Visibility = Visibility.Collapsed; return; }
        // Совет — для той мыши, по которой был замер; если она неизвестна, а мышь одна — для неё.
        var known = mice.Where(m => m.Vid >= 0).ToList();
        var mouse = mice.FirstOrDefault(m => last.Id.Length > 0 && m.Id == last.Id) ?? (known.Count == 1 ? known[0] : null);
        string brand = mouse?.Brand ?? "";
        RaiseBlock.Title = brand.Length > 0 ? L.F("{0}\u00A0Гц — мало для игр. Как поднять частоту у мыши {1}", last.Hz, brand)
                                    : L.F("{0}\u00A0Гц — мало для игр. Как поднять частоту", last.Hz);
        RaiseBlock.Text = InputTuning.RaiseAdvice(mouse?.Vid ?? -1, mouse?.Product ?? "", mouse?.Bluetooth == true);
        RaiseBlock.Visibility = Visibility.Visible;
    }

    /// <summary>Число справа в строке замера; null — замера ещё нет.</summary>
    private void ShowRate(string text)
    {
        RateValue.Text = text ?? "";
        RateValue.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
        RateEmpty.Text = L.T("не измерено");
        RateEmpty.Visibility = text != null ? Visibility.Collapsed : Visibility.Visible;
    }
}
