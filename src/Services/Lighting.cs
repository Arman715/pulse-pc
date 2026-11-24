using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>Устройство с подсветкой: чем программа может им управлять.</summary>
public sealed class LightDevice
{
    // Свойства, а не поля: строки раздела привязаны к Name и Detail.
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Path { get; set; } = "";
    public int Vid { get; set; }
    public int Pid { get; set; }
    public int FeatLen { get; set; }
    /// <summary>Программа умеет ставить цвет, эффект и выключать подсветку этого устройства.</summary>
    public bool CanControl { get; set; }
    /// <summary>Проверено на настоящей плате в «Пульс ПК» (остальные модели — по описанию протокола OpenRGB).</summary>
    public bool Tested { get; set; }
    /// <summary>Подсветкой управляет Windows («Динамическое освещение»).</summary>
    public bool WindowsLighting { get; set; }
    /// <summary>VID:PID для «Предложить» (подсветку программа пока не умеет); null — кнопки нет.</summary>
    public string SuggestHw { get; set; }
    internal Lighting.MsiBoard Board { get; set; }
    /// <summary>Марка и протокол: msi, asrock, asus, gigabyte, void (Corsair Void), logi (Logitech HID++ 0x8070).</summary>
    internal string Kind { get; set; } = "msi";
    /// <summary>Коллекция HID с длинами отчётов (для марок кроме MSI).</summary>
    internal DeviceBattery.HidIface Iface { get; set; }
    /// <summary>Прежнюю подсветку можно вернуть точно (прочитать до изменения или отдать устройству обратно).</summary>
    public bool ExactRestore { get; set; } = true;
}

/// <summary>Эффект контроллера подсветки: номер, название, нужен ли цвет (иначе — радуга самого контроллера), есть ли скорость.</summary>
public sealed record LightEffect(byte Id, string Name, bool UsesColor, bool HasSpeed);

/// <summary>Как светить: эффект, цвет, яркость 0–10, скорость 0–2. Эффект 0 — подсветка выключена.</summary>
public readonly record struct LightLook(byte Effect, byte R, byte G, byte B, int Bright, int Speed)
{
    public static LightLook Off => new(0, 0, 0, 0, 0, 0);
    public bool IsOff => Effect == 0;
    public override string ToString() => $"{Effect},{R},{G},{B},{Bright},{Speed}";

    /// <summary>«эффект,r,g,b,яркость,скорость»; всё непонятное — null.</summary>
    public static LightLook? Parse(string s)
    {
        var p = (s ?? "").Split(',');
        if (p.Length != 6 || !byte.TryParse(p[0], out byte e) || !byte.TryParse(p[1], out byte r) || !byte.TryParse(p[2], out byte g)
            || !byte.TryParse(p[3], out byte b) || !int.TryParse(p[4], out int br) || !int.TryParse(p[5], out int sp)) return null;
        if (br is < 0 or > 10 || sp is < 0 or > 2 || (e != 0 && Lighting.EffectById(e) == null)) return null;
        return new LightLook(e, r, g, b, br, sp);
    }
}

/// <summary>
/// Подсветка (1.6). Пишет в устройство только по кнопке пользователя или по включённому им сценарию, и только то, что описано:
///   • платы MSI с контроллером Mystic Light семейства «185» (отчёт 0x52, 185 байт) — модели из таблицы OpenRGB
///     (MSIMotherboard185Controller, GPL-2.0-or-later); перед записью проверяется, что отчёт 0x52 у контроллера действительно
///     185 байт. Меняются эффект, цвет, яркость и скорость зон JRGB, JRAINBOW и платы — так же, как это делает OpenRGB в
///     обычных (не «по светодиодам») режимах. В память платы не сохраняется (байт 184 = 0). «Режим по светодиодам»
///     (0x25 / отчёт 0x53) не используется никогда: на одной из этих плат он оставлял подсветку тёмной и после перезагрузки.
///   • перед первым изменением весь отчёт сохраняется в защищённую папку; «Вернуть как было» отправляет его обратно.
/// Остальные контроллеры (ASUS Aura, Gigabyte, ASRock, NZXT, Corsair, другие поколения Mystic Light, мышь HyperX Haste
/// Wireless) только показываются — с кнопкой «Предложить». Устройства «Динамического освещения» — ссылка на параметры Windows.
/// </summary>
public static partial class Lighting
{
    public const int MsiVid = 0x1462;
    public const byte ReportId = 0x52;
    public const int ReportLen = 185;
    private const int SaveFlag = 184;
    private const byte EffectDirect = 0x25;
    /// <summary>Плата, на которой протокол проверен в «Пульс ПК» (23.11.2026): PRO B760-P WIFI DDR4.</summary>
    public const int TestedPid = 0x7D98;

    // ------------------------------------------------------------------ платы

    /// <summary>Плата из таблицы OpenRGB: название, сколько светодиодов на самой плате, сколько разъёмов JRGB, «по зонам».</summary>
    internal sealed record MsiBoard(string Name, int Onboard, int Jrgb, bool ZoneBased);

