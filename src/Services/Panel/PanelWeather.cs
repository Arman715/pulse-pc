using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Погода для плитки «Погода» (план 5б): Open-Meteo — бесплатно, без ключа и регистрации. Город выбирает человек в разделе
/// «Телефон» на ПК (поиск по названию — геокодинг Open-Meteo), в запросах уходят только его координаты (а при поиске — только
/// набранное название): никаких данных о человеке и компьютере.
///  • Тема «weather»: сейчас (температура, погода, ветер) и на 3 часа вперёд шагом по 3 часа. Запрос — когда тема становится нужной
///    (и данные старше 30 мин), дальше раз в 30 мин, только пока плитка кому-то видна. Не видна — ни запросов, ни таймера.
///  • Ошибка сети — остаётся прошлое (с пометкой stale), без него — текст ошибки.
///  • HTTP подменяется в проверках (Http): во время разработки к open-meteo.com не обращаемся.
/// </summary>
public static class PanelWeather
{
    public const string Topic = "weather";
    public const string KCity = "panel.weather.city", KPlace = "panel.weather.place", KLat = "panel.weather.lat", KLon = "panel.weather.lon";
    internal static int PeriodMs = 30 * 60_000;
    private const int RetryMs = 5 * 60_000;

    /// <summary>GET по адресу → текст ответа. Подменяется в проверках и пробе (настоящая сеть не нужна).</summary>
    internal static Func<string, CancellationToken, Task<string>> Http = RealGet;
    /// <summary>Настройки для проверок (null — настройки программы, они и сохраняются).</summary>
    internal static AppSettings TestSettings;
    /// <summary>Сколько раз за жизнь программы запрашивался прогноз (для проверок бюджета).</summary>
    internal static int Fetches;

    public sealed record Place(string Name, string Region, string Country, double Lat, double Lon);

    private static readonly object Gate = new();
    private static Timer timer;
    private static bool running;
    private static int hooked, busy;
    private static string json;               // последние данные темы
    private static string jsonCity = "";
    private static long fetchedAt, failedAt;  // TickCount64: последний удачный запрос и последняя ошибка

