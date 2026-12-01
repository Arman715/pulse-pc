using System.Text;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// «Сценарии»: что сделать при запуске игры и вернуть после неё (идея из отзыва HotFox 87, 25.11.2026):
/// выключить второй монитор, поднять частоту основного до максимума, не гасить экран. Для каждой игры можно задать своё.
/// Ничего не записывается в Windows насовсем: раскладка экранов и частота возвращаются из её же базы, а после сбоя
/// программы — при следующем запуске (отметка в файле).
/// </summary>
public static class GameScenario
{
    public const string ScreenKey = "scene.screen";        // ключ экрана, который выключать; пусто — не выключать
    public const string HzKey = "scene.hz";                // поднимать частоту основного
    public const string AwakeKey = "scene.awake";          // не гасить экран, пока идёт игра
    public const string OnlyMarkedKey = "scene.only";      // только для игр, где это задано отдельно
    private const string GamePrefix = "scene.game.";       // scene.game.<игра>.screen / .hz = "1" | "0"

    private static PanelHost host;
    private static string hzGdi = "";
    private static bool screenOff, awakeOn;

    /// <summary>Что было сделано в последний раз — для строки «Последний раз» в разделе.</summary>
    public static string LastText { get; private set; } = "";

    private static string MarkFile => Path.Combine(SessionStore.Folder, "scene-active.txt");

    public static void Init(PanelHost h)
    {
        host = h;
        // Программа упала посреди игры — экран и частота могли остаться «игровыми»: вернуть.
        try { if (File.Exists(MarkFile)) { DisplayCheck.ScreensBack(); File.Delete(MarkFile); Log.Info("сценарий: возврат экранов после сбоя"); } } catch { }
        GameHooks.Started += OnStarted;
        GameHooks.Ended += OnEnded;
    }

    /// <summary>Что делать для этой игры: (выключать экран, поднимать частоту, не гасить экран).</summary>
    public static (bool Screen, bool Hz, bool Awake) For(AppSettings s, string game)
    {
        bool only = s.GetBool(OnlyMarkedKey);
        bool screen = s.Get(ScreenKey, "").Length > 0, hz = s.GetBool(HzKey), awake = s.GetBool(AwakeKey);
        bool G(string what) => GameValue(s, game, what) switch { "1" => true, "0" => false, _ => !only };
        bool marked = GameValue(s, game, "screen") == "1" || GameValue(s, game, "hz") == "1";
        return (screen && G("screen"), hz && G("hz"), awake && (!only || marked));
    }

    /// <summary>Своя настройка игры: "1", "0" или "" (как для всех).</summary>
    public static string GameValue(AppSettings s, string game, string what) => s.Get(GamePrefix + game + "." + what, "");

    public static void SetGameValue(AppSettings s, string game, string what, string value)
    {
        s.Set(GamePrefix + game + "." + what, value);
        s.Save();
    }

    private static void OnStarted(string game, int pid)
    {
        var h = host;
        if (h == null || !Modules.On(h.Settings, Modules.Scenarios)) return;
        var (screen, hz, awake) = For(h.Settings, game);
        if (!screen && !hz && !awake) return;
        var done = new List<string>();
        if (screen && h.Admin && GameHooks.IsCurrent(pid))
        {
            try { File.WriteAllText(MarkFile, game); } catch { }
            var (ok, why) = DisplayCheck.ScreenOff(h.Settings.Get(ScreenKey, ""));
            screenOff = ok;
            done.Add(ok ? L.T("второй монитор выключен") : L.F("второй монитор не выключен: {0}", why));
            if (ok) Thread.Sleep(2000);                   // Windows перестраивает экраны — частоты читаются после
            else try { File.Delete(MarkFile); } catch { }
        }
        if (hz && h.Admin && GameHooks.IsCurrent(pid))
        {
            var (from, to) = DisplayCheck.PrimaryToMax(out hzGdi);
            if (to > 0) done.Add(L.F("частота {0} → {1} Гц", from, to));
        }
        if (awake && !KeepAwake.On) { awakeOn = true; h.Ui(() => KeepAwake.Set(true)); done.Add(L.T("экран не гаснет")); }
        if (done.Count > 0)
        {
            LastText = L.F("{0}, {1:HH:mm}: {2}.", game, DateTime.Now, string.Join(", ", done));
            Log.Info("сценарий: " + LastText);
        }
    }

    private static void OnEnded()
    {
        var h = host;
        if (h == null) return;
        bool any = screenOff || hzGdi.Length > 0 || awakeOn;
        if (!any) return;
        Thread.Sleep(5000);                               // игра закрывает окно и отпускает экран
        if (hzGdi.Length > 0) { DisplayCheck.HzBack(hzGdi); hzGdi = ""; }
        if (screenOff) { int code = DisplayCheck.ScreensBack(); screenOff = false; if (code != 0) Log.Info($"сценарий: возврат экранов, код {code}"); }
        try { File.Delete(MarkFile); } catch { }
        if (awakeOn) { awakeOn = false; h.Ui(() => KeepAwake.Set(h.Settings.GetBool(KeepAwake.Key))); }
        LastText += " " + L.T("После выхода всё вернулось.");
    }

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        var s = new AppSettings();
        Check("по умолчанию ничего не делается", For(s, "VALORANT") == (false, false, false));
        s.Set(ScreenKey, "DEL40F7-1"); s.SetBool(HzKey, true);
        Check("для всех игр: экран и частота", For(s, "VALORANT") == (true, true, false));
        s.Set(GamePrefix + "PUBG.screen", "0");
        Check("исключение игры: PUBG без выключения экрана", For(s, "PUBG") == (false, true, false));
        s.SetBool(OnlyMarkedKey, true);
        Check("«только для отмеченных»: игре без своей настройки — ничего", For(s, "VALORANT") == (false, false, false));
        s.Set(GamePrefix + "Deadlock.screen", "1");
        Check("«только для отмеченных»: Deadlock — экран выключается, частота нет", For(s, "Deadlock") == (true, false, false));
        s.SetBool(AwakeKey, true); s.SetBool(OnlyMarkedKey, false);
        Check("«не гасить экран» для всех", For(s, "VALORANT").Awake);
        return (fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
