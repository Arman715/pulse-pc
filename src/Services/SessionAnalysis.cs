using System.Diagnostics;

namespace PulsePC.Services;

/// <summary>Один замер во время игры (раз в 1,5 с). Хранится только в памяти, пока идёт запись.</summary>
public struct SessionSample
{
    public DateTime At;
    public double Fps, Cpu, MaxCore, Ghz, Gpu, GpuTemp, GpuClock, RamAvail, PagesIn, DiskBusy;
    public bool LimitPower, LimitThermal, LimitHardware;
    // С версии 1.5: чтение/запись самой игры (МБ/с, NaN — нет данных), занятая видеопамять (ГБ, 0 — нет данных),
    // пинг до интернета (мс, 0 — нет), игра не на переднем плане, самые заметные другие процессы.
    public double GameIoMBs, VramGb, PingMs;
    public bool Unfocused;
    public ProcShot[] Top;
}

/// <summary>Просадка FPS и её вероятная причина.</summary>
public class FpsDip
{
    public DateTime At { get; set; }
    public double Seconds { get; set; }
    public double FromFps { get; set; }
    public double ToFps { get; set; }
    /// <summary>ram, disk, cpu, gpu-heat, gpu-temp-limit, gpu-power, gpu, net, game, unknown.</summary>
    public string Cause { get; set; } = "unknown";
    public string Detail { get; set; } = "";
    /// <summary>Кто ещё занимал процессор и диск в момент просадки (с версии 1.5; у старых сессий — null).</summary>
    public List<Culprit> Culprits { get; set; }
}

/// <summary>Кто занимает память: имя программы (все её процессы вместе) и объём.</summary>
public static class ProcessMemory
{
    // Системные процессы закрыть нельзя — в подсказках их не называем.
    private static readonly string[] SystemNames =
    {
        "System", "Registry", "Memory Compression", "svchost", "csrss", "wininit", "winlogon", "services", "lsass", "smss",
        "dwm", "explorer", "Idle", "fontdrvhost", "audiodg", "MsMpEng", "NisSrv", "SecurityHealthService", "SearchHost",
        "StartMenuExperienceHost", "ShellExperienceHost", "RuntimeBroker", "ctfmon", "sihost", "taskhostw", "PulsePC", "nvcontainer",
        "NVDisplay.Container", "dllhost", "conhost", "spoolsv", "WmiPrvSE", "TextInputHost", "LsaIso", "vmmem", "vmmemWSL",
    };

    public static List<(string Name, long Bytes)> Top(int count, int excludePid = -1)
    {
        var result = new List<(string, long)>();
        try
        {
            var all = Process.GetProcesses();
            foreach (var g in all.GroupBy(p => p.ProcessName))
            {
                if (SystemNames.Contains(g.Key, StringComparer.OrdinalIgnoreCase)) continue;
                long sum = 0; bool isGame = false;
                foreach (var p in g) { try { if (p.Id == excludePid) isGame = true; sum += p.WorkingSet64; } catch { } }
                if (!isGame) result.Add((g.Key, sum));
            }
            foreach (var p in all) p.Dispose();
        }
        catch { }
        return result.OrderByDescending(x => x.Item2).Take(count).ToList();
    }

    public static string Describe(IEnumerable<(string Name, long Bytes)> top) =>
        string.Join(", ", top.Select(t => $"{Pretty(t.Name)} {Fmt.Size(t.Bytes)}"));

    public static string Pretty(string name) => name.ToLowerInvariant() switch
    {
        "browser" => L.T("Яндекс Браузер"),
        "chrome" => "Chrome",
        "msedge" => "Edge",
        "claude" => "Claude",
        "steamwebhelper" => "Steam",
        "discord" => "Discord",
        _ => name,
    };
}

/// <summary>Разбор записанной сессии: просадки FPS, что ограничивало игру, снижения частот.</summary>
public static partial class SessionAnalysis
{
    private const double Step = 1.5;     // секунд между замерами

    /// <summary>Заполнить в отчёте всё, что выводится из замеров.</summary>
    public static void Apply(GameSession s, List<SessionSample> samples, double cpuBaseGhz,
        Dictionary<int, string> memoryAtSample, List<DateTime> netGaps)
    {
        if (samples.Count < 10) return;
        samples = TrustTemp(s, samples);
        Bottleneck(s, samples);
        Throttling(s, samples, cpuBaseGhz);
        s.MaxPagesIn = samples.Max(x => double.IsNaN(x.PagesIn) ? 0 : x.PagesIn);
        // Подкачка — в один и тот же момент много подгружаемых страниц и мало свободной памяти. Максимум подгрузки и минимум памяти
        // по отдельности бывают в разное время (карта грузится при 6 ГБ свободных, а 1,3 ГБ — минутой позже), и вывод по ним был ложным.
        double tight = TightRamGb(TotalRamGb());
        // Память — только пока игра была на переднем плане (и не в первый замер после возврата в неё): свёрнутую игру Windows ужимает,
        // а при возврате подгружает обратно — это не нехватка памяти в игре. Если окно игры почти всегда «не впереди» (лаунчер,
        // другой процесс окна) — признак ненадёжен, считаются все замеры.
        bool focusKnown = samples.Count(x => x.Unfocused) < 0.8 * samples.Count;
        var idle = Idle(samples);
        bool InGame(int i) => !idle[i] && (!focusKnown || !(samples[i].Unfocused || (i > 0 && samples[i - 1].Unfocused)));
        s.PagingSamples = Enumerable.Range(0, samples.Count)
            .Count(i => InGame(i) && !double.IsNaN(samples[i].PagesIn) && samples[i].PagesIn >= 1500 && samples[i].RamAvail > 0 && samples[i].RamAvail < tight);
        var focusedRam = Enumerable.Range(0, samples.Count).Where(i => InGame(i) && samples[i].RamAvail > 0).Select(i => samples[i].RamAvail).ToList();
        // Минимум — который держался хотя бы три замера (4,5 с): один провал на загрузке уровня игре не мешает.
        // Средняя загрузка — тоже только в самой игре: рабочий стол и браузер во время Alt+Tab к ней не относятся (FPS считается так же).
        var played = Enumerable.Range(0, samples.Count).Where(InGame).Select(i => samples[i]).ToList();
        if (played.Count >= 40)
        {
            var g = played.Where(x => !double.IsNaN(x.Gpu)).Select(x => x.Gpu).ToList();
            var c = played.Where(x => !double.IsNaN(x.Cpu)).Select(x => x.Cpu).ToList();
            if (g.Count >= 40) s.AvgGpu = g.Average();
            if (c.Count >= 40) s.AvgCpu = c.Average();
        }
        if (focusedRam.Count >= 30)
            s.MinRamGb = Enumerable.Range(0, focusedRam.Count - 2).Min(i => Math.Max(focusedRam[i], Math.Max(focusedRam[i + 1], focusedRam[i + 2])));
        else if (focusedRam.Count > 0) s.MinRamGb = focusedRam.Min();
        s.Dips = FindDips(samples, memoryAtSample, netGaps ?? new List<DateTime>());
        // «Разум» в теневом режиме: считает рядом, на экран не идёт (SessionMind.cs).
        try { s.Mind = Judge(samples, s.Dips, netGaps); s.MindRules = MindVersion; } catch (Exception ex) { Log.Error("разум: просадки", ex); }
        s.Rules = RecordedRules;
    }

    // ------------------------------------------------------------------ меню и загрузки
    /// <summary>
    /// Где игра не шла: меню и лобби (видеокарта и процессор заметно отдыхают, FPS ниже обычного — его держит лимит меню) и загрузки
    /// (видеокарта стоит, игра читает файлы или кадров нет), дольше 6 секунд. Такие места не входят ни в FPS, ни в просадки, ни в выводы:
    /// 60 FPS в меню при 200 в бою — не «худший 1 %». Короткие остановки остаются: это могут быть настоящие рывки.
    /// </summary>
    public static bool[] Idle(List<SessionSample> samples)
    {
        int n = samples?.Count ?? 0;
        var idle = new bool[n];
        if (n < 40) return idle;
        bool focusKnown = samples.Count(x => x.Unfocused) < 0.8 * n;
        bool Away(SessionSample x) => focusKnown && x.Unfocused;
        var act = samples.Skip(20).Where(x => !Away(x) && !double.IsNaN(x.Gpu) && !double.IsNaN(x.Cpu)).ToList();
        var fps = act.Where(x => x.Fps > 0).Select(x => x.Fps).ToList();
        if (act.Count < 40) return idle;
        // Обычная нагрузка — по верхней четверти: если в лобби прошло больше половины времени, медиана сама была бы «меню».
        double Top(IEnumerable<double> v) { var l = v.OrderBy(x => x).ToList(); return l[(int)(0.75 * (l.Count - 1))]; }
        double gpu = Top(act.Select(x => x.Gpu)), cpu = Top(act.Select(x => x.Cpu)), usual = fps.Count >= 40 ? Top(fps) : double.NaN, total = TotalRamGb();
        if (gpu < 30) return idle;                    // лёгкая игра: по загрузке видеокарты меню не отличить
        bool framesKnown = !double.IsNaN(usual);
        // Нехватка памяти, предел температуры, сигнал питания — это не меню, а неполадка: такие места остаются в разборе.
        // Один мелькнувший признак не в счёт — он должен держаться хотя бы два замера подряд.
        bool Bad(SessionSample x) => x.LimitHardware || x.LimitThermal || MemoryShort(x.RamAvail > 0 ? x.RamAvail : double.NaN, x.PagesIn, total);
        bool Trouble(int k) => Bad(samples[k]) && ((k > 0 && Bad(samples[k - 1])) || (k + 1 < n && Bad(samples[k + 1])));
        bool Menu(SessionSample x) => framesKnown && x.Gpu <= 0.6 * gpu && x.Cpu <= 0.8 * cpu && !(x.MaxCore >= 85) && x.Fps >= 25 && x.Fps < 0.85 * usual;
        bool Loading(SessionSample x) => x.Gpu <= 0.35 * gpu && (x.GameIoMBs >= 15 || (framesKnown && double.IsNaN(x.Fps)));
        for (int i = 0; i < n;)
        {
            bool In(int k) => Away(samples[k]) || (samples[k].GameIoMBs >= 15 && Loading(samples[k])) || (!Trouble(k) && (Menu(samples[k]) || Loading(samples[k]) || (framesKnown && double.IsNaN(samples[k].Fps) && samples[k].Gpu <= 0.5 * gpu)));
            if (!In(i)) { i++; continue; }
            int from = i, loads = 0;
            var menu = new List<double>();
            while (i < n && In(i))
            {
                if (Loading(samples[i])) loads++;
                else if (Menu(samples[i])) menu.Add(samples[i].Fps);
                i++;
            }
            if (i - from < 4 || loads + menu.Count < 2) continue;
            // В меню FPS ровный (его держит лимит). Скачет — значит, игра не отдыхает, а спотыкается: это остаётся в разборе.
            if (menu.Count >= 4 && loads < menu.Count)
            {
                int even = Enumerable.Range(1, menu.Count - 1).Count(k => Math.Abs(menu[k] - menu[k - 1]) <= 0.15 * menu[k - 1]);
                if (even < 0.7 * (menu.Count - 1)) continue;
            }
            // По два замера с краёв: вход и выход рваные (FPS за секунду ещё смешанный, кадры догоняют).
            for (int k = Math.Max(0, from - 2); k < Math.Min(n, i + 2); k++) idle[k] = true;
        }
        if (framesKnown) Lobbies(samples, idle, Away, usual, cpu);
        return idle;
    }

