using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Что делает кнопка пульта. Виды и имена — только из списков Remote (проверяются на компьютере).</summary>
public sealed class RemoteDo
{
    /// <summary>pulse, app, keys, url, sound, pc, macro, folder.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Имя действия внутри вида: overlay, mic, lock, timer…</summary>
    public string Name { get; set; } = "";
    /// <summary>Программа или игра — номер из списка компьютера (Remote.Apps), не путь.</summary>
    public string App { get; set; } = "";
    public List<string> Keys { get; set; } = new();
    public string Url { get; set; } = "";
    /// <summary>Громкость программы, 0–100.</summary>
    public int Level { get; set; }
    /// <summary>Таймер выключения, минуты.</summary>
    public int Minutes { get; set; }
    /// <summary>Папка — номер страницы.</summary>
    public string Page { get; set; } = "";
    /// <summary>Сцена OBS для kind = obs, name = scene.</summary>
    public string Scene { get; set; } = "";
    public List<RemoteDo> Steps { get; set; } = new();
}

public sealed class RemoteButton
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>ink, blue, teal, ochre, red.</summary>
    public string Color { get; set; } = "ink";
    public string Icon { get; set; } = "";
    public RemoteDo Do { get; set; } = new();
    /// <summary>Живая кнопка: fps, gpu, cpu, gputemp, battery:&lt;название&gt; (пусто — обычная).</summary>
    public string Live { get; set; } = "";
}

public sealed class RemotePage
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Игра, при которой пульт сам открывает эту страницу (пусто — обычная).</summary>
    public string Game { get; set; } = "";
    /// <summary>Страница-папка: в нижнем ряду вкладок её нет, открывается кнопкой.</summary>
    public bool Folder { get; set; }
    /// <summary>Профиль пульта: game, stream, work («Игра / Стрим / Работа»). У старых досок его нет — «Игра».</summary>
    public string Profile { get; set; } = "game";
    public List<RemoteButton> Buttons { get; set; } = new();
}

public sealed class RemoteBoard
{
    public int V { get; set; } = 2;
    public List<RemotePage> Pages { get; set; } = new();
}

/// <summary>Телефон, которому разрешено управление. Хранится только отпечаток ключа.</summary>
public sealed class RemoteDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>browser или android.</summary>
    public string Kind { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime Added { get; set; }
    public DateTime LastSeen { get; set; }
    /// <summary>Права телефона на панель (PanelRight как число). Нет в файле (null) — телефон подключён до обновления: PanelRights.Migrated.</summary>
    public int? Rights { get; set; }
    /// <summary>
    /// Ключ телефона мог пройти по сети без шифрования (выдан или предъявлен по http не с этого компьютера): опасные права
    /// (PanelRights.SecureOnly) не действуют, пока ключ не заменён по защищённому каналу. null — не видели (телефон до обновления).
    /// </summary>
    public bool? Exposed { get; set; }
    /// <summary>Ключ выдан или заменён только по защищённому каналу (кабель, TLS): по http из сети он больше не принимается.</summary>
    public bool Secured { get; set; }
}

/// <summary>
/// Пульт с телефона: подключение телефонов, кнопки и их проверка, ответы серверу «Панели на телефоне» (PhoneServer).
/// Устройство и правила — «Оптимизация/Пульт — устройство.md». Главное:
///  • управление выключено по умолчанию (remote.enabled); панель показаний работает как раньше;
///  • телефон получает свой ключ только после «Разрешить» на компьютере; на компьютере — только SHA-256 ключа;
///  • кнопки сохраняются на компьютере и проверяются здесь: виды действий — из списка, программа — номер из списка
///    компьютера (путь с телефона не принимается), сайт — http/https, клавиши — из списка, без ввода текста.
/// </summary>
public static class Remote
{
    public const string KEnabled = "remote.enabled";
    private const string DevicesName = "remote-devices.json";
    private const int MaxDevices = 8, MaxPending = 4, MaxPages = 12, MaxButtons = 24, MaxSteps = 8;
    private static readonly TimeSpan PairLife = TimeSpan.FromMinutes(2);
    private static PanelHost host;
    private static readonly object Gate = new();

    public static event Action Changed;
    /// <summary>Переключить запись FPS (подключает окно программы: тот же путь, что у меню у часов).</summary>
    public static Action<bool> SetRecordFps;

    /// <summary>Окно программы на экране (задаёт MainWindow): тогда запрос виден в нём и в окне «Разрешить», уведомление не нужно.</summary>
    public static Func<bool> WindowShown;

    public static void Init(PanelHost h) { host ??= h; Obs.Init(h); }
    internal static PanelHost Host => host;

    public static bool Enabled => host?.Settings.GetBool(KEnabled) == true || testOn;
    internal static bool testOn;

    /// <summary>Для проверки: включить или выключить управление без настроек (как SetEnabled, но без host), с событием Changed.</summary>
    internal static void TestEnable(bool on) { testOn = on; Changed?.Invoke(); }

    public static void SetEnabled(bool on)
    {
        if (host == null) return;
        host.Settings.Set(KEnabled, on ? "1" : "0");
        host.Settings.Save();
        lock (Gate) if (!on) pending.Clear();
        Log.Info("пульт: управление с телефона " + (on ? "включено" : "выключено"));
        Changed?.Invoke();
    }

