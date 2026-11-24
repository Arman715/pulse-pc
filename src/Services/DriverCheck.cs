using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PulsePC.Services;

/// <summary>Устройство с установленным драйвером — как его знает Windows.</summary>
public sealed class DriverDevice
{
    public string Name = "", Provider = "", Class = "", Version = "", Instance = "";
    public DateTime? Date;
    /// <summary>Коды устройства, от точного к общему: «PCI\VEN_8086&amp;DEV_7A70&amp;SUBSYS_…».</summary>
    public List<string> Ids = new();
}

public enum DriverState { Newer, CheckYourself, Ok }

/// <summary>Строка раздела «Драйверы».</summary>
public sealed class DriverItem
{
    public string Name = "", Kind = "", Source = "", Installed = "", Latest = "", LatestNote = "", Url = "", LinkText = "", Why = "";
    public DateTime? InstalledDate, LatestDate;
    public DriverState State;
}

/// <summary>Предложение Центра обновления Windows.</summary>
public sealed class WindowsOffer
{
    public string Title { get; set; } = "";
    public string Version { get; set; } = "";
    public string Model { get; set; } = "";
    public string HardwareId { get; set; } = "";
    public DateTime? Date { get; set; }
}

/// <summary>Подходящая этому компьютеру запись каталога Intel.</summary>
public sealed class IntelEntry
{
    public string Pattern { get; set; } = "";
    public string Version { get; set; } = "";
    public string Category { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime? Date { get; set; }
}

/// <summary>Ответы каталогов; сохраняются, чтобы не спрашивать чаще раза в сутки. Установленные версии читаются каждый раз заново.</summary>
public sealed class DriverCatalog
{
    public DateTime At { get; set; }
    public List<WindowsOffer> Windows { get; set; } = new();
    public List<IntelEntry> Intel { get; set; } = new();
    public string AmdVersion { get; set; } = "";
    public DateTime? AmdDate { get; set; }
    public string AmdUrl { get; set; } = "";
    /// <summary>Почему источник не ответил; пусто — ответил или не нужен.</summary>
    public string WindowsError { get; set; } = "";
    public string IntelError { get; set; } = "";
    public string AmdError { get; set; } = "";
}

/// <summary>
/// «Драйверы»: сверка установленных драйверов с официальными каталогами. Центр обновления Windows (через его же службу, только поиск),
/// каталог Intel Driver &amp; Support Assistant (сопоставление по коду устройства — на этом компьютере), сервис NVIDIA (VersionCheck),
/// страница драйверов AMD. Программа ничего не скачивает и не ставит: показывает версии и даёт ссылку на официальную страницу.
/// Из файлов каталога Intel читается только список (JSON), программы из него не запускаются.
/// </summary>
public static class DriverCheck
{
    public const string SectionTitle = "Драйверы";
    private const string IntelFeed = "https://dsadata.intel.com/data/en";
    private const int MaxBytes = 4 << 20;
    public static bool Checking { get; private set; }
    public static event Action Changed;
    private static readonly SemaphoreSlim gate = new(1, 1);

    private static readonly HttpClient http = Client();
    private static HttpClient Client()
    {
        // Перенаправления выключены: ответ принимается только с того адреса, который спросили.
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PulsePC/" + Installer.Version);
        return c;
    }

    // ================================================================== сохранённый ответ

    private static string CatalogFile => Path.Combine(SessionStore.Folder, "drivers.json");
    private static DriverCatalog cached;

    public static DriverCatalog Cached()
    {
        if (cached != null) return cached;
        try
        {
            if (File.Exists(CatalogFile)) cached = Clean(JsonSerializer.Deserialize<DriverCatalog>(File.ReadAllText(CatalogFile)));
        }
        catch { }
        return cached;
    }

    /// <summary>Файл мог поправить кто угодно: пустые списки и строки — не ошибка.</summary>
    private static DriverCatalog Clean(DriverCatalog c)
    {
        if (c == null) return null;
        c.Windows = (c.Windows ?? new()).Where(x => x != null).ToList();
        c.Intel = (c.Intel ?? new()).Where(x => x is { Pattern: not null, Version: not null, Url: not null }).ToList();
        foreach (var o in c.Windows) { o.Title ??= ""; o.Version ??= ""; o.Model ??= ""; o.HardwareId ??= ""; }
        c.AmdVersion ??= ""; c.AmdUrl ??= ""; c.WindowsError ??= ""; c.IntelError ??= ""; c.AmdError ??= "";
        return c;
    }

    /// <summary>Все источники ответили.</summary>
    public static bool Complete(DriverCatalog c) => c != null && c.WindowsError == "" && c.IntelError == "" && c.AmdError == "";

    public static bool Auto(AppSettings s) => s.GetBool("drivers.auto", true);
    public static bool Due() => Cached() is not { } c || (DateTime.Now - c.At).TotalHours >= (Complete(c) ? 23 : 1) || c.At > DateTime.Now.AddMinutes(5);

