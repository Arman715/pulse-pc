using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Что можно показать в оверлее (порядок в табличке — порядок в настройке, см. OverlayOptions.Items).</summary>
/// Battery — заряд беспроводных устройств (DeviceBattery); хранится отдельной настройкой overlay.battery, см. OverlayOptions.Battery.
public enum OverlayItem { Fps, Low1, FrameGraph, Gpu, Cpu, Vram, Ping, Clock, Battery }

/// <summary>Почему оверлей сейчас виден или спрятан.</summary>
public enum OverlayState { Off, NoGame, Minimized, NotForeground, HiddenByKey, Shown }

/// <summary>Показания для таблички. NaN — показания нет (в табличке «—»).</summary>
public sealed class OverlayReading
{
    public double Fps = double.NaN, Low1 = double.NaN, MedianFps = double.NaN;
    /// <summary>
    /// FPS самой игры при генерации кадров (NaN — генерации нет): тогда FPS показывается как «N FG · M без FG» — но только если
    /// числа и правда заметно различаются (<see cref="Overlay.Generating"/>).
    /// </summary>
    public double AppFps = double.NaN;
    /// <summary>FPS не записывается (осторожный режим, запись выключена): в ячейке FPS это слово вместо «—». Пусто — как обычно.</summary>
    public string FpsOff = "";
    public double GpuLoad = double.NaN, GpuTemp = double.NaN, CpuLoad = double.NaN, VramGb = double.NaN, PingMs = double.NaN;
    /// <summary>Температура процессора из MSI Afterburner (NaN — Afterburner не запущен).</summary>
    public double CpuTemp = double.NaN;
    /// <summary>Температура процессора была, а теперь пропала (Afterburner закрыли): показывается «— °C» охрой.</summary>
    public bool CpuTempLost;
    /// <summary>Пинг до сервера игры (иначе — до интернета).</summary>
    public bool PingToServer;
    /// <summary>
    /// В игре, но сервер игры не найден (одиночная игра, осторожный режим, сервер ещё не определён): показан пинг до интернета
    /// (1.1.1.1) — с подписью «интернет», чтобы его не принимали за пинг игры.
    /// </summary>
    public bool PingToInternet;
    /// <summary>Сервер на ping не отвечает — это пинг узла прямо перед ним (показывается с «≈»).</summary>
    public bool PingNear;
    /// <summary>Частота монитора, на котором игра, Гц (NaN — неизвестна): светофор FPS считается от неё.</summary>
    public double RefreshHz = double.NaN;
    /// <summary>Время кадра за ~10 с по отрезкам, мс (NaN — в отрезке не было кадров).</summary>
    public float[] FrameMs = Array.Empty<float>();
    /// <summary>Заряд беспроводных устройств (до трёх, самые разряженные первыми); пусто — показывать нечего.</summary>
    public DeviceCharge[] Charges = Array.Empty<DeviceCharge>();
    public DateTime Now = DateTime.Now;
    /// <summary>Строка под табличкой (почему нет FPS); пусто — строки нет.</summary>
    public string Note = "";

    public bool FpsDrop => Overlay.IsFpsDrop(Fps, MedianFps);
    public bool GpuHot => Overlay.IsGpuHot(GpuTemp);
    public bool PingBad => Overlay.IsPingBad(PingMs);

    /// <summary>Подставные числа: предпросмотр в разделе и проверочный режим без игры.</summary>
    public static OverlayReading Sample(int tick = 0, bool alarm = false)
    {
        var frames = new float[60];
        for (int i = 0; i < frames.Length; i++)
        {
            int k = (i + tick) % 60;
            frames[i] = (float)(6.9 + 0.6 * Math.Sin(k * 0.7) + 0.35 * Math.Sin(k * 2.3));
            if (k == 17 || k == 44) frames[i] = alarm ? 31f : 11.5f;      // рывок (красным) — только в тревожном примере
        }
        return new OverlayReading
        {
            Fps = alarm ? 52 : 144 + 3 * Math.Sin(tick * 0.9), Low1 = alarm ? 41 : 97, MedianFps = 143,
            GpuLoad = 93 + (tick % 3), GpuTemp = alarm ? 87 : 67, CpuLoad = 61 - (tick % 4), VramGb = 5.4, PingMs = 14 + (tick % 2),
            FrameMs = frames, Now = DateTime.Now, Charges = DeviceBattery.SampleOverlay(), RefreshHz = 144,
        };
    }
}

/// <summary>
/// Оверлей поверх игры: отдельное прозрачное окно программы (как у Xbox Game Bar), в процесс игры ничего не встраивается —
/// ни хуков DirectX, ни библиотек, ни чтения памяти игры. Виден, только если он включён, идёт запись игры и окно игры
/// на переднем плане. Показания — из уже существующих источников: LiveData (видеокарта, процессор, видеопамять, пинг до
/// интернета), запись кадров PresentMon (FPS, скользящий 1 %, время кадра) и пинг до сервера игры (GameNet). Новых опросов нет.
/// </summary>
public static class Overlay
{
    public const double GpuHotC = 85, PingBadMs = 150, FpsDropShare = 0.6, MinFpsForDrop = 30;
    /// <summary>Отступ от края экрана, DIP.</summary>
    public const double EdgeMargin = 16;
    public const string Dash = "—";

    private static PanelHost host;
    private static OverlayOptions options = new();
    private static OverlayWindow window;
    private static DispatcherTimer timer;
    private static bool hiddenByKey, fpsOnly, hotkeyWanted, hotkeyRegistered, closed;
    /// <summary>Когда в последний раз что-то было красным (для «показывать только при проблемах»).</summary>
    private static DateTime lastProblem = DateTime.MinValue;
    /// <summary>«Только при проблемах»: сколько ещё держать табличку после того, как всё снова в порядке.</summary>
    public const double ProblemHoldSeconds = 5;
    private static int gamePid, tickNo;
    private static HwndSource msgWindow;
    private static string demo, shotsDir;
    private static bool demoAlarm;
    private static DateTime lastError = DateTime.MinValue;
    private static readonly Stopwatch tickCost = new();
    private static long tickCount;
    private static readonly Dictionary<int, string> imageByPid = new();

    /// <summary>Почему оверлей сейчас виден или спрятан (для раздела).</summary>
    public static OverlayState State { get; private set; } = OverlayState.Off;
    /// <summary>Игра, над которой оверлей показывается или ждёт.</summary>
    public static string Game { get; private set; } = "";
    /// <summary>Почему горячая клавиша не включилась; null — всё в порядке.</summary>
    public static string HotkeyProblem { get; private set; }

    /// <summary>Игра сейчас в исключительном полноэкранном режиме: программа выводит оверлей, но Windows не показывает его поверх игры.</summary>
    public static bool Exclusive { get; private set; }

    /// <summary>Игры, в которых за этот запуск программы встречался исключительный полноэкранный режим (для подсказки в разделе).</summary>
    public static IReadOnlyCollection<string> ExclusiveGames { get { lock (exclusiveGames) return exclusiveGames.ToArray(); } }
    private static readonly HashSet<string> exclusiveGames = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Сочетание сейчас занято программой (игра на переднем плане).</summary>
    public static bool HotkeyActive => hotkeyRegistered;
    /// <summary>Состояние или настройки изменились (поток интерфейса).</summary>
    public static event Action Changed;

    public static bool Enabled => options.Enabled;
    /// <summary>Табличка сейчас на экране (поток интерфейса): тогда показания нужны часто (Metrics.Interest).</summary>
    public static bool Showing => window?.IsVisible == true;
    /// <summary>Служба запущена (Init был); в снимке раздела без окна программы — нет.</summary>
    public static bool Ready => host != null;
    public static OverlayOptions Current => options.Clone();
    /// <summary>Сколько в среднем занимает один такт оверлея в потоке интерфейса, мс (для замера нагрузки).</summary>
    public static double AvgTickMs => tickCount == 0 ? 0 : tickCost.Elapsed.TotalMilliseconds / tickCount;

    // ───────────────────────── запуск и настройки ─────────────────────────

