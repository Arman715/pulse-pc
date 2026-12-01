using System.Windows;
using System.Windows.Controls;
using PulsePC.Panels;
using PulsePC.Services;

namespace PulsePC;

/// <summary>Вкладка «Система»: список разделов слева, открытый раздел справа. Разделы — отдельные элементы из Panels\.</summary>
public partial class MainWindow
{
    public sealed class SystemSection
    {
        /// <summary>Группа в списке и в шапке раздела: «ИГРА», «ВИДЕОКАРТА»…</summary>
        public string Group { get; init; }
        /// <summary>Название — по-русски: по нему открывают раздел («sys:…») и узнают «Состояние программы». Показывается TitleText.</summary>
        public string Title { get; init; }
        public string TitleText => L.T(Title);
        public Func<FrameworkElement> Create { get; init; }
        /// <summary>Для разделов, которые не реализуют ISystemPanel (автозагрузка живёт в разметке окна).</summary>
        public Action Shown { get; init; }
        public FrameworkElement View;
    }

    private readonly List<SystemSection> sections = new();
    private List<SystemSection> allSections = new();
    private System.Windows.Data.ListCollectionView sectionsView;
    private PanelHost panelHost;
    private volatile LiveData live = new();
    private volatile IReadOnlyList<GameSession> sessionSnapshot = Array.Empty<GameSession>();

