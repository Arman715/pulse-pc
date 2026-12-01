using System.Runtime.InteropServices;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Тачпад и клавиатура телефона (план 5а, разбор B6 и C1). Право PanelRight.Input — только по защищённому каналу и если ключ
/// телефона не «засвечен» (PanelRights.Allowed). Ввод через SendInput из повышенного процесса — это полный контроль над ПК, поэтому:
///  • экран телефона сначала просит сеанс (cmd input.start), конец — input.stop или закрытие соединения; пока сеанс идёт,
///    на ПК горят значок у часов и уведомление «Телефон X управляет мышью — Стоп» (InputNotice), горячая клавиша Ctrl+Alt+Pause;
///  • «Стоп» на ПК снимает с телефона право «Тачпад и клавиатура» (включают снова в «Телефоны и права»);
///  • сообщения {"t":"in", …} без ответа (компактный JSON): m [dx,dy] — относительное движение, не больше ±200 по оси за сообщение;
///    b "l|r|m" + d 1/0 — кнопка нажата/отпущена; c "l|r|m" (+ n 2) — щелчок (двойной); w / hw — колесо (±1200);
///    k имя клавиши + d 1/0 — держать/отпустить, k + mods [ctrl, alt, shift, win] без d — нажать сочетание; tx — текст
///    (до 1000 знаков, не больше 50 текстов в секунду); hb — «я на связи» (пока что-то зажато);
///  • не больше 200 сообщений в секунду с соединения: лишние отбрасываются, кроме отпусканий (иначе кнопка «залипла» бы);
///  • всё нажатое отпускается само при конце сеанса, при обрыве и если 1 с нет сообщений, пока что-то зажато;
///  • во время игры с античитом ядра (CautiousMode) тачпад и клавиатура выключены, если на ПК не разрешено иначе (phone.input.cautious);
///  • движения складываются: если ввод отстаёт, подряд идущие смещения уходят одним SendInput.
/// Текст: знак, который есть на раскладке окна переднего плана (без Ctrl/Alt), — скан-кодами (игры принимают его в чате),
/// остальные — KEYEVENTF_UNICODE. Клавиши — скан-кодами.
/// Ввод не работает на защищённом рабочем столе (UAC, блокировка, Ctrl+Alt+Del) — так устроена Windows.
/// </summary>
public static class PanelInput
{
    public const int MaxMove = 200, MaxWheel = 1200, MaxText = 1000, TextsPerSecond = 50, MessagesPerSecond = 200;
    /// <summary>Настройка «тачпад и клавиатура и во время игры с античитом ядра» ("1" — да; по умолчанию нет).</summary>
    public const string KCautious = "phone.input.cautious";

    /// <summary>Сколько тишины при зажатой кнопке или клавише до автоотпускания (проверка уменьшает).</summary>
    internal static int SilenceMs = 1000;
    internal static int TickMs = 200;

    public enum Op : byte { Move, Button, Wheel, HWheel, Key, Char }

    /// <summary>Одно действие ввода. Move — X, Y; Button — X: 0 левая, 1 правая, 2 средняя; Wheel/HWheel — X; Key — X = VK; Char — X = знак.</summary>
    public readonly record struct InputOp(Op Kind, int X, int Y = 0, bool Down = false);

    /// <summary>Куда уходит ввод. В программе — SendInput; в проверках — подставной (настоящий ввод не трогается).</summary>
    public interface ISink { void Send(IReadOnlyList<InputOp> ops); }

    internal static ISink Sink = new RealSink();
    internal static Func<bool> CautiousNow = () => CautiousMode.Current?.Cautious == true;
    internal static Func<bool> CautiousAllowed = () => Remote.Host?.Settings.GetBool(KCautious) == true;
    /// <summary>
    /// Можно ли сейчас клавиши (окно переднего плана) и кнопки/колесо (окно под курсором): null — можно, иначе причина.
    /// Ввод из повышенного процесса дошёл бы до окон администратора и до окон самого Пульс ПК — туда он не пускается.
    /// В проверках — подставные.
    /// </summary>
    internal static Func<string> KeysGuard = () => GuardWindow(ForegroundWindow());
    internal static Func<string> PointerGuard = () => GuardWindow(WindowUnderCursor());

    /// <summary>Знаков в ведре текста (всплеск) и сколько добавляется в секунду; сверх — текст обрезается.</summary>
    internal static int CharsPerSecond = 100;
    /// <summary>Предел очереди ввода: дальше принимаются только отпускания.</summary>
    internal static int MaxQueue = 4000;

    /// <summary>Сеансы изменились (начался, кончился): окно уведомления и значок у часов. Вызывается вне замка, в любом потоке.</summary>
    public static event Action Changed;
    /// <summary>Сеанс соединения conn закончен компьютером (Стоп, право снято, античит, тишина не считается): причина — телефону.</summary>
    internal static event Action<object, string> Ended;
    /// <summary>Часть ввода не пропущена (окно администратора, окно Пульс ПК): причина — телефону один раз, сеанс идёт дальше.</summary>
    internal static event Action<object, string> Warned;

    private sealed class Session
    {
        public object Conn;
        public string DeviceId, Name;
        public long Last;
        public readonly HashSet<int> Buttons = new(), Keys = new();
        public readonly Queue<long> Msgs = new(), Texts = new();
        /// <summary>Ведро знаков текста: до MaxText, пополняется CharsPerSecond в секунду.</summary>
        public double Chars = MaxText;
        public long CharsAt;
        /// <summary>Когда сеанс начат (для минут тачпада за день).</summary>
        public DateTime Started;
        /// <summary>Текст последнего сообщения обрезан; телефону об этом уже сказано.</summary>
        public bool Cut, CutTold;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<object, Session> sessions = new(ReferenceEqualityComparer.Instance);
    private static readonly List<InputOp> queue = new();
    private static readonly AutoResetEvent wake = new(false);
    private static Thread worker;
    private static Timer watchdog;
    /// <summary>Поток ввода взял пачку и ещё отправляет (под Gate): для Drain в проверках.</summary>
    private static bool sending;

    private static readonly Dictionary<string, int> KeyVk = BuildKeys();
    private static readonly string[] ModNames = { "ctrl", "alt", "shift", "win" };

