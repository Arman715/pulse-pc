using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PulsePC.Services;

/// <summary>
/// Прежний микшер пульта (адреса GET/POST /{ключ}/mix, страница до плана 2): громкость системы и программ, устройство вывода,
/// микрофон. Сам с Core Audio больше не работает — всё через AudioWorker (один поток звука, уведомления). Здесь же объявления
/// интерфейсов Core Audio, которыми пользуется AudioWorker. «Вернуть как было» — громкости до первого изменения с телефона.
/// </summary>
public static class RemoteMixer
{
    public sealed record Channel(string Key, string Name, int Volume, bool Muted, string Icon);
    public sealed record Output(string Id, string Name, bool Default);
    public sealed record State(int Master, bool MasterMuted, List<Channel> Apps, List<Output> Outputs, string Mic, bool MicOn, double MicLevel, bool CanReset);

    private static readonly object Gate = new();
    private static int? savedMaster;
    private static readonly Dictionary<string, int> savedApps = new(StringComparer.OrdinalIgnoreCase);

    public static State Read()
    {
        var s = AudioWorker.State();
        var outCh = s.Channels.FirstOrDefault(c => c.Ch == "out");
        var apps = s.Channels.Where(c => c.Ch.StartsWith("app:", StringComparison.Ordinal) && !c.Silent)
            .Select(c => new Channel(ProcessOf(c), c.Name, Percent(c.Level), c.Muted, c.IconId))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Take(12).ToList();
        var outs = s.Outputs.Select(o => new Output(o.Id, o.Name, o.Id == s.OutputId)).ToList();
        var mic = MicChannel(s);
        double level = mic == null ? 0 : Math.Round(Math.Clamp(AudioWorker.PeakNow("mic"), 0, 1), 3);
        bool can;
        lock (Gate) can = savedMaster != null || savedApps.Count > 0;
        return new State(outCh == null ? 0 : Percent(outCh.Level), outCh?.Muted ?? false, apps, outs, mic?.Device ?? "", mic != null && !mic.Muted, level, can);
    }

