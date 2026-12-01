namespace PulsePC.Services;

/// <summary>
/// «Перезапустить звук»: перезапуск звуковой службы Windows (Audiosrv) — лечит пропавший звук без перезагрузки.
/// Нужны права администратора. AudioEndpointBuilder не трогается: Audiosrv от неё зависит и поднимает её сама.
/// Микшер перечитывает устройства сам при следующем обращении (отдельного метода «перечитать» в AudioWorker нет).
/// </summary>
public static class AudioRestart
{
    /// <summary>Не null — службу не трогать, а только записывать, что было бы сделано (проверки и снимки).</summary>
    internal static List<string> DryRun;
    internal static Func<bool> IsAdmin = Shell.IsAdmin;
    internal static int WaitSeconds = 10, Attempts = 3, PauseMs = 700;

    // Работа со службами — через помощники UpdateGuard; подменяется в проверках (настоящая служба не трогается).
    internal static Func<List<string>> DepsFn = () => UpdateGuard.ActiveDependents("Audiosrv");
    internal static Func<string, (bool Ok, string Error)> StopFn = UpdateGuard.StopService;
    internal static Func<string, (bool Ok, bool Again, string Error)> StartFn = UpdateGuard.StartService;
    internal static Func<string, string> QueryFn = UpdateGuard.Query;
    /// <summary>После успешного перезапуска: поток звука программы пересоздаёт подписки на устройства и сеансы.</summary>
    internal static Action AfterRestart = AudioWorker.Restart;

    private static int busy;

    /// <summary>Перезапустить службу в фоне. Message — «Готово» или причина.</summary>
    public static Task<(bool Ok, string Message)> Run() => Task.Run(RunNow);

    internal static (bool Ok, string Message) RunNow()
    {
        try
        {
            if (!IsAdmin()) return (false, L.T("Нужны права администратора"));
            var dry = DryRun;
            if (dry != null) { lock (dry) dry.Add("Audiosrv restart"); return (true, L.T("Готово")); }
            // Одновременно — один перезапуск на всю программу (вкладку можно закрыть и открыть заново).
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return (false, L.T("Уже перезапускается"));
            try { return Restart(); }
            finally { Interlocked.Exchange(ref busy, 0); }
        }
        catch (Exception ex)
        {
            Log.Info("звук: перезапуск — " + ex.Message);
            return (false, L.F("Не получилось: {0}", (ex.InnerException ?? ex).Message));
        }
    }

    /// <summary>Звуковая служба работает; если нет — до <see cref="Attempts"/> попыток запуска с паузой, каждая ждёт Running до <see cref="WaitSeconds"/> с.</summary>
    private static bool EnsureRunning(out string error)
    {
        error = "";
        for (int a = 0; a < Attempts; a++)
        {
            if (QueryFn("Audiosrv") == "running") return true;
            var r = StartFn("Audiosrv");
            if (!r.Ok) { error = r.Error; Thread.Sleep(PauseMs); continue; }
            for (int i = 0; i < WaitSeconds * 4; i++)
            {
                if (QueryFn("Audiosrv") == "running") return true;
                Thread.Sleep(Math.Min(250, Math.Max(1, PauseMs)));
            }
            error = L.F("не запустилась за {0} с", WaitSeconds);
        }
        return QueryFn("Audiosrv") == "running";
    }

    private static bool StartDep(string name)
    {
        for (int a = 0; a < 2; a++)
        {
            if (QueryFn(name) == "running" || StartFn(name).Ok) return true;
            Thread.Sleep(PauseMs);
        }
        return false;
    }

    private static (bool Ok, string Message) Restart()
    {
        var deps = new List<string>();
        try { deps = DepsFn() ?? new List<string>(); } catch { }
        bool up = false; string problem = null;
        var notUp = new List<string>();
        try
        {
            foreach (var d in deps) StopFn(d);               // результат не важен: поднимем обратно все, что трогали
            var st = StopFn("Audiosrv");
            if (!st.Ok) problem = st.Error;
            up = EnsureRunning(out string err);
            if (!up && problem == null) problem = err;
        }
        catch (Exception ex) { problem ??= ex.Message; }
        finally
        {
            // Что бы ни случилось: звук должен работать, и зависимые службы — вернуться.
            if (!up) { try { up = EnsureRunning(out string err2); if (!up && problem == null) problem = err2; } catch (Exception ex) { problem ??= ex.Message; } }
            if (up)
            {
                foreach (var d in Enumerable.Reverse(deps))
                {
                    try
                    {
                        if (!StartDep(d)) notUp.Add(d);
                    }
                    catch { notUp.Add(d); }
                }
            }
        }
        if (!up) return (false, L.F("Звук не поднялся: {0}", string.IsNullOrEmpty(problem) ? L.T("служба не запустилась") : problem));
        try { AfterRestart(); } catch (Exception ex) { Log.Info("звук: пересоздание потока — " + ex.Message); }
        if (problem != null) return (false, L.F("Не получилось: {0}", problem));
        if (notUp.Count > 0) return (false, L.F("Звук вернулся, но не поднялись службы: {0}", string.Join(", ", notUp)));
        return (true, L.T("Готово"));
    }

