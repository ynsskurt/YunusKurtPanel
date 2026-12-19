using System.Diagnostics;

namespace YNSPanel;

/// <summary>Diagnostics only while %LOCALAPPDATA%\YunusKurtPanel\diag\trace.on exists (checked every 5 s): timings
/// of UI-thread work and mouse messages go to trace.txt next to it. Otherwise one cheap flag test.</summary>
internal static class Trace
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunusKurtPanel", "diag");
    static bool _on; static long _checked;
    static readonly object _lock = new();

    public static bool On
    {
        get
        {
            long now = Environment.TickCount64;
            if (now - _checked > 5000) { _checked = now; try { _on = File.Exists(Path.Combine(Dir, "trace.on")); } catch { _on = false; } }
            return _on;
        }
    }

    public static void Log(string s)
    {
        if (!On) return;
        try { lock (_lock) File.AppendAllText(Path.Combine(Dir, "trace.txt"), $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {s}\r\n"); } catch { }
    }

    /// <summary>Logs how long <paramref name="what"/> took when it took at least <paramref name="minMs"/>.</summary>
    public static void Time(string what, Action a, double minMs = 4)
    {
        if (!On) { a(); return; }
        var sw = Stopwatch.StartNew();
        try { a(); }
        finally { double ms = sw.Elapsed.TotalMilliseconds; if (ms >= minMs) Log($"{what} {ms:0.0} ms"); }
    }
}
