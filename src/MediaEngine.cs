using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// Minimal interop for the Media Foundation Media Engine — the same hardware-accelerated video engine
/// Windows' own apps use. It renders straight into a window (MF_MEDIA_ENGINE_PLAYBACK_HWND), decoding
/// on the graphics card, so a looping wallpaper costs almost no CPU.
/// </summary>
internal static class MF
{
    public const uint MF_VERSION = 0x00020070;
    [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] public static extern int MFShutdown();
    [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(out IMFAttributes attrs, uint initialSize);

    public static readonly Guid MF_MEDIA_ENGINE_CALLBACK = new("c60381b8-83a4-41f8-a3d0-de05076849a9");
    public static readonly Guid MF_MEDIA_ENGINE_PLAYBACK_HWND = new("d988879b-67c9-4d92-baa7-6eadd446039d");
    public static readonly Guid CLSID_MFMediaEngineClassFactory = new("b44392da-499b-446b-a4cb-005fead0e6d5");

    // events (MF_MEDIA_ENGINE_EVENT)
    public const uint EVENT_ERROR = 5, EVENT_LOADEDMETADATA = 10, EVENT_PLAYING = 13, EVENT_FORMATCHANGE = 1000;

    static bool _started;
    public static void Start() { if (!_started) { MFStartup(MF_VERSION, 0); _started = true; } }

    // ------------------------------------------------------------------ one graphics device for every video
    // Without this each Media Engine opens its own Direct3D device, and with it a full set of the graphics driver's
    // buffers (tens of MB each). All the wallpaper videos share this one, created on first use.
    public static readonly Guid MF_MEDIA_ENGINE_DXGI_MANAGER = new("065702da-1094-486d-8617-ee7cc4ee4648");
    static object? _manager;
    static bool _managerTried;

    /// <summary>The shared DXGI device manager, or null (then each engine makes its own device, as before).</summary>
    public static object? DeviceManager()
    {
        if (_managerTried) return _manager;
        _managerTried = true;
        try
        {
            const uint BGRA = 0x20, VIDEO = 0x800;
            if (D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, BGRA | VIDEO, IntPtr.Zero, 0, 7 /* SDK */, out var device, out _, out var ctx) < 0) return null;
            if (ctx != IntPtr.Zero) Marshal.Release(ctx);
            var mt = (ID3D10Multithread)Marshal.GetObjectForIUnknown(device);
            mt.SetMultithreadProtected(1);   // the engines use it from their own threads
            if (MFCreateDXGIDeviceManager(out uint token, out var mgr) < 0) { Marshal.Release(device); return null; }
            int hr = mgr.ResetDevice(device, token);
            Marshal.Release(device);
            if (hr < 0) return null;
            _manager = mgr;
        }
        catch { _manager = null; }
        return _manager;
    }

    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels,
        uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("mfplat.dll")] static extern int MFCreateDXGIDeviceManager(out uint token, out IMFDXGIDeviceManager manager);
}