    /// <summary>
    /// Лобби, в котором видеокарта занята полностью (PUBG: ровно 62 FPS при 95 % видеокарты). Его выдают не она, а ровный FPS под лимитом —
    /// в пределах 3,5 % дольше 12 секунд — и отдыхающий процессор. Тяжёлая сцена так ровно не идёт. Половина и треть обычного FPS не лобби:
    /// так работает V-Sync, когда видеокарта не успевает. Вместе с лобби уходят переход в него и загрузка из него.
    /// </summary>
    private static void Lobbies(List<SessionSample> samples, bool[] idle, Func<SessionSample, bool> away, double usual, double cpuTop)
    {
        int n = samples.Count;
        bool Rest(SessionSample x) => away(x) || double.IsNaN(x.Fps) || x.Fps < 0.2 * usual || x.Cpu <= 0.75 * cpuTop;
        bool Pause(SessionSample x) => double.IsNaN(x.Fps) || x.Fps < 0.15 * usual;
        var levels = new List<double>();
        // Половина частоты монитора — это V-Sync, только если обычный FPS сам стоит у лимита.
        var seen = samples.Where((x, q) => !away(x) && x.Fps >= 0.7 * usual).Select(x => x.Fps).ToList();
        double cap = FpsCap(seen) is var full && !double.IsNaN(full) ? full : FpsCeiling(seen).Cap;
        for (int i = 0; i < n;)
        {
            if (away(samples[i]) || !(samples[i].Fps >= 25) || samples[i].Fps >= 0.7 * usual) { i++; continue; }
            double level = samples[i].Fps;
            var run = new List<int>();
            int miss = 0, k = i;
            for (; k < n && miss <= 2; k++)
            {
                if (away(samples[k])) continue;
                if (Math.Abs(samples[k].Fps - level) <= 0.04 * level) { run.Add(k); miss = 0; if (run.Count <= 8) level = Median(run.Select(q => samples[q].Fps).ToList()); }
                else miss++;
            }
            // Из лобби свернули игру или пошла загрузка — хватает и шести секунд.
            bool cut = run.Count >= 4 && run[^1] + 1 < n && (away(samples[run[^1] + 1]) || Pause(samples[run[^1] + 1]));
            if (run.Count < 8 && !cut) { i++; continue; }
            double mid = Median(run.Select(q => samples[q].Fps).ToList());
            bool even = run.Count(q => Math.Abs(samples[q].Fps - mid) <= 0.035 * mid) >= 0.8 * run.Count;
            bool rests = Median(run.Select(q => samples[q].Cpu).ToList()) <= 0.7 * cpuTop && !(Median(run.Select(q => double.IsNaN(samples[q].MaxCore) ? 0 : samples[q].MaxCore).ToList()) >= 85);
            bool vsync = !double.IsNaN(cap) && new[] { 2.0, 3.0, 4.0 }.Any(d => Math.Abs(mid - cap / d) <= 0.02 * cap / d);
            if (!rests || vsync) { i = run[^1] + 1; continue; }
            if (!even) { i++; continue; }
            levels.Add(mid);
            int from = run[0], to = run[^1], busyAt = 0;
            for (int q = from; q <= to; q++) idle[q] = true;
            // Переход в лобби (итоги матча) и из него (загрузка) — пока процессор не заработал как в бою; не дальше минуты.
            for (int q = from - 1; q >= Math.Max(0, from - 40) && busyAt < 2; q--) { busyAt = Rest(samples[q]) ? 0 : busyAt + 1; if (busyAt == 0) idle[q] = true; }
            busyAt = 0;
            for (int q = to + 1; q <= Math.Min(n - 1, to + 40) && busyAt < 2; q++) { busyAt = Rest(samples[q]) ? 0 : busyAt + 1; if (busyAt == 0) idle[q] = true; }
            i = to + 1;
        }
        // Лобби у игры одно: раз его FPS известен, короткие заходы в него (от трёх секунд) — тоже лобби.
        bool Known(int q) => !away(samples[q]) && samples[q].Cpu <= 0.7 * cpuTop && levels.Any(l => Math.Abs(samples[q].Fps - l) <= 0.03 * l);
        for (int q = 0; q + 1 < n; q++) if (Known(q) && Known(q + 1)) idle[q] = idle[q + 1] = true;
        // Короткое лобби между двумя остановками кадров (конец матча — загрузка следующего), если процессор между ними отдыхал.
        int last = -1;
        for (int i = 0; i < n; i++)
        {
            if (!Pause(samples[i]) || away(samples[i])) continue;
            if (last >= 0 && i - last is > 2 and <= 40)
            {
                var mid = Enumerable.Range(last + 1, i - last - 1).Select(q => samples[q].Cpu).Where(v => !double.IsNaN(v)).ToList();
                if (mid.Count > 0 && Median(mid) <= 0.6 * cpuTop) for (int q = last; q <= i; q++) idle[q] = true;
            }
            last = i;
        }
    }

    /// <summary>
    /// Записи, сделанные раньше: лобби видно по ровному времени кадра и отдыхающему процессору на графиках. «Просадки» в нём и на входе
    /// в него убираются, а худший 1 %, равный FPS лобби, за рывки не считается. Повторный вызов ничего не меняет.
    /// </summary>
    public static bool ReconsiderLobby(GameSession s)
    {
        var f = s?.Frames; var cpu = s?.CpuSeries;
        if (f?.Median is not { Length: >= 60 } med || cpu is not { Length: >= 40 } || !(f.BucketSec > 0) || f.BucketSec > 15 || s.Dips == null) return false;
        var ok = med.Where(x => x > 0).OrderBy(x => x).ToList();
        var loads = cpu.Where(x => x > 0).OrderBy(x => x).ToList();
        if (ok.Count < 60 || loads.Count < 40) return false;
        double usual = ok[ok.Count / 4], top = loads[(int)(0.75 * (loads.Count - 1))];
        double Cpu(int b) => cpu[Math.Min(cpu.Length - 1, (int)((long)b * cpu.Length / med.Length))];
        var runs = new List<(double From, double To, double Ms)>();
        for (int i = 0; i < med.Length;)
        {
            if (!(med[i] > usual / 0.7)) { i++; continue; }
            int k = i + 1;
            while (k < med.Length && Math.Abs(med[k] - med[i]) <= 0.04 * med[i]) k++;
            double ms = med[i];
            bool vsync = new[] { 2.0, 3.0, 4.0 }.Any(d => Math.Abs(ms - usual * d) <= 0.02 * usual * d);
            if ((k - i) * f.BucketSec >= 12 && k - i >= 2 && !vsync && Enumerable.Range(i, k - i).Average(Cpu) <= 0.7 * top) runs.Add((i * f.BucketSec, k * f.BucketSec, ms));
            i = k;
        }
        if (runs.Count == 0) return false;
        bool changed = s.Dips.RemoveAll(d => d != null && runs.Any(r => (d.At - s.Start).TotalSeconds is var at && at >= r.From - 30 && at <= r.To + 15)) > 0;
        double lobby = runs.Sum(r => r.To - r.From), level = 1000 / runs.OrderByDescending(r => r.To - r.From).First().Ms;
        if (!s.LowInMenus && lobby >= 20 && s.Low1Fps is double low && Math.Abs(low - level) <= 0.06 * level)
        {
            s.LowInMenus = true;
            double play = f.PlayMinutes > 0 ? f.PlayMinutes : 0;
            if (s.Smoothness != null && play > 0) s.Smoothness = SmoothnessScore(s.StutterPerMin ?? 0, 1, f.MedianMs, s.LongStutters / play, s.Freezes / play);
            changed = true;
        }
        return changed;
    }

    // ------------------------------------------------------------------ узкое место
    internal static void Bottleneck(GameSession s, List<SessionSample> samples)
    {
        // Первые полминуты — загрузка игры и меню: в вывод не берём.
        // Свёрнутая игра и рабочий стол — тоже (окно почти всегда чужое — признак ненадёжен, берутся все замеры).
        bool focusKnown = samples.Count(x => x.Unfocused) < 0.8 * samples.Count;
        var idle = Idle(samples);
        var busy = samples.Where((x, i) => i >= 20 && !idle[i] && !double.IsNaN(x.Gpu) && !double.IsNaN(x.Cpu) && !(focusKnown && x.Unfocused)).ToList();
        if (busy.Count < 40) return;                  // меньше минуты игры — вывода нет
        int gpu = 0, cpu = 0, other = 0;
        // FPS стоит у одной и той же цифры — его держит ограничитель (лимит в игре или драйвере, V-Sync). Одно ядро при этом часто
        // занято на 90–100 %, и раньше отчёт писал «ограничивает процессор», хотя поднимать было нечего.
        double cap = FpsCap(busy.Select(x => x.Fps));
        s.FpsCap = double.IsNaN(cap) ? null : Math.Round(cap);
        if (double.IsNaN(cap))
        {
            var (ceil, share) = FpsCeiling(busy.Select(x => x.Fps));
            if (!double.IsNaN(ceil)) { cap = ceil; s.FpsCapPart = Math.Round(ceil); s.FpsCapPct = Math.Round(100 * share); }
        }
        foreach (var x in busy)
        {
            double core = double.IsNaN(x.MaxCore) ? x.Cpu : x.MaxCore;
            if (x.Gpu >= 92) gpu++;
            else if (!double.IsNaN(cap) && Math.Abs(x.Fps - cap) <= 0.03 * cap) other++;
            else if (x.Gpu < 85 && (core >= 90 || x.Cpu >= 85)) cpu++;
            else other++;
        }
        s.BoundGpuPct = 100.0 * gpu / busy.Count;
        s.BoundCpuPct = 100.0 * cpu / busy.Count;
        s.BoundOtherPct = 100.0 * other / busy.Count;
    }

