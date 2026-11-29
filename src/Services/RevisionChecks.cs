namespace PulsePC.Services;

/// <summary>
/// Самопроверка ревизии выводов вне «Сессий» (план надёжности 1.6.0, 29.11.2026): каждый найденный ложный вывод —
/// здесь случай, на котором он врал, и что программа обязана сказать теперь. Выдуманные данные, ничего не меняется.
/// </summary>
public static class RevisionChecks
{
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        bool? nv = null; string gpuName = GameTuning.GpuName;
        try
        {
            // Память: в песочнице Windows таблица платы — 1 × 1 ГБ, а Windows видит 4 ГБ.
            Check("память: планки 1 ГБ при 4 ГБ в Windows — не верим планкам, объём 4 ГБ",
                !MemoryProfile.SticksMatch(1, 4) && MemoryProfile.RealTotalGb(1, 4) == 4);
            Check("память: 16 ГБ планок при 15,3 в Windows (встроенная графика) — верим планкам",
                MemoryProfile.SticksMatch(16, 15.3) && MemoryProfile.RealTotalGb(16, 15.3) == 16);
            Check("память: 8 ГБ планок при 6 ГБ в Windows (ноутбук отдал 2 ГБ графике) — верим планкам", MemoryProfile.SticksMatch(8, 6));
            Check("память: Windows не прочитана — верим планкам", MemoryProfile.RealTotalGb(16, 0) == 16);
            var one = new MemSetup { Sticks = { new MemStick { SizeGb = 1 } }, SticksUnsure = true };
            Check("память: планкам не верим — о каналах ничего не говорим", MemoryProfile.Channels(one).Kind == ChannelKind.None);
            var oneSlot = new MemSetup { Sticks = { new MemStick { SizeGb = 16 } }, Slots = 1 };
            Check("память: слот один — «вторая планка» не советуется", MemoryProfile.Channels(oneSlot).Kind == ChannelKind.None);
            var desk = new MemSetup { Sticks = { new MemStick { SizeGb = 8 } }, Slots = 2 };
            Check("память: одна планка при двух слотах — совет остаётся", MemoryProfile.Channels(desk).Kind == ChannelKind.OneStick);

            // «Совет по апгрейду»: 8 ГБ, а в трёх играх памяти хватало — не «докупите», а «хватало».
            var ram8 = new RamInfo { Slots = 2, Loaded = true, Sticks = { new RamStick { SizeGb = 4, Slot = "A1" }, new RamStick { SizeGb = 4, Slot = "B1" } } };
            var fine = UpgradeAdvisor.Advise(new AdvisorInput { Ram = ram8, WindowsRamGb = 7.8, Facts = new SessionFacts { Count = 3, RamMeasured = 3, RamShort = 0, RamWorst = 2.5 } });
            Check("апгрейд: 8 ГБ и памяти в играх хватало — нет «мало», есть «хватало»",
                !fine.Any(a => a.Title.Contains("мало для новых игр")) && fine.Any(a => a.Title == "Памяти в играх хватало"));
            var noGames = UpgradeAdvisor.Advise(new AdvisorInput { Ram = ram8, WindowsRamGb = 7.8, Facts = new SessionFacts() });
            Check("апгрейд: 8 ГБ и игр ещё нет — «мало» остаётся", noGames.Any(a => a.Title.Contains("мало для новых игр")));
            var vm = new RamInfo { Slots = 2, Loaded = true, Sticks = { new RamStick { SizeGb = 1, Slot = "A1" } } };
            var vmAdv = UpgradeAdvisor.Advise(new AdvisorInput { Ram = vm, WindowsRamGb = 4, Facts = new SessionFacts() });
            Check("апгрейд: виртуальная машина (1 планка 1 ГБ при 4 ГБ) — нет «одноканального режима», объём 4 ГБ",
                !vmAdv.Any(a => a.Title.StartsWith("Память работает в одноканальном")) && vmAdv.Any(a => a.Title.StartsWith("4")));

            // Дата драйвера: у встроенных драйверов Windows — 21.06.2006.
            Check("драйвер: дата 21.06.2006 — не дата", !GpuDriver.PlausibleDate(new DateTime(2006, 6, 21)));
            Check("драйвер: дата из будущего — не дата", !GpuDriver.PlausibleDate(DateTime.Today.AddDays(30)));
            Check("драйвер: прошлогодняя дата — дата", GpuDriver.PlausibleDate(DateTime.Today.AddDays(-400)));

            // Диски: одно правило для всех разделов.
            var unknown = new PhysDisk { Health = "Unknown" };
            Check("диск «Unknown» (USB, виртуальный) — не неисправен и не «исправен», а не видно",
                !unknown.Bad && !unknown.ReportsFailure && !unknown.HealthKnown && !unknown.Fine);
            var readErr = new PhysDisk { Health = "Healthy", ReadErrors = 2 };
            Check("диск: исправен по себе, но ошибки чтения — плох, не «исправен» (случай WD5000)", readErr.Bad && !readErr.Fine);
            var worn = new PhysDisk { Health = "Healthy", Wear = 85 };
            Check("диск: износ 85 % — плох", worn.Bad && !worn.Fine);
            Check("диск: «healthy» маленькими буквами — исправен", new PhysDisk { Health = "healthy" }.Fine);
            Check("диск: Warning — сообщает о сбое", new PhysDisk { Health = "Warning" }.ReportsFailure);

            // «Верните прошлую версию драйвера»: только при настоящей смене версии и если журнал покрывает время «до».
            var now = DateTime.Now; var inst = now.AddDays(-4);
            var fl = Enumerable.Range(0, 6).Select(i => new StabilityChecks.Failure { Time = now.AddDays(-3).AddHours(i * 9), Kind = "reset" }).ToList();
            var none = new List<(DateTime, double)>();
            Check("драйвер: переустановлена та же версия — совета откатить нет", StabilityChecks.DriverWorseFinding(inst, "621.24", fl, none, now, "621.24") == null);
            Check("драйвер: прошлая версия не видна (игр до установки не было) — совета нет", StabilityChecks.DriverWorseFinding(inst, "621.24", fl, none, now, null) == null);
            Check("драйвер: журнал начинается после установки — сравнивать не с чем, совета нет",
                StabilityChecks.DriverWorseFinding(inst, "621.24", fl, none, now, "610.47", inst.AddHours(1)) == null);
            Check("драйвер: 610.47 → 621.24, до — тихо, после — 6 сбросов — совет есть",
                StabilityChecks.DriverWorseFinding(inst, "621.24", fl, none, now, "610.47", now.AddDays(-60)) != null);
            Check("вылет в модуле графики — сбой видеодрайвера, в своём коде игры — нет",
                StabilityChecks.GpuModule("nvwgf2umx.dll") && StabilityChecks.GpuModule("amdxc64.dll") && StabilityChecks.GpuModule("d3d12core.dll")
                && !StabilityChecks.GpuModule("UnityPlayer.dll") && !StabilityChecks.GpuModule("ntdll.dll") && !StabilityChecks.GpuModule(""));

            // «Игровые настройки Windows: N из M»: реклама — не игровая настройка; неизвестное — не «выключено».
            Check("настройки: реклама не идёт в счёт игровых", !Tweaks.Counts(new TweakItem { Title = "Реклама и рекомендации Windows выключены", Applied = false }));
            Check("настройки: значения нет и поведение Windows не видно — не «выключено»",
                !Tweaks.Counts(new TweakItem { Title = "Аппаратное планирование видеокарты (HAGS)", Applied = false, Unclear = () => true }));
            Check("настройки: выключено по-настоящему — в счёт", Tweaks.Counts(new TweakItem { Title = "Фоновая запись игр выключена", Applied = false, Unclear = () => false }));
            Check("настройки: проверить не удалось — не в счёт", !Tweaks.Counts(new TweakItem { Title = "Игровой режим включён", Applied = null }));

            // DLSS — только RTX.
            nv = true; GameTuning.IsNvidia = true;
            GameTuning.GpuName = "NVIDIA GeForce GTX 1660 SUPER";
            Check("DLSS: GTX 1660 — не советуется", !GameTuning.HasDlss);
            GameTuning.GpuName = "NVIDIA GeForce RTX 4060 Ti";
            Check("DLSS: RTX 4060 Ti — советуется", GameTuning.HasDlss);
            GameTuning.GpuName = "";
            Check("DLSS: название ещё не прочитано — решает производитель", GameTuning.HasDlss);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            GameTuning.GpuName = gpuName;
            if (nv != null) GameTuning.IsNvidia = GpuVendors.MainVendor == "NVIDIA";
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
