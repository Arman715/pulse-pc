using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PulsePC.Services;

/// <summary>
/// Таблица устройств: какая коллекция, какой запрос и где в ответе заряд. Байты запросов — по открытым описаниям протоколов;
/// смещения — в буфере Windows (номер отчёта в байте 0; у отчётов без номера там 0).
/// </summary>
internal static partial class VendorBattery
{

    private static Model M(int pid, string name, DeviceKind kind) => new(pid, name, kind);
    private static Model[] Ms(DeviceKind kind, string name, params int[] pids) => pids.Select(p => M(p, name, kind)).ToArray();
    private const DeviceKind Mouse = DeviceKind.Mouse, Headset = DeviceKind.Headset, Keyboard = DeviceKind.Keyboard;

    internal static readonly List<Protocol> Protocols = new()
    {
        // ───────── HyperX ─────────
        // Pulsefire Haste (первая модель): MI_02, FF00/0001, 65 байт без номера. 00 51 → [5] процент, [6] 0 батарея / 1 заряжается / 2 заряжена.
        new Protocol
        {
            Id = "hyperx-haste", Brand = "HyperX", Vid = 0x03F0, Page = 0xFF00, Usage = 0x0001, InLen = 65, OutLen = 65,
            Models = Ms(Mouse, "Pulsefire Haste Wireless", 0x028E, 0x048E), Tested = true,
            Read = (p, _) => PercentStatus(p.Ask(new byte[] { 0x00, 0x51 }, r => Has(r, (0, 0x00), (1, 0x51)) && r.Length > 6), 5, 6),
        },
        // Pulsefire Dart: тот же запрос, но ответ годен, только если [1..4] = 51 00 00 03 (иначе мышь спит).
        new Protocol
        {
            Id = "hyperx-dart", Brand = "HyperX", Vid = 0x0951, Page = 0xFF00, Usage = 0x0001, Mi = 2, OutLen = 65,
            Models = Ms(Mouse, "Pulsefire Dart", 0x16E1),
            Read = (p, _) =>
            {
                var r = p.Ask(new byte[] { 0x00, 0x51 }, x => Has(x, (1, 0x51)) && x.Length > 6);
                if (r == null || !Has(r, (2, 0x00), (3, 0x00), (4, 0x03))) return Reading.NoAnswer;
                return Reading.Pct(r[5] is >= 1 and <= 100 ? r[5] : null, r[6] == 1);
            },
        },
        // Pulsefire Haste 2 и Cloud Alpha 2: 52 01 → 53 01, [2] = мышь на связи; 50 02 → 51 02, [2] процент, [3] 1 заряжается / 2 заряжена.
        new Protocol
        {
            Id = "hyperx-haste2", Brand = "HyperX", Vid = 0x03F0, Page = 0xFF00, Usage = 0x0001, Mi = 2,
            Models = Ms(Mouse, "Pulsefire Haste 2 Wireless", 0x0F98, 0x0D97).Concat(new[] { M(0x0AB5, "Pulsefire Haste 2 Core Wireless", Mouse), M(0x0DA0, "Pulsefire Haste 2 Mini Wireless", Mouse) }).ToArray(),
            Read = (p, _) => Haste2(p),
        },
        new Protocol
        {
            Id = "hyperx-alpha2", Brand = "HyperX", Vid = 0x03F0, Page = 0xFF13, Usage = 0xFF00,
            Models = Ms(Headset, "Cloud Alpha 2 Wireless", 0x08BE),
            Read = (p, _) => Haste2(p),
        },
        // Cloud III Wireless и Cloud II Core Wireless: 66 82 → [2] на связи; 66 89 → [4] процент; 66 8A → [2] = 1 заряжается.
        new Protocol
        {
            Id = "hyperx-cloud3", Brand = "HyperX", Vid = 0x03F0, Page = 0, OutLen = 62,
            Models = Ms(Headset, "Cloud III Wireless", 0x0C9D, 0x05B7, 0x0FCC).Concat(Ms(Headset, "Cloud II Core Wireless", 0x069F, 0x0995)).ToArray(),
            Read = (p, _) =>
            {
                byte[] Cmd(byte c) => p.Ask(new byte[] { 0x66, c }, r => Has(r, (0, 0x66), (1, c)) && r.Length > 4);
                var link = Cmd(0x82);
                if (link == null || link[2] == 0) return Reading.NoAnswer;
                var bat = Cmd(0x89);
                if (bat == null) return Reading.NoAnswer;
                var chg = Cmd(0x8A);
                return Reading.Pct(bat[4], chg?[2] == 1);
            },
        },
        // Cloud II Wireless (HP): FF90/0303. 06 FF BB 02 → [7] процент; 06 FF BB 03 → [4] = 1 заряжается.
        new Protocol
        {
            Id = "hyperx-cloud2", Brand = "HyperX", Vid = 0x03F0, Page = 0xFF90, Usage = 0x0303,
            Models = Ms(Headset, "Cloud II Wireless", 0x0696, 0x018B, 0x0D93, 0x0C8C),
            Read = (p, _) =>
            {
                byte[] Cmd(byte c) => p.Ask(new byte[] { 0x06, 0xFF, 0xBB, c }, r => Has(r, (0, 0x06), (1, 0xFF), (2, 0xBB), (3, c)) && r.Length > 7);
                var bat = Cmd(0x02);
                if (bat == null) return Reading.NoAnswer;
                return Reading.Pct(bat[7], Cmd(0x03)?[4] == 1);
            },
        },
        // Cloud II Wireless (Kingston) и Cloud Flight S: FF13/0001, 62 байта. Длинный запрос с кодом команды в [15]; ответ 0B .. BB cmd.
        new Protocol
        {
            Id = "hyperx-cloud2k", Brand = "HyperX", Vid = 0x0951, Page = 0xFF13, Usage = 0x0001,
            Models = new[] { M(0x1718, "Cloud II Wireless", Headset), M(0x16EA, "Cloud Flight S", Headset), M(0x16EB, "Cloud Flight S", Headset) },
            Read = (p, _) =>
            {
                byte[] Cmd(byte c) => p.Ask(new byte[] { 0x06, 0x00, 0x02, 0x00, 0x9A, 0x00, 0x00, 0x68, 0x4A, 0x8E, 0x0A, 0x00, 0x00, 0x00, 0xBB, c, 0x00 },
                                            r => Has(r, (0, 0x0B), (2, 0xBB), (3, c)) && r.Length > 7);
                var bat = Cmd(0x02);
                if (bat == null) return Reading.NoAnswer;
                return Reading.Pct(bat[7], Cmd(0x03)?[4] == 1);
            },
        },
        // Cloud Alpha Wireless: 21 BB 03 → [3] = 1 выключена; 21 BB 0B → [3] процент; 21 BB 0C → [3] = 1 заряжается.
        new Protocol
        {
            Id = "hyperx-alpha", Brand = "HyperX", Vid = 0x03F0, Page = 0,
            Models = Ms(Headset, "Cloud Alpha Wireless", 0x098D),
            Read = (p, _) =>
            {
                byte[] Cmd(byte c) => p.Ask(new byte[] { 0x21, 0xBB, c }, r => Has(r, (0, 0x21), (2, c)) && r.Length > 3);
                var off = Cmd(0x03);
                if (off == null || off[3] == 1) return Reading.NoAnswer;
                var bat = Cmd(0x0B);
                if (bat == null) return Reading.NoAnswer;
                return Reading.Pct(bat[3], Cmd(0x0C)?[3] == 1);
            },
        },
        // Cloud Flight: 21 FF 05 → [3..4] напряжение (старший байт первым). Выше 4107 mV — на зарядке.
        new Protocol
        {
            Id = "hyperx-flight", Brand = "HyperX", Vid = 0x0951, Page = 0,
            Models = Ms(Headset, "Cloud Flight", 0x16C4, 0x1723, 0x1749),
            Read = (p, _) => FlightVoltage(p),
        },
        new Protocol
        {
            Id = "hyperx-flight-hp", Brand = "HyperX", Vid = 0x03F0, Page = 0,
            Models = Ms(Headset, "Cloud Flight", 0x0E90),
            Read = (p, _) => FlightVoltage(p),
        },
        // Cloud Stinger Core Wireless: feature-отчёт FF; ответ FF 12 05, [9] 03 батарея / 05 заряжается / 06 заряжена, [11..12] напряжение.
        new Protocol
        {
            Id = "hyperx-stinger", Brand = "HyperX", Vid = 0x03F0, Page = 0xFF00, Usage = 0x0001, Mi = 3,
            Models = Ms(Headset, "Cloud Stinger Core Wireless", 0x0A93, 0x0A8E, 0x0B93),
            Read = (p, _) => Stinger(p),
        },
        new Protocol
        {
            Id = "hyperx-stinger-k", Brand = "HyperX", Vid = 0x0951, Page = 0xFF00, Usage = 0x0001, Mi = 3,
            Models = Ms(Headset, "Cloud Stinger Core Wireless", 0x170B, 0x1713, 0x173F),
            Read = (p, _) => Stinger(p),
        },

        // ───────── SteelSeries ─────────
        // Arctis 1 / 7X / 7P: FF43/0202. 06 12 → [2] = 1 выключена, [3] процент.
        new Protocol
        {
            Id = "ss-arctis1", Brand = "SteelSeries", Vid = 0x1038, Page = 0xFF43, Usage = 0x0202,
            Models = new[] { M(0x12B3, "Arctis 1 Wireless", Headset), M(0x12B6, "Arctis 1 Wireless", Headset), M(0x12D7, "Arctis 7X", Headset), M(0x12D5, "Arctis 7P", Headset) },
            Read = (p, _) =>
            {
                var r = p.Ask(new byte[] { 0x06, 0x12 }, x => Has(x, (0, 0x06), (1, 0x12)) && x.Length > 3, 1000);
                return r == null || r[2] == 1 ? Reading.NoAnswer : Reading.Pct(r[3]);
            },
        },
        // Arctis 7 / Pro (2019): FF43/0202. 06 18 → [2] процент (0 — выключена).
        new Protocol
        {
            Id = "ss-arctis7", Brand = "SteelSeries", Vid = 0x1038, Page = 0xFF43, Usage = 0x0202,
            Models = Ms(Headset, "", 0x1260, 0x12AD, 0x1252, 0x1280),
            Read = (p, _) =>
            {
                var r = p.Ask(new byte[] { 0x06, 0x18 }, x => Has(x, (0, 0x06), (1, 0x18)) && x.Length > 2, 1000);
                return r == null || r[2] == 0 ? Reading.NoAnswer : Reading.Pct(r[2]);
            },
        },
        // Arctis Nova Pro Wireless: MI_04. 06 B0 → [6] уровень 0…8, [15] 1 выключена / 2 заряжается.
        new Protocol
        {
            Id = "ss-novapro", Brand = "SteelSeries", Vid = 0x1038, Page = 0, Mi = 4,
            Models = Ms(Headset, "Arctis Nova Pro Wireless", 0x12E0, 0x12E5, 0x225D),
            Read = (p, _) =>
            {
                var r = p.Ask(new byte[] { 0x06, 0xB0 }, x => Has(x, (0, 0x06), (1, 0xB0)) && x.Length > 15, 1000);
                if (r == null || r[15] == 1) return Reading.NoAnswer;
                return Reading.Pct(Steps(r[6], 8), r[15] == 2, approx: true);
            },
        },
        // Arctis Nova 7 / 5 / 3P / 7+: FFC0/0001, MI_03, 64 байта без номера. 00 B0 → поля зависят от модели.
        new Protocol
        {
            Id = "ss-nova", Brand = "SteelSeries", Vid = 0x1038, Page = 0xFFC0, Usage = 0x0001, Mi = 3,
            Models = Ms(Headset, "Arctis Nova 7", 0x2202, 0x2206, 0x220A, 0x223A, 0x227A, 0x22A4, 0x22A1, 0x227E, 0x2258, 0x229E, 0x22AD, 0x22A9, 0x22A5, 0x22A7)
                .Concat(Ms(Headset, "Arctis Nova 5", 0x2232, 0x2253)).Concat(Ms(Headset, "Arctis Nova 3P", 0x2269, 0x226D))
                .Concat(Ms(Headset, "Arctis 7+", 0x220E, 0x2212, 0x2216, 0x2236))
                .Concat(Ms(Headset, "Arctis Nova 7P", 0x2298)).ToArray(),     // Nova 7P V2: процент, как у Nova 7 (HeadsetControl)
            Read = (p, pid) =>
            {
                var r = p.Ask(new byte[] { 0x00, 0xB0 }, x => Has(x, (1, 0xB0)) && x.Length > 5, 1000);
                if (r == null) return Reading.NoAnswer;
                if (pid is 0x2232 or 0x2253 or 0x2269 or 0x226D)          // Nova 5 / 3P: процент
                    return r[2] == 2 ? Reading.NoAnswer : Reading.Pct(r[4], r[5] == 1);
                if (pid is 0x220E or 0x2212 or 0x2216 or 0x2236)          // 7+: уровень 0…4
                    return r[2] == 1 ? Reading.NoAnswer : Reading.Pct(Steps(r[3], 4), r[4] == 1, approx: true);
                if (r[4] == 0) return Reading.NoAnswer;                    // Nova 7: [4] 0 — выключена, 1 и 2 — заряжается
                bool steps = pid is 0x2202 or 0x2206 or 0x220A or 0x223A or 0x227A or 0x22A4;
                return Reading.Pct(steps ? Steps(r[3], 4) : r[3], r[4] is 1 or 2, approx: steps);
            },
        },
        // Мыши Aerox и Prime: MI_03, без номера. Через приёмник 00 D2, по проводу 00 92. [2]: младшие 7 бит n = 1…21 → (n−1)·5 %, бит 7 — зарядка.
        // Aerox 3 Gen 2: [2] 0 батарея / 1 заряжается / 2 заряжена, [3] процент. Ответ 40 FF — приёмник не видит мышь.
        new Protocol
        {
            Id = "ss-aerox", Brand = "SteelSeries", Vid = 0x1038, Page = 0, Mi = 3,
            Models = new[]
            {
                M(0x1838, "Aerox 3 Wireless", Mouse), M(0x183A, "Aerox 3 Wireless", Mouse), M(0x1878, "Aerox 3 Wireless", Mouse), M(0x187A, "Aerox 3 Wireless", Mouse),
                M(0x1852, "Aerox 5 Wireless", Mouse), M(0x1854, "Aerox 5 Wireless", Mouse), M(0x185C, "Aerox 5 Wireless Destiny", Mouse), M(0x185E, "Aerox 5 Wireless Destiny", Mouse),
                M(0x1858, "Aerox 9 Wireless", Mouse), M(0x185A, "Aerox 9 Wireless", Mouse), M(0x1840, "Prime Wireless", Mouse), M(0x1842, "Prime Wireless", Mouse),
                M(0x1860, "Aerox 5 Wireless Diablo", Mouse), M(0x1890, "Aerox 3 Wireless Gen 2", Mouse), M(0x1892, "Aerox 3 Wireless Gen 2", Mouse),
                // по rivalcfg: Aerox 5 Diablo (провод), Aerox 9 WOW, Prime Mini Wireless
                M(0x1862, "Aerox 5 Wireless Diablo", Mouse), M(0x1874, "Aerox 9 Wireless WOW", Mouse), M(0x1876, "Aerox 9 Wireless WOW", Mouse),
                M(0x1848, "Prime Mini Wireless", Mouse), M(0x184A, "Prime Mini Wireless", Mouse),
            },
            Read = (p, pid) =>
            {
                bool cable = pid is 0x183A or 0x187A or 0x1854 or 0x185E or 0x185A or 0x1842 or 0x1892 or 0x1862 or 0x1876 or 0x184A;
                byte cmd = cable ? (byte)0x92 : (byte)0xD2;
                byte[] r = null;
                for (int i = 0; i < 8 && r == null; i++)               // SteelSeries GG может перехватить ответ — повтор каждые 120 мс
                    r = p.Ask(new byte[] { 0x00, cmd }, x => x.Length > 3 && (Has(x, (1, cmd)) || Has(x, (1, 0x40), (2, 0xFF))), 120);
                if (r == null || r[1] == 0x40) return Reading.NoAnswer;
                if (pid is 0x1890 or 0x1892) return r[3] == 0xFF ? Reading.NoAnswer : Reading.Pct(r[3], r[2] is 1 or 2);
                int n = r[2] & 0x7F;
                if (n == 0) return Reading.NoAnswer;
                return Reading.Pct(n is >= 1 and <= 21 ? (n - 1) * 5 : null, (r[2] & 0x80) != 0, approx: true);
            },
        },

        // ───────── Corsair ─────────
        // Void / HS70 / HS80 (старые приёмники): FFC5/0001, MI_03. C9 64 → входной отчёт 64: [2] & 7F процент, [4] 0 выключена, 4–5 заряжается.
        new Protocol
        {
            Id = "corsair-void", Brand = "Corsair", Vid = 0x1B1C, Page = 0xFFC5, Usage = 0x0001, Mi = 3,
            Models = Ms(Headset, "", 0x1B1C, 0x1B27, 0x0A14, 0x0A16, 0x0A17, 0x0A1D, 0x0A1A, 0x1B2A, 0x1B23, 0x1B29, 0x0A55, 0x0A51, 0x0A52, 0x0A38, 0x0A4F, 0x0A2B, 0x0A75, 0x0A56),
            Read = (p, _) =>
            {
                var r = p.Ask(new byte[] { 0xC9, 0x64 }, x => Has(x, (0, 0x64)) && x.Length > 4, 1000);
                if (r == null || r[4] == 0) return Reading.NoAnswer;
                return Reading.Pct(r[2] & 0x7F, r[4] is 4 or 5);
            },
        },
        // Новые приёмники (Void V2, Virtuoso MAX, HS80 MAX и др.): FF42. Запрос свойства 02 <цель> 02 <свойство>; 0F — заряд 0…1000, 10 — 1 заряжается / 3 заряжена.
        new Protocol
        {
            // Любая модель с этой коллекцией (гарнитуры, мыши и клавиатуры на приёмниках Slipstream): запрос свойства — только чтение.
            Id = "corsair-bragi", Brand = "Corsair", Vid = 0x1B1C, Page = 0xFF42,
            Read = (p, _) => Bragi(p),
        },

        // ───────── Razer ─────────
        // Гарнитура BlackShark V2 HyperSpeed: FF14, MI_03, выходной отчёт 02 (64 байта). Команда 21 — заряд, 2A — зарядка; ответ [13].
        new Protocol
        {
            Id = "razer-blackshark", Brand = "Razer", Vid = 0x1532, Page = 0xFF14, Mi = 3,
            Models = Ms(Headset, "BlackShark V2 HyperSpeed", 0x0565),
            Read = (p, _) =>
            {
                byte[] Cmd(byte c, byte seq)
                {
                    var q = new byte[64];
                    q[0] = 0x02; q[2] = (byte)(0x60 | seq); q[6] = 0x04; q[9] = 0x80; q[10] = c;
                    byte x = 0; for (int i = 0; i < 62; i++) x ^= q[i];
                    q[62] = x;
                    return p.Ask(q, r => Has(r, (0, 0x02), (10, c)) && r.Length > 13 && (r[2] & 0x1F) == seq && r[12] >= 1, 1000);
                }
                var bat = Cmd(0x21, 1);
                if (bat == null) return Reading.NoAnswer;
                return Reading.Pct(bat[13], Cmd(0x2A, 2)?[13] == 1);
            },
        },
        // Razer Barracuda X Chroma: FF14/0001, отчёт 02 с XOR. Свойство 21 — процент, 2A — зарядка.
        new Protocol
        {
            Id = "razer-barracuda-chroma", Brand = "Razer", Vid = 0x1532, Page = 0xFF14, Usage = 0x0001, InLen = 64, OutLen = 64, MinMinutes = 5,
            Models = new[] { M(0x0574, "Barracuda X Chroma", Headset) },
            Read = (p, _) =>
            {
                byte? Get(byte prop) { var r = p.Ask(BarracudaRequest(prop), x => BarracudaFits(x, prop), 500); return r == null ? null : r[13]; }
                var lvl = Get(0x21) ?? Get(0x21);
                return lvl is null or > 100 ? Reading.NoAnswer : Reading.Pct(lvl, Get(0x2A) is byte c ? c == 1 : null);
            },
        },
        // Razer BlackShark V3 X: MI_00, feature 07 на 64 байта с XOR. Класс 07: 80 — процент, 84 — зарядка. Не чаще раза в 5 минут.
        new Protocol
        {
            Id = "razer-blackshark-v3x", Brand = "Razer", Vid = 0x1532, Page = 0, Mi = 0, FeatLen = 64, FeatureOnly = true, MinMinutes = 5,
            Models = Ms(Headset, "BlackShark V3 X", 0x057D, 0x057C),
            Read = (p, _) =>
            {
                byte? Get(byte cmd)
                {
                    for (byte t = 0x41; t < 0x44; t++)
                    {
                        byte txn = t;
                        var r = p.AskFeature(BlackSharkV3XRequest(txn, cmd), 0x07, x => Has(x, (0, 0x07), (2, txn), (7, 0x07), (8, cmd)) && x.Length > 10 && x[6] >= 2, 60, 60, 2);
                        if (r != null) return r[1] is 0x01 or 0x02 ? r[10] : null;
                    }
                    return null;
                }
                var lvl = Get(0x80);
                return lvl is null or > 100 ? Reading.NoAnswer : Reading.Pct(lvl, Get(0x84) is byte c ? c == 1 : null);
            },
        },
        // Мыши и клавиатуры: feature-отчёт 90 байт (91 с номером). Класс 07, команда 80 — заряд 0…255, 84 — зарядка.
        new Protocol
        {
            Id = "razer", Brand = "Razer", Vid = 0x1532, FeatureOnly = true, FeatLen = 91,
            Read = (p, pid) => Razer(p, pid),
        },

        // ───────── JBL Quantum 950 ─────────
        // Приёмник 0ECB:2127 (Q950 и Q950X), протокол «HIDV3» из JBL QuantumENGINE: запрос — feature-отчёт 88 в коллекцию FF12,
        // ответ — входной отчёт 86 той же коллекции. Только GET (команда 1): функция 35 — гарнитура на связи (бит 7), 0D — заряд
        // (биты 0–6 — проценты, бит 7 — заряжается). Выключенную гарнитуру приёмник помнит с последним зарядом — поэтому сначала связь.
        // Проверено 09.12.2026: 20 % и 100 % — как в QuantumENGINE; выключена — связь 00.
        new Protocol
        {
            Id = "jbl-q950", Brand = "JBL", Vid = 0x0ECB, Page = 0xFF12, InLen = 64, FeatLen = 64,
            Models = Ms(Headset, "Quantum 950", 0x2127), Tested = true,
            Read = (p, _) => JblQ950(p),
        },

        // ───────── Logitech G435 ─────────
        // Старый приёмник 0ACB: чтение — только через служебный режим приёмника (звук и микрофон пропадают на ~0,4 с). Поэтому вне игры —
        // только в тишине, в игре — лишь пока она загружается, и не чаще раза в 20 минут.
        new Protocol
        {
            Id = "logi-g435", Brand = "Logitech", Vid = 0x046D, Page = 0xFFC0, Usage = 0x0001, FeatLen = 64,
            Models = Ms(Headset, "G435", 0x0ACB), Tested = true,
            QuietMark = "G435", NotInGame = true, MinMinutes = 20,
            Read = (p, _) => G435Old(p),
        },
        // Новый приёмник 0ADF: FF00/0001, 65 байт без номера; кадры с CRC. Те же правила, что у старого.
        new Protocol
        {
            Id = "logi-g435-new", Brand = "Logitech", Vid = 0x046D, Page = 0xFF00, Usage = 0x0001, OutLen = 65,
            Models = Ms(Headset, "G435", 0x0ADF),
            QuietMark = "G435", NotInGame = true, MinMinutes = 20,
            Read = (p, _) => G435New(p),
        },

        // ───────── геймпады PlayStation: заряд в обычном входном отчёте, программа только слушает ─────────
        // DualShock 4: отчёт 01 (USB, приёмник) — [30], по Bluetooth отчёт 11 — [32]: младшие 4 бита — уровень 0…10 (11 — заряжен), бит 4 — подключён кабель.
        new Protocol
        {
            Id = "sony-ds4", Brand = "Sony", Vid = 0x054C, Page = 0x0001, Usage = 0x0005, Passive = true,
            Models = Ms(DeviceKind.Gamepad, "DualShock 4", 0x05C4, 0x09CC, 0x0BA0),
            Read = (p, _) =>
            {
                // По Bluetooth обычный отчёт 01 короткий (Windows дополняет его нулями) — заряда в нём нет; полный отчёт — 11.
                var r = p.Receive(x => p.Bluetooth ? x[0] is 0x01 or 0x11 : x[0] == 0x01, 600);
                if (r == null) return Reading.NoAnswer;
                if (p.Bluetooth && r[0] == 0x01) return Reading.None;
                return r.Length > (r[0] == 0x11 ? 32 : 30) ? Ds4Battery(r[0] == 0x11 ? r[32] : r[30]) : Reading.None;
            },
        },
        // DualSense: отчёт 01 (USB) — [53], по Bluetooth отчёт 31 — [54]: младшие 4 бита — уровень 0…10, старшие — 0 от батареи / 1 заряжается / 2 заряжен.
        new Protocol
        {
            Id = "sony-dualsense", Brand = "Sony", Vid = 0x054C, Page = 0x0001, Usage = 0x0005, Passive = true,
            Models = new[] { M(0x0CE6, "DualSense", DeviceKind.Gamepad), M(0x0DF2, "DualSense Edge", DeviceKind.Gamepad) },
            Read = (p, _) =>
            {
                // По Bluetooth обычный отчёт 01 короткий (Windows дополняет его нулями) — заряда в нём нет; полный отчёт — 31.
                var r = p.Receive(x => p.Bluetooth ? x[0] is 0x01 or 0x31 : x[0] == 0x01, 600);
                if (r == null) return Reading.NoAnswer;
                if (p.Bluetooth && r[0] == 0x01) return Reading.None;
                return r.Length > (r[0] == 0x31 ? 54 : 53) ? DualSenseBattery(r[0] == 0x31 ? r[54] : r[53]) : Reading.None;
            },
        },

        // ───────── другие мыши ─────────
        // Glorious: feature-отчёт 0 (65 байт). [3]=02 [4]=02 [6]=83 → [1] A1 на связи / A4 спит / A0 просыпается, [7] зарядка, [8] процент.
        new Protocol
        {
            Id = "glorious", Brand = "Glorious", Vid = 0x258A, Page = 0, FeatLen = 65,
            Models = new[]
            {
                M(0x2022, "Model O Wireless", Mouse), M(0x2011, "Model O Wireless", Mouse), M(0x2023, "Model D Wireless", Mouse), M(0x2012, "Model D Wireless", Mouse),
                M(0x2024, "Model O- Wireless", Mouse), M(0x2013, "Model O- Wireless", Mouse), M(0x2025, "Model D- Wireless", Mouse), M(0x2014, "Model D- Wireless", Mouse),
                M(0x2033, "Model O 2 Wireless", Mouse), M(0x2034, "Model D 2 PRO", Mouse), M(0x2036, "Model D 2 PRO", Mouse),
            },
            Read = (p, _) => Sinowealth(p, false),
        },
        // Endgame Gear (приёмник 4K): FF01/0002, feature A1. A1 B4 00 → [1] 01 готово / 03 занято / 08, 11 спит; [16] процент.
        new Protocol
        {
            Id = "endgame", Brand = "Endgame Gear", Vid = 0x3367, Page = 0xFF01, Usage = 0x0002,
            Models = Ms(Mouse, "", 0x1970),
            Read = (p, _) =>
            {
                var r = p.AskFeature(new byte[] { 0xA1, 0xB4, 0x00 }, 0xA1, x => x.Length > 16 && x[1] != 0x03, 150, 50, 8);
                if (r == null || r[1] is 0x08 or 0x11) return Reading.NoAnswer;
                return r[1] == 0x01 ? Reading.Pct(r[16]) : Reading.NoAnswer;
            },
        },
        // ASUS ROG: MI_00, без номера. 00 12 07 → [1..2] = 12 07, [5] уровень, [10] зарядка; FF AA — мышь спит. У части моделей уровень 0…4.
        new Protocol
        {
            Id = "asus-rog", Brand = "ASUS ROG", Vid = 0x0B05, Page = 0, Mi = 0,
            Models = new[]
            {
                M(0x18E5, "Chakram", Mouse), M(0x18E3, "Chakram", Mouse), M(0x18A0, "Gladius II Wireless", Mouse), M(0x1960, "Keris Wireless", Mouse), M(0x195E, "Keris Wireless", Mouse),
                M(0x197F, "Gladius III Wireless", Mouse), M(0x197D, "Gladius III Wireless", Mouse), M(0x1A68, "Keris Wireless AimPoint", Mouse), M(0x1A66, "Keris Wireless AimPoint", Mouse),
                M(0x1A94, "Harpe Ace", Mouse), M(0x1A92, "Harpe Ace", Mouse),
            },
            Read = (p, pid) =>
            {
                var r = p.Ask(new byte[] { 0x00, 0x12, 0x07 }, x => x.Length > 10 && (Has(x, (1, 0x12), (2, 0x07)) || Has(x, (1, 0xFF), (2, 0xAA))));
                if (r == null || r[1] == 0xFF) return Reading.NoAnswer;
                bool quarters = pid is 0x18E5 or 0x18E3 or 0x18A0 or 0x1960 or 0x195E;
                return Reading.Pct(quarters ? r[5] * 25 : r[5], r[10] != 0, approx: quarters);
            },
        },
        // Zowie EC-CW: 65 байт без номера. 00 A5 03 → [1..2] напряжение, [3] процент.
        new Protocol
        {
            Id = "zowie", Brand = "Zowie", Vid = 0x04A5, Page = 0, OutLen = 65,
            Models = Ms(Mouse, "EC-CW", 0x8006, 0x8005),
            Read = (p, _) =>
            {
                var r = p.Ask(new byte[] { 0x00, 0xA5, 0x03 }, x => x.Length > 3 && x[3] <= 100 && Le16(x, 1) is >= 3000 and <= 4500);
                return r == null ? Reading.NoAnswer : Reading.Pct(r[3]);
            },
        },
        // Zowie серии DW и U2: запрос 08 B4 15 в FF03, ответ 09 — в соседней FF04. [1..2] — сотые вольта (0 — мышь не на связи), зарядку не сообщает.
        new Protocol
        {
            Id = "zowie-dw", Brand = "Zowie", Vid = 0x04A5, Page = 0xFF03, OutLen = 16, ReplyPage = 0xFF04,
            Models = new[] { M(0x800A, "DW", Mouse), M(0x8008, "U2", Mouse) },
            Read = (p, _) => ZowieDw(p.AskSide(new byte[] { 0x08, 0xB4, 0x15 }, x => x.Length > 4 && x[0] == 0x09, 1500, output: true)),
        },
        // Pulsar X2 V3 и родственные: FFFF/0001, MI_03, feature-отчёт 0 (65 байт). 00 00 08 81 01 + сумма [1..62] в [63..64]; ответ [1] = 01, [2..4] = 08 81 01, [7] процент.
        new Protocol
        {
            Id = "pulsar", Brand = "Pulsar", Vid = 0x3710, Page = 0xFFFF, Usage = 0x0001, Mi = 3,
            Models = new[] { M(0x3402, "", Mouse), M(0x3406, "", Mouse), M(0x5402, "", Mouse), M(0x5403, "", Mouse), M(0x5404, "Feinmann", Mouse), M(0x3408, "X2A eS Mini", Mouse) },
            Read = (p, _) =>
            {
                var q = new byte[65]; q[2] = 0x08; q[3] = 0x81; q[4] = 0x01;
                int sum = 0; for (int i = 1; i <= 62; i++) sum += q[i];
                q[63] = (byte)(sum & 0xFF); q[64] = (byte)(sum >> 8);
                var r = p.AskFeature(q, 0x00, x => x.Length > 7 && Has(x, (1, 0x01), (2, 0x08), (3, 0x81), (4, 0x01)), 50, 50, 20);
                return r == null || r[7] == 0xFF ? Reading.NoAnswer : Reading.Pct(r[7]);
            },
        },

        // ───────── Добавлено по HeadsetControl (GPL-3.0, github.com/Sapd/HeadsetControl, 163c6ed) ─────────
        // Только запросы чтения; модели, которым нужны переключение режима или «рукопожатие», не взяты.

        // Arctis GameBuds: та же коллекция, что у Nova (FFC0/0001, MI_03). 00 B0 → [4]/[5] состояние левого/правого (03 — вне кейса), [6]/[7] процент.
        new Protocol
        {
            Id = "ss-gamebuds", Brand = "SteelSeries", Vid = 0x1038, Page = 0xFFC0, Usage = 0x0001, Mi = 3,
            Models = new[] { M(0x230A, "Arctis GameBuds", Headset) },
            Read = (p, _) => GameBuds(p.Ask(new byte[] { 0x00, 0xB0 }, x => Has(x, (1, 0xB0)) && x.Length > 7, 1000)),
        },
        // MCHOSE X9 / V9 Pro и FIFINE HT6 (один протокол): FF90/0001, отчёт 55. 55 65 01 00 → [2] процент.
        new Protocol
        {
            Id = "mchose-x9", Brand = "MCHOSE", Vid = 0x3837, Page = 0xFF90, Usage = 0x0001,
            Models = new[] { M(0x6045, "X9", Headset), M(0x600A, "V9 Turbo+", Headset) },
            Read = (p, _) => Mchose(p.Ask(new byte[] { 0x55, 0x65, 0x01, 0x00 }, x => Has(x, (0, 0x55), (1, 0x65), (3, 0x02)) && x.Length > 3)),
        },
        new Protocol
        {
            Id = "mchose-v9", Brand = "MCHOSE", Vid = 0x291D, Page = 0xFF90, Usage = 0x0001,
            Models = new[] { M(0x385D, "V9 Pro", Headset) },
            Read = (p, _) => Mchose(p.Ask(new byte[] { 0x55, 0x65, 0x01, 0x00 }, x => Has(x, (0, 0x55), (1, 0x65), (3, 0x02)) && x.Length > 3)),
        },
        new Protocol
        {
            Id = "fifine-ht6", Brand = "FIFINE", Vid = 0x3142, Page = 0xFF90, Usage = 0x0001,
            Models = new[] { M(0x00C3, "HT6", Headset) },
            Read = (p, _) => Fifine(p.Ask(new byte[] { 0x55, 0x65, 0x01, 0x00 }, x => Has(x, (0, 0x55)) && x.Length > 3 && x[1] is 0x65 or 0x0A)),
        },
        // 1.6.1, бот 07–09.12: гарнитуры VXE V1 (10D6:0016, приёмник, фирменная программа заряд показывает) и IO Graphite 2 Pro Wireless
        // (4C4A:4155) — тот же набор коллекций, что у MCHOSE V9 Pro и FIFINE HT6 (000B/0001, FF90/0001 64/64, FF82/0001 64/64): один чип.
        // На устройствах не проверено — тот же запрос, ответ разбирается как у FIFINE (0A — выключена, 1A — нет связи). Название — от самого
        // устройства: номер 4C4A:4155 встречается и у гарнитуры с названием «G435 Wireless».
        new Protocol
        {
            Id = "ff90-vxe", Brand = "VXE", NameHasBrand = true, Vid = 0x10D6, Page = 0xFF90, Usage = 0x0001,
            Models = new[] { M(0x0016, "", Headset) },
            Read = (p, _) => Fifine(p.Ask(new byte[] { 0x55, 0x65, 0x01, 0x00 }, x => Has(x, (0, 0x55)) && x.Length > 3 && x[1] is 0x65 or 0x0A)),
        },
        new Protocol
        {
            Id = "ff90-4c4a", Brand = "IO", NameHasBrand = true, Vid = 0x4C4A, Page = 0xFF90, Usage = 0x0001,
            Models = new[] { M(0x4155, "", Headset) },
            Read = (p, _) => Fifine(p.Ask(new byte[] { 0x55, 0x65, 0x01, 0x00 }, x => Has(x, (0, 0x55)) && x.Length > 3 && x[1] is 0x65 or 0x0A)),
        },
        // Sony INZONE H5 / H9 II: отчёт 02. Запрос «заряд» с номером транзакции и суммой байт [6..12]; ответ [13] зарядка, [14] процент (FF — выключены).
        new Protocol
        {
            Id = "sony-inzone-h5", Brand = "Sony", Vid = 0x054C, Page = 0xFF04, Usage = 0x0002,
            Models = new[] { M(0x0EBF, "INZONE H5", Headset) },
            Read = (p, _) => Inzone(p),
        },
        new Protocol
        {
            Id = "sony-inzone-h9", Brand = "Sony", Vid = 0x054C, Page = 0xFF04, Usage = 0x0001, Mi = 5,
            Models = new[] { M(0x0FA8, "INZONE H9 II", Headset) },
            Read = (p, _) => Inzone(p),
        },
        // ASTRO A50 (5-е поколение): FF32/0074, MI_08, отчёт 02. 02 0C 03 00 06 0C → [6] процент, [8] ≠ 0 — на базе (заряжается).
        new Protocol
        {
            Id = "astro-a50", Brand = "Logitech", Vid = 0x046D, Page = 0xFF32, Usage = 0x0074, Mi = 8,
            Models = new[] { M(0x0B1C, "ASTRO A50", Headset), M(0x0B0B, "ASTRO A50 X", Headset) },
            Read = (p, _) => AstroA50(p.Ask(new byte[] { 0x02, 0x0C, 0x03, 0x00, 0x06, 0x0C }, x => Has(x, (0, 0x02), (1, 0x0C), (4, 0x06)) && x.Length > 8 && x[2] > 3, 1000)),
        },
        // Lenovo Wireless VoIP: FF07/0222, MI_03. Feature 24 01 → входной отчёт 27 01 <ошибка>, [7] процент.
        new Protocol
        {
            Id = "lenovo-voip", Brand = "Lenovo", Vid = 0x17EF, Page = 0xFF07, Usage = 0x0222, Mi = 3,
            Models = new[] { M(0xA07D, "Wireless VoIP Headset", Headset) },
            Read = (p, _) =>
            {
                p.Flush();
                if (!p.SetFeature(new byte[] { 0x24, 0x01 })) return Reading.NoAnswer;
                var r = p.Receive(x => Has(x, (0, 0x27), (1, 0x01)) && x.Length > 7, 1000);
                return r == null || r[2] != 0 ? Reading.NoAnswer : Reading.Pct(r[7]);
            },
        },
        // Jabra (протокол GNP): отчёт 05, MI_03. 05 <адрес> 00 <номер> 46 12 02 → [7] бит 0 зарядка, [8] процент; [5] = FE — отказ (F3 — гарнитура не на связи).
        // Взяты только модели, проверенные авторами HeadsetControl: Link 390 и Evolve3 75.
        new Protocol
        {
            Id = "jabra", Brand = "Jabra", Vid = 0x0B0E, Page = 0xFF00, Usage = 0x0005, Mi = 3,
            Models = new[] { M(0x2E50, "Link 390", Headset), M(0x2E51, "Link 390", Headset), M(0x2E56, "Link 390", Headset), M(0x2E57, "Link 390", Headset), M(0x2548, "Evolve3 75", Headset) },
            Read = (p, pid) =>
            {
                byte addr = pid == 0x2548 ? (byte)0x08 : (byte)0x04, seq = (byte)Environment.TickCount;
                return Jabra(p.Ask(new byte[] { 0x05, addr, 0x00, seq, 0x46, 0x12, 0x02 }, x => Has(x, (0, 0x05), (3, seq)) && x.Length > 8 && x[4] >> 6 == 3, 1000));
            },
        },

        // ───────── Мыши на чипах Compx (ATK/VXE, Pulsar, Kysona, Lamzu, Scyrox, Redragon, VGN) ─────────
        // Linux hid-pulsar.c (GPL-2.0-or-later), python-pulsar-mouse-tool (MIT), HaloBattery (MIT). FF02/0002, выходной отчёт 08 на 17 байт
        // с суммой: 08 03 — мышь на связи ([6] = 1), 08 04 — [6] процент, [7] 1 — на проводе/заряжается. Взяты модели, проверенные на устройствах.
        new Protocol
        {
            Id = "compx", Brand = "Compx", NameHasBrand = true, Vid = 0x3554, Page = 0xFF02, Usage = 0x0002, Mi = 1, OutLen = 17,
            Models = new[]
            {
                M(0xF507, "Pulsar X2 V2", Mouse), M(0xF508, "Pulsar X2 V2", Mouse), M(0xF509, "Pulsar X2 V2", Mouse),
                M(0xF57C, "Kysona M600", Mouse), M(0xF57D, "Kysona M600", Mouse),
                M(0xF58F, "VXE R1 SE+", Mouse), M(0xF58A, "VXE Dragonfly R1 Pro", Mouse), M(0xF58C, "VXE Dragonfly R1 Pro", Mouse),
                M(0xF505, "VGN Dragonfly", Mouse), M(0xF5D5, "Redragon M991", Mouse), M(0xF55E, "Redragon M991", Mouse),
                M(0xF50F, "Lamzu Atlantis", Mouse), M(0xF510, "Lamzu 4K", Mouse), M(0xF50D, "Lamzu 1K", Mouse),
                // BatteryHub (ferloom, GPL-3.0), HaloBattery и MouseDock (MIT): те же коллекции и тот же запрос.
                M(0xF5F7, "Scyrox V6 / V8", Mouse), M(0xF5F6, "Scyrox V6 / V8", Mouse), M(0xF575, "GravaStar Mercury X", Mouse), M(0xFB08, "IO Aurora", Mouse),
                M(0xFB5A, "Red Square Kiro", Mouse), M(0xFB49, "VGN Dragonfly F2 Ultra+", Mouse), M(0xF5C4, "Ardor Gaming Phantom Pro", Mouse),
                M(0xF52D, "Ardor Gaming Phantom Pro V2", Mouse), M(0xF527, "Zaopin", Mouse), M(0xF515, "Scyrox V8S", Mouse), M(0xF517, "Scyrox V8S", Mouse),
            },
            Read = (p, _) => Compx(p),
        },
        // Приёмник мыши Lunacy (отчёт из бота 23.11.2026, Глеб): то же семейство Compx, на устройстве не проверено — тот же запрос чтения.
        // Номер интерфейса не задан: в присланных кодах мышь на MI_02, где у этого приёмника служебная коллекция FF02 — неизвестно.
        new Protocol
        {
            Id = "compx-lunacy", Brand = "Lunacy", NameHasBrand = true, Vid = 0x3554, Page = 0xFF02, Usage = 0x0002, OutLen = 17,
            Models = new[] { M(0xF53C, "Lunacy", Mouse) },
            Read = (p, _) => Compx(p),
        },
        new Protocol
        {
            Id = "compx-pulsar", Brand = "Pulsar", Vid = 0x3710, Page = 0xFF02, Usage = 0x0002, Mi = 1, OutLen = 17,
            Models = new[] { M(0x5406, "X2 CrazyLight Mini", Mouse), M(0x3414, "X2 CrazyLight Mini", Mouse), M(0x3415, "XS-1", Mouse) },
            Read = (p, _) => Compx(p),
        },
        new Protocol
        {
            Id = "compx-atk", Brand = "ATK", Vid = 0x373B, Page = 0xFF02, Usage = 0x0002, OutLen = 17,
            Models = new[] { M(0x1085, "VXE R1 SE+", Mouse), M(0x101A, "X1 Pro", Mouse), M(0x101B, "8K", Mouse), M(0x11D9, "8K", Mouse), M(0x11FE, "8K", Mouse), M(0x10C9, "NK", Mouse) },
            Read = (p, _) => Compx(p),
        },
        // VGN Mouse 2.4G Receiver 3554:F503 (бот 02.12, Dagen): коллекция FF02/0002 17/17 — как у семейства Compx, фирменная программа заряд
        // показывает. На устройстве не проверено. Номер интерфейса не задан: в присланных кодах его нет.
        new Protocol
        {
            Id = "compx-vgn", Brand = "VGN", Vid = 0x3554, Page = 0xFF02, Usage = 0x0002, OutLen = 17,
            Models = new[] { M(0xF503, "", Mouse) },
            Read = (p, _) => Compx(p),
        },

        // ───────── Тот же обмен, что у Glorious (Sinowealth): Lamzu Maya X, WLmouse ─────────
        new Protocol
        {
            Id = "lamzu", Brand = "Lamzu", Vid = 0x373E, Page = 0, FeatLen = 65, Mi = 2,
            Models = new[] { M(0x001E, "Maya X", Mouse), M(0x001C, "Maya X", Mouse) },
            Read = (p, _) => Sinowealth(p, false),
        },
        new Protocol
        {
            Id = "wlmouse", Brand = "WLmouse", Vid = 0x36A7, Page = 0, FeatLen = 65,
            // HUAN 8K (A863, бот 02.12, Sanya): коллекция FFFF/0000 с feature-отчётом 65 байт — как у остальных; на устройстве не проверено.
            Models = new[] { M(0xA880, "Beast X Max", Mouse), M(0xA887, "Beast X", Mouse), M(0xA868, "Beast X Mini Pro", Mouse), M(0xA863, "HUAN", Mouse) },
            Read = (p, _) => Sinowealth(p, true),
        },

        // Darmoshark M3 и M3S через приёмник Telink (darmoshark-m3-configurator, PROTOCOL.md, MIT — проверено автором на M3; номера M3S —
        // из BatteryHub). Интерфейс 1, страница 8C. Только две команды чтения в отчёте 51: 03 — какая мышь связана с приёмником и на
        // связи ли она, 06 — сведения о мыши, в них заряд. На этой же коллекции есть обновление прошивки (отчёты B1/B2) — их программа не трогает.
        // Буфер приёмника хранит прошлый ответ, поэтому сначала спрашивается связь: старый ответ о заряде за новый не примется.
        new Protocol
        {
            Id = "darmoshark", Brand = "Darmoshark", Vid = 0x248A, Page = 0x008C, Usage = 0x0001, Mi = 1, NamedPage = true,
            Models = new[] { M(0xFF30, "M3", Mouse), M(0xFF31, "M3S", Mouse) },
            Read = (p, pid) =>
            {
                int mouse = pid == 0xFF31 ? 0xFF18 : 0xFF12;
                p.Flush();
                var bond = p.AskFeature(new byte[] { 0x51, 0x03 }, 0x51, x => Has(x, (0, 0x51), (1, 0x03)), 20, 20, 20);
                if (!DarmosharkLinked(bond, mouse)) return Reading.NoAnswer;
                return DarmosharkParse(p.AskFeature(new byte[] { 0x51, 0x06 }, 0x51, x => Has(x, (0, 0x51), (1, 0x06)), 20, 20, 25), mouse);
            },
        },
        // «2.4G Mouse» 248A:FF43 (бот 06.12, Артур; возможно, ARDOR GAMING Fury Plus): та же коллекция 008C/0001 приёмника Telink.
        // Номер самой мыши не известен — берётся из ответа о связи (51 03: производитель 248A, номер мыши, мышь на связи), и ответ
        // о заряде (51 06) принимается только с этим номером. Те же две команды чтения; на устройстве не проверено.
        new Protocol
        {
            Id = "darmoshark-ff43", Brand = "Darmoshark", Vid = 0x248A, Page = 0x008C, Usage = 0x0001, NamedPage = true, NameHasBrand = true,
            Models = new[] { M(0xFF43, "", Mouse) },
            Read = (p, _) =>
            {
                p.Flush();
                int mouse = DarmosharkBondMouse(p.AskFeature(new byte[] { 0x51, 0x03 }, 0x51, x => Has(x, (0, 0x51), (1, 0x03)), 20, 20, 20));
                if (mouse < 0) return Reading.NoAnswer;
                return DarmosharkParse(p.AskFeature(new byte[] { 0x51, 0x06 }, 0x51, x => Has(x, (0, 0x51), (1, 0x06)), 20, 20, 25), mouse);
            },
        },
        // VAXEE (ryanlewis/mousebatt, MIT): FF05, feature-отчёт 0E. 0E A5 0B 01 01 → [5] × 5 = процент; 0E A5 10 01 01 → [5] ≠ 0 — заряжается.
        new Protocol
        {
            Id = "vaxee", Brand = "VAXEE", Vid = 0x3057, Page = 0xFF05,
            Models = Ms(Mouse, "", 0x1001, 0x1002, 0x2001, 0x2002),
            Read = (p, _) =>
            {
                byte[] Get(byte cmd) => p.AskFeature(new byte[] { 0x0E, 0xA5, cmd, 0x01, 0x01 }, 0x0E, x => Has(x, (0, 0x0E), (2, cmd)) && x.Length > 5, 100, 300, 2);
                var r = Get(0x0B);
                if (r == null || r[5] > 20) return Reading.NoAnswer;
                var c = Get(0x10);
                return Reading.Pct(r[5] * 5, c == null ? null : c[5] != 0, approx: true);
            },
        },
        // ═════════ Добавлено 25.11.2026 по BatteryHub (ferloom/Wireless-Device-Battery-Monitor, GPL-3.0) и названным там источникам.
        // Только чтение. На устройствах этой программой НЕ проверено (Tested не стоит) — рядом с зарядом так и написано.
        // Не взяты: режим «remote» (BlackShark V2 Pro, Barracuda X 2022), чтение памяти (ATK Mercury), запись времени (RAWM), сеанс настройки
        // (мыши AULA), коллекции мыши и кнопок звука (Niceboy, AJ159, EK75), COM-порт, Centurion.

        // HyperX Cloud III S и Cloud Stinger 3: 01C0/0001, отчёт 0C. 0C 02 03 01 00 06 → [6] процент (больше 100 — гарнитура выключена).
        new Protocol
        {
            Id = "hyperx-cloud3s", Brand = "HyperX", Vid = 0x03F0, Page = 0x01C0, Usage = 0x0001, NamedPage = true,
            Models = new[] { M(0x06BE, "Cloud III S Wireless", Headset), M(0x02CC, "Cloud III S Wireless", Headset), M(0x03C6, "Cloud Stinger 3 Wireless", Headset) },
            Read = (p, _) => Cloud3S(p.Ask(new byte[] { 0x0C, 0x02, 0x03, 0x01, 0x00, 0x06 }, x => Has(x, (0, 0x0C), (1, 0x02), (2, 0x03), (3, 0x01), (4, 0x00), (5, 0x06)) && x.Length > 6, 1500)),
        },
        // MCHOSE V9 Pro 2: FF07/0222, отчёт 55, кадр AA 01 с длиной и суммой.
        new Protocol
        {
            Id = "mchose-v9pro2", Brand = "MCHOSE", Vid = 0x3837, Page = 0xFF07, Usage = 0x0222,
            Models = new[] { M(0x6011, "V9 Pro 2", Headset) },
            Read = (p, _) => MchoseV9Pro2(p.Ask(new byte[] { 0x55, 0xAA, 0x01, 0x00, 0x01, 0x00, 0x01, 0x0B, 0x00 }, MchoseV9Pro2Fits, 1000)),
        },
        // Мыши MCHOSE K7, L7, M7, A7: FF01/0001, feature 12 (у части приёмников 11), байты инвертированы. F9 = состояние.
        new Protocol
        {
            Id = "mchose-mouse", Brand = "MCHOSE", Vid = 0x5253, Page = 0xFF01, Usage = 0x0001,
            Models = null, Read = (p, _) => MchoseMouse(p, 0x5253),
        },
        new Protocol
        {
            Id = "mchose-mouse-rt", Brand = "MCHOSE", Vid = 0x3837, Page = 0xFF01, Usage = 0x0001,
            Models = Ms(Mouse, "", 0x100C, 0x100B, 0x100A, 0x1001, 0x1012),
            Read = (p, _) => MchoseMouse(p, 0x41E4, 0x3837),
        },
        // Новые мыши MCHOSE: FF01/0001, отчёт 4D на 64 байта, чтение сведений 0x0900.
        new Protocol
        {
            Id = "mchose-mouse-new", Brand = "MCHOSE", Vid = 0x3837, Page = 0xFF01, Usage = 0x0001, InLen = 64, OutLen = 64,
            Models = Ms(Mouse, "", 0x1014, 0x1018, 0x1016, 0x102C, 0x102D, 0x4028),
            Read = (p, _) => MchoseInfo(p.Ask(MchoseInfoRequest(), x => x.Length >= 10 && x[0] == 0x4D && x[4] == 0x00 && x[5] == 0x09 && x[3] != 0, 900)),
        },
        // MCHOSE G3 V2 и мыши AJAZZ AJ139, VGN Dragonfly 3 Pro: FF01/0010, 55 30 A5 → AA 30, [8] процент, [9] питание.
        new Protocol
        {
            Id = "mchose-g3", Brand = "MCHOSE", Vid = 0x3837, Page = 0xFF01, Usage = 0x0010, OutLen = 65,
            Models = new[] { M(0x4245, "G3 V2", Mouse), M(0x418C, "G3 V2", Mouse) },
            Read = (p, _) => Frame55(p.Ask(new byte[] { 0x00, 0x55, 0x30, 0xA5, 0x0B, 0x2E, 0x01, 0x01, 0x01 }, Frame55Fits, 1000)),
        },
        new Protocol
        {
            Id = "ajazz-139", Brand = "AJAZZ", Vid = 0xA8A5, Page = 0xFF01, Usage = 0x0010,
            Models = new[] { M(0x2255, "AJ139", Mouse) }, Read = (p, _) => Aj139(p),
        },
        new Protocol
        {
            Id = "vgn-df3", Brand = "VGN", Vid = 0x391D, Page = 0xFF01, Usage = 0x0010,
            Models = new[] { M(0x1A03, "Dragonfly 3 Pro", Mouse) }, Read = (p, _) => Aj139(p),
        },
        // ATK / VXE на «NK NANO dongle»: FF05/0001, отчёт 08 с суммой, 07 — процент, 0F — зарядка.
        new Protocol
        {
            Id = "atk-nano", Brand = "ATK", Vid = 0x373B, Page = 0xFF05, Usage = 0x0001,
            Models = new[] { M(0x1216, "VXE R1 NK / A9 PLUS", Mouse) },
            Read = (p, _) =>
            {
                var r = p.Ask(AtkNanoRequest(0x07), x => Has(x, (0, 0x08), (1, 0x72), (5, 0x07)) && x.Length > 7, 700);
                if (r == null || r[2] == 0xFF || r[7] is 0 or > 100) return Reading.NoAnswer;
                var c = p.Ask(AtkNanoRequest(0x0F), x => Has(x, (0, 0x08), (1, 0x72), (5, 0x0F)) && x.Length > 7, 500);
                return Reading.Pct(r[7], c == null || c[2] == 0xFF ? null : c[7] == 1);
            },
        },
        // Attack Shark, Delux, Inphic: приёмник сам шлёт 03 мм 40 сост процент раз в 2 с — программа только слушает (000A/0000).
        new Protocol
        {
            Id = "attackshark", Brand = "Attack Shark", Vid = 0x1D57, Page = 0x000A, Usage = 0x0000, Passive = true,
            Models = new[] { M(0xFA60, "", Mouse) }, NameHasBrand = true, Read = AttackShark,
        },
        new Protocol
        {
            Id = "delux", Brand = "Delux", Vid = 0x1D57, Page = 0x000A, Usage = 0x0000, Passive = true, NameHasBrand = true,
            Models = new[] { M(0xFA65, "Delux M900 Pro / Inphic IN10", Mouse) }, Read = AttackShark,
        },
        // Redragon на приёмнике Sinowealth: FF00/0001, feature 05 на 8 байт. 80 — мышь на связи, 90 — процент.
        new Protocol
        {
            Id = "redragon-sw", Brand = "Redragon", Vid = 0x258A, Page = 0xFF00, Usage = 0x0001, Mi = 1, FeatLen = 8,
            Models = new[] { M(0x002F, "M602 / M690 Pro / M811 / M910", Mouse) },
            Read = (p, _) =>
            {
                var link = p.AskFeature(new byte[] { 0x05, 0x80 }, 0x05, x => Has(x, (0, 0x05), (1, 0x80)) && x.Length > 3, 100, 50, 3);
                if (link == null || link[2] != 1) return Reading.NoAnswer;
                return RedragonSw(p.AskFeature(new byte[] { 0x05, 0x90 }, 0x05, x => Has(x, (0, 0x05), (1, 0x90)) && x.Length > 3, 100, 50, 3));
            },
        },
        // Redragon M913, M915 (Areson), DAREU EM901X, Fantech Helios Go XD5: запрос feature 08 04 в FF02/0002, ответ 09 04 — в соседней FF01/0000.
        new Protocol
        {
            Id = "areson", Brand = "Redragon", Vid = 0x25A7, Page = 0xFF02, Usage = 0x0002, Mi = 1, FeatLen = 17, ReplyPage = 0xFF01, ReplyUsage = 0x0000,
            Models = new[] { M(0xFA07, "M913 / M915", Mouse), M(0xFA08, "M913 / M915", Mouse) },
            Read = (p, _) => Areson(p.AskSide(CompxFrame(0x04), x => x.Length >= 17 && Has(x, (0, 0x09), (1, 0x04), (2, 0x00)) && x.Take(17).Sum(b => b) % 256 == 0x55, 1800)),
        },
        new Protocol
        {
            Id = "dareu-em901x", Brand = "DAREU", Vid = 0x260D, Page = 0xFF02, Usage = 0x0002, Mi = 1, FeatLen = 17, ReplyPage = 0xFF01, ReplyUsage = 0x0000,
            Models = new[] { M(0x1074, "EM901X", Mouse), M(0x1090, "EM901X", Mouse) },
            Read = (p, _) => PercentAt(p.AskSide(CompxFrame(0x04), x => x.Length == 17 && Has(x, (0, 0x09), (1, 0x04), (2, 0x00)), 1000), 6, 7),
        },
        new Protocol
        {
            Id = "fantech-xd5", Brand = "Fantech", Vid = 0x25A7, Page = 0xFF02, Usage = 0x0002, Mi = 1, FeatLen = 17, ReplyPage = 0xFF01, ReplyUsage = 0x0000,
            Models = new[] { M(0xFA7C, "Helios Go XD5", Mouse), M(0xFA7B, "Helios Go XD5", Mouse) },
            Read = (p, _) => PercentAt(p.AskSide(CompxFrame(0x04), x => x.Length == 17 && x[0] is 0x08 or 0x09 && x[1] == 0x04 && x[6] >= 1 && x[7] <= 1, 1000), 6, 7),
        },
        // Fantech Raigor: FFB5/0001, отчёт B5 на 8 байт; в потоке страницы состояния кусок 94 — процент, 67 — сообщение мыши.
        new Protocol
        {
            Id = "raigor", Brand = "Fantech", Vid = 0x1EA7, Page = 0xFFB5, Usage = 0x0001, InLen = 8, OutLen = 8,
            Models = new[] { M(0x0066, "Raigor", Mouse), M(0x0064, "Raigor", Mouse) },
            Read = (p, _) => Raigor(p.Ask(new byte[] { 0xB5, 0x05 }, x => Raigor(x).Percent != null, 1200)),
        },
        // Клавиатуры AULA, MCHOSE, Redragon на приёмнике «BY»: FF02 или FF04 / 0002, 20 байт, 13 4A с суммой → [5] процент, [6] старшие биты 1 — провод.
        new Protocol
        {
            Id = "aula-kb", Brand = "AULA", Vid = 0x3554, Page = 0, Usage = 0x0002, InLen = 20, OutLen = 20, MinMinutes = 10,
            Models = new[] { M(0xFA09, "", Keyboard), M(0xFB40, "", Keyboard) }, NameHasBrand = true, Read = (p, _) => AulaKeyboard(p),
        },
        new Protocol
        {
            Id = "mchose-kb", Brand = "MCHOSE", Vid = 0x41E4, Page = 0, Usage = 0x0002, InLen = 20, OutLen = 20, MinMinutes = 10,
            Models = new[] { M(0x2001, "", Keyboard) }, NameHasBrand = true, Read = (p, _) => AulaKeyboard(p),
        },
        // «Gaming KB» 258A:0150 (бот 08.12, Pavel): коллекция FF02/0002 20/20 — как у приёмника «BY» выше. На устройстве не проверено;
        // название — от самой клавиатуры (номер 258A — микросхема Sinowealth, её ставят многие марки).
        new Protocol
        {
            Id = "aula-kb-258a", Brand = "AULA", Vid = 0x258A, Page = 0, Usage = 0x0002, InLen = 20, OutLen = 20, MinMinutes = 10,
            Models = new[] { M(0x0150, "", Keyboard) }, NameHasBrand = true, Read = (p, _) => AulaKeyboard(p),
        },
        // Клавиатуры MCHOSE на общем приёмнике «MCHOSE … 2.4G»: FF31/0074, 55 05 → AA 05 с суммой, [8 + 32] — процент и старший бит зарядки.
        new Protocol
        {
            Id = "mchose-glw", Brand = "MCHOSE", Vid = 0x3837, Page = 0xFF31, Usage = 0x0074, InLen = 65, OutLen = 65, MinMinutes = 10, NameHasBrand = true,
            Models = new[] { M(0x3033, "", Keyboard) },
            Read = (p, _) => MchoseGlw(p.Ask(new byte[] { 0x00, 0x55, 0x05, 0x00, 0x38, 0x38 }, x => MchoseGlw(x).Percent != null, 700)),
        },
        // Клавиатуры VGN, VXE, ATK (Evision): FF1C/0092, отчёт 04 с номером запроса. Номер делят разные клавиатуры — только эти названия.
        new Protocol
        {
            Id = "evision", Brand = "VGN", Vid = 0x320F, Page = 0xFF1C, Usage = 0x0092, MinMinutes = 10,
            Models = new[] { M(0x5088, "", Keyboard), M(0x5055, "", Keyboard) }, NameHasBrand = true, ProductOk = n => EvisionKind(n) != null && EvisionKind(n) == true,
            Read = (p, _) => Evision(p, true),
        },
        new Protocol
        {
            Id = "evision-atk", Brand = "ATK", Vid = 0x320F, Page = 0xFF1C, Usage = 0x0092, MinMinutes = 10,
            Models = new[] { M(0x5088, "", Keyboard), M(0x5055, "", Keyboard) }, NameHasBrand = true, ProductOk = n => EvisionKind(n) == false,
            Read = (p, _) => Evision(p, false),
        },
        // Gembird KB-G680 (бот 05.12): тот же номер 320F:5088 и та же коллекция FF1C/0092, фирменная программа заряд показывает.
        // Только при названии Gembird / KB-G680; запрос — как у безымянной «Wireless Gaming Keyboard». На устройстве не проверено.
        new Protocol
        {
            Id = "evision-gembird", Brand = "Gembird", Vid = 0x320F, Page = 0xFF1C, Usage = 0x0092, MinMinutes = 10,
            Models = new[] { M(0x5088, "", Keyboard) }, ProductOk = EvisionGembird,
            Read = (p, _) => Evision(p, false),
        },
        // Клавиатуры AULA и AJAZZ на SONiX: MI_03 FF60/0061, 33 байта без номера. 20 01 00 … сумма → [4] процент (0 — выключена).
        new Protocol
        {
            Id = "sonix-apple", Brand = "AULA / AJAZZ", Vid = 0x05AC, Page = 0xFF60, Usage = 0x0061, Mi = 3, InLen = 33, OutLen = 33,
            Models = new[] { M(0x024F, "AULA F108 Pro / AJAZZ AK820", Keyboard) }, NameHasBrand = true, Read = (p, _) => Sonix(p),
        },
        new Protocol
        {
            Id = "sonix", Brand = "AJAZZ", Vid = 0x0C45, Page = 0xFF60, Usage = 0x0061, Mi = 3, InLen = 33, OutLen = 33,
            Models = new[] { M(0xFEFE, "AK980 / AK820 Pro", Keyboard), M(0xFDFD, "AK820 Pro", Keyboard) }, Read = (p, _) => Sonix(p),
        },
        new Protocol
        {
            Id = "sonix-hub", Brand = "AULA / AJAZZ", Vid = 0x0C45, Page = 0xFF80, Usage = 0x0001, InLen = 33, OutLen = 33,
            Models = new[] { M(0xFEFC, "AULA F87 Pro V2C / AJAZZ AK820 MAX", Keyboard) }, NameHasBrand = true,
            Read = (p, _) => PercentAt(p.Ask(new byte[] { 0x00, 0xAA, 0x10 }, x => Has(x, (1, 0x55), (2, 0x10)) && x.Length > 26, 750), 26, -1),
        },
        // NZXT Lift Elite: FFCA/0001, 4E 02 81 00 B0 → 4E 02 97, [17..18] процент, [22] бит 0 — зарядка.
        new Protocol
        {
            Id = "nzxt", Brand = "NZXT", Vid = 0x1E71, Page = 0xFFCA, Usage = 0x0001,
            Models = new[] { M(0x2101, "Lift Elite", Mouse), M(0x2129, "Lift Elite", Mouse) },
            Read = (p, _) =>
            {
                int o = p.OutLen == 65 ? 1 : 0;
                var q = new byte[o + 5]; new byte[] { 0x4E, 0x02, 0x81, 0x00, 0xB0 }.CopyTo(q, o);
                var r = p.Ask(q, x => x.Length >= 27 + o && x[o] == 0x4E && x[o + 1] == 0x02 && x[o + 2] == 0x97, 1500);
                return r == null ? Reading.NoAnswer : Reading.Pct(Le16(r, o + 17), (r[o + 22] & 1) != 0);
            },
        },
        // FNATIC BOLT (только приёмник: по кабелю мышь отвечает неверно): MI_01 00FF/0001, 0C → [2] процент.
        new Protocol
        {
            Id = "fnatic", Brand = "FNATIC", Vid = 0x2F0E, Page = 0x00FF, Usage = 0x0001, Mi = 1, InLen = 65, OutLen = 65, NamedPage = true,
            Models = new[] { M(0x0203, "BOLT", Mouse) },
            Read = (p, _) => PercentAt(p.Ask(new byte[] { 0x00, 0x0C }, x => Has(x, (1, 0x0C)) && x.Length == 65, 1200), 2, -1),
        },
        // Machenike L7 Mix: 008C/0001, feature 51 06 → номер мыши 8A 24 4E FF, [10] связь, [11] процент, [12] зарядка.
        new Protocol
        {
            Id = "machenike", Brand = "Machenike", Vid = 0x248A, Page = 0x008C, Usage = 0x0001, NamedPage = true, ProductOk = n => n.Contains("L7 Mix", StringComparison.OrdinalIgnoreCase),
            Models = new[] { M(0xFF4C, "L7 Mix", Mouse), M(0xFF4E, "L7 Mix", Mouse) },
            Read = (p, pid) => Machenike(p.AskFeature(new byte[] { 0x51, 0x06 }, 0x51, x => Has(x, (0, 0x51), (1, 0x06), (4, 0x8A), (5, 0x24), (6, 0x4E), (7, 0xFF)) && x.Length > 12, 40, 40, 5), pid == 0xFF4E),
        },
        // Мыши Keychron на приёмнике Keychron Link: 008C, feature 51 06 → мышь 3434:D0xx, [11] процент, [12] зарядка.
        new Protocol
        {
            Id = "keychron", Brand = "Keychron", Vid = 0x3434, Page = 0x008C, Usage = 0x0001, NamedPage = true,
            Models = new[] { M(0xD030, "M", Mouse), M(0xD031, "M", Mouse) },
            Read = (p, _) =>
            {
                var r = p.AskFeature(new byte[] { 0x51, 0x06 }, 0x51, x => Has(x, (0, 0x51), (1, 0x06)) && x.Length > 12, 40, 40, 5);
                return r == null || r[2] != 1 || Le16(r, 4) != 0x3434 || r[7] != 0xD0 ? Reading.NoAnswer : Reading.Pct(r[11], r[12] == 1);
            },
        },
        // IPI PIAO: FF00/0001, feature 03 на 64 байта с суммой. 47 — на связи ли мышь, 4F 81 — заряд.
        new Protocol
        {
            Id = "piao", Brand = "IPI", Vid = 0x372E, Page = 0xFF00, Usage = 0x0001, FeatLen = 64,
            Models = new[] { M(0x1014, "PIAO", Mouse) },
            Read = (p, _) =>
            {
                int? Get(byte cmd, byte s) => PiaoData(p.AskFeature(PiaoRequest(cmd, s), 0x03, x => PiaoData(x, cmd, s) != null, 120, 120, 4), cmd, s);
                if (Get(0x47, 0x00) is not > 0) return Reading.NoAnswer;
                return Get(0x4F, 0x81) is int v ? Reading.Pct(v & 0x7F, (v & 0x80) != 0) : Reading.NoAnswer;
            },
        },
        // ROCCAT Syn Max Air: FF00, без номера. 8A 07 06 01 → 8A 83 06 02, [7..8] напряжение, [11] зарядка (тогда процента нет).
        new Protocol
        {
            Id = "roccat", Brand = "ROCCAT", Vid = 0x1E7D, Page = 0xFF00, OutLen = 65,
            Models = new[] { M(0x3A3F, "Syn Max Air", Headset) },
            Read = (p, _) => Roccat(p.Ask(new byte[] { 0x00, 0x8A, 0x07, 0x06, 0x01 }, x => Has(x, (1, 0x8A), (2, 0x83), (3, 0x06)) && x.Length > 11, 1500)),
        },
        // ASUS ROG Pelta: MI_03 FF00/0001, отчёт CC. CC 12 07 → [6] процент (FE — ещё не знает), CC 12 08 → [5] 1 заряжается; FF AA — спит.
        new Protocol
        {
            Id = "rog-pelta", Brand = "ASUS", Vid = 0x0B05, Page = 0xFF00, Usage = 0x0001, Mi = 3,
            Models = new[] { M(0x1B84, "ROG Pelta", Headset), M(0x1B82, "ROG Pelta", Headset) },
            Read = (p, _) =>
            {
                byte[] Get(byte cmd) => p.Ask(new byte[] { 0xCC, 0x12, cmd }, x => x.Length > 7 && x[0] == 0xCC && (Has(x, (1, 0xFF), (2, 0xAA)) || (x[1] == 0x12 && (Has(x, (5, 0xFF), (6, 0xAA)) || Has(x, (2, cmd), (3, 0), (4, 0))))), 1200);
                var r = Get(0x07);
                if (r == null || r[1] != 0x12 || r[6] > 100) return Reading.NoAnswer;
                var c = Get(0x08);
                return Reading.Pct(r[6], c == null || c[1] != 0x12 ? null : c[5] == 1);
            },
        },
        // Logitech G321: MI_03 FF00/0212. Feature 24 2B 00 → входной отчёт 27 2B 00 0B, [14] процент.
        new Protocol
        {
            Id = "logi-g321", Brand = "Logitech", Vid = 0x046D, Page = 0xFF00, Usage = 0x0212, Mi = 3,
            Models = new[] { M(0x0B39, "G321", Headset) },
            Read = (p, _) =>
            {
                p.Flush();
                if (!p.SetFeature(new byte[] { 0x24, 0x2B, 0x00 })) return Reading.NoAnswer;
                return PercentAt(p.Receive(x => Has(x, (0, 0x27), (1, 0x2B), (2, 0x00), (3, 0x0B)) && x.Length > 14, 800), 14, -1);
            },
        },
        // Flydigi Apex 6: FFA0/0001. 5A A5 01 02 → модель [5], [11] старшая половина — состояние, младшая — десятки процентов.
        new Protocol
        {
            Id = "flydigi", Brand = "Flydigi", Vid = 0x37D7, Page = 0xFFA0, Usage = 0x0001,
            Models = new[] { M(0x2502, "Apex 6", DeviceKind.Gamepad) },
            Read = (p, _) => Flydigi(p.Ask(new byte[] { 0x00, 0x5A, 0xA5, 0x01, 0x02, 0x00 }, x => Flydigi(x).Percent != null, 800)),
        },
        // Мыши на приёмниках Lamzu, Arbiter и безымянных (373E): FFFF, feature 65 байт — тот же обмен, что у WLmouse.
        new Protocol
        {
            Id = "drivercore", Brand = "Lamzu / Arbiter", Vid = 0x373E, Page = 0xFFFF, FeatLen = 65, Models = null, NameHasBrand = true,
            Read = (p, _) => Sinowealth(p, true),
        },

        // Ninjutso Ten (ninjutso-battery-tray, MIT): FF01/0001, feature-отчёт 06. 06 13 — на связи ([8] = 1), 06 12 — [8] процент, 06 11 — [8] ≠ 0 заряжается.
        new Protocol
        {
            Id = "ninjutso", Brand = "Ninjutso", Vid = 0x093A, Page = 0xFF01, Usage = 0x0001,
            Models = new[] { M(0xEB01, "Ten", Mouse), M(0xE020, "Ten", Mouse) },
            Read = (p, _) =>
            {
                byte[] Get(byte cmd) => p.AskFeature(new byte[] { 0x06, cmd, 0x00, 0x00, 0x01 }, 0x06, x => Has(x, (0, 0x06), (1, cmd)) && x.Length > 8, 30, 30, 3);
                var on = Get(0x13);
                if (on == null || on[8] != 1) return Reading.NoAnswer;
                var r = Get(0x12);
                if (r == null || r[8] > 100) return Reading.NoAnswer;
                var c = Get(0x11);
                return Reading.Pct(r[8], c == null ? null : c[8] != 0);
            },
        },
    };