    public static void Init(PanelHost panelHost)
    {
        host = panelHost;
        options = OverlayOptions.Load(host.Settings);
        // Проверочный режим без игры (только без прав администратора): подставные числа поверх тестового окна.
        // PULSEPC_OVERLAY_DEMO=1 — «игра» = любое окно другой программы на переднем плане;
        // PULSEPC_OVERLAY_DEMO=<заголовок окна> — «игра» = это окно, табличка — в углу этого окна;
        // PULSEPC_OVERLAY_SHOTS=<папка> — снимки экрана под окном для всех размеров и раскладок.
        if (!host.Admin)
        {
            demo = Environment.GetEnvironmentVariable("PULSEPC_OVERLAY_DEMO") is { Length: > 0 } d ? d : null;
            shotsDir = demo != null && Environment.GetEnvironmentVariable("PULSEPC_OVERLAY_SHOTS") is { Length: > 0 } s ? s : null;
            demoAlarm = Environment.GetEnvironmentVariable("PULSEPC_OVERLAY_DEMO_ALARM") == "1";
        }
        // Выход из программы: окно оверлея закрывается вместе с главным (иначе оно держало бы программу открытой).
        var main = Application.Current?.MainWindow;
        if (main != null) main.Closed += (_, _) => Shutdown();
        if (Application.Current != null) Application.Current.Exit += (_, _) => Shutdown();
        // Без игры такт оверлея не нужен (кроме «показывать всегда»): он стоит и запускается с началом игры.
        GameHooks.Started += (_, _) => Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Wake));
        Restart();
    }

    /// <summary>
    /// Игра началась: запустить такт, если он стоял (без игры и без «всегда» он не крутится). Зовёт окно прямо в такте, где
    /// началась запись (поток окна), — не дожидаясь обработчиков начала игры (схема питания, память), которые идут раньше.
    /// </summary>
    internal static void Wake()
    {
        if (closed || timer == null || !(options.Enabled || demo != null)) return;
        if (!timer.IsEnabled) timer.Start();
        Tick();
    }

    /// <summary>Нужен ли такт оверлея дальше. Чистая функция: игра идёт, «показывать всегда» или проверочный режим.</summary>
    internal static bool TimerNeeded(bool enabled, bool gameFeed, bool always, bool demoMode) => (enabled || demoMode) && (gameFeed || always || demoMode);

    /// <summary>Включить или выключить оверлей (меню значка у часов, раздел). Сохраняет настройку.</summary>
    public static void SetEnabled(bool on)
    {
        if (host == null) return;
        options.Enabled = on;
        try { options.Save(host.Settings); host.Settings.Save(); } catch (Exception ex) { Log.Error("оверлей: сохранение настройки", ex); }
        Restart();
        Changed?.Invoke();
    }

    /// <summary>Новые настройки из раздела (уже сохранены разделом).</summary>
    public static void Apply(OverlayOptions o)
    {
        if (o == null || host == null) return;
        var hk = options.Hotkey;
        options = o.Clone();
        options.Hotkey = hk;      // клавиша меняется только через TrySetHotkey: там проверяется, свободна ли она
        if (!options.Cycle) fpsOnly = false;
        ApplyCapture();
        Restart();
        if (State == OverlayState.Shown) Tick();
        Changed?.Invoke();
    }

    private static void Restart()
    {
        if (closed) return;
        if (options.Enabled || demo != null)
        {
            timer ??= MakeTimer();
            var interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(options.Rate, 1, 4));
            if (timer.Interval != interval) timer.Interval = interval;
            if (!timer.IsEnabled) timer.Start();
            HookForeground(true);
        }
        else
        {
            timer?.Stop();
            HookForeground(false);
            SetHotkey(false);
            HideWindow();
            SetState(OverlayState.Off, "");
        }
    }

    private static DispatcherTimer MakeTimer()
    {
        // 1, 2 или 4 раза в секунду (настройка, по умолчанию 2), без анимаций; приоритет ниже ввода и отрисовки окна программы.
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) => Tick();
        return t;
    }

    private static void Shutdown()
    {
        if (closed) return;
        closed = true;
        try { timer?.Stop(); } catch { }
        try { HookForeground(false); } catch { }
        try { SetHotkey(false); } catch { }
        try { window?.Close(); } catch { }
        window = null;
        try { msgWindow?.Dispose(); } catch { }
        msgWindow = null;
    }

    // ───────────────────────── когда виден ─────────────────────────

    /// <summary>
    /// Решение «показывать ли»: включён И идёт запись игры И окно игры на переднем плане и не свёрнуто И не спрятан клавишей.
    /// </summary>
    public static OverlayState Decide(bool enabled, bool recording, bool gameForeground, bool minimized, bool hiddenByHotkey, bool always = false)
    {
        if (!enabled) return OverlayState.Off;
        // «Показывать всегда»: вне игры (её нет, свёрнута или впереди другое окно) — виден; клавишей прячется только в игре.
        bool inGame = recording && gameForeground && !minimized;
        if (always && !inGame) return OverlayState.Shown;
        if (!recording) return OverlayState.NoGame;
        if (minimized) return OverlayState.Minimized;
        if (!gameForeground) return OverlayState.NotForeground;
        if (hiddenByHotkey) return OverlayState.HiddenByKey;
        return OverlayState.Shown;
    }

    /// <summary>Одна фраза для раздела: что с оверлеем сейчас.</summary>
    public static string StateText(OverlayState state, string game, SoundHotkey hotkey, bool exclusive = false) => state switch
    {
        OverlayState.Shown when string.IsNullOrEmpty(game) => L.T("Оверлей показывается всегда — поверх любых окон. FPS появится, когда запустится игра."),
        OverlayState.Shown when exclusive => L.F("«{0}» в исключительном полноэкранном режиме — поверх него Windows может не показывать оверлей. Если его не видно, включите в игре режим экрана «Без рамки» или «Полноэкранный в окне».", game),
        OverlayState.Off => L.T("Оверлей выключен."),
        OverlayState.NoGame => L.T("Оверлей включён: он появится поверх игры, когда она запущена и её окно на переднем плане."),
        OverlayState.Minimized => L.F("Оверлей включён. Игра «{0}» свёрнута — оверлей спрятан.", game),
        OverlayState.NotForeground => L.F("Оверлей включён. Игра «{0}» сейчас не на переднем плане — оверлей спрятан.", game),
        OverlayState.HiddenByKey => L.F("Оверлей спрятан клавишей {0}. Нажмите её ещё раз в игре, чтобы вернуть.", hotkey.Text),
        _ => L.F("Оверлей виден поверх «{0}».", game),
    };

    private static void SetState(OverlayState state, string game)
    {
        if (state == State && game == Game) return;
        State = state; Game = game ?? "";
        Changed?.Invoke();
    }

    private static void Tick()
    {
        if (closed) return;
        tickCost.Start();
        try { TickCore(); }
        catch (Exception ex)
        {
            // Никаких исключений наружу: оверлей просто прячется, ошибка — в журнал не чаще раза в 10 минут.
            if ((DateTime.Now - lastError).TotalMinutes >= 10) { lastError = DateTime.Now; Log.Error("оверлей", ex); }
            HideWindow();
            // Оверлей спрятан — сочетание не должно оставаться занятым (следующий такт займёт его снова, если всё в порядке).
            try { SetHotkey(false); } catch { }
        }
        finally { tickCost.Stop(); tickCount++; }
    }

    private static void TickCore()
    {
        tickNo++;
        LiveGameFeed feed = demo != null ? new LiveGameFeed { Pid = -1, Game = L.T("Проверка оверлея") } : host?.GameFeed?.Invoke();
        // Игры нет и не «всегда»: такт останавливается (2 пробуждения в секунду впустую); вернёт его начало игры (Wake).
        if (timer != null && timer.IsEnabled && !TimerNeeded(options.Enabled, feed != null, options.Always, demo != null)) timer.Stop();
        int pid = feed?.Pid ?? 0;
        // Новая игра — снова видно; имена процессов — заново (номер процесса мог достаться другой программе).
        if (pid != gamePid) { gamePid = pid; hiddenByKey = false; fpsOnly = false; imageByPid.Clear(); lastLogged = -1; logsThisGame = 0; exclusiveWarned = false; }

        var game = feed == null ? default : demo != null ? DemoWindow() : FindGameWindow(feed);
        bool always = options.Always && demo == null;
        var state = Decide(options.Enabled || demo != null, feed != null, game.Foreground, game.Minimized, hiddenByKey, always);
        bool inGame = feed != null && game.Foreground && !game.Minimized && game.Hwnd != IntPtr.Zero;
        if (pendingExclusive != null && (!inGame || state == OverlayState.Off)) NotifyExclusive();
        // Клавиша занята, только пока игра на переднем плане: в других программах сочетание остаётся свободным (и при «всегда»).
        SetHotkey(inGame && state is OverlayState.Shown or OverlayState.HiddenByKey);
        SetState(state, inGame || state != OverlayState.Shown ? feed?.Game : null);
        if (demo == null && feed != null && options.Enabled) Diagnose(state);
        // Где стоять: в игре — у её окна; «всегда» вне игры — на мониторе окна переднего плана.
        IntPtr anchor = inGame ? game.Hwnd : always ? OutsideGameWindow() : IntPtr.Zero;
        if (state != OverlayState.Shown || anchor == IntPtr.Zero) { HideWindow(); return; }

        // Вид: свой у этой игры, если человек его создал, иначе общий.
        var look = demo != null || !inGame ? options : OverlayOptions.ForGame(host?.Settings, options, feed?.Game);
        var reading = demo != null ? OverlayReading.Sample(tickNo, demoAlarm) : Read(inGame ? feed : null, look);
        reading.RefreshHz = RefreshOf(anchor);
        if (demo == null && inGame) reading.Note = NoteFor(feed, look);
        // Заряд — только если включён и хотя бы у одного устройства он известен.
        var shown = Shown(look, reading.Charges.Length > 0, fpsOnly);
        if (shown.Items.Count == 0) { HideWindow(); return; }
        // «Только при проблемах»: что-то красное — видно и ещё несколько секунд после.
        if (HasProblem(reading, shown)) lastProblem = DateTime.Now;
        else if (look.OnlyProblems && (DateTime.Now - lastProblem).TotalSeconds > ProblemHoldSeconds) { HideWindow(); return; }
        EnsureWindow();
        window.View.Show(reading, shown);
        Place(anchor, shown, reassert: tickNo % 2 == 0, onGame: inGame);
        if (!window.IsVisible) { window.Show(); Place(anchor, shown, reassert: true, onGame: inGame); }
        if (shotsDir != null) ShotStep(game.Hwnd);
        else if (demo != null && tickNo % 120 == 0)
            Log.Info($"оверлей (проверка): тактов {tickCount}, в среднем {AvgTickMs:0.000} мс на такт в потоке интерфейса");
    }

    // ───────────────────────── почему нет FPS ─────────────────────────
    private const double NoteSeconds = 20;
    private static int notePid;
    private static string noteWhy;
    private static double noteShown;
    private static DateTime noteLast;
    /// <summary>Часы (подменяются в самопроверке).</summary>
    internal static Func<DateTime> NoteClock = () => DateTime.Now;

    /// <summary>
    /// Пояснение вместо непонятного «—»: первые 20 секунд, пока оверлей виден в этой игре, дальше остаётся «—», чтобы не мешать.
    /// </summary>
    private static string NoteFor(LiveGameFeed feed, OverlayOptions look)
    {
        string why = feed?.NoFps ?? "";
        if (why.Length == 0 || look.OnlyProblems || !(look.Has(OverlayItem.Fps) || look.Has(OverlayItem.Low1) || look.Has(OverlayItem.FrameGraph))) { noteWhy = ""; return ""; }
        if (notePid != feed.Pid || noteWhy != why) { notePid = feed.Pid; noteWhy = why; noteShown = 0; noteLast = NoteClock(); }
        // Считается время на экране: оверлей спрятан (Alt+Tab) — отсчёт стоит.
        var at = NoteClock();
        noteShown += Math.Clamp((at - noteLast).TotalSeconds, 0, 2);
        noteLast = at;
        return noteShown > NoteSeconds ? ShortNote(why) : NoteText(why, CautiousMode.Current?.By == "manual", host?.Admin == true);
    }

    /// <summary>
    /// После 20 секунд подробного пояснения: в осторожном режиме остаётся короткая строка (жалоба 05.12: «надпись очень маленькая»,
    /// прочерк FPS принимали за поломку), в остальных случаях — ничего.
    /// </summary>
    public static string ShortNote(string why) => why == "cautious" ? L.T("FPS выкл. — осторожный режим") : "";

    /// <summary>
    /// Слово в ячейке FPS вместо «—», когда FPS не записывается по понятной причине: осторожный режим или запись выключена в меню.
    /// Без прав администратора FPS не «выключен», а недоступен — там остаётся «—» и пояснение «запустите от имени администратора».
    /// </summary>
    public static string FpsOffWord(string why, bool admin = true) => why == "cautious" || (why == "off" && admin) ? L.T("выкл.") : "";

    public static string NoteText(string why, bool byHand, bool admin) => why switch
    {
        "cautious" when byHand => L.T("FPS выключен для этой игры. Включить: Пульс ПК → «Оверлей»"),
        "cautious" => L.T("FPS выключен: античит. Включить: Пульс ПК → «Оверлей»"),
        "off" when !admin => L.T("FPS нет: запустите Пульс ПК от имени администратора"),
        "off" => L.T("Запись FPS выключена: меню значка Пульс ПК у часов"),
        _ => "",
    };

    // ───────────────────────── почему не виден ─────────────────────────
    private static int lastLogged = -1, logsThisGame;
    private static bool exclusiveWarned;
    /// <summary>Игра, о которой ещё не сказали, что оверлей поверх неё мог быть не виден.</summary>
    private static string pendingExclusive;

    private static void NotifyExclusive()
    {
        string game = pendingExclusive;
        pendingExclusive = null;
        if (game == null) return;
        host?.Notify(L.T("Оверлей мог быть не виден поверх игры"), L.F("«{0}» шла в исключительном полноэкранном режиме — поверх него Windows может не показывать оверлей. Включите в игре режим «Без рамки».", game), false, () => host.Open("sys:Оверлей"));
    }

    /// <summary>
    /// Журнал причин (смена состояния, не больше 40 записей за игру) и исключительный полноэкранный режим: в нём Windows не
    /// показывает поверх игры чужие окна, и внешний оверлей не виден, хотя программа его выводит. Признак — от самой Windows
    /// (SHQueryUserNotificationState = QUNS_RUNNING_D3D_FULL_SCREEN). Человеку — одно уведомление за игру, что переключить.
    /// </summary>
    private static void Diagnose(OverlayState state)
    {
        int quns = 0;
        try { SHQueryUserNotificationState(out quns); } catch { }
        bool exclusive = quns == 3;
        // Признак — только пока игра на переднем плане и оверлей должен быть виден: в другое время Windows говорит о другом окне.
        if (state == OverlayState.Shown)
        {
            bool changed = exclusive != Exclusive;
            Exclusive = exclusive;
            lock (exclusiveGames) { if (exclusive) exclusiveGames.Add(Game); else changed |= exclusiveGames.Remove(Game); }
            if (changed) Changed?.Invoke();
        }
        else if (Exclusive) { Exclusive = false; Changed?.Invoke(); }
        int key = (int)state * 10 + (exclusive ? 1 : 0);
        if (key != lastLogged && logsThisGame < 40)
        {
            lastLogged = key; logsThisGame++;
            IntPtr fg = GetForegroundWindow();
            int fgPid = 0;
            if (fg != IntPtr.Zero) GetWindowThreadProcessId(fg, out fgPid);
            Log.Info($"оверлей: {state}; игра «{Game}» (процесс {gamePid}); впереди окно процесса {fgPid} «{(fgPid > 0 ? ImageOf(fgPid) : "")}»"
                     + (exclusive ? "; игра в исключительном полноэкранном режиме — Windows не показывает поверх неё другие окна" : ""));
        }
        // Уведомление — не сразу: пока полноэкранная игра впереди, Windows придерживает уведомления. Покажется, когда игра уйдёт
        // с переднего плана или закроется (TickCore).
        if (exclusive && state == OverlayState.Shown && !exclusiveWarned)
        {
            exclusiveWarned = true;
            pendingExclusive = Game;
        }
    }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>Показания для таблички; feed == null — вне игры («показывать всегда»): без FPS и кадров, пинг — до интернета.</summary>
    private static OverlayReading Read(LiveGameFeed feed, OverlayOptions options)
    {
        var live = host.Live();
        var r = new OverlayReading
        {
            GpuLoad = live.GpuLoad, GpuTemp = live.GpuTemp, CpuLoad = live.CpuLoad, VramGb = live.VramUsedGb, Now = DateTime.Now,
            CpuTemp = options.Has(OverlayItem.Cpu) ? Afterburner.CpuTempC() : double.NaN,
            CpuTempLost = options.Has(OverlayItem.Cpu) && Afterburner.Lost,
            // Из памяти: заряд опрашивается раз в несколько минут службой DeviceBattery, оверлей новых запросов не делает.
            Charges = DeviceBattery.ForOverlay(),
        };
        if (feed == null)
        {
            if (options.Has(OverlayItem.Ping)) r.PingMs = live.PingMs;
            return r;
        }
        var cap = feed.Frames;
        r.FpsOff = cap == null ? FpsOffWord(feed.NoFps, host?.Admin == true) : "";
        if (cap != null)
        {
            // FPS «сейчас» — как на «Обзоре»: за последнюю секунду; кадры не идут дольше 2,5 с — показания нет.
            bool fresh = (DateTime.Now - cap.LiveAt).TotalSeconds < 2.5;
            if (fresh) r.Fps = cap.LiveFps;
            if (options.Has(OverlayItem.Low1) || options.Has(OverlayItem.FrameGraph) || options.Has(OverlayItem.Fps))
            {
                // Кадры не идут (загрузка, пауза) — 1 % и график тоже «—», а не числа полуминутной давности.
                if (fresh)
                {
                    var recent = cap.Recent(30, 10, 60);
                    r.Low1 = recent.Low1Fps; r.MedianFps = recent.MedianFps; r.FrameMs = recent.FrameMs; r.AppFps = recent.AppFps;
                }
            }
        }
        if (options.Has(OverlayItem.Ping))
        {
            // Сервер игры найден, но молчит и узел перед ним не найден — прочерк, а не пинг до интернета: тот
            // (обычно 1–5 мс до ближайшего Cloudflare) выглядел как пинг игры (жалоба 29.11: «в игре 50–60, в оверлее 2»).
            var (server, near, found) = feed.ServerPing?.Invoke() ?? (double.NaN, false, false);
            r.PingToServer = !double.IsNaN(server);
            r.PingNear = near;
            r.PingMs = r.PingToServer ? server : found ? double.NaN : live.PingMs;
            // Сервер игры не найден вовсе (одиночная игра, осторожный режим, сервер ещё не определился, нет прав администратора):
            // это пинг до 1.1.1.1 (обычно 2–10 мс), а не до игры — подписывается «интернет». Раньше он выглядел как пинг игры:
            // «пинг неправильно показывает в оверлее» (TikTok, 07.12).
            r.PingToInternet = !r.PingToServer && !found && !double.IsNaN(r.PingMs);
        }
        return r;
    }

    // ───────────────────────── окно игры ─────────────────────────

    private readonly struct GameWindow
    {
        public IntPtr Hwnd { get; init; }
        public bool Foreground { get; init; }
        public bool Minimized { get; init; }
    }

    /// <summary>Окно игры сейчас впереди и не свёрнуто (для капсулы: Alt+Tab в браузер — игра не впереди).</summary>
    public static bool GameInFront(LiveGameFeed feed)
    {
        if (feed == null) return false;
        var g = FindGameWindow(feed);
        return g.Foreground && !g.Minimized;
    }

    /// <summary>Окно переднего плана принадлежит игре: тот же процесс или процесс с тем же именем. Описатели процессов не держатся.</summary>
    private static GameWindow FindGameWindow(LiveGameFeed feed)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return default;
        GetWindowThreadProcessId(fg, out int pid);
        if (pid == 0 || pid == Environment.ProcessId) return default;
        bool mine = pid == feed.Pid || (feed.Image.Length > 0 && string.Equals(ImageOf(pid), feed.Image, StringComparison.OrdinalIgnoreCase));
        if (!mine) return default;
        return new GameWindow { Hwnd = fg, Foreground = true, Minimized = IsIconic(fg) };
    }

    private static string ImageOf(int pid)
    {
        if (imageByPid.TryGetValue(pid, out var name)) return name;
        try { using var p = Process.GetProcessById(pid); name = p.ProcessName; } catch { name = ""; }
        if (imageByPid.Count > 256) imageByPid.Clear();
        imageByPid[pid] = name;
        return name;
    }

    /// <summary>Проверочный режим: «игра» — окно с заданным заголовком (или любое чужое окно на переднем плане при «1»).</summary>
    private static GameWindow DemoWindow()
    {
        if (demo == "1")
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return default;
            GetWindowThreadProcessId(fg, out int pid);
            var cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            if (pid == Environment.ProcessId || cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return default;
            return new GameWindow { Hwnd = fg, Foreground = true, Minimized = IsIconic(fg) };
        }
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var title = new StringBuilder(256);
            GetWindowText(h, title, title.Capacity);
            if (title.ToString() != demo) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found == IntPtr.Zero ? default : new GameWindow { Hwnd = found, Foreground = true, Minimized = IsIconic(found) };
    }

    // ───────────────────────── окно оверлея ─────────────────────────

    private static void EnsureWindow()
    {
        if (window != null) return;
        window = new OverlayWindow();
        window.EnsureHandle();
        ApplyCapture();
    }

    /// <summary>
    /// «Не попадать в запись и стрим»: Windows не отдаёт окно программам записи и захвата экрана (OBS, Xbox Game Bar,
    /// Discord), а на мониторе оно видно как обычно. Работает с Windows 10 версии 2004; на старых — без эффекта.
    /// </summary>
    private static void ApplyCapture()
    {
        if (window == null || window.Handle == IntPtr.Zero) return;
        try { SetWindowDisplayAffinity(window.Handle, options.NoCapture ? WdaExcludeFromCapture : WdaNone); } catch { }
    }

    private const uint WdaNone = 0, WdaExcludeFromCapture = 0x11;
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    /// <summary>Что попадёт в табличку: заряд (если есть), «только FPS» после клавиши по кругу.</summary>
    public static OverlayOptions Shown(OverlayOptions look, bool haveCharges, bool onlyFps)
    {
        var shown = look.WithBattery(haveCharges);
        if (onlyFps && shown.Items.Count > 1)
            shown.Items = shown.Has(OverlayItem.Fps) ? new() { OverlayItem.Fps } : new() { shown.Items[0] };
        return shown;
    }

    /// <summary>Есть ли сейчас в табличке что-то красное (тревога).</summary>
    public static bool HasProblem(OverlayReading r, OverlayOptions shown) =>
        shown.Items.Any(i => Segments(i, r, shown).Any(s => s.Alarm));

    // Частота монитора (для светофора FPS): по описателю монитора, перечитывается раз в 10 с.
    private static IntPtr refreshMon;
    private static double refreshHz = double.NaN;
    private static DateTime refreshAt;

    private static double RefreshOf(IntPtr hwnd)
    {
        try
        {
            IntPtr mon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (mon == refreshMon && (DateTime.Now - refreshAt).TotalSeconds < 10) return refreshHz;
            refreshMon = mon; refreshAt = DateTime.Now; refreshHz = double.NaN;
            var mi = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (mon == IntPtr.Zero || !GetMonitorInfoEx(mon, ref mi)) return refreshHz;
            var dm = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
            if (EnumDisplaySettings(mi.Device, -1, ref dm) && dm.DisplayFrequency > 1) refreshHz = dm.DisplayFrequency;
        }
        catch { refreshHz = double.NaN; }
        return refreshHz;
    }

    private static void HideWindow()
    {
        try { if (window?.IsVisible == true) window.Hide(); } catch { }
    }

    /// <summary>
    /// Левый верхний угол окна размером w×h в выбранной точке области (tl, tc, tr, ml, mr, bl, bc, br) с отступом margin
    /// и точным сдвигом dx, dy (всё в пикселях экрана). Табличка не уходит за край области.
    /// </summary>
    public static (int X, int Y) PlaceIn(int left, int top, int right, int bottom, int w, int h, string corner, int margin, int dx = 0, int dy = 0)
    {
        if (corner is not { Length: 2 }) corner = "tr";
        int x = corner[1] switch { 'l' => left + margin, 'c' => (left + right - w) / 2, _ => right - margin - w };
        int y = corner[0] switch { 't' => top + margin, 'm' => (top + bottom - h) / 2, _ => bottom - margin - h };
        x += dx; y += dy;
        // Табличка шире области (маленькое окно игры) — прижать к левому/верхнему краю, но не за пределы.
        x = Math.Max(left, Math.Min(x, right - w));
        y = Math.Max(top, Math.Min(y, bottom - h));
        return (x, y);
    }

    /// <summary>
    /// Поставить окно в угол монитора, на котором окно игры (с учётом масштаба этого монитора), и подтвердить «поверх всех».
    /// Игра на весь экран — угол всего монитора, игра в окне — угол рабочей области (без панели задач).
    /// </summary>
    private static void Place(IntPtr gameHwnd, OverlayOptions look, bool reassert, bool onGame = true)
    {
        IntPtr gameMon = MonitorFromWindow(gameHwnd, MonitorDefaultToNearest);
        // Выбран свой монитор (например, второй: поверх игры на весь экран оверлей бывает не виден) — угол его рабочей области.
        IntPtr pinned = demo == null ? MonitorByDevice(options.Monitor) : IntPtr.Zero;
        IntPtr mon = pinned != IntPtr.Zero ? pinned : gameMon;
        bool elsewhere = pinned != IntPtr.Zero && pinned != gameMon;
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return;
        var area = mi.Work;
        RECT g = default;
        bool gotGame = onGame && !elsewhere && GetWindowRect(gameHwnd, out g);
        bool fullscreen = gotGame && g.Left <= mi.Monitor.Left && g.Top <= mi.Monitor.Top && g.Right >= mi.Monitor.Right && g.Bottom >= mi.Monitor.Bottom;
        if (fullscreen) area = mi.Monitor;
        // «Угол окна игры»: у игры в окне — угол её картинки (клиентской области, без рамки и заголовка), в пределах монитора.
        else if (gotGame && options.AnchorWindow && ClientArea(gameHwnd) is { } c) area = Clip(c, mi.Monitor);
        if (demo != null && demo != "1" && gotGame) area = g;      // проверочный режим: угол тестового окна, а не всего экрана
        uint dpi = 96;
        try { if (GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0) dpi = dx; } catch { }
        double scale = dpi / 96.0;
        window.View.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = window.View.DesiredSize;
        int w = (int)Math.Ceiling(size.Width * scale), h = (int)Math.Ceiling(size.Height * scale);
        var (x, y) = PlaceIn(area.Left, area.Top, area.Right, area.Bottom, w, h, look.Corner, (int)Math.Round(EdgeMargin * scale),
            (int)Math.Round(look.OffsetX * scale), (int)Math.Round(look.OffsetY * scale));
        IntPtr me = window.Handle;
        bool moved = !GetWindowRect(me, out var cur) || cur.Left != x || cur.Top != y;
        if (moved || reassert)
            SetWindowPos(me, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
    }

    /// <summary>Клиентская область окна в координатах экрана; null — не получилась или пустая (окно свёрнуто).</summary>
    private static RECT? ClientArea(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var c) || c.Right <= 0 || c.Bottom <= 0) return null;
        var p = new POINT();
        if (!ClientToScreen(hwnd, ref p)) return null;
        return new RECT { Left = p.X, Top = p.Y, Right = p.X + c.Right, Bottom = p.Y + c.Bottom };
    }

    /// <summary>Область, обрезанная по монитору (окно игры могло наполовину уйти за край).</summary>
    private static RECT Clip(RECT a, RECT m) =>
        ClipArea(a.Left, a.Top, a.Right, a.Bottom, m.Left, m.Top, m.Right, m.Bottom) is var (l, t, r, b) ? new RECT { Left = l, Top = t, Right = r, Bottom = b } : m;

    /// <summary>Пересечение двух прямоугольников; пустое пересечение — второй целиком. Чистая функция (самопроверка).</summary>
    public static (int L, int T, int R, int B) ClipArea(int l, int t, int r, int b, int ml, int mt, int mr, int mb)
    {
        int L = Math.Max(l, ml), T = Math.Max(t, mt), R = Math.Min(r, mr), B = Math.Min(b, mb);
        return R - L < 40 || B - T < 40 ? (ml, mt, mr, mb) : (L, T, R, B);
    }

    // ───────────────────────── выбор монитора ─────────────────────────

    /// <summary>Монитор для выбора в разделе: имя устройства Windows, номер по порядку, основной ли и размер в пикселях.</summary>
    public readonly record struct MonitorChoice(string Device, int Number, bool Primary, int Width, int Height);

    private static List<(IntPtr Handle, MonitorChoice Info)> monitorCache;
    private static DateTime monitorAt;

    /// <summary>Мониторы, которые видит Windows (основной — первым). Перечитываются не чаще раза в 5 с: Place зовёт это каждый такт.</summary>
    private static List<(IntPtr Handle, MonitorChoice Info)> MonitorList()
    {
        if (monitorCache != null && (DateTime.Now - monitorAt).TotalSeconds < 5) return monitorCache;
        var raw = new List<(IntPtr, string, bool, int, int, int)>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
            {
                var mi = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfoEx(m, ref mi))
                    raw.Add((m, mi.Device ?? "", (mi.Flags & 1) != 0, mi.Monitor.Right - mi.Monitor.Left, mi.Monitor.Bottom - mi.Monitor.Top, mi.Monitor.Left));
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        // Основной — первым, остальные слева направо: так номера совпадают с тем, как мониторы стоят на столе.
        int n = 0;
        monitorCache = raw.OrderByDescending(x => x.Item3).ThenBy(x => x.Item6)
                          .Select(x => (x.Item1, new MonitorChoice(x.Item2, ++n, x.Item3, x.Item4, x.Item5))).ToList();
        monitorAt = DateTime.Now;
        return monitorCache;
    }

    /// <summary>Мониторы для раздела «Оверлей» (пусто — не удалось перечислить).</summary>
    public static IReadOnlyList<MonitorChoice> Monitors() { monitorAt = DateTime.MinValue; return MonitorList().Select(x => x.Info).ToList(); }

    /// <summary>Описатель монитора по имени устройства; пусто или такого монитора нет — IntPtr.Zero (оверлей у игры).</summary>
    private static IntPtr MonitorByDevice(string device)
    {
        if (string.IsNullOrEmpty(device)) return IntPtr.Zero;
        foreach (var (h, info) in MonitorList())
            if (string.Equals(info.Device, device, StringComparison.OrdinalIgnoreCase)) return h;
        return IntPtr.Zero;
    }

    /// <summary>Подпись монитора в разделе: «Монитор 2 · 2560×1440», у основного — «(основной)».</summary>
    public static string MonitorTitle(MonitorChoice m) =>
        (m.Primary ? L.F("Монитор {0} (основной)", m.Number) : L.F("Монитор {0}", m.Number)) + $" · {m.Width}×{m.Height}";

    /// <summary>«Показывать всегда» вне игры: окно переднего плана (по нему — монитор) или весь рабочий стол.</summary>
    private static IntPtr OutsideGameWindow()
    {
        IntPtr fg = GetForegroundWindow();
        return fg != IntPtr.Zero ? fg : GetDesktopWindow();
    }

    // ───────────────────────── смена окна переднего плана ─────────────────────────

    private static IntPtr fgHook;
    private static WinEventProc fgProc;        // делегат держится в поле, иначе сборщик мусора убрал бы его из-под Windows

    /// <summary>
    /// Сообщение Windows «сменилось окно переднего плана» (обычное событие для программ, без внедрения в игру): после Alt+Tab
    /// оверлей прячется и сочетание освобождается сразу, а не через полсекунды на следующем такте.
    /// </summary>
    private static void HookForeground(bool on)
    {
        if (on && fgHook == IntPtr.Zero)
        {
            fgProc ??= (_, _, _, _, _, _, _) =>
            {
                if (closed) return;
                Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Tick));
            };
            fgHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, fgProc, 0, 0, WinEventOutOfContext);
        }
        else if (!on && fgHook != IntPtr.Zero)
        {
            UnhookWinEvent(fgHook);
            fgHook = IntPtr.Zero;
        }
    }

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private const uint EventSystemForeground = 0x0003, WinEventOutOfContext = 0x0000;
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);

    // ───────────────────────── горячая клавиша ─────────────────────────

    private const int HotkeyId = 0x5A02, WmHotkey = 0x0312, HotkeyTaken = 1409;
    private const uint ModNoRepeat = 0x4000;

    private static void SetHotkey(bool want)
    {
        if (want == hotkeyWanted) return;
        hotkeyWanted = want;
        if (want)
        {
            int code = Register(options.Hotkey);
            hotkeyRegistered = code == 0;
            string problem = code == 0 ? null : RegisterError(options.Hotkey, code);
            if (problem != HotkeyProblem) { HotkeyProblem = problem; Changed?.Invoke(); }
        }
        else if (hotkeyRegistered)
        {
            Unregister();
            hotkeyRegistered = false;
        }
    }

    /// <summary>
    /// Сменить сочетание (из раздела, поток интерфейса). Сначала проверяется, свободно ли оно в Windows; если занято — прежнее
    /// остаётся. Сочетание держится только пока игра на переднем плане, поэтому для проверки оно занимается на миг.
    /// </summary>
    public static bool TrySetHotkey(SoundHotkey hotkey, AppSettings settings, out string error)
    {
        error = hotkey.Problem();
        if (error != null) return false;
        var previous = options.Hotkey;
        if (hotkeyRegistered) { Unregister(); hotkeyRegistered = false; }
        int code = Register(hotkey);
        if (code != 0)
        {
            error = RegisterError(hotkey, code);
            if (hotkeyWanted) hotkeyRegistered = Register(previous) == 0;
            return false;
        }
        if (hotkeyWanted) hotkeyRegistered = true; else Unregister();
        options.Hotkey = hotkey;
        HotkeyProblem = null;
        if (settings != null)
        {
            settings.Set(OverlayOptions.KHotkey, hotkey.ToString());
            try { settings.Save(); } catch (Exception ex) { Log.Error("оверлей: сохранение клавиши", ex); }
        }
        Changed?.Invoke();
        return true;
    }

    private static string RegisterError(SoundHotkey hotkey, int code) => code == HotkeyTaken
        ? L.F("Сочетание {0} уже занято другой программой или самой Windows. Выберите другое.", hotkey.Text)
        : L.F("Windows не приняла сочетание {0} (ошибка {1}). Выберите другое.", hotkey.Text, code);

    private static int Register(SoundHotkey hotkey)
    {
        try
        {
            if (msgWindow == null)
            {
                // Окно только для сообщений: его нет ни на экране, ни на панели задач.
                msgWindow = new HwndSource(new HwndSourceParameters("PulsePC.Overlay") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0 });
                msgWindow.AddHook(WndProc);
            }
            return RegisterHotKey(msgWindow.Handle, HotkeyId, hotkey.Modifiers | ModNoRepeat, (uint)hotkey.Vk) ? 0 : Math.Max(1, Marshal.GetLastWin32Error());
        }
        catch { return 1; }
    }

    private static void Unregister()
    {
        try { if (msgWindow != null) UnregisterHotKey(msgWindow.Handle, HotkeyId); } catch { }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey || wParam.ToInt64() != HotkeyId) return IntPtr.Zero;
        handled = true;
        // Нажали в тот миг, когда игра уже ушла с переднего плана, — не переключать: такт сразу освободит сочетание.
        bool gameInFront;
        try { gameInFront = demo != null || (host?.GameFeed?.Invoke() is { } feed && FindGameWindow(feed).Foreground); }
        catch { gameInFront = false; }
        if (gameInFront) (hiddenByKey, fpsOnly) = NextKeyState(hiddenByKey, fpsOnly, options.Cycle);
        Tick();
        return IntPtr.Zero;
    }

    /// <summary>Клавиша: просто «показать / спрятать» или по кругу «всё → только FPS → скрыт → всё».</summary>
    public static (bool Hidden, bool FpsOnly) NextKeyState(bool hidden, bool onlyFps, bool cycle) =>
        !cycle ? (!hidden, false) : hidden ? (false, false) : onlyFps ? (true, false) : (false, true);

    // ───────────────────────── числа и подписи ─────────────────────────

    /// <summary>Уровень значения для светофора: нет цвета, хорошо, внимание, плохо.</summary>
    public enum Lv { None, Good, Warn, Bad }

    /// <summary>Кусок значения: число, единица, уровень для светофора и тревога (красным в режиме «только тревога»).</summary>
    public readonly record struct Seg(string Text, string Unit, Lv Level, bool Alarm)
    {
        public Seg(string text, string unit, bool alarm) : this(text, unit, alarm ? Lv.Bad : Lv.None, alarm) { }
    }

    /// <summary>FPS относительно частоты монитора: от 90 % — хорошо, от 60 % — внимание, ниже — плохо.</summary>
    public static Lv FpsLevel(double fps, double refreshHz, double medianFps)
    {
        if (double.IsNaN(fps)) return Lv.None;
        if (double.IsNaN(refreshHz) || refreshHz < 30) return IsFpsDrop(fps, medianFps) ? Lv.Bad : Lv.Good;
        double share = fps / refreshHz;
        return share >= 0.9 ? Lv.Good : share >= 0.6 ? Lv.Warn : Lv.Bad;
    }

    /// <summary>
    /// Делить FPS на «FG / без FG» только при настоящей генерации кадров: кадров на экране хотя бы в 1,4 раза больше, чем рисует
    /// игра (×2, ×3, ×4 и с запасом на колебания). «150 FG · 150 без FG» (жалоба 07.12) — генерации нет, одно число.
    /// </summary>
    public static bool Generating(double fps, double appFps) =>
        !double.IsNaN(fps) && !double.IsNaN(appFps) && appFps > 0 && fps >= FgMinRatio * appFps;
    public const double FgMinRatio = 1.4;

    public static bool IsFpsDrop(double fps, double medianFps) =>
        !double.IsNaN(fps) && !double.IsNaN(medianFps) && medianFps >= MinFpsForDrop && fps < FpsDropShare * medianFps;
    public static bool IsGpuHot(double temp, double hot = GpuHotC) => !double.IsNaN(temp) && temp >= hot;
    public static bool IsPingBad(double ms, double bad = PingBadMs) => !double.IsNaN(ms) && ms >= bad;

    public static string Whole(double v) => double.IsNaN(v) || double.IsInfinity(v) ? Dash : Math.Round(v).ToString("0", L.Culture);
    public static string Tenth(double v) => double.IsNaN(v) || double.IsInfinity(v) ? Dash : v.ToString("0.0", L.Culture);

    /// <summary>Подпись в табличке (коротко, заглавными).</summary>
    public static string Label(OverlayItem item) => item switch
    {
        OverlayItem.Fps => "FPS",
        OverlayItem.Low1 => L.Pick("1 %", "1% LOW"),
        OverlayItem.FrameGraph => L.Pick("ВРЕМЯ КАДРА", "FRAME TIME"),
        OverlayItem.Gpu => L.Pick("ВИДЕОКАРТА", "GPU"),
        OverlayItem.Cpu => L.Pick("ПРОЦЕССОР", "CPU"),
        OverlayItem.Vram => L.Pick("ВИДЕОПАМЯТЬ", "VRAM"),
        OverlayItem.Ping => L.Pick("ПИНГ", "PING"),
        OverlayItem.Battery => L.Pick("ЗАРЯД", "BATTERY"),
        _ => L.Pick("ВРЕМЯ", "TIME"),
    };

    /// <summary>Значок показания для подписи «значками» (контур 18×18, рисуется линией). У заряда свои значки устройств.</summary>
    public static Geometry Icon(OverlayItem item)
    {
        string d = item switch
        {
            OverlayItem.Fps => "M2,13 A7,7 0 1 1 16,13 M9,13 L13,7",
            OverlayItem.Low1 => "M9,2 V12 M5,8 L9,12 L13,8 M3,16 H15",
            OverlayItem.FrameGraph => "M1,13 L5,9 L8,12 L12,4 L17,8",
            OverlayItem.Gpu => "M1,5 H17 V13 H1 Z M9,9 m-2.6,0 a2.6,2.6 0 1 0 5.2,0 a2.6,2.6 0 1 0 -5.2,0 M3,13 V16",
            OverlayItem.Cpu => "M5,5 H13 V13 H5 Z M7,2 V5 M11,2 V5 M7,13 V16 M11,13 V16 M2,7 H5 M2,11 H5 M13,7 H16 M13,11 H16",
            OverlayItem.Vram => "M1,6 H17 V12 H1 Z M4,8 V10 M7,8 V10 M10,8 V10 M13,8 V10 M3,12 V15 M15,12 V15",
            OverlayItem.Ping => "M3,16 V13 M7,16 V10 M11,16 V7 M15,16 V3",
            OverlayItem.Clock => "M9,2 A7,7 0 1 1 8.99,2 Z M9,5 V9 L12,11",
            _ => "M2,9 H16",
        };
        var g = Geometry.Parse(d);
        g.Freeze();
        return g;
    }

    /// <summary>
    /// Значение показания кусками с уровнями для светофора (пороги — из вида o: температура видеокарты, пинг).
    /// Тревога (Alarm) — как раньше: FPS заметно ниже обычного, видеокарта от порога, пинг от порога, заряд 15 % и ниже.
    /// Температура процессора — только из MSI Afterburner, если он запущен (своего драйвера у программы нет).
    /// </summary>
    public static Seg[] Segments(OverlayItem item, OverlayReading r, OverlayOptions o = null)
    {
        double hot = o?.GpuHot ?? GpuHotC, pingBad = o?.PingBad ?? PingBadMs;
        static Seg Part(string text, string unit, Lv level = Lv.None, bool alarm = false) =>
            text == Dash ? new(text, "", Lv.None, false) : new(text, unit, level, alarm);
        static Lv Temp(double t, double hot) => double.IsNaN(t) ? Lv.None : t >= hot ? Lv.Bad : t >= hot - 10 ? Lv.Warn : Lv.Good;
        switch (item)
        {
            case OverlayItem.Fps:
                // Генерация кадров: на экране N кадров, из них игра нарисовала M — показываем оба числа. Только когда
                // сгенерированные кадры правда есть: числа почти равны (FG выключен, в игре его нет) — одно число, без «FG».
                if (Generating(r.Fps, r.AppFps))
                    return new[] { Part(Whole(r.Fps), "FG", FpsLevel(r.Fps, r.RefreshHz, r.MedianFps), r.FpsDrop), Part(Whole(r.AppFps), L.T("без FG")) };
                // FPS не записывается по понятной причине (осторожный режим) — слово вместо прочерка: «—» принимали за поломку.
                if (double.IsNaN(r.Fps) && !string.IsNullOrEmpty(r.FpsOff)) return new[] { new Seg(r.FpsOff, "", Lv.None, false) };
                return new[] { Part(Whole(r.Fps), "", FpsLevel(r.Fps, r.RefreshHz, r.MedianFps), r.FpsDrop) };
            case OverlayItem.Low1: return new[] { Part(Whole(r.Low1), "", FpsLevel(r.Low1, r.RefreshHz, double.NaN)) };
            case OverlayItem.Gpu:
                if (double.IsNaN(r.GpuTemp)) return new[] { Part(Whole(r.GpuLoad), "%") };
                if (double.IsNaN(r.GpuLoad)) return new[] { Part(Whole(r.GpuTemp), "°C", Temp(r.GpuTemp, hot), IsGpuHot(r.GpuTemp, hot)) };
                return new[] { Part(Whole(r.GpuLoad), "%"), Part(Whole(r.GpuTemp), "°C", Temp(r.GpuTemp, hot), IsGpuHot(r.GpuTemp, hot)) };
            case OverlayItem.Cpu:
                // Температура процессора — только если запущен MSI Afterburner (своего драйвера у программы нет).
                // Температура была и пропала (Afterburner закрыли) — «— °C» охрой, чтобы это было видно в игре.
                if (double.IsNaN(r.CpuTemp) && r.CpuTempLost) return new[] { Part(Whole(r.CpuLoad), "%"), new Seg(Dash, "°C", Lv.Warn, false) };
                if (double.IsNaN(r.CpuTemp)) return new[] { Part(Whole(r.CpuLoad), "%") };
                var cl = r.CpuTemp >= 95 ? Lv.Bad : r.CpuTemp >= 85 ? Lv.Warn : Lv.Good;
                return new[] { Part(Whole(r.CpuLoad), "%"), Part(Whole(r.CpuTemp), "°C", cl) };
            case OverlayItem.Vram: return new[] { Part(Tenth(r.VramGb), L.T("ГБ")) };
            case OverlayItem.Ping:
                var pl = double.IsNaN(r.PingMs) ? Lv.None : r.PingMs >= pingBad ? Lv.Bad : r.PingMs >= 60 ? Lv.Warn : Lv.Good;
                return new[] { Part((r.PingNear && !double.IsNaN(r.PingMs) ? "≈" : "") + Whole(r.PingMs), r.PingToInternet ? L.T("мс · интернет") : L.T("мс"), pl, IsPingBad(r.PingMs, pingBad)) };
            case OverlayItem.Clock: return new[] { Part(r.Now.ToString("HH:mm", L.Culture), "") };
            case OverlayItem.Battery:
                // Значки устройств и молнию «заряжается» рисует табличка (BatteryStrip); здесь — числа.
                if (r.Charges.Length == 0) return new[] { Part(Dash, "") };
                return r.Charges.Select(c =>
                {
                    bool low = DeviceBattery.IsLow(c);
                    var lv = low ? Lv.Bad : c.Charging != true && c.Percent is <= 30 ? Lv.Warn : Lv.Good;
                    return Part((c.Approx ? "≈" : "") + Whole(c.Percent ?? double.NaN), "%", lv, low);
                }).ToArray();
            default: return Array.Empty<Seg>();
        }
    }

    /// <summary>Самые широкие значения — по ним ширина ячейки, чтобы табличка не «прыгала» при смене цифр.</summary>
    public static Seg[] Widest(OverlayItem item) => item switch
    {
        OverlayItem.Fps or OverlayItem.Low1 => new[] { new Seg("000", "", false) },
        OverlayItem.Gpu => new[] { new Seg("100", "%", false), new Seg("100", "°C", false) },
        OverlayItem.Cpu => new[] { new Seg("100", "%", false) },
        OverlayItem.Vram => new[] { new Seg("00,0", L.T("ГБ"), false) },
        OverlayItem.Ping => new[] { new Seg("000", L.T("мс"), false) },
        OverlayItem.Clock => new[] { new Seg("00:00", "", false) },
        OverlayItem.Battery => new[] { new Seg("100", "%", false) },
        _ => Array.Empty<Seg>(),
    };

    // ───────────────────────── проверочные снимки ─────────────────────────

    private static int shotIdx = -1, shotWait;

    private static readonly (string Name, string Size, bool Column, string Corner, bool All)[] ShotPlan =
    {
        ("s-row", "s", false, "tr", false), ("m-row", "m", false, "tr", false), ("l-row", "l", false, "tr", false),
        ("s-col", "s", true, "tr", false), ("m-col", "m", true, "tr", false), ("l-col", "l", true, "tr", false),
        ("m-row-all", "m", false, "tl", true), ("m-col-all", "m", true, "br", true), ("l-col-all", "l", true, "bl", true),
    };

    /// <summary>Проверочный режим: по очереди все размеры и раскладки, каждый — снимок экрана под тестовым окном.</summary>
    private static void ShotStep(IntPtr gameHwnd)
    {
        if (shotIdx < 0) { shotIdx = 0; ApplyShot(); return; }
        if (++shotWait < 3) return;       // полторы секунды: окно перестроилось и встало на место
        try
        {
            Directory.CreateDirectory(shotsDir);
            if (GetWindowRect(gameHwnd, out var r))
            {
                using var bmp = new System.Drawing.Bitmap(r.Right - r.Left, r.Bottom - r.Top);
                using (var gr = System.Drawing.Graphics.FromImage(bmp))
                {
                    // Снимок экрана с CAPTUREBLT: в него попадают и прозрачные (layered) окна — то есть сам оверлей.
                    IntPtr screen = GetDC(IntPtr.Zero), dst = gr.GetHdc();
                    try { BitBlt(dst, 0, 0, bmp.Width, bmp.Height, screen, r.Left, r.Top, 0x00CC0020 | 0x40000000); }
                    finally { gr.ReleaseHdc(dst); ReleaseDC(IntPtr.Zero, screen); }
                }
                bmp.Save(Path.Combine(shotsDir, $"{L.Code}-{(demoAlarm ? "alarm-" : "")}{ShotPlan[shotIdx].Name}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        catch (Exception ex) { Log.Error("оверлей: проверочный снимок", ex); }
        shotIdx++;
        shotWait = 0;
        if (shotIdx >= ShotPlan.Length)
        {
            try
            {
                File.WriteAllText(Path.Combine(shotsDir, $"{L.Code}-done.txt"),
                    $"тактов {tickCount}, в среднем {AvgTickMs:0.000} мс на такт (поток интерфейса); процессорное время программы {Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds:0.00} с");
            }
            catch { }
            shotsDir = null;
            return;
        }
        ApplyShot();
    }

    private static void ApplyShot()
    {
        var p = ShotPlan[shotIdx];
        options.Size = p.Size; options.Layout = p.Column ? "column" : "row"; options.Corner = p.Corner;
        options.Items = p.All ? Enum.GetValues<OverlayItem>().ToList() : OverlayOptions.DefaultItems.ToList();
    }

    // ───────────────────────── самопроверка ─────────────────────────

    /// <summary>
    /// Логика на подставных данных: настройки, «когда виден», размещение, числа и подписи, скользящий 1 %, раскладка таблички,
    /// фильтры «игр по поведению». Плюс что видно на этом ПК (мониторы и их масштаб). Ничего не меняет и окон не показывает.
    /// PULSEPC_OVERLAY_RENDER=&lt;папка&gt; — ещё и снимки таблички во всех размерах и раскладках на светлой и тёмной картинке
    /// (картинки — PULSEPC_OVERLAY_BG_LIGHT / PULSEPC_OVERLAY_BG_DARK, иначе заливка).
    /// </summary>
    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        // Настройки: по умолчанию выключено, FPS, 1 %, видеокарта, процессор; Ctrl+Shift+O; запись и чтение.
        var fresh = OverlayOptions.Load(new AppSettings());
        Check("по умолчанию выключен", !fresh.Enabled);
        Check("по умолчанию: FPS, 1 %, видеокарта, процессор", fresh.Items.SequenceEqual(new[] { OverlayItem.Fps, OverlayItem.Low1, OverlayItem.Gpu, OverlayItem.Cpu }));
        {
            // Температура процессора из MSI Afterburner: есть — «% · °C»; была и пропала — «— °C» охрой; не было — только «%».
            var withT = new OverlayReading { CpuLoad = 40, CpuTemp = 67 };
            var lost = new OverlayReading { CpuLoad = 40, CpuTempLost = true };
            var noAb = new OverlayReading { CpuLoad = 40 };
            var sw = Segments(OverlayItem.Cpu, withT); var sl = Segments(OverlayItem.Cpu, lost); var sn = Segments(OverlayItem.Cpu, noAb);
            Check("процессор: температура из Afterburner рядом с загрузкой", sw.Length == 2 && sw[1].Text == "67" && sw[1].Unit == "°C");
            Check("Afterburner закрыли — «— °C» охрой, а не молча пропадает", sl.Length == 2 && sl[1].Text == Dash && sl[1].Unit == "°C" && sl[1].Level == Lv.Warn);
            Check("без Afterburner — только загрузка", sn.Length == 1);
        }
        Check("клавиша по умолчанию Ctrl+Shift+O и она допустима", fresh.Hotkey.ToString() == "Ctrl+Shift+O" && fresh.Hotkey.Problem() == null && fresh.Hotkey.Vk == 'O');
        var st = new AppSettings();
        var o = new OverlayOptions { Enabled = true, Items = new() { OverlayItem.Clock, OverlayItem.Ping, OverlayItem.Fps }, Corner = "bl", Size = "l", Layout = "column", Opacity = 65, Hotkey = new SoundHotkey(true, true, false, false, "F9") };
        o.Save(st);
        var back = OverlayOptions.Load(st);
        Check("настройки записываются и читаются", back.Enabled && back.Corner == "bl" && back.Size == "l" && back.Column && back.Opacity == 65
              && back.Hotkey.ToString() == "Ctrl+Alt+F9" && back.Items.SequenceEqual(new[] { OverlayItem.Clock, OverlayItem.Ping, OverlayItem.Fps }));
        {
            // Монитор для оверлея: по умолчанию — где игра; выбранный записывается и читается; неизвестный — снова у игры.
            var ms = new AppSettings();
            var mo = new OverlayOptions { Monitor = @"\\.\DISPLAY2" };
            mo.Save(ms);
            var mb = OverlayOptions.Load(ms);
            var md = new OverlayOptions(); md.Save(ms);
            Check("монитор оверлея: по умолчанию у игры, выбранный сохраняется, пустой не пишется в настройки",
                  fresh.Monitor == "" && mb.Monitor == @"\\.\DISPLAY2" && ms.Get(OverlayOptions.KMonitor, null) == null && OverlayOptions.Load(ms).Monitor == "");
            Check("отключённый или пустой монитор — оверлей у игры", MonitorByDevice("") == IntPtr.Zero && MonitorByDevice(@"\\.\НЕТ-ТАКОГО") == IntPtr.Zero);
        }
        var none = new OverlayOptions { Items = new() };
        none.Save(st);
        Check("пустой выбор остаётся пустым", OverlayOptions.Load(st).Items.Count == 0);
        st.Set(OverlayOptions.KCorner, "middle"); st.Set(OverlayOptions.KSize, "xxl"); st.Set(OverlayOptions.KOpacity, "7"); st.Set(OverlayOptions.KHotkey, "Q");
        st.Set(OverlayOptions.KItems, "Fps,CpuTemp,Garbage,Gpu");
        var bad = OverlayOptions.Load(st);
        Check("непонятные значения заменяются допустимыми (температуры процессора нет)", bad.Corner == "tr" && bad.Size == "m" && bad.Opacity == 50
              && bad.Hotkey == OverlayOptions.DefaultHotkey && bad.Items.SequenceEqual(new[] { OverlayItem.Fps, OverlayItem.Gpu }));
        Check("в списке показаний нет температуры процессора", !Enum.GetNames<OverlayItem>().Any(n => n.Contains("CpuTemp", StringComparison.OrdinalIgnoreCase)));

        // 1.6: настройка оверлея — порядок, наборы, свой вид у игры, точки и сдвиг, светофор, режимы.
        var ord = new OverlayOptions { Items = new() { OverlayItem.Cpu, OverlayItem.Fps, OverlayItem.Gpu } };
        var ost = new AppSettings(); ord.Save(ost);
        Check("порядок показаний сохраняется как задан", OverlayOptions.Load(ost).Items.SequenceEqual(new[] { OverlayItem.Cpu, OverlayItem.Fps, OverlayItem.Gpu }));
        var mv = OverlayOptions.Load(ost);
        Check("сдвиг вверх у первого — ничего; вниз — меняет соседей", !mv.Move(OverlayItem.Cpu, -1) && mv.Move(OverlayItem.Fps, 1) && mv.Items.SequenceEqual(new[] { OverlayItem.Cpu, OverlayItem.Gpu, OverlayItem.Fps }));
        Check("перетаскивание на место", mv.MoveTo(OverlayItem.Fps, 0) && mv.Items.SequenceEqual(new[] { OverlayItem.Fps, OverlayItem.Cpu, OverlayItem.Gpu }));
        mv.SetChecked(OverlayItem.Vram, true); mv.SetChecked(OverlayItem.Cpu, false);
        Check("галочка: новое — в конец, снятое — убирается, порядок остальных тот же", mv.Items.SequenceEqual(new[] { OverlayItem.Fps, OverlayItem.Gpu, OverlayItem.Vram }));
        Check("заряд всегда последний", new OverlayOptions { Items = new() { OverlayItem.Clock, OverlayItem.Fps }, Battery = true }.WithBattery(true).Items.SequenceEqual(new[] { OverlayItem.Clock, OverlayItem.Fps, OverlayItem.Battery }));
        var dflt = new OverlayOptions();
        Check("по умолчанию — прежний вид (плашка, коротко, только тревога, строкой, 2 раза в секунду) и он не «свой»",
              dflt.Backing == "plate" && dflt.Labels == "short" && dflt.Colors == "alarm" && dflt.Layout == "row" && dflt.Rate == 2 && dflt.Preset == "app" && !dflt.IsCustom);
        var oldStyle = new AppSettings();
        oldStyle.Set(OverlayOptions.KItems, "Fps,Gpu"); oldStyle.Set(OverlayOptions.KLayout, "column"); oldStyle.Set(OverlayOptions.KCorner, "bl");
        var old = OverlayOptions.Load(oldStyle);
        Check("старые настройки (1.5) читаются как раньше", old.Column && old.Corner == "bl" && old.Items.SequenceEqual(new[] { OverlayItem.Fps, OverlayItem.Gpu }) && old.Backing == "plate");
        var pr = new OverlayOptions { Battery = false, OffsetX = 30 };
        pr.ApplyPreset("pro");
        Check("набор «Профи»: столбиком, светофор, график; заряд-выбор человека сохраняется", pr.Column && pr.Colors == "traffic" && pr.Has(OverlayItem.FrameGraph) && pr.Battery == false && !pr.IsCustom);
        Check("другая точка у набора — сдвиг сначала", pr.OffsetX == 0 && pr.Corner == "tl");
        pr.Ink = "pink";
        Check("поменяли что-то — вид «свой» на основе «Профи»", pr.IsCustom && pr.Preset == "pro");
        var mn = new OverlayOptions(); mn.ApplyPreset("minimal");
        Check("«Минимал»: без подложки — обводка включается сама", mn.Backing == "none" && mn.OutlineOn && !new OverlayOptions().OutlineOn);
        var pst = new AppSettings(); pr.Save(pst);
        var prBack = OverlayOptions.Load(pst);
        Check("вид записывается и читается целиком", prBack.Ink == "pink" && prBack.Colors == "traffic" && prBack.Font == "mono" && prBack.Graph == "bars" && prBack.Preset == "pro" && prBack.IsCustom);
        var junk = new AppSettings();
        foreach (var k in new[] { "backing", "labels", "colors", "outline", "graph", "font", "ink", "layout", "size" }) junk.Set("overlay." + k, "???");
        junk.Set(OverlayOptions.KRate, "60"); junk.Set("overlay.offx", "99999");
        var jk = OverlayOptions.Load(junk);
        Check("испорченные значения вида — по умолчанию, частота не больше 4, сдвиг ограничен",
              jk.Backing == "plate" && jk.Labels == "short" && jk.Colors == "alarm" && jk.Ink == "white" && jk.Layout == "row" && jk.Size == "m" && jk.Rate == 4 && jk.OffsetX == OverlayOptions.MaxOffset);

        // Свой вид у игры: создаётся только явно, общие настройки — всегда общие, «сбросить к общим».
        var gst = new AppSettings();
        var common = new OverlayOptions { Enabled = true, Items = new() { OverlayItem.Fps }, ColorBlind = true };
        common.Save(gst);
        Check("без своего вида игра берёт общий", ReferenceEquals(OverlayOptions.ForGame(gst, common, "Deadlock"), common));
        var gl = common.Clone(); gl.Items = new() { OverlayItem.Fps, OverlayItem.Ping }; gl.Corner = "bc";
        OverlayOptions.SaveForGame(gst, "Counter-Strike 2", gl);
        var forCs = OverlayOptions.ForGame(gst, common, "counter-strike 2");
        Check("свой вид у игры (название без учёта регистра); общие настройки — общие",
              forCs.Corner == "bc" && forCs.Has(OverlayItem.Ping) && forCs.ColorBlind && forCs.Enabled && OverlayOptions.GamesWithLook(gst).SequenceEqual(new[] { "Counter-Strike 2" }));
        Check("другая игра — общий вид", OverlayOptions.ForGame(gst, common, "PUBG").Corner == common.Corner);
        OverlayOptions.ResetGame(gst, "Counter-Strike 2");
        Check("«Сбросить к общим» — снова как у всех", OverlayOptions.ForGame(gst, common, "Counter-Strike 2").Corner == common.Corner && OverlayOptions.GamesWithLook(gst).Count == 0);
        gst.Set(OverlayOptions.KGamePrefix + "pubg", "{битый");
        Check("испорченный вид игры — общий", OverlayOptions.ForGame(gst, common, "PUBG").Corner == common.Corner);

        // Точки экрана и сдвиг.
        Check("сверху по центру", PlaceIn(0, 0, 1920, 1080, 200, 50, "tc", 16) == (860, 16));
        Check("снизу по центру", PlaceIn(0, 0, 1920, 1080, 200, 50, "bc", 16) == (860, 1014));
        Check("слева и справа посередине", PlaceIn(0, 0, 1920, 1080, 200, 50, "ml", 16) == (16, 515) && PlaceIn(0, 0, 1920, 1080, 200, 50, "mr", 16) == (1704, 515));
        Check("точный сдвиг и не за край", PlaceIn(0, 0, 1920, 1080, 200, 50, "tl", 16, 40, 10) == (56, 26) && PlaceIn(0, 0, 1920, 1080, 200, 50, "tr", 16, 500, -90) == (1720, 0));

        // Светофор: FPS от частоты монитора, видеокарта и пинг от порогов.
        Check("FPS 140 на 144 Гц — зелёный, 100 — жёлтый, 60 — красный", FpsLevel(140, 144, 140) == Lv.Good && FpsLevel(100, 144, 100) == Lv.Warn && FpsLevel(60, 144, 60) == Lv.Bad);
        Check("частота неизвестна — по обычному FPS игры", FpsLevel(52, double.NaN, 143) == Lv.Bad && FpsLevel(140, double.NaN, 143) == Lv.Good);
        var tr = new OverlayReading { GpuLoad = 90, GpuTemp = 78, PingMs = 70 };
        var trO = new OverlayOptions { GpuHot = 85, PingBad = 150 };
        Check("видеокарта 78 °C при пороге 85 — жёлтая, не тревога", Segments(OverlayItem.Gpu, tr, trO)[1] is { Level: Lv.Warn, Alarm: false });
        trO.GpuHot = 80; tr.GpuTemp = 81;
        Check("порог 80 °C: 81 — красная и тревога", Segments(OverlayItem.Gpu, tr, trO)[1] is { Level: Lv.Bad, Alarm: true });
        Check("сервер молчит — пинг узла перед ним с «≈» (жалоба 29.11)", Segments(OverlayItem.Ping, new OverlayReading { PingMs = 57.6, PingNear = true }, trO)[0].Text == "≈58");
        Check("пинг 70 мс — жёлтый, 200 — красный", Segments(OverlayItem.Ping, tr, trO)[0].Level == Lv.Warn && Segments(OverlayItem.Ping, new OverlayReading { PingMs = 200 }, trO)[0] is { Level: Lv.Bad, Alarm: true });

        // Режимы: только при проблемах, клавиша по кругу, «только FPS».
        var calm = OverlayReading.Sample(); var hotR = OverlayReading.Sample(3, alarm: true);
        var showAll = new OverlayOptions { Items = Enum.GetValues<OverlayItem>().Where(i => i != OverlayItem.Battery).ToList() };
        Check("проблема видна: тревожный пример — есть, обычный — нет", HasProblem(hotR, showAll) && !HasProblem(calm, showAll));
        Check("клавиша без круга: показать / спрятать", NextKeyState(false, false, false) == (true, false) && NextKeyState(true, false, false) == (false, false));
        Check("клавиша по кругу: всё → только FPS → спрятан → всё",
              NextKeyState(false, false, true) == (false, true) && NextKeyState(false, true, true) == (true, false) && NextKeyState(true, false, true) == (false, false));
        Check("«только FPS»: в табличке один FPS (а нет FPS — первое показание)",
              Shown(showAll, true, true).Items.SequenceEqual(new[] { OverlayItem.Fps }) && Shown(new OverlayOptions { Items = new() { OverlayItem.Gpu, OverlayItem.Cpu } }, false, true).Items.SequenceEqual(new[] { OverlayItem.Gpu }));
        Check("у всех показаний есть значок", Enum.GetValues<OverlayItem>().All(i => Icon(i) != null && !Icon(i).Bounds.IsEmpty));

        // issue #2 (1.6): «показывать всегда» и привязка к окну игры.
        Check("по умолчанию: только в игре, угол экрана", !fresh.Always && !fresh.AnchorWindow);
        // Такт оверлея без игры стоит (2 пробуждения в секунду впустую); «всегда» и проверочный режим — идёт; выключен — стоит.
        Check("такт: без игры стоит, в игре идёт, «всегда» — идёт, выключен — стоит",
            !TimerNeeded(true, false, false, false) && TimerNeeded(true, true, false, false) && TimerNeeded(true, false, true, false)
            && !TimerNeeded(false, true, true, false) && TimerNeeded(false, false, false, true));
        var alw = new AppSettings();
        new OverlayOptions { Enabled = true, Always = true, AnchorWindow = true }.Save(alw);
        var alwBack = OverlayOptions.Load(alw);
        Check("«всегда» и «угол окна игры» записываются и читаются", alwBack.Always && alwBack.AnchorWindow && alwBack.Clone().Always && alwBack.Clone().AnchorWindow);
        Check("«всегда»: без игры, при свёрнутой игре и в другом окне — виден",
              Decide(true, false, false, false, false, always: true) == OverlayState.Shown && Decide(true, true, true, true, false, always: true) == OverlayState.Shown
              && Decide(true, true, false, false, false, always: true) == OverlayState.Shown);
        Check("«всегда»: в игре клавиша по-прежнему прячет; выключенный оверлей не виден",
              Decide(true, true, true, false, true, always: true) == OverlayState.HiddenByKey && Decide(false, false, false, false, false, always: true) == OverlayState.Off);
        Check("без «всегда» — как раньше: нет игры — не виден", Decide(true, false, false, false, false) == OverlayState.NoGame);
        Check("угол окна: окно внутри монитора — его область; ушло за край — обрезано; вне монитора — весь монитор",
              ClipArea(100, 100, 900, 700, 0, 0, 1920, 1080) == (100, 100, 900, 700) && ClipArea(1500, 500, 2500, 1300, 0, 0, 1920, 1080) == (1500, 500, 1920, 1080)
              && ClipArea(3000, 0, 3500, 500, 0, 0, 1920, 1080) == (0, 0, 1920, 1080));

        // Заряд устройств: по умолчанию «сам» — виден, если хотя бы у одного устройства известен заряд; выбор человека хранится отдельно.
        Check("заряд по умолчанию: есть устройства — виден, нет — не виден",
              fresh.Battery == null && fresh.WithBattery(true).Has(OverlayItem.Battery) && !fresh.WithBattery(false).Has(OverlayItem.Battery));
        var bst = new AppSettings();
        new OverlayOptions { Items = new() { OverlayItem.Fps, OverlayItem.Battery }, Battery = false }.Save(bst);
        var bOff = OverlayOptions.Load(bst);
        Check("заряд выключен человеком — не виден даже при устройствах; в списке показаний его нет",
              bOff.Battery == false && !bOff.WithBattery(true).Has(OverlayItem.Battery) && bst.Get(OverlayOptions.KItems) == "Fps");
        new OverlayOptions { Items = new(), Battery = true }.Save(bst);
        var bOnly = OverlayOptions.Load(bst);
        Check("только заряд: табличка не пустая, пока есть устройства", bOnly.WithBattery(true).Items.SequenceEqual(new[] { OverlayItem.Battery }) && bOnly.WithBattery(false).Items.Count == 0);
        var br = new OverlayReading { Charges = new[] { new DeviceCharge { Percent = 12, Kind = DeviceKind.Mouse }, new DeviceCharge { Percent = 64, Kind = DeviceKind.Headset }, new DeviceCharge { Percent = 9, Charging = true } } };
        Check("заряд: 12 % — красным, 64 % — нет, 9 % на зарядке — нет", Segments(OverlayItem.Battery, br) is [{ Text: "12", Unit: "%", Alarm: true }, { Alarm: false }, { Text: "9", Alarm: false }]);
        Check("заряд: устройств нет — «—»", Segments(OverlayItem.Battery, new OverlayReading()) is [{ Text: Dash }]);

        // Когда виден.
        Check("выключен в настройках — не виден", Decide(false, true, true, false, false) == OverlayState.Off);
        Check("нет игры — не виден", Decide(true, false, false, false, false) == OverlayState.NoGame);
        Check("игра не на переднем плане (Alt+Tab) — не виден", Decide(true, true, false, false, false) == OverlayState.NotForeground);
        Check("игра свёрнута — не виден", Decide(true, true, true, true, false) == OverlayState.Minimized);
        Check("спрятан клавишей — не виден", Decide(true, true, true, false, true) == OverlayState.HiddenByKey);
        Check("включён, игра на переднем плане — виден", Decide(true, true, true, false, false) == OverlayState.Shown);
        Check("выключен, хотя игра на переднем плане — не виден", Decide(false, true, true, false, false) != OverlayState.Shown);
        Check("фраза для раздела есть у каждого состояния", Enum.GetValues<OverlayState>().All(s => StateText(s, "Deadlock", OverlayOptions.DefaultHotkey).Length > 5));

        // Размещение: углы, отступ, второй монитор слева (отрицательные координаты), табличка шире окна.
        Check("правый верхний угол", PlaceIn(0, 0, 1920, 1080, 200, 50, "tr", 16) == (1704, 16));
        Check("левый нижний угол", PlaceIn(0, 0, 1920, 1080, 200, 50, "bl", 16) == (16, 1014));
        Check("правый нижний угол над панелью задач", PlaceIn(0, 0, 1920, 1032, 200, 50, "br", 20) == (1700, 962));
        Check("монитор слева от основного", PlaceIn(-2560, 0, 0, 1440, 300, 60, "tl", 20) == (-2540, 20));
        Check("табличка шире окна — не уходит за край", PlaceIn(100, 100, 300, 200, 400, 50, "tr", 16) == (100, 116));

        // Числа и подписи.
        var r = OverlayReading.Sample();
        r.Fps = 147.6; r.GpuLoad = 93.2; r.GpuTemp = 67.4; r.CpuLoad = double.NaN; r.VramGb = 5.43; r.PingMs = 14.4;
        Check("FPS округляется: 148", Segments(OverlayItem.Fps, r)[0].Text == "148");
        Check("нет показания — «—» без единицы", Segments(OverlayItem.Cpu, r) is [{ Text: Dash, Unit: "" }]);
        Check("видеокарта: загрузка и температура", Segments(OverlayItem.Gpu, r) is [{ Text: "93", Unit: "%" }, { Text: "67", Unit: "°C", Alarm: false }]);
        r.GpuTemp = 85;
        Check("видеокарта от 85 °C — красным", Segments(OverlayItem.Gpu, r)[1].Alarm && !IsGpuHot(84.9));
        r.GpuTemp = double.NaN;
        Check("нет температуры видеокарты — только загрузка", Segments(OverlayItem.Gpu, r) is [{ Text: "93", Unit: "%" }]);
        Check("видеопамять с десятыми", Segments(OverlayItem.Vram, r)[0].Text == 5.43.ToString("0.0", L.Culture));
        Check("пинг в мс; от 150 мс — красным", Segments(OverlayItem.Ping, r)[0].Unit == L.T("мс") && !Segments(OverlayItem.Ping, r)[0].Alarm && IsPingBad(150));
        Check("время ЧЧ:ММ", Segments(OverlayItem.Clock, new OverlayReading { Now = new DateTime(2026, 11, 22, 9, 5, 0) })[0].Text == "09:05");
        Check("нет FPS — причина словами, а не «—» без объяснений", NoteText("cautious", false, true) != "" && NoteText("cautious", true, true) != NoteText("cautious", false, true)
              && NoteText("off", false, false) != NoteText("off", false, true) && NoteText("", false, true) == "");
        var nl = new OverlayOptions { Enabled = true, Items = new() { OverlayItem.Fps, OverlayItem.Gpu } };
        var nf = new LiveGameFeed { Pid = 77, Game = "Игра", NoFps = "cautious" };
        var noteAt = new DateTime(2026, 1, 1);
        NoteClock = () => noteAt = noteAt.AddSeconds(0.5);
        bool first = NoteFor(nf, nl) != "";
        for (int i = 0; i < (int)(NoteSeconds / 0.5) + 2; i++) NoteFor(nf, nl);
        string later = NoteFor(nf, nl);
        Check("пояснение — первые 20 секунд, потом короткая строка «осторожный режим»; другая причина или игра — снова подробно",
              first && later == ShortNote("cautious") && later != "" && later.Length < NoteText("cautious", false, true).Length
              && NoteFor(new LiveGameFeed { Pid = 77, Game = "Игра", NoFps = "off" }, nl) != "" && NoteFor(new LiveGameFeed { Pid = 78, Game = "Игра 2", NoFps = "cautious" }, nl) != "");
        var offFeed = new LiveGameFeed { Pid = 80, Game = "Игра 3", NoFps = "off" };
        NoteFor(offFeed, nl);
        for (int i = 0; i < (int)(NoteSeconds / 0.5) + 2; i++) NoteFor(offFeed, nl);
        Check("запись FPS выключена — через 20 секунд строка уходит (в ячейке остаётся «выкл.»)", NoteFor(offFeed, nl) == "" && ShortNote("off") == "");
        NoteClock = () => DateTime.Now;
        {
            // Осторожный режим: в ячейке FPS слово «выкл.», а не «—»; FPS есть — как обычно; причины нет — «—».
            var off = new OverlayReading { FpsOff = FpsOffWord("cautious") };
            var on = new OverlayReading { Fps = 120, FpsOff = "" };
            Check("осторожный режим: в ячейке FPS «выкл.» вместо «—»", Segments(OverlayItem.Fps, off) is [{ Text: var t }] && t == L.T("выкл.") && t != Dash
                  && FpsOffWord("off") == L.T("выкл.") && FpsOffWord("off", admin: false) == "" && FpsOffWord("cautious", admin: false) == L.T("выкл.") && FpsOffWord("") == "" && Segments(OverlayItem.Fps, new OverlayReading()) is [{ Text: Dash }]
                  && Segments(OverlayItem.Fps, on)[0].Text == "120");
            // Генерация кадров: «FG / без FG» только при настоящей генерации (кадров на экране заметно больше); 150 / 150 — одно число.
            var fgSame = new OverlayReading { Fps = 150, AppFps = 150 };
            var near = new OverlayReading { Fps = 150, AppFps = 128 };
            var gen = new OverlayReading { Fps = 240, AppFps = 120 };
            Check("«150 FG · 150 без FG» больше нет: без генерации — одно число", Segments(OverlayItem.Fps, fgSame) is [{ Text: "150", Unit: "" }]
                  && Segments(OverlayItem.Fps, near).Length == 1 && !Generating(150, double.NaN) && !Generating(double.NaN, 75));
            Check("генерация ×2: «240 FG · 120 без FG»", Segments(OverlayItem.Fps, gen) is [{ Text: "240", Unit: "FG" }, { Text: "120" }]);
            // Пинг: сервер игры не найден — это пинг до интернета, и он так и подписан.
            var net = new OverlayReading { PingMs = 4, PingToInternet = true };
            Check("пинг до интернета подписан «интернет», пинг игры — просто «мс»", Segments(OverlayItem.Ping, net)[0].Unit == L.T("мс · интернет")
                  && Segments(OverlayItem.Ping, new OverlayReading { PingMs = 48, PingToServer = true })[0].Unit == L.T("мс"));
        }
        Check("FPS записывается или его нет в табличке — пояснения нет", NoteFor(new LiveGameFeed { Pid = 79 }, nl) == ""
              && NoteFor(nf, new OverlayOptions { Items = new() { OverlayItem.Gpu } }) == "");
        Check("падение FPS: 52 при обычных 143 — красным", IsFpsDrop(52, 143) && !IsFpsDrop(120, 143) && !IsFpsDrop(10, 20) && !IsFpsDrop(double.NaN, 143));
        Check("подписи есть у всех показаний", Enum.GetValues<OverlayItem>().All(i => Label(i).Length > 0));

        // Скользящий 1 %: 10 с плохих кадров, потом 30 с ровных 10 мс с редкими 25 мс — старые в окно не попадают.
        var cap = new FpsCapture();
        Check("без кадров 1 % неизвестен", double.IsNaN(cap.Recent().Low1Fps) && cap.Recent().Count == 0);
        cap.Feed("Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents");
        double clock = 0;
        void Frame(double ms) { clock += ms / 1000; cap.Feed(FormattableString.Invariant($"game.exe,1,0x1,DXGI,0,0,0,{clock:0.000000},0.5,{ms:0.000}")); }
        for (int i = 0; i < 200; i++) Frame(50);                          // 10 с по 50 мс (20 FPS)
        for (int i = 0; i < 3000; i++) Frame(i % 50 == 25 ? 25 : 10);    // ~31 с ровно, 2 % кадров по 25 мс
        var recent = cap.Recent(30, 10, 60);
        var all = cap.Result();
        Check($"скользящий 1 % за 30 с ≈ 40 FPS (получено {recent.Low1Fps:0.0}), старые рывки не учтены",
              Math.Abs(recent.Low1Fps - 40) < 1.5 && recent.Count >= 2800 && recent.Count <= 3000);
        Check($"обычный FPS окна ≈ 100 (получено {recent.MedianFps:0.0})", Math.Abs(recent.MedianFps - 100) < 1);
        Check($"итог записи не изменился: 1 % всей записи ниже (получено {all?.Low1:0.0})", all != null && all.Low1 < 30 && all.Frames == 3200);
        Check("график времени кадра: 60 отрезков, рывок 25 мс виден", recent.FrameMs.Length == 60 && recent.FrameMs.Where(v => !float.IsNaN(v)).Max() >= 24.9f);
        var tiny = new FpsCapture();
        tiny.Feed("TimeInSeconds,msBetweenPresents");
        for (int i = 1; i <= 10; i++) tiny.Feed(FormattableString.Invariant($"{i * 0.01:0.000},10"));
        Check("кадров мало — 1 % «—»", double.IsNaN(tiny.Recent().Low1Fps));
        for (int i = 0; i < 40000; i++) Frame(1);                         // кольцо переполнено: 40 000 кадров по 1 мс
        var wrapped = cap.Recent(30, 10, 60);
        Check($"кольцо переполняется без ошибок (кадров в окне {wrapped.Count})", wrapped.Count >= 29990 && wrapped.Count <= 30001 && Math.Abs(wrapped.Low1Fps - 1000) < 1);
        var again = cap.Recent(30, 10, 60);
        Check("новых кадров нет — тот же расчёт", again.Count == wrapped.Count && again.Low1Fps == wrapped.Low1Fps && again.MedianFps == wrapped.MedianFps);
        // Выбор элемента вместо сортировки (разбор Михаила, P-03): на случайных окнах — ровно то же, что после сортировки.
        var rnd = new Random(7);
        bool same = true;
        for (int round = 0; round < 200 && same; round++)
        {
            int len = rnd.Next(1, 3000);
            var a = new float[len];
            for (int i = 0; i < len; i++) a[i] = rnd.Next(4) == 0 ? 16.7f : (float)(rnd.NextDouble() * 40);   // и повторы, и разброс
            var sorted = a.OrderBy(v => v).ToArray();
            int k = rnd.Next(len);
            same = FpsCapture.Select(a, 0, len - 1, k) == sorted[k];
        }
        Check("выбор k-го элемента совпадает с сортировкой (200 случайных окон)", same);

        // Свой процесс не считается игрой и не попадает в «Что мешало» (там он учитывается как нагрузка самой программы).
        Check("«Пульс ПК» не может стать «игрой по поведению»", GameFinder.NotGameReason(@"C:\Program Files\Пульс ПК\PulsePC.exe") != null);

        // Раскладка таблички (тот же элемент, что в окне оверлея и в предпросмотре).
        if (Application.Current != null && Application.Current.Dispatcher.CheckAccess())
        {
            var sizes = new Dictionary<string, Size>();
            foreach (string size in new[] { "s", "m", "l" })
                foreach (bool column in new[] { false, true })
                {
                    var view = new OverlayView();
                    view.Show(OverlayReading.Sample(), new OverlayOptions { Size = size, Layout = column ? "column" : "row", Items = Enum.GetValues<OverlayItem>().ToList() });
                    view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    sizes[size + (column ? "-col" : "-row")] = view.DesiredSize;
                }
            Check("строкой — длинная и низкая, столбиком — узкая и высокая",
                  new[] { "s", "m", "l" }.All(z => sizes[z + "-row"].Width > sizes[z + "-row"].Height * 4
                      && sizes[z + "-col"].Width < sizes[z + "-row"].Width / 2 && sizes[z + "-col"].Height > sizes[z + "-row"].Height * 3));
            Check("три размера: маленький < средний < крупный",
                  sizes["s-row"].Width < sizes["m-row"].Width && sizes["m-row"].Width < sizes["l-row"].Width && sizes["s-col"].Height < sizes["m-col"].Height && sizes["m-col"].Height < sizes["l-col"].Height);
            var v1 = new OverlayView();
            var opt = new OverlayOptions { Items = OverlayOptions.DefaultItems.ToList() };
            var low = OverlayReading.Sample(); low.Fps = 9; low.Low1 = 8;
            v1.Show(low, opt); v1.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); double w1 = v1.DesiredSize.Width;
            var high = OverlayReading.Sample(); high.Fps = 288; high.Low1 = 199; high.GpuLoad = 100;
            v1.Show(high, opt); v1.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); double w2 = v1.DesiredSize.Width;
            Check($"ширина не прыгает при смене цифр ({w1:0.#} и {w2:0.#})", Math.Abs(w1 - w2) < 0.5);
            Size Measure(OverlayOptions oo, OverlayReading rr = null)
            {
                var v = new OverlayView(); v.Show(rr ?? OverlayReading.Sample(), oo);
                v.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return v.DesiredSize;
            }
            var basic = new OverlayOptions { Items = OverlayOptions.DefaultItems.ToList() };
            var szRow = Measure(basic);
            var cmp = basic.Clone(); cmp.Layout = "compact";
            Check("компактно — ниже, чем строкой", Measure(cmp).Height < szRow.Height * 0.8);
            var xl = basic.Clone(); xl.Size = "xl"; var lg = basic.Clone(); lg.Size = "l";
            Check("XL крупнее L", Measure(xl).Width > Measure(lg).Width && Measure(xl).Height > Measure(lg).Height);
            var noLab = basic.Clone(); noLab.Labels = "none";
            Check("без подписей — ниже", Measure(noLab).Height < szRow.Height);
            foreach (var bk in OverlayOptions.Backings)
                foreach (var lb in OverlayOptions.LabelModes)
                    foreach (var lay in OverlayOptions.Layouts)
                    {
                        var all9 = new OverlayOptions { Backing = bk, Labels = lb, Layout = lay, Colors = "traffic", Graph = "fill", Items = Enum.GetValues<OverlayItem>().ToList() };
                        var z = Measure(all9, OverlayReading.Sample(3, alarm: true));
                        if (z.Width <= 0 || z.Height <= 0) Check($"вид {bk}/{lb}/{lay} собирается", false);
                    }
            Check("все сочетания подложки, подписей и раскладки собираются", true);
            var wA = Measure(new OverlayOptions { Colors = "traffic", Items = OverlayOptions.DefaultItems.ToList() }, OverlayReading.Sample());
            var wB = Measure(new OverlayOptions { Colors = "traffic", Items = OverlayOptions.DefaultItems.ToList() }, OverlayReading.Sample(3, alarm: true));
            Check($"знак ▼ не раздвигает табличку ({wA.Width:0.#} и {wB.Width:0.#})", Math.Abs(wA.Width - wB.Width) < 0.5);
            sb.AppendLine("  размеры таблички (DIP, все показания): " + string.Join(", ", sizes.Select(k => $"{k.Key} {k.Value.Width:0}×{k.Value.Height:0}")));
            string dir = Environment.GetEnvironmentVariable("PULSEPC_OVERLAY_RENDER");
            if (!string.IsNullOrEmpty(dir))
            {
                try { sb.AppendLine("  снимки: " + RenderShots(dir)); }
                catch (Exception ex) { sb.AppendLine("  снимки не получились: " + ex.Message); }
            }
        }

        // Что видно на этом ПК: мониторы и их масштаб (только чтение).
        try
        {
            var mons = new List<string>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
            {
                var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(m, ref mi))
                {
                    uint dpi = 0;
                    try { GetDpiForMonitor(m, 0, out dpi, out _); } catch { }
                    mons.Add($"{mi.Monitor.Right - mi.Monitor.Left}×{mi.Monitor.Bottom - mi.Monitor.Top} в ({mi.Monitor.Left}; {mi.Monitor.Top}), масштаб {(dpi > 0 ? dpi * 100 / 96 + " %" : "?")}");
                }
                return true;
            }, IntPtr.Zero);
            sb.AppendLine("На этом ПК мониторов: " + mons.Count + (mons.Count > 0 ? " — " + string.Join("; ", mons) : ""));
        }
        catch (Exception ex) { sb.AppendLine("Мониторы не прочитаны: " + ex.Message); }

        // Табличка: новые числа меняют текст в тех же кусочках строки, без пересоздания (разбор Михаила, P-05).
        try
        {
            var win = new OverlayView();
            var opts = OverlayOptions.Load(new AppSettings());
            win.Show(new OverlayReading { Fps = 144, Low1 = 98, GpuLoad = 97, GpuTemp = 61, CpuLoad = 38 }, opts);
            var (text1, runs1) = win.TestValues();
            win.Show(new OverlayReading { Fps = 87, Low1 = 51, GpuLoad = 64, GpuTemp = 58, CpuLoad = 22 }, opts);
            var (text2, runs2) = win.TestValues();
            Check($"табличка обновила числа: «{text1}» → «{text2}»", text1.Contains("144") && text2.Contains("87") && !text2.Contains("144"));
            Check("кусочки текста переиспользованы, а не созданы заново", runs1.Count > 0 && runs1.Count == runs2.Count && runs1.Zip(runs2).All(x => ReferenceEquals(x.First, x.Second)));
        }
        catch (Exception ex) { Check("табличка оверлея: " + ex.Message, false); }

        return (fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }

    /// <summary>Снимки таблички (без окна): все размеры и раскладки, светлая и тёмная картинка под ней, обычные числа и тревога.</summary>
    private static string RenderShots(string dir)
    {
        Directory.CreateDirectory(dir);
        int count = 0;
        foreach (string bg in new[] { "light", "dark" })
        {
            ImageSource picture = null;
            string file = Environment.GetEnvironmentVariable(bg == "light" ? "PULSEPC_OVERLAY_BG_LIGHT" : "PULSEPC_OVERLAY_BG_DARK");
            if (!string.IsNullOrEmpty(file) && File.Exists(file))
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(Path.GetFullPath(file)); bi.EndInit();
                picture = bi;
            }
            foreach (string size in new[] { "s", "m", "l" })
                foreach (bool column in new[] { false, true })
                    foreach (bool all in new[] { false, true })
                    {
                        if (all && size == "s") continue;
                        var o = new OverlayOptions { Size = size, Layout = column ? "column" : "row", Corner = "tr", Items = all ? Enum.GetValues<OverlayItem>().ToList() : OverlayOptions.DefaultItems.ToList() };
                        RenderOne(Path.Combine(dir, $"{L.Code}-{bg}-{size}-{(column ? "col" : "row")}{(all ? "-all" : "")}.png"), picture, bg == "dark", o, OverlayReading.Sample(3));
                        count++;
                    }
            RenderOne(Path.Combine(dir, $"{L.Code}-{bg}-m-row-alarm.png"), picture, bg == "dark",
                new OverlayOptions { Size = "m", Items = Enum.GetValues<OverlayItem>().ToList() }, OverlayReading.Sample(3, alarm: true));
            RenderOne(Path.Combine(dir, $"{L.Code}-{bg}-m-row-50pct.png"), picture, bg == "dark",
                new OverlayOptions { Size = "m", Opacity = 50 }, OverlayReading.Sample(3));
            // Обычный набор + заряд устройств (так видит табличку тот, у кого найдена гарнитура или мышь с зарядом).
            foreach (string size in new[] { "s", "m", "l" })
                foreach (bool column in new[] { false, true })
                {
                    RenderOne(Path.Combine(dir, $"{L.Code}-{bg}-{size}-{(column ? "col" : "row")}-battery.png"), picture, bg == "dark",
                        new OverlayOptions { Size = size, Layout = column ? "column" : "row" }.WithBattery(true), OverlayReading.Sample(3));
                    count++;
                }
            count += 2;
            // 1.6: наборы и виды (с тревогой, чтобы был виден светофор и знак ▼).
            var looks = new List<(string Name, OverlayOptions O)>();
            foreach (string id in OverlayOptions.Presets) { var po = new OverlayOptions(); po.ApplyPreset(id); looks.Add(("preset-" + id, po)); }
            foreach (string bk in OverlayOptions.Backings) looks.Add(("backing-" + bk, new OverlayOptions { Backing = bk, Round = bk == "chips", Items = OverlayOptions.DefaultItems.Append(OverlayItem.Ping).ToList() }));
            looks.Add(("labels-icons", new OverlayOptions { Labels = "icons", Items = Enum.GetValues<OverlayItem>().Where(i => i != OverlayItem.Battery).ToList() }));
            looks.Add(("compact-traffic", new OverlayOptions { Layout = "compact", Colors = "traffic", Items = OverlayOptions.DefaultItems.Append(OverlayItem.Ping).ToList() }));
            looks.Add(("col-traffic-cb", new OverlayOptions { Layout = "column", Colors = "traffic", ColorBlind = true, Items = OverlayOptions.DefaultItems.Append(OverlayItem.Ping).ToList() }));
            looks.Add(("xl-capsule", new OverlayOptions { Size = "xl", Backing = "capsule", Items = new() { OverlayItem.Fps, OverlayItem.Low1 } }));
            looks.Add(("graph-fill", new OverlayOptions { Graph = "fill", Layout = "column", Items = new() { OverlayItem.Fps, OverlayItem.FrameGraph } }));
            looks.Add(("ink-segoe", new OverlayOptions { Ink = "cyan", Font = "segoe", Round = true }));
            foreach (var (name, lo) in looks)
                foreach (bool al in new[] { false, true })
                {
                    RenderOne(Path.Combine(dir, $"{L.Code}-{bg}-look-{name}{(al ? "-alarm" : "")}.png"), picture, bg == "dark", lo.WithBattery(true), OverlayReading.Sample(3, al));
                    count++;
                }
        }
        return $"{count} файлов в {dir}";
    }

    private static void RenderOne(string file, ImageSource picture, bool dark, OverlayOptions o, OverlayReading reading)
    {
        const double W = 720, H = 405;
        var view = new OverlayView();
        view.Show(reading, o);
        view.HorizontalAlignment = HorizontalAlignment.Right;
        view.VerticalAlignment = VerticalAlignment.Top;
        view.Margin = new Thickness(EdgeMargin);
        var grid = new Grid { Width = W, Height = H };
        if (picture != null) grid.Children.Add(new System.Windows.Controls.Image { Source = picture, Stretch = Stretch.UniformToFill });
        else grid.Background = new SolidColorBrush(dark ? Color.FromRgb(0x20, 0x26, 0x30) : Color.FromRgb(0xE8, 0xEE, 0xF4));
        grid.Children.Add(view);
        grid.Measure(new Size(W, H));
        grid.Arrange(new Rect(0, 0, W, H));
        grid.UpdateLayout();
        const double scale = 1.25;
        var bmp = new RenderTargetBitmap((int)(W * scale), (int)(H * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(grid);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    // ───────────────────────── Windows ─────────────────────────

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x1, SwpNoActivate = 0x10, SwpNoOwnerZOrder = 0x200;
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public RECT Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size; public RECT Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoEx(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode dm);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
