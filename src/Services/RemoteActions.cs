using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PulsePC.Services;

/// <summary>
/// Выполнение кнопок пульта. Только виды из Remote.Validate: функции программы, звук и медиа, сочетания клавиш, программа
/// из списка компьютера, сайт, блокировка, сон, выключение и таймер. Сон и выключение — только с подтверждением на телефоне;
/// выключение идёт через «shutdown /s /t 30» — Windows показывает предупреждение, «Отменить таймер» или «shutdown /a» его снимают.
/// </summary>
public static class RemoteActions
{
    public sealed record Result(bool Ok, string Text, bool NeedConfirm = false);

    private static DateTime timerUntil = DateTime.MinValue;
    public static int? TimerLeftMinutes() => timerUntil > DateTime.Now ? (int)Math.Ceiling((timerUntil - DateTime.Now).TotalMinutes) : null;

    /// <summary>Действия, которые на самом деле ничего не делают, — для самопроверки (там ничего не должно сработать).</summary>
    internal static List<string> DryRun;

    public static Result Run(RemoteButton b, RemoteDevice dev, bool confirmed)
    {
        var d = b.Do;
        if (d.Kind == "pc" && d.Name is "sleep" or "off" && !confirmed)
            return new Result(false, d.Name == "off" ? L.T("Выключить компьютер?") : L.T("Перевести компьютер в сон?"), true);
        if (d.Kind == "folder" || d.Kind == "none") return new Result(true, "");
        if (d.Kind == "macro")
        {
            // Шаги по очереди в фоне, с паузой: программам нужно время открыться.
            var steps = d.Steps.ToList();
            Task.Run(() =>
            {
                foreach (var s in steps) { try { Do(s); } catch (Exception ex) { Log.Error("пульт: шаг цепочки", ex); } Thread.Sleep(600); }
            });
            Remote.Note(dev.Name, $"«{b.Label}»", Fmt.Plural(steps.Count, "шаг", "шага", "шагов"), Remote.EntryKind.Done, Remote.ActKind.Button);
            return new Result(true, L.F("Запущено: {0}", Fmt.Plural(steps.Count, "шаг", "шага", "шагов")));
        }
        try
        {
            string text = Do(d);
            Remote.Note(dev.Name, $"«{b.Label}»", text, Remote.EntryKind.Done, d.Kind == "pc" && d.Name is "sleep" or "off" ? Remote.ActKind.Power : Remote.ActKind.Button);
            return new Result(true, text);
        }
        catch (Exception ex)
        {
            Log.Error("пульт: кнопка " + b.Label, ex);
            Remote.Note(dev.Name, $"«{b.Label}»", L.T("не получилось"), Remote.EntryKind.Refused, d.Kind == "pc" && d.Name is "sleep" or "off" ? Remote.ActKind.Power : Remote.ActKind.Button);
            return new Result(false, L.T("Не получилось — подробности в журнале программы."));
        }
    }

