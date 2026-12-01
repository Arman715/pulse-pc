using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Схема питания Windows: номер, название и чем она отличается.</summary>
public sealed class PowerScheme
{
    public string Guid { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Название для показа: в английском интерфейсе стандартные схемы Windows — по-английски (Name не трогается: по нему сравнивают).</summary>
    public string DisplayName => L.Data(Name);
    public string Hint { get; set; } = "";
    /// <summary>Пометка справа в списке: «включена», «включится в игре» или пусто.</summary>
    public string Mark { get; set; } = "";
    public bool Active { get; set; }
    /// <summary>Это «Максимальная производительность» (сама схема Windows или её копия).</summary>
    public bool IsMax { get; set; }
}

/// <summary>Снимок состояния для раздела «Питание».</summary>
public sealed class PowerState
{
    public List<PowerScheme> Schemes = new();
    public PowerScheme Active;
    public bool Enabled, InGame, HasBalanced;
    /// <summary>Режим раздела: PowerAuto.ModeOff, ModeGame или ModeAlways.</summary>
    public string Mode = PowerAuto.ModeOff;
    /// <summary>Сейчас включена схема, которая держит процессор на полной частоте (максимальная или высокая производительность).</summary>
    public bool ActiveIsFast;
    /// <summary>Название схемы, которая включится в игре.</summary>
    public string MaxName = "";
    /// <summary>Название обычной («Сбалансированной») схемы на языке системы; пусто — её на ПК нет.</summary>
    public string BalancedName = "";
    /// <summary>Название схемы, которая вернётся после игры (пусто — игра не идёт или схема не менялась).</summary>
    public string BeforeName = "";
    public DateTime? Last;
    public string LastText = "";
    /// <summary>Батарея ноутбука (у настольного компьютера HasBattery = false).</summary>
    public BatteryInfo Battery;
}

/// <summary>
/// Автоматическая смена схемы питания: игра запущена — «Максимальная производительность», игра закрыта — возвращается
/// схема, которая была до игры. Схема до игры запоминается в настройках, поэтому возврат срабатывает и после сбоя программы.
/// </summary>
public static class PowerAuto
{
    public const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string SaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";
    private const string UltimateTemplate = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    private const string KeyMode = "power.mode";         // off | game | always
    private const string KeyAuto = "power.auto";         // прежний ключ режима «по игре»; ведётся вместе с KeyMode
    /// <summary>Схема, которую на время игры включила программа.</summary>
    private const string KeySet = "power.gameset";
    private const string KeyBefore = "power.before";     // схема до игры (GUID); есть только пока идёт игра
    private const string KeyMax = "power.max";           // копия «Максимальной производительности» на этом ПК (GUID)
    private const string KeyLast = "power.last";         // когда было последнее автопереключение
    private const string KeyLastText = "power.lastText"; // что именно произошло

    // Схема, которая была включена до режима «всегда». Лежит в защищённой папке: по ней программа с правами
    // администратора включает схему, а в папку пользователя может писать любая программа.
    private const string OriginalName = "power-original.txt";
    private static string OriginalFile => SecureStore.PathOf(OriginalName);

    private static readonly object Gate = new();
    private static PanelHost host;
    private static bool hooked;

    /// <summary>Режимы раздела: не трогать схему, максимальная только в игре, максимальная всегда.</summary>
    public const string ModeOff = "off", ModeGame = "game", ModeAlways = "always";

    /// <summary>Режим «менять схему по игре» включён. По этому свойству остальная программа узнаёт о режиме.</summary>
    public static bool Enabled { get; private set; }

    /// <summary>
    /// Ноутбук работает от батареи — питание не повышается: ни на время игры, ни в режиме «всегда» (и с телефона тоже).
    /// Подключили зарядку — схема включается как обычно (<see cref="OnSourceChanged"/>). Подменяется в проверках.
    /// </summary>
    internal static Func<bool> OnBattery = () => PowerWatch.OnBattery;

    /// <summary>Подсказка, почему схема не переключилась (раздел «Питание», телефон).</summary>
    public static string BatteryHoldText => L.T("На батарее питание не повышаем — подключите зарядку.");

    /// <summary>
    /// Режим раздела. Если он ещё не записан (настройки прежней версии): «по игре» — если был включён прежний переключатель раздела,
    /// «всегда» — если пользователь применял схему максимальной производительности на вкладке «Оптимизация» (она есть в KnownApplied), иначе «не трогать».
    /// </summary>
    public static string ModeOf(AppSettings s)
    {
        if (s == null) return ModeOff;
        string mode = s.Get(KeyMode);
        if (mode is ModeOff or ModeGame or ModeAlways) return mode;
        if (s.GetBool(KeyAuto)) return ModeGame;
        return s.KnownApplied != null && s.KnownApplied.Contains(Tweaks.PowerTitle) ? ModeAlways : ModeOff;
    }

