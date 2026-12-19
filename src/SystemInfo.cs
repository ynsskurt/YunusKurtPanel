using System.Runtime.InteropServices;
using System.Text;

namespace YNSPanel;

/// <summary>
/// Things the panel shows about this computer, read from Windows rather than written into the program, so it works
/// the same on any PC: the person's first name and the monitors' own names.
/// </summary>
internal static class SystemInfo
{
    // ------------------------------------------------------------------ the person's name
    [DllImport("secur32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserNameExW(int format, StringBuilder name, ref int size);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr buffer);
    [DllImport("netapi32.dll")] static extern int NetApiBufferFree(IntPtr buffer);
    const int NameDisplay = 3;

    static string? _firstName;

    /// <summary>The first name on the Windows account ("Yunus" from "Yunus Kurt"); the user name if none is set.</summary>
    public static string FirstName => _firstName ??= ReadFirstName();

    static string ReadFirstName()
    {
        string? full = null;
        try
        {
            int size = 256; var sb = new StringBuilder(size);
            if (GetUserNameExW(NameDisplay, sb, ref size)) full = sb.ToString();
        }
        catch { }
        if (string.IsNullOrWhiteSpace(full))
        {
            try
            {
                // local accounts and Microsoft accounts signed in locally: the account's full name
                if (NetUserGetInfo(null, Environment.UserName, 10, out var buf) == 0)
                {
                    try { full = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf, 3 * IntPtr.Size)); }   // USER_INFO_10.usri10_full_name
                    finally { NetApiBufferFree(buf); }
                }
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(full)) full = Environment.UserName;
        string first = full.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? full;
        return first.Length > 0 ? char.ToUpper(first[0], new System.Globalization.CultureInfo("tr-TR")) + first[1..] : first;
    }

    // ------------------------------------------------------------------ monitor names (as the monitors report them, EDID)
    [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct PathSourceInfo { public LUID AdapterId; public uint Id, ModeInfoIdx, StatusFlags; }
    [StructLayout(LayoutKind.Sequential)] struct PathTargetInfo
    {
        public LUID AdapterId; public uint Id, ModeInfoIdx, OutputTechnology, Rotation, Scaling;
        public uint RefreshNum, RefreshDen, ScanLineOrdering; public int TargetAvailable; public uint StatusFlags;
    }
    [StructLayout(LayoutKind.Sequential)] struct PathInfo { public PathSourceInfo Source; public PathTargetInfo Target; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, Size = 64)] struct ModeInfo { }
    [StructLayout(LayoutKind.Sequential)] struct Header { public int Type; public int Size; public LUID AdapterId; public uint Id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SourceName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct TargetName
    {
        public Header Header; public uint Flags, OutputTechnology; public ushort ManufacturerId, ProductCodeId; public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] p, ref uint modes, [Out] ModeInfo[] m, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TargetName info);
    const uint QDC_ONLY_ACTIVE_PATHS = 2;

    /// <summary>Screen.DeviceName ("\\.\DISPLAY1") → the monitor's own name ("VG279QE5A"); empty when it reports none.</summary>
    public static Dictionary<string, string> MonitorNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return names;
            var paths = new PathInfo[np]; var modes = new ModeInfo[nm];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return names;
            for (int i = 0; i < np; i++)
            {
                var src = new SourceName { Header = new Header { Type = 1, Size = Marshal.SizeOf<SourceName>(), AdapterId = paths[i].Source.AdapterId, Id = paths[i].Source.Id } };
                var tgt = new TargetName { Header = new Header { Type = 2, Size = Marshal.SizeOf<TargetName>(), AdapterId = paths[i].Target.AdapterId, Id = paths[i].Target.Id } };
                if (DisplayConfigGetDeviceInfo(ref src) != 0 || DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;
                if (!string.IsNullOrWhiteSpace(tgt.FriendlyName)) names[src.GdiName] = tgt.FriendlyName.Trim();
            }
        }
        catch { }
        return names;
    }

    /// <summary>The monitor's own name, else "Ana monitör" / "Monitör 2".</summary>
    public static string MonitorName(Screen s, Dictionary<string, string>? names = null)
    {
        names ??= MonitorNames();
        if (names.TryGetValue(s.DeviceName, out var n) && n.Length > 0) return n;
        if (s.Primary) return "Ana monitör";
        string digits = new(s.DeviceName.Where(char.IsDigit).ToArray());
        return $"Monitör {digits}";
    }
}
