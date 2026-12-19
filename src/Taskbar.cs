using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>Taskbar look &amp; behaviour: transparency (our own yktaskbar.dll), auto-hide and desktop icons.</summary>
internal static class Taskbar
{
    // ------------------------------------------------------------------ auto-hide (Windows' own setting)
    public static bool AutoHide
    {
        get
        {
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>() };
            return ((long)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d) & Native.ABS_AUTOHIDE) != 0;
        }
        set
        {
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), lParam = value ? Native.ABS_AUTOHIDE : 0 };
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
            _autoHideKnown = value; _autoHideStamp = Environment.TickCount64;
        }
    }

    static bool _autoHideKnown; static long _autoHideStamp = long.MinValue / 2; static int _autoHideBusy;
    /// <summary>For painting: the last known auto-hide state, refreshed on a pool thread at most every 3 s.
    /// (SHAppBarMessage waits for Explorer; inside a paint that made the panel's clicks wait for Explorer too.)</summary>
    public static bool AutoHideCached
    {
        get
        {
            if (Environment.TickCount64 - _autoHideStamp > 3000 && Interlocked.Exchange(ref _autoHideBusy, 1) == 0)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { _autoHideKnown = AutoHide; _autoHideStamp = Environment.TickCount64; } catch { }
                    finally { _autoHideBusy = 0; }
                });
            return _autoHideKnown;
        }
    }

    // ------------------------------------------------------------------ desktop icons (Explorer's "Show desktop icons")
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    /// <summary>The desktop's SHELLDLL_DefView lives under Progman, or under a WorkerW when a wallpaper slideshow/animation is active.</summary>
    static IntPtr DefView()
    {
        IntPtr dv = FindWindowEx(FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr w = IntPtr.Zero;
        while (dv == IntPtr.Zero && (w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
            dv = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
        return dv;
    }

    public static bool DesktopIconsVisible
    {
        get
        {
            IntPtr list = FindWindowEx(DefView(), IntPtr.Zero, "SysListView32", null);
            return list != IntPtr.Zero && IsWindowVisible(list);
        }
        set
        {
            if (DesktopIconsVisible == value) return;
            IntPtr dv = DefView();
            if (dv != IntPtr.Zero) SendMessageTimeout(dv, 0x0111 /* WM_COMMAND */, 0x7402 /* toggle icons */, IntPtr.Zero, 2 /* SMTO_ABORTIFHUNG */, 1000, out _);   // never wait long for a busy Explorer
        }
    }

    // ------------------------------------------------------------------ transparency (yktaskbar.dll, no TranslucentTB)
    /// <summary>Set by the tray at start-up; paints the taskbars from inside Explorer.</summary>
    public static TaskbarPainter? Painter;

    /// <summary>Applies the saved preferences (called at start-up and whenever one is toggled).</summary>
    public static void Apply(AppConfig cfg)
    {
        try { Painter?.Apply(cfg.TaskbarTransparent, GlassPalette.For(cfg.ThemeMode).Window); } catch { }
        try { if (AutoHide != cfg.TaskbarAutoHide) AutoHide = cfg.TaskbarAutoHide; } catch { }
        try { DesktopIconsVisible = !cfg.HideDesktopIcons; } catch { }
    }
}