    private void InitSystem()
    {
        sessionSnapshot = sessions.ToList();
        sessions.CollectionChanged += (_, _) => sessionSnapshot = sessions.ToList();
        // Отметки «просмотрено» общие для «Диагностики», осмотра, раздела «Сбои драйвера» и сторожа — в одних настройках.
        LogMarks.Settings = settings;

        panelHost = new PanelHost
        {
            Admin = admin,
            Settings = settings,
            BeginBusy = () => OnUi(BeginBusy),
            EndBusy = () => OnUi(EndBusy),
            Notify = (title, text, warning, click) => OnUi(() => { if (settings.AlertsEnabled) tray.Notify(title, text, warning, click); }),
            Live = () => live,
            Sessions = () => sessionSnapshot,
            Hardware = () => hw,
            GameFeed = () => recorder.LiveFeed(),
            Ui = OnUi,
            Open = target => OnUi(() => OpenTarget(target)),
        };

        // Разделы выключенных модулей не показываются (раздел «Модули программы»).
        allSections = SystemSections.Build().ToList();
        sections.AddRange(allSections.Where(s => !Modules.SectionHidden(settings, s.Title)));
        // Автозагрузка была отдельной вкладкой; её разметка лежит в окне и переносится в раздел.
        StartupHolder.Children.Remove(StartupBody);
        sections.Insert(sections.FindIndex(s => s.Group == "WINDOWS"), new SystemSection
        {
            Group = "WINDOWS", Title = "Автозагрузка", Create = () => { Panels.SelfAutostart.Attach(StartupBody); return StartupBody; },
            Shown = () => { if (!startupLoaded) LoadStartup(); },
        });
        var view = new System.Windows.Data.ListCollectionView(sections);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(SystemSection.Group)));
        SysList.ItemsSource = view;
        sectionsView = view;
        Modules.Changed += id => OnUi(() => SyncInstantSections(id));

        // Службы разделов: подписка на начало и конец игры, возврат временных изменений после сбоя.
        SystemSections.InitServices(panelHost);
        // Запрос телефона на управление — окно «Разрешить» с кодом поверх всех, даже когда окно программы свёрнуто к часам.
        PhonePairWindow.Watch(panelHost);
        Remote.WindowShown = () => Dispatcher.Invoke(() => !Hidden, System.Windows.Threading.DispatcherPriority.Send, System.Threading.CancellationToken.None, TimeSpan.FromMilliseconds(300));
    }

    /// <summary>Снимок показаний для разделов и панели на телефоне (вызывается на каждом такте).</summary>
    private void UpdateLive()
    {
        var (ping, _, _, _, count) = net.Internet.Stats();
        live = new LiveData
        {
            Recording = recorder.IsRecording,
            Game = recorder.IsRecording ? recorder.CurrentGame ?? "" : "",
            SessionSeconds = recorder.IsRecording ? (DateTime.Now - recorder.StartedAt).TotalSeconds : 0,
            Fps = recorder.IsRecording ? recorder.LiveFps : double.NaN,
            CpuLoad = load,
            CpuGhz = ghz,
            GpuLoad = gpuOk ? gpu.Load : double.NaN,
            GpuTemp = gpuOk ? gpu.Temp : double.NaN,
            GpuFanPct = gpuOk ? gpu.Fan : double.NaN,
            GpuFanRpm = gpuOk ? gpu.FanRpm : double.NaN,
            GpuPowerW = gpuOk ? gpu.Power : double.NaN,
            VramUsedGb = gpuOk && !double.IsNaN(gpu.MemUsed) ? gpu.MemUsed / 1024 : double.NaN,
            RamFreeGb = total > 0 ? avail : double.NaN,
            RamTotalGb = total > 0 ? total : double.NaN,
            PingMs = net.Active && count > 0 ? ping : double.NaN,
            GpuName = hw?.MainGpu?.Name ?? "",
        };
    }

    private void OpenSystem()
    {
        if (SysList.SelectedItem == null) SysList.SelectedIndex = 0;
        else if (SysList.SelectedItem is SystemSection s) { (s.View as ISystemPanel)?.Shown(); s.Shown?.Invoke(); }
    }

    /// <summary>
    /// Перейти по ссылке внутри программы: «tab:Очистка», «tab:Оптимизация», «tab:Диагностика»,
    /// «sys:&lt;раздел «Системы»&gt;», «clean:&lt;пункт очистки&gt;» — «Очистка», где отмечен только этот пункт.
    /// </summary>
    /// <summary>Переход для служебных снимков окна (Panels.WindowShots).</summary>
    internal void ShotTarget(string target) => OpenTarget(target);

    private void OpenTarget(string target)
    {
        if (string.IsNullOrEmpty(target)) return;
        int colon = target.IndexOf(':');
        string kind = colon < 0 ? target : target[..colon], name = colon < 0 ? "" : target[(colon + 1)..];
        switch (kind)
        {
            case "sys": ShowSystemSection(name); break;
            case "clean": OpenCleanFor(name); break;
            case "help": ShowHelp(name); break;
            // «comp:Cpu» (Gpu, Ram, Storage, Board) — подробный вид детали на «Обзоре».
            case "comp" when Enum.TryParse(name, out Comp c): OpenComp(c); break;
            case "theme": ShowThemePicker(); break;
            case "scan": ShowScan(); break;                                                       // «Осмотреть» из капсулы и из справки
            case "whyslow": WhySlow_Click(this, new RoutedEventArgs()); break;
            // служебные снимки: наведение на деталь общего вида, на часть детали, кнопка анимации
            case "hover" when Enum.TryParse(name, out PulsePC.Blueprint.Part hp): OnPartHovered(hp); break;
            case "hot": StyledScene.DebugHot(name); break;
            case "anim": Anim_Click(null, null); break;
            case "scroll" when double.TryParse(name, out double off): SysScroll.ScrollToVerticalOffset(off); break;
            case "tab":
                int index = name switch { "Обзор" => PgOverview, "Сессии" => PgSessions, "История" => PgHistory, "Сеть" => PgNet, "Диагностика" => PgDiag, "Очистка" => PgClean, "Оптимизация" => PgTweaks, "Система" => PgSystem, _ => -1 };
                if (index >= 0) SelectTab(index);
                break;
        }
    }

    /// <summary>
    /// Модуль, который включается без перезапуска («Время в программах»), переключили: его раздел сразу появляется в списке
    /// (на своём месте) или пропадает из него. Остальные модули меняют список после перезапуска — об этом говорит их раздел.
    /// </summary>
    private void SyncInstantSections(string id)
    {
        if (id != Modules.AppTime || sectionsView == null) return;
        bool changed = false;
        foreach (var s in allSections.Where(x => Modules.All.Any(m => m.Id == id && m.Sections.Contains(x.Title))))
        {
            bool hide = Modules.SectionHidden(settings, s.Title);
            if (!hide && !sections.Contains(s))
            {
                // Место по исходному порядку: перед первым видимым разделом, который в полном списке стоит после него.
                int order = allSections.IndexOf(s);
                int at = sections.FindIndex(x => allSections.IndexOf(x) > order);
                sections.Insert(at < 0 ? sections.Count : at, s);
                changed = true;
            }
            else if (hide && sections.Contains(s) && !ReferenceEquals(SysList.SelectedItem, s))
            {
                sections.Remove(s);
                changed = true;
            }
        }
        if (changed) sectionsView.Refresh();
    }

    /// <summary>Открыть вкладку «Система» на нужном разделе (из уведомлений и подсказок).</summary>
    private void ShowSystemSection(string title)
    {
        SelectTab(PgSystem);
        var s = sections.FirstOrDefault(x => x.Title == title);
        if (s != null)
        {
            SysList.SelectedItem = s;
            // Переход по ссылке со страницы: выбранный раздел может быть ниже видимой части списка — показать его.
            try { SysList.ScrollIntoView(s); } catch { }
        }
    }

    private void SysList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SysList.SelectedItem is not SystemSection s) return;
        if (s.View == null)
        {
            try
            {
                s.View = s.Create();
                (s.View as ISystemPanel)?.Attach(panelHost);
            }
            catch (Exception ex)
            {
                s.View = new TextBlock { Text = L.F("Не удалось открыть раздел: {0}", ex.Message), Style = (Style)FindResource("Body") };
            }
        }
        SysKicker.Source = L.T(s.Group) + "  ·  " + s.TitleText.ToUpperInvariant();
        SysHost.Content = s.View;
        SysScroll.ScrollToTop();
        (s.View as ISystemPanel)?.Shown();
        s.Shown?.Invoke();
        Motion.Reveal(SysHost, 0, 6);
    }
}

