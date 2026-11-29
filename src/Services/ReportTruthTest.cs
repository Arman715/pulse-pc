namespace PulsePC.Services;

/// <summary>
/// Проверка отчёта на выдуманных играх (ничего в системе не меняет). Первая половина — здоровые игры со всем, что бывает у каждого: меню,
/// Alt+Tab, загрузки уровней, смена карты, одиночные пики температуры, диска и памяти, потерянный пинг, пара пауз сервера, антивирус на
/// пару секунд. В них не должно быть ни одного замечания. Вторая — настоящие неполадки: каждая обязана найтись, и только она.
/// Запуск: PulsePC.exe --feature-test ReportTruthTest файл.txt
/// </summary>
internal static class ReportTruthTest
{
    private static readonly DateTime T0 = new(2026, 11, 20, 21, 0, 0);

    /// <summary>Выдуманная игра: замеры раз в 1,5 с и кадры.</summary>
    private sealed class Play
    {
        public List<SessionSample> X = new();
        public List<(double Sec, double Ms)> Hitches = new();      // долгие кадры
        public List<DateTime> Gaps = new();
        public GameSession S = new();
        public double Minutes;
    }

    private static Play Healthy(Random rnd, double minutes)
    {
        var p = new Play { Minutes = minutes };
        double R(double a, double b) => a + rnd.NextDouble() * (b - a);
        int kind = rnd.Next(3);                                    // 0 — держит видеокарта, 1 — процессор, 2 — лимит FPS
        double fps = R(70, 320), cap = kind == 2 ? new[] { 60.0, 120, 144, 163, 237 }[rnd.Next(5)] : 0;
        double temp = R(58, 84), ram = rnd.Next(3) == 0 ? R(1.1, 1.6) : R(2.2, 20), clock = R(1800, 2800), ghz = R(3.6, 5.0);
        int n = (int)(minutes * 40);
        for (int i = 0; i < n; i++)
        {
            double f = cap > 0 ? cap * R(0.995, 1.002) : fps * R(0.88, 1.12);
            p.X.Add(new SessionSample
            {
                At = T0.AddSeconds(i * 1.5), Fps = f, Cpu = R(25, 60), Ghz = kind == 1 ? ghz * 0.8 : ghz,
                MaxCore = kind == 1 ? R(90, 100) : R(45, 85), Gpu = kind == 0 ? R(95, 99) : kind == 1 ? R(50, 80) : R(40, 80),
                GpuTemp = temp + R(-2, 2), GpuClock = clock * R(0.97, 1.02), RamAvail = ram + R(-0.2, 0.2), PagesIn = rnd.Next(30) == 0 ? R(2000, 60000) : R(0, 300),
                DiskBusy = rnd.Next(40) == 0 ? 100 : R(0, 20), GameIoMBs = rnd.Next(25) == 0 ? R(20, 200) : R(0, 4), VramGb = R(7.8, 7.95), LimitPower = kind == 0,
                LimitThermal = temp > 82 && rnd.Next(30) == 0, PingMs = rnd.Next(200) == 0 ? 180 : R(8, 40), Top = Array.Empty<ProcShot>(),
            });
        }
        void Span(int len, Action<SessionSample, int> set)
        {
            int at = 60 + rnd.Next(Math.Max(1, n - 120));
            for (int k = at; k < Math.Min(n - 8, at + len); k++) { var x = p.X[k]; var b = new[] { x }; Apply(ref b[0], set, k - at); p.X[k] = b[0]; }
        }
        static void Apply(ref SessionSample x, Action<SessionSample, int> set, int k) { box = x; set(x, k); x = box; }
        // меню или лобби со своим лимитом FPS
        bool hotLobby = rnd.Next(2) == 0;
        Span(rnd.Next(10, 60), (x, k) => { box.Fps = 60; box.Gpu = 20; box.Cpu = 12; box.MaxCore = 35; box.GpuClock = 900; });
        // Alt+Tab
        Span(rnd.Next(2, 25), (x, k) => { box.Unfocused = true; box.Fps = 30; box.Gpu = 15; box.RamAvail = Math.Max(0.4, box.RamAvail - 1.5); });
        // загрузка уровня: кадров нет, диск занят, после неё два рваных замера
        Span(8, (x, k) => { box.Fps = k < 6 ? double.NaN : 25; box.DiskBusy = 100; box.GameIoMBs = 400; box.PagesIn = 90000; box.Gpu = 10; });
        // тяжёлая карта
        double heavier = R(0.7, 0.9);
        if (cap == 0) Span(rnd.Next(100, 300), (x, k) => { if (box.Gpu >= 35 && box.Cpu > 15 && !box.Unfocused) box.Fps *= heavier; });
        // по одному пику
        Span(1, (x, k) => box.GpuTemp = 88);
        Span(1, (x, k) => box.RamAvail = 0.7);
        if (rnd.Next(3) == 0) for (int i = 0; i < n; i++) if (i % 10 < 3) { box = p.X[i]; box.GameIoMBs = Math.Max(box.GameIoMBs, 40); p.X[i] = box; }   // игра то и дело читает файлы
        Span(1, (x, k) => box.LimitHardware = true);
        Span(2, (x, k) => box.Top = new[] { new ProcShot { Name = "MsMpEng", Cpu = 20, Io = 60 } });
        // лобби с занятой видеокартой (PUBG)
        if (hotLobby) Span(rnd.Next(14, 60), (x, k) => { if (double.IsNaN(box.Fps) || box.Unfocused) return; box.Fps = 62 * (0.995 + 0.01 * rnd.NextDouble()); box.Gpu = 95; box.Cpu = 12; box.MaxCore = 35; box.GpuClock = 2750; box.GameIoMBs = 1; box.PagesIn = 50; });
        // долгие кадры: пара рывков за игру и много «коротких», которых не видно
        for (int i = 0; i < minutes / 2; i++) p.Hitches.Add((R(40, minutes * 60 - 20), R(30, 60)));
        for (int i = 0; i < minutes * 15; i++) p.Hitches.Add((R(40, minutes * 60 - 20), R(12, 18)));
        double median = p.X.Where(x => !double.IsNaN(x.Fps)).Select(x => x.Fps).OrderBy(v => v).ElementAt(n / 2 - 20);
        p.S.Server = rnd.Next(2) == 0 ? "1.2.3.4" : null;
        p.S.AvgPingMs = R(3, 60); p.S.JitterMs = R(0.5, 18); p.S.LossPct = R(0, 1.9);
        if (p.S.Server != null) { p.S.NetGaps = rnd.Next(4); p.S.NetMaxGapSec = R(0.25, 3); p.S.ServerLossPct = R(0, 3); p.S.ServerPingMs = R(10, 90); p.S.ServerJitterMs = R(0.5, 25); }
        else { p.S.LossPct = R(0, 8); p.S.JitterMs = R(1, 60); }          // одиночная игра: связь с интернетом ей не важна
        return p;
    }