    /// <summary>Записать режим, выведенный из прежних настроек (один раз; дальше он просто читается).</summary>
    public static void Migrate(AppSettings s)
    {
        if (s == null || s.Get(KeyMode) != "") return;
        s.Set(KeyMode, ModeOf(s));
    }

    /// <summary>Схема или режим изменились: раздел перечитывает состояние. Может прийти из фонового потока.</summary>
    public static event Action Changed;

    public static void Init(PanelHost h)
    {
        host = h;
        if (h.Settings.Get(KeyMode) == "") { Migrate(h.Settings); Save(h.Settings); }
        Enabled = ModeOf(h.Settings) == ModeGame;
        Hook();
        // Запустились уже от батареи, а режим «всегда» (прошлый раз выключились на зарядке с максимальной схемой): вернуть обычную,
        // как при отключении зарядки; подключат — снова максимальная.
        if (ModeOf(h.Settings) == ModeAlways && OnBattery()) OnSourceChanged(true);
        // Программа закрылась посреди игры: схема до игры осталась в настройках — вернуть её.
        if (h.Settings.Get(KeyBefore) != "")
            Task.Run(() => { if (WaitNoGame()) OnEnded(); });
    }

    private static void Hook()
    {
        lock (Gate)
        {
            if (hooked) return;
            hooked = true;
            GameHooks.Started += OnStarted;
            GameHooks.Ended += OnEnded;
            PowerWatch.SourceChanged += OnSourceChanged;
            PowerWatch.Hook();
        }
    }

    /// <summary>
    /// Что сделать, когда отключили зарядку (чистая функция): «always» — режим «всегда» и стоит максимальная схема: вернуть
    /// схему, что была до режима; «game» — идёт игра, и схему повысила программа: вернуть схему до игры; пусто — ничего.
    /// </summary>
    internal static string UnplugAction(string mode, bool activeIsMax, bool inGame, bool raisedByUs) =>
        mode == ModeAlways && activeIsMax ? "always" : mode == ModeGame && inGame && raisedByUs ? "game" : "";

    /// <summary>
    /// Зарядку подключили: то, что на батарее не включалось, включается как обычно — «всегда» сразу, «на время игры» — если игра идёт.
    /// Отключили: повышенная программой схема уступает обычной (той, что была бы без повышения); режим не меняется —
    /// при подключении зарядки схема снова повышается.
    /// </summary>
    internal static void OnSourceChanged(bool battery)
    {
        if (host == null) return;
        Task.Run(() =>
        {
            try
            {
                var s = host.Settings;
                string mode = ModeOf(s);
                bool changed = false;
                lock (Gate)
                {
                    if (battery)
                    {
                        if (!OnBattery()) return;
                        var list = Schemes(s);
                        var active = list.FirstOrDefault(x => x.Active);
                        string ours = s.Get(KeySet);
                        string act = UnplugAction(mode, active?.IsMax == true, GameHooks.InGame, ours != "" && active?.Guid == ours);
                        if (act == "always")
                        {
                            string original = LoadOriginal();
                            var back = (original != "" ? list.FirstOrDefault(x => x.Guid == original) : null) ?? list.FirstOrDefault(x => x.Guid == BalancedGuid);
                            if (back != null && SetActive(back.Guid))
                            {
                                Remember(s, L.F("Зарядку отключили: на батарее питание не повышаем — включена «{0}». Подключите зарядку — снова будет максимальная.", back.Name));
                                changed = true;
                            }
                        }
                        else if (act == "game")
                        {
                            string before = s.Get(KeyBefore);
                            var back = list.FirstOrDefault(x => x.Guid == before) ?? list.FirstOrDefault(x => x.Guid == BalancedGuid);
                            if (back != null && SetActive(back.Guid))
                            {
                                s.Set(KeyBefore, null); s.Set(KeySet, null);
                                Remember(s, L.F("Зарядку отключили посреди игры: на батарее питание не повышаем — возвращена «{0}». Подключите зарядку — схема снова переключится.", back.Name));
                                changed = true;
                            }
                        }
                        if (changed) Log.Info("питание: зарядку отключили — повышенная схема уступила обычной");
                    }
                    else
                    {
                    if (OnBattery()) return;
                    if (mode == ModeAlways && !ActiveIsMax())
                    {
                        ApplyMaxLocked(s);
                        Remember(s, L.T("Зарядка подключена: включена схема максимальной производительности (режим «всегда»)."));
                        changed = true;
                    }
                    else if (mode == ModeGame && GameHooks.InGame && s.Get(KeyBefore) == "")
                    {
                        SwitchForGame(GameHooks.Game, GameHooks.Pid);
                        changed = true;
                    }
                    }
                }
                if (changed) Changed?.Invoke();
            }
            catch (Exception ex) { Log.Error("питание: смена питания", ex); }
        });
    }