    /// <summary>
    /// Платы семейства «185» из таблицы OpenRGB (board_configs). Без MPG B550 GAMING PLUS (7C56): ей нужна прошивка контроллера
    /// не ниже 6, а версию программа не спрашивает (для этого пришлось бы отправлять команду).
    /// </summary>
    internal static readonly Dictionary<int, MsiBoard> Boards = new()
    {
        [0x7B93] = new("MPG X570 GAMING PRO CARBON WIFI", 6, 1, true), [0x7C34] = new("MEG X570 GODLIKE", 0, 1, true),
        [0x7C35] = new("MEG X570 ACE", 0, 1, true), [0x7C36] = new("PRESTIGE X570 CREATION", 6, 1, true),
        [0x7C37] = new("MPG X570 GAMING PLUS", 6, 2, true), [0x7C59] = new("CREATOR TRX40", 0, 1, false),
        [0x7C60] = new("TRX40-A PRO", 6, 1, false), [0x7C67] = new("MAG B365M MORTAR", 6, 1, false),
        [0x7C71] = new("MEG Z490 ACE", 6, 1, false), [0x7C73] = new("MPG Z490 GAMING CARBON WIFI", 6, 1, false),
        [0x7C75] = new("MPG Z490 GAMING PLUS", 6, 1, false), [0x7C76] = new("MPG Z490M GAMING EDGE", 6, 2, false),
        [0x7C77] = new("MEG Z490I UNIFY", 0, 0, false), [0x7C79] = new("MPG Z490 GAMING EDGE WIFI", 6, 2, false),
        [0x7C80] = new("MAG Z490 TOMAHAWK", 6, 2, false), [0x7C02] = new("MAG B450 TOMAHAWK MAX", 6, 2, false),
        [0x7C81] = new("MAG B460 TOMAHAWK", 6, 2, false), [0x7C82] = new("MAG B460M MORTAR WIFI", 6, 1, false),
        [0x7C83] = new("B460M PRO-VDH WIFI", 6, 1, false), [0x7C84] = new("MAG X570 TOMAHAWK WIFI", 6, 2, true),
        [0x7C86] = new("MPG B460I GAMING EDGE", 6, 1, false), [0x7C87] = new("B450M BAZOOKA MAX WIFI", 6, 2, false),
        [0x7C90] = new("MPG B550 GAMING CARBON WIFI", 6, 1, false), [0x7C91] = new("MAG B550 TOMAHAWK", 6, 2, false),
        [0x7C92] = new("MPG B550I GAMING EDGE WIFI", 6, 0, false), [0x7C94] = new("MAG B550M MORTAR", 6, 1, false),
        [0x7C95] = new("B550M PRO-VDH WIFI", 6, 2, false), [0x7C98] = new("Z490 PLUS", 6, 1, false),
        [0x7D03] = new("MPG Z590 GODLIKE", 0, 1, false), [0x7D06] = new("MPG Z590 GAMING FORCE", 4, 1, false),
        [0x7D07] = new("MPG Z590 GAMING EDGE WIFI", 4, 2, false), [0x7D08] = new("MAG Z590 TOMAHAWK", 6, 2, false),
        [0x7D09] = new("Z590-A PRO WIFI", 6, 2, false), [0x7D13] = new("MEG B550 UNIFY", 6, 1, false),
        [0x7D14] = new("A520M PRO", 6, 1, false), [0x7D15] = new("MAG B560 TOMAHAWK WIFI", 6, 2, false),
        [0x7D17] = new("MAG B560M MORTAR", 6, 2, false), [0x7D18] = new("MAG B560M PRO-VDH", 6, 2, false),
        [0x7D19] = new("MPG B560I GAMING EDGE WIFI", 6, 2, false), [0x7D20] = new("MAG B560M PRO", 6, 2, false),
        [0x7D25] = new("PRO Z690-A WIFI DDR4", 6, 2, false), [0x7D27] = new("MEG Z690 ACE", 6, 2, false),
        [0x7D28] = new("MEG Z690 UNIFY-X", 6, 1, false), [0x7D29] = new("MEG Z690I UNIFY", 6, 0, false),
        [0x7D30] = new("MPG Z690 CARBON WIFI", 6, 2, false), [0x7D31] = new("MPG EDGE WIFI DDR4", 4, 2, false),
        [0x7D32] = new("MAG Z690 TOMAHAWK WIFI DDR4", 1, 1, false), [0x7D33] = new("PRO Z790-VC WIFI", 6, 2, false),
        [0x7D36] = new("PRO Z690-P DDR4", 6, 2, false), [0x7D37] = new("PRO B760M-VC WIFI", 6, 2, false),
        [0x7D38] = new("MEG Z590 UNIFY-X", 0, 1, false), [0x7D40] = new("MPG B760I EDGE WIFI DDR4", 0, 1, false),
        [0x7D41] = new("MAG B660M TOMAHAWK WIFI DDR4", 6, 2, false), [0x7D42] = new("MAG B660 MORTAR WIFI DDR4", 6, 2, false),
        [0x7D43] = new("PRO B660M-A WIFI DDR4", 0, 2, false), [0x7D46] = new("PRO H610M-G DDR4", 0, 0, false),
        [0x7D50] = new("MEG X570S ACE MAX", 6, 1, false), [0x7D51] = new("MEG X570S UNIFY-X MAX", 6, 2, false),
        [0x7D52] = new("MPG X570S CARBON EK X", 6, 1, false), [0x7D53] = new("MPG X570S EDGE MAX WIFI", 6, 2, false),
        [0x7D54] = new("MAG X570S TOMAHAWK MAX WIFI", 6, 2, false), [0x7D59] = new("PRO B660-A DDR4", 0, 2, false),
        [0x7D67] = new("PRO X670-P WIFI", 0, 1, false), [0x7D69] = new("MEG X670E ACE", 9, 1, false),
        [0x7D70] = new("MPG X670E CARBON WIFI", 0, 1, false), [0x7D73] = new("MPG B650I EDGE WIFI", 1, 0, false),
        [0x7D74] = new("MPG B650 CARBON WIFI", 0, 1, false), [0x7D75] = new("MAG B650 TOMAHAWK WIFI", 0, 2, false),
        [0x7D76] = new("MAG B650M MORTAR WIFI", 0, 2, false), [0x7D77] = new("PRO B650M-A WIFI", 0, 2, false),
        [0x7D78] = new("PRO B650-P WIFI", 0, 2, false), [0x7D86] = new("MEG Z790 ACE", 0, 1, false),
        [0x7D88] = new("MPG Z790-S WIFI", 0, 1, false), [0x7D89] = new("MPG Z790 CARBON WIFI", 0, 1, false),
        [0x7D90] = new("B760M BOMBER DDR4", 0, 1, false), [0x7D91] = new("MAG Z790 TOMAHAWK WIFI", 1, 1, false),
        [0x7D93] = new("Z790 GAMING PRO WIFI", 6, 1, false), [0x7D96] = new("MAG B760 TOMAHAWK WIFI DDR5", 0, 2, false),
        [0x7D97] = new("MAG B660 MORTAR MAX WIFI DDR4", 6, 2, false), [0x7D98] = new("PRO B760-P WIFI DDR4", 0, 1, false),
        [0x7D99] = new("PRO B760M-A WIFI DDR4", 6, 1, false), [0x7E01] = new("MAG B760M MORTAR MAX", 0, 1, false),
        [0x7E03] = new("MPG Z790I EDGE WIFI", 6, 0, false), [0x7E06] = new("PRO Z790-P WIFI DDR4", 0, 2, false),
        [0x7E07] = new("PRO Z790-A WIFI DDR4", 0, 2, false), [0x7E09] = new("B650M PROJECT ZERO", 0, 0, false),
        [0x7E10] = new("MPG B650 EDGE WIFI", 0, 2, false), [0x7E12] = new("MAG X670E TOMAHAWK WIFI", 0, 2, false),
        [0x7E16] = new("X670E GAMING PLUS WIFI", 0, 2, false), [0x7E24] = new("B650M GAMING PLUS WIFI", 0, 2, false),
        [0x7E26] = new("B650 GAMING PLUS WIFI", 0, 2, false), [0x7E27] = new("PRO B650M-P", 0, 2, false),
        [0x7E28] = new("PRO A620M-B", 6, 2, true), [0x7E30] = new("B650M GAMING WIFI", 0, 2, false),
    };

