using System.Diagnostics;
using System.Globalization;

namespace PulsePC.Services;

public class FpsResult
{
    public double Avg, Low1, Low01;
    public long Frames;
    public double[] Series = Array.Empty<double>();

    // Время кадров (с версии 1.5): по секундам по часам Windows, отдельные рывки и паузы (свёрнутая игра, загрузка).
    public List<FrameSecond> PerSecond = new();
    public List<FrameSpike> Spikes = new();
    /// <summary>Рывков за всю запись (кадр вдвое дольше обычного и дольше хотя бы на 8 мс).</summary>
    public long Stutters;
    /// <summary>Обычное (медианное) время кадра и время кадра в худшем 1 %, мс.</summary>
    public double MedianMs, P99Ms;
    public List<(DateTime From, DateTime To)> Pauses = new();
    /// <summary>
    /// Генерация кадров (DLSS Frame Generation, FSR FG, AFMF, XeSS-FG): во сколько раз кадров на экране больше, чем рисует
    /// сама игра (1 — генерации не было). При генерации время кадра, 1 % и рывки считаются по кадрам на экране.
    /// </summary>
    public double GenFactor = 1;
    /// <summary>FPS самой игры без сгенерированных кадров (NaN — генерации не было или её не видно).</summary>
    public double AppAvg = double.NaN;
    /// <summary>Время каждого кадра в десятых долях миллисекунды, по секундам (FrameSecond.First); null — запись слишком длинная.</summary>
    public ushort[] FrameLog;
    /// <summary>То же по времени на экране (нужно при генерации кадров).</summary>
    public ushort[] DisplayLog;
    /// <summary>Была генерация кадров: 1 % и обычный кадр считаются по экрану.</summary>
    public bool ByDisplay;
    /// <summary>Секунды самой игры: без меню, загрузок и свёрнутого окна (заполняет SessionAnalysis.ApplyFrames).</summary>
    public List<FrameSecond> Play;
    public List<FrameSpike> PlaySpikes;
    public bool PlaySoft;

    /// <summary>Средний FPS, худший 1 % и 0,1 %, обычный и худший кадр — по кадрам выбранных секунд. null — кадров мало.</summary>
    public (double Avg, double Low1, double Low01, double MedianMs, double P99Ms, long Stutters, double Minutes, double GenFactor)? Summarize(List<FrameSecond> seconds, bool soft = false)
    {
        var FrameLog = ByDisplay && DisplayLog != null ? DisplayLog : this.FrameLog;
        if (FrameLog == null || seconds == null) return null;
        var hist = new int[65536];
        long n = 0, stutters = 0, app = 0;
        double sum = 0;
        foreach (var s in seconds)
        {
            if (s.First < 0 || s.First + s.Frames > FrameLog.Length) return null;
            for (int i = s.First; i < s.First + s.Frames; i++) { hist[FrameLog[i]]++; sum += FrameLog[i] / 10.0; n++; }
            stutters += s.Stutters + (soft ? s.Soft : 0);
            app += s.AppFrames;
        }
        if (n < 300 || sum <= 0) return null;
        double Ms(double p)
        {
            long target = (long)Math.Ceiling(n * p), seen = 0;
            for (int i = 0; i < hist.Length; i++) { seen += hist[i]; if (seen >= target) return Math.Max(0.1, i / 10.0); }
            return 0;
        }
        double p99 = Ms(0.99);
        return (1000.0 * n / sum, 1000 / p99, 1000 / Ms(0.999), Ms(0.5), p99, stutters, seconds.Count / 60.0, ByDisplay && app > 0 ? Math.Round((double)n / app, 1) : 1);
    }

    /// <summary>Итог без первых N минут записи (N — номер по порядку, с единицы): для «Не учитывать начало».</summary>
    public List<FpsHead> Heads = new();
}

/// <summary>Итог записи кадров без первых Minutes минут сессии.</summary>
public sealed class FpsHead
{
    public int Minutes;
    public double Avg, Low1, Low01, MedianMs, P99Ms, GenFactor = 1, AppAvg = double.NaN;
    public long Stutters;
    /// <summary>Сколько минут шли кадры (без пауз).</summary>
    public double PlayMinutes;
}

/// <summary>Одна секунда записи кадров: сколько кадров, обычное и худшее время кадра, сколько рывков.</summary>
public struct FrameSecond
{
    public DateTime At;
    public int Frames, Stutters;
    public float P50, P99, Max;
    /// <summary>Где в FpsResult.FrameLog лежат кадры этой секунды (−1 — не сохранены).</summary>
    public int First;
    /// <summary>В эту секунду игра была не на переднем плане.</summary>
    public bool Away;
    /// <summary>Рывки, пока игра была не на переднем плане или в неё только что вернулись: считаются, только если признак ненадёжен.</summary>
    public int Soft;
    /// <summary>Кадров нарисовала сама игра (без сгенерированных).</summary>
    public int AppFrames;
}

/// <summary>Рывок: кадр, который шёл заметно дольше обычного.</summary>
public struct FrameSpike
{
    public DateTime At;
    public float Ms, NormalMs;
    /// <summary>Игра была не на переднем плане (или в неё только что вернулись).</summary>
    public bool Soft;
}

/// <summary>Кадры за последние секунды (для оверлея): сколько кадров в окне, худший 1 % и обычный FPS, время кадра по отрезкам, мс.</summary>
public readonly record struct RecentFrames(int Count, double Low1Fps, double MedianFps, float[] FrameMs, double AppFps = double.NaN);

