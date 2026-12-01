using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PulsePC.Services;

/// <summary>
/// Подставной сервер obs-websocket v5 для самопроверки и пробы страницы (настоящий OBS не нужен и не трогается): 127.0.0.1,
/// свободный порт, вход с паролем (Hello → Identify → Identified), Reidentify, запросы (op 6 → op 7) и события (op 5) по подпискам.
/// Сцены «Игра», «Камера», «Перерыв», «Начало»; входы «Камера» (без звука), «Микрофон», «Звук рабочего стола», «Музыка».
/// Уровни (InputVolumeMeters) — раз в 50 мс, только тем, кто на них подписан. Считает запросы по видам (Count) и соединения.
/// </summary>
internal sealed class ObsFake : IDisposable
{
    private sealed class Client { public WebSocket Ws; public TcpClient Tcp; public int Subs; public readonly SemaphoreSlim Send = new(1, 1); }
    private sealed class In { public string Name, Kind; public bool Audio; public double Mul = 1; public bool Muted; }

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly List<Client> clients = new();
    private readonly ConcurrentDictionary<string, int> calls = new();
    private readonly string password, salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), challenge = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
    private readonly object gate = new();
    private readonly List<string> sceneOrder = new() { "Начало", "Перерыв", "Камера", "Игра" };      // как в OBS: снизу вверх
    private readonly List<In> inputs = new()
    {
        new() { Name = "Камера", Kind = "dshow_input" },
        new() { Name = "Микрофон", Kind = "wasapi_input_capture", Audio = true },
        new() { Name = "Звук рабочего стола", Kind = "wasapi_output_capture", Audio = true, Mul = 0.6 },
        new() { Name = "Музыка", Kind = "ffmpeg_source", Audio = true, Mul = 0.3, Muted = true },
    };
    private readonly Timer meters;
    private long streamAt, recAt;
    private long bytes;

    public int Port { get; }
    public int Connections;
    public bool Authenticated, Streaming, Recording, Studio;
    public string Program = "Игра", Preview = "Камера";
    public int Subscriptions { get { lock (gate) return clients.Count == 0 ? -1 : clients[^1].Subs; } }

    public ObsFake(string password = "")
    {
        this.password = password ?? "";
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Accept();
        meters = new Timer(_ => Meters(), null, 50, 50);
    }

    public int Count(string request) => calls.TryGetValue(request, out int n) ? n : 0;
    public bool Muted(string name) { lock (gate) return inputs.First(i => i.Name == name).Muted; }
    public double Volume(string name) { lock (gate) return inputs.First(i => i.Name == name).Mul; }

    // ───────────── Что делает человек в самом OBS ─────────────

    public void SetStream(bool on)
    {
        lock (gate) { if (Streaming == on) return; Streaming = on; streamAt = on ? Environment.TickCount64 : 0; bytes = 0; }
        Emit("StreamStateChanged", new { outputActive = on, outputState = on ? "OBS_WEBSOCKET_OUTPUT_STARTED" : "OBS_WEBSOCKET_OUTPUT_STOPPED" }, 1 << 6);
    }

    public void SetRecord(bool on)
    {
        lock (gate) { if (Recording == on) return; Recording = on; recAt = on ? Environment.TickCount64 : 0; }
        Emit("RecordStateChanged", new { outputActive = on, outputState = on ? "OBS_WEBSOCKET_OUTPUT_STARTED" : "OBS_WEBSOCKET_OUTPUT_STOPPED", outputPath = (string)null }, 1 << 6);
    }

    public void SetScene(string name)
    {
        lock (gate) Program = name;
        Emit("CurrentProgramSceneChanged", new { sceneName = name }, 1 << 2);
    }

    public void SetStudio(bool on)
    {
        lock (gate) Studio = on;
        Emit("StudioModeStateChanged", new { studioModeEnabled = on }, 1 << 10);
    }

    /// <summary>Оборвать все соединения (OBS закрыли).</summary>
    public void DropAll()
    {
        Client[] list;
        lock (gate) { list = clients.ToArray(); clients.Clear(); }
        foreach (var c in list) { try { c.Ws.Abort(); } catch { } try { c.Tcp.Client.Close(0); c.Tcp.Dispose(); } catch { } }
    }

    // ───────────── Сервер ─────────────

    private async Task Accept()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false); } catch { return; }
            _ = Serve(tcp);
        }
    }

    private async Task Serve(TcpClient tcp)
    {
        using var _ = tcp;
        var stream = tcp.GetStream();
        Client c = null;
        try
        {
            // Рукопожатие WebSocket вручную: заголовки до пустой строки, ответ 101 с Sec-WebSocket-Accept.
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one, stop.Token).ConfigureAwait(false) == 0 || head.Length > 8192) return;
                head.Append((char)one[0]);
            }
            Interlocked.Increment(ref Connections);
            string key = head.ToString().Split("\r\n").Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase)).Select(p => p[1].Trim()).FirstOrDefault() ?? "";
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\nSec-WebSocket-Protocol: obswebsocket.json\r\n\r\n"), stop.Token).ConfigureAwait(false);
            var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, SubProtocol = "obswebsocket.json", KeepAliveInterval = TimeSpan.Zero });
            c = new Client { Ws = ws, Tcp = tcp };
            // Без пароля OBS не присылает поле authentication вовсе.
            if (password.Length > 0) await SendTo(c, new { op = 0, d = new { obsWebSocketVersion = "5.5.0", rpcVersion = 1, authentication = new { challenge, salt } } }).ConfigureAwait(false);
            else await SendTo(c, new { op = 0, d = new { obsWebSocketVersion = "5.5.0", rpcVersion = 1 } }).ConfigureAwait(false);
            using (var id = await Read(ws).ConfigureAwait(false))
            {
                if (id == null || id.RootElement.GetProperty("op").GetInt32() != 1) return;
                var d = id.RootElement.GetProperty("d");
                if (password.Length > 0)
                {
                    string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
                    string want = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
                    string got = d.TryGetProperty("authentication", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "";
                    if (got != want) { await ws.CloseAsync((WebSocketCloseStatus)4009, "Authentication failed.", CancellationToken.None).ConfigureAwait(false); return; }
                    Authenticated = true;
                }
                c.Subs = d.TryGetProperty("eventSubscriptions", out var es) && es.ValueKind == JsonValueKind.Number ? es.GetInt32() : (1 << 11) - 1;
            }
            await SendTo(c, new { op = 2, d = new { negotiatedRpcVersion = 1 } }).ConfigureAwait(false);
            lock (gate) clients.Add(c);
            while (!stop.IsCancellationRequested)
            {
                using var msg = await Read(ws).ConfigureAwait(false);
                if (msg == null) return;
                var r = msg.RootElement;
                int op = r.GetProperty("op").GetInt32();
                var d = r.GetProperty("d");
                if (op == 3)
                {
                    if (d.TryGetProperty("eventSubscriptions", out var es) && es.ValueKind == JsonValueKind.Number) lock (gate) c.Subs = es.GetInt32();
                    await SendTo(c, new { op = 2, d = new { negotiatedRpcVersion = 1 } }).ConfigureAwait(false);
                }
                else if (op == 6)
                {
                    string type = d.GetProperty("requestType").GetString() ?? "", rid = d.GetProperty("requestId").GetString() ?? "";
                    calls.AddOrUpdate(type, 1, (_, n) => n + 1);
                    var data = d.TryGetProperty("requestData", out var rd) ? rd : default;
                    object resp; int code = 100; string comment = null;
                    try { resp = Handle(type, data); }
                    catch (FakeError e) { resp = null; code = e.Code; comment = e.Message; }
                    await SendTo(c, new { op = 7, d = new { requestType = type, requestId = rid, requestStatus = new { result = code == 100, code, comment }, responseData = resp } }).ConfigureAwait(false);
                }
            }
        }
        catch { }
        finally { if (c != null) lock (gate) clients.Remove(c); }
    }

    private sealed class FakeError : Exception { public int Code; public FakeError(int code, string m) : base(m) => Code = code; }

    private object Handle(string type, JsonElement d)
    {
        string S(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        In Inp() { var n = S("inputName"); lock (gate) return inputs.FirstOrDefault(i => i.Name == n) ?? throw new FakeError(600, "No source was found by the name of `" + n + "`."); }
        long now = Environment.TickCount64;
        switch (type)
        {
            case "GetStreamStatus":
                lock (gate)
                {
                    long dur = Streaming ? now - streamAt : 0;
                    if (Streaming) bytes += 750_000;          // ~6000 кбит/с при опросе раз в 2 с
                    return new { outputActive = Streaming, outputReconnecting = false, outputTimecode = "00:00:00.000", outputDuration = dur, outputCongestion = 0.0, outputBytes = bytes, outputSkippedFrames = 0, outputTotalFrames = dur / 16 };
                }
            case "GetRecordStatus":
                lock (gate) return new { outputActive = Recording, outputPaused = false, outputTimecode = "00:00:00.000", outputDuration = Recording ? now - recAt : 0, outputBytes = 0 };
            case "GetReplayBufferStatus": throw new FakeError(604, "Replay buffer is not available.");
            case "SaveReplayBuffer": throw new FakeError(501, "Replay buffer is not active.");
            case "GetStudioModeEnabled": lock (gate) return new { studioModeEnabled = Studio };
            case "GetSceneList":
                lock (gate) return new { currentProgramSceneName = Program, currentPreviewSceneName = Studio ? Preview : null, scenes = sceneOrder.Select((n, i) => new { sceneIndex = i, sceneName = n }).ToList() };
            case "GetCurrentPreviewScene":
                lock (gate) { if (!Studio) throw new FakeError(506, "Studio mode is not active."); return new { currentPreviewSceneName = Preview }; }
            case "SetCurrentProgramScene":
            {
                string n = S("sceneName");
                lock (gate) if (!sceneOrder.Contains(n)) throw new FakeError(600, "No source was found by the name of `" + n + "`.");
                SetScene(n);
                return null;
            }
            case "SetCurrentPreviewScene":
            {
                string n = S("sceneName");
                lock (gate) { if (!Studio) throw new FakeError(506, "Studio mode is not active."); Preview = n; }
                Emit("CurrentPreviewSceneChanged", new { sceneName = n }, 1 << 2);
                return null;
            }
            case "StartStream": if (Streaming) throw new FakeError(500, "The stream output is already active."); SetStream(true); return null;
            case "StopStream": if (!Streaming) throw new FakeError(501, "The stream output is not active."); SetStream(false); return null;
            case "ToggleStream": SetStream(!Streaming); return new { outputActive = Streaming };
            case "StartRecord": if (Recording) throw new FakeError(500, "The record output is already active."); SetRecord(true); return null;
            case "StopRecord": if (!Recording) throw new FakeError(501, "The record output is not active."); SetRecord(false); return new { outputPath = "C:\\fake.mkv" };
            case "ToggleRecord": SetRecord(!Recording); return new { outputActive = Recording };
            case "GetInputList":
                lock (gate) return new { inputs = inputs.Select(i => new { inputName = i.Name, inputKind = i.Kind, unversionedInputKind = i.Kind }).ToList() };
            case "GetInputVolume":
            {
                var i = Inp();
                if (!i.Audio) throw new FakeError(604, "The specified input does not support audio.");
                return new { inputVolumeMul = i.Mul, inputVolumeDb = i.Mul <= 0 ? -100.0 : 20 * Math.Log10(i.Mul) };
            }
            case "GetInputMute":
            {
                var i = Inp();
                if (!i.Audio) throw new FakeError(604, "The specified input does not support audio.");
                return new { inputMuted = i.Muted };
            }
            case "SetInputVolume":
            {
                var i = Inp();
                double mul = d.TryGetProperty("inputVolumeMul", out var m) ? m.GetDouble() : i.Mul;
                lock (gate) i.Mul = mul;
                Emit("InputVolumeChanged", new { inputName = i.Name, inputVolumeMul = mul, inputVolumeDb = mul <= 0 ? -100.0 : 20 * Math.Log10(mul) }, 1 << 3);
                return null;
            }
            case "SetInputMute":
            {
                var i = Inp();
                bool on = d.TryGetProperty("inputMuted", out var m) && m.ValueKind == JsonValueKind.True;
                lock (gate) i.Muted = on;
                Emit("InputMuteStateChanged", new { inputName = i.Name, inputMuted = on }, 1 << 3);
                return null;
            }
            case "GetSourceScreenshot":
                return new { imageData = "data:image/jpeg;base64," + Convert.ToBase64String(SampleJpeg(S("sourceName"))) };
        }
        throw new FakeError(204, "Your request type is not valid.");
    }

    private static readonly ConcurrentDictionary<string, byte[]> jpegs = new();

    /// <summary>Картинка сцены: однотонный JPEG 320×180 своего цвета у каждой сцены (WPF, без файлов).</summary>
    private static byte[] SampleJpeg(string scene) => jpegs.GetOrAdd(scene, s =>
    {
        try
        {
            int h = Math.Abs(s.GetHashCode());
            var px = new byte[320 * 180 * 3];
            for (int i = 0; i < px.Length; i += 3) { px[i] = (byte)(60 + h % 120); px[i + 1] = (byte)(40 + h / 7 % 100); px[i + 2] = (byte)(50 + h / 13 % 140); }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(320, 180, 96, 96, System.Windows.Media.PixelFormats.Rgb24, null, px, 320 * 3);
            var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 60 };
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }; }
    });

    private void Meters()
    {
        Client[] list;
        lock (gate) list = clients.Where(c => (c.Subs & (1 << 16)) != 0).ToArray();
        if (list.Length == 0) return;
        double t = Environment.TickCount64 / 300.0;
        object data;
        lock (gate)
            data = new
            {
                inputs = inputs.Where(i => i.Audio).Select((i, k) =>
                {
                    double peak = i.Muted ? 0 : Math.Clamp(0.25 + 0.2 * Math.Sin(t + k), 0, 1) * i.Mul;
                    return new { inputName = i.Name, inputLevelsMul = new[] { new[] { peak * 0.7, peak, peak }, new[] { peak * 0.6, peak * 0.9, peak } } };
                }).ToList(),
            };
        foreach (var c in list) _ = SendTo(c, new { op = 5, d = new { eventType = "InputVolumeMeters", eventIntent = 1 << 16, eventData = data } });
    }

    private void Emit(string type, object data, int bit)
    {
        Client[] list;
        lock (gate) list = clients.Where(c => (c.Subs & bit) != 0).ToArray();
        foreach (var c in list) _ = SendTo(c, new { op = 5, d = new { eventType = type, eventIntent = bit, eventData = data } });
    }

    private async Task SendTo(Client c, object msg)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg));
        await c.Send.WaitAsync().ConfigureAwait(false);
        try { await c.Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false); }
        catch { }
        finally { c.Send.Release(); }
    }

    private static async Task<JsonDocument> Read(WebSocket ws)
    {
        var buf = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult r;
            try { r = await ws.ReceiveAsync(buf, CancellationToken.None).ConfigureAwait(false); } catch { return null; }
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        try { return JsonDocument.Parse(ms.ToArray()); } catch { return null; }
    }

    public void Dispose()
    {
        try { stop.Cancel(); } catch { }
        try { meters.Dispose(); } catch { }
        try { listener.Stop(); } catch { }
        DropAll();
    }
}