    /// <summary>Кадр Compx: 17 байт, номер отчёта 08, команда, в [16] — 0x55 минус сумма [0..15].</summary>
    internal static byte[] CompxFrame(byte cmd)
    {
        var q = new byte[17]; q[0] = 0x08; q[1] = cmd;
        q[16] = CompxSum(q);
        return q;
    }

    internal static byte CompxSum(byte[] x) { int s = 0; for (int i = 0; i < 16; i++) s += x[i]; return (byte)(0x55 - s); }

    internal static bool CompxFits(byte[] x, byte cmd) => x != null && x.Length >= 17 && x[0] == 0x08 && x[1] == cmd && x[16] == CompxSum(x);

    /// <summary>
    /// Приёмники Rongyuan (Attack Shark R3, AJAZZ, Akko, EWEADN и другие): MI_02 FFFF/0002, feature 0. F7 — состояние: [2] клавиатура, [3] мышь,
    /// [4] и [5] — 0, если устройство на связи. Список — из веб-драйвера Attack Shark (BatteryTray, MIT): производитель и изделие подряд.
    /// </summary>
    private static readonly uint[] RongyuanIds =
    {
        0x0DB0197E, 0x0DB08E9A, 0x145F0376, 0x145F038D, 0x14A5C045, 0x25AA2008, 0x25AA4008, 0x25AA4018, 0x31514011, 0x31514014, 0x31514017,
        0x31514021, 0x31514027, 0x3151402D, 0x31514038, 0x31515006, 0x31515007, 0x31515008, 0x31515020, 0x31515026, 0x3151502B,
        0x3151502D,     // R82HE (бот 04.12): коллекция FFFF/0002 с feature 65 — как у остальных, но не из списка драйвера; на устройстве не проверено
        0x31515031,
        0x31515037, 0x31515038, 0x3151503D, 0x3151503F, 0x31515040, 0x31515042, 0x31515045, 0x3151504B, 0x3151504E, 0x31515050, 0x31515052,
        0x31515055, 0x3151505A, 0x342DE3E0, 0x342DE3E1, 0x342DE3E2, 0x342DE3E6, 0x342DE3E7, 0x342DE3E8, 0x342DE3F5, 0x342DE3F6, 0x342DE3F7,
        0x342DE3FB, 0x342DE3FC, 0x342DE3FD, 0x347AA302, 0x347AA305, 0x374AA205, 0x374AA217, 0x374AA220, 0x374AA223, 0x374AA226, 0x374AA229,
        0x374AA234, 0x374AA237, 0x374AA251, 0x374AA263, 0x374AA268, 0x374AA311, 0x374AA314, 0x374AA319, 0x374AA322, 0x374AA329, 0x374AA355,
        0x379A1804, 0x379A1807, 0x38A90002, 0x38EE0000, 0x38EE0002, 0x38EE0039, 0x391D1A04, 0x391D1A08, 0x391D1A0E, 0x391D1A13, 0x391D1A25,
        0x391D1A2B, 0x391D1A34, 0x391D2017, 0x391D2A05, 0x39AB7000, 0x39AB7003, 0x39AB7006, 0x39AB7007, 0x39AB7008, 0x39AB7009, 0x38EE0004,
    };