    // ------------------------------------------------------------------ эффекты

    /// <summary>
    /// Эффекты контроллера, которые OpenRGB открывает для семейства «185» (MSI_MODE). Без «режима по светодиодам» и без
    /// эффектов, которые в OpenRGB закомментированы. UsesColor = false — контроллер сам перебирает цвета (радуга).
    /// </summary>
    public static readonly LightEffect[] Effects =
    {
        new(1, "Статичный", true, false), new(2, "Дыхание", true, true), new(3, "Мигание", true, true), new(4, "Двойное мигание", true, true),
        new(5, "Молния", true, true), new(21, "Пульсация", true, true), new(23, "Волна", true, true), new(7, "Метеор", true, true),
        new(27, "Визор", true, true), new(36, "Наполнение", true, true), new(19, "Моргание", true, true),
        new(26, "Радужная волна", false, true), new(22, "Смена цветов", false, true), new(15, "Цветное кольцо", false, true),
        new(17, "Двойной метеор", false, true), new(18, "Энергия", false, true), new(16, "Планеты", false, true),
        // Без «Огня» (38) и «Радужного мигания» (29): на проверенной плате (7D98) первый не виден без адресных лент,
        // второй плата не принимает (23.11.2026).
    };

    /// <summary>
    /// Эффекты MSI, которые плата действительно показывает так, как в предпросмотре (проверено на 7D98, 24.11.2026):
    /// статичный, дыхание, мигание, пульсация, радужная волна, смена цветов, цветное кольцо. Остальные (двойное мигание,
    /// молния, волна, метеор, визор, наполнение, моргание, двойной метеор, энергия, планеты) на этой плате выглядят иначе
    /// или не видны — в разделе они спрятаны за «Показать все эффекты платы».
    /// </summary>
    public static readonly byte[] MsiVerified = { 1, 2, 3, 21, 26, 22, 15 };

    public static LightEffect EffectById(byte id) => Effects.FirstOrDefault(e => e.Id == id);

    // ------------------------------------------------------------------ отчёт MSI: чистые функции

    /// <summary>Похоже на настоящий отчёт 0x52: длина, номер отчёта, эффекты в пределах описанных, число светодиодов ARGB в пределах.</summary>
    public static bool LooksValid(byte[] r)
    {
        if (r == null || r.Length != ReportLen || r[0] != ReportId) return false;
        foreach (int z in new[] { 1, 31, 42, 74 }) if (r[z] > 39 && r[z] != 100) return false;
        return r[41] <= 240 && r[52] <= 240;
    }

    /// <summary>Зоны, которые меняются: JRGB1, JRAINBOW1, JRAINBOW2, (JRGB2 — если на плате два JRGB) и общая зона платы.</summary>
    internal static int[] ZonesOf(MsiBoard board) =>
        board?.Jrgb >= 2 ? new[] { 1, 31, 42, 174, 74 } : new[] { 1, 31, 42, 74 };

    /// <summary>
    /// Новый отчёт: как OpenRGB в обычном режиме (MSIMotherboard185Controller::SetMode + SetZoneColor) для всех зон сразу.
    /// Скорость и яркость — в байте +4 (биты 0–1 и 2–6), «свой цвет» — бит 7 байта +8 (снят у радужных эффектов), второй цвет
    /// равен первому. Общая зона платы: у плат без своих светодиодов — синхронизация с разъёмами; у эффектов сложнее «молнии» —
    /// синхронизация JRGB и JPIPE. Число светодиодов ARGB (+10) не трогается, в память платы не сохраняется.
    /// </summary>
    internal static byte[] BuildLook(byte[] current, LightLook look, MsiBoard board)
    {
        var next = (byte[])current.Clone();
        byte effect = look.Effect;
        if (effect == EffectDirect || (effect != 0 && EffectById(effect) == null)) effect = 1;     // «по светодиодам» — никогда
        bool rainbow = effect != 0 && EffectById(effect)?.UsesColor == false;
        byte sb = (byte)(((Math.Clamp(look.Bright, 0, 10) << 2) & 0x7C) | (Math.Clamp(look.Speed, 0, 2) & 0x03));
        void Zone(int z)
        {
            next[z] = effect;
            next[z + 1] = look.R; next[z + 2] = look.G; next[z + 3] = look.B;
            next[z + 4] = sb;
            next[z + 5] = look.R; next[z + 6] = look.G; next[z + 7] = look.B;
            next[z + 8] = rainbow ? (byte)(next[z + 8] & 0x7F) : (byte)(next[z + 8] | 0x80);
            next[z + 9] = 0;
        }
        foreach (int z in ZonesOf(board)) Zone(z);
        // Общая зона платы (ON_BOARD_LED_0, смещение 74).
        if ((board?.Onboard ?? 0) == 0) next[74 + 8] |= 0x01;
        if (effect > 5) { next[74 + 4] |= 0x80; next[74 + 8] |= 0x30; }
        else { next[74 + 4] &= 0x7F; next[74 + 8] &= 0xCF; }
        // Светодиоды на самой плате (ON_BOARD_LED_1…9) — как общая зона, для простых эффектов и плат не «по зонам».
        if (board != null && !board.ZoneBased && effect <= 5)
            for (int i = 0; i < Math.Min(board.Onboard, 9); i++) Zone(84 + 10 * i);
        next[SaveFlag] = 0;
        return next;
    }

