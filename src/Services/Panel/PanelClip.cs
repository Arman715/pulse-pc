using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Буфер обмена телефона и компьютера (разбор B6, «Буфер»). Право PanelRight.Clipboard — только по защищённому каналу
/// (кабель или приложение с TLS): в буфере бывают пароли.
///  • clip.set {text} — телефон → ПК: текст, который в JSON занимает не больше MaxBytes байт UTF-8 (сообщение WebSocket — до 64 КБ);
///  • clip.get — ПК → телефон, только по нажатию «Забрать» на телефоне, без автосинхронизации: ответ {text}.
/// На телефоне текст кладёт в буфер и берёт из него мост приложения PulseAndroid.copy/paste (только по защищённому каналу).
/// Буфер Windows — в своём потоке STA с повторами: другая программа может держать его открытым (CLIPBRD_E_CANT_OPEN).
/// </summary>
public static class PanelClip
{
    /// <summary>
    /// Предел текста за раз — по байтам UTF-8 в JSON (с экранированием), а не по знакам: сообщение WebSocket — до 64 КБ,
    /// остальное — на служебные поля. Кириллица — 2 байта на знак, смайлики — 4, кавычки и переводы строк — по 2.
    /// </summary>
    public const int MaxBytes = 60_000;

    /// <summary>Сколько байт текст займёт в сообщении (UTF-8, JSON-экранирование как у PanelHub.Wire).</summary>
    internal static int WireBytes(string text) => Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(text ?? "", PanelHub.Wire));

    /// <summary>Подмена буфера Windows в самопроверке (настоящий буфер человека не трогается).</summary>
    internal static Func<string> TestRead;
    internal static Action<string> TestWrite;

    private static int hooked;

    /// <summary>Команды clip.set и clip.get (из PanelHub при запуске).</summary>
    internal static void Hook()
    {
        if (Interlocked.Exchange(ref hooked, 1) == 1) return;
        PanelHub.Command("clip.set", PanelRight.Clipboard, (_, a) =>
        {
            string text = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (text == null) throw new PanelError(L.T("Нет текста."));
            if (WireBytes(text) > MaxBytes) throw new PanelError(L.F("Слишком длинный текст: за раз — не больше {0} КБ (около {1} знаков кириллицы).", MaxBytes / 1000, MaxBytes / 2000));
            Write(text);
            return new { chars = text.Length };
        });
        PanelHub.Command("clip.get", PanelRight.Clipboard, (_, _) =>
        {
            string text = Read() ?? "";
            if (WireBytes(text) > MaxBytes) throw new PanelError(L.F("В буфере компьютера слишком длинный текст: больше {0} КБ (около {1} знаков кириллицы).", MaxBytes / 1000, MaxBytes / 2000));
            return new { text };
        });
    }

    private static void Write(string text)
    {
        if (TestWrite != null) { TestWrite(text); return; }
        // Текст с телефона не попадает в журнал буфера Windows (Win+V) и в облачный буфер: там бывают пароли.
        Sta(() =>
        {
            var data = new System.Windows.DataObject();
            data.SetText(text, System.Windows.TextDataFormat.UnicodeText);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
            System.Windows.Clipboard.SetDataObject(data, true);
        });
    }

    private static string Read()
    {
        if (TestRead != null) return TestRead();
        string text = null;
        Sta(() => text = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : "");
        return text;
    }

    /// <summary>Действие с буфером в отдельном потоке STA; занят — до 10 попыток через 50 мс, потом понятная ошибка.</summary>
    private static void Sta(Action act)
    {
        Exception last = null;
        var th = new Thread(() =>
        {
            for (int i = 0; i < 10; i++)
            {
                try { act(); last = null; return; }
                catch (COMException ex) { last = ex; Thread.Sleep(50); }
                catch (ExternalException ex) { last = ex; Thread.Sleep(50); }
            }
        }) { IsBackground = true };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        if (!th.Join(3000)) throw new PanelError(L.T("Буфер обмена компьютера не ответил."));
        if (last != null) throw new PanelError(L.T("Буфер обмена компьютера занят другой программой. Попробуйте ещё раз."));
    }

    // ───────────── Самопроверка ─────────────

    /// <summary>Подставной буфер; проверочный сервер: с правом по кабелю — туда и обратно, без права, по Wi-Fi без шифрования и сверх предела — отказ.</summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        int n = 0;
        void Check(string what, bool ok, string detail = "") { n++; if (!ok) fails.Add(what + (detail.Length > 0 ? " — " + detail : "")); }
        string dir = Path.Combine(Path.GetTempPath(), "PulsePC-clip-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        IDisposable server = null;
        string pc = "на компьютере";
        try
        {
            Hook();
            TestRead = () => pc;
            TestWrite = t => pc = t;
            Remote.TestFolder = dir; Remote.testOn = true; Remote.ResetDevices();
            PanelLayouts.TestFolder = dir; PanelLayouts.ResetCache();
            string with = PanelSocket.TestPhone("С буфером"), without = PanelSocket.TestPhone("Без буфера"), wifiPhone = PanelSocket.TestPhone("По Wi-Fi", secure: false);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "По Wi-Fi").Id, (int)PanelRight.Clipboard);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "С буфером").Id, (int)PanelRight.Clipboard);
            Remote.SetRights(Remote.Devices().Single(d => d.Name == "Без буфера").Id, (int)PanelRight.Buttons);
            const string key = "cliptestkey2";
            server = PhoneServer.TestServer(key, out int port);
            if (server == null) throw new InvalidOperationException("сервер не поднялся");
            var uri = new Uri($"ws://127.0.0.1:{port}/{key}/ws");
            string origin = $"http://127.0.0.1:{port}";
            Task.Run(async () =>
            {
                async Task<string> Cmd(string token, string op, object args)
                {
                    var c = await PanelHub.TestClient.Login(uri, origin, token);
                    try
                    {
                        await c.Wait(e => e.GetProperty("t").GetString() == "state", 3000);
                        await c.Say(new { t = "cmd", id = 5, op, args });
                        var ack = await c.Wait(e => e.GetProperty("t").GetString() == "ack", 3000);
                        return ack?.GetRawText() ?? "нет ответа";
                    }
                    finally { c.Drop(); }
                }
                string got = await Cmd(with, "clip.get", null);
                Check("ПК → телефон по нажатию: текст буфера ПК", got.Contains("\"ok\":true") && got.Contains("на компьютере"), got);
                string put = await Cmd(with, "clip.set", new { text = "с телефона: Ёлка 🎄" });
                Check("телефон → ПК: текст в буфере ПК", put.Contains("\"ok\":true") && pc == "с телефона: Ёлка 🎄", put + " / " + pc);
                string big = await Cmd(with, "clip.set", new { text = new string('a', MaxBytes + 1) });
                Check("предел — по байтам UTF-8 в JSON, а не по знакам", WireBytes("я") == 4 && WireBytes("a") == 3 && WireBytes("\"") == 4 && WireBytes(new string('я', 30_000)) > MaxBytes);
                Check("длиннее предела — отказ, буфер не тронут", big.Contains("\"ok\":false") && pc == "с телефона: Ёлка 🎄", big.Length > 200 ? big[..200] : big);
                string noRight = await Cmd(without, "clip.get", null);
                Check("без права «Буфер обмена» — отказ", noRight.Contains("\"ok\":false") && !noRight.Contains("Ёлка"), noRight);
                PanelSocket.TestNotLoopback = true;
                try
                {
                    string wifi = await Cmd(wifiPhone, "clip.get", null);
                    Check("по Wi-Fi без шифрования — отказ (право только по защищённому каналу)", wifi.Contains("\"ok\":false") && !wifi.Contains("Ёлка"), wifi);
                }
                finally { PanelSocket.TestNotLoopback = false; }
            }).Wait(30000);
        }
        catch (Exception ex) { fails.Add("исключение: " + ex.Message); }
        finally
        {
            try { server?.Dispose(); } catch { }
            TestRead = null; TestWrite = null;
            PanelSocket.TestNotLoopback = false;
            Remote.testOn = false; Remote.TestFolder = null; Remote.ResetDevices();
            PanelLayouts.TestFolder = null; PanelLayouts.ResetCache();
            try { Directory.Delete(dir, true); } catch { }
        }
        return fails.Count == 0 ? $"OK ({n} проверок)" : "FAIL: " + string.Join("; ", fails);
    }
}