    private static IEnumerable<Protocol> RongyuanProtocols() => RongyuanIds.GroupBy(x => (int)(x >> 16)).Select(g => new Protocol
    {
        Id = "rongyuan-" + g.Key.ToString("x4"), Brand = "Rongyuan", Vid = g.Key, Page = 0xFFFF, Usage = 0x0002, Mi = 2, NameHasBrand = true,
        Models = g.Select(x => M((int)(x & 0xFFFF), "", DeviceKind.Other)).ToArray(),
        Read = (p, _) => Rongyuan(p.AskFeature(new byte[] { 0x00, 0xF7 }, 0x00, x => x.Length > 6 && (x[2] | x[3] | x[4] | x[5] | x[6]) != 0, 30, 60, 4)),
    });

    static VendorBattery() => Protocols.AddRange(RongyuanProtocols());

    internal static Reading Rongyuan(byte[] r)
    {
        if (r == null) return Reading.NoAnswer;
        int Slot(int level, int off) => r[off] == 0 && r[level] is >= 1 and <= 100 ? r[level] : 0;
        int mouse = Slot(3, 5), kb = Slot(2, 4);
        return mouse > 0 ? Reading.Pct(mouse) : kb > 0 ? Reading.Pct(kb) : Reading.NoAnswer;
    }

