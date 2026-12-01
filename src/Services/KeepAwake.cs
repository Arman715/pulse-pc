using System.Runtime.InteropServices;

namespace PulsePC.Services;

/// <summary>
/// «Не гасить экран» (как PowerToys Awake): пока включено, Windows не выключает экран и не усыпляет компьютер по таймеру.
/// Схему питания и её таймеры программа не меняет — просит Windows подождать (SetThreadExecutionState) и снимает просьбу
/// при выключении или выходе. Идея из отзыва 25.11.2026.
/// Ноутбук от батареи: просьба снимается (экран гаснет и компьютер засыпает как обычно — иначе в сумке с закрытой крышкой
/// ноутбук сел бы и перегрелся); подключили зарядку — просьба возвращается. Отметка в меню у часов при этом остаётся.
/// </summary>
public static class KeepAwake
{
    public const string Key = "ui.awake";

    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001, EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>Запись просьбы Windows (подменяется в проверках: настоящее состояние экрана не трогается).</summary>
    internal static Func<uint, uint> SetStateFn = SetThreadExecutionState;
    /// <summary>От батареи ли ноутбук (подменяется в проверках).</summary>
    internal static Func<bool> OnBattery = () => PowerWatch.OnBattery;

    /// <summary>«Не гасить» включено (пунктом у часов или сценарием игры) — даже если на батарее просьба сейчас снята.</summary>
    public static bool On { get; private set; }
    /// <summary>Просьба сейчас действует (включено и не от батареи).</summary>
    public static bool Effective { get; private set; }

    private static System.Windows.Threading.Dispatcher ui;
    private static bool hooked;

    /// <summary>Флаги просьбы (чистая функция): включено и от сети — экран и сон; иначе — без просьбы.</summary>
    internal static uint Flags(bool on, bool onBattery) => on && !onBattery ? EsContinuous | EsSystemRequired | EsDisplayRequired : EsContinuous;

    /// <summary>Звать из потока окна (он живёт всё время работы программы): просьба Windows действует, пока жив поток.</summary>
    public static void Set(bool on)
    {
        On = on;
        if (!hooked && System.Windows.Application.Current?.Dispatcher is { } d && d.CheckAccess())
        {
            hooked = true;
            ui = d;
            // Смена питания приходит из потока SystemEvents, а просьба принадлежит потоку окна — применяется там.
            PowerWatch.SourceChanged += _ => ui?.BeginInvoke(new Action(Apply));
            PowerWatch.Hook();
        }
        Apply();
    }

    private static void Apply()
    {
        try
        {
            bool battery = On && OnBattery();
            uint r = SetStateFn(Flags(On, battery));
            bool was = Effective;
            Effective = On && !battery && r != 0;
            if (On && !battery && r == 0) Log.Info("«Не гасить экран»: Windows не приняла просьбу");
            if (On && battery && was) Log.Info("«Не гасить экран»: ноутбук от батареи — приостановлено до зарядки");
            else if (On && Effective && !was && hooked) Log.Info("«Не гасить экран»: действует");
        }
        catch (Exception ex) { Log.Error("не гасить экран", ex); }
    }

    /// <summary>Самопроверка на подставной записи (экран и сон не трогаются): --feature-test KeepAwake.</summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        var sb = new System.Text.StringBuilder();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        var keepFn = SetStateFn; var keepBat = OnBattery; bool keepOn = On;
        var sent = new List<uint>();
        try
        {
            Check("флаги: от сети — экран и сон; от батареи и выключено — только снять просьбу",
                Flags(true, false) == (EsContinuous | EsSystemRequired | EsDisplayRequired) && Flags(true, true) == EsContinuous && Flags(false, false) == EsContinuous);
            SetStateFn = f => { sent.Add(f); return 1; };
            bool battery = false;
            OnBattery = () => battery;
            Set(true);
            Check("включили от сети — экран не гаснет", Effective && sent[^1] == Flags(true, false));
            battery = true; Apply();
            Check("отключили зарядку — просьба снята, отметка осталась", On && !Effective && sent[^1] == EsContinuous);
            battery = false; Apply();
            Check("подключили зарядку — снова действует", Effective && sent[^1] == Flags(true, false));
            Set(false);
            Check("выключили — просьба снята", !On && !Effective && sent[^1] == EsContinuous);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally { SetStateFn = keepFn; OnBattery = keepBat; On = keepOn; Effective = false; }
        return (fails.Count == 0 ? "OK «не гасить экран»" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
