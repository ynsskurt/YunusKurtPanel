using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace YNSPanel;

/// <summary>
/// Cheap system readings for the dashboard, taken only while it is open (once per second):
/// CPU load (GetSystemTimes), CPU clock (PDH % Processor Performance), memory, network,
/// GPU load/VRAM/temperature/fan from the Windows graphics kernel for any vendor (GpuSensor), disks every 10 s.
/// </summary>
internal sealed class SystemMonitor : IDisposable
{
    public float Cpu, CpuGhz, RamUsedGb, RamTotalGb, Ram;
    /// <summary>GpuFan: rpm, or -1 when the driver does not report it.</summary>
    public float Gpu, GpuTemp, GpuFan = -1, VramGb;
    /// <summary>CPU package temperature (°C) from the PawnIO reader; 0 when not available.</summary>
    public float CpuTemp;
    public bool GpuOk, GpuFanRpm;
    public double NetDown, NetUp;                         // bytes per second
    public readonly float[] CpuHistory = new float[60];
    public int HistoryCount;
    public List<(string Name, long Used, long Total)> Disks = new();
    public string CpuName { get; } = CpuShortName();
    public string GpuName => _gpu?.Name ?? "Ekran kartı";
    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    ulong _idle, _kernel, _user;
    long _rx, _tx; long _netStamp;
    int _tick;
    readonly double _baseMhz = BaseMhz();
    IntPtr _pdh, _perfCounter;
    readonly GpuSensor? _gpu = GpuSensor.TryCreate();

    public SystemMonitor()
    {
        try
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _pdh) == 0)
                PdhAddEnglishCounter(_pdh, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _perfCounter);
            PdhCollectQueryData(_pdh);
        }
        catch { }
        Update(disks: false);   // first numbers at once; the disks (which may have to spin up) come with the first background reading
    }

    public void Update() => Update(disks: true);

    void Update(bool disks)
    {
        // CPU load
        if (GetSystemTimes(out var fi, out var fk, out var fu))
        {
            ulong idle = fi, kernel = fk, user = fu;
            ulong dTotal = (kernel - _kernel) + (user - _user), dIdle = idle - _idle;
            if (_kernel != 0 && dTotal > 0) Cpu = Math.Clamp(1f - (float)dIdle / dTotal, 0f, 1f);
            _idle = idle; _kernel = kernel; _user = user;
        }
        CpuHistory[HistoryCount % CpuHistory.Length] = Cpu;
        HistoryCount++;

        // CPU clock (performance % × base frequency; above 100 % = turbo)
        try
        {
            if (_pdh != IntPtr.Zero && PdhCollectQueryData(_pdh) == 0 && PdhGetFormattedCounterValue(_perfCounter, 0x200, IntPtr.Zero, out var v) == 0)
                CpuGhz = (float)(_baseMhz * v.Value / 100.0 / 1000.0);
        }
        catch { }

        // memory
        var ms = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref ms))
        {
            RamTotalGb = ms.Total / 1073741824f;
            RamUsedGb = (ms.Total - ms.Avail) / 1073741824f;
            Ram = RamTotalGb > 0 ? RamUsedGb / RamTotalGb : 0;
        }

        CpuTemp = CpuSensor.Read() ?? 0;

        // GPU (any vendor)
        if (_gpu != null)
        {
            _gpu.Read();
            GpuOk = true; Gpu = _gpu.Load; VramGb = _gpu.VramGb;
            GpuTemp = _gpu.HasTemp ? _gpu.Temp : 0;
            GpuFan = _gpu.HasFan ? _gpu.Fan : -1; GpuFanRpm = true;
        }

        // network
        try
        {
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = ni.GetIPStatistics(); rx += s.BytesReceived; tx += s.BytesSent;
            }
            long now = Environment.TickCount64;
            if (_netStamp != 0 && now > _netStamp)
            {
                double secs = (now - _netStamp) / 1000.0;
                NetDown = Math.Max(0, (rx - _rx) / secs); NetUp = Math.Max(0, (tx - _tx) / secs);
            }
            _rx = rx; _tx = tx; _netStamp = now;
        }
        catch { }

        // disks change slowly
        if (disks && _tick++ % 10 == 0)
        {
            try
            {
                Disks = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                    .Select(d => (d.Name.TrimEnd('\\'), d.TotalSize - d.TotalFreeSpace, d.TotalSize)).ToList();
            }
            catch { }
        }
    }

    public float HistoryAt(int i) => CpuHistory[(HistoryCount - CpuHistory.Length + i + CpuHistory.Length * 2) % CpuHistory.Length];

    public void Dispose()
    {
        if (_pdh != IntPtr.Zero) { PdhCloseQuery(_pdh); _pdh = IntPtr.Zero; }
        _gpu?.Dispose();
    }

    // ------------------------------------------------------------------ names
    static string CpuShortName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string n = k?.GetValue("ProcessorNameString") as string ?? "";
            var m = Regex.Match(n, @"(i\d-\w+|Ryzen \d \w+|Core \w+ \w+)");
            return m.Success ? m.Value : n.Trim();
        }
        catch { return "İşlemci"; }
    }

    static double BaseMhz()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"); return k?.GetValue("~MHz") is int v ? v : 2500; }
        catch { return 2500; }
    }

    // ------------------------------------------------------------------ Win32
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [StructLayout(LayoutKind.Explicit)] struct PDH_VALUE { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string? src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c, int fmt, IntPtr type, out PDH_VALUE v);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);
}