    private static Dictionary<string, int> BuildKeys()
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["esc"] = 0x1B, ["tab"] = 0x09, ["enter"] = 0x0D, ["bksp"] = 0x08, ["del"] = 0x2E, ["ins"] = 0x2D, ["space"] = 0x20,
            ["home"] = 0x24, ["end"] = 0x23, ["pgup"] = 0x21, ["pgdn"] = 0x22, ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B, ["prtsc"] = 0x2C, ["menu"] = 0x5D,
        };
        for (int i = 1; i <= 12; i++) d["f" + i] = 0x6F + i;
        for (char c = 'a'; c <= 'z'; c++) d[c.ToString()] = c - 'a' + 0x41;
        for (char c = '0'; c <= '9'; c++) d[c.ToString()] = c;
        return d;
    }

    private static int hooked;

    /// <summary>Команды input.start и input.stop (из PanelHub при запуске).</summary>
    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.CommandFor("input.start", PanelRight.Input, (who, _) =>
        {
            string refusal = Start(who.Conn, who.Device, who.Secure);
            if (refusal != null) throw new PanelError(refusal);
            return new { on = true };
        });
        PanelHub.CommandFor("input.stop", PanelRight.None, (who, _) => { Stop(who.Conn); return new { on = false }; });
    }

    // ───────────── Минуты тачпада за день ─────────────

    /// <summary>Подмена «сейчас» для проверок.</summary>
    internal static Func<DateTime> Now = () => DateTime.Now;
    private static DateTime touchDay = DateTime.MinValue;
    private static TimeSpan touchDone;

    /// <summary>Сеанс закончен: его время (с начала дня) идёт в сумму за сегодня. Под Gate.</summary>
    private static void CloseTouch(Session s)
    {
        var now = Now();
        if (touchDay != now.Date) { touchDay = now.Date; touchDone = TimeSpan.Zero; }
        var from = s.Started < now.Date ? now.Date : s.Started;
        if (now > from) touchDone += now - from;
    }

    /// <summary>Сколько сегодня телефоны водили тачпадом: закрытые сеансы и идущие (до «сейчас»). Сутки считаются с полуночи.</summary>
    public static TimeSpan TouchToday()
    {
        lock (Gate)
        {
            var now = Now();
            if (touchDay != now.Date) { touchDay = now.Date; touchDone = TimeSpan.Zero; }
            var sum = touchDone;
            foreach (var s in sessions.Values)
            {
                var from = s.Started < now.Date ? now.Date : s.Started;
                if (now > from) sum += now - from;
            }
            return sum;
        }
    }

    // ───────────── Сеансы ─────────────

    /// <summary>Почему этому телефону сейчас нельзя тачпад и клавиатуру (null — можно).</summary>
    internal static string Refusal(RemoteDevice d, bool secure)
    {
        string r = PanelRights.Refusal(d, PanelRight.Input, secure);
        if (r != null) return r;
        if (CautiousNow() && !CautiousAllowed())
            return L.T("Идёт игра с античитом: тачпад и клавиатура с телефона выключены. Разрешить можно в разделе «Телефон» на ПК.");
        return null;
    }

    /// <summary>Начать сеанс соединения conn. null — начат (или уже идёт), иначе причина отказа.</summary>
    internal static string Start(object conn, RemoteDevice d, bool secure)
    {
        if (conn == null || d == null) return L.T("Нет права на это действие.");
        string refusal = Refusal(d, secure);
        if (refusal != null) { Remote.Note(d.Name, L.T("Тачпад"), refusal, Remote.EntryKind.Refused, Remote.ActKind.Touchpad); return refusal; }
        bool added = false;
        lock (Gate)
        {
            if (!sessions.ContainsKey(conn))
            {
                sessions[conn] = new Session { Conn = conn, DeviceId = d.Id, Name = d.Name, Last = Environment.TickCount64, CharsAt = Environment.TickCount64, Started = Now() };
                added = true;
                EnsureThreads();
            }
        }
        if (added)
        {
            Remote.Note(d.Name, L.T("Тачпад открыт"), secure ? L.T("по защищённому каналу") : "", Remote.EntryKind.Done, Remote.ActKind.Touchpad);
            Raise();
        }
        return null;
    }

    /// <summary>Конец сеанса (экран закрыт, соединение закрыто): всё нажатое отпускается.</summary>
    internal static void Stop(object conn)
    {
        if (conn == null) return;
        bool removed;
        lock (Gate)
        {
            removed = sessions.Remove(conn, out var s);
            if (removed) { ReleaseLocked(s); CloseTouch(s); }
        }
        if (removed) Raise();
    }

    /// <summary>Права или канал телефона поменялись: сеанс, которому больше нельзя, кончается (с причиной телефону).</summary>
    internal static void Revalidate(object conn, RemoteDevice d, bool secure)
    {
        bool has;
        lock (Gate) has = sessions.ContainsKey(conn);
        if (!has) return;
        string refusal = Refusal(d, secure);
        if (refusal != null) End(conn, refusal);
    }

    private static void End(object conn, string reason)
    {
        bool removed;
        lock (Gate)
        {
            removed = sessions.Remove(conn, out var s);
            if (removed) { ReleaseLocked(s); CloseTouch(s); }
        }
        if (!removed) return;
        try { Ended?.Invoke(conn, reason); } catch (Exception ex) { Log.Error("тачпад: конец сеанса", ex); }
        Raise();
    }

    /// <summary>
    /// «Стоп» на ПК (уведомление или Ctrl+Alt+Pause): все сеансы кончаются, всё отпускается, у управлявших телефонов снимается
    /// право «Тачпад и клавиатура». Возвращает, у скольких телефонов снято.
    /// </summary>
    public static int StopAll()
    {
        List<Session> all;
        lock (Gate)
        {
            all = sessions.Values.ToList();
            foreach (var s in all) { ReleaseLocked(s); CloseTouch(s); }
            sessions.Clear();
        }
        string reason = L.T("Остановлено на компьютере. Тачпад снова включается в разделе «Телефон» на ПК.");
        foreach (var s in all) { try { Ended?.Invoke(s.Conn, reason); } catch (Exception ex) { Log.Error("тачпад: стоп", ex); } }
        var ids = all.Select(s => s.DeviceId).Distinct().ToList();
        foreach (var id in ids)
        {
            var d = Remote.Devices().FirstOrDefault(x => x.Id == id);
            if (d != null) Remote.ChangeRights(id, PanelRight.Input, PanelRight.None);     // только «Тачпад», под замком списка
            Remote.Note(d?.Name ?? "", L.T("Тачпад остановлен на компьютере"), L.T("право «Тачпад и клавиатура» снято"), Remote.EntryKind.Done, Remote.ActKind.Touchpad);
        }
        if (all.Count > 0) Raise();
        return ids.Count;
    }

    /// <summary>С какого времени телефон управляет мышью (начало самого раннего идущего сеанса); default — никто.</summary>
    public static DateTime ControlSince() { lock (Gate) return sessions.Count == 0 ? default : sessions.Values.Min(s => s.Started); }

    /// <summary>Кто сейчас управляет мышью (имена телефонов, без повторов).</summary>
    public static IReadOnlyList<string> Controllers() { lock (Gate) return sessions.Values.Select(s => s.Name).Distinct().ToList(); }

    private static void Raise() { try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("тачпад: уведомление", ex); } }

    // ───────────── Сообщения ─────────────

    /// <summary>
    /// Сообщение {"t":"in"} соединения conn. null — принято (или отброшено по лимиту), иначе причина: сеанса нет или нельзя
    /// (тогда сеанс кончен, всё отпущено). Отправляет хаб, ответа телефону нет.
    /// </summary>
    internal static string Handle(object conn, RemoteDevice d, bool secure, JsonElement m)
    {
        string refusal = Refusal(d, secure);
        if (refusal != null) { End(conn, refusal); return refusal; }
        var ops = new List<InputOp>(8);
        bool tellCut = false;
        try
        {
            lock (Gate)
            {
                if (!sessions.TryGetValue(conn, out var s)) return L.T("Тачпад не открыт.");
                long now = Environment.TickCount64;
                s.Last = now;
                bool release = IsRelease(m);
                if (!release && !Allow(s.Msgs, now, MessagesPerSecond)) return null;
                s.Cut = false;
                Parse(s, m, now, ops, release);
                // Текст обрезан (больше 1000 знаков или ведро пусто): телефону — один раз, пока снова не пройдёт целиком.
                if (s.Cut && !s.CutTold) { s.CutTold = tellCut = true; }
                else if (!s.Cut && m.TryGetProperty("tx", out _)) s.CutTold = false;
                // Ввод не успевает уходить: очередь не растёт дальше предела, но сообщения-отпускания проходят всегда.
                if (!release && queue.Count + ops.Count > MaxQueue) return null;
                if (ops.Count == 0) return null;
                queue.AddRange(ops);
            }
            wake.Set();
            return null;
        }
        finally
        {
            if (tellCut)
                try { Warned?.Invoke(conn, L.T("Текст обрезан: за раз слишком много — остаток отправьте чуть позже.")); }
                catch (Exception ex) { Log.Error("тачпад: предупреждение", ex); }
        }
    }

    private static bool IsRelease(JsonElement m) =>
        m.TryGetProperty("d", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out int v) && v == 0;


    private static bool Allow(Queue<long> q, long now, int max)
    {
        while (q.Count > 0 && now - q.Peek() >= 1000) q.Dequeue();
        if (q.Count >= max) return false;
        q.Enqueue(now);
        return true;
    }

    private static int Num(JsonElement m, string k, int fallback = 0) =>
        m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double x) && double.IsFinite(x)
            ? (int)Math.Clamp(Math.Round(x), int.MinValue / 2, int.MaxValue / 2) : fallback;

    private static string Text(JsonElement m, string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int ButtonOf(string b) => b switch { "l" => 0, "r" => 1, "m" => 2, _ => -1 };

    /// <summary>Сообщение → действия (под Gate). Зажатое запоминается в сеансе для автоотпускания.</summary>
    private static void Parse(Session s, JsonElement m, long now, List<InputOp> ops, bool releaseOnly = false)
    {
        // Отпускание (d:0) идёт мимо лимита сообщений — поэтому в нём берутся только поля отпускания (b, k), остальное — нет.
        if (releaseOnly)
        {
            if (Text(m, "b") is { } rb && ButtonOf(rb) is int rbi and >= 0 && s.Buttons.Remove(rbi)) ops.Add(new InputOp(Op.Button, rbi, 0, false));
            if (Text(m, "k") is { } rk && KeyVk.TryGetValue(rk, out int rvk) && s.Keys.Remove(rvk)) ops.Add(new InputOp(Op.Key, rvk, 0, false));
            return;
        }
        if (m.TryGetProperty("m", out var mv) && mv.ValueKind == JsonValueKind.Array && mv.GetArrayLength() == 2
            && mv[0].ValueKind == JsonValueKind.Number && mv[1].ValueKind == JsonValueKind.Number
            && mv[0].TryGetDouble(out double dx) && mv[1].TryGetDouble(out double dy) && double.IsFinite(dx) && double.IsFinite(dy))
        {
            int x = (int)Math.Clamp(Math.Round(dx), -MaxMove, MaxMove), y = (int)Math.Clamp(Math.Round(dy), -MaxMove, MaxMove);
            if (x != 0 || y != 0) ops.Add(new InputOp(Op.Move, x, y));
        }
        if (Text(m, "b") is { } b && ButtonOf(b) is int bi and >= 0 && m.TryGetProperty("d", out _))
        {
            bool down = Num(m, "d") != 0;
            if (down ? s.Buttons.Add(bi) : s.Buttons.Remove(bi)) ops.Add(new InputOp(Op.Button, bi, 0, down));
        }
        if (Text(m, "c") is { } c && ButtonOf(c) is int ci and >= 0 && !s.Buttons.Contains(ci))
        {
            int n = Math.Clamp(Num(m, "n", 1), 1, 2);
            for (int i = 0; i < n; i++) { ops.Add(new InputOp(Op.Button, ci, 0, true)); ops.Add(new InputOp(Op.Button, ci, 0, false)); }
        }
        int w = Math.Clamp(Num(m, "w"), -MaxWheel, MaxWheel), hw = Math.Clamp(Num(m, "hw"), -MaxWheel, MaxWheel);
        if (w != 0) ops.Add(new InputOp(Op.Wheel, w));
        if (hw != 0) ops.Add(new InputOp(Op.HWheel, hw));
        if (Text(m, "k") is { } k && KeyVk.TryGetValue(k, out int vk))
        {
            if (m.TryGetProperty("d", out _))
            {
                bool down = Num(m, "d") != 0;
                if (down ? s.Keys.Add(vk) : s.Keys.Remove(vk)) ops.Add(new InputOp(Op.Key, vk, 0, down));
            }
            else
            {
                // Сочетание: модификаторы по порядку, клавиша, отпускание в обратном. Уже зажатые телефоном не трогаются.
                var mods = new List<int>();
                if (m.TryGetProperty("mods", out var ml) && ml.ValueKind == JsonValueKind.Array)
                    foreach (var e in ml.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.String && Array.IndexOf(ModNames, e.GetString()) >= 0 && KeyVk[e.GetString()] is int mvk
                            && mvk != vk && !mods.Contains(mvk) && !s.Keys.Contains(mvk)) mods.Add(mvk);
                foreach (int x in mods) ops.Add(new InputOp(Op.Key, x, 0, true));
                if (!s.Keys.Contains(vk)) { ops.Add(new InputOp(Op.Key, vk, 0, true)); ops.Add(new InputOp(Op.Key, vk, 0, false)); }
                for (int i = mods.Count - 1; i >= 0; i--) ops.Add(new InputOp(Op.Key, mods[i], 0, false));
            }
        }
        if (Text(m, "tx") is { Length: > 0 } tx && Allow(s.Texts, now, TextsPerSecond))
        {
            if (tx.Length > MaxText) { tx = tx[..MaxText]; s.Cut = true; }
            // Ведро знаков: всплеск до 1000, дальше — CharsPerSecond в секунду (иначе 50 × 1000 знаков в секунду).
            s.Chars = Math.Min(MaxText, s.Chars + (now - s.CharsAt) * (double)CharsPerSecond / 1000.0);
            s.CharsAt = now;
            int can = (int)Math.Min(tx.Length, Math.Floor(s.Chars));
            if (can > 0 && can < tx.Length && char.IsHighSurrogate(tx[can - 1])) can--;
            if (can < tx.Length) s.Cut = true;
            s.Chars -= can;
            tx = tx[..can];
            foreach (char ch in tx)
            {
                if (ch == '\r') continue;
                if (ch == '\n') { ops.Add(new InputOp(Op.Key, 0x0D, 0, true)); ops.Add(new InputOp(Op.Key, 0x0D, 0, false)); continue; }
                if (ch == '\t') { ops.Add(new InputOp(Op.Key, 0x09, 0, true)); ops.Add(new InputOp(Op.Key, 0x09, 0, false)); continue; }
                if (char.IsControl(ch)) continue;
                ops.Add(new InputOp(Op.Char, ch));
            }
        }
    }

    /// <summary>Отпустить всё зажатое сеансом (под Gate).</summary>
    private static void ReleaseLocked(Session s)
    {
        if (s.Buttons.Count == 0 && s.Keys.Count == 0) return;
        foreach (int b in s.Buttons) queue.Add(new InputOp(Op.Button, b, 0, false));
        foreach (int k in s.Keys) queue.Add(new InputOp(Op.Key, k, 0, false));
        s.Buttons.Clear(); s.Keys.Clear();
        wake.Set();
    }

    // ───────────── Поток ввода и сторож ─────────────

    private static void EnsureThreads()
    {
        if (worker == null)
        {
            worker = new Thread(Work) { IsBackground = true, Name = "PulsePC phone input" };
            worker.Start();
        }
        watchdog ??= new Timer(_ => Watch(), null, TickMs, TickMs);
    }

    private static void Work()
    {
        var batch = new List<InputOp>(64);
        while (true)
        {
            wake.WaitOne();
            while (true)
            {
                batch.Clear();
                lock (Gate)
                {
                    if (queue.Count == 0) { sending = false; break; }
                    sending = true;
                    // Подряд идущие смещения складываются: ввод отстал — уходит одно движение.
                    foreach (var op in queue)
                    {
                        if (op.Kind == Op.Move && batch.Count > 0 && batch[^1].Kind == Op.Move)
                            batch[^1] = new InputOp(Op.Move, batch[^1].X + op.X, batch[^1].Y + op.Y);
                        else batch.Add(op);
                    }
                    queue.Clear();
                }
                try { Deliver(batch); }
                catch (Exception ex) { Log.Error("тачпад: ввод", ex); }
            }
        }
    }

    private static string told;

    /// <summary>
    /// Пачка → Sink, но нажатия клавиш и текст — только если окно переднего плана не администратора и не Пульс ПК (KeysGuard),
    /// нажатия кнопок и колесо — только если таково окно под курсором (PointerGuard; перед проверкой уходит всё до неё, чтобы
    /// курсор уже стоял на месте). Отпускания проходят всегда. Не пропущено — причина телефонам один раз (Warned).
    /// </summary>
    private static void Deliver(List<InputOp> batch)
    {
        var chunk = new List<InputOp>(batch.Count);
        string why = null, keysWhy = null;
        bool keysChecked = false, gated = false;
        static string Safe(Func<string> g) { try { return g(); } catch { return L.T("Окно не проверилось — ввод пропущен."); } }
        foreach (var op in batch)
        {
            if ((op.Kind == Op.Key && op.Down) || op.Kind == Op.Char)
            {
                if (!keysChecked) { keysWhy = Safe(KeysGuard); keysChecked = true; }
                gated = true;
                if (keysWhy != null) { why = keysWhy; continue; }
            }
            else if ((op.Kind == Op.Button && op.Down) || op.Kind == Op.Wheel || op.Kind == Op.HWheel)
            {
                if (chunk.Count > 0) { Sink.Send(chunk); chunk.Clear(); }
                gated = true;
                string pw = Safe(PointerGuard);
                if (pw != null) { why = pw; continue; }
            }
            chunk.Add(op);
        }
        if (chunk.Count > 0) Sink.Send(chunk);
        if (why == null) { if (gated) told = null; return; }
        if (why == told) return;
        told = why;
        List<object> to;
        lock (Gate) to = sessions.Keys.ToList();
        foreach (var c in to) { try { Warned?.Invoke(c, why); } catch (Exception ex) { Log.Error("тачпад: предупреждение", ex); } }
    }

    // ───────────── Окна администратора и самого Пульс ПК ─────────────

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int cls, out int value, int size, out int need);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect r);

    private static IntPtr ForegroundWindow() => GetForegroundWindow();

    /// <summary>
    /// Окно верхнего уровня, в которое попадёт щелчок: окна, пропускающие мышь насквозь (WS_EX_TRANSPARENT — оверлей Пульс ПК
    /// поверх игры), пропускаются — щелчок уходит окну под ними, его и проверяем.
    /// </summary>
    private static IntPtr WindowUnderCursor()
    {
        if (!GetCursorPos(out var p)) return IntPtr.Zero;
        IntPtr w = GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */);
        for (int i = 0; i < 64 && w != IntPtr.Zero && ClickThrough(w); i++)
        {
            IntPtr next = IntPtr.Zero;
            for (IntPtr n = GetWindow(w, 2 /* GW_HWNDNEXT */); n != IntPtr.Zero; n = GetWindow(n, 2))
                if (IsWindowVisible(n) && GetWindowRect(n, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) { next = n; break; }
            w = next;
        }
        return w;
    }

    internal static bool ClickThrough(IntPtr w) => ((long)GetWindowLongPtr(w, -20 /* GWL_EXSTYLE */) & 0x20 /* WS_EX_TRANSPARENT */) != 0;

    /// <summary>Повышен ли процесс окна: запоминается на окно (и его процесс) до 60 с — окно сменилось, проверка заново.</summary>
    private static readonly Dictionary<(IntPtr Hwnd, uint Pid), (bool Elevated, long At)> elevated = new();

    /// <summary>
    /// null — в окно можно; иначе причина: это окно Пульс ПК или программы с правами администратора (не открылась — тоже нельзя;
    /// процесс окна не узнался — тоже нельзя).
    /// </summary>
    private static string GuardWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return L.T("Окно не проверилось — ввод пропущен.");
        if (pid == (uint)Environment.ProcessId) return L.T("Окна Пульс ПК с телефона не управляются — ввод в них пропущен.");
        return IsElevated(hwnd, pid) ? L.T("Окно программы с правами администратора с телефона не управляется — ввод в него пропущен.") : null;
    }

    private static bool IsElevated(IntPtr hwnd, uint pid)
    {
        long now = Environment.TickCount64;
        lock (elevated) if (elevated.TryGetValue((hwnd, pid), out var c) && now - c.At < 60_000) return c.Elevated;
        bool result = true;     // не открылся или не прочитался — считаем повышенным (лучше пропустить ввод, чем пустить)
        IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                if (OpenProcessToken(h, 0x0008 /* TOKEN_QUERY */, out IntPtr tok))
                {
                    try { if (GetTokenInformation(tok, 20 /* TokenElevation */, out int e, 4, out _)) result = e != 0; }
                    finally { CloseHandle(tok); }
                }
            }
            finally { CloseHandle(h); }
        }
        lock (elevated) { if (elevated.Count > 256) elevated.Clear(); elevated[(hwnd, pid)] = (result, now); }
        return result;
    }

    /// <summary>Раз в TickMs: зажатое при тишине дольше SilenceMs — отпустить; началась игра с античитом — сеансы кончаются.</summary>
    private static void Watch()
    {
        List<object> cut = null;
        bool cautious = false;
        try { cautious = CautiousNow() && !CautiousAllowed(); } catch { }
        lock (Gate)
        {
            long now = Environment.TickCount64;
            foreach (var s in sessions.Values)
            {
                if (cautious) (cut ??= new()).Add(s.Conn);
                else if ((s.Buttons.Count > 0 || s.Keys.Count > 0) && now - s.Last > SilenceMs) ReleaseLocked(s);
            }
        }
        if (cut != null)
            foreach (var c in cut) End(c, L.T("Идёт игра с античитом: тачпад и клавиатура с телефона выключены. Разрешить можно в разделе «Телефон» на ПК."));
    }

    /// <summary>Для проверок: дождаться, пока очередь ввода опустеет.</summary>
    internal static bool Drain(int ms)
    {
        long until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            lock (Gate) if (queue.Count == 0 && !sending) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    // ───────────── SendInput ─────────────

    private sealed class RealSink : ISink
    {
        [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct KeybdInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)] private struct Union { [FieldOffset(0)] public MouseInput Mi; [FieldOffset(0)] public KeybdInput Ki; }
        [StructLayout(LayoutKind.Sequential)] private struct Input { public int Type; public Union U; }

        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, Input[] inputs, int size);
        [DllImport("user32.dll")] private static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanEx(char ch, IntPtr layout);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        private const uint MMove = 0x1, LDown = 0x2, LUp = 0x4, RDown = 0x8, RUp = 0x10, MDown = 0x20, MUp = 0x40, WheelF = 0x800, HWheelF = 0x1000;
        private const uint KExtended = 0x1, KUp = 0x2, KUnicode = 0x4, KScan = 0x8;
        private static readonly HashSet<int> ExtendedVk = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5D };

        public void Send(IReadOnlyList<InputOp> ops)
        {
            var list = new List<Input>(ops.Count * 2);
            // Раскладка окна переднего плана: скан-коды и знаки — по ней (не по раскладке потока ввода Пульс ПК).
            IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
            foreach (var op in ops)
            {
                switch (op.Kind)
                {
                    case Op.Move: list.Add(Mouse(op.X, op.Y, 0, MMove)); break;
                    case Op.Button:
                        uint f = op.X switch { 0 => op.Down ? LDown : LUp, 1 => op.Down ? RDown : RUp, _ => op.Down ? MDown : MUp };
                        list.Add(Mouse(0, 0, 0, f)); break;
                    case Op.Wheel: list.Add(Mouse(0, 0, (uint)op.X, WheelF)); break;
                    case Op.HWheel: list.Add(Mouse(0, 0, (uint)op.X, HWheelF)); break;
                    case Op.Key: list.Add(Key(op.X, !op.Down, layout)); break;
                    case Op.Char:
                        short scan = VkKeyScanEx((char)op.X, layout);
                        int vk = scan & 0xFF, shift = (scan >> 8) & 0xFF;
                        // Знак есть на раскладке окна (без Ctrl и Alt): скан-кодами, как с клавиатуры. Иначе — VK_PACKET.
                        if (scan != -1 && vk != 0 && (shift & ~1) == 0)
                        {
                            if (shift == 1) list.Add(Key(0x10, false, layout));
                            list.Add(Key(vk, false, layout)); list.Add(Key(vk, true, layout));
                            if (shift == 1) list.Add(Key(0x10, true, layout));
                        }
                        else
                        {
                            list.Add(new Input { Type = 1, U = new Union { Ki = new KeybdInput { Scan = (ushort)op.X, Flags = KUnicode } } });
                            list.Add(new Input { Type = 1, U = new Union { Ki = new KeybdInput { Scan = (ushort)op.X, Flags = KUnicode | KUp } } });
                        }
                        break;
                }
            }
            if (list.Count == 0) return;
            var arr = list.ToArray();
            if (SendInput((uint)arr.Length, arr, Marshal.SizeOf<Input>()) != arr.Length)
                throw new InvalidOperationException("SendInput: " + Marshal.GetLastWin32Error());
        }

        private static Input Mouse(int dx, int dy, uint data, uint flags) =>
            new() { Type = 0, U = new Union { Mi = new MouseInput { Dx = dx, Dy = dy, Data = data, Flags = flags } } };

        private static Input Key(int vk, bool up, IntPtr layout)
        {
            // PrintScreen — только виртуальной клавишей: её скан-код с флагом SCANCODE Windows понимает не так.
            uint scan = vk == 0x2C ? 0 : MapVirtualKeyEx((uint)vk, 0 /* MAPVK_VK_TO_VSC */, layout);
            uint flags = (up ? KUp : 0) | (ExtendedVk.Contains(vk) ? KExtended : 0);
            return scan == 0
                ? new Input { Type = 1, U = new Union { Ki = new KeybdInput { Vk = (ushort)vk, Flags = flags } } }
                : new Input { Type = 1, U = new Union { Ki = new KeybdInput { Vk = (ushort)vk, Scan = (ushort)scan, Flags = flags | KScan } } };
        }
    }

    // ───────────── Самопроверка ─────────────

    internal sealed class Recorder : ISink
    {
        public readonly List<string> Got = new();
        /// <summary>Для проверки предела очереди: пока true, «ввод» висит (как SendInput, который не успевает).</summary>
        public volatile bool Hold;
        public void Send(IReadOnlyList<InputOp> ops)
        {
            while (Hold) Thread.Sleep(5);
            lock (Got)
                foreach (var o in ops)
                    Got.Add(o.Kind switch
                    {
                        Op.Move => $"move {o.X},{o.Y}",
                        Op.Button => $"btn {o.X} {(o.Down ? "down" : "up")}",
                        Op.Wheel => $"wheel {o.X}", Op.HWheel => $"hwheel {o.X}",
                        Op.Key => $"key {o.X:X2} {(o.Down ? "down" : "up")}",
                        _ => "char " + (char)o.X,
                    });
        }
        public List<string> Take() { lock (Got) { var l = Got.ToList(); Got.Clear(); return l; } }
    }

    /// <summary>
    /// Подставной ввод (настоящий SendInput не вызывается): движение и предел ±200, кнопки, колесо, сочетания, текст и пределы,
    /// автоотпускание при тишине и при конце сеанса, отказ без права, без защищённого канала, с засвеченным ключом и в игре с античитом;
    /// через проверочный сервер — вход по кабелю, отказ по Wi-Fi без шифрования, отпускание при обрыве соединения.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        var keepSink = Sink; var keepCautious = CautiousNow; var keepAllowed = CautiousAllowed; int keepSilence = SilenceMs;
        var keepKeys = KeysGuard; var keepPointer = PointerGuard; int keepCps = CharsPerSecond, keepQueue = MaxQueue;
        string keysBlock = null, pointerBlock = null;
        var fake = new Recorder();
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-input-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        IDisposable server = null;
        bool cautious = false, allowCautious = false;
        try
        {
            Sink = fake; CautiousNow = () => cautious; CautiousAllowed = () => allowCautious; SilenceMs = 400;
            // Окна — подставные (настоящее окно переднего плана и под курсором не читаются); ведро знаков — без предела, пока не проверяется.
            KeysGuard = () => keysBlock; PointerGuard = () => pointerBlock; CharsPerSecond = 1_000_000;
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            JsonElement J(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
            RemoteDevice Dev(PanelRight r, bool? exposed = false) => new() { Id = "in1", Name = "Тест", Rights = (int)r, Exposed = exposed };
            var conn = new object();
            var dev = Dev(PanelRight.Input);

            Check("без права — отказ", Start(conn, Dev(PanelRight.Buttons), true) != null && Controllers().Count == 0);
            Check("без защищённого канала — отказ со своей причиной", Start(conn, dev, false) is { } r1 && r1 != PanelRights.ExposedReason && r1 != L.T("Нет права на это действие."));
            Check("ключ засвечен — отказ", Start(conn, Dev(PanelRight.Input, true), true) == PanelRights.ExposedReason);
            cautious = true;
            Check("игра с античитом — по умолчанию отказ", Start(conn, dev, true) != null);
            allowCautious = true;
            Check("игра с античитом — разрешено на ПК", Start(conn, dev, true) == null);
            Stop(conn); cautious = false; allowCautious = false;
            Check("сообщение без сеанса не вводится", Handle(conn, dev, true, J("{\"t\":\"in\",\"m\":[5,5]}")) != null);

            // Минуты тачпада за день: подставное время.
            {
                var keepNow = Now; var t0 = new DateTime(2026, 5, 10, 12, 0, 0); var clock = t0;
                Now = () => clock;
                try
                {
                    touchDay = DateTime.MinValue; touchDone = TimeSpan.Zero;
                    var tc = new object();
                    Check("тачпад за день: пусто", TouchToday() == TimeSpan.Zero);
                    Start(tc, dev, true);
                    clock = t0.AddMinutes(3);
                    Check("тачпад за день: идущий сеанс учитывается", TouchToday() == TimeSpan.FromMinutes(3), TouchToday().ToString());
                    Stop(tc);
                    clock = t0.AddMinutes(10);
                    Check("тачпад за день: закрытый сеанс остался в сумме", TouchToday() == TimeSpan.FromMinutes(3), TouchToday().ToString());
                    Start(tc, dev, true); clock = t0.AddMinutes(12);
                    Check("тачпад за день: закрытый плюс идущий", TouchToday() == TimeSpan.FromMinutes(5), TouchToday().ToString());
                    Stop(tc);
                    clock = t0.AddDays(1);
                    Check("тачпад за день: на следующий день сумма с нуля", TouchToday() == TimeSpan.Zero);
                }
                finally { Now = keepNow; touchDay = DateTime.MinValue; touchDone = TimeSpan.Zero; Stop(conn); }
            }

            Check("сеанс начат", Start(conn, dev, true) == null && Controllers().SequenceEqual(new[] { "Тест" }));
            fake.Take();
            Handle(conn, dev, true, J("{\"t\":\"in\",\"m\":[500,-999]}"));
            Drain(1000);
            Check("смещение — не больше ±200 за сообщение", fake.Take().SequenceEqual(new[] { "move 200,-200" }));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"c\":\"l\",\"n\":2}"));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"w\":-240,\"hw\":99999}"));
            Drain(1000);
            Check("двойной щелчок и колесо (колесо в пределе)", fake.Take().SequenceEqual(new[] { "btn 0 down", "btn 0 up", "btn 0 down", "btn 0 up", "wheel -240", $"hwheel {MaxWheel}" }));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"k\":\"c\",\"mods\":[\"ctrl\",\"bad\"]}"));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"k\":\"rm -rf\"}"));
            Drain(1000);
            Check("сочетание Ctrl+C, неизвестное — пропущено", fake.Take().SequenceEqual(new[] { "key 11 down", "key 43 down", "key 43 up", "key 11 up" }));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"Hi\\nЁ\"}"));
            Drain(1000);
            Check("текст: знаки и перевод строки — Enter", fake.Take().SequenceEqual(new[] { "char H", "char i", "key 0D down", "key 0D up", "char Ё" }));
            // Запас знаков после прошлых проверок восполняется по времени (100 в секунду): ждём полный запас, иначе под нагрузкой
            // ПК проверка ловила 996–999 знаков вместо 1000. Отправка 1000 знаков под нагрузкой тоже бывает дольше секунды.
            Thread.Sleep(1100);
            Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"" + new string('a', MaxText + 50) + "\"}"));
            Drain(5000);
            Check("текст — не больше 1000 знаков за сообщение", fake.Take().Count == MaxText);
            Thread.Sleep(1100);
            for (int i = 0; i < 60; i++) Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"x\"}"));
            Drain(1000);
            Check("текст — не больше 50 сообщений в секунду", fake.Take().Count == TextsPerSecond);
            Thread.Sleep(1100);
            for (int i = 0; i < 260; i++) Handle(conn, dev, true, J("{\"t\":\"in\",\"m\":[1,0]}"));
            Drain(1000);
            var moved = fake.Take();
            int sum = moved.Sum(s => int.Parse(s.Split(' ')[1].Split(',')[0]));
            Check("не больше 200 сообщений в секунду, смещения складываются", sum == MessagesPerSecond && moved.Count <= MessagesPerSecond, $"{sum} в {moved.Count} движениях");
            Thread.Sleep(1100);

            Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"l\",\"d\":1}"));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"k\":\"shift\",\"d\":1}"));
            Drain(1000);
            Check("кнопка и клавиша зажаты", fake.Take().SequenceEqual(new[] { "btn 0 down", "key 10 down" }));
            for (int i = 0; i < 4; i++) { Thread.Sleep(150); Handle(conn, dev, true, J("{\"t\":\"in\",\"hb\":1}")); }
            Drain(500);
            Check("пока телефон на связи (hb) — держится", fake.Take().Count == 0);
            Thread.Sleep(SilenceMs + 2 * TickMs + 100);
            Drain(500);
            var rel = fake.Take();
            Check("тишина дольше предела при зажатом — всё отпущено", rel.Contains("btn 0 up") && rel.Contains("key 10 up") && rel.Count == 2, string.Join(",", rel));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"r\",\"d\":1}"));
            Drain(500); fake.Take();
            Stop(conn);
            Drain(500);
            Check("конец сеанса — зажатое отпущено", fake.Take().SequenceEqual(new[] { "btn 1 up" }) && Controllers().Count == 0);

            // Окно администратора или окно Пульс ПК: клавиши и текст (передний план), нажатия и колесо (под курсором) не идут; отпускания идут;
            // телефону — причина один раз.
            var warned = new List<string>();
            Action<object, string> onWarn = (c, r) => { if (c == conn) lock (warned) warned.Add(r); };
            Warned += onWarn;
            try
            {
                Start(conn, dev, true);
                fake.Take();
                keysBlock = "окно администратора";
                Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"secret\"}"));
                Handle(conn, dev, true, J("{\"t\":\"in\",\"k\":\"r\",\"mods\":[\"win\"]}"));
                Handle(conn, dev, true, J("{\"t\":\"in\",\"m\":[3,3]}"));
                Drain(1000);
                var got = fake.Take();
                Check("окно администратора впереди — текст и нажатия клавиш не идут, отпускания и движение идут",
                    !got.Any(x => x.StartsWith("char") || x.EndsWith(" down")) && got.Contains("key 5B up") && got.Contains("move 3,3"), string.Join(",", got));
                Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"again\"}"));
                Drain(1000);
                lock (warned) Check("причина телефону — один раз", warned.Count == 1 && warned[0] == "окно администратора", string.Join("|", warned));
                keysBlock = null;
                pointerBlock = "окно Пульс ПК";
                fake.Take();
                Handle(conn, dev, true, J("{\"t\":\"in\",\"c\":\"l\"}"));
                Handle(conn, dev, true, J("{\"t\":\"in\",\"w\":120}"));
                Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"ok\"}"));
                Drain(1000);
                got = fake.Take();
                Check("окно Пульс ПК под курсором — щелчок и колесо не идут, текст в обычное окно идёт",
                    !got.Contains("btn 0 down") && !got.Any(x => x.StartsWith("wheel")) && got.Contains("char o") && got.Contains("char k"), string.Join(",", got));
                pointerBlock = null;
                Handle(conn, dev, true, J("{\"t\":\"in\",\"c\":\"l\"}"));
                Drain(1000);
                Check("окно обычное — щелчок идёт", fake.Take().SequenceEqual(new[] { "btn 0 down", "btn 0 up" }));
                lock (warned) Check("новая причина — снова сказано", warned.Count == 2 && warned[1] == "окно Пульс ПК", string.Join("|", warned));
            }
            finally { Warned -= onWarn; keysBlock = pointerBlock = null; }

            // Отпускание (d:0) идёт мимо лимита — в нём берутся только поля отпускания.
            Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"l\",\"d\":1}"));
            Drain(500); fake.Take();
            Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"l\",\"d\":0,\"m\":[50,50],\"tx\":\"zz\",\"w\":120}"));
            Drain(500);
            Check("сообщение-отпускание: только отпускание", fake.Take().SequenceEqual(new[] { "btn 0 up" }));

            // Ведро знаков: всплеск 1000, дальше 100 в секунду — 5000 знаков подряд не проходят.
            Stop(conn); CharsPerSecond = 100;
            Thread.Sleep(1100);
            Start(conn, dev, true);
            fake.Take();
            var cutTold = new List<string>();
            Action<object, string> onCut = (c, r) => { if (c == conn) lock (cutTold) cutTold.Add(r); };
            Warned += onCut;
            try { for (int i = 0; i < 5; i++) Handle(conn, dev, true, J("{\"t\":\"in\",\"tx\":\"" + new string('b', MaxText) + "\"}")); }
            finally { Warned -= onCut; }
            Drain(1000);
            int chars = fake.Take().Count;
            Check("текст: ведро знаков — всплеск 1000, дальше около 100 в секунду", chars >= MaxText && chars <= MaxText + 50, chars.ToString());
            lock (cutTold) Check("текст обрезан — телефону один раз", cutTold.Count == 1 && cutTold[0] == L.T("Текст обрезан: за раз слишком много — остаток отправьте чуть позже."), string.Join("|", cutTold));
            Check("процесс окна не узнался — ввод не пускается (окно не существует)", GuardWindow(new IntPtr(0x7FFFFFF0)) != null && GuardWindow(IntPtr.Zero) == null);
            CharsPerSecond = 1_000_000;

            // Ввод не успевает уходить — очередь не растёт сверх предела, отпускание проходит.
            MaxQueue = 40;
            Thread.Sleep(1100);
            Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"r\",\"d\":1}"));
            Drain(500); fake.Take();
            fake.Hold = true;
            Handle(conn, dev, true, J("{\"t\":\"in\",\"m\":[1,1]}"));
            Thread.Sleep(100);                       // поток ввода взял пачку и «висит»
            for (int i = 0; i < 100; i++) Handle(conn, dev, true, J("{\"t\":\"in\",\"k\":\"a\"}"));
            Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"r\",\"d\":0}"));
            int queued;
            lock (Gate) queued = queue.Count;
            fake.Hold = false;
            Drain(1000);
            var got2 = fake.Take();
            Check("очередь — не больше предела, отпускание прошло", queued <= MaxQueue + 1 && got2.Contains("btn 1 up"), queued + " в очереди");
            MaxQueue = keepQueue;
            Stop(conn);

            // Права сняли посреди сеанса: следующее сообщение не вводится, сеанс кончается, телефону — причина.
            string endedReason = null;
            Action<object, string> onEnd = (c, r) => { if (c == conn) endedReason = r; };
            Ended += onEnd;
            try
            {
                Start(conn, dev, true);
                Handle(conn, dev, true, J("{\"t\":\"in\",\"b\":\"l\",\"d\":1}"));
                Drain(500); fake.Take();
                Revalidate(conn, Dev(PanelRight.Buttons), true);
                Drain(500);
                Check("право сняли — сеанс кончен, кнопка отпущена, телефону причина", fake.Take().SequenceEqual(new[] { "btn 0 up" }) && endedReason != null && Controllers().Count == 0);
                Start(conn, dev, true);
                cautious = true;
                Thread.Sleep(3 * TickMs + 100);
                Check("началась игра с античитом — сеанс кончен", Controllers().Count == 0 && endedReason != null);
                cautious = false;
            }
            finally { Ended -= onEnd; }

            // Через проверочный сервер: по кабелю (127.0.0.1) — ввод доходит; обрыв — отпускание; по Wi-Fi без шифрования — отказ.
            string with = PanelSocket.TestPhone("С тачпадом"), wifi = PanelSocket.TestPhone("По Wi-Fi", secure: false);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "С тачпадом").Id, (int)PanelRight.Input);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "По Wi-Fi").Id, (int)PanelRight.Input);
            const string key = "inputtestkey";
            server = PhoneServer.TestServer(key, out int port);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://127.0.0.1:{port}";
            Task.Run(async () =>
            {
                var c = await PanelHub.TestClient.Login(uri, origin, with);
                try
                {
                    await c.Wait(e => e.GetProperty("t").GetString() == "state", 3000);
                    await c.Say(new { t = "in", m = new[] { 3, 4 } });
                    await Task.Delay(200);
                    await c.Say(new { t = "cmd", id = 1, op = "input.start", args = new { } });
                    var ack = await c.Wait(e => e.GetProperty("t").GetString() == "ack", 3000);
                    Check("по кабелю — сеанс начат", ack?.GetRawText().Contains("\"ok\":true") == true, ack?.GetRawText() ?? "");
                    var off = c.All(e => e.GetProperty("t").GetString() == "patch" && e.GetProperty("topic").GetString() == "input");
                    Check("ввод без сеанса — телефону причина (patch input)", off.Count == 1);
                    fake.Take();
                    await c.Say(new { t = "in", m = new[] { 7, 8 } });
                    await c.Say(new { t = "in", b = "l", d = 1 });
                    await Task.Delay(300);
                    Drain(500);
                    Check("по кабелю — движение и кнопка дошли", fake.Take().SequenceEqual(new[] { "move 7,8", "btn 0 down" }));
                }
                finally { c.Drop(); }
                await Task.Delay(500);
                Drain(500);
                Check("обрыв соединения — кнопка отпущена, сеанса нет", fake.Take().SequenceEqual(new[] { "btn 0 up" }) && Controllers().Count == 0);

                PanelSocket.TestNotLoopback = true;
                try
                {
                    var w = await PanelHub.TestClient.Login(uri, origin, wifi);
                    try
                    {
                        await w.Wait(e => e.GetProperty("t").GetString() == "state", 3000);
                        await w.Say(new { t = "cmd", id = 2, op = "input.start", args = new { } });
                        var ack = await w.Wait(e => e.GetProperty("t").GetString() == "ack", 3000);
                        string raw = ack?.GetRawText() ?? "";
                        Check("по Wi-Fi без шифрования — отказ", raw.Contains("\"ok\":false") && Controllers().Count == 0, raw);
                        fake.Take();
                        await w.Say(new { t = "in", m = new[] { 9, 9 } });
                        await Task.Delay(200);
                        Drain(300);
                        Check("по Wi-Fi без шифрования — ввод не доходит", fake.Take().Count == 0);
                    }
                    finally { w.Drop(); }
                }
                finally { PanelSocket.TestNotLoopback = false; }
            }).Wait(30000);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            try { server?.Dispose(); } catch { }
            lock (Gate) { sessions.Clear(); queue.Clear(); touchDay = DateTime.MinValue; }
            Drain(300);
            Sink = keepSink; CautiousNow = keepCautious; CautiousAllowed = keepAllowed; SilenceMs = keepSilence;
            KeysGuard = keepKeys; PointerGuard = keepPointer; CharsPerSecond = keepCps; MaxQueue = keepQueue; fake.Hold = false;
            PanelSocket.TestNotLoopback = false;
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
