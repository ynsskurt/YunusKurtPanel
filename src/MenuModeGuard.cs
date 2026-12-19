using System.Reflection;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// While a WinForms menu is open (the tray menu), WinForms' modal menu filter swallows every mouse message meant for
/// the app's other windows. If that "menu mode" is left on after the menu has gone (a tray menu closed by Windows rather
/// than by WinForms), the panel windows look alive — clock and gauges keep moving — yet ignore every hover and click.
/// WM_NCHITTEST is sent, not posted, so it still reaches us then: on it (at most every 300 ms) we check, and end a menu
/// mode that has no menu on screen.
/// </summary>
internal static class MenuModeGuard
{
    static readonly Type? Filter = typeof(ToolStripManager).GetNestedType("ModalMenuFilter", BindingFlags.NonPublic);
    static readonly PropertyInfo? InMenuMode = Filter?.GetProperty("InMenuMode", BindingFlags.NonPublic | BindingFlags.Static);
    static readonly MethodInfo? ExitMenuMode = Filter?.GetMethod("ExitMenuMode", BindingFlags.NonPublic | BindingFlags.Static, Type.EmptyTypes);
    static long _last;
    public static bool Ready => InMenuMode != null && ExitMenuMode != null;

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint tid, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    public static void Check()
    {
        if (InMenuMode == null || ExitMenuMode == null) return;
        long now = Environment.TickCount64;
        if (now - _last < 300) return;
        _last = now;
        try
        {
            if (InMenuMode.GetValue(null) is not true) return;
            bool menuShown = false;
            EnumThreadWindows(GetCurrentThreadId(), (h, _) =>
            {
                if (IsWindowVisible(h) && Control.FromHandle(h) is ToolStripDropDown) { menuShown = true; return false; }
                return true;
            }, IntPtr.Zero);
            if (menuShown) return;
            Trace.Log("menu mode ended");   // rare; noted while diagnostics are on
            ExitMenuMode.Invoke(null, null);
        }
        catch { }
    }
}
