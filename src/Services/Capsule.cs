using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// Капсула у верхнего края экрана (модуль «capsule», 30.11.2026, по мотивам Atoll, но своё): уведомления программы вместо трея,
/// долгие дела с кольцом, загрузки Steam, музыка и карточка быстрых действий. В игре и в полноэкранных окнах её нет —
/// важное в игре идёт в оверлей. Окно — <see cref="CapsuleWindow"/>, карточка — <see cref="CapsuleCard"/>.
/// </summary>
public static class Capsule
{
    public const string KSize = "capsule.size", KPos = "capsule.pos", KIdle = "capsule.idle", KFollow = "capsule.follow",
        KQuiet = "capsule.quiet", KPins = "capsule.pins", KSteam = "capsule.steam", KMusic = "capsule.music";

    public enum Kind { Info, Warn }

    /// <summary>Уведомление. Shown — когда впервые показано (в игре ждёт), Done — убрано.</summary>
    public sealed class Note
    {
        public string Title = "", Text = "";
        public Kind Kind;
        public Action Click;
        public DateTime At, Shown;
        public bool Done;
    }

    /// <summary>
    /// Запись истории уведомлений (вкладка «События»). Group — «games» (пришло во время игры или из записи сессий) или «system».
    /// Click — действие уведомления, если оно было.
    /// </summary>
    public sealed record Event(DateTime At, string Title, string Text, Kind Kind, string Group, Action Click);

    /// <summary>Долгое дело: Frac 0…1 или NaN (идёт, сколько осталось — неизвестно).</summary>
    public sealed record Job(string Key, string Title, double Frac, string Text);

    /// <summary>Загрузка Steam: имя, скачано, всего (байт), скорость (байт/с, NaN — ещё не посчитана).</summary>
    public sealed record SteamJob(string Name, long Done, long Total, double Speed);

    internal static PanelHost Host { get; private set; }
    private static CapsuleWindow window;
    private static readonly object Gate = new();
    private static readonly List<Note> notes = new();
    private static readonly Dictionary<string, Job> jobs = new();
    private static List<SteamJob> steam = new();
    private static readonly Dictionary<string, (long Done, DateTime At)> steamSeen = new();
    private static DateTime silentUntil;
    private static readonly List<Event> history = new();
    private static int unread;
    public const int HistoryMax = 50;

    /// <summary>«Сейчас» для истории и «Тишины до утра» (в проверках подменяется).</summary>
    internal static Func<DateTime> Now = () => DateTime.Now;

    /// <summary>Окно капсулы создано (модуль включён): уведомления идут в неё, а не в трей.</summary>
    public static bool Active => window != null;
    /// <summary>Карточка открыта или раскрыта сводка о ПК (поток интерфейса).</summary>
    public static bool Watched => window?.Watched == true;
    /// <summary>Открыта карточка капсулы (поток интерфейса).</summary>
    public static bool CardOpen => window?.CardOpen == true;

    public static void Init(PanelHost h)
    {
        if (Host != null) return;
        Host = h;
        Modules.Changed += ModuleChanged;
        h.Ui(Create);
    }

    private static void Create()
    {
        var h = Host;
        if (h == null || window != null) return;
        try { window = new CapsuleWindow(h); window.Start(); MonitorBrightness.Warm(); }
        catch (Exception ex) { window = null; Log.Error("капсула: окно не создалось", ex); }
    }

    /// <summary>
    /// Модуль «Капсула» переключили (кнопка «Выключить капсулу» в карточке или разделе, «Модули программы»): окно закрывается
    /// или появляется сразу, без перезапуска. Капсула была выключена уже при запуске — включится после перезапуска, как раньше.
    /// </summary>
    private static void ModuleChanged(string id)
    {
        if (id != Modules.Capsule || Host == null) return;
        bool on = Modules.On(Host.Settings, Modules.Capsule);
        var d = System.Windows.Application.Current?.Dispatcher;
        void Apply() { if (on) Create(); else Shutdown(); }
        // Не из обработчика щелчка внутри самой капсулы: окно закрывается следующим шагом очереди.
        if (d != null) d.BeginInvoke(Apply); else Apply();
    }

    /// <summary>«Выключить капсулу» (карточка, раздел): то же, что выключить модуль в «Модулях программы». Уведомления снова идут в трей.</summary>
    public static void TurnOff(AppSettings s)
    {
        if (s == null) return;
        Log.Info("капсула: выключена пользователем");
        Modules.Set(s, Modules.Capsule, false);
    }

    /// <summary>Выход из программы: окно капсулы закрывается вместе с ней (иначе оно одно держало бы программу открытой).</summary>
    public static void Shutdown()
    {
        var w = window;
        window = null;
        if (w == null) return;
        w.Exiting = true;
        w.Close();
    }

    /// <summary>Окно капсулы закрылось не при выходе (не должно, но если вдруг): уведомления снова идут в трей.</summary>
    internal static void Lost(CapsuleWindow w) { if (window == w) window = null; }

    // ================================================================== настройки
    public static string Size(AppSettings s) => s?.Get(KSize) is "s" or "l" ? s.Get(KSize) : "m";
    public static string Pos(AppSettings s) => s?.Get(KPos) is "left" or "right" ? s.Get(KPos) : "center";
    public static bool IdleLine(AppSettings s) => s?.Get(KIdle) == "line" || Size(s) == "s";
    public static bool Follow(AppSettings s) => s?.GetBool(KFollow, true) ?? true;
    public static bool QuietHours(AppSettings s) => s?.GetBool(KQuiet, true) ?? true;
    public static bool ShowSteam(AppSettings s) => s?.GetBool(KSteam, true) ?? true;
    public static bool ShowMusic(AppSettings s) => s?.GetBool(KMusic, true) ?? true;

