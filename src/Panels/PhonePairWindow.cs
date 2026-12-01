using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PulsePC.Services;

namespace PulsePC.Panels;

/// <summary>
/// Запрос «Разрешить телефону «…» управлять компьютером?»: отдельное окно поверх всех (даже когда Пульс ПК свёрнут к часам),
/// с кодом из 4 цифр — тем же, что на экране телефона. «Разрешить» — главное действие. Окно не забирает фокус у игры:
/// его открывают щелчком. Закрыли, не решив, — запрос ждёт (2 минуты) в «Телефоны и права».
/// </summary>
public sealed class PhonePairWindow : Window
{
    private static readonly Dictionary<string, PhonePairWindow> open = new();
    private static readonly HashSet<string> seen = new();
    private static PanelHost host;

    private readonly PhonePairPrompt prompt;
    private readonly System.Windows.Threading.DispatcherTimer expiry = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool closing;
    private int closeCalls;
    public string PairId { get; }

    /// <summary>
    /// Закрыть один раз. «Разрешить» → Remote.Changed → Check() закрывает окно ещё внутри щелчка, а потом Decided закрыл бы
    /// его снова (Close у закрывающегося или закрытого окна бросает InvalidOperationException).
    /// </summary>
    public void CloseOnce()
    {
        if (closing) return;
        closing = true;
        closeCalls++;
        Close();
    }

    /// <summary>Следить за запросами (окно программы, при запуске): новый запрос — новое окно, решённый или истёкший — окно закрывается.</summary>
    public static void Watch(PanelHost panelHost)
    {
        if (host != null || panelHost == null) return;
        host = panelHost;
        Remote.Changed += () => host.Ui(Check);
    }

    private static void Check()
    {
        var pending = Remote.Pending();
        foreach (var w in open.Values.ToList())
            if (pending.All(p => p.Id != w.PairId)) w.CloseOnce();
        foreach (var p in pending)
            if (seen.Add(p.Id)) ShowFor(p.Id);
        seen.IntersectWith(pending.Select(p => p.Id).Concat(open.Keys));
    }

    /// <summary>Показать окно запроса (уже открыто — поднять его).</summary>
    public static void ShowFor(string pairId)
    {
        if (open.TryGetValue(pairId, out var w)) { w.Activate(); return; }
        var pair = Remote.Pending().FirstOrDefault(p => p.Id == pairId);
        if (pair == null) return;
        w = new PhonePairWindow(pair);
        open[pairId] = w;
        w.Closed += (_, _) => open.Remove(pairId);
        w.Show();
    }

    private PhonePairWindow(Remote.Pair pair)
    {
        PairId = pair.Id;
        Title = L.T("Пульс ПК — телефон просит управление");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 560;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "Base");
        SetResourceReference(BorderBrushProperty, "Ink1");
        SetResourceReference(TextElement_FontFamily, "TextFont");
        prompt = new PhonePairPrompt { Pair = pair };
        prompt.Build();
        prompt.Decided += CloseOnce;
        Closing += (_, _) => { closing = true; expiry.Stop(); };
        // Запрос живёт 2 минуты и истекает без события: окно проверяет это само, раз в секунду.
        expiry.Tick += (_, _) => { if (Remote.Pending().All(p => p.Id != PairId)) CloseOnce(); };
        expiry.Start();
        Content = prompt;
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseOnce(); };
        // Несколько запросов сразу — окна лесенкой.
        int n = open.Count;
        if (n > 0) { WindowStartupLocation = WindowStartupLocation.Manual; Left = SystemParameters.WorkArea.Width / 2 - 280 + 28 * n; Top = SystemParameters.WorkArea.Height / 2 - 140 + 28 * n; }
    }

    /// <summary>
    /// Проверка (PhoneSection.SelfTest): «Разрешить» и «Отклонить» в окне, когда наблюдатель тоже закрывает окно на событие
    /// Remote.Changed (как в программе: host.Ui на потоке окна — сразу), — без исключения, окно закрыто один раз, запрос решён.
    /// Окно — за пределами экрана, без значка на панели задач и без фокуса.
    /// </summary>
    internal static string TestDecide(string pairId, bool approve)
    {
        Action watch = Check;
        Remote.Changed += watch;
        PhonePairWindow w = null;
        int closed = 0;
        try
        {
            var pair = Remote.Pending().FirstOrDefault(p => p.Id == pairId);
            if (pair == null) return "нет запроса";
            foreach (var p in Remote.Pending()) seen.Add(p.Id);          // наблюдатель не открывает окна других запросов
            w = new PhonePairWindow(pair) { WindowStartupLocation = WindowStartupLocation.Manual, Left = SystemParameters.VirtualScreenLeft - 1500, Top = SystemParameters.VirtualScreenTop, ShowInTaskbar = false };
            open[pairId] = w;
            seen.Add(pairId);
            w.Closed += (_, _) => { closed++; open.Remove(pairId); };
            w.Show();
            var button = w.prompt.Buttons[approve ? 1 : 0];
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (closed != 1 || w.closeCalls != 1) return $"окно закрыто {closed} раз, Close вызван {w.closeCalls} раз";
            if (open.ContainsKey(pairId)) return "окно осталось в списке открытых";
            if (Remote.Pending().Any(p => p.Id == pairId)) return "запрос не решён";
            return "";
        }
        catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        finally
        {
            Remote.Changed -= watch;
            if (w != null && closed == 0) try { w.Close(); } catch { }
        }
    }

    private static readonly DependencyProperty TextElement_FontFamily = System.Windows.Documents.TextElement.FontFamilyProperty;
}