    /// <summary>
    /// Дождаться, пока станет ясно, что игра не идёт. false — игру уже ведут события GameHooks, возвращать схему рано:
    /// её вернёт обработчик конца игры.
    /// </summary>
    private static bool WaitNoGame()
    {
        while (true)
        {
            if (GameHooks.InGame) return false;
            DetectedGame game = null;
            try { game = GameDetector.Find(); } catch { }
            if (game == null) return !GameHooks.InGame;
            Thread.Sleep(10000);
        }
    }

    /// <summary>Включить или выключить режим «по игре» (для прежних вызовов; раздел пользуется SetMode).</summary>
    public static void SetEnabled(PanelHost h, bool on) => SetMode(h, on ? ModeGame : ModeOff);

    /// <summary>
    /// Выбрать режим раздела. Вызывать в фоновом потоке: смена схемы может занять секунду.
    /// «Всегда» — включить максимальную сейчас и следить, чтобы обновление Windows её не сбросило;
    /// «только в игре» — вне игры сразу вернуть «Сбалансированную», если стоит быстрая схема; «не трогать» — схему не менять.
    /// </summary>
    public static string SetMode(PanelHost h, string mode)
    {
        host ??= h;
        Hook();
        var s = h.Settings;
        s.Set(KeyMode, mode);
        s.SetBool(KeyAuto, mode == ModeGame);
        Enabled = mode == ModeGame;
        string message;
        if (mode == ModeAlways)
        {
            lock (Gate)
            {
                // Запоминаем схему, которая была до режима (один раз: повторный выбор не должен затереть настоящую исходную).
                // Если режим выбрали посреди игры в режиме «по игре», исходная — схема до игры, а не уже включённая максимальная.
                if (LoadOriginal() == "")
                {
                    string before = s.Get(KeyBefore), active = ActiveGuid();
                    string original = IsGuid(before) ? before : active;
                    if (IsGuid(original)) SaveOriginal(original);
                }
                s.Set(KeyBefore, null);     // после игры возвращать нечего: схема остаётся максимальной
                ApplyMaxLocked(s);
            }
            bool ok = ActiveIsMax(), held = !ok && OnBattery();
            Tweaks.Remember(s, Tweaks.PowerTitle, ok || held);
            message = ok ? L.T("Схема максимальной производительности включена и останется вне игр. Если обновление Windows её сбросит, программа вернёт её сама.")
                     : held ? L.T("Режим «всегда» выбран, но ноутбук работает от батареи: на батарее питание не повышаем. Схема максимальной производительности включится, когда подключите зарядку.")
                         : L.T("Windows не дала включить схему максимальной производительности. Попробуйте ещё раз или выберите её в «Панели управления» → «Электропитание».");
        }
        else
        {
            Tweaks.Remember(s, Tweaks.PowerTitle, false);
            // Уходим из режима «всегда»: возвращается схема, которая была до него (а не «Сбалансированная»).
            string restored = null;
            if (LoadOriginal() != "")
            {
                if (mode == ModeGame && GameHooks.InGame)
                    lock (Gate)
                    {
                        // Игра идёт: исходная схема вернётся после игры как схема «до игры».
                        string original = LoadOriginal();
                        if (original != "" && s.Get(KeyBefore) == "") s.Set(KeyBefore, original);
                        ClearOriginal();
                    }
                else
                    lock (Gate) restored = RestoreOriginalLocked().Message;
            }
            if (mode == ModeGame && GameHooks.InGame)
            {
                // Режим включили посреди игры: схема меняется сразу, игре это не мешает.
                lock (Gate) SwitchForGame(GameHooks.Game, GameHooks.Pid);
                message = OnBattery() ? L.T("Только в игре: игра уже идёт, но ноутбук работает от батареи — на батарее питание не повышаем. Схема переключится, когда подключите зарядку.")
                                      : L.T("Только в игре: игра уже идёт, поэтому схема переключена сразу. После игры вернётся прежняя.");
            }
            else if (mode == ModeGame && restored != null)
                message = restored + L.T(" В игре программа включит схему максимальной производительности.");
            else if (mode == ModeGame)
            {
                var st = Read(s);
                if (st.ActiveIsFast && st.HasBalanced && !GameHooks.InGame)
                {
                    bool ok;
                    lock (Gate) ok = SetActive(BalancedGuid);
                    message = ok ? L.F("Только в игре: сейчас включена «{0}», в игре включится «{1}».", st.BalancedName, st.MaxName)
                                 : L.F("Режим выбран, но Windows не дала включить «{0}». В игре программа всё равно включит «{1}».", st.BalancedName, st.MaxName);
                }
                else message = L.T("Только в игре: схема переключится при следующем запуске игры.");
            }
            else message = restored != null ? restored + L.T(" Дальше программа схему питания не меняет.")
                                            : L.T("Программа больше не меняет схему питания: остаётся та, что включена сейчас.");
        }
        Save(s);
        Changed?.Invoke();
        return message;
    }

