using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PulsePC.Panels;

namespace PulsePC.Services;

/// <summary>
/// Файлы телефона и компьютера (план 5а, разбор B6 «Файлы»). Право PanelRight.Files — только по защищённому каналу и если ключ
/// телефона не «засвечен» (PanelRights.Allowed).
///  • Телефон → ПК: POST /{ключ}/up, ключ телефона в X-Pulse-Token, имя — X-Pulse-Name (encodeURIComponent), необязательный
///    X-Pulse-Sha256 — сверка. Тело пишется потоком по 64 КБ во временный файл в той же папке (с SHA-256), не через WebSocket;
///    готовый — под чистым именем, без перезаписи («имя (2).ext»), с пометкой «скачано из интернета» (Zone.Identifier, ZoneId=3).
///    Только в одну папку: «Загрузки\Пульс ПК» или выбранную на ПК (phone.files.dir). Не больше MaxBytes, на диске остаётся
///    не меньше Reserve; одна загрузка на телефон за раз; 20 с без данных — обрыв, недокачанное удаляется.
///  • ПК → телефон: только то, что человек отдал на ПК («Отправить на телефон», перетаскивание на раздел «Телефон») — Offer.
///    Телефон берёт ссылку files.link {id} → dl/&lt;одноразовый ключ&gt; (живёт 60 с, только один раз, только по защищённому каналу).
///    Никакого просмотра дисков ПК с телефона.
///  • Тема «files»: папка (коротко), отданные файлы, предел размера. Буфер обмена — PanelClip.
/// </summary>
public static class PanelFiles
{
    public const string Topic = "files";
    public const string KDir = "phone.files.dir";
    public const long MaxBytes = 4L << 30;              // 4 ГБ за файл
    internal static long Reserve = 1L << 30;            // на диске остаётся не меньше 1 ГБ
    internal static int IdleMs = 20_000;
    private const int MaxOffers = 50;
    private const int MaxName = 200;
    private static readonly TimeSpan LinkLife = TimeSpan.FromSeconds(60);

    /// <summary>Папка для проверок (вместо настоящих «Загрузок»).</summary>
    internal static string TestFolder;
    internal static Func<string, long> FreeSpace = dir => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace;
    /// <summary>
    /// Папка — настоящая ссылка (junction, симлинк): LinkTarget есть. Облачные папки OneDrive тоже помечены ReparsePoint, но это не
    /// ссылки — они подходят. В проверках подменяется.
    /// </summary>
    internal static Func<DirectoryInfo, bool> IsRealLink = di => di.Exists && di.LinkTarget != null;

    /// <summary>Отданные файлы изменились (раздел «Телефон» на ПК перерисовывает список).</summary>
    public static event Action Changed;

    public sealed record Offer(string Id, string Path, string Name, long Size, DateTime Added);
    private static readonly List<Offer> offers = new();
    private static readonly ConcurrentDictionary<string, (string OfferId, DateTime Until)> links = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> uploading = new(StringComparer.Ordinal);

