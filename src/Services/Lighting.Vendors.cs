using System.Text;

namespace PulsePC.Services;

/// <summary>
/// Подсветка других марок (1.6) — по описаниям протоколов OpenRGB (GPL-2.0-or-later, коммит 8308054e) и Solaar.
/// Ни одна из этих моделей в «Пульс ПК» на настоящем устройстве не проверялась: перед первым изменением раздел предупреждает.
/// Общие правила — как у MSI: только эффекты самого устройства (не «по светодиодам»), ничего не сохраняется в память устройства,
/// никаких команд сброса, калибровки и смены поколения протокола.
///   • ASRock Polychrome USB (26CE:01A2): прежний режим, цвет и скорость каждой зоны читаются до изменения и пишутся обратно.
///     Плата сама запоминает каждое изменение, поэтому пишется только при смене вида (сценарии не пишут повторно).
///     Заголовки конфигурации (0x15) не пишутся никогда.
///   • ASUS Aura USB (материнские платы, отчёт 0xEC): изменения временные, прочитать прежнюю подсветку нельзя — она вернётся
///     после перезагрузки. Не отправляются: 0x3F (сохранить), «эффект выключения» (байт 4 = 1) и 0x52 0x53 (смена поколения).
///   • Gigabyte RGB Fusion 2 USB (feature-отчёт 0xCC): то же — временно, прежнюю не прочитать. Не отправляются: сброс
///     контроллера, 0x33/0x34 (калибровка, число светодиодов), 0x47 и 0x5E (сохранение в память).
///   • Гарнитуры Corsair Void (FFC5): C8 01 — подсветкой управляет программа, CB — цвет чашек; C8 00 — отдать подсветку
///     обратно гарнитуре (её собственный эффект, точно как было).
///   • Мышь HyperX Pulsefire Haste Wireless (03F0:028E) — протокол записан с NGENUITY и ПРОВЕРЕН на мыши 23.11.2026:
///     кадр D2 00 00 08 R G B R G B 64 (выходной отчёт без номера, служебная коллекция FF00 на MI_02). Своих эффектов у мыши нет,
///     цвет держится, пока кадры идут: программа шлёт его раз в секунду (этого хватает); перестала — через пару секунд мышь
///     возвращается к своему эффекту. Команды D0/D3/DE, которыми NGENUITY пишет эффект в память мыши, не используются.
///   • Гарнитуры Logitech G633/G635/G733/G933/G935 (HID++ 2.0, функция 0x8070): эффект зоны без сохранения (persist = 0);
///     если гарнитура умеет сообщать эффект — он читается до изменения; «вернуть» — записать прочитанное и отдать управление.
/// </summary>
public static partial class Lighting
{
    /// <summary>Общий вид эффекта, к которому сводятся эффекты MSI для устройств с небольшим набором.</summary>
    internal enum Gen { Off, Static, Breathing, Flash, Cycle, Rainbow }

    /// <summary>Эффекты, которые есть у всех марок (кроме MSI, у которой полный набор).</summary>
    public static readonly byte[] CommonEffects = { 1, 2, 3, 22, 26 };

    internal static Gen GenOf(LightLook look)
    {
        if (look.IsOff) return Gen.Off;
        var e = EffectById(look.Effect);
        if (e == null) return Gen.Static;
        if (!e.UsesColor) return look.Effect is 26 or 29 ? Gen.Rainbow : Gen.Cycle;
        return look.Effect switch { 1 => Gen.Static, 2 or 21 => Gen.Breathing, 3 or 4 or 5 or 19 => Gen.Flash, _ => Gen.Static };
    }

    /// <summary>Цвет с учётом яркости 0–10 (для устройств без своей яркости).</summary>
    internal static (byte R, byte G, byte B) Dim(LightLook l)
    {
        double k = Math.Clamp(l.Bright, 0, 10) / 10.0;
        return ((byte)Math.Round(l.R * k), (byte)Math.Round(l.G * k), (byte)Math.Round(l.B * k));
    }

    // ------------------------------------------------------------------ поиск

    private static readonly int[] AsusBoards = { 0x18F3, 0x1939, 0x19AF, 0x1AA6, 0x1BED };
    private static readonly int[] GigabytePids = { 0x5702, 0x5711, 0x8297, 0x8950 };
    private static readonly int[] VoidPids = { 0x0A14, 0x0A1A, 0x0A17, 0x0A1D };
    private static readonly int[] LogiHeadsets = { 0x0A5C, 0x0A89, 0x0A5B, 0x0A87, 0x0AB5, 0x0AFE, 0x0B1F };

