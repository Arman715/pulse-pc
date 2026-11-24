using System.Windows;

namespace PulsePC.Blueprint;

internal static partial class Scenes
{
    /// <summary>
    /// Материнская плата ATX 305×244, разнесённый вид: плата с сокетом, слотами, разъёмами и мелочью остаётся на месте,
    /// радиаторы VRM, кожух задней панели, радиатор M.2 и радиатор чипсета поднимаются над своими местами.
    /// Плата лежит: X — ширина 244 (задняя панель при x = 0), Z — высота 305 (верхний край при z = 0, слоты PCIe ближе к зрителю), Y — вверх.
    /// Выноски: board.socket, board.ram, board.pcie, board.bios — на плате; board.vrm, board.io, board.m2, board.chipset — на поднятых деталях.
    /// </summary>
    private static Model Board()
    {
        var d = new Draft(30, 35.26);
        int L0 = 0;                                  // плата со всем, что на ней распаяно
        // Подъёмы подобраны так, чтобы поднятая деталь не закрывала на рисунке сокет, слоты и память:
        // всё, что у задней панели, уходит вверх и наружу (влево), радиаторы в середине платы — невысоко.
        int Lv = d.NewLayer(P(0, 52, 0));            // верхний радиатор VRM
        int Lv2 = d.NewLayer(P(-44, 46, 0));         // левый радиатор VRM: вверх и наружу
        int Lio = d.NewLayer(P(-66, 50, 0));         // кожух задней панели: дальше наружу
        int Lc = d.NewLayer(P(0, 28, 0));            // радиатор чипсета
        int Lm = d.NewLayer(P(-10, 38, 0));          // радиатор M.2: вверх и чуть влево, мимо чипсета

        // ═════════ плата ═════════
        d.Layer = L0; d.Group = 0;
        var pcb = d.Box(P(0, -1.6, 0), P(244, 0, 305));
        var top = pcb.Top;                           // u = X, v = Z
        d.Batch(() =>
        {
            // крепёжные отверстия ATX
            foreach (var (x, z) in new[] { (6.0, 6.0), (157.0, 6.0), (238.0, 6.0), (6.0, 165.0), (157.0, 178.0), (238.0, 180.0), (6.0, 298.0), (157.0, 298.0), (238.0, 298.0) })
            {
                d.CircleOn(top, x, z, 3.6, Shade.Side2, Ink.Detail, 20);
                d.CircleOn(top, x, z, 1.7, Shade.Recess, Ink.Fine, 14);
            }
            // отверстия крепления кулера вокруг сокета
            foreach (var (x, z) in new[] { (69.0, 36.0), (147.0, 36.0), (69.0, 114.0), (147.0, 114.0) })
            {
                d.CircleOn(top, x, z, 3.2, Shade.Side2, Ink.Detail, 18);
                d.CircleOn(top, x, z, 1.6, Shade.Recess, Ink.Fine, 12);
            }
            // дорожки: сокет → память, сокет → PCIe, чипсет → SATA и слоты
            for (int i = 0; i < 8; i++) d.PathOn(top, new[] { Q(139, 52 + i * 2.4), Q(150, 52 + i * 2.4), Q(158, 46 + i * 2.4), Q(166, 46 + i * 2.4) }, Ink.Fine);
            for (int i = 0; i < 4; i++) d.PathOn(top, new[] { Q(74, 104 + i * 1.6), Q(60 - i * 1.0, 104 + i * 1.6), Q(52 - i * 1.0, 112 + i * 1.6), Q(52 - i * 1.0, 150) }, Ink.Fine);
            for (int i = 0; i < 6; i++) d.PathOn(top, new[] { Q(40 + i * 2.2, 152), Q(40 + i * 2.2, 170), Q(50 + i * 2.2, 180), Q(54 + i * 2.2, 180) }, Ink.Fine);
            for (int i = 0; i < 5; i++) d.PathOn(top, new[] { Q(214, 214 + i * 2.6), Q(220, 214 + i * 2.6), Q(226, 210 + i * 2.6) }, Ink.Fine);
            for (int i = 0; i < 6; i++) d.PathOn(top, new[] { Q(96, 232 + i * 2.2), Q(150, 232 + i * 2.2), Q(158, 226 + i * 2.2), Q(162, 226 + i * 2.2) }, Ink.Fine);
            for (int i = 0; i < 4; i++) d.PathOn(top, new[] { Q(178, 186 + i * 2.4), Q(200, 186 + i * 2.4), Q(206, 180 + i * 2.4), Q(224, 180 + i * 2.4) }, Ink.Fine);
            for (int i = 0; i < 5; i++) d.PathOn(top, new[] { Q(92 + i * 2.2, 140), Q(92 + i * 2.2, 152), Q(96 + i * 2.2, 156) }, Ink.Fine);
            // разделительная линия аудиотракта
            d.PathOn(top, new[] { Q(4, 242), Q(48, 242), Q(48, 270), Q(40, 288), Q(4, 288) }, Ink.Fine);
            // метки длины 2242 / 2260 для накопителя в пустом слоте M2_1
            foreach (double x in new[] { 109.0, 127.0 }) d.CircleOn(top, x, 135, 2.2, Shade.None, Ink.Fine, 14);
        });
        // шелкография
        d.TextOn(top, "CPU_PWR1", 32, 9, 2.0, fine: true);
        d.TextOn(top, "CPU_FAN", 206, 11.2, 1.8, fine: true);
        d.TextOn(top, "LGA1700", 100, 40.2, 2.2, fine: true);
        d.TextOn(top, "ATX_PWR1", 206, 56, 2.0, fine: true);
        foreach (var (s, x) in new[] { ("A1", 168.0), ("A2", 177.5), ("B1", 187.0), ("B2", 196.5) }) d.TextOn(top, s, x, 166, 2.2, center: true, fine: true);
        d.TextOn(top, "M2_1", 151, 138.5, 2.0, fine: true);
        d.TextOn(top, "PCI_E1", 88, 156.6, 2.2, fine: true);
        d.TextOn(top, "PCI_E2", 88, 184.6, 2.2, fine: true);
        d.TextOn(top, "PCI_E3", 88, 217.6, 2.2, fine: true);
        d.TextOn(top, "PCI_E4", 88, 251.4, 2.2, fine: true);
        d.TextOn(top, "M2_2", 52, 262.6, 2.0, fine: true);
        d.TextOn(top, "42", 107, 140.4, 1.6, fine: true);
        d.TextOn(top, "60", 125, 140.4, 1.6, fine: true);
        d.TextOn(top, "80", 145, 141.6, 1.6, fine: true);
        d.TextOn(top, "SATA1-4", 226, 209.4, 2.0, fine: true);
        d.TextOn(top, "BIOS", 177, 268, 2.2, fine: true);
        d.TextOn(top, "BAT1", 231, 262.5, 2.0, fine: true);
        d.TextOn(top, "JFP1", 200, 287.4, 1.8, fine: true);
        d.TextOn(top, "JUSB1", 162, 287.4, 1.8, fine: true);
        d.TextOn(top, "JAUD1", 14, 287.4, 1.8, fine: true);
        d.TextOn(top, BlueprintLabels.Board, 92, 176, 4.2, bold: true, fine: true);

        // ═════════ детали на плате ═════════
        d.NextGroup();
        d.Sorted(() =>
        {
            // разъёмы задней панели (под кожухом)
            foreach (var p in IoPorts)
            {
                var b = d.Box(P(-2, 0, p.Z0), P(-2 + p.Len, p.H, p.Z0 + p.W), ink: Ink.Detail);
                d.Batch(() => IoCutouts(d, b.Left, p.Kind, 0));
                d.LinesOn(b.Top, 2, 2, p.Len - 4, p.W - 4, 3, false, Ink.Fine);
            }
            // VRM слева: ключи под радиатором и дроссели
            for (int i = 0; i < 8; i++)
            {
                Chip(d, 38.5, 31.5 + i * 12, 6, 7, 0, 1.0, null, dot: false);
                Choke(d, 47, 30.5 + i * 12, 0, 9, 6, i % 2 == 0 ? "R22" : null);
            }
            // VRM сверху
            for (int i = 0; i < 7; i++)
            {
                Chip(d, 63 + i * 12.6, 7, 7, 6, 0, 1.0, null, dot: false);
                Choke(d, 62 + i * 12.6, 16, 0, 9, 6, i % 2 == 0 ? "R22" : null);
            }
            for (int i = 0; i < 5; i++) Cap(d, 64, 44 + i * 14, 0, 3, 8);
            for (int i = 0; i < 5; i++) Cap(d, 84 + i * 12, 32, 0, 3, 8);
            Chip(d, 154, 116, 6, 6, 0, 0.9, null);                          // контроллер питания
            Smd(d, 82, 106, 0, 10, 5.5, 0, 1.6, 0.8);
            Smd(d, 154, 78, 0, 8, 0, 4, 0.8, 1.6);

            // 8-контактный питания процессора
            var eps = d.Box(P(8, 0, 1), P(30, 12, 11));
            d.Batch(() =>
            {
                for (int r = 0; r < 2; r++)
                    for (int c = 0; c < 4; c++)
                        d.RoundRectOn(eps.Top, 1.4 + c * 5.2, 1.0 + r * 4.4, 3.6, 3.6, 0.6, Shade.Recess, Ink.Fine);
                d.RectOn(eps.Front, 8, 3, 6, 6, Shade.Side2, Ink.Fine);
            });
            // разъёмы вентиляторов
            foreach (double x in new[] { 205.0, 219.0 }) PinHeader(d, x, 2, 1, 4, 6.0);

            // слоты памяти ×4 с защёлками
            foreach (double xc in new[] { 168.0, 177.5, 187.0, 196.5 }) DimmSlot(d, xc, 12, 156);

            // 24-контактный питания и колодки у правого края
            var atx = d.Box(P(228, 0, 58), P(240, 12, 122));
            d.Batch(() =>
            {
                for (int r = 0; r < 12; r++)
                    for (int c = 0; c < 2; c++)
                        d.RoundRectOn(atx.Top, 1.6 + c * 5.2, 4 + r * 4.8, 3.6, 3.6, 0.6, Shade.Recess, Ink.Fine);
                d.LinesOn(atx.Left, 3, 2, 58, 8, 4.8, false, Ink.Fine);
            });
            var usb3 = d.Box(P(227, 0, 132), P(239, 9, 154));
            d.Batch(() =>
            {
                d.RectOn(usb3.Top, 2, 2, 8, 18, Shade.Recess, Ink.Fine);
                for (int r = 0; r < 7; r++) for (int c = 0; c < 2; c++) d.RectOn(usb3.Top, 3.3 + c * 4, 3.4 + r * 2.4, 1.2, 1.2, Shade.Dark, Ink.Fine);
            });
            var usbc = d.Box(P(212, 0, 133), P(221, 7, 141), ink: Ink.Detail);
            d.RoundRectOn(usbc.Top, 1.5, 2.2, 6, 3.6, 1.6, Shade.Recess, Ink.Fine);
            // SATA ×4
            for (int i = 0; i < 4; i++)
            {
                var s = d.Box(P(227, 0, 212 + i * 11), P(240, 9, 220 + i * 11));
                d.Batch(() =>
                {
                    d.RectOn(s.Top, 1.5, 2.6, 10, 1.8, Shade.Recess, Ink.Fine);
                    d.RectOn(s.Top, 9.7, 2.6, 1.8, 3.6, Shade.Recess, Ink.Fine);
                });
            }

            // слоты PCIe: x16, x1, x16 (x4), x1
            PcieSlot(d, 58, 162, 89, x16: true, latch: true);
            PcieSlot(d, 58, 182.3, 25, x16: false, latch: false);
            PcieSlot(d, 58, 223, 89, x16: false, latch: false);
            PcieSlot(d, 58, 249, 25, x16: false, latch: false);

            // первый M.2 между сокетом и PCI_E1: пустой разъём и стойка под 2280
            M2Socket(d, 67, 135);
            d.Cyl(P(147, 0, 135), P(0, 3, 0), 2.6, 20, capShade: Shade.Side);
            d.CircleOn(d.TopAt(3), 147, 135, 1.2, Shade.Recess, Ink.Fine, 12);

            // чипсет (под радиатором), Super I/O, сетевой контроллер, аудиокодек
            var pch = d.Box(P(174, 0, 208), P(202, 1.0, 234), ink: Ink.Detail);
            d.RectOn(pch.Top, 4, 4, 20, 18, Shade.Side2, Ink.Fine);
            d.TextOn(pch.Top, "PCH", 14, 13, 3.0, center: true, fine: true);
            Chip(d, 165, 172, 12, 12, 0, 1.1, "6687D", 1.6);
            Chip(d, 38, 144, 9, 9, 0, 1.0, "8125B", 1.4);
            Chip(d, 30, 268, 8, 8, 0, 1.0, "ALC", 1.6);
            for (int i = 0; i < 4; i++) Cap(d, 12 + (i % 2) * 10, 254 + (i / 2) * 12, 0, 3.2, 9);
            Smd(d, 182, 172, 0, 5, 3.4, 0, 1.6, 0.8);

            // BIOS в панельке DIP-8
            d.Box(P(184, 0, 258), P(197, 2.0, 270), ink: Ink.Detail);
            var bios = d.Box(P(185.5, 2.0, 260.6), P(195.5, 5.0, 267.4));
            d.CircleOn(bios.Top, 1.4, 1.4, 0.7, Shade.Recess, Ink.Fine, 10);
            d.TextOn(bios.Top, "25Q256", 5, 4.4, 1.6, center: true, fine: true);
            d.Merge(() =>
            {
                for (int i = 0; i < 4; i++)
                {
                    double x = 186.6 + i * 2.54;
                    d.Box(P(x, 0.8, 267.4), P(x + 0.9, 3.4, 268.4), ink: Ink.Fine);
                }
            });
            // батарейка CR2032 в держателе
            d.Cyl(P(214, 0, 270), P(0, 1.6, 0), 11.6, 40, capShade: Shade.Side, ink: Ink.Detail);
            d.Cyl(P(214, 1.6, 270), P(0, 3.2, 0), 10, 40, capShade: Shade.Paper);
            var bt = d.TopAt(4.8);
            d.CircleOn(bt, 214, 270, 8.6, Shade.None, Ink.Fine, 36);
            d.TextOn(bt, "CR2032", 214, 272.4, 2.2, center: true, fine: true);
            d.TextOn(bt, "+", 214, 266.2, 2.6, center: true, fine: true);
            d.Box(P(224.5, 0, 266), P(227, 3.6, 274), ink: Ink.Detail);     // пружинный контакт

            // колодки нижнего края
            PinHeader(d, 14, 291, 2, 5, 2.4);    // аудио передней панели
            PinHeader(d, 162, 291, 2, 5, 2.4);   // USB 2.0
            PinHeader(d, 180, 291, 2, 5, 2.4);
            PinHeader(d, 200, 291, 2, 5, 2.4);   // кнопки и индикаторы
            PinHeader(d, 218, 291, 2, 4, 2.4);
        });
        d.Anchor("board.ram", P(177.5, 7, 112), side: 1);
        d.Anchor("board.pcie", P(122, 11, 162));
        d.Anchor("board.bios", P(190.5, 5.0, 264));

        // ═════════ сокет LGA1700 с рамкой и рычагом ═════════
        d.NextGroup();
        d.Push(P(108, 0, 75));
        var sb = d.Box(P(-31, 0, -27), P(31, 3.2, 27));
        d.Batch(() =>
        {
            d.RectOn(sb.Top, 8, 8.2, 46, 37.6, Shade.Side2, Ink.Detail);
            for (double u = 10; u < 53; u += 1.6) d.LineOn(sb.Top, u, 9.5, u, 44.5, Ink.Fine);
            d.PolyOn(sb.Top, new[] { Q(9, 44.8), Q(13, 44.8), Q(9, 40.8) }, Shade.Dark, Ink.Fine);
        });
        d.Extrude(XZ(3.2, -29, -25, 29, -25, 29, 25, -29, 25), P(0, 1.0, 0), caps: false, ink: Ink.Detail);
        d.PolyHoles(XZ(4.2, -29, -25, 29, -25, 29, 25, -29, 25), new List<IList<V3>> { XZ(4.2, -23.5, -19.5, 23.5, -19.5, 23.5, 19.5, -23.5, 19.5) }, Shade.Paper);
        var ft = d.TopAt(4.2);
        d.Batch(() =>
        {
            d.CircleOn(ft, -26, -22, 1.6, Shade.Side, Ink.Fine, 10);
            d.CircleOn(ft, 26, -22, 1.6, Shade.Side, Ink.Fine, 10);
            d.CircleOn(ft, 26, 22, 1.6, Shade.Side, Ink.Fine, 10);
        });
        d.Box(P(32, 0, -32), P(36, 3.8, -26), ink: Ink.Detail);
        d.Tube(Draft.Rounded(new[] { P(34, 2.4, -29), P(34, 2.4, 30), P(34, 2.4, 34), P(40, 2.4, 36) }, 3), 1.3);
        d.Anchor("board.socket", P(-20, 4.2, 24));
        d.Pop();

        // ═════════ M2_2 у нижнего края с накопителем (под радиатором) ═════════
        d.NextGroup();
        M2Socket(d, 67, 277);
        d.Cyl(P(147, 0, 277), P(0, 3, 0), 2.6, 20, capShade: Shade.Side);
        var nv = BlueprintLabels.Drives.FirstOrDefault(x => x.Kind == DriveKind.Nvme);
        d.Push(P(67, 3.0, 266));
        NvmeStick(d, nv?.Label ?? "");
        d.Pop();

        // ═════════ радиаторы VRM (подняты) ═════════
        d.Layer = Lv;
        d.NextGroup();
        d.Proj(P(58, 6, 5), L0, P(58, 6, 5), Lv);
        d.Proj(P(152, 6, 28), L0, P(152, 6, 28), Lv);
        // верхний: рёбра вдоль X
        d.Box(P(58, 6, 5), P(152, 10, 28));
        for (int i = 0; i < 5; i++)
        {
            double z = 5 + i * 5.2;
            var fin = d.Box(P(58, 10, z), P(152, 30, z + 2.4));
            if (i == 4)
                d.Batch(() =>
                {
                    d.PathOn(fin.Front, new[] { Q(4, 3), Q(90, 3), Q(90, 15), Q(84, 18), Q(10, 18), Q(4, 12) }, Ink.Detail, true);
                    for (int k = 0; k < 9; k++) d.LineOn(fin.Front, 50 + k * 4.2, 5, 56 + k * 4.2, 16, Ink.Fine);
                });
        }
        d.Anchor("board.vrm", P(100, 30, 26.2));
        // левый: рёбра вдоль Z, от дальнего (+X) к ближнему
        d.Layer = Lv2;
        d.NextGroup();
        d.Proj(P(36, 6, 130), L0, P(36, 6, 130), Lv2);
        d.Proj(P(58, 6, 130), L0, P(58, 6, 130), Lv2);
        d.Box(P(36, 6, 30), P(58, 10, 130));
        for (int i = 4; i >= 0; i--)
        {
            double x = 36 + i * 4.9;
            var fin = d.Box(P(x, 10, 30), P(x + 2.4, 30, 130));
            if (i == 0)
                d.Batch(() =>
                {
                    d.PathOn(fin.Left, new[] { Q(4, 3), Q(94, 3), Q(94, 12), Q(88, 18), Q(10, 18), Q(4, 15) }, Ink.Detail, true);
                    for (int k = 0; k < 8; k++) d.LineOn(fin.Left, 8 + k * 4.2, 5, 14 + k * 4.2, 16, Ink.Fine);
                });
        }

        // ═════════ кожух задней панели (поднят) ═════════
        d.Layer = Lio;
        d.NextGroup();
        d.Proj(P(-2, 0, 140), L0, P(-2, 0, 140), Lio);
        d.Proj(P(34, 0, 140), L0, P(34, 0, 140), Lio);
        d.Proj(P(-2, 0, 14), L0, P(-2, 0, 14), Lio);
        var prof = new List<V3> { P(-2, 0, 14), P(34, 0, 14), P(34, 30, 14), P(25, 40, 14), P(-2, 40, 14) };
        d.Extrude(prof, P(0, 0, 126));
        var ioFace = d.MakeFace(P(-2, 0, 14), V3.UZ, V3.UY, -V3.UX);   // u = z − 14, v = y
        d.Batch(() =>
        {
            foreach (var p in IoPorts) IoCutouts(d, ioFace, p.Kind, p.Z0 - 14);
            d.LineOn(ioFace, 0, 37, 126, 37, Ink.Fine);
        });
        var ioTop = d.MakeFace(P(-2, 40, 14), V3.UX, V3.UZ, V3.UY);     // u = x + 2, v = z − 14
        d.Batch(() =>
        {
            d.PathOn(ioTop, new[] { Q(4, 4), Q(23, 4), Q(23, 122), Q(4, 122) }, Ink.Detail, true);
            for (int k = 0; k < 14; k++) d.LineOn(ioTop, 6, 60 + k * 4.2, 21, 66 + k * 4.2, Ink.Fine);
            d.RectOn(ioTop, 7, 10, 13, 40, Shade.Paper, Ink.Detail);
        });
        var ioFront = d.MakeFace(P(-2, 0, 140), V3.UX, V3.UY, V3.UZ);
        d.Batch(() => { for (int k = 0; k < 5; k++) d.LineOn(ioFront, 6 + k * 4.5, 8, 6 + k * 4.5, 32, Ink.Fine); });
        d.Anchor("board.io", P(12, 40, 44));

        // ═════════ радиатор чипсета (поднят) ═════════
        d.Layer = Lc;
        d.NextGroup();
        d.Proj(P(162, 1.0, 246), L0, P(162, 2.0, 246), Lc);
        d.Proj(P(214, 1.0, 246), L0, P(214, 2.0, 246), Lc);
        d.Proj(P(162, 1.0, 196), L0, P(162, 2.0, 196), Lc);
        d.Extrude(XZ(2.0, 166, 196, 210, 196, 214, 200, 214, 242, 210, 246, 166, 246, 162, 242, 162, 200), P(0, 7, 0));
        var ch = d.TopAt(9.0);
        d.Batch(() =>
        {
            d.PathOn(ch, new[] { Q(168, 200), Q(208, 200), Q(210, 202), Q(210, 240), Q(208, 242), Q(168, 242), Q(166, 240), Q(166, 202) }, Ink.Detail, true);
            for (int k = 0; k < 8; k++) d.LineOn(ch, 170 + k * 4.4, 228, 176 + k * 4.4, 238, Ink.Fine);
            d.RectOn(ch, 172, 205, 32, 18, Shade.Paper, Ink.Detail);
        });
        var cf = d.MakeFace(P(166, 2.0, 246), V3.UX, V3.UY, V3.UZ);
        d.LinesOn(cf, 2, 1, 40, 5, 2.5, true, Ink.Fine);
        d.Anchor("board.chipset", P(188, 9.0, 214));

        // ═════════ радиатор M.2 (поднят) ═════════
        d.Layer = Lm;
        d.NextGroup();
        d.Proj(P(70, 5.2, 291), L0, P(70, 5.2, 291), Lm);
        d.Proj(P(152, 5.2, 291), L0, P(152, 5.2, 291), Lm);
        d.Proj(P(70, 5.2, 263), L0, P(70, 5.2, 263), Lm);
        var mh = d.Box(P(70, 5.2, 263), P(152, 8.4, 291));
        d.LineOn(mh.Front, 0, 1.2, 82, 1.2, Ink.Fine);
        d.Sorted(() =>
        {
            for (int i = 0; i < 6; i++)
            {
                double z = 264.6 + i * 4.3;
                var r = d.Box(P(73, 8.4, z), P(138, 11.4, z + 2.0), ink: Ink.Detail);
                d.LineOn(r.Top, 0, 1.0, 65, 1.0, Ink.Fine);
            }
        });
        d.Cyl(P(146, 8.4, 277), P(0, 1.6, 0), 2.9, 28, capShade: Shade.Paper);
        var mscr = d.TopAt(10.0);
        d.LineOn(mscr, 144.6, 277, 147.4, 277, Ink.Detail);
        d.LineOn(mscr, 146, 275.6, 146, 278.4, Ink.Detail);
        d.Anchor("board.m2", P(106, 11.4, 279));

        d.Dimension(P(0, 0, 0), L0, P(244, 0, 305), L0);
        return d.M;
    }