/// <summary>Содержимое окна запроса. В режиме снимков: --render-panel PhonePairPrompt (первый ждущий запрос).</summary>
public sealed class PhonePairPrompt : UserControl, ISystemPanel
{
    public Remote.Pair Pair { get; set; }
    /// <summary>«Отклонить» и «Разрешить» (для проверки).</summary>
    internal Button[] Buttons { get; private set; } = Array.Empty<Button>();
    /// <summary>Решение принято (разрешили или отклонили) — окно закрывается.</summary>
    public event Action Decided;

    public PhonePairPrompt() { Padding = new Thickness(24, 22, 24, 20); }

    public void Attach(PanelHost host)
    {
        Pair ??= Remote.Pending().FirstOrDefault();
        Build();
    }

    public void Shown() { }

    public void Build()
    {
        var col = new StackPanel();
        Content = col;
        if (Pair == null) { col.Children.Add(PhoneUi.Text(L.T("Запросов нет."), "Body")); return; }
        bool app = Pair.Kind == "android";

        col.Children.Add(PhoneUi.Strong(L.F("Разрешить телефону «{0}» управлять компьютером?", Pair.Name), 19));
        var from = PhoneUi.Text(L.F("Запрос пришёл из домашней сети, адрес {0}, {1}. Проверьте, что на телефоне тот же код:",
            Pair.Ip, app ? L.T("приложение Пульс ПК") : L.T("браузер")), "Body");
        from.Margin = new Thickness(0, 8, 0, 12);
        col.Children.Add(from);

        var digits = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (char c in Pair.Code ?? "")
        {
            var cell = new Border { Width = 44, Height = 54, BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 6, 0) };
            cell.SetResourceReference(Border.BorderBrushProperty, "Ink1");
            var t = new TextBlock { Text = c.ToString(), FontSize = 30, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "Din");
            t.SetResourceReference(TextBlock.ForegroundProperty, "Ink1");
            cell.Child = t;
            digits.Children.Add(cell);
        }
        System.Windows.Automation.AutomationProperties.SetName(digits, L.F("Код {0}", string.Join(" ", (Pair.Code ?? "").ToCharArray())));
        col.Children.Add(digits);

        var after = PhoneUi.Text(L.T("После разрешения телефон увидит показатели. Кнопки, звук и остальное включите в «Телефоны и права» — сейчас все права выключены."), "Body");
        after.Margin = new Thickness(0, 16, 0, 14);
        col.Children.Add(after);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var no = PhoneUi.Button(L.T("Отклонить"));
        var yes = PhoneUi.Button(L.T("Разрешить"), "Primary");
        yes.Margin = new Thickness(0);
        string id = Pair.Id;
        no.Click += (_, _) => { Remote.Reject(id); Decided?.Invoke(); };
        yes.Click += (_, _) => { Remote.Approve(id); Decided?.Invoke(); };
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        Buttons = new[] { no, yes };
        col.Children.Add(buttons);
    }
}