    [ThreadStatic] private static SessionSample box;

    private static void Each(Play p, Func<int, bool> when, Action set)
    {
        for (int i = 0; i < p.X.Count; i++)
            // Портится сама игра, а не меню и не свёрнутое окно.
            if (when(i) && p.X[i].Gpu >= 35 && !p.X[i].Unfocused && !double.IsNaN(p.X[i].Fps)) { box = p.X[i]; set(); p.X[i] = box; }
    }

    private static GameSession Build(Play p)
    {
        var (s, r) = Inputs(p);
        SessionAnalysis.Apply(s, p.X, 2.5, new Dictionary<int, string>(), p.Gaps);
        SessionAnalysis.ApplyFrames(s, r, p.X);
        SessionCulprits.Apply(s, p.X, r, new List<DateTime>());
        s.Notes = SessionRecorder.BuildNotes(s);
        return s;
    }

    /// <summary>Подставная игра для проверки сохранения замеров (SessionRaw): сессия до разбора, замеры, кадры.</summary>
    internal static (GameSession Base, List<SessionSample> X, FpsResult R) RawSample(int seed, bool sick)
    {
        var rnd = new Random(seed);
        var p = Healthy(rnd, 6);
        if (sick) Each(p, i => i >= 90 && i < 110, () => { box.Fps *= 0.45; box.RamAvail = 0.3; box.PagesIn = 30000; });
        var (s, r) = Inputs(p);
        return (s, p.X, r);
    }

