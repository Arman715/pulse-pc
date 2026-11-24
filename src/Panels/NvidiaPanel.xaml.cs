using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>Раздел «Настройки NVIDIA по играм»: общие настройки драйвера и профили установленных игр.</summary>
public partial class NvidiaPanel : UserControl, ISystemPanel
{
    private PanelHost host;
    private NvTarget current;
    private int generation;     // номер загрузки: результат устаревшей загрузки отбрасывается
    private bool busy;

    private readonly StickyBar sticky;

    public NvidiaPanel()
    {
        InitializeComponent();
        SysLook.FitWidth(this, Root);
        sticky = new StickyBar(this, Bar);
        SizeChanged += (_, _) => Layout();
    }

    /// <summary>Широко — список профилей слева (300 px), настройки справа; узко — одно под другим.</summary>
    private void Layout()
    {
        bool wide = ActualWidth >= 760;
        Work.ColumnDefinitions.Clear();
        Work.RowDefinitions.Clear();
        Work.ColumnDefinitions.Add(new ColumnDefinition { Width = wide ? new GridLength(300) : new GridLength(1, GridUnitType.Star) });
        if (wide) Work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        else { Work.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Work.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
        Grid.SetColumn(ListCol, 0); Grid.SetRow(ListCol, 0);
        Grid.SetColumn(SetCol, wide ? 1 : 0); Grid.SetRow(SetCol, wide ? 0 : 1);
        ListCol.Margin = new Thickness(0, 0, wide ? 16 : 0, 0);
        SysLook.DockNotes(BarNotes, wide);
        sticky.Later();
    }

    public void Attach(PanelHost h)
    {
        host = h;
        AdminNote.Visibility = host.Admin ? Visibility.Collapsed : Visibility.Visible;
        Rows.IsEnabled = host.Admin;        // без прав администратора — только просмотр
    }

    public void Shown() => Reload(current?.Title, null);

    /// <summary>Перечитать профили в фоне; keep — какой профиль оставить выбранным, result — итог только что сделанного действия.</summary>
    private void Reload(string keep, string result)
    {
        if (host == null) return;
        int gen = ++generation;
        var sessions = host.Sessions();
        Task.Run(() =>
        {
            NvState state;
            try { state = Fake() ?? NvidiaProfiles.Scan(sessions); }
            catch (Exception ex) { state = new NvState { Reason = L.F("Не удалось прочитать профили драйвера: {0}", ex.Message) }; }
            host.Ui(() =>
            {
                if (gen != generation) return;
                Show(state, keep);
                if (result != null) Result.Text = result;
            });
        });
    }

    /// <summary>
    /// Для снимков раздела при проверке на чужом железе: PULSEPC_FAKE_GPU=«AMD|AMD Radeon RX 7800 XT|0» (производитель|название|встроенная 0/1|батарея 0/1).
    /// Без переменной — null, раздел читает настоящий драйвер.
    /// </summary>
    private static NvState Fake()
    {
        var parts = (Environment.GetEnvironmentVariable("PULSEPC_FAKE_GPU") ?? "").Split('|');
        if (parts.Length < 2) return null;
        var st = new NvState();
        string vendor = parts[0];
        NvidiaProfiles.Advise(st, vendor, parts[1], parts.Length > 2 && parts[2] == "1", false, "", GameTuning.FrameCap(), GameTuning.Refresh(),
            GpuVendors.FindControlApp(vendor) is string app && app != "" ? app : vendor is "AMD" or "Intel" ? "demo" : "", parts.Length > 3 && parts[3] == "1");
        return st;
    }

    private void Show(NvState state, string keep)
    {
        Intro.Text = state.Vendor is "" or "NVIDIA"
            ? L.T("Это те же «Параметры 3D», что в панели управления NVIDIA: общие настройки драйвера и отдельные — для каждой игры. Они хранятся в самом драйвере: файлы игр и сами игры программа здесь не трогает.")
            : GpuVendors.ControlApp(state.Vendor) is string app && app != ""
                ? L.F("Задержку и лимит FPS для видеокарт {0} меняют в приложении {1}. Программа в драйвер не пишет — только подсказывает, что и где поставить.", state.Vendor, app)
                : L.T("Программа в драйвер этой видеокарты не пишет — только подсказывает, что поставить в самих играх.");
        if (!state.Available)
        {
            State.Text = state.ReasonText;
            AdviceRows.ItemsSource = state.Advice;
            Fallback.Visibility = state.Advice.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            WorkBox.Visibility = Visibility.Collapsed;
            Pill.Visibility = Visibility.Collapsed;
            return;
        }
        Fallback.Visibility = Visibility.Collapsed;
        WorkBox.Visibility = Visibility.Visible;

        bool common = state.Targets.Any(t => t.Global && t.Changes > 0);
        int games = state.Targets.Count(t => !t.Global && t.Changes > 0);
        // «для 1 игры», «для 5 игр»: родительный падеж — слова «игры»/«игр» в словаре заняты под именительный, поэтому по-английски — здесь же.
        string forGames = L.Pick(games + " " + (games % 10 == 1 && games % 100 != 11 ? "игры" : "игр"), games == 1 ? "1 game" : games + " games");
        State.Text = !common && games == 0 ? L.T("Профили драйвера в порядке — менять нечего")
            : games == 0 ? L.T("Есть рекомендации для общих настроек драйвера")
            : common ? L.F("Есть рекомендации для общих настроек и {0}", forGames)
            : L.F("Есть рекомендации для {0}", forGames);
        // Пилюля: сколько всего рекомендаций и применялось ли уже что-нибудь.
        int total = state.Targets.Sum(t => t.Changes);
        Pill.Kind = total == 0 ? PkKind.Good : PkKind.Accent;
        Pill.Text = total == 0 ? L.T("менять нечего")
            : Fmt.Plural(total, "рекомендация", "рекомендации", "рекомендаций") + (state.Targets.Any(t => t.HasBackup) ? "" : " · " + L.T("ничего не применено"));
        Pill.Visibility = Visibility.Visible;
        ListHead.Note = state.Targets.Count.ToString();

        TargetList.ItemsSource = state.Targets;
        var pick = state.Targets.FirstOrDefault(t => t.Title == keep);
        // Для снимков раздела при проверке: номер профиля в списке можно задать снаружи.
        if (pick == null && int.TryParse(Environment.GetEnvironmentVariable("PULSEPC_PANEL_SELECT"), out int index) && index >= 0 && index < state.Targets.Count)
            pick = state.Targets[index];
        TargetList.SelectedItem = pick ?? state.Targets.FirstOrDefault();
    }

    private void TargetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (current != null) foreach (var r in current.Rows) r.PropertyChanged -= Row_Changed;
        current = TargetList.SelectedItem as NvTarget;
        Result.Text = "";
        if (current == null) return;
        foreach (var r in current.Rows) r.PropertyChanged += Row_Changed;

        TargetTitle.Text = current.TitleText;
        TargetCaption.Text = current.Global ? L.T("Действуют на все игры и программы, у которых нет своего значения в профиле.")
            : current.Exe == "" ? L.T("Запускаемый файл игры не найден.")
            : current.HasProfile ? L.F("Профиль драйвера «{0}» · файл {1}", current.ProfileName, current.Exe)
            : L.F("Файл {0} · своего профиля нет, действуют общие настройки", current.Exe);
        Rows.ItemsSource = current.Rows;
        TargetNote.Text = current.Note;
        TargetNote.Visibility = current.Note == "" ? Visibility.Collapsed : Visibility.Visible;
        UpdateButtons();
    }

