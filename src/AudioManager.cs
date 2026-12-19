using System.Runtime.InteropServices;
using static YNSPanel.CoreAudio;

namespace YNSPanel;

/// <summary>
/// YK-Audio: an output choice that lives in the panel. Choosing it makes the main speaker Windows'
/// default and copies its sound to the other speakers. Choosing any single output (here or in
/// Windows' own volume flyout) turns YK-Audio off, so that output plays alone.
/// </summary>
internal sealed class AudioManager : IDisposable
{
    public const string ModeName = "YK-Audio (iki monitör)";
    readonly Control _ui;
    AppConfig _cfg;
    MultiAudioEngine? _engine;
    readonly DeviceWatcher _watcher;
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 700 };
    bool _switching;   // we are changing the default ourselves; don't read it as the user's choice

    public string Status { get; private set; } = "Kapalı";
    public event Action? StatusChanged;

    public AudioManager(Control ui, AppConfig cfg)
    {
        _ui = ui; _cfg = cfg;
        _debounce.Tick += (_, _) => { _debounce.Stop(); _switching = false; Reevaluate(); };
        _watcher = new DeviceWatcher(() => _ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); }));
        FillDefaults(_cfg);
        ReadOutputs();
        Reevaluate();
    }

    public AppConfig Config => _cfg;
    public void UpdateConfig(AppConfig cfg) { _cfg = cfg; FillDefaults(cfg); Reevaluate(); }
    /// <summary>The outputs as last read from Windows (on start, on every device / default change and after our own
    /// switches). Windows draw from this: asking the audio service on every paint made clicks wait for it.</summary>
    public sealed record OutputState(string? DefaultId, List<Device> Devices);
    public OutputState Outputs { get; private set; } = new(null, new());

    /// <summary>Reads the outputs from Windows once (UI thread; only on changes, never while painting).</summary>
    OutputState ReadOutputs()
    {
        try
        {
            Outputs = new OutputState(DefaultRenderId(), RenderDevices());
        }
        catch { }
        return Outputs;
    }

    public bool DualActive => _cfg.AudioDual && Source() is { } s && Outputs.DefaultId == s;
    /// <summary>While YK-Audio is on, Windows plays to the main speaker and the panel copies it to the others.</summary>
    string? Source() => _cfg.AudioPrimaryId;

    /// <summary>First use: the monitor speakers (HDMI / DisplayPort audio, any graphics card) in name order:
    /// first = main, others = copies.</summary>
    static void FillDefaults(AppConfig cfg)
    {
        try
        {
            if (cfg.AudioPrimaryId != null && cfg.AudioTargetIds.Count > 0) return;
            var monitors = RenderDevices().Where(d => IsDisplaySpeaker(d.Id))
                                          .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (monitors.Count < 2) return;
            cfg.AudioPrimaryId ??= monitors[0].Id;
            if (cfg.AudioTargetIds.Count == 0) cfg.AudioTargetIds = monitors.Where(m => m.Id != cfg.AudioPrimaryId).Select(m => m.Id).ToList();
        }
        catch { }
    }

    public float GainOf(string id)
    {
        int i = _cfg.AudioTargetIds.IndexOf(id);
        return i >= 0 && i < _cfg.AudioGains.Count ? _cfg.AudioGains[i] : 1f;
    }

    public void SetGain(string id, float gain)
    {
        int i = _cfg.AudioTargetIds.IndexOf(id);
        if (i < 0) return;
        while (_cfg.AudioGains.Count < _cfg.AudioTargetIds.Count) _cfg.AudioGains.Add(1f);
        _cfg.AudioGains[i] = Math.Clamp(gain, 0f, 1f);
        if (Plan() is { } plan) _engine?.SetGains(plan.Gains);
    }

    /// <summary>The main speaker plays; the engine copies its sound to the other speakers.</summary>
    (string Source, List<string> Targets, List<float> Gains)? Plan()
    {
        if (_cfg.AudioPrimaryId is not { } p) return null;
        var copies = _cfg.AudioTargetIds.Where(t => t != p).ToList();
        if (copies.Count == 0) return null;
        return (p, copies, copies.Select(GainOf).ToList());
    }

    /// <summary>YK-Audio: Windows plays into the source and the panel spreads it to the speakers.</summary>
    public void SelectDual()
    {
        if (Source() is not { } src || _cfg.AudioPrimaryId is not { } p) return;
        _cfg.AudioDual = true; _cfg.Save();
        _switching = true;
        try { SetDefault(src); } catch { }
        Reevaluate();
    }

    /// <summary>A single output: YK-Audio off, Windows plays only there.</summary>
    public void SelectSingle(string id)
    {
        _cfg.AudioDual = false; _cfg.Save();
        _switching = true;
        try { SetDefault(id); } catch { }
        Reevaluate();
    }


    public void Reevaluate()
    {
        try
        {
            var outs = ReadOutputs();
            string? def = outs.DefaultId;
            string defName = outs.Devices.FirstOrDefault(d => d.Id == def) is { } dd ? CoreAudio.ShortName(dd.Name) : "?";
            if (!_cfg.AudioDual) { StopEngine(); SetStatus($"Tek çıkış: {defName}"); return; }
            if (_cfg.AudioPrimaryId == null) { StopEngine(); SetStatus("Ana hoparlör seçilmedi."); return; }

            if (def != Source())
            {
                if (_switching) { StatusChanged?.Invoke(); return; }   // our own switch is still settling (windows redraw the new choice)
                // the user picked another output in Windows: that means "play only there"
                _cfg.AudioDual = false; _cfg.Save();
                StopEngine(); SetStatus($"Tek çıkış: {defName}");
                return;
            }
            if (Plan() is not { } plan) { StopEngine(); SetStatus("YK-Audio için ikinci hoparlör seç."); return; }

            const string playing = "YK-Audio: iki monitörden çalıyor.";
            if (_engine is { } e && e.SourceId == plan.Source && e.TargetIds.SequenceEqual(plan.Targets))
            { e.SetGains(plan.Gains); SetStatus(playing); return; }

            StopEngine();
            var engine = new MultiAudioEngine(plan.Source, plan.Targets, plan.Gains);
            engine.Stopped += err => _ui.BeginInvoke(() => OnStopped(engine, err));
            _engine = engine;
            SetStatus(playing);
        }
        catch (Exception ex) { StopEngine(); SetStatus("Hata: " + ex.Message); }
    }

    void OnStopped(MultiAudioEngine engine, string? error)
    {
        if (engine != _engine || error == null) return;
        _engine = null;
        engine.Dispose();
        SetStatus("YK-Audio durdu: " + error + " Aygıtlar değişince yeniden denenecek.");
    }

    void StopEngine() { var e = _engine; _engine = null; e?.Dispose(); }

    /// <summary>Always notifies: listeners also use it to refresh device lists after hardware changes.</summary>
    void SetStatus(string s) { Status = s; StatusChanged?.Invoke(); }

    public void Dispose()
    {
        StopEngine();
        _watcher.Dispose(); _debounce.Dispose();
    }

    /// <summary>Gets told by Windows when speakers appear/disappear or the default output changes.</summary>
    [ComVisible(true)]
    sealed class DeviceWatcher : IMMNotificationClient, IDisposable
    {
        readonly IMMDeviceEnumerator _en = Enumerator();
        readonly Action _changed;
        public DeviceWatcher(Action changed) { _changed = changed; _en.RegisterEndpointNotificationCallback(this); }
        public void Dispose() { try { _en.UnregisterEndpointNotificationCallback(this); } catch { } }

        public void OnDeviceStateChanged(string id, int state) => _changed();
        public void OnDeviceAdded(string id) => _changed();
        public void OnDeviceRemoved(string id) => _changed();
        public void OnDefaultDeviceChanged(int flow, int role, string? id) { if (flow == eRender && role == eMultimedia) _changed(); }
        public void OnPropertyValueChanged(string id, Native.PROPERTYKEY key) { }
    }
}
