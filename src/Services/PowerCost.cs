using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Расход в одном состоянии компьютера: в игре или без игры.</summary>
public sealed class PowerMode
{
    /// <summary>Видеокарта, Вт. Measured — по её датчику; иначе оценка.</summary>
    public double GpuW = double.NaN;
    public bool GpuMeasured;
    /// <summary>Загрузка процессора, %. LoadMeasured — средняя по записям; иначе принято.</summary>
    public double CpuLoad = double.NaN;
    public bool LoadMeasured;
    /// <summary>
    /// Процессор с учётом датчика, Вт (MSI Afterburner или HWiNFO): минуты с датчиком — его замер, остальные — оценка по загрузке.
    /// NaN — датчика не было ни разу, тогда всё — оценка. CpuSensorShare — доля минут с датчиком, 0..1.
    /// </summary>
    public double CpuSensorW = double.NaN;
    public double CpuSensorShare;
    public bool CpuMeasured => !double.IsNaN(CpuSensorW);
    public double CpuW, BaseW, LossW, MonitorW;
    /// <summary>Сколько часов в сутки компьютер в этом состоянии (NaN — неизвестно).</summary>
    public double HoursPerDay = double.NaN;

    /// <summary>Средняя цена киловатт-часа в этом состоянии с учётом зон тарифа (NaN, если тариф не задан).</summary>
    public double Price = double.NaN;

    /// <summary>Без блока питания и монитора.</summary>
    public double DcW => GpuW + CpuW + BaseW;
    /// <summary>Из розетки, Вт (оценка, если хоть одна часть оценена).</summary>
    public double TotalW => DcW + LossW + MonitorW;
    public double KwhPerDay => double.IsNaN(HoursPerDay) || double.IsNaN(TotalW) ? double.NaN : TotalW * HoursPerDay / 1000;
    public double RubPerDay => KwhPerDay * Price;
}

/// <summary>Зона тарифа: своя цена в свои часы по времени этого компьютера («ночь 23–7», «пик 7–10, 17–21»).</summary>
public sealed class TariffZone
{
    public string Name = "";
    public double Price = double.NaN;
    /// <summary>Отрезки в минутах от полуночи, конец не входит. From больше To, если отрезок идёт через полночь.</summary>
    public List<(int From, int To)> Hours = new();

    public bool Covers(int minute) => Hours.Any(h => h.From < h.To ? minute >= h.From && minute < h.To : minute >= h.From || minute < h.To);
}

/// <summary>Расход по одной игре за последние 30 дней.</summary>
public sealed class GameCost
{
    public string Game = "";
    public int Sessions;
    public double Hours;
    public double GpuW = double.NaN, CpuLoad = double.NaN, TotalW = double.NaN;
    /// <summary>Средняя цена киловатт-часа по времени сессий этой игры.</summary>
    public double Price = double.NaN;
    public double KwhPerHour => TotalW / 1000;
    public double Kwh => TotalW * Hours / 1000;
    public double Rub => Kwh * Price;
    public double RubPerHour => KwhPerHour * Price;
}

/// <summary>Сводка «Электричество».</summary>
public sealed class PowerReport
{
    public PowerMode Game = new(), Idle = new();
    public string CpuName = "";
    public int Tdp = PowerCost.DefaultTdp;
    public bool TdpKnown;
    /// <summary>
    /// Оценка процессора без датчика: Вт = CpuFloorW + CpuWPerLoad × загрузка (%). Без замеров — паспорт × загрузка (постоянной части нет);
    /// с замерами датчика (CpuCalibrated) — прямая по ним. Нужна там, где датчика нет: строки по играм (у сессий только загрузка),
    /// минуты без Afterburner и HWiNFO, «Сейчас», если их закрыли.
    /// </summary>
    public double CpuFloorW, CpuWPerLoad = PowerCost.DefaultTdp / 100.0;
    public bool CpuCalibrated;
    public double CpuEstimate(double load) => CpuFloorW + CpuWPerLoad * Math.Clamp(double.IsNaN(load) ? 0 : load, 0, 100);
    /// <summary>Мощность блока питания, Вт (0 — не указана или ноутбук: тогда потери около 10 %).</summary>
    public int PsuW;
    /// <summary>Тариф, ₽ за кВт·ч (NaN, если не задан). При зонах это основная цена: она действует в часы, не занятые зонами.</summary>
    public double Tariff = double.NaN;
    public string TariffName = "";
    /// <summary>Зоны со своей ценой и часами; пусто, если цена одна на все часы.</summary>
    public List<TariffZone> Zones = new();
    /// <summary>Доля времени работы в каждой зоне (основная первой); только при зонах.</summary>
    public List<(string Name, double Share)> ZoneShares = new();
    /// <summary>Монитор, Вт (0 — не учитывается).</summary>
    public double MonitorW;
    /// <summary>По скольким дням посчитано время работы (0 — данных нет).</summary>
    public int Days;
    /// <summary>Время работы без игр известно (есть поминутная статистика).</summary>
    public bool IdleKnown;
    public List<GameCost> Games = new();

    public double KwhDay => (double.IsNaN(Game.KwhPerDay) ? 0 : Game.KwhPerDay) + (IdleKnown && !double.IsNaN(Idle.KwhPerDay) ? Idle.KwhPerDay : 0);
    public bool HasForecast => Days > 0 && (!double.IsNaN(Game.KwhPerDay) || IdleKnown && !double.IsNaN(Idle.KwhPerDay)) && KwhDay > 0;
    public bool HasTariff => !double.IsNaN(Tariff);
    public bool HasZones => Zones.Count > 0;
    /// <summary>Рубли в сутки: игры и простой, каждый по своей средней цене.</summary>
    public double RubDay => HasTariff
        ? (double.IsNaN(Game.KwhPerDay) ? 0 : Game.RubPerDay) + (IdleKnown && !double.IsNaN(Idle.KwhPerDay) ? Idle.RubPerDay : 0)
        : double.NaN;

    public TariffZone ZoneAt(DateTime t)
    {
        int minute = t.Hour * 60 + t.Minute;
        return Zones.FirstOrDefault(z => z.Covers(minute));
    }

    public double PriceAt(DateTime t) => HasTariff ? ZoneAt(t)?.Price ?? Tariff : double.NaN;
}

