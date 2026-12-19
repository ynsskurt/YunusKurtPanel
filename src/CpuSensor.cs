using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// CPU temperature through PawnIO (https://pawnio.eu) for Intel (IntelMSR module: package sensor) and AMD Ryzen / Zen
/// (AMDFamily17 module: Tctl/Tdie over SMN). Both modules are embedded in the exe. PawnIO only lets administrators in, so the reading is done by this same exe started as
/// "--sensors" by the scheduled task "YunusKurtPanel\Sensors" (highest privileges, created once); it writes the package
/// temperature every 2 s to a small file the panel reads, and quits once the panel is gone.
/// </summary>
internal static class CpuSensor
{
    const string TaskName = @"YunusKurtPanel\Sensors";
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "YunusKurtPanel");
    static readonly string FilePath = Path.Combine(Folder, "cpu.txt");
    static readonly string PawnLib = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll");
    /// <summary>PawnIO is installed (the installer offers it when the CPU is supported).</summary>
    public static bool PawnInstalled => File.Exists(PawnLib);
    static long _lastStart;

    // ------------------------------------------------------------------ panel side
    /// <summary>The package temperature in Â°C, or null when there is no fresh reading (starts the reader if needed).</summary>
    public static float? Read()
    {
        try
        {
            var fi = new FileInfo(FilePath);
            if (fi.Exists && DateTime.UtcNow - fi.LastWriteTimeUtc < TimeSpan.FromSeconds(8)
                && float.TryParse(File.ReadAllText(FilePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                return t;
        }
        catch { }
        StartReader();
        return null;
    }

    /// <summary>Runs the scheduled task (no UAC prompt: it was set up once with highest privileges). At most once a minute.</summary>
    public static void StartReader()
    {
        if (!File.Exists(PawnLib)) return;
        long now = Environment.TickCount64;
        if (now - _lastStart < 60_000) return;
        _lastStart = now;
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{TaskName}\"") { CreateNoWindow = true, UseShellExecute = false };
            Process.Start(psi)?.Dispose();
        }
        catch { }
    }

    // ------------------------------------------------------------------ reader side (elevated, "--sensors")
    /// <summary>"Intel", "AMD" (Zen, family 17h and later) or null when there is no module for this CPU.</summary>
    public static string? Kind()
    {
        try
        {
            if (!System.Runtime.Intrinsics.X86.X86Base.IsSupported) return null;
            var v0 = System.Runtime.Intrinsics.X86.X86Base.CpuId(0, 0);
            string vendor = string.Concat(new[] { v0.Ebx, v0.Edx, v0.Ecx }.Select(r => System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(r))));
            int eax = System.Runtime.Intrinsics.X86.X86Base.CpuId(1, 0).Eax;
            int family = ((eax >> 8) & 0xF) + (((eax >> 8) & 0xF) == 0xF ? (eax >> 20) & 0xFF : 0);
            return vendor == "GenuineIntel" ? "Intel" : vendor == "AuthenticAMD" && family >= 0x17 ? "AMD" : null;
        }
        catch { return null; }
    }

    unsafe public static int RunReader()
    {
        using var single = new Mutex(true, @"Global\YunusKurtPanel.Sensors", out bool first);
        if (!first) return 0;
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

        string? kind = Kind();
        if (kind == null || !File.Exists(PawnLib)) return 1;
        using var res = typeof(CpuSensor).Assembly.GetManifestResourceStream(kind == "Intel" ? "IntelMSR.bin" : "AMDFamily17.bin");
        if (res == null) return 1;
        byte[] blob = new byte[res.Length];
        res.ReadExactly(blob);

        IntPtr lib = NativeLibrary.Load(PawnLib);
        var open = (delegate* unmanaged<IntPtr*, int>)NativeLibrary.GetExport(lib, "pawnio_open");
        var load = (delegate* unmanaged<IntPtr, byte*, nuint, int>)NativeLibrary.GetExport(lib, "pawnio_load");
        var exec = (delegate* unmanaged<IntPtr, byte*, ulong*, nuint, ulong*, nuint, nuint*, int>)NativeLibrary.GetExport(lib, "pawnio_execute");
        var close = (delegate* unmanaged<IntPtr, int>)NativeLibrary.GetExport(lib, "pawnio_close");

        IntPtr hh;
        if (open(&hh) < 0) return 1;
        IntPtr h = hh;
        try
        {
            fixed (byte* pb = blob) if (load(h, pb, (nuint)blob.Length) < 0) return 2;
            ulong? Call(string fn, ulong arg)
            {
                byte[] name = System.Text.Encoding.ASCII.GetBytes(fn + "\0");
                ulong input = arg, output = 0; nuint got = 0;
                int r;
                fixed (byte* pn = name) r = exec(h, pn, &input, 1, &output, 1, &got);
                return r >= 0 ? output : null;
            }

            Func<int?> read;
            if (kind == "Intel")
            {
                // TjMax: MSR_TEMPERATURE_TARGET bits 23:16 (100 Â°C if it cannot be read); package: IA32_PACKAGE_THERM_STATUS
                int tjMax = Call("ioctl_read_msr", 0x1A2) is ulong t && ((t >> 16) & 0xFF) is var tj and > 0 ? (int)tj : 100;
                read = () => Call("ioctl_read_msr", 0x1B1) is ulong pkg && (pkg & 0x80000000) != 0 ? tjMax - (int)((pkg >> 16) & 0x7F) : null;
            }
            else
            {
                // THM_TCON_CUR_TMP: bits 31:21 = temperature Ã— 8, bit 19 = range select (âˆ’49 Â°C); some early chips report
                // Tctl with a fixed offset over the real die temperature
                int offset = AmdTctlOffset();
                read = () => Call("ioctl_read_smn", 0x00059800) is ulong v
                    ? (int)Math.Round(((v >> 21) & 0x7FF) / 8.0 - ((v & 0x80000) != 0 ? 49 : 0) - offset) : null;
            }

            Directory.CreateDirectory(Folder);
            int idle = 0;
            while (idle < 8)   // ~15 s without the panel: quit
            {
                if (read() is int temp && temp is > 0 and < 150)
                {
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, temp.ToString(CultureInfo.InvariantCulture));
                    File.Move(tmp, FilePath, true);
                }
                idle = PanelRunning() ? 0 : idle + 1;
                Thread.Sleep(2000);
            }
        }
        finally { close(h); }
        return 0;
    }

    static int AmdTctlOffset()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string n = k?.GetValue("ProcessorNameString") as string ?? "";
            if (n.Contains("Threadripper 19") || n.Contains("Threadripper 29")) return 27;
            if (n.Contains("1600X") || n.Contains("1700X") || n.Contains("1800X")) return 20;
            if (n.Contains("2700X")) return 10;
        }
        catch { }
        return 0;
    }

    static bool PanelRunning()
    {
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("YunusKurtPanel"))
        {
            bool other = p.Id != me;
            p.Dispose();
            if (other) return true;
        }
        return false;
    }
}
