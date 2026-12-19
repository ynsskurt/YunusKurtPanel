namespace YNSPanel;

/// <summary>
/// "Aşırı ısınma uyarısı": every 30 s one look at the CPU temperature (the PawnIO reader's file) and the graphics card's
/// (one kernel call). Two hot readings in a row bring one Windows notification; the next one comes no sooner than
/// 30 minutes later. Nothing runs when the setting is off.
/// </summary>
internal sealed class HeatWatch : IDisposable
{
    const float CpuHot = 95, GpuHot = 90;
    readonly AppConfig _cfg;
    readonly NotifyIcon _tray;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 30_000 };
    GpuSensor? _gpu; bool _gpuTried;
    int _hotCount; long _lastAlert = -1;

    public HeatWatch(AppConfig cfg, NotifyIcon tray)
    {
        _cfg = cfg; _tray = tray;
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    void Check()
    {
        if (!_cfg.HeatAlerts) { _hotCount = 0; return; }
        float cpu = CpuSensor.Read() ?? 0;
        if (!_gpuTried) { _gpuTried = true; _gpu = GpuSensor.TryCreate(); }
        float gpu = 0;
        if (_gpu != null) { _gpu.Read(); if (_gpu.HasTemp) gpu = _gpu.Temp; }

        bool hot = cpu >= CpuHot || gpu >= GpuHot;
        _hotCount = hot ? _hotCount + 1 : 0;
        if (_hotCount < 2 || (_lastAlert >= 0 && Environment.TickCount64 - _lastAlert < 30 * 60_000)) return;
        _lastAlert = Environment.TickCount64;
        string what = cpu >= CpuHot && gpu >= GpuHot ? $"İşlemci {cpu:0}°C, ekran kartı {gpu:0}°C"
            : cpu >= CpuHot ? $"İşlemci {cpu:0}°C" : $"Ekran kartı {gpu:0}°C";
        _tray.ShowBalloonTip(10_000, "Bilgisayar çok ısındı", $"{what}. Havalandırmayı ve fanları kontrol etmekte fayda var.", ToolTipIcon.Warning);
    }

    public void Dispose()
    {
        _timer.Dispose();
        _gpu?.Dispose();
    }
}
