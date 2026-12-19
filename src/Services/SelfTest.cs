using System.Text;

namespace PulsePC.Services;

/// <summary>
/// Самопроверка кода удаления: всё происходит в отдельной папке-песочнице внутри временной папки.
/// Запуск: PulsePC.exe --selftest [файл отчёта]. Код возврата 0 - все проверки пройдены.
/// </summary>
public static class SelfTest
{
    public static int Run(string reportPath)
    {
        var log = new StringBuilder();
        int failed = 0;
        void Check(string name, bool ok) { log.AppendLine((ok ? "OK    " : "FAIL  ") + name); if (!ok) failed++; }

        string box = Path.Combine(Path.GetTempPath(), "PulsePC-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // --- Подготовка песочницы ---
            string victim = Path.Combine(box, "victim");       // это будем удалять
            string keep = Path.Combine(box, "keep");           // это должно уцелеть (цель ссылки)
            Directory.CreateDirectory(Path.Combine(victim, "sub", "deep"));
            Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(victim, "a.txt"), new string('x', 1000));
            File.WriteAllText(Path.Combine(victim, "sub", "b.txt"), new string('y', 2000));
            File.WriteAllText(Path.Combine(victim, "sub", "deep", "c.txt"), new string('z', 3000));
            string readOnly = Path.Combine(victim, "readonly.txt");
            File.WriteAllText(readOnly, "ro");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            string precious = Path.Combine(keep, "precious.txt");
            File.WriteAllText(precious, "must survive");

            // Ссылка-переход (junction) из удаляемой папки на сохраняемую.
            string link = Path.Combine(victim, "link");
            Shell.Run("cmd.exe", $"/c mklink /J \"{link}\" \"{keep}\"", 15000);
            bool linkMade = Directory.Exists(link) && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0;
            Check("ссылка-переход создана", linkMade);

            // --- Подсчёт размера не заходит в ссылку ---
            var (size, _) = SafeFs.Size(victim);
            Check($"размер считается без содержимого ссылки (получено {size}, ожидалось 6002)", size == 6002);

            // --- Удаление ---
            long freed = SafeFs.Delete(victim);
            Check($"освобождено {freed} байт (ожидалось 6002)", freed == 6002);
            Check("удаляемая папка исчезла", !Directory.Exists(victim));
            Check("файл за ссылкой уцелел", File.Exists(precious) && File.ReadAllText(precious) == "must survive");

            // --- Правило: возраст и исключения ---
            string rules = Path.Combine(box, "rules");
            Directory.CreateDirectory(Path.Combine(rules, "claude"));
            Directory.CreateDirectory(Path.Combine(rules, "olddir"));
            File.WriteAllText(Path.Combine(rules, "claude", "session.txt"), "keep me");
            File.WriteAllText(Path.Combine(rules, "olddir", "old-inside.txt"), "12345");
            File.WriteAllText(Path.Combine(rules, "old.tmp"), "1234567890");
            File.WriteAllText(Path.Combine(rules, "fresh.tmp"), "fresh");
            DateTime past = DateTime.Now.AddDays(-5);
            File.SetLastWriteTime(Path.Combine(rules, "old.tmp"), past);
            File.SetLastWriteTime(Path.Combine(rules, "olddir", "old-inside.txt"), past);
            File.SetLastWriteTime(Path.Combine(rules, "claude", "session.txt"), past);

            var rule = new CleanRule(rules, 1, new[] { "claude" });
            long scan = Cleaner.RunRule(rule, false);
            Check($"подсчёт по правилу: {scan} байт (ожидалось 15)", scan == 15);
            Check("подсчёт ничего не удалил", File.Exists(Path.Combine(rules, "old.tmp")));
            long cleaned = Cleaner.RunRule(rule, true);
            Check($"очистка по правилу: {cleaned} байт (ожидалось 15)", cleaned == 15);
            Check("старый файл удалён", !File.Exists(Path.Combine(rules, "old.tmp")));
            Check("старая папка удалена", !Directory.Exists(Path.Combine(rules, "olddir")));
            Check("свежий файл остался", File.Exists(Path.Combine(rules, "fresh.tmp")));
            Check("исключённая папка осталась", File.Exists(Path.Combine(rules, "claude", "session.txt")));

            // --- Защита путей ---
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var bad in new[] { @"C:\", win, Path.Combine(win, "System32"), user, Path.Combine(user, "Documents"),
                         Path.Combine(user, "Desktop"), Path.Combine(user, "AppData"), @"C:\Program Files", @"C:\Users", @"D:\Anything\Deep\Folder", "" })
                Check($"защита отклоняет: '{bad}'", !SafeFs.IsSafe(bad));
            foreach (var good in new[] { box, Path.Combine(win, "Temp"), Path.GetTempPath() })
                Check($"защита пропускает: '{good}'", SafeFs.IsSafe(good));

            // --- Разбор вывода PresentMon: 1000 кадров по 10 мс и 20 кадров по 50 мс ---
            var fps = new FpsCapture();
            fps.Feed("warning: some line before the header");
            fps.Feed("Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents");
            double clock = 0;
            for (int i = 0; i < 1020; i++)
            {
                double ms = i % 51 == 50 ? 50 : 10;
                clock += ms / 1000;
                fps.Feed(FormattableString.Invariant($"game.exe,1234,0x1,DXGI,0,0,0,{clock:0.0000},0.5,{ms:0.000}"));
            }
            var r = fps.Result();
            Check($"кадры посчитаны (получено {r?.Frames}, ожидалось 1020)", r != null && r.Frames == 1020);
            Check($"средний FPS около 92,7 (получено {r?.Avg:0.0})", r != null && Math.Abs(r.Avg - 1000.0 * 1020 / (1000 * 10 + 20 * 50)) < 0.5);
            Check($"1 % low около 20 FPS (получено {r?.Low1:0.0})", r != null && Math.Abs(r.Low1 - 20) < 1);
            Check($"ряд по 5 секунд построен (точек {r?.Series.Length})", r != null && r.Series.Length >= 1 && r.Series.All(v => v > 80 && v < 100));

            // --- Генерация кадров ×3 (метрики 2.x, метки Reflex): игра рисует кадр раз в 15 мс, на экран кадры выходят ровно раз в 5 мс,
            // а вызовы Present идут пачками (13, 1, 1 мс). 1 % — по экрану (200 FPS), а не по пачкам; FPS игры — около 67. ---
            var fg = new FpsCapture();
            fg.Feed("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInSeconds,MsBetweenPresents,MsInPresentAPI,MsBetweenDisplayChange,MsUntilDisplayed,MsBetweenSimulationStart");
            double fc = 0;
            for (int i = 0; i < 3000; i++)
            {
                bool real = i % 3 == 0;
                double pm = real ? 13 : 1;
                fc += pm / 1000;
                fg.Feed(FormattableString.Invariant($"game.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,{fc:0.0000},{pm:0.000},0.2,5.000,8.0,{(real ? "15.000" : "NA")}"));
            }
            var g = fg.Result();
            Check($"генерация кадров замечена: ×{g?.GenFactor:0.0} (ожидалось ×3)", g != null && Math.Abs(g.GenFactor - 3) < 0.15);
            Check($"FPS игры без генерации около 67 (получено {g?.AppAvg:0.0})", g != null && Math.Abs(g.AppAvg - 1000.0 / 15) < 8);
            Check($"1 % при генерации — по кадрам на экране, около 200 FPS (получено {g?.Low1:0.0})", g != null && g.Low1 > 180);
            var noGen = new FpsCapture();
            noGen.Feed("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInSeconds,MsBetweenPresents,MsInPresentAPI,MsBetweenDisplayChange,MsUntilDisplayed,MsBetweenSimulationStart");
            double nc = 0;
            for (int i = 0; i < 1000; i++) { nc += 0.01; noGen.Feed(FormattableString.Invariant($"game.exe,1,0x1,DXGI,0,0,1,Hardware: Independent Flip,{nc:0.0000},10.000,0.2,10.000,8.0,NA")); }
            var ng = noGen.Result();
            Check("без меток Reflex генерация не выдумывается", ng != null && ng.GenFactor == 1 && double.IsNaN(ng.AppAvg));
            // Настоящий порядок столбцов PresentMon 2.6 (набор по умолчанию): время — TimeInMs, в миллисекундах. 144 FPS → живой FPS около 144, секунды целые.
            foreach (var (head, scale, what) in new[] { ("TimeInMs", 1000.0, "миллисекунды"), ("TimeInSeconds", 1.0, "секунды"), ("CPUStartTime", 1.0, "секунды под именем миллисекунд") })
            {
                var pm = new FpsCapture();
                pm.Feed($"Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,{head},MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,MsPCLatency");
                double pt = 5;
                for (int i = 0; i < 1500; i++) { pt += 1 / 144.0; pm.Feed(FormattableString.Invariant($"game.exe,1,0x1,DXGI,0,0,1,Hardware: Independent Flip,{pt * scale:0.000000},NA,{1000 / 144.0:0.0000},{1000 / 144.0:0.0000},0.2,1.0,8.0,NA")); }
                var pr = pm.Result();
                Check($"PresentMon 2.6, время — {what}: живой FPS {pm.LiveFps:0}, средний {pr?.Avg:0}, секунд {pr?.PerSecond?.Count}, худший 1 % для оверлея {pm.Recent().Low1Fps:0}",
                    Math.Abs(pm.LiveFps - 144) < 3 && pr != null && Math.Abs(pr.Avg - 144) < 1 && pr.PerSecond?.Count is >= 8 and <= 11 && Math.Abs(pm.Recent().Low1Fps - 144) < 3);
            }

            // Правило с небезопасным путём не должно ничего считать и удалять.
            Check("правило с запрещённым путём ничего не делает", Cleaner.RunRule(new CleanRule(user), true) == 0 && Directory.Exists(user));

            // --- Вентиляторы: кривая, защита от перегрева, сводка (сами вентиляторы только читаются) ---
            string fans = FanControl.SelfTest();
            log.AppendLine().AppendLine("Вентиляторы видеокарты: " + fans.Replace("\n", "\n  "));
            if (!fans.StartsWith("OK")) failed++;

