using System.IO.Compression;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Настоящие игры как образцы для самопроверки (план надёжности, шаг 4). Выдуманные игры проверку проходили, а на записях
/// владельца нашлись ложный «предел температуры», лобби PUBG вместо просадок, «нехватка» без нехватки. Теперь каждое
/// подтверждённое «так на самом деле было» — проверка, и новая сборка не имеет права его сломать.
///
/// • samples.real-*.json.gz — итоги сессий из истории (без сервера, имён программ и заметок). Сырых замеров у них нет:
///   проверяется только то, что видно по итогам.
/// • samples.raw.*.pulsegame.gz + .expect.json — сырые записи (SessionRaw) и ожидания к пересчитанному отчёту. Сюда
///   попадает каждая игра, на которой программа ошиблась: человек прислал файл — запись и ожидание ложатся в Samples/raw.
/// </summary>
public static class SampleChecks
{
    /// <summary>Ожидания к пересчитанному отчёту по сырой записи. Пустое поле — не проверяется.</summary>
    public sealed class Expect
    {
        /// <summary>Что было на самом деле — словами владельца или помощника (для журнала проверки).</summary>
        public string Truth { get; set; } = "";
        public int? MaxDips { get; set; }
        public int? MinDips { get; set; }
        public double? MinSmoothness { get; set; }
        public double? MaxSmoothness { get; set; }
        /// <summary>Причины просадок, которых быть не должно: «gpu-temp-limit», «ram», «disk»…</summary>
        public List<string> NoDipCauses { get; set; } = new();
        /// <summary>Причины, которые обязаны найтись.</summary>
        public List<string> DipCauses { get; set; } = new();
        public bool? LowInMenus { get; set; }
        public bool? NoThermalLimit { get; set; }
        public bool? NoRamShort { get; set; }
    }

    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail != "" ? " — " + detail : "")); }
        double total = SessionAnalysis.TestTotalRamGb;
        try
        {
            SessionAnalysis.TestTotalRamGb = 16;     // ПК владельца, на котором записаны образцы
            var asm = typeof(SampleChecks).Assembly;

            // ---------- итоги настоящих сессий
            foreach (var name in asm.GetManifestResourceNames().Where(r => r.StartsWith("samples.real-") && r.EndsWith(".json.gz")))
            {
                List<GameSession> stored, again;
                using (var s = asm.GetManifestResourceStream(name)) stored = Read(s);
                using (var s = asm.GetManifestResourceStream(name)) again = Read(s);
                Check($"{name}: образцы читаются", stored.Count > 0);
                SessionStore.RepairOld(again);
                for (int i = 0; i < stored.Count; i++)
                {
                    var was = stored[i]; var now = again[i];
                    string who = $"{was.Game} {was.Start:dd.MM HH:mm}";
                    // Записи по нынешним правилам пересмотр не трогает: иначе каждый запуск менял бы старые отчёты.
                    if (was.Rules >= SessionAnalysis.RulesVersion)
                        Check($"{who}: пересмотр по тем же правилам не меняет цифр", Brief(was) == Brief(now), $"было {Brief(was)}, стало {Brief(now)}");
                    // Владелец: «пишет предел температуры, а у нас 46/59/74 °C» — ни в одной игре видеокарта в предел не упиралась.
                    Check($"{who}: нет «предела температуры» (подтверждено владельцем: ни в одной игре не было)",
                        !(now.GpuThermalLimitPct >= SessionAnalysis.ThrottleNotePct) && !(now.GpuTempSignalPct >= SessionAnalysis.ThrottleNotePct)
                        && now.Dips?.Any(d => d.Cause == "gpu-temp-limit") != true);
                }
                // PUBG 25.11 23:14: «это было лобби» — 62 FPS в лобби не просадки, а лобби.
                // Время записи — по часам владельца (UTC+4): на машине в другом поясе (сборка GitHub — UTC) иначе «образца нет».
                static string OwnerTime(DateTime t) => t.ToUniversalTime().AddHours(4).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                var pubg = again.FirstOrDefault(x => x.Game.StartsWith("PUBG") && OwnerTime(x.Start) == "2026-11-25 23:14");
                if (pubg != null)
                {
                    Check("PUBG 25.11: лобби узнано (худший 1 % помечен как набранный в лобби)", pubg.LowInMenus == true);
                    Check("PUBG 25.11: просадок не больше 8 (было 21, из них 13 — лобби)", (pubg.Dips?.Count ?? 0) <= 8, $"{pubg.Dips?.Count}");
                }
                else Check("PUBG 25.11 есть среди образцов", false);

                // Ответы владельца 29.11.
                GameSession At(string game, string start) => again.FirstOrDefault(x => x.Game.StartsWith(game) && OwnerTime(x.Start) == start);
                // «VALORANT 28.11: лагов не было» — 11 пауз за 48 минут и одна на 174,6 с (смена сервера) не перебои связи.
                if (At("VALORANT", "2026-11-28 21:28") is { } val)
                    Check("VALORANT 28.11: нет «данные от сервера прерывались» (владелец: лагов не было)", !SessionAnalysis.NetTrouble(val), $"{val.NetGaps} пауз, до {val.NetMaxGapSec} с");
                else Check("VALORANT 28.11 есть среди образцов", false);
                // «FragPunk: ничего не было открыто» — память заняла сама игра, совета закрыть программы нет.
                foreach (var fp in new[] { At("FragPunk", "2026-11-25 00:53"), At("FragPunk", "2026-11-23 00:07") }.Where(x => x != null))
                    Check($"FragPunk {fp.Start:dd.MM}: память заняла сама игра — некого закрывать (владелец: ничего не было открыто)", SessionAnalysis.MemoryOthers(fp) == null);
                // PUBG 25.11: во время игры были открыты две программы на 3,5 и 2 ГБ — тут совет закрыть их по делу.
                if (pubg != null) Check("PUBG 25.11: при нехватке памяти названы другие программы", SessionAnalysis.MemoryOthers(pubg) is { Length: > 0 });
            }

            // ---------- сырые записи с ожиданиями
            foreach (var name in asm.GetManifestResourceNames().Where(r => r.StartsWith("samples.raw.") && r.EndsWith(".pulsegame.gz")))
            {
                string expName = name[..^".pulsegame.gz".Length] + ".expect.json";
                using var es = asm.GetManifestResourceStream(expName);
                if (es == null) { Check($"{name}: рядом нет ожиданий ({expName})", false); continue; }
                var exp = JsonSerializer.Deserialize<Expect>(es) ?? new Expect();
                string tmp = Path.Combine(Path.GetTempPath(), "PulsePC-sample-" + Guid.NewGuid().ToString("N")[..8] + ".gz");
                try
                {
                    using (var src = asm.GetManifestResourceStream(name)) using (var dst = File.Create(tmp)) src.CopyTo(dst);
                    var data = SessionRaw.Read(tmp);
                    if (data == null) { Check($"{name}: запись читается", false); continue; }
                    if (data.TotalRamGb > 0) SessionAnalysis.TestTotalRamGb = data.TotalRamGb;
                    var s = SessionRaw.Recompute(data);
                    string who = $"{s.Game} {s.Start:dd.MM HH:mm} ({exp.Truth})";
                    int dips = s.Dips?.Count ?? 0;
                    if (exp.MaxDips is int mx) Check($"{who}: просадок не больше {mx}", dips <= mx, $"{dips}");
                    if (exp.MinDips is int mn) Check($"{who}: просадок не меньше {mn}", dips >= mn, $"{dips}");
                    if (exp.MinSmoothness is double ms) Check($"{who}: плавность от {ms}", s.Smoothness >= ms, $"{s.Smoothness}");
                    if (exp.MaxSmoothness is double xs) Check($"{who}: плавность до {xs}", s.Smoothness <= xs, $"{s.Smoothness}");
                    foreach (var c in exp.NoDipCauses) Check($"{who}: нет просадок с причиной «{c}»", s.Dips?.Any(d => d.Cause == c) != true);
                    foreach (var c in exp.DipCauses) Check($"{who}: есть просадка с причиной «{c}»", s.Dips?.Any(d => d.Cause == c) == true);
                    if (exp.LowInMenus is bool lm) Check($"{who}: худший 1 % {(lm ? "" : "не ")}в лобби", s.LowInMenus == lm);
                    if (exp.NoThermalLimit == true) Check($"{who}: нет «предела температуры»", !(s.GpuThermalLimitPct >= SessionAnalysis.ThrottleNotePct));
                    if (exp.NoRamShort == true) Check($"{who}: нет «не хватало памяти»", !SessionAnalysis.RamShortIn(s));
                }
                catch (Exception ex) { Check($"{name}: пересчёт", false, ex.Message); }
                finally { try { File.Delete(tmp); } catch { } SessionAnalysis.TestTotalRamGb = 16; }
            }
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally { SessionAnalysis.TestTotalRamGb = total; }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }

    private static List<GameSession> Read(Stream s)
    {
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        using var r = new StreamReader(gz);
        return SessionStore.Parse(r.ReadToEnd()) ?? new List<GameSession>();
    }

    private static string Brief(GameSession s) =>
        FormattableString.Invariant($"FPS {s.AvgFps:0.0}/{s.Low1Fps:0.0}, плавность {s.Smoothness}, просадок {s.Dips?.Count ?? 0}, лобби {s.LowInMenus}");
}