    public const string KX = "capsule.x";

    /// <summary>Где капсула вдоль верхнего края: доля ширины монитора 0…1 (её перетаскивают мышью), по умолчанию — середина.</summary>
    public static double X(AppSettings s) =>
        double.TryParse(s?.Get(KX), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 1 ? v : 0.5;

    public static void SetX(AppSettings s, double v)
    {
        s.Set(KX, Math.Clamp(v, 0, 1).ToString("0.####", CultureInfo.InvariantCulture));
        s.Save();
    }

    public const string KOpacity = "capsule.opacity", KAnim = "capsule.anim", KHover = "capsule.hover", KOpen = "capsule.open", KHotkey = "capsule.hotkey",
        KNoteSec = "capsule.notesec", KFull = "capsule.fullscreen", KSumTemp = "capsule.sum.temp", KSumMem = "capsule.sum.mem", KSumDisk = "capsule.sum.disk",
        DefaultHotkey = "Ctrl+Alt+P";

    /// <summary>Открытая вкладка карточки (карточка её помнит) и скрытые вкладки («Главное» не скрывается).</summary>
    public const string KTab = "capsule.tab", KTabsHide = "capsule.tabs.hide";

    /// <summary>«Не беспокоить в игре» (вкладка «Играть»): уведомления в игре не всплывают, а копятся в «Событиях». По умолчанию включено.</summary>
    public const string KGameQuiet = "capsule.gamequiet";
    public static bool GameQuiet(AppSettings s) => s?.GetBool(KGameQuiet, true) ?? true;

    /// <summary>Вкладки карточки по порядку (названия — через L.T при показе).</summary>
    public static readonly (string Id, string Title)[] TabList =
    {
        ("main", "Главное"), ("sound", "Звук"), ("play", "Играть"), ("devices", "Устройства"), ("system", "Система"), ("events", "События"),
    };

    /// <summary>Вкладка, на которой открывается карточка: сохранённая, если она есть и не скрыта, иначе «Главное».</summary>
    public static string Tab(AppSettings s)
    {
        string v = s?.Get(KTab) ?? "";
        return TabList.Any(t => t.Id == v) && TabShown(s, v) ? v : "main";
    }

    public static void SetTab(AppSettings s, string id)
    {
        if (s == null || s.Get(KTab) == id) return;
        s.Set(KTab, id);
        s.Save();
    }

    public static bool TabShown(AppSettings s, string id) => id == "main" || !(s?.Get(KTabsHide) ?? "").Split('|').Contains(id);

    public static void SetTabShown(AppSettings s, string id, bool on)
    {
        if (id == "main") return;
        var set = (s.Get(KTabsHide) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (on) set.Remove(id); else set.Add(id);
        s.Set(KTabsHide, string.Join("|", TabList.Select(t => t.Id).Where(set.Contains)));
        s.Save();
    }

    public static double Opacity(AppSettings s) => s?.Get(KOpacity) switch { "90" => 0.92, "80" => 0.82, _ => 1.0 };
    /// <summary>Множитель длительности анимаций: плавно 1, быстро 0,55, без анимации 0.</summary>
    public static double AnimSpeed(AppSettings s) => s?.Get(KAnim) switch { "fast" => 0.55, "off" => 0, _ => 1.0 };
    public static bool HoverOpens(AppSettings s) => s?.GetBool(KHover, true) ?? true;
    public static bool DoubleClick(AppSettings s) => s?.Get(KOpen) == "double";
    public static int NoteSeconds(AppSettings s) => s?.Get(KNoteSec) switch { "3" => 3, "10" => 10, _ => 6 };
    public static bool HideFullscreen(AppSettings s) => s?.GetBool(KFull, true) ?? true;

    // ================================================================== где показывать, где прятать (свои списки программ)
    /// <summary>«Всегда показывать над» и «Прятать в»: имена .exe через «|» (п. 44 обновления 1.6.1).</summary>
    public const string KShowOver = "capsule.showover", KHideIn = "capsule.hidein";
    public const int AppsMax = 30;

    /// <summary>Имя программы для списка: только имя файла, строчными, с «.exe». Пусто — не программа.</summary>
    internal static string ExeName(string name)
    {
        string n = (name ?? "").Trim().Trim('"');
        if (n.Length == 0) return "";
        try { n = Path.GetFileName(n); } catch { return ""; }
        n = n.Trim().ToLowerInvariant();
        if (n.Length == 0 || n.Contains('|')) return "";
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n : n + ".exe";
    }

    public static List<string> Apps(AppSettings s, string key) =>
        (s?.Get(key) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).Select(ExeName).Where(x => x != "").Distinct().Take(AppsMax).ToList();

    /// <summary>Добавить программу в список и сохранить. Из другого списка она уходит (одна программа — одно правило). false — нечего добавлять или уже есть.</summary>
    public static bool AddApp(AppSettings s, string key, string exe)
    {
        if (!PutApp(s, key, exe)) return false;
        s.Save();
        return true;
    }

    public static void RemoveApp(AppSettings s, string key, string exe) { if (DropApp(s, key, exe)) s.Save(); }

    /// <summary>То же, что AddApp, без сохранения в файл (проверки работают на своих настройках).</summary>
    internal static bool PutApp(AppSettings s, string key, string exe)
    {
        string e = ExeName(exe);
        if (s == null || e == "") return false;
        var list = Apps(s, key);
        if (list.Contains(e) || list.Count >= AppsMax) return false;
        list.Add(e);
        s.Set(key, string.Join("|", list));
        string other = key == KShowOver ? KHideIn : KShowOver;
        var o = Apps(s, other);
        if (o.Remove(e)) s.Set(other, string.Join("|", o));
        return true;
    }

    internal static bool DropApp(AppSettings s, string key, string exe)
    {
        if (s == null) return false;
        var list = Apps(s, key);
        if (!list.Remove(ExeName(exe))) return false;
        s.Set(key, string.Join("|", list));
        return true;
    }

    // ================================================================== «Играть»: скрытые игры (просьба Братішки, бот 07.12)
    /// <summary>Игры, убранные из плиток «Играть»: названия через «|». Сессии и отчёты не трогаются — только плитки.</summary>
    public const string KPlayHidden = "capsule.play.hidden";
    public const int PlayHiddenMax = 50;

    private static string GameKey(string game) => (game ?? "").Replace("|", " ").Trim();

    public static List<string> PlayHidden(AppSettings s) =>
        (s?.Get(KPlayHidden) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).Select(GameKey).Where(x => x != "")
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(PlayHiddenMax).ToList();

    /// <summary>Скрыть игру из «Играть» (без сохранения в файл). false — пусто или уже скрыта. Список полон — уходит самая давняя запись.</summary>
    internal static bool HidePlay(AppSettings s, string game)
    {
        string g = GameKey(game);
        if (s == null || g == "") return false;
        var list = PlayHidden(s);
        if (list.Contains(g, StringComparer.OrdinalIgnoreCase)) return false;
        while (list.Count >= PlayHiddenMax) list.RemoveAt(0);
        list.Add(g);
        s.Set(KPlayHidden, string.Join("|", list));
        return true;
    }

    /// <summary>Вернуть игру в «Играть» (без сохранения в файл).</summary>
    internal static bool ShowPlay(AppSettings s, string game)
    {
        if (s == null) return false;
        var list = PlayHidden(s);
        if (list.RemoveAll(x => string.Equals(x, GameKey(game), StringComparison.OrdinalIgnoreCase)) == 0) return false;
        s.Set(KPlayHidden, string.Join("|", list));
        return true;
    }

    /// <summary>
    /// Прятать ли капсулу сейчас. Программа из «Всегда показывать над» впереди — видна (даже на весь экран и даже если это игра);
    /// из «Прятать в» — спрятана, как в игре. Иначе — игра впереди или окно на весь экран на мониторе капсулы (если это включено).
    /// </summary>
    internal static bool HideNow(bool gameInFront, bool fullscreenHere, bool hideFullscreen, string exe, ICollection<string> showOver, ICollection<string> hideIn)
    {
        if (!string.IsNullOrEmpty(exe))
        {
            if (showOver != null && showOver.Contains(exe)) return false;
            if (hideIn != null && hideIn.Contains(exe)) return true;
        }
        return gameInFront || hideFullscreen && fullscreenHere;
    }

    /// <summary>Окно (x1, y1, x2, y2) закрывает весь монитор (m1…m2) — на весь экран.</summary>
    internal static bool Covers(int l, int t, int r, int b, int ml, int mt, int mr, int mb) => l <= ml && t <= mt && r >= mr && b >= mb;

    /// <summary>
    /// Окно впереди — на весь экран именно на мониторе капсулы: его монитор (fgMonitor) — монитор капсулы, и окно закрывает этот
    /// монитор целиком. Окно на весь экран на другом мониторе капсулу не прячет (п. 6 обновления 1.6.1). Чистая функция (самопроверка).
    /// </summary>
    internal static bool FullscreenOnCapsuleMonitor(IntPtr fgMonitor, IntPtr capsuleMonitor, int l, int t, int r, int b, int ml, int mt, int mr, int mb) =>
        fgMonitor != IntPtr.Zero && fgMonitor == capsuleMonitor && Covers(l, t, r, b, ml, mt, mr, mb);

    /// <summary>Программа последнего окна впереди, кроме самого Пульс ПК (для «Добавить текущее окно»). null — ещё не было.</summary>
    public static string LastWindowExe { get; internal set; }

    /// <summary>
    /// Части самой Windows (Проводник, Пуск, поиск, переключатель Alt+Tab, центр уведомлений) — не «текущее окно»: по пути к Пульс ПК
    /// через Alt+Tab или Пуск они на миг оказываются впереди, и «Добавить текущее окно» добавило бы их вместо нужной программы.
    /// </summary>
    internal static bool ShellExe(string exe) => exe is "explorer.exe" or "searchhost.exe" or "searchapp.exe" or "startmenuexperiencehost.exe"
        or "shellexperiencehost.exe" or "shellhost.exe" or "textinputhost.exe" or "lockapp.exe";

    // ================================================================== музыка: выдвигаться ли на новую песню
    /// <summary>«Выдвигать при новой песне»: on — на каждую, calm (по умолчанию) — из браузера не чаще раза в 10 минут, off — нет.</summary>
    public const string KMusicPop = "capsule.musicpop";
    internal static readonly TimeSpan BrowserPopEvery = TimeSpan.FromMinutes(10);
    public static string MusicPop(AppSettings s) => s?.Get(KMusicPop) is "on" or "off" ? s.Get(KMusicPop) : "calm";

    /// <summary>
    /// Раскрыться ли на новую песню (п. 15: каждое новое видео Shorts выдвигало капсулу). Из плеера — как настроено;
    /// из браузера в режиме «реже» — не чаще раза в 10 минут (lastBrowserPop — когда капсула последний раз раскрылась на браузер).
    /// </summary>
    internal static bool MusicPops(string mode, bool browser, DateTime now, DateTime lastBrowserPop) => mode switch
    {
        "off" => false,
        "on" => true,
        _ => !browser || now - lastBrowserPop >= BrowserPopEvery,
    };
    public static bool Sum(AppSettings s, string key) => s?.GetBool(key, true) ?? true;

    /// <summary>
    /// Сочетание, открывающее карточку. Пусто в настройках — Ctrl+Alt+P, «-» — выключено. Прежнее Win+Shift+P перехватывает
    /// сама Windows (открывается «Передавать на экран», проверено в песочнице 30.11.2026).
    /// </summary>
    public static SoundHotkey Hotkey(AppSettings s)
    {
        string v = s?.Get(KHotkey) ?? "";
        if (v == "-") return default;
        var hk = SoundHotkey.Parse(v == "" ? DefaultHotkey : v);
        return hk.IsEmpty ? SoundHotkey.Parse(DefaultHotkey) : hk;
    }

    /// <summary>Заново занять сочетание в Windows. null — получилось (или сочетание выключено), иначе — почему нет.</summary>
    public static string ApplyHotkey() => window?.RegisterKey();

    /// <summary>Пока в разделе ждут новое сочетание, старое не должно срабатывать.</summary>
    public static void SuspendHotkey(bool on) => window?.SuspendKey(on);

    /// <summary>Настройки поменялись в разделе «Капсула»: окно перестраивается сразу.</summary>
    public static void Changed() => window?.Dispatcher.BeginInvoke(() => window?.Restyle());

    /// <summary>Тихие часы: с 23:00 до 8:00 — только важное.</summary>
    internal static bool InQuiet(DateTime now) => now.Hour >= 23 || now.Hour < 8;

    public static bool Silent => DateTime.Now < silentUntil || (QuietHours(Host?.Settings) && InQuiet(DateTime.Now));
    public static DateTime SilentUntil => silentUntil;
    /// <summary>Сколько ещё длится «Тишина», включённая вручную (0 — не включена; тихие часы сюда не входят).</summary>
    public static TimeSpan SilentLeft => silentUntil > DateTime.Now ? silentUntil - DateTime.Now : TimeSpan.Zero;
    public static void SilenceFor(TimeSpan t) => silentUntil = t <= TimeSpan.Zero ? DateTime.MinValue : DateTime.Now + t;

    /// <summary>Ближайшие 08:00: вечером и ночью до полуночи — завтрашние, после полуночи и до 8 утра — сегодняшние.</summary>
    internal static DateTime MorningAfter(DateTime now)
    {
        var m = now.Date.AddHours(8);
        return now >= m ? m.AddDays(1) : m;
    }

    /// <summary>«Тишина до утра»: до ближайших 08:00.</summary>
    public static void SilenceUntilMorning() => silentUntil = MorningAfter(Now());

    // ================================================================== уведомления
    /// <summary>
    /// Из трея: уведомление идёт в капсулу. false — капсулы нет, пусть покажет трей. Каждое уведомление попадает в историю
    /// (даже если «Тишина» или «Не беспокоить в игре» не дали ему всплыть). group — «games» для записей сессий и игровых
    /// сообщений; не задана — «games», если идёт игра, иначе «system». force — результат действия самого пользователя (брошенный файл): всплывает и в тишине, и в игре.
    /// </summary>
    public static bool TryNotify(string title, string text, bool warning, Action onClick, string group = null, bool force = false)
    {
        if (!Active) return false;
        Deliver(title, text, warning, onClick, group, GameHooks.InGame, GameQuiet(Host?.Settings), Silent, force);
        return true;
    }

    /// <summary>
    /// Запись в историю и (если не тихо) в очередь показа. Тихо: «Тишина» или тихие часы, а также игра при «Не беспокоить в игре» —
    /// тогда всплывает только важное.
    /// </summary>
    internal static void Deliver(string title, string text, bool warning, Action onClick, string group, bool inGame, bool gameQuiet, bool silent, bool force = false)
    {
        var now = Now();
        lock (Gate)
        {
            history.Insert(0, new Event(now, title ?? "", text ?? "", warning ? Kind.Warn : Kind.Info, group ?? (inGame ? "games" : "system"), onClick));
            if (history.Count > HistoryMax) history.RemoveRange(HistoryMax, history.Count - HistoryMax);
            unread = Math.Min(unread + 1, HistoryMax);
            if (!warning && !force && (silent || inGame && gameQuiet)) return;       // тихо: обычное не показываем, оно только в «Событиях»
            notes.RemoveAll(n => n.Done || n.Title == title && n.Text == text);   // одно и то же не повторяется
            notes.Add(new Note { Title = title ?? "", Text = text ?? "", Kind = warning ? Kind.Warn : Kind.Info, Click = onClick, At = now });
            if (notes.Count > 20) notes.RemoveAt(0);
        }
    }

    /// <summary>История уведомлений: последние 50, новые сверху.</summary>
    public static IReadOnlyList<Event> History() { lock (Gate) return history.ToList(); }

    /// <summary>Сколько событий не прочитано (вкладка «События» ещё не показывалась).</summary>
    public static int Unread { get { lock (Gate) return unread; } }

    public static void MarkRead() { lock (Gate) unread = 0; }

    internal static void ResetHistory() { lock (Gate) { history.Clear(); unread = 0; } }

    /// <summary>Снимки --sample: подставные долгие дела и загрузки Steam (без окна капсулы и настоящего опроса).</summary>
    internal static void SampleJobs(IEnumerable<Job> sampleJobs, IEnumerable<SteamJob> sampleSteam)
    {
        lock (Gate)
        {
            jobs.Clear();
            foreach (var j in sampleJobs) jobs[j.Key] = j;
            steam = sampleSteam.ToList();
        }
    }

    /// <summary>
    /// Уведомление сейчас. Обычное держится infoSeconds (настройка «Сколько держится уведомление») и уходит; важное
    /// раскрывает капсулу на infoSeconds + 2 с, а потом остаётся отметкой (до 10 минут или до нажатия) и не держит очередь:
    /// следующие обычные показываются без задержки.
    /// </summary>
    internal static Note Current(DateTime now, int infoSeconds = 6)
    {
        lock (Gate)
        {
            Note pending = null;
            foreach (var n in notes)
            {
                if (n.Done) continue;
                if (n.Shown == default) { n.Shown = now; return n; }
                if (n.Kind == Kind.Info)
                {
                    if (now - n.Shown < TimeSpan.FromSeconds(infoSeconds)) return n;
                    n.Done = true;
                    continue;
                }
                if (now - n.Shown < TimeSpan.FromSeconds(infoSeconds + 2)) return n;
                if (now - n.Shown >= TimeSpan.FromMinutes(10)) { n.Done = true; continue; }
                pending ??= n;
            }
            notes.RemoveAll(n => n.Done);
            return pending;
        }
    }

    internal static void Dismiss(Note n) { if (n != null) lock (Gate) n.Done = true; }

    // ================================================================== долгие дела
    /// <summary>Начать или обновить долгое дело (очистка, проверка диска…). frac — 0…1 или NaN.</summary>
    public static void Progress(string key, string title, double frac, string text = "")
    {
        if (!Active) return;
        lock (Gate) jobs[key] = new Job(key, title, frac, text ?? "");
    }

    public static void Finish(string key) { lock (Gate) jobs.Remove(key); }

    internal static List<Job> Jobs() { lock (Gate) return jobs.Values.ToList(); }

    // ================================================================== Steam
    internal static List<SteamJob> Steam() { lock (Gate) return steam; }

    private static readonly Regex AcfPair = new("\"(\\w+)\"\\s+\"([^\"]*)\"", RegexOptions.Compiled);

    /// <summary>Из appmanifest_*.acf: имя, скачано, всего (как есть, без отбора).</summary>
    internal static (string Name, long Done, long Total) ReadAcf(string text)
    {
        string name = null; long done = 0, total = 0;
        foreach (Match m in AcfPair.Matches(text ?? ""))
        {
            string k = m.Groups[1].Value, v = m.Groups[2].Value;
            if (k == "name" && name == null) name = v;
            else if (k == "BytesToDownload") long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out total);
            else if (k == "BytesDownloaded") long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out done);
        }
        return (name, done, total);
    }