    /// <summary>Процент в байте pct, зарядка — ненулевой байт chg (−1 — не сообщается).</summary>
    internal static Reading PercentAt(byte[] r, int pct, int chg) =>
        r == null || r.Length <= Math.Max(pct, chg) || r[pct] is 0 or > 100 ? Reading.NoAnswer : Reading.Pct(r[pct], chg < 0 ? null : r[chg] != 0);

    internal static byte[] BlackSharkV3XRequest(byte txn, byte cmd)
    {
        var q = new byte[64]; q[0] = 0x07; q[2] = txn; q[6] = 0x02; q[7] = 0x07; q[8] = cmd;
        for (int i = 3; i <= 60; i++) q[62] ^= q[i];
        return q;
    }

    /// <summary>Напряжение сотыми вольта; 0 — мышь не на связи. Точки — пороги индикатора самой мыши.</summary>
    internal static Reading ZowieDw(byte[] r)
    {
        if (r == null || r.Length < 5 || r[0] != 0x09 || r[1] == 0xE6 || r[4] != 0xC8) return Reading.NoAnswer;
        int mv = Be16(r, 1) * 10;
        return mv == 0 ? Reading.NoAnswer : Reading.Pct(Curve(mv, (4200, 100), (4000, 75), (3890, 50), (3760, 25), (3680, 10), (3500, 0)), approx: true);
    }

