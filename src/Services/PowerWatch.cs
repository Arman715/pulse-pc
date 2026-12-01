using Microsoft.Win32;

namespace PulsePC.Services;

/// <summary>
/// Питание ноутбука для всей программы: от батареи ли он сейчас (из памяти, без вызова Windows на каждом такте) и события
/// «подключили / отключили зарядку» и «проснулся после сна» (SystemEvents.PowerModeChanged). У настольного компьютера
/// OnBattery всегда false (батарея ИБП не в счёт — см. <see cref="BatteryInfo"/>).
/// </summary>
public static class PowerWatch
{
    private static readonly object Gate = new();
    private static bool hooked, onBattery;
    private static long readAt;                // Environment.TickCount64 последнего чтения
    private const int CacheMs = 15000;

    /// <summary>Подмена для проверок: true/false — «от батареи»/«от сети»; null — настоящее состояние.</summary>
    internal static bool? Fake;

    /// <summary>Зарядку подключили (false) или отключили (true). Приходит из потока SystemEvents — не из потока окна.</summary>
    public static event Action<bool> SourceChanged;
    /// <summary>Компьютер проснулся после сна. Поток SystemEvents.</summary>
    public static event Action Resumed;

    /// <summary>Ноутбук сейчас работает от батареи. Дёшево: Windows спрашивается не чаще раза в 15 с и при смене питания.</summary>
    public static bool OnBattery
    {
        get
        {
            if (Fake is bool f) return f;
            Hook();
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref readAt) < CacheMs) return onBattery;
            Update(BatteryInfo.Read().OnBattery);
            return onBattery;
        }
    }

    /// <summary>Подписка на события питания (один раз). Без окна программы (самопроверка) — тоже безопасно.</summary>
    public static void Hook()
    {
        lock (Gate)
        {
            if (hooked) return;
            hooked = true;
        }
        try { SystemEvents.PowerModeChanged += OnPowerMode; }
        catch (Exception ex) { Log.Info("питание: события Windows недоступны — " + ex.Message); }
    }

    private static void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        try
        {
            if (e.Mode == PowerModes.Resume) { Volatile.Write(ref readAt, 0); Raise(Resumed); }
            if (e.Mode == PowerModes.StatusChange || e.Mode == PowerModes.Resume) Update(BatteryInfo.Read().OnBattery);
        }
        catch (Exception ex) { Log.Error("питание: событие Windows", ex); }
    }

    private static bool known;

    /// <summary>
    /// Новое состояние питания — из события Windows или из чтения раз в 15 с: сравнение и рассылка в одном месте под замком,
    /// поэтому смена не теряется, даже если чтение успело раньше события (проверка 01.12.2026, M-9).
    /// </summary>
    private static void Update(bool now)
    {
        bool changed;
        lock (Gate)
        {
            changed = known && now != onBattery;
            onBattery = now; known = true;
            Volatile.Write(ref readAt, Environment.TickCount64);
        }
        if (changed) Notify(now);
    }

    /// <summary>Разослать смену питания (и из проверок — с подставным состоянием).</summary>
    internal static void Notify(bool battery)
    {
        Log.Info(battery ? "питание: ноутбук перешёл на батарею" : "питание: подключена зарядка");
        foreach (var d in SourceChanged?.GetInvocationList() ?? Array.Empty<Delegate>())
        {
            try { ((Action<bool>)d)(battery); } catch (Exception ex) { Log.Error("питание: обработчик смены питания", ex); }
        }
    }

    private static void Raise(Action a)
    {
        foreach (var d in a?.GetInvocationList() ?? Array.Empty<Delegate>())
        {
            try { ((Action)d)(); } catch (Exception ex) { Log.Error("питание: обработчик пробуждения", ex); }
        }
    }

    /// <summary>Пробуждение — для проверок (подписчики получают то же, что после настоящего сна).</summary>
    internal static void RaiseResumed() => Raise(Resumed);
}