/// <summary>
/// «Электричество»: сколько берёт компьютер и во что это обходится.
/// Видеокарта — измерено (её датчик: поминутная статистика «Вентиляторов» и записанные сессии, GameSession.AvgPowerW).
/// Процессор — оценка: паспортная мощность (TDP) по модели × загрузка. Плата, память, диски, вентиляторы — постоянная часть,
/// блок питания — потери около 10 %. Монитор — только если пользователь вписал его мощность.
/// Ничего не меняет в системе: читает статистику и сессии, пишет только свои настройки программы.
/// </summary>
public static class PowerCost
{
    public const string KTariff = "power.tariff", KMonitor = "power.monitor", KZones = "power.zones", KZonesOn = "power.zones.on";
    public const int DefaultTdp = 65;
    /// <summary>Плата, память, диски, вентиляторы, подсветка — середина обычных 40–60 Вт.</summary>
    public const double BaseW = 50;
    /// <summary>Ноутбук: плата, память, SSD, вентиляторы и встроенный экран — около 15 Вт (оценка).</summary>
    public const double LaptopBaseW = 15;
    /// <summary>Для самопроверки: подменяет признак ноутбука (null — общий признак LaptopCheck).</summary>
    internal static bool? TestLaptop;
    /// <summary>Постоянная часть расхода для этого компьютера: у ноутбука она втрое меньше.</summary>
    public static double BaseNow => Laptop ? LaptopBaseW : BaseW;
    private static bool Laptop => TestLaptop ?? LaptopCheck.Applies;
    /// <summary>Потери в блоке питания (КПД около 90 %), если его мощность не указана.</summary>
    public const double LossShare = 0.10;
    /// <summary>Сколько минут игры с датчиком процессора нужно, чтобы уточнить его паспортную мощность.</summary>
    public const int CalibrateMinutes = 10;
    /// <summary>Видеокарта в простое, если датчика нет, — оценка.</summary>
    public const double IdleGpuGuessW = 15;
    public const double IdleCpuGuess = 10, GameCpuGuess = 50;
    public const int GameDays = 30, UsageDays = 7;

    // ================================================================== настройки
    /// <summary>Тариф из строки: «6,43», «6.43», «6,43 ₽». Пределы широкие — валюты разные: манат около 0,08, сум — сотни.</summary>
    public static bool TryParseTariff(string text, out double tariff) => TryNumber(text, 0.001, 100000, out tariff);

    /// <summary>Мощность монитора из строки: пусто — не учитывать (0), иначе 5–300 Вт.</summary>
    public static bool TryParseMonitor(string text, out double watts)
    {
        watts = 0;
        if (string.IsNullOrWhiteSpace(text)) return true;
        return TryNumber(text, 5, 300, out watts);
    }