    /// <summary>Устройство показывает то, что ему отправили: эффект и цвет зон.</summary>
    internal static bool SameZones(byte[] a, byte[] b, MsiBoard board) =>
        a != null && b != null && ZonesOf(board).All(z => a[z] == b[z] && (a[z] == 0 || (a[z + 1] == b[z + 1] && a[z + 2] == b[z + 2] && a[z + 3] == b[z + 3])));

    /// <summary>Цвет по температуре видеокарты: синий в покое, зелёный, жёлтый, оранжевый, красный у 84 °C и выше. Шаг — чтобы не мигало.</summary>
    public static (byte R, byte G, byte B) TempColor(double t) => t switch
    {
        < 45 => (0x00, 0x5A, 0xFF), < 55 => (0x00, 0xC8, 0xFF), < 65 => (0x00, 0xFF, 0x50), < 72 => (0xB4, 0xFF, 0x00),
        < 78 => (0xFF, 0xC8, 0x00), < 84 => (0xFF, 0x6E, 0x00), _ => (0xFF, 0x00, 0x00),
    };

    /// <summary>Часы «ночью гасить»: «23-7» → (23, 7); пусто или мусор — null.</summary>
    public static (int From, int To)? ParseNight(string s)
    {
        var p = (s ?? "").Split('-');
        return p.Length == 2 && int.TryParse(p[0], out int f) && int.TryParse(p[1], out int t) && f is >= 0 and <= 23 && t is >= 0 and <= 23 && f != t ? (f, t) : null;
    }

    public static bool InNight(int hour, (int From, int To) n) => n.From < n.To ? hour >= n.From && hour < n.To : hour >= n.From || hour < n.To;

    /// <summary>
    /// Что должно светиться сейчас по сценариям (чистая функция): ночь → выключено; игра и «в игре гасить» → выключено;
    /// «по температуре» → цвет температуры с яркостью выбранного; иначе — выбранное, если оно задано и сценарии включены.
    /// null — сценарии ничего не требуют (подсветка — как была до программы).
    /// </summary>
    public static LightLook? Decide(int hour, bool inGame, double gpuTemp, LightLook? profile, bool keep, bool temp, bool gameOff, (int From, int To)? night)
    {
        if (night is { } n && InNight(hour, n)) return LightLook.Off;
        if (gameOff && inGame) return LightLook.Off;
        if (temp && !double.IsNaN(gpuTemp) && gpuTemp > 0)
        {
            var (r, g, b) = TempColor(gpuTemp);
            int bright = profile is { IsOff: false } p ? p.Bright : 10;
            return new LightLook(1, r, g, b, bright, 0);
        }
        if (profile != null && (keep || temp || gameOff || night != null)) return profile;
        return null;
    }

    // ------------------------------------------------------------------ поиск

    public static List<LightDevice> Find()
    {
        var list = new List<LightDevice>();
        foreach (var h in EnumerateHid())
        {
            string key = $"{h.Vid:X4}:{h.Pid:X4}";
            if (list.Any(x => x.Key == key)) continue;
            if (h.Vid == MsiVid && h.UsagePage == 0x0001 && h.FeatLen >= ReportLen)
            {
                bool family185 = h.Report52 == ReportLen - 1;
                Boards.TryGetValue(h.Pid, out var board);
                bool ok = family185 && board != null;
                list.Add(new LightDevice
                {
                    Key = key, Vid = h.Vid, Pid = h.Pid, Path = h.Path, FeatLen = h.FeatLen, CanControl = ok, Board = ok ? board : null,
                    Tested = ok && h.Pid == TestedPid, SuggestHw = ok ? null : key,
                    Name = ok ? L.F("Подсветка платы MSI {0}", board.Name) : L.T("Подсветка платы MSI (Mystic Light)"),
                    Detail = ok
                        ? (h.Pid == TestedPid ? L.T("Разъёмы JRGB и ARGB и подсветка платы: цвет, эффект, яркость, скорость.")
                                              : L.T("Разъёмы JRGB и ARGB и подсветка платы: цвет, эффект, яркость, скорость. Протокол — по описанию OpenRGB, на этой модели в «Пульс ПК» ещё не проверялся."))
                        : family185
                            ? L.F("Контроллер {0} того же поколения, но этой модели нет в списке проверенных — подсветку не трогаю. Нажмите «Предложить».", key)
                            : L.F("Контроллер {0} другого поколения Mystic Light — пока не поддерживается. Нажмите «Предложить».", key),
                });
            }
            else if (h.UsagePage == 0x0059)
                list.Add(new LightDevice
                {
                    Key = key, Vid = h.Vid, Pid = h.Pid, WindowsLighting = true,
                    Name = string.IsNullOrWhiteSpace(h.Product) ? L.F("Устройство {0}", key) : h.Product,
                    Detail = L.T("Поддерживает «Динамическое освещение» Windows: цвет и эффекты — в параметрах Windows."),
                });
            else if (OtherController(h) is { } name)
                list.Add(new LightDevice
                {
                    Key = key, Vid = h.Vid, Pid = h.Pid, Name = name, SuggestHw = key,
                    Detail = h.Vid == 0x03F0 && h.Pid == 0x028E
                        ? L.T("Протокол подсветки этой мыши нигде не описан, а неизвестная команда могла бы сбить её настройки. Цвет мыши — в HyperX NGENUITY.")
                        : L.F("{0} · этим контроллером программа пока не управляет: его протокол у нас не проверен. Цвет — в программе производителя.", key),
                });
        }
        try { AddVendors(list); } catch (Exception ex) { Log.Error("подсветка: другие марки", ex); }
        // Сначала то, чем программа управляет.
        return list.OrderByDescending(d => d.CanControl).ThenBy(d => d.WindowsLighting ? 0 : 1).ToList();
    }