/// <summary>Состав вкладки «Система». Новые разделы добавляются сюда.</summary>
public static class SystemSections
{
    public static List<MainWindow.SystemSection> Build() => new List<MainWindow.SystemSection>
    {
        Section("ИГРА", "Питание", "PowerPanel"),
        Section("ИГРА", "Обновления Windows", "UpdatesPanel"),
        Section("ИГРА", "Память в игре", "MemoryPanel"),
        Section("ИГРА", "Монитор", "DisplayPanel"),
        // 1.6: что сделать при запуске игры и вернуть после (второй монитор, частота, экран).
        Section("ИГРА", "Сценарии", "ScenariosPanel"),
        Section("ИГРА", "Клавиатура и мышь", "InputPanel"),
        Section("ИГРА", "Звук", "SoundPanel"),
        Section("ИГРА", "Оверлей", "OverlayPanel"),
        Section("ИГРА", "Заряд устройств", "DeviceBatteryPanel"),
        Section("ИГРА", "Подсветка", "LightingPanel"),
        Section("ВИДЕОКАРТА", "Сбои драйвера", "GpuDriverPanel"),
        Section("ВИДЕОКАРТА", GpuVendors.SectionTitle(GpuVendors.MainVendor), "NvidiaPanel"),
        Section("ВИДЕОКАРТА", "Вентиляторы", "FansPanel"),
        Section("WINDOWS", "Оформление", "VisualPanel"),
        Section("WINDOWS", "Файл подкачки", "PagefilePanel"),
        Section("WINDOWS", "Драйверы", "DriversPanel"),
        // 1.6: проверка и исправление дисков средствами Windows (просьба 29.11.2026).
        Section("WINDOWS", "Проверка дисков", "DisksPanel"),
        Section("WINDOWS", "Установленные программы", "ProgramsPanel"),
        Section("ПРИБОРЫ", "Ноутбук", "LaptopPanel", onlyIf: "LaptopCheck"),
        Section("ПРИБОРЫ", "Совет по апгрейду", "UpgradePanel"),
        Section("ПРИБОРЫ", "Электричество", "PowerCostPanel"),
        // 1.6: «Панель на телефоне» и «Пульт с телефона» — один раздел и одна страница на телефоне.
        Section("ПРИБОРЫ", "Телефон", "PhoneSuitePanel"),
        Section("ПРИБОРЫ", "Замер до и после", "BenchPanel"),
        Section("ПРИБОРЫ", "Время в программах", "AppTimePanel"),
        Section("ПРОЧЕЕ", "Язык · Language", "LanguagePanel"),
        Section("ПРОЧЕЕ", "Модули программы", "ModulesPanel"),
        Section("ПРОЧЕЕ", "Капсула", "CapsulePanel"),
        Section("ПРОЧЕЕ", "Обновление программы", "VersionsPanel"),
        Section("ПРОЧЕЕ", "Состояние программы", "StatusPanel"),
    }.Where(s => s != null).ToList();

