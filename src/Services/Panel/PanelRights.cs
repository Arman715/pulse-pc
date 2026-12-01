namespace PulsePC.Services;

/// <summary>Права телефона на панель. Хранятся числом в списке телефонов (Remote).</summary>
[Flags]
public enum PanelRight
{
    None = 0,
    /// <summary>Кнопки: программы, ссылки, клавиши, макросы, действия компьютера.</summary>
    Buttons = 1,
    /// <summary>Громкость, микрофон, вывод звука, звуковые кнопки.</summary>
    Sound = 2,
    /// <summary>Что играет и управление плеером.</summary>
    Media = 4,
    /// <summary>OBS: эфир, запись, сцены, звук.</summary>
    Obs = 8,
    /// <summary>Тачпад и клавиатура телефона.</summary>
    Input = 16,
    /// <summary>Список задач компьютера.</summary>
    Tasks = 32,
    /// <summary>Файлы компьютера.</summary>
    Files = 64,
    /// <summary>Буфер обмена.</summary>
    Clipboard = 128,
}

/// <summary>
/// Права по телефонам: у каждого телефона свой набор. Опасные права (тачпад и клавиатура, диспетчер задач, файлы, буфер обмена)
/// действуют только по защищённому каналу. Новый телефон — без прав; телефон пульта, подключённый до обновления
/// (в файле нет поля), получает то, что у него было: кнопки, звук, медиа, OBS.
/// </summary>
public static class PanelRights
{
    /// <summary>Опасные права: только по защищённому каналу и с незасвеченным ключом. Диспетчер задач — тоже (завершение процессов).</summary>
    public const PanelRight SecureOnly = PanelRight.Input | PanelRight.Tasks | PanelRight.Files | PanelRight.Clipboard;
    public const PanelRight Migrated = PanelRight.Buttons | PanelRight.Sound | PanelRight.Media | PanelRight.Obs;

    /// <summary>Права телефона. Нет поля в файле (null) — телефон подключён до обновления: Migrated.</summary>
    public static PanelRight Of(RemoteDevice d) => d?.Rights is int r ? (PanelRight)r : d == null ? PanelRight.None : Migrated;

    /// <summary>
    /// Можно ли телефону это действие: право есть, а опасное — только по защищённому каналу и только если ключ телефона
    /// не проходил по сети без шифрования (Exposed; снимается заменой ключа при входе по кабелю или TLS).
    /// </summary>
    public static bool Allowed(RemoteDevice d, PanelRight need, bool secureChannel)
    {
        if ((Of(d) & need) != need) return false;
        // Exposed == null (ключ ещё не забран или телефон до обновления) — как засвеченный, как и в GrantRefusal.
        return (need & SecureOnly) == 0 || (secureChannel && d?.Exposed == false);
    }

    /// <summary>
    /// Почему действие телефону нельзя (null — можно, как Allowed): нет права, опасное право не по защищённому каналу
    /// или ключ телефона видели в открытой сети. Текст — телефону, понятный человеку.
    /// </summary>
    public static string Refusal(RemoteDevice d, PanelRight need, bool secureChannel)
    {
        if (Allowed(d, need, secureChannel)) return null;
        if ((Of(d) & need) != need) return L.T("Нет права на это действие.");
        if (!secureChannel) return L.T("Это только по кабелю или в приложении с шифрованием: по Wi-Fi без шифрования нельзя.");
        return ExposedReason;
    }

    public static void Set(string deviceId, PanelRight rights) => Remote.ChangeRights(deviceId, (PanelRight)AllBits, rights);

    private const int AllBits = 0xFF;

    /// <summary>Почему опасные права этому телефону сейчас не включить (для раздела и редактора).</summary>
    public static string ExposedReason => L.T("ключ этого телефона видели в открытой сети — подключите по кабелю или по QR с шифрованием");

    /// <summary>
    /// Можно ли записать телефону права next. Ключ телефона видели в открытой сети (Exposed) — новые опасные права
    /// (SecureOnly) не включаются, пока ключ не заменён по кабелю или по TLS: иначе подсмотревший ключ получил бы их первым.
    /// Уже включённые можно выключить. null — можно, иначе причина.
    /// </summary>
    public static string GrantRefusal(RemoteDevice d, PanelRight next)
    {
        if (d == null) return null;
        var added = next & ~Of(d) & SecureOnly;
        // Exposed == null — про ключ ничего не известно (телефон пульта до обновления или ключ ещё не забран после «Разрешить»):
        // считаем засвеченным, опасное включается только после замены ключа по кабелю или TLS (тогда Exposed = false).
        return added != 0 && d.Exposed != false ? ExposedReason : null;
    }

