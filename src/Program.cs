using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace YNSPanel;

internal static class Program
{
    public const string PipeName = "YunusKurtPanel.Pipe.v1";
    public const string AppId = "YunusKurt.Panel";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>
    /// One resident process lives in the tray. Every other start (a pinned group button, a second
    /// double-click) only forwards its request over a named pipe and exits within milliseconds.
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--sensors")) return CpuSensor.RunReader();   // the elevated temperature reader (scheduled task)
        if (args.Contains("--startup-approve")) return StartupApps.ApproveElevated(args);   // elevated: an all-users startup entry
        if (args.Contains("--clean")) return DiskCleanup.CleanElevated(args);                    // elevated: Windows temp / Update leftovers
        if (args.Contains("--install-sensors")) return Installer.InstallSensorsElevated();         // elevated: PawnIO + the reader's task
        if (args.Contains("--uninstall-sensors")) return Installer.UninstallSensorsElevated();
        if (args.Contains("--apply-update")) { ApplicationConfiguration.Initialize(); return Installer.ApplyUpdate(); }
        if (args.Contains("--uninstall")) { ApplicationConfiguration.Initialize(); return Installer.Uninstall(); }
        if (args.Length == 0 && !Installer.IsInstalledCopy)
        {
            // started from a download (or anywhere else): this exe is its own installer
            ApplicationConfiguration.Initialize();
            Application.Run(new InstallWindow());
            return 0;
        }
        string? group = ArgAfter(args, "--group");
        bool trayOnly = args.Contains("--tray");
        Native.GetCursorPos(out var cur);

        using var mutex = new Mutex(true, @"Local\YunusKurtPanel.Single", out bool first);
        if (!first)
        {
            string? snap = ArgAfter(args, "--snapshot");
            string msg = snap != null ? $"snapshot|{snap}" : group != null ? $"group|{group}|{cur.X}|{cur.Y}" : trayOnly ? "noop"
                : args.Contains("--audio") ? "audio" : args.Contains("--editor") ? "editor" : "dashboard";
            if (Trace.On) Trace.Log($"forwarder: {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms after its start");
            return Send(msg) ? 0 : 1;
        }

        SetCurrentProcessExplicitAppUserModelID(AppId);
        ApplicationConfiguration.Initialize();
        Trace.Log($"start, menu guard ready={MenuModeGuard.Ready}");
        var ctx = new TrayContext();
        if (group != null) ctx.Post($"group|{group}|{cur.X}|{cur.Y}");
        else if (args.Contains("--updated")) ctx.Post("updated");
        else if (trayOnly) ctx.WelcomeIfEnabled();          // started with Windows
        else ctx.Post(args.Contains("--editor") ? "editor" : args.Contains("--audio") ? "audio" : "dashboard");
        Application.Run(ctx);
        GC.KeepAlive(mutex);
        return 0;
    }

    static string? ArgAfter(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Hands a request to the resident panel ("dashboard", "group|…", "quit"); false if none runs.</summary>
    public static bool Send(string msg)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            c.Connect(2000);
            // we were started by a click, so we own the foreground right: hand it to the resident process
            if (Native.GetNamedPipeServerProcessId(c.SafePipeHandle, out uint pid)) Native.AllowSetForegroundWindow(pid);
            var bytes = Encoding.UTF8.GetBytes(msg + "\n");
            c.Write(bytes, 0, bytes.Length);
            c.Flush();
            return true;
        }
        catch { return false; }
    }
}
