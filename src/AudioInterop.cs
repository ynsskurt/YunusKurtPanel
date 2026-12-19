using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>Core Audio (MMDevice / WASAPI / endpoint volume) COM definitions.</summary>
internal static class CoreAudio
{
    public const int eRender = 0, eCapture = 1;
    public const int eConsole = 0, eMultimedia = 1, eCommunications = 2;
    public const int DEVICE_STATE_ACTIVE = 1;
    public const int CLSCTX_ALL = 23;
    public const int AUDCLNT_SHAREMODE_SHARED = 0;
    public const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const int AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] public class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection { [PreserveSig] int GetCount(out int n); [PreserveSig] int Item(int i, out IMMDevice d); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out Native.IPropertyStore ps);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, Native.PROPERTYKEY key);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devPos, out ulong qpcPos);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
        [PreserveSig] int GetChannelCount(out uint n);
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

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback { [PreserveSig] int OnNotify(IntPtr data); }

    // Undocumented but stable since Windows 7: the only way to change the default playback device.
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] public class CPolicyConfigClient { }
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }

    public static readonly Guid IID_IAudioClient = typeof(IAudioClient).GUID;
    public static readonly Guid IID_IAudioEndpointVolume = typeof(IAudioEndpointVolume).GUID;
    public static readonly Guid IID_IAudioCaptureClient = typeof(IAudioCaptureClient).GUID;
    public static readonly Guid IID_IAudioRenderClient = typeof(IAudioRenderClient).GUID;

    static readonly Native.PROPERTYKEY PKEY_FriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    public sealed record Device(string Id, string Name);

    public static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumerator();

    public static List<Device> RenderDevices() => AllRenderDevices();



    public static List<Device> AllRenderDevices()
    {
        var list = new List<Device>();
        var en = Enumerator();
        try
        {
            if (en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var col) != 0) return list;
            try
            {
                col.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    if (col.Item(i, out var d) != 0) continue;
                    try { d.GetId(out string id); list.Add(new Device(id, FriendlyName(d))); }
                    finally { Marshal.ReleaseComObject(d); }
                }
            }
            finally { Marshal.ReleaseComObject(col); }
        }
        finally { Marshal.ReleaseComObject(en); }
        return list;
    }

    static readonly Native.PROPERTYKEY PKEY_FormFactor = new() { fmtid = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), pid = 0 };
    const int DigitalAudioDisplayDevice = 9;

    /// <summary>Speakers inside a monitor or TV (HDMI / DisplayPort audio), whatever the graphics card's make.</summary>
    public static bool IsDisplaySpeaker(string id)
    {
        try
        {
            if (Enumerator().GetDevice(id, out var d) != 0) return false;
            d.OpenPropertyStore(0, out var ps);
            var key = PKEY_FormFactor;
            return ps.GetValue(ref key, out var v) == 0 && (int)(long)v.ptr == DigitalAudioDisplayDevice;
        }
        catch { return false; }
    }

    public static string FriendlyName(IMMDevice d)
    {
        try
        {
            d.OpenPropertyStore(0, out var ps);
            try
            {
                var key = PKEY_FriendlyName;
                ps.GetValue(ref key, out var v);
                try { return Marshal.PtrToStringUni(v.ptr) ?? "?"; }
                finally { PropVariantClear(ref v); }   // the name string belongs to us: free it
            }
            finally { Marshal.ReleaseComObject(ps); }
        }
        catch { return "?"; }
    }

    public static string? DefaultRenderId()
    {
        var en = Enumerator();
        try
        {
            if (en.GetDefaultAudioEndpoint(eRender, eMultimedia, out var d) != 0) return null;
            try { d.GetId(out string id); return id; }
            finally { Marshal.ReleaseComObject(d); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Native.PROPVARIANT v);

    public static void SetDefault(string id)
    {
        var pc = (IPolicyConfig)new CPolicyConfigClient();
        pc.SetDefaultEndpoint(id, eConsole);
        pc.SetDefaultEndpoint(id, eMultimedia);
    }

    /// <summary>"3 - VG279QE5A (AMD High Definition Audio Device)" → "VG279QE5A"; "Asus VG27 (AMD …)" → "Asus VG27".</summary>
    public static string ShortName(string name)
    {
        string s = name;
        int p = s.IndexOf(" (", StringComparison.Ordinal);
        if (p > 0) s = s[..p];
        if (s.Length > 4 && char.IsDigit(s[0]) && s[1..].StartsWith(" - ")) s = s[4..];
        return s;
    }

    public static IAudioEndpointVolume? Volume(string id)
    {
        if (Enumerator().GetDevice(id, out var d) != 0) return null;
        var iid = IID_IAudioEndpointVolume;
        return d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) == 0 ? (IAudioEndpointVolume)o : null;
    }
}
