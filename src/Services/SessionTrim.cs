namespace PulsePC.Services;

/// <summary>Итог сессии без первых Min минут — считается при записи, по каждому кадру.</summary>
public sealed class SessionHead
{
    public int Min { get; set; }
    public double Avg { get; set; }
    public double Low1 { get; set; }
    public double Low01 { get; set; }
    public double MedianMs { get; set; }
    public double P99Ms { get; set; }
    public double? GenFactor { get; set; }
    public double? AppFps { get; set; }
    public int Stutters { get; set; }
    public double PlayMinutes { get; set; }
    public int Long { get; set; }
    public int Freezes { get; set; }
    public List<StutterGroup> Kinds { get; set; }
    public double? BoundGpu { get; set; }
    public double? BoundCpu { get; set; }
    public double? BoundOther { get; set; }
}

/// <summary>
/// «Не учитывать начало»: заставки, загрузка и сборка шейдеров портят средний FPS и худший 1 %. Запись не режется — отчёт
/// показывает вид сессии без первых минут. У сессий с 1.6 числа точные, у старых — оценка по сжатому ряду.
/// Температура, память и сеть — всегда за всю запись.
/// </summary>
public static class SessionTrim
{
    public const int MaxMinutes = FpsCapture.MaxHeads;
    /// <summary>Меньше этого остаётся — не вычитаем: сравнивать было бы нечего.</summary>
    public const double MinLeftMinutes = 2;

    public static string Key(string game) => "session.skip." + (game ?? "").Trim().ToLowerInvariant();

    public static int Parse(string value) => int.TryParse(value, out int m) ? Math.Clamp(m, 0, MaxMinutes) : 0;

    /// <summary>Можно ли не учитывать первые minutes минут: есть кадры и остаётся что показать.</summary>
    public static bool Fits(GameSession s, int minutes) =>
        minutes > 0 && s is { AvgFps: > 0 } && (s.End - s.Start).TotalMinutes - minutes >= MinLeftMinutes;