    /// <summary>Лимит FPS, если он был: не меньше 60 % замеров в пределах 1,5 % от обычного FPS. NaN — лимита не видно.</summary>
    public static double FpsCap(IEnumerable<double> fps)
    {
        var v = fps?.Where(x => !double.IsNaN(x) && x > 0).ToList();
        if (v == null || v.Count < 20) return double.NaN;
        double m = Median(v);
        return m >= 24 && v.Count(x => Math.Abs(x - m) <= 0.015 * m) >= 0.6 * v.Count ? m : double.NaN;
    }

    /// <summary>
    /// Лимит, который держал FPS только часть игры: выше одной цифры FPS не поднимался, и у неё прошло не меньше четверти времени.
    /// Без лимита верхушка так не срезана: у неё обычно несколько процентов замеров. NaN — не видно.
    /// </summary>
    public static (double Cap, double Share) FpsCeiling(IEnumerable<double> fps)
    {
        var v = fps?.Where(x => !double.IsNaN(x) && x > 0).OrderBy(x => x).ToList();
        if (v == null || v.Count < 120) return (double.NaN, 0);
        double top = v[(int)(0.97 * (v.Count - 1))];
        double share = (double)v.Count(x => Math.Abs(x - top) <= 0.015 * top) / v.Count, over = (double)v.Count(x => x > 1.02 * top) / v.Count;
        return top >= 24 && share >= 0.25 && over <= 0.01 ? (top, share) : (double.NaN, 0);
    }

    // ------------------------------------------------------------------ частоты
    /// <summary>
    /// Сигналу «снижаю частоту по температуре» верят, только если температура его подтверждает. Предел не бывает ниже 60 °C и не бывает
    /// ниже того, до чего карта в этой же игре дошла: если она грелась до 79 °C, то 59 и 74 °C — не предел. Драйвер на мгновение включает
    /// этот сигнал и без нагрева, поэтому редкий сигнал (меньше пяти замеров) у негорячей карты — тоже не вывод.
    /// </summary>
    internal static bool TempConfirmed(double tempC, double topC, bool laptop) =>
        double.IsNaN(tempC) || tempC <= 0 || tempC >= TempLimitHotC(laptop) || (tempC >= MinTempLimitC && !(tempC < topC - 3));

    private static List<SessionSample> TrustTemp(GameSession s, List<SessionSample> samples)
    {
        if (!samples.Any(x => x.LimitThermal)) return samples;
        bool laptop = LaptopCheck.Applies;
        double top = samples.Select(x => x.GpuTemp).Where(t => t > 0).DefaultIfEmpty(double.NaN).Max();
        bool Hot(SessionSample x) => x.GpuTemp >= TempLimitHotC(laptop);
        bool Held(SessionSample x) => x.LimitThermal && TempConfirmed(x.GpuTemp, top, laptop);
        bool enough = samples.Count(Held) >= 5;
        bool Real(SessionSample x) => Held(x) && (enough || Hot(x) || !(x.GpuTemp > 0));
        var busy = samples.Where(x => x.Gpu >= 50).ToList();
        var clocks = busy.Where(x => x.GpuClock > 0).Select(x => x.GpuClock).OrderBy(c => c).ToList();
        double topClock = clocks.Count >= 10 ? clocks[(int)(0.9 * (clocks.Count - 1))] : double.NaN;
        var odd = busy.Where(x => x.LimitThermal && !Real(x) && (double.IsNaN(topClock) || !(x.GpuClock > 0) || x.GpuClock < 0.96 * topClock)).ToList();
        if (busy.Count >= 40 && 100.0 * odd.Count / busy.Count >= ThrottleNotePct)
        {
            s.GpuTempSignalPct = 100.0 * odd.Count / busy.Count;
            s.GpuTempSignalC = Math.Round(Median(odd.Select(x => x.GpuTemp).ToList()));
        }
        var res = new List<SessionSample>(samples.Count);
        foreach (var x in samples)
        {
            if (!x.LimitThermal || Real(x)) { res.Add(x); continue; }
            var y = x; y.LimitThermal = false; y.LimitHardware = false;       // hw_slowdown шёл вместе с ним: это не «сигнал питания»
            res.Add(y);
        }
        return res;
    }

    /// <summary>То же для уже записанных сессий: «предел температуры» 46, 59 или 74 °C при 79 °C в той же игре. Повторный вызов ничего не меняет.</summary>
    public static bool ReconsiderTemp(GameSession s)
    {
        if (s == null) return false;
        bool laptop = LaptopCheck.Applies, changed = false;
        double top = s.MaxTemp > 0 ? s.MaxTemp : double.NaN;
        // Редкий сигнал у негорячей карты (меньше 2 % времени под нагрузкой) просадку не объясняет.
        bool rare = !(s.GpuThermalLimitPct >= 2);
        foreach (var d in s.Dips ?? new List<FpsDip>())
        {
            if (d?.Cause is not "gpu-temp-limit") continue;
            var m = System.Text.RegularExpressions.Regex.Match(d.Detail ?? "", @"\((\d+)\s*°C\)");
            double t = m.Success ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : s.GpuThermalTempC ?? double.NaN;
            if (TempConfirmed(t, top, laptop) && !rare) continue;
            d.Cause = "unknown";
            d.Detail = L.T("Причину по датчикам не видно: ничего необычного они в эти секунды не показали.");
            changed = true;
        }
        if (s.GpuThermalLimitPct > 0 && s.GpuThermalTempC is double at && !TempConfirmed(at, top, laptop))
        {
            if (s.GpuThermalLimitPct >= ThrottleNotePct) { s.GpuTempSignalPct = s.GpuThermalLimitPct; s.GpuTempSignalC = at; }
            s.GpuThermalLimitPct = 0; s.GpuThermalTempC = null;
            changed = true;
        }
        return changed;
    }

    private static void Throttling(GameSession s, List<SessionSample> samples, double cpuBaseGhz)
    {
        var gpuBusy = samples.Where(x => x.Gpu >= 50).ToList();
        if (gpuBusy.Count >= 40)
        {
            s.GpuPowerLimitPct = 100.0 * gpuBusy.Count(x => x.LimitPower) / gpuBusy.Count;
            // hw_slowdown у NVIDIA включается и от перегрева (вместе с hw_thermal_slowdown): такой замер — уже нагрев, а не
            // «сигнал питания». Иначе одно событие давало бы два вывода, и второй («проверьте разъём питания») — ложный.
            // Сигнал питания засчитывается, только если частота при нём и правда упала: кратковременный флаг без потери частоты — не проблема.
            var busyClocks = gpuBusy.Where(x => x.GpuClock > 0).Select(x => x.GpuClock).ToList();
            double usualClock = busyClocks.Count >= 10 ? Median(busyClocks) : double.NaN;
            s.GpuHardLimitPct = 100.0 * gpuBusy.Count(x => x.LimitHardware && !x.LimitThermal
                && (double.IsNaN(usualClock) || !(x.GpuClock > 0) || x.GpuClock < 0.9 * usualClock)) / gpuBusy.Count;
            // Предел температуры засчитывается, если частота при нём ниже той, которую карта держит в этой игре (верхние 10 % замеров).
            double topClock = busyClocks.Count >= 10 ? busyClocks.OrderBy(c => c).ElementAt((int)(0.9 * (busyClocks.Count - 1))) : double.NaN;
            s.GpuThermalLimitPct = 100.0 * gpuBusy.Count(x => x.LimitThermal && (double.IsNaN(topClock) || !(x.GpuClock > 0) || x.GpuClock < 0.96 * topClock)) / gpuBusy.Count;
            // При какой температуре срабатывал предел: 85 °C — перегрев, 70 °C — предел, заданный ноутбуком или программой.
            var thermalTemps = gpuBusy.Where(x => x.LimitThermal && !double.IsNaN(x.GpuTemp) && x.GpuTemp > 0).Select(x => x.GpuTemp).ToList();
            s.GpuThermalTempC = thermalTemps.Count > 0 ? Math.Round(Median(thermalTemps)) : null;
            var clocks = gpuBusy.Where(x => !double.IsNaN(x.GpuClock)).Select(x => x.GpuClock).ToList();
            if (clocks.Count > 0) s.AvgGpuClock = clocks.Average();
        }
        var cpuBusy = samples.Where(x => !double.IsNaN(x.Ghz) && (x.Cpu >= 30 || x.MaxCore >= 60)).ToList();
        if (cpuBusy.Count >= 10)
        {
            s.AvgCpuGhz = cpuBusy.Average(x => x.Ghz);
            // Под настоящей нагрузкой процессор должен держать частоту не ниже базовой; заметно ниже — он её сбрасывает (питание или
            // температура). Средняя частота «_Total» включает и слабо занятые ядра, которые штатно работают медленнее (особенно у
            // ноутбуков в сбалансированном режиме), поэтому считаем только замеры с полной загрузкой ядра и запасом 20 % от базовой.
            // Одного занятого ядра мало: средняя частота остальных (простаивающих) ядер и у здорового процессора ниже базовой, а у
            // процессоров с «экономными» ядрами — почти всегда. Поэтому нужен занятый процессор целиком.
            var hard = cpuBusy.Where(x => x.Cpu >= 70).ToList();
            if (cpuBaseGhz > 0 && hard.Count >= 40 && hard.Count >= 0.1 * samples.Count) s.CpuSlowPct = 100.0 * hard.Count(x => x.Ghz < cpuBaseGhz * 0.75) / hard.Count;
            else if (cpuBaseGhz > 0) s.CpuSlowPct = 0;
        }
    }