    /// <summary>Сейчас включена «Максимальная производительность» (сама схема Windows или её копия).</summary>
    public static bool ActiveIsMax() => Schemes(host?.Settings).Any(x => x.Active && x.IsMax);

    /// <summary>Включить «Максимальную производительность» (создать из шаблона, если её нет). Для сторожа и режима «всегда».</summary>
    public static void ApplyMax()
    {
        var s = host?.Settings;
        lock (Gate) ApplyMaxLocked(s);
        Changed?.Invoke();
    }

    private static void ApplyMaxLocked(AppSettings s)
    {
        // От батареи — не повышаем (режим «всегда», сторож): включится при подключении зарядки.
        if (OnBattery()) { Log.Info("питание: ноутбук от батареи — схема максимальной производительности ждёт зарядку"); return; }
        var target = Schemes(s).FirstOrDefault(x => x.IsMax);
        if (target != null) { SetActive(target.Guid); return; }
        Tweaks.ApplyUltimatePlan();
        var now = Schemes(s).FirstOrDefault(x => x.Active);
        if (s != null && now != null && now.Guid != BalancedGuid && now.Guid != SaverGuid) s.Set(KeyMax, now.Guid);
    }

    // ------------------------------------------------------------------ схема до режима «всегда»

    private static bool IsGuid(string text) => !string.IsNullOrEmpty(text) && System.Guid.TryParseExact(text, "D", out _);

    /// <summary>Схема до режима «всегда» (GUID в нижнем регистре) или пусто. Содержимое проверяется: это должен быть GUID.</summary>
    private static string LoadOriginal()
    {
        string text = AtomicFile.Read(OriginalFile, t => t.Trim());
        return IsGuid(text) ? text.ToLowerInvariant() : "";
    }

    private static void SaveOriginal(string guid)
    {
        try { AtomicFile.WriteAllText(OriginalFile, guid.ToLowerInvariant()); }
        catch (Exception ex) { Log.Error("питание: запись исходной схемы", ex); }
    }

    private static void ClearOriginal()
    {
        foreach (var f in new[] { OriginalFile, OriginalFile + ".bak" }) { try { File.Delete(f); } catch { } }
    }

    /// <summary>
    /// Вернуть схему, которая была до режима «всегда»; если её удалили — «Сбалансированную». Копия стирается только
    /// после удачного возврата. Вызывать под Gate.
    /// </summary>
    private static (bool Ok, string Message) RestoreOriginalLocked()
    {
        string original = LoadOriginal();
        var list = Schemes(host?.Settings);
        var back = (original != "" ? list.FirstOrDefault(x => x.Guid == original) : null) ?? list.FirstOrDefault(x => x.Guid == BalancedGuid);
        if (back == null)
        {
            ClearOriginal();
            return (false, L.T("Схемы, которая была до режима «всегда», на этом компьютере больше нет, и «Сбалансированной» тоже. Схема осталась прежней."));
        }
        bool same = list.Any(x => x.Active && x.Guid == back.Guid);
        if (!same && !SetActive(back.Guid))
            return (false, L.F("Windows не дала вернуть схему «{0}». Включите её сами: «Панель управления» → «Электропитание».", back.Name));
        ClearOriginal();
        return (true, back.Guid == original ? L.F("Возвращена схема «{0}», которая была до режима «всегда».", back.Name)
                                            : L.F("Схемы, которая была до режима «всегда», больше нет — включена «{0}».", back.Name));
    }

    /// <summary>
    /// Отмена режима «всегда» (откат переключателя сторожа): вернуть схему, которая была до режима. Если её не запоминали
    /// (режим выбран в прежней версии программы) — «Сбалансированная», как раньше.
    /// </summary>
    public static (bool Ok, string Message) RevertAlways()
    {
        (bool Ok, string Message) r;
        lock (Gate)
        {
            if (GameHooks.InGame) return (false, L.T("Идёт игра. Схему можно сменить после неё."));
            r = LoadOriginal() == "" ? (false, null) : RestoreOriginalLocked();
        }
        if (r.Message == null) return SwitchToBalanced();
        Changed?.Invoke();
        return r;
    }

    // ------------------------------------------------------------------ события игры

    private static void OnStarted(string game, int pid)
    {
        if (!Enabled || host == null || !GameHooks.IsCurrent(pid)) return;
        lock (Gate) SwitchForGame(game, pid);
        Changed?.Invoke();
    }

    private static void OnEnded()
    {
        if (host == null) return;
        bool changed;
        lock (Gate) changed = SwitchBack();
        if (changed) Changed?.Invoke();
    }