    /// <summary>Одно действие. Возвращает короткий итог для телефона.</summary>
    private static string Do(RemoteDo d)
    {
        if (DryRun != null)
        {
            DryRun.Add(d.Kind + ":" + d.Name + d.App + string.Join("+", d.Keys) + d.Url);
            if (d.Kind is "url" or "app")
            {
                // Тот же путь, что при настоящем нажатии, только Проводник не вызывается: в DryRun видно, чем открылось бы.
                var keep = GameLibrary.DryRun;
                GameLibrary.DryRun = DryRun;
                try { Open(d); } catch (Exception) { /* проверка: программы нет или адрес не разобрался — ничего не запускается */ } finally { GameLibrary.DryRun = keep; }
            }
            return "ok";
        }
        var host = Remote.Host;
        switch (d.Kind)
        {
            case "obs":
                return Obs.Run(d.Name, d.Scene);
            case "pulse":
                switch (d.Name)
                {
                    case "overlay":
                        bool ov = !Overlay.Enabled;
                        host?.Ui(() => Overlay.SetEnabled(ov));
                        return ov ? L.T("оверлей включён") : L.T("оверлей выключен");
                    case "record":
                        bool rec = !(host?.Settings.RecordFps ?? false);
                        host?.Ui(() => Remote.SetRecordFps?.Invoke(rec));
                        return rec ? L.T("запись FPS включена") : L.T("запись FPS выключена");
                    case "beforegame":
                        // С телефона закрываются только известные тяжёлые программы (браузеры и подобные) и так же вежливо,
                        // как кнопкой на компьютере: программа, которая спрашивает «сохранить?», не закрывается.
                        var known = GameApps.Scan().Where(GameApps.Known).ToList();
                        foreach (var item in known) GameApps.Close(item);
                        return known.Count == 0 ? L.T("закрывать нечего") : L.F("закрыто: {0}", string.Join(", ", known.Select(k => k.Title)));
                    case "freemem":
                        if (host?.Admin != true) return L.T("нужны права администратора");
                        var feed = host.GameFeed();
                        var r = MemoryBoost.Boost(true, feed?.Pid ?? 0, feed?.Game ?? "", false);
                        return MemoryBoost.Describe(r);
                    case "powermax":
                        if (host == null) return "";
                        bool max = PowerAuto.ModeOf(host.Settings) != PowerAuto.ModeAlways;
                        // С телефона на батарее «всегда максимальное» не включается: ноутбук не должен сесть за час без ведома человека.
                        if (max && PowerAuto.OnBattery()) return L.T("на батарее питание не повышаем — подключите зарядку");
                        string err = null;
                        host.Ui(() => err = PowerAuto.SetMode(host, max ? PowerAuto.ModeAlways : PowerAuto.ModeGame));
                        return max ? L.T("питание на максимуме") : L.T("питание — максимум только в играх");
                }
                break;
            case "sound":
                switch (d.Name)
                {
                    case "mic": return Audio.ToggleMute(capture: true) ? L.T("микрофон выключен") : L.T("микрофон включён");
                    case "mute": return Audio.ToggleMute(capture: false) ? L.T("звук выключен") : L.T("звук включён");
                    case "volup": return L.F("громкость {0} %", Audio.Step(+0.05f));
                    case "voldown": return L.F("громкость {0} %", Audio.Step(-0.05f));
                    case "output": AudioDevices.SwitchNext(); return L.T("устройство переключено");
                    case "play": Keys.Tap(0xB3); return "";
                    case "next": Keys.Tap(0xB0); return "";
                    case "prev": Keys.Tap(0xB1); return "";
                    case "appvol":
                        int n = Audio.SetAppVolume(d.App, d.Level / 100f);
                        return n > 0 ? L.F("{0}: {1} %", d.App, d.Level) : L.F("«{0}» сейчас не играет звук", d.App);
                }
                break;
            case "keys":
                Keys.Combo(d.Keys.Select(k => Remote.KeyCodes[k]).ToList());
                return string.Join("+", d.Keys);
            case "url":
            case "app":
                return Open(d);
            case "pc":
                switch (d.Name)
                {
                    case "lock": if (!LockWorkStation()) throw new InvalidOperationException("LockWorkStation"); return L.T("заблокирован");
                    case "sleep": SetSuspendState(false, false, false); return L.T("сон");
                    case "off": Shutdown("/s /t 30 /c \"" + L.T("Пульс ПК: выключение с телефона. Отменить: shutdown /a") + "\""); timerUntil = DateTime.Now.AddSeconds(30); return L.T("выключение через 30 секунд");
                    case "timer": Shutdown($"/s /t {d.Minutes * 60}"); timerUntil = DateTime.Now.AddMinutes(d.Minutes); return L.F("выключение через {0}", Fmt.Plural(d.Minutes, "минуту", "минуты", "минут"));
                    case "timercancel": Shutdown("/a"); timerUntil = DateTime.MinValue; return L.T("таймер отменён");
                }
                break;
        }
        throw new InvalidOperationException("неизвестное действие " + d.Kind + ":" + d.Name);
    }

