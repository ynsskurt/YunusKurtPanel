using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace YNSPanel;

/// <summary>
/// Graphics card readings for any vendor (AMD, NVIDIA, Intel) straight from the Windows graphics kernel (D3DKMT), the
/// same source Task Manager uses: load = the busiest engine, VRAM = bytes resident in the card's own memory segments,
/// temperature and fan = the driver's performance data (WDDM 2.7+ drivers; older ones simply report none).
/// The card with the most dedicated memory is chosen, so a gaming laptop shows its discrete GPU. No vendor library,
/// no admin rights; one read costs a handful of kernel calls.
/// </summary>
internal sealed class GpuSensor : IDisposable
{
    public string Name { get; private set; } = "Ekran kartı";
    public float Load, Temp, Fan, VramGb;
    public bool HasTemp, HasFan;

    uint _h; Luid _luid; int _nodes; int[] _localSegments = Array.Empty<int>();
    long[] _lastRun = Array.Empty<long>(); long _lastStamp;

    public static GpuSensor? TryCreate()
    {
        try
        {
            var g = new GpuSensor();
            return g.Open() ? g : null;
        }
        catch { return null; }
    }

    bool Open()
    {
        var e = new ENUMADAPTERS2();
        if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0) return false;
        var buf = Marshal.AllocHGlobal(Marshal.SizeOf<ADAPTERINFO>() * (int)e.NumAdapters);
        try
        {
            e.pAdapters = buf;
            if (D3DKMTEnumAdapters2(ref e) != 0) return false;
            ulong best = 0; int bestIdx = -1;
            var infos = new ADAPTERINFO[e.NumAdapters];
            for (int i = 0; i < e.NumAdapters; i++)
            {
                infos[i] = Marshal.PtrToStructure<ADAPTERINFO>(buf + i * Marshal.SizeOf<ADAPTERINFO>());
                var (_, segs, dedicated) = Segments(infos[i].Luid);
                if (segs.Length > 0 && dedicated > best) { best = dedicated; bestIdx = i; }
            }
            for (int i = 0; i < e.NumAdapters; i++)
                if (i != bestIdx) { var c = new CLOSEADAPTER { hAdapter = infos[i].hAdapter }; D3DKMTCloseAdapter(ref c); }
            if (bestIdx < 0) return false;

            _h = infos[bestIdx].hAdapter; _luid = infos[bestIdx].Luid;
            (_nodes, _localSegments, _) = Segments(_luid);
            _lastRun = new long[_nodes];
            Name = ShortName(AdapterString());
            return true;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>Node count, the card's own (non-aperture) memory segments and their total size.</summary>
    static (int nodes, int[] local, ulong dedicated) Segments(Luid luid)
    {
        var q = Query(luid, TYPE_ADAPTER, 0);
        if (q == null) return (0, Array.Empty<int>(), 0);
        int nSeg = BitConverter.ToInt32(q, RESULT), nodes = BitConverter.ToInt32(q, RESULT + 4);
        var local = new List<int>(); ulong total = 0;
        for (int s = 0; s < nSeg; s++)
        {
            var r = Query(luid, TYPE_SEGMENT, s);
            if (r == null || BitConverter.ToUInt32(r, RESULT + 40) != 0) continue;   // aperture = system memory
            local.Add(s); total += BitConverter.ToUInt64(r, RESULT);                  // CommitLimit
        }
        return (nodes, local.ToArray(), total);
    }

    public void Read()
    {
        try
        {
            // load: the busiest engine since the last reading (like Task Manager's GPU %)
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double wall = (now - _lastStamp) * 1e7 / System.Diagnostics.Stopwatch.Frequency;   // 100 ns units
            float busiest = 0;
            for (int n = 0; n < _nodes; n++)
            {
                var r = Query(_luid, TYPE_NODE, n);
                if (r == null) continue;
                long run = BitConverter.ToInt64(r, RESULT);
                if (_lastStamp != 0 && wall > 0) busiest = Math.Max(busiest, (float)((run - _lastRun[n]) / wall));
                _lastRun[n] = run;
            }
            if (_lastStamp != 0) Load = Math.Clamp(busiest, 0f, 1f);
            _lastStamp = now;

            ulong resident = 0;
            foreach (int s in _localSegments)
                if (Query(_luid, TYPE_SEGMENT, s) is byte[] r) resident += BitConverter.ToUInt64(r, RESULT + 16);
            VramGb = resident / 1073741824f;

            var pd = new PERFDATA();
            int size = Marshal.SizeOf<PERFDATA>();
            var p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(pd, p, false);
                var qi = new QUERYADAPTERINFO { hAdapter = _h, Type = KMTQAITYPE_ADAPTERPERFDATA, pData = p, Size = (uint)size };
                if (D3DKMTQueryAdapterInfo(ref qi) == 0)
                {
                    pd = Marshal.PtrToStructure<PERFDATA>(p);
                    Temp = pd.Temperature / 10f; HasTemp = pd.Temperature > 0;
                    Fan = pd.FanRPM; HasFan = HasTemp;    // a reported 0 rpm with a temperature = fan stopped
                }
            }
            finally { Marshal.FreeHGlobal(p); }
        }
        catch { }
    }

