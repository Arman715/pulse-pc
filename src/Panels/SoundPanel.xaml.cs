using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Звук»: устройства вывода и основное из них, переключение горячей клавишей, «улучшения», микрофон.
/// При открытии только читает; всё, что меняет систему, делается по кнопке.
/// </summary>
public partial class SoundPanel : UserControl, ISystemPanel
{
    /// <summary>Строка устройства вывода: одна и та же для списка устройств и для списка улучшений.</summary>
    public sealed class OutputRow
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Caption { get; init; } = "";
        public string Mark { get; init; } = "";
        public Brush MarkBrush { get; init; } = Palette.Ink3;
        public PkKind MarkKind { get; init; }
        public Visibility MarkVisibility => string.IsNullOrEmpty(Mark) ? Visibility.Collapsed : Visibility.Visible;
        /// <summary>Значок по имени устройства: наушники, монитор, цифровой выход, колонки.</summary>
        public string Icon { get; init; } = "speaker";
        public bool IsDefault { get; init; }
        public PkKind IconTone => IsDefault ? PkKind.Accent : PkKind.Neutral;
        /// <summary>Строка круга переключения для этого устройства (флажок «в круг клавиши» на карточке).</summary>
        public CycleRow Cycle { get; init; }
        public PkKind FxKind { get; init; }
        public bool FxOn { get; init; }
        public string FxToggleName => L.T("Отключить улучшения") + ": " + Name;
        public Visibility ButtonVisibility { get; init; }
        public string ButtonText { get; init; } = L.T("Сделать основным");
        public bool CanChange { get; init; }
        public string FxText { get; init; } = "";
        /// <summary>Улучшения выключены сейчас.</summary>
        public bool FxWas { get; init; }
        /// <summary>Положение переключателя «Отключить».</summary>
        public bool FxOff { get; set; }
        public bool FxCanToggle { get; init; }
        public Visibility FxToggleVisibility { get; init; }
    }

    /// <summary>Строка в круге переключения: устройство может быть сейчас отключено.</summary>
    public sealed class CycleRow
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Note { get; init; } = "";
        public bool InCycle { get; set; }
        public bool CanChange { get; init; }
    }

    private PanelHost host;
    private int ticket;
    private bool hotkeyShown;
    private List<OutputRow> outputs = new();
    private List<CycleRow> cycle = new();

    public SoundPanel()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Layout();
        KeyBox.ItemsSource = SoundHotkey.Keys.Select(k => k.Title).ToList();
        SelectKey("F10");
    }

    /// <summary>Широко — устройства и улучшения по три в ряд, узко — одной колонкой.</summary>
    private void Layout()
    {
        double w = Root.ActualWidth > 0 ? Root.ActualWidth : ActualWidth;
        if (w <= 0) return;
        int n = w >= 900 ? 3 : w >= 600 ? 2 : 1;
        if (GV.Find<System.Windows.Controls.Primitives.UniformGrid>(OutputList) is { } a) a.Columns = n;
        if (GV.Find<System.Windows.Controls.Primitives.UniformGrid>(FxList) is { } b) b.Columns = n;
    }

    /// <summary>Значок устройства по его имени (Windows не сообщает тип устройства прямо).</summary>
    private static string IconOf(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("наушник") || n.Contains("гарнитур") || n.Contains("headphone") || n.Contains("headset") || n.Contains("earphone")) return "head";
        if (n.Contains("digital output") || n.Contains("s/pdif") || n.Contains("spdif") || n.Contains("optical") || n.Contains("цифров")) return "optical";
        if (n.Contains("nvidia high definition") || n.Contains("hdmi") || n.Contains("displayport") || n.Contains("amd high definition") || n.Contains("intel(r) display")) return "monitor";
        return "speaker";
    }

    /// <summary>Выбранная в списке клавиша в виде для настроек («F10», «Num7»).</summary>
    internal string SelectedKey
    {
        get
        {
            string title = KeyBox.SelectedItem as string;
            foreach (var k in SoundHotkey.Keys) if (k.Title == title) return k.Token;
            return null;
        }
    }

    internal void SelectKey(string token)
    {
        foreach (var k in SoundHotkey.Keys)
            if (string.Equals(k.Token, token, StringComparison.OrdinalIgnoreCase)) { KeyBox.SelectedItem = k.Title; return; }
    }

    public void Attach(PanelHost panelHost)
    {
        host = panelHost;
        AudioDevices.Bind(host);
        AudioDevices.Changed += () => host.Ui(Reload);

        bool admin = host.Admin;
        NoAdmin.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
        HotkeyControls.IsEnabled = admin;
        BtnHotkeyOn.IsEnabled = admin;
        BtnFxApply.IsEnabled = admin;
    }

    public void Shown() => Reload();

    // ───────────────────────── чтение ─────────────────────────

    private void Reload()
    {
        var h = host;
        if (h == null) return;
        int mine = ++ticket;
        var saved = AudioDevices.SavedCycle(h.Settings);
        Task.Run(() =>
        {
            var devices = AudioDevices.Outputs(out string error);
            var mic = AudioDevices.DefaultInput();
            var writable = devices.Where(d => AudioDevices.Enhancements.CanWrite(d.Id)).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Отмеченные раньше, но сейчас отключённые устройства остаются в круге: показываем их по имени.
            var away = saved.Where(id => !devices.Any(d => AudioDevices.SameId(d.Id, id)))
                .Select(id => (Id: id, Name: AudioDevices.NameOf(id))).ToList();
            bool backup = AudioDevices.Enhancements.HasBackup;
            h.Ui(() =>
            {
                if (mine != ticket) return;
                Render(devices, mic, writable, away, saved, backup, error);
                // Список пуст, а раздел открыт: Windows могла не ответить — спросить ещё раз через 5 секунд.
                if (devices.Count == 0 && IsVisible) RetryLater();
            });
        });
    }

    private System.Windows.Threading.DispatcherTimer retry;

    private void RetryLater()
    {
        retry ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        retry.Stop();
        retry.Tick -= RetryTick;
        retry.Tick += RetryTick;
        retry.Start();
    }

    private void RetryTick(object sender, EventArgs e)
    {
        retry.Stop();
        if (IsVisible) Reload();
    }

    internal void Render(List<AudioDevice> devices, AudioDevice mic, HashSet<string> writable,
        List<(string Id, string Name)> away, List<string> saved, bool backup, string error = null)
    {
        if (devices.Count == 0)
        {
            State.Text = error == null
                ? L.T("Звуковых устройств вывода не найдено. Подключите наушники или колонки — они появятся здесь.")
                : L.F("Windows не отдала список звуковых устройств ({0}). Программа спросит ещё раз через 5 секунд.", error);
            Intro.Visibility = Visibility.Collapsed;
            NoAdmin.Visibility = Visibility.Collapsed;
            Sections.Visibility = Visibility.Collapsed;
            Pill.Visibility = Visibility.Collapsed;
            return;
        }

        bool admin = host.Admin;
        var main = devices.FirstOrDefault(d => d.IsDefault);
        State.Text = main != null ? L.F("Звук идёт на «{0}».", main.Name) : L.T("Основное устройство вывода не выбрано.");
        Intro.Visibility = Visibility.Visible;
        NoAdmin.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
        Sections.Visibility = Visibility.Visible;

        // Несохранённые отметки круга переживают перечитывание списка.
        var marked = cycle.Count > 0
            ? cycle.Where(c => c.InCycle).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : saved.ToHashSet(StringComparer.OrdinalIgnoreCase);

        cycle = devices.Select(d => new CycleRow { Id = d.Id, Name = d.Name, InCycle = marked.Contains(d.Id), CanChange = admin })
            .Concat(away.Select(a => new CycleRow
            {
                Id = a.Id,
                Name = a.Name ?? L.T("Устройство, которого Windows больше не видит"),
                Note = L.T(" — сейчас не подключено"),
                InCycle = marked.Contains(a.Id),
                CanChange = admin,
            })).ToList();
        outputs = devices.Select(d =>
        {
            bool known = d.Enhancements != SysFxState.Unknown;
            bool canWrite = known && writable.Contains(d.Id);
            return new OutputRow
            {
                Id = d.Id,
                Name = d.Name,
                Caption = d.Format.Length > 0 ? d.Format : L.T("Формат прочитать не удалось"),
                Mark = d.IsDefault ? L.T("ОСНОВНОЕ") : d.IsDefaultComm ? L.T("ДЛЯ СВЯЗИ") : "",
                MarkBrush = d.IsDefault ? Palette.Accent : Palette.Ink3,
                MarkKind = d.IsDefault ? PkKind.Accent : PkKind.Neutral,
                Icon = IconOf(d.Name),
                IsDefault = d.IsDefault,
                Cycle = cycle.FirstOrDefault(c => c.Id == d.Id),
                FxKind = d.Enhancements switch { SysFxState.On => PkKind.Warn, SysFxState.Off => PkKind.Good, _ => PkKind.Neutral },
                FxOn = d.Enhancements == SysFxState.On,
                ButtonVisibility = d.IsDefault && (d.IsDefaultComm || !devices.Any(x => x.IsDefaultComm)) ? Visibility.Collapsed : Visibility.Visible,
                // Основное для программ, но звонки идут на другое устройство: кнопка переводит сюда и связь.
                ButtonText = d.IsDefault ? L.T("Сделать и для связи") : L.T("Сделать основным"),
                CanChange = admin,
                FxText = d.Enhancements switch
                {
                    SysFxState.On => L.T("Улучшения включены"),
                    SysFxState.Off => L.T("Улучшения выключены"),
                    _ => L.T("Состояние улучшений прочитать не удалось"),
                },
                FxWas = d.Enhancements == SysFxState.Off,
                FxOff = d.Enhancements == SysFxState.Off,
                // С правами администратора переключатель есть только там, где Windows разрешает запись.
                FxCanToggle = admin && canWrite,
                FxToggleVisibility = known && (!admin || canWrite) ? Visibility.Visible : Visibility.Collapsed,
            };
        }).ToList();
        OutputList.ItemsSource = outputs;
        FxList.ItemsSource = outputs;

        CycleList.ItemsSource = cycle.Where(c => !devices.Any(d => d.Id == c.Id)).ToList();
        UpdateRing();
        (Pill.Text, Pill.Kind) = !AudioDevices.ActiveHotkey.IsEmpty ? (L.F("клавиша {0}", AudioDevices.ActiveHotkey.Text), PkKind.Good)
            : (Fmt.Plural(devices.Count, "устройство вывода", "устройства вывода", "устройств вывода"), PkKind.Neutral);
        Pill.Visibility = Visibility.Visible;
        Layout();

        bool anyToggle = outputs.Any(o => o.FxToggleVisibility == Visibility.Visible);
        bool anyWritable = outputs.Any(o => o.FxCanToggle);
        BtnFxApply.Visibility = anyToggle ? Visibility.Visible : Visibility.Collapsed;
        BtnFxApply.IsEnabled = anyWritable;
        BtnFxRestore.Visibility = anyToggle || backup ? Visibility.Visible : Visibility.Collapsed;
        BtnFxRestore.IsEnabled = admin && backup;
        FxNote.Text = anyToggle
            ? L.T("Изменение подействует, когда Windows заново запустит звук на устройстве: точно — после перезагрузки или переподключения устройства, иногда раньше — когда все программы замолчат и заиграют снова. То, что уже играет, не прерывается.")
            : L.T("На этом компьютере Windows не даёт программам менять улучшения. Их можно выключить в свойствах устройства: вкладка «Улучшения» или «Дополнительно».");

        if (mic == null)
        {
            MicCard.Title = L.T("Микрофон не найден");
            MicCard.Text = L.T("Основного устройства записи в Windows сейчас нет.");
            MicWord.Text = ""; MicWord.Visibility = Visibility.Collapsed;
        }
        else
        {
            MicCard.Title = mic.Name;
            MicWord.Visibility = Visibility.Visible;
            MicWord.Text = mic.Listening ? L.T("прослушивание включено") : L.T("без прослушивания");
            MicWord.Kind = mic.Listening ? PkKind.Warn : PkKind.Good;
            MicCard.Text = (mic.Format.Length > 0 ? L.F("Основное устройство записи, {0}.", mic.Format) : L.T("Основное устройство записи.")) + " "
                + (mic.Listening
                    ? L.T("Включено прослушивание: звук микрофона идёт в ваши наушники или колонки с задержкой. Выключается в свойствах микрофона, вкладка «Прослушать».")
                    : L.T("Прослушивание выключено: вы не слышите сами себя."));
        }

        ShowHotkey();
    }

    private void ShowHotkey()
    {
        var active = AudioDevices.ActiveHotkey;
        var known = active.IsEmpty ? AudioDevices.SavedHotkey(host.Settings) : active;
        if (!hotkeyShown && !known.IsEmpty)
        {
            ModCtrl.IsChecked = known.Ctrl; ModAlt.IsChecked = known.Alt; ModShift.IsChecked = known.Shift; ModWin.IsChecked = known.Win;
            SelectKey(known.Key);
        }
        hotkeyShown = true;

        HotkeyHead.Note = !active.IsEmpty ? L.T("работает") : "";
        HotkeyCard.Text = !active.IsEmpty ? L.F("Сейчас работает: {0}.", active.Text)
            : AudioDevices.HotkeyProblem ?? L.T("Клавиша не включена.");
        BtnHotkeyOn.Content = active.IsEmpty ? L.T("Включить клавишу") : L.T("Сохранить");
        BtnHotkeyOff.IsEnabled = host.Admin && !active.IsEmpty;
    }

    /// <summary>Имя устройства в кавычках языка интерфейса.</summary>
    private static string Quote(string name) => L.Pick("«" + name + "»", "“" + name + "”");

    private static void Say(TextBlock target, string text)
    {
        target.Text = text ?? "";
        target.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    // ───────────────────────── основное устройство ─────────────────────────

    private void MakeDefault_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string id || host == null || !host.Admin) return;
        string name = outputs.FirstOrDefault(o => o.Id == id)?.Name ?? "";
        var h = host;
        h.BeginBusy();
        Task.Run(() =>
        {
            bool ok = AudioDevices.SetDefault(id, out string error);
            h.Ui(() =>
            {
                h.EndBusy();
                Say(SwitchResult, ok ? L.F("Основное устройство теперь «{0}».", name) : L.F("Не удалось сделать «{0}» основным. {1}", name, error));
                Reload();
            });
        });
    }

    // ───────────────────────── горячая клавиша ─────────────────────────

    private void Cycle_Click(object sender, RoutedEventArgs e) => UpdateRing();

    /// <summary>Круг переключения: отмеченные устройства в том порядке, в каком их будет перебирать клавиша.</summary>
    private void UpdateRing()
    {
        Ring.Children.Clear();
        var order = host != null ? AudioDevices.SavedCycle(host.Settings) : new List<string>();
        int Place(string id) { int i = order.FindIndex(o => AudioDevices.SameId(o, id)); return i < 0 ? int.MaxValue : i; }
        var chosen = cycle.Where(c => c.InCycle).OrderBy(c => Place(c.Id)).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        RingBack.Visibility = chosen.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (chosen.Count < 2)
        {
            var hint = new TextBlock { Text = L.T("Отметьте два устройства или больше — здесь появится круг переключения."), TextWrapping = TextWrapping.Wrap };
            hint.SetResourceReference(StyleProperty, "Caption");
            hint.FontSize = 12.5;
            Ring.Children.Add(hint);
            return;
        }
        for (int i = 0; i < chosen.Count; i++)
        {
            var name = new TextBlock { Text = chosen[i].Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, ToolTip = chosen[i].Name };
            name.SetResourceReference(TextBlock.ForegroundProperty, i == 0 ? "Accent" : "Ink1");
            var node = new Border { Child = name, Padding = new Thickness(12, 6, 12, 7), BorderThickness = new Thickness(1), Margin = new Thickness(0, 3, 0, 3) };
            node.SetResourceReference(Border.BorderBrushProperty, i == 0 ? "Accent" : "Line");
            node.SetResourceReference(Border.BackgroundProperty, "Raised");
            node.SetResourceReference(Border.CornerRadiusProperty, "CardCorner");
            Ring.Children.Add(node);
            var arrow = new TextBlock { Text = "→", Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            arrow.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
            Ring.Children.Add(arrow);
        }
    }

    private void HotkeyOn_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        var hotkey = new SoundHotkey(ModCtrl.IsChecked == true, ModAlt.IsChecked == true, ModShift.IsChecked == true, ModWin.IsChecked == true,
            SelectedKey);
        // Порядок круга не должен зависеть от того, какое устройство сейчас основное: сначала как было сохранено, новые — в конец.
        var order = AudioDevices.SavedCycle(host.Settings);
        int Place(string id) { int i = order.FindIndex(o => AudioDevices.SameId(o, id)); return i < 0 ? int.MaxValue : i; }
        var chosen = cycle.Where(c => c.InCycle).OrderBy(c => Place(c.Id)).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (AudioDevices.SetHotkey(hotkey, chosen.Select(c => c.Id).ToList(), out string error))
            Say(HotkeyResult, L.F("Клавиша включена: {0}. Переключает между: {1}.", hotkey.Text, string.Join(", ", chosen.Select(c => Quote(c.Name)))));
        else
            Say(HotkeyResult, error);
        ShowHotkey();
    }

    private void HotkeyOff_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        AudioDevices.ClearHotkey();
        Say(HotkeyResult, L.T("Клавиша отключена. Отмеченные устройства запомнены."));
        ShowHotkey();
    }

    // ───────────────────────── улучшения ─────────────────────────

    private void FxApply_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        var todo = outputs.Where(o => o.FxCanToggle && o.FxOff != o.FxWas).ToList();
        if (todo.Count == 0) { Say(FxResult, L.T("Менять нечего: переключатели стоят так же, как настройки устройств.")); return; }
        var h = host;
        h.BeginBusy();
        Task.Run(() =>
        {
            var done = new List<string>();
            var failed = new List<string>();
            foreach (var row in todo)
            {
                if (AudioDevices.Enhancements.Set(row.Id, row.FxOff, out string error))
                    done.Add(row.FxOff ? L.F("«{0}» — выключены", row.Name) : L.F("«{0}» — включены", row.Name));
                else failed.Add(Quote(row.Name) + ": " + error);
            }
            h.Ui(() =>
            {
                h.EndBusy();
                string text = done.Count > 0 ? L.F("Улучшения: {0}. Подействует после перезагрузки или переподключения устройства.", string.Join("; ", done)) : "";
                if (failed.Count > 0) text += (text.Length > 0 ? " " : "") + L.F("Не удалось: {0} Откройте свойства устройства и выключите улучшения там.", string.Join("; ", failed));
                Say(FxResult, text);
                Reload();
            });
        });
    }

    private void FxRestore_Click(object sender, RoutedEventArgs e)
    {
        if (host == null || !host.Admin) return;
        var h = host;
        h.BeginBusy();
        Task.Run(() =>
        {
            int count = AudioDevices.Enhancements.Restore(out string error);
            h.Ui(() =>
            {
                h.EndBusy();
                string text = count > 0 ? L.F("Улучшения возвращены как были: {0}.", Fmt.Plural(count, "устройство", "устройства", "устройств")) : L.T("Возвращать нечего.");
                Say(FxResult, error != null ? text + " " + error : text);
                Reload();
            });
        });
    }

    private void OpenProperties_Click(object sender, RoutedEventArgs e)
    {
        if (!AudioDevices.OpenSoundWindow()) Say(FxResult, L.T("Не удалось открыть окно «Звук». Откройте его через «Параметры» → «Система» → «Звук»."));
    }
}