    // ------------------------------------------------------------------ просадки
    public static List<FpsDip> FindDips(List<SessionSample> samples, Dictionary<int, string> memoryAtSample, List<DateTime> netGaps)
    {
        var dips = new List<FpsDip>();
        var window = new List<double>();
        int start = -1, last = -1;
        double baseAtStart = 0, low = double.MaxValue;

        void Close()
        {
            if (start < 0) return;
            var dip = new FpsDip
            {
                At = samples[start].At,
                Seconds = (last - start + 1) * Step,
                FromFps = baseAtStart,
                ToFps = low,
            };
            Explain(dip, samples, Math.Max(0, start - 1), last, memoryAtSample, netGaps);
            int len = last - start + 1;
            // Долгая просадка — не смена сцены, если в это время процессор занимала другая программа.
            var zone = samples.Skip(start).Take(len).ToList();
            bool busyBy = zone.Count(x => x.Top != null && x.Top.Any(p => p.Cpu >= 15 && !SessionCulprits.PartOfSystem(p.Name))) * 2 >= zone.Count;
            if (Noticeable(dip, busyBy)) dips.Add(dip);
            // Долгое «падение» без причины — другая сцена: меню, катсцена, новая карта. Её FPS теперь и есть норма.
            if (len > LongDipSec / Step)
            {
                window.Clear();
                for (int k = Math.Max(start, last - 39); k <= last; k++) if (!double.IsNaN(samples[k].Fps)) window.Add(samples[k].Fps);
            }
            start = -1; low = double.MaxValue;
        }

        // Игра свёрнута или окно другой программы впереди (Alt+Tab, второй монитор): многие игры тогда сами режут FPS до 30–60 —
        // это не просадка. Если «не на переднем плане» почти всю сессию, окно принадлежит другому процессу (лаунчер) — тогда не учитываем.
        bool focusKnown = samples.Count(x => x.Unfocused) < 0.8 * samples.Count;
        var idle = Idle(samples);
        for (int i = 0; i < samples.Count; i++)
        {
            double f = samples[i].Fps;
            // Замер сразу после возврата в игру тоже не в счёт: FPS за последнюю секунду ещё включает кадры свёрнутой игры.
            bool away = idle[i] || (focusKnown && (samples[i].Unfocused || (i > 0 && samples[i - 1].Unfocused) || (i > 1 && samples[i - 2].Unfocused)));
            if (double.IsNaN(f) || away) { if (start >= 0 && i - last > 2) Close(); continue; }

            double baseline = window.Count >= 10 ? Median(window) : double.NaN;
            // Загрузка игры, выход из неё и первые замеры после паузы в кадрах (загрузка уровня) — не в счёт.
            bool skip = i < 20 || i >= samples.Count - 7 || double.IsNaN(samples[i - 1].Fps) || double.IsNaN(samples[i - 2].Fps);
            bool isDip = !skip && !double.IsNaN(baseline) && (baseline >= 40 ? f < 0.65 * baseline && baseline - f >= 15 : baseline >= 20 && f < 0.5 * baseline);

            if (isDip)
            {
                if (start < 0) { start = i; baseAtStart = baseline; }
                last = i; low = Math.Min(low, f);
                if (i - start >= LongDipSec / Step) Close();
            }
            else
            {
                if (start >= 0 && i - last > 2) Close();
                window.Add(f);                                // в «норму» просадки не попадают
                if (window.Count > 40) window.RemoveAt(0);    // минута
            }
        }
        Close();

        // Не больше 30 — самые глубокие, но в отчёте по порядку времени.
        return dips.OrderByDescending(d => d.FromFps - d.ToFps).Take(30).OrderBy(d => d.At).ToList();
    }

    /// <summary>Дольше этого «просадка» без явной причины — смена сцены.</summary>
    private const double LongDipSec = 30;

    /// <summary>
    /// Просадка, которую видно: FPS опустился ниже 80 (или упал в 2,5 раза и больше). 240 → 150 и 144 → 90 — обычный разброс между
    /// сценами, в 1.5.0 он попадал в «резкие просадки». Короткая (один замер, 1,5 с) — только если FPS упал почти вдвое.
    /// </summary>
    public static bool Noticeable(FpsDip d, bool keepLong = false)
    {
        if (!(d.ToFps < 80 || d.ToFps <= 0.4 * d.FromFps)) return false;
        if (d.Seconds < 2 && d.ToFps > 0.55 * d.FromFps) return false;
        return keepLong || !(d.Seconds >= LongDipSec && (d.Cause is "unknown" or "cpu" or "gpu" or "game"));
    }

    /// <summary>
    /// Диск «занят на 100 %» бывает и без работы (одна мелкая очередь на любом из дисков). Подтверждение — чтение самой игры или
    /// другой программы от 5 МБ/с; если чтение не измерено, верим занятости.
    /// </summary>
    private static bool DiskRead(List<SessionSample> range) =>
        range.All(x => double.IsNaN(x.GameIoMBs) && x.Top == null) || range.Any(x => x.GameIoMBs >= 5 || x.Top?.Any(p => p.Io >= 5) == true || x.PagesIn >= 1000);

    /// <summary>Обычная частота видеокарты перед просадкой (NaN — не измерена).</summary>
    private static double ClockBefore(List<SessionSample> samples, int from)
    {
        var v = samples.Skip(Math.Max(0, from - 20)).Take(Math.Min(20, from)).Where(x => x.GpuClock > 0).Select(x => x.GpuClock).ToList();
        return v.Count >= 5 ? Median(v) : double.NaN;
    }

    private static void Explain(FpsDip dip, List<SessionSample> samples, int from, int to, Dictionary<int, string> memoryAtSample, List<DateTime> netGaps)
    {
        var range = samples.Skip(from).Take(to - from + 1).ToList();
        double Min(Func<SessionSample, double> f) => range.Select(f).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Min();
        double Max(Func<SessionSample, double> f) => range.Select(f).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Max();

        double ram = Min(x => x.RamAvail > 0 ? x.RamAvail : double.NaN), pages = Max(x => x.PagesIn), disk = Max(x => x.DiskBusy);
        double core = Max(x => x.MaxCore), cpu = Max(x => x.Cpu), temp = Max(x => x.GpuTemp);
        // Загрузка видеокарты — только внутри просадки: замер перед ней (там игра ещё шла на полной) делал «тяжёлой сценой» любое меню.
        // Показания видеокарты приходят раз в 2 с, поэтому у короткой просадки смотрится и следующий замер: полной она должна быть во всех.
        var inside = range.Skip(range.Count > 1 ? 1 : 0).ToList();
        var gpuZone = inside.Concat(samples.Skip(to + 1).Take(inside.Count == 1 ? 1 : 0)).Select(x => x.Gpu).Where(v => !double.IsNaN(v)).ToList();
        double gpu = gpuZone.DefaultIfEmpty(double.NaN).Min(), gpuMean = gpuZone.DefaultIfEmpty(double.NaN).Average();
        // Причина должна держаться большую часть просадки (у короткой — быть хотя бы рядом), а не мелькнуть раз за 30 секунд.
        bool Most(Func<SessionSample, bool> f) => inside.Count <= 2 ? range.Any(f) : inside.Count(f) * 2 >= inside.Count;
        var prior = samples.Skip(Math.Max(0, from - 40)).Take(Math.Min(40, from)).ToList();
        bool Before(Func<SessionSample, bool> f) => prior.Count >= 10 && prior.Count(f) * 2 > prior.Count;
        // Предел температуры и аварийный сигнал питания — разные причины: второе у ноутбуков бывает от батареи или слабого адаптера
        // при любой температуре, и называть его «нагревом» нельзя.
        // И причина ли это: видеокарта, которая всю игру держится у предела температуры, просадку этим не объясняет. Нужно, чтобы в эти
        // секунды упала частота (если она измерена).
        double usual = ClockBefore(samples, from), clock = Min(x => x.GpuClock > 0 ? x.GpuClock : double.NaN);
        bool slowed = double.IsNaN(usual) || double.IsNaN(clock) || clock < 0.93 * usual;
        bool heat = slowed && Most(x => x.LimitThermal);
        bool brake = slowed && Most(x => x.LimitHardware);
        var end = dip.At.AddSeconds(dip.Seconds);
        var gap = netGaps.FirstOrDefault(g => g >= dip.At.AddSeconds(-2) && g <= end.AddSeconds(2));

        string who = "";
        for (int i = from; i <= to; i++) if (memoryAtSample.TryGetValue(i, out var m)) { who = m; break; }

        // Нехватка памяти — по одному и тому же замеру (мало свободной памяти и подкачка в один момент), а не по минимуму и максимуму
        // за всю просадку: они бывают в разные секунды.
        double total = TotalRamGb();
        int shortAt = range.FindIndex(x => MemoryShort(x.RamAvail > 0 ? x.RamAvail : double.NaN, x.PagesIn, total));
        if (shortAt >= 0) { ram = range[shortAt].RamAvail; pages = double.IsNaN(range[shortAt].PagesIn) ? 0 : range[shortAt].PagesIn; }
        if (shortAt >= 0)
        {
            dip.Cause = "ram";
            bool paged = pages >= 1500;
            dip.Detail = who != ""
                ? (paged ? L.F("Свободной памяти оставалось {0:0.0} ГБ, и Windows читала данные с диска. Больше всего занимали: {1}.", ram, who)
                         : L.F("Свободной памяти оставалось {0:0.0} ГБ. Больше всего занимали: {1}.", ram, who))
                : (paged ? L.F("Свободной памяти оставалось {0:0.0} ГБ, и Windows читала данные с диска.", ram)
                         : L.F("Свободной памяти оставалось {0:0.0} ГБ.", ram));
        }
        else if (heat)
        {
            (dip.Cause, dip.Detail) = GpuTempLimit(temp, LaptopCheck.Applies);
        }
        else if (brake)
        {
            dip.Cause = "gpu-power";
            dip.Detail = PowerBrakeText(LaptopCheck.Applies);
        }
        else if (Most(x => x.DiskBusy >= 90) && !Before(x => x.DiskBusy >= 90) && DiskRead(range))
        {
            dip.Cause = "disk";
            dip.Detail = L.F("Диск был занят на {0:0} %: данные читала игра или фоновая программа.", disk);
        }
        else if (Most(x => x.MaxCore >= 95 || x.Cpu >= 90) && !(gpuMean >= 90))
        {
            dip.Cause = "cpu";
            // Счётчик ядер недоступен (NaN) — без «ядро — NaN %» в отчёте.
            dip.Detail = double.IsNaN(core) ? L.F("Процессор был загружен на {0:0} %.", cpu)
                                            : L.F("Самое загруженное ядро — {0:0} %, весь процессор — {1:0} %.", core, cpu);
        }
        else if (Most(x => x.PagesIn >= 5000) && !Before(x => x.PagesIn >= 5000))
        {
            // Много подгружаемых страниц при достатке свободной памяти — это игра читает свои файлы (карту, текстуры), а не подкачка.
            dip.Cause = "disk";
            dip.Detail = double.IsNaN(ram)
                ? L.T("С диска читалось много данных — похоже на подгрузку карты или текстур.")
                : L.F("С диска читалось много данных — похоже на подгрузку карты или текстур. Памяти при этом хватало: свободно было {0:0.0} ГБ.", ram);
        }
        else if (gpu >= 95)
        {
            dip.Cause = "gpu";
            dip.Detail = L.T("Видеокарта была занята полностью — похоже на тяжёлую сцену.");
        }
        else if (gap != default)
        {
            dip.Cause = "net";
            dip.Detail = L.T("В этот момент от сервера игры не приходили данные.");
        }
        else if (inside.Count >= 3 && gpuMean < 85 && cpu > 0)
        {
            // Видеокарта ждала, диск, память и сеть ни при чём — остаётся то, что считает кадр: игра и процессор.
            dip.Cause = "game";
            dip.Detail = L.F("Видеокарта была загружена на {0:0} %, значит, упиралась не она. Медленнее считала сама игра или процессор (занят на {1:0} %, отдельные ядра полной загрузки не показали).", gpuMean, inside.Where(x => !double.IsNaN(x.Cpu)).Select(x => x.Cpu).DefaultIfEmpty(cpu).Average());
        }
        else
        {
            dip.Cause = "unknown";
            dip.Detail = L.T("Причину по датчикам не видно: ничего необычного они в эти секунды не показали.");
        }
    }

