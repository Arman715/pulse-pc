using System.Windows;
using System.Windows.Threading;
using PulsePC.Panels;
using PulsePC.Services;

namespace PulsePC;

/// <summary>
/// Вкладка раскрытой карточки капсулы. Build — один раз при первом показе за открытие карточки; Tick — раз в 1 с,
/// только пока карточка открыта и только у видимой вкладки.
/// </summary>
internal interface ICapsuleTab
{
    string Id { get; }
    FrameworkElement Build(PanelHost host, CapsuleWindow w);
    void Tick();

    /// <summary>Карточка закрылась: отписаться от событий, остановить фоновое (необязательно).</summary>
    void Closed() { }

    /// <summary>Пользователь ушёл на другую вкладку (карточка остаётся открытой): остановить то, что нужно только видимой вкладке.</summary>
    void Hidden() { }
}

/// <summary>
/// Вкладки карточки (каждая регистрирует себя здесь) и один таймер опроса на всю карточку: при смене вкладки старый
/// останавливается, новый запускается; при закрытии карточки — останавливается.
/// </summary>
internal static class CapsuleTabs
{
    private static readonly List<ICapsuleTab> all = new();
    private static DispatcherTimer timer;

    /// <summary>Сколько таймеров опроса сейчас запущено (для проверки: не больше одного, после закрытия — ноль).</summary>
    internal static int TimersAlive { get; private set; }

    static CapsuleTabs()
    {
        // Готовые вкладки регистрируются здесь; пока вкладки нет, оболочка (CapsuleCard) показывает прежние разделы.
        Register(new TabMain());
        Register(new TabSound());
        Register(new TabPlay());
        Register(new TabDevices());
        Register(new TabSystem());
        Register(new TabEvents());
    }

    public static IReadOnlyList<ICapsuleTab> All => all;

    /// <summary>Добавить вкладку; вкладка с тем же Id заменяется.</summary>
    public static void Register(ICapsuleTab tab)
    {
        if (tab == null) return;
        all.RemoveAll(t => t.Id == tab.Id);
        all.Add(tab);
    }

    internal static void Unregister(string id) => all.RemoveAll(t => t.Id == id);

    public static ICapsuleTab Get(string id) => all.FirstOrDefault(t => t.Id == id);

    /// <summary>Число на ярлыке вкладки (0 — без числа): у «Событий» — непрочитанные (число непрочитанных событий).</summary>
    internal static Func<string, int> Badge = id => id == "events" ? Capsule.Unread : 0;

    /// <summary>Запустить опрос заново (прежний таймер останавливается): tick — раз в 1 с.</summary>
    internal static void Start(Action tick)
    {
        Stop();
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => { if (timer == t) { try { tick(); } catch (Exception ex) { Log.Error("капсула: опрос вкладки", ex); } } };
        timer = t;
        TimersAlive++;
        t.Start();
    }

    internal static void Stop()
    {
        if (timer == null) return;
        timer.Stop();
        timer = null;
        TimersAlive--;
    }
}