/// <summary>
/// Идущая игра для оверлея: процесс, запись кадров (null — кадры не пишутся: нет прав администратора или игра с античитом
/// уровня ядра) и пинг до сервера игры (NaN — сервер не найден или не отвечает на ping).
/// </summary>
public sealed class LiveGameFeed
{
    public int Pid { get; init; }
    public string Game { get; init; } = "";
    /// <summary>Имя процесса игры без .exe (окно может принадлежать другому процессу с тем же именем).</summary>
    public string Image { get; init; } = "";
    public FpsCapture Frames { get; init; }
    /// <summary>Почему кадры не записываются: «cautious» — осторожный режим, «off» — запись FPS выключена или нет прав; пусто — записываются.</summary>
    public string NoFps { get; init; } = "";
    public Func<double> ServerPingMs { get; init; } = () => double.NaN;
    /// <summary>Пинг до сервера для оверлея: значение, «это узел перед сервером», «сервер игры найден».</summary>
    public Func<(double Ms, bool Near, bool Found)> ServerPing { get; init; } = () => (double.NaN, false, false);
}

/// <summary>
/// Запись кадров игры через PresentMon (тот же инструмент, на котором работает CapFrameX).
/// PresentMon только слушает события Windows о выводе кадров и в процесс игры не вмешивается.
/// Кадры читаются потоком и сразу сворачиваются в статистику — файлов на диске не остаётся.
/// </summary>
public sealed class FpsCapture
{
    /// <summary>Своё имя сеанса трассировки у каждой записи: остановка прошлой игры не задевает следующую.</summary>
    private readonly string sessionName = EtwSessions.NewName("Fps");
    private readonly object gate = new();
    private readonly int[] histogram = new int[2001];        // время кадра с шагом 0,1 мс; последняя ячейка - всё, что дольше 200 мс
    /// <summary>
    /// То же, но только кадры, пока игра на переднем плане. Свёрнутую игру Windows и сама игра притормаживают (30 FPS в фоне) —
    /// в «худший 1 %» и средний FPS такие кадры попадать не должны, иначе отчёт пишет «просадки» там, где человек не играл.
    /// </summary>
    private readonly int[] histogramFocus = new int[2001];
    private long framesFocus;
    private double sumMsFocus;
    /// <summary>Игра сейчас не на переднем плане (ставит запись сессии на каждом замере).</summary>
    public volatile bool Away;
    private readonly List<double> series = new();            // средний FPS по пятисекундным отрезкам
    private Process process;
    private string exe;
    private bool headerSeen;
    private int colFrame = -1, colTime = -1, colDisp = -1, colSim = -1, colType = -1;
    private int colNeed = 2;                // сколько полей строки разбирать: нужный столбец с наибольшим номером + 2
    // Генерация кадров. Кадры самой игры видны двумя путями: по меткам NVIDIA Reflex (MsBetweenSimulationStart есть только
    // у кадров, которые нарисовала игра) и по типу кадра (FrameType: AMD AFMF, Intel XeSS-FG). Остальные кадры — сгенерированные.
    private long appFrames, simRows, genRows;
    private int secondAppFrames;
    /// <summary>Генерация замечена: дальше время кадра берётся по экрану (MsBetweenDisplayChange), а не между вызовами Present —
    /// сгенерированные кадры приходят пачками, и промежутки между ними ложно выглядят как рывки.</summary>
    private bool genMode;
    // Время кадров на экране с самого начала записи: генерация замечается не сразу (через пару сотен кадров), а 1 % при ней
    // должен считаться по экрану за всю запись.
    private readonly int[] histDisp = new int[2001], histDispFocus = new int[2001];
    private long framesDisp, framesDispFocus;
    private long frames;
    private double sumMs, clock;
    private double bucketStart = double.NaN, secondStart = double.NaN;
    private int bucketFrames, secondFrames;

    // Время кадров по секундам (для графика «время кадра» и оценки плавности). Кадры одной секунды копятся в небольшом
    // списке и сворачиваются в три числа, когда секунда кончилась: работы — одна сортировка пары сотен чисел в секунду.
    /// <summary>Накопленное к концу каждой из первых минут: вычитая его из итога, получаем итог без начала — точно, а не на глаз.</summary>
    private sealed class HeadMark
    {
        public int[] Hist, HistFocus, HistDisp, HistDispFocus;
        public long Frames, FramesFocus, FramesDisp, FramesDispFocus, AppFrames, Stutters;
        public double SumMs, SumMsFocus;
        public int Seconds;
    }

    public const int MaxHeads = 15;
    private readonly List<HeadMark> heads = new();
    /// <summary>Начало сессии (минуты считаются от него; не задано — от первого кадра).</summary>
    public DateTime Origin { get; set; } = DateTime.MinValue;

    private void MarkHeads(double t)
    {
        if (double.IsNaN(tBase) || heads.Count >= MaxHeads) return;
        double lead = Origin == DateTime.MinValue ? 0 : Math.Clamp((wallBase - Origin).TotalSeconds, 0, 3600);
        while (heads.Count < MaxHeads && t - tBase + lead >= 60.0 * (heads.Count + 1))
            heads.Add(new HeadMark
            {
                Hist = (int[])histogram.Clone(), HistFocus = (int[])histogramFocus.Clone(), HistDisp = (int[])histDisp.Clone(), HistDispFocus = (int[])histDispFocus.Clone(),
                Frames = frames, FramesFocus = framesFocus, FramesDisp = framesDisp, FramesDispFocus = framesDispFocus, AppFrames = appFrames, Stutters = stutters,
                SumMs = sumMs, SumMsFocus = sumMsFocus, Seconds = perSecond.Count,
            });
    }