    /// <summary>Изменение с телефона. what: master | app | output | mic | mute | reset. null — получилось, иначе причина.</summary>
    public static string Set(string what, string key, int value, bool on)
    {
        try
        {
            var s = AudioWorker.State();
            switch (what)
            {
                case "master":
                {
                    var o = s.Channels.FirstOrDefault(c => c.Ch == "out");
                    if (o == null) return L.T("нет устройства вывода");
                    lock (Gate) savedMaster ??= Percent(o.Level);
                    AudioWorker.Set("out", Math.Clamp(value, 0, 100) / 100.0);
                    return null;
                }
                case "app":
                {
                    var hit = s.Channels.Where(c => c.Ch.StartsWith("app:", StringComparison.Ordinal) && !c.Silent && string.Equals(ProcessOf(c), key, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hit.Count == 0) return L.T("эта программа сейчас не играет звук");
                    foreach (var c in hit)
                    {
                        lock (Gate) if (!savedApps.ContainsKey(c.Ch)) savedApps[c.Ch] = Percent(c.Level);
                        AudioWorker.Set(c.Ch, Math.Clamp(value, 0, 100) / 100.0);
                    }
                    return null;
                }
                case "output":
                    if (!s.Outputs.Any(d => d.Id == key)) return L.T("такого устройства нет");
                    return AudioWorker.OutputNow(key);
                case "mic":
                    if (MicChannel(s) == null) return L.T("нет микрофона");
                    return AudioWorker.MuteNow("mic", !on);
                case "mute":
                    if (!s.Channels.Any(c => c.Ch == "out")) return L.T("нет устройства вывода");
                    return AudioWorker.MuteNow("out", on);
                case "reset":
                {
                    int? m; Dictionary<string, int> apps;
                    lock (Gate) { m = savedMaster; apps = new(savedApps, StringComparer.OrdinalIgnoreCase); savedMaster = null; savedApps.Clear(); }
                    if (m is int mv) AudioWorker.Set("out", mv / 100.0);
                    foreach (var (ch, lv) in apps) AudioWorker.Set(ch, lv / 100.0);
                    return null;
                }
            }
            return L.T("неизвестная команда микшера");
        }
        catch (Exception ex) { Log.Error("пульт: микшер " + what, ex); return ex.Message; }
    }

    /// <summary>Микрофон, который глушит кнопка: «для связи», если он отличается от основного.</summary>
    private static AudioChannel MicChannel(AudioState s) =>
        s.Channels.FirstOrDefault(c => c.Ch == "mic:comms") ?? s.Channels.FirstOrDefault(c => c.Ch == "mic:console");

    /// <summary>Имя процесса канала программы (прежний ключ страницы): значок канала — «p:имя».</summary>
    private static string ProcessOf(AudioChannel c) => c.IconId.StartsWith("p:", StringComparison.Ordinal) ? c.IconId[2..] : c.Name;

    private static int Percent(double level) => (int)Math.Round(Math.Clamp(level, 0, 1) * 100);

    /// <summary>
    /// Файл программы по имени процесса (для значка в микшере). Процесс открывается только с правом
    /// PROCESS_QUERY_LIMITED_INFORMATION (память чужого процесса не читается). null — не нашлась или нет доступа.
    /// </summary>
    public static string ExeOf(string process)
    {
        string known = AudioWorker.ImageOf(process);
        if (known != null) return known;
        foreach (var p in Process.GetProcessesByName(process))
            using (p)
            {
                string f = ProcessInfo.ImageAndAumid(p.Id).Image;
                if (!string.IsNullOrEmpty(f)) return f;
            }
        return null;
    }

    // ================================================================ Core Audio (для AudioWorker)
    // Все методы, которые вызывает программа, — [PreserveSig]: возвращают HRESULT как есть. Методы обратных вызовов
    // (уведомления) — void без PreserveSig: среда сама возвращает S_OK, исключение превращается в код ошибки.

    internal const int FlowRender = 0, FlowCapture = 1;
    internal const int RoleConsole = 0, RoleCommunications = 2;
    internal const int DeviceStateActive = 1;
    internal const int ClsctxAll = 23;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid Fmtid;
        public uint Pid;
        public PropertyKey(string fmtid, uint pid) { Fmtid = new Guid(fmtid); Pid = pid; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr a;
        public IntPtr b;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref PropVariant pv);

    /// <summary>Уведомления о устройствах: добавлено, удалено, включено/выключено, сменилось основное.</summary>
    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback n);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback n);
        [PreserveSig] int GetChannelCount(out uint c);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Громкость или «выключено» устройства изменились. data — AUDIO_VOLUME_NOTIFICATION_DATA: GUID контекста, BOOL, float.</summary>
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        void OnNotify(IntPtr data);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
        [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification n);
        [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification n);
    }

    /// <summary>Новый сеанс на устройстве. Приходит только после одного GetSessionEnumerator (особенность Windows).</summary>
    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionNotification
    {
        void OnSessionCreated(IntPtr session);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetSession(int i, out IAudioSessionControl2 s);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int s);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string n);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string n, ref Guid c);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string p);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string p, ref Guid c);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid c);
        [PreserveSig] int RegisterAudioSessionNotification(IAudioSessionEvents n);
        [PreserveSig] int UnregisterAudioSessionNotification(IAudioSessionEvents n);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string s);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string s);
        [PreserveSig] int GetProcessId(out uint pid);
        /// <summary>S_OK (0) — «Системные звуки», S_FALSE (1) — обычный сеанс.</summary>
        [PreserveSig] int IsSystemSoundsSession();
    }

    /// <summary>События сеанса: громкость, состояние (0 — тишина, 1 — звучит, 2 — закрыт), отключение.</summary>
    [ComImport, Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEvents
    {
        // Контекст (LPCGUID) — указатель: кто менял без своего GUID, тот передаёт NULL (ref Guid упал бы на нём).
        void OnDisplayNameChanged([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr ctx);
        void OnIconPathChanged([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr ctx);
        void OnSimpleVolumeChanged(float level, [MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr ctx);
        void OnChannelVolumeChanged(uint count, IntPtr levels, uint changed, IntPtr ctx);
        void OnGroupingParamChanged(IntPtr group, IntPtr ctx);
        void OnStateChanged(int state);
        void OnSessionDisconnected(int reason);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Поток записи «Слушать уровень» (общий режим): данные сразу выбрасываются.</summary>
    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int flags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long period, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