    private static void SwitchForGame(string game, int pid)
    {
        // Игра могла закончиться, пока очередь событий GameHooks дошла сюда: тогда схему не трогаем (как в UpdateGuard).
        if (!GameHooks.IsCurrent(pid)) return;
        var s = host.Settings;
        if (HoldForBattery(s, game)) return;
        var list = Schemes(s);
        var active = list.FirstOrDefault(x => x.Active);
        if (active == null) { Remember(s, L.F("Игра «{0}» запущена, но текущую схему питания прочитать не удалось. Схема осталась прежней.", game)); return; }

        // Схема до игры запоминается один раз: если ключ остался с прошлого раза, в нём настоящая исходная схема.
        bool fresh = s.Get(KeyBefore) == "";
        if (fresh) { s.Set(KeyBefore, active.Guid); Save(s); }

        if (active.IsMax) { Remember(s, L.F("Игра «{0}» запущена: «{1}» уже была включена.", game, active.Name)); return; }

        var target = list.FirstOrDefault(x => x.IsMax);
        if (target != null) SetActive(target.Guid);
        else Tweaks.ApplyUltimatePlan();      // схемы ещё нет на этом ПК — она создаётся из шаблона Windows

        var now = Schemes(s).FirstOrDefault(x => x.Active);
        if (now == null || now.Guid == active.Guid)
        {
            if (fresh) s.Set(KeyBefore, null);
            Remember(s, L.F("Игра «{0}» запущена, но Windows не дала включить схему максимальной производительности. Осталась схема «{1}».", game, active.Name));
            return;
        }
        // Запоминаем созданную копию, чтобы при следующей игре включить её же, а не создавать новую.
        if (target == null && now.Guid != BalancedGuid && now.Guid != SaverGuid) s.Set(KeyMax, now.Guid);
        s.Set(KeySet, now.Guid);
        Remember(s, L.F("Игра «{0}» запущена: «{1}» → «{2}».", game, active.Name, now.Name));
    }

    /// <summary>
    /// Ноутбук от батареи: схему на игру не трогаем (заряд ушёл бы за час, корпус грелся бы) — запись в журнал и в раздел «Питание».
    /// Подключат зарядку — переключится (OnSourceChanged). true — схема не меняется.
    /// </summary>
    private static bool HoldForBattery(AppSettings s, string game)
    {
        if (!OnBattery()) return false;
        Log.Info($"питание: игра «{game}» от батареи — схема не менялась, ждём зарядку");
        Remember(s, L.F("Игра «{0}» запущена от батареи: на батарее питание не повышаем — подключите зарядку, и схема переключится сама.", game));
        return true;
    }

    /// <summary>Вернуть схему, которая была до игры. false — возвращать было нечего.</summary>
    private static bool SwitchBack()
    {
        var s = host.Settings;
        string before = s.Get(KeyBefore);
        if (before == "") return false;

        var list = Schemes(s);
        var active = list.FirstOrDefault(x => x.Active);
        // Во время игры (или пока программа была закрыта после сбоя) схему сменили вручную — это решение человека, не трогаем.
        string ours = s.Get(KeySet);
        if (active != null && ours != "" && active.Guid != ours && active.Guid != before)
        {
            s.Set(KeyBefore, null); s.Set(KeySet, null);
            Remember(s, L.F("Игра закрыта: схему сменили вручную — оставлена «{0}».", active.Name));
            return true;
        }
        // Схему до игры могли удалить, пока шла игра: тогда возвращаемся на «Сбалансированную».
        var back = list.FirstOrDefault(x => x.Guid == before) ?? list.FirstOrDefault(x => x.Guid == BalancedGuid);
        if (back == null) { s.Set(KeyBefore, null); Remember(s, L.T("Игра закрыта, но схемы, которая была до игры, на этом компьютере больше нет. Схема осталась прежней.")); return true; }

        if (active != null && active.Guid == back.Guid)
        {
            s.Set(KeyBefore, null);
            Remember(s, L.F("Игра закрыта: осталась схема «{0}», она же была до игры.", back.Name));
        }
        else if (SetActive(back.Guid))
        {
            s.Set(KeyBefore, null); s.Set(KeySet, null);
            Remember(s, L.F("Игра закрыта: возвращена схема «{0}».", back.Name));
        }
        else
            // Ключ не очищаем: возврат повторится при следующем запуске программы.
            Remember(s, L.F("Игра закрыта, но вернуть схему «{0}» не удалось. Программа попробует ещё раз при следующем запуске.", back.Name));
        return true;
    }

    private static void Remember(AppSettings s, string text)
    {
        s.Set(KeyLast, DateTime.Now.ToString("o", CultureInfo.InvariantCulture));
        s.Set(KeyLastText, text);
        Save(s);
    }

    // Запись настроек под тем же замком, что и AppSettings.Set: другой раздел не изменит словарь посреди сохранения.
    private static void Save(AppSettings s)
    {
        var values = s.Values;
        if (values == null) { s.Save(); return; }
        lock (values) s.Save();
    }