    private static int[] Minus(int[] a, int[] b)
    {
        var r = new int[a.Length];
        for (int i = 0; i < r.Length; i++) r[i] = Math.Max(0, a[i] - b[i]);
        return r;
    }

    private readonly List<float> secFrames = new(512);
    private readonly List<FrameSecond> perSecond = new();
    private readonly List<FrameSpike> spikes = new();
    private readonly List<(DateTime, DateTime)> pauses = new();
    private double statSecStart = double.NaN, tBase = double.NaN;
    private DateTime wallBase;
    private float refMedian;
    private int secStutters;
    private long stutters;
    /// <summary>Больше рывков поштучно не хранится (дальше они только считаются).</summary>
    public const int MaxSpikes = 20000;

    // Скользящее окно для оверлея (1.5): время последних кадров в кольце. На итог записи не влияет.
    // 32 768 кадров — это 30 с даже при 1000 FPS; памяти — около 400 КБ на запись.
    private const int RecentCap = 1 << 15;
    private readonly float[] recentMs = new float[RecentCap];
    private readonly double[] recentT = new double[RecentCap];
    private int recentPos, recentCount;
    /// <summary>Часы для привязки кадров ко времени (подменяются в самопроверке).</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>
    /// Рывок — кадр, который шёл хотя бы вдвое дольше обычного (медиана прошлой секунды), дольше хотя бы на 8 мс и не короче 20 мс:
    /// при 160–300 FPS кадр в 12–17 мс глазом не виден (в 1.5.0 такие кадры считались рывками — отсюда «плавность 30» у ровных игр).
    /// </summary>
    public static bool IsStutter(double ms, double normalMs) => normalMs > 0 && ms >= MinStutterMs && ms >= 2 * normalMs && ms - normalMs >= 8;
    public const double MinStutterMs = 20;

    private double runFrom = -1, runAt;
    private float runMs, runNormal;

    /// <summary>До этого времени кадров рывки не считаются: игра свёрнута или в неё только что вернулись, либо кадров долго не было (загрузка).</summary>
    private double calmUntil = double.NegativeInfinity;

    private double timeScale = 1, lastRawTime = double.NaN;
    private int unitChecks, unitMs;

    /// <summary>Единицы времени оказались другими: все отсчёты начинаются заново со следующего кадра (под замком gate).</summary>
    private void RestartClock()
    {
        calmUntil = double.NegativeInfinity; runFrom = -1; frameLog.Clear(); displayLog.Clear(); secDisplay.Clear(); secAway = false; secSoft = secApp = 0; awayUntil = double.NegativeInfinity; softStutters = 0;
        tBase = statSecStart = bucketStart = secondStart = double.NaN;
        bucketFrames = secondFrames = secondAppFrames = 0;
        recentCount = recentPos = 0;
        secFrames.Clear(); secStutters = 0; perSecond.Clear(); series.Clear(); spikes.Clear(); pauses.Clear(); heads.Clear();
        LiveFps = double.NaN;
    }

    private DateTime Wall(double t) => wallBase.AddSeconds(t - tBase);

    /// <summary>Свернуть накопленную секунду в обычное, худшее и максимальное время кадра.</summary>
    // Кадры целиком (по 2 байта): после игры меню, загрузки и свёрнутое окно вычитаются точно. 8 млн кадров — 32 МБ, это 9 часов при 240 FPS.
    private const int MaxLog = 8_000_000;
    private readonly List<ushort> frameLog = new(), displayLog = new();
    private readonly List<float> secDisplay = new(512);
    private bool secAway;
    private int secSoft, secApp;
    private long softStutters;
    /// <summary>До этого времени рывки помечаются: игра свёрнута или в неё только что вернулись.</summary>
    private double awayUntil = double.NegativeInfinity;
    private double runSum;
    private int runCount;
    private bool runSoft;
    private long winFrames, winGen, winSim;

    private void AddSpike(double at, float ms, float normal, bool soft)
    {
        if (soft) { softStutters++; secSoft++; } else { stutters++; secStutters++; }
        if (spikes.Count < MaxSpikes) spikes.Add(new FrameSpike { At = Wall(at), Ms = ms, NormalMs = normal, Soft = soft });
    }

    /// <summary>
    /// Закончилась череда долгих кадров. Замирание из нескольких кадров — один рывок. Если кадры оставались одинаково долгими дольше
    /// полусекунды, это переход на другой FPS (меню с лимитом, тяжёлая сцена), а не рывок; но когда один кадр заметно длиннее остальных,
    /// это замирание, после которого игра догоняла, — оно считается.
    /// </summary>
    private void EndRun(double until)
    {
        if (runFrom < 0) return;
        double others = runCount > 1 ? (runSum - runMs) / (runCount - 1) : 0;
        if (until - runFrom <= Math.Max(0.5, runMs / 1000 + 0.2) || (runMs >= 100 && runMs >= 3 * others))
            AddSpike(runAt, runMs, runNormal, runSoft);
        runFrom = -1;
    }
    private static ushort Tenths(float ms) => (ushort)Math.Clamp(Math.Round(ms * 10), 1, 65535);