    private static readonly string[] Services =
    {
        "PowerAuto", "Remote", "UpdateGuard", "MemoryBoost", "DisplayCheck", "InputTuning", "AudioDevices", "GpuDriver", "NvidiaProfiles", "FanControl",
        "VisualFx", "Pagefile", "VersionCheck", "UpgradeAdvisor", "PowerCost", "PhoneServer", "Bench",
        // Версия 1.5: службы подключаются по имени, отсутствующая просто пропускается.
        "HardwareChecks", "StabilityChecks", "LaptopCheck", "ProgramsList", "GameFinder", "HealthScore", "NetDiag",
        "Overlay", "DeviceBattery",
        // Версия 1.6: подсветка (ставит выбранный цвет при запуске, только если пользователь это включил).
        "Lighting",
        // 1.6: сценарии при запуске игры и время в программах.
        "GameScenario", "AppTime",
        // 1.6: капсула у края экрана.
        "Capsule",
    };

    // Пока разделы пишутся, они подключаются по имени: отсутствующий раздел показывает заглушку, а не ломает сборку.
    // onlyIf — служба со статическим свойством bool Applies: раздел показывается, только если оно true (например, «Ноутбук»).
    private static MainWindow.SystemSection Section(string group, string title, string panel, string onlyIf = null)
    {
        if (onlyIf != null)
        {
            try
            {
                var svc = typeof(SystemSections).Assembly.GetType("PulsePC.Services." + onlyIf);
                if (svc?.GetProperty("Applies")?.GetValue(null) is not true) return null;
            }
            catch { return null; }
        }
        return Make(group, title, panel);
    }

    private static MainWindow.SystemSection Make(string group, string title, string panel) => new()
    {
        Group = group, Title = title,
        Create = () =>
        {
            var type = typeof(SystemSections).Assembly.GetType("PulsePC.Panels." + panel);
            return type != null
                ? (FrameworkElement)Activator.CreateInstance(type)
                : new TextBlock { Text = L.T("Раздел ещё не подключён."), Style = (Style)Application.Current.FindResource("Body") };
        },
    };

    public static void InitServices(PanelHost host)
    {
        foreach (var name in Services)
        {
            if (Modules.ServiceSkipped(host.Settings, name)) { Log.Info("модуль выключен, служба не запускается: " + name); continue; }
            try
            {
                var type = typeof(SystemSections).Assembly.GetType("PulsePC.Services." + name);
                type?.GetMethod("Init", new[] { typeof(PanelHost) })?.Invoke(null, new object[] { host });
            }
            catch { }
        }
    }
}