    // ─── задняя панель: состав разъёмов (z0 — начало по Z, w — ширина, len — глубина от края платы, h — высота) ───

    private readonly record struct IoPort(double Z0, double W, double Len, double H, int Kind);

    private static readonly IoPort[] IoPorts =
    {
        new(18, 14, 16, 15, 0),     // USB 2.0 ×2
        new(36, 16, 14, 16, 1),     // HDMI + DisplayPort
        new(56, 14, 17, 15, 0),     // USB 3.2 ×2
        new(76, 16, 22, 32, 3),     // RJ45 над USB ×2
        new(96, 16, 17, 15, 4),     // USB-C + USB-A
        new(114, 6, 10, 26, 5),     // антенны Wi-Fi
        new(122, 16, 20, 35, 6),    // аудио ×3
    };

    /// <summary>Вырезы разъёмов на грани (u — вдоль Z от ub, v — высота от платы).</summary>
    private static void IoCutouts(Draft d, Face f, int kind, double ub)
    {
        void Usb(double v) { d.RectOn(f, ub + 0.8, v, 12.4, 5, Shade.Recess, Ink.Fine); d.RectOn(f, ub + 2.2, v + 2.6, 9.6, 1.3, Shade.Side, Ink.Fine); }
        switch (kind)
        {
            case 0: Usb(2.5); Usb(9.2); break;
            case 1:
                d.PolyOn(f, new[] { Q(ub + 1, 3.8), Q(ub + 2.4, 2.4), Q(ub + 13.6, 2.4), Q(ub + 15, 3.8), Q(ub + 15, 7.6), Q(ub + 1, 7.6) }, Shade.Recess, Ink.Fine);
                d.PolyOn(f, new[] { Q(ub + 1.2, 10), Q(ub + 14.8, 10), Q(ub + 14.8, 14.6), Q(ub + 2.8, 14.6), Q(ub + 1.2, 13) }, Shade.Recess, Ink.Fine);
                break;
            case 3:
                Usb(2.5); Usb(9.2);
                d.PolyOn(f, new[] { Q(ub + 1.5, 17), Q(ub + 14.5, 17), Q(ub + 14.5, 28), Q(ub + 10.5, 28), Q(ub + 10.5, 30), Q(ub + 5.5, 30), Q(ub + 5.5, 28), Q(ub + 1.5, 28) }, Shade.Recess, Ink.Fine);
                d.RectOn(f, ub + 1.6, 28.6, 2.6, 1.6, Shade.Side, Ink.Fine);
                d.RectOn(f, ub + 11.8, 28.6, 2.6, 1.6, Shade.Side, Ink.Fine);
                break;
            case 4:
                d.RoundRectOn(f, ub + 3.4, 3.2, 9.2, 3.4, 1.6, Shade.Recess, Ink.Fine);
                Usb(9.2);
                break;
            case 5:
                foreach (double v in new[] { 7.0, 19.0 })
                {
                    d.CircleOn(f, ub + 3, v, 2.6, Shade.Side, Ink.Fine, 16);
                    d.CircleOn(f, ub + 3, v, 1.0, Shade.Recess, Ink.Fine, 10);
                }
                break;
            case 6:
                foreach (double v in new[] { 7.0, 17.5, 28.0 })
                {
                    d.CircleOn(f, ub + 8, v, 3.6, Shade.Side, Ink.Fine, 20);
                    d.CircleOn(f, ub + 8, v, 1.7, Shade.Recess, Ink.Fine, 14);
                }
                break;
        }
    }