    private static int hooked;

    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.WatchedChanged += () => { if (PanelHub.Watched().Contains(Topic)) Publish(); };
        PanelHub.CommandFor("files.link", PanelRight.Files, (who, a) =>
        {
            string id = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
            return Link(id);
        });
    }

    // ───────────── Папка ─────────────

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

    private static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(Downloads, 0, IntPtr.Zero, out IntPtr p) == 0)
                try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>Куда кладутся файлы с телефона: выбранная на ПК папка или «Загрузки\Пульс ПК».</summary>
    public static string Folder()
    {
        if (TestFolder != null) return TestFolder;
        string custom = Remote.Host?.Settings.Get(KDir);
        // Выбранная папка, которая (уже) не годится, — не используется: файлы идут в папку по умолчанию.
        return !string.IsNullOrWhiteSpace(custom) && FolderRefusal(custom) == null ? custom : Path.Combine(DownloadsFolder(), L.T("Пульс ПК"));
    }

    /// <summary>
    /// Почему папка не годится для файлов с телефона (null — годится): корень диска, сетевая, папки Windows, Program Files и
    /// автозагрузки (файл оттуда запустился бы сам), папка-ссылка или папка внутри ссылки (запись ушла бы в другое место).
    /// </summary>
    internal static string FolderRefusal(string dir)
    {
        string full;
        try { full = Path.GetFullPath(dir).TrimEnd('\\'); } catch { return L.T("Такой папки не бывает."); }
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return L.T("Сетевая папка не подходит — выберите папку на этом компьютере.");
        if (string.Equals((Path.GetPathRoot(full) ?? "").TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase)) return L.T("Корень диска не подходит — выберите папку.");
        var banned = new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup,
        };
        foreach (var f in banned)
        {
            string b;
            try { b = Environment.GetFolderPath(f).TrimEnd('\\'); } catch { continue; }
            if (b.Length > 0 && (full.Equals(b, StringComparison.OrdinalIgnoreCase) || full.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)))
                return L.T("Системная папка не подходит: файлы с телефона туда не кладутся.");
        }
        try
        {
            for (var di = new DirectoryInfo(full); di != null; di = di.Parent)
                if (IsRealLink(di)) return L.T("Папка-ссылка не подходит: выберите обычную папку.");
        }
        catch { return L.T("Папка не проверилась — выберите другую."); }
        return null;
    }

    /// <summary>Выбрать папку на ПК (пусто — по умолчанию). null — выбрана, иначе почему не подходит.</summary>
    public static string SetFolder(string dir)
    {
        var s = Remote.Host?.Settings;
        if (s == null) return null;
        if (!string.IsNullOrWhiteSpace(dir) && FolderRefusal(dir) is { } why) return why;
        s.Set(KDir, string.IsNullOrWhiteSpace(dir) ? "" : Path.GetFullPath(dir));
        s.Save();
        Publish();
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// При запуске программы: недокачанные файлы (.&lt;12 знаков&gt;.part) прошлых запусков в папке для телефона удаляются.
    /// Только свои — по точному виду имени и старше 10 минут.
    /// </summary>
    internal static void SweepParts(PanelHost h)
    {
        try
        {
            string custom = h?.Settings.Get(KDir);
            string dir = TestFolder ?? (!string.IsNullOrWhiteSpace(custom) && FolderRefusal(custom) == null ? custom : Path.Combine(DownloadsFolder(), L.T("Пульс ПК")));
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, ".*.part", SearchOption.TopDirectoryOnly))
            {
                string n = Path.GetFileName(f);
                if (n.Length != 18 || !n[1..13].All(c => char.IsAsciiHexDigitLower(c) || char.IsAsciiDigit(c))) continue;
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromMinutes(10)) continue;
                try { File.Delete(f); } catch { }
            }
        }
        catch (Exception ex) { Log.Error("файлы: уборка недокачанного", ex); }
    }

    /// <summary>Папка коротко для телефона: последние две части пути («Загрузки\Пульс ПК»).</summary>
    internal static string Short(string dir)
    {
        string full = (dir ?? "").TrimEnd('\\', '/'), dl = DownloadsFolder().TrimEnd('\\');
        if (full.StartsWith(dl + "\\", StringComparison.OrdinalIgnoreCase)) return L.T("Загрузки") + full[dl.Length..];
        var parts = full.Split('\\', '/').Where(x => x.Length > 0).ToArray();
        return string.Join("\\", parts.Skip(Math.Max(0, parts.Length - 2)));
    }

    // ───────────── Имя файла ─────────────

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>
    /// Безопасное имя: только имя (без папок), без «:» (альтернативные потоки) и запрещённых знаков, без точек и пробелов в конце,
    /// не зарезервированное (CON, NUL, COM1…), не длиннее 200 знаков (расширение сохраняется). Пусто — «файл».
    /// </summary>
    internal static string CleanName(string raw)
    {
        string s = (raw ?? "").Replace('/', '\\');
        int slash = s.LastIndexOf('\\');
        if (slash >= 0) s = s[(slash + 1)..];
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) sb.Append(c < 32 || c == ':' || Array.IndexOf(bad, c) >= 0 ? '_' : c);
        s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length > MaxName)
        {
            string ext = Path.GetExtension(s);
            if (ext.Length > 20) ext = "";
            s = s[..(MaxName - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        int dot = s.IndexOf('.');
        string stem = (dot >= 0 ? s[..dot] : s).TrimEnd(' ');
        if (Reserved.Contains(stem)) s = "_" + s;
        if (s.Length == 0 || s.All(c => c == '.' || c == '_')) s = L.T("файл");
        return s;
    }

    /// <summary>Свободное имя в папке: «имя.ext», «имя (2).ext», «имя (3).ext»…</summary>
    internal static string Candidate(string dir, string name, int n)
    {
        if (n <= 1) return Path.Combine(dir, name);
        string ext = Path.GetExtension(name), stem = name[..^ext.Length];
        return Path.Combine(dir, $"{stem} ({n}){ext}");
    }

    // ───────────── Телефон → ПК ─────────────

    /// <summary>
    /// Принять файл телефона (PhoneServer: POST up). pre — то, что пришло вместе с заголовком; дальше — net. Ответ — код и JSON
    /// ({name, size, sha256} или {error}). Запись — во временный файл той же папки; удачный — переименовывается без перезаписи.
    /// </summary>
    internal static async Task<(int Code, string Json)> Receive(Stream net, ReadOnlyMemory<byte> pre, long length, string token, string rawName, string sha, bool secure, CancellationToken stop)
    {
        static string Err(string text) => JsonSerializer.Serialize(new { error = text }, PanelHub.Wire);
        // Отказ до записи: небольшое тело (до 1 МБ) дочитывается, чтобы телефон получил ответ, а не обрыв соединения.
        async Task<(int, string)> No(int code, string text)
        {
            long rest = length - pre.Length;
            if (rest > 0 && rest <= 1 << 20)
                try
                {
                    using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    t.CancelAfter(2000);
                    var sink = new byte[1 << 16];
                    while (rest > 0) { int r = await net.ReadAsync(sink.AsMemory(0, (int)Math.Min(sink.Length, rest)), t.Token); if (r == 0) break; rest -= r; }
                }
                catch { }
            return (code, Err(text));
        }
        var d = Remote.Authorize(token);
        if (d == null) return await No(401, L.T("ключ не подходит"));
        d = Remote.Devices().FirstOrDefault(x => x.Id == d.Id) ?? d;
        // Ключ пришёл по сети без шифрования: он засвечен в любом случае (и у телефона с защищённым ключом) — помечается до отказа.
        if (!secure && d.Exposed != true) { Remote.MarkExposed(d.Id); d.Exposed = true; }
        if (d.Secured && !secure) return await No(403, L.T("нужен защищённый канал"));
        if (PanelRights.Refusal(d, PanelRight.Files, secure) is { } refusal) { Remote.Note(d.Name, L.T("Файл с телефона"), refusal, Remote.EntryKind.Refused, Remote.ActKind.File); return await No(403, refusal); }
        if (length < 0) return (411, Err(L.T("Нужна длина файла.")));
        if (length > MaxBytes) return (413, Err(L.F("Файл больше {0}: так не передать.", Fmt.Size(MaxBytes))));
        string name;
        try { name = CleanName(Uri.UnescapeDataString(rawName ?? "")); } catch { name = CleanName(rawName); }
        string dir = Folder();
        if (TestFolder == null && FolderRefusal(dir) is { } badDir) return await No(500, badDir);
        try { Directory.CreateDirectory(dir); }
        catch (Exception ex) { Log.Error("файлы: папка для телефона", ex); return await No(500, L.T("Папка для файлов с телефона недоступна — выберите другую на ПК.")); }
        long free;
        try { free = FreeSpace(dir); } catch { free = long.MaxValue; }
        if (free - length < Reserve) return await No(507, L.F("На диске ПК мало места: свободно {0}.", Fmt.Size(Math.Max(0, free))));
        if (!uploading.TryAdd(d.Id, 0)) return await No(429, L.T("С этого телефона уже идёт передача — дождитесь её."));
        string part = Path.Combine(dir, "." + Guid.NewGuid().ToString("N")[..12] + ".part");
        bool keep = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long got = 0;
            await using (var fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                try { File.SetAttributes(part, FileAttributes.Hidden); } catch { }
                if (pre.Length > 0)
                {
                    var first = pre[..(int)Math.Min(pre.Length, length)];
                    hash.AppendData(first.Span);
                    await fs.WriteAsync(first, stop);
                    got = first.Length;
                }
                var buf = new byte[1 << 16];
                while (got < length)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    idle.CancelAfter(IdleMs);
                    int n = await net.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, length - got)), idle.Token);
                    if (n == 0) break;
                    hash.AppendData(buf, 0, n);
                    await fs.WriteAsync(buf.AsMemory(0, n), stop);
                    got += n;
                }
            }
            if (got != length) return (400, Err(L.T("Передача прервалась.")));
            string hex = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!string.IsNullOrEmpty(sha) && !sha.Trim().Equals(hex, StringComparison.OrdinalIgnoreCase)) return (422, Err(L.T("Файл пришёл с ошибкой: сумма не совпала. Отправьте ещё раз.")));
            // «Скачано из интернета» — ещё до переименования: готовый файл с пометкой появляется сразу (поток переезжает вместе с файлом).
            // SmartScreen и Office спросят перед запуском, как у файла из браузера.
            try { File.WriteAllText(part + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); } catch { }
            string final = null;
            for (int i = 1; i < 10_000 && final == null; i++)
            {
                string cand = Candidate(dir, name, i);
                if (File.Exists(cand) || Directory.Exists(cand)) continue;
                try { File.Move(part, cand, false); final = cand; }
                catch (IOException) when (File.Exists(cand)) { }
            }
            if (final == null) return (409, Err(L.T("Не нашлось свободного имени для файла.")));
            keep = true;
            try { File.SetAttributes(final, FileAttributes.Normal); } catch { }
            string shown = Path.GetFileName(final);
            Remote.Note(d.Name, L.F("Файл с телефона: «{0}»", shown), Fmt.Size(length), Remote.EntryKind.Received, Remote.ActKind.File);
            return (200, JsonSerializer.Serialize(new { name = shown, size = length, sha256 = hex }, PanelHub.Wire));
        }
        catch (OperationCanceledException) { return (408, Err(L.T("Передача прервалась."))); }
        catch (IOException ex)
        {
            // Диск заполнился во время записи (0x80070070) — понятная причина; остальное — обрыв связи или сбой записи.
            if (ex.HResult == unchecked((int)0x80070070)) return (507, Err(L.T("На диске ПК закончилось место.")));
            if (ex.InnerException is not SocketException) Log.Error("файлы: файл с телефона", ex);
            return (400, Err(L.T("Передача прервалась.")));
        }
        catch (Exception ex) { Log.Error("файлы: файл с телефона", ex); return (500, Err(L.T("Файл не записался на диск ПК."))); }
        finally
        {
            uploading.TryRemove(d.Id, out _);
            if (!keep) try { File.Delete(part); } catch { }
        }
    }

    // ───────────── ПК → телефон ─────────────

    /// <summary>Отдать файл телефону («Отправить на телефон», перетаскивание). null — отдан, иначе причина.</summary>
    public static string Give(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return L.T("Файла нет.");
            lock (offers)
            {
                if (offers.Any(o => o.Path.Equals(fi.FullName, StringComparison.OrdinalIgnoreCase))) return null;
                if (offers.Count >= MaxOffers) offers.RemoveAt(0);
                offers.Add(new Offer(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(), fi.FullName, fi.Name, fi.Length, DateTime.Now));
            }
        }
        catch (Exception ex) { return ex.Message; }
        Publish();
        Changed?.Invoke();
        return null;
    }

    /// <summary>Больше не отдавать файл (ссылки на него перестают работать).</summary>
    public static void Withdraw(string id)
    {
        lock (offers) offers.RemoveAll(o => o.Id == id);
        foreach (var kv in links.Where(kv => kv.Value.OfferId == id).ToList()) links.TryRemove(kv.Key, out _);
        Publish();
        Changed?.Invoke();
    }

    public static IReadOnlyList<Offer> Offers() { lock (offers) return offers.ToList(); }

    private static void Publish()
    {
        if (!PanelHub.Watched().Contains(Topic)) return;
        string dir = Folder();
        PanelHub.Publish(Topic, new
        {
            dir = Short(dir), max = MaxBytes,
            offers = Offers().Select(o => new { id = o.Id, name = o.Name, size = o.Size }).ToList(),
        });
    }

    /// <summary>files.link {id}: одноразовая ссылка на отданный файл (dl/&lt;ключ&gt;, 60 с).</summary>
    private static object Link(string id)
    {
        Offer o;
        lock (offers) o = offers.FirstOrDefault(x => x.Id == id);
        if (o == null) throw new PanelError(L.T("Этот файл больше не отдан на ПК."));
        if (!File.Exists(o.Path)) throw new PanelError(L.T("Файла на ПК уже нет."));
        foreach (var kv in links.Where(kv => kv.Value.Until < DateTime.UtcNow).ToList()) links.TryRemove(kv.Key, out _);
        string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');
        links[key] = (o.Id, DateTime.UtcNow + LinkLife);
        return new { url = "dl/" + key, name = o.Name, size = o.Size };
    }

    internal static bool IsLink(string sub) => sub != null && sub.Length == 35 && sub.StartsWith("dl/", StringComparison.Ordinal)
                                               && sub.Skip(3).All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');

    /// <summary>
    /// GET dl/&lt;ключ&gt; (PhoneServer): весь ответ HTTP — файл потоком или отказ. Ключ — один раз и только по защищённому каналу.
    /// </summary>
    internal static async Task ServeLink(Stream stream, string sub, bool secure, bool head, CancellationToken stop)
    {
        async Task Plain(int code, string reason, string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(text);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {b.Length}\r\n" +
                "Connection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n\r\n"), stop);
            if (!head) await stream.WriteAsync(b, stop);
        }
        string key = sub[3..];
        // Ссылка сгорает при первом настоящем запросе (GET), даже если канал не тот: подсмотренная в открытой сети больше не годится.
        // HEAD её не тратит.
        (string OfferId, DateTime Until) l;
        bool found = head ? links.TryGetValue(key, out l) : links.TryRemove(key, out l);
        if (!secure) { await Plain(403, "Forbidden", L.T("Файлы — только по кабелю или в приложении с шифрованием.")); return; }
        if (!found || l.Until < DateTime.UtcNow) { await Task.Delay(300, stop); await Plain(404, "Not Found", L.T("Ссылка устарела — нажмите «Забрать» ещё раз.")); return; }
        Offer o;
        lock (offers) o = offers.FirstOrDefault(x => x.Id == l.OfferId);
        FileStream fs = null;
        try { if (o != null) fs = new FileStream(o.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan); }
        catch { fs = null; }
        if (fs == null) { await Plain(404, "Not Found", L.T("Файла на ПК уже нет.")); return; }
        await using (fs)
        {
            string ascii = new string(o.Name.Select(c => c < 128 && c >= 32 && c != '"' && c != '\\' ? c : '_').ToArray());
            string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {fs.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n" +
                            $"Content-Disposition: attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(o.Name)}\r\n" +
                            "X-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), stop);
            if (!head)
            {
                // По кускам, у каждой записи свой предел: телефон перестал читать — соединение закрывается, а не висит.
                var buf = new byte[1 << 16];
                for (int n; (n = await fs.ReadAsync(buf, stop)) > 0;)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    stall.CancelAfter(IdleMs);
                    await stream.WriteAsync(buf.AsMemory(0, n), stall.Token);
                }
            }
        }
        await stream.FlushAsync(stop);
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>
    /// Во временной папке (настоящие «Загрузки» не трогаются): имя чистится, без перезаписи, Zone.Identifier, предел, место, сумма,
    /// обрыв; через проверочный сервер — загрузка по кабелю, отказ по Wi-Fi без шифрования и без права, ссылка — один раз.
    /// </summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-files-test-" + Guid.NewGuid().ToString("N")[..8]);
        string target = Path.Combine(dir, "phone");
        Directory.CreateDirectory(dir);
        var keepFree = FreeSpace; long keepReserve = Reserve;
        IDisposable server = null;
        try
        {
            TestFolder = target;
            Check("имя: только имя файла, без папок", CleanName(@"..\..\Windows\system32\evil.dll") == "evil.dll" && CleanName("a/b/c.txt") == "c.txt");
            Check("имя: без «:» (потоки) и запрещённых знаков", CleanName("x.txt:Zone.Identifier") == "x.txt_Zone.Identifier" && CleanName("a<b>|c?.png") == "a_b__c_.png");
            Check("имя: без точек и пробелов в конце", CleanName("отчёт.pdf. . ") == "отчёт.pdf" && CleanName("...") == L.T("файл"));
            Check("имя: зарезервированные имена Windows", CleanName("CON") == "_CON" && CleanName("nul.txt") == "_nul.txt" && CleanName("com1.log") == "_com1.log" && CleanName("console.txt") == "console.txt");
            Check("имя: COM0 и LPT0 тоже", CleanName("COM0.txt") == "_COM0.txt" && CleanName("lpt0") == "_lpt0");
            Check("папка: Windows, Program Files, автозагрузка, корень диска, сеть — нельзя", FolderRefusal(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) != null
                && FolderRefusal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "x")) != null && FolderRefusal(Environment.GetFolderPath(Environment.SpecialFolder.Startup)) != null
                && FolderRefusal(@"C:\") != null && FolderRefusal(@"\\server\share\x") != null);
            string junction = Path.Combine(dir, "link-dir");
            Directory.CreateDirectory(Path.Combine(dir, "real-dir"));
            Shell.Run("cmd.exe", $"/c mklink /J \"{junction}\" \"{Path.Combine(dir, "real-dir")}\"", 15000);
            Check("папка: ссылка и папка внутри ссылки — нельзя", !Directory.Exists(junction) || (FolderRefusal(junction) != null && FolderRefusal(Path.Combine(junction, "sub")) != null));
            var keepLink = IsRealLink;
            try
            {
                // Облачная папка (ReparsePoint без цели, как OneDrive) — годится; настоящая ссылка в пути — нет. Подставные атрибуты.
                string cloud = Path.Combine(dir, "OneDrive", "Загрузки");
                IsRealLink = di => false;
                Check("папка OneDrive (облачная, не ссылка) — подходит", FolderRefusal(cloud) == null, FolderRefusal(cloud) ?? "");
                IsRealLink = di => di.Name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase);
                Check("ссылка в пути (подставная) — нельзя", FolderRefusal(cloud) != null);
            }
            finally { IsRealLink = keepLink; }
            string longName = new string('я', 300) + ".mp4";
            Check("имя: не длиннее 200, расширение сохраняется", CleanName(longName).Length == 200 && CleanName(longName).EndsWith(".mp4"));
            Check("имя: пустое — «файл»", CleanName("") == L.T("файл") && CleanName(null) == L.T("файл"));
            Check("свободное имя: (2), (3)", Candidate(target, "a.txt", 1).EndsWith("a.txt") && Candidate(target, "a.txt", 2).EndsWith("a (2).txt") && Candidate(target, "README", 3).EndsWith("README (3)"));

            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            string with = PanelSocket.TestPhone("С файлами"), without = PanelSocket.TestPhone("Без файлов"), wifi = PanelSocket.TestPhone("По Wi-Fi", secure: false);
            string idWith = Remote.Devices().Single(d => d.Name == "С файлами").Id;
            Remote.SetRights(idWith, (int)PanelRight.Files);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "Без файлов").Id, (int)PanelRight.Buttons);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "По Wi-Fi").Id, (int)PanelRight.Files);

            (int, string) Up(string token, string name, byte[] body, bool secure = true, string sha = null, long? length = null, int cut = -1)
            {
                var data = cut >= 0 ? body.Take(cut).ToArray() : body;
                using var ms = new MemoryStream(data);
                // В пуле: у главного потока проверки свой контекст синхронизации — ожидание на нём зависло бы.
                return Task.Run(() => Receive(ms, ReadOnlyMemory<byte>.Empty, length ?? body.Length, token, Uri.EscapeDataString(name), sha, secure, CancellationToken.None)).GetAwaiter().GetResult();
            }
            var bytes = Encoding.UTF8.GetBytes("привет с телефона");
            var (c1, j1) = Up(with, "фото.jpg", bytes);
            string f1 = Path.Combine(target, "фото.jpg");
            Check("загрузка: файл в папке, содержимое то же", c1 == 200 && File.Exists(f1) && File.ReadAllBytes(f1).SequenceEqual(bytes), c1 + " " + j1);
            Check("загрузка: пометка «скачано из интернета» (ZoneId=3)", File.Exists(f1 + ":Zone.Identifier") ? File.ReadAllText(f1 + ":Zone.Identifier").Contains("ZoneId=3") : TryZone(f1));
            var (c2, j2) = Up(with, "фото.jpg", new byte[] { 1, 2, 3 });
            Check("без перезаписи: второе — «(2)», первое не тронуто", c2 == 200 && j2.Contains("фото (2).jpg") && File.ReadAllBytes(f1).SequenceEqual(bytes), j2);
            string hex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Check("сумма SHA-256 — в ответе и сверяется", j1.Contains(hex) && Up(with, "s.bin", bytes, sha: hex).Item1 == 200 && Up(with, "bad.bin", bytes, sha: new string('0', 64)).Item1 == 422
                && !File.Exists(Path.Combine(target, "bad.bin")));
            Check("обрыв на середине — ничего не остаётся", Up(with, "cut.bin", bytes, cut: 5).Item1 == 400 && !File.Exists(Path.Combine(target, "cut.bin"))
                && !Directory.EnumerateFiles(target, "*.part", SearchOption.TopDirectoryOnly).Any());
            Check("больше предела — отказ", Up(with, "big.bin", bytes, length: MaxBytes + 1).Item1 == 413);
            FreeSpace = _ => (1L << 30) + 100;
            Check("мало места на диске — отказ", Up(with, "space.bin", new byte[200]).Item1 == 507 && !File.Exists(Path.Combine(target, "space.bin")));
            FreeSpace = keepFree;
            Check("без права «Файлы» — отказ", Up(without, "x.bin", bytes).Item1 == 403 && !File.Exists(Path.Combine(target, "x.bin")));
            Check("по Wi-Fi без шифрования — отказ", Up(wifi, "w.bin", bytes, secure: false).Item1 == 403 && !File.Exists(Path.Combine(target, "w.bin")));
            // Ключ, пришедший по сети без шифрования, помечается засвеченным (как вход WebSocket).
            const string plainToken = "plain-token-for-files-test-0001";
            Remote.TestAddDevice(new RemoteDevice { Id = "plain1", Name = "Открытый", Kind = "android", Rights = (int)PanelRight.Files, Exposed = false,
                TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plainToken))) });
            Check("POST up по Wi-Fi без шифрования — отказ, ключ помечен засвеченным", Up(plainToken, "p.bin", bytes, secure: false).Item1 == 403
                && Remote.Devices().Single(d => d.Id == "plain1").Exposed == true);
            string securedToken = PanelSocket.TestPhone("Защищённый");
            Check("ключ, выданный по защищённому каналу, пришёл по http — отказ, и ключ помечен засвеченным",
                Up(securedToken, "s2.bin", bytes, secure: false).Item1 == 403 && Remote.Devices().Single(d => d.Name == "Защищённый").Exposed == true);
            Check("неверный ключ — отказ", Up("нет-такого-ключа", "k.bin", bytes).Item1 == 401);
            Check("зарезервированное имя на диске — с «_»", Up(with, "CON", bytes).Item2.Contains("_CON") && File.Exists(Path.Combine(target, "_CON")));

            // Через проверочный сервер: POST up по 127.0.0.1 (кабель) и одноразовая ссылка на отданный файл.
            const string key = "filestestkey";
            server = PhoneServer.TestServer(key, out int port);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            byte[] big = new byte[300_000];
            new Random(5).NextBytes(big);
            string Post(string token, string name, byte[] body)
            {
                var head = Encoding.ASCII.GetBytes($"POST /{key}/up HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Pulse-Token: {token}\r\nX-Pulse-Name: {Uri.EscapeDataString(name)}\r\n" +
                                                   $"Content-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\n\r\n");
                return PanelSocket.Raw(port, head.Concat(body).ToArray(), 8000);
            }
            string r = Post(with, "клип.mp4", big);
            Check("по кабелю: POST up потоком (300 КБ)", PanelSocket.Code(r) == 200 && File.Exists(Path.Combine(target, "клип.mp4")) && File.ReadAllBytes(Path.Combine(target, "клип.mp4")).SequenceEqual(big), r.Length > 300 ? r[..300] : r);
            PanelSocket.TestNotLoopback = true;
            try { Check("по Wi-Fi без шифрования: POST up — отказ", PanelSocket.Code(Post(wifi, "w2.bin", bytes)) == 403 && !File.Exists(Path.Combine(target, "w2.bin"))); }
            finally { PanelSocket.TestNotLoopback = false; }

            string src = Path.Combine(dir, "отдать.cfg");
            File.WriteAllText(src, "bind q +jump");
            Check("отдать файл телефону", Give(src) == null && Offers().Any(o => o.Name == "отдать.cfg"));
            var offer = Offers().Single(o => o.Name == "отдать.cfg");
            string url;
            var link = JsonSerializer.Serialize(Link(offer.Id), PanelHub.Wire);
            using (var doc = JsonDocument.Parse(link)) url = doc.RootElement.GetProperty("url").GetString();
            string Get(string path) => PanelSocket.Raw(port, Encoding.ASCII.GetBytes($"GET /{key}/{path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"), 4000);
            PanelSocket.TestNotLoopback = true;
            string wifiGet;
            try { wifiGet = Get(url); } finally { PanelSocket.TestNotLoopback = false; }
            Check("ссылка по Wi-Fi без шифрования — отказ и сгорает", PanelSocket.Code(wifiGet) == 403 && PanelSocket.Code(Get(url)) == 404, wifiGet.Length > 200 ? wifiGet[..200] : wifiGet);
            url = JsonDocument.Parse(JsonSerializer.Serialize(Link(offer.Id), PanelHub.Wire)).RootElement.GetProperty("url").GetString();
            string Head(string path) => PanelSocket.Raw(port, Encoding.ASCII.GetBytes($"HEAD /{key}/{path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"), 4000);
            Check("HEAD ссылку не тратит", PanelSocket.Code(Head(url)) == 200);
            string g1 = Get(url), g2 = Get(url);
            Check("ссылка по кабелю — файл, с именем для сохранения", PanelSocket.Code(g1) == 200 && PanelSocket.Tail(g1) == "bind q +jump" && g1.Contains("filename*=UTF-8''"), g1.Length > 300 ? g1[..300] : g1);
            Check("ссылка — только один раз", PanelSocket.Code(g2) == 404);
            Check("чужой путь dl — 404", PanelSocket.Code(Get("dl/" + new string('a', 32))) == 404);
            Withdraw(offer.Id);
            Check("убрать из отданных", Offers().Count == 0);
            string stale = Path.Combine(target, ".0123456789ab.part"), fresh = Path.Combine(target, ".ba9876543210.part"), alien = Path.Combine(target, ".чужой.part");
            foreach (var p in new[] { stale, fresh, alien }) File.WriteAllText(p, "x");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-2)); File.SetLastWriteTimeUtc(alien, DateTime.UtcNow.AddHours(-2));
            SweepParts(null);
            Check("при запуске: старые свои .part убраны, свежие и чужие — нет", !File.Exists(stale) && File.Exists(fresh) && File.Exists(alien));
            Check("ничего не легло в настоящие «Загрузки»", Folder() == target);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            try { server?.Dispose(); } catch { }
            TestFolder = null; FreeSpace = keepFree; Reserve = keepReserve;
            PanelSocket.TestNotLoopback = false;
            lock (offers) offers.Clear();
            links.Clear();
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }

    /// <summary>Временная папка не на NTFS (альтернативных потоков нет): пометку проверить нельзя — не считается ошибкой.</summary>
    private static bool TryZone(string file)
    {
        try { File.WriteAllText(file + ":probe", "x"); File.Delete(file + ":probe"); return false; } catch { return true; }
    }
}