    /// <summary>
    /// Сайт или программа — через Проводник, с правами пользователя: сама программа работает от администратора,
    /// и прямой Process.Start передал бы эти права всему, что открыто с телефона. Адрес — в экранированном виде
    /// (AbsoluteUri): кавычка или пробел из адреса не попадут в командную строку Проводника.
    /// </summary>
    private static string Open(RemoteDo d)
    {
        if (d.Kind == "url")
        {
            GameLibrary.OpenAsUser(new Uri(d.Url).AbsoluteUri);
            return "";
        }
        var app = AppCatalog.Find(d.App) ?? throw new InvalidOperationException("программы нет в списке");
        AppCatalog.Launch(app);
        return L.F("запущено: {0}", app.Name);
    }

    private static void Shutdown(string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args) { UseShellExecute = false, CreateNoWindow = true });
        p?.WaitForExit(5000);
    }

    /// <summary>Состояния переключателей для подсветки кнопок.</summary>
    public static Dictionary<string, bool> States()
    {
        var host = Remote.Host;
        var s = new Dictionary<string, bool>();
        try { s["pulse:overlay"] = Overlay.Enabled; } catch { }
        try { if (host != null) s["pulse:record"] = host.Settings.RecordFps; } catch { }
        try { if (host != null) s["pulse:powermax"] = PowerAuto.ModeOf(host.Settings) == PowerAuto.ModeAlways; } catch { }
        try { if (Audio.Muted(capture: true) is bool m) s["sound:mic"] = !m; } catch { }
        try { if (Audio.Muted(capture: false) is bool m2) s["sound:mute"] = m2; } catch { }
        s["pc:timer"] = TimerLeftMinutes() != null;
        try
        {
            var o = Obs.Status();
            if (o.Connected)
            {
                s["obs:stream"] = o.Streaming; s["obs:record"] = o.Recording; s["obs:clip"] = o.Replay;
                foreach (var name in o.Scenes) s["obs:scene:" + name] = name == o.Scene;
            }
        }
        catch { }
        return s;
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

    /// <summary>Медиаклавиша (0xB3 играть/пауза, 0xB0 следующий, 0xB1 предыдущий): запасной путь «Сейчас играет» (PanelMedia).</summary>
    internal static void MediaKey(int vk) => Keys.Tap(vk);

    // ================================================================== клавиши
    private static class Keys
    {
        [StructLayout(LayoutKind.Sequential)] private struct Input { public int Type; public KeybdInput Ki; public long Pad; }
        [StructLayout(LayoutKind.Sequential)] private struct KeybdInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, Input[] inputs, int size);
        private const uint KeyUp = 0x0002, Extended = 0x0001;
        private static readonly HashSet<int> ExtendedKeys = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x6F, 0xB0, 0xB1, 0xB3 };

        private static Input Key(int vk, bool up) => new()
        {
            Type = 1,
            Ki = new KeybdInput { Vk = (ushort)vk, Flags = (up ? KeyUp : 0) | (ExtendedKeys.Contains(vk) ? Extended : 0) },
        };

        public static void Tap(int vk) => Send(new[] { Key(vk, false), Key(vk, true) });

        /// <summary>Нажать по порядку и отпустить в обратном (Ctrl+Shift+F9).</summary>
        public static void Combo(List<int> vks)
        {
            var list = vks.Select(v => Key(v, false)).Concat(Enumerable.Reverse(vks).Select(v => Key(v, true))).ToArray();
            Send(list);
        }

        private static void Send(Input[] list)
        {
            if (SendInput((uint)list.Length, list, Marshal.SizeOf<Input>()) != list.Length)
                throw new InvalidOperationException("SendInput: " + Marshal.GetLastWin32Error());
        }
    }

    // ================================================================== звук (через AudioWorker)
    // Тот же поток звука и те же каналы, что у панели: кнопка микрофона глушит микрофон «для связи», если он отличается
    // от основного (через него говорят Discord и игры), а не микрофон роли «мультимедиа».
    private static class Audio
    {
        private static AudioChannel Channel(string ch)
        {
            var s = AudioWorker.State();
            return ch == "mic" ? s.Channels.FirstOrDefault(c => c.Ch == "mic:comms") ?? s.Channels.FirstOrDefault(c => c.Ch == "mic:console")
                               : s.Channels.FirstOrDefault(c => c.Ch == ch);
        }

        public static bool? Muted(bool capture) => Channel(capture ? "mic" : "out")?.Muted;

        /// <summary>Переключить «без звука». Возвращает новое состояние (true — выключен).</summary>
        public static bool ToggleMute(bool capture)
        {
            string ch = capture ? "mic" : "out";
            var c = Channel(ch) ?? throw new InvalidOperationException(capture ? L.T("нет микрофона") : L.T("нет устройства вывода"));
            string error = AudioWorker.MuteNow(ch, !c.Muted);
            if (error != null) throw new InvalidOperationException(error);
            return !c.Muted;
        }

        public static int Step(float delta)
        {
            var c = Channel("out") ?? throw new InvalidOperationException(L.T("нет устройства вывода"));
            double next = Math.Clamp(c.Level + delta, 0, 1);
            AudioWorker.Set("out", next);
            return (int)Math.Round(next * 100);
        }

        /// <summary>Громкость программы по имени процесса (как раньше: имя или его начало). Возвращает, сколько каналов изменено.</summary>
        public static int SetAppVolume(string process, float level)
        {
            if (string.IsNullOrEmpty(process)) return 0;
            var hit = AudioWorker.State().Channels.Where(c => c.Ch.StartsWith("app:", StringComparison.Ordinal) && !c.Silent && c.IconId.StartsWith("p:", StringComparison.Ordinal)
                && c.IconId[2..].StartsWith(process, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var c in hit) AudioWorker.Set(c.Ch, Math.Clamp(level, 0f, 1f));
            return hit.Count;
        }
    }

    // ================================================================== самопроверка
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-remote-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        IDisposable apps = null;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; DryRun = new List<string>();
            apps = AppCatalog.UseForTest(new[] { new AppEntry("s:abc", "Discord", "start", @"C:\x\Discord.lnk", "", ""), new AppEntry("g:def", "PUBG", "game", "steam://rungameid/578080", "", "") });

            // Подключение: без «Разрешить» ключа нет; ключ отдаётся один раз; чужой ключ не пускает.
            string id = Remote.RequestPair("Pixel 8", "android", "192.168.1.5", out string code);
            Check("подключение: запрос принят, у него код из 4 цифр", id != null && Remote.PairState(id).State == "wait" && code is { Length: 4 } && code.All(char.IsAsciiDigit)
                && Remote.Pending().Single(p => p.Id == id).Code == code);
            Check("подключение: без разрешения нет доступа", Remote.Authorize("") == null && Remote.Handle("GET", "obs/shot", "", "", "192.168.1.5").Code == 401);
            Remote.Approve(id);
            var (state, token) = Remote.PairState(id);
            Check("подключение: после «Разрешить» — ключ", state == "ok" && token?.Length >= 40);
            Check("подключение: ключ отдаётся один раз", Remote.PairState(id).State == "gone");
            Check("ключ пускает, чужой — нет", Remote.Authorize(token)?.Id == id && Remote.Authorize(token + "x") == null && Remote.Handle("GET", "obs/shot", token + "x", "", "x").Code == 401);
            Check("на компьютере хранится не ключ, а отпечаток", !File.ReadAllText(Path.Combine(dir, "remote-devices.json")).Contains(token));
            string id2 = Remote.RequestPair("Чужой", "browser", "192.168.1.9");
            Remote.Reject(id2);
            Check("отклонённый запрос ключа не получает", Remote.PairState(id2) is { State: "no", Token: null });

            // Кнопки: проверка на компьютере.
            var b = Remote.DefaultBoard();
            Check("кнопки по умолчанию проходят проверку", Remote.Validate(b) == null);
            RemoteBoard With(RemoteDo d) { var x = Remote.DefaultBoard(); x.Pages[0].Buttons.Add(new RemoteButton { Id = "t1", Label = "T", Color = "ink", Do = d }); return x; }
            Check("путь к программе с телефона не принимается", Remote.Validate(With(new RemoteDo { Kind = "app", App = @"C:\Windows\System32\cmd.exe" })) != null);
            Check("программа из списка компьютера принимается", Remote.Validate(With(new RemoteDo { Kind = "app", App = "s:abc" })) == null);
            Check("сайт — только http/https", Remote.Validate(With(new RemoteDo { Kind = "url", Url = "file:///C:/Windows" })) != null
                && Remote.Validate(With(new RemoteDo { Kind = "url", Url = "javascript:alert(1)" })) != null
                && Remote.Validate(With(new RemoteDo { Kind = "url", Url = "https://twitch.tv" })) == null);
            Check("клавиши — из списка, без одних модификаторов", Remote.Validate(With(new RemoteDo { Kind = "keys", Keys = new() { "ctrl", "f9" } })) == null
                && Remote.Validate(With(new RemoteDo { Kind = "keys", Keys = new() { "ctrl", "alt" } })) != null
                && Remote.Validate(With(new RemoteDo { Kind = "keys", Keys = new() { "notakey" } })) != null);
            Check("выключение нельзя спрятать в цепочку", Remote.Validate(With(new RemoteDo { Kind = "macro", Steps = new() { new RemoteDo { Kind = "pc", Name = "off" } } })) != null);
            Check("неизвестный вид действия не принимается", Remote.Validate(With(new RemoteDo { Kind = "shell", Name = "rm" })) != null);

            // Прежние адреса b, a, apps, mix убраны: кнопки, нажатия и звук — только через панель (PanelHub, права там).
            // Оставшийся снимок OBS требует право «OBS»: без него — 403 (с правом не проверяется — пошёл бы запрос к OBS).
            string Tok(string devId, int? rights)
            {
                string t = "test-token-" + devId + "-0123456789abcdef0123456789";
                Remote.TestAddDevice(new RemoteDevice { Id = devId, Name = devId, Kind = "android", Rights = rights,
                    TokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(t))) });
                return t;
            }
            string none = Tok("r0", 0), btns = Tok("r1", (int)PanelRight.Buttons);
            Check("прежние адреса b, a, apps, mix не отвечают (404) и ничего не выполняют",
                new[] { ("GET", "b"), ("POST", "b"), ("POST", "a"), ("GET", "apps"), ("GET", "mix"), ("POST", "mix") }
                    .All(x => Remote.Handle(x.Item1, x.Item2, btns, "{\"button\":\"pre\",\"set\":\"none\"}", "x").Code == 404) && DryRun.Count == 0);
            Check("снимок OBS без права «OBS» — 403", Remote.Handle("GET", "obs/shot", none, "", "x").Code == 403 && Remote.Handle("GET", "obs/shot", btns, "", "x").Code == 403);

            // Нажатия: выключение — только с подтверждением; ничего настоящего не выполняется (DryRun).
            var dev = Remote.Devices().Single(d => d.Id == id);
            var offButton = b.Pages.SelectMany(p => p.Buttons).Single(x => x.Id == "off");
            var off = Run(offButton, dev, false);
            Check("выключение без подтверждения не выполняется", DryRun.Count == 0 && off.NeedConfirm && !off.Ok);
            Run(offButton, dev, true);
            Check("с подтверждением — выполняется", DryRun.Contains("pc:off"));
            DryRun.Clear();
            var pre = b.Pages.SelectMany(p => p.Buttons).Single(x => x.Id == "pre");
            Check("обычная кнопка выполняется сразу", Run(pre, dev, false).Ok && DryRun.Contains("pulse:beforegame"));

            // Выключено — ни сопряжения, ни входа по ключу.
            Remote.testOn = false;
            Check("управление выключено — сопряжение (403) и вход по ключу не принимаются", Remote.Handle("POST", "pair", "", "{}", "x").Code == 403 && Remote.RequestPair("Ещё", "browser", "x") == null && Remote.Authorize(token) == null);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            DryRun = null; Remote.testOn = false; Remote.TestFolder = null; apps?.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