    // ================================================================== телефоны
    internal static string TestFolder;
    private static string DevicesPath => TestFolder != null ? Path.Combine(TestFolder, DevicesName) : SecureStore.PathOf(DevicesName);
    private static List<RemoteDevice> devices;

    public static List<RemoteDevice> Devices()
    {
        lock (Gate)
        {
            devices ??= AtomicFile.Read(DevicesPath, t => JsonSerializer.Deserialize<List<RemoteDevice>>(t)) ?? new List<RemoteDevice>();
            return devices.Select(d => new RemoteDevice { Id = d.Id, Name = d.Name, Kind = d.Kind, Added = d.Added, LastSeen = d.LastSeen, Rights = d.Rights, Exposed = d.Exposed, Secured = d.Secured }).ToList();
        }
    }

    /// <summary>
    /// Изменить права телефона по маске: биты mask берутся из value, остальные остаются как в списке (чтение и запись — под одним
    /// замком, поэтому две правки подряд — переключатель в разделе и «Стоп» тачпада — не затирают друг друга). Новые опасные права
    /// телефону с засвеченным ключом не включаются: PanelRights.GrantRefusal проверяется под тем же замком по текущей записи.
    /// null — записано (или менять нечего); иначе причина отказа, "" — такого телефона нет.
    /// </summary>
    internal static string ChangeRights(string id, PanelRight mask, PanelRight value)
    {
        bool changed;
        lock (Gate)
        {
            Devices();
            var d = devices.FirstOrDefault(x => x.Id == id);
            if (d == null) return "";
            var now = PanelRights.Of(d);
            var next = (now & ~mask) | (value & mask);
            if (PanelRights.GrantRefusal(d, next) is string why) return why;
            changed = next != now || d.Rights == null;
            if (changed) { d.Rights = (int)next; SaveDevices(); }
        }
        if (changed) Changed?.Invoke();
        return null;
    }