    /// <summary>
    /// Игра с просадками известной причины — для меры качества «разума» (MindChecks): каждые 70 замеров на 2 замера в самой игре
    /// подмешивается одна и та же беда. truth: ram, disk, heat, power, cpu, gpu, scene (игра сама рисует меньше), noise (FPS упал,
    /// датчики ничего не показали).
    /// </summary>
    internal static GameSession Labeled(int seed, string truth)
    {
        var p = Healthy(new Random(seed), 15);
        Action hit = truth switch
        {
            "ram" => () => { box.Fps = 28; box.RamAvail = 0.4; box.PagesIn = 9000; },
            "disk" => () => { box.Fps = 25; box.DiskBusy = 100; box.GameIoMBs = 150; box.Gpu = 40; box.RamAvail = 6; },
            "heat" => () => { box.Fps = 50; box.LimitThermal = true; box.GpuTemp = 88; box.GpuClock *= 0.8; box.Gpu = 97; },
            "power" => () => { box.Fps = 50; box.LimitHardware = true; box.GpuClock = 600; box.Gpu = 95; },
            "cpu" => () => { box.Fps = 45; box.MaxCore = 100; box.Cpu = 92; box.Gpu = 55; },
            "gpu" => () => { box.Fps = 55; box.Gpu = 99; },
            "scene" => () => { box.Fps = 30; box.Gpu = 18; box.Cpu = 12; box.MaxCore = 30; box.DiskBusy = 3; box.GameIoMBs = 0.5; box.PagesIn = 20; box.LimitThermal = false; box.LimitHardware = false; },
            _ => () => { box.Fps = 40; },
        };
        // «Тяжёлая сцена» — только в игре, где видеокарта обычно не у предела: иначе разница не видна никому.
        if (truth == "gpu") for (int i = 0; i < p.X.Count; i++) { box = p.X[i]; if (box.Gpu > 85) box.Gpu = 70; box.LimitPower = false; p.X[i] = box; }
        Each(p, i => i % 70 is 0 or 1 && i > 60 && i < p.X.Count - 30, hit);
        return Build(p);
    }

    private static (GameSession S, FpsResult R) Inputs(Play p)
    {
        // Кадры — через тот же разбор, что и настоящие (FpsCapture), по FPS из замеров и с долгими кадрами из списка.
        var cap = new FpsCapture { Clock = () => T0 };
        cap.Feed("Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents");
        var rnd = new Random(1);
        var hitch = new Queue<(double Sec, double Ms)>(p.Hitches.OrderBy(h => h.Sec));
        double t = 0, end = p.X.Count * 1.5;
        while (t < end)
        {
            var x = p.X[Math.Min(p.X.Count - 1, (int)(t / 1.5))];
            double ms = double.IsNaN(x.Fps) ? 3000 : 1000 / x.Fps * (0.94 + rnd.NextDouble() * 0.12);
            if (hitch.Count > 0 && t >= hitch.Peek().Sec) { double h = hitch.Dequeue().Ms; if (!double.IsNaN(x.Fps)) ms = Math.Max(ms, h); }
            t += ms / 1000;
            cap.Away = x.Unfocused;
            cap.Feed(FormattableString.Invariant($"game.exe,1,0x1,DXGI,0,0,0,{t:0.0000},0.5,{ms:0.000}"));
        }
        var r = cap.Result();
        var s = p.S;
        s.Game = "Игра"; s.Start = T0; s.End = T0.AddSeconds(end); s.Seconds = end; s.VramTotalGb = 8; s.MaxVramGb = p.X.Max(x => x.VramGb);
        s.MaxTemp = p.X.Max(x => x.GpuTemp);
        s.TempSeries = p.X.Select(x => x.GpuTemp).ToArray();
        s.AvgFps = r.Avg; s.Low1Fps = r.Low1; s.Low01Fps = r.Low01;
        return (s, r);
    }