    /// <summary>Спросить все каталоги. Вызывать в фоне: поиск Центра обновления занимает до минуты.</summary>
    public static void Check(AppSettings s)
    {
        if (!gate.Wait(0)) { if (gate.Wait(150000)) gate.Release(); return; }
        Checking = true;
        try
        {
            var devices = Installed();
            var old = Cached();
            var c = new DriverCatalog { At = DateTime.Now };
            var nvidia = Task.Run(() => { try { VersionCheck.Check(s, driver: true, app: false); } catch (Exception ex) { Log.Error("драйвер NVIDIA", ex); } });
            var win = Task.Run(() => SearchWindows(out string e) is var r && r != null ? (r, "") : (null, e));
            var intel = Task.Run(() => QueryIntel(devices, out string e) is var r && r != null ? (r, "") : (null, e));
            var amd = Task.Run(() => QueryAmd(devices));
            Task.WaitAll(nvidia, win, intel, amd);
            // Источник не ответил — остаётся его прежний ответ, а причина показывается.
            c.Windows = win.Result.Item1 ?? old?.Windows ?? new(); c.WindowsError = win.Result.Item2;
            c.Intel = intel.Result.Item1 ?? old?.Intel ?? new(); c.IntelError = intel.Result.Item2;
            (c.AmdVersion, c.AmdDate, c.AmdUrl, c.AmdError) = amd.Result;
            if (c.AmdError != "" && old != null) (c.AmdVersion, c.AmdDate, c.AmdUrl) = (old.AmdVersion, old.AmdDate, old.AmdUrl);
            cached = c;
            try { Directory.CreateDirectory(SessionStore.Folder); AtomicFile.WriteAllText(CatalogFile, JsonSerializer.Serialize(c)); } catch (Exception ex) { Log.Error("drivers.json", ex); }
        }
        catch (Exception ex) { Log.Error("проверка драйверов", ex); }
        finally
        {
            Checking = false;
            gate.Release();
            try { Changed?.Invoke(); } catch { }
        }
    }

    // ================================================================== Центр обновления Windows

