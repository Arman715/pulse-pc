using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Раздел «Состояние программы»: какие части программы работают и когда ошиблись, версия, папка данных, права,
/// хвост журнала, «Открыть журнал» и «Скопировать отчёт». Пока раздел на экране, сводка обновляется раз в 5 секунд.
/// Ничего не меняет в системе.
/// </summary>
public partial class StatusPanel : UserControl, ISystemPanel
{
    public sealed class PartRowVm
    {
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        public string Status { get; init; } = "";
        public Severity Level { get; init; }
        public Brush Ink { get; init; } = Palette.Ink1;
        /// <summary>Исходный текст ошибки, если он отличается от пересказа.</summary>
        public string Tip { get; init; }
    }

    public sealed class Fact
    {
        public string Title { get; init; } = "";
        public string Value { get; init; } = "";
        /// <summary>Пояснение под названием (мелко).</summary>
        public string Note { get; init; } = "";
        /// <summary>Длинное значение (путь) — моноширинным под названием, а не справа.</summary>
        public bool Below { get; init; }
    }

    private sealed class Snapshot
    {
        public List<PartState> Parts = new();
        public List<string> Log = new();
        public string Windows = "";
    }

    private PanelHost host;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool loading;
    private static string windowsBuild;
    private ScrollViewer scroller;

    public StatusPanel()
    {
        InitializeComponent();
        timer.Tick += (_, _) => Refresh();
        // Обновляется, только пока раздел виден: ушли на другой раздел или вкладку — таймер стоит.
        IsVisibleChanged += (_, _) => { if (IsVisible) { timer.Start(); Refresh(); } else timer.Stop(); };
        // Панель действий прилипает к низу видимой части раздела, пока её место ниже края (как в «Подсветке»).
        Loaded += (_, _) =>
        {
            scroller ??= FindScroller();
            if (scroller != null) { scroller.ScrollChanged -= Stick; scroller.ScrollChanged += Stick; }
            Stick(null, null);
        };
        Unloaded += (_, _) => { if (scroller != null) scroller.ScrollChanged -= Stick; };
        SizeChanged += (_, _) => Stick(null, null);
    }

    private void Stick(object sender, ScrollChangedEventArgs e)
    {
        if (scroller == null || Bar.ActualHeight < 1 || !Bar.IsVisible) { BarShift.Y = 0; return; }
        try
        {
            // Отсчёт — от области прокрутки (ScrollContentPresenter), а не от самого ScrollViewer: у него бывают поля сверху.
            Visual view = scroller.Template?.FindName("PART_ScrollContentPresenter", scroller) as Visual ?? scroller;
            double y = Bar.TransformToAncestor(view).Transform(new Point(0, 0)).Y - BarShift.Y;
            double over = y + Bar.ActualHeight - scroller.ViewportHeight;
            BarShift.Y = over > 0 ? -over : 0;
        }
        catch (InvalidOperationException) { BarShift.Y = 0; }
    }

    private ScrollViewer FindScroller()
    {
        for (DependencyObject d = this; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv) return sv;
        return null;
    }

    public void Attach(PanelHost h)
    {
        host = h;
        HealthWatch.Start();
        // Снимок раздела для проверки вида (--render-panel … --set status.demo=1): подставные части, только в папке проверки.
        if (Environment.GetEnvironmentVariable("PULSEPC_DATA") is { Length: > 0 } && h.Settings.Get("status.demo") == "1") Demo();
    }