    // ------------------------------------------------------------------ действия по кнопке

    /// <summary>Перейти на «Сбалансированную» (кнопка в разделе; сама программа этого без спроса не делает).</summary>
    public static (bool Ok, string Message) SwitchToBalanced()
    {
        string name;
        lock (Gate)
        {
            if (GameHooks.InGame) return (false, L.T("Идёт игра. Схему можно сменить после неё."));
            name = Schemes(null).FirstOrDefault(x => x.Guid == BalancedGuid)?.Name;
            if (name == null)
                return (false, L.T("Сбалансированной схемы на этом компьютере нет. Её можно вернуть в «Панели управления» → «Электропитание»."));
            if (!SetActive(BalancedGuid)) return (false, L.T("Windows не дала сменить схему питания. Включите её сами: «Панель управления» → «Электропитание»."));
        }
        Changed?.Invoke();
        return (true, Enabled ? L.F("Включена схема «{0}». При запуске игры программа сама включит схему максимальной производительности.", name) : L.F("Включена схема «{0}».", name));
    }

    // ------------------------------------------------------------------ чтение

    /// <summary>Состояние для раздела. Только чтение; можно вызывать из фонового потока.</summary>
    public static PowerState Read(AppSettings s)
    {
        var st = new PowerState { Schemes = Schemes(s), InGame = GameHooks.InGame, Battery = BatteryInfo.Read() };
        st.Active = st.Schemes.FirstOrDefault(x => x.Active);
        st.Mode = ModeOf(s);
        st.Enabled = st.Mode == ModeGame;
        st.BalancedName = st.Schemes.FirstOrDefault(x => x.Guid == BalancedGuid)?.Name ?? "";
        st.HasBalanced = st.BalancedName != "";
        st.ActiveIsFast = st.Active != null && (st.Active.IsMax || st.Active.Guid == HighPerfGuid);
        st.MaxName = st.Schemes.FirstOrDefault(x => x.IsMax)?.Name ?? TemplateName() ?? L.T("Максимальная производительность");

        string before = s.Get(KeyBefore);
        if (before != "") st.BeforeName = st.Schemes.FirstOrDefault(x => x.Guid == before)?.Name ?? "";

        if (DateTime.TryParse(s.Get(KeyLast), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)) st.Last = last;
        // Текст пишется на языке программы; запись, сделанная по-русски до смены языка, переводится по шаблону.
        st.LastText = L.T(s.Get(KeyLastText));

        foreach (var x in st.Schemes)
            x.Mark = x.Active ? L.T("включена") : st.Enabled && x.IsMax && !st.Schemes.Any(a => a.Active && a.IsMax) ? L.T("включится в игре") : "";
        return st;
    }

