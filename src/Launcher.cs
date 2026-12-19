using System.Diagnostics;

namespace YNSPanel;

/// <summary>Starts programs, games and links through the shell on a thread of its own. ShellExecute can take
/// seconds (launchers, store links, sleeping disks); on the UI thread it held every panel window meanwhile.</summary>
internal static class Launcher
{
    public static void Open(Control ui, string file, string? args = null, string? workDir = null, Action<Exception>? failed = null)
    {
        var t = new Thread(() =>
        {
            try
            {
                var psi = new ProcessStartInfo(file) { UseShellExecute = true };
                if (args != null) psi.Arguments = args;
                if (workDir != null) psi.WorkingDirectory = workDir;
                Process.Start(psi)?.Dispose();
            }
            catch (Exception ex)
            {
                if (failed != null) try { if (ui.IsHandleCreated && !ui.IsDisposed) ui.BeginInvoke(() => failed(ex)); } catch { }
            }
        }) { IsBackground = true, Name = "Launch" };
        t.SetApartmentState(ApartmentState.STA);   // shell verbs and their extensions expect an STA
        t.Start();
    }
}
