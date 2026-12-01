using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PulsePC.Services;

/// <summary>
/// Программа, которую можно поставить на кнопку телефона. Group: game, open, store, start, installed, custom.
/// Target — что открывать (путь, ярлык или адрес игры), Args — параметры (у игр), Aumid — идентификатор для shell:AppsFolder.
/// </summary>
public sealed record AppEntry(string Id, string Name, string Group, string Target, string Args, string Aumid)
{
    /// <summary>Откуда брать значок: файл, «shell:AppsFolder\…» или «dir:папка игры» (главный exe ищется при первом запросе значка). Пусто — значка нет.</summary>
    public string Icon { get; init; } = "";
    /// <summary>Окно программы было открыто при последней сборке списка (группа «Сейчас открыто»).</summary>
    public bool IsOpen { get; init; }
}

/// <summary>
/// Полный список программ для кнопок телефона — тот же, что «Все приложения» в «Пуске», плюс игры библиотеки, программы
/// из «Установки и удаления» без ярлыка, открытые сейчас окна и программы, добавленные вручную на ПК.
/// Список собирается только в фоне (поток STA — нужен оболочке), одновременные пересборки склеиваются в одну;
/// запрос с телефона берёт готовый снимок и никогда не обходит диск. Пока первая сборка не кончилась — список пуст.
/// Номера стабильные: a: + хеш AUMID, u: + хеш пути exe, c: + хеш пути своей программы, а g: и s: — как в прежнем
/// списке пульта (по ним старые кнопки находят те же программы, даже если программа склеилась с записью AppsFolder).
/// Всё запускается через Проводник с правами пользователя (GameLibrary.OpenAsUser), не от администратора.
/// </summary>
public static class AppCatalog
{
    internal sealed record ShellApp(string Name, string Aumid, string Target);
    /// <summary>Ярлык «Пуска». Name — как его показывает Проводник (у ярлыков Windows имя файла английское, а показывается перевод); пусто — имя файла.</summary>
    internal sealed record StartLink(string Path, string Target, string Args, string Name = null)
    {
        public string Shown => string.IsNullOrWhiteSpace(Name) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Name.Trim();
    }
    internal sealed record OpenWindow(string Image, string Aumid, string Name);

    /// <summary>Откуда берётся список. В самопроверке подменяется (TestSources): настоящий компьютер не читается.</summary>
    internal sealed class Sources
    {
        public Func<IEnumerable<ShellApp>> AppsFolder;
        public Func<IEnumerable<StartLink>> StartMenu;
        public Func<IEnumerable<GameEntry>> Games;
        public Func<IEnumerable<InstalledProgram>> Installed;
        public Func<IEnumerable<OpenWindow>> Windows;
        public Func<string, bool> Exists;
    }

    internal static Sources TestSources;
    /// <summary>Папка для списка своих программ в самопроверке (иначе — защищённая папка программы).</summary>
    internal static string TestFolder;

    private sealed class Snapshot
    {
        public IReadOnlyList<AppEntry> All = Array.Empty<AppEntry>();
        public string[] Folded = Array.Empty<string>();
        public Dictionary<string, AppEntry> ById = new(StringComparer.Ordinal);
        public bool Built;
    }

    private static volatile Snapshot snap = new();
    private static int building, pins;
    private static volatile bool again;
    private static DateTime lastBuild = DateTime.MinValue;
    private static readonly ManualResetEventSlim idle = new(true);
    private static readonly object CustomGate = new(), WatchGate = new();
    private static List<FileSystemWatcher> watchers;
    private static Timer debounce;
    private static readonly ConcurrentDictionary<string, string> gameExe = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex IdRx = new("^[agsuc]:[0-9a-z_-]{1,64}$");
    private const int RebuildMinutes = 10, GameRetryMs = 60_000;
    /// <summary>Пауза после изменения «Пуска» (установщик пишет много файлов подряд) и наименьший промежуток между сборками по нему.</summary>
    internal static int WatchPause = 8000;
    internal static TimeSpan MinWatchGap = TimeSpan.FromSeconds(60);
    /// <summary>Идёт ли игра; в самопроверке подменяется. По умолчанию — сессия игры у программы.</summary>
    internal static Func<bool> InGameSource;
    private static volatile bool changed, pending;
    /// <summary>Отложенная пересборка ждёт таймера.</summary>
    internal static bool Pending => pending;
    internal static bool Watching { get { lock (WatchGate) return watchers != null; } }

    /// <summary>Первая сборка закончилась (до неё список пуст).</summary>
    public static bool Ready => snap.Built;
    internal static bool Busy => Volatile.Read(ref building) != 0;

    // ================================================================== чтение снимка
    /// <summary>Готовый снимок: игры первыми, дальше по имени. Никогда не собирается в запросе.</summary>
    public static IReadOnlyList<AppEntry> All() => snap.All;

    /// <summary>Программа по номеру (и по прежним номерам s:/g:/c: склеенных записей) или null.</summary>
    public static AppEntry Find(string id) => id != null && snap.ById.TryGetValue(id, out var e) ? e : null;

    /// <summary>
    /// Есть ли программа. До первой сборки — любой номер правильного вида считается известным: иначе доска или раскладка,
    /// прочитанные сразу после запуска программы, потеряли бы кнопки программ. Запускается всё равно только найденное.
    /// </summary>
    public static bool Known(string id) => Find(id) != null || (!Ready && IdRx.IsMatch(id ?? ""));

