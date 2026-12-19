using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// "Hareketli duvar kağıdı": a looping, muted video behind the desktop icons, one per monitor.
/// Windows 11 24H2+ keeps the icons (SHELLDLL_DefView) and the wallpaper layer (WorkerW) inside Progman;
/// our video window is a child of Progman placed between the two. Playback is Media Foundation's Media
/// Engine rendering straight into that window with hardware decoding. When a window covers a monitor
/// (game, full-screen video, maximised app) that monitor's video pauses, so it costs nothing while hidden.
/// </summary>
internal sealed class WallpaperManager : IDisposable
{
    // Everything here runs on a thread of its own ("Wallpaper"), never on the panel's UI thread. A child window of
    // Progman makes Windows join its thread's input queue to Explorer's desktop thread (and to everything else hosted in
    // Progman, e.g. Snowhush's overlay). Owned by the UI thread, that made the panel's windows stop getting clicks and
    // hovers whenever the desktop side lagged, while clocks and gauges kept moving (2026-12-10).
    readonly List<VideoWallpaper> _hosts = new();          // wallpaper thread only
    System.Windows.Forms.Timer? _watch;                    // wallpaper thread only
    bool _pauseWhenCovered = true;
    Thread? _thread;
    Control? _wp;                                          // marshalling window of the wallpaper thread
    volatile string[] _pannable = Array.Empty<string>();   // devices whose video is wider than the monitor

    public WallpaperManager(Control ui) { }

    /// <summary>Starts the wallpaper thread on first use; it only waits for messages when idle.</summary>
    bool EnsureThread()
    {
        if (_wp != null) return true;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _wp = new Control();
            _ = _wp.Handle;
            _watch = new System.Windows.Forms.Timer { Interval = 1000 };
            _watch.Tick += (_, _) => Trace.Time("wallpaper pause", UpdatePause);
            ready.Set();
            Application.Run();                             // this thread's own message loop (Media Engine events, timer)
        }) { IsBackground = true, Name = "Wallpaper" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(3000);
        return _wp != null;
    }

    void Post(Action a)
    {
        try { if (EnsureThread()) _wp!.BeginInvoke(a); } catch { }
    }

    /// <summary>(Re)creates the video windows from the settings (any thread; returns at once). Also after Explorer restarts.</summary>
    public void Apply(AppConfig cfg)
    {
        if (!cfg.WallpaperOn && _wp == null) return;       // never started, nothing to take down
        bool on = cfg.WallpaperOn, pause = cfg.WallpaperPauseCovered;
        var videos = new Dictionary<string, string>(cfg.WallpaperVideos);
        var pans = new Dictionary<string, float>(cfg.WallpaperPanX);
        Post(() => ApplyHere(on, pause, videos, pans));
    }

    void ApplyHere(bool on, bool pauseWhenCovered, Dictionary<string, string> videos, Dictionary<string, float> pans)
    {
        foreach (var h in _hosts) h.Dispose();
        _hosts.Clear();
        _pannable = Array.Empty<string>();
        _pauseWhenCovered = pauseWhenCovered;
        if (!on) { _watch?.Stop(); Native.TrimWorkingSet(); return; }

        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return;
        // ask Explorer for the 24H2 layout: icons layer + separate wallpaper layer inside Progman
        SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(0x1), 0, 1000, out _);
        SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);
        IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr worker = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (defView == IntPtr.Zero) return;

        var vs = SystemInformation.VirtualScreen;
        foreach (var scr in Screen.AllScreens)
        {
            string? path = videos.TryGetValue(scr.DeviceName, out var p) ? p : null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
            var r = scr.Bounds; r.Offset(-vs.X, -vs.Y);
            float pan = pans.TryGetValue(scr.DeviceName, out var pv) ? pv : 0.5f;
            try { _hosts.Add(new VideoWallpaper(_wp!, progman, defView, worker, r, scr.DeviceName, path, pan, OnPanChanged)); }
            catch { }
        }
        if (_hosts.Count > 0) _watch?.Start(); else _watch?.Stop();
    }

    void OnPanChanged() => _pannable = _hosts.Where(h => h.CanPan).Select(h => h.Device).ToArray();

    /// <summary>Pause a monitor's video while any real window covers that monitor (maximised or full
    /// screen) — not only the foreground one: a maximised browser on the other monitor hides that desktop too.</summary>
    void UpdatePause()
    {
        var covered = new HashSet<string>();
        if (_pauseWhenCovered)
        {
            uint me = (uint)Environment.ProcessId;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h) || IsDesktop(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == me) return true;
                if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;   // hidden UWP / other virtual desktop
                if ((GetWindowLong(h, -20) & 0x80) != 0) return true;                                                          // tool windows
                if (!GetWindowRect(h, out var wr)) return true;
                var scr = Screen.FromHandle(h);
                var b = scr.Bounds;
                bool fills = wr.L <= b.Left && wr.T <= b.Top && wr.R >= b.Right && wr.B >= b.Bottom;   // full screen (games, videos)
                if (fills || IsZoomed(h)) covered.Add(scr.DeviceName);
                return true;
            }, IntPtr.Zero);
        }
        foreach (var h in _hosts) h.SetPaused(covered.Contains(h.Device));
    }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

    static bool IsDesktop(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(32);
        GetClassName(h, sb, 32);
        string c = sb.ToString();
        return c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    /// <summary>Moves which part of a wider video a monitor shows (0 = left edge, 1 = right edge), live (any thread).</summary>
    public void SetPan(string device, float value)
    {
        if (_wp == null) return;
        Post(() => { foreach (var h in _hosts) if (h.Device == device) h.SetPan(value); });
    }

    /// <summary>True when the monitor's video is wider than the monitor, so there is something to slide.</summary>
    public bool CanPan(string device) => _pannable.Contains(device);

    public void Dispose()
    {
        if (_wp == null) return;
        Post(() =>
        {
            _watch?.Dispose();
            foreach (var h in _hosts) h.Dispose();
            _hosts.Clear();
            Application.ExitThread();
        });
        _thread?.Join(1500);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string c, string? n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string? n);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
}

