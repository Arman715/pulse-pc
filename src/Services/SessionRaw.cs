using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulsePC.Services;

/// <summary>Какой видеоадаптер рисовал игру (GameGpuProbe) — для пересчёта отчёта.</summary>
public sealed class GpuProbeResult
{
    public string Used, Discrete;
    public bool? Integrated;
    public bool Laptop;
}

/// <summary>
/// Сырые замеры игры: всё, из чего собран отчёт, — замеры раз в 1,5 с, время каждого кадра, паузы связи, сессия до разбора.
/// По ним отчёт можно собрать заново, когда изменятся правила выводов, и проверить вывод, в котором усомнился человек.
/// Лежат только на этом компьютере, в папке «raw» рядом с sessions.json; наружу — только если человек сам отправит файл.
/// Хранятся последние <see cref="MaxGames"/> игр и не больше <see cref="MaxBytes"/> байт: старые удаляются.
/// </summary>
public static class SessionRaw
{
    public const int FormatVersion = 1;
    public const int MaxGames = 30;
    public const long MaxBytes = 300L << 20;
    private const string Ext = ".pulsegame.gz";

    /// <summary>Содержимое файла замеров.</summary>
    public sealed class Data
    {
        public int Format = FormatVersion;
        public string App;
        /// <summary>По какой версии правил был собран отчёт в момент записи.</summary>
        public int Rules;
        public DateTime Saved;
        public string Game;
        public DateTime Start;
        /// <summary>Сессия до разбора (JSON как в sessions.json): длительность, температуры, связь с интернетом.</summary>
        public string Base;
        public List<SessionSample> Samples;
        public Dictionary<int, string> Memory;
        public double BaseGhz;
        public FpsResult Frames;
        public GameNetStats Net;
        public GpuProbeResult Gpu;
        /// <summary>Сведения о компьютере на момент записи — чтобы пересчёт на другом ПК не путал своё с чужим.</summary>
        public double TotalRamGb;
        public bool? Pagefile;
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new UShortsAsBase64() },
    };

    /// <summary>Папку можно подменить для самопроверки.</summary>
    internal static string TestFolder;
    public static string Folder => TestFolder ?? Path.Combine(SessionStore.Folder, "raw");

    /// <summary>Сессия до разбора — снимок в JSON (вызывать до SessionRecorder.Analyze).</summary>
    public static string Snapshot(GameSession s) => SessionStore.Serialize(new List<GameSession> { s });

    public static string FileFor(DateTime start, string game) =>
        Path.Combine(Folder, start.ToString("yyyyMMdd-HHmmss-fff") + "-" + Hash(game) + Ext);

    /// <summary>Сохранить замеры игры. Ошибка не мешает отчёту: он уже в sessions.json, пропадёт только возможность пересчёта.</summary>
    public static void Save(GameSession session, string baseJson, List<SessionSample> samples, FpsResult frames, GameNetStats net,
                            double baseGhz, Dictionary<int, string> memory, GpuProbeResult gpu)
    {
        try
        {
            var data = new Data
            {
                App = typeof(SessionRaw).Assembly.GetName().Version?.ToString(3), Rules = session.Rules, Saved = DateTime.Now,
                Game = session.Game, Start = session.Start, Base = baseJson, Samples = samples, Memory = memory, BaseGhz = baseGhz,
                Frames = frames, Net = net, Gpu = gpu, TotalRamGb = SafeTotalRam(), Pagefile = session.Pagefile,
            };
            string path = FileFor(session.Start, session.Game);
            Directory.CreateDirectory(Folder);
            long size = Write(path, data);
            Log.Info($"замеры игры {session.Game}: {samples.Count} замеров, кадров {frames?.FrameLog?.Length ?? 0}, файл {size / 1024} КБ");
            Prune();
        }
        catch (Exception ex) { Log.Error("замеры игры: сохранение", ex); }
    }

    private static long Write(string path, Data data)
    {
        string tmp = path + ".tmp";
        using (var file = File.Create(tmp))
        using (var gz = new GZipStream(file, CompressionLevel.SmallestSize))
            JsonSerializer.Serialize(gz, data, Json);
        File.Move(tmp, path, true);
        return new FileInfo(path).Length;
    }

    public static Data Read(string path)
    {
        using var file = File.OpenRead(path);
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        var d = JsonSerializer.Deserialize<Data>(gz, Json);
        return d?.Format is >= 1 and <= FormatVersion ? d : null;
    }

    /// <summary>Замеры этой сессии или null (старая запись, удалены по пределу, файл испорчен).</summary>
    public static Data Load(GameSession s)
    {
        try { string p = FileFor(s.Start, s.Game); return File.Exists(p) ? Read(p) : null; }
        catch (Exception ex) { Log.Error("замеры игры: чтение", ex); return null; }
    }

    public static bool Has(GameSession s) { try { return File.Exists(FileFor(s.Start, s.Game)); } catch { return false; } }

    /// <summary>
    /// Собрать отчёт заново по нынешним правилам. Возвращает новую сессию (заметка человека и имя переносятся),
    /// хранимую сессию не трогает.
    /// </summary>
    public static GameSession Recompute(Data d, GameSession stored = null)
    {
        var s = SessionStore.Parse(d.Base)?.FirstOrDefault() ?? throw new InvalidDataException("нет сессии до разбора");
        var frames = d.Frames;
        if (frames != null) { frames.Play = null; frames.PlaySpikes = null; frames.PlaySoft = false; }   // это итог разбора, его считаем заново
        SessionRecorder.Analyze(s, d.Samples ?? new List<SessionSample>(), frames, d.Net, d.BaseGhz,
                                d.Memory ?? new Dictionary<int, string>(), d.Gpu);
        if (stored != null) { s.UserNote = stored.UserNote; s.SaveError = null; }
        return s;
    }

    /// <summary>Удалить замеры удалённых сессий.</summary>
    public static void Forget(IEnumerable<GameSession> removed)
    {
        foreach (var s in removed)
            try { string p = FileFor(s.Start, s.Game); if (File.Exists(p)) File.Delete(p); } catch (Exception ex) { Log.Error("замеры игры: удаление", ex); }
    }

    /// <summary>Оставить последние MaxGames игр и не больше MaxBytes: старые файлы удаляются первыми.</summary>
    public static void Prune()
    {
        try
        {
            var files = new DirectoryInfo(Folder).GetFiles("*" + Ext).OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
            long total = 0;
            for (int i = 0; i < files.Count; i++)
            {
                total += files[i].Length;
                if (i < MaxGames && total <= MaxBytes) continue;
                try { files[i].Delete(); } catch { }
            }
            foreach (var t in new DirectoryInfo(Folder).GetFiles("*.tmp")) if (t.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)) try { t.Delete(); } catch { }
        }
        catch (Exception ex) { Log.Error("замеры игры: предел", ex); }
    }

    private static double SafeTotalRam() { try { return Math.Round(SessionAnalysis.TotalRamGb(), 1); } catch { return 0; } }

    private static string Hash(string game)
    {
        uint h = 2166136261;
        foreach (char c in (game ?? "").ToLowerInvariant()) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }

    /// <summary>Время кадров (ushort на кадр) — одной строкой Base64, а не массивом чисел: в разы короче.</summary>
    private sealed class UShortsAsBase64 : JsonConverter<ushort[]>
    {
        public override ushort[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            var bytes = Convert.FromBase64String(reader.GetString() ?? "");
            var r = new ushort[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, r, 0, r.Length * 2);
            return r;
        }

        public override void Write(Utf8JsonWriter writer, ushort[] value, JsonSerializerOptions options)
        {
            var bytes = new byte[value.Length * 2];
            Buffer.BlockCopy(value, 0, bytes, 0, bytes.Length);
            writer.WriteStringValue(Convert.ToBase64String(bytes));
        }
    }

    // ================================================================== самопроверка

    /// <summary>
    /// Запись → файл → чтение → пересчёт даёт тот же отчёт (FPS, плавность, просадки, выводы), что и при записи игры.
    /// Подставные игры из ReportTruthTest; папка — временная.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-raw-test-" + Guid.NewGuid().ToString("N")[..8]);
        string saved = TestFolder;
        double total = SessionAnalysis.TestTotalRamGb;
        bool? file = SessionAnalysis.TestPagefile;
        int checks = 0, memoryFound = 0;
        try
        {
            TestFolder = dir;
            SessionAnalysis.TestTotalRamGb = 16; SessionAnalysis.TestPagefile = true;
            for (int seed = 0; seed < 6; seed++)
            {
                bool sick = seed % 2 == 1;
                var (s, x, r) = ReportTruthTest.RawSample(seed, sick);
                s.Start = s.Start.AddMinutes(seed);
                var net = new GameNetStats { Server = "1.2.3.4", InPps = 30, OutPps = 20, Gaps = 1, MaxGapSec = 0.6, GapSecs = { 0.6 }, GapTimes = { x[50].At } };
                var gpu = new GpuProbeResult { Used = "Видеокарта", Integrated = false };
                string baseJson = Snapshot(s);
                SessionRecorder.Analyze(s, x, r, net, 2.5, new Dictionary<int, string>(), gpu);
                Save(s, baseJson, x, r, net, 2.5, new Dictionary<int, string>(), gpu);
                checks++;
                var d = Load(s);
                if (d == null) { fails.Add($"игра {seed}: файл замеров не прочитался"); continue; }
                var again = Recompute(d, s);
                string a = Brief(s), b = Brief(again);
                if (a != b) fails.Add($"игра {seed}: пересчёт разошёлся\n    было:  {a}\n    стало: {b}");
                if (sick && (s.Dips?.Any(d => d.Cause == "ram") == true || s.MinRamGb is > 0 and < 1)) memoryFound++;
                if (d.Frames?.FrameLog == null || d.Frames.FrameLog.Length != r.FrameLog?.Length) fails.Add($"игра {seed}: время кадров не сохранилось");
            }
            checks++;
            if (memoryFound == 0) fails.Add("ни в одной испорченной игре нет вывода о памяти — сравнение отчётов ничего не проверяет");
            // Предел: старые файлы уходят первыми.
            Directory.CreateDirectory(dir);
            for (int i = 0; i < MaxGames + 5; i++) File.WriteAllText(Path.Combine(dir, $"2020{i:000}-000000-000-00000000{Ext}"), "x");
            Prune();
            var left = Directory.GetFiles(dir, "*" + Ext).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
            checks++;
            if (left.Count != MaxGames) fails.Add($"предел: осталось {left.Count} файлов вместо {MaxGames}");
            else if (left.Any(n => n.StartsWith("2020000-"))) fails.Add("предел: удалились не самые старые файлы");
            // Удалённая сессия забирает свои замеры.
            var (s1, _, _) = ReportTruthTest.RawSample(0, false);
            s1.Start = s1.Start.AddMinutes(0);
            Forget(new[] { s1 });
            checks++;
            if (Has(s1)) fails.Add("замеры удалённой сессии остались");
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            TestFolder = saved;
            SessionAnalysis.TestTotalRamGb = total; SessionAnalysis.TestPagefile = file;
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({checks} проверок)" : "FAIL: " + string.Join("; ", fails);
    }

    private static string Brief(GameSession s) =>
        FormattableString.Invariant($"FPS {s.AvgFps:0.0}/{s.Low1Fps:0.0}/{s.Low01Fps:0.0}, плавность {s.Smoothness}, рывков/мин {s.StutterPerMin:0.00}, ") +
        $"просадок {s.Dips?.Count ?? 0} [{string.Join(",", s.Dips?.Select(d => d.Cause) ?? Array.Empty<string>())}], сеть {s.NetGaps}, выводы: {string.Join(" | ", s.Notes ?? new List<string>())}";
}