    /// <summary>Какие права нужны плитке, чтобы телефон её видел в работе. Показатели, часы и погода — никаких.</summary>
    public static PanelRight NeedFor(PanelTile t)
    {
        string type = t?.Type ?? "";
        if (type.StartsWith("obs.")) return PanelRight.Obs;
        switch (type)
        {
            case "button": return NeedFor(t.Do);
            case "folder": return PanelRight.Buttons;
            case "vol": case "mic": case "output": return PanelRight.Sound;
            case "now": return PanelRight.Media;
            case "touchpad": return PanelRight.Input;
            case "tasks": return PanelRight.Tasks;
            case "files": return PanelRight.Files | PanelRight.Clipboard;
            default: return PanelRight.None;
        }
    }

    /// <summary>
    /// Какие права нужны действию кнопки (плитки и старого пульта): звук — Sound, OBS — Obs, цепочка — всё, что нужно её шагам
    /// (пустая — Buttons), остальное (программа, сайт, клавиши, компьютер, папка) — Buttons.
    /// </summary>
    public static PanelRight NeedFor(RemoteDo d) => NeedFor(d, 0);

    private static PanelRight NeedFor(RemoteDo d, int depth)
    {
        switch (d?.Kind)
        {
            case "sound": return PanelRight.Sound;
            case "obs": return PanelRight.Obs;
            case "macro":
                var need = PanelRight.None;
                // Вложенные цепочки CheckDo не пропускает; глубина — на случай испорченного файла.
                if (depth < 4) foreach (var s in d.Steps ?? new()) need |= NeedFor(s, depth + 1);
                else need = PanelRight.Buttons;
                return need == PanelRight.None ? PanelRight.Buttons : need;
            default: return PanelRight.Buttons;
        }
    }