    private void FlushSecond()
    {
        int n = secFrames.Count;
        if (n == 0 || double.IsNaN(statSecStart)) { secFrames.Clear(); secDisplay.Clear(); secStutters = secSoft = secApp = 0; return; }
        secFrames.Sort();
        float p50 = secFrames[n / 2], p99 = secFrames[Math.Clamp((int)Math.Ceiling(n * 0.99) - 1, 0, n - 1)], max = secFrames[n - 1];
        int first = frameLog.Count + n <= MaxLog ? frameLog.Count : -1;
        secDisplay.Sort();
        if (first >= 0)
        {
            foreach (float f in secFrames) frameLog.Add(Tenths(f));
            foreach (float f in secDisplay) displayLog.Add(Tenths(f));
        }
        perSecond.Add(new FrameSecond { At = Wall(statSecStart), Frames = n, Stutters = secStutters, P50 = p50, P99 = p99, Max = max, First = first, Away = secAway, Soft = secSoft, AppFrames = secApp });
        secAway = false;
        // Обычное время кадра — по секундам, где кадров достаточно: секунда загрузки с двумя кадрами меркой не служит.
        if (n >= 10) refMedian = p50;
        secFrames.Clear(); secDisplay.Clear(); secStutters = secSoft = secApp = 0;
    }

    /// <summary>FPS за последнюю секунду (NaN, пока данных нет).</summary>
    public double LiveFps { get; private set; } = double.NaN;
    /// <summary>FPS самой игры за последнюю секунду, когда работает генерация кадров (иначе NaN).</summary>
    public double LiveAppFps { get; private set; } = double.NaN;
    /// <summary>Замечена генерация кадров (DLSS FG, FSR FG, AFMF, XeSS-FG).</summary>
    public bool Generating => genMode;
    /// <summary>Когда LiveFps обновлялся последний раз (игра свёрнута — кадры не идут, значение устаревает).</summary>
    public DateTime LiveAt { get; private set; } = DateTime.MinValue;

    /// <summary>PresentMon запущен и ещё работает (для отметки здоровья во время игры).</summary>
    public bool Running
    {
        get
        {
            var p = process;
            try { return p != null && !p.HasExited; } catch { return false; }
        }
    }

    /// <summary>
    /// PresentMon рядом с программой (так его кладёт установщик) — ровно PresentMon.exe, а не первый попавшийся exe в папке;
    /// иначе — распаковывается из самой программы в защищённую папку (%ProgramData%\PulsePC\PresentMon, писать туда могут
    /// только администраторы): PresentMon запускается с правами администратора, подложить его из папки пользователя нельзя.
    /// </summary>
    public static string FindExe()
    {
        try
        {
            string near = Path.Combine(AppContext.BaseDirectory, "PresentMon", "PresentMon.exe");
            if (File.Exists(near)) return near;
            // Защищённую папку подготовить не удалось — SecureStore отдал папку пользователя: оттуда PresentMon с правами
            // администратора не запускаем (его мог подменить кто угодно).
            if (SecureStore.FellBack)
            {
                Health.Fail("Кадры (PresentMon)", "защищённая папка %ProgramData%\\PulsePC недоступна — PresentMon из папки пользователя не запускается");
                return null;
            }
            string dir = SecureStore.PathOf("PresentMon");
            var di = new DirectoryInfo(dir);
            if (di.Exists && di.Attributes.HasFlag(FileAttributes.ReparsePoint)) di.Delete();      // ссылку убираем, по ней не идём
            return Extract(dir);
        }
        catch (Exception ex) { Health.Fail("Кадры (PresentMon)", "не удалось подготовить PresentMon: " + ex.Message); return null; }
    }

    private static readonly Lazy<Dictionary<string, byte[]>> resourceHashes = new(() =>
    {
        var d = new Dictionary<string, byte[]>();
        foreach (string r in new[] { "PresentMon.exe", "PresentMon.LICENSE.txt" })
        {
            using var s = typeof(FpsCapture).Assembly.GetManifestResourceStream(r);
            if (s != null) d[r] = System.Security.Cryptography.SHA256.HashData(s);
        }
        return d;
    });

    private static bool SameHash(string file, byte[] expected)
    {
        try
        {
            if (!File.Exists(file)) return false;
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            return System.Security.Cryptography.SHA256.HashData(f).AsSpan().SequenceEqual(expected);
        }
        catch { return false; }
    }