    /// <summary>Из appmanifest_*.acf: имя, скачано, всего. null — не качается (нечего или уже готово).</summary>
    internal static (string Name, long Done, long Total)? ParseAcf(string text)
    {
        var (name, done, total) = ReadAcf(text);
        return name != null && total > 0 && done < total ? (name, done, total) : null;
    }

    /// <summary>
    /// Опрос загрузок Steam — только показать, сколько осталось. Качается — файл менялся за 2 минуты и скачано меньше нужного.
    /// Компьютер после загрузки программа не выключает (просьба 30.11.2026: «при скачивании игр ПК не должен выключаться»).
    /// </summary>
    /// <summary>Как часто (в тактах по 1 с) спрашивать плеер: играет — раз в 4 с; нет — раз в 12 с, на батарее — раз в 20 с.</summary>
    internal static int MusicEvery(bool playing, bool onBattery) => playing ? 4 : onBattery ? 20 : 12;

    /// <summary>Запущен ли Steam (снимок процессов общий с поиском игры, не старше 10 с). Не запущен — ничего не качает.</summary>
    internal static Func<bool> SteamRunning = () => ProcessSnapshot.Get(10000).Any(p => p.Name.Equals("steam", StringComparison.OrdinalIgnoreCase));

    private static List<string> steamLibs;
    private static DateTime steamLibsAt;