    public void Shown()
    {
        if (IsVisible) timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        if (host == null || loading) return;
        loading = true;
        Task.Run(() =>
        {
            var snap = new Snapshot();
            try
            {
                snap.Parts = HealthWatch.Current.Snapshot();
                snap.Log = Log.Tail(30);
                snap.Windows = windowsBuild ??= HealthWatch.WindowsBuild();
            }
            catch { }
            host.Ui(() =>
            {
                loading = false;
                Show(snap);
                // Высота журнала могла измениться — поставить панель действий к низу, когда раскладка закончится.
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Stick(null, null));
            });
        });
    }

    private void Show(Snapshot snap)
    {
        var parts = snap.Parts;
        var lasting = parts.Where(p => p.Alarm).ToList();
        var failing = parts.Where(p => p.Level == Severity.Bad).ToList();
        var quiet = parts.Where(p => p.Level == Severity.Warn).ToList();
        State.Text = parts.Count == 0 ? L.T("Части программы ещё не отметились.")
            : lasting.Count > 0 ? L.F("Не работает больше {0} минут: {1}.", HealthWatch.AlarmMinutes, Names(lasting))
            : failing.Count > 0 ? L.F("Ошибка: {0}. Программа пробует снова.", Names(failing))
            : quiet.Count > 0 ? L.F("Нет свежих данных: {0}.", Names(quiet))
            : L.T("Все части программы работают.");
        AlarmMark.Visibility = lasting.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Пилюля: сколько частей в каком состоянии («работает: 5 · ждёт игры: 2»).
        Pill.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Pill.Kind = failing.Count > 0 ? PkKind.Bad : quiet.Count > 0 ? PkKind.Warn : PkKind.Good;
        Pill.Text = string.Join(" · ", parts.GroupBy(p => p.Status).OrderBy(g => g.Min(p => -(int)p.Level))
            .Select(g => $"{g.Key}: {g.Count()}"));

        PartsEmpty.Visibility = parts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PartList.Children.Clear();
        foreach (var p in parts)
            PartList.Children.Add(PartCard(new PartRowVm
            {
                Name = L.T(p.Name), Detail = p.Detail, Status = p.Status, Level = p.Level,
                Tip = string.IsNullOrWhiteSpace(p.Raw) || p.Detail.Contains(p.Raw.Trim()) ? null : L.F("Как записала программа: {0}", p.Raw.Trim()),
            }));

        FactList.Children.Clear();
        var facts = new[]
        {
            new Fact { Title = L.T("Версия"), Value = Installer.Version },
            new Fact { Title = "Windows", Value = snap.Windows },
            new Fact { Title = L.T("Права администратора"), Value = host.Admin ? L.T("есть") : L.T("нет"), Note = host.Admin ? "" : L.T("программа только показывает состояние") },
            new Fact { Title = L.T("Папка данных"), Value = SessionStore.Folder, Below = true },
        };
        for (int i = 0; i < facts.Length; i++) FactList.Children.Add(FactRow(facts[i], i == facts.Length - 1));

        LogHead.Note = System.IO.Path.GetFileName(Log.FilePath);
        LogText.Inlines.Clear();
        if (snap.Log.Count == 0) LogText.Inlines.Add(new Run(L.T("Журнал пуст: программа пока ничего в него не записала.")));
        // Новые записи — сверху (как в макете): свежая ошибка видна без прокрутки. Запись — строка с датой и строки после неё
        // (стек вызовов), поэтому переворачиваются записи целиком, а не строки.
        var entries = new List<List<string>>();
        foreach (var line in snap.Log)
        {
            bool head = line.Length > 4 && char.IsDigit(line[0]) && char.IsDigit(line[3]);
            if (head || entries.Count == 0) entries.Add(new List<string>());
            entries[^1].Add(line);
        }
        entries.Reverse();
        bool first = true;
        foreach (var entry in entries)
        {
            // Ошибки — тушью с красной меткой, сведения — серым: глаз сразу находит, что сломалось.
            bool error = entry[0].Contains("[ошибка]");
            for (int k = 0; k < entry.Count; k++)
            {
                if (!first) LogText.Inlines.Add(new LineBreak());
                first = false;
                if (error && k == 0)
                {
                    // Метка ошибки — знаком в тексте, не вложенным элементом: так текст журнала остаётся простым текстом.
                    var mark = new Run("■ ");
                    mark.SetResourceReference(TextElement.ForegroundProperty, "Bad");
                    LogText.Inlines.Add(mark);
                }
                var run = new Run(entry[k]);
                run.SetResourceReference(TextElement.ForegroundProperty, error && k == 0 ? "Ink1" : "Ink3");
                LogText.Inlines.Add(run);
            }
        }
    }

    /// <summary>Часть программы карточкой: название, метка состояния цвета смысла, когда отметилась и чем ошиблась.</summary>
    private static FrameworkElement PartCard(PartRowVm p)
    {
        var s = new StackPanel();
        var head = new DockPanel();
        var chip = new Chip
        {
            Text = p.Status, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            Kind = p.Level switch { Severity.Ok => PkKind.Good, Severity.Warn => PkKind.Warn, Severity.Bad => PkKind.Bad, _ => PkKind.Neutral },
        };
        DockPanel.SetDock(chip, Dock.Right);
        head.Children.Add(chip);
        head.Children.Add(ToolsUi.Text(p.Name, "PkCardTitle"));
        s.Children.Add(head);
        var d = ToolsUi.Text(p.Detail, "Caption", 4);
        d.ToolTip = p.Tip;
        s.Children.Add(d);
        var card = ToolsUi.Card(s, false, new Thickness(14, 12, 14, 12));
        if (p.Level == Severity.Bad) card.SetResourceReference(Border.BorderBrushProperty, "Bad");
        return card;
    }

    /// <summary>Строка «О программе»: название (и пояснение) слева, значение справа; путь — моноширинным под названием.</summary>
    private static FrameworkElement FactRow(Fact f, bool last)
    {
        var g = new Grid();
        ToolsUi.Col(g, ToolsUi.Star(), ToolsUi.Auto);
        var left = new StackPanel();
        var t = ToolsUi.Text(f.Title, "Body");
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
        left.Children.Add(t);
        if (f.Note.Length > 0) left.Children.Add(ToolsUi.Text(f.Note, "Caption"));
        if (f.Below)
        {
            var path = new TextBox
            {
                Text = f.Value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                FontFamily = (FontFamily)Application.Current.FindResource("Mono"), FontSize = 11, TextWrapping = TextWrapping.Wrap, IsTabStop = false,
                Margin = new Thickness(-2, 2, 0, 0),
            };
            path.SetResourceReference(TextBox.ForegroundProperty, "Ink3");
            left.Children.Add(path);
        }
        g.Children.Add(left);
        if (!f.Below)
        {
            var v = ToolsUi.Num(f.Value, 15);
            v.Margin = new Thickness(16, 1, 0, 0);
            v.VerticalAlignment = VerticalAlignment.Top;
            v.TextWrapping = TextWrapping.Wrap;
            v.MaxWidth = 260;
            g.Children.Add(ToolsUi.At(v, 1));
        }
        var row = new Border { Padding = new Thickness(0, 10, 0, 10), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
        row.SetResourceReference(Border.BorderBrushProperty, "Line");
        return row;
    }

    private static string Names(List<PartState> parts) =>
        string.Join(", ", parts.Take(3).Select(p => L.En ? "“" + L.T(p.Name) + "”" : "«" + p.Name + "»")) + (parts.Count > 3 ? " " + L.F("и ещё {0}", parts.Count - 3) : "");

    // ================================================================ кнопки

    private void BtnLog_Click(object sender, RoutedEventArgs e)
    {
        string path = Log.FilePath;
        if (!File.Exists(path)) { Say(L.T("Журнала ещё нет: программа пока ничего в него не записала.")); return; }
        try
        {
            // Блокнот запускается через Проводник, то есть с обычными правами, а не с правами администратора программы.
            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
            if (File.Exists(notepad)) GameLibrary.Launch(new GameEntry { Target = notepad, Arguments = "\"" + path + "\"" });
            else GameLibrary.OpenAsUser(path);
            Say("");
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo(Shell.Explorer, "/select,\"" + path + "\"") { UseShellExecute = false });
                Say(L.F("Блокнот не открылся — журнал показан в папке: {0}.", Path.GetFileName(path)));
            }
            catch (Exception ex) { Say(L.F("Не удалось открыть журнал: {0}", ex.Message)); }
        }
    }

    private void BtnReport_Click(object sender, RoutedEventArgs e)
    {
        if (host == null) return;
        bool admin = host.Admin;
        BtnReport.IsEnabled = false;
        Task.Run(() =>
        {
            string text;
            try { text = HealthWatch.Report(admin); } catch (Exception ex) { text = null; Log.Error("отчёт о состоянии", ex); }
            host.Ui(() =>
            {
                BtnReport.IsEnabled = true;
                if (text == null) { Say(L.T("Не удалось составить отчёт. Подробности — в журнале.")); return; }
                Say(Copy(text)
                    ? L.T("Отчёт скопирован: версия, сборка Windows, состояние частей и последние 100 строк журнала. Имя пользователя и личные папки в нём заменены. Вставьте его в сообщение (Ctrl+V).")
                    : L.T("Буфер обмена занят другой программой. Нажмите ещё раз через пару секунд."));
            });
        });
    }

    /// <summary>Буфер обмена бывает на мгновение занят другой программой — несколько попыток.</summary>
    private static bool Copy(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch { Thread.Sleep(60); }
        }
        return false;
    }

    /// <summary>Итог кнопки — на месте пояснения в панели действий.</summary>
    private void Say(string text)
    {
        Result.Text = text;
        bool shown = !string.IsNullOrEmpty(text);
        Result.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        BarNote.Visibility = shown ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>Подставные части для снимка раздела. Пишет только в журнал папки проверки (PULSEPC_DATA).</summary>
    private static void Demo()
    {
        foreach (var name in new[] { "Видеокарта", "Диски", "История", "Датчики процессора" }) Health.Ok(name);
        Health.Fail("Сеть игры", "Отказано в доступе к таблице соединений");
        Health.Fail("Кадры (PresentMon)", "PresentMon завершился с кодом 5");
        Log.Info("запуск, версия " + Installer.Version);
    }
}