            // --- Откат настроек Windows и сетевой карты: разбор копий, кавычки PowerShell (чистые функции, система не трогается) ---
            foreach (var (name, run) in new (string, Func<string>)[] { ("Настройки Windows", Tweaks.SelfTest), ("Сетевая карта", NetPower.SelfTest), ("Игры, добавленные вручную", GameDetector.SelfTest), ("Пинг и сохранение сессий", SessionChecks.SelfTest), ("Оверлей", Overlay.SelfTest), ("Осторожный режим (античит)", AntiCheat.SelfTest), ("Заряд устройств", DeviceBattery.SelfTest), ("Подсветка", Lighting.SelfTest), ("Когда запускали программы", ProgramUsage.SelfTest), ("Оптимизация во весь экран", FullscreenOpt.SelfTest),("Стили оформления", PulsePC.Styles.StyleChecks.SelfTest),("Записи журналов: что значит и что делать", LogDetails.SelfTest),("Температура процессора (MSI Afterburner)", Afterburner.SelfTest), ("Температура и мощность процессора (HWiNFO)", HwInfo.SelfTest), ("Драйверы", DriverCheck.SelfTest), ("Сцена подсветки", LightScene.SelfTest), ("Электричество", PowerCost.SelfTest), ("Не учитывать начало сессии", SessionTrim.SelfTest), ("Замеры игры: сохранение и пересчёт отчёта", SessionRaw.SelfTest), ("Ревизия выводов: память, диски, драйвер, DLSS", RevisionChecks.SelfTest), ("Образцы настоящих игр", SampleChecks.SelfTest), ("Разум: мера качества (теневой режим)", MindChecks.SelfTest), ("Пульт с телефона", RemoteActions.SelfTest), ("Пульт: счётчик за день", Remote.SelfTest), ("Панель: раскладки", PanelLayouts.SelfTest), ("Панель: права телефонов", PanelRights.SelfTest), ("Панель: соединение WebSocket", PanelSocket.SelfTest), ("Панель: страница и гость", PanelWeb.SelfTest), ("Панель: обмен с телефоном", PanelHub.SelfTest), ("Панель: редактор на ПК", PanelEditor.SelfTest), ("Панель: раздел «Телефон»", PhoneSection.SelfTest), ("Панель: схема связи «Телефона»", PulsePC.Panels.PhoneHeader.SelfTest), ("Панель: список программ", AppCatalog.SelfTest), ("Панель: звук", AudioWorker.SelfTest), ("Панель: шифрование (TLS)", PanelTls.SelfTest), ("Панель: кабель USB (adb)", AdbBridge.SelfTest), ("Панель: буфер обмена", PanelClip.SelfTest), ("Панель: тачпад и клавиатура", PanelInput.SelfTest), ("Панель: диспетчер задач", PanelTasks.SelfTest), ("Панель: файлы", PanelFiles.SelfTest), ("Панель: OBS", Obs.SelfTest), ("Панель: сейчас играет", PanelMedia.SelfTest), ("Панель: погода", PanelWeather.SelfTest), ("Панель: ночной режим", PanelNight.SelfTest), ("Обложки игр", GameCovers.SelfTest), ("Радио Windows (Wi-Fi, Bluetooth)", Radios.SelfTest), ("Ночной свет", NightLight.SelfTest), ("Капсула: карточка с вкладками", PulsePC.CapsuleCard.SelfTest) })
            {
                string res = run();
                log.AppendLine().AppendLine(name + ": " + res.Replace("\n", "\n  "));
                if (!res.StartsWith("OK")) failed++;
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("EXCEPTION  " + ex);
            failed++;
        }
        finally
        {
            try { if (Directory.Exists(box)) SafeFs.Delete(box); } catch { }
        }

        // --- Сеть игры: отдельный отчёт, на общий итог не влияет ---
        try { log.AppendLine().Append(GameNetMonitor.SelfTest()); } catch (Exception ex) { log.AppendLine("Сеть игры: EXCEPTION " + ex.Message); }
        // Сведения (не влияют на итог): что отдают журнал загрузки, датчики и диски на этом ПК.
        try { log.AppendLine().AppendLine().Append(BootPerf.SelfTest()); } catch (Exception ex) { log.AppendLine("Загрузка: EXCEPTION " + ex.Message); }
        try { log.AppendLine().AppendLine().Append(SensorsInfo()); } catch (Exception ex) { log.AppendLine("Датчики: EXCEPTION " + ex.Message); }
        try { log.AppendLine().AppendLine().Append(TuningInfo()); } catch (Exception ex) { log.AppendLine("Настройки игр: EXCEPTION " + ex.Message); }
        // Запись настроек игры и откат — на искусственном файле, влияет на итог.
        try
        {
            string tune = TuningCheck(out bool ok);
            log.AppendLine().AppendLine().Append(tune);
            if (!ok) failed++;
        }
        catch (Exception ex) { log.AppendLine("Настройки игр (запись): EXCEPTION " + ex.Message); failed++; }
        // Разбор просадок на искусственной сессии — это проверка, она влияет на итог.
        try
        {
            string dips = DipsCheck(out bool ok);
            log.AppendLine().AppendLine().Append(dips);
            if (!ok) failed++;
        }
        catch (Exception ex) { log.AppendLine("Просадки: EXCEPTION " + ex.Message); failed++; }
        // Ложные выводы отчёта, на которые жаловались пользователи 1.5.0, — влияет на итог.
        try
        {
            string truth = TruthCheck(out int bad);
            log.AppendLine().AppendLine().Append(truth);
            failed += bad;
        }
        catch (Exception ex) { log.AppendLine("Правдивость отчёта: EXCEPTION " + ex.Message); failed++; }
        // Отчёт на выдуманных играх: здоровые — без замечаний, настоящие неполадки — находятся. Влияет на итог.
        {
            string truth = ReportTruthTest.SelfTest();
            log.AppendLine().AppendLine("Отчёт на выдуманных играх: " + truth);
            if (!truth.StartsWith("OK")) failed++;
        }
        // Чужое железо на выдуманных данных: видеокарты AMD/Intel/NVIDIA, драйверы, процессоры, память, батарея — влияет на итог.
        try
        {
            string hw = GpuVendorChecks(out int bad);
            log.AppendLine().AppendLine().Append(hw);
            failed += bad;
        }
        catch (Exception ex) { log.AppendLine("Чужое железо: EXCEPTION " + ex); failed++; }