    /// <summary>Слот DIMM вдоль Z: корпус с прорезью и ключом, защёлки на концах. xc — середина по X.</summary>
    private static void DimmSlot(Draft d, double xc, double z0, double z1)
    {
        d.Box(P(xc - 3.6, 0, z0 - 5), P(xc + 3.6, 11, z0), ink: Ink.Detail);
        var s = d.Box(P(xc - 3.2, 0, z0), P(xc + 3.2, 7, z1));
        double len = z1 - z0, key = len * 0.55;
        d.Batch(() =>
        {
            d.RectOn(s.Top, 2.4, 1.2, 1.6, key - 2, Shade.Recess, Ink.Fine);
            d.RectOn(s.Top, 2.4, key + 0.8, 1.6, len - key - 2, Shade.Recess, Ink.Fine);
            d.LineOn(s.Left, 1, 2, len - 1, 2, Ink.Fine);
        });
        var l = d.Box(P(xc - 3.6, 0, z1), P(xc + 3.6, 11, z1 + 5), ink: Ink.Detail);
        d.LineOn(l.Front, 1.4, 8, 5.8, 8, Ink.Fine);
    }

    /// <summary>Слот PCIe вдоль X от x0, середина по Z — zc. x16 — с металлическим усилением; latch — защёлка на конце.</summary>
    private static void PcieSlot(Draft d, double x0, double zc, double len, bool x16, bool latch)
    {
        double hw = x16 ? 4.2 : 3.75, h = 11;
        var s = d.Box(P(x0, 0, zc - hw), P(x0 + len, h, zc + hw));
        d.Batch(() =>
        {
            d.RectOn(s.Top, 1.4, hw - 0.85, 9.6, 1.7, Shade.Recess, Ink.Fine);
            d.RectOn(s.Top, 13.2, hw - 0.85, len - 14.6, 1.7, Shade.Recess, Ink.Fine);
            if (x16)
            {
                d.PathOn(s.Top, new[] { Q(0.7, 0.7), Q(len - 0.7, 0.7), Q(len - 0.7, 2 * hw - 0.7), Q(0.7, 2 * hw - 0.7) }, Ink.Fine, true);
                d.LineOn(s.Front, 0.7, h - 1.2, len - 0.7, h - 1.2, Ink.Fine);
                d.LineOn(s.Left, 0.7, h - 1.2, 2 * hw - 0.7, h - 1.2, Ink.Fine);
            }
            d.LineOn(s.Front, 0, 1.4, len, 1.4, Ink.Fine);
        });
        if (!latch) return;
        var l = d.Box(P(x0 + len, 0, zc - 3.2), P(x0 + len + 7, 12.5, zc + 3.2), ink: Ink.Detail);
        d.LineOn(l.Front, 1, 9.5, 6, 11.5, Ink.Fine);
    }

    /// <summary>Разъём M.2 на плате: карта вставляется вдоль +X от x0, середина по Z — zc.</summary>
    private static void M2Socket(Draft d, double x0, double zc)
    {
        var s = d.Box(P(x0 - 9, 0, zc - 12.5), P(x0 + 1.5, 5.2, zc + 12.5));
        d.Batch(() =>
        {
            d.RectOn(s.Right, 1.5, 2.4, 22, 1.4, Shade.Dark, Ink.Fine);
            for (double u = 2; u < 24; u += 1.0) d.LineOn(s.Top, 2, u, 9, u, Ink.Fine);
        });
    }

    /// <summary>Штыревая колодка: пластиковое основание и ряды штырей (шаг 2,54) на верхней грани.</summary>
    private static void PinHeader(Draft d, double x, double z, int rows, int cols, double h)
    {
        double w = cols * 2.54 + 0.6, dp = rows * 2.54 + 0.6;
        var b = d.Box(P(x, 0, z), P(x + w, h, z + dp), ink: Ink.Detail);
        d.Batch(() =>
        {
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    d.RectOn(b.Top, 0.8 + c * 2.54, 0.8 + r * 2.54, 1.0, 1.0, Shade.Dark, Ink.Fine);
        });
    }
}
