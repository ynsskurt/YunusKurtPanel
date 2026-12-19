using System.Runtime.InteropServices;
using static YNSPanel.CoreAudio;

namespace YNSPanel;

/// <summary>
/// Follows the volume of Windows' current output the moment it changes (volume keys, the taskbar
/// flyout, other apps): Windows calls us, nothing is polled. Call <see cref="Rehook"/> when the
/// default output may have changed.
/// </summary>
internal sealed class VolumeFollower : IDisposable
{
    readonly Control _owner;
    readonly Action<float, bool> _changed;
    IAudioEndpointVolume? _vol;
    Callback? _cb;
    string? _id;

    public float Level { get; private set; } = -1;
    public bool Muted { get; private set; }

    public VolumeFollower(Control owner, Action<float, bool> changed)
    {
        _owner = owner; _changed = changed;
        Rehook();
    }

    /// <summary>Starts following the current default output (no-op when it hasn't changed).</summary>
    public void Rehook()
    {
        string? id = null;
        try { id = DefaultRenderId(); } catch { }
        if (id == _id) return;
        Unhook();
        try
        {
            if (id != null && Volume(id) is { } v)
            {
                v.GetMasterVolumeLevelScalar(out float l); v.GetMute(out bool m);
                Level = l; Muted = m;
                _cb = new Callback(this);
                if (v.RegisterControlChangeNotify(_cb) == 0) { _vol = v; _id = id; }
            }
        }
        catch { }
    }

    /// <summary>Sets the current output's volume (0–1); the change comes back through the callback too.</summary>
    public void Set(float level)
    {
        Level = Math.Clamp(level, 0, 1);
        try { if (_vol != null) { var g = Guid.Empty; _vol.SetMasterVolumeLevelScalar(Level, ref g); } } catch { }
    }

    void Unhook()
    {
        try { if (_vol != null && _cb != null) _vol.UnregisterControlChangeNotify(_cb); } catch { }
        _vol = null; _cb = null; _id = null;
    }

    public void Dispose() => Unhook();

    void Notify(float level, bool muted)
    {
        Level = level; Muted = muted;
        try { if (_owner.IsHandleCreated && !_owner.IsDisposed) _owner.BeginInvoke(() => _changed(level, muted)); } catch { }
    }

    [ComVisible(true)]
    sealed class Callback : IAudioEndpointVolumeCallback
    {
        readonly VolumeFollower _f;
        public Callback(VolumeFollower f) => _f = f;
        public int OnNotify(IntPtr data)
        {
            bool muted = Marshal.ReadInt32(data, 16) != 0;
            float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
            _f.Notify(level, muted);
            return 0;
        }
    }
}