[ComImport, Guid("eb533d5d-2db6-40f8-97a9-494692014f07"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFDXGIDeviceManager
{
    [PreserveSig] int CloseDeviceHandle(IntPtr h);
    [PreserveSig] int GetVideoService(IntPtr h, in Guid iid, out IntPtr svc);
    [PreserveSig] int LockDevice(IntPtr h, in Guid iid, out IntPtr dev, int block);
    [PreserveSig] int OpenDeviceHandle(out IntPtr h);
    [PreserveSig] int ResetDevice(IntPtr device, uint token);
}

[ComImport, Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ID3D10Multithread
{
    [PreserveSig] void Enter();
    [PreserveSig] void Leave();
    [PreserveSig] int SetMultithreadProtected(int on);
    [PreserveSig] int GetMultithreadProtected();
}

[StructLayout(LayoutKind.Sequential)] internal struct MFVideoNormalizedRect { public float left, top, right, bottom; }
[StructLayout(LayoutKind.Sequential)] internal struct MFRect { public int left, top, right, bottom; }
[StructLayout(LayoutKind.Sequential)] internal struct MFARGB { public byte b, g, r, a; }

[ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    [PreserveSig] int GetItem(IntPtr k, IntPtr v);
    [PreserveSig] int GetItemType(IntPtr k, IntPtr t);
    [PreserveSig] int CompareItem(IntPtr k, IntPtr v, IntPtr r);
    [PreserveSig] int Compare(IntPtr a, int t, IntPtr r);
    [PreserveSig] int GetUINT32(IntPtr k, IntPtr v);
    [PreserveSig] int GetUINT64(IntPtr k, IntPtr v);
    [PreserveSig] int GetDouble(IntPtr k, IntPtr v);
    [PreserveSig] int GetGUID(IntPtr k, IntPtr v);
    [PreserveSig] int GetStringLength(IntPtr k, IntPtr v);
    [PreserveSig] int GetString(IntPtr k, IntPtr s, int n, IntPtr l);
    [PreserveSig] int GetAllocatedString(IntPtr k, IntPtr s, IntPtr l);
    [PreserveSig] int GetBlobSize(IntPtr k, IntPtr s);
    [PreserveSig] int GetBlob(IntPtr k, IntPtr b, int n, IntPtr s);
    [PreserveSig] int GetAllocatedBlob(IntPtr k, IntPtr b, IntPtr s);
    [PreserveSig] int GetUnknown(IntPtr k, IntPtr iid, IntPtr o);
    [PreserveSig] int SetItem(IntPtr k, IntPtr v);
    [PreserveSig] int DeleteItem(IntPtr k);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(in Guid k, uint v);
    [PreserveSig] int SetUINT64(in Guid k, ulong v);
    [PreserveSig] int SetDouble(in Guid k, double v);
    [PreserveSig] int SetGUID(in Guid k, in Guid v);
    [PreserveSig] int SetString(in Guid k, [MarshalAs(UnmanagedType.LPWStr)] string v);
    [PreserveSig] int SetBlob(in Guid k, IntPtr b, int n);
    [PreserveSig] int SetUnknown(in Guid k, [MarshalAs(UnmanagedType.IUnknown)] object v);
    // LockStore, UnlockStore, GetCount, GetItemByIndex, CopyAllItems follow; not needed
}

[ComImport, Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngineNotify
{
    [PreserveSig] int EventNotify(uint evt, IntPtr param1, uint param2);
}

[ComImport, Guid("4d645ace-26aa-4688-9be1-df3516990b93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngineClassFactory
{
    [PreserveSig] int CreateInstance(uint flags, IMFAttributes attrs, out IMFMediaEngine engine);
}

[ComImport, Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngine
{
    [PreserveSig] int GetError(out IntPtr err);
    [PreserveSig] int SetErrorCode(int code);
    [PreserveSig] int SetSourceElements(IntPtr elems);
    [PreserveSig] int SetSource([MarshalAs(UnmanagedType.BStr)] string url);
    [PreserveSig] int GetCurrentSource(out IntPtr url);
    [PreserveSig] ushort GetNetworkState();
    [PreserveSig] int GetPreload();
    [PreserveSig] int SetPreload(int p);
    [PreserveSig] int GetBuffered(out IntPtr r);
    [PreserveSig] int Load();
    [PreserveSig] int CanPlayType(IntPtr t, out int a);
    [PreserveSig] ushort GetReadyState();
    [PreserveSig] int IsSeeking();
    [PreserveSig] double GetCurrentTime();
    [PreserveSig] int SetCurrentTime(double t);
    [PreserveSig] double GetStartTime();
    [PreserveSig] double GetDuration();
    [PreserveSig] int IsPaused();
    [PreserveSig] double GetDefaultPlaybackRate();
    [PreserveSig] int SetDefaultPlaybackRate(double r);
    [PreserveSig] double GetPlaybackRate();
    [PreserveSig] int SetPlaybackRate(double r);
    [PreserveSig] int GetPlayed(out IntPtr r);
    [PreserveSig] int GetSeekable(out IntPtr r);
    [PreserveSig] int IsEnded();
    [PreserveSig] int GetAutoPlay();
    [PreserveSig] int SetAutoPlay(int a);
    [PreserveSig] int GetLoop();
    [PreserveSig] int SetLoop(int loop);
    [PreserveSig] int Play();
    [PreserveSig] int Pause();
    [PreserveSig] int GetMuted();
    [PreserveSig] int SetMuted(int muted);
    [PreserveSig] double GetVolume();
    [PreserveSig] int SetVolume(double v);
    [PreserveSig] int HasVideo();
    [PreserveSig] int HasAudio();
    [PreserveSig] int GetNativeVideoSize(out uint cx, out uint cy);
    [PreserveSig] int GetVideoAspectRatio(out uint cx, out uint cy);
    [PreserveSig] int Shutdown();
    [PreserveSig] int TransferVideoFrame(IntPtr dst, IntPtr src, IntPtr dstRect, IntPtr border);
    [PreserveSig] int OnVideoStreamTick(out long pts);
}

[ComImport, Guid("83015ead-b1e6-40d0-a98a-37145ffe1ad1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngineEx
{
    // IMFMediaEngine's 42 methods come first in the vtable
    [PreserveSig] int M01(); [PreserveSig] int M02(); [PreserveSig] int M03(); [PreserveSig] int M04(); [PreserveSig] int M05(); [PreserveSig] int M06();
    [PreserveSig] int M07(); [PreserveSig] int M08(); [PreserveSig] int M09(); [PreserveSig] int M10(); [PreserveSig] int M11(); [PreserveSig] int M12();
    [PreserveSig] int M13(); [PreserveSig] int M14(); [PreserveSig] int M15(); [PreserveSig] int M16(); [PreserveSig] int M17(); [PreserveSig] int M18();
    [PreserveSig] int M19(); [PreserveSig] int M20(); [PreserveSig] int M21(); [PreserveSig] int M22(); [PreserveSig] int M23(); [PreserveSig] int M24();
    [PreserveSig] int M25(); [PreserveSig] int M26(); [PreserveSig] int M27(); [PreserveSig] int M28(); [PreserveSig] int M29(); [PreserveSig] int M30();
    [PreserveSig] int M31(); [PreserveSig] int M32(); [PreserveSig] int M33(); [PreserveSig] int M34(); [PreserveSig] int M35(); [PreserveSig] int M36();
    [PreserveSig] int M37(); [PreserveSig] int M38(); [PreserveSig] int M39(); [PreserveSig] int M40(); [PreserveSig] int M41(); [PreserveSig] int M42();
    [PreserveSig] int SetSourceFromByteStream(IntPtr bs, IntPtr url);
    [PreserveSig] int GetStatistics(int type, IntPtr v);
    [PreserveSig] int UpdateVideoStream(in MFVideoNormalizedRect src, in MFRect dst, in MFARGB border);
}

/// <summary>Receives the engine's events (on an MF worker thread) and hands them to a callback.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class MediaEngineNotify : IMFMediaEngineNotify
{
    readonly Action<uint> _onEvent;
    public MediaEngineNotify(Action<uint> onEvent) => _onEvent = onEvent;
    public int EventNotify(uint evt, IntPtr p1, uint p2) { try { _onEvent(evt); } catch { } return 0; }
}