    /// <summary>Контроллеры подсветки других марок (только узнать по VID/PID и названию; запросов им не отправляется).</summary>
    private static string OtherController(Hid h)
    {
        string p = h.Product ?? "";
        if (h.Vid == 0x0B05 && p.Contains("AURA", StringComparison.OrdinalIgnoreCase)) return L.T("Подсветка платы ASUS (Aura)");
        if (h.Vid == 0x048D && h.Pid is 0x5702 or 0x5711 or 0x8297) return L.T("Подсветка платы Gigabyte (RGB Fusion 2)");
        if (h.Vid == 0x26CE && h.Pid == 0x01A2) return L.T("Подсветка платы ASRock (Polychrome)");
        if (h.Vid == 0x1E71) return string.IsNullOrWhiteSpace(p) ? "NZXT" : "NZXT " + p;
        if (h.Vid == 0x1B1C && (p.Contains("Lighting", StringComparison.OrdinalIgnoreCase) || p.Contains("Commander", StringComparison.OrdinalIgnoreCase))) return "Corsair " + p;
        if (h.Vid == 0x03F0 && h.Pid == 0x028E) return "HyperX Pulsefire Haste Wireless";
        return null;
    }

    /// <summary>Текст для бота: какой контроллер, VID:PID, длина отчёта — по ним разработчик ищет описание протокола.</summary>
    public static string SuggestText(LightDevice d) => string.Join("\n",
        L.T("Прошу добавить управление подсветкой:"), d.Name, "VID:PID " + d.Key, $"Pulse PC {Installer.Version}");

    // ------------------------------------------------------------------ запись (по кнопке или сценарию)

    private static readonly object writeGate = new();
    private static string SnapshotPath(LightDevice d) => SecureStore.PathOf(Path.Combine("lighting", $"{d.Kind}-{d.Pid:X4}.bin"));

    public static bool HasSnapshot(LightDevice d) => d != null && File.Exists(SnapshotPath(d));

    /// <summary>Поставить эффект и цвет (Off — выключить). Перед первым изменением сохраняется копия того, что было.</summary>
    public static string Apply(LightDevice d, LightLook look)
    {
        if (d == null || !d.CanControl) return L.T("Этим устройством программа не управляет.");
        if (d.Kind != "msi") { lock (writeGate) return VendorApply(d, look); }
        lock (writeGate)
        {
            try
            {
                var current = Read(d);
                if (!LooksValid(current)) return L.T("Плата ответила не так, как ожидалось, — подсветку не трогаю.");
                string snap = SnapshotPath(d);
                if (!File.Exists(snap))
                {
                    WriteSnapshot(snap, current);
                }
                var next = BuildLook(current, look, d.Board);
                // Как MSI Center и OpenRGB: сначала прежнее состояние, затем новое — контроллер принимает пару отчётов.
                if (!Write(d, current) || !Write(d, next)) return L.T("Плата не приняла команду. Если открыт MSI Center, закройте его и попробуйте ещё раз.");
                Thread.Sleep(150);
                var check = Read(d);
                bool same = SameZones(check, next, d.Board);
                Log.Info($"подсветка MSI {d.Pid:X4}: {(look.IsOff ? "выключена" : $"эффект {look.Effect}, цвет {look.R:X2}{look.G:X2}{look.B:X2}, яркость {look.Bright}, скорость {look.Speed}")}, проверка {(same ? "совпала" : "не совпала")}");
                if (!same) return L.T("Команда отправлена, но плата показывает другое. Возможно, подсветкой управляет MSI Center — закройте его.");
                lastApplied = look.ToString();
                return look.IsOff ? L.T("Подсветка платы выключена. «Вернуть как было» включит прежнюю.") : L.T("Готово. «Вернуть как было» вернёт прежнюю подсветку.");
            }
            catch (Exception ex) { Log.Error("подсветка: запись", ex); return L.T("Не удалось связаться с контроллером подсветки."); }
        }
    }

    /// <summary>Вернуть подсветку, которая была до первого изменения программой. forget — удалить копию (кнопка «Вернуть как было»).</summary>
    public static string Restore(LightDevice d, bool forget = true)
    {
        if (d == null || !d.CanControl) return L.T("Этим устройством программа не управляет.");
        if (d.Kind != "msi") { lock (writeGate) return VendorRestore(d, forget); }
        lock (writeGate)
        {
            try
            {
                string snap = SnapshotPath(d);
                if (!File.Exists(snap)) return L.T("Копии нет — программа подсветку не меняла.");
                if (File.GetAttributes(snap).HasFlag(FileAttributes.ReparsePoint)) return L.T("Копия подменена ссылкой — подсветку не трогаю.");
                var saved = File.ReadAllBytes(snap);
                if (!LooksValid(saved)) return L.T("Копия повреждена — подсветку не трогаю. Вернуть подсветку можно в MSI Center.");
                saved[SaveFlag] = 0;
                var current = Read(d);
                if (!LooksValid(current) || !Write(d, current) || !Write(d, saved)) return L.T("Плата не приняла команду. Если открыт MSI Center, закройте его и попробуйте ещё раз.");
                if (forget) File.Delete(snap);
                lastApplied = null;
                Log.Info($"подсветка MSI {d.Pid:X4}: возвращена прежняя");
                return L.T("Прежняя подсветка возвращена.");
            }
            catch (Exception ex) { Log.Error("подсветка: возврат", ex); return L.T("Не удалось связаться с контроллером подсветки."); }
        }
    }

    // ------------------------------------------------------------------ выбор пользователя и сценарии

