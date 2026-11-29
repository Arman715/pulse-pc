namespace PulsePC.Services;

/// <summary>Вывод «разума» по одной просадке (план надёжности 1.6.0: версии и улики).</summary>
public sealed class MindVerdict
{
    public DateTime At { get; set; }
    /// <summary>Причина: те же коды, что у FpsDip.Cause, и «scene» — игра сама рисовала меньше (повтор, заставка, смена камеры): не просадка.</summary>
    public string Cause { get; set; } = "unknown";
    /// <summary>proven — доказано; likely — вероятно; none — причина не видна.</summary>
    public string Level { get; set; } = "none";
    /// <summary>Причина по старому разбору — для теневого сравнения.</summary>
    public string Old { get; set; } = "";
    /// <summary>Ход рассуждения: каждая версия, улики за и против, чем опровергнута. Пока только для сверки, на экран не выводится.</summary>
    public List<string> Why { get; set; } = new();
    /// <summary>Другие доказанные версии (если их несколько).</summary>
    public List<string> Also { get; set; } = new();
}

/// <summary>
/// «Разум» для просадок FPS — теневой режим: считает рядом со старым разбором (FindDips/Explain) и ничего не показывает.
///
/// Старый разбор идёт по списку (память → нагрев → питание → диск → процессор → видеокарта → сеть) и берёт первое совпадение.
/// Здесь у каждой просадки несколько версий, и каждая проходит три проверки:
///  1. Улика есть в эти секунды (у короткой просадки — хотя бы рядом: показания видеокарты приходят раз в 2 с).
///  2. Улика встречается в просадке заметно чаще, чем всю игру (больше половины замеров и вдвое чаще обычного или обычно
///     реже четверти) — иначе это фон, а не причина: видеокарта, которая всю игру у предела температуры, просадку им не объясняет.
///  3. Опровержение проверено: для нагрева — упала ли частота, для «процессора» — не была ли занята видеокарта, для «тяжёлой
///     сцены» — не сбросила ли видеокарта частоту, для нагрева — правдоподобна ли температура. Не проверено — не выше «вероятно».
/// Доказанных версий несколько — главная по порядку (память, нагрев, питание, сеть, диск, процессор, видеокарта); ни одной —
/// «вероятно» по лучшей из возможных; и их нет — «причина не видна». Отдельная версия — «игра сама рисует меньше»: видеокарта
/// и процессор отдыхают вместе с FPS, диск, память и сеть ни при чём (повторы голов в REMATCH — владелец, 29.11).
/// </summary>
public static partial class SessionAnalysis
{
    public const int MindVersion = 1;

    private sealed class Hyp
    {
        public string Cause = "", Name = "";
        public int Rank;
        /// <summary>proven, likely, rejected.</summary>
        public string Level = "rejected";
        public string Note = "";
    }

