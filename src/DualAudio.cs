using System.Runtime.InteropServices;
using static YNSPanel.CoreAudio;

namespace YNSPanel;

/// <summary>
/// "YK-Audio": everything Windows plays into the source device is captured (WASAPI loopback) and rendered
/// (the main speaker's own output) and rendered to the other speakers, so a second monitor plays along.
/// Loopback is taken before the source's master volume, so that volume / mute is mirrored onto every
/// speaker (scaled by a per-speaker level). One background thread, waking every 1 ms.
/// </summary>
internal sealed class MultiAudioEngine : IDisposable
{
    public string SourceId { get; }
    public IReadOnlyList<string> TargetIds { get; }
    readonly float[] _gains;
    volatile bool _stop, _resync;
    readonly Thread _thread;
    public event Action<string?>? Stopped;   // null = normal stop, otherwise an error message
    /// <summary>Times a speaker ran dry and was topped up with silence (should stay at 0).</summary>
    public int Underruns;

    public MultiAudioEngine(string sourceId, IReadOnlyList<string> targetIds, IReadOnlyList<float> gains)
    {
        SourceId = sourceId; TargetIds = targetIds.ToArray();
        _gains = targetIds.Select((_, i) => i < gains.Count ? gains[i] : 1f).ToArray();
        _thread = new Thread(Run) { IsBackground = true, Name = "YK-Audio", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void SetGains(IReadOnlyList<float> gains)
    {
        for (int i = 0; i < _gains.Length && i < gains.Count; i++) Volatile.Write(ref _gains[i], gains[i]);
        _resync = true;
    }

    public void Dispose() { _stop = true; _thread.Join(1500); }

    // ------------------------------------------------------------------ worker
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWaitableTimerExW(IntPtr attr, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr cb, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern void RtlMoveMemory(IntPtr dst, IntPtr src, nint len);
    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt.dll")] static extern bool AvRevertMmThreadCharacteristics(IntPtr h);

    static void Check(int hr, string what) { if (hr < 0) throw new COMException(what, hr); }

    sealed class Target
    {
        public IAudioClient Client = null!;
        public IAudioRenderClient Render = null!;
        public IAudioEndpointVolume? Volume;
        public IntPtr Format;
        public Fmt.Info Info;
        public bool Raw;
        public uint Frames;
        public uint Period;          // the speaker's engine takes this many frames at a time
        public uint FillTarget;      // wanted average queue length
        public double AvgPad = -1;   // smoothed queue length (the raw value saw-tooths by one period)
    }

    void Run()
    {
        string? error = null;
        IntPtr timer = IntPtr.Zero, capFmt = IntPtr.Zero, mmcss = IntPtr.Zero;
        IAudioClient? cap = null;
        IAudioClient3? pacer = null;
        IAudioRenderClient? pacerRender = null;
        IAudioEndpointVolume? srcVol = null;
        VolumeMirror? mirror = null;
        var targets = new List<Target>();
        try
        {
            uint task = 0; mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref task);

            var en = Enumerator();
            Check(en.GetDevice(SourceId, out var srcDev), "YK-Audio aygıtı bulunamadı");
            Guid iid = IID_IAudioClient;
            Check(srcDev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o1), "YK-Audio açılamadı"); cap = (IAudioClient)o1;
            Check(cap.GetMixFormat(out capFmt), "biçim");
            var cf = Fmt.Read(capFmt);

            // Drive the source's audio engine at its shortest period with a silent stream: loopback packets then
            // arrive every ~2.7 ms instead of every 10 ms (when the device allows it; monitor speakers usually don't, and then this is skipped).
            iid = typeof(IAudioClient3).GUID;
            if (srcDev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o2) == 0)
            {
                var p3 = (IAudioClient3)o2;
                if (p3.GetSharedModeEnginePeriod(capFmt, out uint def, out _, out uint min, out _) == 0 && min < def
                    && p3.InitializeSharedAudioStream(0, min, capFmt, IntPtr.Zero) == 0)
                {
                    iid = IID_IAudioRenderClient;
                    if (p3.GetService(ref iid, out object pr) == 0) { pacer = p3; pacerRender = (IAudioRenderClient)pr; }
                }
            }

            const long Buffer100ms = 1_000_000;
            for (int i = 0; i < TargetIds.Count; i++)
            {
                Check(en.GetDevice(TargetIds[i], out var dev), "Hoparlör bulunamadı");
                iid = IID_IAudioClient;
                Check(dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o), $"\"{FriendlyName(dev)}\" açılamadı (monitör kapalı olabilir)");
                var t = new Target { Client = (IAudioClient)o };
                Check(t.Client.GetMixFormat(out t.Format), "biçim");
                t.Info = Fmt.Read(t.Format);
                t.Raw = Fmt.Same(capFmt, t.Format);
                if (!t.Raw && !(cf.IsFloat && t.Info.IsFloat && cf.Rate == t.Info.Rate))
                    throw new InvalidOperationException($"\"{FriendlyName(dev)}\" farklı bir ses biçiminde ({t.Info.Rate} Hz).");
                Check(t.Client.Initialize(AUDCLNT_SHAREMODE_SHARED, 0, Buffer100ms, 0, t.Format, IntPtr.Zero), "Çalma başlatılamadı");
                Check(t.Client.GetBufferSize(out t.Frames), "tampon");
                t.Client.GetDevicePeriod(out long per, out _);
                t.Period = (uint)Math.Max(1, t.Info.Rate * per / 10_000_000);
                // The speaker's engine takes a whole period at once, so the queue must never fall below that.
                // Average = one period + 5 ms of headroom (≈ 15 ms for a 10 ms monitor) — the least that stays clean.
                t.FillTarget = t.Period + (uint)(t.Info.Rate * 0.005);
                iid = IID_IAudioRenderClient; Check(t.Client.GetService(ref iid, out object r), "servis"); t.Render = (IAudioRenderClient)r;
                iid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object v) == 0) t.Volume = (IAudioEndpointVolume)v;
                if (t.Render.GetBuffer(t.FillTarget, out _) == 0) t.Render.ReleaseBuffer(t.FillTarget, AUDCLNT_BUFFERFLAGS_SILENT);
                targets.Add(t);
            }

            Check(cap.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, Buffer100ms, 0, capFmt, IntPtr.Zero), "Dinleme başlatılamadı");
            iid = IID_IAudioCaptureClient; Check(cap.GetService(ref iid, out object o3), "servis"); var capture = (IAudioCaptureClient)o3;

            // volume keys change the source's volume: mirror it onto every speaker
            iid = IID_IAudioEndpointVolume;
            if (srcDev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object sv) == 0)
            {
                srcVol = (IAudioEndpointVolume)sv;
                mirror = new VolumeMirror(targets.Select(t => t.Volume).ToArray(), _gains);
                srcVol.RegisterControlChangeNotify(mirror);
                mirror.Sync(srcVol);
            }

            uint pacerFrames = 0;
            if (pacer != null) { pacer.GetBufferSize(out pacerFrames); FeedSilence(pacer, pacerRender!, pacerFrames); Check(pacer.Start(), "dinleme"); }
            foreach (var t in targets) Check(t.Client.Start(), "çalma");
            Check(cap.Start(), "dinleme");
            timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /* HIGH_RESOLUTION */, 0x1F0003);
            long due = -10_000; // 1 ms

            while (!_stop)
            {
                if (_resync && srcVol != null) { _resync = false; mirror?.Sync(srcVol); }
                if (pacer != null) FeedSilence(pacer, pacerRender!, pacerFrames);

                while (true)
                {
                    int hr = capture.GetNextPacketSize(out uint packet);
                    if (hr < 0) throw new COMException("Ses aygıtı değişti", hr);
                    if (packet == 0) break;
                    Check(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _), "okuma");
                    bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                    foreach (var t in targets) Write(t, data, frames, silent, cf);
                    capture.ReleaseBuffer(frames);
                }

                if (timer != IntPtr.Zero && SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(timer, 20);
                else Thread.Sleep(1);
            }
        }
        catch (COMException ex) { error = (ex.Message.Length > 0 ? ex.Message : "Ses hatası") + $" (0x{ex.HResult:X8})"; }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            try { cap?.Stop(); } catch { }
            try { pacer?.Stop(); } catch { }
            foreach (var t in targets) { try { t.Client.Stop(); } catch { } if (t.Format != IntPtr.Zero) Marshal.FreeCoTaskMem(t.Format); }
            try { if (mirror != null) srcVol?.UnregisterControlChangeNotify(mirror); } catch { }
            if (capFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(capFmt);
            if (timer != IntPtr.Zero) CloseHandle(timer);
            if (mmcss != IntPtr.Zero) AvRevertMmThreadCharacteristics(mmcss);
        }
        Stopped?.Invoke(_stop ? null : error ?? "Ses kopyalama durdu");
    }

    static void FeedSilence(IAudioClient3 c, IAudioRenderClient r, uint frames)
    {
        if (c.GetCurrentPadding(out uint pad) != 0) return;
        uint n = frames - pad;
        if (n > 0 && r.GetBuffer(n, out _) == 0) r.ReleaseBuffer(n, AUDCLNT_BUFFERFLAGS_SILENT);
    }

    void Write(Target t, IntPtr data, uint frames, bool silent, Fmt.Info cf)
    {
        Check(t.Client.GetCurrentPadding(out uint pad), "çalma");
        // ran dry (the machine was busy): top up with silence once instead of crackling repeatedly
        if (pad == 0)
        {
            Underruns++;
            uint fill = Math.Min(t.FillTarget, t.Frames);
            if (t.Render.GetBuffer(fill, out _) == 0) { t.Render.ReleaseBuffer(fill, AUDCLNT_BUFFERFLAGS_SILENT); pad = fill; }
            t.AvgPad = -1;
        }
        // The queue saw-tooths by one engine period, so steer on its average. Clock drift: drop or repeat
        // one sample per packet, never more.
        double now = pad + frames / 2.0;
        t.AvgPad = t.AvgPad < 0 ? t.FillTarget : t.AvgPad + (now - t.AvgPad) * 0.02;
        double band = t.Info.Rate * 0.001;
        int adjust = t.AvgPad > t.FillTarget + band ? -1 : t.AvgPad < t.FillTarget - band ? 1 : 0;
        uint copy = adjust < 0 && frames > 1 ? frames - 1 : frames;
        uint write = copy + (uint)(adjust > 0 ? 1 : 0);
        if (write > t.Frames - pad) return;                       // no room at all: skip this packet
        if (t.Render.GetBuffer(write, out IntPtr dst) != 0) return;
        if (silent) { t.Render.ReleaseBuffer(write, AUDCLNT_BUFFERFLAGS_SILENT); return; }
        int sa = cf.BlockAlign, da = t.Info.BlockAlign;
        Copy(t, data, cf.Channels, dst, (int)copy);
        if (adjust > 0) Copy(t, data + (nint)((frames - 1) * (uint)sa), cf.Channels, dst + (nint)(copy * (uint)da), 1);   // repeat the last sample
        t.Render.ReleaseBuffer(write, 0);
    }

    static void Copy(Target t, IntPtr src, int srcCh, IntPtr dst, int frames)
    {
        if (t.Raw) RtlMoveMemory(dst, src, (nint)(frames * t.Info.BlockAlign));
        else Fmt.MapChannels(src, srcCh, dst, t.Info.Channels, frames);
    }

    /// <summary>Applies the source's volume/mute to each speaker (× that speaker's level).</summary>
    [ComVisible(true)]
    sealed class VolumeMirror : IAudioEndpointVolumeCallback
    {
        static Guid _ctx = new("6A1B2C3D-0000-4000-8000-594B41554449");
        readonly IAudioEndpointVolume?[] _targets;
        readonly float[] _gains;
        public VolumeMirror(IAudioEndpointVolume?[] targets, float[] gains) { _targets = targets; _gains = gains; }

        public int OnNotify(IntPtr data)
        {
            bool muted = Marshal.ReadInt32(data, 16) != 0;
            float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
            Apply(level, muted);
            return 0;
        }

        public void Sync(IAudioEndpointVolume src)
        {
            src.GetMasterVolumeLevelScalar(out float level);
            src.GetMute(out bool muted);
            Apply(level, muted);
        }

        void Apply(float level, bool muted)
        {
            for (int i = 0; i < _targets.Length; i++)
            {
                try
                {
                    _targets[i]?.SetMasterVolumeLevelScalar(Math.Clamp(level * Volatile.Read(ref _gains[i]), 0f, 1f), ref _ctx);
                    _targets[i]?.SetMute(muted, ref _ctx);
                }
                catch { }
            }
        }
    }

    [ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient3
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(IntPtr props);
        [PreserveSig] int GetBufferSizeLimits(IntPtr fmt, int eventDriven, out long min, out long max);
        [PreserveSig] int GetSharedModeEnginePeriod(IntPtr fmt, out uint def, out uint fund, out uint min, out uint max);
        [PreserveSig] int GetCurrentSharedModeEnginePeriod(out IntPtr fmt, out uint period);
        [PreserveSig] int InitializeSharedAudioStream(int flags, uint periodFrames, IntPtr fmt, IntPtr session);
    }

    /// <summary>WAVEFORMATEX helpers.</summary>
    internal static class Fmt
    {
        static readonly Guid Float = new("00000003-0000-0010-8000-00aa00389b71");
        public readonly record struct Info(int Tag, int Channels, int Rate, int BlockAlign, int Bits, bool IsFloat);

        public static Info Read(IntPtr p)
        {
            int tag = (ushort)Marshal.ReadInt16(p, 0), ch = Marshal.ReadInt16(p, 2), rate = Marshal.ReadInt32(p, 4);
            int align = Marshal.ReadInt16(p, 12), bits = Marshal.ReadInt16(p, 14);
            bool isFloat = tag == 3 || (tag == 0xFFFE && Marshal.PtrToStructure<Guid>(p + 24) == Float);
            return new Info(tag, ch, rate, align, bits, isFloat && bits == 32);
        }

        public static bool Same(IntPtr a, IntPtr b)
        {
            int size = 18 + Marshal.ReadInt16(a, 16);
            if (size != 18 + Marshal.ReadInt16(b, 16)) return false;
            for (int i = 0; i < size; i++) if (Marshal.ReadByte(a, i) != Marshal.ReadByte(b, i)) return false;
            return true;
        }

        /// <summary>float32 interleaved: copy shared channels, fill extra output channels with silence.</summary>
        public static unsafe void MapChannels(IntPtr src, int srcCh, IntPtr dst, int dstCh, int frames)
        {
            float* s = (float*)src, d = (float*)dst;
            int common = Math.Min(srcCh, dstCh);
            for (int f = 0; f < frames; f++)
            {
                for (int c = 0; c < common; c++) d[c] = s[c];
                for (int c = common; c < dstCh; c++) d[c] = 0f;
                s += srcCh; d += dstCh;
            }
        }

    }
}