    private static void AddVendors(List<LightDevice> list)
    {
        foreach (var g in DeviceBattery.Interfaces().GroupBy(i => (i.Vid, i.Pid)))
        {
            var (vid, pid) = g.Key;
            DeviceBattery.HidIface pick = null;
            string kind = null, name = null, detail = null;
            bool exact = true;
            if (vid == 0x26CE && pid == 0x01A2)
            {
                pick = g.FirstOrDefault(i => i.OutLen == 65 && i.InLen >= 64);
                kind = "asrock"; name = L.T("Подсветка платы ASRock (Polychrome)");
                detail = L.T("Разъёмы и подсветка платы: цвет и эффект. Прежняя подсветка запоминается и возвращается. Плата сама сохраняет каждое изменение.");
            }
            else if (vid == 0x0B05 && AsusBoards.Contains(pid))
            {
                pick = g.FirstOrDefault(i => i.OutLen == 65 && i.InLen >= 64 && i.OutputIds.Contains(0xEC) && (pid != 0x19AF || (i.UsagePage == 0xFF72 && i.Usage == 0x00A1)));
                kind = "asus"; name = L.T("Подсветка платы ASUS (Aura)"); exact = false;
                detail = L.T("Разъёмы и подсветка платы: цвет и эффект. Изменения временные: прежняя подсветка вернётся после перезагрузки компьютера.");
            }
            else if (vid == 0x048D && GigabytePids.Contains(pid))
            {
                pick = g.FirstOrDefault(i => i.UsagePage == 0xFF89 && i.Usage == 0x00CC && i.FeatLen >= 64);
                kind = "gigabyte"; name = L.T("Подсветка платы Gigabyte (RGB Fusion 2)"); exact = false;
                detail = L.T("Разъёмы и подсветка платы: цвет и эффект. Изменения временные: прежняя подсветка вернётся после перезагрузки компьютера.");
            }
            else if (vid == 0x1B1C && VoidPids.Contains(pid))
            {
                pick = g.FirstOrDefault(i => i.UsagePage == 0xFFC5 && i.Usage == 0x0001 && i.OutLen > 0 && VendorBattery.InterfaceOf(i.Path) is 3 or -1);
                kind = "void"; name = L.T("Гарнитура Corsair Void");
                detail = L.T("Цвет чашек (без эффектов). «Вернуть как было» отдаёт подсветку обратно гарнитуре. Пока цвет задаёт программа, лампочка выключенного микрофона не горит.");
            }
            else if (vid == DeviceBattery.LogitechVid && LogiHeadsets.Contains(pid))
            {
                pick = g.FirstOrDefault(i => i.UsagePage == 0xFF43 && i.Usage == 0x0202 && i.OutLen >= 20);
                kind = "logi";
                string product = g.Select(i => i.Product).FirstOrDefault(p => p.Length > 0) ?? "";
                name = product.Length > 0 ? L.F("Гарнитура {0}", product.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase) ? product : "Logitech " + product) : L.T("Гарнитура Logitech");
                detail = L.T("Логотип и полоски: цвет и эффект. «Вернуть как было» отдаёт подсветку обратно гарнитуре (или G HUB).");
            }
            else if (vid == 0x03F0 && pid == 0x028E)
            {
                pick = g.FirstOrDefault(i => i.UsagePage == 0xFF00 && i.OutLen == 65 && VendorBattery.InterfaceOf(i.Path) == 2);
                kind = "haste"; name = L.T("Мышь HyperX Pulsefire Haste Wireless");
                detail = L.T("Цвет мыши (без эффектов). Мышь держит цвет, пока программа присылает его — раз в секунду; закроете программу или нажмёте «Вернуть как было» — вернётся её собственный эффект. NGENUITY перекрашивает мышь обратно, поэтому его нужно закрыть полностью.");
            }
            if (kind == null) continue;
            string key = $"{vid:X4}:{pid:X4}";
            list.RemoveAll(x => x.Key == key);         // раньше было «только показать» — теперь управляем
            list.Add(new LightDevice
            {
                Key = key, Vid = vid, Pid = pid, Kind = kind, Iface = pick, Path = pick?.Path ?? "", CanControl = pick != null, Tested = kind == "haste", ExactRestore = exact,
                Name = name, SuggestHw = pick == null ? key : null,
                Detail = pick != null ? (kind == "haste" ? detail : detail + " " + L.T("На этой модели в «Пульс ПК» ещё не проверялось — команды по описанию OpenRGB."))
                                      : L.F("{0} · нужная коллекция HID не найдена — подсветку не трогаю. Нажмите «Предложить».", key),
            });
        }
    }

    // ------------------------------------------------------------------ запись

    private static string Marker(LightDevice d) => SnapshotPath(d);

    private static void SaveMarker(LightDevice d, byte[] data)
    {
        string path = Marker(d);
        if (File.Exists(path)) return;                // копия — только самого первого состояния
        WriteSnapshot(path, data ?? new byte[] { 1 });
    }

    private static string VendorApply(LightDevice d, LightLook look)
    {
        if (d.Iface == null) return L.T("Этим устройством программа не управляет.");
        try
        {
            using var p = VendorBattery.Port.Open(d.Iface, d.Kind == "gigabyte");
            string error = d.Kind switch
            {
                "asrock" => AsrockApply(d, p, look),
                "asus" => AsusApply(d, p, look),
                "gigabyte" => GigabyteApply(d, p, look),
                "void" => VoidApply(d, p, look),
                "logi" => LogiApply(d, p, look),
                "haste" => HasteApply(d, p, look),
                _ => L.T("Этим устройством программа не управляет."),
            };
            Log.Info($"подсветка {d.Kind} {d.Key}: {(look.IsOff ? "выключена" : $"эффект {look.Effect} → {GenOf(look)}, цвет {look.R:X2}{look.G:X2}{look.B:X2}, яркость {look.Bright}")}" + (error != null ? ": " + error : ""));
            if (error != null) return error;
            lastApplied = look.ToString();
            if (d.Kind == "haste" && NgenuityRunning())
                return L.T("Цвет отправлен, но запущен NGENUITY: его фоновая часть сразу перекрашивает мышь обратно. Закройте NGENUITY полностью (значок у часов → выход) — тогда цвет будет держаться.");
            return look.IsOff ? L.T("Подсветка выключена.") : L.T("Готово.");
        }
        catch (Exception ex) { Log.Error("подсветка " + d.Kind, ex); return L.T("Не удалось связаться с контроллером подсветки."); }
    }

    private static string VendorRestore(LightDevice d, bool forget)
    {
        string path = Marker(d);
        if (!File.Exists(path)) return L.T("Копии нет — программа подсветку не меняла.");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return L.T("Копия подменена ссылкой — подсветку не трогаю.");
        var saved = File.ReadAllBytes(path);
        string result;
        if (!d.ExactRestore)
        {
            result = L.T("Прежнюю подсветку эта плата сообщить не может. Она вернётся после перезагрузки компьютера: плата загрузит сохранённую в ней. Сразу — в программе производителя платы.");
        }
        else
        {
            try
            {
                using var p = VendorBattery.Port.Open(d.Iface, false);
                string error = d.Kind switch
                {
                    "asrock" => AsrockRestore(p, saved),
                    "void" => VoidRelease(p),
                    "logi" => LogiRestore(d, p, saved),
                    "haste" => HasteStop(d),
                    _ => null,
                };
                if (error != null) return error;
                result = L.T("Прежняя подсветка возвращена.");
            }
            catch (Exception ex) { Log.Error("подсветка " + d.Kind + ": возврат", ex); return L.T("Не удалось связаться с контроллером подсветки."); }
        }
        if (forget) File.Delete(path);
        lastApplied = null;
        Log.Info($"подсветка {d.Kind} {d.Key}: возвращена прежняя");
        return result;
    }

    // ------------------------------------------------------------------ ASRock Polychrome USB

    internal static byte AsrockMode(Gen g) => g switch { Gen.Off => 0x00, Gen.Breathing => 0x02, Gen.Flash => 0x03, Gen.Cycle => 0x04, Gen.Rainbow => 0x0E, _ => 0x01 };
    internal static byte AsrockSpeed(int speed) => speed switch { 0 => 0xFF, 2 => 0x80, _ => 0xE0 };

    /// <summary>Пакет «зона»: 00 10 00 зона режим c1 c2 B скорость FF; c1/c2 — G,R (или R,G, если у зоны включена перестановка).</summary>
    internal static byte[] AsrockZone(byte zone, byte mode, byte c1, byte c2, byte b, byte speed)
    {
        var q = new byte[65];
        q[1] = 0x10; q[3] = zone; q[4] = mode; q[5] = c1; q[6] = c2; q[7] = b; q[8] = speed; q[9] = 0xFF;
        return q;
    }

    /// <summary>Ответы без номера отчёта: в буфере Windows на байт дальше, чем в OpenRGB.</summary>
    private static byte[] AsrockAsk(VendorBattery.Port p, byte cmd, byte arg) =>
        p.Ask(new byte[] { 0x00, cmd, 0x00, arg }, x => x.Length >= 13, 500);

    private static string AsrockApply(LightDevice d, VendorBattery.Port p, LightLook look)
    {
        var counts = AsrockAsk(p, 0x14, 0x02);           // число светодиодов зон (0x1E — зоны нет)
        var swap = AsrockAsk(p, 0x14, 0x03);             // перестановка R и G по зонам
        if (counts == null || swap == null) return L.T("Плата не ответила — подсветку не трогаю.");
        var zones = Enumerable.Range(0, 8).Where(z => counts[5 + z] != 0x1E && counts[5 + z] != 0).Select(z => (byte)z).ToList();
        if (zones.Count == 0) return L.T("Плата не сообщила зон подсветки — ничего не меняю.");
        // Прежнее состояние зон — до первого изменения: 5 байт на зону (режим, два цвета, синий, скорость).
        if (!HasSnapshot(d))
        {
            var snap = new List<byte>();
            foreach (var z in zones)
            {
                var r = p.Ask(new byte[] { 0x00, 0x11, 0x00, z }, x => x.Length >= 10 && x[4] == z, 500);
                if (r == null) return L.T("Плата не сообщила текущую подсветку — не трогаю, иначе её нельзя было бы вернуть.");
                if (r[5] >= 0x0F) return L.T("Подсветка платы сейчас в режиме «по светодиодам» (ей управляет другая программа) — такой режим вернуть нельзя, поэтому не трогаю.");
                snap.AddRange(new[] { z, r[5], r[6], r[7], r[8], r[9] });
            }
            SaveMarker(d, snap.ToArray());
        }
        var gen = GenOf(look);
        var (cr, cg, cb) = Dim(look);
        foreach (var z in zones)
        {
            bool rg = ((swap[5] >> z) & 1) != 0;
            if (!p.Send(AsrockZone(z, AsrockMode(gen), rg ? cr : cg, rg ? cg : cr, cb, AsrockSpeed(look.Speed)))) return L.T("Плата не приняла команду.");
            Thread.Sleep(20);
        }
        return null;
    }

    private static string AsrockRestore(VendorBattery.Port p, byte[] saved)
    {
        if (saved.Length % 6 != 0) return L.T("Копия повреждена — подсветку не трогаю.");
        for (int i = 0; i < saved.Length; i += 6)
        {
            if (saved[i] > 7 || saved[i + 1] >= 0x0F) return L.T("Копия повреждена — подсветку не трогаю.");
            if (!p.Send(AsrockZone(saved[i], saved[i + 1], saved[i + 2], saved[i + 3], saved[i + 4], saved[i + 5]))) return L.T("Плата не приняла команду.");
            Thread.Sleep(20);
        }
        return null;
    }

    // ------------------------------------------------------------------ ASUS Aura USB (материнские платы)

    internal static byte AsusMode(Gen g) => g switch { Gen.Off => 0, Gen.Breathing => 2, Gen.Flash => 3, Gen.Cycle => 4, Gen.Rainbow => 5, _ => 1 };

    /// <summary>Каналы эффектов из таблицы конфигурации: (канал эффекта, первый светодиод, сколько светодиодов). AR32 — каналы ARGB с нуля.</summary>
    internal static List<(byte Channel, int Start, int Count)> AsusChannels(byte[] table, bool ar32)
    {
        int argb = table[0x02], total = table[0x1B];
        var res = new List<(byte, int, int)>();
        int start = 0;
        byte ch = 0;
        if (total > 0)
        {
            res.Add((ar32 ? (byte)argb : ch, 0, total));
            start = total;
            if (!ar32) ch++;
        }
        for (int i = 0; i < argb; i++) { res.Add((ch, start, 1)); start++; ch++; }
        return res;
    }

    internal static byte[] AsusEffect(byte channel, byte mode) { var q = new byte[65]; q[0] = 0xEC; q[1] = 0x35; q[2] = channel; q[5] = mode; return q; }

    internal static byte[] AsusColor(int start, int count, byte r, byte g, byte b)
    {
        var q = new byte[65];
        int mask = ((1 << count) - 1) << start;
        q[0] = 0xEC; q[1] = 0x36; q[2] = (byte)(mask >> 8); q[3] = (byte)mask;
        for (int i = 0; i < count && 5 + 3 * (start + i) + 2 < 65; i++) { q[5 + 3 * (start + i)] = r; q[6 + 3 * (start + i)] = g; q[7 + 3 * (start + i)] = b; }
        return q;
    }

    private static string AsusApply(LightDevice d, VendorBattery.Port p, LightLook look)
    {
        var ver = p.Ask(new byte[] { 0xEC, 0x82 }, x => x.Length > 17 && x[0] == 0xEC && x[1] == 0x02, 500);
        var cfg = p.Ask(new byte[] { 0xEC, 0xB0 }, x => x.Length >= 64 && x[0] == 0xEC && x[1] == 0x30, 500);
        if (ver == null || cfg == null) return L.T("Плата не ответила — подсветку не трогаю.");
        var table = cfg.Skip(4).Take(60).ToArray();
        bool ar32 = Encoding.ASCII.GetString(ver, 2, 10) == "AULA3-AR32";
        var channels = AsusChannels(table, ar32);
        if (channels.Count == 0 || channels.Sum(c => c.Count) > 16) return L.T("Плата сообщила необычную конфигурацию — подсветку не трогаю.");
        SaveMarker(d, null);
        var gen = GenOf(look);
        var (r, g, b) = Dim(look);
        foreach (var c in channels)
        {
            if (!p.Send(AsusEffect(c.Channel, AsusMode(gen)))) return L.T("Плата не приняла команду. Если открыт Armoury Crate, закройте его.");
            if (gen != Gen.Off && !p.Send(AsusColor(c.Start, c.Count, r, g, b))) return L.T("Плата не приняла команду.");
            Thread.Sleep(10);
        }
        return null;
    }

    // ------------------------------------------------------------------ Gigabyte RGB Fusion 2 USB

    /// <summary>Пакет эффекта для всех светодиодов: CC 20 маска … тип, яркость, цвет (B,G,R), периоды.</summary>
    internal static byte[] GigabyteEffect(int pid, LightLook look)
    {
        var q = new byte[64];
        var gen = GenOf(look);
        int zone = pid == 0x5711 ? 0x07FF : 0xFF;
        q[0] = 0xCC; q[1] = 0x20; q[2] = (byte)zone; q[3] = (byte)(zone >> 8);
        int speed = look.Speed switch { 0 => 8, 2 => 2, _ => 5 };        // у Gigabyte 0 — быстро, 9 — медленно
        byte type = gen switch { Gen.Breathing => 2, Gen.Flash => 3, Gen.Cycle or Gen.Rainbow => 4, _ => 1 };
        q[11] = type;
        q[12] = gen == Gen.Off ? (byte)0 : (byte)Math.Round(Math.Clamp(look.Bright, 0, 10) * 25.5);
        if (gen is not (Gen.Off or Gen.Cycle or Gen.Rainbow)) { q[14] = look.B; q[15] = look.G; q[16] = look.R; }
        void Period(int i, int ms) { q[22 + 2 * i] = (byte)ms; q[23 + 2 * i] = (byte)(ms >> 8); }
        switch (type)
        {
            case 2: int pr = speed <= 6 ? 400 + speed * 100 : 1000 + (speed - 6) * 200; Period(0, pr); Period(1, pr); Period(2, 200); break;
            case 3: Period(0, 100); Period(1, 100); Period(2, speed * 200 + 700); break;
            case 4: int pc = speed * 100 + 300; Period(0, pc); Period(1, pc - 200); q[30] = 7; break;
        }
        return q;
    }

    internal static byte[] GigabyteApplyPacket(int pid) { var q = new byte[64]; q[0] = 0xCC; q[1] = 0x28; q[2] = 0xFF; q[3] = pid == 0x5711 ? (byte)0x07 : (byte)0x00; return q; }

    private static string GigabyteApply(LightDevice d, VendorBattery.Port p, LightLook look)
    {
        SaveMarker(d, null);
        if (!p.SetFeature(GigabyteEffect(d.Pid, look)) || !p.SetFeature(GigabyteApplyPacket(d.Pid)))
            return L.T("Плата не приняла команду. Если открыт RGB Fusion или Gigabyte Control Center, закройте его.");
        return null;
    }

    // ------------------------------------------------------------------ Corsair Void

    internal static byte[] VoidColors(byte lr, byte lg, byte lb, byte rr, byte rg, byte rb) =>
        new byte[] { 0xCB, 0x06, 0x1C, lr, 0x16, lg, 0x17, lb, 0x1D, rr, 0x18, rg, 0x19, rb };

    private static string VoidApply(LightDevice d, VendorBattery.Port p, LightLook look)
    {
        SaveMarker(d, null);
        var (r, g, b) = look.IsOff ? ((byte)0, (byte)0, (byte)0) : Dim(look);
        if (!look.IsOff && EffectById(look.Effect)?.UsesColor == false) (r, g, b) = Dim(look with { R = 0xFF, G = 0xFF, B = 0xFF });
        if (!p.Send(new byte[] { 0xC8, 0x01, 0x00 })) return L.T("Гарнитура не приняла команду. Если открыт iCUE, закройте его.");
        Thread.Sleep(20);
        return p.Send(VoidColors(r, g, b, r, g, b)) ? null : L.T("Гарнитура не приняла команду.");
    }

    private static string VoidRelease(VendorBattery.Port p) => p.Send(new byte[] { 0xC8, 0x00, 0x00 }) ? null : L.T("Гарнитура не приняла команду.");

    // ------------------------------------------------------------------ Logitech HID++ 0x8070

    private const byte LogiDev = 0xFF;

    private static byte[] LogiAsk(VendorBattery.Port p, byte feat, byte func, params byte[] args)
    {
        var q = DeviceBattery.BuildRequest(true, LogiDev, feat, func, args);
        byte funcSw = q[3];
        byte[] payload = null;
        for (int attempt = 0; attempt < 3 && payload == null; attempt++)          // интерфейс общий с громкостью — повтор, как в OpenRGB
        {
            var r = p.Ask(q, x => DeviceBattery.MatchReply(x, x.Length, LogiDev, feat, funcSw, out _, out _) != 0, 600);
            if (r == null) { Thread.Sleep(10); continue; }
            if (DeviceBattery.MatchReply(r, r.Length, LogiDev, feat, funcSw, out var pl, out _) == 1) payload = pl; else return null;
        }
        return payload;
    }

    /// <summary>Номер функции 0x8070 и зоны: для каждой — индексы эффектов «выключено», «статичный», «дыхание», «смена цветов».</summary>
    private sealed record LogiZone(byte Zone, int Off, int Static, int Breath, int Cycle);

    private static (byte Feat, bool Readable, List<LogiZone> Zones)? LogiDiscover(VendorBattery.Port p)
    {
        var root = LogiAsk(p, 0x00, 0x0, 0x80, 0x70);
        if (root == null || root.Length < 1 || root[0] == 0) return null;
        byte fi = root[0];
        var info = LogiAsk(p, fi, 0x0);
        if (info == null || info.Length < 5) return null;
        int zones = info[0];
        bool readable = (info[4] & 0x01) != 0;
        var res = new List<LogiZone>();
        for (int z = 0; z < Math.Min(zones, 4); z++)
        {
            var zi = LogiAsk(p, fi, 0x1, (byte)z);
            if (zi == null || zi.Length < 4) continue;
            int count = zi[3];
            int off = -1, st = -1, br = -1, cy = -1;
            for (int i = 0; i < Math.Min(count, 16); i++)
            {
                var ei = LogiAsk(p, fi, 0x2, (byte)z, (byte)i);
                if (ei == null || ei.Length < 4) continue;
                int id = (ei[2] << 8) | ei[3];
                if (id == 0x0000 && off < 0) off = i;
                else if (id == 0x0001 && st < 0) st = i;
                else if (id == 0x000A && br < 0) br = i;
                else if (id == 0x0003 && cy < 0) cy = i;
            }
            res.Add(new LogiZone((byte)z, off, st, br, cy));
        }
        return (fi, readable, res);
    }

    /// <summary>Параметры эффекта зоны (10 байт) и индекс эффекта; -1 — такого эффекта у зоны нет.</summary>
    internal static (int Index, byte[] Params) LogiEffect(int off, int st, int br, int cy, LightLook look)
    {
        var gen = GenOf(look);
        var p = new byte[10];
        int bright = Math.Clamp(look.Bright, 0, 10) * 10;
        int period = look.Speed switch { 0 => 6000, 2 => 2000, _ => 4000 };
        if (gen == Gen.Off) return (off, p);
        if ((gen is Gen.Cycle or Gen.Rainbow) && cy >= 0)
        {
            p[5] = (byte)(period >> 8); p[6] = (byte)period; p[7] = (byte)bright;
            return (cy, p);
        }
        if ((gen is Gen.Breathing or Gen.Flash) && br >= 0)
        {
            p[0] = look.R; p[1] = look.G; p[2] = look.B; p[3] = (byte)(period >> 8); p[4] = (byte)period; p[6] = (byte)bright;
            return (br, p);
        }
        var (r, g, b) = Dim(look);
        if (gen is Gen.Cycle or Gen.Rainbow) (r, g, b) = Dim(look with { R = 0xFF, G = 0xFF, B = 0xFF });
        p[0] = r; p[1] = g; p[2] = b; p[3] = 0x02;
        return (st, p);
    }

    private static string LogiApply(LightDevice d, VendorBattery.Port p, LightLook look)
    {
        var found = LogiDiscover(p);
        if (found is not { } f || f.Zones.Count == 0) return L.T("Гарнитура не ответила (выключена или подсветкой управляет G HUB) — ничего не меняю.");
        if (!HasSnapshot(d))
        {
            // Прежние эффекты зон — если гарнитура их сообщает; иначе возврат — отдать управление гарнитуре.
            var snap = new List<byte> { f.Readable ? (byte)1 : (byte)0 };
            if (f.Readable)
                foreach (var z in f.Zones)
                {
                    var cur = LogiAsk(p, f.Feat, 0xE, z.Zone);
                    if (cur == null || cur.Length < 12) { snap[0] = 0; break; }
                    snap.AddRange(cur.Take(12));
                }
            SaveMarker(d, snap.ToArray());
        }
        if (LogiAsk(p, f.Feat, 0x8, 0x01, 0x01) == null) return L.T("Гарнитура не отдала управление подсветкой — возможно, её держит G HUB.");
        foreach (var z in f.Zones)
        {
            var (idx, prm) = LogiEffect(z.Off, z.Static, z.Breath, z.Cycle, look);
            if (idx < 0) continue;
            var args = new byte[13];
            args[0] = z.Zone; args[1] = (byte)idx; Array.Copy(prm, 0, args, 2, 10); args[12] = 0;    // 0 — не сохранять в гарнитуру
            if (LogiAsk(p, f.Feat, 0x3, args) == null) return L.T("Гарнитура не приняла команду.");
        }
        return null;
    }

    private static string LogiRestore(LightDevice d, VendorBattery.Port p, byte[] saved)
    {
        var root = LogiAsk(p, 0x00, 0x0, 0x80, 0x70);
        if (root == null || root.Length < 1 || root[0] == 0) return L.T("Гарнитура не ответила — включите её и попробуйте ещё раз.");
        byte fi = root[0];
        if (saved.Length > 1 && saved[0] == 1 && (saved.Length - 1) % 12 == 0)
            for (int i = 1; i < saved.Length; i += 12)
            {
                var args = new byte[13];
                Array.Copy(saved, i, args, 0, 12); args[12] = 0;
                LogiAsk(p, fi, 0x3, args);
            }
        return LogiAsk(p, fi, 0x8, 0x00, 0x00) == null ? L.T("Гарнитура не приняла команду.") : null;
    }

    // ------------------------------------------------------------------ HyperX Pulsefire Haste Wireless

    /// <summary>Кадр цвета: без номера отчёта, D2 00 00 08, цвет дважды, 64 (так шлёт NGENUITY).</summary>
    internal static byte[] HasteFrame(byte r, byte g, byte b) => new byte[] { 0x00, 0xD2, 0x00, 0x00, 0x08, r, g, b, r, g, b, 0x64 };

    private static readonly object hasteGate = new();
    private static readonly Dictionary<string, (DeviceBattery.HidIface Iface, byte[] Frame)> hasteLive = new();
    private static Timer hasteTimer;

    internal static bool NgenuityRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("NGenuity2Helper").Length > 0; } catch { return false; }
    }

    private static string HasteApply(LightDevice d, VendorBattery.Port p, LightLook look)
    {
        SaveMarker(d, null);
        var (r, g, b) = look.IsOff ? ((byte)0, (byte)0, (byte)0) : Dim(look);
        if (!look.IsOff && EffectById(look.Effect)?.UsesColor == false) (r, g, b) = Dim(look with { R = 0xFF, G = 0xFF, B = 0xFF });
        var frame = HasteFrame(r, g, b);
        if (!p.Send(frame)) return L.T("Мышь не приняла команду — возможно, она спит. Пошевелите ею и попробуйте ещё раз.");
        // Цвет держится, только пока кадры идут: раз в секунду, пока работает программа (или до «Вернуть как было»).
        lock (hasteGate)
        {
            hasteLive[d.Key] = (d.Iface, frame);
            hasteTimer ??= new Timer(_ => HasteTick(), null, 1000, 1000);
        }
        return null;
    }

    private static void HasteTick()
    {
        List<(DeviceBattery.HidIface Iface, byte[] Frame)> items;
        lock (hasteGate) items = hasteLive.Values.ToList();
        foreach (var (iface, frame) in items)
        {
            try { using var p = VendorBattery.Port.Open(iface, false); p.Send(frame, 300); }
            catch { }                                   // мышь спит или отключена — следующий такт попробует снова
        }
    }

    private static string HasteStop(LightDevice d)
    {
        lock (hasteGate)
        {
            hasteLive.Remove(d.Key);
            if (hasteLive.Count == 0) { hasteTimer?.Dispose(); hasteTimer = null; }
        }
        return null;                                    // кадры больше не идут — через пару секунд мышь вернётся к своему эффекту
    }

    // ------------------------------------------------------------------ самопроверка

    internal static IEnumerable<(string Name, bool Ok)> VendorChecks()
    {
        yield return ("эффекты MSI → общий вид: статичный, дыхание, мигание, смена цветов, радуга, выключено",
            GenOf(new LightLook(1, 1, 1, 1, 10, 0)) == Gen.Static && GenOf(new LightLook(21, 1, 1, 1, 10, 0)) == Gen.Breathing && GenOf(new LightLook(4, 1, 1, 1, 10, 0)) == Gen.Flash
            && GenOf(new LightLook(22, 0, 0, 0, 10, 0)) == Gen.Cycle && GenOf(new LightLook(26, 0, 0, 0, 10, 0)) == Gen.Rainbow && GenOf(LightLook.Off) == Gen.Off);
        yield return ("яркость 4 из 10: FF8000 → 663300", Dim(new LightLook(1, 0xFF, 0x80, 0x00, 4, 0)) == (0x66, 0x33, 0x00));
        var az = AsrockZone(2, 1, 0x10, 0x20, 0x30, 0xE0);
        yield return ("ASRock: 00 10 00 02 01 10 20 30 E0 FF, 65 байт", az.Length == 65 && az[1] == 0x10 && az[3] == 2 && az[4] == 1 && az[5] == 0x10 && az[8] == 0xE0 && az[9] == 0xFF);
        yield return ("ASRock: режимы и скорость", AsrockMode(Gen.Rainbow) == 0x0E && AsrockMode(Gen.Off) == 0 && AsrockSpeed(0) == 0xFF && AsrockSpeed(1) == 0xE0);
        var table = new byte[60]; table[0x02] = 2; table[0x1B] = 4;
        var ch = AsusChannels(table, false);
        var ch32 = AsusChannels(table, true);
        yield return ("ASUS: плата 4 светодиода + 2 ARGB → каналы 0,1,2; у AR32 — 2,0,1",
            ch.Select(c => c.Channel).SequenceEqual(new byte[] { 0, 1, 2 }) && ch[1].Start == 4 && ch[2].Start == 5 && ch32.Select(c => c.Channel).SequenceEqual(new byte[] { 2, 0, 1 }));
        var ac = AsusColor(0, 4, 0xFF, 0, 0);
        yield return ("ASUS: красный на 4 светодиода — EC 36 00 0F 00 FF 00 00 …", ac[0] == 0xEC && ac[1] == 0x36 && ac[2] == 0 && ac[3] == 0x0F && ac[4] == 0 && ac[5] == 0xFF && ac[14] == 0xFF && ac[17] == 0);
        yield return ("ASUS: «эффект выключения» не ставится никогда (байт 4 = 0)", AsusEffect(1, 2)[4] == 0 && AsusEffect(1, 2)[5] == 2);
        var ge = GigabyteEffect(0x5702, new LightLook(2, 0xFF, 0x10, 0x00, 10, 1));
        yield return ("Gigabyte: CC 20 FF, дыхание, цвет B,G,R, период 900 мс", ge[0] == 0xCC && ge[1] == 0x20 && ge[2] == 0xFF && ge[11] == 2 && ge[14] == 0 && ge[15] == 0x10 && ge[16] == 0xFF
            && (ge[22] | ge[23] << 8) == 900 && ge[12] == 255);
        yield return ("Gigabyte: выключить — статичный с нулевой яркостью; применить — CC 28 FF 00 (5711 — FF 07)",
            GigabyteEffect(0x5702, LightLook.Off) is { } go && go[11] == 1 && go[12] == 0 && GigabyteApplyPacket(0x5702)[3] == 0 && GigabyteApplyPacket(0x5711)[3] == 7);
        var vc = VoidColors(1, 2, 3, 4, 5, 6);
        yield return ("Corsair Void: CB 06 1C R 16 G 17 B 1D R 18 G 19 B", vc[0] == 0xCB && vc[3] == 1 && vc[5] == 2 && vc[7] == 3 && vc[9] == 4 && vc[13] == 6);
        var (si, sp) = LogiEffect(0, 1, 2, 3, new LightLook(1, 0x10, 0x20, 0x30, 10, 0));
        var (bi, bp) = LogiEffect(0, 1, 2, 3, new LightLook(2, 0x10, 0x20, 0x30, 10, 1));
        var (ci, _) = LogiEffect(0, 1, 2, 3, new LightLook(26, 0, 0, 0, 10, 1));
        yield return ("Logitech: статичный R G B 02, дыхание — период 4000 мс и яркость 100, радуга — смена цветов, выключить — «выключено»",
            si == 1 && sp[0] == 0x10 && sp[3] == 2 && bi == 2 && (bp[3] << 8 | bp[4]) == 4000 && bp[6] == 100 && ci == 3 && LogiEffect(0, 1, 2, 3, LightLook.Off).Index == 0);
        yield return ("Logitech: у зоны нет дыхания — статичный", LogiEffect(0, 1, -1, -1, new LightLook(2, 1, 2, 3, 10, 0)).Index == 1);
        yield return ("HyperX Haste: кадр 00 D2 00 00 08 00 FF 00 00 FF 00 64 (как у NGENUITY, проверено на мыши)",
            HasteFrame(0, 0xFF, 0).SequenceEqual(new byte[] { 0x00, 0xD2, 0x00, 0x00, 0x08, 0x00, 0xFF, 0x00, 0x00, 0xFF, 0x00, 0x64 }));
    }
}