    internal static Reading MchoseGlw(byte[] r)
    {
        if (r == null || r.Length < 42 || r[1] != 0xAA || r[2] != 0x05 || r[6] != 0 || r[7] != 0) return Reading.NoAnswer;
        int size = r[5];
        if (size < 33 || 9 + size > r.Length || (byte)r.Skip(5).Take(4 + size).Sum(b => b) != r[4]) return Reading.NoAnswer;
        return (r[41] & 0x7F) > 100 ? Reading.NoAnswer : Reading.Pct(r[41] & 0x7F, (r[41] & 0x80) != 0);
    }

    internal static Reading Cloud3S(byte[] r) => r == null || r[6] > 100 ? Reading.NoAnswer : Reading.Pct(r[6]);

    /// <summary>55 · AA 01 флаг длина 00 вид команда … сумма: ответ на 0B или сообщение 22.</summary>
    internal static bool MchoseV9Pro2Fits(byte[] r)
    {
        if (r == null || r.Length < 9 || r[0] != 0x55 || r[1] != 0xAA || r[2] != 0x01 || r[5] != 0x00) return false;
        if (!((r[6] == 0x01 && r[7] == 0x0B) || (r[6] == 0x04 && r[7] == 0x22))) return false;
        int len = r[4];
        if (len < 3 || 7 + len >= r.Length) return false;
        byte x = 0;
        if (r[3] == 1) for (int i = 3; i < 7 + len; i++) x ^= r[i];
        return r[7 + len] == x;
    }
    internal static Reading MchoseV9Pro2(byte[] r) => r == null || r[8] == 0 ? Reading.NoAnswer : Reading.Pct(r[9] & 0x7F, (r[9] & 0x80) != 0);