    /// <summary>Записать права телефона целиком, без проверок (проверки и проба). false — такого телефона нет. В программе — ChangeRights.</summary>
    internal static bool SetRights(string id, int rights)
    {
        lock (Gate)
        {
            Devices();
            var d = devices.FirstOrDefault(x => x.Id == id);
            if (d == null) return false;
            d.Rights = rights;
            SaveDevices();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Ключ телефона предъявлен по сети без шифрования: опасные права — только после замены ключа по защищённому каналу.</summary>
    internal static void MarkExposed(string id)
    {
        bool changed = false;
        lock (Gate)
        {
            Devices();
            var d = devices.FirstOrDefault(x => x.Id == id);
            if (d != null && d.Exposed != true) { d.Exposed = true; SaveDevices(); changed = true; }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>
    /// Первый вход по защищённому каналу (кабель, TLS): новый ключ телефона, прежний сразу перестаёт подходить. Флаг «по сети без
    /// шифрования» снимается, телефон становится Secured: его ключ больше не принимается по http из сети. Новый ключ отдаётся
    /// только по этому защищённому соединению (PanelSocket: сообщение {t:"token"}).
    /// presented — ключ, с которым телефон вошёл: замена только если он всё ещё действует (сравнение под замком — два входа
    /// с одним ключом не получат два новых). overNetwork — вход по TLS из сети: если ключ мог быть подсмотрен (Exposed не false),
    /// опасные права снимаются — их включают на ПК заново; по кабелю (этот компьютер) права остаются. null — не заменён.
    /// </summary>
    internal static string Rotate(string id, string presented, bool overNetwork)
    {
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        byte[] was = Encoding.ASCII.GetBytes(Hash(presented));
        lock (Gate)
        {
            Devices();
            var d = devices.FirstOrDefault(x => x.Id == id);
            if (d == null || d.Secured || !CryptographicOperations.FixedTimeEquals(was, Encoding.ASCII.GetBytes(d.TokenHash ?? ""))) return null;
            if (overNetwork && d.Exposed != false && d.Rights is int r) d.Rights = r & ~(int)PanelRights.SecureOnly;
            d.TokenHash = Hash(token); d.Exposed = false; d.Secured = true;
            SaveDevices();
        }
        Log.Info("пульт: ключ телефона заменён по защищённому каналу");
        Changed?.Invoke();
        return token;
    }

    /// <summary>Для проверки: забыть список телефонов в памяти, чтобы следующее чтение шло из файла.</summary>
    internal static void ResetDevices() { lock (Gate) devices = null; }

    /// <summary>Для проверки: добавить телефон как есть (например, с Rights = null, как до обновления).</summary>
    internal static void TestAddDevice(RemoteDevice d) { lock (Gate) { Devices(); devices.Add(d); SaveDevices(); } }

    private static void SaveDevices()
    {
        try { AtomicFile.WriteAllText(DevicesPath, JsonSerializer.Serialize(devices)); }
        catch (Exception ex) { Log.Error("пульт: сохранение телефонов", ex); }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")));

    /// <summary>Телефон по ключу или null. Сравнение за постоянное время.</summary>
    public static RemoteDevice Authorize(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100 || !Enabled) return null;
        byte[] h = Encoding.ASCII.GetBytes(Hash(token));
        lock (Gate)
        {
            Devices();
            foreach (var d in devices)
                if (CryptographicOperations.FixedTimeEquals(h, Encoding.ASCII.GetBytes(d.TokenHash ?? "")))
                {
                    if ((DateTime.Now - d.LastSeen).TotalMinutes >= 1) { d.LastSeen = DateTime.Now; SaveDevices(); }
                    return d;
                }
        }
        return null;
    }

    /// <summary>Новое имя телефона (раздел «Телефон» → «Переименовать»). false — такого телефона нет или имя пустое.</summary>
    public static bool Rename(string id, string name)
    {
        string clean = Clean(name, 40);
        if (clean.Length == 0) return false;
        lock (Gate)
        {
            Devices();
            var d = devices.FirstOrDefault(x => x.Id == id);
            if (d == null) return false;
            d.Name = clean;
            SaveDevices();
        }
        Changed?.Invoke();          // PanelHub: редакторам — patch «devices»
        return true;
    }

    public static void Forget(string id)
    {
        bool removed;
        lock (Gate) { Devices(); removed = devices.RemoveAll(d => d.Id == id) > 0; if (removed) SaveDevices(); }
        Log.Info("пульт: телефон отключён");
        Changed?.Invoke();          // сначала закрываются соединения телефона (PanelHub), потом удаляется его раскладка
        if (removed) PanelLayouts.Forget(id);
    }

    // ================================================================== подключение
    public sealed class Pair
    {
        public string Id = "", Name = "", Kind = "", Ip = "", Token;
        /// <summary>Код из 4 цифр: телефон показывает его на экране сопряжения, компьютер — в запросе «Разрешить».</summary>
        public string Code = "";
        public DateTime At;
        /// <summary>wait, ok, no.</summary>
        public string State = "wait";
    }
    private static readonly List<Pair> pending = new();

    public static IReadOnlyList<Pair> Pending()
    {
        lock (Gate) { Expire(); return pending.Where(p => p.State == "wait").ToList(); }
    }

    private static void Expire() => pending.RemoveAll(p => DateTime.Now - p.At > PairLife);

    private static string Clean(string s, int max) =>
        new string((s ?? "").Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(max).ToArray()).Trim();

    public static string RequestPair(string name, string kind, string ip) => RequestPair(name, kind, ip, out _);

    /// <summary>
    /// Запрос телефона на управление; null — управление выключено или ждущих запросов уже 4. code — 4 цифры: телефон
    /// показывает их на экране сопряжения, компьютер — в запросе «Разрешить» (человек сверяет, что разрешает свой телефон).
    /// У ждущих запросов коды не повторяются.
    /// </summary>
    public static string RequestPair(string name, string kind, string ip, out string code)
    {
        code = null;
        if (!Enabled) return null;
        var p = new Pair
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
            Name = Clean(name, 40) is { Length: > 0 } n ? n : L.T("Телефон"), Kind = kind == "android" ? "android" : "browser", Ip = ip, At = DateTime.Now,
        };
        lock (Gate)
        {
            Expire();
            if (pending.Count(x => x.State == "wait") >= MaxPending) return null;
            do p.Code = RandomNumberGenerator.GetInt32(0, 10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            while (pending.Any(x => x.State == "wait" && x.Code == p.Code));
            pending.Add(p);
            code = p.Code;
        }
        Log.Info($"пульт: запрос на подключение «{p.Name}» с {ip}");
        bool shown = false;
        try { shown = WindowShown?.Invoke() == true; } catch { }
        if (!shown) try { host?.Notify(L.T("Пульт: телефон просит управление"), L.F("«{0}» хочет управлять компьютером. Разрешить можно в разделе «Телефон».", p.Name), true, () => host.Open("sys:Телефон")); } catch { }
        Changed?.Invoke();
        return p.Id;
    }

    /// <summary>
    /// Состояние запроса; «ok» отдаёт ключ один раз. secure — ответ идёт по защищённому каналу (кабель, TLS): иначе ключ прошёл
    /// по сети открытым текстом, и телефон помечается Exposed (опасные права — после замены ключа по защищённому каналу).
    /// </summary>
    public static (string State, string Token) PairState(string id, bool secure = false)
    {
        lock (Gate)
        {
            Expire();
            var p = pending.FirstOrDefault(x => x.Id == id);
            if (p == null) return ("gone", null);
            if (p.State == "ok")
            {
                string t = p.Token; p.Token = null;          // ключ отдаётся один раз
                pending.Remove(p);
                Devices();
                if (devices.FirstOrDefault(x => x.Id == p.Id) is { } d) { d.Exposed = !secure; d.Secured = secure; SaveDevices(); }
                return ("ok", t);
            }
            if (p.State == "no") { pending.Remove(p); return ("no", null); }
            return ("wait", null);
        }
    }

    public static bool Approve(string id)
    {
        Pair p;
        lock (Gate)
        {
            Expire();
            p = pending.FirstOrDefault(x => x.Id == id && x.State == "wait");
            if (p == null) return false;
            Devices();
            if (devices.Count >= MaxDevices) devices.RemoveAt(0);
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            devices.Add(new RemoteDevice { Id = p.Id, Name = p.Name, Kind = p.Kind, TokenHash = Hash(token), Added = DateTime.Now, LastSeen = DateTime.Now, Rights = 0 });
            SaveDevices();
            p.Token = token; p.State = "ok";
        }
        Log.Info($"пульт: телефону «{p.Name}» разрешено управление");
        Note("—", L.F("Запрос управления «{0}» с {1}", p.Name, p.Ip), L.T("разрешён на ПК"), EntryKind.Allowed, ActKind.Request);
        return true;
    }

    public static void Reject(string id)
    {
        Pair p;
        lock (Gate) { p = pending.FirstOrDefault(x => x.Id == id && x.State == "wait"); if (p != null) p.State = "no"; }
        if (p != null) Note("—", L.F("Запрос управления «{0}» с {1}", p.Name, p.Ip), L.T("отклонён на ПК"), EntryKind.Rejected, ActKind.Request);
        else Changed?.Invoke();
    }

    // ================================================================== журнал нажатий
    /// <summary>Запись журнала раздела «Телефон»: когда, какой телефон («—» — ещё не подключённый), что, чем кончилось.</summary>
    public sealed record Entry(DateTime At, string Who, string What, string Result, EntryKind Kind, ActKind Act = ActKind.Other);
    /// <summary>Done — выполнено, Refused — отказ (нет права, не получилось), Rejected — запрос отклонён на ПК, Allowed — запрос разрешён на ПК, Received — принято от телефона (файл).</summary>
    public enum EntryKind { Done, Refused, Rejected, Allowed, Received }
    /// <summary>Вид действия — для значка и разбивки в журнале.</summary>
    public enum ActKind { Other, Button, Sound, Media, Obs, Touchpad, Tasks, File, Request, Power }

    private const int MaxRecent = 100;
    private static readonly List<Entry> recent = new();
    /// <summary>Подмена «сейчас» для проверок.</summary>
    internal static Func<DateTime> Now = () => DateTime.Now;

    // Счётчик за день: в памяти, не ограничен журналом в 100 строк; сбрасывается при смене даты.
    private static DateTime statDay = DateTime.MinValue;
    private static int statPresses, statRefused;
    private static readonly int[] statHours = new int[24];
    private static readonly Dictionary<string, int> statWhat = new();

    /// <summary>Итог за сегодня: Top — самое частое действие (TopCount раз); Refused — отказы и отклонённые запросы.</summary>
    public sealed record DayStats(int Presses, int[] ByHour, string Top, int TopCount, int Refused, TimeSpan TouchToday);

    /// <summary>Последние нажатия и запросы, новые первыми. Только в памяти: после перезапуска программы журнал пуст.</summary>
    public static IReadOnlyList<Entry> Recent() { lock (recent) return recent.ToList(); }
    internal static void Note(string who, string what, string result = "", EntryKind kind = EntryKind.Done, ActKind act = ActKind.Other)
    {
        var now = Now();
        lock (recent)
        {
            recent.Insert(0, new Entry(now, who ?? "", what ?? "", result ?? "", kind, act)); if (recent.Count > MaxRecent) recent.RemoveAt(recent.Count - 1);
            RollDay(now.Date);
            if (kind is EntryKind.Done or EntryKind.Allowed or EntryKind.Received)
            {
                statPresses++; statHours[now.Hour]++;
                string w = what ?? "";
                statWhat[w] = statWhat.TryGetValue(w, out int c) ? c + 1 : 1;
            }
            else if (kind is EntryKind.Refused or EntryKind.Rejected) statRefused++;
        }
        Log.Info($"пульт: {who} — {what}" + (string.IsNullOrEmpty(result) ? "" : ": " + result));
        Changed?.Invoke();
    }

    private static void RollDay(DateTime day)
    {
        if (statDay == day) return;
        statDay = day; statPresses = statRefused = 0; Array.Clear(statHours); statWhat.Clear();
    }

    /// <summary>Счётчик за сегодня (по часам 0–23). Presses — выполненное, разрешённое и принятое; Refused — отказы и отклонённое.</summary>
    public static DayStats Today()
    {
        var touch = PanelInput.TouchToday();
        lock (recent)
        {
            RollDay(Now().Date);
            string top = ""; int topCount = 0;
            foreach (var kv in statWhat) if (kv.Value > topCount) { top = kv.Key; topCount = kv.Value; }
            return new DayStats(statPresses, (int[])statHours.Clone(), top, topCount, statRefused, touch);
        }
    }

    /// <summary>
    /// Проверка (--feature-test Remote): счётчик за день — по всем записям, не по последним 100; сброс при смене даты;
    /// Top — самое частое действие; отказы считают Refused и Rejected; по часам. Время подставное, настоящее не читается.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        var keepNow = Now; var keepChanged = Changed;
        Changed = null;
        var today = new DateTime(2026, 5, 10, 9, 30, 0);
        try
        {
            ClearRecent();
            Now = () => today.AddDays(-1);
            Note("Тест", "Вчера", "");
            Note("Тест", "Вчера", "");
            Now = () => today;
            Check("вчерашнее не считается сегодня", Today().Presses == 0, Today().Presses.ToString());
            Note("Тест", "Громче", "");
            Note("Тест", "Громче", "");
            Note("Тест", "Тише", "");
            var t = Today();
            Check("три записи сегодня — Presses == 3 (вчерашние сброшены)", t.Presses == 3, t.Presses.ToString());
            Check("Top — самое частое действие", t.Top == "Громче" && t.TopCount == 2, t.Top + " " + t.TopCount);
            Check("по часам: 24 ячейки, 3 в девять", t.ByHour.Length == 24 && t.ByHour[9] == 3 && t.ByHour.Sum() == 3);
            Check("без отказов — Refused == 0", t.Refused == 0);

            Note("Тест", "Окно", "нет права", EntryKind.Refused);
            Note("—", "Запрос", "отклонён", EntryKind.Rejected, ActKind.Request);
            t = Today();
            Check("Refused считает Refused и Rejected", t.Refused == 2 && t.Presses == 3, $"{t.Refused}/{t.Presses}");
            Note("—", "Запрос", "разрешён", EntryKind.Allowed, ActKind.Request);
            Note("Тест", "Файл", "1 КБ", EntryKind.Received, ActKind.File);
            Check("Allowed и Received — в нажатиях", Today().Presses == 5, Today().Presses.ToString());
            Check("вид действия сохраняется", Recent()[0].Act == ActKind.File && Recent()[0].Kind == EntryKind.Received && Recent()[1].Act == ActKind.Request);

            Now = () => today.AddHours(5);
            Note("Тест", "Позже", "");
            Check("ByHour — по часу записи", Today().ByHour[14] == 1 && Today().ByHour[9] == 5);

            ClearRecent();
            for (int i = 0; i < 150; i++) Note("Тест", "Кнопка", "");
            Check("150 записей — Presses == 150 (не ограничено журналом)", Today().Presses == 150 && Recent().Count == 100, Today().Presses + "/" + Recent().Count);
            Check("Top из 150 одинаковых", Today().Top == "Кнопка" && Today().TopCount == 150);

            Now = () => today.AddDays(1);
            var next = Today();
            Check("новый день — счётчик с нуля", next.Presses == 0 && next.Refused == 0 && next.Top == "" && next.ByHour.Sum() == 0);
            Check("минуты тачпада — не отрицательные", next.TouchToday >= TimeSpan.Zero);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally { Now = keepNow; Changed = keepChanged; ClearRecent(); }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }

    /// <summary>Для проверки и снимков раздела: забыть журнал.</summary>
    internal static void ClearRecent() { lock (recent) { recent.Clear(); statDay = DateTime.MinValue; } }

    // ================================================================== кнопки
    internal static string BoardPath => TestFolder != null ? Path.Combine(TestFolder, "remote.json") : Path.Combine(SessionStore.Folder, "remote.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public static RemoteBoard Board()
    {
        try
        {
            var b = AtomicFile.Read(BoardPath, t => JsonSerializer.Deserialize<RemoteBoard>(t, Json));
            // Доска до профилей (V1): страницы «Звук» и «ПК» стандартного набора — в профили «Стрим» и «Работа», остальное — «Игра».
            if (b != null && b.V < 2)
            {
                foreach (var p in b.Pages ?? new())
                    p.Profile = p.Id switch { "sound" => "stream", "pc" => "work", _ => "game" };
                b.V = 2;
            }
            if (b != null && Validate(b) == null) return b;
        }
        catch (Exception ex) { Log.Error("пульт: чтение кнопок", ex); }
        return DefaultBoard();
    }

    /// <summary>Сохранить кнопки. Возвращает null или причину отказа.</summary>
    public static string SaveBoard(RemoteBoard b)
    {
        string why = Validate(b);
        if (why != null) return why;
        try { AtomicFile.WriteAllText(BoardPath, JsonSerializer.Serialize(b, Json)); }
        catch (Exception ex) { Log.Error("пульт: сохранение кнопок", ex); return L.T("Не удалось сохранить кнопки на компьютере."); }
        Changed?.Invoke();
        return null;
    }

    public static readonly string[] Colors = { "ink", "blue", "teal", "ochre", "red" };
    public static readonly string[] Profiles = { "game", "stream", "work" };
    public static readonly string[] ObsNames = { "stream", "record", "clip", "scene" };
    public static readonly string[] PulseNames = { "overlay", "record", "beforegame", "freemem", "powermax" };
    public static readonly string[] SoundNames = { "mic", "mute", "volup", "voldown", "output", "play", "next", "prev", "appvol" };
    public static readonly string[] PcNames = { "lock", "sleep", "off", "timer", "timercancel" };
    private static readonly Regex IdRx = new("^[a-z0-9_-]{1,24}$"), IconRx = new("^[a-z0-9-]{0,20}$"), ProcRx = new(@"^[\p{L}\p{N} ._-]{1,60}$");

    /// <summary>Клавиши для сочетаний: модификаторы, F1–F24, буквы, цифры, цифровой блок и служебные.</summary>
    public static readonly IReadOnlyDictionary<string, int> KeyCodes = BuildKeys();
    private static Dictionary<string, int> BuildKeys()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B,
            ["prtscr"] = 0x2C, ["pause"] = 0x13, ["space"] = 0x20, ["tab"] = 0x09, ["esc"] = 0x1B, ["enter"] = 0x0D,
            ["home"] = 0x24, ["end"] = 0x23, ["pgup"] = 0x21, ["pgdn"] = 0x22, ["ins"] = 0x2D, ["del"] = 0x2E,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        };
        foreach (var (token, _, vk) in SoundHotkey.Keys) d[token] = vk;
        for (int i = 13; i <= 24; i++) d["F" + i] = 0x70 + i - 1;
        return d;
    }

    /// <summary>Проверка кнопок: null — можно сохранять, иначе причина.</summary>
    public static string Validate(RemoteBoard b)
    {
        if (b?.Pages == null || b.Pages.Count == 0) return L.T("Нет ни одной страницы.");
        if (b.Pages.Count > MaxPages) return L.F("Страниц больше {0}.", MaxPages);
        var pageIds = new HashSet<string>();
        foreach (var p in b.Pages)
        {
            if (p == null || !IdRx.IsMatch(p.Id ?? "") || !pageIds.Add(p.Id)) return L.T("Неверный номер страницы.");
            if ((p.Title ?? "").Length is 0 or > 24) return L.T("Название страницы — от 1 до 24 знаков.");
            if ((p.Game ?? "").Length > 80) return L.T("Слишком длинное название игры.");
            if (!Profiles.Contains(p.Profile ?? "")) return L.T("Неизвестный профиль страницы.");
            if ((p.Buttons?.Count ?? 0) > MaxButtons) return L.F("На странице больше {0} кнопок.", MaxButtons);
        }
        foreach (var p in b.Pages)
        {
            var ids = new HashSet<string>();
            foreach (var x in p.Buttons ?? new())
            {
                if (x == null || !IdRx.IsMatch(x.Id ?? "") || !ids.Add(x.Id)) return L.T("Неверный номер кнопки.");
                if ((x.Label ?? "").Length is 0 or > 40) return L.T("Название кнопки — от 1 до 40 знаков.");
                if (!Colors.Contains(x.Color ?? "")) return L.T("Неизвестный цвет кнопки.");
                if (!IconRx.IsMatch(x.Icon ?? "")) return L.T("Неизвестный значок кнопки.");
                if (!string.IsNullOrEmpty(x.Live) && !(x.Live is "fps" or "gpu" or "cpu" or "gputemp" || (x.Live.StartsWith("battery:") && x.Live.Length <= 70)))
                    return L.T("Неизвестное живое значение.");
                string why = CheckDo(x.Do, AppCatalog.Known, pageIds, top: true);
                if (why != null) return $"«{x.Label}»: {why}";
            }
        }
        return null;
    }

    internal static string CheckDo(RemoteDo d, Func<string, bool> appExists, HashSet<string> pages, bool top)
    {
        if (d == null) return L.T("не задано действие");
        switch (d.Kind)
        {
            case "none": return null;      // живая кнопка: только показывает значение
            case "pulse": return PulseNames.Contains(d.Name) ? null : L.T("неизвестная функция");
            case "sound":
                if (!SoundNames.Contains(d.Name)) return L.T("неизвестное действие со звуком");
                if (d.Name == "appvol" && (!ProcRx.IsMatch(d.App ?? "") || d.Level is < 0 or > 100)) return L.T("громкость программы: имя и уровень 0–100");
                return null;
            case "pc":
                if (!top) return L.T("выключение и сон нельзя ставить в цепочку");
                if (!PcNames.Contains(d.Name)) return L.T("неизвестное действие с компьютером");
                if (d.Name == "timer" && d.Minutes is < 1 or > 600) return L.T("таймер — от 1 до 600 минут");
                return null;
            case "app": return appExists(d.App ?? "") ? null : L.T("программы нет в списке компьютера");
            case "keys":
                if (d.Keys == null || d.Keys.Count is 0 or > 4) return L.T("от 1 до 4 клавиш");
                if (d.Keys.Any(k => !KeyCodes.ContainsKey(k ?? ""))) return L.T("неизвестная клавиша");
                if (d.Keys.All(k => k is "ctrl" or "alt" or "shift" or "win")) return L.T("нужна хотя бы одна обычная клавиша");
                return null;
            case "obs":
                if (!ObsNames.Contains(d.Name ?? "")) return L.T("неизвестное действие OBS");
                return d.Name == "scene" && (d.Scene ?? "").Length is 0 or > 80 ? L.T("сцена OBS — от 1 до 80 знаков") : null;
            case "url":
                return Uri.TryCreate(d.Url ?? "", UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") && d.Url.Length <= 300 ? null : L.T("адрес сайта — http или https");
            case "folder":
                if (!top) return L.T("папку нельзя ставить в цепочку");
                return pages.Contains(d.Page ?? "") ? null : L.T("нет такой страницы");
            case "macro":
                if (!top) return L.T("цепочку нельзя вложить в цепочку");
                if (d.Steps == null || d.Steps.Count is 0 or > MaxSteps) return L.F("в цепочке от 1 до {0} шагов", MaxSteps);
                foreach (var s in d.Steps) { string w = CheckDo(s, appExists, pages, top: false); if (w != null) return w; }
                return null;
            default: return L.T("неизвестный вид действия");
        }
    }

    public static RemoteBoard DefaultBoard()
    {
        RemoteButton B(string id, string label, string color, string icon, RemoteDo d, string live = "") =>
            new() { Id = id, Label = label, Color = color, Icon = icon, Do = d, Live = live };
        RemoteDo P(string n) => new() { Kind = "pulse", Name = n };
        RemoteDo S(string n) => new() { Kind = "sound", Name = n };
        RemoteDo C(string n, int min = 0) => new() { Kind = "pc", Name = n, Minutes = min };
        var games = new List<RemoteButton>();
        int gi = 0;
        foreach (var a in Apps().Where(a => a.From == "game").Take(8))
            games.Add(B("g" + gi++, a.Name.Length > 40 ? a.Name[..40] : a.Name, "blue", "game", new RemoteDo { Kind = "app", App = a.Id }));
        return new RemoteBoard
        {
            Pages = new()
            {
                new RemotePage { Id = "game", Title = L.T("Игра"), Buttons = new()
                {
                    B("pre", L.T("Перед игрой"), "ink", "broom", P("beforegame")),
                    B("ovl", L.T("Оверлей"), "ink", "layers", P("overlay")),
                    B("rec", L.T("Запись FPS"), "ink", "rec", P("record")),
                    B("mem", L.T("Освободить память"), "ink", "chip", P("freemem")),
                    B("pwr", L.T("Питание: максимум"), "ochre", "bolt", P("powermax")),
                    B("mic", L.T("Микрофон"), "teal", "mic", S("mic")),
                    B("fps", "FPS", "ink", "gauge", new RemoteDo { Kind = "none" }, "fps"),
                    B("tmp", L.T("Видеокарта"), "ink", "temp", new RemoteDo { Kind = "none" }, "gputemp"),
                    B("mut", L.T("Без звука"), "teal", "mute", S("mute")),
                } },
                new RemotePage { Id = "obs", Title = "OBS", Profile = "stream", Buttons = ObsButtons() },
                new RemotePage { Id = "sound", Title = L.T("Звук"), Profile = "stream", Buttons = new()
                {
                    B("mic2", L.T("Микрофон"), "teal", "mic", S("mic")),
                    B("mut2", L.T("Без звука"), "teal", "mute", S("mute")),
                    B("out", L.T("Устройство вывода"), "teal", "phones", S("output")),
                    B("vd", L.T("Тише"), "teal", "vdown", S("voldown")),
                    B("vu", L.T("Громче"), "teal", "vup", S("volup")),
                    B("pp", L.T("Пауза"), "teal", "play", S("play")),
                    B("nx", L.T("Дальше"), "teal", "next", S("next")),
                } },
                new RemotePage { Id = "games", Title = L.T("Игры"), Buttons = games },
                new RemotePage { Id = "pc", Title = L.T("ПК"), Profile = "work", Buttons = new()
                {
                    B("lock", L.T("Заблокировать"), "ink", "lock", C("lock")),
                    B("sleep", L.T("Сон"), "ink", "moon", C("sleep")),
                    B("off", L.T("Выключить"), "red", "power", C("off")),
                    B("t60", L.T("Выключить через час"), "ochre", "timer", C("timer", 60)),
                    B("tx", L.T("Отменить таймер"), "ochre", "timer", C("timercancel")),
                } },
            },
        };
    }

    /// <summary>Набор кнопок OBS для профиля «Стрим»: эфир, запись, клип (буфер повтора).</summary>
    public static List<RemoteButton> ObsButtons() => new()
    {
        new() { Id = "obs1", Label = L.T("Эфир"), Color = "red", Icon = "rec", Do = new RemoteDo { Kind = "obs", Name = "stream" } },
        new() { Id = "obs2", Label = L.T("Запись"), Color = "red", Icon = "rec", Do = new RemoteDo { Kind = "obs", Name = "record" } },
        new() { Id = "obs3", Label = L.T("Клип"), Color = "ochre", Icon = "keys", Do = new RemoteDo { Kind = "obs", Name = "clip" } },
    };

    // ================================================================== программы для кнопок
    /// <summary>IconFile — откуда берётся значок кнопки (файл или элемент оболочки); пусто — значка нет.</summary>
    public sealed record AppItem(string Id, string Name, string From, string Target, string Args, bool Game, string IconFile = "");

    /// <summary>
    /// Программы и игры, которые пульт может запускать, — готовый снимок AppCatalog (никогда не собирается в запросе;
    /// пока первая сборка не кончилась — пусто). From — группа каталога: game, store, start, installed, open, custom.
    /// </summary>
    public static List<AppItem> Apps() =>
        AppCatalog.All().Select(e => new AppItem(e.Id, e.Name, e.Group, e.Target, e.Args, e.Group == "game", e.Icon)).ToList();

    // ================================================================== запросы сервера
    public sealed record Reply(int Code, string Type, byte[] Body);
    private static Reply JsonReply(object o, int code = 200) => new(code, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(o, Json));
    private static Reply Error(int code, string text) => JsonReply(new { error = text }, code);
    /// <summary>Права телефона (PanelRights) не позволяют это действие — 403.</summary>
    private static Reply NoRight() => Error(403, L.T("Этому телефону не разрешено это действие. Права телефона меняются на компьютере."));

    /// <summary>
    /// Запросы пульта к серверу «Панели на телефоне» после ключа адреса: pair, pair/&lt;id&gt;, ic/&lt;номер&gt;, obs/shot.
    /// Кнопки, нажатия, список программ и звук — только через WebSocket (PanelHub); прежние адреса b, a, apps, mix убраны.
    /// method — GET или POST; token — заголовок X-Pulse-Token; body — тело POST (его уже прочитал сервер).
    /// </summary>
    /// secure — запрос пришёл по защищённому каналу (с этого компьютера или по TLS).
    public static Reply Handle(string method, string sub, string token, string body, string ip, bool secure = false)
    {
        try
        {
            if (!Enabled) return Error(403, L.T("Управление с телефона выключено. Включите его на компьютере: «Система» → «Телефон» → «Разрешить управление с телефона»."));
            if (sub == "pair" && method == "POST")
            {
                var req = Parse<Dictionary<string, string>>(body) ?? new();
                string id = RequestPair(req.GetValueOrDefault("name"), req.GetValueOrDefault("kind"), ip, out string code);
                return id == null ? Error(429, L.T("Слишком много запросов на подключение. Подождите пару минут.")) : JsonReply(new { id, code });
            }
            if (sub.StartsWith("pair/") && method == "GET")
            {
                var (state, tok) = PairState(sub[5..], secure);
                return JsonReply(new { state, token = tok });
            }
            // Значки — без ключа телефона: их грузит <img>, заголовок ему не добавить. Адрес и так с секретным ключом панели.
            if (sub.StartsWith("ic/") && method == "GET") return Icon(sub[3..]);
            var dev = Authorize(token);
            if (dev == null) { Thread.Sleep(300); return Error(401, L.T("Телефон не подключён к этому компьютеру.")); }
            // Ключ, выданный по защищённому каналу, по http из сети не принимается; ключ из сети — помечается.
            if (!secure && dev.Secured) return Error(403, L.T("Этот телефон подключается к компьютеру только с шифрованием."));
            if (!secure) MarkExposed(dev.Id);
            // Снимок экрана OBS (до плана 5): право «OBS», как у плиток OBS.
            if (sub == "obs/shot" && method == "GET")
            {
                if (!PanelRights.Allowed(dev, PanelRight.Obs, false)) return NoRight();
                var jpg = Obs.Screenshot();
                return jpg == null ? Error(404, L.T("OBS не подключён.")) : new Reply(200, "image/jpeg", jpg);
            }
            return Error(404, L.T("Такой команды нет."));
        }
        catch (Exception ex) { Log.Error("пульт: запрос " + sub, ex); return Error(500, L.T("Ошибка на компьютере.")); }
    }

    /// <summary>Только проверочный сервер (--panel-probe-server): значок по номеру без чтения компьютера (null — 404). В программе null.</summary>
    internal static volatile Func<string, byte[]> TestIcon;

    /// <summary>Значок программы или игры (номер из AppCatalog) или звучащей программы (p:имя процесса).</summary>
    private static Reply Icon(string id)
    {
        if (TestIcon is { } test)
        {
            var t = test(id);
            return t == null ? new Reply(404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("no icon")) : new Reply(200, "image/png", t);
        }
        string file = null;
        if (id.StartsWith("p:")) { string proc = Uri.UnescapeDataString(id[2..]); if (ProcRx.IsMatch(proc)) file = RemoteMixer.ExeOf(proc); }
        else file = AppCatalog.IconSource(id);
        var png = string.IsNullOrEmpty(file) ? null : RemoteIcons.Png(file);
        return png == null ? new Reply(404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("no icon")) : new Reply(200, "image/png", png);
    }

    private static T Parse<T>(string body) where T : class
    {
        try { return string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<T>(body, Json); } catch { return null; }
    }

    /// <summary>MAC и широковещательный адрес подключения, через которое работает панель (для «Включить ПК» в приложении).</summary>
    public static (string Mac, string Broadcast) WakeTarget()
    {
        try
        {
            var (address, _, _) = PhoneServer.FindAddress();
            if (address == null) return (null, null);
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var u in nic.GetIPProperties().UnicastAddresses)
                    if (u.Address.Equals(address))
                    {
                        string mac = string.Join(":", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                        byte[] ip = address.GetAddressBytes(), mask = u.IPv4Mask?.GetAddressBytes() ?? new byte[] { 255, 255, 255, 0 };
                        var bc = new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
                        return (mac.Length == 17 ? mac : null, bc.ToString());
                    }
        }
        catch (Exception ex) { Log.Error("пульт: адрес для включения", ex); }
        return (null, null);
    }
}