        log.Insert(0, (failed == 0 ? "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : $"НЕ ПРОЙДЕНО: {failed}") + Environment.NewLine);
        try { File.WriteAllText(reportPath, log.ToString(), Encoding.UTF8); } catch { }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Что отдают датчики на этом ПК: причины снижения частоты видеокарты, ядра, подкачка, диски.</summary>
    private static string SensorsInfo()
    {
        var lines = new List<string> { "Датчики:" };
        using var m = new Metrics();
        m.Start();
        // Счётчики Windows создаются несколько секунд.
        for (int i = 0; i < 30 && (double.IsNaN(m.ReadCpu().Load) || double.IsNaN(m.ReadExtra().MaxCore)); i++) Thread.Sleep(500);
        Thread.Sleep(1000);
        var (load, ghz) = m.ReadCpu();
        var x = m.ReadExtra();
        var g = m.Gpu;
        lines.Add($"  процессор {load:0} %, {ghz:0.00} ГГц (база {m.CpuBaseMhz} МГц), самый загруженный поток {x.MaxCore:0} %");
        lines.Add($"  подкачка {x.PagesIn:0} стр/с, диски заняты {x.DiskBusy:0} %");
        lines.Add(g.At == DateTime.MinValue
            ? "  видеокарта: nvidia-smi не ответил"
            : $"  видеокарта {g.Name}: {g.Load:0} %, {g.Temp:0} °C, {g.Clock:0} МГц, лимит питания {g.PowerLimit:0} Вт; упор в питание {g.LimitPower}, нагрев {g.LimitThermal}, аварийно {g.LimitHardware}");
        foreach (var d in Metrics.QueryDisks())
            lines.Add($"  диск {d.Name}: {d.Health}, ошибок чтения {d.ReadErrors?.ToString() ?? "нет данных"}, наработка {d.Hours?.ToString() ?? "?"} ч");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Что программа видит в настройках установленных игр (только чтение).</summary>
    private static string TuningInfo()
    {
        var lines = new List<string> { $"Настройки игр (монитор {GameTuning.Refresh()} Гц, лимит {GameTuning.FrameCap()}):" };
        var tunes = GameTuning.Scan(GameLibrary.Load(), GameTuning.Profiles(SessionStore.Load()));
        foreach (var t in tunes)
        {
            lines.Add($"  {t.Game} — {t.Engine}; {(t.ConfigPath ?? t.Note)}");
            foreach (var c in t.Changes) lines.Add($"      [{c.Section}] {c.Key}: {c.From} → {c.To}  ({c.Title})");
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Запись и откат настроек на искусственных файлах: Unreal (UTF-16, только чтение) и Source 2.</summary>
    private static string TuningCheck(out bool ok)
    {
        var lines = new List<string>();
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-tune-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        bool allGood = true;
        try
        {
            void Check(string what, bool good) { lines.Add((good ? "OK    " : "FAIL  ") + what); if (!good) allGood = false; }

            // Unreal: упор в процессор → дальность и тени снижаются, синхронизация и лимит — под G-SYNC.
            string ini = Path.Combine(dir, "GameUserSettings.ini");
            string original = "[ScalabilityGroups]\r\nsg.ViewDistanceQuality=4\r\nsg.ShadowQuality=3\r\nsg.TextureQuality=4\r\n[/Script/Engine.GameUserSettings]\r\nbUseVSync=True\r\nFrameRateLimit=0.000000\r\n";
            File.WriteAllText(ini, original, Encoding.Unicode);
            File.SetAttributes(ini, FileAttributes.ReadOnly);
            byte[] before = File.ReadAllBytes(ini);
            var t = GameTuning.ForFile("selftest-tune", "ini", ini, new GameProfile { Sessions = 3, CpuBound = 70, GpuBound = 10 });
            var keys = t.Changes.Select(c => c.Key).OrderBy(k => k).ToList();
            // На NVIDIA лимит FPS ставится в профиле драйвера, а не в файле игры (одно место для одной настройки).
            var expected = GameTuning.CapInDriver
                ? new[] { "bUseVSync", "sg.ShadowQuality", "sg.ViewDistanceQuality" }
                : new[] { "bUseVSync", "FrameRateLimit", "sg.ShadowQuality", "sg.ViewDistanceQuality" };
            Check($"рекомендации Unreal: {string.Join(", ", keys)}", keys.SequenceEqual(expected));
            GameTuning.Apply(t, t.Changes);
            byte[] afterBytes = File.ReadAllBytes(ini);
            string after = Encoding.Unicode.GetString(afterBytes, 2, afterBytes.Length - 2);
            bool capOk = GameTuning.CapInDriver ? after.Contains("FrameRateLimit=0.000000") : after.Contains($"FrameRateLimit={GameTuning.FrameCap()}.000000");
            Check("значения записаны", after.Contains("bUseVSync=False") && capOk
                                       && after.Contains("sg.ViewDistanceQuality=2") && after.Contains("sg.TextureQuality=4"));
            Check("кодировка UTF-16 и «только чтение» сохранены", afterBytes[0] == 0xFF && afterBytes[1] == 0xFE && File.GetAttributes(ini).HasFlag(FileAttributes.ReadOnly));
            var again = GameTuning.ForFile("selftest-tune", "ini", ini, new GameProfile { Sessions = 3, CpuBound = 70, GpuBound = 10 });
            Check($"после применения рекомендаций не осталось (осталось {again.Changes.Count}) и есть копия", again.Changes.Count == 0 && again.HasBackup);
            GameTuning.Restore(again);
            Check("откат вернул файл байт в байт", File.ReadAllBytes(ini).SequenceEqual(before));

            // Упор (1.6): «больше FPS» снижает тяжёлое до среднего и без сессий; «качество» не снижает, а при запасе — поднимает.
            string ini2 = Path.Combine(dir, "Modes.ini");
            File.WriteAllText(ini2, "[ScalabilityGroups]\r\nsg.ViewDistanceQuality=3\r\nsg.ShadowQuality=2\r\nsg.PostProcessQuality=3\r\nsg.TextureQuality=1\r\n", Encoding.Unicode);
            string Sg(GameTune g, string key) => g.Changes.FirstOrDefault(c => c.Key == key)?.To ?? "-";
            var fps = GameTuning.ForFile("selftest-tune", "ini", ini2, null, GameTuning.Performance);
            Check($"«Больше FPS» без сессий: дальность {Sg(fps, "sg.ViewDistanceQuality")}, тени {Sg(fps, "sg.ShadowQuality")}, постобработка {Sg(fps, "sg.PostProcessQuality")} (ожидалось 1, 1, 1; текстуры не трогаются)",
                Sg(fps, "sg.ViewDistanceQuality") == "1" && Sg(fps, "sg.ShadowQuality") == "1" && Sg(fps, "sg.PostProcessQuality") == "1" && Sg(fps, "sg.TextureQuality") == "-");
            var calm = new GameProfile { Sessions = 4, CpuBound = 10, GpuBound = 15 };
            var qual = GameTuning.ForFile("selftest-tune", "ini", ini2, calm, GameTuning.Quality);
            Check($"«Качество» при запасе: тени {Sg(qual, "sg.ShadowQuality")}, текстуры {Sg(qual, "sg.TextureQuality")} (ожидалось 3, 3), ничего не снижается",
                Sg(qual, "sg.ShadowQuality") == "3" && Sg(qual, "sg.TextureQuality") == "3" && qual.Changes.All(c => c.To == "3"));
            var qualBusy = GameTuning.ForFile("selftest-tune", "ini", ini2, new GameProfile { Sessions = 4, CpuBound = 10, GpuBound = 80 }, GameTuning.Quality);
            var balBusy = GameTuning.ForFile("selftest-tune", "ini", ini2, new GameProfile { Sessions = 4, CpuBound = 10, GpuBound = 80 }, GameTuning.Balance);
            Check($"упор в видеокарту: «Качество» не меняет графику ({qualBusy.Changes.Count}), «Баланс» снижает постобработку до {Sg(balBusy, "sg.PostProcessQuality")}",
                qualBusy.Changes.Count == 0 && Sg(balBusy, "sg.PostProcessQuality") == "2");
            var qualNoData = GameTuning.ForFile("selftest-tune", "ini", ini2, null, GameTuning.Quality);
            Check("«Качество» без сессий — ничего не поднимает", qualNoData.Changes.Count == 0);
            GameTuning.Recompute(qualNoData, GameTuning.Performance);
            Check("смена упора пересчитывает рекомендации", qualNoData.Mode == GameTuning.Performance && Sg(qualNoData, "sg.ViewDistanceQuality") == "1");
            Check("упор из настроек: «0» → больше FPS, мусор → баланс", GameTuning.ParseMode("0") == GameTuning.Performance && GameTuning.ParseMode("x") == GameTuning.Balance && GameTuning.ParseMode("") == GameTuning.Balance);

            // Source 2: размытие и синхронизация.
            string kv = Path.Combine(dir, "video.txt");
            File.WriteAllText(kv, "\"video.cfg\"\n{\n\t\"setting.mat_vsync\"\t\t\"1\"\n\t\"setting.r_citadel_motion_blur\"\t\t\"1\"\n\t\"setting.r_low_latency\"\t\t\"1\"\n}\n");
            var s = GameTuning.ForFile("selftest-tune", "kv", kv, null);
            GameTuning.Apply(s, s.Changes);
            string text = File.ReadAllText(kv);
            Check($"Source 2: изменено {s.Changes.Count} (ожидалось 2), Reflex не тронут",
                s.Changes.Count == 2 && text.Contains("\"setting.mat_vsync\"\t\t\"0\"") && text.Contains("\"setting.r_citadel_motion_blur\"\t\t\"0\"") && text.Contains("\"setting.r_low_latency\"\t\t\"1\""));

            // п. 9: у Dota 2 (вид сверху) нет совета про глубину резкости, у Dota Underlords — и про синхронизацию; у Deadlock — есть.
            string dota = Path.Combine(dir, "dota_video.txt");
            File.WriteAllText(dota, "\"video.cfg\"\n{\n\t\"setting.mat_vsync\"\t\t\"1\"\n\t\"setting.r_depth_of_field\"\t\t\"1\"\n}\n");
            var d2 = GameTuning.ForFile("Dota 2", "kv", dota, null);
            var und = GameTuning.ForFile("Dota Underlords", "kv", dota, null);
            var dl = GameTuning.ForFile("Deadlock", "kv", dota, null);
            Check($"Dota 2: без «глубины резкости» ({string.Join(", ", d2.Changes.Select(c => c.Key))}), синхронизация — да",
                d2.Changes.All(c => c.Key != "setting.r_depth_of_field") && d2.Changes.Any(c => c.Key == "setting.mat_vsync"));
            Check($"Dota Underlords: советов нет ({und.Changes.Count})", und.Changes.Count == 0);
            Check("Deadlock: «глубина резкости» — в советах", dl.Changes.Any(c => c.Key == "setting.r_depth_of_field"));

            // CS2 хранит настройки в папке Steam у аккаунта (userdata\<аккаунт>\730\local\cfg\cs2_video.txt), а не в папке игры.
            string steam = Path.Combine(dir, "Steam"), cs2 = Path.Combine(steam, "steamapps", "common", "Counter-Strike Global Offensive");
            Directory.CreateDirectory(Path.Combine(cs2, "game", "bin"));
            Directory.CreateDirectory(Path.Combine(cs2, "game", "csgo", "cfg"));
            File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_730.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"730\"\n\t\"name\"\t\t\"Counter-Strike 2\"\n\t\"installdir\"\t\t\"Counter-Strike Global Offensive\"\n}\n");
            Check("CS2: номер игры Steam по папке установки", GameTuning.SteamAppId(cs2) == "730" && GameTuning.SteamAppId(dir) == null);
            Check("CS2: без файла настроек — ничего не найдено", GameTuning.Source2Config(cs2, steam) == null);
            string oldUser = Path.Combine(steam, "userdata", "111", "730", "local", "cfg"), newUser = Path.Combine(steam, "userdata", "222", "730", "local", "cfg");
            Directory.CreateDirectory(oldUser); Directory.CreateDirectory(newUser);
            File.WriteAllText(Path.Combine(oldUser, "cs2_video.txt"), "\"video.cfg\"\n{\n}\n");
            File.WriteAllText(Path.Combine(newUser, "cs2_video.txt"), "\"video.cfg\"\n{\n\t\"setting.mat_vsync\"\t\t\"1\"\n\t\"setting.r_low_latency\"\t\t\"0\"\n\t\"setting.videocfg_ao_detail\"\t\t\"2\"\n}\n");
            File.SetLastWriteTimeUtc(Path.Combine(oldUser, "cs2_video.txt"), DateTime.UtcNow.AddDays(-3));
            Check("CS2: берётся cs2_video.txt аккаунта, игравшего последним",
                string.Equals(GameTuning.Source2Config(cs2, steam), Path.Combine(newUser, "cs2_video.txt"), StringComparison.OrdinalIgnoreCase));
            var c2 = GameTuning.ForFile("selftest-tune", "kv", Path.Combine(newUser, "cs2_video.txt"), null, GameTuning.Performance);
            Check($"CS2: советы по cs2_video.txt ({string.Join(", ", c2.Changes.Select(c => c.Key))})",
                c2.Changes.Any(c => c.Key == "setting.mat_vsync") && c2.Changes.Any(c => c.Key == "setting.videocfg_ao_detail" && c.To == "1"));
        }
        finally
        {
            try { foreach (var f in Directory.GetFiles(dir)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(dir, true); } catch { }
            try { Directory.Delete(Path.Combine(SecureStore.PathOf("game-backups"), "selftest-tune"), true); } catch { }
        }
        ok = allGood;
        return "Настройки игр (запись и откат):" + Environment.NewLine + string.Join(Environment.NewLine, lines.Select(l => "  " + l));
    }

    /// <summary>
    /// Ложные выводы, на которые жаловались пользователи 1.5.0: «не хватало памяти» при 32 ГБ и 9 ГБ свободных (игра просто читала
    /// файлы — счётчик подгрузки страниц высокий), «сброс частоты из-за нагрева» на ноутбуке при 70 °C и по сигналу питания.
    /// Плюс исправление уже записанных старых сессий.
    /// </summary>
    private static string TruthCheck(out int bad)
    {
        var lines = new List<string> { "Правдивость отчёта (жалобы пользователей):" };
        int fails = 0;
        void Check(string what, bool ok) { lines.Add($"  {(ok ? "OK  " : "FAIL")} {what}"); if (!ok) fails++; }
        double savedTotal = SessionAnalysis.TestTotalRamGb;
        try
        {
            // --- память
            SessionAnalysis.TestTotalRamGb = 32;
            SessionAnalysis.TestPagefile = true;
            Check("32 ГБ, свободно 9 ГБ, подгрузка 2000 стр/с → памяти хватает", !SessionAnalysis.MemoryShort(9, 2000, 32));
            Check("32 ГБ, свободно 2 ГБ, подгрузка 3000 стр/с → хватает; свободно 1,2 ГБ → не хватает", !SessionAnalysis.MemoryShort(2, 3000, 32) && SessionAnalysis.MemoryShort(1.2, 3000, 32));
            Check("16 ГБ, свободно 0,5 ГБ → не хватает", SessionAnalysis.MemoryShort(0.5, 0, 16));
            Check("16 ГБ, свободно 3 ГБ, подгрузка 900 → хватает", !SessionAnalysis.MemoryShort(3, 900, 16));
            Check("нет данных о памяти (0 или NaN) → никакого вывода", !SessionAnalysis.MemoryShort(0, 5000, 16) && !SessionAnalysis.MemoryShort(double.NaN, 5000, 16));

            var start = new DateTime(2026, 1, 1, 20, 0, 0);
            List<SessionSample> Make(Action<int, SessionSample[]> dip)
            {
                var arr = new SessionSample[200];
                for (int i = 0; i < 200; i++)
                    arr[i] = new SessionSample { At = start.AddSeconds(i * 1.5), Fps = 150, Cpu = 40, MaxCore = 70, Ghz = 4.2, Gpu = 98, GpuTemp = 66, GpuClock = 2600, RamAvail = 9, PagesIn = 0, DiskBusy = 5 };
                for (int i = 60; i <= 62; i++) dip(i, arr);
                return arr.ToList();
            }
            GameSession Run(List<SessionSample> samples)
            {
                var g = new GameSession { Game = "проверка", Start = start, End = start.AddSeconds(300) };
                SessionAnalysis.Apply(g, samples, 2.5, new Dictionary<int, string>(), new List<DateTime>());
                g.MinRamGb = samples.Where(x => x.RamAvail > 0).Min(x => x.RamAvail);
                g.MaxTemp = samples.Max(x => x.GpuTemp);
                g.Notes = SessionRecorder.BuildNotes(g);
                return g;
            }

            var streaming = Run(Make((i, a) => { a[i].Fps = 60; a[i].PagesIn = 8000; a[i].RamAvail = 9; a[i].Gpu = 60; }));
            Check("просадка при подгрузке 2500 стр/с и 9 ГБ свободных → «диск», не «память»",
                streaming.Dips?.Count == 1 && streaming.Dips[0].Cause == "disk" && !streaming.Notes.Any(n => n.Contains("памят") && n.Contains("не хват")));
            Check("в замечаниях нет «файла подкачки», когда памяти хватало", !streaming.Notes.Any(n => n.Contains("читала данные с диска")));

            // --- нагрев на ноутбуке: предел 70 °C и сигнал питания
            var tempLimit = Run(Make((i, a) => { a[i].Fps = 60; a[i].GpuClock = 2100; }).Select((x, i) => { if (i >= 58 && i < 70) { x.GpuTemp = 70; x.LimitThermal = true; } return x; }).ToList());
            Check("предел температуры при 70 °C → «предел температуры», а не «нагрев»",
                tempLimit.Dips?.Count == 1 && tempLimit.Dips[0].Cause == "gpu-temp-limit" && tempLimit.GpuThermalTempC == 70);
            var hot = Run(Make((i, a) => { a[i].Fps = 60; a[i].GpuTemp = 86; a[i].GpuClock = 2100; a[i].LimitThermal = true; }));
            Check("предел температуры при 86 °C → «нагрев видеокарты»", hot.Dips?.Count == 1 && hot.Dips[0].Cause == "gpu-heat");
            Check("ноутбук: предел при 87 °C — «предел температуры», при 90 °C — «нагрев»; ПК: 84 °C — «предел», 87 °C — «нагрев»",
                SessionAnalysis.GpuTempLimit(87, true).Cause == "gpu-temp-limit" && SessionAnalysis.GpuTempLimit(90, true).Cause == "gpu-heat" && SessionAnalysis.GpuTempLimit(84, false).Cause == "gpu-temp-limit" && SessionAnalysis.GpuTempLimit(87, false).Cause == "gpu-heat");
            // Жалобы: «видеокарта упирается в максимальную температуру 46 градусов» и своя запись: «предел» 74 и 59 °C при 78,6 °C в той же игре.
            var cold = Run(Make((i, a) => { a[i].Fps = 60; }).Select((x, i) => { x.GpuTemp = 46; if (i >= 60) { x.LimitThermal = true; x.GpuClock = 2100; } return x; }).ToList());
            Check("сигнал температуры при 46 °C — не «предел», а «горячей не была»; просадка им не объясняется",
                cold.GpuThermalLimitPct == 0 && cold.GpuTempSignalPct > 50 && cold.Notes.Any(n => n.Contains("46"))
                && !cold.Notes.Any(n => n.Contains("занижен") || n.Contains("Почистите радиатор") || n.Contains("предела температуры")) && cold.Dips.All(d => !d.Cause.StartsWith("gpu-temp") && d.Cause != "gpu-heat"));
            var mixed = Run(Make((i, a) => { a[i].Fps = 60; a[i].GpuTemp = 59; a[i].GpuClock = 2100; a[i].LimitThermal = true; }).Select((x, i) => { if (i < 50) x.GpuTemp = 78.6; return x; }).ToList());
            Check("«предел 59 °C» в игре, где карта доходила до 78,6 °C, — не причина и не вывод", mixed.GpuTempSignalPct == null && mixed.Dips.All(d => !d.Cause.StartsWith("gpu-temp") && d.Cause != "gpu-heat" && d.Cause != "gpu-power"));
            var brief = Run(Make((i, a) => { a[i].Fps = 60; a[i].GpuTemp = 70; a[i].GpuClock = 2100; a[i].LimitThermal = true; }));
            Check("сигнал на три замера у негорячей карты — не вывод", brief.GpuThermalLimitPct == 0 && brief.Dips.All(d => d.Cause != "gpu-temp-limit"));
            Check("возврат профиля NVIDIA: сказано про перезапуск игры и про оставшийся лимит", NvidiaProfiles.RestoreTail(false, 171).Contains("171") && !NvidiaProfiles.RestoreTail(false, 0).Contains("FPS") && NvidiaProfiles.RestoreTail(false, 0).Length > 10);
            Check("предел видеокарты из Windows: 46 °C — мусор, 95 °C — предел", double.IsNaN(Kmt.LimitFromDeci(460)) && Kmt.LimitFromDeci(950) == 95);
            GameSession Old(double t, double max, double pct) => new() { MaxTemp = max, GpuThermalTempC = t, GpuThermalLimitPct = pct, Dips = new List<FpsDip> { new() { FromFps = 140, ToFps = 60, Cause = "gpu-temp-limit", Detail = $"предел ({t} °C)" } } };
            var o59 = Old(59, 78.6, 0.6); var o74 = Old(74, 81.5, 40); var o70 = Old(70, 71, 40);
            Check("старые записи: 59 и 74 °C при более горячей карте пересмотрены, настоящий предел 70 °C остался, второй раз — без изменений",
                SessionAnalysis.ReconsiderTemp(o59) && o59.Dips[0].Cause == "unknown" && SessionAnalysis.ReconsiderTemp(o74) && o74.GpuTempSignalPct == 40 && o74.GpuThermalLimitPct == 0
                && !SessionAnalysis.ReconsiderTemp(o70) && o70.Dips[0].Cause == "gpu-temp-limit" && !SessionAnalysis.ReconsiderTemp(o59));
            var brake = Run(Make((i, a) => { a[i].Fps = 60; a[i].GpuTemp = 68; a[i].GpuClock = 900; a[i].LimitHardware = true; }));
            Check("аварийный сигнал питания при 68 °C → «питание видеокарты», не «нагрев»",
                brake.Dips?.Count == 1 && brake.Dips[0].Cause == "gpu-power" && !brake.Dips[0].Detail.Contains("нагрев"));

            // Длительный предел 70 °C — замечание без «почистите радиатор».
            var longLimit = Run(Make((i, a) => { }).Select((x, i) => { if (i >= 60) { x.LimitThermal = true; x.GpuTemp = 70; x.GpuClock = 2200; } return x; }).ToList());
            Check("замечание о пределе 70 °C — «это не перегрев», без «почистите радиатор»",
                (L.Code != "ru" || longLimit.Notes.Any(n => n.Contains("не перегрев"))) && !longLimit.Notes.Any(n => n.Contains("Почистите радиатор")));

            // --- старые сессии (записаны 1.5.0 и раньше) исправляются при чтении
            var old = new GameSession
            {
                Game = "старая", Start = start, End = start.AddMinutes(30), MinRamGb = 9, MaxTemp = 70, MaxPagesIn = 3000,
                GpuThermalLimitPct = 0, GpuHardLimitPct = 12,
                Dips = new List<FpsDip>
                {
                    new() { At = start.AddMinutes(5), Seconds = 3, FromFps = 140, ToFps = 60, Cause = "ram", Detail = "Свободной памяти оставалось 9,0 ГБ, Windows доставала данные из файла подкачки." },
                    new() { At = start.AddMinutes(9), Seconds = 3, FromFps = 140, ToFps = 70, Cause = "gpu-heat", Detail = "Видеокарта сбросила частоту из-за нагрева (70 °C)." },
                },
            };
            bool repaired = SessionAnalysis.RepairOld(old);
            Check("старая сессия: «память» при 9 ГБ → «диск», «нагрев» по сигналу питания → «питание видеокарты»",
                repaired && old.Dips[0].Cause == "disk" && old.Dips[1].Cause == "gpu-power");
            old.Notes = SessionRecorder.BuildNotes(old);
            Check("старая сессия: замечания пересобраны без ложной подкачки", !old.Notes.Any(n => n.Contains("читала данные с диска")));
            var fine = new GameSession { MinRamGb = 0.6, MaxTemp = 88, GpuThermalLimitPct = 20, Dips = new List<FpsDip> { new() { Cause = "ram" }, new() { Cause = "gpu-heat" } } };
            Check("настоящие нехватка памяти и перегрев не трогаются", !SessionAnalysis.RepairOld(fine) && fine.Dips[0].Cause == "ram" && fine.Dips[1].Cause == "gpu-heat");

            // --- проверка кода 1.5.0: одно событие — один вывод, максимум и минимум из разных моментов — не вывод
            SessionAnalysis.TestTotalRamGb = 16;
            // Карта грузится при 6 ГБ свободных (подгрузка 2500 стр/с), а 1,3 ГБ свободно — минутой позже, без подкачки.
            var apart = Run(Make((i, a) => { }).Select((x, i) => { if (i == 40) { x.PagesIn = 2500; x.RamAvail = 6; } if (i == 90) x.RamAvail = 1.3; return x; }).ToList());
            Check("подгрузка при 6 ГБ и 1,3 ГБ свободных в другой момент (16 ГБ) → без «файла подкачки»",
                apart.PagingSamples == 0 && !apart.Notes.Any(n => n.Contains("читала данные с диска")));
            var together = Run(Make((i, a) => { }).Select((x, i) => { if (i >= 90 && i <= 139) { x.PagesIn = 2500; x.RamAvail = 1.3; } return x; }).ToList());
            Check("подгрузка 2500 стр/с при 1,3 ГБ свободных в те же секунды → «файл подкачки»",
                together.PagingSamples == 50 && (L.Code != "ru" || together.Notes.Any(n => n.Contains("читала данные с диска"))));
            var oldApart = new GameSession { MinRamGb = 1.3, MaxPagesIn = 3000, Dips = new List<FpsDip> { new() { Cause = "disk" } } };
            Check("старая сессия без совпадения по времени (просадки не «память») → без «файла подкачки»",
                !SessionAnalysis.PagingHurt(oldApart) && !SessionRecorder.BuildNotes(oldApart).Any(n => n.Contains("читала данные с диска")));

            // hw_slowdown NVIDIA включается и от перегрева: при 86 °C это нагрев, а не «разъём питания».
            var hotBrake = Run(Make((i, a) => { }).Select((x, i) => { if (i >= 60) { x.LimitThermal = true; x.LimitHardware = true; x.GpuTemp = 86; x.GpuClock = 2200; } return x; }).ToList());
            Check("перегрев с hw_slowdown → один вывод о нагреве, без «разъёма питания»",
                hotBrake.GpuHardLimitPct == 0 && (L.Code != "ru" || hotBrake.Notes.Any(n => n.Contains("из-за нагрева"))) && !hotBrake.Notes.Any(n => n.Contains("разъём питания") || n.Contains("по сигналу")));

            // «Чаще всего — подгрузка с диска», когда 190 рывков из 200 без видимой причины, — неправда.
            var mostlyOther = new GameSession { Smoothness = 50, StutterPerMin = 6, StutterKinds = new List<StutterGroup> { new() { Kind = "disk", Count = 10 }, new() { Kind = "other", Count = 190 } } };
            var mostlyDisk = new GameSession { Smoothness = 50, StutterPerMin = 6, StutterKinds = new List<StutterGroup> { new() { Kind = "disk", Count = 150 }, new() { Kind = "other", Count = 50 } } };
            Check("плавность: «чаще всего — …» только для самого частого вида рывков",
                (L.Code != "ru" || SessionRecorder.BuildNotes(mostlyOther).Any(n => n.StartsWith("Плавность") && !n.Contains("чаще всего")))
                && (L.Code != "ru" || SessionRecorder.BuildNotes(mostlyDisk).Any(n => n.Contains("чаще всего — подгрузка с диска"))));

            // Сессия, записанная по исправленным правилам, при чтении не «чинится»: нагрев в просадке при видеокарте ниже 50 %
            // (не вошёл в GpuThermalLimitPct) и отдельный сигнал питания не превращают нагрев в «питание».
            var fresh = new GameSession { MaxTemp = 88, GpuThermalLimitPct = 0, GpuHardLimitPct = 6, PagingSamples = 0, Dips = new List<FpsDip> { new() { Cause = "gpu-heat" } } };
            Check("новая сессия при чтении не меняется", !SessionAnalysis.RepairOld(fresh) && fresh.Dips[0].Cause == "gpu-heat");
            // Свернули игру (Alt+Tab) — она сама снизила FPS до 30: это не «резкая просадка» с выдуманной причиной.
            var alt = Run(Make((i, a) => { a[i].Fps = 30; a[i].Gpu = 30; a[i].Unfocused = true; }));
            var lnch = Run(Make((i, a) => { a[i].Fps = 60; }).Select(x => { x.Unfocused = true; return x; }).ToList());
            Check("FPS упал, пока игра была свёрнута, → не просадка; окно у лаунчера всю игру → просадки ищутся как обычно",
                alt.Dips?.Count == 0 && lnch.Dips?.Count == 1);
            Check("порог «нагревалась до …» — 87 °C: 84 °C — рабочая цель видеокарты", SessionAnalysis.HotMaxTempC(false) == 87 && SessionAnalysis.HotMaxTempC(true) == 90);

            // --- необоснованные выводы 1.5.0 (25.11)
            Check("300 → 140 FPS в худшем 1 % — не замечание; 140 → 45 — замечание", !SessionAnalysis.RoughLow(300, 140) && SessionAnalysis.RoughLow(140, 45));
            var high = Run(Make((i, a) => { a[i].Fps = 90; }));
            Check("150 → 90 FPS на несколько секунд — не «резкая просадка»", high.Dips?.Count == 0);
            var menu = Run(Make((i, a) => { }).Select((x, i) => { if (i is >= 60 and <= 70) { x.Fps = 60; x.Gpu = 25; x.Cpu = 15; x.MaxCore = 40; } return x; }).ToList());
            Check("меню с лимитом 60 FPS (видеокарта и процессор отдыхают) — не просадка", menu.Dips?.Count == 0);
            var scene = Run(Make((i, a) => { }).Select((x, i) => { if (i is >= 60 and < 150) x.Fps = 70; return x; }).ToList());
            Check("новая тяжёлая карта на две минуты — не просадка, а новая норма", scene.Dips?.Count == 0);
            var warm = Run(Make((i, a) => { a[i].Fps = 60; }).Select(x => { x.LimitThermal = true; x.GpuTemp = 84; return x; }).ToList());
            Check("видеокарта всю игру у предела температуры, частота в просадке не упала → причина не «нагрев»", warm.Dips?.Count == 1 && warm.Dips[0].Cause == "gpu");
            var capped = Run(Make((i, a) => { }).Select((x, i) => { x.Fps = 163 + (i % 3) * 0.3; x.Gpu = 60; x.MaxCore = 97; return x; }).ToList());
            Check("лимит 163 FPS и занятое ядро → не «ограничивает процессор»", capped.BoundCpuPct == 0 && capped.BoundOtherPct == 100);
            var free = Run(Make((i, a) => { }).Select((x, i) => { x.Fps = 110 + i * 7 % 40; x.Gpu = 60; x.MaxCore = 97; return x; }).ToList());
            Check("FPS гуляет, ядро занято, видеокарта нет → «ограничивает процессор»", free.BoundCpuPct > 90);
            var oneCore = Run(Make((i, a) => { }).Select((x, i) => { x.Cpu = 30; x.MaxCore = 98; x.Ghz = 1.8; return x; }).ToList());
            Check("занято одно ядро, остальные спят на низкой частоте → не «процессор ниже базовой»", (oneCore.CpuSlowPct ?? 0) == 0);
            // Жалоба: «файл подкачки выключен, а программа пишет, что игра его использует».
            SessionAnalysis.TestPagefile = false;
            Check("файл подкачки выключен: 1,2 ГБ свободных и чтение 3000 стр/с → не «нехватка памяти»; 0,5 ГБ → нехватка",
                !SessionAnalysis.MemoryShort(1.2, 3000, 16) && SessionAnalysis.MemoryShort(0.5, 0, 16));
            var noFile = Run(Make((i, a) => { }).Select((x, i) => { if (i >= 90 && i <= 94) { x.PagesIn = 8000; x.RamAvail = 1.3; x.Fps = 50; x.Gpu = 70; } return x; }).ToList());
            Check("файл подкачки выключен: просадка при чтении файлов → «диск», о подкачке ни слова",
                noFile.Dips?.Count == 1 && noFile.Dips[0].Cause == "disk" && !noFile.Notes.Any(n => n.Contains("подкачк") || n.Contains("читала данные с диска")));
            var was = new GameSession { MinRamGb = 0.5, PagingSamples = 50, AvgFps = 120, Dips = new()
                { new() { FromFps = 140, ToFps = 50, Seconds = 3, Cause = "ram", Detail = "Свободной памяти оставалось 1,3 ГБ, Windows доставала данные из файла подкачки." },
                  new() { FromFps = 140, ToFps = 50, Seconds = 3, Cause = "ram", Detail = "Свободной памяти оставалось 0,5 ГБ, Windows доставала данные из файла подкачки. Больше всего занимали: Chrome 2,0 ГБ." } },
                StutterKinds = new() { new() { Kind = "memory", Count = 9, Value = 1.1 } } };
            SessionAnalysis.Reconsider(was);
            Check("запись 1.5.0 без файла подкачки: 1,3 ГБ → «диск»; 0,5 ГБ → «память», но без слов о подкачке",
                was.Dips[0].Cause == "disk" && was.Dips[1].Cause == "ram" && !was.Dips[1].Detail.Contains("подкачк") && was.Dips[1].Detail.Contains("0") && was.StutterKinds[0].Kind == "disk");
            SessionAnalysis.TestPagefile = null;
            GameSession Net(Action<GameSession> set) { var g = new GameSession { Start = start, End = start.AddMinutes(60), Seconds = 3600 }; set(g); return g; }
            Check("3 паузы по 0,3 с за час — не «обрывы»; 12 пауз до 2 с — обрывы",
                !SessionAnalysis.NetTrouble(Net(g => { g.NetGaps = 3; g.NetMaxGapSec = 0.3; })) && SessionAnalysis.NetTrouble(Net(g => { g.NetGaps = 12; g.NetMaxGapSec = 2; })));
            Check("потери пинга в одиночной игре и при чистом сервере — не замечание",
                !SessionAnalysis.LossTrouble(Net(g => g.LossPct = 5)) && !SessionAnalysis.LossTrouble(Net(g => { g.LossPct = 5; g.Server = "1.2.3.4"; g.ServerLossPct = 0; }))
                && SessionAnalysis.LossTrouble(Net(g => { g.LossPct = 5; g.Server = "1.2.3.4"; g.ServerPingBlocked = true; })));
            Check("пинг «гулял» — только в сетевой игре", !SessionAnalysis.JitterTrouble(Net(g => g.JitterMs = 40)));
            Check("плавность: 160 FPS и худший 1 % 91 FPS — почти 100; худший 1 % 45 FPS — ниже",
                SessionAnalysis.SmoothnessScore(0, 1.8, 10.95) == 100 && SessionAnalysis.SmoothnessScore(0, 2.5, 22) == 60);
            var gen = new GameSession { AvgFps = 190, Low1Fps = 80, Low01Fps = 60, StutterPerMin = 3500, Stutters = 70000, Smoothness = 0,
                Frames = new FrameTimeline { MedianMs = 2.2, P99Ms = 12.5, PlayMinutes = 20, Jolts = new() }, StutterKinds = new() { new() { Kind = "cpu", Count = 70000 } } };
            SessionAnalysis.Reconsider(gen);
            var genNotes = SessionRecorder.BuildNotes(gen);
            Check("запись 1.5.0 с генерацией ×3 — плавность и 1 % не показываются, вместо обвинений — пояснение",
                gen.Smoothness == null && gen.Low1Fps == null && gen.StutterKinds == null && genNotes.Count == 1 && (L.En || genNotes[0].Contains("генерацией")));
            var v15 = new GameSession { AvgFps = 159.5, Low1Fps = 91, StutterPerMin = 10, Stutters = 100, Smoothness = 29, BoundGpuPct = 10, BoundCpuPct = 70, BoundOtherPct = 20,
                FpsSeries = Enumerable.Range(0, 200).Select(i => i % 10 == 0 ? 140.0 : 163).ToArray(),
                Frames = new FrameTimeline { MedianMs = 6.15, P99Ms = 10.95, PlayMinutes = 10, Jolts = Enumerable.Range(0, 100).Select(i => new FrameJolt { T = i, Ms = i < 80 ? 15 : 45 }).ToList() },
                StutterKinds = new() { new() { Kind = "disk", Count = 100 } }, Dips = new() { new() { FromFps = 160, ToFps = 95, Seconds = 3, Cause = "cpu" }, new() { FromFps = 160, ToFps = 40, Seconds = 3, Cause = "disk" } } };
            SessionAnalysis.Reconsider(v15);
            double once = v15.Smoothness ?? 0, bound = v15.BoundCpuPct ?? 0;
            SessionAnalysis.Reconsider(v15);
            Check($"запись 1.5.0 пересмотрена один раз: рывков {v15.Stutters}, плавность {v15.Smoothness}, процессор {v15.BoundCpuPct:0} %, просадок {v15.Dips.Count}",
                v15.Stutters == 20 && v15.Smoothness == 92 && once == 92 && bound < 10 && v15.BoundCpuPct == bound && v15.Dips.Count == 1 && v15.StutterKinds[0].Count == 20);
        }
        finally { SessionAnalysis.TestTotalRamGb = savedTotal; SessionAnalysis.TestPagefile = null; }
        bad = fails;
        lines.Insert(1, fails == 0 ? "  итог: все проверки пройдены" : $"  итог: не пройдено {fails}");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Разбор просадок на искусственной сессии с заранее известными причинами.</summary>
    private static string DipsCheck(out bool ok)
    {
        var start = new DateTime(2026, 1, 1, 20, 0, 0);
        var samples = new List<SessionSample>();
        for (int i = 0; i < 200; i++)
        {
            var s = new SessionSample
            {
                At = start.AddSeconds(i * 1.5), Fps = 150, Cpu = 40, MaxCore = 70, Ghz = 4.2, Gpu = 98, GpuTemp = 65, GpuClock = 2600,
                RamAvail = 3, PagesIn = 0, DiskBusy = 5, LimitPower = true,
            };
            if (i >= 60 && i <= 62) { s.Fps = 50; s.RamAvail = 0.5; s.PagesIn = 900; }      // память
            if (i >= 120 && i <= 121) { s.Fps = 60; s.MaxCore = 99; s.Gpu = 70; }           // процессор
            if (i == 169) s.Gpu = 80;                                                          // перед ней видеокарта не на пределе
            if (i == 170) { s.Fps = 70; s.Gpu = 80; }                                          // без видимой причины
            samples.Add(s);
        }
        var session = new GameSession { Game = "проверка", Start = start, End = start.AddSeconds(300) };
        SessionAnalysis.Apply(session, samples, 2.5, new Dictionary<int, string> { [61] = "Браузер 2,0 ГБ" }, new List<DateTime>());
        var causes = session.Dips?.Select(d => d.Cause).ToList() ?? new List<string>();
        ok = causes.SequenceEqual(new[] { "ram", "cpu", "unknown" })
             && (L.Code != "ru" || session.Dips[0].Detail.Contains("Браузер"))
             && session.BoundGpuPct > 90
             && session.GpuPowerLimitPct > 99 && session.CpuSlowPct == 0;
        return $"{(ok ? "OK  " : "FAIL")}  Просадки: найдено {causes.Count} ({string.Join(", ", causes)}), ожидалось 3 (ram, cpu, unknown); "
               + $"упор в видеокарту {session.BoundGpuPct:0} %, лимит питания {session.GpuPowerLimitPct:0} %, процессор ниже базы {session.CpuSlowPct:0} %"
               + Environment.NewLine + "      первая: " + session.Dips?.FirstOrDefault()?.Detail;
    }

    /// <summary>
    /// Решения, зависящие от производителя железа, на выдуманных данных: списки видеокарт (AMD + встроенная, две NVIDIA, Intel Arc, ноутбуки),
    /// строки версий драйверов AMD/Intel/NVIDIA, названия процессоров Intel/AMD/Snapdragon, память, батарея, лимит кадров под разные мониторы.
    /// Ничего не читает из системы. Возвращает отчёт; bad — число непройденных проверок.
    /// </summary>
    public static string GpuVendorChecks(out int bad)
    {
        var lines = new List<string>();
        int fails = 0;
        void Check(string what, bool good) { lines.Add((good ? "OK    " : "FAIL  ") + what); if (!good) fails++; }
        GpuAdapter A(string name, double vram, string vendor = null)
        {
            string v = vendor ?? GpuVendors.FromName(name);
            return new GpuAdapter { Name = name, Vendor = v, VramGb = vram, Integrated = GpuVendors.IsIntegrated(v, name) };
        }
        string Main(params GpuAdapter[] list) => GpuVendors.PickMain(list)?.Name ?? "";

        // --- какая видеокарта главная
        Check("Ryzen со встроенной + Radeon RX 7800 XT → RX 7800 XT",
            Main(A("AMD Radeon(TM) Graphics", 0.5), A("AMD Radeon RX 7800 XT", 16)) == "AMD Radeon RX 7800 XT");
        Check("ноутбук: Intel UHD + RTX 4060 Laptop → RTX 4060",
            Main(A("Intel(R) UHD Graphics", 0.1), A("NVIDIA GeForce RTX 4060 Laptop GPU", 8)) == "NVIDIA GeForce RTX 4060 Laptop GPU");
        Check("ноутбук: Radeon 780M (2 ГБ) + RTX 4070 Laptop → RTX 4070",
            Main(A("AMD Radeon 780M Graphics", 2), A("NVIDIA GeForce RTX 4070 Laptop GPU", 8)) == "NVIDIA GeForce RTX 4070 Laptop GPU");
        Check("две NVIDIA: GTX 1650 (4) + RTX 3060 (12) → RTX 3060",
            Main(A("NVIDIA GeForce GTX 1650", 4), A("NVIDIA GeForce RTX 3060", 12)) == "NVIDIA GeForce RTX 3060");
        Check("Intel UHD 770 + Arc A770 → Arc A770",
            Main(A("Intel(R) UHD Graphics 770", 0.1), A("Intel(R) Arc(TM) A770 Graphics", 16)) == "Intel(R) Arc(TM) A770 Graphics");
        Check("только встроенная + Parsec Virtual Display → встроенная",
            Main(A("Parsec Virtual Display Adapter", 0, ""), A("Intel(R) Iris(R) Xe Graphics", 0.1)) == "Intel(R) Iris(R) Xe Graphics");
        Check("пустой список → нет главной", GpuVendors.PickMain(new List<GpuAdapter>()) == null);

        // --- встроенная или отдельная
        (string Name, string Vendor, bool Integrated)[] kinds =
        {
            ("AMD Radeon(TM) Graphics", "AMD", true), ("AMD Radeon 780M Graphics", "AMD", true), ("AMD Radeon 890M", "AMD", true),
            ("AMD Radeon(TM) Vega 8 Graphics", "AMD", true), ("AMD Radeon(TM) RX Vega 11 Graphics", "AMD", true), ("AMD Radeon(TM) 8060S Graphics", "AMD", true),
            ("AMD Radeon RX 7600M XT", "AMD", false), ("Radeon (TM) RX 480 Graphics", "AMD", false), ("AMD Radeon RX 6700 XT", "AMD", false), ("AMD Radeon PRO W7800", "AMD", false),
            ("Intel(R) UHD Graphics 770", "Intel", true), ("Intel(R) Arc(TM) Graphics", "Intel", true), ("Intel(R) Arc(TM) 140V GPU (16GB)", "Intel", true),
            ("Intel(R) Arc(TM) A770 Graphics", "Intel", false), ("Intel(R) Arc(TM) A370M Graphics", "Intel", false), ("Intel(R) Arc(TM) B580 Graphics", "Intel", false),
            ("Intel(R) Iris(R) Xe MAX Graphics", "Intel", false), ("NVIDIA GeForce RTX 4060 Ti", "NVIDIA", false), ("Qualcomm(R) Adreno(TM) X1-85 GPU", "Qualcomm", true),
        };
        foreach (var (name, vendor, integrated) in kinds)
            Check($"{name}: {GpuVendors.FromName(name)}, {(integrated ? "встроенная" : "отдельная")}",
                GpuVendors.FromName(name) == vendor && GpuVendors.IsIntegrated(vendor, name) == integrated);
        Check("производитель по коду устройства: VEN_1002 → AMD, VEN_8086 → Intel, VEN_10DE → NVIDIA",
            GpuVendors.FromPnp(@"PCI\VEN_1002&DEV_747E&SUBSYS_0E0E1DA2") == "AMD" && GpuVendors.FromPnp(@"PCI\VEN_8086&DEV_A780") == "Intel"
            && GpuVendors.FromPnp(@"PCI\VEN_10DE&DEV_2803") == "NVIDIA" && GpuVendors.FromPnp(@"SWD\REMOTEDISPLAYENUM") == "");

        // --- счётчики Windows: загрузка нужной видеокарты, а не встроенной
        string igpu = "luid_0x00000000_0x0000a001", dgpu = "luid_0x00000000_0x0000b002";
        var engines = new List<(string, double)>
        {
            ("pid_100_luid_0x00000000_0x0000A001_phys_0_eng_0_engtype_3D", 10), ("pid_200_luid_0x00000000_0x0000A001_phys_0_eng_0_engtype_3D", 5),
            ("pid_300_luid_0x00000000_0x0000B002_phys_0_eng_0_engtype_3D", 40), ("pid_400_luid_0x00000000_0x0000B002_phys_0_eng_0_engtype_3D", 30),
            ("pid_300_luid_0x00000000_0x0000B002_phys_0_eng_3_engtype_Copy", 90), ("pid_300_luid_0x00000000_0x0000B002_phys_0_eng_5_engtype_VideoDecode", 95),
        };
        var e = GpuVendors.ParseEngine("pid_19688_luid_0x00000000_0x00010316_phys_0_eng_0_engtype_3D");
        Check($"разбор экземпляра счётчика → {e.Luid}, двигатель {e.Engine}, {e.Type}", e.Luid == "luid_0x00000000_0x00010316" && e.Engine == 0 && e.Type == "3D");
        Check($"загрузка отдельной видеокарты = 70 (получено {GpuVendors.Load(engines, dgpu):0}), встроенной = 15 ({GpuVendors.Load(engines, igpu):0})",
            GpuVendors.Load(engines, dgpu) == 70 && GpuVendors.Load(engines, igpu) == 15);
        Check("без адаптера — самая загруженная; без счётчиков — NaN",
            GpuVendors.Load(engines, "") == 70 && double.IsNaN(GpuVendors.Load(new List<(string, double)>(), dgpu)));
        Check("LUID в имени счётчика", GpuVendors.LuidKey(0, 0x10316) == "luid_0x00000000_0x00010316");
        Check("загрузку дают 3D и вычисления, а не копирование и видео",
            GpuVendors.IsLoadEngine("3D") && GpuVendors.IsLoadEngine("Compute_0") && GpuVendors.IsLoadEngine("High Priority 3D")
            && !GpuVendors.IsLoadEngine("Copy") && !GpuVendors.IsLoadEngine("VideoDecode") && !GpuVendors.IsLoadEngine("Video Codec_0"));
        Check("две NVIDIA: игра на второй (5 % и 80 %) → вторая; 70 и 75 % — прежняя остаётся",
            GpuVendors.PickBusiest(new[] { 5.0, 80 }, 0) == 1 && GpuVendors.PickBusiest(new[] { 70.0, 75 }, 0) == 0 && GpuVendors.PickBusiest(new[] { double.NaN, 20 }, -1) == 1);
        var smi = Metrics.ParseSmiLine("NVIDIA GeForce RTX 3060, 566.36, 45, 97, 6000, 12288, 150.5, 60, 1800, 170, Not Active, Not Active, Active, Not Active, Not Active, 00000000:01:00.0");
        Check("строка nvidia-smi: температура, загрузка, нагрев, адрес на шине",
            smi != null && smi.Temp == 45 && smi.Load == 97 && smi.LimitThermal && !smi.LimitPower && smi.Source == "00000000:01:00.0"
            && Metrics.ParseSmiLine("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver.") == null);

        // --- датчики Windows (D3DKMT): разбор байтов
        var perf = new byte[64];
        BitConverter.GetBytes(7_000_000_000UL / 7).CopyTo(perf, 8);   // 1000 МГц память
        BitConverter.GetBytes(0u).CopyTo(perf, 48);                    // вентилятор стоит
        BitConverter.GetBytes(455u).CopyTo(perf, 52);                  // 45,5 % от предела
        BitConverter.GetBytes(652u).CopyTo(perf, 56);                  // 65,2 °C
        var kp = new KmtPerf();
        Kmt.Decode(perf, ref kp);
        Check($"датчики Windows: {kp.TempC} °C, {kp.PowerPct} %, вентилятор {(double.IsNaN(kp.FanRpm) ? "нет оборотов" : kp.FanRpm.ToString())}",
            kp.TempC == 65.2 && kp.PowerPct == 45.5 && double.IsNaN(kp.FanRpm) && Math.Abs(kp.MemClockMhz - 1000) < 0.01);
        Check("нет датчика температуры (0) и мусор → NaN", double.IsNaN(Kmt.TempFromDeci(0)) && double.IsNaN(Kmt.TempFromDeci(65535)) && Kmt.TempFromDeci(400) == 40);
        var na = new GpuSample();
        Check("без датчиков: потребление и вентилятор — прочерк", na.PowerText == "—" && na.FanText == "—"
            && (L.Code != "ru" || new GpuSample { PowerPct = 12 }.PowerText == "12 % от макс." && new GpuSample { Power = 120 }.PowerText == "120 Вт"));

        // --- версии драйверов
        (string Vendor, string Raw, string Radeon, string Want)[] versions =
        {
            ("NVIDIA", "32.0.15.6636", null, "566.36"), ("NVIDIA", "31.0.15.5222", null, "552.22"), ("NVIDIA", "30.0.14.7005", null, "470.05"),
            ("NVIDIA", "32.0.16.3", null, "600.03"),
            ("AMD", "31.0.24033.1003", "24.3.1", "Adrenalin 24.3.1"), ("AMD", "32.0.12033.1030", " 25.3.1 ", "Adrenalin 25.3.1"),
            ("AMD", "31.0.21921.1000", null, "31.0.21921.1000"), ("AMD", "15.201.1151.1008", "15.7.1 Beta", "Adrenalin 15.7.1"),
            ("Intel", "32.0.101.6913", null, "32.0.101.6913"), ("Intel", "31.0.101.5186", null, "31.0.101.5186"),
        };
        foreach (var (vendor, raw, radeon, want) in versions)
        {
            string got = GpuDriver.FriendlyVersion(vendor, raw, radeon);
            Check($"версия {vendor} {raw}{(radeon == null ? "" : " / " + radeon.Trim())} → {got}", got == want);
        }
        Check("страницы загрузки есть у NVIDIA, AMD, Intel", GpuDriver.DownloadUrl("NVIDIA") != "" && GpuDriver.DownloadUrl("AMD") != "" && GpuDriver.DownloadUrl("Intel") != "");

        // --- раздел «Настройки … по играм» на чужих видеокартах
        Check("название раздела: NVIDIA — «Настройки NVIDIA по играм», AMD и Intel — «Настройки видеокарты по играм»",
            GpuVendors.SectionTitle("NVIDIA") == "Настройки NVIDIA по играм" && GpuVendors.SectionTitle("AMD") == "Настройки видеокарты по играм" && GpuVendors.SectionTitle("") == "Настройки видеокарты по играм");
        var amd = new NvState();
        NvidiaProfiles.Advise(amd, "AMD", "AMD Radeon RX 7800 XT", false, false, "", 157, 165, @"C:\fake\RadeonSoftware.exe", false);
        Check("AMD: подсказка про Anti-Lag и лимит 157, кнопка «Открыть AMD Software», без совета про батарею",
            amd.Reason.Contains("AMD Software") && amd.Advice[0].HasLaunch && amd.Advice[0].Text.Contains("Anti-Lag") && amd.Advice[0].Text.Contains("157")
            && !amd.Advice.Any(a => a.Title == "Электропитание"));
        var intel = new NvState();
        NvidiaProfiles.Advise(intel, "Intel", "Intel(R) UHD Graphics", true, false, "", 59, 60, "", true);
        Check("Intel встроенная на ноутбуке: без кнопки, с советами про встроенную графику и питание от сети",
            !intel.Advice.Any(a => a.HasLaunch) && intel.Advice.Any(a => a.Title == "Встроенная графика") && intel.Advice.Any(a => a.Title == "Электропитание")
            && intel.Advice[0].Text.Contains("Intel Graphics Software"));
        var basic = new NvState();
        NvidiaProfiles.Advise(basic, "AMD", "AMD Radeon RX 580", false, true, "", 138, 144, "", false);
        Check("драйвер не установлен: одна фраза, без советов", (L.Code != "ru" || basic.Reason.Contains("не установлен")) && basic.Advice.Count == 0);
        var nv = new NvState();
        NvidiaProfiles.Advise(nv, "NVIDIA", "NVIDIA GeForce RTX 4060", false, false, "Драйвер не отвечает", 157, 165, "", false);
        Check("NVIDIA без ответа драйвера: причина как есть", nv.Reason == "Драйвер не отвечает");

        // --- лимит кадров под разные мониторы
        var caps = new[] { (60, 59), (75, 73), (120, 116), (144, 138), (165, 157), (240, 224), (360, 324) };
        foreach (var (hz, want) in caps) Check($"монитор {hz} Гц → лимит {GameTuning.FrameCapFor(hz)} (ожидалось {want})", GameTuning.FrameCapFor(hz) == want && want < hz);

        // --- процессоры
        (string Cpu, string Socket, string Short, string Vendor)[] cpus =
        {
            ("12th Gen Intel(R) Core(TM) i5-12400F", "LGA1700", "Core i5-12400F", "Intel"),
            ("13th Gen Intel(R) Core(TM) i9-13980HX", "BGA", "Core i9-13980HX", "Intel"),
            ("12th Gen Intel(R) Core(TM) i7-1255U", "BGA", "Core i7-1255U", "Intel"),
            ("Intel(R) Core(TM) i7-10700K CPU @ 3.80GHz", "LGA1200", "Core i7-10700K", "Intel"),
            ("Intel(R) Core(TM) i5-9400F CPU @ 2.90GHz", "LGA1151", "Core i5-9400F", "Intel"),
            ("Intel(R) Core(TM) Ultra 7 265K", "LGA1851", "Core Ultra 7 265K", "Intel"),
            ("Intel(R) Core(TM) Ultra 7 155H", "BGA", "Core Ultra 7 155H", "Intel"),
            ("AMD Ryzen 7 7800X3D 8-Core Processor", "AM5", "Ryzen 7 7800X3D", "AMD"),
            ("AMD Ryzen 7 5800X3D 8-Core Processor", "AM4", "Ryzen 7 5800X3D", "AMD"),
            ("AMD Ryzen 5 5600X 6-Core Processor", "AM4", "Ryzen 5 5600X", "AMD"),
            ("AMD Ryzen 7 8700G w/ Radeon 780M Graphics", "AM5", "Ryzen 7 8700G", "AMD"),
            ("AMD Ryzen 9 7945HX with Radeon Graphics", "BGA", "Ryzen 9 7945HX", "AMD"),
            ("AMD Ryzen AI 9 HX 370 w/ Radeon 890M", "BGA", "Ryzen AI 9 HX 370", "AMD"),
            ("Snapdragon(R) X Elite - X1E78100 - Qualcomm(R) Oryon(TM) CPU", "BGA", "Snapdragon X Elite X1E78100", "Qualcomm"),
        };
        foreach (var (cpu, socket, shortName, vendor) in cpus)
        {
            string s = HardwareInfo.SocketFor(cpu), n = HardwareInfo.ShortCpu(cpu), v = HardwareInfo.CpuVendor(cpu);
            Check($"{cpu} → {s}, «{n}», {v}", s == socket && n == shortName && v == vendor);
        }
        // Название процессора не должно обрезаться (жалобы пользователей 1.5.0: «Ryzen 9 5900X 12-», «Ultra 7 155H» на чертеже).
        (string Raw, string Short, string WithVendor, string Blueprint)[] names =
        {
            ("AMD Ryzen 9 5900X 12-Core Processor", "Ryzen 9 5900X", "AMD Ryzen 9 5900X", "Ryzen 9 5900X"),
            ("AMD Ryzen Threadripper PRO 5995WX 64-Cores", "Ryzen Threadripper PRO 5995WX", "AMD Ryzen Threadripper PRO 5995WX", "Ryzen Threadripper PRO 5995WX"),
            ("12th Gen Intel(R) Core(TM) i5-12400F", "Core i5-12400F", "Intel Core i5-12400F", "i5-12400F"),
            ("11th Gen Intel(R) Core(TM) i7-11800H @ 2.30GHz", "Core i7-11800H", "Intel Core i7-11800H", "i7-11800H"),
            ("Intel(R) Core(TM) i7-8700 CPU @ 3.20GHz", "Core i7-8700", "Intel Core i7-8700", "i7-8700"),
            ("Intel(R) Core(TM) Ultra 7 155H", "Core Ultra 7 155H", "Intel Core Ultra 7 155H", "Core Ultra 7 155H"),
            ("Intel(R) Core(TM) 5 120U", "Core 5 120U", "Intel Core 5 120U", "Core 5 120U"),
            ("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", "Ryzen 7 7840HS", "AMD Ryzen 7 7840HS", "Ryzen 7 7840HS"),
            ("AMD Ryzen 5 PRO 4650G with Radeon Graphics", "Ryzen 5 PRO 4650G", "AMD Ryzen 5 PRO 4650G", "Ryzen 5 PRO 4650G"),
            ("Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz", "Xeon E5-2680 v4", "Intel Xeon E5-2680 v4", "Xeon E5-2680 v4"),
            ("Intel(R) Celeron(R) N4020 CPU @ 1.10GHz", "Celeron N4020", "Intel Celeron N4020", "Celeron N4020"),
            ("AMD Athlon Silver 3050U with Radeon Graphics", "Athlon Silver 3050U", "AMD Athlon Silver 3050U", "Athlon Silver 3050U"),
            ("AMD Ryzen 9 8940HX with Radeon Graphics", "Ryzen 9 8940HX", "AMD Ryzen 9 8940HX", "Ryzen 9 8940HX"),
            ("13th Gen Intel(R) Core(TM) i9-13980HX", "Core i9-13980HX", "Intel Core i9-13980HX", "i9-13980HX"),
        };
        foreach (var (raw, shortName, withVendor, bp) in names)
        {
            string a = HardwareInfo.ShortCpu(raw), b = HardwareInfo.ShortCpu(raw, withVendor: true), c = HardwareInfo.BlueprintCpu(raw);
            Check($"название целиком: «{raw}» → «{a}» / «{b}» / чертёж «{c}»", a == shortName && b == withVendor && c == bp);
        }
        Check("разъём из Windows, если модель незнакома: «AM5» → AM5, «U3E1» → пусто",
            HardwareInfo.SocketFor("AMD Ryzen Embedded V3C48", "AM5") == "AM5" && HardwareInfo.SocketFor("Some CPU", "U3E1") == "");

        // --- чипсет
        (string Cpu, string Board, string Want)[] boards =
        {
            ("12th Gen Intel(R) Core(TM) i5-12400F", "PRO B760-P WIFI DDR4 (MS-7D98)", "Intel B760"),
            ("Intel(R) Core(TM) i7-10700K", "PRIME B460M-A", "Intel B460"),
            ("Intel(R) Core(TM) i9-14900K", "ROG MAXIMUS Z790 HERO", "Intel Z790"),
            ("AMD Ryzen 7 7800X3D", "X670E AORUS MASTER", "AMD X670E"),
            ("AMD Ryzen 5 5600X", "ROG STRIX B550-F GAMING", "AMD B550"),
            ("AMD Ryzen 7 9800X3D", "MAG B650M MORTAR WIFI (MS-7D76)", "AMD B650"),
            ("11th Gen Intel(R) Core(TM) i5-1135G7", "X515EA", ""),
            ("AMD Ryzen 7 7840HS", "FA507XV", ""),
        };
        foreach (var (cpu, board, want) in boards) Check($"чипсет {board} → «{HardwareInfo.ChipsetFor(cpu, board)}»", HardwareInfo.ChipsetFor(cpu, board) == want);

        // --- память
        Check("тип памяти по коду SMBIOS: 26 DDR4, 34 DDR5, 35 LPDDR5, 30 LPDDR4",
            HardwareInfo.RamTypeFor(26, 3200) == "DDR4" && HardwareInfo.RamTypeFor(34, 6000) == "DDR5" && HardwareInfo.RamTypeFor(35, 7500) == "LPDDR5" && HardwareInfo.RamTypeFor(30, 4266) == "LPDDR4");
        Check("без кода: по маркировке G.Skill F5- → DDR5, по скорости 3200 → DDR4, ничего → пусто",
            HardwareInfo.RamTypeFor(0, 6000, new[] { "F5-6000J3038F16G" }) == "DDR5" && HardwareInfo.RamTypeFor(0, 3200) == "DDR4" && HardwareInfo.RamTypeFor(0, 0) == "");
        Check("скорость в МТ/с: DDR5 2400 (половина) → 4800, DDR4 3200 → 3200, нет настроенной → паспортная",
            HardwareInfo.RamMts(34, 2400, 4800) == 4800 && HardwareInfo.RamMts(26, 3200, 3200) == 3200 && HardwareInfo.RamMts(26, 0, 2666) == 2666);
        Check("производитель планок: 80CE000080CE → Samsung, 0x029E → Corsair, Unknown → пусто, Kingston → Kingston",
            HardwareInfo.RamMaker("80CE000080CE") == "Samsung" && HardwareInfo.RamMaker("0x029E") == "Corsair" && HardwareInfo.RamMaker("Unknown") == ""
            && HardwareInfo.RamMaker("Kingston") == "Kingston" && HardwareInfo.RamMaker("Micron Technology") == "Micron" && HardwareInfo.RamMaker("04CD") == "G.Skill");

        // --- накопители: тип по шине и носителю
        Check("тип диска: NVMe по шине, SATA SSD/HDD по носителю, USB, неизвестно → пусто",
            PhysDisk.KindOf("NVMe", "SSD") == "NVMe" && PhysDisk.KindOf("NVMe", "Unspecified") == "NVMe" && PhysDisk.KindOf("SATA", "SSD") == "SSD"
            && PhysDisk.KindOf("SATA", "HDD") == "HDD" && PhysDisk.KindOf("USB", "Unspecified") == "USB" && PhysDisk.KindOf("SATA", "Unspecified") == "" && PhysDisk.KindOf(null, null) == "");

        // --- батарея ноутбука
        Check("полоса поддержки: адрес — boosty.to по https, тексты переведены", Support.BoostyUrl.StartsWith("https://boosty.to/", StringComparison.Ordinal)
            && (L.Code == "ru" || (L.T(Support.Bold) != Support.Bold && L.T(Support.Rest) != Support.Rest && L.T(Support.Button) != Support.Button)));
        Check("настольный: про батарею ничего", BatteryInfo.Advice(new BatteryInfo(), true) == "");
        string onBattery = BatteryInfo.Advice(new BatteryInfo { HasBattery = true, OnBattery = true, Percent = 42 }, true);
        Check("ноутбук от батареи: предупреждение с зарядом", onBattery.Contains("42") && (L.Code != "ru" || onBattery.Contains("от батареи") && onBattery.Contains("зарядку")));
        Check("ноутбук на зарядке: совет играть от зарядки", BatteryInfo.Advice(new BatteryInfo { HasBattery = true, OnBattery = false, Percent = 100 }, false) is { Length: > 0 } chargerText && (L.Code != "ru" || chargerText.Contains("от зарядки")));

        bad = fails;
        return $"Чужое железо (выдуманные данные): {(fails == 0 ? "все проверки пройдены" : "не пройдено " + fails)}" + Environment.NewLine
               + string.Join(Environment.NewLine, lines.Select(l => "  " + l));
    }
}