    /// <summary>Драйверы, которые Windows считает подходящими и ещё не поставила. Только поиск; прав администратора не нужно.</summary>
    private static List<WindowsOffer> SearchWindows(out string error)
    {
        error = "";
        List<WindowsOffer> list = null;
        string err = "";
        var t = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (type == null) { err = "служба Центра обновления недоступна"; return; }
                dynamic session = Activator.CreateInstance(type);
                session.ClientApplicationID = "PulsePC";
                dynamic found = session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
                var l = new List<WindowsOffer>();
                foreach (dynamic u in found.Updates)
                {
                    try
                    {
                        string title = (string)u.Title ?? "";
                        DateTime? date = null;
                        try { date = (DateTime)u.DriverVerDate; } catch { }
                        l.Add(new WindowsOffer { Title = title, Version = VersionFromTitle(title), Model = (string)u.DriverModel ?? "", HardwareId = (string)u.DriverHardwareID ?? "", Date = date });
                    }
                    catch { }
                }
                Volatile.Write(ref list, l);
            }
            catch (COMException ex) { err = WindowsErrorText(ex.HResult); }
            catch (Exception ex) { err = ex.Message; }
        }) { IsBackground = true, Name = "drivers-wua" };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        if (!t.Join(120000)) { error = "Центр обновления не ответил за две минуты"; return null; }
        error = err;
        return Volatile.Read(ref list);
    }

    internal static string WindowsErrorText(int hr) => unchecked((uint)hr) switch
    {
        0x80070422 => "служба Центра обновления выключена",
        0x8024402C or 0x80072EE2 or 0x80072EE7 or 0x80072EFD or 0x80072EFE => "нет связи с Центром обновления",
        0x8024002E => "обновлениями управляет организация",
        _ => "Центр обновления ответил ошибкой " + unchecked((uint)hr).ToString("X8"),
    };

    /// <summary>«… Driver Update (1.0.4.55794)» или «Realtek - Net - 10.80.20» → версия.</summary>
    internal static string VersionFromTitle(string title)
    {
        var m = Regex.Match(title ?? "", @"\((\d+(?:\.\d+){1,4})\)\s*$");
        if (!m.Success) m = Regex.Match(title ?? "", @"[-–]\s*(\d+(?:\.\d+){1,4})\s*$");
        return m.Success ? m.Groups[1].Value : "";
    }

    // ================================================================== каталог Intel

    private static byte[] Get(string url, out string error)
    {
        error = "";
        try
        {
            using var cts = new CancellationTokenSource(25000);
            using var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode) { error = L.F("ответ {0}", (int)resp.StatusCode); return null; }
            using var s = resp.Content.ReadAsStream(cts.Token);
            using var ms = new MemoryStream();
            var buf = new byte[65536];
            int n;
            while ((n = s.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult()) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > MaxBytes) { error = "слишком большой ответ"; return null; }
            }
            return ms.ToArray();
        }
        catch (OperationCanceledException) { error = "не ответил вовремя"; return null; }
        catch (Exception ex) { error = ex is HttpRequestException ? "нет связи" : ex.Message; return null; }
    }

    private static List<IntelEntry> QueryIntel(List<DriverDevice> devices, out string error)
    {
        error = "";
        if (!devices.Any(d => d.Ids.Any(i => i.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) || i.Contains("VID_8087", StringComparison.OrdinalIgnoreCase)))) return new();
        var zip = Get(IntelFeed, out error);
        if (zip == null) return null;
        try
        {
            using var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            return ParseIntel(ReadEntry(z, "software-configurations.json"), ReadEntry(z, "os.json"), devices, Environment.OSVersion.Version.Build);
        }
        catch (Exception ex) { Log.Error("каталог Intel", ex); error = "каталог изменился, программа его не поняла"; return null; }
    }

    private static string ReadEntry(ZipArchive z, string name)
    {
        var e = z.GetEntry(name) ?? throw new InvalidDataException(name);
        if (e.Length > 16 << 20) throw new InvalidDataException(name);      // распаковывается только список, не больше 16 МБ
        using var r = new StreamReader(e.Open(), Encoding.UTF8, true);
        var buf = new char[16 << 20];
        int n = r.ReadBlock(buf, 0, buf.Length);
        return new string(buf, 0, n);
    }

    /// <summary>Записи каталога для устройств этого компьютера и этой Windows. Чистая функция (самопроверка).</summary>
    internal static List<IntelEntry> ParseIntel(string config, string osList, List<DriverDevice> devices, int build)
    {
        // Какие обозначения Windows у Intel подходят этой сборке (64 бита).
        var os = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "windows-10-64" };
        using (var j = JsonDocument.Parse(osList))
            foreach (var arr in j.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array))
                foreach (var o in arr.Value.EnumerateArray())
                    if (Str(o, "DsaId") is { Length: > 0 } id && id.EndsWith("-64") && Num(o, "BuildMin") is int min && build >= min && (Num(o, "BuildMax") is not int max || build <= max))
                        os.Add(id);
        os.Add(build >= 22000 ? "windows-11-64" : "windows-10-64");
        var res = new List<IntelEntry>();
        var tails = devices.SelectMany(d => d.Ids).Select(Tail).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        using var doc = JsonDocument.Parse(config);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("IsBeta", out var beta) && beta.ValueKind == JsonValueKind.True) continue;
            string url = Str(e, "Url");
            if (!SafeUrl(url)) continue;
            if (!e.TryGetProperty("Components", out var comps) || comps.ValueKind != JsonValueKind.Array) continue;
            foreach (var c in comps.EnumerateArray())
            {
                string ver = Str(c, "Version"), cat = Str(c, "Category");
                // Сравнивать можно только версии драйверов, которые Intel сама сравнивает как есть (без масок).
                if (ver == "" || Str(c, "DetectionType") != "Default" || Str(c, "VersionComparisonMask") != "" || Str(c, "VersionDisplayMask") != "") continue;
                if (cat is not ("LAN" or "Wireless" or "Bluetooth" or "Graphics")) continue;
                if (c.TryGetProperty("OperatingSystemOverrides", out var ov) && ov.ValueKind == JsonValueKind.Array && ov.GetArrayLength() > 0)
                { if (!ov.EnumerateArray().Any(x => os.Contains(x.GetString() ?? ""))) continue; }
                else if (!FilesFit(e, os)) continue;
                if (!c.TryGetProperty("DetectionValues", out var dv) || dv.ValueKind != JsonValueKind.Array) continue;
                foreach (var v in dv.EnumerateArray())
                {
                    string p = v.GetString() ?? "";
                    if (p.Length < 12 || !tails.Any(t => Fits(p, t))) continue;
                    DateTime? date = DateTime.TryParse(Str(e, "DisplayReleaseDate"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? d.Date : null;
                    res.Add(new IntelEntry { Pattern = p, Version = ver, Category = cat, Url = url, Date = date });
                }
            }
        }
        return res;
    }

    private static bool FilesFit(JsonElement e, HashSet<string> os) =>
        e.TryGetProperty("Files", out var f) && f.ValueKind == JsonValueKind.Array && f.EnumerateArray().Any(x =>
            x.TryGetProperty("OperatingSystems", out var o) && o.ValueKind == JsonValueKind.Array && o.EnumerateArray().Any(y => os.Contains(y.GetString() ?? "")));

    private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static int? Num(JsonElement e, string n) => !e.TryGetProperty(n, out var v) ? null
        : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out int k) ? k : null;

    /// <summary>«PCI\VEN_8086&amp;DEV_7A70» → «VEN_8086&amp;DEV_7A70».</summary>
    internal static string Tail(string id) { int i = (id ?? "").LastIndexOf('\\'); return i < 0 ? id ?? "" : id[(i + 1)..]; }

    /// <summary>Код устройства подходит под запись каталога («*» — что угодно), целиком.</summary>
    internal static bool Fits(string pattern, string tail) =>
        pattern.Contains('*') ? Regex.IsMatch(tail, "^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase)
                              : pattern.Equals(tail, StringComparison.OrdinalIgnoreCase);

    // ================================================================== AMD

    /// <summary>Страница драйверов Radeon по серии видеокарты. Пусто — серия не RX 5000–9000 (там другая ветка драйверов).</summary>
    internal static string AmdPage(string gpu)
    {
        var m = Regex.Match(gpu ?? "", @"Radeon\s*(?:\(TM\)\s*)?RX\s*([5679])0?\d{2,3}\b", RegexOptions.IgnoreCase);
        if (!m.Success || !Regex.IsMatch(gpu, @"RX\s*\d{4}", RegexOptions.IgnoreCase)) return "";
        string model = m.Groups[1].Value switch { "5" => "radeon-rx-5000-series/amd-radeon-rx-5700-xt", "6" => "radeon-rx-6000-series/amd-radeon-rx-6800-xt", "7" => "radeon-rx-7000-series/amd-radeon-rx-7800-xt", _ => "radeon-rx-9000-series/amd-radeon-rx-9070-xt" };
        return "https://www.amd.com/en/support/downloads/drivers.html/graphics/radeon-rx/" + model + ".html";
    }

    private static (string Version, DateTime? Date, string Url, string Error) QueryAmd(List<DriverDevice> devices)
    {
        string url = devices.Where(d => d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase)).Select(d => AmdPage(d.Name)).FirstOrDefault(u => u != "") ?? "";
        if (url == "") return ("", null, "", "");
        var page = Get(url, out string error);
        if (page == null) return ("", null, url, error);
        var (v, date) = ParseAmd(Encoding.UTF8.GetString(page));
        return (v, date, url, v == "" ? "страница изменилась, программа её не поняла" : "");
    }

    /// <summary>«Adrenalin 26.11.2 WHQL (Recommended)» и дата рядом. Чистая функция (самопроверка).</summary>
    internal static (string Version, DateTime? Date) ParseAmd(string html)
    {
        string text = Regex.Replace(Regex.Replace(html ?? "", "<[^>]*>", " "), @"\s+", " ");
        var m = Regex.Match(text, @"Adrenalin\s+(\d{2}\.\d{1,2}(?:\.\d{1,2})?)\s+WHQL.{0,80}?Release Date\s+(\d{4}-\d{2}-\d{2})", RegexOptions.IgnoreCase);
        if (!m.Success) return ("", null);
        return (m.Groups[1].Value, DateTime.TryParseExact(m.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null);
    }

    // ================================================================== ссылки

    /// <summary>Открываются только официальные сайты (ответы каталогов хранятся в файле, который может поправить любая программа).</summary>
    internal static bool SafeUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.UserInfo == "" &&
        new[] { "intel.com", "amd.com", "nvidia.com", "realtek.com" }.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public const string WindowsUpdates = "ms-settings:windowsupdate-optionalupdates";

    // ================================================================== итог

    /// <summary>Версия новее? Пустые и непохожие на версию не сравниваются.</summary>
    internal static bool Newer(string latest, string installed) =>
        Regex.IsMatch(latest ?? "", @"^\d+(\.\d+)+") && Regex.IsMatch(installed ?? "", @"^\d+(\.\d+)+") && VersionCheck.CompareVersions(latest, installed) > 0;

    /// <summary>Строки раздела: установленное — сейчас, последнее — из сохранённых ответов каталогов. В сеть не ходит.</summary>
    public static List<DriverItem> Build(List<DriverDevice> devices, DriverCatalog c, GpuDriverInfo gpu, DriverStatus nvidia, BiosInfo bios)
    {
        c ??= new DriverCatalog();
        var res = new List<DriverItem>();
        var usedOffers = new HashSet<WindowsOffer>();
        string boardUrl = Regex.Replace(bios?.PageUrl ?? "", "#.*$", "");
        string board = bios == null || bios.Maker == "" ? L.T("платы") : bios.Laptop ? bios.Maker : L.F("платы {0}", bios.Maker);
        // Пакет NVIDIA ставит и звук HDMI, и виртуальные устройства: это один драйвер, показывается одной строкой видеокарты.
        var groups = devices.Where(d => Interesting(d, c)).GroupBy(d => (d.Provider.ToLowerInvariant(), d.Class.ToLowerInvariant(), d.Version, CleanName(d.Name).ToLowerInvariant())).ToList();
        foreach (var g in groups)
        {
            var d = g.First();
            var ids = g.SelectMany(x => x.Ids).ToList();
            string cls = d.Class.ToLowerInvariant();
            var it = new DriverItem { Name = CleanName(d.Name), Kind = KindText(d), Installed = d.Version, InstalledDate = RealDate(d.Date), State = DriverState.Ok };

            // Видеокарта: NVIDIA и AMD называют версии по-своему.
            if (cls == "display")
            {
                bool isMain = gpu != null && d.Version == gpu.RawVersion && CleanName(gpu.Name) == it.Name;
                string vendor = GpuVendors.FromPnp(d.Ids.FirstOrDefault() ?? "") ?? "";
                if (vendor == "NVIDIA")
                {
                    it.Installed = GpuDriver.FriendlyVersion("NVIDIA", d.Version);
                    it.Source = "NVIDIA"; it.LinkText = L.T("Страница NVIDIA"); it.Url = GpuDriver.DownloadUrl("NVIDIA");
                    if (isMain && nvidia is { Checked: true })
                    {
                        if (nvidia.Newer)
                        {
                            it.State = DriverState.Newer; it.Latest = nvidia.Latest.Version; it.LatestDate = nvidia.Latest.Date;
                            it.LatestNote = nvidia.Latest.Beta ? L.T("бета") : "";
                            if (SafeUrl(nvidia.Latest.DetailsUrl)) it.Url = nvidia.Latest.DetailsUrl;
                        }
                    }
                    else if (isMain) { it.State = DriverState.CheckYourself; it.Why = nvidia is { Error: not "" } ? L.F("Сервис NVIDIA не ответил: {0}.", L.T(nvidia.Error)) : ""; }
                    res.Add(it);
                    continue;
                }
                if (vendor == "AMD")
                {
                    it.Source = "AMD"; it.LinkText = L.T("Страница AMD"); it.Url = SafeUrl(c.AmdUrl) ? c.AmdUrl : GpuDriver.DownloadUrl("AMD");
                    if (isMain && gpu.Version.StartsWith("Adrenalin ")) it.Installed = gpu.Version["Adrenalin ".Length..];
                    if (isMain && c.AmdVersion != "" && gpu.Version.StartsWith("Adrenalin "))
                    {
                        if (Newer(c.AmdVersion, it.Installed)) { it.State = DriverState.Newer; it.Latest = c.AmdVersion; it.LatestDate = c.AmdDate; }
                    }
                    else it.State = DriverState.CheckYourself;
                    res.Add(it);
                    continue;
                }
            }

            // Каталог Intel: самая новая из подходящих записей.
            var intel = c.Intel.Where(e => SafeUrl(e.Url) && ids.Any(i => Fits(e.Pattern, Tail(i)))).OrderByDescending(e => e.Version, Comparer<string>.Create(VersionCheck.CompareVersions)).FirstOrDefault();
            if (intel != null)
            {
                it.Source = L.T("каталог Intel"); it.LinkText = L.T("Страница Intel"); it.Url = intel.Url;
                if (Newer(intel.Version, d.Version)) { it.State = DriverState.Newer; it.Latest = intel.Version; it.LatestDate = intel.Date; }
            }
            // Центр обновления Windows: предложение для этого устройства.
            foreach (var o in c.Windows.Where(o => ids.Any(i => i.Equals(o.HardwareId, StringComparison.OrdinalIgnoreCase))))
            {
                usedOffers.Add(o);
                if (!Newer(o.Version, d.Version) || it.State == DriverState.Newer && !Newer(o.Version, it.Latest)) continue;
                it.State = DriverState.Newer; it.Latest = o.Version; it.LatestDate = RealDate(o.Date);
                it.Source = L.T("Центр обновления Windows"); it.Url = WindowsUpdates; it.LinkText = L.T("Открыть обновления");
            }
            if (it.State == DriverState.Newer)
            {
                if (it.InstalledDate is DateTime was && (DateTime.Today - was).TotalDays > 730)
                    it.Why = cls == "net" ? L.T("Драйверу больше двух лет. Если сеть обрывается или теряет скорость, начните с него.")
                        : cls == "bluetooth" ? L.T("Драйверу больше двух лет. Если Bluetooth обрывается, начните с него.")
                        : L.T("Драйверу больше двух лет.");
                if (bios is { Laptop: true } && cls == "display") it.Why = L.T("У ноутбука надёжнее драйвер с сайта его производителя.");
                res.Add(it);
                continue;
            }
            if (intel == null && SelfCheck(d) is string why)
            {
                it.State = DriverState.CheckYourself; it.Source = L.T(why);
                bool realtekNet = cls == "net" && d.Provider.Contains("Realtek", StringComparison.OrdinalIgnoreCase);
                it.Url = realtekNet ? "https://www.realtek.com/Download/List?cate_id=584" : boardUrl != "" ? boardUrl : bios?.SearchUrl ?? "";
                it.LinkText = realtekNet ? L.T("Страница Realtek") : boardUrl != "" ? L.F("Страница {0}", board) : L.T("Найти в интернете");
            }
            else if (it.Source == "") it.Source = c.WindowsError == "" && c.At > DateTime.MinValue ? L.T("Центр обновления новее не предлагает") : L.T("Центр обновления не ответил");
            res.Add(it);
        }

        // Чипсет: десятки устройств одного пакета — одной строкой (версия самой заметной части).
        var chip = devices.Where(IsChipset).OrderByDescending(d => d.Name.Contains("Management Engine Interface", StringComparison.OrdinalIgnoreCase)).ThenByDescending(d => d.Date).FirstOrDefault(d => RealDate(d.Date) != null);
        if (chip != null)
        {
            bool amd = chip.Provider.Contains("AMD", StringComparison.OrdinalIgnoreCase) || chip.Provider.Contains("Advanced Micro", StringComparison.OrdinalIgnoreCase);
            res.Add(new DriverItem
            {
                Name = amd ? L.T("Чипсет AMD") : L.T("Чипсет и Intel Management Engine"), Kind = L.T("чипсет"), Installed = chip.Version, InstalledDate = RealDate(chip.Date), State = DriverState.CheckYourself,
                Source = amd ? L.T("пакет для чипсета — на сайте AMD") : L.T("версию для платы публикует её производитель"),
                Url = amd ? GpuDriver.DownloadUrl("AMD") : boardUrl != "" ? boardUrl : bios?.SearchUrl ?? "",
                LinkText = amd ? L.T("Страница AMD") : boardUrl != "" ? L.F("Страница {0}", board) : L.T("Найти в интернете"),
            });
        }
        // Предложения Windows для устройств, которых сейчас нет (например, отключённый телефон).
        foreach (var o in c.Windows.Where(o => !usedOffers.Contains(o)))
        {
            var d = devices.FirstOrDefault(x => x.Ids.Any(i => i.Equals(o.HardwareId, StringComparison.OrdinalIgnoreCase)));
            if (d != null && !Newer(o.Version, d.Version)) continue;
            res.Add(new DriverItem { Name = o.Model != "" ? o.Model : o.Title, Kind = d == null ? L.T("устройство сейчас не подключено") : KindText(d), Source = L.T("Центр обновления Windows"), Installed = d?.Version ?? "", InstalledDate = RealDate(d?.Date),
                Latest = o.Version, LatestDate = RealDate(o.Date), State = DriverState.Newer, Url = WindowsUpdates, LinkText = L.T("Открыть обновления") });
        }
        return res.OrderBy(i => i.State).ThenBy(i => i.Installed == "").ThenBy(i => i.Kind != L.T("видеокарта")).ThenBy(i => i.Kind != "Wi-Fi").ThenBy(i => i.Name).ToList();
    }

    /// <summary>Показывать ли устройство: драйвер не от Microsoft и устройство настоящее, либо Windows предлагает для него новый.</summary>
    private static bool Interesting(DriverDevice d, DriverCatalog c)
    {
        if (c.Windows.Any(o => d.Ids.Any(i => i.Equals(o.HardwareId, StringComparison.OrdinalIgnoreCase)) && Newer(o.Version, d.Version))) return true;
        if (d.Provider == "" || d.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return false;
        if (Regex.IsMatch(d.Instance, @"^(ROOT|SWD|SWC|SW|HTREE|UMB|\{)", RegexOptions.IgnoreCase)) return false;
        if (d.Provider.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase)) return d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase);
        if (d.Provider.StartsWith("Advanced Micro", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(d.Name, "High Definition Audio", RegexOptions.IgnoreCase)) return false;   // ставится вместе с Adrenalin
        return !IsChipset(d) && RealDate(d.Date) != null;
    }

    private static bool IsChipset(DriverDevice d) =>
        d.Class.Equals("System", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(d.Provider, @"^(Intel|AMD|Advanced Micro)", RegexOptions.IgnoreCase);

    /// <summary>Почему версию нужно сверить самому; null — не нужно.</summary>
    private static string SelfCheck(DriverDevice d)
    {
        bool realtek = d.Provider.Contains("Realtek", StringComparison.OrdinalIgnoreCase);
        return d.Class.ToLowerInvariant() switch
        {
            "media" when realtek => "версию для платы публикует её производитель",
            "net" when realtek => "на сайте Realtek нумерация для разных вариантов отличается",
            "net" when Regex.IsMatch(d.Provider, "MediaTek|Qualcomm|Killer|Marvell|Aquantia|Broadcom", RegexOptions.IgnoreCase) => "версию для платы публикует её производитель",
            "bluetooth" when Regex.IsMatch(d.Provider, "Realtek|MediaTek|Qualcomm|Broadcom", RegexOptions.IgnoreCase) => "версию для платы публикует её производитель",
            _ => null,
        };
    }

    private static string KindText(DriverDevice d) => d.Class.ToLowerInvariant() switch
    {
        "display" => L.T("видеокарта"),
        "net" => Regex.IsMatch(d.Name, "Wi-?Fi|Wireless|WLAN|802\\.11", RegexOptions.IgnoreCase) ? "Wi-Fi" : L.T("сетевая карта"),
        "bluetooth" => "Bluetooth",
        "media" => L.T("звук"),
        "audioprocessingobject" => L.T("обработка звука"),
        "hidclass" or "mouse" or "keyboard" => L.T("клавиатура, мышь, геймпад"),
        "system" => L.T("системное устройство"),
        "usb" or "usbdevice" => "USB",
        "diskdrive" or "hdc" or "scsiadapter" => L.T("накопители"),
        "monitor" => L.T("монитор"),
        "printer" => L.T("принтер"),
        _ => L.T("устройство"),
    };

    internal static string CleanName(string n) => Regex.Replace(Regex.Replace(n ?? "", @"\((R|TM|C)\)|[®™]", "", RegexOptions.IgnoreCase), @"\s+", " ").Trim();

    /// <summary>У части драйверов дата условная (1968, 2006) — такая не показывается.</summary>
    internal static DateTime? RealDate(DateTime? d) => d is DateTime x && x.Year >= 2010 && x <= DateTime.Today.AddDays(400) ? x.Date : null;

    /// <summary>Список для буфера обмена.</summary>
    public static string AsText(IEnumerable<DriverItem> items)
    {
        var sb = new StringBuilder();
        foreach (var g in items.GroupBy(i => i.State))
        {
            sb.AppendLine(g.Key == DriverState.Newer ? L.T("Есть новее") : g.Key == DriverState.CheckYourself ? L.T("Сверьте сами") : L.T("Новее в каталогах нет"));
            foreach (var i in g) sb.AppendLine($"  {i.Name} ({i.Kind}): {(i.Installed == "" ? "—" : i.Installed)}{(i.InstalledDate is DateTime d ? ", " + d.ToString("d", L.Culture) : "")}{(i.Latest != "" ? " → " + i.Latest + (i.LatestDate is DateTime l ? ", " + l.ToString("d", L.Culture) : "") : "")}{(i.Source != "" ? " · " + i.Source : "")}");
        }
        return sb.ToString();
    }

    // ================================================================== установленные драйверы (только чтение)

    public static List<DriverDevice> Installed()
    {
        var list = new List<DriverDevice>();
        IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, 0x2 | 0x4);       // подключённые устройства всех классов
        if (set == new IntPtr(-1)) return list;
        try
        {
            for (uint i = 0; ; i++)
            {
                var info = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref info)) break;
                string ver = Text(set, ref info, DriverKey, 3);
                if (ver == "") continue;
                string name = Text(set, ref info, DeviceKey, 14);
                if (name == "") name = Text(set, ref info, DeviceKey, 2);
                var sb = new StringBuilder(512);
                var d = new DriverDevice
                {
                    Name = name, Version = ver, Provider = Text(set, ref info, DriverKey, 9), Class = Text(set, ref info, DeviceKey, 9),
                    Instance = SetupDiGetDeviceInstanceId(set, ref info, sb, sb.Capacity, out _) ? sb.ToString() : "",
                };
                // Для видеокарты и сети название из драйвера точнее «понятного имени» с номером (#2).
                string desc = Text(set, ref info, DeviceKey, 2);
                if (desc != "" && Regex.IsMatch(name, @"#\d+$")) d.Name = desc;
                var raw = Raw(set, ref info, DriverKey, 2, out uint type);
                if (raw != null && type == 0x10 && raw.Length >= 8) try { d.Date = DateTime.FromFileTimeUtc(BitConverter.ToInt64(raw, 0)).Date; } catch { }
                raw = Raw(set, ref info, DeviceKey, 3, out type);
                if (raw != null && type == 0x2012) d.Ids = Encoding.Unicode.GetString(raw).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
                list.Add(d);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    private static readonly Guid DriverKey = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), DeviceKey = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    private static byte[] Raw(IntPtr set, ref SP_DEVINFO_DATA info, Guid g, uint pid, out uint type)
    {
        var key = new DEVPROPKEY { fmtid = g, pid = pid };
        var buf = new byte[4096];
        if (!SetupDiGetDeviceProperty(set, ref info, ref key, out type, buf, (uint)buf.Length, out uint size, 0)) return null;
        return buf[..(int)Math.Min(size, (uint)buf.Length)];
    }

    private static string Text(IntPtr set, ref SP_DEVINFO_DATA info, Guid g, uint pid) =>
        Raw(set, ref info, g, pid, out uint type) is { } b && type == 0x12 ? Encoding.Unicode.GetString(b).TrimEnd('\0').Trim() : "";

    [StructLayout(LayoutKind.Sequential)] private struct DEVPROPKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", SetLastError = true)]
    private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buffer, uint size, out uint required, uint flags);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstanceIdW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);

    // ================================================================== самопроверка

    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }

        Check("версия из названия обновления Windows", VersionFromTitle("Microsoft Corporation AudioProcessingObject Driver Update (1.0.4.55794)") == "1.0.4.55794"
            && VersionFromTitle("Realtek - Net - 10.80.20") == "10.80.20" && VersionFromTitle("Драйвер без версии") == "");
        Check("сравнение версий", Newer("24.80.0.2", "23.40.0.4") && !Newer("24.80.0.2", "24.80.0.2") && Newer("1.0.4.55794", "1.0.4.7057") && !Newer("", "1.0") && !Newer("26.11.2", ""));
        Check("код устройства под запись Intel: со звёздочкой и без; чужой вариант платы не подходит",
            Fits("VEN_8086&DEV_7A70&SUBSYS_*8086", "VEN_8086&DEV_7A70&SUBSYS_00948086") && !Fits("VEN_8086&DEV_7A70&SUBSYS_*1A56", "VEN_8086&DEV_7A70&SUBSYS_00948086")
            && Fits("VID_8087&PID_0033", "VID_8087&PID_0033") && !Fits("VEN_8086&DEV_7A70", "VEN_8086&DEV_7A70&SUBSYS_00948086") && Tail(@"PCI\VEN_8086&DEV_7A70") == "VEN_8086&DEV_7A70");
        Check("ссылки — только официальные сайты по https", SafeUrl("https://www.intel.com/content/x.html") && !SafeUrl("http://www.intel.com/x") && !SafeUrl("https://intel.com.evil.example/x")
            && !SafeUrl("https://evil-intel.com/") && !SafeUrl("https://user@www.amd.com/") && !SafeUrl("ms-settings:x") && !SafeUrl(""));
        Check("страница AMD по видеокарте", AmdPage("AMD Radeon RX 7800 XT").Contains("7000-series") && AmdPage("AMD Radeon RX 9070").Contains("9000-series") && AmdPage("AMD Radeon RX 580 Series") == "" && AmdPage("AMD Radeon(TM) Graphics") == "" && AmdPage("AMD Radeon RX 6600").Contains("6000-series"));
        Check("версия на странице AMD", ParseAmd("<p>Revision Number</p><p>Adrenalin 26.11.2 WHQL (Recommended)</p><p>File Size</p> 887 MB <b>Release Date</b> 2026-11-18") is ("26.11.2", { } ad) && ad == new DateTime(2026, 11, 18) && ParseAmd("ничего").Version == "");
        Check("условные даты драйверов не показываются", RealDate(new DateTime(1968, 7, 18)) == null && RealDate(new DateTime(2006, 6, 21)) == null && RealDate(new DateTime(2024, 10, 3)) != null);

        // Каталог Intel: подходит только запись для этой Windows и этого устройства, без масок и не бета.
        const string osj = "{\"items\":[{\"DsaId\":\"windows-11-25h2-64\",\"BuildMin\":26200},{\"DsaId\":\"windows-10-22h2-64\",\"BuildMin\":19045,\"BuildMax\":21999}]}";
        string Entry(string ver, string os, string extra = "", string mask = "null", string url = "https://www.intel.com/a.html") =>
            "{\"IsBeta\":false,\"Url\":\"" + url + "\",\"DisplayReleaseDate\":\"2026-10-20T07:00:00Z\"" + extra + ",\"Components\":[{\"Category\":\"Wireless\",\"Version\":\"" + ver + "\",\"VersionDisplayMask\":null,\"VersionComparisonMask\":" + mask
            + ",\"DetectionType\":\"Default\",\"DetectionValues\":[\"VEN_8086&DEV_7A70&SUBSYS_*8086\"],\"OperatingSystemOverrides\":[\"" + os + "\"]}]}";
        var wifi = new DriverDevice { Name = "Intel(R) Wi-Fi 6E AX211 160MHz", Provider = "Intel", Class = "Net", Version = "23.40.0.4", Date = new DateTime(2024, 10, 3), Instance = @"PCI\X", Ids = { @"PCI\VEN_8086&DEV_7A70&SUBSYS_00948086&REV_11", @"PCI\VEN_8086&DEV_7A70&SUBSYS_00948086" } };
        var parsed = ParseIntel("[" + string.Join(",", Entry("24.80.0.2", "windows-11-25h2-64"), Entry("99.0", "windows-10-22h2-64"), Entry("98.0", "windows-11-25h2-64", mask: "\"X.X.O.O\""), Entry("97.0", "windows-11-25h2-64", url: "https://evil.example/")) + "]", osj, new() { wifi }, 26300);
        Check($"каталог Intel: одна запись 24.80.0.2 (получено {parsed.Count})", parsed.Count == 1 && parsed[0].Version == "24.80.0.2" && parsed[0].Date == new DateTime(2026, 10, 20));
        var cat = new DriverCatalog { Intel = parsed, Windows = { new WindowsOffer { Title = "x (1.0.4.55794)", Version = "1.0.4.55794", Model = "Voice Clarity", HardwareId = @"swc\voice" }, new WindowsOffer { Version = "552.0", Model = "Apple Mobile Device USB Device", HardwareId = @"usb\vid_05ac" }, new WindowsOffer { Version = "1.0", Model = "старьё", HardwareId = @"hda\realtek" } } };
        var devs = new List<DriverDevice> { wifi,
            new() { Name = "Voice Clarity", Provider = "Microsoft", Class = "AudioProcessingObject", Version = "1.0.4.7057", Date = new DateTime(2026, 6, 16), Instance = @"SWC\1", Ids = { @"SWC\VOICE" } },
            new() { Name = "Realtek(R) High Definition Audio", Provider = "Realtek Semiconductor Corp.", Class = "MEDIA", Version = "6.0.9998.1", Date = new DateTime(2026, 2, 6), Instance = @"HDAUDIO\1", Ids = { @"HDA\REALTEK" } },
            new() { Name = "Обычная мышь", Provider = "Microsoft", Class = "Mouse", Version = "10.0.1", Date = new DateTime(2006, 6, 21), Instance = @"HID\1" },
            new() { Name = "NVIDIA High Definition Audio", Provider = "NVIDIA Corporation", Class = "MEDIA", Version = "1.4", Date = new DateTime(2026, 8, 25), Instance = @"HDAUDIO\2" } };
        cat.At = DateTime.Now; var items = Build(devs, cat, null, null, new BiosInfo { Maker = "MSI", PageUrl = "https://www.msi.com/Motherboard/X/support#bios" });
        Check("итог: новее — Wi-Fi (Intel), Voice Clarity и неподключённое (Windows); сверить — звук Realtek; мышь Microsoft и звук NVIDIA не показаны; старое предложение Windows не в счёт",
            items.Count == 4 && items.Count(i => i.State == DriverState.Newer) == 3 && items.Single(i => i.State == DriverState.CheckYourself) is var rt && rt.Name == "Realtek High Definition Audio" && rt.Url == "https://www.msi.com/Motherboard/X/support"
            && items.Any(i => i.Kind == "Wi-Fi" && i.Latest == "24.80.0.2" && i.Why != "") && items.Any(i => i.Name == "Voice Clarity" && i.Url == WindowsUpdates));
        Check("коды ошибок Центра обновления — словами", WindowsErrorText(unchecked((int)0x80070422)).Contains("выключена") && WindowsErrorText(unchecked((int)0x8024402C)).Contains("нет связи"));

        var sb = new StringBuilder();
        try
        {
            var here = Installed();
            sb.AppendLine($"  устройств с драйвером на этом ПК: {here.Count}, не от Microsoft: {here.Count(d => !d.Provider.Contains("Microsoft"))}");
            foreach (var i in Build(here, null, VersionCheck.SafeMainGpu(), null, VersionCheck.ReadBios())) sb.AppendLine($"    [{i.State}] {i.Kind}: {i.Name} {i.Installed} {i.InstalledDate:dd.MM.yyyy} · {i.Source}");
        }
        catch (Exception ex) { fails.Add("чтение устройств: " + ex.Message); }
        return (fails.Count == 0 ? "OK (11 проверок)" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}

/// <summary>Живая проверка (только вручную: PulsePC.exe --feature-test DriverCheckLive файл.txt): настоящие запросы к каталогам, ничего не ставится.</summary>
public static class DriverCheckLive
{
    public static string SelfTest()
    {
        var s = new AppSettings();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        DriverCheck.Check(s);
        var c = DriverCheck.Cached();
        var gpu = VersionCheck.SafeMainGpu();
        var items = DriverCheck.Build(DriverCheck.Installed(), c, gpu, VersionCheck.DriverStatusFor(gpu, s), VersionCheck.ReadBios());
        return $"за {sw.Elapsed.TotalSeconds:0.0} с; Windows: {c?.Windows.Count} {c?.WindowsError}; Intel: {c?.Intel.Count} {c?.IntelError}; AMD: {c?.AmdVersion} {c?.AmdError}" + Environment.NewLine + DriverCheck.AsText(items);
    }
}