    // ------------------------------------------------------------------ общие правила выводов (с версии 1.5.1)
    /// <summary>Нагрев видеокарты с этой температуры — перегрев; ниже — она дошла до предела, заданного ноутбуком или программой.</summary>
    public const double HotGpuC = 85;

    /// <summary>Подмена объёма памяти для самопроверки (NaN — настоящий).</summary>
    internal static double TestTotalRamGb = double.NaN;
    private static double totalRamGb = double.NaN;

    /// <summary>Объём памяти этого компьютера, ГБ (для порога «памяти мало»).</summary>
    public static double TotalRamGb()
    {
        if (!double.IsNaN(TestTotalRamGb)) return TestTotalRamGb;
        if (double.IsNaN(totalRamGb))
        {
            double t = 0;
            try { t = Metrics.ReadRam().TotalGb; } catch { }
            totalRamGb = t > 0 ? t : 16;
        }
        return totalRamGb;
    }

    /// <summary>Подмена для самопроверки.</summary>
    internal static bool? TestPagefile;
    private static bool? pagefile;

    /// <summary>
    /// Включён ли файл подкачки (меняется только после перезагрузки, поэтому читается один раз). Неизвестно — считаем, что включён.
    /// </summary>
    public static bool HasPagefile() => TestPagefile ?? (pagefile ??= Metrics.HasPagefile() ?? true);

    /// <summary>Порог «свободной памяти мало, пока идёт подкачка»: 10 % объёма в пределах 1–1,5 ГБ. 2 ГБ свободных — это ещё достаточно.</summary>
    public static double TightRamGb(double totalGb) => Math.Clamp(0.1 * (totalGb > 0 ? totalGb : 16), 1.0, 1.5);

    /// <summary>
    /// Действительно ли не хватает памяти. Счётчик «Pages Input/sec» растёт и тогда, когда игра просто читает свои файлы
    /// (карты и текстуры подгружаются через проецирование файлов в память), поэтому сам по себе он нехватку не доказывает:
    /// нужна и мало свободной памяти. availGb ≤ 0 или NaN — нет данных, вывода нет.
    /// </summary>
    public static bool MemoryShort(double availGb, double pagesIn, double totalGb, double pagesMin = 1500)
    {
        if (double.IsNaN(availGb) || availGb <= 0) return false;
        if (availGb < LowRamGb) return true;
        // Без файла подкачки Windows доставать из него нечего: прочитанные страницы — это файлы игры, и о нехватке памяти они не говорят.
        return HasPagefile() && !double.IsNaN(pagesIn) && pagesIn >= pagesMin && availGb < TightRamGb(totalGb);
    }

    /// <summary>
    /// Windows действительно подкачивала память во время игры (замечание к сессии и «Файл подкачки»). Новые сессии — по замерам,
    /// где подгрузка страниц и нехватка памяти совпали по времени (хотя бы четыре замера, 6 с). У старых сессий таких замеров нет —
    /// тогда нужно подтверждение: просадка FPS или рывки, разобранные как нехватка памяти (там совпадение проверялось).
    /// </summary>
    public static bool PagingHurt(GameSession s)
    {
        if (s == null || !(s.MinRamGb > 0) || s.MinRamGb >= TightRamGb(TotalRamGb())) return false;
        if (!(s.Pagefile ?? HasPagefile())) return false;          // файл подкачки выключен
        // И этому должно быть подтверждение в самой игре: просадки или рывки в те же секунды. Без записи кадров — хотя бы минута.
        if (s.PagingSamples is int n)
            return n >= 4 && (s.Dips?.Any(d => d?.Cause == "ram") == true || s.StutterKinds?.Any(k => k?.Kind == "memory" && k.Count >= 3) == true || (!(s.AvgFps > 0) && n >= 40));
        return s.MaxPagesIn >= 1000 && (s.Dips?.Any(d => d?.Cause == "ram") == true || s.StutterKinds?.Any(k => k?.Kind == "memory") == true);
    }

    /// <summary>Мало свободной памяти — граница для замечания «не хватало памяти» (та же, что в <see cref="MemoryShort"/>).</summary>
    public const double LowRamGb = 0.8;

    /// <summary>Температура была не ниже limit хотя бы на 10 % графика (не один пик). Нет графика (старые сессии) — по максимуму.</summary>
    public static bool HotLong(double[] series, double limit)
    {
        var ok = series?.Where(v => !double.IsNaN(v) && v > 0).ToList();
        if (ok == null || ok.Count < 10) return true;
        return ok.Count(v => v >= limit) >= Math.Max(1, 0.1 * ok.Count);
    }

    /// <summary>Видеокарта нагрелась заметно: от 87 °C (83–84 °C — обычная рабочая цель NVIDIA, многие AMD штатно держат 85 °C); у ноутбука — от 90 °C, 87 °C для него расчётные.</summary>
    public static double HotMaxTempC(bool laptop) => laptop ? 90 : 87;

    /// <summary>Видеокарта была горячей заметную часть игры, а не один короткий пик.</summary>
    public static bool HotGame(GameSession s) => s.MaxTemp >= HotMaxTempC(LaptopCheck.Applies) && HotLong(s.TempSeries, HotMaxTempC(LaptopCheck.Applies));

    /// <summary>Нехватка памяти, которая мешала: меньше 0,8 ГБ свободных либо просадки или рывки, разобранные как «память».</summary>
    /// <summary>В этой игре памяти не хватало: свободной меньше 0,8 ГБ и это било по игре (тот же признак в «Совете по апгрейду» и «Диагностике»).</summary>
    public static bool RamShortIn(GameSession s) => s != null && s.MinRamGb > 0 && s.MinRamGb < MemoryBoost.ShortGb && RamHurt(s);

    public static bool RamHurt(GameSession s) =>
        s.MinRamGb > 0 && s.MinRamGb < TightRamGb(TotalRamGb()) && (s.MinRamGb < LowRamGb || s.Dips?.Any(d => d?.Cause == "ram") == true || s.StutterKinds?.Any(k => k?.Kind == "memory" && k.Count >= 5) == true);

    // Пороги замечаний — одни и те же в выводах, цветах отчёта и оценке состояния.
    /// <summary>Доля времени, с которой снижение частоты стоит упоминания: нагрев и сигнал питания — 10 %, процессор — 25 %.</summary>
    public const double ThrottleNotePct = 10, CpuSlowNotePct = 25;

    /// <summary>Худший 1 % заметно хуже среднего: вдвое и больше, и при этом ниже 60 FPS. 300 и 140 FPS — не «рывки».</summary>
    public static bool RoughLow(double? avg, double? low1) => avg > 0 && low1 > 0 && low1 < 60 && low1 < 0.5 * avg;

    public static bool RoughLow(GameSession s) => !s.LowInMenus && RoughLow(s.AvgFps, s.Low1Fps);

    /// <summary>
    /// Старая запись (меню из неё уже не вычесть): встречались ли долгие кадры, пока видеокарта работала. Если нет — худший 1 % набран
    /// в меню и на загрузках.
    /// </summary>
    private static bool LowOnlyInMenus(GameSession s)
    {
        var worst = s.Frames?.Worst; var g = s.GpuSeries;
        if (worst == null || worst.Length < 60 || g == null || g.Length < 40) return false;
        var load = g.Where(x => !double.IsNaN(x) && x > 0).ToList();
        if (load.Count < 40) return false;
        double usual = Median(load), limit = Math.Max(16.7, 2 * s.Frames.MedianMs);
        int play = 0, bad = 0;
        for (int i = 0; i < worst.Length; i++)
        {
            double x = g[(int)((long)i * g.Length / worst.Length)];
            if (double.IsNaN(worst[i]) || double.IsNaN(x) || x < 0.6 * usual) continue;
            play++;
            if (worst[i] >= limit) bad++;
        }
        return play >= 60 && bad < 0.03 * play;
    }

    /// <summary>Обрывы связи с сервером игры: не меньше пяти, не реже одного за 10 минут и хотя бы один дольше 0,5 с. Пара пауз
    /// по 0,3 с за вечер (смена карты, лобби) — обычное дело.</summary>
    /// <summary>Пауза данных от сервера дольше этого — не «телепорт», а смена сервера, конец матча или меню.</summary>
    public const double MaxLagGapSec = 10;

    /// <summary>
    /// Перебои связи с сервером игры. Владелец (VALORANT 28.11): «лагов не было», а отчёт писал «прерывались 11 раз, самая долгая
    /// пауза — 174,6 с» — три минуты тишины это смена сервера между матчами, а 10 пауз за 48 минут игрок не заметил.
    /// Паузы от секунды заметны («телепорты») — хватает пяти и одной на 10 минут, как раньше. Короткие (до секунды) игрок
    /// не замечает, если они не идут чаще одной за 3 минуты. Если в записи есть пауза дольше 10 с, неизвестно, какие из
    /// остальных длинные, и порог строже — одна в минуту.
    /// </summary>
    public static bool NetTrouble(GameSession s)
    {
        if (s?.NetGaps is not int n || n < 5 || s.NetMaxGapSec < 0.5) return false;
        double minutes = s.Duration.TotalMinutes, perMin = n / Math.Max(1, minutes);
        if (s.NetMaxGapSec > MaxLagGapSec) return perMin >= 1;
        if (s.NetMaxGapSec >= 1 && n >= Math.Min(10, minutes / 10)) return true;
        return perMin >= 1 / 3.0;
    }