    internal static AppSettings Settings() => TestSettings ?? Remote.Host?.Settings;

    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.WatchedChanged += Sync;
    }

    /// <summary>Выбранный город (название для плитки) и координаты; нет — null.</summary>
    public static Place City()
    {
        var s = Settings();
        if (s == null || s.Get(KCity).Length == 0) return null;
        if (!double.TryParse(s.Get(KLat), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) || !double.TryParse(s.Get(KLon), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)) return null;
        return new Place(s.Get(KCity), s.Get(KPlace), "", lat, lon);
    }

    /// <summary>Сохранить город (null — убрать). Если плитка видна — сразу новый прогноз.</summary>
    public static void SetCity(Place p)
    {
        var s = Settings();
        if (s == null) return;
        s.Set(KCity, p?.Name); s.Set(KPlace, p == null ? null : string.Join(", ", new[] { p.Region, p.Country }.Where(x => !string.IsNullOrEmpty(x))));
        s.Set(KLat, p?.Lat.ToString("0.####", CultureInfo.InvariantCulture)); s.Set(KLon, p?.Lon.ToString("0.####", CultureInfo.InvariantCulture));
        if (TestSettings == null) s.Save();
        lock (Gate) { json = null; fetchedAt = 0; failedAt = 0; }
        if (Watching()) Task.Run(Fetch);
    }

    /// <summary>Поиск города по названию (геокодинг Open-Meteo): до 5 вариантов. Уходит только набранное название.</summary>
    public static async Task<List<Place>> Search(string name, CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        if (name.Length < 2 || name.Length > 80) return new();
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=5&format=json&language=" + (L.En ? "en" : "ru") + "&name=" + Uri.EscapeDataString(name);
        string text = await Http(url, ct).ConfigureAwait(false);
        var list = new List<Place>();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var r in arr.EnumerateArray())
            {
                string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (!r.TryGetProperty("latitude", out var la) || !r.TryGetProperty("longitude", out var lo)) continue;
                list.Add(new Place(S("name"), S("admin1"), S("country"), la.GetDouble(), lo.GetDouble()));
            }
        return list;
    }

    private static bool Watching() => PanelHub.Watched().Contains(Topic);

    private static void Sync()
    {
        bool want = Watching();
        bool fetch = false;
        string cached;
        lock (Gate)
        {
            cached = json;
            if (want != running)
            {
                running = want;
                timer ??= new Timer(_ => Task.Run(Fetch));
                if (want)
                {
                    long now = Environment.TickCount64;
                    string city = City()?.Name ?? "";
                    // Данные старше 30 мин или другой город — запрос сейчас (но после ошибки — не чаще раза в 5 мин).
                    fetch = (json == null || jsonCity != city || now - fetchedAt >= PeriodMs) && (failedAt == 0 || now - failedAt >= RetryMs);
                    long due = fetch ? PeriodMs : Math.Max(1000, PeriodMs - (now - fetchedAt));
                    timer.Change(due, PeriodMs);
                }
                else timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        if (want && cached != null) PanelHub.PublishJson(Topic, cached);
        if (fetch) Task.Run(Fetch);
        else if (want && cached == null && City() == null) PanelHub.Publish(Topic, new { city = "", none = true });
    }

    /// <summary>Запросить прогноз (если тема нужна) и разослать.</summary>
    internal static async Task Fetch()
    {
        if (!Watching()) return;
        // Запрос уже идёт (а город, например, только что сменили) — повторить сразу после него.
        if (Interlocked.Exchange(ref busy, 1) == 1) { Volatile.Write(ref again, 1); return; }
        try
        {
            Volatile.Write(ref again, 0);
            var city = City();
            if (city == null) { lock (Gate) { json = null; jsonCity = ""; } PanelHub.Publish(Topic, new { city = "", none = true }); return; }
            string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={city.Lat:0.####}&longitude={city.Lon:0.####}&current=temperature_2m,weather_code,wind_speed_10m,is_day&hourly=temperature_2m,weather_code,is_day&forecast_hours=12&wind_speed_unit=ms&timezone=auto");
            Interlocked.Increment(ref Fetches);
            string data;
            try
            {
                using var cts = new CancellationTokenSource(15000);
                data = Parse(city.Name, await Http(url, cts.Token).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                Log.Info("погода: прогноз не получен — " + ex.Message);
                string old;
                lock (Gate)
                {
                    failedAt = Environment.TickCount64; old = json != null && jsonCity == city.Name ? json : null;
                    // Ошибка — следующая попытка через 5 мин (пока плитка видна), дальше снова раз в 30 мин.
                    if (running) timer?.Change(RetryMs, PeriodMs);
                }
                PanelHub.PublishJson(Topic, old != null ? old.Insert(old.Length - 1, ",\"stale\":true") : JsonSerializer.Serialize(new { city = city.Name, error = L.T("Нет связи с сервисом погоды") }, PanelHub.Wire));
                return;
            }
            // Пока ждали ответ, город сменили — этот прогноз уже не нужен, сразу запрос по новому.
            if (City() is not { } nowCity || nowCity.Lat != city.Lat || nowCity.Lon != city.Lon) { Volatile.Write(ref again, 1); return; }
            lock (Gate) { json = data; jsonCity = city.Name; fetchedAt = Environment.TickCount64; failedAt = 0; }
            PanelHub.PublishJson(Topic, data);
        }
        finally
        {
            Volatile.Write(ref busy, 0);
            if (Interlocked.Exchange(ref again, 0) == 1 && Watching()) _ = Task.Run(Fetch);
        }
    }

    private static int again;

    /// <summary>Ответ Open-Meteo → данные темы: сейчас и три ближайших часа, кратных трём (00, 03, 06…).</summary>
    internal static string Parse(string city, string text)
    {
        using var doc = JsonDocument.Parse(text);
        var r = doc.RootElement;
        var cur = r.GetProperty("current");
        double D(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
        string nowTime = cur.TryGetProperty("time", out var tt) ? tt.GetString() ?? "" : "";
        var hours = new List<object>();
        if (r.TryGetProperty("hourly", out var hr))
        {
            var times = hr.GetProperty("time");
            var temps = hr.GetProperty("temperature_2m");
            var codes = hr.GetProperty("weather_code");
            hr.TryGetProperty("is_day", out var days);
            for (int i = 0; i < times.GetArrayLength() && hours.Count < 3; i++)
            {
                string tm = times[i].GetString() ?? "";
                if (string.CompareOrdinal(tm, nowTime) <= 0 || tm.Length < 13) continue;
                if (!int.TryParse(tm.Substring(11, 2), out int hh) || hh % 3 != 0) continue;
                if (temps[i].ValueKind != JsonValueKind.Number || codes[i].ValueKind != JsonValueKind.Number) continue;
                bool day = days.ValueKind == JsonValueKind.Array && i < days.GetArrayLength() && days[i].ValueKind == JsonValueKind.Number && days[i].GetInt32() == 1;
                hours.Add(new { h = tm.Substring(11, 2), t = (int)Math.Round(temps[i].GetDouble()), code = codes[i].GetInt32(), day });
            }
        }
        double t = D(cur, "temperature_2m"), w = D(cur, "wind_speed_10m"), c = D(cur, "weather_code"), isDay = D(cur, "is_day");
        if (double.IsNaN(t) || double.IsNaN(c)) throw new InvalidDataException("weather: no current");
        return JsonSerializer.Serialize(new
        {
            city, t = (int)Math.Round(t), code = (int)c, wind = double.IsNaN(w) ? (int?)null : (int)Math.Round(w), day = isDay != 0,
            at = nowTime.Length >= 16 ? nowTime.Substring(11, 5) : "", hours,
        }, PanelHub.Wire);
    }

    private static HttpClient client;

    private static async Task<string> RealGet(string url, CancellationToken ct)
    {
        client ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("PulsePC");
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    // ───────────── Самопроверка (подставные ответы, без сети) ─────────────

    internal const string SampleForecast = "{\"latitude\":55.79,\"longitude\":49.12,\"timezone\":\"Europe/Moscow\",\"current\":{\"time\":\"2026-11-29T23:30\",\"temperature_2m\":-4.2,\"weather_code\":73,\"wind_speed_10m\":6.1,\"is_day\":0},"
        + "\"hourly\":{\"time\":[\"2026-11-29T23:00\",\"2026-11-30T00:00\",\"2026-11-30T01:00\",\"2026-11-30T02:00\",\"2026-11-30T03:00\",\"2026-11-30T04:00\",\"2026-11-30T05:00\",\"2026-11-30T06:00\",\"2026-11-30T07:00\",\"2026-11-30T08:00\",\"2026-11-30T09:00\",\"2026-11-30T10:00\"],"
        + "\"temperature_2m\":[-4.1,-4.6,-5.0,-5.3,-5.8,-6.0,-6.2,-6.6,-6.9,-6.5,-5.9,-5.0],\"weather_code\":[73,71,71,3,3,3,3,3,2,2,1,1],\"is_day\":[0,0,0,0,0,0,0,0,0,1,1,1]}}";
    internal const string SampleSearch = "{\"results\":[{\"id\":551487,\"name\":\"Казань\",\"latitude\":55.78874,\"longitude\":49.12214,\"country\":\"Россия\",\"admin1\":\"Татарстан\"},"
        + "{\"id\":1,\"name\":\"Казань\",\"latitude\":51.1,\"longitude\":40.5,\"country\":\"Россия\",\"admin1\":\"Воронежская область\"}]}";

    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok) { n++; if (!ok) fails.Add(what); }
        var keep = (Http, TestSettings, PeriodMs);
        var keepWatched = PanelHub.TestWatched;
        var watch = new List<string>();
        var urls = new List<string>();
        bool fail = false;
        try
        {
            TestSettings = new AppSettings();
            Http = (u, _) => { lock (urls) urls.Add(u); if (fail) throw new HttpRequestException("нет сети"); return Task.FromResult(u.Contains("geocoding") ? SampleSearch : SampleForecast); };
            PanelHub.TestWatched = () => watch.ToArray();
            lock (Gate) { json = null; fetchedAt = failedAt = 0; running = false; }
            Hook();
            bool Until(Func<bool> f, int ms = 3000) { long t = Environment.TickCount64 + ms; while (Environment.TickCount64 < t) { if (f()) return true; Thread.Sleep(20); } return f(); }

            var parsed = Parse("Казань", SampleForecast);
            Check("разбор: −4°, снег (73), ветер 6 м/с, ночь", parsed.Contains("\"t\":-4") && parsed.Contains("\"code\":73") && parsed.Contains("\"wind\":6") && parsed.Contains("\"day\":false"));
            Check("на 3 часа вперёд шагом 3 ч: 00, 03, 06", parsed.Contains("{\"h\":\"00\",\"t\":-5,\"code\":71") && parsed.Contains("\"h\":\"03\"") && parsed.Contains("\"h\":\"06\"") && !parsed.Contains("\"h\":\"09\""));
            var found = Search("Казань").GetAwaiter().GetResult();
            Check("поиск города: два варианта с областью", found.Count == 2 && found[0].Region == "Татарстан" && Math.Abs(found[0].Lat - 55.78874) < 1e-6);
            Check("в поиске уходит только название", urls.Count == 1 && urls[0].Contains("name=%D0%9A%D0%B0%D0%B7%D0%B0%D0%BD%D1%8C") && !urls[0].Contains("latitude"));
            urls.Clear();
            Check("плитка не видна — запросов нет", urls.Count == 0);
            watch.Add(Topic);
            PanelHub.TestRaiseWatched();
            Thread.Sleep(150);
            Check("город не выбран — без запросов", urls.Count == 0);
            SetCity(found[0]);
            Check("город выбран при видимой плитке — сразу прогноз", Until(() => { lock (Gate) return json != null; }) && urls.Count == 1);
            Check("в прогнозе — только координаты города", urls[0].Contains("latitude=55.7887") && urls[0].Contains("longitude=49.1221") && !urls[0].Contains("name="));
            watch.Clear(); PanelHub.TestRaiseWatched();
            watch.Add(Topic); PanelHub.TestRaiseWatched();
            Thread.Sleep(150);
            Check("снова видна через минуту — не запрашивает (данные моложе 30 мин)", urls.Count == 1);
            lock (Gate) fetchedAt = Environment.TickCount64 - PeriodMs - 1;
            watch.Clear(); PanelHub.TestRaiseWatched();
            watch.Add(Topic); PanelHub.TestRaiseWatched();
            Check("данные старше 30 мин — новый запрос", Until(() => urls.Count == 2));
            fail = true;
            Until(() => Volatile.Read(ref busy) == 0 && Volatile.Read(ref again) == 0);
            Fetch().GetAwaiter().GetResult();
            Check("ошибка — повтор через 5 мин (таймер переставлен)", failedAt != 0);
            string kept;
            lock (Gate) kept = json;
            Check("сеть пропала — прошлый прогноз остаётся", kept != null && kept.Contains("\"city\":\"Казань\""));
            watch.Clear(); PanelHub.TestRaiseWatched();
            int u0 = urls.Count;
            Fetch().GetAwaiter().GetResult();
            Check("плитка не видна — Fetch ничего не запрашивает", urls.Count == u0 && !running);
            // Город сменили, пока шёл запрос: после ответа — сразу запрос по новому городу.
            fail = false;
            watch.Add(Topic); PanelHub.TestRaiseWatched();
            var gate = new TaskCompletionSource<string>();
            Http = (u, _) => { lock (urls) urls.Add(u); return u.Contains("latitude=51.1") ? Task.FromResult(SampleForecast) : gate.Task; };
            int u1 = urls.Count;
            var first = Task.Run(Fetch);
            Until(() => urls.Count > u1);
            SetCity(found[1]);
            gate.SetResult(SampleForecast);
            first.Wait(3000);
            Check("город сменили во время запроса — новый запрос по новому городу", Until(() => urls.Any(u => u.Contains("latitude=51.1"))) && Until(() => { lock (Gate) return json != null; }));
            watch.Clear(); PanelHub.TestRaiseWatched();
            SetCity(null);
            Check("город убран", City() == null);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            (Http, TestSettings, PeriodMs) = keep;
            PanelHub.TestWatched = keepWatched;
            PanelHub.TestRaiseWatched();
            lock (Gate) { json = null; jsonCity = ""; fetchedAt = failedAt = 0; }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}

/// <summary>
/// Ночной режим панели (макет подключение.html, «Ночной режим»): плитки гаснут до чёрного, остаются тонкие края, цифры — на 60 %
/// яркости; рисунок раз в 3 минуты сдвигается на 2 px против выгорания. Включается вручную или по расписанию — в разделе «Телефон»
/// на ПК; автозатемнение через 10 минут без касаний выключено по умолчанию. Считает сам телефон по своим часам: ПК только
/// передаёт настройку (state.night и patch «night» при изменении), таймеров на ПК нет.
/// </summary>
public static class PanelNight
{
    public const string KMode = "panel.night.mode", KFrom = "panel.night.from", KTo = "panel.night.to", KDim = "panel.night.dim";
    public const string Off = "off", On = "on", Schedule = "sched";

    public sealed record Prefs(string Mode, string From, string To, bool Dim);

    public static Prefs Get()
    {
        var s = PanelWeather.Settings();
        string mode = s?.Get(KMode) is Off or On or Schedule ? s.Get(KMode) : Off;
        return new Prefs(mode, Hhmm(s?.Get(KFrom), "23:00"), Hhmm(s?.Get(KTo), "08:00"), s?.GetBool(KDim) == true);
    }

    /// <summary>Для телефона: режим, с какого и до какого времени, автозатемнение.</summary>
    public static object Data() { var p = Get(); return new { mode = p.Mode, from = p.From, to = p.To, dim = p.Dim }; }

    public static void Save(Prefs p)
    {
        var s = PanelWeather.Settings();
        if (s == null || p == null) return;
        var cur = Get();          // неверное время — остаётся прежнее
        s.Set(KMode, p.Mode is Off or On or Schedule ? p.Mode : Off);
        s.Set(KFrom, Hhmm(p.From, cur.From)); s.Set(KTo, Hhmm(p.To, cur.To));
        s.SetBool(KDim, p.Dim);
        if (PanelWeather.TestSettings == null) s.Save();
        PanelHub.Notice("night", Data());
    }

    /// <summary>«7:5», «07:05», «7.05» → «07:05»; не время — запасное.</summary>
    internal static string Hhmm(string v, string fallback)
    {
        var parts = (v ?? "").Trim().Replace('.', ':').Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m) && h is >= 0 and <= 23 && m is >= 0 and <= 59) return $"{h:00}:{m:00}";
        return fallback;
    }

    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }
        var keep = PanelWeather.TestSettings;
        try
        {
            PanelWeather.TestSettings = new AppSettings();
            var d = Get();
            Check("по умолчанию: выключен, 23:00–08:00, без автозатемнения", d.Mode == Off && d.From == "23:00" && d.To == "08:00" && !d.Dim);
            Save(new Prefs(Schedule, "22.30", "7:5", false));
            d = Get();
            Check("расписание сохраняется, время приводится к ЧЧ:ММ", d.Mode == Schedule && d.From == "22:30" && d.To == "07:05");
            Save(new Prefs("всегда", "25:00", "x", true));
            d = Get();
            Check("чужой режим — выключен, неверное время — прежнее", d.Mode == Off && d.From == "22:30" && d.To == "07:05" && d.Dim);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally { PanelWeather.TestSettings = keep; }
        return fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails);
    }
}