    /// <summary>Библиотеки Steam — из памяти: реестр и libraryfolders.vdf перечитываются раз в 10 минут, а не на каждом опросе.</summary>
    private static List<string> SteamLibrariesCached()
    {
        if (steamLibs == null || (DateTime.Now - steamLibsAt).TotalMinutes >= 10)
        {
            steamLibs = GameLibrary.SteamLibraries();
            steamLibsAt = DateTime.Now;
        }
        return steamLibs;
    }

    internal static void PollSteam()
    {
        var found = new List<SteamJob>();
        var now = DateTime.Now;
        if (!SteamRunning())
        {
            lock (Gate) steam = found;
            return;
        }
        try
        {
            foreach (var lib in SteamLibrariesCached())
            {
                var dir = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
                {
                    if (now - File.GetLastWriteTime(f) > TimeSpan.FromMinutes(2)) continue;
                    var (name, done, total) = ReadAcf(File.ReadAllText(f));
                    if (name == null) continue;
                    if (total > 0 && done < total)
                    {
                        double speed = double.NaN;
                        lock (Gate)
                        {
                            if (steamSeen.TryGetValue(f, out var was) && done > was.Done && (now - was.At).TotalSeconds > 1)
                                speed = (done - was.Done) / (now - was.At).TotalSeconds;
                            if (!steamSeen.TryGetValue(f, out was) || done != was.Done) steamSeen[f] = (done, now);
                        }
                        found.Add(new SteamJob(name, done, total, speed));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Info("капсула: Steam не прочитан — " + ex.Message);
            return;                                    // ошибка чтения — прежний список остаётся
        }
        lock (Gate) steam = found;
    }

    // ================================================================== программы в карточке
    /// <summary>Свои программы карточки: id из каталога программ (тот же, что у панели телефона), до 8.</summary>
    public static List<string> Pins(AppSettings s) =>
        (s?.Get(KPins) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct().Take(8).ToList();

    public static void SetPins(AppSettings s, IEnumerable<string> ids)
    {
        s.Set(KPins, string.Join("|", ids.Where(i => !string.IsNullOrEmpty(i) && !i.Contains('|')).Distinct().Take(8)));
        s.Save();
    }

    /// <summary>Открыть системную страницу или программу Windows (ms-settings:, taskmgr…). Ошибка — в журнал.</summary>
    internal static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("капсула: не открылось " + target, ex); }
    }

    public static string Bytes(long b) => b >= 1L << 30 ? L.F("{0:0.0} ГБ", b / (double)(1L << 30)) : L.F("{0:0} МБ", b / (double)(1 << 20));

    // ================================================================== проверка
    public static string SelfTest()
    {
        var sb = new StringBuilder();
        var fails = new List<string>();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        const string acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"730\"\n\t\"name\"\t\t\"Counter-Strike 2\"\n\t\"StateFlags\"\t\t\"1026\"\n\t\"BytesToDownload\"\t\t\"8375000000\"\n\t\"BytesDownloaded\"\t\t\"3436000000\"\n}";
        var p = ParseAcf(acf);
        Check("Steam: имя и прогресс из appmanifest", p is { Name: "Counter-Strike 2", Done: 3436000000, Total: 8375000000 });
        Check("Steam: докачанная игра — не загрузка", ParseAcf(acf.Replace("3436000000", "8375000000")) == null);
        Check("Steam: пустой файл не роняет", ParseAcf("") == null && ParseAcf(null) == null);
        Check("Steam: докачанный манифест читается как есть", ReadAcf(acf.Replace("3436000000", "8375000000")) is { Done: 8375000000, Total: 8375000000 });
        // Покой (план оптимизации 01.12.2026): Steam не запущен — файлы не читаются и загрузок нет; плеер без музыки — реже.
        {
            var keepRunning = SteamRunning;
            try
            {
                SampleJobs(Array.Empty<Job>(), new[] { new SteamJob("Проверка", 1, 2, double.NaN) });
                SteamRunning = () => false;
                PollSteam();
                Check("Steam не запущен: загрузок нет, файлы не читаются", Steam().Count == 0);
            }
            finally { SteamRunning = keepRunning; SampleJobs(Array.Empty<Job>(), Array.Empty<SteamJob>()); }
        }
        Check("плеер: играет — раз в 4 с, не играет — 12 с, на батарее — 20 с", MusicEvery(true, false) == 4 && MusicEvery(true, true) == 4 && MusicEvery(false, false) == 12 && MusicEvery(false, true) == 20);

        Check("тихие часы: 23:30 и 7:59 — тихо, 8:00 и 22:59 — нет",
            InQuiet(new DateTime(2026, 1, 1, 23, 30, 0)) && InQuiet(new DateTime(2026, 1, 1, 7, 59, 0))
            && !InQuiet(new DateTime(2026, 1, 1, 8, 0, 0)) && !InQuiet(new DateTime(2026, 1, 1, 22, 59, 0)));

        Check("предпросмотр: сдвиг до 3 px — щелчок, больше — перетаскивание",
            !PulsePC.Panels.CapsuleStage.IsDrag(0) && !PulsePC.Panels.CapsuleStage.IsDrag(3) && !PulsePC.Panels.CapsuleStage.IsDrag(-3)
            && PulsePC.Panels.CapsuleStage.IsDrag(3.5) && PulsePC.Panels.CapsuleStage.IsDrag(-4));
        Check("предпросмотр: место после перетаскивания не прижато (у края — 0, не 0.065), середина липнет",
            PulsePC.Panels.CapsuleStage.DropAt(0, 0, 400) == 0 && PulsePC.Panels.CapsuleStage.DropAt(-50, 0, 400) == 0
            && PulsePC.Panels.CapsuleStage.DropAt(204, 0, 400) == 0.5 && Math.Abs(PulsePC.Panels.CapsuleStage.DropAt(100, 0, 400) - 0.25) < 1e-9);
        Check("предпросмотр: стрелка идёт от сохранённого места на 0.02",
            Math.Abs(PulsePC.Panels.CapsuleStage.Nudge(0.1, true) - 0.08) < 1e-9 && PulsePC.Panels.CapsuleStage.Nudge(0, true) == 0
            && PulsePC.Panels.CapsuleStage.Nudge(0.49, false) == 0.5);
        Check("без окна капсулы уведомление остаётся трею", !Active ? !TryNotify("t", "x", false, null) : true);

        var s = new AppSettings();
        Check("размер по умолчанию — обычный, место — по центру", Size(s) == "m" && Pos(s) == "center" && !IdleLine(s));
        s.Set(KSize, "s");
        Check("компактный в покое — только полоса", IdleLine(s));
        s.Set(KSize, "huge"); s.Set(KPos, "top");
        Check("чужие значения настроек — по умолчанию", Size(s) == "m" && Pos(s) == "center");
        Check("сочетание по умолчанию — Ctrl+Alt+P", Hotkey(s) is { Ctrl: true, Alt: true, Win: false, Shift: false, Key: "P" });
        s.Set(KHotkey, "-");
        Check("сочетание можно выключить", Hotkey(s).IsEmpty);
        s.Set(KHotkey, "Ctrl+Alt+F9");
        Check("своё сочетание читается", Hotkey(s) is { Ctrl: true, Alt: true, Key: "F9" });
        s.Set(KHotkey, "ерунда");
        Check("испорченное сочетание — по умолчанию", Hotkey(s) is { Ctrl: true, Alt: true, Key: "P" });
        Check("время уведомления и прозрачность по умолчанию", NoteSeconds(s) == 6 && Opacity(s) == 1.0 && AnimSpeed(s) == 1.0);
        s.Set(KPins, "a|b|a||c|d|e|f|g|h|i");
        Check("свои программы: без повторов, не больше 8", Pins(s).SequenceEqual(new[] { "a", "b", "c", "d", "e", "f", "g", "h" }));

        // Очередь: обычное держится 6 с, важное — до нажатия; одно и то же не повторяется.
        lock (Gate)
        {
            var keep = notes.ToList(); notes.Clear();
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            notes.Add(new Note { Title = "a", Kind = Kind.Info, At = t0 });
            notes.Add(new Note { Title = "b", Kind = Kind.Warn, At = t0 });
            var first = Current(t0);
            var later = Current(t0.AddSeconds(7));
            var still = Current(t0.AddMinutes(5));
            Check("очередь: обычное 6 с, потом важное, важное держится отметкой", first?.Title == "a" && later?.Title == "b" && still?.Title == "b");
            notes.Add(new Note { Title = "c", Kind = Kind.Info, At = t0 });
            Check("показанное важное не держит очередь: следующее обычное — сразу", Current(t0.AddMinutes(5))?.Title == "c");
            Check("время обычного — из настройки (10 с)", Current(t0.AddMinutes(5).AddSeconds(8), 10)?.Title == "c");
            notes.RemoveAll(x => x.Title == "c");
            Dismiss(still);
            Check("очередь: нажатое уходит", Current(t0.AddMinutes(6)) == null);
            notes.Clear(); notes.AddRange(keep);
        }

        // История уведомлений, «Тишина», «Не беспокоить в игре», «до утра».
        List<Note> keepNotes; lock (Gate) { keepNotes = notes.ToList(); notes.Clear(); }
        var keepNow = Now; var keepUntil = silentUntil;
        ResetHistory();
        try
        {
            for (int i = 1; i <= 55; i++) Deliver("n" + i, "", false, null, null, false, false, false);
            var hist = History();
            Check("история: 55 уведомлений — в истории 50, первое — последнее пришедшее", hist.Count == 50 && hist[0].Title == "n55" && hist[^1].Title == "n6");
            Check("непрочитанных не больше, чем в истории", Unread == 50);
            ResetHistory();
            Deliver("a", "x", false, null, null, false, false, false);
            Deliver("b", "x", true, null, null, false, false, false);
            Check("Unread растёт", Unread == 2);
            MarkRead();
            Check("MarkRead обнуляет Unread, история остаётся", Unread == 0 && History().Count == 2);
            lock (Gate) notes.Clear();
            ResetHistory();
            Deliver("тихо", "x", false, null, null, false, false, true);
            Check("«Тишина»: обычное не показывается, но есть в истории", Current(DateTime.Now) == null && History()[0].Title == "тихо" && Unread == 1);
            Deliver("тихо-важное", "x", true, null, null, false, false, true);
            Check("«Тишина»: важное показывается", Current(DateTime.Now)?.Title == "тихо-важное");
            lock (Gate) notes.Clear();
            Deliver("в игре", "x", false, null, null, true, true, false);
            Check("«Не беспокоить в игре»: обычное не всплывает, в истории — группа games", Current(DateTime.Now) == null && History()[0].Group == "games");
            Deliver("в игре-важное", "x", true, null, null, true, true, false);
            Check("«Не беспокоить в игре»: важное всплывает как раньше", Current(DateTime.Now)?.Title == "в игре-важное");
            lock (Gate) notes.Clear();
            Deliver("в игре-можно", "x", false, null, null, true, false, false);
            Check("«Не беспокоить в игре» выключено: обычное всплывает", Current(DateTime.Now)?.Title == "в игре-можно");
            lock (Gate) notes.Clear();
            Deliver("брошенный файл", "x", false, null, null, false, false, true, true);
            Check("итог действия пользователя (force): всплывает и в «Тишине»", Current(DateTime.Now)?.Title == "брошенный файл");
            lock (Gate) notes.Clear();
            Deliver("брошенный в игре", "x", false, null, null, true, true, false, true);
            Check("итог действия пользователя (force): всплывает и в игре при «Не беспокоить»", Current(DateTime.Now)?.Title == "брошенный в игре");
            lock (Gate) notes.Clear();
            Deliver("сессия", "x", false, null, "games", false, false, false);
            Deliver("обычное", "x", false, null, null, false, false, false);
            Check("группа: явная и по умолчанию", History()[1].Group == "games" && History()[0].Group == "system");

            Check("до утра: в 23:00 — до 08:00 следующего дня, в 07:00 — до 08:00 того же, ровно в 08:00 — на следующие сутки",
                MorningAfter(new DateTime(2026, 1, 1, 23, 0, 0)) == new DateTime(2026, 1, 2, 8, 0, 0)
                && MorningAfter(new DateTime(2026, 1, 1, 7, 0, 0)) == new DateTime(2026, 1, 1, 8, 0, 0)
                && MorningAfter(new DateTime(2026, 1, 1, 8, 0, 0)) == new DateTime(2026, 1, 2, 8, 0, 0));
            Now = () => new DateTime(2026, 1, 1, 23, 0, 0);
            SilenceUntilMorning();
            bool late = SilentUntil == new DateTime(2026, 1, 2, 8, 0, 0);
            Now = () => new DateTime(2026, 1, 1, 7, 0, 0);
            SilenceUntilMorning();
            Check("SilenceUntilMorning ставит тишину до этого времени (по подменённому «сейчас»)", late && SilentUntil == new DateTime(2026, 1, 1, 8, 0, 0));
        }
        finally
        {
            Now = keepNow; silentUntil = keepUntil; ResetHistory();
            lock (Gate) { notes.Clear(); notes.AddRange(keepNotes); }
        }

        // Где прятать (п. 6 и 44 обновления 1.6.1).
        {
            var show = new List<string> { "chrome.exe" }; var hide = new List<string> { "fortniteclient-win64-shipping.exe" };
            // Монитор окна впереди и монитор капсулы — условные номера: решение то же, что у окна капсулы (FullscreenForeground).
            IntPtr monA = new(101), monB = new(202);
            bool hereFull = FullscreenOnCapsuleMonitor(monA, monA, 0, 0, 1920, 1080, 0, 0, 1920, 1080);
            bool otherFull = FullscreenOnCapsuleMonitor(monB, monA, 1920, 0, 3840, 1080, 1920, 0, 3840, 1080);
            bool hereWindowed = FullscreenOnCapsuleMonitor(monA, monA, 100, 100, 1200, 800, 0, 0, 1920, 1080);
            Check("на весь экран на мониторе капсулы — прячется, на другом мониторе — нет",
                hereFull && !otherFull && !hereWindowed && !FullscreenOnCapsuleMonitor(IntPtr.Zero, IntPtr.Zero, 0, 0, 1920, 1080, 0, 0, 1920, 1080)
                && HideNow(false, hereFull, true, "vlc.exe", show, hide) && !HideNow(false, otherFull, true, "vlc.exe", show, hide));
            Check("«Прятать над полноэкранными» выключено — окно на весь экран не прячет", !HideNow(false, true, false, "vlc.exe", show, hide));
            Check("«Всегда показывать над»: браузер на весь экран — капсула видна", !HideNow(false, true, true, "chrome.exe", show, hide) && !HideNow(true, true, true, "chrome.exe", show, hide));
            Check("«Прятать в»: программа впереди — прячется, как игра (даже в окне)", HideNow(false, false, false, "fortniteclient-win64-shipping.exe", show, hide));
            Check("игра впереди — прячется всегда", HideNow(true, false, false, "game.exe", show, hide) && HideNow(true, false, false, null, show, hide));
            Check("окно точно по монитору и больше — на весь экран, меньше — нет",
                Covers(0, 0, 1920, 1080, 0, 0, 1920, 1080) && Covers(-8, -8, 1928, 1088, 0, 0, 1920, 1080) && !Covers(0, 0, 1920, 1040, 0, 0, 1920, 1080)
                && !Covers(1920, 0, 3840, 1080, 0, 0, 1920, 1080));
            Check("«текущее окно» — не Проводник, Пуск и поиск Windows", ShellExe("explorer.exe") && ShellExe("startmenuexperiencehost.exe") && !ShellExe("chrome.exe") && !ShellExe(null));
            Check("имя программы: путь, кавычки, регистр, без .exe",
                ExeName("C:\\Program Files\\Google\\Chrome.EXE") == "chrome.exe" && ExeName("\"winword\"") == "winword.exe" && ExeName("  ") == "" && ExeName("a|b") == "");
            var a = new AppSettings();
            bool added = PutApp(a, KShowOver, "Chrome.exe");
            bool again = PutApp(a, KShowOver, "chrome");
            Check("список: добавляется один раз", added && !again && Apps(a, KShowOver).SequenceEqual(new[] { "chrome.exe" }));
            PutApp(a, KHideIn, "chrome.exe");
            Check("одна программа — в одном списке: переезжает из «показывать» в «прятать»", Apps(a, KShowOver).Count == 0 && Apps(a, KHideIn).SequenceEqual(new[] { "chrome.exe" }));
            DropApp(a, KHideIn, "CHROME.EXE");
            Check("убрать из списка", Apps(a, KHideIn).Count == 0);
            a.Set(KShowOver, "a.exe|A.EXE||b|" + string.Join("|", Enumerable.Range(0, 40).Select(i => "x" + i)));
            Check("испорченный список: без повторов и пустых, не больше 30", Apps(a, KShowOver).Count == AppsMax && Apps(a, KShowOver).Take(2).SequenceEqual(new[] { "a.exe", "b.exe" }));
        }

        // Новая песня (п. 15): Shorts в браузере не выдвигают капсулу на каждое видео.
        {
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            Check("по умолчанию — «реже»", MusicPop(new AppSettings()) == "calm");
            Check("«реже»: плеер — на каждую песню", MusicPops("calm", false, t0, t0));
            Check("«реже»: браузер — не чаще раза в 10 минут", MusicPops("calm", true, t0, DateTime.MinValue) && !MusicPops("calm", true, t0.AddMinutes(3), t0) && MusicPops("calm", true, t0.AddMinutes(10), t0));
            Check("«на каждую» и «нет»", MusicPops("on", true, t0, t0) && !MusicPops("off", false, t0, DateTime.MinValue));
        }

        Check("размер в байтах по-человечески", Bytes(3436000000).Contains("3,2") || Bytes(3436000000).Contains("3.2"));

        return (fails.Count == 0 ? "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : "ЕСТЬ ОШИБКИ: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