    /// <summary>
    /// Поиск по имени без учёта регистра, ё = е. group: пусто или all — все; games/game — игры; apps — всё, кроме игр;
    /// open — открытые сейчас; store, start, installed, custom — по группе. Совпадения с начала имени — первыми.
    /// </summary>
    public static (IReadOnlyList<AppEntry> Items, int Total) Search(string q, string group, int skip, int take = 40)
    {
        var s = snap;
        string want = Fold(q is { Length: > 100 } ? q[..100] : q);
        group = (group ?? "").Trim().ToLowerInvariant();
        var found = new List<(AppEntry E, bool Head)>();
        for (int i = 0; i < s.All.Count; i++)
        {
            var e = s.All[i];
            bool fits = group switch
            {
                "" or "all" => true,
                "games" or "game" => e.Group == "game",
                "apps" => e.Group != "game",
                "open" => e.IsOpen || e.Group == "open",
                _ => e.Group == group,
            };
            if (!fits) continue;
            if (want.Length > 0 && !s.Folded[i].Contains(want, StringComparison.Ordinal)) continue;
            found.Add((e, want.Length > 0 && s.Folded[i].StartsWith(want, StringComparison.Ordinal)));
        }
        var ordered = found.Where(x => x.Head).Concat(found.Where(x => !x.Head)).Select(x => x.E);
        var items = ordered.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 0, 200)).ToList();
        return (items, found.Count);
    }

    internal static string Fold(string s) => (s ?? "").Trim().ToLowerInvariant().Replace('ё', 'е');

    /// <summary>Номер по строке: 12 знаков SHA-256 — так же, как в прежнем списке пульта (старые кнопки s:/g: не теряются).</summary>
    internal static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((s ?? "").ToLowerInvariant())))[..12].ToLowerInvariant();

    // ================================================================== пересборка
    /// <summary>
    /// Включить наблюдение за папками «Пуска» (изменение → пересборка через 8 с тишины) и собрать список. Вызывается при
    /// запуске сервера панели; повторный вызов только пересобирает (не чаще раза в 10 минут).
    /// </summary>
    public static void Start()
    {
        lock (WatchGate)
        {
            if (watchers == null)
            {
                watchers = new List<FileSystemWatcher>();
                foreach (var root in StartRoots().Where(Directory.Exists))
                {
                    try
                    {
                        var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                        w.Created += (_, _) => StartMenuChanged();
                        w.Deleted += (_, _) => StartMenuChanged();
                        w.Renamed += (_, _) => StartMenuChanged();
                        w.Error += (_, _) => StartMenuChanged();
                        w.EnableRaisingEvents = true;
                        watchers.Add(w);
                    }
                    catch (Exception ex) { Log.Error("панель: наблюдение за «Пуском»", ex); }
                }
            }
        }
        Rebuild();
    }

    /// <summary>Выключить наблюдение за «Пуском» и отложенную пересборку (сервер панели закрыт). Снимок остаётся.</summary>
    public static void Stop()
    {
        lock (WatchGate)
        {
            foreach (var w in watchers ?? new List<FileSystemWatcher>()) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
            watchers = null;
            debounce?.Dispose();
            debounce = null;
            pending = changed = false;
        }
    }

    /// <summary>
    /// Пересобрать в фоне, если список старше 10 минут (или его ещё нет). Возвращается сразу; идущая сборка не повторяется.
    /// Во время игры сборка не начинается, а откладывается (раз в минуту проверяется, кончилась ли игра): запрос с телефона
    /// не должен запускать обход «Пуска», реестра и библиотеки игр, пока человек играет.
    /// </summary>
    public static void Rebuild()
    {
        if (Busy || (snap.Built && DateTime.UtcNow - lastBuild < TimeSpan.FromMinutes(RebuildMinutes))) return;
        if (InGame()) { if (!pending) Soon(GameRetryMs); return; }
        RebuildNow();
    }

    /// <summary>Папки «Пуска» изменились: собрать заново после паузы (WatchPause), не раньше MinWatchGap после прошлой сборки и не во время игры.</summary>
    internal static void StartMenuChanged()
    {
        changed = true;
        Soon(WatchPause);
    }

    private static void Soon(int ms)
    {
        lock (WatchGate)
        {
            debounce ??= new Timer(_ => Due());
            pending = true;
            debounce.Change(Math.Max(1, ms), Timeout.Infinite);
        }
    }

    internal static void CancelPending()
    {
        lock (WatchGate) { debounce?.Change(Timeout.Infinite, Timeout.Infinite); pending = changed = false; }
    }

    /// <summary>Сработал таймер: отложенная пересборка (по «Пуску» или из-за игры).</summary>
    private static void Due()
    {
        pending = false;
        if (InGame()) { Soon(GameRetryMs); return; }
        if (!changed) { Rebuild(); return; }
        var wait = MinWatchGap - (DateTime.UtcNow - lastBuild);
        if (wait > TimeSpan.Zero) { Soon((int)Math.Min(wait.TotalMilliseconds + 50, int.MaxValue)); return; }
        changed = false;
        RebuildNow();
    }

    /// <summary>Пересобрать в фоне сейчас. Если сборка уже идёт — после неё будет ровно ещё одна (вызовы склеиваются).</summary>
    internal static void RebuildNow()
    {
        if (pins > 0 && TestSources == null) return;      // в проверке другой части снимок подменён: настоящий список его не затирает
        if (Interlocked.CompareExchange(ref building, 1, 0) != 0) { again = true; return; }
        idle.Reset();
        try
        {
            var t = new Thread(BuildLoop) { IsBackground = true, Name = "PulsePC: список программ", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        catch (Exception ex)
        {
            Log.Error("панель: поток списка программ", ex);
            Volatile.Write(ref building, 0);
            idle.Set();
        }
    }

    private static void BuildLoop()
    {
        try
        {
            do
            {
                again = false;
                try
                {
                    var next = Build(TestSources ?? RealSources());
                    if (pins == 0 || TestSources != null) { snap = next; lastBuild = DateTime.UtcNow; }
                }
                catch (Exception ex) { Log.Error("панель: список программ", ex); }
            }
            while (again);
        }
        finally
        {
            Volatile.Write(ref building, 0);
            idle.Set();
        }
        if (again) RebuildNow();     // попросили, пока поток заканчивался
    }

    internal static bool WaitIdle(int ms) => idle.Wait(ms);

    internal static void ResetForTest()
    {
        WaitIdle(10000);
        snap = new Snapshot();
        lastBuild = DateTime.MinValue;
    }

    /// <summary>Подменить снимок для проверок других частей программы; Dispose возвращает прежний. Настоящая пересборка его не затирает.</summary>
    internal static IDisposable UseForTest(IEnumerable<AppEntry> list)
    {
        WaitIdle(10000);
        var keep = snap;
        Interlocked.Increment(ref pins);
        snap = Make(list.ToList(), new Dictionary<string, AppEntry>(StringComparer.Ordinal));
        return new Restore(() => { snap = keep; Interlocked.Decrement(ref pins); });
    }

    private sealed class Restore : IDisposable
    {
        private Action undo;
        public Restore(Action undo) => this.undo = undo;
        public void Dispose() => Interlocked.Exchange(ref undo, null)?.Invoke();
    }

    private static Snapshot Make(List<AppEntry> list, Dictionary<string, AppEntry> aliases)
    {
        var byId = new Dictionary<string, AppEntry>(aliases, StringComparer.Ordinal);
        foreach (var e in list) byId[e.Id] = e;
        return new Snapshot { All = list.AsReadOnly(), Folded = list.Select(e => Fold(e.Name)).ToArray(), ById = byId, Built = true };
    }

    // ================================================================== сборка
    private sealed class Item
    {
        public string Id, Name, Group, Target = "", Args = "", Aumid = "", Icon = "";
        public bool Open;
        public readonly List<string> Aliases = new();
        public AppEntry Entry() => new(Id, Name, Group, Target, Args, Aumid) { Icon = Icon, IsOpen = Open };
    }

    /// <summary>Деинсталляторы и «Удалить …» — не программы для кнопки. Слова «сайт», help и «справка» в названии не мешают.</summary>
    private static readonly Regex JunkName = new(@"\bunins|uninstall|деинсталл|\bудал(ить|ение)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>Цель ярлыка — документ или сайт (справка, readme, лицензия, «сайт программы»): не программа.</summary>
    private static readonly Regex DocTarget = new(@"\.(txt|rtf|pdf|html?|chm|hlp|url|md|log|ini|xml|docx?|odt)$|^https?:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Junk(string name, string target)
    {
        if (string.IsNullOrWhiteSpace(name) || JunkName.IsMatch(name)) return true;
        if (string.IsNullOrEmpty(target)) return false;
        if (DocTarget.IsMatch(target)) return true;
        string file = target.Length < 400 ? Path.GetFileName(target) : "";
        return Regex.IsMatch(file, @"^unins\d*\.exe$|uninstall|uninst\.exe$", RegexOptions.IgnoreCase);
    }

    /// <summary>Путь для сравнения: без кавычек, с раскрытыми переменными, полный, в нижнем регистре. Не путь — пусто.</summary>
    private static string Norm(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(p)) return "";
        try { p = Path.GetFullPath(p); } catch { return ""; }
        return p.ToLowerInvariant();
    }

    private static Snapshot Build(Sources s)
    {
        var (list, aliases) = Collect(s);
        return Make(list, aliases);
    }

    /// <summary>
    /// Собрать список из источников; прежние номера склеенных записей остаются ссылками. Склейка осторожная: у записей
    /// «Все приложения» параметров не видно, а один exe бывает у разных кнопок (VALORANT и Riot Client, командные строки
    /// Visual Studio и cmd.exe), поэтому записи AppsFolder между собой склеиваются только по AUMID. Ярлык «Пуска» — по имени
    /// или, если у ярлыка нет параметров, по цели, когда с такой целью ровно одна запись (имена в AppsFolder бывают
    /// переведены: ярлык «Event Viewer» там — «Просмотр событий»). Реестр, окна и свои программы — по пути или имени.
    /// </summary>
    private static (List<AppEntry> List, Dictionary<string, AppEntry> Aliases) Collect(Sources s)
    {
        var items = new List<Item>();
        var keys = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);          // aumid:, name:, game:
        var paths = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase);   // путь цели → записи с ней
        Func<string, bool> exists = s.Exists ?? File.Exists;
        Item Seen(params string[] ks)
        {
            foreach (var k in ks) if (k != null && keys.TryGetValue(k, out var it)) return it;
            return null;
        }
        void Keep(Item it, params string[] ks) { foreach (var k in ks) if (k != null) keys.TryAdd(k, it); }
        void AddPath(Item it, string p)
        {
            string k = Norm(p);
            if (k.Length == 0) return;
            if (!paths.TryGetValue(k, out var l)) paths[k] = l = new List<Item>();
            if (!l.Contains(it)) l.Add(it);
        }
        Item ByPath(string p, bool unique)
        {
            string k = Norm(p);
            if (k.Length == 0 || !paths.TryGetValue(k, out var l) || l.Count == 0) return null;
            return !unique || l.Count == 1 ? l[0] : null;
        }
        string Name(string n) => "name:" + Fold(n);
        string Game(string n) => "game:" + Fold(n);
        IEnumerable<T> Read<T>(string what, Func<IEnumerable<T>> src)
        {
            try { return src?.Invoke()?.ToList() ?? new List<T>(); }
            catch (Exception ex) { Log.Error("панель: список программ — " + what, ex); return new List<T>(); }
        }

        // 1. Игры библиотеки (номер — как в прежнем списке пульта).
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in Read("игры", s.Games))
        {
            if (string.IsNullOrEmpty(g.Target) || string.IsNullOrWhiteSpace(g.Title) || !titles.Add(g.Title)) continue;
            string icon = g.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exists(g.Target) ? g.Target
                : !string.IsNullOrEmpty(g.InstallDir) ? "dir:" + g.InstallDir : "";
            var it = new Item { Id = "g:" + Hash(g.Title + "|" + g.Target), Name = g.Title, Group = "game", Target = g.Target, Args = g.Arguments ?? "", Icon = icon };
            items.Add(it);
            Keep(it, Game(g.Title));
            AddPath(it, g.Target);
        }

        // 2. «Все приложения» (shell:AppsFolder): ярлыки «Пуска» и приложения Магазина. Ярлык игры (.url) склеивается с игрой.
        foreach (var a in Read("все приложения", s.AppsFolder))
        {
            if (!SafeAumid(a.Aumid) || Junk(a.Name, a.Target) || DocTarget.IsMatch(a.Aumid)) continue;
            bool store = a.Aumid.Contains('!');
            string id = "a:" + Hash(a.Aumid);
            if (Seen("aumid:" + a.Aumid, Game(a.Name)) is { } same) { same.Aliases.Add(id); Keep(same, "aumid:" + a.Aumid); continue; }
            var it = new Item { Id = id, Name = a.Name.Trim(), Group = store ? "store" : "start", Target = a.Target ?? "", Aumid = a.Aumid, Icon = @"shell:AppsFolder\" + a.Aumid };
            items.Add(it);
            Keep(it, "aumid:" + a.Aumid, store ? null : Name(a.Name));
            AddPath(it, a.Target);
        }

        // 3. Ярлыки «Пуска» — то, чего не оказалось в «Все приложения»; номера s: остаются для старых кнопок.
        foreach (var l in Read("ярлыки «Пуска»", s.StartMenu))
        {
            string name = l.Shown;
            if (Junk(name, l.Target) || Junk(Path.GetFileNameWithoutExtension(l.Path), l.Target)) continue;
            string id = "s:" + Hash(l.Path);
            var same = Seen(Game(name), Name(name)) ?? (string.IsNullOrWhiteSpace(l.Args) ? ByPath(l.Target, unique: true) : null);
            if (same != null) { same.Aliases.Add(id); AddPath(same, l.Path); continue; }
            var it = new Item { Id = id, Name = name, Group = "start", Target = l.Path, Icon = l.Path };
            items.Add(it);
            Keep(it, Name(name));
            AddPath(it, l.Path);
            if (string.IsNullOrWhiteSpace(l.Args)) AddPath(it, l.Target);
        }

        // 4. «Установка и удаление программ»: только обычные программы (без компонентов, драйверов, антивирусов) и только с exe.
        foreach (var p in Read("установленные программы", s.Installed))
        {
            if (p.Kind is not (ProgramKind.Normal or ProgramKind.NoUninstaller)) continue;
            string exe = ExeOf(p.DisplayIcon);
            if (exe == null || Junk(p.Name, exe) || !exists(exe)) continue;
            if ((Seen(Name(p.Name), Game(p.Name)) ?? ByPath(exe, unique: false)) != null) continue;
            var it = new Item { Id = "u:" + Hash(exe), Name = p.Name.Trim(), Group = "installed", Target = exe, Icon = exe };
            items.Add(it);
            Keep(it, Name(p.Name));
            AddPath(it, exe);
        }

        // 5. Открытые сейчас окна: известные получают отметку, новые — группу «Сейчас открыто».
        foreach (var w in Read("открытые окна", s.Windows))
        {
            if (string.IsNullOrEmpty(w.Image) || Junk(w.Name, w.Image)) continue;
            bool packaged = (w.Aumid ?? "").Contains('!') && SafeAumid(w.Aumid);
            var same = (packaged ? Seen("aumid:" + w.Aumid) : null) ?? ByPath(w.Image, unique: false) ?? Seen(Name(w.Name), Game(w.Name));
            if (same != null) { same.Open = true; continue; }
            var it = new Item
            {
                Id = packaged ? "a:" + Hash(w.Aumid) : "u:" + Hash(w.Image), Name = w.Name.Trim(), Group = "open", Target = w.Image,
                Aumid = packaged ? w.Aumid : "", Icon = packaged ? @"shell:AppsFolder\" + w.Aumid : w.Image, Open = true,
            };
            items.Add(it);
            Keep(it, packaged ? "aumid:" + w.Aumid : null, Name(w.Name));
            AddPath(it, w.Image);
        }

        // 6. Свои программы, выбранные на ПК: склеиваются только с единственной записью того же файла.
        foreach (var path in LoadCustom())
        {
            if (!exists(path)) continue;
            string id = "c:" + Hash(path);
            if (ByPath(path, unique: true) is { } same) { same.Aliases.Add(id); continue; }
            var it = new Item { Id = id, Name = CustomName(path), Group = "custom", Target = path, Icon = path };
            items.Add(it);
            AddPath(it, path);
        }

        var list = new List<AppEntry>();
        var aliases = new Dictionary<string, AppEntry>(StringComparer.Ordinal);
        foreach (var it in items.OrderBy(i => i.Group == "game" ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var e = it.Entry();
            list.Add(e);
            foreach (var a in it.Aliases) aliases.TryAdd(a, e);
        }
        return (list, aliases);
    }

    /// <summary>
    /// AUMID попадает в командную строку Проводника («shell:AppsFolder\AUMID» в кавычках): кавычка или управляющий знак
    /// добавили бы ему свои параметры. Такие и слишком длинные (больше 512 знаков) не берутся.
    /// </summary>
    internal static bool SafeAumid(string aumid) =>
        !string.IsNullOrWhiteSpace(aumid) && aumid.Length <= 512 && !aumid.Contains('"') && !aumid.Any(char.IsControl);

    /// <summary>exe из DisplayIcon («"C:\…\app.exe",0»); не exe — null.</summary>
    private static string ExeOf(string displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon)) return null;
        string s = displayIcon.Trim();
        if (s.StartsWith('"')) { int end = s.IndexOf('"', 1); s = end > 0 ? s[1..end] : s.Trim('"'); }
        else { int comma = s.LastIndexOf(','); if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out _)) s = s[..comma]; }
        s = Environment.ExpandEnvironmentVariables(s.Trim());
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(s) ? s : null;
    }

    // ================================================================== запуск
    /// <summary>
    /// Запустить с правами пользователя: игра — как из библиотеки, приложение с AUMID — shell:AppsFolder\AUMID,
    /// остальное — сам файл или ярлык. Всё через Проводник (GameLibrary.OpenAsUser), не от администратора.
    /// </summary>
    public static void Launch(AppEntry a)
    {
        ArgumentNullException.ThrowIfNull(a);
        if (!string.IsNullOrEmpty(a.Aumid) && !SafeAumid(a.Aumid)) throw new InvalidOperationException("недопустимый AUMID");
        if ((a.Target ?? "").Contains('"')) throw new InvalidOperationException("недопустимая цель");
        if (a.Group == "game") GameLibrary.Launch(new GameEntry { Title = a.Name, Target = a.Target, Arguments = a.Args ?? "" });
        else if (!string.IsNullOrEmpty(a.Aumid)) GameLibrary.OpenAsUser(@"shell:AppsFolder\" + a.Aumid);
        else if (!string.IsNullOrEmpty(a.Args)) GameLibrary.Launch(new GameEntry { Title = a.Name, Target = a.Target, Arguments = a.Args });
        else GameLibrary.OpenAsUser(a.Target);
    }

    // ================================================================== свои программы
    private static string CustomPath => TestFolder != null ? Path.Combine(TestFolder, "panel-apps.json") : SecureStore.PathOf("panel-apps.json");

    private static List<string> LoadCustom()
    {
        lock (CustomGate)
        {
            try { return File.Exists(CustomPath) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(CustomPath)) ?? new() : new(); }
            catch (Exception ex) { Log.Error("панель: свои программы", ex); return new(); }
        }
    }

    private static string CustomName(string path)
    {
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try { if (FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 and <= 40 } d && !string.IsNullOrWhiteSpace(d)) return d.Trim(); } catch { }
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>
    /// Добавить программу, выбранную человеком на ПК (с телефона путь не принимается): только .exe или .lnk, файл должен быть.
    /// Возвращает номер (c: + хеш пути) или null. Список хранится в защищённой папке; программа сразу видна в снимке.
    /// </summary>
    public static string AddCustom(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full;
        try { full = Path.GetFullPath(path.Trim().Trim('"')); } catch { return null; }
        if (!(full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) || !File.Exists(full)) return null;
        string id = "c:" + Hash(full);
        lock (CustomGate)
        {
            var list = LoadCustom();
            if (!list.Contains(full, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(full);
                try { AtomicFile.WriteAllText(CustomPath, JsonSerializer.Serialize(list)); }
                catch (Exception ex) { Log.Error("панель: сохранение своих программ", ex); return null; }
            }
        }
        // Сразу в снимок, не дожидаясь пересборки.
        var s = snap;
        if (!s.ById.ContainsKey(id))
        {
            var e = new AppEntry(id, CustomName(full), "custom", full, "", "") { Icon = full };
            var all = s.All.Append(e).OrderBy(x => x.Group == "game" ? 0 : 1).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var aliases = s.ById.Where(kv => kv.Key != kv.Value.Id).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            snap = Make(all, aliases);
        }
        // Идущая сборка могла прочитать список до записи и затёрла бы снимок без новой программы — после неё будет ещё одна.
        if (Busy) RebuildNow();
        return id;
    }

    // ================================================================== значки
    /// <summary>
    /// Откуда брать значок кнопки: файл или элемент оболочки. У игр без exe главный файл ищется в папке при первом запросе
    /// и запоминается; во время игры папки не обходятся (значок появится после неё).
    /// </summary>
    public static string IconSource(string id)
    {
        var e = Find(id);
        if (e == null || string.IsNullOrEmpty(e.Icon)) return null;
        if (!e.Icon.StartsWith("dir:", StringComparison.Ordinal)) return e.Icon;
        string dir = e.Icon[4..];
        if (gameExe.TryGetValue(dir, out var hit)) return hit;
        if (InGame()) return null;
        string exe = null;
        try { exe = Directory.Exists(dir) ? GameFinder.MainExe(dir) : null; } catch { }
        gameExe[dir] = exe;
        return exe;
    }

    private static bool InGame()
    {
        try { return InGameSource != null ? InGameSource() : Remote.Host?.GameFeed?.Invoke() != null; } catch { return false; }
    }

    // ================================================================== настоящие источники
    private static Sources RealSources() => new()
    {
        AppsFolder = ShellApps,
        StartMenu = StartLinks,
        Games = GameLibrary.Load,
        Installed = ProgramsList.Load,
        // Во время игры процессы не перебираются: окно игры не открывается даже с минимальными правами.
        Windows = () => InGame() ? Array.Empty<OpenWindow>() : OpenWindows(),
        Exists = File.Exists,
    };

    private static string[] StartRoots() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
    };

    /// <summary>Ярлыки «Пуска» с целью и параметрами. Нужен поток STA (WScript.Shell).</summary>
    internal static IEnumerable<StartLink> StartLinks()
    {
        // В меню «Пуск» есть служебные ссылки старых имён («Программы», «Главное меню») с запретом на чтение: они пропускаются.
        var walk = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6, AttributesToSkip = FileAttributes.ReparsePoint };
        dynamic shell = null;
        try { shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); } catch { }
        var list = new List<StartLink>();
        try
        {
            foreach (var root in StartRoots().Where(Directory.Exists))
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(root, "*.lnk", walk).Take(1500))
                    {
                        string target = "", args = "";
                        if (shell != null)
                        {
                            object sc = null;
                            try { sc = shell.CreateShortcut(f); dynamic d = sc; target = (string)d.TargetPath ?? ""; args = (string)d.Arguments ?? ""; }
                            catch { }
                            finally { if (sc != null) try { Marshal.FinalReleaseComObject(sc); } catch { } }
                        }
                        list.Add(new StartLink(f, target, args, ShownName(f)));
                    }
                }
                catch (Exception ex) { Log.Error("панель: меню «Пуск»", ex); }
            }
        }
        finally { if (shell != null) try { Marshal.FinalReleaseComObject(shell); } catch { } }
        return list;
    }

    /// <summary>Имя файла, как его показывает Проводник (перевод из desktop.ini у ярлыков Windows); не прочиталось — null.</summary>
    private static string ShownName(string file)
    {
        var info = new FileInfoW();
        try { return SHGetFileInfo(file, 0, ref info, (uint)Marshal.SizeOf<FileInfoW>(), 0x200) != IntPtr.Zero && info.DisplayName is { Length: > 0 } n ? n : null; }   // SHGFI_DISPLAYNAME
        catch { return null; }
    }

    /// <summary>
    /// «Все приложения» из оболочки: shell:AppsFolder → BHID_EnumItems → IEnumShellItems. Имя — SIGDN_NORMALDISPLAY,
    /// AUMID — PKEY_AppUserModel_ID (иначе имя разбора), путь — PKEY_Link_TargetParsingPath или из AUMID вида {папка}\путь.
    /// </summary>
    internal static IEnumerable<ShellApp> ShellApps()
    {
        var list = new List<ShellApp>();
        var iidItem = typeof(IShellItem2).GUID;
        if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iidItem, out IntPtr folderPtr) != 0 || folderPtr == IntPtr.Zero) return list;
        IntPtr enumPtr = IntPtr.Zero;
        IShellItem2 folder = null;
        IEnumShellItems en = null;
        try
        {
            folder = (IShellItem2)Marshal.GetObjectForIUnknown(folderPtr);
            var bhid = BhidEnumItems;
            var iidEnum = typeof(IEnumShellItems).GUID;
            if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out enumPtr) != 0 || enumPtr == IntPtr.Zero) return list;
            en = (IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);
            for (int guard = 0; guard < 5000; guard++)
            {
                if (en.Next(1, out IntPtr itemPtr, out uint got) != 0 || got == 0 || itemPtr == IntPtr.Zero) break;
                IShellItem2 item = null;
                try
                {
                    item = (IShellItem2)Marshal.GetObjectForIUnknown(itemPtr);
                    string name = Name(item, 0);                                 // SIGDN_NORMALDISPLAY
                    var kId = PkeyAumid;
                    string aumid = Str(item, ref kId) ?? Name(item, 0x80018001);  // SIGDN_PARENTRELATIVEPARSING
                    var kTarget = PkeyLinkTarget;
                    string target = Str(item, ref kTarget) ?? FromAumid(aumid) ?? "";
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(aumid)) list.Add(new ShellApp(name, aumid, target));
                }
                catch { }
                finally
                {
                    if (item != null) try { Marshal.ReleaseComObject(item); } catch { }
                    Marshal.Release(itemPtr);
                }
            }
        }
        finally
        {
            if (en != null) try { Marshal.ReleaseComObject(en); } catch { }
            if (folder != null) try { Marshal.ReleaseComObject(folder); } catch { }
            if (enumPtr != IntPtr.Zero) Marshal.Release(enumPtr);
            Marshal.Release(folderPtr);
        }
        return list;
    }

    private static string Name(IShellItem2 item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }

    private static string Str(IShellItem2 item, ref PropertyKey key)
    {
        if (item.GetString(ref key, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p) is { Length: > 0 } s ? s : null; } finally { Marshal.FreeCoTaskMem(p); }
    }

    /// <summary>У обычных программ AUMID бывает путём: «{GUID известной папки}\относительный\путь.exe» или полным путём.</summary>
    private static string FromAumid(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return null;
        if (Path.IsPathFullyQualified(aumid)) return aumid;
        var m = Regex.Match(aumid, @"^\{([0-9A-Fa-f-]{36})\}\\(.+)$");
        if (!m.Success || !Guid.TryParse(m.Groups[1].Value, out var g)) return null;
        if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out IntPtr p) != 0) { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); return null; }
        try { return Path.Combine(Marshal.PtrToStringUni(p) ?? "", m.Groups[2].Value); } finally { Marshal.FreeCoTaskMem(p); }
    }

    /// <summary>Видимые окна верхнего уровня без владельца, не инструментальные, с заголовком → exe и AUMID процесса.</summary>
    private static IEnumerable<OpenWindow> OpenWindows()
    {
        var pids = new HashSet<int>();
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;                  // GW_OWNER
                if (((long)GetWindowLongPtr(h, -20) & 0x80) != 0) return true;                           // WS_EX_TOOLWINDOW
                if (GetWindowTextLength(h) == 0) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != 0) pids.Add((int)pid);
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        pids.Remove(Environment.ProcessId);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var list = new List<OpenWindow>();
        foreach (int pid in pids)
        {
            var (image, aumid) = ProcessInfo.ImageAndAumid(pid);
            if (string.IsNullOrEmpty(image)) continue;
            bool packaged = (aumid ?? "").Contains('!');
            if (!packaged && image.StartsWith(win, StringComparison.OrdinalIgnoreCase)) continue;     // Проводник, рамки приложений и прочее системное
            list.Add(new OpenWindow(image, packaged ? aumid : "", CustomName(image)));
        }
        return list;
    }

    // ------------------------------------------------------------------ COM и Win32
    private static readonly Guid BhidEnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly PropertyKey PkeyAumid = new() { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 };
    private static readonly PropertyKey PkeyLinkTarget = new() { Fmtid = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), Pid = 2 };

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Fmtid; public uint Pid; }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        // IShellItem
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IntPtr ppsi);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attribs);
        [PreserveSig] int Compare(IntPtr psi, uint hint, out int order);
        // IShellItem2
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, IntPtr punk, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr keys, uint count, int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(ref PropertyKey keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Update(IntPtr pbc);
        [PreserveSig] int GetProperty(ref PropertyKey key, IntPtr pv);
        [PreserveSig] int GetCLSID(ref PropertyKey key, out Guid clsid);
        [PreserveSig] int GetFileTime(ref PropertyKey key, out long ft);
        [PreserveSig] int GetInt32(ref PropertyKey key, out int i);
        [PreserveSig] int GetString(ref PropertyKey key, out IntPtr psz);
        [PreserveSig] int GetUInt32(ref PropertyKey key, out uint u);
        [PreserveSig] int GetUInt64(ref PropertyKey key, out ulong u);
        [PreserveSig] int GetBool(ref PropertyKey key, out int b);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, out IntPtr item, out uint fetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IntPtr e);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IntPtr item);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoW
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoW info, uint size, uint flags);
    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    // ================================================================== самопроверка
    /// <summary>
    /// Источники подменяются (TestSources), настоящий компьютер не читается, ничего не запускается (DryRun).
    /// В конце — справочные строки о настоящих «Все приложения» и «Пуске»: на результат не влияют.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        var info = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string Names(IEnumerable<AppEntry> l) => string.Join(", ", l.Select(e => e.Name + "/" + e.Group));
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-apps-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepSources = TestSources;
        string keepFolder = TestFolder;
        var keepActions = RemoteActions.DryRun;
        var pin = UseForTest(Array.Empty<AppEntry>());     // запомнить настоящий снимок; вернётся в конце
        var gate = new ManualResetEventSlim(true);
        var entered = new ManualResetEventSlim(false);
        try
        {
            TestFolder = dir;
            const string calc = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
            const string discordLnk = @"C:\Test\Start\Discord.lnk", discordExe = @"C:\Test\Discord\Update.exe", pubg = "steam://rungameid/578080";
            int shellCalls = 0;
            var shell = new List<ShellApp>
            {
                new("Калькулятор", calc, ""),
                new("Discord", "com.squirrel.Discord.Discord", discordExe),
                new("Uninstall Foo", @"{6D809377-6AF0-444B-8957-A3773F02200E}\Foo\unins000.exe", @"C:\Test\Foo\unins000.exe"),
                new("Помощник сайта", "Helper.Site", @"C:\Test\Helper\help.exe"),
                new("Ёлка", "Elka.App", @"C:\Test\Elka\elka.exe"),
                new("Справка Foo", "Foo.Help", @"C:\Test\Foo\foo.chm"),
                // Один exe, разные параметры (у AppsFolder их не видно): VALORANT и Riot Client — разные кнопки.
                new("Riot Client", "Riot.Client", @"C:\Test\Riot\RiotClientServices.exe"),
                new("VALORANT", "Riot.Valorant", @"C:\Test\Riot\RiotClientServices.exe"),
                // AUMID уходит в командную строку Проводника: с кавычкой, управляющим знаком или слишком длинный — не берётся.
                new("Злой кавычка", "Evil.App\" /select,C:\\Windows", ""),
                new("Злой знак", "Evil\u0001App", ""),
                new("Злой длинный", new string('a', 600) + "!App", ""),
                new("Просмотр событий", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\eventvwr.msc", @"C:\Windows\system32\eventvwr.msc"),
            };
            var links = new List<StartLink>
            {
                new(discordLnk, discordExe, "--processStart Discord.exe"),
                new(@"C:\Test\Start\Uninstall Bar.lnk", @"C:\Test\Bar\uninstall.exe", ""),
                new(@"C:\Test\Start\Блокнот++.lnk", @"C:\Test\Np\np.exe", ""),
                new(@"C:\Test\Start\Командная строка разработчика.lnk", @"C:\Test\Riot\RiotClientServices.exe", "--dev"),
                // Ярлык Windows: файл «Event Viewer.lnk», показывается переводом — склеивается с записью AppsFolder по показанному имени.
                new(@"C:\Test\Start\Event Viewer.lnk", @"C:\Windows\system32\mmc.exe", "eventvwr.msc", "Просмотр событий"),
            };
            var games = new List<GameEntry> { new() { Title = "PUBG", Target = pubg } };
            var installed = new List<InstalledProgram>
            {
                new() { Name = "Старый редактор", DisplayIcon = @"""C:\Test\Old\old.exe"",0", Kind = ProgramKind.Normal },
                new() { Name = "Драйвер звука", DisplayIcon = @"C:\Test\Drv\drv.exe", Kind = ProgramKind.Driver },
                new() { Name = "Discord Inc", DisplayIcon = discordExe + ",0", Kind = ProgramKind.Normal },
            };
            var windows = new List<OpenWindow> { new(@"C:\Test\Elka\elka.exe", "", "Ёлка"), new(@"C:\Test\Notes\notes.exe", "", "Заметки") };
            TestSources = new Sources
            {
                AppsFolder = () => { Interlocked.Increment(ref shellCalls); entered.Set(); gate.Wait(10000); return shell.ToList(); },
                StartMenu = () => links.ToList(),
                Games = () => games,
                Installed = () => installed,
                Windows = () => windows.ToList(),
                Exists = p => p.StartsWith(@"C:\Test\", StringComparison.OrdinalIgnoreCase) || File.Exists(p),
            };

            ResetForTest();
            bool empty = All().Count == 0 && Find("a:" + Hash(calc)) == null && Search("", "", 0).Total == 0 && !Ready;
            Check("до первой сборки список пуст, и запрос его не собирает", empty && !Busy && shellCalls == 0, $"calls {shellCalls}, busy {Busy}");

            RebuildNow();
            Check("сборка в фоне заканчивается", WaitIdle(10000) && Ready);
            var all = All();
            Check("приложение Магазина попадает в список", all.Any(e => e.Group == "store" && e.Aumid == calc && e.Id == "a:" + Hash(calc)), Names(all));
            Check("дубли склеиваются: ярлык «Пуска» и AppsFolder одной программы", all.Count(e => e.Name.StartsWith("Discord")) == 1, Names(all));
            Check("разные ярлыки одного exe (разные параметры) не склеиваются",
                all.Any(e => e.Name == "Riot Client") && all.Any(e => e.Name == "VALORANT") && all.Any(e => e.Name == "Командная строка разработчика"), Names(all));
            Check("фильтр не вырезает программы со словом «сайт» или help в названии, но вырезает деинсталляторы",
                all.Any(e => e.Name == "Помощник сайта") && !all.Any(e => e.Name.Contains("Uninstall")) && !all.Any(e => e.Name == "Справка Foo"), Names(all));
            var s1 = Search("елка", "", 0);
            var s2 = Search("ЁЛКА", "", 0);
            Check("поиск без учёта регистра и ё", s1.Items.Any(e => e.Name == "Ёлка") && s1.Total == 1 && s2.Total == 1, $"{s1.Total}/{s2.Total}");
            Check("старые номера s:/g: находят ту же программу",
                Find("s:" + Hash(discordLnk))?.Name == "Discord" && Find("g:" + Hash("PUBG|" + pubg))?.Group == "game"
                && Find("s:" + Hash(@"C:\Test\Start\Блокнот++.lnk"))?.Group == "start");
            Check("ярлык Windows с переведённым именем склеивается с записью AppsFolder",
                all.Count(e => e.Name == "Просмотр событий") == 1 && !all.Any(e => e.Name == "Event Viewer")
                && Find("s:" + Hash(@"C:\Test\Start\Event Viewer.lnk"))?.Name == "Просмотр событий", Names(all));
            var old = all.FirstOrDefault(e => e.Name == "Старый редактор");
            Check("реестр: программа без ярлыка есть, драйвер и повтор — нет",
                old?.Group == "installed" && old.Id == "u:" + Hash(@"C:\Test\Old\old.exe") && old.Target == @"C:\Test\Old\old.exe"
                && !all.Any(e => e.Name is "Драйвер звука" or "Discord Inc"), Names(all));
            Check("открытые окна: своя группа и отметка у уже известных",
                all.Any(e => e.Group == "open" && e.Name == "Заметки") && all.Single(e => e.Name == "Ёлка").IsOpen && Search("", "open", 0).Total == 2,
                Names(all));
            Check("игры — первыми, группа games", all[0].Group == "game" && Search("", "games", 0).Total == 1 && Search("", "apps", 0).Total == all.Count - 1);
            var page = Search("", "", 1, 2);
            Check("постранично: skip и take", page.Items.Count == 2 && page.Total == all.Count && page.Items[0].Id == all[1].Id);

            // Запуск: всё — через проводник с правами пользователя, ничего не запускается по-настоящему.
            var launched = new List<string>();
            GameLibrary.DryRun = launched;
            try
            {
                Launch(Find("a:" + Hash(calc)));
                Launch(old);
                Launch(Find("s:" + Hash(@"C:\Test\Start\Блокнот++.lnk")));
                Launch(Find("g:" + Hash("PUBG|" + pubg)));
            }
            finally { GameLibrary.DryRun = null; }
            Check("запуск программы — через проводник, не напрямую",
                launched.SequenceEqual(new[] { @"explorer shell:AppsFolder\" + calc, @"explorer C:\Test\Old\old.exe", @"explorer C:\Test\Start\Блокнот++.lnk", "explorer " + pubg }),
                string.Join(" | ", launched));

            RemoteActions.DryRun = new List<string>();
            var dev = new RemoteDevice { Id = "t", Name = "Проверка" };
            RemoteActions.Run(new RemoteButton { Id = "u1", Label = "Сайт", Do = new RemoteDo { Kind = "url", Url = "https://example.com/a b" } }, dev, false);
            RemoteActions.Run(new RemoteButton { Id = "a1", Label = "Калькулятор", Do = new RemoteDo { Kind = "app", App = "a:" + Hash(calc) } }, dev, false);
            Check("сайт с кнопки — через проводник", RemoteActions.DryRun.Contains("explorer https://example.com/a%20b"), string.Join(" | ", RemoteActions.DryRun));
            Check("программа с кнопки — через проводник", RemoteActions.DryRun.Contains(@"explorer shell:AppsFolder\" + calc), string.Join(" | ", RemoteActions.DryRun));
            RemoteActions.DryRun = keepActions;

            Check("Remote.Apps — обёртка над каталогом", Remote.Apps().Count == all.Count && Remote.Apps().Single(a => a.Game).Id == "g:" + Hash("PUBG|" + pubg));
            Check("раскладки узнают программы по каталогу, старые номера тоже",
                PanelLayouts.AppExists("s:" + Hash(discordLnk)) && PanelLayouts.AppExists("a:" + Hash(calc)) && !PanelLayouts.AppExists("s:000000000000"));

            // Пересборка: пока она идёт, Find и All отдают прежний снимок; одновременные вызовы склеиваются в одну.
            gate.Reset(); entered.Reset();
            shell.Add(new ShellApp("Новая программа", "New.App", @"C:\Test\New\new.exe"));
            int before = shellCalls;
            RebuildNow();
            bool inside = entered.Wait(5000);
            bool same = Find("a:" + Hash(calc)) != null && All().Count == all.Count && !All().Any(e => e.Name == "Новая программа") && Busy;
            RebuildNow(); RebuildNow(); RebuildNow();
            gate.Set();
            bool done = WaitIdle(10000);
            Check("Find во время пересборки отдаёт прежний снимок", inside && same && done && All().Any(e => e.Name == "Новая программа"), $"{inside} {same} {done}");
            Check("одновременные пересборки склеиваются", shellCalls - before == 2, $"сборок: {shellCalls - before}");
            Check("AUMID с кавычкой, управляющим знаком или длиннее 512 знаков не попадает в список", !All().Any(e => e.Name.StartsWith("Злой")), Names(All()));

            // Во время игры запрос с телефона не начинает сборку, а откладывает её (раз в минуту проверяется, кончилась ли игра).
            var keepGame = InGameSource;
            try
            {
                InGameSource = () => true;
                lastBuild = DateTime.MinValue;          // список «устарел»: без игры Rebuild собрал бы сразу
                int g0 = shellCalls;
                Rebuild();
                bool deferred = !Busy && WaitIdle(1000) && shellCalls == g0 && Pending;
                Check("во время игры Rebuild не собирает список сейчас, а откладывает", deferred, $"busy {Busy}, сборок {shellCalls - g0}, отложено {Pending}");

                // «Пуск» изменился: пауза, но не раньше чем через 60 с после прошлой сборки.
                InGameSource = () => false;
                CancelPending();
                WatchPause = 50;
                RebuildNow(); WaitIdle(10000);
                int w0 = shellCalls;
                StartMenuChanged();
                Thread.Sleep(500); WaitIdle(10000);
                bool held = shellCalls == w0 && Pending;
                MinWatchGap = TimeSpan.Zero;
                StartMenuChanged();
                Thread.Sleep(500); WaitIdle(10000);
                Check("пересборка по изменению «Пуска» — не раньше 60 с после прошлой", held && shellCalls == w0 + 1, $"держит {held}, сборок {shellCalls - w0}");

                Start();
                bool watching = Watching;
                Stop();
                Check("Stop снимает наблюдение за «Пуском» и таймер, Start включает снова", watching && !Watching && !Pending);
            }
            finally { InGameSource = keepGame; WatchPause = 8000; MinWatchGap = TimeSpan.FromSeconds(60); CancelPending(); WaitIdle(10000); }

            // Своя программа: только .exe и .lnk, файл должен быть.
            string exe = Path.Combine(dir, "Моя программа.exe");
            File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A });
            string txt = Path.Combine(dir, "x.txt");
            File.WriteAllText(txt, "x");
            string cid = AddCustom(exe);
            Check("своя программа: только .exe/.lnk и только существующий файл",
                cid == "c:" + Hash(exe) && Find(cid)?.Group == "custom" && Find(cid).Name == "Моя программа"
                && AddCustom(txt) == null && AddCustom(Path.Combine(dir, "nope.exe")) == null && AddCustom(null) == null, cid ?? "null");
            RebuildNow();
            WaitIdle(10000);
            Check("своя программа сохраняется и после пересборки", cid != null && Find(cid) != null && File.Exists(Path.Combine(dir, "panel-apps.json")));

            using (UseForTest(new[] { new AppEntry("g:1", "Игра", "game", "x", "", "") }))
                Check("подмена снимка для проверок других частей", All().Count == 1 && Find("g:1") != null && Ready);
            Check("подмена снимка снимается", Find("g:1") == null && Find(cid) != null);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            gate.Set();
            WaitIdle(10000);
            TestSources = keepSources; TestFolder = keepFolder; RemoteActions.DryRun = keepActions; GameLibrary.DryRun = null;
            pin?.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }

        // Справка о настоящем компьютере: только чтение списков, на результат не влияет.
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var real = ShellApps().ToList();
            long shellMs = sw.ElapsedMilliseconds;
            sw.Restart();
            var lnk = StartLinks().ToList();
            info.Add($"  справка: «Все приложения» — {real.Count} (из них Магазина {real.Count(a => a.Aumid.Contains('!'))}, с путём {real.Count(a => a.Target != "")}) за {shellMs} мс; " +
                     $"ярлыков «Пуска» — {lnk.Count}, с целью {lnk.Count(l => l.Target != "")} за {sw.ElapsedMilliseconds} мс");
            // Склейка на настоящих списках, без игр (их загрузка может начать фоновый поиск по дискам) и без перебора процессов.
            var merged = Collect(new Sources { AppsFolder = () => real, StartMenu = () => lnk, Installed = ProgramsList.Load, Exists = File.Exists }).List;
            info.Add("  справка: после склейки — " + merged.Count + ": " + string.Join(", ", merged.GroupBy(e => e.Group).Select(g => g.Key + " " + g.Count())));
            // Значок приложения Магазина из потока MTA (как запрос сервера): рисует поток STA значков.
            if (real.FirstOrDefault(a => a.Aumid.Contains('!')) is { } st)
            {
                var png = Task.Run(() => RemoteIcons.Png(@"shell:AppsFolder\" + st.Aumid)).Result;
                info.Add($"  справка: значок «{st.Name}» через поток STA — {(png is { Length: > 200 } && png[0] == 0x89 ? png.Length + " байт PNG" : "нет")}");
            }
        }
        catch (Exception ex) { info.Add("  справка: не прочиталось — " + ex.Message); }

        string head = fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
        return head + Environment.NewLine + string.Join(Environment.NewLine, info);
    }
}
