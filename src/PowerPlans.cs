using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// Power plans straight from Windows (powrprof): the plans this PC really has, with the names Windows shows in its own
/// language, the active one, and switching — no powercfg process. Calls take well under a millisecond.
/// </summary>
internal static class PowerPlans
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public static List<(Guid Id, string Name)> All()
    {
        var list = new List<(Guid, string)>();
        try
        {
            var buf = new byte[16];
            for (uint i = 0; ; i++)
            {
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, i, buf, ref size) != 0) break;
                var id = new Guid(buf);
                list.Add((id, Name(id)));
            }
        }
        catch { }
        return list;
    }

    public static Guid? Active()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return null;
            var g = Marshal.PtrToStructure<Guid>(p);
            LocalFree(p);
            return g;
        }
        catch { return null; }
    }

    public static bool SetActive(Guid id)
    {
        try { return PowerSetActiveScheme(IntPtr.Zero, ref id) == 0; } catch { return false; }
    }

    public static string Name(Guid id)
    {
        try
        {
            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size == 0) return "Özel plan";
            var b = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, b, ref size) != 0) return "Özel plan";
            return System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0');
        }
        catch { return "Özel plan"; }
    }

    /// <summary>The fastest plan this PC offers: a plan whose type is "high performance" (an Ultimate Performance copy
    /// first, then High performance), or null if it has none.</summary>
    public static Guid? Fastest()
    {
        var fast = All().Where(p => Personality(p.Id) == 1).Select(p => p.Id).ToList();
        return fast.FirstOrDefault(id => id != High) is var u && u != Guid.Empty ? u : fast.Count > 0 ? fast[0] : null;
    }

    /// <summary>The plan's type as Windows records it: 0 power saver, 1 high performance, 2 balanced.</summary>
    public static int Personality(Guid id)
    {
        try
        {
            var none = NoSubgroup; var key = PersonalityKey;
            return PowerReadACValueIndex(IntPtr.Zero, ref id, ref none, ref key, out uint v) == 0 ? (int)v : -1;
        }
        catch { return -1; }
    }
    static readonly Guid NoSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294");
    static readonly Guid PersonalityKey = new("245d8541-3943-4422-b025-13a784f679b7");
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);

    /// <summary>On battery (a laptop unplugged): leave the power plan alone.</summary>
    public static bool OnBattery => GetSystemPowerStatus(out var s) && s.ACLineStatus == 0;

    [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
    [DllImport("powrprof.dll")] static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, uint flags, uint index, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[]? buf, ref uint size);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
}
