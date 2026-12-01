using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PulsePC;

/// <summary>
/// Вся анимация программы. Характер: прибор, а не шоу — страница неподвижна, один раз сдвигается,
/// когда меняются данные или состояние, и снова замирает.
/// Анимация выключается, если нет аппаратной отрисовки, если окно не активно (в фокусе игра)
/// или идёт удалённый сеанс: тогда значения просто подставляются.
/// </summary>
public static class Motion
{
    public const int Fast = 120;     // уход, наведение
    public const int Normal = 220;   // появление, смена текста, выбор
    public const int Data = 400;     // данные
    public const int Stagger = 30;

    public static readonly IEasingFunction Out = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    public static readonly IEasingFunction In = Frozen(new QuadraticEase { EasingMode = EasingMode.EaseIn });
    public static readonly IEasingFunction InOut = Frozen(new SineEase { EasingMode = EasingMode.EaseInOut });

    private static bool systemAllows = true;
    private static bool windowActive = true;

    // Для проверки анимации из скрипта, когда окно не получает фокус: PULSEPC_FORCE_MOTION=1.
    private static readonly bool forced = Environment.GetEnvironmentVariable("PULSEPC_FORCE_MOTION") == "1";

    // Служебный замер нагрузки (PULSEPC_PERF_EXP=nomotion): без анимаций вообще — для сравнения.
    internal static readonly string PerfExp = Environment.GetEnvironmentVariable("PULSEPC_PERF_EXP") ?? "";

    public static bool On => !PerfExp.Contains("nomotion") && (forced || (systemAllows && windowActive));

    /// <summary>Вызывается, когда меняется возможность анимировать (активность окна, настройки Windows, бездействие).</summary>
    public static event Action Changed;

    // ───────── фоновая анимация главного экрана ─────────
    // Вентиляторы чертежа, сцены стилей, геймпад «Сессий» — то, что движется само, без действий пользователя. Это главный
    // расход ресурсов программы, поэтому: выключается кнопкой на «Обзоре» (настройка ui.anim) и замирает сама, если минуту
    // никто не трогает окно (оставили открытым и ушли). Движение мыши над окном — снова оживает. Разовые переходы
    // (раскрытие детали, появление страницы) от этого не зависят — они идут по On.

    /// <summary>Кнопка «Анимация на главном экране» (по умолчанию включена).</summary>
    public static bool AmbientEnabled
    {
        get => ambientEnabled;
        set { if (ambientEnabled == value) return; ambientEnabled = value; Changed?.Invoke(); }
    }
    private static bool ambientEnabled = true;

    /// <summary>Через сколько секунд без мыши и клавиатуры фоновая анимация замирает.</summary>
    public const int IdleSeconds = 60;
    private static long lastInput = Environment.TickCount64;
    private static bool idle;
    private static System.Windows.Threading.DispatcherTimer idleTimer;

    /// <summary>Минуту никто не трогал окно (фоновая анимация замерла).</summary>
    public static bool Idle => idle;

    /// <summary>Можно ли сейчас крутить фоновую анимацию.</summary>
    public static bool Ambient => On && ambientEnabled && !idle;

    /// <summary>Через сколько секунд без мыши фоновая анимация переходит в спокойный режим (реже кадры).</summary>
    public const int CalmSeconds = 15;
    private static bool calm;
    /// <summary>Частота кадров фоновой анимации: 24, а в спокойном режиме (на окно смотрят, но не трогают) — 12.</summary>
    public static int AmbientFps => calm ? 12 : 24;

    /// <summary>Плавная смена чисел, сдвиг графиков, пульс логотипа — только пока окном пользуются (не в спокойном режиме).</summary>
    public static bool Lively => Ambient && !calm;

    private static void Touch()
    {
        lastInput = Environment.TickCount64;
        if (!idle && !calm) return;
        idle = false; calm = false;
        if (idleTimer is { IsEnabled: false }) idleTimer.Start();
        Changed?.Invoke();
    }

    private static bool systemHooked;