    /// <summary>
    /// Распаковать встроенный PresentMon в папку (используется и установщиком). Возвращает путь к exe.
    /// Уже лежащий файл проверяется по SHA-256 со встроенным: размер совпал бы и у подменённого.
    /// </summary>
    public static string Extract(string dir)
    {
        var asm = typeof(FpsCapture).Assembly;
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "PresentMon.exe");
        foreach (var (resource, file) in new[] { ("PresentMon.exe", exe), ("PresentMon.LICENSE.txt", Path.Combine(dir, "LICENSE.txt")) })
        {
            if (!resourceHashes.Value.TryGetValue(resource, out var hash)) return null;
            if (SameHash(file, hash)) continue;     // уже распакован и не изменён
            using (var src = asm.GetManifestResourceStream(resource))
            {
                if (src == null) return null;
                string tmp = file + ".tmp";
                using (var dst = File.Create(tmp)) src.CopyTo(dst);
                File.Move(tmp, file, true);
            }
            if (!SameHash(file, hash)) throw new IOException("распакованный " + Path.GetFileName(file) + " не совпадает со встроенным");
        }
        return exe;
    }

    public bool Start(int pid)
    {
        exe = FindExe();
        if (exe == null) return false;
        if (!Launch(pid, true)) return false;
        // Новый набор метрик не поднялся (PresentMon вышел, так и не прислав заголовок) — прежний набор 1.x.
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            lock (launchGate)
            {
                if (stopped || headerSeen || pid <= 0) return;       // запись уже остановлена — второй PresentMon не запускаем
                var p = process;
                bool dead; try { dead = p == null || p.HasExited; } catch { dead = true; }
                if (!dead) return;
                Log.Info("PresentMon: новый набор метрик не запустился, записываю по 1.x");
                try { p?.Dispose(); } catch { }
                Launch(pid, false);
            }
        });
        return true;
    }

    private readonly object launchGate = new();
    private volatile bool stopped;

    private bool Launch(int pid, bool full)
    {
        try
        {
            // --terminate_on_proc_exit: игра закрылась — PresentMon выходит сам и не висит, даже если программа не успела его остановить.
            // Набор по умолчанию (PresentMon 2.4+): время между кадрами на экране и метки Reflex (--track_pc_latency) — по ним видна
            // генерация кадров. Ключ --v2_metrics здесь НЕ нужен: он включает старый набор 2.0–2.3 (FrameTime, CPUStartTime) без этих столбцов.
            string metrics = full ? "--track_pc_latency" : "--v1_metrics";
            var psi = new ProcessStartInfo(exe,
                $"--process_id {pid} --output_stdout --no_console_stats {metrics} --no_track_input --no_track_gpu --session_name {sessionName} --stop_existing_session --terminate_on_proc_exit")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) Feed(e.Data); };
            process.ErrorDataReceived += (_, _) => { };
            process.Start();
            ChildJob.Add(process);          // программа закрылась или упала — Windows завершит и PresentMon
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Health.Ok("Кадры (PresentMon)");
            return true;
        }
        catch (Exception ex)
        {
            Health.Fail("Кадры (PresentMon)", "не запустился: " + ex.Message);
            process = null;
            return false;
        }
    }

    /// <summary>Разобрать одну строку вывода PresentMon. Публичный ради самопроверки.</summary>
    public void Feed(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        if (!headerSeen)
        {
            string[] parts = line.Split(',');
            // Заголовок: ищем столбцы времени кадра и времени события (названия отличаются в разных версиях).
            colFrame = IndexOf(parts, "msBetweenPresents", "FrameTime", "MsBetweenPresents");
            colTime = IndexOf(parts, "TimeInSeconds", "TimeInMs", "CPUStartTimeInSeconds", "CPUStartTimeInMs", "CPUStartTime");
            // Время события бывает в секундах и в миллисекундах — по названию столбца; CPUStartTime — миллисекунды.
            timeScale = colTime >= 0 && parts[colTime].Trim().EndsWith("InSeconds", StringComparison.OrdinalIgnoreCase) ? 1 : 0.001;
            colDisp = IndexOf(parts, "msBetweenDisplayChange", "MsBetweenDisplayChange");
            colSim = IndexOf(parts, "MsBetweenSimulationStart");
            colType = IndexOf(parts, "FrameType");
            if (colFrame >= 0)
            {
                headerSeen = true;
                colNeed = Math.Max(Math.Max(colFrame, colTime), Math.Max(colDisp, Math.Max(colSim, colType))) + 2;
                Log.Info("PresentMon: " + string.Join(",", parts.Skip(6)));
            }
            return;
        }
        // Строка на каждый кадр (сотни в секунду): поля — диапазонами в самой строке, без массива строк (разбор Михаила, P-02).
        // Диапазонов на один больше нужного столбца: последний забирает хвост строки, нужные столбцы — точно.
        ReadOnlySpan<char> row = line.AsSpan();
        Span<Range> cells = stackalloc Range[Math.Min(colNeed, 256)];
        int count = row.Split(cells, ',');
        if (colFrame >= count) return;
        if (!double.TryParse(row[cells[colFrame]], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms)) return;
        if (ms <= 0) return;
        double stamp = double.NaN;
        if (colTime >= 0 && colTime < count && double.TryParse(row[cells[colTime]], NumberStyles.Float, CultureInfo.InvariantCulture, out double rawTime))
        {
            // Проверка единиц по самим данным (первые кадры): время между событиями должно совпадать со временем кадра.
            if (unitChecks < 8 && !double.IsNaN(lastRawTime) && rawTime > lastRawTime && ms < 2000)
            {
                double ratio = (rawTime - lastRawTime) / ms;       // ≈1 — миллисекунды, ≈0,001 — секунды
                unitMs += ratio > 0.1 ? 1 : -1;
                if (++unitChecks == 8)
                {
                    double real = unitMs > 0 ? 0.001 : 1;
                    if (real != timeScale) { Log.Info($"PresentMon: единицы времени уточнены по кадрам ({real})"); timeScale = real; lock (gate) RestartClock(); }
                }
            }
            lastRawTime = rawTime;
            stamp = rawTime * timeScale;
        }
        // Кадр самой игры или сгенерированный (см. genMode); при генерации — время по экрану.
        bool app = true;
        if (colType >= 0 && colType < count)
        {
            ReadOnlySpan<char> ft = row[cells[colType]].Trim();
            if (ft.Length > 0 && !ft.SequenceEqual("NA") && !ft.Equals("Application", StringComparison.OrdinalIgnoreCase) && !ft.Equals("Repeated", StringComparison.OrdinalIgnoreCase))
            { app = false; genRows++; }
        }
        if (app && colSim >= 0 && colSim < count)
        {
            if (double.TryParse(row[cells[colSim]], NumberStyles.Float, CultureInfo.InvariantCulture, out double sim) && sim > 0) simRows++;
            else if (simRows > 0) app = false;          // метки Reflex идут, а у этого кадра её нет — кадр сгенерирован
        }
        if (!genMode && frames >= 120)
        {
            // Генерация — когда кадров на экране хотя бы в 1,6 раза больше, чем нарисовала игра (×2, ×3, ×4).
            bool byType = genRows >= 0.25 * frames;
            bool byReflex = simRows >= 30 && frames >= 1.6 * simRows;
            // И по последней тысяче кадров: после долгого меню без генерации доля за всю запись узнавала бы её на много минут позже.
            if (frames - winFrames >= 1200)
            {
                long df = frames - winFrames, dg = genRows - winGen, ds = simRows - winSim;
                if (dg >= 0.25 * df || (ds >= 30 && df >= 1.6 * ds)) byType = true;
                winFrames = frames; winGen = genRows; winSim = simRows;
            }
            if (byType || byReflex) genMode = true;
        }
        double dms = double.NaN;
        if (colDisp >= 0 && colDisp < count
            && double.TryParse(row[cells[colDisp]], NumberStyles.Float, CultureInfo.InvariantCulture, out double disp) && disp > 0 && disp < 10000)
            dms = disp;
        if (genMode && !double.IsNaN(dms)) ms = dms;
        if (ms > 10000)
        {
            // Первый кадр и паузы (загрузки, свёрнутое окно) в статистику не идут. Отрезки для FPS «сейчас» и для ряда
            // начинаются заново: иначе первая секунда после паузы делилась бы на всю паузу — FPS около нуля, а в отчёте
            // ложная просадка «до 0 FPS» после каждого сворачивания игры.
            lock (gate)
            {
                bucketStart = secondStart = double.NaN;
                bucketFrames = secondFrames = 0;
                // Пауза в кадрах (игра свёрнута, загрузка) — отдельной отметкой; секунда до неё закрывается, после — начинается заново.
                double tp = !double.IsNaN(stamp) ? stamp : clock + ms / 1000.0;
                if (!double.IsNaN(tBase)) EndRun(tp - ms / 1000.0);
                FlushSecond();
                statSecStart = double.NaN;
                if (!double.IsNaN(tBase) && pauses.Count < 500) pauses.Add((Wall(tp - ms / 1000.0), Wall(tp)));
                calmUntil = tp + 2;
                if (colTime < 0) clock += ms / 1000.0;
            }
            return;
        }

        lock (gate)
        {
            double t = !double.IsNaN(stamp) ? stamp : clock + ms / 1000.0;
            clock = t;
            MarkHeads(t);

            frames++;
            sumMs += ms;
            if (app) { appFrames++; secondAppFrames++; }
            if (!double.IsNaN(dms))
            {
                int bin = Math.Min(2000, (int)(dms * 10));
                histDisp[bin]++; framesDisp++;
                if (!Away) { histDispFocus[bin]++; framesDispFocus++; }
            }
            histogram[Math.Min(2000, (int)(ms * 10))]++;
            if (!Away) { framesFocus++; sumMsFocus += ms; histogramFocus[Math.Min(2000, (int)(ms * 10))]++; }
            recentMs[recentPos] = (float)ms;
            recentT[recentPos] = t;
            recentPos = (recentPos + 1) & (RecentCap - 1);
            if (recentCount < RecentCap) recentCount++;

            if (double.IsNaN(tBase)) { tBase = t; wallBase = Clock(); }
            if (double.IsNaN(statSecStart)) statSecStart = t;
            if (t - statSecStart >= 1) { FlushSecond(); statSecStart = t; }
            secFrames.Add((float)ms);
            secDisplay.Add((float)(double.IsNaN(dms) ? ms : dms));
            if (app) secApp++;
            if (Away) { secAway = true; awayUntil = t + 2; }
            bool soft = t < awayUntil;
            if (ms >= 2000 && refMedian > 0)
            {
                // Кадров не было дольше 2 с: отметка на графике и один рывок (если это загрузка, он отпадёт при разборе). Рваные кадры
                // сразу после — игра догоняет, отдельными рывками не считаются.
                EndRun(t - ms / 1000);
                AddSpike(t, (float)ms, refMedian, soft);
                if (pauses.Count < 500) pauses.Add((Wall(t - ms / 1000), Wall(t)));
                calmUntil = t + 2;
            }
            else if (t >= calmUntil && IsStutter(ms, refMedian))
            {
                if (runFrom < 0) { runFrom = t - ms / 1000; runAt = t; runMs = 0; runSum = 0; runCount = 0; runNormal = refMedian; runSoft = soft; }
                runMs = Math.Max(runMs, (float)ms); runSum += ms; runCount++;
            }
            else EndRun(t - ms / 1000);

            if (double.IsNaN(bucketStart)) bucketStart = t;
            if (t - bucketStart >= 5)
            {
                series.Add(bucketFrames / (t - bucketStart));
                bucketStart = t; bucketFrames = 0;
            }
            bucketFrames++;

            if (double.IsNaN(secondStart)) secondStart = t;
            if (t - secondStart >= 1)
            {
                LiveFps = secondFrames / (t - secondStart);
                LiveAppFps = genMode ? secondAppFrames / (t - secondStart) : double.NaN;
                LiveAt = DateTime.Now;
                secondStart = t; secondFrames = 0; secondAppFrames = 0;
            }
            secondFrames++;
        }
    }

    /// <summary>
    /// Скользящее окно для оверлея: худший 1 % и обычный FPS за последние windowSec секунд по времени кадров
    /// и время кадра за последние graphSec секунд по отрезкам (в каждом — самый долгий кадр, NaN — кадров не было).
    /// Отсчёт — от последнего кадра. Кадров в окне меньше 30 — FPS неизвестен (NaN). Итог записи не меняется.
    /// </summary>
    public RecentFrames Recent(double windowSec = 30, double graphSec = 10, int buckets = 60)
    {
        // Оверлей спрашивает каждые полсекунды. Раньше окно (до 15 000 кадров при 500 FPS) каждый раз копировалось в новый
        // список и сортировалось целиком (разбор Михаила, P-03). Теперь — свой буфер и выбор двух нужных элементов без
        // полной сортировки (тот же ответ), а без новых кадров — прошлый расчёт.
        lock (recentCalcGate)
        {
            var graph = new float[Math.Max(1, buckets)];
            Array.Fill(graph, float.NaN);
            int n = 0;
            lock (gate)
            {
                if (recentCount == 0) return new RecentFrames(0, double.NaN, double.NaN, graph);
                var key = (recentPos, recentCount, windowSec, graphSec, graph.Length);
                if (key == recentKey) return recentLast with { AppFps = LiveAppFps };
                recentKey = key;
                double now = recentT[(recentPos - 1) & (RecentCap - 1)], from = now - windowSec, graphFrom = now - graphSec;
                double step = graphSec / graph.Length;
                for (int i = 1; i <= recentCount; i++)
                {
                    int idx = (recentPos - i) & (RecentCap - 1);
                    double t = recentT[idx];
                    if (t <= from && t <= graphFrom) break;          // дальше — только старше окна
                    float ms = recentMs[idx];
                    if (t > from)
                    {
                        if (n == recentBuf.Length) Array.Resize(ref recentBuf, recentBuf.Length * 2);
                        recentBuf[n++] = ms;
                    }
                    if (t > graphFrom)
                    {
                        int b = Math.Clamp((int)((t - graphFrom) / step), 0, graph.Length - 1);
                        if (float.IsNaN(graph[b]) || ms > graph[b]) graph[b] = ms;
                    }
                }
            }
            if (n < 30) return recentLast = new RecentFrames(n, double.NaN, double.NaN, graph);
            int k99 = Math.Clamp((int)Math.Ceiling(n * 0.99) - 1, 0, n - 1);
            double p99 = Select(recentBuf, 0, n - 1, k99);
            // После выбора всё левее k99 не больше его — медиана ищется только там.
            double p50 = n / 2 < k99 ? Select(recentBuf, 0, k99 - 1, n / 2) : recentBuf[n / 2];
            recentLast = new RecentFrames(n, p99 > 0 ? 1000.0 / p99 : double.NaN, p50 > 0 ? 1000.0 / p50 : double.NaN, graph, LiveAppFps);
            return recentLast;
        }
    }

    private readonly object recentCalcGate = new();
    private float[] recentBuf = new float[4096];
    private (int, int, double, double, int) recentKey = (-1, -1, 0, 0, 0);
    private RecentFrames recentLast;

    /// <summary>k-й по величине элемент a[lo..hi] (как после сортировки по возрастанию) — выбором Хоара, на месте, без выделения памяти.</summary>
    internal static float Select(float[] a, int lo, int hi, int k)
    {
        while (lo < hi)
        {
            float pivot = a[lo + (hi - lo) / 2];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (a[i] < pivot) i++;
                while (a[j] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            if (k <= j) hi = j;
            else if (k >= i) lo = i;
            else return a[k];
        }
        return a[k];
    }

    private static int IndexOf(string[] header, params string[] names)
    {
        for (int i = 0; i < header.Length; i++)
            foreach (string n in names)
                if (header[i].Trim().Equals(n, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>Остановить запись и вернуть итог (null, если кадров почти не было). Может занять несколько секунд.</summary>
    public FpsResult Stop()
    {
        lock (launchGate) stopped = true;
        try
        {
            if (process != null && exe != null)
            {
                // Вежливая остановка: просим PresentMon завершить сеанс трассировки, иначе он остался бы висеть в системе.
                // Останавливается только свой сеанс (имя уникально для этой записи).
                try
                {
                    using var stopper = Process.Start(new ProcessStartInfo(exe, $"--session_name {sessionName} --terminate_existing_session")
                        { UseShellExecute = false, CreateNoWindow = true });
                    ChildJob.Add(stopper);
                    stopper?.WaitForExit(5000);
                }
                catch (Exception ex) { Log.Error("остановка PresentMon", ex); }
                if (!process.WaitForExit(3000)) { try { process.Kill(true); } catch { } }
                process.Dispose();
                process = null;
                // PresentMon убит, не успев закрыть сеанс, — закрываем сами, иначе он остался бы в системе.
                EtwSessions.Stop(sessionName);
            }
        }
        catch (Exception ex) { Log.Error("остановка записи кадров", ex); }
        return Result();
    }

    public FpsResult Result()
    {
        lock (gate)
        {
            if (frames < 300 || sumMs <= 0) return null;
            var seconds = perSecond.ToList();
            var log = frameLog;
            List<ushort> tail = new(), tailDisplay = new();
            if (secFrames.Count > 0 && !double.IsNaN(statSecStart))
            {
                // Незаконченная секунда — копией, без изменения состояния: Result() вызывается и посреди записи (выход из программы).
                var copy = secFrames.ToList();
                copy.Sort();
                int n = copy.Count;
                foreach (float f in copy) tail.Add(Tenths(f));
                foreach (float f in secDisplay.OrderBy(x => x)) tailDisplay.Add(Tenths(f));
                seconds.Add(new FrameSecond { At = Wall(statSecStart), Frames = n, Stutters = secStutters, P50 = copy[n / 2], First = log.Count, Away = secAway, Soft = secSoft, AppFrames = secApp,
                                              P99 = copy[Math.Clamp((int)Math.Ceiling(n * 0.99) - 1, 0, n - 1)], Max = copy[n - 1] });
            }
            // Только кадры «в игре», если их большинство (признак переднего плана надёжен) и были кадры в фоне.
            bool focus = framesFocus >= 500 && framesFocus < frames && framesFocus >= 0.5 * frames;
            var hist = focus ? histogramFocus : histogram;
            long count = focus ? framesFocus : frames;
            // Генерация кадров: 1 %, 0,1 % и обычное время кадра — по кадрам на экране (если экран виден почти у всех кадров).
            var lowHist = hist; long lowCount = count;
            bool disp = genMode && framesDisp >= 0.8 * frames, f2 = disp && focus && framesDispFocus >= 500;
            if (disp)
            {
                lowHist = f2 ? histDispFocus : histDisp; lowCount = f2 ? framesDispFocus : framesDisp;
            }
            // Без первых минут — по тем же правилам, что и весь итог (передний план, кадры на экране при генерации).
            var withoutHead = new List<FpsHead>();
            for (int k = 0; k < heads.Count; k++)
            {
                var m = heads[k];
                long n = focus ? framesFocus - m.FramesFocus : frames - m.Frames;
                double ms = focus ? sumMsFocus - m.SumMsFocus : sumMs - m.SumMs;
                if (n < 300 || ms <= 0) break;
                var lh = disp ? (f2 ? Minus(histDispFocus, m.HistDispFocus) : Minus(histDisp, m.HistDisp)) : focus ? Minus(histogramFocus, m.HistFocus) : Minus(histogram, m.Hist);
                long ln = lh.Sum(x => (long)x);
                if (ln < 300) break;
                long app = appFrames - m.AppFrames, all = frames - m.Frames;
                withoutHead.Add(new FpsHead
                {
                    Minutes = k + 1, Avg = 1000.0 * n / ms,
                    Low1 = FpsAtPercentile(lh, ln, 0.99), Low01 = FpsAtPercentile(lh, ln, 0.999), MedianMs = MsAtPercentile(lh, ln, 0.5), P99Ms = MsAtPercentile(lh, ln, 0.99),
                    Stutters = stutters - m.Stutters, PlayMinutes = Math.Max(0, seconds.Count - m.Seconds) / 60.0,
                    GenFactor = genMode && app > 0 ? Math.Round((double)all / app, 1) : 1,
                    AppAvg = genMode && app > 0 && sumMs > m.SumMs ? 1000.0 * app / (sumMs - m.SumMs) : double.NaN,
                });
            }
            return new FpsResult
            {
                Heads = withoutHead,
                FrameLog = perSecond.Any(x => x.First < 0) ? null : log.Concat(tail).ToArray(),
                DisplayLog = perSecond.Any(x => x.First < 0) ? null : displayLog.Concat(tailDisplay).ToArray(),
                ByDisplay = disp,
                Frames = frames,
                Avg = 1000.0 * count / (focus ? sumMsFocus : sumMs),
                Low1 = FpsAtPercentile(lowHist, lowCount, 0.99),
                Low01 = FpsAtPercentile(lowHist, lowCount, 0.999),
                Series = series.ToArray(),
                PerSecond = seconds,
                Spikes = spikes.ToList(),
                Stutters = stutters + (focus || framesFocus == frames ? 0 : softStutters),
                MedianMs = MsAtPercentile(lowHist, lowCount, 0.5),
                P99Ms = MsAtPercentile(lowHist, lowCount, 0.99),
                Pauses = pauses.ToList(),
                GenFactor = genMode && appFrames > 0 ? Math.Round((double)frames / appFrames, 1) : 1,
                AppAvg = genMode && appFrames > 0 && sumMs > 0 ? 1000.0 * appFrames / sumMs : double.NaN,
            };
        }
    }

    // Время кадра на заданной доле кадров (0,5 — обычное, 0,99 — худший 1 %), мс.
    private static double MsAtPercentile(int[] histogram, long frames, double p)
    {
        long target = (long)Math.Ceiling(frames * p), seen = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            seen += histogram[i];
            if (seen >= target) return (i + 0.5) / 10.0;
        }
        return 0;
    }

    // «1 % low»: FPS, ниже которого игра опускалась в худшем проценте кадров.
    private static double FpsAtPercentile(int[] histogram, long frames, double p)
    {
        long target = (long)Math.Ceiling(frames * p), seen = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            seen += histogram[i];
            if (seen >= target) return 1000.0 / ((i + 0.5) / 10.0);
        }
        return 0;
    }
}