    /// <summary>Выбранный вид (последнее «Поставить» или «Выключить»).</summary>
    public const string KProfile = "lighting.profile";
    /// <summary>Ставить выбранное при запуске программы.</summary>
    public const string KKeep = "lighting.keep2";
    /// <summary>Цвет по температуре видеокарты.</summary>
    public const string KTemp = "lighting.temp";
    /// <summary>Во время игры гасить подсветку.</summary>
    public const string KGameOff = "lighting.gameoff";
    /// <summary>Ночью гасить подсветку: «23-7» или пусто.</summary>
    public const string KNight = "lighting.night";
    /// <summary>Прежний ключ 1.6 до эффектов: «r,g,b,яркость» или «off» — переносится в KProfile + KKeep.</summary>
    private const string KOldKeep = "lighting.keep";

    private static PanelHost host;
    private static Timer timer;
    private static volatile string lastApplied;
    /// <summary>Сценарий сейчас держит подсветку погашенной или перекрашенной (в настройках): после сбоя программа вернёт её при запуске.</summary>
    private const string KActive = "lighting.active";

    /// <summary>Запуск программы: перенести старую настройку и запустить сценарии (они ничего не делают, пока не включены).</summary>
    public static void Init(PanelHost h)
    {
        host = h;
        var s = h?.Settings;
        if (s == null) return;
        string old = s.Get(KOldKeep);
        if (!string.IsNullOrEmpty(old))
        {
            var p = old.Split(',');
            if (old == "off") s.Set(KProfile, LightLook.Off.ToString());
            else if (p.Length == 4 && byte.TryParse(p[0], out byte r) && byte.TryParse(p[1], out byte g) && byte.TryParse(p[2], out byte b) && int.TryParse(p[3], out int br))
                s.Set(KProfile, new LightLook(1, r, g, b, Math.Clamp(br, 0, 10), 0).ToString());
            s.SetBool(KKeep, true);
            s.Set(KOldKeep, null);
            s.Save();
        }
        timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(20));
    }

    /// <summary>Есть ли что делать сценариям (иначе такты ничего не трогают).</summary>
    public static bool ScenariosOn(AppSettings s) =>
        s != null && (s.GetBool(KKeep) || s.GetBool(KTemp) || s.GetBool(KGameOff) || ParseNight(s.Get(KNight)) != null);

    /// <summary>Сценарий поменял подсветку не по кнопке — забыть, что ставил (кнопка «Поставить» тоже его сбрасывает).</summary>
    public static void Forget() => lastApplied = null;

    private static void Tick()
    {
        try
        {
            var s = host?.Settings;
            bool pending = lastApplied == null && s?.Get(KActive, "") is { Length: > 0 };
            if (s == null || !ScenariosOn(s) && !pending) return;
            var profile = LightLook.Parse(s.Get(KProfile));
            double temp = host.Live?.Invoke()?.GpuTemp ?? double.NaN;
            var want = Decide(DateTime.Now.Hour, GameHooks.InGame, temp, profile, s.GetBool(KKeep), s.GetBool(KTemp), s.GetBool(KGameOff), ParseNight(s.Get(KNight)));
            string key = want?.ToString();
            if (key == lastApplied && !(key == null && pending)) return;
            // Устройства, выключенные переключателем «менять» в разделе, сценарии не трогают.
            var all = Find().Where(x => x.CanControl && !s.GetBool(PulsePC.Panels.LightingPanel.KSkip + x.Key)).ToList();
            if (all.Count == 0) return;
            bool had = lastApplied != null || pending;
            // Отметка — до изменения: если программа упадёт или компьютер выключится, следующий запуск вернёт подсветку.
            if ((key ?? "") != s.Get(KActive, "")) { s.Set(KActive, key); s.Save(); }
            // ASRock сохраняет каждое изменение в память платы — частый сценарий «по температуре» изнашивал бы её: там он не работает.
            var calm = Decide(DateTime.Now.Hour, GameHooks.InGame, double.NaN, profile, s.GetBool(KKeep), false, s.GetBool(KGameOff), ParseNight(s.Get(KNight)));
            foreach (var d in all)
            {
                if (d.Kind == "asrock")
                {
                    if (calm?.ToString() == lastCalm && !pending) continue;
                    if (calm is { } quiet) Apply(d, quiet);
                    else if (had && HasSnapshot(d) && d.ExactRestore) Restore(d, forget: false);
                    continue;
                }
                if (want is { } look) Apply(d, look);
                else if (had && HasSnapshot(d) && d.ExactRestore) Restore(d, forget: false);     // сценарий кончился — как было до программы
            }
            lastCalm = calm?.ToString();
            lastApplied = key;
        }
        catch (Exception ex) { Log.Error("подсветка: сценарии", ex); }
    }

    private static string lastCalm;

    /// <summary>Выход из программы: погашенную сценарием («в игре», «ночью») подсветку вернуть — включить её обратно будет некому.</summary>
    public static void Shutdown()
    {
        var s = host?.Settings;
        if (s == null || lastApplied == null || LightLook.Parse(lastApplied) is not { IsOff: true }) return;
        var profile = LightLook.Parse(s.Get(KProfile));
        foreach (var d in Find().Where(x => x.CanControl && !s.GetBool(PulsePC.Panels.LightingPanel.KSkip + x.Key)))
        {
            if (profile is { IsOff: false } look && s.GetBool(KKeep)) Apply(d, look);
            else if (HasSnapshot(d) && d.ExactRestore) Restore(d, forget: false);
        }
        lastApplied = null;
        s.Set(KActive, null);
        s.Save();
    }

    /// <summary>Записать снимок целиком: обрыв посреди записи не оставит половину (её бы потом «вернули»).</summary>
    internal static void WriteSnapshot(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, false);
    }

    // ------------------------------------------------------------------ HID

    private static byte[] Read(LightDevice d)
    {
        using var h = Open(d.Path);
        if (h.IsInvalid) return null;
        var buf = new byte[Math.Max(d.FeatLen, ReportLen)];
        buf[0] = ReportId;
        if (!HidD_GetFeature(h, buf, buf.Length)) return null;
        return buf.Take(ReportLen).ToArray();
    }

    private static bool Write(LightDevice d, byte[] report)
    {
        if (!LooksValid(report)) return false;
        using var h = Open(d.Path);
        if (h.IsInvalid) return false;
        var buf = new byte[Math.Max(d.FeatLen, ReportLen)];       // Windows ждёт буфер полной длины feature-отчёта коллекции
        Array.Copy(report, buf, ReportLen);
        return HidD_SetFeature(h, buf, buf.Length);
    }

    private static SafeFileHandle Open(string path) => CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);

    private sealed class Hid { public string Path = "", Product = ""; public int Vid, Pid, FeatLen, Report52; public ushort UsagePage; }

    /// <summary>Коллекции HID: открываются без прав на чтение и запись — только описание (и длина отчёта 0x52 из него).</summary>
    private static List<Hid> EnumerateHid()
    {
        var list = new List<Hid>();
        HidD_GetHidGuid(out Guid guid);
        IntPtr set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return list;
        try
        {
            for (int i = 0; i < 1000; i++)
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did)) break;
                SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                if (need <= 0 || need > 4096) continue;
                IntPtr detail = Marshal.AllocHGlobal(need);
                string path;
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    path = SetupDiGetDeviceInterfaceDetailW(set, ref did, detail, need, out _, IntPtr.Zero) ? Marshal.PtrToStringUni(detail + 4) : null;
                }
                finally { Marshal.FreeHGlobal(detail); }
                if (string.IsNullOrEmpty(path)) continue;
                using var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;
                var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                if (!HidD_GetAttributes(h, ref attr)) continue;
                var x = new Hid { Path = path, Vid = attr.VendorID, Pid = attr.ProductID };
                if (HidD_GetPreparsedData(h, out IntPtr pp))
                {
                    try
                    {
                        if (HidP_GetCaps(pp, out HIDP_CAPS caps) == 0x00110000)
                        {
                            x.UsagePage = caps.UsagePage; x.FeatLen = caps.FeatureReportByteLength;
                            if (x.Vid == MsiVid) x.Report52 = FeatureBytes(pp, caps.NumberFeatureValueCaps, ReportId);
                        }
                    }
                    finally { HidD_FreePreparsedData(pp); }
                }
                var name = new byte[256];
                if (HidD_GetProductString(h, name, name.Length)) x.Product = Encoding.Unicode.GetString(name).TrimEnd('\0').Trim();
                list.Add(x);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    /// <summary>Сколько байт данных в feature-отчёте с этим номером (по описанию отчётов, без обращения к устройству).</summary>
    private static int FeatureBytes(IntPtr pp, ushort count, byte reportId)
    {
        if (count == 0 || count > 256) return 0;
        const int size = 72;
        var raw = new byte[count * size];
        ushort n = count;
        if (HidP_GetValueCaps(2, raw, ref n, pp) != 0x00110000) return 0;
        int bits = 0;
        for (int i = 0; i < n; i++)
        {
            int o = i * size;
            if (raw[o + 2] != reportId) continue;
            bits += BitConverter.ToUInt16(raw, o + 18) * BitConverter.ToUInt16(raw, o + 20);
        }
        return bits / 8;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }
    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices, NumberOutputButtonCaps,
            NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort length, IntPtr p);
    [DllImport("hid.dll")] private static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buffer, int length);
    [DllImport("hid.dll")] private static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buffer, int length);
    [DllImport("hid.dll")] private static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buffer, int length);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll")] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int need, IntPtr info);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    // ------------------------------------------------------------------ самопроверка (чистые функции, устройства не трогаются)

    /// <summary>Отчёт 0x52 настоящей платы PRO B760-P WIFI DDR4 (радуга на ARGB, по 100 светодиодов), прочитан 23.11.2026.</summary>
    private static byte[] Sample() => Convert.FromHexString(string.Concat(
        "5219FF00002800FF008000" + "1AFF000028",
        "00FF0080001AFF00002800FF00800016",
        "FF00002AFF0000000064" + "16FF00002AFF",
        "00000000640000000028000000800" + "00C",
        "01FF00002800FF00800016FF0000AAFF",
        "0000010401FF00002800FF00800001FF",
        "00002800FF00800001FF00002800FF00",
        "800001FF00002800FF00800000FF0000",
        "2800FF00800019FF00002800FF000000",
        "01FF00002800FF00800501FF00002800",
        "FF00800501FF00002800FF00800501FF",
        "00002800FF00800500")).Take(ReportLen).ToArray();

    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }
        var s = Sample();
        var mine = Boards[TestedPid];
        Check($"образец отчёта: {s.Length} байт, первый {s[0]:X2}", s.Length == ReportLen && LooksValid(s));
        Check("таблица плат: проверенная плата есть, B550 GAMING PLUS (нужна прошивка ≥ 6) — нет, H610M-G — есть",
              Boards.ContainsKey(0x7D98) && !Boards.ContainsKey(0x7C56) && Boards.ContainsKey(0x7D46) && Boards.Count >= 80);

        var red = BuildLook(s, new LightLook(1, 0xFF, 0x10, 0x20, 7, 0), mine);
        int[] z4 = { 1, 31, 42, 74 };
        Check("статичный: 4 зоны — эффект 1, цвет FF1020 (оба цвета), яркость 7", z4.All(z => red[z] == 1 && red[z + 1] == 0xFF && red[z + 2] == 0x10 && red[z + 3] == 0x20
              && red[z + 5] == 0xFF && red[z + 6] == 0x10 && red[z + 7] == 0x20 && (red[z + 4] >> 2 & 0x1F) == 7 && (red[z + 4] & 3) == 0));
        Check("статичный: свой цвет (бит 7), у платы без своих светодиодов — синхронизация с разъёмами", z4.All(z => (red[z + 8] & 0x80) != 0) && (red[74 + 8] & 0x01) != 0);
        Check("статичный: у общей зоны нет синхронизации JRGB/JPIPE", (red[74 + 4] & 0x80) == 0 && (red[74 + 8] & 0x30) == 0);
        Check("число светодиодов ARGB не тронуто (100 и 100), в память платы не сохраняется", red[41] == 100 && red[52] == 100 && red[184] == 0);
        var touched = new HashSet<int>(z4.SelectMany(z => Enumerable.Range(z, 10)));
        Check("остальные байты отчёта не изменились (JRGB2, светодиоды платы, Corsair)", Enumerable.Range(0, ReportLen).Where(i => !touched.Contains(i) && i != 184).All(i => red[i] == s[i]));
        Check("исходный отчёт не изменён (копия)", s[1] == 0x19);

        var wave = BuildLook(s, new LightLook(26, 0, 0, 0, 10, 2), mine);
        Check("радужная волна: эффект 26, без «своего цвета», скорость 2, у общей зоны — синхронизация JRGB и JPIPE",
              z4.All(z => wave[z] == 26 && (wave[z + 8] & 0x80) == 0 && (wave[z + 4] & 3) == 2) && (wave[74 + 4] & 0x80) != 0 && (wave[74 + 8] & 0x30) == 0x30);
        var off = BuildLook(s, LightLook.Off, mine);
        Check("выключить: эффект 0 на всех зонах", z4.All(z => off[z] == 0) && off[184] == 0);
        var direct = BuildLook(s, new LightLook(EffectDirect, 1, 2, 3, 10, 0), mine);
        Check("«по светодиодам» (0x25) никогда: подменяется статичным", z4.All(z => direct[z] == 1));

        var two = BuildLook(s, new LightLook(2, 0, 0xFF, 0, 10, 1), Boards[0x7D75]);      // MAG B650 TOMAHAWK: два JRGB
        Check("плата с двумя JRGB: меняется и JRGB2 (174)", two[174] == 2 && two[175] == 0 && two[176] == 0xFF && ZonesOf(Boards[0x7D75]).Contains(174) && !ZonesOf(mine).Contains(174));
        var onb = BuildLook(s, new LightLook(1, 0xAA, 0xBB, 0xCC, 10, 0), Boards[0x7D99]);  // PRO B760M-A: 6 светодиодов на плате
        Check("плата со своими светодиодами: светодиоды 1–6 (84…134) — тот же цвет, 7-й — нет", Enumerable.Range(0, 6).All(i => onb[84 + 10 * i] == 1 && onb[85 + 10 * i] == 0xAA) && onb[144] == s[144]);
        var zb = BuildLook(s, new LightLook(1, 0xAA, 0xBB, 0xCC, 10, 0), Boards[0x7C37]);   // X570 GAMING PLUS: «по зонам»
        Check("плата «по зонам»: светодиоды платы 1…9 не трогаются", Enumerable.Range(0, 6).All(i => zb[84 + 10 * i] == s[84 + 10 * i]));

        var bad = (byte[])s.Clone(); bad[0] = 0x53;
        var badLeds = (byte[])s.Clone(); badLeds[41] = 250;
        Check("чужой или испорченный отчёт отвергается", !LooksValid(bad) && !LooksValid(s.Take(184).ToArray()) && !LooksValid(badLeds) && !LooksValid(null));
        Check("сверка зон после записи", SameZones(red, BuildLook(s, new LightLook(1, 0xFF, 0x10, 0x20, 7, 0), mine), mine) && !SameZones(red, BuildLook(s, new LightLook(1, 0, 0, 0xFF, 7, 0), mine), mine));

        Check("вид: запись и разбор; мусор и недопустимые значения — null",
              LightLook.Parse(new LightLook(23, 1, 2, 3, 8, 1).ToString()) == new LightLook(23, 1, 2, 3, 8, 1) && LightLook.Parse("1,2,3") == null
              && LightLook.Parse("99,1,1,1,10,0") == null && LightLook.Parse("1,1,1,1,11,0") == null && LightLook.Parse("0,0,0,0,0,0")?.IsOff == true);
        Check("все эффекты разные и не «по светодиодам»", Effects.Select(e => e.Id).Distinct().Count() == Effects.Length && Effects.All(e => e.Id is > 0 and <= 39 && e.Id != EffectDirect));

        Check("температура → цвет: 40 °C синий, 70 °C жёлто-зелёный, 90 °C красный",
              TempColor(40) == (0x00, 0x5A, 0xFF) && TempColor(70) == (0xB4, 0xFF, 0x00) && TempColor(90) == (0xFF, 0x00, 0x00));
        Check("ночь 23–7: 23 и 3 часа — ночь, 12 — нет; 1–6: 0 — нет", InNight(23, (23, 7)) && InNight(3, (23, 7)) && !InNight(12, (23, 7)) && !InNight(0, (1, 6)) && InNight(5, (1, 6)));
        Check("разбор часов: «23-7» — да, «7-7» и мусор — нет", ParseNight("23-7") == (23, 7) && ParseNight("7-7") == null && ParseNight("x") == null && ParseNight("") == null);
        var prof = new LightLook(2, 1, 2, 3, 6, 1);
        Check("сценарии: ночь важнее всего; игра + «гасить в игре» — выключено",
              Decide(23, false, 50, prof, true, true, true, (23, 7))?.IsOff == true && Decide(15, true, 50, prof, true, false, true, null)?.IsOff == true);
        Check("сценарии: по температуре — статичный цвет температуры с яркостью выбранного; без температуры — выбранное",
              Decide(15, false, 90, prof, false, true, false, null) == new LightLook(1, 0xFF, 0, 0, 6, 0) && Decide(15, false, double.NaN, prof, false, true, false, null) == prof);
        Check("сценарии выключены — ничего не требуют; «при запуске» — выбранное",
              Decide(15, false, 50, prof, false, false, false, null) == null && Decide(15, false, 50, prof, true, false, false, null) == prof && Decide(15, true, 50, null, false, false, false, null) == null);
        foreach (var (name, ok) in VendorChecks()) Check(name, ok);
        return fails.Count == 0 ? "OK" : "FAIL: " + string.Join("; ", fails);
    }
}
