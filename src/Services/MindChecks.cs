namespace PulsePC.Services;

/// <summary>
/// Мера качества «разума» (план надёжности, пункт 16): на играх с просадками известной причины — как часто старый разбор
/// и «разум» называют верную причину и как часто уверенно называют неверную. «Разум» не имеет права быть хуже старого;
/// включать его на экран можно, только когда он заметно лучше (теневой режим, пункт 15).
/// </summary>
public static class MindChecks
{
    public sealed class Score
    {
        public string Truth = "";
        public int Dips, OldRight, MindRight, OldWrongSure, MindWrongSure, Shown;
    }

    /// <summary>Причина «разума» или старого разбора совпала с правдой.</summary>
    private static bool Right(string truth, string cause) => truth switch
    {
        "heat" => cause is "gpu-temp-limit" or "gpu-heat",
        "power" => cause == "gpu-power",
        "noise" => cause is "unknown" or "none",
        _ => cause == truth,
    };

    public static List<Score> Measure(int games = 6)
    {
        var list = new List<Score>();
        foreach (var truth in new[] { "ram", "disk", "heat", "power", "cpu", "gpu", "scene", "noise" })
        {
            var sc = new Score { Truth = truth };
            for (int seed = 0; seed < games; seed++)
            {
                var s = ReportTruthTest.Labeled(500 + seed, truth);
                if (s.Dips == null || s.Mind == null) continue;
                foreach (var d in s.Dips)
                {
                    var m = s.Mind.FirstOrDefault(v => v.At == d.At);
                    string mind = m == null ? "none" : m.Level == "none" ? "unknown" : m.Cause;
                    sc.Dips++;
                    if (Right(truth, d.Cause)) sc.OldRight++;
                    else if (d.Cause != "unknown") sc.OldWrongSure++;
                    if (Right(truth, mind)) sc.MindRight++;
                    else if (m?.Level == "proven") sc.MindWrongSure++;
                    if (!Right(truth, mind) && Right(truth, d.Cause) && sc.Shown++ < 4)
                        Log.Info($"разум ошибся там, где старый прав: правда {truth}, старый {d.Cause}, разум {mind} ({m?.Level}): {string.Join(" | ", m?.Why ?? new List<string>())}");
                }
            }
            list.Add(sc);
        }
        return list;
    }

    public static string SelfTest()
    {
        var fails = new List<string>();
        double total = SessionAnalysis.TestTotalRamGb;
        bool? file = SessionAnalysis.TestPagefile;
        try
        {
            SessionAnalysis.TestTotalRamGb = 16; SessionAnalysis.TestPagefile = true;
            var table = Measure();
            int dips = table.Sum(x => x.Dips), oldR = table.Sum(x => x.OldRight), mindR = table.Sum(x => x.MindRight);
            int oldW = table.Sum(x => x.OldWrongSure), mindW = table.Sum(x => x.MindWrongSure);
            string Pct(int a, int b) => b == 0 ? "—" : $"{100.0 * a / b:0}%";
            string line = string.Join("; ", table.Select(x => $"{x.Truth} {x.Dips}: старый {Pct(x.OldRight, x.Dips)}, разум {Pct(x.MindRight, x.Dips)}"));
            if (dips < 40) fails.Add($"просадок мало ({dips}) — мера ничего не меряет");
            // Разум не хуже старого ни по одной причине (допуск — одна просадка) и уверенно ошибается не чаще.
            foreach (var x in table.Where(x => x.MindRight + 1 < x.OldRight))
                fails.Add($"«{x.Truth}»: разум хуже старого ({x.MindRight} против {x.OldRight} из {x.Dips})");
            if (mindW > oldW) fails.Add($"разум уверенно ошибается чаще ({mindW} против {oldW})");
            // Повтор и заставка (игра сама рисует меньше) — «разум» обязан их узнавать.
            var scene = table.First(x => x.Truth == "scene");
            if (scene.Dips > 0 && scene.MindRight * 2 < scene.Dips) fails.Add($"повторы узнаны в {scene.MindRight} из {scene.Dips}");
            string sum = $"верно: старый {Pct(oldR, dips)}, разум {Pct(mindR, dips)}; уверенно неверно: старый {oldW}, разум {mindW}. {line}";
            Log.Info("разум, мера качества: " + sum);
            return fails.Count == 0 ? $"OK ({sum})" : "FAIL: " + string.Join("; ", fails) + " | " + sum;
        }
        catch (Exception ex) { return "FAIL: исключение " + ex.Message; }
        finally { SessionAnalysis.TestTotalRamGb = total; SessionAnalysis.TestPagefile = file; }
    }
}