    private static bool TryNumber(string text, double min, double max, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = Regex.Replace(text, @"[^\d,\.]", "").Replace(',', '.');
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < min || v > max) return false;
        value = v;
        return true;
    }

    // ================================================================== валюта (просьба 29.11.2026)
    public const string KCurrency = "power.currency";

    /// <summary>Валюты на выбор: код ISO, знак, название. Деньги не пересчитываются — меняется только знак у сумм.</summary>
    public static readonly (string Iso, string Symbol, string Name)[] Currencies =
    {
        ("RUB", "₽", "российский рубль"), ("AMD", "֏", "армянский драм"), ("KZT", "₸", "казахстанский тенге"), ("BYN", "Br", "белорусский рубль"),
        ("UAH", "₴", "гривна"), ("UZS", "сум", "узбекский сум"), ("KGS", "сом", "киргизский сом"), ("GEL", "₾", "лари"),
        ("AZN", "₼", "азербайджанский манат"), ("USD", "$", "доллар"), ("EUR", "€", "евро"),
    };

    /// <summary>Код валюты: выбранный, иначе — из региональных настроек Windows, иначе рубль.</summary>
    public static string CurrencyIso(AppSettings s)
    {
        string saved = s?.Get(KCurrency) ?? "";
        if (Currencies.Any(c => c.Iso == saved)) return saved;
        try
        {
            string region = System.Globalization.RegionInfo.CurrentRegion.ISOCurrencySymbol;
            if (Currencies.Any(c => c.Iso == region)) return region;
        }
        catch { }
        return "RUB";
    }

    /// <summary>Знак выбранной валюты: «₽», «֏», «$»…</summary>
    public static string Symbol(AppSettings s) => Currencies.First(c => c.Iso == CurrencyIso(s)).Symbol;

    public static double Tariff(AppSettings s) => TryParseTariff(s.Get(KTariff), out double t) ? t : double.NaN;
    public static double Monitor(AppSettings s) => TryParseMonitor(s.Get(KMonitor), out double w) ? w : 0;

    /// <summary>Название основной цены: она действует в часы, не занятые зонами.</summary>
    public static string TariffName => L.T("остальное время");
    public static bool ZonesOn(AppSettings s) => s.GetBool(KZonesOn);
    /// <summary>Вписанные зоны (и когда они выключены).</summary>
    public static List<TariffZone> SavedZones(AppSettings s) => ParseZones(s.Get(KZones));
    /// <summary>Зоны, по которым считать: пусто, если цена одна.</summary>
    public static List<TariffZone> Zones(AppSettings s) => ZonesOn(s) ? SavedZones(s) : new();

    // ================================================================== зоны тарифа
    private static readonly Regex Span = new(@"^\s*([0-9]{1,2})(?:[:.]([0-9]{2}))?\s*[-\u2013\u2014]\s*([0-9]{1,2})(?:[:.]([0-9]{2}))?\s*$");

    /// <summary>Часы зоны: «23–7», «7:30-10, 17–21». Отрезок через полночь можно; пустой отрезок и 25:00 нельзя.</summary>
    public static bool TryParseHours(string text, out List<(int From, int To)> hours)
    {
        hours = new();
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (string part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Span.Match(part);
            if (!m.Success || !TryMinute(m.Groups[1].Value, m.Groups[2].Value, out int from) || !TryMinute(m.Groups[3].Value, m.Groups[4].Value, out int to) || from == to)
            {
                hours.Clear();
                return false;
            }
            hours.Add((from, to));
        }
        return hours.Count > 0;

        static bool TryMinute(string hour, string min, out int minute)
        {
            int h = int.Parse(hour), m = min.Length > 0 ? int.Parse(min) : 0;
            minute = (h * 60 + m) % (24 * 60);         // «24» и «0» – одна и та же полночь
            return m < 60 && h * 60 + m <= 24 * 60;
        }
    }

    /// <summary>Для поля ввода: «23–7», «7:30–10, 17–21», «22–24» (конец в полночь – «24», а не «0»).</summary>
    public static string ShowHours(IEnumerable<(int From, int To)> hours) =>
        string.Join(", ", hours.Select(h => Clock(h.From) + "–" + Clock(h.To == 0 ? 24 * 60 : h.To)));

    private static string Clock(int minute) => minute % 60 == 0 ? (minute / 60).ToString(CultureInfo.InvariantCulture) : $"{minute / 60}:{minute % 60:00}";

    /// <summary>Зоны для настроек: по строке на зону, «название|цена|часы».</summary>
    public static string FormatZones(IEnumerable<TariffZone> zones) =>
        string.Join("\n", zones.Select(z => CleanName(z.Name) + "|" + z.Price.ToString(CultureInfo.InvariantCulture) + "|" + ShowHours(z.Hours)));

    /// <summary>Название зоны без «|» и переводов строки: ими разделены зоны в настройках.</summary>
    public static string CleanName(string name) => Regex.Replace(name ?? "", @"[|\r\n]", " ").Trim();

    /// <summary>Зоны из настроек; испорченная строка пропускается.</summary>
    public static List<TariffZone> ParseZones(string text)
    {
        var zones = new List<TariffZone>();
        foreach (string line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('|');
            if (f.Length == 3 && f[0].Trim().Length > 0 && TryParseTariff(f[1], out double price) && TryParseHours(f[2], out var hours))
                zones.Add(new TariffZone { Name = f[0].Trim(), Price = price, Hours = hours });
        }
        return zones;
    }

    /// <summary>Пересекаются ли часы двух зон: тогда цена минуты была бы неоднозначной.</summary>
    public static bool Overlap(IReadOnlyList<TariffZone> zones, out string first, out string second)
    {
        first = second = null;
        for (int minute = 0; minute < 24 * 60; minute++)
        {
            var hit = zones.Where(z => z.Covers(minute)).Take(2).ToList();
            if (hit.Count < 2) continue;
            first = hit[0].Name;
            second = hit[1].Name;
            return true;
        }
        return false;
    }

    /// <summary>Для поля ввода: «6,43».</summary>
    public static string Show(double v) => double.IsNaN(v) || v <= 0 ? "" : v.ToString(v % 1 == 0 ? "0" : v < 1 ? "0.####" : "0.##", CultureInfo.CurrentCulture);

    // ================================================================== процессор
    /// <summary>Название процессора: из паспорта железа, иначе из реестра (только чтение).</summary>
    public static string CpuName(PanelHost h)
    {
        string name = h?.Hardware()?.CpuName;
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (k?.GetValue("ProcessorNameString") as string ?? "").Trim();
        }
        catch { return ""; }
    }

    /// <summary>Распространённые модели, у которых паспортная мощность не следует из общего правила.</summary>
    private static readonly (Regex Pattern, int W)[] Exact =
    {
        (new(@"Ryzen 9 (7950X3D|7900X3D|9950X3D|9900X3D)\b", RegexOptions.IgnoreCase), 120),
        (new(@"Ryzen 7 (7800X3D|9800X3D)\b", RegexOptions.IgnoreCase), 120),
        (new(@"Ryzen [57] (5800X3D|5700X3D|5600X3D)\b", RegexOptions.IgnoreCase), 105),
        (new(@"Ryzen 9 (7950X|7900X|9950X)\b", RegexOptions.IgnoreCase), 170),
        (new(@"Ryzen 9 9900X\b", RegexOptions.IgnoreCase), 120),
        (new(@"Ryzen [57] (9600X|9700X)\b", RegexOptions.IgnoreCase), 65),
        (new(@"Ryzen [57] (7600X|7700X)\b", RegexOptions.IgnoreCase), 105),
        (new(@"Ryzen 9 (5950X|5900X|3950X|3900X)\b", RegexOptions.IgnoreCase), 105),
        (new(@"Ryzen 7 (5800X|3800X|2700X)\b", RegexOptions.IgnoreCase), 105),
        (new(@"Ryzen 5 (5600X|5500X3D)\b", RegexOptions.IgnoreCase), 65),
        (new(@"Ryzen 5 (3600X|2600X)\b", RegexOptions.IgnoreCase), 95),
        (new(@"Ryzen 7 (3700X|5700X)\b", RegexOptions.IgnoreCase), 65),
        (new(@"i9-1[34]900KS\b", RegexOptions.IgnoreCase), 150),
        (new(@"i[579]-[6789]\d{3}K", RegexOptions.IgnoreCase), 91),
    };

    private static readonly Regex IntelCore = new(@"\bi[3579]-(\d{4,5})([A-Z]*\d?)", RegexOptions.IgnoreCase);
    private static readonly Regex IntelUltra = new(@"Ultra [3579] (\d{3})([A-Z]*)", RegexOptions.IgnoreCase);
    private static readonly Regex Ryzen = new(@"Ryzen (?:Threadripper |AI )?(?:PRO )?\d+ (?:PRO )?(\d{3,4})([A-Z0-9]*)", RegexOptions.IgnoreCase);

    /// <summary>Паспортная мощность процессора, Вт. known=false — модель не узнана, взято 65 Вт.</summary>
    public static int CpuTdp(string name, out bool known)
    {
        known = true;
        name ??= "";
        foreach (var (p, w) in Exact) if (p.IsMatch(name)) return w;

        var m = IntelUltra.Match(name);
        if (m.Success)
        {
            string s = m.Groups[2].Value.ToUpperInvariant();
            return s switch { "K" or "KF" => 125, "T" => 35, "HX" => 55, "H" => 28, "U" => 15, "V" => 17, _ => 65 };
        }
        m = IntelCore.Match(name);
        if (m.Success)
        {
            string s = m.Groups[2].Value.ToUpperInvariant();
            if (s.StartsWith("KS")) return 150;
            if (s.StartsWith("K")) return 125;
            if (s.StartsWith("HX")) return 55;
            if (s.StartsWith("H")) return 45;
            if (s.StartsWith("U") || Regex.IsMatch(s, @"^G\d")) return 15;
            if (s.StartsWith("P")) return 28;
            if (s.StartsWith("T")) return 35;
            return 65;                                  // без буквы и «F» — обычный настольный
        }
        m = Ryzen.Match(name);
        if (m.Success)
        {
            string s = m.Groups[2].Value.ToUpperInvariant();
            if (s.Contains("X3D")) return 120;
            if (s.StartsWith("HX")) return 55;
            if (s.StartsWith("HS")) return 35;
            if (s.StartsWith("H")) return 45;
            if (s.StartsWith("U")) return 15;
            if (s.StartsWith("GE") || s == "E") return 35;
            if (s.StartsWith("X")) return 105;
            return 65;
        }
        known = false;
        return DefaultTdp;
    }

    // ================================================================== расчёт
    /// <summary>Заполнить части расхода: процессор по TDP и загрузке, постоянная часть, потери блока питания, монитор.</summary>
    /// <summary>Процессор по датчику, если он есть; потери блока питания — по его КПД при этой нагрузке, если мощность блока указана.</summary>
    public static void Finish(PowerMode p, double floorW, double wPerLoad, double monitorW, int psuW = 0)
    {
        p.CpuW = p.CpuMeasured ? p.CpuSensorW : floorW + wPerLoad * Math.Clamp(double.IsNaN(p.CpuLoad) ? 0 : p.CpuLoad, 0, 100);
        p.BaseW = BaseNow;
        p.LossW = double.IsNaN(p.GpuW) ? double.NaN : p.DcW * LossFactor(p.DcW, psuW);
        p.MonitorW = Math.Max(0, monitorW);
    }

    /// <summary>
    /// КПД блока питания по доле его мощности. ponytail: одна типичная кривая (между 80 PLUS Bronze и Gold при 230 В);
    /// у Platinum и Titanium потери меньше. Если понадобится точнее — спрашивать класс блока и держать кривую на каждый.
    /// </summary>
    private static readonly (double Load, double Eff)[] PsuCurve = { (0.05, 0.75), (0.10, 0.82), (0.20, 0.87), (0.50, 0.90), (1.00, 0.87) };

    /// <summary>Потери блока питания как доля от того, что он отдаёт: 1 / КПД − 1. Мощность блока не указана — 10 %.</summary>
    public static double LossFactor(double dcW, int psuW)
    {
        if (psuW <= 0 || double.IsNaN(dcW) || dcW <= 0) return LossShare;
        double x = dcW / psuW, eff = PsuCurve[^1].Eff;
        if (x <= PsuCurve[0].Load) eff = PsuCurve[0].Eff;
        else
            for (int i = 1; i < PsuCurve.Length; i++)
                if (x <= PsuCurve[i].Load)
                {
                    var (a, b) = (PsuCurve[i - 1], PsuCurve[i]);
                    eff = a.Eff + (b.Eff - a.Eff) * (x - a.Load) / (b.Load - a.Load);
                    break;
                }
        return 1 / eff - 1;
    }

    private static double Weighted(IEnumerable<(double V, double W)> items)
    {
        double sum = 0, weight = 0;
        foreach (var (v, w) in items) { if (double.IsNaN(v) || w <= 0) continue; sum += v * w; weight += w; }
        return weight > 0 ? sum / weight : double.NaN;
    }

    /// <summary>
    /// Сводка на подставляемых данных. minutes — поминутная статистика за 7 дней (FanControl.History), sessions — записанные игры.
    /// Время работы и простой — по статистике (пока программа запущена); если её нет, время игр — по сессиям, простой неизвестен.
    /// </summary>
    public static PowerReport Build(IReadOnlyList<FanMinute> minutes, IReadOnlyList<GameSession> sessions, string cpuName,
                                    double tariff, double monitorW, DateTime now,
                                    IReadOnlyList<TariffZone> zones = null, string tariffName = null, int psuW = 0)
    {
        var r = new PowerReport
        {
            CpuName = cpuName ?? "", Tariff = tariff, MonitorW = monitorW, PsuW = Math.Max(0, psuW),
            TariffName = string.IsNullOrWhiteSpace(tariffName) ? PowerCost.TariffName : tariffName,
            Zones = zones?.ToList() ?? new(),
        };
        r.Tdp = CpuTdp(cpuName, out r.TdpKnown);
        r.CpuWPerLoad = r.Tdp / 100.0;

        var mins = (minutes ?? Array.Empty<FanMinute>()).Where(m => m.T > now.AddDays(-UsageDays) && m.T <= now).ToList();
        var recent = (sessions ?? Array.Empty<GameSession>()).Where(s => s.End > now.AddDays(-GameDays) && s.End > s.Start).ToList();
        var week = recent.Where(s => s.End > now.AddDays(-UsageDays)).ToList();

        // ---- время работы
        if (mins.Count > 0)
        {
            r.Days = Math.Clamp((int)(now.Date - mins.Min(m => m.T).Date).TotalDays + 1, 1, UsageDays);
            r.Game.HoursPerDay = mins.Count(m => m.Game) / 60.0 / r.Days;
            r.Idle.HoursPerDay = mins.Count(m => !m.Game) / 60.0 / r.Days;
            r.IdleKnown = true;
        }
        else if (week.Count > 0)
        {
            r.Days = Math.Clamp((int)(now.Date - week.Min(s => s.Start).Date).TotalDays + 1, 1, UsageDays);
            r.Game.HoursPerDay = week.Sum(s => s.Duration.TotalHours) / r.Days;
        }

        // ---- видеокарта и процессор в игре: сначала сессии (дольше история), потом статистика
        var powered = recent.Where(s => s.AvgPowerW > 0).ToList();
        r.Game.GpuW = Weighted(powered.Select(s => (s.AvgPowerW, s.Duration.TotalSeconds)));
        if (double.IsNaN(r.Game.GpuW)) r.Game.GpuW = Avg(mins.Where(m => m.Game).Select(m => m.Watts));
        r.Game.GpuMeasured = !double.IsNaN(r.Game.GpuW);
        r.Game.CpuLoad = Weighted(recent.Where(s => s.AvgCpu > 0).Select(s => (s.AvgCpu, s.Duration.TotalSeconds)));
        if (double.IsNaN(r.Game.CpuLoad)) r.Game.CpuLoad = Avg(mins.Where(m => m.Game).Select(m => m.Cpu));
        r.Game.LoadMeasured = !double.IsNaN(r.Game.CpuLoad);
        if (!r.Game.LoadMeasured) r.Game.CpuLoad = GameCpuGuess;

        // ---- без игр: только статистика
        r.Idle.GpuW = Avg(mins.Where(m => !m.Game).Select(m => m.Watts));
        r.Idle.GpuMeasured = !double.IsNaN(r.Idle.GpuW);
        if (!r.Idle.GpuMeasured) r.Idle.GpuW = IdleGpuGuessW;
        r.Idle.CpuLoad = Avg(mins.Where(m => !m.Game).Select(m => m.Cpu));
        r.Idle.LoadMeasured = !double.IsNaN(r.Idle.CpuLoad);
        if (!r.Idle.LoadMeasured) r.Idle.CpuLoad = IdleCpuGuess;

        // ---- процессор: по замерам датчика (Afterburner или HWiNFO) — оценка без него, затем каждая минута — замер или эта оценка
        Calibrate(r, mins);
        Blend(r.Game, mins.Where(m => m.Game), r);
        Blend(r.Idle, mins.Where(m => !m.Game), r);

        Finish(r.Game, r.CpuFloorW, r.CpuWPerLoad, monitorW, r.PsuW);
        Finish(r.Idle, r.CpuFloorW, r.CpuWPerLoad, monitorW, r.PsuW);

        // ---- цена: по тем же минутам, по которым посчитано время работы, каждая минута по цене своей зоны
        var time = mins.Count > 0 ? mins.Select(m => (m.T, W: 1.0, m.Game)).ToList() : SessionMinutes(week).Select(x => (x.T, x.W, Game: true)).ToList();
        r.Game.Price = AvgPrice(r, time.Where(x => x.Game).Select(x => (x.T, x.W)));
        r.Idle.Price = AvgPrice(r, time.Where(x => !x.Game).Select(x => (x.T, x.W)));
        double total = time.Sum(x => x.W);
        if (r.HasZones && total > 0)
            r.ZoneShares = new TariffZone[] { null }.Concat(r.Zones)
                .Select(z => (z?.Name ?? r.TariffName, time.Where(x => r.ZoneAt(x.T) == z).Sum(x => x.W) / total))
                .Where(z => z.Item2 > 0).ToList();

        // ---- по играм
        foreach (var g in recent.GroupBy(s => s.Game))
        {
            var c = new GameCost
            {
                Game = g.Key,
                Sessions = g.Count(),
                Hours = g.Sum(s => s.Duration.TotalHours),
                GpuW = Weighted(g.Where(s => s.AvgPowerW > 0).Select(s => (s.AvgPowerW, s.Duration.TotalSeconds))),
                CpuLoad = Weighted(g.Where(s => s.AvgCpu > 0).Select(s => (s.AvgCpu, s.Duration.TotalSeconds))),
            };
            var p = new PowerMode { GpuW = c.GpuW, CpuLoad = double.IsNaN(c.CpuLoad) ? GameCpuGuess : c.CpuLoad };
            Finish(p, r.CpuFloorW, r.CpuWPerLoad, monitorW, r.PsuW);
            c.TotalW = p.TotalW;
            c.Price = AvgPrice(r, SessionMinutes(g));
            r.Games.Add(c);
        }
        r.Games = r.Games.OrderByDescending(c => c.Hours).ToList();
        return r;
    }

    /// <summary>
    /// Прямая «ватты процессора от загрузки» по минутам с датчиком: у процессора есть постоянная часть, поэтому не просто
    /// ватты / загрузку. Загрузка почти не менялась (разброс меньше 5 %) — прямую не построить, тогда пропорционально.
    /// </summary>
    private static void Calibrate(PowerReport r, IEnumerable<FanMinute> mins)
    {
        double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var m in mins)
        {
            if (float.IsNaN(m.CpuW) || float.IsNaN(m.Cpu)) continue;
            n++; sx += m.Cpu; sy += m.CpuW; sxx += (double)m.Cpu * m.Cpu; sxy += (double)m.Cpu * m.CpuW;
        }
        if (n < CalibrateMinutes) return;
        double mx = sx / n, my = sy / n, varX = sxx / n - mx * mx;
        double b = varX >= 25 ? (sxy / n - mx * my) / varX : double.NaN, a = my - b * mx;
        if (!(b > 0) || a < 0) { a = 0; b = mx > 0 ? my / mx : double.NaN; }
        if (!(b > 0)) return;
        r.CpuFloorW = Math.Min(a, 150);
        r.CpuWPerLoad = Math.Clamp(b, 0.05, 5);
        r.CpuCalibrated = true;
    }

    /// <summary>
    /// Процессор в режиме: минута с датчиком — его замер, без датчика — оценка по её загрузке (нет и загрузки — по средней загрузке режима).
    /// Датчика не было — не трогаем.
    /// </summary>
    private static void Blend(PowerMode p, IEnumerable<FanMinute> mins, PowerReport r)
    {
        double sum = 0; int n = 0, sensed = 0;
        foreach (var m in mins)
        {
            if (!float.IsNaN(m.CpuW)) { sum += m.CpuW; n++; sensed++; }
            else { sum += r.CpuEstimate(float.IsNaN(m.Cpu) ? p.CpuLoad : m.Cpu); n++; }
        }
        if (sensed == 0) return;
        p.CpuSensorW = sum / n;
        p.CpuSensorShare = (double)sensed / n;
    }

    /// <summary>Минуты сессий: начало минуты и её доля (последняя бывает неполной).</summary>
    private static IEnumerable<(DateTime T, double W)> SessionMinutes(IEnumerable<GameSession> sessions)
    {
        foreach (var s in sessions)
            for (var t = s.Start; t < s.End; t = t.AddMinutes(1))
                yield return (t, Math.Min(1, (s.End - t).TotalMinutes));
    }

    /// <summary>Средняя цена киловатт-часа за эти минуты; если минут нет, основная цена.</summary>
    private static double AvgPrice(PowerReport r, IEnumerable<(DateTime T, double W)> time)
    {
        double price = Weighted(time.Select(x => (r.PriceAt(x.T), x.W)));
        return double.IsNaN(price) ? r.Tariff : price;
    }

    private static double Avg(IEnumerable<float> values)
    {
        double sum = 0; int n = 0;
        foreach (var v in values) if (!float.IsNaN(v)) { sum += v; n++; }
        return n > 0 ? sum / n : double.NaN;
    }

    /// <summary>Сводка по настоящим данным программы (только чтение).</summary>
    public static PowerReport Current(PanelHost h)
    {
        var s = h?.Settings ?? new AppSettings();
        // У ноутбука блока питания нет (адаптер): его мощность для КПД не берётся.
        int psu = !Laptop && int.TryParse(s.Get(HardwareChecks.PsuKey), out int w) && w > 0 ? w : 0;
        return Build(FanControl.History(), h?.Sessions() ?? Array.Empty<GameSession>(), CpuName(h), Tariff(s), Monitor(s), DateTime.Now,
                     Zones(s), psuW: psu);
    }

    /// <summary>Сейчас: видеокарта по датчику, процессор — по своему датчику (cpuW), иначе оценка по загрузке.</summary>
    public static PowerMode Now(LiveData live, double floorW, double wPerLoad, double monitorW, int psuW = 0, double cpuW = double.NaN)
    {
        var p = new PowerMode
        {
            GpuW = live != null && live.GpuPowerW is > 0 and < 2000 ? live.GpuPowerW : double.NaN,
            CpuLoad = live?.CpuLoad ?? double.NaN,
            CpuSensorW = cpuW is > 0 and < 1000 ? cpuW : double.NaN,
        };
        p.CpuSensorShare = p.CpuMeasured ? 1 : 0;
        p.GpuMeasured = !double.IsNaN(p.GpuW);
        p.LoadMeasured = !double.IsNaN(p.CpuLoad);
        Finish(p, floorW, wPerLoad, monitorW, psuW);
        return p;
    }

    // ================================================================== числа
    /// <summary>«0,42», «3,1», «62».</summary>
    public static string Kwh(double v) => double.IsNaN(v) ? "—" : v.ToString(v < 10 ? "0.00" : v < 100 ? "0.0" : "0", CultureInfo.CurrentCulture);

    /// <summary>«1,53», «24,8», «1 240».</summary>
    public static string Money(double v)
    {
        if (double.IsNaN(v)) return "—";
        if (v < 10) return v.ToString("0.00", CultureInfo.CurrentCulture);
        if (v < 100) return v.ToString("0.0", CultureInfo.CurrentCulture);
        if (L.En) return Math.Round(v).ToString("#,0", L.Culture);         // «1,240»
        return Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture).Replace(",", " ");
    }

    // ================================================================== самопроверка
    public static string SelfTest()
    {
        var sb = new StringBuilder();
        string fail = null;
        void Check(string what, bool ok) { sb.AppendLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fail ??= what; }

        TestLaptop = true;
        Check("ноутбук: постоянная часть 15 Вт", BaseNow == LaptopBaseW);
        TestLaptop = false;   // расчёты ниже — для настольного компьютера
        Check("TDP: i5-12400F — 65 Вт", CpuTdp("12th Gen Intel(R) Core(TM) i5-12400F", out bool k1) == 65 && k1);
        Check("TDP: i7-13700K — 125 Вт", CpuTdp("13th Gen Intel(R) Core(TM) i7-13700K", out _) == 125);
        Check("TDP: i9-14900KS — 150 Вт", CpuTdp("Intel(R) Core(TM) i9-14900KS", out _) == 150);
        Check("TDP: i7-7700K — 91 Вт", CpuTdp("Intel(R) Core(TM) i7-7700K CPU @ 4.20GHz", out _) == 91);
        Check("TDP: i7-12700H (ноутбук) — 45 Вт", CpuTdp("12th Gen Intel(R) Core(TM) i7-12700H", out _) == 45);
        Check("TDP: Core Ultra 7 265K — 125 Вт", CpuTdp("Intel(R) Core(TM) Ultra 7 265K", out _) == 125);
        Check("TDP: Ryzen 7 7800X3D — 120 Вт", CpuTdp("AMD Ryzen 7 7800X3D 8-Core Processor", out _) == 120);
        Check("TDP: Ryzen 5 5600X — 65 Вт", CpuTdp("AMD Ryzen 5 5600X 6-Core Processor", out _) == 65);
        Check("TDP: Ryzen 9 7950X — 170 Вт", CpuTdp("AMD Ryzen 9 7950X 16-Core Processor", out _) == 170);
        Check("TDP: Ryzen 5 7600 — 65 Вт", CpuTdp("AMD Ryzen 5 7600 6-Core Processor", out _) == 65);
        Check("TDP: Ryzen 7 5800H — 45 Вт", CpuTdp("AMD Ryzen 7 5800H with Radeon Graphics", out _) == 45);
        Check("TDP: неизвестный процессор — 65 Вт, помечен как оценка", CpuTdp("Some Future CPU", out bool k2) == 65 && !k2 && CpuTdp(null, out _) == 65);

        Check("тариф: «6,43», «6.43», «5 ₽» читаются",
            TryParseTariff("6,43", out double t1) && t1 == 6.43 && TryParseTariff(" 6.43 ", out double t2) && t2 == 6.43 && TryParseTariff("5 ₽", out double t3) && t3 == 5);
        Check("тариф: пусто, буквы, 0 и 1 000 000 — отказ",
            !TryParseTariff("", out _) && !TryParseTariff("abc", out _) && !TryParseTariff("0", out _) && !TryParseTariff("1000000", out _));
        Check("тариф в любой валюте: 450 (сум) и 0,08 (манат) принимаются",
            TryParseTariff("450", out double t4) && t4 == 450 && TryParseTariff("0,08", out double t5) && t5 == 0.08);
        Check("монитор: пусто — не учитывать, 30 — 30 Вт, 2000 — отказ",
            TryParseMonitor("", out double m0) && m0 == 0 && TryParseMonitor("30", out double m1) && m1 == 30 && !TryParseMonitor("2000", out _));

        // Подставные данные: 3 дня, каждый день 2 ч игры (видеокарта 150 Вт, процессор 50 %) и 4 ч без игр (15 Вт, 10 %).
        var now = new DateTime(2026, 11, 19, 23, 0, 0);
        var mins = new List<FanMinute>();
        for (int d = 0; d < 3; d++)
        {
            var day = now.Date.AddDays(-2 + d);
            for (int i = 0; i < 240; i++) mins.Add(new FanMinute { T = day.AddHours(9).AddMinutes(i), Temp = 40, Fan = 0, Watts = 15, Cpu = 10, Load = 2 });
            for (int i = 0; i < 120; i++) mins.Add(new FanMinute { T = day.AddHours(19).AddMinutes(i), Temp = 70, Fan = 50, Watts = 150, Cpu = 50, Load = 97, Game = true });
        }
        var r = Build(mins, Array.Empty<GameSession>(), "Intel(R) Core(TM) i5-12400F", 6, 0, now);
        // Игра: 150 + 65 × 0,5 + 50 = 232,5 Вт, с потерями 255,75 Вт × 2 ч = 0,5115 кВт·ч.
        // Простой: 15 + 6,5 + 50 = 71,5 Вт, с потерями 78,65 Вт × 4 ч = 0,3146 кВт·ч.
        Check("расчёт: 3 дня по статистике, 2 ч игры и 4 ч простоя в сутки", r.Days == 3 && Math.Abs(r.Game.HoursPerDay - 2) < 1e-9 && Math.Abs(r.Idle.HoursPerDay - 4) < 1e-9);
        Check("расчёт: в игре 255,75 Вт (видеокарта измерена, процессор — оценка)", Math.Abs(r.Game.TotalW - 255.75) < 0.01 && r.Game.GpuMeasured && r.Game.LoadMeasured);
        Check("расчёт: без игр 78,65 Вт", Math.Abs(r.Idle.TotalW - 78.65) < 0.01 && r.Idle.GpuMeasured);
        Check("расчёт: сутки 0,826 кВт·ч, 4,96 ₽; месяц ×30", Math.Abs(r.KwhDay - 0.82610) < 0.0001 && Math.Abs(r.RubDay - 4.9566) < 0.001 && r.HasForecast);
        var rm = Build(mins, Array.Empty<GameSession>(), "Intel(R) Core(TM) i5-12400F", 6, 30, now);
        Check("монитор 30 Вт прибавляется отдельно, без потерь блока питания", Math.Abs(rm.Game.TotalW - 285.75) < 0.01);
        // Датчик процессора (Afterburner или HWiNFO): в игре 80 Вт при загрузке 50 %, без игр 20 Вт — вместо оценки по паспорту.
        var sensed = mins.Select(m => new FanMinute { T = m.T, Temp = m.Temp, Fan = m.Fan, Watts = m.Watts, Cpu = m.Cpu, Load = m.Load, Game = m.Game, CpuW = m.Game ? 80 : 20 }).ToList();
        var rc = Build(sensed, new List<GameSession> { new() { Game = "Deadlock", Start = now.AddHours(-3), End = now.AddHours(-2), AvgPowerW = 150, AvgCpu = 60 } },
                       "Intel(R) Core(TM) i5-12400F", 6, 0, now);
        // Игра: (150 + 80 + 50) × 1,1 = 308 Вт; простой: (15 + 20 + 50) × 1,1 = 93,5 Вт.
        Check("датчик процессора: в игре 308 Вт, без игр 93,5 Вт", rc.Game.CpuMeasured && Math.Abs(rc.Game.TotalW - 308) < 0.01 && Math.Abs(rc.Idle.TotalW - 93.5) < 0.01);
        // Прямая через (10 %, 20 Вт) и (50 %, 80 Вт): 5 Вт + 1,5 Вт на процент. Сессия с загрузкой 60 % — 95 Вт, (150 + 95 + 50) × 1,1 = 324,5 Вт.
        Check("датчик процессора: прямая 5 Вт + 1,5 Вт × загрузка, по игре 324,5 Вт",
            rc.CpuCalibrated && Math.Abs(rc.CpuFloorW - 5) < 1e-6 && Math.Abs(rc.CpuWPerLoad - 1.5) < 1e-6 && Math.Abs(rc.Games[0].TotalW - 324.5) < 0.01);
        Check("датчика нет — паспорт × загрузка без постоянной части", !r.CpuCalibrated && r.CpuFloorW == 0 && r.CpuWPerLoad == 0.65 && !r.Game.CpuMeasured);
        // HWiNFO открыли на 10 минут теста (не игра, загрузка 100 %, 150 Вт): остальные 710 минут простоя — по оценке, а не по 150 Вт.
        var bench = mins.Select((m, k) => k < 10 ? new FanMinute { T = m.T, Watts = m.Watts, Cpu = 100, CpuW = 150 } : m).ToList();
        var rb = Build(bench, Array.Empty<GameSession>(), "Intel(R) Core(TM) i5-12400F", 6, 0, now);
        // Загрузка одна (100 %) — пропорционально: 1,5 Вт на процент; простой: (10 × 150 + 710 × 15) / 720 = 16,875 Вт.
        Check("датчик был 10 минут из 720 — простой 16,9 Вт, а не 150",
            Math.Abs(rb.Idle.CpuW - 16.875) < 1e-6 && Math.Abs(rb.Idle.CpuSensorShare - 10 / 720.0) < 1e-9);
        var nowLive = new LiveData { GpuPowerW = 100, CpuLoad = 30 };
        Check("сейчас: процессор по датчику 42 Вт, без датчика — 65 Вт × 30 %",
            Now(nowLive, 0, 0.65, 0, 0, 42).CpuW == 42 && Math.Abs(Now(nowLive, 0, 0.65, 0).CpuW - 19.5) < 1e-9);

        // КПД блока питания 750 Вт: 10 % нагрузки — 82 %, 50 % — 90 %, 15 % — посередине (84,5 %); мощность не указана — 10 % потерь.
        Check("блок питания: потери по КПД при 75, 375 и 112,5 Вт из 750, без мощности — 10 %",
            Math.Abs(LossFactor(75, 750) - (1 / 0.82 - 1)) < 1e-9 && Math.Abs(LossFactor(375, 750) - (1 / 0.90 - 1)) < 1e-9
            && Math.Abs(LossFactor(112.5, 750) - (1 / 0.845 - 1)) < 1e-9 && LossFactor(75, 0) == LossShare
            && Math.Abs(LossFactor(10, 750) - (1 / 0.75 - 1)) < 1e-9 && Math.Abs(LossFactor(900, 750) - (1 / 0.87 - 1)) < 1e-9);
        var rp = Build(mins, Array.Empty<GameSession>(), "Intel(R) Core(TM) i5-12400F", 6, 0, now, psuW: 750);
        Check("блок питания 750 Вт: простой 71,5 Вт теряет больше 10 %, игра 232,5 Вт — меньше 20 %",
            Math.Abs(rp.Idle.TotalW - 71.5 * (1 + LossFactor(71.5, 750))) < 1e-9 && rp.Idle.LossW > 7.15 && rp.Game.LossW < 232.5 * 0.2 && rp.PsuW == 750);
        var rn = Build(mins, Array.Empty<GameSession>(), "", double.NaN, 0, now);
        Check("без тарифа — рубли не считаются, киловатт-часы есть", !rn.HasTariff && double.IsNaN(rn.RubDay) && double.IsNaN(rn.Game.Price) && rn.KwhDay > 0);

        // Зоны: ночь 23–7 по 3 ₽, пик 7–10 и 17–21 по 9 ₽, остальное по 6 ₽ (основная цена).
        Check("часы: «23–7», «7:30-10, 17–21», «22-24» читаются; «0-24», «25-3», «7-7», «7:60-8», буквы, широкие цифры и пусто – отказ",
            TryParseHours("23–7", out var h1) && h1.Count == 1 && h1[0] == (23 * 60, 7 * 60)
            && TryParseHours("7:30-10, 17–21", out var h2) && h2.Count == 2 && h2[0] == (450, 600) && ShowHours(h2) == "7:30–10, 17–21"
            && TryParseHours("22-24", out var h3) && h3[0] == (22 * 60, 0) && ShowHours(h3) == "22–24" && !TryParseHours("２３-７", out _)
            && !TryParseHours("0-24", out _) && !TryParseHours("25-3", out _) && !TryParseHours("7-7", out _)
            && !TryParseHours("7:60-8", out _) && !TryParseHours("abc", out _) && !TryParseHours("", out _) && !TryParseHours("23-7, x", out _));
        var night = new TariffZone { Name = "Ночь", Price = 3, Hours = new() { (23 * 60, 7 * 60) } };
        var peak = new TariffZone { Name = "Пик", Price = 9, Hours = new() { (7 * 60, 10 * 60), (17 * 60, 21 * 60) } };
        var zones = new List<TariffZone> { night, peak };
        var back = ParseZones(FormatZones(new[] { night, new TariffZone { Name = "Пик|2", Price = 9.5, Hours = peak.Hours } }));
        Check("зоны: в настройках и обратно, «|» в названии не ломает строку",
            back.Count == 2 && back[0].Name == "Ночь" && back[0].Price == 3 && back[0].Covers(0) && !back[0].Covers(7 * 60)
            && back[1].Name == "Пик 2" && back[1].Price == 9.5 && back[1].Covers(18 * 60) && ParseZones("мусор\nбез|цены|23-7").Count == 0);
        var early = new TariffZone { Name = "Утро", Price = 5, Hours = new() { (6 * 60, 8 * 60) } };
        Check("зоны: пересечение «Ночь» 23–7 и «Утро» 6–8 найдено, «Ночь» и «Пик» встык – нет",
            Overlap(new[] { night, early }, out string o1, out string o2) && o1 == "Ночь" && o2 == "Утро" && !Overlap(zones, out _, out _));
        // Простой 9:00–13:00: час пика и три часа по основной цене, (9 + 3 × 6) / 4 = 6,75 ₽; игра 19–21 – вся в пике, 9 ₽.
        var rz = Build(mins, Array.Empty<GameSession>(), "Intel(R) Core(TM) i5-12400F", 6, 0, now, zones, "День");
        Check("зоны: игра по 9 ₽, простой в среднем 6,75 ₽, сутки 6,727 ₽",
            Math.Abs(rz.Game.Price - 9) < 1e-9 && Math.Abs(rz.Idle.Price - 6.75) < 1e-9 && Math.Abs(rz.RubDay - (0.5115 * 9 + 0.3146 * 6.75)) < 0.001
            && Math.Abs(rz.KwhDay - r.KwhDay) < 1e-9);
        Check("зоны: время по зонам – день 50 %, пик 50 %, ночи нет",
            rz.ZoneShares.Count == 2 && rz.ZoneShares[0] == ("День", 0.5) && rz.ZoneShares[1] == ("Пик", 0.5));
        var rzBack = Build(mins, Array.Empty<GameSession>(), "", 6, 0, now, new List<TariffZone> { peak, night });
        Check("зоны: порядок зон не меняет итог", Math.Abs(rzBack.RubDay - rz.RubDay) < 1e-9);
        // Сессия 22:00–00:00: час по 6 ₽ и час ночи по 3 ₽.
        var late = new List<GameSession> { new() { Game = "Deadlock", Start = now.Date.AddHours(-2), End = now.Date, AvgPowerW = 150, AvgCpu = 50 } };
        var rl = Build(Array.Empty<FanMinute>(), late, "", 6, 0, now, zones);
        Check("зоны: игра через 23:00 делится – в среднем 4,5 ₽, и в прогнозе, и по игре",
            Math.Abs(rl.Games[0].Price - 4.5) < 1e-9 && Math.Abs(rl.Game.Price - 4.5) < 1e-9 && Math.Abs(rl.Games[0].Rub - rl.Games[0].Kwh * 4.5) < 1e-9);

        var sessions = new List<GameSession>
        {
            new() { Game = "Deadlock", Start = now.AddHours(-30), End = now.AddHours(-28), AvgPowerW = 160, AvgCpu = 60 },
            new() { Game = "Deadlock", Start = now.AddHours(-6), End = now.AddHours(-5), AvgPowerW = 130, AvgCpu = 60 },
            new() { Game = "PUBG", Start = now.AddDays(-40), End = now.AddDays(-40).AddHours(3), AvgPowerW = 170, AvgCpu = 40 },
        };
        var rs = Build(Array.Empty<FanMinute>(), sessions, "Intel(R) Core(TM) i5-12400F", 6, 0, now);
        var dl = rs.Games.FirstOrDefault();
        Check("по играм: только последние 30 дней, видеокарта — среднее по времени (150 Вт)",
            rs.Games.Count == 1 && dl?.Game == "Deadlock" && dl.Sessions == 2 && Math.Abs(dl.Hours - 3) < 1e-9 && Math.Abs(dl.GpuW - 150) < 0.01);
        Check("без статистики: время игр по сессиям, простой неизвестен", !rs.IdleKnown && rs.Days == 2 && Math.Abs(rs.Game.HoursPerDay - 1.5) < 1e-9);
        var empty = Build(Array.Empty<FanMinute>(), Array.Empty<GameSession>(), "", 6, 0, now);
        Check("нет данных — нет прогноза", !empty.HasForecast && empty.Days == 0 && empty.Games.Count == 0);
        Check("числа: 1 240 ₽ с неразрывным пробелом, 0,42 кВт·ч", Money(1240.4) == (L.En ? "1,240" : "1 240") && Kwh(0.4216).Length == 4);

        // ---- что видно на этом ПК (только чтение)
        sb.AppendLine();
        string cpu = CpuName(null);
        int tdp = CpuTdp(cpu, out bool known);
        sb.AppendLine($"Процессор: {(cpu.Length > 0 ? cpu : "не прочитан")} — {tdp} Вт{(known ? "" : " (модель не узнана, взято по умолчанию)")}");
        var hist = FanControl.History();
        sb.AppendLine($"Статистика за 7 дней: {hist.Count} мин, с потреблением видеокарты — {hist.Count(m => !float.IsNaN(m.Watts))} мин, с загрузкой процессора — {hist.Count(m => !float.IsNaN(m.Cpu))} мин");
        try
        {
            var all = SessionStore.Load();
            sb.AppendLine($"Сессии: {all.Count}, с потреблением видеокарты — {all.Count(s => s.AvgPowerW > 0)}, за последние {GameDays} дней — {all.Count(s => s.End > DateTime.Now.AddDays(-GameDays))}");
            var real = Build(hist, all, cpu, double.NaN, 0, DateTime.Now);
            if (real.HasForecast)
                sb.AppendLine($"Оценка: в игре {real.Game.TotalW:0} Вт, без игр {real.Idle.TotalW:0} Вт, в сутки {Kwh(real.KwhDay)} кВт·ч (по {real.Days} дн.)");
        }
        catch (Exception ex) { sb.AppendLine("Сессии не прочитаны: " + ex.Message); }
        TestLaptop = null;
        return (fail == null ? "OK" : "FAIL: " + fail) + "\n" + sb;
    }
}