    /// <summary>Телефон подключён до обновления: в списке есть, а прав в файле нет.</summary>
    internal static bool IsLegacy(string deviceId) => Remote.Devices().Any(d => d.Id == deviceId && d.Rights == null);

    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-rights-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var keepApps = PanelLayouts.AppExists;
        IDisposable apps = null;
        try
        {
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            PanelLayouts.AppExists = id => true;
            apps = AppCatalog.UseForTest(new[] { new AppEntry("g:1", "Игра", "game", "x", "", "") });

            RemoteDevice With(PanelRight r) => new() { Id = "t", Rights = (int)r, Exposed = false };
            Check("новый телефон без прав", Of(new RemoteDevice { Rights = 0 }) == PanelRight.None);
            Check("телефон пульта до обновления: кнопки, звук, медиа, OBS", Of(new RemoteDevice { Rights = null }) == Migrated);
            Check("тачпад без защищённого канала запрещён даже при праве",
                !Allowed(With(PanelRight.Input), PanelRight.Input, false) && Allowed(With(PanelRight.Input), PanelRight.Input, true));
            Check("кнопки по Wi-Fi разрешены при праве", Allowed(With(PanelRight.Buttons), PanelRight.Buttons, false));
            Check("без права нельзя даже по защищённому каналу", !Allowed(With(PanelRight.Buttons), PanelRight.Input, true));
            Check("файлы и буфер — только по защищённому каналу",
                !Allowed(With(PanelRight.Files | PanelRight.Clipboard), PanelRight.Files | PanelRight.Clipboard, false)
                && Allowed(With(PanelRight.Files | PanelRight.Clipboard), PanelRight.Files | PanelRight.Clipboard, true));
            Check("ничего не требуется — разрешено", Allowed(With(PanelRight.None), PanelRight.None, false));
            var exposed = With(PanelRight.Input | PanelRight.Buttons); exposed.Exposed = true;
            Check("ключ видели в открытой сети — новые опасные права не включаются, обычные и выключение — можно",
                GrantRefusal(exposed, PanelRight.Input | PanelRight.Buttons | PanelRight.Files) == ExposedReason
                && GrantRefusal(exposed, PanelRight.Input | PanelRight.Buttons | PanelRight.Sound) == null
                && GrantRefusal(exposed, PanelRight.Buttons) == null && GrantRefusal(With(PanelRight.None), PanelRight.Files) == null);
            Check("ключ прошёл по сети открытым — опасное нельзя даже по защищённому каналу, обычное можно",
                !Allowed(exposed, PanelRight.Input, true) && Allowed(exposed, PanelRight.Buttons, false));
            Check("диспетчер задач — только по защищённому каналу и с незасвеченным ключом",
                !Allowed(With(PanelRight.Tasks), PanelRight.Tasks, false) && Allowed(With(PanelRight.Tasks), PanelRight.Tasks, true)
                && GrantRefusal(exposed, PanelRight.Input | PanelRight.Buttons | PanelRight.Tasks) == ExposedReason
                && !Allowed(new RemoteDevice { Id = "t", Rights = (int)PanelRight.Tasks, Exposed = true }, PanelRight.Tasks, true));
            Check("причина отказа: нет права, не тот канал, засвеченный ключ; можно — null",
                Refusal(With(PanelRight.Buttons), PanelRight.Input, true) == L.T("Нет права на это действие.")
                && Refusal(With(PanelRight.Files), PanelRight.Files, false) is { } why && why != L.T("Нет права на это действие.") && why != ExposedReason
                && Refusal(exposed, PanelRight.Input, true) == ExposedReason && Refusal(With(PanelRight.Files), PanelRight.Files, true) == null);

            // Хранение: права переживают перечитывание, ключ в файле не хранится.
            Remote.TestAddDevice(new RemoteDevice { Id = "x", Name = "X", Kind = "android", TokenHash = "HASH", Rights = 0, Exposed = false });
            Set("x", PanelRight.Sound | PanelRight.Files);
            Remote.ResetDevices();
            Check("права сохраняются и переживают перечитывание", Of(Remote.Devices().Single(d => d.Id == "x")) == (PanelRight.Sound | PanelRight.Files));
            // Запись по маске (план 5б): меняются только биты маски, остальные — как в списке, даже если вызывающий видел старые права.
            Check("права по маске: включить тачпад, звук и файлы не тронуты",
                Remote.ChangeRights("x", PanelRight.Input, PanelRight.Input) == null && Of(Remote.Devices().Single(d => d.Id == "x")) == (PanelRight.Sound | PanelRight.Files | PanelRight.Input));
            Check("права по маске: снять файлы — остальное остаётся",
                Remote.ChangeRights("x", PanelRight.Files, PanelRight.None) == null && Of(Remote.Devices().Single(d => d.Id == "x")) == (PanelRight.Sound | PanelRight.Input));
            Check("права по маске: неизвестный телефон — пустая причина", Remote.ChangeRights("net-takogo", PanelRight.Buttons, PanelRight.Buttons) == "");
            Remote.TestAddDevice(new RemoteDevice { Id = "unk", Name = "Неизвестно", Kind = "android", TokenHash = "H2", Rights = (int)PanelRight.Buttons, Exposed = null });
            Check("ключ неизвестен (Exposed = null) — опасное не включается, обычное — да",
                Remote.ChangeRights("unk", PanelRight.Files, PanelRight.Files) == ExposedReason && Remote.ChangeRights("unk", PanelRight.Sound, PanelRight.Sound) == null
                && Of(Remote.Devices().Single(d => d.Id == "unk")) == (PanelRight.Buttons | PanelRight.Sound));
            Check("GrantRefusal: null — как засвеченный, false — можно",
                GrantRefusal(new RemoteDevice { Rights = 0, Exposed = null }, PanelRight.Input) == ExposedReason && GrantRefusal(new RemoteDevice { Rights = 0, Exposed = false }, PanelRight.Input) == null);
            Set("net-takogo", PanelRight.Buttons);
            Check("права неизвестного телефона не создают его", Remote.Devices().All(d => d.Id != "net-takogo"));

            string id = Remote.RequestPair("Pixel", "android", "192.168.1.5");
            Remote.Approve(id);
            var (_, token) = Remote.PairState(id);
            Check("ключ телефона по-прежнему не хранится", !string.IsNullOrEmpty(token) && !File.ReadAllText(Path.Combine(dir, "remote-devices.json")).Contains(token));
            Check("новый телефон после подтверждения — без прав", Of(Remote.Devices().Single(d => d.Id == id)) == PanelRight.None);

            // Старый файл без поля: null → как до обновления.
            File.WriteAllText(Path.Combine(dir, "remote-devices.json"),
                "[{\"Id\":\"old1\",\"Name\":\"Старый\",\"Kind\":\"android\",\"TokenHash\":\"H\",\"Added\":\"2026-01-01T00:00:00\",\"LastSeen\":\"2026-01-01T00:00:00\"}]");
            Remote.ResetDevices();
            Check("в файле без поля Rights телефон читается как перенесённый", Of(Remote.Devices().Single()) == Migrated);

            // Какие права нужны плитке.
            PanelTile T(string type, string kind = null) => new() { Type = type, Do = kind == null ? null : new RemoteDo { Kind = kind } };
            Check("права плиток: кнопки", new[] { "app", "url", "keys", "macro", "pc", "folder", "pulse" }.All(k => NeedFor(T("button", k)) == PanelRight.Buttons));
            Check("права плиток: кнопка OBS — право OBS", NeedFor(T("button", "obs")) == PanelRight.Obs && NeedFor(new RemoteDo { Kind = "obs", Name = "clip" }) == PanelRight.Obs);
            RemoteDo M(params RemoteDo[] steps) => new() { Kind = "macro", Steps = steps.ToList() };
            RemoteDo K(string kind) => new() { Kind = kind };
            Check("права плиток: цепочка — права её шагов",
                NeedFor(M(K("sound"))) == PanelRight.Sound && NeedFor(M(K("obs"))) == PanelRight.Obs
                && NeedFor(M(K("keys"), K("sound"))) == (PanelRight.Buttons | PanelRight.Sound)
                && NeedFor(M(K("sound"), K("obs"))) == (PanelRight.Sound | PanelRight.Obs)
                && NeedFor(M()) == PanelRight.Buttons && NeedFor(new PanelTile { Type = "button", Do = M(K("obs"), K("url")) }) == (PanelRight.Obs | PanelRight.Buttons));
            Check("права плиток: звуковая кнопка и звук", NeedFor(T("button", "sound")) == PanelRight.Sound
                && NeedFor(T("vol")) == PanelRight.Sound && NeedFor(T("mic")) == PanelRight.Sound && NeedFor(T("output")) == PanelRight.Sound);
            Check("права плиток: медиа, OBS, задачи", NeedFor(T("now")) == PanelRight.Media && NeedFor(T("obs.live")) == PanelRight.Obs
                && NeedFor(T("obs.scenes")) == PanelRight.Obs && NeedFor(T("tasks")) == PanelRight.Tasks);
            Check("права плиток: тачпад, файлы", NeedFor(T("touchpad")) == PanelRight.Input && NeedFor(T("files")) == (PanelRight.Files | PanelRight.Clipboard));
            Check("права плиток: показатели, часы, погода — без прав", new[] { "fps", "gpu", "cpu", "ram", "net", "disk", "clock", "weather" }.All(k => NeedFor(T(k)) == PanelRight.None));

            // Старая доска: переносится только телефону, подключённому до обновления.
            Remote.ResetDevices();
            Remote.TestAddDevice(new RemoteDevice { Id = "legacy2", Name = "Без доски", Kind = "android", TokenHash = "H" });
            Remote.TestAddDevice(new RemoteDevice { Id = "legacy1", Name = "Старый", Kind = "android", TokenHash = "H" });
            string[] tpl = { "game", "stream", "work" };
            Check("старый телефон без remote.json получает шаблоны", PanelLayouts.Load("legacy2").Pages.Select(p => p.Id).SequenceEqual(tpl));
            var board = Remote.DefaultBoard();
            Check("доска сохранена", Remote.SaveBoard(board) == null);
            var expect = PanelLayouts.FromBoard(board).Pages.Select(p => p.Id).ToList();
            Check("для проверки доска отличается от шаблонов", !expect.SequenceEqual(tpl));
            Check("старый телефон: раскладка берётся из старой доски", PanelLayouts.Load("legacy1").Pages.Select(p => p.Id).SequenceEqual(expect));
            Check("перенос записан в файл раскладки", File.Exists(PanelLayouts.PathFor("legacy1")));
            Remote.TestAddDevice(new RemoteDevice { Id = "fresh1", Name = "Новый", Kind = "android", TokenHash = "H", Rights = 0 });
            Check("телефон, подтверждённый после обновления, получает шаблоны", PanelLayouts.Load("fresh1").Pages.Select(p => p.Id).SequenceEqual(tpl));
            Check("неизвестный телефон получает шаблоны", PanelLayouts.Load("ghost9").Pages.Select(p => p.Id).SequenceEqual(tpl));
        }
        catch (Exception ex) { fails.Add("исключение: " + ex); }
        finally
        {
            Remote.testOn = false; Remote.TestFolder = null; apps?.Dispose(); Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.AppExists = keepApps; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
