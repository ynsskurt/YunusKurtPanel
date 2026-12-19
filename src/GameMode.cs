using System.Diagnostics;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// "Oyun modu": while Windows reports a full-screen game / D3D app or a presentation (the same signal it uses to hold
/// back notifications), the panel steps aside — lowest priority, the taskbar's safety check paused, its memory handed
/// back — and PowerModes is told, which switches Oyun modu on if allowed. The video wallpaper and Snowhush already
/// stop over full-screen windows on their own. One cheap shell query every 3 s.
/// </summary>
internal sealed class GameMode : IDisposable
{
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    const int QUNS_BUSY = 2, QUNS_RUNNING_D3D_FULL_SCREEN = 3, QUNS_PRESENTATION_MODE = 4;

    readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
    readonly AppConfig _cfg;
    bool _on;
    public bool Active => _on;

    public GameMode(AppConfig cfg)
    {
        _cfg = cfg;
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    void Check()
    {
        bool game = SHQueryUserNotificationState(out int s) == 0 && s is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE;
        if (game == _on) return;
        _on = game;
        try { Process.GetCurrentProcess().PriorityClass = game ? ProcessPriorityClass.Idle : ProcessPriorityClass.Normal; } catch { }
        Taskbar.Painter?.SetQuiet(game);
        PowerModes.SetGameRunning(game);
        if (game)
        {
            GC.Collect();
            Native.TrimWorkingSet();
        }
    }

    public void Dispose() => _timer.Dispose();
}