    string AdapterString()
    {
        int size = 260 * 2 * 4;
        var p = Marshal.AllocHGlobal(size);
        try
        {
            var qi = new QUERYADAPTERINFO { hAdapter = _h, Type = KMTQAITYPE_ADAPTERREGISTRYINFO, pData = p, Size = (uint)size };
            return D3DKMTQueryAdapterInfo(ref qi) == 0 ? Marshal.PtrToStringUni(p) ?? "" : "";
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    static string ShortName(string d)
    {
        if (string.IsNullOrWhiteSpace(d)) return "Ekran kartı";
        var m = Regex.Match(d, @"(RX \w+( XT| XTX)?|RTX \w+( Ti| SUPER)?|GTX \w+( Ti)?|Arc \w+|Iris \w+|UHD Graphics \w*|Radeon\(TM\) Graphics|Radeon Graphics)");
        return m.Success ? m.Value.Replace("(TM)", "").Trim() : d.Trim();
    }

    public void Dispose()
    {
        if (_h != 0) { var c = new CLOSEADAPTER { hAdapter = _h }; D3DKMTCloseAdapter(ref c); _h = 0; }
    }

    // ------------------------------------------------------------------ D3DKMTQueryStatistics
    // D3DKMT_QUERYSTATISTICS (x64): Type @0, AdapterLuid @4, hProcess @16, result union @24, query parameter @0x320, size 0x328
    const int STATS_SIZE = 0x328, RESULT = 24, PARAM = 0x320;
    const int TYPE_ADAPTER = 0, TYPE_SEGMENT = 3, TYPE_NODE = 5;

    [ThreadStatic] static byte[]? _qbuf;

    static byte[]? Query(Luid luid, int type, int param)
    {
        var b = _qbuf ??= new byte[STATS_SIZE];
        Array.Clear(b);
        BitConverter.TryWriteBytes(b.AsSpan(0), type);
        BitConverter.TryWriteBytes(b.AsSpan(4), luid.Low);
        BitConverter.TryWriteBytes(b.AsSpan(8), luid.High);
        BitConverter.TryWriteBytes(b.AsSpan(PARAM), param);
        return D3DKMTQueryStatistics(b) == 0 ? b : null;
    }

    [DllImport("gdi32.dll")] static extern int D3DKMTQueryStatistics(byte[] stats);

    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct ADAPTERINFO { public uint hAdapter; public Luid Luid; public uint NumOfSources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }
    [StructLayout(LayoutKind.Sequential)] struct CLOSEADAPTER { public uint hAdapter; }
    [StructLayout(LayoutKind.Sequential)] struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pData; public uint Size; }
    [StructLayout(LayoutKind.Sequential)]
    struct PERFDATA
    {
        public uint PhysicalAdapterIndex; uint _pad;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
        public uint FanRPM, Power, Temperature; public byte PowerStateOverride;
    }
    const int KMTQAITYPE_ADAPTERREGISTRYINFO = 8, KMTQAITYPE_ADAPTERPERFDATA = 62;

    [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 e);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER c);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO q);
}