    /// <summary>Все схемы питания на ПК с названиями на языке системы. settings нужен, чтобы узнать копию максимальной схемы.</summary>
    public static List<PowerScheme> Schemes(AppSettings settings)
    {
        var list = new List<PowerScheme>();
        string active = ActiveGuid();
        string known = settings?.Get(KeyMax) ?? "";
        string template = TemplateName();
        try
        {
            for (uint i = 0; i < 64; i++)
            {
                var id = System.Guid.Empty;
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, ref id, ref size) != 0) break;
                string guid = id.ToString("D").ToLowerInvariant();
                string name = FriendlyName(id);
                if (string.IsNullOrWhiteSpace(name)) name = L.T("Схема без названия");
                bool max = guid == UltimateTemplate || (known != "" && guid == known)
                           || (template != null && name.Equals(template, StringComparison.OrdinalIgnoreCase))
                           || name.Equals("Максимальная производительность", StringComparison.OrdinalIgnoreCase)
                           || name.Equals("Ultimate Performance", StringComparison.OrdinalIgnoreCase);
                list.Add(new PowerScheme { Guid = guid, Name = name, Active = guid == active, IsMax = max, Hint = HintFor(guid, max) });
            }
        }
        catch { }
        // Одна схема может встретиться дважды (так её иногда отдаёт Windows) — показываем один раз.
        return list.GroupBy(x => x.Guid).Select(g => g.First()).ToList();
    }

    private static string HintFor(string guid, bool max) =>
        max ? L.T("Процессор не снижает частоту и не засыпает между задачами: полная скорость, но больше нагрев и шум.")
        : guid == BalancedGuid ? L.T("Частота процессора меняется по нагрузке: без нагрузки компьютер тише и прохладнее.")
        : guid == HighPerfGuid ? L.T("Процессор держит высокую частоту, энергосбережение почти выключено.")
        : guid == SaverGuid ? L.T("Процессор и экран экономят энергию, скорость ниже.")
        : L.T("Схема производителя компьютера или созданная вручную.");

    public static string ActiveGuid()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr p) != 0 || p == IntPtr.Zero) return "";
            try { return Marshal.PtrToStructure<Guid>(p).ToString("D").ToLowerInvariant(); }
            finally { LocalFree(p); }
        }
        catch { return ""; }
    }

    private static string FriendlyName(Guid id)
    {
        try
        {
            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size == 0 || size > 4096) return "";
            var buffer = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != 0) return "";
            return Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0').Trim();
        }
        catch { return ""; }
    }

    /// <summary>
    /// Название «Максимальной производительности» на языке системы — из шаблона Windows. По нему узнаётся копия схемы,
    /// у которой на каждом ПК свой номер. null — шаблона нет (старая Windows).
    /// </summary>
    private static string TemplateName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\Default\PowerSchemes\" + UltimateTemplate);
            string raw = key?.GetValue("FriendlyName") as string;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (!raw.StartsWith('@')) return raw.Trim();
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString(raw, sb, (uint)sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString().Trim();
            int comma = raw.LastIndexOf(',');
            return comma >= 0 && comma < raw.Length - 1 ? raw[(comma + 1)..].Trim() : null;
        }
        catch { return null; }
    }

    /// <summary>Сделать схему активной. true — после вызова активна именно она.</summary>
    internal static bool SetActive(string guid)
    {
        try
        {
            var id = System.Guid.Parse(guid);
            if (PowerSetActiveScheme(IntPtr.Zero, ref id) != 0) Shell.Run("powercfg.exe", "/setactive " + guid, 15000);
        }
        catch { }
        return ActiveGuid() == guid;
    }

    // ------------------------------------------------------------------ самопроверка

    /// <summary>Только чтение: схемы питания, активная схема, настройки режима.</summary>
    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var s = host?.Settings ?? AppSettings.Load();
        var st = Read(s);
        sb.AppendLine(st.Schemes.Count > 0 && st.Active != null ? "OK" : "FAIL: не удалось прочитать схемы питания или активную схему");
        sb.AppendLine($"Схем на ПК: {st.Schemes.Count}");
        foreach (var x in st.Schemes)
            sb.AppendLine($"  {(x.Active ? "*" : " ")} {x.Name}  [{x.Guid}]{(x.IsMax ? "  максимальная" : "")}");
        sb.AppendLine($"Активная: {st.Active?.Name ?? "не прочитана"}");
        sb.AppendLine($"Активная по powercfg (Tweaks.ActiveScheme): {Tweaks.ActiveScheme()}");
        sb.AppendLine($"Название максимальной схемы из шаблона Windows: {TemplateName() ?? "шаблона нет"}");
        sb.AppendLine($"В игре включится: {st.MaxName}{(st.Schemes.Any(x => x.IsMax) ? "" : " (будет создана из шаблона)")}");
        sb.AppendLine($"«Сбалансированная» есть: {(st.HasBalanced ? "да" : "нет")}");
        sb.AppendLine($"Сейчас стоит быстрая схема (есть смысл предложить «Сбалансированную»): {(st.ActiveIsFast ? "да" : "нет")}");
        sb.AppendLine($"Режим {KeyMode}: {st.Mode}{(s.Get(KeyMode) == "" ? " (выведен из прежних настроек)" : "")}; {KeyAuto}: {(s.GetBool(KeyAuto) ? "1" : "0")}");
        sb.AppendLine($"{KeyBefore}: {(s.Get(KeyBefore) == "" ? "пусто" : s.Get(KeyBefore))}");
        sb.AppendLine($"{KeyMax}: {(s.Get(KeyMax) == "" ? "пусто" : s.Get(KeyMax))}");
        sb.AppendLine($"Схема до режима «всегда» ({OriginalFile}): {(LoadOriginal() == "" ? "не запомнена" : LoadOriginal())}");
        sb.AppendLine($"Последнее автопереключение: {(st.Last == null ? "не было" : st.Last.Value.ToString("dd.MM.yyyy HH:mm") + " — " + st.LastText)}");
        sb.AppendLine($"Игра идёт (GameHooks.InGame): {(GameHooks.InGame ? "да" : "нет")}");

        // Ноутбук от батареи (на подставных настройках и подставном питании; схемы Windows не трогаются).
        var keep = OnBattery;
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails.Add(what); }
        try
        {
            var box = new AppSettings();
            OnBattery = () => true;
            bool held = HoldForBattery(box, "Проверка");
            Check("от батареи: схема на игру не меняется, в «Питании» — «подключите зарядку»", held && box.Get(KeyLastText).Contains("Проверка") && box.Get(KeyBefore) == "");
            Check("зарядку отключили: «всегда» с максимальной — вернуть обычную; игра, повышенная нами — вернуть схему до игры; иначе ничего",
                UnplugAction(ModeAlways, true, false, false) == "always" && UnplugAction(ModeAlways, false, false, false) == ""
                && UnplugAction(ModeGame, true, true, true) == "game" && UnplugAction(ModeGame, true, true, false) == ""
                && UnplugAction(ModeGame, true, false, true) == "" && UnplugAction(ModeOff, true, true, true) == "");
            string fastOnBattery = BatteryInfo.Advice(new BatteryInfo { HasBattery = true, OnBattery = true, Percent = 40 }, true, held: false);
            Check("быстрая схема от батареи — прежнее предупреждение «заряд уйдёт за час-два», а не «не повышаем»",
                L.Code != "ru" || fastOnBattery.Contains("час-два") && !fastOnBattery.Contains("не повышаем"));
            var always = new AppSettings();
            always.Set(KeyMode, ModeAlways);
            var watched = Tweaks.Watched(always).FirstOrDefault(t => t.Title == Tweaks.PowerTitle);
            Check("от батареи: сторож считает «всегда» соблюдённым (схема ждёт зарядку, а не сброшена) — только чтение", watched != null && watched.Check());
            string advice = BatteryInfo.Advice(new BatteryInfo { HasBattery = true, OnBattery = true, Percent = 40 }, true, held: true);
            Check("подсказка в «Питании» на батарее: питание не повышаем, заряд", advice.Contains("40") && (L.Code != "ru" || advice.Contains("не повышаем") && advice.Contains("зарядку")));
            var box2 = new AppSettings();
            OnBattery = () => false;
            Check("от сети: держать нечего, ничего не записано", !HoldForBattery(box2, "Проверка") && box2.Get(KeyLastText) == "");
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally { OnBattery = keep; }
        if (fails.Count > 0) sb.Insert(0, "FAIL: " + string.Join("; ", fails) + Environment.NewLine);
        return sb.ToString();
    }

    // ------------------------------------------------------------------ Windows

    private const uint AccessScheme = 16;

    [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subgroup, uint access, uint index, ref Guid buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup, IntPtr setting, byte[] buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string source, StringBuilder buffer, uint size, IntPtr reserved);
}