    /// <summary>Мыши MCHOSE: все байты после номера отчёта инвертированы.</summary>
    private static Reading MchoseMouse(Port p, params int[] vids)
    {
        foreach (byte report in new byte[] { 0x12, 0x11 })
        {
            var q = Enumerable.Repeat((byte)0xFF, Math.Max(65, p.FeatLen)).ToArray();
            q[0] = report; q[1] = 0x06 ^ 0xFF;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!p.SetFeature(q)) break;
                Thread.Sleep(120);
                var r = MchoseMouseParse(p.GetFeature(report), report, vids);
                if (r is { } ok) return ok;
            }
        }
        return Reading.NoAnswer;
    }

    /// <summary>null — не ответ; NoAnswer — мышь спит (пустой ответ).</summary>
    internal static Reading? MchoseMouseParse(byte[] r, byte report, params int[] vids)
    {
        if (r == null || r.Length < 13 || r[0] != report || r[1] != (0x06 ^ 0xFF)) return null;
        var d = r.Skip(2).Take(11).Select(b => (byte)(b ^ 0xFF)).ToArray();
        if (d.All(b => b == 0)) return null;
        return vids.Contains(Le16(d, 0)) && d[9] <= 100 ? Reading.Pct(d[9], d[10] != 0) : null;
    }

    internal static byte[] MchoseInfoRequest()
    {
        var q = new byte[64]; q[0] = 0x4D; q[1] = 0x01; q[2] = 0x01; q[4] = 0x00; q[5] = 0x09;
        for (int i = 2; i <= 7; i++) q[8] ^= q[i];
        return q;
    }
    internal static Reading MchoseInfo(byte[] r)
    {
        if (r == null || r[3] < 14 || 8 + r[3] >= r.Length) return Reading.NoAnswer;      // короткий ответ — мышь не на связи
        byte x = 0; for (int i = 2; i <= 7 + r[3]; i++) x ^= r[i];
        return x != r[8 + r[3]] || Le16(r, 8) != 0x3837 || r[18] == 0 ? Reading.NoAnswer : Reading.Pct(r[20], r[19] == 1);
    }

    internal static bool Frame55Fits(byte[] x) => Has(x, (1, 0xAA), (2, 0x30)) && x.Length > 10;
    internal static Reading Frame55(byte[] r) => r == null || r[9] is 0 or > 100 ? Reading.NoAnswer : Reading.Pct(r[9], r[10] != 0);

    private static Reading Aj139(Port p)
    {
        if (p.OutLen == 65)
        {
            // 55 30 A5 2E 2E: сумма байт после неё — 2E.
            return Frame55(p.Ask(new byte[] { 0x00, 0x55, 0x30, 0xA5, 0x2E, 0x2E }, Frame55Fits, 900));
        }
        var r = p.Ask(new byte[] { 0xF0, 0x30, 0xA5, 0x0B, 0x2E, 0x01, 0x01, 0x01 }, x => x.Length >= 10 && Has(x, (0, 0xF0), (1, 0x30), (2, 0xA5), (3, 0x95), (4, 0x2E)), 900);
        return r == null || r[8] is 0 or > 100 ? Reading.NoAnswer : Reading.Pct(r[8], r[9] == 1);
    }

    internal static byte[] AtkNanoRequest(byte cmd)
    {
        var q = new byte[64]; q[0] = 0x08; q[2] = 0x72; q[3] = 0x02; q[5] = 0x01; q[6] = cmd; q[7] = 0x01;
        q[1] = (byte)q.Skip(2).Sum(b => b);
        return q;
    }

    /// <summary>Приёмник шлёт заряд сам раз в 2 с. Первый после пробуждения кадр бывает ложным (100 %) — нужны два одинаковых подряд.</summary>
    private static Reading AttackShark(Port p, int pid)
    {
        byte[] last = null;
        var r = p.Receive(x =>
        {
            if (!AttackSharkFits(x)) return false;
            bool same = last != null && last[3] == x[3] && last[4] == x[4];
            last = x;
            return same;
        }, 5500);
        if (r != null) NoteFrame($"1D57:{pid:X4}", r);
        return AttackSharkParse(r, pid);
    }

    /// <summary>
    /// Последний кадр заряда по VID:PID — в текст «Сообщить» (1.6.1, п. 12): у мыши FURY на приёмнике FA60 программа показала 10 %
    /// вместо 100 %, а понять, считает ли она десятками, можно только по байту модели в кадре. Только запоминается, ничего не шлётся.
    /// </summary>
    private static readonly Dictionary<string, byte[]> lastFrames = new();
    internal static void NoteFrame(string hw, byte[] r) { lock (lastFrames) lastFrames[hw] = r.Take(8).ToArray(); }
    internal static string LastFrameText(string hw)
    {
        lock (lastFrames) return lastFrames.TryGetValue(hw ?? "", out var f) ? string.Join(" ", f.Select(b => b.ToString("X2"))) : null;
    }
    internal static bool AttackSharkFits(byte[] x) => x != null && x.Length >= 5 && x[0] == 0x03 && x[2] is 0x40 or 0x41 && x[4] <= 100;
    internal static Reading AttackSharkParse(byte[] r, int pid)
    {
        if (r == null) return Reading.NoAnswer;
        int pct = pid == 0xFA60 && r[1] == 0x10 && r[4] <= 10 ? r[4] * 10 : r[4];        // X6 и R1 считают десятками
        return Reading.Pct(pct, r[3] == 0x03, approx: pct != r[4]);
    }

    internal static Reading RedragonSw(byte[] r) => r == null || r[2] != 0x11 ? Reading.NoAnswer : Reading.Pct(r[3]);
    internal static Reading Areson(byte[] r) => r == null || r[6] > 10 ? Reading.NoAnswer : Reading.Pct(r[6] * 10, r[7] != 0, approx: true);

    internal static Reading Raigor(byte[] r)
    {
        if (r == null || r.Length < 8 || r[0] != 0xB5) return Reading.NoAnswer;
        if (r[1] == 0x05 && r[2] == 0x94 && r[3] == 0x04) return Reading.Pct(r[6]);
        return r[1] == 0x67 ? Reading.Pct(r[7]) : Reading.NoAnswer;
    }

    internal static byte[] AulaKeyboardRequest(byte packets)
    {
        var q = new byte[20]; q[0] = 0x13; q[1] = 0x4A; q[2] = packets; q[19] = (byte)(0x13 + 0x4A + packets);
        return q;
    }
    internal static Reading AulaKeyboardParse(byte[] r)
    {
        if (r == null || r.Length < 20 || r[0] != 0x13 || (r[1] & 0x7F) != 0x4A || r.Skip(4).Take(15).All(b => b == 0)) return Reading.NoAnswer;
        bool sum = r[19] == (byte)r.Take(19).Sum(b => b), mchose = r[19] == 0 && r[2] == 1 && r[3] == 0;
        return (sum || mchose) && r[5] is >= 1 and <= 100 ? Reading.Pct(r[5], r[6] >> 4 == 1) : Reading.NoAnswer;
    }
    private static Reading AulaKeyboard(Port p)
    {
        // Дремлющая клавиатура пропускает первый запрос.
        for (byte i = 0; i < 2; i++)
        {
            var r = p.Ask(AulaKeyboardRequest(i), x => AulaKeyboardParse(x).Percent != null, 1300);
            if (r != null) return AulaKeyboardParse(r);
        }
        return Reading.NoAnswer;
    }

    private static readonly string[] EvisionVgn = { "VGN S99", "VGN V98pro V2", "VGN V98 PRO", "VGN V98pro", "VGN N75 PRO", "VGN VXE75 V2", "VGN VXE75", "VXE V87", "VXE V87 RGB" };
    /// <summary>true — VGN и VXE, false — ATK и «Wireless Gaming Keyboard», null — чужая клавиатура (не спрашивается).</summary>
    internal static bool? EvisionKind(string product)
    {
        string n = (product ?? "").Trim();
        if (n.EndsWith(" 2.4G Dongle", StringComparison.OrdinalIgnoreCase)) n = n[..^12].Trim();
        if (EvisionVgn.Any(x => x.Equals(n, StringComparison.OrdinalIgnoreCase))) return true;
        return n.Equals("ATK V75X", StringComparison.OrdinalIgnoreCase) || n.Equals("Wireless Gaming Keyboard", StringComparison.OrdinalIgnoreCase) ? false : null;
    }
    /// <summary>Клавиатура Gembird на том же приёмнике Evision (KB-G680): по названию изделия.</summary>
    internal static bool EvisionGembird(string product) =>
        (product ?? "").Contains("Gembird", StringComparison.OrdinalIgnoreCase) || (product ?? "").Contains("KB-G680", StringComparison.OrdinalIgnoreCase);
    private static ushort evisionSeq;
    internal static byte[] EvisionRequest(ushort seq, bool vgn) => new byte[] { 0x04, (byte)seq, (byte)(seq >> 8), 0x1A, vgn ? (byte)0x06 : (byte)0x00 };
    internal static bool EvisionFits(byte[] x, ushort seq) => x != null && x.Length >= 10 && Has(x, (0, 0x04), (1, (byte)seq), (2, (byte)(seq >> 8)), (3, 0x1A), (5, 0), (6, 0));
    private static Reading Evision(Port p, bool vgn)
    {
        ushort seq = evisionSeq = (ushort)(evisionSeq % 0xFFFF + 1);
        var r = p.Ask(EvisionRequest(seq, vgn), x => EvisionFits(x, seq), 2500);
        return r == null || r[9] > 2 ? Reading.NoAnswer : Reading.Pct(r[8], r[9] != 0);
    }

    internal static byte[] SonixRequest()
    {
        var q = new byte[33]; q[1] = 0x20; q[2] = 0x01; q[32] = 0x21;
        return q;
    }
    private static Reading Sonix(Port p)
    {
        for (int i = 0; i < 2; i++)
        {
            var r = p.Ask(SonixRequest(), x => Has(x, (1, 0x20), (2, 0x01), (3, 0x00)) && x.Length > 4, 500);
            if (r != null) return PercentAt(r, 4, -1);
        }
        return Reading.NoAnswer;
    }

    internal static Reading Machenike(byte[] r, bool cable)
    {
        if (r == null || (r[10] & 0x07) != (cable ? 0 : 1) || (!cable && (r[10] & 0x08) == 0) || r[12] > 1) return Reading.NoAnswer;
        return Reading.Pct(r[11], r[12] == 1);
    }

    internal static byte[] PiaoRequest(byte cmd, byte s)
    {
        var q = new byte[64]; q[0] = 0x03; q[2] = 0x50; q[5] = cmd; q[6] = s;
        q[1] = (byte)q.Skip(2).Sum(b => b);
        return q;
    }
    internal static int? PiaoData(byte[] r, byte cmd, byte s)
    {
        if (r == null || r.Length < 8 || r[0] != 0x03 || r[1] != 0x50 || r[2] != 0 || r[3] == 0 || r[4] != 0) return null;
        return r[5] == cmd ? r[7] : s != 0 && (r[5] == s || r[5] == (s & 0x7F)) ? r[6] : null;
    }

    internal static byte[] BarracudaRequest(byte prop)
    {
        var q = new byte[64]; q[0] = 0x02; q[2] = 0x60; q[6] = 0x04; q[9] = 0x80; q[10] = prop;
        for (int i = 0; i < 62; i++) q[62] ^= q[i];
        return q;
    }
    internal static bool BarracudaFits(byte[] x, byte prop)
    {
        if (x == null || x.Length < 64 || !Has(x, (0, 0x02), (1, 0x02), (2, 0x60), (6, 0x05), (8, 0x80), (9, 0x80), (10, prop), (11, 1), (12, 1))) return false;
        byte c = 0; for (int i = 1; i < 62; i++) c ^= x[i];
        return x[62] == c;
    }

    internal static Reading Roccat(byte[] r)
    {
        if (r == null) return Reading.NoAnswer;
        if (r[11] == 1) return new Reading(null, true, false, false);          // на зарядке напряжение о заряде не говорит
        return Reading.Pct(Curve(Le16(r, 7), (4080, 100), (4040, 97), (4000, 92), (3960, 86), (3920, 78), (3880, 70), (3840, 66), (3800, 60), (3780, 53), (3760, 45),
                                 (3740, 34), (3720, 26), (3700, 20), (3680, 15), (3660, 11), (3640, 7), (3600, 3), (3500, 0)), false, approx: true);
    }

    internal static Reading Flydigi(byte[] r)
    {
        if (r == null) return Reading.NoAnswer;
        int o = r.Length > 2 && r[0] != 0x5A && r[1] == 0x5A ? 1 : 0;
        if (r.Length < o + 12 || r[o] != 0x5A || r[o + 1] != 0xA5 || r[o + 2] != 0x01 || r[o + 5] is not (149 or 150 or 152)) return Reading.NoAnswer;
        int state = r[o + 11] >> 4, level = r[o + 11] & 0x0F;
        return state > 2 || level > 10 ? Reading.NoAnswer : Reading.Pct(state == 2 ? 100 : level * 10, state == 1, approx: state != 2);
    }

    /// <summary>51 03 · производитель 248A · номер мыши · связь: эта мышь связана с приёмником и сейчас на связи.</summary>
    internal static bool DarmosharkLinked(byte[] r, int mouse) =>
        r != null && r.Length >= 12 && Has(r, (0, 0x51), (1, 0x03)) && Le16(r, 3) == 0x248A && Le16(r, 5) == mouse && r[7] != 0;

    /// <summary>Номер мыши из ответа о связи (51 03), если мышь связана с приёмником 248A и на связи; −1 — нет.</summary>
    internal static int DarmosharkBondMouse(byte[] r) =>
        r != null && r.Length >= 12 && Le16(r, 5) is int m and not (0 or 0xFFFF) && DarmosharkLinked(r, m) ? m : -1;

    /// <summary>51 06 01 … производитель · номер мыши … [11] — процент. Зарядка в описании для этих моделей не проверена — не сообщается.</summary>
    internal static Reading DarmosharkParse(byte[] r, int mouse) =>
        r != null && r.Length >= 12 && Has(r, (0, 0x51), (1, 0x06), (2, 0x01)) && Le16(r, 4) == 0x248A && Le16(r, 6) == mouse && r[11] <= 100
            ? Reading.Pct(r[11]) : Reading.NoAnswer;

    internal static Reading CompxParse(byte[] link, byte[] r)
    {
        if (link == null || link[6] != 1) return Reading.NoAnswer;             // приёмник не видит мышь (некоторые отвечают зарядом из памяти)
        if (r == null || r[6] > 100 || r[7] > 1) return Reading.NoAnswer;
        return Reading.Pct(r[6], r[7] == 1);
    }

    private static Reading Compx(Port p)
    {
        var link = p.Ask(CompxFrame(0x03), x => CompxFits(x, 0x03), 600);
        if (link == null) return Reading.NoAnswer;
        return CompxParse(link, p.Ask(CompxFrame(0x04), x => CompxFits(x, 0x04), 600));
    }

    /// <summary>Обмен Sinowealth (Glorious, Lamzu, WLmouse): feature-отчёт 0, 00 00 02 02 00 83 → [1] A1 (у WLmouse и A2) — готово, [7] зарядка, [8] процент.</summary>
    private static Reading Sinowealth(Port p, bool a2)
    {
        var q = new byte[65]; q[3] = 0x02; q[4] = 0x02; q[6] = 0x83;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var r = p.AskFeature(q, 0x00, x => Has(x, (6, 0x83)) && x.Length > 8, 50, 50, 4);
            if (r == null) return Reading.NoAnswer;
            if (r[1] == 0xA4) return Reading.NoAnswer;
            if (r[1] == 0xA1 || (a2 && r[1] == 0xA2)) return Reading.Pct(r[8], r[7] == 1);
            Thread.Sleep(400);                              // A0 — мышь просыпается
        }
        return Reading.NoAnswer;
    }

    internal static Reading GameBuds(byte[] r)
    {
        if (r == null) return Reading.NoAnswer;
        var active = new List<int>();
        if (r[4] == 0x03 && r[6] <= 100) active.Add(r[6]);
        if (r[5] == 0x03 && r[7] <= 100) active.Add(r[7]);
        return active.Count == 0 ? Reading.NoAnswer : Reading.Pct(active.Min());     // оба в кейсе — наушники не на связи
    }

    internal static Reading Mchose(byte[] r) => r == null ? Reading.NoAnswer : Reading.Pct(r[2]);

    internal static Reading Fifine(byte[] r)
    {
        if (r == null || r[1] == 0x0A || r[3] == 0x1A) return Reading.NoAnswer;    // 0A — гарнитура выключена, 1A — нет связи
        return Reading.Pct(r[2], r[3] == 0x03);
    }

    internal static Reading AstroA50(byte[] r) => r == null ? Reading.NoAnswer : Reading.Pct(r[6], r[8] != 0);

    internal static Reading Jabra(byte[] r) => r == null || r[5] == 0xFE ? Reading.NoAnswer : Reading.Pct(r[8], (r[7] & 1) != 0);

    /// <summary>Запрос заряда Sony INZONE: номер транзакции tid (0 и 1 заняты самой гарнитурой), сумма байт [6..12] — последним байтом.</summary>
    internal static byte[] InzoneRequest(ushort tid)
    {
        var q = new byte[] { 0x02, 0x0C, 0x01, 0x00, 0xFC, 0x08, 0x96, 0xC3, 0x41, 0x04, 0x01, (byte)tid, (byte)(tid >> 8), 0 };
        int sum = 0; for (int i = 6; i <= 12; i++) sum += q[i];
        q[13] = (byte)sum;
        return q;
    }

    internal static bool InzoneReplyFits(byte[] x, ushort tid) =>
        x != null && x.Length > 14 && Has(x, (0, 0x02), (2, 0x04), (3, 0xFF), (5, 0x00), (6, 0x96), (7, 0xC3), (9, 0x04))
        && (x[8] >> 4) == 1 && x[10] is 0x10 or 0xA0 && x[11] == (byte)tid && x[12] == (byte)(tid >> 8);

    internal static Reading InzoneParse(byte[] r) => r == null || r[14] == 0xFF ? Reading.NoAnswer : Reading.Pct(r[14], r[13] != 0);

    private static Reading Inzone(Port p)
    {
        ushort tid = (ushort)(2 + Environment.TickCount % 1000);
        return InzoneParse(p.Ask(InzoneRequest(tid), x => InzoneReplyFits(x, tid), 1000));
    }

    // ───────────────────────── разбор по протоколам ─────────────────────────

    /// <summary>Ответ «процент + состояние»: процент 1…100 (0 и 0xFF — неизвестен), состояние 1 — заряжается, 2 — заряжена (на проводе).</summary>
    internal static Reading PercentStatus(byte[] r, int pctAt, int stateAt)
    {
        if (r == null) return Reading.NoAnswer;
        int pct = r.Length > pctAt ? r[pctAt] : 0;
        int st = r.Length > stateAt ? r[stateAt] : 0;
        return Reading.Pct(pct is >= 1 and <= 100 ? pct : null, st is 1 or 2);
    }

    private static Reading Haste2(Port p)
    {
        // После переподключения приёмник шлёт служебные отчёты 44/45/FB — они не подходят под ответ и пропускаются.
        var link = p.Ask(new byte[] { 0x52, 0x01 }, r => Has(r, (0, 0x53), (1, 0x01)) && r.Length > 2);
        if (link == null || link[2] == 0) return Reading.NoAnswer;
        var r = p.Ask(new byte[] { 0x50, 0x02 }, x => Has(x, (0, 0x51), (1, 0x02)) && x.Length > 3);
        return r == null ? Reading.NoAnswer : Reading.Pct(r[2], r[3] is 1 or 2);
    }

    /// <summary>Cloud Flight: напряжение → проценты (кривая производителя: до 3648 mV почти линейно, выше 3975 — полный).</summary>
    internal static int? FlightPercent(int mv)
    {
        if (mv <= 0) return null;
        if (mv <= 3648) return (int)Math.Clamp(Math.Round(0.00125 * mv), 0, 100);
        if (mv > 3975) return 100;
        double v = mv;
        double pct = 2.547505e-8 * Math.Pow(v, 4) - 3.900299e-4 * Math.Pow(v, 3) + 2.238321 * v * v - 5706.256 * v + 5452299;
        return (int)Math.Clamp(Math.Round(pct), 0, 100);
    }

    private static Reading FlightVoltage(Port p)
    {
        var r = p.Ask(new byte[] { 0x21, 0xFF, 0x05 }, x => Has(x, (0, 0x21), (1, 0xFF), (2, 0x05)) && x.Length > 4);
        if (r == null) return Reading.NoAnswer;
        int mv = Be16(r, 3);
        if (mv < 3000 || mv > 4400) return Reading.NoAnswer;
        bool charging = mv > 0x100B;
        return charging ? new Reading(null, true, true, false) : Reading.Pct(FlightPercent(mv), false, approx: true);
    }

    /// <summary>Stinger Core: таблица «процент → напряжение» шагом 10 % (на зарядке напряжение выше).</summary>
    private static readonly int[] StingerCharging = { 4130, 4090, 4050, 4000, 3967, 3946, 3930, 3916, 3871, 3831, 3400 };
    private static readonly int[] StingerBattery = { 4121, 4042, 3954, 3905, 3838, 3785, 3763, 3738, 3700, 3651, 3517 };

    internal static int? StingerPercent(int mv, bool charging)
    {
        var t = charging ? StingerCharging : StingerBattery;
        return Curve(mv, t.Select((v, i) => (v, 100 - i * 10)).ToArray());
    }

    private static Reading Stinger(Port p)
    {
        // Первым приходит прошлый ответ FF 01 00 — читаем, пока не придёт ответ на заряд FF 12 05.
        var r = p.AskFeature(new byte[] { 0xFF, 0x07, 0x00, 0xFD, 0x04, 0x0C, 0xF1, 0x02, 0x01, 0x04, 0xF0, 0x0C }, 0xFF,
                             x => Has(x, (0, 0xFF), (1, 0x12), (2, 0x05)) && x.Length > 12, 20, 20, 10);
        if (r == null) return Reading.NoAnswer;
        int mv = Le16(r, 11);
        if (mv < 3000) return Reading.NoAnswer;
        bool charging = r[9] is 0x05 or 0x06;
        return Reading.Pct(r[9] == 0x06 ? 100 : StingerPercent(mv, charging), charging, approx: true);
    }

    private static Reading Bragi(Port p)
    {
        int off = p.OutLen == 65 ? 1 : 0;
        bool replied = false;
        int? Get(byte target, byte prop)
        {
            var q = off == 1 ? new byte[] { 0x00, 0x02, target, 0x02, prop } : new byte[] { 0x02, target, 0x02, prop };
            var r = p.Ask(q, x => x.Length > off + 7 && x[off + 2] == 0x02 && x[off + 1] == (target & 7), 300);
            if (r == null) return null;
            replied = true;
            if (r[off + 3] != 0) return null;                 // свойства нет (проводное устройство, приёмник без устройства)
            return r[off + 4] | (r[off + 5] << 8) | (r[off + 6] << 16) | (r[off + 7] << 24);
        }
        foreach (byte target in new byte[] { 0x08, 0x09 })
        {
            var level = Get(target, 0x0F);
            if (level is not int v || v < 0 || v > 1000) continue;
            var state = Get(target, 0x10);
            return Reading.Pct((int)Math.Round(v / 10.0), state is 1 or 3);
        }
        return replied ? Reading.None : Reading.NoAnswer;
    }

    // ───────── PlayStation ─────────

    internal static Reading Ds4Battery(byte b)
    {
        int level = b & 0x0F;
        bool cable = (b & 0x10) != 0;
        if (level > 11 || (level == 0 && !cable)) return Reading.NoAnswer;   // 0 без кабеля — приёмник без геймпада
        return Reading.Pct(Math.Min(100, level * 10), cable && level < 11, approx: true);
    }

    internal static Reading DualSenseBattery(byte b)
    {
        int level = b & 0x0F, state = b >> 4;
        if (level > 10 || state > 2) return Reading.NoAnswer;
        return Reading.Pct(state == 2 ? 100 : Math.Min(100, level * 10 + 5), state == 1, approx: true);
    }

    // ───────── JBL HIDV3 ─────────

    internal const ushort JblLink = 0x35, JblBattery = 0x0D;

    /// <summary>GET функции: 88 | DD00 (напрямую) | команда 0001 | пакет 1 из 1 | длина 2 | номер функции (всё little-endian).</summary>
    internal static byte[] JblGet(ushort feature) => new byte[] { 0x88, 0x00, 0xDD, 0x01, 0x00, 0x01, 0x00, 0x02, 0x00, (byte)feature, (byte)(feature >> 8) };

    /// <summary>
    /// Байт значения функции из ответа: 86 | DD00 | 0001 | 1 пакет | длина | состояние (2 байта, бит 15 — ошибка) | функция, длина, данные…
    /// null — это не ответ на GET этой функции или устройство ответило ошибкой.
    /// </summary>
    internal static int? JblValue(byte[] r, ushort feature)
    {
        if (!Has(r, (0, 0x86), (1, 0x00), (2, 0xDD), (3, 0x01), (4, 0x00), (5, 0x01)) || r.Length < 11) return null;
        if ((r[10] & 0x80) != 0) return null;
        int end = Math.Min(r.Length, 9 + Le16(r, 7));
        for (int pos = 11; pos + 4 <= end;)
        {
            int fid = Le16(r, pos), len = Le16(r, pos + 2);
            pos += 4;
            if (fid == feature && len >= 1 && pos < end) return r[pos];
            pos += len;
        }
        return null;
    }

    /// <summary>Байт функции 0D → заряд: биты 0–6 — проценты, бит 7 — заряжается.</summary>
    internal static Reading JblBatteryReading(int b) => Reading.Pct(b & 0x7F, (b & 0x80) != 0);

    private static Reading JblQ950(Port p)
    {
        int? Get(ushort feature)
        {
            p.Flush();
            if (!p.SetFeature(JblGet(feature))) return null;
            return JblValue(p.Receive(x => JblValue(x, feature) != null, 800), feature);
        }
        var link = Get(JblLink);
        if (link is not int l || (l & 0x80) == 0) return Reading.NoAnswer;   // гарнитура выключена или вне связи
        return Get(JblBattery) is int b ? JblBatteryReading(b) : Reading.NoAnswer;
    }

    // ───────── Razer: feature-отчёт 90 байт ─────────

    private static readonly Dictionary<int, byte> razerTxn = new();

    internal static byte[] RazerRequest(byte txn, byte cmd)
    {
        var q = new byte[91];
        q[2] = txn; q[6] = 0x02; q[7] = 0x07; q[8] = cmd;
        byte x = 0; for (int i = 3; i <= 88; i++) x ^= q[i];
        q[89] = x;
        return q;
    }

    /// <summary>Ответ Razer: состояние в [1]; значение в [10]. null — ответа на этот запрос нет.</summary>
    internal static (int Status, int Value)? RazerReply(byte[] r, byte txn, byte cmd)
    {
        if (r == null || r.Length < 91 || r[2] != txn || r[6] != 0x02 || r[7] != 0x07 || r[8] != cmd || r[3] != 0 || r[4] != 0 || r[5] != 0) return null;
        byte x = 0; for (int i = 3; i <= 88; i++) x ^= r[i];
        if (x != r[89]) return null;
        return (r[1], r[10]);
    }

    /// <summary>Пауза перед чтением ответа (как в OpenRazer): 400 мс у Atheris и Orochi V2, остальным хватает 60 мс.</summary>
    internal static int RazerWait(int pid) => pid is 0x0062 or 0x0094 or 0x0095 or 0x00E0 ? 400 : 60;

    private static (int Status, int Value) RazerAsk(Port p, byte txn, byte cmd, int pid = 0)
    {
        // Synapse шлёт в тот же feature-отчёт кадры подсветки по многу раз в секунду: наш ответ виден недолго. Поэтому после
        // отправки отчёт читается часто (раз в 3 мс) до 150 мс, а не одним чтением через паузу; и до 4 отправок.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!p.SetFeature(RazerRequest(txn, cmd))) return (0xFF, 0);
            Thread.Sleep(attempt == 0 ? Math.Min(RazerWait(pid), 60) : 10);
            // Второе место приёмника (клавиатура) отвечает через радио дольше — до 400 мс.
            long until = Environment.TickCount64 + (RazerWait(pid) > 60 || (txn & 0x80) != 0 ? 500 : 150);
            while (Environment.TickCount64 < until)
            {
                var rep = RazerReply(p.GetFeature(0x00), txn, cmd);
                if (rep is { Status: not 0x01 } r) return r;  // 0x01 — занято, чужой ответ — null: читать дальше
                Thread.Sleep(3);
            }
        }
        return (0xFF, 0);                                  // ответа так и не прочитали — это не «спит»
    }

    /// <summary>
    /// Второе место приёмника HyperSpeed (проверено на Basilisk V3 Pro + DeathStalker V2 Pro): один приёмник держит мышь
    /// и клавиатуру, старший бит номера запроса выбирает устройство — 0x1F мышь, 0x9F клавиатура. Без проводной модели и без
    /// приёмника с одним устройством (там 0x9F отвечает тем же устройством) второе место не показывается.
    /// </summary>
    internal const byte RazerSecondTxn = 0x9F;
    /// <summary>Номера запросов к первому месту (старший бит снят) и к устройству, которое отвечает только на номер со старшим битом.</summary>
    private static readonly byte[] RazerLowTxns = { 0x1F, 0x3F, 0x08 }, RazerHighTxns = { 0xFF, 0x9F };
    /// <summary>У этого приёмника (PID) второе место уже было отдельным устройством.</summary>
    private static readonly HashSet<int> razerSecondSeen = new();
    /// <summary>Показание второго места после последнего опроса (забирает <see cref="TakeRazerSecond"/>).</summary>
    private static readonly Dictionary<int, Reading> razerSecond = new();

    /// <summary>Что ответило второе место при последнем опросе (журнал самопроверки).</summary>
    internal static string LastSecondProbe { get; private set; } = "";

    internal static Reading? TakeRazerSecond(int pid)
    {
        lock (razerTxn) { if (!razerSecond.Remove(pid, out var r)) return null; return r; }
    }

    private static Reading Razer(Port p, int pid)
    {
        bool knownPid, secondSeen;
        lock (razerTxn) { knownPid = razerTxn.TryGetValue(pid, out _); secondSeen = razerSecondSeen.Contains(pid); razerSecond.Remove(pid); }
        var res = RazerSlots((txn, cmd) => RazerAsk(p, txn, cmd, pid), knownPid, secondSeen, out byte usedTxn, out bool second);
        lock (razerTxn)
        {
            if (res.Main.Percent != null) razerTxn[pid] = usedTxn;
            if (second) razerSecondSeen.Add(pid);
            if (res.Second is Reading s) razerSecond[pid] = s;
        }
        return res.Main;
    }

    /// <summary>
    /// Заряд Razer по местам приёмника (чистая функция; ask — запрос класса 07). Первое место — номерами без старшего бита: первый
    /// ответ «готово» — заряд, «не на связи» (04) — устройство спит, и тогда номера со старшим битом его не заменяют (иначе мышью
    /// показывалась бы клавиатура со второго места, жалоба 09.12.2026). Номерами со старшим битом спрашивается только устройство,
    /// которое на первые не ответило вовсе. Ни одного ответа (Synapse занимает тот же отчёт кадрами подсветки) — «не ответило»,
    /// если заряд у этой модели уже читался, а не «проводная модель»: иначе мышь пропадала из списка.
    /// </summary>
    internal static (Reading Main, Reading? Second) RazerSlots(Func<byte, byte, (int Status, int Value)> ask, bool knownPid, bool secondSeen, out byte usedTxn, out bool second)
    {
        usedTxn = 0; second = false;
        Reading Read(byte txn, int value)
        {
            var (cs, cv) = ask(txn, 0x84);
            return Reading.Pct((value * 100 + 127) / 255, cs == 0x02 ? cv == 1 : null);
        }
        int lowStatus = 0xFF, lowValue = 0;
        byte lowTxn = 0;
        foreach (byte t in RazerLowTxns)
        {
            var (st, v) = ask(t, 0x80);
            if (st is 0x02 or 0x04) { lowStatus = st; lowValue = v; lowTxn = t; break; }
            if (st != 0xFF) lowStatus = lowStatus == 0xFF ? st : lowStatus;      // «не поддерживается» — пробуем дальше
        }
        Reading main;
        if (lowStatus == 0x02) { main = Read(lowTxn, lowValue); usedTxn = lowTxn; }
        else if (lowStatus == 0x04) main = Reading.NoAnswer;
        else
        {
            bool any = false, asleep = false;
            foreach (byte t in RazerHighTxns)
            {
                var (st, v) = ask(t, 0x80);
                if (st == 0x02) { usedTxn = t; return (Read(t, v), null); }
                any |= st != 0xFF; asleep |= st == 0x04;
            }
            // Все ответили «не поддерживается» — проводная модель; ответа не прочитали вовсе — «не ответило», если заряд уже читался.
            return (asleep || (!any && knownPid) ? Reading.NoAnswer : Reading.None, null);
        }
        // Второе место: только у приёмника, который ответил на первое место.
        var (s2, v2) = ask(RazerSecondTxn, 0x80);
        LastSecondProbe = $"второе место: состояние {s2:X2}, значение {v2} (первое {lowStatus:X2}, {lowValue})";
        if (s2 == 0x02 && (secondSeen || lowStatus == 0x04 || Math.Abs(v2 - lowValue) >= 3))
        {
            second = true;
            return (main, Read(RazerSecondTxn, v2));
        }
        if (secondSeen && s2 is 0x04 or 0xFF) return (main, Reading.NoAnswer);   // спит или ответ перебил Synapse — последний заряд
        return (main, null);
    }

    // ───────── Logitech G435 ─────────

    /// <summary>Напряжение батареи G435 → проценты (верх — по описанию производителя, низ — по замеру полного разряда).</summary>
    internal static int? G435Percent(int mv) => Curve(mv,
        (4200, 100), (4150, 95), (4100, 90), (4050, 85), (4000, 80), (3950, 75), (3900, 70), (3850, 62), (3800, 55),
        (3750, 41), (3720, 34), (3705, 29), (3700, 27), (3690, 17), (3675, 11), (3650, 9), (3600, 7), (3550, 5), (3500, 4), (3450, 2), (3400, 1), (3300, 0));

    /// <summary>Кадр команды гарнитуре: 50 41 &lt;категория&gt; &lt;номер&gt; &lt;длина&gt; &lt;данные&gt;. У категории 06 длина на 1 меньше данных.</summary>
    internal static byte[] G435Frame(byte category, byte seq, params byte[] payload)
    {
        var f = new List<byte> { 0x50, 0x41, category, seq, (byte)(category == 0x06 ? payload.Length - 1 : payload.Length) };
        f.AddRange(payload);
        return f.ToArray();
    }

    /// <summary>
    /// Приёмник 0ACB. Порядок: войти в служебный режим (06 01 03), очистить очередь, «на связи?», режим, при нужде режим 1, заряд, выйти (06 08 03).
    /// Выход — всегда, даже при ошибке: иначе приёмник остался бы в служебном режиме до переподключения. Заряд никогда не спрашивается первым.
    /// </summary>
    private static Reading G435Old(Port p)
    {
        byte seq = 0;
        byte Next() { seq = (byte)(seq % 127 + 1); return seq; }
        bool Bridge(params byte[] msg) =>
            p.Ask(msg, r => r.Length > 1 && r[0] == 0x06 && r[1] is 0x5A or 0xFE, 800) != null;
        bool Command(byte[] frame)
        {
            var msg = new List<byte> { 0x06, 0x04, 0x03, (byte)frame.Length, 0x00 };
            msg.AddRange(frame);
            return Bridge(msg.ToArray());
        }
        // Ответ гарнитуры приходит feature-отчётами 6; [1] = FF — пока пусто.
        byte[] Poll(Func<byte[], int> find, out int at, int timeoutMs = 1500)
        {
            at = -1;
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                var r = p.GetFeature(0x06);
                if (r != null && r[1] != 0xFF && (at = find(r)) >= 0) return r;
                Thread.Sleep(30);
            }
            return null;
        }
        int? Link(byte cmd)
        {
            if (!Command(G435Frame(0x0E, Next(), cmd))) return null;
            var r = Poll(x => Find(x, 0x02, 0x00, cmd), out int at);
            return r != null && at + 3 < r.Length ? r[at + 3] : null;
        }
        int? Battery()
        {
            byte s = Next();
            if (!Command(G435Frame(0x06, s, 0x00, 0x31))) return null;
            var r = Poll(x => Find(x, 0x07, 0x00, 0x06, (byte)(s | 0x80), 0x00), out int at);
            return r != null && at + 6 < r.Length ? Le16(r, at + 5) : null;
        }

        bool entered = Bridge(0x06, 0x01, 0x03);
        int? mode = null;
        bool changed = false;
        try
        {
            if (!entered) return Reading.NoAnswer;
            for (int i = 0; i < 16; i++) { var d = p.GetFeature(0x06); if (d == null || d[1] == 0xFF) break; }
            var connected = Link(0xE3);
            if (connected == 0) return Reading.NoAnswer;                 // гарнитура выключена
            mode = Link(0xE0);
            if (mode != 1) { Command(G435Frame(0x0E, Next(), 0xE1, 0x01)); changed = true; }
            int? mv = Battery();
            if (mv is not (>= 2500 and <= 4600) && !changed)
            {
                Command(G435Frame(0x0E, Next(), 0xE1, 0x01));
                changed = true;
                mv = Battery();
            }
            return mv is >= 2500 and <= 4600 ? Reading.Pct(G435Percent(mv.Value), null, approx: true) : Reading.NoAnswer;
        }
        finally
        {
            // Вернуть приёмнику тот режим, что был до чтения, и выйти из служебного режима — всегда, даже если вход не подтвердился.
            if (changed && mode is int m && m != 1) Command(G435Frame(0x0E, Next(), 0xE1, (byte)m));
            Bridge(0x06, 0x08, 0x03);
        }
    }

    /// <summary>CRC-16/XMODEM (многочлен 0x1021, начальное 0, без отражения).</summary>
    internal static ushort Crc16Xmodem(IEnumerable<byte> data)
    {
        ushort crc = 0;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    /// <summary>Кадр приёмника 0ADF: 00 (без номера отчёта), команда, длина, CRC (младший байт первым), данные; CRC — по 64 байтам кадра с нулями на месте CRC.</summary>
    internal static byte[] G435NewFrame(byte cmd, params byte[] body)
    {
        var f = new byte[64];
        f[0] = cmd; f[1] = (byte)body.Length;
        Array.Copy(body, 0, f, 4, body.Length);
        ushort crc = Crc16Xmodem(f);
        f[2] = (byte)(crc & 0xFF); f[3] = (byte)(crc >> 8);
        var msg = new byte[65];
        Array.Copy(f, 0, msg, 1, 64);
        return msg;
    }

    private static Reading G435New(Port p)
    {
        var replies = new List<byte[]>();
        void Step(byte[] msg, int waitMs) { if (p.Send(msg)) replies.AddRange(p.Collect(waitMs)); }
        p.Flush();
        try
        {
            Step(G435NewFrame(0x84, 0x01), 50);
            Step(G435NewFrame(0x85, 0x01), 50);
            Step(G435NewFrame(0x80, 0x50, 0x41, 0x06, 0x01, 0x0D, 0x00, 0x25, 0x34, 0x12, 0x5A, 0x5A, 0x01, 0x00, 0x00, 0x00, 0xF0, 0x00, 0x00, 0x00), 450);
            Step(G435NewFrame(0x80, G435Frame(0x0E, 2, 0xE0)), 120);
            Step(G435NewFrame(0x80, G435Frame(0x0E, 3, 0xE1, 0x01)), 120);
            Step(G435NewFrame(0x80, G435Frame(0x0E, 4, 0xE0)), 120);
            Step(G435NewFrame(0x80, G435Frame(0x06, 5, 0x00, 0x31)), 250);
        }
        finally { Step(G435NewFrame(0x85, 0x02), 50); }
        foreach (var r in replies)
        {
            int at = Find(r, 0x00, 0x07, 0x00, 0x06);
            if (at < 0 || at + 7 >= r.Length || r[at + 5] != 0x00) continue;
            int mv = Le16(r, at + 6);
            if (mv is >= 2500 and <= 4500) return Reading.Pct(G435Percent(mv), null, approx: true);
        }
        return Reading.NoAnswer;
    }

    // ───────────────────────── самопроверка ─────────────────────────

    internal static IEnumerable<(string Name, bool Ok)> Checks()
    {
        Protocol P(string id) => Protocols.First(x => x.Id == id);
        var r = PercentStatus(new byte[] { 0x00, 0x51, 0, 0, 0, 73, 0 }, 5, 6);
        yield return ("HyperX Haste: 73 %, от батареи", r.Percent == 73 && r.Charging == false && !r.Asleep);
        r = PercentStatus(new byte[] { 0x00, 0x51, 0, 0, 0, 100, 2 }, 5, 6);
        yield return ("HyperX Haste: 100 %, на проводе", r.Percent == 100 && r.Charging == true);
        r = PercentStatus(new byte[] { 0x00, 0x51, 0, 0, 0, 0xFF, 0 }, 5, 6);
        yield return ("HyperX Haste: 0xFF — заряд неизвестен", r.Percent == null && !r.Asleep);
        yield return ("нет ответа — спит", PercentStatus(null, 5, 6).Asleep);

        var mouseCol = new DeviceBattery.HidIface { Vid = 0x03F0, Pid = 0x028E, UsagePage = 0x0001, Usage = 0x0002, InLen = 12, Path = @"\\?\hid#vid_03f0&pid_028e&mi_00#x" };
        var vendorCol = new DeviceBattery.HidIface { Vid = 0x03F0, Pid = 0x028E, UsagePage = 0xFF00, Usage = 0x0001, InLen = 65, OutLen = 65, Path = @"\\?\hid#vid_03f0&pid_028e&mi_02#x" };
        yield return ("коллекция мыши не открывается, служебная — да", !P("hyperx-haste").Matches(mouseCol) && P("hyperx-haste").Matches(vendorCol));
        yield return ("номер интерфейса из пути: mi_02 → 2, без него → −1", InterfaceOf(vendorCol.Path) == 2 && InterfaceOf(@"\\?\hid#vid_1&pid_2#x") == -1);
        yield return ("в таблице только служебные коллекции (кроме feature-отчёта Razer, страниц, названных в описаниях, и тех, что только слушаются)",
                      Protocols.All(x => x.FeatureOnly ? x.Id is "razer" or "razer-blackshark-v3x" : x.Passive || x.Page == 0 || x.Page >= 0xFF00
                                          || (x.NamedPage && x.Models != null && x.Usage != 0 && x.Page is 0x008C or 0x00FF or 0x01C0)));
        yield return ("только слушаются геймпады Sony и приёмники Attack Shark, Delux: в протоколе нет отправки", Protocols.Where(x => x.Passive).All(x => x.Brand is "Sony" or "Attack Shark" or "Delux"));
        yield return ("DualShock 4: уровень 6 от батареи → 60 %, 11 с кабелем — заряжен",
                      Ds4Battery(0x06) is { Percent: 60, Charging: false } && Ds4Battery(0x1B) is { Percent: 100, Charging: false });
        yield return ("DualSense: уровень 4, заряжается → 45 %; заряжен → 100 %",
                      DualSenseBattery(0x14) is { Percent: 45, Charging: true } && DualSenseBattery(0x2A) is { Percent: 100 });
        yield return ("у каждого протокола есть чтение, у каждой модели — свой протокол",
                      Protocols.All(x => x.Read != null) &&
                      Protocols.Where(x => x.Models != null && x.ProductOk == null).SelectMany(x => x.Models.Select(m => (x.Vid, m.Pid))).GroupBy(k => k).All(g => g.Count() == 1));
        yield return ("опрос, прерывающий звук, — только в тишине, не в игре и не чаще раза в 20 минут",
                      Protocols.Where(x => x.Id.StartsWith("logi-g435")).All(x => x.QuietMark == "G435" && x.NotInGame && x.MinMinutes >= 20));

        yield return ("кривая: выше верхней точки — 100, ниже нижней — 0, между — по прямой",
                      Curve(4300, (4200, 100), (3300, 0)) == 100 && Curve(3200, (4200, 100), (3300, 0)) == 0 && Curve(3750, (4200, 100), (3300, 0)) == 50);
        yield return ("ступени: 2 из 4 → 50 %, 8 из 8 → 100 %, вне границ — нет", Steps(2, 4) == 50 && Steps(8, 8) == 100 && Steps(5, 4) == null);
        yield return ("G435: 3768 mV → около 45 %", G435Percent(3768) is >= 40 and <= 50);
        var was = Reading.Pct(65, null, approx: true);
        yield return ("по напряжению: 65 % → через полчаса 38 % — показывается 60 % (не быстрее 10 % в час)", Smooth(Reading.Pct(38, null, approx: true), was, 0.5).Percent == 60);
        yield return ("по напряжению: рост и точные проценты — как есть", Smooth(Reading.Pct(70, null, approx: true), was, 0.5).Percent == 70 && Smooth(Reading.Pct(30), was, 0.5).Percent == 30);
        yield return ("по напряжению: прошлое старше 6 часов не учитывается", Smooth(Reading.Pct(20, null, approx: true), was, 7).Percent == 20);
        yield return ("G435: кадр заряда 50 41 06 05 01 00 31", G435Frame(0x06, 5, 0x00, 0x31).SequenceEqual(new byte[] { 0x50, 0x41, 0x06, 0x05, 0x01, 0x00, 0x31 }));
        yield return ("CRC-16/XMODEM «123456789» = 31C3", Crc16Xmodem("123456789"u8.ToArray()) == 0x31C3);
        var f = G435NewFrame(0x84, 0x01);
        yield return ("G435 (0ADF): кадр 84 01 → 00 84 01 D1 55 01", f.Length == 65 && f.Take(6).SequenceEqual(new byte[] { 0x00, 0x84, 0x01, 0xD1, 0x55, 0x01 }));
        yield return ("Cloud Flight: 3800 mV — между 0 и 100, 4000 — 100", FlightPercent(3800) is > 0 and < 100 && FlightPercent(4000) == 100);
        yield return ("Stinger: 3954 mV от батареи → 80 %", StingerPercent(3954, false) == 80);

        var q = RazerRequest(0x1F, 0x80);
        var reply = (byte[])q.Clone(); reply[1] = 0x02; reply[10] = 128;
        byte x2 = 0; for (int i = 3; i <= 88; i++) x2 ^= reply[i];
        reply[89] = x2;
        yield return ("Razer: запрос 90 байт, класс 07, контрольная сумма", q.Length == 91 && q[7] == 0x07 && q[8] == 0x80 && q[89] == (0x02 ^ 0x07 ^ 0x80));
        yield return ("Razer: ответ 128 из 255, состояние «готово»", RazerReply(reply, 0x1F, 0x80) is { Status: 0x02, Value: 128 });
        yield return ("Razer: ответ на чужой запрос не принимается", RazerReply(reply, 0x3F, 0x80) == null);
        {
            // JBL Quantum 950 — настоящие ответы приёмника 0ECB:2127 (09.12.2026).
            byte[] R(string hex) => hex.Split('-').Select(h => Convert.ToByte(h, 16)).ToArray();
            var bat20 = R("86-00-DD-01-00-01-00-07-00-00-00-0D-00-01-00-14-00-00");
            var linkOn = R("86-00-DD-01-00-01-00-07-00-00-00-35-00-01-00-80-00-00");
            var linkOff = R("86-00-DD-01-00-01-00-07-00-00-00-35-00-01-00-00-00-00");
            var notify = R("86-00-DD-01-00-01-00-08-00-00-00-00-00-02-00-87-0F-00");
            yield return ("JBL: запрос GET функции 0D — 88 00 DD 01 00 01 00 02 00 0D 00",
                          JblGet(0x0D).SequenceEqual(R("88-00-DD-01-00-01-00-02-00-0D-00")));
            yield return ("JBL: заряд 0x14 → 20 %, не заряжается; 0xE4 → 100 %, заряжается",
                          JblValue(bat20, 0x0D) == 0x14 && JblBatteryReading(0x14) is { Percent: 20, Charging: false } && JblBatteryReading(0xE4) is { Percent: 100, Charging: true });
            yield return ("JBL: связь 80 — на связи, 00 — выключена; ответ другой функции — не наш",
                          JblValue(linkOn, 0x35) == 0x80 && JblValue(linkOff, 0x35) == 0x00 && JblValue(bat20, 0x35) == null && JblValue(notify, 0x0D) == null);
            var err = (byte[])bat20.Clone(); err[10] = 0x80;
            yield return ("JBL: ответ с ошибкой (бит 15 состояния) — не заряд", JblValue(err, 0x0D) == null);
        }
        {
            // Приёмник HyperSpeed с мышью (0x1F) и клавиатурой (0x9F) — замеры 09.12.2026: мышь 230, клавиатура 253 из 255.
            (Reading Main, Reading? Second) Slots(int mouse, int kbd, bool seen = false, bool known = false, int anyLow = -1)
                => RazerSlots((t, c) => anyLow >= 0 ? (anyLow, 0) : c == 0x84 ? (0x02, 0) : (t & 0x80) == 0 ? (mouse < 0 ? (0x04, 0) : (0x02, mouse))
                                                                  : kbd < 0 ? (0x04, 0) : (0x02, kbd), known, seen, out _, out _);
            var both = Slots(230, 253);
            yield return ("Razer HyperSpeed: мышь 90 % и клавиатура 99 % на одном приёмнике", both.Main.Percent == 90 && both.Second?.Percent == 99);
            var off = Slots(-1, 253);
            yield return ("Razer HyperSpeed: мышь выключена — «не ответила», клавиатура не выдаётся за мышь", off.Main.Asleep && off.Second?.Percent == 99);
            yield return ("Razer: одно устройство отвечает на оба номера одним зарядом — второго устройства нет", Slots(230, 230).Second == null && Slots(230, 231).Second == null);
            yield return ("Razer: второе место уже было — показывается и при равном заряде, спит — «не ответило»",
                          Slots(230, 230, seen: true).Second?.Percent == 90 && Slots(230, -1, seen: true).Second is { Asleep: true });
            yield return ("Razer: ответа нет вовсе (Synapse занял отчёт) — «не ответило», если заряд уже читался; иначе — без заряда",
                          Slots(0, 0, known: true, anyLow: 0xFF).Main.Asleep && !Slots(0, 0, anyLow: 0xFF).Main.Asleep && Slots(0, 0, anyLow: 0xFF).Main.Unsupported);
            var tidy = Tidy(new List<DeviceCharge>
            {
                new() { Key = "hid:1532:00AA", Name = "Мышь Razer Basilisk V3 Pro", Kind = DeviceKind.Mouse, Percent = 87, Hw = "1532:00AA" },
                new() { Key = "hid:1532:00AB", Name = "Мышь Razer Basilisk V3 Pro", Kind = DeviceKind.Mouse, Hw = "1532:00AB" },
                new() { Key = "hid:1532:0292", Name = "Клавиатура Razer DSV2 Pro", Kind = DeviceKind.Keyboard, Percent = 100, Hw = "1532:0292" },
            }, new List<DeviceCharge> { new() { Key = "hid:1532:00AB:2", Name = "Клавиатура Razer", Kind = DeviceKind.Keyboard, Percent = 99, Hw = "1532:00AB" } });
            yield return ("Razer: мышь по проводу и её приёмник, клавиатура по проводу и на приёмнике мыши — по одной строке",
                          tidy.Count == 2 && tidy.All(d => d.Known) && tidy.Any(d => d.Hw == "1532:00AA") && tidy.Any(d => d.Hw == "1532:0292"));
            yield return ("Razer: «не поддерживается» на первом месте — спрашиваются номера со старшим битом (старые модели)",
                          RazerSlots((t, c) => (t & 0x80) == 0 ? (0x05, 0) : (0x02, 255), false, false, out byte used, out _).Main.Percent == 100 && used == 0xFF);
        }

        // По HeadsetControl
        yield return ("GameBuds: левый 80 %, правый 60 % вне кейса → 60 %; оба в кейсе — не на связи",
                      GameBuds(new byte[] { 0, 0xB0, 0, 0, 3, 3, 80, 60 }).Percent == 60 && GameBuds(new byte[] { 0, 0xB0, 0, 0, 2, 2, 80, 60 }).Asleep);
        yield return ("MCHOSE / FIFINE: 55 65 47 02 → 71 %; FIFINE 1A — нет связи, 03 — заряжается",
                      Mchose(new byte[] { 0x55, 0x65, 71, 2 }).Percent == 71 && Fifine(new byte[] { 0x55, 0x65, 50, 0x1A }).Asleep
                      && Fifine(new byte[] { 0x55, 0x65, 50, 0x03 }) is { Percent: 50, Charging: true });
        var iq = InzoneRequest(2);
        yield return ("INZONE: запрос с номером 2 оканчивается 02 00 A1", iq.Length == 14 && iq[11] == 2 && iq[12] == 0 && iq[13] == 0xA1);
        var ir = new byte[16]; ir[0] = 2; ir[2] = 4; ir[3] = 0xFF; ir[6] = 0x96; ir[7] = 0xC3; ir[8] = 0x10; ir[9] = 4; ir[10] = 0x10; ir[11] = 2; ir[13] = 1; ir[14] = 64;
        yield return ("INZONE: ответ на свой номер — 64 %, заряжается; на чужой — нет", InzoneReplyFits(ir, 2) && InzoneParse(ir) is { Percent: 64, Charging: true } && !InzoneReplyFits(ir, 3));
        yield return ("ASTRO A50: [6] 90 %, на базе", AstroA50(new byte[] { 2, 0x0C, 6, 0, 6, 0, 90, 0, 1 }) is { Percent: 90, Charging: true });
        var cf = CompxFrame(0x04);
        yield return ("Compx: запрос заряда 08 04 … 49, связи 08 03 … 4A", cf.Length == 17 && cf[16] == 0x49 && CompxFrame(0x03)[16] == 0x4A);
        var cr = new byte[17]; cr[0] = 8; cr[1] = 4; cr[6] = 77; cr[7] = 1; cr[16] = CompxSum(cr);
        var cl = new byte[17]; cl[0] = 8; cl[1] = 3; cl[6] = 1; cl[16] = CompxSum(cl);
        var cOff = (byte[])cl.Clone(); cOff[6] = 0; cOff[16] = CompxSum(cOff);
        yield return ("Compx: 77 %, на проводе; мышь не на связи — спит; неверная сумма — не ответ",
                      CompxParse(cl, cr) is { Percent: 77, Charging: true } && CompxParse(cOff, cr).Asleep && !CompxFits(new byte[17] { 8, 4, 0, 0, 0, 0, 77, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, 4));
        byte[] Dm(params byte[] x) { var b = new byte[21]; x.CopyTo(b, 0); return b; }
        var db = Dm(0x51, 0x03, 0x06, 0x8A, 0x24, 0x18, 0xFF, 0x01);
        var di = Dm(0x51, 0x06, 0x01, 0x00, 0x8A, 0x24, 0x12, 0xFF, 0x09, 0x02, 0x00, 76);
        yield return ("Darmoshark: связь — только своей мыши и только когда она не спит", DarmosharkLinked(db, 0xFF18) && !DarmosharkLinked(db, 0xFF12) && !DarmosharkLinked(null, 0xFF18)
                      && !DarmosharkLinked(Dm(0x51, 0x03, 0x06, 0x8A, 0x24, 0x18, 0xFF, 0x00), 0xFF18));
        yield return ("Darmoshark: 76 %; чужая мышь, прошлый ответ, 101 % — не показывается", DarmosharkParse(di, 0xFF12) is { Percent: 76, Charging: null }
                      && DarmosharkParse(di, 0xFF18).Percent == null && DarmosharkParse(db, 0xFF18).Percent == null
                      && DarmosharkParse(Dm(0x51, 0x06, 0x01, 0x00, 0x8A, 0x24, 0x12, 0xFF, 0x09, 0x02, 0x00, 101), 0xFF12).Percent == null);
        // По BatteryHub (25.11.2026)
        var v9 = new byte[64]; new byte[] { 0x55, 0xAA, 0x01, 0x01, 0x03, 0x00, 0x01, 0x0B, 0x01, 0xD0 }.CopyTo(v9, 0); for (int i = 3; i < 10; i++) v9[10] ^= v9[i];
        yield return ("Cloud III S: 64 %, FF — выключена", Cloud3S(new byte[] { 0x0C, 2, 3, 1, 0, 6, 64 }).Percent == 64 && Cloud3S(new byte[] { 0x0C, 2, 3, 1, 0, 6, 0xFF }).Asleep);
        yield return ("MCHOSE V9 Pro 2: 80 %, заряжается; чужая сумма — не ответ", MchoseV9Pro2Fits(v9) && MchoseV9Pro2(v9) is { Percent: 80, Charging: true } && !MchoseV9Pro2Fits(v9.Select((b, i) => i == 10 ? (byte)(b + 1) : b).ToArray()));
        var mm = Enumerable.Repeat((byte)0xFF, 65).ToArray(); mm[0] = 0x12; mm[1] = 0xF9; byte[] pl = { 0x53, 0x52, 0, 0, 0, 0, 0, 0, 9, 71, 0 }; for (int i = 0; i < 11; i++) mm[2 + i] = (byte)(pl[i] ^ 0xFF);
        var ms = Enumerable.Repeat((byte)0xFF, 65).ToArray(); ms[0] = 0x12; ms[1] = 0xF9;
        yield return ("MCHOSE мышь: 71 %; пустой ответ (спит) и чужой производитель — нет", MchoseMouseParse(mm, 0x12, 0x5253) is { Percent: 71, Charging: false } && MchoseMouseParse(ms, 0x12, 0x5253) == null && MchoseMouseParse(mm, 0x12, 0x3837) == null);
        var mi = new byte[64]; mi[0] = 0x4D; mi[1] = 1; mi[2] = 0xFF; mi[3] = 14; mi[5] = 9; mi[8] = 0x37; mi[9] = 0x38; mi[18] = 2; mi[20] = 55; for (int i = 2; i <= 21; i++) mi[22] ^= mi[i];
        var mq = MchoseInfoRequest();
        yield return ("MCHOSE новые: запрос с XOR, 55 %; короткий ответ — не на связи", mq[8] == (0x01 ^ 0x09) && MchoseInfo(mi) is { Percent: 55, Charging: false } && MchoseInfo(new byte[64] .Select((b, i) => i == 3 ? (byte)1 : b).ToArray()).Asleep);
        yield return ("AJ139 / G3: AA 30, 66 %, питание", Frame55Fits(new byte[] { 0, 0xAA, 0x30, 0, 0, 0, 0, 0, 0, 66, 1, 0 }) && Frame55(new byte[] { 0, 0xAA, 0x30, 0, 0, 0, 0, 0, 0, 66, 1, 0 }) is { Percent: 66, Charging: true });
        yield return ("ATK NANO: сумма байт 2…63", AtkNanoRequest(0x07)[1] == (byte)(0x72 + 0x02 + 0x01 + 0x07 + 0x01));
        yield return ("Attack Shark: 87 %; X6 считает десятками; кадр связи — не заряд", AttackSharkParse(new byte[] { 3, 0x55, 0x40, 1, 87 }, 0xFA60) is { Percent: 87, Charging: false }
                      && AttackSharkParse(new byte[] { 3, 0x10, 0x40, 3, 9 }, 0xFA60) is { Percent: 90, Charging: true, Approx: true } && !AttackSharkFits(new byte[] { 3, 0x55, 0x01, 0, 0 }));
        yield return ("Redragon: 05 90 11 60 → 96 %… и только с меткой 11", RedragonSw(new byte[] { 5, 0x90, 0x11, 96 }).Percent == 96 && RedragonSw(new byte[] { 5, 0x90, 0x00, 96 }).Asleep);
        yield return ("Areson: 7 из 10 → 70 %, примерно", Areson(new byte[] { 9, 4, 0, 0, 0, 2, 7, 1, 0 }) is { Percent: 70, Charging: true, Approx: true });
        yield return ("Raigor: кусок 94 и сообщение 67", Raigor(new byte[] { 0xB5, 5, 0x94, 4, 1, 1, 42, 0 }).Percent == 42 && Raigor(new byte[] { 0xB5, 0x67, 0, 0, 0, 0, 1, 43 }).Percent == 43 && Raigor(new byte[] { 0xB5, 5, 0x90, 4, 1, 1, 42, 0 }).Asleep);
        var ak = new byte[20]; ak[0] = 0x13; ak[1] = 0x4A; ak[2] = 1; ak[5] = 77; ak[6] = 0x10; ak[19] = (byte)ak.Take(19).Sum(b => b);
        yield return ("AULA клавиатура: 77 %, на проводе; эхо запроса — не ответ", AulaKeyboardParse(ak) is { Percent: 77, Charging: true } && AulaKeyboardParse(AulaKeyboardRequest(1)).Asleep && AulaKeyboardRequest(1)[19] == 0x5E);
        yield return ("Evision: только известные клавиатуры, ответ на свой номер", EvisionKind("VGN S99 2.4G Dongle") == true && EvisionKind("ATK V75X") == false && EvisionKind("Some Keyboard") == null
                      && EvisionFits(new byte[] { 4, 7, 0, 0x1A, 0, 0, 0, 0, 50, 1 }, 7) && !EvisionFits(new byte[] { 4, 8, 0, 0x1A, 0, 0, 0, 0, 50, 1 }, 7));
        yield return ("Machenike: 61 %; мышь не на связи — не ответ", Machenike(new byte[] { 0x51, 6, 0, 0, 0x8A, 0x24, 0x4E, 0xFF, 0, 0, 0x09, 61, 0 }, false).Percent == 61 && Machenike(new byte[] { 0x51, 6, 0, 0, 0x8A, 0x24, 0x4E, 0xFF, 0, 0, 0x01, 61, 0 }, false).Asleep);
        var pq = PiaoRequest(0x4F, 0x81);
        yield return ("PIAO: сумма запроса, 4F и 81 в ответе", pq[1] == 0x20 && PiaoData(new byte[] { 3, 0x50, 0, 2, 0, 0x4F, 0, 70 }, 0x4F, 0x81) == 70 && PiaoData(new byte[] { 3, 0x50, 0, 2, 0, 0x81, 71, 0 }, 0x4F, 0x81) == 71 && PiaoData(new byte[] { 3, 0x50, 2, 2, 0, 0x4F, 0, 70 }, 0x4F, 0x81) == null);
        var bq = new byte[64]; new byte[] { 2, 2, 0x60, 0, 0, 0, 5, 0, 0x80, 0x80, 0x21, 1, 1, 88 }.CopyTo(bq, 0); for (int i = 1; i < 62; i++) bq[62] ^= bq[i];
        yield return ("Barracuda X Chroma: контрольный XOR запроса и ответа", BarracudaRequest(0x21)[62] == (0x02 ^ 0x60 ^ 0x04 ^ 0x80 ^ 0x21) && BarracudaFits(bq, 0x21) && !BarracudaFits(bq, 0x2A));
        yield return ("ROCCAT: 3800 мВ → 60 %, примерно; на зарядке — без процента", Roccat(new byte[] { 0, 0x8A, 0x83, 6, 2, 3, 0, 0xD8, 0x0E, 0, 0, 0 }) is { Percent: 60, Approx: true } && Roccat(new byte[] { 0, 0x8A, 0x83, 6, 2, 6, 0, 0xD8, 0x0E, 0, 0, 1 }) is { Percent: null, Charging: true });
        yield return ("Flydigi Apex 6: 7 → 70 %, заряжается; чужая модель — нет", Flydigi(new byte[] { 0, 0x5A, 0xA5, 1, 0, 0, 149, 1, 0, 0, 0, 0, 0x17 }) is { Percent: 70, Charging: true } && Flydigi(new byte[] { 0, 0x5A, 0xA5, 1, 0, 0, 10, 1, 0, 0, 0, 0, 0x17 }).Asleep);
        yield return ("Rongyuan: мышь 45 %, клавиатура не на связи; обе спят — нет", Rongyuan(new byte[] { 0, 1, 90, 45, 1, 0, 1 }).Percent == 45 && Rongyuan(new byte[] { 0, 1, 90, 45, 0, 1, 1 }).Percent == 90 && Rongyuan(new byte[] { 0, 1, 90, 45, 1, 1, 1 }).Asleep);
        yield return ("Sonix и фикс-смещения: 0 % — выключена", SonixRequest()[32] == 0x21 && PercentAt(new byte[] { 0, 0x20, 1, 0, 0 }, 4, -1).Asleep && PercentAt(new byte[] { 0, 0x20, 1, 0, 83 }, 4, -1).Percent == 83);
        yield return ("BlackShark V3 X: XOR байтов 3…60", BlackSharkV3XRequest(0x41, 0x80)[62] == (0x02 ^ 0x07 ^ 0x80));
        yield return ("Zowie DW: 3,89 В → 50 %, примерно; 0 — не на связи", ZowieDw(new byte[] { 9, 0x01, 0x85, 0, 0xC8 }) is { Percent: 50, Approx: true } && ZowieDw(new byte[] { 9, 0, 0, 0, 0xC8 }).Asleep);
        var gl = new byte[65]; gl[1] = 0xAA; gl[2] = 5; gl[5] = 56; gl[41] = 0x80 | 64; gl[4] = (byte)gl.Skip(5).Sum(b => b);
        yield return ("MCHOSE клавиатура: 64 %, заряжается; неверная сумма — не ответ", MchoseGlw(gl) is { Percent: 64, Charging: true } && MchoseGlw(gl.Select((b, i) => i == 4 ? (byte)(b + 1) : b).ToArray()).Asleep);
        // 1.6.1: Gembird KB-G680 на том же номере 320F:5088 спрашивается своим протоколом (по названию), а клавиатура с другим
        // названием по-прежнему не спрашивается и остаётся незнакомой (Knows смотрит только протоколы без проверки названия).
        yield return ("приёмник с общим номером: чужая клавиатура остаётся незнакомой, Gembird — только по названию",
                      !Knows(0x320F, 0x5088) && Knows(0x1D57, 0xFA60) && Knows(0x3151, 0x402D)
                      && EvisionGembird("Gembird KB-G680 2.4G") && EvisionGembird("KB-G680") && !EvisionGembird("Some Keyboard") && !EvisionGembird(null)
                      && EvisionKind("Gembird KB-G680") == null && P("evision-gembird").ProductOk("KB-G680 2.4G") && !P("evision-gembird").ProductOk("Wireless Gaming Keyboard"));
        // 1.6.1: новые непроверенные модели из бота — в своих семействах, Tested не стоит.
        yield return ("непроверенные из бота: R82HE (Rongyuan), VGN F503 (Compx), WLmouse A863, 2.4G Mouse 248A:FF43",
                      Knows(0x3151, 0x502D) && Knows(0x3554, 0xF503) && Knows(0x36A7, 0xA863) && Knows(0x248A, 0xFF43)
                      && new[] { "compx-vgn", "wlmouse", "darmoshark-ff43", "evision-gembird", "rongyuan-3151" }.All(id => !P(id).Tested));
        // 1.6.1, бот 07–09.12: Gaming KB 258A:0150 (AULA «BY»), гарнитуры VXE V1 и IO Graphite 2 Pro (FF90, как FIFINE) — непроверенные.
        var kbCol = new DeviceBattery.HidIface { Vid = 0x258A, Pid = 0x0150, UsagePage = 0xFF02, Usage = 0x0002, InLen = 20, OutLen = 20, Path = @"\\?\hid#vid_258a&pid_0150&mi_02&col03#x" };
        var kbOther = new DeviceBattery.HidIface { Vid = 0x258A, Pid = 0x0150, UsagePage = 0xFF02, Usage = 0x0001, InLen = 4, Path = @"\\?\hid#vid_258a&pid_0150&mi_02&col04#x" };
        var vxeCol = new DeviceBattery.HidIface { Vid = 0x10D6, Pid = 0x0016, UsagePage = 0xFF90, Usage = 0x0001, InLen = 64, OutLen = 64, Path = @"\\?\hid#vid_10d6&pid_0016&mi_03&col02#x" };
        var g435 = new DeviceBattery.HidIface { Vid = 0x4C4A, Pid = 0x4155, UsagePage = 0x000C, Usage = 0x0001, InLen = 3, Path = @"\\?\hid#vid_4c4a&pid_4155&mi_03#x" };
        yield return ("непроверенные из бота 07–09.12: 258A:0150, VXE V1, IO 4C4A:4155 — свои коллекции; кнопки громкости «G435» не спрашиваются",
                      Knows(0x258A, 0x0150) && Knows(0x10D6, 0x0016) && Knows(0x4C4A, 0x4155)
                      && P("aula-kb-258a").Matches(kbCol) && !P("aula-kb-258a").Matches(kbOther) && P("ff90-vxe").Matches(vxeCol) && !P("ff90-4c4a").Matches(g435)
                      && new[] { "aula-kb-258a", "ff90-vxe", "ff90-4c4a" }.All(id => !P(id).Tested));
        var vgnCol = new DeviceBattery.HidIface { Vid = 0x3554, Pid = 0xF503, UsagePage = 0xFF02, Usage = 0x0002, InLen = 17, OutLen = 17, Path = @"\\?\hid#vid_3554&pid_f503&mi_02&col05#x" };
        var wlCol = new DeviceBattery.HidIface { Vid = 0x36A7, Pid = 0xA863, UsagePage = 0xFFFF, Usage = 0x0000, FeatLen = 65, Path = @"\\?\hid#vid_36a7&pid_a863&mi_01&col03#x" };
        var dsCol = new DeviceBattery.HidIface { Vid = 0x248A, Pid = 0xFF43, UsagePage = 0x008C, Usage = 0x0001, InLen = 33, OutLen = 33, FeatLen = 1001, Path = @"\\?\hid#vid_248a&pid_ff43&mi_01#x" };
        yield return ("коллекции из присланных кодов подходят: VGN FF02/0002 17/17, WLmouse FFFF/0000 0/0/65, 248A:FF43 008C/0001",
                      P("compx-vgn").Matches(vgnCol) && P("wlmouse").Matches(wlCol) && P("darmoshark-ff43").Matches(dsCol) && !P("darmoshark").Matches(dsCol));
        yield return ("Darmoshark FF43: номер мыши — из ответа о связи; не на связи, чужой производитель, пустой номер — нет",
                      DarmosharkBondMouse(db) == 0xFF18 && DarmosharkBondMouse(Dm(0x51, 0x03, 0x06, 0x8A, 0x24, 0x18, 0xFF, 0x00)) == -1
                      && DarmosharkBondMouse(Dm(0x51, 0x03, 0x06, 0x8B, 0x24, 0x18, 0xFF, 0x01)) == -1 && DarmosharkBondMouse(Dm(0x51, 0x03, 0x06, 0x8A, 0x24, 0x00, 0x00, 0x01)) == -1
                      && DarmosharkBondMouse(null) == -1);
        yield return ($"протоколов {Protocols.Count}, моделей {Protocols.Sum(x => x.Models?.Length ?? 0)}; номера не повторяются в одинаковых коллекциях",
                      Protocols.Where(x => x.Models != null && x.ProductOk == null).SelectMany(x => x.Models.Select(m => (x.Vid, m.Pid, x.Page, x.Usage, x.Mi))).GroupBy(x => x).All(g => g.Count() == 1));
        yield return ("Razer: пауза 400 мс у Atheris, 60 мс у остальных", RazerWait(0x0062) == 400 && RazerWait(0x00B6) == 60);
        yield return ("Jabra: [8] 45 %, бит зарядки; FE — отказ", Jabra(new byte[] { 5, 4, 0, 7, 0xC0, 0x46, 0, 1, 45 }) is { Percent: 45, Charging: true }
                      && Jabra(new byte[] { 5, 4, 0, 7, 0xC0, 0xFE, 0xF3, 0, 0 }).Asleep);
    }
}
