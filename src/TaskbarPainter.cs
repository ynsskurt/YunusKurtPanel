using System.Diagnostics;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// The taskbar's look without TranslucentTB (user's request 2026-12-06): yktaskbar.dll (Rust, next to the panel) is
/// loaded into Explorer and repaints the Windows 11 taskbar's XAML background; this class decides the colour.
/// A taskbar is clear (the wallpaper shows) over the desktop and over ordinary windows; while a maximised or full-screen
/// window is on its monitor — or Start, Search or Task view is open — it is one solid dark colour (the palette's window colour).
/// Event driven (WinEvent hooks, coalesced to one check per 120 ms), no polling.
/// </summary>
internal sealed class TaskbarPainter : IDisposable
{
    const uint WM_PAINT_TASKBAR = 0x8001, WM_BORDER = 0x8002, WM_WATCH = 0x8003, WM_RESTORE_ALL = 0x8004;
    static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, char[] buf, int n);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

    delegate bool EnumProc(IntPtr h, IntPtr l);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int InjectProc(IntPtr taskbar);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    readonly Control _ui;
    readonly System.Windows.Forms.Timer _soon = new() { Interval = 120 };
    /// <summary>A light safety net (one window listing every 2 s) for anything the events miss.</summary>
    readonly System.Windows.Forms.Timer _guard = new() { Interval = 2000 };
    readonly List<IntPtr> _hooks = new();
    readonly WinEventProc _onEvent;
    readonly Dictionary<IntPtr, long> _sent = new();
    bool _on, _injecting;
    uint _solid;
    IntPtr _module;

    /// <summary>yktaskbar.dll travels inside the panel's exe and is written out when the taskbar is first painted.</summary>
    static string? Dll => Components.Get("yktaskbar.dll");

    public TaskbarPainter(Control ui)
    {
        _ui = ui;
        _onEvent = OnEvent;
        _soon.Tick += (_, _) => { _soon.Stop(); Trace.Time("taskbar soon", Update); };
        _guard.Tick += (_, _) => Trace.Time("taskbar guard", Update);
    }

    /// <summary>On: clear over the desktop, <paramref name="solid"/> with windows. Off: Windows' own look.</summary>
    /// <summary>Oyun modu: no periodic safety check while a game runs (the window events still update the taskbar).</summary>
    public void SetQuiet(bool quiet)
    {
        if (quiet) _guard.Stop();
        else if (_on) _guard.Start();
    }

    public void Apply(bool on, Color solid)
    {
        _on = on && Components.Has("yktaskbar.dll");
        _solid = 0xFF000000u | (uint)(solid.R << 16 | solid.G << 8 | solid.B);
        _sent.Clear();
        if (!_on)
        {
            Unhook();
            var tap = Tap();
            if (tap != IntPtr.Zero) PostMessageW(tap, WM_RESTORE_ALL, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        Hook();
        if (Tap() == IntPtr.Zero) Inject(); else Update();
    }

    /// <summary>Explorer restarted: its taskbars are new and our DLL is gone with the old Explorer.</summary>
    public void ShellRestarted() { _sent.Clear(); if (_on) Inject(); }

    static IntPtr Tap() => FindWindowExW(HWND_MESSAGE, IntPtr.Zero, "YKTaskbarTAP", null);

    void Inject()
    {
        if (_injecting) return;
        _injecting = true;
        new Thread(() =>
        {
            int result = -1;
            try
            {
                if (_module == IntPtr.Zero && Dll is string dll) _module = LoadLibraryW(dll);
                IntPtr proc = _module == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(_module, "yk_inject");
                IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
                if (proc != IntPtr.Zero && taskbar != IntPtr.Zero)
                    result = Marshal.GetDelegateForFunctionPointer<InjectProc>(proc)(taskbar);
            }
            catch { }
            try
            {
                _ui.BeginInvoke(() =>
                {
                    _injecting = false;
                    var tap = Tap();
                    if (result != 0 || tap == IntPtr.Zero) return;
                    // if the panel ends (closed or crashed), Explorer gives the taskbars back their own look
                    PostMessageW(tap, WM_WATCH, Environment.ProcessId, IntPtr.Zero);
                    PostMessageW(tap, WM_BORDER, IntPtr.Zero, IntPtr.Zero);   // no line along the top
                    _sent.Clear();
                    Update();
                });
            }
            catch { _injecting = false; }
        }) { IsBackground = true, Name = "Taskbar inject" }.Start();
    }

    // ------------------------------------------------------------------ deciding
    void Update()
    {
        if (!_on) return;
        var tap = Tap();
        if (tap == IntPtr.Zero) return;

        var taskbars = new List<IntPtr>();
        IntPtr main = FindWindowW("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) taskbars.Add(main);
        for (IntPtr h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;) taskbars.Add(h);

        // monitors with a maximised or full-screen window on them
        var covered = new HashSet<string>();
        bool shellOpen = ShellSurfaceOpen();
        var buf = new char[64];
        var screens = Screen.AllScreens;
        bool debug = File.Exists(Path.Combine(Trace.Dir, "tap.debug"));
        var trace = debug ? new System.Text.StringBuilder() : null;
        EnumWindows((h, _) =>
        {
            if (trace != null && IsWindowVisible(h) && GetWindowTextLengthW(h) > 0)
            {
                GetWindowRect(h, out RECT tr);
                trace.AppendLine($"{ClassOf(h, buf)} app={IsAppWindow(h, buf)} zoom={IsZoomed(h)} ex={GetWindowLongW(h, -20):X} st={GetWindowLongW(h, -16):X} ({tr.L},{tr.T},{tr.R},{tr.B})");
            }
            if (!IsAppWindow(h, buf)) return true;
            if (IsZoomed(h)) { covered.Add(Screen.FromHandle(h).DeviceName); return true; }
            if (!GetWindowRect(h, out RECT r)) return true;
            if (DwmGetWindowAttribute(h, 9 /* EXTENDED_FRAME_BOUNDS */, out RECT v, 16) != 0) v = r;
            foreach (var s in screens)
            {
                var b = s.Bounds; var w = s.WorkingArea;
                if (r.L <= b.Left && r.T <= b.Top && r.R >= b.Right && r.B >= b.Bottom) covered.Add(s.DeviceName);   // full screen
                // maximised by hand (the panel's own windows, some apps): sized to the whole work area
                else if (v.L <= w.Left + 2 && v.T <= w.Top + 2 && v.R >= w.Right - 2 && v.B >= w.Bottom - 2) covered.Add(s.DeviceName);
            }
            return true;
        }, IntPtr.Zero);

        if (trace != null) try { File.WriteAllText(Path.Combine(Trace.Dir, "painter.txt"), $"kapli: {string.Join(",", covered)} kabuk: {shellOpen}\r\n{trace}"); } catch { }
        // A taskbar is one solid colour while a maximised or full-screen window is on its monitor (or Start / Search /
        // Task view is open); over the desktop and over ordinary windows it is clear (user's choice 2026-12-09).
        foreach (var tb in taskbars)
        {
            string monitor = Screen.FromHandle(tb).DeviceName;
            long color = shellOpen || covered.Contains(monitor) ? _solid : 0;
            // always sent, not only on change: Explorer repaints its taskbar on its own (full screen, theme, rebuilds)
            // and would otherwise keep its own look until the next change
            _sent[tb] = color;
            PostMessageW(tap, WM_PAINT_TASKBAR, tb, (IntPtr)color);
        }
    }

    static string ClassOf(IntPtr h, char[] buf) { int n = GetClassNameW(h, buf, buf.Length); return new string(buf, 0, Math.Max(0, n)); }

    /// <summary>A window a person works in: visible, not minimised, not cloaked (other desktops, suspended
    /// apps), not a tool / click-through overlay (Snowhush, the panel's own glass), not part of the shell.</summary>
    static bool IsAppWindow(IntPtr h, char[] buf)
    {
        if (!IsWindowVisible(h) || IsIconic(h)) return false;
        if (DwmGetWindowAttribute(h, 14 /* CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return false;
        int ex = GetWindowLongW(h, -20), style = GetWindowLongW(h, -16);
        if ((ex & 0x80) != 0) return false;                                  // WS_EX_TOOLWINDOW
        if ((ex & 0x20) != 0 && (ex & 0x80000) != 0) return false;           // click-through layered overlay
        if ((ex & 0x8000000) != 0) return false;                             // WS_EX_NOACTIVATE
        string cls = ClassOf(h, buf);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "SnowhushOverlay") return false;
        // ordinary windows have a caption or at least a title
        return (style & 0x00C00000) == 0x00C00000 || GetWindowTextLengthW(h) > 0;
    }

    /// <summary>Start, Search or Task view in front.</summary>
    static bool ShellSurfaceOpen()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var buf = new char[64];
        string cls = ClassOf(fg, buf);
        if (cls is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "TaskSwitcherWnd") return true;   // Task view, Alt+Tab
        if (cls != "Windows.UI.Core.CoreWindow") return false;
        GetWindowThreadProcessId(fg, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName is "StartMenuExperienceHost" or "SearchHost" or "SearchApp";
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ events
    void Hook()
    {
        _guard.Start();
        if (_hooks.Count > 0) return;
        const uint OUTOFCONTEXT = 0, SKIPOWN = 2;
        foreach (var (a, b) in new (uint, uint)[]
        {
            (0x0003, 0x0003),   // foreground
            (0x0016, 0x0017),   // minimise start / end
            (0x8000, 0x8003),   // create, destroy, show, hide
            (0x800B, 0x800B),   // location change (moved, resized, maximised)
            (0x8017, 0x8018),   // cloaked / uncloaked (virtual desktops, UWP)
        })
        {
            var h = SetWinEventHook(a, b, IntPtr.Zero, _onEvent, 0, 0, OUTOFCONTEXT | SKIPOWN);
            if (h != IntPtr.Zero) _hooks.Add(h);
        }
    }

    void Unhook()
    {
        _guard.Stop();
        foreach (var h in _hooks) UnhookWinEvent(h);
        _hooks.Clear();
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || child != 0 || hwnd == IntPtr.Zero) return;           // windows only, not their parts
        if (ev != 0x0003 && GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd) return;   // top-level only
        if (!_soon.Enabled) _soon.Start();
    }

    /// <summary>Panel closing: the taskbars get Windows' own look back.</summary>
    public void Dispose()
    {
        Unhook();
        _soon.Dispose();
        _guard.Dispose();
        var tap = Tap();
        if (tap != IntPtr.Zero) PostMessageW(tap, WM_RESTORE_ALL, IntPtr.Zero, IntPtr.Zero);
    }
}