    private void Row_Changed(object sender, PropertyChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        bool can = host != null && host.Admin && !busy && current != null;
        BtnApply.IsEnabled = can && current.Rows.Any(r => r.CanChange && r.Selected);
        BtnRestore.IsEnabled = can && current.HasBackup;
        int marked = current?.Rows.Count(r => r.CanChange && r.Selected) ?? 0;
        SetHead.Note = current == null || current.Changes == 0 ? "" : L.F("отмечено {0}", marked);
        sticky.Later();
    }

    // Список без своей прокрутки: колесо мыши над ним должно прокручивать страницу.
    private void TargetList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        (Parent as UIElement ?? this).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
    }

    /// <summary>Открыть приложение производителя видеокарты (AMD Software, Intel Graphics Software). В драйвер программа не пишет.</summary>
    private void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string target || target == "" || target == "demo") return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Result.Text = L.F("Не удалось открыть приложение: {0}", ex.Message); }
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        var target = current;
        if (target == null) return;
        var rows = target.Rows.Where(r => r.CanChange && r.Selected).ToList();
        Run(() => NvidiaProfiles.Apply(target, rows), L.T("Записываю в профиль драйвера…"));
    }

    private void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        var target = current;
        if (target == null) return;
        Run(() => NvidiaProfiles.Restore(target), L.T("Возвращаю прежние значения…"));
    }

    private void Run(Func<string> action, string progress)
    {
        if (host == null || !host.Admin || busy) return;
        busy = true;
        UpdateButtons();
        Result.Text = progress;
        string keep = current?.Title;
        host.BeginBusy();
        Task.Run(() =>
        {
            string message;
            try { message = action(); }
            catch (Exception ex) { message = L.F("Не удалось: {0}", ex.Message); }
            host.Ui(() =>
            {
                host.EndBusy();
                busy = false;
                Reload(keep, message);      // состояние после записи читается из драйвера заново
            });
        });
    }
}