    public static string SelfTest()
    {
        var log = new List<string>();
        int fails = 0, checks = 0;
        double total = SessionAnalysis.TestTotalRamGb;
        bool? file = SessionAnalysis.TestPagefile;
        try
        {
            SessionAnalysis.TestTotalRamGb = 16;
            string calm = L.T("Замечаний нет: в записанных показателях проблем не найдено.");
            for (int seed = 0; seed < 240; seed++)
            {
                SessionAnalysis.TestPagefile = seed % 4 != 0;
                var s = Build(Healthy(new Random(seed), 4 + seed % 7 * 3));
                checks++;
                if (s.Notes.Count != 1 || s.Notes[0] != calm || s.Dips.Count > 0)
                {
                    fails++;
                    log.Add($"  FAIL здоровая игра №{seed}: FPS {s.AvgFps:0}/{s.Low1Fps:0}, плавность {s.Smoothness}, рывков/мин {s.StutterPerMin}, просадок {s.Dips.Count} ({string.Join(", ", s.Dips.Select(d => $"{d.FromFps:0}→{d.ToFps:0} {d.Seconds} с {d.Cause}"))}): {string.Join(" | ", s.Notes)}");
                }
            }
            SessionAnalysis.TestPagefile = true;

            // Настоящие неполадки: что испортить → что обязано найтись.
            void Bad(string what, Action<Play> spoil, Func<GameSession, bool> found, int maxNotes)
            {
                for (int seed = 500; seed < 512; seed++)
                {
                    var p = Healthy(new Random(seed), 15);
                    spoil(p);
                    var s = Build(p);
                    checks++;
                    if (!found(s) || s.Notes.Count > maxNotes)
                    { fails++; log.Add($"  FAIL {what}, №{seed}: {string.Join(" | ", s.Notes)}; просадки: {string.Join(", ", s.Dips.Select(d => d.Cause))}"); }
                }
            }
            bool Note(GameSession s, string ru) => L.En ? s.Notes.Count > 0 && !s.Notes[0].StartsWith(calm) : s.Notes.Any(n => n.Contains(ru));
            Bad("нехватка памяти", p => Each(p, i => i is > 100 and < 300, () => box.RamAvail = 0.4), s => Note(s, "Не хватало памяти"), 3);
            Bad("просадки из-за памяти", p => Each(p, i => i % 60 is 0 or 1 && i > 60 && i < 500, () => { box.Fps = 28; box.RamAvail = 0.5; box.PagesIn = 9000; box.Unfocused = false; }),
                s => s.Dips.Count >= 3 && s.Dips.Count(d => d.Cause == "ram") >= s.Dips.Count - 2, 5);
            Bad("перегрев", p => Each(p, i => i > 60, () => { box.GpuTemp = 89; box.LimitThermal = true; box.Gpu = 97; box.GpuClock *= 0.85; }), s => Note(s, "из-за нагрева"), 2);
            Bad("сигнал питания", p => Each(p, i => i % 4 == 0, () => { box.LimitHardware = true; box.GpuClock = 600; box.Gpu = 95; }), s => Note(s, "по сигналу"), 2);
            Bad("процессор сбрасывает частоту", p => Each(p, i => i > 60, () => { if (box.Cpu > 15) { box.Cpu = 90; box.MaxCore = 100; box.Ghz = 1.4; } }), s => Note(s, "ниже базовой частоты"), 2);
            Bad("обрывы сервера", p => { p.S.Server = "1.2.3.4"; p.S.NetGaps = 25; p.S.NetMaxGapSec = 2; p.S.LossPct = 0.2; p.S.JitterMs = 2; }, s => Note(s, "прерывались"), 2);
            Bad("потери", p => { p.S.Server = "1.2.3.4"; p.S.LossPct = 6; p.S.ServerLossPct = 5; p.S.JitterMs = 2; }, s => Note(s, "пакетов"), 2);
            Bad("рывки", p => { for (int i = 0; i < 400; i++) p.Hitches.Add((40 + i * 2.1, 90)); }, s => Note(s, "Плавность"), 3);
            Bad("просадки из-за диска", p => Each(p, i => i % 50 is 0 or 1 && i > 60 && i < 500, () => { box.Fps = 25; box.DiskBusy = 100; box.GameIoMBs = 150; box.Gpu = 40; box.Unfocused = false; box.RamAvail = 6; }),
                s => s.Dips.Count >= 3 && s.Dips.Count(d => d.Cause == "disk") >= s.Dips.Count - 2, 4);

            // --- то, что нашла независимая проверка 25.11
            void One(string what, bool ok, string detail = "") { checks++; if (!ok) { fails++; log.Add($"  FAIL {what}: {detail}"); } }
            string Notes(GameSession s) => $"плавность {s.Smoothness}, рывков {s.Stutters}, остановок {s.Freezes}, просадок {string.Join(",", s.Dips?.Select(d => d.Cause) ?? new string[0])}: {string.Join(" | ", s.Notes ?? new())}";
            for (int seed = 900; seed < 906; seed++)
            {
                var p = Healthy(new Random(seed), 15);
                Each(p, i => i is >= 300 and < 310, () => { box.Fps = 8 + box.Fps * 7 % 12; box.Gpu = 20; box.Cpu = 15; box.MaxCore = 40; });
                var s = Build(p);
                One($"игра 15 с еле шла при отдыхающей видеокарте (№{seed}) — просадка, а не «меню»", s.Dips.Count > 0 || p.X[300].Gpu > 30 || p.X.Skip(300).Take(10).Any(x => x.Unfocused || x.GpuClock == 900), Notes(s));

                p = Healthy(new Random(seed), 15);
                for (int i = 0; i < p.X.Count; i++) { box = p.X[i]; box.Unfocused = false; if (box.Gpu < 35) { box.Gpu = 90; box.Fps = 100; } if (double.IsNaN(box.Fps)) box.Fps = 100; box.GameIoMBs = 1; p.X[i] = box; }
                for (int i = 0; i < 5; i++) p.Hitches.Add((100 + i * 150, 3000));
                s = Build(p);
                One($"кадры останавливались на 3 с (№{seed}) — видно", s.Freezes >= 4 && s.Events.Any(e => e.Kind == "pause") && (L.En || s.Notes.Any(n => n.Contains("останавливались"))), Notes(s));

                p.Hitches.Clear();
                for (int i = 0; i < 12; i++) { double at = 60 + i * 60; p.Hitches.Add((at, 600)); for (int k = 0; k < 6; k++) p.Hitches.Add((at + 0.6 + k * 0.05, 50)); }
                s = Build(p);
                One($"замирание и догоняющие кадры (№{seed}) — не теряются", s.Freezes >= 10, Notes(s));

                // Окно игры принадлежит другому процессу: признак переднего плана ненадёжен.
                for (int i = 0; i < p.X.Count; i++) { box = p.X[i]; box.Unfocused = true; p.X[i] = box; }
                s = Build(p);
                One($"окно у другого процесса (№{seed}) — рывки видны", s.Freezes >= 10, Notes(s));

                // Игра читает файлы треть времени, рывки — когда попало: причина не «диск».
                var rr = new Random(seed);
                p = Healthy(new Random(seed), 20);
                for (int i = 0; i < p.X.Count; i++) { box = p.X[i]; box.GameIoMBs = i % 10 < 3 ? 60 : 1; box.MaxCore = i % 10 is 4 or 5 or 6 ? 99 : 60; box.DiskBusy = 5; p.X[i] = box; }
                p.Hitches.Clear();
                for (int i = 0; i < 120; i++) p.Hitches.Add((40 + rr.NextDouble() * 1100, 60));
                s = Build(p);
                int other = s.StutterKinds.Where(g => g.Kind is "other" or "shader").Sum(g => g.Count);
                One($"случайные совпадения (№{seed}) — не причина", other * 10 >= 8 * s.StutterKinds.Sum(g => g.Count), string.Join(", ", s.StutterKinds.Select(g => g.Kind + g.Count)));

                // Лобби 65 % времени при 60 FPS, бой при 200 и занятом ядре: вывод — по бою.
                p = Healthy(new Random(seed), 20);
                for (int i = 0; i < p.X.Count; i++)
                {
                    box = p.X[i]; box.Unfocused = false; bool lobby = i % 200 < 130;
                    box.Fps = lobby ? 60 : 170 + rr.NextDouble() * 60; box.Gpu = lobby ? 20 : 65; box.Cpu = lobby ? 10 : 50; box.MaxCore = lobby ? 30 : 97; box.GameIoMBs = 1; box.LimitHardware = false; box.RamAvail = 6;
                    p.X[i] = box;
                }
                p.Hitches.Clear();
                s = Build(p);
                One($"лобби дольше боя (№{seed})", s.AvgFps > 150 && s.FpsCap == null && s.BoundCpuPct > 80 && s.Dips.Count == 0, $"FPS {s.AvgFps:0}, лимит {s.FpsCap}, процессор {s.BoundCpuPct:0} %, {Notes(s)}");
            }
            // PUBG: лобби ровно 62 FPS при 95 % видеокарты, бой под лимитом 157 при 75 %; на входе в лобби — остановка кадров.
            for (int seed = 0; seed < 6; seed++)
            {
                var rp = new Random(900 + seed);
                var p = Healthy(new Random(seed), 25);
                for (int i = 0; i < p.X.Count; i++)
                {
                    box = p.X[i]; int at = i % 250; bool lobby = at >= 210, way = at is >= 200 and < 210;
                    box.Unfocused = false; box.LimitHardware = false; box.LimitThermal = false; box.RamAvail = 5; box.PagesIn = way ? 20000 : 50; box.GameIoMBs = way ? 40 : 1; box.DiskBusy = 5; box.Top = Array.Empty<ProcShot>();
                    box.Fps = lobby ? 61.7 + 0.8 * rp.NextDouble() : way ? (at < 203 ? double.NaN : 70 + 50 * rp.NextDouble()) : Math.Min(157.3, 125 + 50 * rp.NextDouble());
                    box.Gpu = lobby ? 94.5 : way ? 60 : 75; box.Cpu = lobby ? 25 : way ? 28 : 58; box.MaxCore = lobby ? 55 : 78; box.GpuClock = 2800;
                    p.X[i] = box;
                }
                p.Hitches.Clear();
                var s = Build(p);
                One($"лобби с занятой видеокартой (№{seed}): ни просадок, ни худшего 1 % из него, лимит части игры виден", s.Dips.Count == 0 && s.Low1Fps > 100 && s.FpsCap == null && s.FpsCapPart is >= 155 and <= 159 && s.BoundGpuPct < 5,
                    $"1 % {s.Low1Fps:0}, лимит {s.FpsCapPart} ({s.FpsCapPct} %), видеокарта {s.BoundGpuPct:0} %, {string.Join(", ", s.Dips.Select(d => $"{d.FromFps:0}→{d.ToFps:0} {d.Seconds} с {d.Cause}"))}");
            }
            {
                // Настоящая тяжёлая сцена: видеокарта 98 %, FPS не ровный — остаётся просадкой.
                var rp = new Random(31); var p = Healthy(new Random(31), 15);
                for (int i = 0; i < p.X.Count; i++)
                {
                    box = p.X[i]; bool smoke = i is >= 300 and < 312;
                    box.Unfocused = false; box.LimitHardware = false; box.LimitThermal = false; box.RamAvail = 5; box.PagesIn = 50; box.GameIoMBs = 1; box.DiskBusy = 5; box.Top = Array.Empty<ProcShot>();
                    box.Fps = smoke ? 55 + 14 * rp.NextDouble() : 145 + 15 * rp.NextDouble(); box.Gpu = smoke ? 98 : 80; box.Cpu = smoke ? 30 : 58; box.MaxCore = 70; box.GpuClock = 2800;
                    p.X[i] = box;
                }
                p.Hitches.Clear();
                var s = Build(p);
                One("тяжёлая сцена с занятой видеокартой остаётся просадкой", s.Dips.Count >= 1 && s.Dips.All(d => d.Cause == "gpu"), string.Join(", ", s.Dips.Select(d => d.Cause)));
                // Долгое падение при ждущей видеокарте — «процессор или сама игра», а не «не видно».
                p = Healthy(new Random(32), 15);
                for (int i = 0; i < p.X.Count; i++)
                {
                    box = p.X[i]; bool town = i is >= 300 and < 312;
                    box.Unfocused = false; box.LimitHardware = false; box.LimitThermal = false; box.RamAvail = 5; box.PagesIn = 50; box.GameIoMBs = 1; box.DiskBusy = 5; box.Top = Array.Empty<ProcShot>();
                    box.Fps = town ? 75 + 14 * rp.NextDouble() : 145 + 15 * rp.NextDouble(); box.Gpu = town ? 52 : 75; box.Cpu = town ? 67 : 58; box.MaxCore = 82; box.GpuClock = 2800;
                    p.X[i] = box;
                }
                p.Hitches.Clear();
                s = Build(p);
                One("падение при ждущей видеокарте — процессор или сама игра", s.Dips.Count >= 1 && s.Dips.All(d => d.Cause == "game"), string.Join(", ", s.Dips.Select(d => d.Cause)));
            }
            var rnd2 = new Random(3);
            var avg = Enumerable.Range(0, 240).Select(_ => Enumerable.Range(0, 20).Average(__ => 90 + rnd2.NextDouble() * 20)).ToArray();
            One("лимит FPS не находится по усреднённому графику", double.IsNaN(SessionAnalysis.CapOf(new GameSession { Start = T0, End = T0.AddHours(2), FpsSeries = avg }))
                && double.IsNaN(SessionAnalysis.CapOf(new GameSession { Rules = SessionAnalysis.RecordedRules, Start = T0, End = T0.AddMinutes(10), FpsSeries = Enumerable.Repeat(60.0, 200).ToArray() })));
            var g = new GameSession { Game = "Игра", Start = T0, End = T0.AddMinutes(30), Rules = 3, AvgFps = 190, StutterPerMin = 3500, FpsSeries = Enumerable.Repeat(190.0, 240).ToArray(),
                Frames = new FrameTimeline { BucketSec = 3, Median = Enumerable.Repeat(2.2, 600).ToArray(), Worst = Enumerable.Repeat(12.0, 600).ToArray(), MedianMs = 2.2, P99Ms = 12, PlayMinutes = 30, Jolts = new() } };
            var gv = SessionTrim.View(g, 5);
            One("генерация кадров и «не учитывать начало»: 1 % не выдумывается, пояснение на месте", gv.Low1Fps == null && gv.Stutters == null && gv.Notes.Count == 1 && (L.En || gv.Notes[0].Contains("генерацией")), string.Join(" | ", gv.Notes));
            var nofps = ShareCard.Bottleneck(new GameSession { BoundGpuPct = 5, BoundCpuPct = 80, BoundOtherPct = 15 });
            One("без записи FPS — не «ограничивает процессор»", nofps != null && (L.En || !nofps.Value.Verdict.Contains("граничивает")), nofps?.Verdict);

            // Вывод «что ограничивало FPS» — по тому, что есть на самом деле.
            void Verdict(string what, Action<Play> set, string ru)
            {
                var p = Healthy(new Random(77), 15);
                for (int i = 0; i < p.X.Count; i++) { box = p.X[i]; box.Unfocused = false; box.Cpu = 40; box.MaxCore = 60; box.Gpu = 60; box.Fps = 100 + i * 13 % 60; p.X[i] = box; }
                set(p);
                var v = ShareCard.Bottleneck(Build(p));
                checks++;
                if (v == null || (!L.En && !v.Value.Verdict.Contains(ru))) { fails++; log.Add($"  FAIL вывод «{what}»: {v?.Verdict}"); }
            }
            Verdict("видеокарта", p => Each(p, _ => true, () => box.Gpu = 98), "видеокарта");
            Verdict("процессор", p => Each(p, _ => true, () => box.MaxCore = 98), "процессор");
            Verdict("лимит FPS", p => Each(p, _ => true, () => { box.Fps = 144; box.MaxCore = 99; }), "144");
            Verdict("ничего не видно", p => { }, "не видно");
        }
        catch (Exception ex) { fails++; log.Add("  FAIL " + ex); }
        finally { SessionAnalysis.TestTotalRamGb = total; SessionAnalysis.TestPagefile = file; }
        return (fails == 0 ? $"OK (проверок: {checks})" : $"FAIL: {fails} из {checks}") + Environment.NewLine + string.Join(Environment.NewLine, log);
    }
}
