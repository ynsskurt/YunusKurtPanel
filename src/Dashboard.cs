using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using static YNSPanel.CoreAudio;

namespace YNSPanel;

/// <summary>The welcome window: greeting, clock, live system monitor, sound output, quick tools.
/// It only works while visible (1 s timer); closing it disposes everything.</summary>
internal sealed class Dashboard : GlassWindow
{
    const float BaseW = 980, BaseH = 790, Pad = 30;
    float W = BaseW, H = BaseH;   // current logical size (larger in one direction when full screen)
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    readonly AudioManager _audio;
    readonly Action _openGroups, _openAudio, _openClean;
    readonly SystemMonitor _mon = new();

    /// <summary>For --snapshot: real readings (a CPU load needs two samples a moment apart, the disks one full update).</summary>
    public void WarmUp()
    {
        for (int i = 0; i < 24; i++) { Thread.Sleep(250); _mon.Update(); }   // a short history for the graph too
    }
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    float _volume = -1;
    string? _toast; long _toastUntil;
    double _netPeak = 1_000_000;   // ring scale for the network gauge, grows with the fastest speed seen

    public Dashboard(AudioManager audio, Action openGroups, Action openAudio, Action? openClean = null) : base(false, new Size((int)BaseW, (int)BaseH))
    {
        _audio = audio; _openGroups = openGroups; _openClean = openClean ?? (() => { }); _openAudio = openAudio;
        // the volume follows Windows instantly (volume keys, flyout); the 1 s timer only drives the monitor
        _vf = new VolumeFollower(this, (l, _) => { _volume = l; Invalidate(); });
        _volume = _vf.Level;
        _timer.Tick += (_, _) => Sample();
        _audio.StatusChanged += OnAudio;
        Health.Changed += OnHealth;
    }