    // ================================================================== самопроверка (--feature-test AudioRestart)
    public static string SelfTest()
    {
        var fails = new List<string>();
        var sb = new System.Text.StringBuilder();
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok  " : "  FAIL ") + what); if (!ok) fails.Add(what); }

        var keepDry = DryRun; var keepAdmin = IsAdmin; var keepDeps = DepsFn; var keepStop = StopFn; var keepStart = StartFn; var keepQuery = QueryFn;
        var keepAfter = AfterRestart; int keepPause = PauseMs, keepWait = WaitSeconds;
        try
        {
            var log = new List<string>();
            DryRun = log; IsAdmin = () => true;
            var r = Run().GetAwaiter().GetResult();
            Check("DryRun: записано «Audiosrv restart», служба не тронута, ответ «Готово»", r.Ok && log.SequenceEqual(new[] { "Audiosrv restart" }) && r.Message == L.T("Готово"));
            log.Clear(); IsAdmin = () => false;
            r = Run().GetAwaiter().GetResult();
            Check("без прав: сообщение про права администратора, ничего не сделано", !r.Ok && r.Message == L.T("Нужны права администратора") && log.Count == 0);

            // Подставная «Windows»: состояние служб в словаре, настоящие службы не трогаются.
            DryRun = null; IsAdmin = () => true; PauseMs = 5; WaitSeconds = 1;
            var running = new Dictionary<string, bool> { ["Audiosrv"] = true, ["D1"] = true, ["D2"] = true };
            var calls = new List<string>();
            int audioStartFails = 0; bool audioStopFails = false; bool d2NeverStarts = false;
            DepsFn = () => new List<string> { "D1", "D2" };
            QueryFn = n => running.TryGetValue(n, out var v) && v ? "running" : "stopped";
            StopFn = n => { lock (calls) calls.Add("stop " + n); if (n == "Audiosrv" && audioStopFails) return (false, "от неё зависят другие работающие службы"); running[n] = false; return (true, ""); };
            StartFn = n => { lock (calls) calls.Add("start " + n); if (n == "Audiosrv" && audioStartFails > 0) { audioStartFails--; return (false, true, "служба не ответила"); } if (n == "D2" && d2NeverStarts) return (false, true, "нет"); running[n] = true; return (true, false, ""); };
            int after = 0; AfterRestart = () => after++;

            r = RunNow();
            Check("перезапуск: Audiosrv и зависимые снова работают, зависимые остановлены до неё, подняты после, ответ «Готово», поток звука сброшен",
                r.Ok && r.Message == L.T("Готово") && running.Values.All(v => v) && after == 1
                && calls.IndexOf("stop D1") < calls.IndexOf("stop Audiosrv") && calls.IndexOf("start Audiosrv") < calls.IndexOf("start D1"));

            calls.Clear(); audioStartFails = 1; after = 0;
            r = RunNow();
            Check("первая попытка запуска падает — вторая проходит, звук есть", r.Ok && running["Audiosrv"] && calls.Count(c => c == "start Audiosrv") == 2);

            calls.Clear(); audioStartFails = 100; running["Audiosrv"] = true; running["D1"] = running["D2"] = true; after = 0;
            r = RunNow();
            Check("запуск не удался ни разу — 3 попытки в цикле и ещё одна в finally, «Звук не поднялся», зависимые не трогаются",
                !r.Ok && r.Message.StartsWith(L.F("Звук не поднялся: {0}", "").TrimEnd()) && calls.Count(c => c == "start Audiosrv") >= 4 && after == 0);

            audioStartFails = 0; audioStopFails = true; running["Audiosrv"] = true; running["D1"] = running["D2"] = true; calls.Clear(); after = 0;
            r = RunNow();
            Check("Audiosrv не остановилась — зависимые подняты обратно, звук работает, ответ с причиной", !r.Ok && running.Values.All(v => v) && calls.Contains("start D1") && calls.Contains("start D2") && r.Message.Length > 0);

            audioStopFails = false; d2NeverStarts = true; running["Audiosrv"] = true; running["D1"] = running["D2"] = true; calls.Clear();
            r = RunNow();
            Check("зависимая не поднялась — не «Готово», в тексте её имя", !r.Ok && r.Message.Contains("D2") && !r.Message.Contains("D1"));

            // Второй перезапуск во время первого — сразу «Уже перезапускается».
            d2NeverStarts = false; running["Audiosrv"] = true; running["D1"] = running["D2"] = true;
            var gate = new ManualResetEventSlim(false); var inside = new ManualResetEventSlim(false);
            StopFn = n => { if (n == "Audiosrv") { inside.Set(); gate.Wait(3000); } running[n] = false; return (true, ""); };
            var first = Task.Run(RunNow);
            inside.Wait(3000);
            var second = RunNow();
            gate.Set();
            var firstR = first.GetAwaiter().GetResult();
            Check("два перезапуска одновременно: второй сразу «Уже перезапускается», первый доходит до конца", !second.Ok && second.Message == L.T("Уже перезапускается") && firstR.Ok);
            var third = RunNow();
            Check("после окончания замок снят", third.Ok);
        }
        finally { DryRun = keepDry; IsAdmin = keepAdmin; DepsFn = keepDeps; StopFn = keepStop; StartFn = keepStart; QueryFn = keepQuery; AfterRestart = keepAfter; PauseMs = keepPause; WaitSeconds = keepWait; }
        return (fails.Count == 0 ? "OK перезапуск звука" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
