using System.Runtime.InteropServices;

namespace YNSPanel;

internal enum PowerMode { Normal, Game, Quiet }

/// <summary>
/// "Oyun modu" and "Sessiz mod", through Windows' own power settings only — no fan registers are written:
/// <list type="bullet">
/// <item>Sessiz: the processor's turbo boost off and the passive cooling policy. Without turbo a CPU runs tens of
/// degrees cooler, so the motherboard's own fan curve slows the CPU and case fans by itself; graphics cards already
/// stop their fans on the desktop.</item>
/// <item>Oyun: the PC's fastest power plan, and with "Turbo" the boost at its most eager.</item>
/// </list>
/// Every value changed is written down first (in the config) and put back when the mode ends, at exit, and at the next
/// start if the panel was ended in between. Automatic: a full-screen game brings Oyun (if allowed), the desktop
/// brings Sessiz (if allowed); a button press holds a mode until the next game starts or ends.
/// </summary>
internal static class PowerModes
{
    static AppConfig _cfg = null!;
    static bool _gameRunning;
    static PowerMode? _manual;
    public static PowerMode Current { get; private set; } = PowerMode.Normal;
    public static event Action? Changed;

    static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");     // 0 off, 1 on, 2 aggressive
    static readonly Guid CoolingPolicy = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f"); // 0 passive, 1 active

    public static void Init(AppConfig cfg)
    {
        _cfg = cfg;
        Restore();   // left over from a crash or a shutdown while a mode was on
        Update();
    }

    /// <summary>GameMode reports full-screen games here.</summary>
    public static void SetGameRunning(bool running)
    {
        if (running == _gameRunning) return;
        _gameRunning = running;
        _manual = null;   // a game starting or ending hands control back to the automatic choice
        Update();
    }

    /// <summary>A Hızlı araçlar button. Unlit → that mode is held. Lit → off: back to the automatic choice, or Normal held
    /// when the automatic choice is this very mode (switching off the desktop's Sessiz mod keeps it off).</summary>
    public static void Toggle(PowerMode mode)
    {
        if (Current == mode) _manual = Auto() == mode ? PowerMode.Normal : null;
        else _manual = mode;
        Update();
    }

    static PowerMode Auto() => _gameRunning && _cfg.GamePower ? PowerMode.Game : !_gameRunning && _cfg.QuietOnDesktop ? PowerMode.Quiet : PowerMode.Normal;

    public static void Update()
    {
        if (_cfg == null) return;
        var want = _manual ?? Auto();
        if (want == Current && want != PowerMode.Normal) { Apply(want); return; }   // settings (turbo) may have changed
        if (want == Current) return;
        Restore();
        Current = PowerMode.Normal;
        if (want != PowerMode.Normal && Apply(want)) Current = want;
        Changed?.Invoke();
    }

    static bool Apply(PowerMode mode)
    {
        if (mode == PowerMode.Game)
        {
            if (!PowerPlans.OnBattery && PowerPlans.Active() is Guid now && PowerPlans.Fastest() is Guid fast && now != fast)
            {
                if (_cfg.GamePowerRestore == null) _cfg.GamePowerRestore = now.ToString();
                PowerPlans.SetActive(fast);
            }
            if (_cfg.GameTurbo) Set(BoostMode, 2);
            Save();
            return true;
        }
        if (mode == PowerMode.Quiet)
        {
            Set(BoostMode, 0);
            Set(CoolingPolicy, 0);
            Save();
            return true;
        }
        return false;
    }

    /// <summary>Writes one processor setting of the active plan (AC and battery), remembering the old value once.</summary>
    static void Set(Guid setting, uint value)
    {
        if (PowerPlans.Active() is not Guid scheme) return;
        var sub = SubProcessor; var s = setting; var sc = scheme;
        foreach (bool ac in new[] { true, false })
        {
            uint old;
            int hr = ac ? (int)PowerReadACValueIndex(IntPtr.Zero, ref sc, ref sub, ref s, out old) : (int)PowerReadDCValueIndex(IntPtr.Zero, ref sc, ref sub, ref s, out old);
            if (hr != 0 || old == value) continue;
            string key = $"{scheme}|{setting}|{(ac ? "ac" : "dc")}";
            if (!_cfg.PowerUndo.Any(u => u.StartsWith(key + "|"))) _cfg.PowerUndo.Add($"{key}|{old}");
            if (ac) PowerWriteACValueIndex(IntPtr.Zero, ref sc, ref sub, ref s, value);
            else PowerWriteDCValueIndex(IntPtr.Zero, ref sc, ref sub, ref s, value);
        }
        PowerSetActiveScheme(IntPtr.Zero, ref sc);   // takes effect at once
    }

    /// <summary>Puts back every value a mode changed and the plan that was active before a game.</summary>
    public static void Restore()
    {
        if (_cfg == null) return;
        bool any = _cfg.PowerUndo.Count > 0 || _cfg.GamePowerRestore != null;
        foreach (var u in _cfg.PowerUndo)
        {
            var p = u.Split('|');
            if (p.Length != 4 || !Guid.TryParse(p[0], out var sc) || !Guid.TryParse(p[1], out var s) || !uint.TryParse(p[3], out uint v)) continue;
            var sub = SubProcessor;
            if (p[2] == "ac") PowerWriteACValueIndex(IntPtr.Zero, ref sc, ref sub, ref s, v);
            else PowerWriteDCValueIndex(IntPtr.Zero, ref sc, ref sub, ref s, v);
        }
        _cfg.PowerUndo.Clear();
        if (_cfg.GamePowerRestore is string prev && Guid.TryParse(prev, out var plan)) PowerPlans.SetActive(plan);
        _cfg.GamePowerRestore = null;
        if (PowerPlans.Active() is Guid active) { var a = active; PowerSetActiveScheme(IntPtr.Zero, ref a); }
        if (any) Save();
    }

    /// <summary>At exit: everything back as it was.</summary>
    public static void Shutdown()
    {
        Restore();
        Current = PowerMode.Normal;
    }

    static void Save() { try { _cfg.Save(); } catch { } }

    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
}