    /// <summary>
    /// Кто, кроме игры, занимал память при её нехватке (из разбора просадок «память»); null — не видно. Владелец (FragPunk 25.11):
    /// «ничего не было открыто» — и совет «закрывайте тяжёлые программы» там был неверен: память заняла сама игра.
    /// </summary>
    public static string MemoryOthers(GameSession s)
    {
        if (s?.Dips == null) return null;
        var tails = new List<string> { " Больше всего занимали: " };
        try
        {
            string t = L.F("Свободной памяти оставалось {0:0.0} ГБ. Больше всего занимали: {1}.", 0.0, "\u0001");
            int k = t.IndexOf('\u0001'), dot = k > 0 ? t.LastIndexOf(". ", k, StringComparison.Ordinal) : -1;
            if (dot >= 0) tails.Add(t[(dot + 1)..k]);
        }
        catch { }
        foreach (var d in s.Dips.Where(d => d?.Cause == "ram" && !string.IsNullOrEmpty(d.Detail)))
            foreach (var tail in tails.Distinct())
            {
                int i = d.Detail.IndexOf(tail, StringComparison.Ordinal);
                if (i >= 0) return d.Detail[(i + tail.Length)..].TrimEnd('.', ' ');
            }
        return null;
    }

    /// <summary>Номера пауз сервера, которые пришлись на саму игру, а не на меню, загрузку или свёрнутое окно.</summary>
    public static List<int> GapsInGame(List<SessionSample> samples, List<DateTime> gaps)
    {
        var idle = Idle(samples);
        var times = samples.Select(x => x.At).ToList();
        bool focusKnown = samples.Count(x => x.Unfocused) < 0.8 * samples.Count;
        return Enumerable.Range(0, gaps.Count).Where(i => Nearest(times, gaps[i]) is var k && k >= 0 && !idle[k] && !(focusKnown && samples[k].Unfocused)).ToList();
    }

    /// <summary>Потери: от 2 % до ближайшего узла в сетевой игре. Сервер игры отвечает на пинг без потерь — значит, терялся только сам
    /// пинг до узла (его часто отбрасывают нарочно), и игре это не мешало.</summary>
    public static bool LossTrouble(GameSession s) =>
        !string.IsNullOrEmpty(s?.Server) && s.LossPct >= 2 && (s.ServerPingBlocked || !(s.ServerLossPct < 1));

    public static bool JitterTrouble(GameSession s) =>
        !string.IsNullOrEmpty(s?.Server) && s.JitterMs >= 20 && (s.ServerPingBlocked || !(s.ServerJitterMs < 15));

    /// <summary>
    /// Похоже на генерацию кадров, которую запись не распознала: «рывком» оказался бы чуть ли не каждый шестой кадр. Кадры приходят
    /// пачками, хотя на экран выводятся ровно, — худший 1 % и плавность по такой записи неверны (1.5.0 так считала любую генерацию).
    /// </summary>
    public static bool LooksGenerated(double? stutterPerMin, double? avgFps) =>
        stutterPerMin > 0 && avgFps >= 50 && stutterPerMin.Value / 60 >= 0.15 * avgFps.Value;

    /// <summary>Версия правил, по которым собраны просадки, рывки и узкое место (2 — с 1.6).</summary>
    public const int RulesVersion = 2;
    /// <summary>Сессии, записанные с 1.6: FPS без меню и загрузок, лимит FPS найден по замерам (Rules у них не меньше этого).</summary>
    public const int RecordedRules = 3;

    /// <summary>FPS и плавность двух сессий посчитаны одинаково: обе с генерацией кадров или без неё, обе с вычетом меню или без него.</summary>
    public static bool Comparable(GameSession a, GameSession b) =>
        a != null && b != null && (a.GenFactor >= 1.6) == (b.GenFactor >= 1.6) && (a.Rules >= RecordedRules) == (b.Rules >= RecordedRules);

    /// <summary>
    /// Лимит FPS сессии. У записанных с 1.6 — найденный по замерам; у старых — по графику, но только если точка на нём не длиннее 5 с:
    /// усреднение за полминуты выравнивает любой FPS и «находит» лимит, которого не было.
    /// </summary>
    public static double CapOf(GameSession s)
    {
        if (s.FpsCap is double c) return c;
        if (s.Rules >= RecordedRules || s.FpsSeries is not { Length: >= 40 } f) return double.NaN;
        return (s.End - s.Start).TotalSeconds / f.Length <= 5 ? FpsCap(f) : double.NaN;
    }