    public static void Init(Window window)
    {
        Evaluate();
        // Init зовёт каждое окно (осмотр, отзыв — при каждом открытии): подписка на настройки Windows — одна на программу,
        // иначе обработчики копились бы и Changed срабатывал бы столько раз, сколько окон открывалось.
        if (!systemHooked)
        {
            systemHooked = true;
            SystemParameters.StaticPropertyChanged += (_, _) => { Evaluate(); Changed?.Invoke(); };
        }
        window.Activated += (_, _) => { windowActive = true; lastInput = Environment.TickCount64; idle = false; calm = false; if (idleTimer is { IsEnabled: false }) idleTimer.Start(); Changed?.Invoke(); };
        window.PreviewMouseMove += (_, _) => Touch();
        window.PreviewMouseDown += (_, _) => Touch();
        window.PreviewKeyDown += (_, _) => Touch();
        window.PreviewMouseWheel += (_, _) => Touch();
        if (idleTimer == null && !forced)
        {
            idleTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
            idleTimer.Tick += (_, _) =>
            {
                long quiet = Environment.TickCount64 - lastInput;
                bool nowCalm = quiet >= CalmSeconds * 1000L, nowIdle = quiet >= IdleSeconds * 1000L;
                // Окно не активно и простой уже отмечен — считать дальше нечего: таймер встаёт до активации окна или движения мыши
                // над ним (окно у часов не будит программу раз в 5 с).
                if (nowCalm && nowIdle && !windowActive) idleTimer.Stop();
                if (nowCalm == calm && nowIdle == idle) return;
                calm = nowCalm; idle = nowIdle;
                Changed?.Invoke();
            };
            idleTimer.Start();
        }
        window.Deactivated += (_, _) => { windowActive = false; Changed?.Invoke(); };
    }

    /// <summary>Запуск у часов: окно загружается невидимым и активным не становилось — двигать в нём нечего.</summary>
    public static void StartedHidden() { windowActive = false; Changed?.Invoke(); }

    private static void Evaluate()
    {
        // Настройку Windows «Эффекты анимации» намеренно не учитываем: на этом ПК она выключена ради отзывчивости системы,
        // а анимация чертежей — часть самой программы. Выключаем только без аппаратной отрисовки и в удалённом сеансе.
        systemAllows = (RenderCapability.Tier >> 16) > 0
                       && !SystemParameters.IsRemoteSession;
    }

    private static T Frozen<T>(T easing) where T : Freezable { easing.Freeze(); return easing; }

    /// <summary>
    /// Плавно привести числовое свойство к значению. Базовое значение сразу становится конечным,
    /// а анимация идёт от текущего видимого: новую можно запускать поверх незаконченной.
    /// </summary>
    public static void To(DependencyObject target, DependencyProperty property, double to, int ms = Data,
        IEasingFunction ease = null, int fps = 60)
    {
        if (target is not IAnimatable animatable) { target.SetValue(property, to); return; }

        double current = (double)target.GetValue(property);
        if (!On || double.IsNaN(current) || double.IsNaN(to) || Math.Abs(current - to) < 1e-6)
        {
            animatable.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }

        var animation = new DoubleAnimation(current, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = ease ?? Out,
            FillBehavior = FillBehavior.Stop,
        };
        Timeline.SetDesiredFrameRate(animation, fps);
        // Сначала анимация, потом базовое значение: так между ними не проскакивает кадр с конечным значением.
        animatable.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
        target.SetValue(property, to);
    }

    /// <summary>Подставить значение без анимации.</summary>
    public static void Snap(DependencyObject target, DependencyProperty property, double value)
    {
        (target as IAnimatable)?.BeginAnimation(property, null);
        target.SetValue(property, value);
    }

    private static TranslateTransform Shift(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        t = new TranslateTransform();
        element.RenderTransform = t;
        return t;
    }

    /// <summary>Появление: проявиться и подняться на место. Используется для строк результатов и страниц.</summary>
    public static void Reveal(UIElement element, int delayMs = 0, double fromY = 8, int fadeMs = Normal, int moveMs = Normal)
    {
        var shift = Shift(element);
        if (!On)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            element.Opacity = 1; shift.Y = 0;
            return;
        }

        var delay = TimeSpan.FromMilliseconds(delayMs);
        element.Opacity = 1; shift.Y = 0;
        // Во время задержки элемент должен оставаться невидимым, поэтому анимация держит начальное значение.
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(fadeMs)) { BeginTime = delay, FillBehavior = FillBehavior.Stop };
        var move = new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(moveMs)) { BeginTime = delay, EasingFunction = Out, FillBehavior = FillBehavior.Stop };
        if (delayMs > 0)
        {
            element.Opacity = 0;
            fade.Completed += (_, _) => { element.Opacity = 1; };
        }
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.YProperty, move);
    }

    /// <summary>Смена текста: новое сообщение проявляется и чуть поднимается, чтобы его заметили.</summary>
    public static void SetText(TextBlock block, string text)
    {
        if (block.Text == text) return;
        block.Text = text;
        if (string.IsNullOrEmpty(text) || !block.IsVisible) return;
        Reveal(block, 0, 4);
    }

    /// <summary>Короткая вспышка-подсветка строки, которая изменилась (накладка поверх строки).</summary>
    public static void Flash(UIElement overlay, int delayMs = 0)
    {
        if (!On) { overlay.Opacity = 0; return; }
        var frames = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(delayMs), FillBehavior = FillBehavior.Stop };
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(0.16, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(600))));
        overlay.BeginAnimation(UIElement.OpacityProperty, frames);
    }
}