    internal static List<SessionHead> Heads(GameSession s, FpsResult r, List<SessionSample> samples)
    {
        var list = new List<SessionHead>();
        foreach (var h in r.Heads)
        {
            if (!((s.End - s.Start).TotalMinutes - h.Minutes >= MinLeftMinutes)) break;
            DateTime cut = s.Start.AddMinutes(h.Minutes);
            var after = samples.Where(x => x.At >= cut).ToList();
            var sum = r.Summarize(r.Play?.Where(x => x.At >= cut).ToList(), r.PlaySoft);
            if (sum is { } p)
            {
                // То же, что у всей сессии: без меню, загрузок и свёрнутой игры.
                h.Avg = p.Avg; h.Low1 = p.Low1; h.Low01 = p.Low01; h.MedianMs = p.MedianMs; h.P99Ms = p.P99Ms; h.PlayMinutes = p.Minutes;
                if (r.PlaySpikes.Count < FpsCapture.MaxSpikes) h.Stutters = r.PlaySpikes.Count(x => x.At >= cut);
                h.GenFactor = p.GenFactor; h.AppAvg = p.GenFactor > 1 ? p.Avg / p.GenFactor : double.NaN;
            }
            var part = new FpsResult { Spikes = (r.PlaySpikes ?? r.Spikes).Where(x => x.At >= cut).ToList(), PerSecond = r.PerSecond.Where(x => x.At >= cut).ToList() };
            var bound = new GameSession();
            if (after.Count >= 10) SessionAnalysis.Bottleneck(bound, after);
            list.Add(new SessionHead
            {
                Min = h.Minutes, Avg = Math.Round(h.Avg, 2), Low1 = Math.Round(h.Low1, 2), Low01 = Math.Round(h.Low01, 2),
                MedianMs = Math.Round(h.MedianMs, 2), P99Ms = Math.Round(h.P99Ms, 2),
                GenFactor = h.GenFactor >= 1.6 && h.AppAvg > 0 ? h.GenFactor : null, AppFps = h.GenFactor >= 1.6 && h.AppAvg > 0 ? Math.Round(h.AppAvg, 2) : null,
                Stutters = (int)Math.Min(int.MaxValue, h.Stutters), PlayMinutes = Math.Round(h.PlayMinutes, 1),
                Long = part.Spikes.Count(x => x.Ms >= 150 && x.Ms < 500), Freezes = part.Spikes.Count(x => x.Ms >= 500),
                Kinds = SessionAnalysis.StutterKinds(part, samples, s.VramTotalGb),
                BoundGpu = bound.BoundGpuPct, BoundCpu = bound.BoundCpuPct, BoundOther = bound.BoundOtherPct,
            });
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>Вид сессии без первых минут (или она сама, если вычитать нечего).</summary>
    public static GameSession View(GameSession s, int minutes)
    {
        if (!Fits(s, minutes)) return s;
        DateTime cut = s.Start.AddMinutes(minutes);
        var v = s.Copy();
        v.TrimOf = s; v.TrimMinutes = minutes;
        double longPer = 0, freezePer = 0;
        v.IdleMinutes = null;
        double ratio = 1, worstMs = s.Frames?.P99Ms ?? 0;
        if (s.Heads?.FirstOrDefault(h => h.Min == minutes) is { } head)
        {
            v.AvgFps = head.Avg; v.Low1Fps = head.Low1; v.Low01Fps = head.Low01;
            v.GenFactor = head.GenFactor; v.AppFps = head.AppFps;
            v.Stutters = head.Stutters; v.StutterKinds = head.Kinds; v.LongStutters = head.Long; v.Freezes = head.Freezes;
            if (head.PlayMinutes > 0) { longPer = head.Long / head.PlayMinutes; freezePer = head.Freezes / head.PlayMinutes; }
            if (head.BoundGpu != null) { v.BoundGpuPct = head.BoundGpu; v.BoundCpuPct = head.BoundCpu; v.BoundOtherPct = head.BoundOther; }
            v.StutterPerMin = head.PlayMinutes > 0 ? Math.Round(head.Stutters / head.PlayMinutes, 2) : null;
            ratio = head.MedianMs > 0 ? head.P99Ms / head.MedianMs : 1; worstMs = head.P99Ms;
            if (s.Frames != null) v.Frames = Timeline(s.Frames, head.MedianMs, head.P99Ms, head.PlayMinutes);
        }
        else
        {
            v.TrimEstimate = true;
            double total = Math.Max(1, (s.End - s.Start).TotalSeconds), from = minutes * 60 / total;
            double k = Mean(s.FpsSeries, from) / Mean(s.FpsSeries, 0);
            if (double.IsNaN(k) || k <= 0) return s;
            v.AvgFps = s.AvgFps * k;
            if (s.AppFps != null) v.AppFps = s.AppFps * k;
            var f = s.Frames;
            if (f?.Worst?.Length >= 2)
            {
                // Худший 1 % всей сессии известен: в какой доле секунд худшие кадры были не лучше него? Та же доля худших секунд
                // после начала и даёт худший 1 % без начала.
                double known = s.Low1Fps > 0 ? 1000 / s.Low1Fps.Value : f.P99Ms;
                var allSec = f.Worst.Where(x => !double.IsNaN(x)).ToList();
                double share = allSec.Count == 0 ? 0.2 : Math.Clamp((double)allSec.Count(x => x >= known) / allSec.Count, 0.01, 0.6);
                double q = known / Quantile(f.Worst, from, 1 - share);
                if (q < 1) q = 1;
                double med = Quantile(f.Median, from, 0.5);
                if (!double.IsNaN(q) && q > 0 && s.Low1Fps > 0)
                {
                    v.Low1Fps = Math.Min(s.Low1Fps * q ?? double.MaxValue, v.AvgFps ?? double.MaxValue);
                    v.Low01Fps = s.Low01Fps * q is double l ? Math.Min(l, v.Low1Fps ?? l) : null;
                }
                int kept = f.Worst.Skip((int)(from * f.Worst.Length)).Count(x => !double.IsNaN(x)), all = Math.Max(1, f.Worst.Count(x => !double.IsNaN(x)));
                double play = f.PlayMinutes * kept / all;
                double early = f.Jolts.Count == 0 ? 0 : (double)f.Jolts.Count(j => j.T < minutes * 60) / f.Jolts.Count;
                v.Stutters = s.Stutters == null ? null : (int)Math.Round(s.Stutters.Value * (1 - early));
                v.StutterPerMin = v.Stutters == null ? s.StutterPerMin : play > 0 ? Math.Round(v.Stutters.Value / play, 2) : null;
                v.LongStutters = (int)Math.Round(s.LongStutters * (1 - early)); v.Freezes = (int)Math.Round(s.Freezes * (1 - early));
                if (play > 0) { longPer = v.LongStutters / play; freezePer = v.Freezes / play; }
                double p99 = v.Low1Fps > 0 ? 1000 / v.Low1Fps.Value : f.P99Ms;
                if (double.IsNaN(med) || med <= 0) med = f.MedianMs;
                ratio = med > 0 ? p99 / med : 1; worstMs = p99;
                v.Frames = Timeline(f, med, p99, play);
            }
            else { v.Low1Fps = v.Low01Fps = null; }
            v.StutterKinds = s.StutterKinds?.Where(x => x.Kind != "shader").ToList();
        }
        if (s.Smoothness != null) v.Smoothness = SessionAnalysis.SmoothnessScore(v.StutterPerMin ?? 0, ratio, worstMs, longPer, freezePer);
        v.Dips = s.Dips?.Where(d => d.At >= cut).ToList();
        v.Notes = SessionRecorder.BuildNotes(v);
        return v;
    }

    private static FrameTimeline Timeline(FrameTimeline f, double median, double p99, double play) => new()
    {
        BucketSec = f.BucketSec, Median = f.Median, Worst = f.Worst, Jolts = f.Jolts, MedianMs = median, P99Ms = p99, PlayMinutes = play,
    };

    private static double Mean(double[] v, double from)
    {
        if (v == null || v.Length == 0) return double.NaN;
        var x = v.Skip((int)Math.Round(from * v.Length)).Where(d => !double.IsNaN(d)).ToList();
        return x.Count == 0 ? double.NaN : x.Average();
    }

    /// <summary>Значение, ниже которого доля at отрезков после начала.</summary>
    private static double Quantile(double[] v, double from, double at)
    {
        if (v == null || v.Length == 0) return double.NaN;
        var x = v.Skip((int)Math.Round(from * v.Length)).Where(d => !double.IsNaN(d)).OrderBy(d => d).ToList();
        return x.Count == 0 ? double.NaN : x[Math.Clamp((int)(x.Count * at), 0, x.Count - 1)];
    }

    // ------------------------------------------------------------------ самопроверка
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        var t0 = new DateTime(2026, 11, 25, 12, 0, 0);

        // Запись: 5 минут по 50 FPS с рывком каждую секунду (20 мс и 120 мс), потом 15 минут ровно 100 FPS.
        var cap = new FpsCapture { Clock = () => t0, Origin = t0 };
        cap.Feed("Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents");
        double t = 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        int frame = 0;
        while (t < 1200)
        {
            double ms = t < 300 ? (frame % 50 == 49 ? 120 : 20) : 10;
            t += ms / 1000;
            frame++;
            cap.Feed(string.Create(inv, $"game.exe,1,0x1,DXGI,0,0,0,{t:0.0000},0.5,{ms:0.000}"));
        }
        var r = cap.Result();
        Check("снимков по минутам — 15", r?.Heads.Count == 15);
        if (r?.Heads.Count == 15)
        {
            Check($"без 5 минут средний FPS 100 (получено {r.Heads[4].Avg:0.0}, за всю запись {r.Avg:0.0})", Math.Abs(r.Heads[4].Avg - 100) < 0.5 && r.Avg < 92);
            Check($"без 5 минут худший 1 % около 100 (получено {r.Heads[4].Low1:0.0})", r.Heads[4].Low1 > 95);
            Check("без 5 минут рывков нет, за всю запись — сотни", r.Heads[4].Stutters <= 1 && r.Stutters > 200);
            Check("без 3 минут рывки ещё есть", r.Heads[2].Stutters > 50 && r.Heads[2].Stutters < r.Stutters);
            Check("время игры без 5 минут — около 15 минут", Math.Abs(r.Heads[4].PlayMinutes - 15) < 0.2);
            var s = new GameSession { Game = "Игра", Start = t0, End = t0.AddSeconds(1200), AvgFps = r.Avg, Low1Fps = r.Low1, Low01Fps = r.Low01,
                                      Dips = new List<FpsDip> { new() { At = t0.AddMinutes(1) }, new() { At = t0.AddMinutes(10) } } };
            SessionAnalysis.ApplyFrames(s, r, new List<SessionSample>());
            Check("в сессию записаны итоги без начала", s.Heads?.Count == 15);
            var v = View(s, 5);
            Check("вид без начала: точные числа, просадки начала убраны, исходная сессия не тронута",
                !v.TrimEstimate && ReferenceEquals(v.TrimOf, s) && Math.Abs(v.AvgFps.Value - 100) < 0.5 && v.Dips.Count == 1 && s.Dips.Count == 2 && s.AvgFps < 92);
            Check("плавность без начала выше", v.Smoothness > s.Smoothness);
            Check("вид «нет» — сама сессия", ReferenceEquals(View(s, 0), s));
            Check("после вычета меньше двух минут — не вычитаем", !Fits(new GameSession { AvgFps = 60, Start = t0, End = t0.AddMinutes(6) }, 5));
            // Старая сессия — без точных итогов: оценка, но в ту же сторону.
            var old = s.Copy(); old.Heads = null;
            var e = View(old, 5);
            Check($"старая сессия: оценка среднего около 100 (получено {e.AvgFps:0.0}), помечена", e.TrimEstimate && Math.Abs(e.AvgFps.Value - 100) < 3);
            Check($"старая сессия: оценка 1 % около точной {r.Heads[4].Low1:0} и не выше среднего (было {old.Low1Fps:0.0}, стало {e.Low1Fps:0.0})", Math.Abs(e.Low1Fps.Value - r.Heads[4].Low1) < 10 && e.Low1Fps <= e.AvgFps + 0.01);
            var bare = new GameSession { AvgFps = 60, Low1Fps = 30, Start = t0, End = t0.AddMinutes(30), FpsSeries = Enumerable.Range(0, 60).Select(i => i < 10 ? 30.0 : 90).ToArray() };
            var bv = View(bare, 5);
            Check("сессия до 1.5: средний пересчитан, худший 1 % неизвестен", bv.AvgFps > 60 && bv.Low1Fps == null);
            string json = System.Text.Json.JsonSerializer.Serialize(v);
            Check("служебные поля вида в файл не пишутся", !json.Contains("TrimOf") && !json.Contains("TrimMinutes"));
        }
        Check("число минут: 5, −1, 99, мусор", Parse("5") == 5 && Parse("-1") == 0 && Parse("99") == MaxMinutes && Parse("x") == 0);
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
