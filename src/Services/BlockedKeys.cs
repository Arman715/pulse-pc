using System.Text;

namespace PulsePC.Services;

/// <summary>
/// Физическая клавиша: скан-код и признак «расширенной» (E0). Так цифровой блок не зависит от Num Lock,
/// левые и правые Shift, Ctrl, Alt различаются, а Enter и Enter цифрового блока — разные клавиши.
/// </summary>
public readonly record struct KeyId(int Scan, bool Ext)
{
    /// <summary>Запись для настроек: «0x3A», расширенная — «e0x1C».</summary>
    public string Token => (Ext ? "e" : "") + "0x" + Scan.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);

    public static KeyId? Parse(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        string t = token.Trim();
        bool ext = t.StartsWith("e", StringComparison.OrdinalIgnoreCase);
        if (ext) t = t[1..];
        if (!t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(t[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int scan) && scan > 0 && scan < 0x100
            ? new KeyId(scan, ext) : null;
    }
}

/// <summary>
/// Клавиши, которые не срабатывают, пока впереди окно игры (раздел «Клавиатура и мышь»): общий набор для всех игр
/// и свой набор для отдельной игры (он заменяет общий). Win общего набора — прежняя настройка «Блокировать клавишу Win».
/// </summary>
public static class BlockedKeys
{
    public const string CommonKey = "input.blockkeys", GamesKey = "input.blockkeys.games", GamePrefix = "input.blockkeys.game.";

    public static readonly KeyId LWin = new(0x5B, true), RWin = new(0x5C, true);

    /// <summary>Клавиша из события перехвата (KBDLLHOOKSTRUCT: vkCode, scanCode, flags).</summary>
    public static KeyId FromHook(int vk, int scan, int flags)
    {
        // Num Lock приходит с тем же скан-кодом 0x45, что и Pause: различаем по виртуальному коду.
        if (vk == 0x90) return new KeyId(0x45, true);
        if (vk == 0x13) return new KeyId(0x45, false);
        if (vk == 0x5B) return LWin;
        if (vk == 0x5C) return RWin;
        // Shift — по виртуальному коду: некоторые клавиатуры помечают правый Shift «расширенным».
        if (vk == 0xA0) return new KeyId(0x2A, false);
        if (vk == 0xA1) return new KeyId(0x36, false);
        // Ложный левый Ctrl, который Windows вставляет перед AltGr (скан-код 0x21D), — не клавиша на клавиатуре.
        if ((scan & 0x200) != 0) return new KeyId(0, false);
        return new KeyId(scan & 0xFF, (flags & 0x01) != 0);
    }

    private static HashSet<KeyId> ParseList(string text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(KeyId.Parse).Where(k => k != null).Select(k => k.Value).ToHashSet();

    private static string Join(IEnumerable<KeyId> keys) => string.Join(",", keys.Distinct().OrderBy(k => k.Ext).ThenBy(k => k.Scan).Select(k => k.Token));

    public static HashSet<KeyId> Common(AppSettings s)
    {
        var set = ParseList(s?.Get(CommonKey) ?? "");
        set.Remove(LWin); set.Remove(RWin);
        if (s?.GetBool(InputTuning.WinLockKey) == true) { set.Add(LWin); set.Add(RWin); }
        return set;
    }

    /// <summary>Общий набор. Win (любой из двух) включает «Блокировать клавишу Win» для обоих.</summary>
    public static void SetCommon(AppSettings s, IEnumerable<KeyId> keys)
    {
        var list = keys.ToList();
        s.SetBool(InputTuning.WinLockKey, list.Contains(LWin) || list.Contains(RWin));
        s.Set(CommonKey, Join(list.Where(k => k != LWin && k != RWin)));
        s.Save();
    }

    public static List<string> GamesWithSet(AppSettings s) =>
        (s?.Get(GamesKey) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static bool HasSet(AppSettings s, string game) =>
        !string.IsNullOrWhiteSpace(game) && GamesWithSet(s).Any(g => OverlayOptions.GameKey(g) == OverlayOptions.GameKey(game));

    public static HashSet<KeyId> ForGame(AppSettings s, string game) =>
        HasSet(s, game) ? ParseList(s.Get(GamePrefix + OverlayOptions.GameKey(game))) : new HashSet<KeyId>();

    /// <summary>Свой набор игры (может быть пустым — тогда в этой игре не блокируется ничего).</summary>
    public static void SetForGame(AppSettings s, string game, IEnumerable<KeyId> keys)
    {
        if (string.IsNullOrWhiteSpace(game)) return;
        var games = GamesWithSet(s);
        if (!games.Any(g => OverlayOptions.GameKey(g) == OverlayOptions.GameKey(game))) games.Add(game.Trim());
        s.Set(GamesKey, string.Join("|", games));
        s.Set(GamePrefix + OverlayOptions.GameKey(game), Join(keys));
        s.Save();
    }

    public static void ResetGame(AppSettings s, string game)
    {
        var games = GamesWithSet(s).Where(g => OverlayOptions.GameKey(g) != OverlayOptions.GameKey(game)).ToList();
        s.Set(GamesKey, string.Join("|", games));
        s.Set(GamePrefix + OverlayOptions.GameKey(game), "");
        s.Save();
    }

    /// <summary>Набор, который действует в этой игре: свой (даже пустой), иначе общий.</summary>
    public static HashSet<KeyId> ActiveFor(AppSettings s, string game) => HasSet(s, game) ? ForGame(s, game) : Common(s);

    /// <summary>
    /// Решение для одного события: true — проглотить. Те же правила, что у клавиши Win: нажатие и отпускание получают
    /// одну судьбу; клавиша, зажатая до того, как игра оказалась впереди, своё отпускание получает; автоповтор не «протекает».
    /// </summary>
    public static bool Decide(ref KeyStates st, KeyId key, IReadOnlySet<KeyId> blocked, bool up, bool gameInFront, bool systemSeesDown)
    {
        st.State.TryGetValue(key, out byte k);
        if (up)
        {
            st.State.Remove(key);
            return k == 2;
        }
        if (k == 0 && !blocked.Contains(key)) return false;           // не из набора и не нажата нами раньше
        if (k == 1 && !systemSeesDown) k = 0;                        // отпускание прошло мимо — новое нажатие
        if (k == 2 && !gameInFront) k = 0;                           // игра ушла назад, пока держали
        // Клавишу уже держали, когда перехват появился (игра только началась, набор только что поменяли): её нажатие
        // прошло в Windows — пусть пройдут и автоповтор, и отпускание, иначе она залипнет.
        if (k == 0 && systemSeesDown) k = 1;
        if (k == 0) k = gameInFront && blocked.Contains(key) ? (byte)2 : (byte)1;
        st.State[key] = k;
        return k == 2;
    }

    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        var caps = new KeyId(0x3A, false);
        Check("запись клавиши туда и обратно", KeyId.Parse("0x3A") == caps && KeyId.Parse("e0x1C") == new KeyId(0x1C, true) && caps.Token == "0x3A"
              && new KeyId(0x1C, true).Token == "e0x1C" && KeyId.Parse("мусор") == null && KeyId.Parse("") == null);
        Check("Num Lock и Pause — разные клавиши", FromHook(0x90, 0x45, 1) != FromHook(0x13, 0x45, 0));
        Check("Enter и Enter цифрового блока — разные", FromHook(0x0D, 0x1C, 0) != FromHook(0x0D, 0x1C, 1));
        Check("«7» цифрового блока одна и та же при любом Num Lock и не равна Home",
              FromHook(0x24, 0x47, 0) == FromHook(0x67, 0x47, 0) && FromHook(0x24, 0x47, 0) != FromHook(0x24, 0x47, 1));
        Check("левый и правый Shift — разные", FromHook(0xA0, 0x2A, 0) != FromHook(0xA1, 0x36, 0));
        Check("Win — оба Win", FromHook(0x5B, 0x5B, 1) == LWin && FromHook(0x5C, 0x5C, 1) == RWin);
        Check("правый Shift — по виртуальному коду, даже если клавиатура пометила его «расширенным»", FromHook(0xA1, 0x36, 1) == new KeyId(0x36, false)
              && FromHook(0xA0, 0x2A, 0) == new KeyId(0x2A, false));
        Check("ложный левый Ctrl от AltGr (скан-код 0x21D) — не левый Ctrl", FromHook(0xA2, 0x21D, 0) != new KeyId(0x1D, false));

        var all = PulsePC.Panels.KeyboardMap.AllKeys().ToList();
        Check("на схеме каждая клавиша своя, есть F-ряд, Caps и Enter цифрового блока", all.Distinct().Count() == all.Count && all.Count == 90
              && all.Contains(caps) && all.Contains(new KeyId(0x58, false)) && all.Contains(FromHook(0x0D, 0x1C, 1)) && all.Contains(FromHook(0x6F, 0x35, 1)));
        var set = new HashSet<KeyId> { caps };
        var st = new KeyStates();
        Check("в игре нажатие отмеченной клавиши проглочено, отпускание тоже",
              Decide(ref st, caps, set, false, true, false) && Decide(ref st, caps, set, true, true, true));
        st = new KeyStates();
        Check("зажата до игры — автоповтор и отпускание в игре проходят",
              !Decide(ref st, caps, set, false, false, false) && !Decide(ref st, caps, set, false, true, true) && !Decide(ref st, caps, set, true, true, true));
        st = new KeyStates();
        Check("перехват поставили, пока клавишу держали: автоповтор и отпускание проходят — клавиша не залипает",
              !Decide(ref st, caps, set, false, true, true) && !Decide(ref st, caps, set, false, true, true) && !Decide(ref st, caps, set, true, true, true)
              && Decide(ref st, caps, set, false, true, false));
        st = new KeyStates();
        Check("клавиша не из набора не трогается", !Decide(ref st, new KeyId(0x11, false), set, false, true, false));
        st = new KeyStates();
        Check("вне игры отмеченная клавиша работает", !Decide(ref st, caps, set, false, false, false) && !Decide(ref st, caps, set, true, false, true));

        var s = new AppSettings();
        SetCommon(s, new[] { caps, LWin, RWin });
        Check("Win общего набора — настройка «Блокировать клавишу Win»", s.GetBool(InputTuning.WinLockKey) && Common(s).SetEquals(new[] { caps, LWin, RWin }));
        SetCommon(s, new[] { caps });
        Check("Win сняли — блокировка Win выключена", !s.GetBool(InputTuning.WinLockKey) && Common(s).SetEquals(new[] { caps }));
        Check("без своего набора игра берёт общий", ActiveFor(s, "VALORANT").SetEquals(new[] { caps }));
        SetForGame(s, "VALORANT", Array.Empty<KeyId>());
        Check("свой пустой набор игры — в ней ничего не блокируется", ActiveFor(s, "valorant").Count == 0 && GamesWithSet(s).SequenceEqual(new[] { "VALORANT" }));
        SetForGame(s, "VALORANT", new[] { new KeyId(0x0F, false) });
        Check("свой набор игры заменяет общий", ActiveFor(s, "VALORANT").SetEquals(new[] { new KeyId(0x0F, false) }) && ForGame(s, "VALORANT").Count == 1);
        ResetGame(s, "VALORANT");
        Check("«Сбросить к общим» — снова общий набор", ActiveFor(s, "VALORANT").SetEquals(new[] { caps }) && GamesWithSet(s).Count == 0);
        Check("пустое имя игры — общий набор", ActiveFor(s, "").SetEquals(new[] { caps }));

        return (fails.Count == 0 ? $"OK ({sb.ToString().Split('\n').Count(l => l.Contains("ok"))} проверок)" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}

/// <summary>Судьба нажатых клавиш внутри перехвата: 1 — пропущено, 2 — проглочено (как у клавиши Win).</summary>
public sealed class KeyStates
{
    internal readonly Dictionary<KeyId, byte> State = new();
}
