using System.Diagnostics;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// "Kar yağdır": runs Snowhush, built from its own source and shipped next to the panel (Snowhush\Snowhush.exe),
/// without a tray icon of its own: the panel starts and stops it and opens its menu.
///
/// Required Notice: Copyright 2026 Mykhailo Bezruchko (https://github.com/mbezruchko/Snowhush)
/// Snowhush is used under the PolyForm Noncommercial License 1.0.0
/// (https://polyformproject.org/licenses/noncommercial/1.0.0), for personal, noncommercial use; the copy of its
/// licence travels with it in Snowhush\LICENSE. Changes in this build: no tray icon, welcome window or update
/// check; the online snowball fight is left out; the panel opens its menu with WM_APP + 0x50.
/// </summary>
internal static class SnowHost
{
    const string WindowClass = "SnowhushController";
    const uint WM_CLOSE = 0x0010, WM_SHOW_MENU = 0x8000 + 0x50;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? name);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);

    /// <summary>Snowhush travels inside the panel's exe; it is written out the first time snow is turned on.</summary>
    public static bool Installed => Components.Has("Snowhush/Snowhush.exe");
    static IntPtr Window => FindWindowW(WindowClass, null);
    public static bool Running => Window != IntPtr.Zero;

    public static void Apply(AppConfig cfg)
    {
        if (cfg.SnowOn) Start(); else Stop();
    }

    public static void Start()
    {
        if (Running || Components.Get("Snowhush/Snowhush.exe") is not string exe) return;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose(); }
        catch { }
    }

    /// <summary>Asks Snowhush to quit the way its own menu does (it saves its settings and clears the screen).</summary>
    public static void Stop()
    {
        var w = Window;
        if (w != IntPtr.Zero) PostMessageW(w, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Quits and starts Snowhush again, so it reads the desktop afresh (any thread).</summary>
    public static void Restart()
    {
        if (!Running) return;
        Stop();
        for (int i = 0; i < 50 && Running; i++) Thread.Sleep(100);
        Thread.Sleep(300);
        Start();
    }

    /// <summary>Snowhush's own menu (intensity, mode, accumulate, …) at the mouse.</summary>
    public static void ShowMenu()
    {
        var w = Window;
        if (w == IntPtr.Zero) return;
        GetWindowThreadProcessId(w, out uint pid);
        AllowSetForegroundWindow(pid);   // so its menu can take the focus and closes on an outside click
        var p = Cursor.Position;
        PostMessageW(w, WM_SHOW_MENU, (IntPtr)((p.X & 0xFFFF) | ((p.Y & 0xFFFF) << 16)), IntPtr.Zero);
    }
}