    /// <summary>Сколько памяти оставалось — из самого текста просадки (другого места в старых записях нет). NaN — не сказано.</summary>
    private static double FreeGbIn(string detail)
    {
        var m = System.Text.RegularExpressions.Regex.Match(detail ?? "", @"(\d+)[.,](\d+)\s*(ГБ|GB)");
        return m.Success ? double.Parse(m.Groups[1].Value + "." + m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
    }

    /// <summary>
    /// Старые записи: «нехватка памяти», которую 1.5.0 вывела из чтения с диска (в том числе при выключенном файле подкачки), становится
    /// «диском», а из настоящей убираются слова о файле подкачки.
    /// </summary>
    private static void ReconsiderMemory(GameSession s)
    {
        bool file = s.Pagefile ?? HasPagefile();
        double enough = file ? TightRamGb(TotalRamGb()) : LowRamGb;
        foreach (var d in s.Dips ?? new List<FpsDip>())
        {
            if (d.Cause != "ram") continue;
            double free = FreeGbIn(d.Detail);
            if (double.IsNaN(free)) free = s.MinRamGb;
            if (free >= enough)
            {
                d.Cause = "disk";
                d.Detail = L.F("С диска читалось много данных — похоже на подгрузку карты или текстур. Памяти при этом хватало: свободно было {0:0.0} ГБ.", free);
            }
            else if (d.Detail != null && (d.Detail.Contains("файла подкачки") || d.Detail.Contains("page file")))
                d.Detail = L.F("Свободной памяти оставалось {0:0.0} ГБ, и Windows читала данные с диска.", free);
        }
        var mem = s.StutterKinds?.FirstOrDefault(g => g.Kind == "memory");
        if (mem != null && mem.Value >= enough)
        {
            var disk = s.StutterKinds.FirstOrDefault(g => g.Kind == "disk");
            if (disk != null) { disk.Count += mem.Count; s.StutterKinds.Remove(mem); }
            else { mem.Kind = "disk"; mem.Value = 0; }
        }
    }

    /// <summary>
    /// Пересмотреть выводы сессии, записанной по прежним правилам (до 1.6): просадки, которых не видно, «ограничивает процессор» при
    /// лимите FPS, рывки короче 20 мс, испорченные генерацией кадров плавность и худший 1 %. Повторный вызов ничего не меняет.
    /// </summary>
    public static bool Reconsider(GameSession s)
    {
        if (s == null || s.Rules >= RulesVersion) return false;
        s.Rules = RulesVersion;                      // сразу: если дальше что-то не так, второй раз числа не пересчитываются
        s.Dips?.RemoveAll(d => d == null);
        s.StutterKinds?.RemoveAll(k => k == null);
        s.Frames?.Jolts?.RemoveAll(j => j == null);
        s.Dips?.RemoveAll(d => !Noticeable(d));
        ReconsiderMemory(s);
        if (RoughLow(s.AvgFps, s.Low1Fps)) s.LowInMenus = LowOnlyInMenus(s);
        // Старые пояснения утверждали больше, чем видно по датчикам («дым, взрывы, много игроков»).
        foreach (var d in s.Dips ?? new List<FpsDip>())
            d.Detail = d.Cause switch
            {
                "gpu" => L.T("Видеокарта была занята полностью — похоже на тяжёлую сцену."),
                "net" => L.T("В этот момент от сервера игры не приходили данные."),
                "unknown" => L.T("Причину по датчикам не видно: ничего необычного они в эти секунды не показали."),
                "disk" when d.Detail?.StartsWith("Игра подгружала данные") == true => FreeGbIn(d.Detail) is var free && !double.IsNaN(free)
                    ? L.F("С диска читалось много данных — похоже на подгрузку карты или текстур. Памяти при этом хватало: свободно было {0:0.0} ГБ.", free)
                    : L.T("С диска читалось много данных — похоже на подгрузку карты или текстур."),
                _ => d.Detail,
            };
        if (s.BoundCpuPct > 0)
        {
            double cap = CapOf(s);
            if (!double.IsNaN(cap))
            {
                var known = s.FpsSeries.Where(x => !double.IsNaN(x) && x > 0).ToList();
                double move = s.BoundCpuPct.Value * known.Count(x => Math.Abs(x - cap) <= 0.03 * cap) / known.Count;
                s.BoundCpuPct -= move; s.BoundOtherPct = (s.BoundOtherPct ?? 0) + move;
            }
        }
        if (s.Smoothness != null && s.Frames != null)
        {
            if (LooksGenerated(s.StutterPerMin, s.AvgFps)) { s.Smoothness = null; s.Stutters = null; s.StutterKinds = null; s.Low1Fps = s.Low01Fps = null; }
            else
            {
                // Рывки короче 20 мс больше не считаются. В записи хранятся 300 самых долгих — по ним и видна их доля.
                int kept = s.Frames.Jolts?.Count(j => j.Ms >= FpsCapture.MinStutterMs) ?? 0, all = s.Frames.Jolts?.Count ?? 0;
                if (all > 0 && kept < all && s.Stutters > 0)
                {
                    double k = all >= s.Stutters ? (double)kept / all : (double)kept / s.Stutters.Value;
                    s.Stutters = (int)Math.Round(s.Stutters.Value * k);
                    if (s.StutterPerMin != null) s.StutterPerMin = Math.Round(s.StutterPerMin.Value * k, 2);
                    s.Frames.Jolts.RemoveAll(j => j.Ms < FpsCapture.MinStutterMs);
                    if (s.StutterKinds != null)
                    {
                        foreach (var g in s.StutterKinds) g.Count = (int)Math.Round(g.Count * k);
                        s.StutterKinds.RemoveAll(g => g.Count <= 0);
                    }
                }
                s.Smoothness = SmoothnessScore(s.StutterPerMin ?? 0, s.Frames.MedianMs > 0 ? s.Frames.P99Ms / s.Frames.MedianMs : 1, s.Frames.P99Ms);
            }
        }
        if (s.StutterKinds != null) s.StutterKinds = s.StutterKinds.OrderByDescending(g => g.Kind == "other" ? -1 : g.Count).ToList();
        return true;
    }

    /// <summary>С какой температуры предел температуры — это нагрев: у ноутбука — от 89 °C (расчётные — 87), у настольного ПК — от 85 °C.</summary>
    public static double TempLimitHotC(bool laptop) => laptop ? 89 : HotGpuC;

    /// <summary>
    /// Ниже этой температуры чипа предел «занижен» быть не может: и ноутбуки, и программы разгона задают его от 60 °C и выше. Драйвер
    /// включает тот же сигнал и по другим причинам (видеопамять, смена частот) — их датчиков у программы нет, поэтому причина не называется.
    /// </summary>
    public const double MinTempLimitC = 60;

    /// <summary>
    /// Видеокарта упёрлась в предел температуры: от 80 °C — это нагрев; ниже — предел, заданный ноутбуком (тихий режим) или
    /// программой разгона, а не перегрев, и советовать «почистить радиатор» нельзя.
    /// </summary>
    public static (string Cause, string Detail) GpuTempLimit(double tempC, bool laptop)
    {
        if (double.IsNaN(tempC) || tempC <= 0 || tempC >= TempLimitHotC(laptop))
            return ("gpu-heat", double.IsNaN(tempC) || tempC <= 0 ? L.T("Видеокарта сбросила частоту из-за нагрева.")
                                                                  : L.F("Видеокарта сбросила частоту из-за нагрева ({0:0} °C).", tempC));
        return ("gpu-temp-limit", laptop
            ? L.F("Видеокарта дошла до предела температуры, который задаёт ноутбук ({0:0} °C), и снизила частоту. Это не перегрев: в тихом и сбалансированном режиме ноутбук держит видеокарту холоднее ценой частоты.", tempC)
            : L.F("Видеокарта дошла до своего предела температуры ({0:0} °C) и снизила частоту. Это не перегрев: похоже, предел температуры занижен — например, в MSI Afterburner или фирменной программе видеокарты.", tempC));
    }

    /// <summary>Аварийное снижение частоты по сигналу питания (hw slowdown / power brake) — не нагрев.</summary>
    public static string PowerBrakeText(bool laptop) => laptop
        ? L.T("Видеокарта резко снизила частоту по сигналу питания: возможно, ноутбуку не хватило мощности (игра от батареи или не родной адаптер).")
        : L.T("Видеокарта резко снизила частоту по сигналу от блока питания или платы.");

    /// <summary>
    /// Исправить выводы в сессиях, записанных версиями до 1.5.1: просадки «память» при достатке свободной памяти (это была подгрузка
    /// с диска) и «нагрев видеокарты» при температуре ниже 80 °C или по сигналу питания. Возвращает true, если что-то поменялось.
    /// </summary>
    public static bool RepairOld(GameSession s)
    {
        if (s?.Dips == null || s.Dips.Count == 0) return false;
        // Сессия записана уже по исправленным правилам (у неё есть PagingSamples) — её выводы не трогаем: например, настоящий нагрев
        // в просадке при видеокарте ниже 50 % (такие замеры не входят в GpuThermalLimitPct) не должен стать «питанием».
        if (s.PagingSamples != null) return false;
        bool changed = false;
        bool laptop = LaptopCheck.Applies;
        bool ramWasFine = s.MinRamGb >= TightRamGb(TotalRamGb());
        double t = s.GpuThermalTempC ?? s.MaxTemp;
        bool onlyBrake = (s.GpuHardLimitPct ?? 0) > 0 && (s.GpuThermalLimitPct ?? 0) <= 0;
        foreach (var d in s.Dips)
        {
            if (d.Cause == "ram" && ramWasFine)
            {
                d.Cause = "disk";
                d.Detail = L.F("Игра подгружала данные с диска (карту, текстуры). Памяти при этом хватало: свободно было не меньше {0:0.0} ГБ.", s.MinRamGb);
                changed = true;
            }
            else if (d.Cause == "gpu-heat" && onlyBrake)
            {
                d.Cause = "gpu-power";
                d.Detail = PowerBrakeText(laptop);
                changed = true;
            }
            else if (d.Cause == "gpu-heat" && t > 0 && t < TempLimitHotC(laptop))
            {
                (d.Cause, d.Detail) = GpuTempLimit(t, laptop);
                changed = true;
            }
        }
        return changed;
    }

    public static string CauseTitle(string cause) => cause switch
    {
        "ram" => L.T("память"),
        "gpu-heat" => L.T("нагрев видеокарты"),
        "gpu-temp-limit" => L.T("предел температуры видеокарты"),
        "gpu-power" => L.T("питание видеокарты"),
        "disk" => L.T("диск"),
        "cpu" => L.T("процессор"),
        "gpu" => L.T("видеокарта"),
        "net" => L.T("сеть"),
        "game" => L.T("процессор или сама игра"),
        _ => L.T("не видна"),
    };

    // ------------------------------------------------------------------ время кадров и плавность (с версии 1.5)
    /// <summary>
    /// Плавность 0–100: от 100 отнимается 4 за каждый рывок в минуту (не больше 60) и до 40 за неровность — во сколько раз
    /// худший 1 % кадров дольше обычного кадра (до 1,5 раза — ничего, 2,5 раза и больше — все 40). Неровность, которой не видно,
    /// не считается: худший 1 % быстрее 11 мс (выше 90 FPS) — ничего, от 18 мс (ниже 55 FPS) — полностью.
    /// </summary>
    public static double SmoothnessScore(double stuttersPerMin, double worstToNormal, double worstMs, double longPerMin = 0, double freezesPerMin = 0)
    {
        // Замирание на полсекунды и дольше — 20, рывок от 150 мс — 10, остальные — 4 за каждый в минуту.
        double a = Math.Min(60, 4 * Math.Max(0, stuttersPerMin) + 6 * Math.Max(0, longPerMin) + 16 * Math.Max(0, freezesPerMin));
        double b = 40 * Math.Clamp((worstToNormal - 1.5) / 1.0, 0, 1) * Math.Clamp((worstMs - 11) / 7, 0, 1);
        return Math.Round(Math.Clamp(100 - a - b, 0, 100));
    }

    /// <summary>Как считается плавность — одной фразой для отчёта.</summary>
    public static string SmoothnessRule() =>
        L.T("Как считается: от 100 отнимается 4 за каждый рывок в минуту (от 150 мс — 10, от полусекунды — 20; всего не больше 60) и до 40 за неровность — если худший 1 % кадров идёт в 1,5–2,5 раза дольше обычного кадра и при этом ниже 90 FPS. Рывок — кадр вдвое дольше обычного и не короче 20 мс.");

    /// <summary>
    /// Время кадров в отчёт: сжатый ряд для графика (одинаковые отрезки по часам от начала до конца сессии), самые заметные рывки,
    /// плавность, вид рывков. Ряд FPS пересчитывается по тем же отрезкам — графики кадров, времени кадра и отметки совпадают по времени.
    /// </summary>
    public static void ApplyFrames(GameSession s, FpsResult r, List<SessionSample> samples)
    {
        if (r == null || r.PerSecond == null || r.PerSecond.Count < 10) return;
        double total = Math.Max(1, (s.End - s.Start).TotalSeconds);
        int buckets = (int)Math.Clamp(Math.Ceiling(total), 2, 600);
        double step = total / buckets;
        var med = new double[buckets];
        var worst = new double[buckets];
        var fpsFrames = new double[buckets];
        var fpsSecs = new double[buckets];
        var medSum = new double[buckets];
        var medN = new int[buckets];
        for (int i = 0; i < buckets; i++) { worst[i] = double.NaN; }
        foreach (var sec in r.PerSecond)
        {
            double off = (sec.At - s.Start).TotalSeconds;
            if (off < -2 || off > total + 2) continue;
            int b = Math.Clamp((int)(off / step), 0, buckets - 1);
            medSum[b] += sec.P50; medN[b]++;
            worst[b] = double.IsNaN(worst[b]) ? sec.P99 : Math.Max(worst[b], sec.P99);
            fpsFrames[b] += sec.Frames; fpsSecs[b] += 1;
        }
        for (int i = 0; i < buckets; i++) med[i] = medN[i] > 0 ? Math.Round(medSum[i] / medN[i], 2) : double.NaN;
        for (int i = 0; i < buckets; i++) if (!double.IsNaN(worst[i])) worst[i] = Math.Round(worst[i], 1);

        // Меню, загрузки и свёрнутая игра — вон из FPS, худшего 1 %, рывков и плавности (если самой игры набралось хотя бы на минуту).
        double playMin = r.PerSecond.Count / 60.0, median = r.MedianMs, p99 = r.P99Ms;
        long stutters = r.Stutters;
        var spikes = r.Spikes;
        var idle = Idle(samples);
        var times = samples.Select(x => x.At).ToList();
        bool focus = r.PerSecond.Count(x => x.Away) < 0.5 * r.PerSecond.Count;
        double gpuTop = samples.Where(x => !double.IsNaN(x.Gpu)).Select(x => x.Gpu).OrderBy(x => x).ElementAtOrDefault((int)(0.75 * samples.Count));
        bool InMenu(DateTime t) { int k = Nearest(times, t); return k >= 0 && idle[k] && Math.Abs((times[k] - t).TotalSeconds) < 5; }
        // Остановка дольше секунды, пока игра читала файлы, а видеокарта стояла, — загрузка уровня.
        bool LevelLoad(FrameSpike x)
        {
            if (x.Ms < 1000) return false;
            int k = Nearest(times, x.At);
            for (int i = Math.Max(0, k - 1); k >= 0 && i <= Math.Min(samples.Count - 1, k + 1); i++)
                if (samples[i].GameIoMBs >= 15 && samples[i].Gpu <= 0.5 * gpuTop) return true;
            return false;
        }
        bool Counts(FrameSpike x) => !(focus && x.Soft) && !InMenu(x.At) && !LevelLoad(x);
        var play = r.PerSecond.Where(x => !(focus && x.Away) && !InMenu(x.At)).ToList();
        spikes = r.Spikes.Where(Counts).ToList();
        if (play.Count >= 60 && r.Summarize(play, !focus) is { } sum)
        {
            r.Play = play;
            r.PlaySpikes = spikes;
            r.PlaySoft = !focus;
            s.AvgFps = sum.Avg; s.Low1Fps = sum.Low1; s.Low01Fps = sum.Low01;
            bool gen = sum.GenFactor >= 1.6;
            s.GenFactor = gen ? sum.GenFactor : null; s.AppFps = gen ? sum.Avg / sum.GenFactor : null;
            median = sum.MedianMs; p99 = sum.P99Ms;
            s.IdleMinutes = Math.Round((r.PerSecond.Count - play.Count) / 60.0, 1);
            playMin = sum.Minutes;
        }
        // Рывки — поштучно; сверх запомненных (записей на много часов) — по счётчикам секунд.
        stutters = r.Spikes.Count < FpsCapture.MaxSpikes ? spikes.Count : play.Sum(x => (long)x.Stutters + (focus ? 0 : x.Soft));
        s.LongStutters = spikes.Count(x => x.Ms >= 150 && x.Ms < 500);
        s.Freezes = spikes.Count(x => x.Ms >= 500);
        var jolts = spikes.OrderByDescending(x => x.Ms).Take(300)
                     .Select(x => new FrameJolt { T = Math.Round((x.At - s.Start).TotalSeconds, 1), Ms = Math.Round(x.Ms, 1) })
                     .OrderBy(x => x.T).ToList();
        s.Frames = new FrameTimeline
        {
            BucketSec = Math.Round(step, 3), Median = med, Worst = worst, Jolts = jolts,
            MedianMs = Math.Round(median, 2), P99Ms = Math.Round(p99, 2), PlayMinutes = Math.Round(playMin, 1),
        };
        // Ряд FPS по часам: 240 отрезков, где кадров не было (свёрнута, загрузка) — пропуск, а не ноль.
        int fb = Math.Min(240, buckets);
        var fps = new double[fb];
        for (int i = 0; i < fb; i++)
        {
            int from = i * buckets / fb, to = Math.Max(from + 1, (i + 1) * buckets / fb);
            double f = 0, sc = 0;
            for (int k = from; k < to; k++) { f += fpsFrames[k]; sc += fpsSecs[k]; }
            fps[i] = sc > 0 ? Math.Round(f / sc, 1) : double.NaN;
        }
        s.FpsSeries = fps;

        s.Stutters = (int)Math.Min(int.MaxValue, stutters);
        s.StutterPerMin = playMin > 0 ? Math.Round(stutters / playMin, 2) : null;
        double ratio = median > 0 ? p99 / median : 1;
        if (LooksGenerated(s.StutterPerMin, s.AvgFps ?? r.Avg))
        {
            // Генерация кадров без меток: по промежуткам между кадрами плавность не посчитать — лучше промолчать, чем соврать.
            s.Low1Fps = s.Low01Fps = null; s.Stutters = null;
            s.Rules = RecordedRules;
            return;
        }
        s.Smoothness = SmoothnessScore(s.StutterPerMin ?? 0, ratio, p99, playMin > 0 ? s.LongStutters / playMin : 0, playMin > 0 ? s.Freezes / playMin : 0);
        s.StutterKinds = StutterKinds(new FpsResult { Spikes = spikes, PerSecond = r.PerSecond }, samples, s.VramTotalGb);
        s.Heads = SessionTrim.Heads(s, r, samples);
    }

    /// <summary>
    /// Вид рывков: каждый рывок сверяется с ближайшим замером датчиков. Память и видеопамять — по их нехватке, диск — по чтению самой
    /// игры или занятости диска, процессор — по загрузке ядра или фоновой программе. Остальные рывки первых 5 минут — сборка шейдеров,
    /// если в начале их заметно больше, чем потом (иначе — «не видно»).
    /// </summary>
    public static List<StutterGroup> StutterKinds(FpsResult r, List<SessionSample> samples, double vramTotalGb)
    {
        if (r.Spikes == null || r.Spikes.Count == 0) return new List<StutterGroup>();
        var times = samples.Select(x => x.At).ToList();
        DateTime first = r.PerSecond.Count > 0 ? r.PerSecond[0].At : r.Spikes[0].At;
        DateTime last = r.PerSecond.Count > 0 ? r.PerSecond[^1].At : r.Spikes[^1].At;
        double early = 300, spanSec = Math.Max(1, (last - first).TotalSeconds);
        var count = new Dictionary<string, int>();
        double diskPeak = 0, corePeak = 0, ramMin = double.MaxValue, vramMax = 0;
        int earlyOther = 0, lateOther = 0;
        // Признак считается причиной, только если с рывками он совпадает заметно чаще, чем встречается в игре вообще: игра, которая
        // каждую третью секунду читает файлы, «совпадёт» с третью любых рывков и без всякой связи.
        double Share(Func<SessionSample, bool> f) => samples.Count >= 40 ? (double)samples.Count(f) / samples.Count : 0;
        double BgCpu(SessionSample x) => x.Top == null ? 0 : x.Top.Where(p => !SessionCulprits.PartOfSystem(p.Name)).Select(p => (double)p.Cpu).DefaultIfEmpty(0).Max();
        bool Disk(SessionSample x) => x.GameIoMBs >= 15 || x.DiskBusy >= 80;
        bool Cpu(SessionSample x) => x.MaxCore >= 95 || x.Cpu >= 90 || BgCpu(x) >= 15;
        bool Vram(SessionSample x) => vramTotalGb > 0 && x.VramGb >= 0.97 * vramTotalGb;
        // Замер, накрывающий рывок: показания за полторы секунды, которые он закрывает. Сразу после рывка — следующий.
        SessionSample? At(DateTime t)
        {
            int k = times.BinarySearch(t);
            if (k < 0) k = ~k;
            if (k >= samples.Count) k = samples.Count - 1;
            return k >= 0 && Math.Abs((times[k] - t).TotalSeconds) <= 2.5 ? samples[k] : null;
        }
        bool Real(Func<SessionSample, bool> f)
        {
            double usual = Share(f), hit = (double)r.Spikes.Count(sp => At(sp.At) is { } x && f(x)) / r.Spikes.Count;
            return usual <= 0.5 && hit >= 2 * usual;
        }
        bool disks = Real(Disk), cpus = Real(Cpu), vrams = Real(Vram);

        foreach (var sp in r.Spikes)
        {
            string kind = "other";
            if (At(sp.At) is { } x)
            {
                if (MemoryShort(x.RamAvail > 0 ? x.RamAvail : double.NaN, x.PagesIn, TotalRamGb())) { kind = "memory"; ramMin = Math.Min(ramMin, x.RamAvail); }
                else if (disks && Disk(x)) { kind = "disk"; if (!double.IsNaN(x.GameIoMBs)) diskPeak = Math.Max(diskPeak, x.GameIoMBs); }
                else if (cpus && Cpu(x)) { kind = "cpu"; foreach (double v in new[] { x.MaxCore, x.Cpu, BgCpu(x) }) if (!double.IsNaN(v)) corePeak = Math.Max(corePeak, v); }
                else if (vrams && Vram(x)) { kind = "vram"; vramMax = Math.Max(vramMax, x.VramGb); }
            }
            if (kind == "other")
            {
                if ((sp.At - first).TotalSeconds <= early) { kind = "early"; earlyOther++; } else lateOther++;
            }
            count[kind] = count.GetValueOrDefault(kind) + 1;
        }

        // Сборка шейдеров: рывки «без причины» сосредоточены в первых минутах — частота там хотя бы вдвое выше, чем потом.
        if (count.TryGetValue("early", out int e))
        {
            double earlyMin = Math.Min(early, spanSec) / 60, lateMin = Math.Max(0.5, (spanSec - early) / 60);
            bool shader = e >= 3 && (spanSec <= early * 1.2 ? false : e / earlyMin >= 2 * (lateOther / lateMin));
            count.Remove("early");
            if (shader) count["shader"] = e;
            else count["other"] = count.GetValueOrDefault("other") + e;
        }
        int total = r.Spikes.Count;
        return count.Where(x => x.Value > 0)
            .Select(x => new StutterGroup
            {
                Kind = x.Key, Count = x.Value,
                Value = x.Key switch
                {
                    "shader" => Math.Round(100.0 * x.Value / Math.Max(1, earlyOther + lateOther), 0),
                    "disk" => Math.Round(diskPeak, 0),
                    "cpu" => Math.Round(corePeak, 0),
                    "memory" => ramMin == double.MaxValue ? 0 : Math.Round(ramMin, 1),
                    "vram" => Math.Round(vramMax, 1),
                    _ => 0,
                },
            })
            .OrderByDescending(g => g.Kind == "other" ? -1 : g.Count).ToList();
    }

    private static int Nearest(List<DateTime> times, DateTime t)
    {
        if (times.Count == 0) return -1;
        int i = times.BinarySearch(t);
        if (i >= 0) return i;
        i = ~i;
        if (i == 0) return 0;
        if (i >= times.Count) return times.Count - 1;
        return (t - times[i - 1]) <= (times[i] - t) ? i - 1 : i;
    }

    public static string StutterTitle(string kind) => kind switch
    {
        "shader" => L.T("сборка шейдеров"),
        "disk" => L.T("подгрузка с диска"),
        "cpu" => L.T("скачки нагрузки процессора"),
        "memory" => L.T("нехватка памяти"),
        "vram" => L.T("нехватка видеопамяти"),
        _ => L.T("причина не видна"),
    };

    /// <summary>Что было видно и что сделать — по виду рывков.</summary>
    public static string StutterAdvice(StutterGroup g) => g.Kind switch
    {
        "shader" => L.F("Рывки сосредоточены в первых минутах ({0:0} % от «беспричинных») — похоже, игра собирала шейдеры под вашу видеокарту. Обычно это проходит само к следующему заходу. Не очищайте кэш шейдеров без нужды; если в настройках игры есть предварительная сборка шейдеров — дождитесь её окончания перед игрой.", g.Value),
        // Значение 0 — рывки совпали только с полной занятостью диска, чтение самой игры не измерено: без «до 0 МБ/с».
        "disk" when g.Value < 1 => L.T("В эти моменты диск был сильно занят: данные читала игра или другая программа. Если игра стоит на жёстком диске (HDD), перенесите её на SSD; закройте программы, которые пишут на диск во время игры (облако, торренты)."),
        "disk" => L.F("В эти моменты игра читала файлы (до {0:0} МБ/с) или диск был сильно занят — похоже на подгрузку данных. Если игра стоит на жёстком диске (HDD), перенесите её на SSD; закройте программы, которые пишут на диск во время игры (облако, торренты).", g.Value),
        "cpu" => L.F("Рывки совпали с пиками нагрузки процессора (до {0:0} %). Если они мешают, закройте фоновые программы (что работало — ниже) или снизьте настройки, которые нагружают процессор: дальность прорисовки, толпы, физику.", g.Value),
        "memory" => L.F("Свободной памяти оставалось {0:0.0} ГБ. Перед игрой закройте браузер и тяжёлые программы.", g.Value),
        "vram" => L.F("Видеопамять карты была занята почти вся ({0:0.0} ГБ) — возможно, текстурам не хватало места. Если рывки мешают, попробуйте качество текстур на ступень ниже.", g.Value),
        _ => L.T("Датчики в эти моменты ничего необычного не показали, причина не видна."),
    };

    /// <summary>«3 раза» / «3 times», «1 раз» / «once». У русского «раз» одна форма для 1 и 5 — словарь их не различит.</summary>
    public static string Times(int n) => L.En ? (n == 1 ? "once" : n + " times") : Fmt.Plural(n, "раз", "раза", "раз");

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        int n = s.Count;
        return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2;
    }
}