/// <summary>Батарея ноутбука: есть ли она и от чего сейчас работает компьютер. Только чтение.</summary>
public readonly struct BatteryInfo
{
    /// <summary>Есть батарея ноутбука (не ИБП: батарея ИБП считается «кратковременной» и здесь не учитывается).</summary>
    public bool HasBattery { get; init; }
    /// <summary>Сейчас работает от батареи (зарядка не подключена).</summary>
    public bool OnBattery { get; init; }
    /// <summary>Заряд, %; −1 — неизвестен.</summary>
    public int Percent { get; init; }

    public static BatteryInfo Read()
    {
        try
        {
            if (!GetSystemPowerStatus(out var st)) return default;
            bool present = (st.BatteryFlag & 128) == 0 && st.BatteryFlag != 255;
            // Батарея ИБП у настольного компьютера: Windows называет её кратковременной.
            var caps = new byte[76];
            if (CallNtPowerInformation(4 /* SystemPowerCapabilities */, IntPtr.Zero, 0, caps, (uint)caps.Length) == 0)
                present = caps[30] != 0 && caps[31] == 0;
            return new BatteryInfo { HasBattery = present, OnBattery = present && st.ACLineStatus == 0, Percent = st.BatteryLifePercent <= 100 ? st.BatteryLifePercent : -1 };
        }
        catch { return default; }
    }

    /// <summary>
    /// Предупреждение для раздела «Питание» (пусто — сказать нечего). Чистая функция: проверяется на выдуманных состояниях.
    /// fastScheme — включена или включится в игре схема полной скорости.
    /// </summary>
    public static string Advice(BatteryInfo b, bool fastScheme, bool held = false)
    {
        if (!b.HasBattery) return "";
        string charge = b.Percent >= 0 ? L.F(" Заряд — {0} %.", b.Percent) : "";
        // Режим раздела повысил бы питание, но ноутбук от батареи: программа ждёт зарядку (PowerAuto.OnBattery).
        if (b.OnBattery && held)
            return L.T("Ноутбук работает от батареи: на батарее питание не повышаем — подключите зарядку, и схема максимальной производительности включится сама.") + charge;
        if (b.OnBattery)
            return (fastScheme
                ? L.T("Ноутбук работает от батареи, а схема полной скорости держит процессор на максимуме — заряд уйдёт за час-два.")
                : L.T("Ноутбук работает от батареи: процессор и видеокарта сейчас работают вполсилы, а в игре заряд уйдёт быстро."))
                + charge + L.T(" Для игр подключите зарядку.");
        return L.T("Это ноутбук: играйте от зарядки. От батареи процессор и видеокарта работают вполсилы, а схема полной скорости быстро сажает заряд.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    [DllImport("powrprof.dll")] private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength, byte[] output, uint outputLength);
}