/// <summary>One monitor's video: a child window of Progman (under the icons) with a Media Engine inside.</summary>
internal sealed class VideoWallpaper : NativeWindow, IDisposable
{
    public string Device { get; }
    readonly Control _ui;
    readonly Rectangle _rect;
    IMFMediaEngine? _engine;
    MediaEngineNotify? _notify;
    bool _paused, _shown;
    float _panX;
    public bool CanPan { get; private set; }

    readonly Action? _panChanged;

    public VideoWallpaper(Control ui, IntPtr progman, IntPtr defView, IntPtr worker, Rectangle rect, string device, string path, float panX = 0.5f, Action? panChanged = null)
    {
        _ui = ui; _rect = rect; Device = device; _panX = Math.Clamp(panX, 0, 1); _panChanged = panChanged;
        CreateHandle(new CreateParams
        {
            Parent = progman,
            Style = unchecked((int)(0x40000000 | 0x04000000 | 0x02000000)),   // WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN (shown on the first frame)
            X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height,
        });
        SetWindowPos(Handle, defView, rect.X, rect.Y, rect.Width, rect.Height, 0x0010);   // just below the icons
        if (worker != IntPtr.Zero) SetWindowPos(worker, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // Windows' still wallpaper stays below every video

        _original = path;
        string? fit = WallpaperFit.Ready(path, device, rect.Size, _panX);
        _fitted = fit != null;
        _path = fit ?? path;
        CanPan = WallpaperFit.Pannable(path, rect.Size) ?? false;
        StartEngine(0);
        if (!_fitted) RequestFit();
    }

    /// <summary>The person's video, and what actually plays: its fitted copy once there is one (WallpaperFit).</summary>
    readonly string _original;
    string _path;
    bool _fitted, _disposed;
    System.Windows.Forms.Timer? _fitTimer;

    void RequestFit()
    {
        float pan = _panX;
        WallpaperFit.Make(_original, Device, _rect.Size, pan, file =>
        {
            try { _ui.BeginInvoke(() => UseFile(file, pan)); } catch { }
        });
    }

    /// <summary>Switches to the fitted copy (unless the framing moved meanwhile); the video carries on from where it is.</summary>
    void UseFile(string file, float pan)
    {
        if (_disposed || _fitted || Math.Abs(pan - _panX) > 0.0005f) return;
        _fitted = true; _path = file;
        if (_engine == null) return;   // asleep: the next start uses it
        try { _resumeAt = _engine.GetCurrentTime(); } catch { _resumeAt = 0; }
        _engine.SetSource(_path);
        _engine.Play();
        TrayContext.ReleaseMemory();
    }
    double _resumeAt;
    long _coveredSince = -1;

    /// <summary>Creates the Media Engine and starts the video (at <paramref name="at"/> seconds).</summary>
    void StartEngine(double at)
    {
        MF.Start();
        _resumeAt = at;
        _notify = new MediaEngineNotify(OnEvent);
        MF.MFCreateAttributes(out var attrs, 3);
        attrs.SetUnknown(MF.MF_MEDIA_ENGINE_CALLBACK, _notify);
        if (MF.DeviceManager() is { } manager) attrs.SetUnknown(MF.MF_MEDIA_ENGINE_DXGI_MANAGER, manager);
        attrs.SetUINT64(MF.MF_MEDIA_ENGINE_PLAYBACK_HWND, (ulong)Handle.ToInt64());
        var factory = (IMFMediaEngineClassFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(MF.CLSID_MFMediaEngineClassFactory)!)!;
        Marshal.ThrowExceptionForHR(factory.CreateInstance(0, attrs, out var engine));
        Marshal.ReleaseComObject(factory);
        Marshal.ReleaseComObject(attrs);
        _engine = engine;
        _engine.SetMuted(1);
        _engine.SetLoop(1);
        _engine.SetSource(_path);
        _engine.Play();
    }

    // MF calls this on its own thread: hop to the UI thread
    void OnEvent(uint evt)
    {
        if (_ui.IsDisposed) return;
        try
        {
            _ui.BeginInvoke(() =>
            {
                if (_engine == null) return;
                if (evt is MF.EVENT_LOADEDMETADATA or MF.EVENT_FORMATCHANGE)
                {
                    FillMonitor();
                    if (evt == MF.EVENT_LOADEDMETADATA && _resumeAt > 0) { _engine.SetCurrentTime(_resumeAt); _resumeAt = 0; }   // woken up: carry on where it stopped
                }
                else if (evt == MF.EVENT_PLAYING && !_shown) { ShowWindow(Handle, 8 /* SW_SHOWNA */); _shown = true; }
                else if (evt == MF.EVENT_ERROR) ShowWindow(Handle, 0);   // leave Windows' still wallpaper visible
            });
        }
        catch { }
    }

    /// <summary>Crop the video to cover the whole monitor without distortion (like "Fill" for pictures).</summary>
    void FillMonitor()
    {
        if (_engine == null || _engine.GetNativeVideoSize(out uint cx, out uint cy) != 0 || cx == 0 || cy == 0) return;
        double w = _rect.Width, h = _rect.Height;
        double scale = Math.Max(w / cx, h / cy);
        double fw = Math.Min(1, w / scale / cx), fh = Math.Min(1, h / scale / cy);
        if (!_fitted)   // a fitted copy is the monitor's own size: whether the slider applies comes from the original
        {
            bool could = CanPan;
            CanPan = fw < 0.999;
            if (could != CanPan) _panChanged?.Invoke();
        }
        float left = (float)((1 - fw) * _panX);                                   // the slider picks where the window onto the video sits
        var src = new MFVideoNormalizedRect { left = left, right = left + (float)fw, top = (float)((1 - fh) / 2), bottom = (float)((1 + fh) / 2) };
        var dst = new MFRect { left = 0, top = 0, right = _rect.Width, bottom = _rect.Height };
        if (_engine is IMFMediaEngineEx ex) ex.UpdateVideoStream(src, dst, new MFARGB { a = 255 });
    }

    /// <summary>The Kadraj slider moves: the original plays (it can slide live), and two seconds after the last move a
    /// copy for the new framing is made.</summary>
    public void SetPan(float value)
    {
        _panX = Math.Clamp(value, 0, 1);
        if (_fitted)
        {
            _fitted = false; _path = _original;
            if (_engine != null)
            {
                try { _resumeAt = _engine.GetCurrentTime(); } catch { _resumeAt = 0; }
                _engine.SetSource(_path);
                _engine.Play();
            }
        }
        else FillMonitor();
        if (_fitTimer == null)
        {
            _fitTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _fitTimer.Tick += (_, _) => { _fitTimer!.Stop(); if (!_fitted) RequestFit(); };
        }
        _fitTimer.Stop(); _fitTimer.Start();
    }

    /// <summary>
    /// Called on every check. Covered: the video pauses at once; covered for longer than half a minute (a game, a
    /// maximised browser), the engine is shut down altogether — decoding two large videos holds hundreds of MB of
    /// buffers even while paused. Uncovered again, a new engine continues from the same moment.
    /// </summary>
    public void SetPaused(bool paused)
    {
        long now = Environment.TickCount64;
        if (!paused)
        {
            _coveredSince = -1;
            if (_engine == null) { try { StartEngine(_resumeAt); } catch { } return; }
            if (_paused) { _paused = false; _engine.Play(); }
            return;
        }
        if (_coveredSince < 0) _coveredSince = now;
        if (_engine == null) return;
        if (!_paused) { _paused = true; _engine.Pause(); }
        if (now - _coveredSince > 30_000) Sleep();
    }

    void Sleep()
    {
        var e = _engine; _engine = null; _paused = false;
        if (e == null) return;
        try { _resumeAt = e.GetCurrentTime(); } catch { _resumeAt = 0; }
        try { e.Shutdown(); } catch { }
        Marshal.ReleaseComObject(e);
        _notify = null;
        TrayContext.ReleaseMemory();
    }

    public void Dispose()
    {
        _disposed = true;
        _fitTimer?.Dispose(); _fitTimer = null;
        var e = _engine; _engine = null;
        if (e != null) { try { e.Shutdown(); } catch { } Marshal.ReleaseComObject(e); }
        _notify = null;
        if (Handle != IntPtr.Zero) DestroyHandle();
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
}