    public static List<MindVerdict> Judge(List<SessionSample> samples, List<FpsDip> dips, List<DateTime> netGaps)
    {
        var res = new List<MindVerdict>();
        if (dips == null || dips.Count == 0 || samples == null || samples.Count < 20) return res;
        netGaps ??= new List<DateTime>();
        var idle = Idle(samples);
        bool focusKnown = samples.Count(x => x.Unfocused) < 0.8 * samples.Count;
        var play = Enumerable.Range(0, samples.Count)
            .Where(i => !idle[i] && !double.IsNaN(samples[i].Fps) && !(focusKnown && samples[i].Unfocused)).ToList();
        if (play.Count < 20) return res;
        double usualGpu = Median(play.Select(i => samples[i].Gpu).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).ToList());
        double usualCpu = Median(play.Select(i => samples[i].Cpu).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).ToList());
        double total = TotalRamGb(), tight = TightRamGb(total);
        var times = samples.Select(x => x.At).ToList();
        double minutes = Math.Max(1, (samples[^1].At - samples[0].At).TotalMinutes);
        double gapsPerMin = netGaps.Count / minutes;

        // Признаки замера.
        bool Ram(SessionSample x) => MemoryShort(x.RamAvail > 0 ? x.RamAvail : double.NaN, x.PagesIn, total);
        bool Disk(SessionSample x) => x.DiskBusy >= 90 && (double.IsNaN(x.GameIoMBs) && x.Top == null || x.GameIoMBs >= 5 || x.Top?.Any(p => p.Io >= 5) == true || x.PagesIn >= 1000);
        bool Stream(SessionSample x) => x.PagesIn >= 5000 && !(x.RamAvail > 0 && x.RamAvail < tight);
        bool Cpu(SessionSample x) => x.MaxCore >= 95 || x.Cpu >= 90;
        bool Gpu(SessionSample x) => x.Gpu >= 95;
        bool Rest(SessionSample x) => !double.IsNaN(usualGpu) && !double.IsNaN(usualCpu)
                                      && x.Gpu <= 0.6 * usualGpu && x.Cpu <= 0.8 * usualCpu && !(x.MaxCore >= 85);
        double Rate(Func<SessionSample, bool> f) => play.Count(i => f(samples[i])) / (double)play.Count;
        static string P(double v) => $"{100 * v:0} %";

        foreach (var d in dips)
        {
            int a = Nearest(times, d.At);
            if (a < 0) continue;
            int len = Math.Max(1, (int)Math.Round(d.Seconds / Step));
            var inside = samples.Skip(a).Take(len).ToList();
            var around = samples.Skip(Math.Max(0, a - 1)).Take(len + 2).ToList();
            bool brief = inside.Count <= 2;
            // Улика — в самих секундах просадки. Соседние замеры — только для видеокарты (её показания приходят раз в 2 с):
            // иначе случайная подгрузка за секунду до просадки становилась бы её «причиной».
            double In(Func<SessionSample, bool> f, bool gpu = false) =>
                brief && gpu ? (around.Any(f) ? 1 : 0) : brief ? (inside.Any(f) ? 1 : 0) : inside.Count(f) / (double)inside.Count;
            bool Present(Func<SessionSample, bool> f, bool gpu = false) => In(f, gpu) >= 0.5;
            // Улика чаще, чем всю игру.
            bool Lift(Func<SessionSample, bool> f, out string why, bool gpu = false)
            {
                double pd = In(f, gpu), pa = Rate(f);
                why = $"в просадке {P(pd)} замеров, за всю игру {P(pa)}";
                return pd >= 0.5 && (pa <= 0.25 || pd >= 2 * pa);
            }
            double Mean(Func<SessionSample, double> f) => around.Select(f).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Average();
            double MinOf(Func<SessionSample, double> f) => around.Select(f).Where(v => !double.IsNaN(v) && v > 0).DefaultIfEmpty(double.NaN).Min();
            double MaxOf(Func<SessionSample, double> f) => around.Select(f).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Max();

            var hyps = new List<Hyp>();
            void Add(string cause, string name, int rank, string level, string note) =>
                hyps.Add(new Hyp { Cause = cause, Name = name, Rank = rank, Level = level, Note = note });

            // Частота видеокарты: упала ли — опровержение нагрева, питания и «тяжёлой сцены».
            double clockUsual = ClockBefore(samples, Math.Max(0, a - 1)), clockIn = MinOf(x => x.GpuClock);
            bool clockKnown = !double.IsNaN(clockUsual) && !double.IsNaN(clockIn);
            bool slowed = clockKnown && clockIn < 0.93 * clockUsual;
            string clockText = clockKnown ? $"частота видеокарты {clockIn:0} МГц при обычной {clockUsual:0}" : "частота видеокарты не измерена";

            // 1. Память
            if (Present(Ram))
            {
                bool paging = around.Any(x => !double.IsNaN(x.PagesIn));
                string fact = $"свободно {MinOf(x => x.RamAvail):0.0} ГБ и Windows читает с диска в том же замере";
                if (!paging) Add("ram", "память", 1, "likely", fact + "; подкачка не измерена — не проверено");
                else if (Lift(Ram, out var w)) Add("ram", "память", 1, "proven", $"{fact}; {w}");
                else Add("ram", "память", 1, "likely", $"{fact}, но памяти мало всю игру ({w}) — этим одну просадку не объяснить");
            }
            // 2. Предел температуры
            if (Present(x => x.LimitThermal))
            {
                double t = MaxOf(x => x.GpuTemp);
                if (t > 0 && t < MinTempLimitC) Add("gpu-temp-limit", "нагрев", 2, "rejected", $"сигнал предела при {t:0} °C — датчик, а не нагрев");
                else if (clockKnown && !slowed) Add("gpu-temp-limit", "нагрев", 2, "rejected", $"сигнал предела есть, но {clockText} — частота не упала");
                else if (!clockKnown) Add("gpu-temp-limit", "нагрев", 2, "likely", $"сигнал предела при {t:0} °C; {clockText} — не проверено");
                else if (Lift(x => x.LimitThermal, out var w)) Add(GpuTempLimit(t, LaptopCheck.Applies).Cause, "нагрев", 2, "proven", $"{clockText}, {t:0} °C; {w}");
                else Add("gpu-temp-limit", "нагрев", 2, "likely", $"{clockText}, но сигнал предела почти всю игру ({w})");
            }
            // 3. Сигнал питания
            if (Present(x => x.LimitHardware))
            {
                if (clockKnown && !slowed) Add("gpu-power", "питание", 3, "rejected", $"сигнал питания есть, но {clockText}");
                else if (!clockKnown) Add("gpu-power", "питание", 3, "likely", $"сигнал питания; {clockText} — не проверено");
                else if (Lift(x => x.LimitHardware, out var w)) Add("gpu-power", "питание", 3, "proven", $"{clockText}; {w}");
                else Add("gpu-power", "питание", 3, "likely", $"{clockText}, но сигнал питания почти всю игру ({w})");
            }
            // 4. Сеть
            var end = d.At.AddSeconds(d.Seconds);
            if (netGaps.Any(g => g >= d.At.AddSeconds(-2) && g <= end.AddSeconds(2)))
            {
                double chance = Math.Min(1, gapsPerMin * (d.Seconds + 4) / 60);
                Add("net", "сеть", 4, chance < 0.1 ? "proven" : "likely",
                    $"от сервера не было данных в эти секунды; случайно совпасть могло с вероятностью {P(chance)}");
            }
            // 5. Диск и подгрузка
            if (Present(Disk))
                Add("disk", "диск", 5, Lift(Disk, out var w) ? "proven" : "likely", $"диск занят на {MaxOf(x => x.DiskBusy):0} % и читает; {w}");
            // Подгрузка файлов при достатке памяти объясняет кадр слабее, чем занятое целиком ядро, — она идёт после процессора.
            else if (Present(Stream))
                Add("disk", "подгрузка", 7, Lift(Stream, out var w) ? "proven" : "likely", $"с диска читалось много данных при достатке памяти; {w}");
            // 6. Процессор
            double gpuMean = Mean(x => x.Gpu);
            if (Present(Cpu))
            {
                if (gpuMean >= 90) Add("cpu", "процессор", 6, "rejected", $"процессор занят, но видеокарта — {gpuMean:0} %: упор в неё");
                else Add("cpu", "процессор", 6, Lift(Cpu, out var w) ? "proven" : "likely", $"ядро {MaxOf(x => x.MaxCore):0} %, весь процессор {MaxOf(x => x.Cpu):0} %, видеокарта {gpuMean:0} %; {w}");
            }
            // 7. Тяжёлая сцена
            if (Present(Gpu, gpu: true))
            {
                if (slowed) Add("gpu", "тяжёлая сцена", 8, "rejected", $"видеокарта занята, но {clockText} — дело не в сцене");
                else if (usualGpu < 85) Add("gpu", "тяжёлая сцена", 8, "proven", $"видеокарта {MaxOf(x => x.Gpu):0} %, обычно {usualGpu:0} %");
                else Add("gpu", "тяжёлая сцена", 8, "likely", $"видеокарта {MaxOf(x => x.Gpu):0} %, но она занята почти всю игру (обычно {usualGpu:0} %)");
            }
            // 8. Игра сама рисует меньше: повтор, заставка, смена камеры
            bool other = hyps.Any(h => h.Level != "rejected" && h.Cause is "ram" or "disk" or "net");
            if (!other && !double.IsNaN(usualGpu) && (brief ? inside.All(Rest) : In(Rest) >= 0.5))
                Add("scene", "игра сама рисует меньше", 9, Lift(Rest, out var w, gpu: true) ? "proven" : "likely",
                    $"видеокарта {gpuMean:0} % (обычно {usualGpu:0}), процессор {Mean(x => x.Cpu):0} % (обычно {usualCpu:0}): отдыхают вместе с FPS — повтор, заставка или смена сцены; {w}");
            // 9. Игра или процессор считают медленнее (видеокарта ждёт, одно ядро занято)
            if (!hyps.Any(h => h.Level != "rejected") && inside.Count >= 3 && gpuMean < 85 && Present(x => x.MaxCore >= 85))
                Add("game", "игра или процессор", 10, "likely", $"видеокарта ждёт ({gpuMean:0} %), одно ядро до {MaxOf(x => x.MaxCore):0} %");

            var v = new MindVerdict { At = d.At, Old = d.Cause };
            var main = hyps.Where(h => h.Level == "proven").OrderBy(h => h.Rank).FirstOrDefault()
                       ?? hyps.Where(h => h.Level == "likely").OrderBy(h => h.Rank).FirstOrDefault();
            if (main != null) { v.Cause = main.Cause; v.Level = main.Level; }
            // Доказано несколько — честно назвать и остальные: «процессор, и в те же секунды подгрузка с диска».
            v.Also = hyps.Where(h => h.Level == "proven" && h != main && h.Cause != v.Cause).Select(h => h.Cause).Distinct().ToList();
            foreach (var h in hyps.OrderBy(h => h.Rank))
                v.Why.Add((h.Level switch { "proven" => "✓ ", "likely" => "? ", _ => "✗ " }) + h.Name + ": " + h.Note);
            if (hyps.Count == 0) v.Why.Add("ни один датчик в эти секунды не показал ничего необычного");
            res.Add(v);
        }
        return res;
    }
}
