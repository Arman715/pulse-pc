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
            Remote.Note(dev.Name, L.F("«{0}»: {1}", b.Label, Fmt.Plural(steps.Count, "шаг", "шага", "шагов")));
            return new Result(true, L.F("Запущено: {0}", Fmt.Plural(steps.Count, "шаг", "шага", "шагов")));
        }
        try
        {
            string text = Do(d);
            Remote.Note(dev.Name, $"«{b.Label}»" + (string.IsNullOrEmpty(text) ? "" : ": " + text));
            return new Result(true, text);
        }
        catch (Exception ex)
        {
            Log.Error("пульт: кнопка " + b.Label, ex);
            return new Result(false, L.T("Не получилось — подробности в журнале программы."));
        }
    }

    /// <summary>Одно действие. Возвращает короткий итог для телефона.</summary>
    private static string Do(RemoteDo d)
    {
        if (DryRun != null) { DryRun.Add(d.Kind + ":" + d.Name + d.App + string.Join("+", d.Keys) + d.Url); return "ok"; }
        var host = Remote.Host;
        switch (d.Kind)
        {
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
                using (Process.Start(new ProcessStartInfo(d.Url) { UseShellExecute = true })) { }
                return "";
            case "app":
                var app = Remote.Apps().FirstOrDefault(a => a.Id == d.App) ?? throw new InvalidOperationException("программы нет в списке");
                if (app.Game) GameLibrary.Launch(new GameEntry { Title = app.Name, Target = app.Target, Arguments = app.Args });
                else using (Process.Start(new ProcessStartInfo(app.Target) { UseShellExecute = true })) { }
                return L.F("запущено: {0}", app.Name);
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
        return s;
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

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

    // ================================================================== звук (Core Audio)
    private static class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class Enumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr n);
            int UnregisterControlChangeNotify(IntPtr n);
            int GetChannelCount(out uint c);
            int SetMasterVolumeLevel(float db, ref Guid ctx);
            int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            int GetMasterVolumeLevel(out float db);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
            int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
            int GetChannelVolumeLevel(uint ch, out float db);
            int GetChannelVolumeLevelScalar(uint ch, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
            int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
            int GetSessionEnumerator(out IAudioSessionEnumerator e);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int n);
            int GetSession(int i, out IAudioSessionControl2 s);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int GetState(out int s);
            int GetDisplayName(out IntPtr n);
            int SetDisplayName(string n, ref Guid c);
            int GetIconPath(out IntPtr p);
            int SetIconPath(string p, ref Guid c);
            int GetGroupingParam(out Guid g);
            int SetGroupingParam(ref Guid g, ref Guid c);
            int RegisterAudioSessionNotification(IntPtr n);
            int UnregisterAudioSessionNotification(IntPtr n);
            int GetSessionIdentifier(out IntPtr s);
            int GetSessionInstanceIdentifier(out IntPtr s);
            int GetProcessId(out uint pid);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float level, ref Guid ctx);
            int GetMasterVolume(out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        private static T Activate<T>(bool capture) where T : class
        {
            var en = (IMMDeviceEnumerator)new Enumerator();
            if (en.GetDefaultAudioEndpoint(capture ? 1 : 0, 1, out var dev) != 0 || dev == null) return null;
            var iid = typeof(T).GUID;
            return dev.Activate(ref iid, 23, IntPtr.Zero, out object o) == 0 ? o as T : null;
        }

        public static bool? Muted(bool capture)
        {
            var v = Activate<IAudioEndpointVolume>(capture);
            return v != null && v.GetMute(out bool m) == 0 ? m : null;
        }

        /// <summary>Переключить «без звука». Возвращает новое состояние (true — выключен).</summary>
        public static bool ToggleMute(bool capture)
        {
            var v = Activate<IAudioEndpointVolume>(capture) ?? throw new InvalidOperationException(capture ? "нет микрофона" : "нет устройства вывода");
            v.GetMute(out bool m);
            var g = Guid.Empty;
            Marshal.ThrowExceptionForHR(v.SetMute(!m, ref g));
            return !m;
        }

        public static int Step(float delta)
        {
            var v = Activate<IAudioEndpointVolume>(false) ?? throw new InvalidOperationException("нет устройства вывода");
            v.GetMasterVolumeLevelScalar(out float now);
            float next = Math.Clamp(now + delta, 0f, 1f);
            var g = Guid.Empty;
            Marshal.ThrowExceptionForHR(v.SetMasterVolumeLevelScalar(next, ref g));
            return (int)Math.Round(next * 100);
        }

        /// <summary>Громкость всех звуковых сеансов программы (по имени процесса). Возвращает, сколько сеансов изменено.</summary>
        public static int SetAppVolume(string process, float level)
        {
            var mgr = Activate<IAudioSessionManager2>(false) ?? throw new InvalidOperationException("нет устройства вывода");
            Marshal.ThrowExceptionForHR(mgr.GetSessionEnumerator(out var en));
            en.GetCount(out int count);
            int changed = 0;
            for (int i = 0; i < count; i++)
            {
                if (en.GetSession(i, out var s) != 0 || s == null) continue;
                if (s.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                string name;
                try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { continue; }
                if (!string.Equals(name, process, StringComparison.OrdinalIgnoreCase) && !name.StartsWith(process, StringComparison.OrdinalIgnoreCase)) continue;
                if (s is ISimpleAudioVolume vol)
                {
                    var g = Guid.Empty;
                    if (vol.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref g) == 0) changed++;
                }
            }
            return changed;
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
        var keepApps = Remote.TestApps;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; DryRun = new List<string>();
            Remote.TestApps = new() { new Remote.AppItem("s:abc", "Discord", "start", @"C:\x\Discord.lnk", "", false), new Remote.AppItem("g:def", "PUBG", "game", "steam://rungameid/578080", "", true) };

            // Подключение: без «Разрешить» ключа нет; ключ отдаётся один раз; чужой ключ не пускает.
            string id = Remote.RequestPair("Pixel 8", "android", "192.168.1.5");
            Check("подключение: запрос принят", id != null && Remote.PairState(id).State == "wait");
            Check("подключение: без разрешения нет доступа", Remote.Handle("GET", "b", "", "", "192.168.1.5").Code == 401);
            Remote.Approve(id);
            var (state, token) = Remote.PairState(id);
            Check("подключение: после «Разрешить» — ключ", state == "ok" && token?.Length >= 40);
            Check("подключение: ключ отдаётся один раз", Remote.PairState(id).State == "gone");
            Check("ключ пускает, чужой — нет", Remote.Handle("GET", "b", token, "", "x").Code == 200 && Remote.Handle("GET", "b", token + "x", "", "x").Code == 401);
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
            Check("сохранить чужие кнопки без ключа нельзя", Remote.Handle("POST", "b", "", "{}", "x").Code == 401);

            // Нажатия: выключение — только с подтверждением; ничего настоящего не выполняется (DryRun).
            Remote.SaveBoard(b);
            var off = Remote.Handle("POST", "a", token, "{\"button\":\"off\"}", "x");
            Check("выключение без подтверждения не выполняется", DryRun.Count == 0 && System.Text.Encoding.UTF8.GetString(off.Body).Contains("\"confirm\":true"));
            Remote.Handle("POST", "a", token, "{\"button\":\"off\",\"confirm\":true}", "x");
            Check("с подтверждением — выполняется", DryRun.Contains("pc:off"));
            Check("неизвестная кнопка — 404", Remote.Handle("POST", "a", token, "{\"button\":\"nope\"}", "x").Code == 404);
            int ok = 0; for (int i = 0; i < 8; i++) if (Remote.Handle("POST", "a", token, "{\"button\":\"pre\"}", "x").Code == 200) ok++;
            Check("не больше 5 нажатий в секунду", ok <= 5);

            // Выключено — ничего не отвечает, кроме страницы.
            Remote.testOn = false;
            Check("управление выключено — команды не принимаются", Remote.Handle("GET", "b", token, "", "x").Code == 403 && Remote.Handle("GET", "r", "", "", "x").Code == 200);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            DryRun = null; Remote.testOn = false; Remote.TestFolder = null; Remote.TestApps = keepApps;
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
