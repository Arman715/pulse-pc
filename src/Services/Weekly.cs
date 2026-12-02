namespace PulsePC.Services;

public class WeekGameRow
{
    public string Game { get; set; } = "";
    public string Hours { get; set; } = "";
    public string Sessions { get; set; } = "";
    public string Fps { get; set; } = "";
    public string Change { get; set; } = "";
    public System.Windows.Media.Brush ChangeInk { get; set; }
}

public class WeekSummary
{
    public DateTime From, To;
    public double Hours, PrevHours;
    public int Sessions;
    public int Dips;
    public double MaxTemp;
    public List<WeekGameRow> Games = new();
    public List<string> Notes = new();
    /// <summary>Видеокарта в какой-то из игр была горячей заметную часть времени (не один пик).</summary>
    public bool Hot;
    public bool Empty => Sessions == 0;
}

/// <summary>Сводка за последние 7 дней и сравнение с предыдущими семью — по записанным сессиям.</summary>
public static class Weekly
{
    public static WeekSummary Build(IReadOnlyCollection<GameSession> all, DateTime now)
    {
        var to = now;
        var from = now.Date.AddDays(-6);           // сегодня и шесть дней назад
        var prevFrom = from.AddDays(-7);
        var week = all.Where(s => s.Start >= from && s.Start <= to).ToList();
        var prev = all.Where(s => s.Start >= prevFrom && s.Start < from).ToList();

        var w = new WeekSummary
        {
            From = from, To = to,
            Hours = week.Sum(s => s.Duration.TotalHours),
            PrevHours = prev.Sum(s => s.Duration.TotalHours),
            Sessions = week.Count,
            Dips = week.Sum(s => s.Dips?.Count ?? 0),
            MaxTemp = week.Count > 0 ? week.Max(s => s.MaxTemp) : 0,
        };
        if (w.Empty) return w;
        var hot = week.Where(SessionAnalysis.HotGame).ToList();
        w.Hot = hot.Count > 0;
        double hotMax = w.Hot ? hot.Max(s => s.MaxTemp) : 0;

        foreach (var g in week.GroupBy(s => GroupName(s.Game)).OrderByDescending(g => g.Sum(s => s.Duration.TotalHours)))
        {
            double? fps = WeightedFps(g), before = WeightedFps(prev.Where(s => GroupName(s.Game) == g.Key && g.All(x => (x.Rules >= SessionAnalysis.RecordedRules) == (s.Rules >= SessionAnalysis.RecordedRules))));
            string change = "";
            System.Windows.Media.Brush ink = Palette.Ink3;
            if (fps > 0 && before > 0)
            {
                double pct = 100 * (fps.Value - before.Value) / before.Value;
                change = Math.Abs(pct) < 3 ? L.T("как раньше") : (pct > 0 ? "+" : "−") + Math.Abs(pct).ToString("0", L.Culture) + (L.En ? "%" : " %");
                if (pct <= -10) ink = Palette.Warn;
            }
            w.Games.Add(new WeekGameRow
            {
                Game = g.Key,
                Hours = Hours(g.Sum(s => s.Duration.TotalHours)),
                Sessions = g.Count().ToString(),
                Fps = fps > 0 ? fps.Value.ToString("0") : "—",
                Change = change,
                ChangeInk = ink,
            });
        }

        // Выводы: только то, на что стоит обратить внимание.
        var top = w.Games[0];
        w.Notes.Add(w.Games.Count > 1
            ? L.F("Больше всего — {0}: {1}. Всего за неделю — {2}.", top.Game, top.Hours, Fmt.Plural(w.Games.Count, "игра", "игры", "игр"))
            : L.F("Больше всего — {0}: {1}.", top.Game, top.Hours));
        if (w.PrevHours > 0.5)
        {
            double d = w.Hours - w.PrevHours;
            if (Math.Abs(d) >= 1)
                w.Notes.Add(d > 0
                    ? L.F("Играли на {0} больше, чем неделей раньше (тогда — {1}).", Hours(Math.Abs(d)), Hours(w.PrevHours))
                    : L.F("Играли на {0} меньше, чем неделей раньше (тогда — {1}).", Hours(Math.Abs(d)), Hours(w.PrevHours)));
        }
        foreach (var g in week.GroupBy(s => GroupName(s.Game)))
        {
            double? fps = WeightedFps(g), before = WeightedFps(prev.Where(s => GroupName(s.Game) == g.Key && g.All(x => (x.Rules >= SessionAnalysis.RecordedRules) == (s.Rules >= SessionAnalysis.RecordedRules))));
            if (fps > 0 && before > 0 && fps < before * 0.9 && g.Sum(s => s.Duration.TotalHours) >= 0.5 && prev.Where(s => s.Game == g.Key).Sum(s => s.Duration.TotalHours) >= 0.5)
                w.Notes.Add(L.F("{0}: средний FPS был {1:0}, стал {2:0}. Так бывает от другой карты, обновления или настроек; если ничего не менялось — посмотрите разбор просадок в её сессиях.", g.Key, before, fps));
        }
        var causes = week.Where(s => s.Dips != null).SelectMany(s => s.Dips).GroupBy(d => d.Cause).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (causes != null && causes.Key != "unknown" && causes.Count() >= 3 && causes.Count() * 2 > w.Dips)
            w.Notes.Add(L.F("Вероятная причина просадок за неделю чаще всего — {0} ({1}).", SessionAnalysis.CauseTitle(causes.Key), SessionAnalysis.Times(causes.Count())));
        int lowRam = week.Count(s => s.MinRamGb > 0 && s.MinRamGb < MemoryBoost.ShortGb && SessionAnalysis.RamHurt(s));
        if (lowRam >= 2) w.Notes.Add(L.F("В {0} из {1} не хватало памяти. Перед игрой закрывайте тяжёлые программы (вкладка «Оптимизация») или добавьте памяти.", Fmt.Plural(lowRam, "сессии", "сессиях", "сессиях"), week.Count));
        // Тот же порог, что в замечаниях к сессии: у ноутбука видеокарта рассчитана на 87 °C, и 84 °C для него — не повод.
        if (w.Hot) w.Notes.Add(LaptopCheck.Applies
            ? L.F("Видеокарта нагревалась до {0:0} °C.", hotMax) + " " + LaptopCheck.CoolingTip()
            :L.F("Видеокарта нагревалась до {0:0} °C — проверьте обдув корпуса.", hotMax));
        return w;
    }

    private static double? WeightedFps(IEnumerable<GameSession> sessions)
    {
        var list = sessions.Where(s => s.AvgFps > 0).ToList();
        double secs = list.Sum(s => s.Duration.TotalSeconds);
        // С генерацией кадров — FPS самой игры: сгенерированные кадры с обычными не сравниваются.
        return secs > 0 ? list.Sum(s => (s.GenFactor >= 1.6 && s.AppFps > 0 ? s.AppFps.Value : s.AvgFps.Value) * s.Duration.TotalSeconds) / secs : null;
    }

    /// <summary>Разные сборки и версии Minecraft в сводке за неделю считаются одной игрой.</summary>
    internal static string GroupName(string game)
    {
        if (string.IsNullOrEmpty(game)) return "";
        if (game.Equals("Minecraft", StringComparison.OrdinalIgnoreCase)
            || game.StartsWith("Minecraft — ", StringComparison.OrdinalIgnoreCase)
            || game.StartsWith("Minecraft ", StringComparison.OrdinalIgnoreCase))
            return "Minecraft";
        return game;
    }

    public static string Hours(double h) => h >= 1 ? L.F("{0:0.#} ч", h) : L.F("{0:0} мин", h * 60);
}