    void OnHealth() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => Invalidate()); } catch { } }

    readonly VolumeFollower _vf;

    void OnAudio()
    {
        if (!IsHandleCreated || IsDisposed) return;
        BeginInvoke(() => { _vf.Rehook(); _volume = _vf.Level; Invalidate(); });   // output may have changed
    }

    /// <summary>Set from the settings: the close button (and Esc) only minimise the dashboard.</summary>
    public static bool CloseMinimizes;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        if (WindowState != FormWindowState.Minimized) { Sample(); _timer.Start(); }
    }

    // minimised: no monitoring at all (no CPU), memory handed back; restored: fresh numbers at once
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_timer == null) return;
        if (WindowState == FormWindowState.Minimized) { if (_timer.Enabled) { _timer.Stop(); Native.TrimWorkingSet(); } }
        else if (!_timer.Enabled && Visible) { Sample(); _timer.Start(); }
    }

    void CloseOrMinimize() { if (CloseMinimizes) WindowState = FormWindowState.Minimized; else Close(); }

    protected override void OnFormClosed(FormClosedEventArgs e) { Cleanup(); base.OnFormClosed(e); }
    protected override void Dispose(bool disposing) { if (disposing) Cleanup(); base.Dispose(disposing); }   // also when never shown (snapshots)

    // The readings (PDH, the graphics kernel, network counters, and every 10 s the disks, which may have to spin up) are taken on a
    // pool thread: on the UI thread they held each click for up to their whole duration.
    readonly object _monLock = new();
    bool _monBusy, _monGone;
    void Sample()
    {
        if (_monBusy) return;
        _monBusy = true;
        Task.Run(() =>
        {
            lock (_monLock) { if (!_monGone) Trace.Time("mon update", _mon.Update); }
            try { BeginInvoke(() => { _monBusy = false; Invalidate(); }); } catch { _monBusy = false; }
        });
    }

    bool _cleaned;
    void Cleanup()
    {
        if (_cleaned) return; _cleaned = true;
        _timer.Dispose();
        lock (_monLock) { _monGone = true; _mon.Dispose(); } _vf.Dispose(); _audio.StatusChanged -= OnAudio; Health.Changed -= OnHealth;
    }

    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) CloseOrMinimize(); base.OnKeyDown(e); }
    protected override bool IsDragArea(PointF p) => p.Y < 108;

    void SetVolume(float level)
    {
        _vf.Set(level);
        _volume = _vf.Level;
    }

    void Toast(string s) { _toast = s; _toastUntil = Environment.TickCount64 + 4000; Invalidate(); }

    // ------------------------------------------------------------------ render
    protected override void Render(Graphics g, SizeF size)
    {
        Header(g);

        W = size.Width; H = size.Height;
        float extra = Math.Max(0, H - BaseH);   // full screen on a taller screen: give the rows the extra height
        float cw = (W - Pad * 2 - 14 * 3) / 4, y1 = 120, ch1 = 170 + extra * 0.3f;
        Gauge(g, new RectangleF(Pad, y1, cw, ch1), _mon.Cpu, $"{_mon.Cpu * 100:0}%", "İşlemci",
            (_mon.CpuGhz > 0 ? $"{_mon.CpuName} · {_mon.CpuGhz.ToString("0.0", Tr)} GHz" : _mon.CpuName) + (_mon.CpuTemp > 0 ? $" · {_mon.CpuTemp:0}°C" : ""));
        Gauge(g, new RectangleF(Pad + (cw + 14), y1, cw, ch1), _mon.Gpu, _mon.GpuOk ? $"{_mon.Gpu * 100:0}%" : "—", "Ekran kartı",
            _mon.GpuOk && _mon.GpuTemp > 0 ? $"{_mon.GpuName} · {_mon.GpuTemp:0}°C" : _mon.GpuName);
        Gauge(g, new RectangleF(Pad + (cw + 14) * 2, y1, cw, ch1), _mon.Ram, $"{_mon.Ram * 100:0}%", "Bellek",
            $"{_mon.RamUsedGb.ToString("0.0", Tr)} / {_mon.RamTotalGb:0} GB");
        _netPeak = Math.Max(_netPeak, _mon.NetDown);
        Gauge(g, new RectangleF(Pad + (cw + 14) * 3, y1, cw, ch1), (float)(_mon.NetDown / _netPeak), Speed(_mon.NetDown), "Ağ",
            $"↓ {Speed(_mon.NetDown)}  ↑ {Speed(_mon.NetUp)}", smallValue: true);

        float yh = y1 + ch1 + 14, chh = 116;
        HealthCard(g, new RectangleF(Pad, yh, W - Pad * 2, chh));
        float y2 = yh + chh + 14, ch2 = 170 + extra * 0.4f, w2a = (W - Pad * 2 - 14) * 0.575f;
        History(g, new RectangleF(Pad, y2, w2a, ch2));
        DiskCard(g, new RectangleF(Pad + w2a + 14, y2, W - Pad * 2 - w2a - 14, ch2));

        float y3 = y2 + ch2 + 14, ch3 = H - y3 - Pad, w3 = (W - Pad * 2 - 14) / 2;
        AudioCard(g, new RectangleF(Pad, y3, w3, ch3));
        ToolsCard(g, new RectangleF(Pad + w3 + 14, y3, w3, ch3));
    }

    void Header(Graphics g)
    {
        var now = DateTime.Now;
        string hello = now.Hour switch { >= 5 and < 11 => "Günaydın", >= 11 and < 17 => "İyi günler", >= 17 and < 22 => "İyi akşamlar", _ => "İyi geceler" };
        DrawText(g, $"{hello}, {SystemInfo.FirstName}", Bold(28), P.Text, new RectangleF(Pad, 40, 560, 40));
        var up = SystemMonitor.Uptime;
        string upText = up.TotalHours >= 24 ? $"{(int)up.TotalDays} gün {up.Hours} sa" : up.TotalHours >= 1 ? $"{(int)up.TotalHours} sa {up.Minutes} dk" : $"{up.Minutes} dk";
        DrawText(g, $"{upText} süredir açık", F(13.5f), P.Sub, new RectangleF(Pad, 82, 560, 20));

        DrawText(g, now.ToString("HH:mm", Tr), Light(36), P.Text, new RectangleF(W - Pad - 260, 40, 260, 44), StringAlignment.Far);
        DrawText(g, now.ToString("d MMMM yyyy, dddd", Tr), F(13), P.Sub, new RectangleF(W - Pad - 300, 84, 300, 20), StringAlignment.Far);

        // top-right: groups, sound, minimise, close
        float bx = W - 12 - 32;
        TopButton(g, "close", "", ref bx, CloseOrMinimize, danger: true);
        TopButton(g, "max", Maximized ? "" : "", ref bx, ToggleMaximize);
        TopButton(g, "min", "", ref bx, () => WindowState = FormWindowState.Minimized);
        bx -= 8;
        TopButton(g, "audio", "", ref bx, _openAudio);
        TopButton(g, "groups", "\uE713", ref bx, _openGroups);   // settings
    }

    void TopButton(Graphics g, string key, string glyph, ref float x, Action click, bool danger = false)
    {
        var r = new RectangleF(x, 10, 34, 28);
        if (IsHover(key)) FillRound(g, r, 8, danger ? Color.FromArgb(200, P.Danger) : P.Hover);
        Glyph(g, glyph, 13, IsHover(key) && danger ? Color.White : P.Sub, r);
        AddHot(key, r, click);
        x -= 36;
    }

    void Gauge(Graphics g, RectangleF r, float value, string center, string label, string sub, bool smallValue = false)
    {
        Card(g, r);
        var c = new PointF(r.X + r.Width / 2, r.Y + 64);
        Ring(g, c, 42, 9, value);
        DrawText(g, center, Bold(smallValue ? 14 : 21), P.Text, new RectangleF(c.X - 42, c.Y - 14, 84, 28), StringAlignment.Center, StringAlignment.Center);
        DrawText(g, label, Bold(14), P.Text, new RectangleF(r.X + 8, r.Y + 118, r.Width - 16, 20), StringAlignment.Center);
        DrawText(g, sub, F(12), P.Sub, new RectangleF(r.X + 8, r.Y + 139, r.Width - 16, 18), StringAlignment.Center);
    }

    void History(Graphics g, RectangleF r)
    {
        Card(g, r);
        DrawText(g, "İşlemci geçmişi · son 60 sn", F(13), P.Sub, new RectangleF(r.X + 16, r.Y + 14, r.Width - 120, 18));
        DrawText(g, $"%{_mon.Cpu * 100:0}", F(13), P.Sub, new RectangleF(r.Right - 116, r.Y + 14, 100, 18), StringAlignment.Far);

        var plot = new RectangleF(r.X + 16, r.Y + 42, r.Width - 32, 74);
        int n = Math.Min(_mon.HistoryCount, 60);
        if (n >= 2)
        {
            var pts = new List<PointF>();
            for (int i = 60 - n; i < 60; i++)
                pts.Add(new PointF(plot.X + plot.Width * i / 59f, plot.Bottom - plot.Height * Math.Clamp(_mon.HistoryAt(i), 0.02f, 1f)));
            using var area = new GraphicsPath();
            area.AddLines(pts.ToArray());
            area.AddLine(pts[^1], new PointF(pts[^1].X, plot.Bottom));
            area.AddLine(new PointF(pts[^1].X, plot.Bottom), new PointF(pts[0].X, plot.Bottom));
            area.CloseFigure();
            using (var fill = new LinearGradientBrush(plot, Color.FromArgb(110, P.Accent), Color.FromArgb(0, P.Accent), LinearGradientMode.Vertical)) g.FillPath(fill, area);
            using var pen = new Pen(P.Accent, 2f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts.ToArray());
        }

        float y = r.Bottom - 40;
        Stat(g, r.X + 16, y, "VRAM", _mon.GpuOk ? $"{_mon.VramGb.ToString("0.0", Tr)} GB" : "—");
        Stat(g, r.X + 16 + 130, y, "Ekran kartı fanı", !_mon.GpuOk || _mon.GpuFan < 0 ? "—" : _mon.GpuFan == 0 ? "durgun" : _mon.GpuFanRpm ? $"{_mon.GpuFan:0} rpm" : $"%{_mon.GpuFan:0}");
    }

    void Stat(Graphics g, float x, float y, string label, string value)
    {
        DrawText(g, label, F(12), P.Sub, new RectangleF(x, y + 5, 120, 18));
        float lw = g.MeasureString(label, F(12)).Width;
        DrawText(g, value, Bold(16), P.Text, new RectangleF(x + lw + 6, y, 150, 24));
    }

    void DiskCard(Graphics g, RectangleF r)
    {
        Card(g, r);
        DrawText(g, "Diskler", F(13), P.Sub, new RectangleF(r.X + 16, r.Y + 14, 200, 18));
        float y = r.Y + 44;
        foreach (var d in _mon.Disks.Take(3))
        {
            DrawText(g, d.Name, Bold(13), P.Text, new RectangleF(r.X + 16, y, 60, 18));
            DrawText(g, $"{SizeText(d.Used)} / {SizeText(d.Total)}", F(12.5f), P.Sub, new RectangleF(r.X + 70, y, r.Width - 86, 18), StringAlignment.Far);
            Bar(g, new RectangleF(r.X + 16, y + 22, r.Width - 32, 7), d.Total > 0 ? (float)d.Used / d.Total : 0);
            y += 40;
        }
    }

    void AudioCard(Graphics g, RectangleF r)
    {
        Card(g, r);
        DrawText(g, "Ses çıkışı", F(13), P.Sub, new RectangleF(r.X + 16, r.Y + 14, 200, 18));
        if (_volume >= 0) DrawText(g, $"%{_volume * 100:0}", F(13), P.Sub, new RectangleF(r.Right - 116, r.Y + 14, 100, 18), StringAlignment.Far);

        bool dual = false; string? def = null; List<Device> devices = new();
        { var o = _audio.Outputs; dual = _audio.DualActive; def = o.DefaultId; devices = o.Devices; }   // cached: no audio-service calls while painting
        float x = r.X + 16, y = r.Y + 42;
        if (devices.Count >= 2) Chip(g, "o:dual", "YK-Audio", dual, ref x, ref y, r, () => _audio.SelectDual());
        foreach (var d in devices)
        {
            string id = d.Id;
            string name = CoreAudio.ShortName(d.Name);
            if (name.StartsWith("Kulaklık", StringComparison.OrdinalIgnoreCase)) name = "Kulaklık";
            Chip(g, "o:" + id, name, !dual && id == def, ref x, ref y, r, () => _audio.SelectSingle(id));
        }

        var bar = new RectangleF(r.X + 52, r.Bottom - 30, r.Width - 68, 7);
        DrawText(g, "Ses", F(12), P.Sub, new RectangleF(r.X + 16, bar.Y - 6, 40, 18));
        Bar(g, bar, Math.Max(0, _volume));
        var hit = RectangleF.Inflate(bar, 0, 9);
        AddHot("vol", hit, drag: p => SetVolume((p.X - bar.X) / bar.Width));
    }

    void Chip(Graphics g, string key, string text, bool on, ref float x, ref float y, RectangleF card, Action click)
    {
        float w = g.MeasureString(text, F(12.5f)).Width + 26;
        if (x + w > card.Right - 16) { x = card.X + 16; y += 36; }
        var r = new RectangleF(x, y, w, 30);
        FillRound(g, r, 15, on ? P.ChipOn : IsHover(key) ? P.Hover : P.Chip);
        if (!on) StrokeRound(g, r, 15, P.CardBorder);
        DrawText(g, text, F(12.5f), on ? P.OnAccent : P.Text, r, StringAlignment.Center, StringAlignment.Center);
        AddHot(key, r, click);
        x += w + 8;
    }

    // ------------------------------------------------------------------ Bilgisayar sağlığı
    static readonly Color Good = Color.FromArgb(52, 199, 89), Warn = Color.FromArgb(255, 159, 10), Bad = Color.FromArgb(255, 69, 58);

    void HealthCard(Graphics g, RectangleF r)
    {
        Card(g, r);
        var items = Health.Items(_mon.CpuTemp, _mon.GpuOk ? _mon.GpuTemp : 0);
        DrawText(g, "Bilgisayar sağlığı", F(13), P.Sub, new RectangleF(r.X + 16, r.Y + 14, 240, 18));
        int issues = items.Count(i => i.Level > 0), worst = items.Count == 0 ? 0 : items.Max(i => i.Level);
        string summary = items.Count <= 1 ? "Denetleniyor…" : issues == 0 ? "İyi durumda" : $"Dikkat: {issues} konu";
        Color sc = issues == 0 ? Good : worst >= 2 ? Bad : Warn;
        var sumR = new RectangleF(r.Right - 16 - 220, r.Y + 12, 220, 22);
        float tw = g.MeasureString(summary, Bold(12.5f)).Width;
        using (var b = new SolidBrush(sc)) g.FillEllipse(b, sumR.Right - tw - 16, sumR.Y + 6, 9, 9);
        DrawText(g, summary, Bold(12.5f), P.Text, sumR, StringAlignment.Far);

        int n = Math.Max(1, items.Count);
        float gap = 8, w = (r.Width - 32 - gap * (n - 1)) / n, top = r.Y + 42, h = r.Bottom - 12 - top;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var box = new RectangleF(r.X + 16 + i * (w + gap), top, w, h);
            bool can = it.Open != null;
            FillRound(g, box, 12, can && IsHover(it.Key) ? P.Hover : P.Chip);
            StrokeRound(g, box, 12, P.CardBorder);
            Color c = it.Level >= 2 ? Bad : it.Level == 1 ? Warn : Good;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, box.Right - 16, box.Y + 9, 7, 7);
            Glyph(g, it.Glyph, 14, P.Text, new RectangleF(box.X + 8, box.Y + 6, 20, 20));
            DrawText(g, it.Title, Bold(11.5f), P.Text, new RectangleF(box.X + 30, box.Y + 7, box.Width - 48, 18));
            DrawText(g, it.Text, F(10.5f), P.Sub, new RectangleF(box.X + 8, box.Y + 28, box.Width - 14, box.Height - 30), wrap: true);
            if (can) { var item = it; AddHot(it.Key, box, () => Health.Open(item)); }
        }
    }

    void ToolsCard(Graphics g, RectangleF r)
    {
        Card(g, r);
        DrawText(g, "Hızlı araçlar", F(13), P.Sub, new RectangleF(r.X + 16, r.Y + 14, 200, 18));
        var tools = new (string Key, string Glyph, string Label, Action Run, bool On)[]
        {
            ("t:game", "\uE7FC", "Oyun modu", () => { PowerModes.Toggle(PowerMode.Game); Toast(PowerModes.Current == PowerMode.Game ? "Oyun modu açık" : "Oyun modu kapalı"); }, PowerModes.Current == PowerMode.Game),
            ("t:quiet", "\uE708", "Sessiz mod", () => { PowerModes.Toggle(PowerMode.Quiet); Toast(PowerModes.Current == PowerMode.Quiet ? "Sessiz mod açık" : "Sessiz mod kapalı"); }, PowerModes.Current == PowerMode.Quiet),
            ("t:power", "\uE945", PowerPlanName(), CyclePowerPlan, false),
            ("t:temp", "\uE74D", "Temizlik", () => _openClean(), false),
        };
        float tw = (r.Width - 32 - 3 * 10) / 4, ty = r.Y + 42;
        for (int i = 0; i < tools.Length; i++)
        {
            var t = tools[i];
            var box = new RectangleF(r.X + 16 + i * (tw + 10), ty, tw, 44);
            bool lit = t.On || IsPressed(t.Key);
            FillRound(g, box, 14, lit ? P.ChipOn : IsHover(t.Key) ? P.Hover : P.Chip);
            if (!lit) StrokeRound(g, box, 14, P.CardBorder);
            Glyph(g, t.Glyph, 17, lit ? P.OnAccent : P.Text, box);
            DrawText(g, t.Label, F(11.5f), P.Sub, new RectangleF(box.X - 6, box.Bottom + 6, box.Width + 12, 30), StringAlignment.Center, wrap: true);
            AddHot(t.Key, RectangleF.Union(box, new RectangleF(box.X, box.Bottom, box.Width, 30)), t.Run);
        }
        if (_toast != null && Environment.TickCount64 < _toastUntil)
            DrawText(g, _toast, F(12), P.Accent, new RectangleF(r.X + 16, r.Bottom - 22, r.Width - 32, 16), StringAlignment.Center);
    }

    // ------------------------------------------------------------------ quick tools
    static string PowerPlanName() => PowerPlans.Active() is Guid g ? "Güç: " + PowerPlans.Name(g) : "Güç planı";

    /// <summary>Steps through the plans this PC really has.</summary>
    void CyclePowerPlan()
    {
        var plans = PowerPlans.All();
        if (plans.Count == 0) { Toast("Güç planı okunamadı"); return; }
        int i = plans.FindIndex(p => p.Id == PowerPlans.Active());
        var next = plans[(i + 1) % plans.Count];
        Toast(PowerPlans.SetActive(next.Id) ? $"Güç planı: {next.Name}" : "Güç planı değiştirilemedi");
        PowerModes.Update();   // a mode that is on carries over to the new plan
    }

    // ------------------------------------------------------------------ formatting
    static string Speed(double bps) => bps >= 1_000_000 ? $"{(bps / 1_048_576).ToString("0.0", Tr)} MB/s" : $"{bps / 1024:0} KB/s";

    static string SizeText(long bytes) => bytes >= 1L << 40 ? $"{(bytes / (double)(1L << 40)).ToString("0.0", Tr)} TB" : $"{bytes / (double)(1L << 30):0} GB";
}
