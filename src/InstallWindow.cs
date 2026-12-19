namespace YNSPanel;

/// <summary>"Kurulum": what this PC has (read from Windows), two choices, one button. Drawn like the rest of the panel.</summary>
internal sealed class InstallWindow : GlassWindow
{
    const float BaseW = 600, BaseH = 640;
    Installer.Found? _found;
    bool _startup = true, _sensors = true, _busy, _done;
    string? _status;
    Icon? _icon;

    public InstallWindow() : base(false, new Size((int)BaseW, (int)BaseH))
    {
        Text = "Kurulum — " + AppConfig.AppName;
        Task.Run(() =>
        {
            var f = Installer.Detect();
            Ui(() => { _found = f; _sensors = f.CpuKind != null; });
        });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
    }

    protected override bool IsDragArea(PointF p) => p.Y < 90;

    void Ui(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { a(); Invalidate(); }); else a(); } catch { }
    }

    protected override void Render(Graphics g, SizeF size)
    {
        float W = size.Width, H = size.Height;
        var icon = new RectangleF(28, 24, 48, 48);
        _icon ??= new Icon(Theme.AppIcon, 48, 48);
        g.DrawIcon(_icon, Rectangle.Round(icon));
        DrawText(g, AppConfig.AppName, Bold(20), P.Text, new RectangleF(90, 24, W - 140, 30));
        DrawText(g, Installer.AlreadyInstalled ? "Güncelleme" : "Kurulum", F(13), P.Sub, new RectangleF(90, 54, W - 140, 20));
        var close = new RectangleF(W - 46, 10, 34, 28);
        if (!_busy)
        {
            if (IsHover("close")) FillRound(g, close, 8, Color.FromArgb(200, P.Danger));
            Glyph(g, "", 13, IsHover("close") ? Color.White : P.Sub, close);
            AddHot("close", close, Close);
        }

        // what this PC has
        var card = new RectangleF(24, 92, W - 48, 236);
        Card(g, card, 18);
        DrawText(g, "BU BİLGİSAYARDA BULUNANLAR", Bold(11.5f), P.Sub, new RectangleF(card.X + 18, card.Y + 14, 400, 18));
        if (_found == null)
            DrawText(g, "Donanım okunuyor…", F(13), P.Sub, card, StringAlignment.Center, StringAlignment.Center);
        else
        {
            var f = _found;
            float y = card.Y + 42;
            Row(g, card, ref y, "", "İşlemci", f.Cpu, f.CpuKind != null ? "Yük, hız ve sıcaklık gösterilir" : "Yük ve hız gösterilir; bu işlemcinin sıcaklığı okunamıyor");
            Row(g, card, ref y, "", "Ekran kartı", f.Gpu, f.GpuTemp ? "Yük, bellek, sıcaklık ve fan gösterilir" : "Yük ve bellek gösterilir; sürücüsü sıcaklık bildirmiyor");
            Row(g, card, ref y, "", "Ses çıkışları", $"{f.Outputs} çıkış", f.Outputs >= 2 ? "YK-Audio kullanılabilir (sesi iki çıkıştan birden çalar)" : "Tek çıkış var; YK-Audio gizli kalır");
            Row(g, card, ref y, "", "Monitörler", string.Join(", ", f.Monitors), f.Monitors.Count > 1 ? "Her monitöre ayrı duvar kağıdı ve kar" : "Duvar kağıdı ve kar bu monitörde");
        }

        // choices
        float cy = card.Bottom + 14;
        cy = Switch(g, "sw:startup", W, cy, "Windows ile başlat", "Bilgisayar açılınca panel saatin yanında hazır bekler.", _startup, true, v => _startup = v);
        if (_found?.CpuKind != null)
        {
            bool ready = _found.PawnInstalled && _found.TaskExists;
            cy = Switch(g, "sw:sensors", W, cy, "İşlemci sıcaklığını göster",
                ready ? "Sıcaklık okuyucusu zaten kurulu." : "Küçük PawnIO sürücüsü kurulur; bir kez yönetici izni ister.",
                _sensors || ready, !ready, v => _sensors = v);
        }

        // action
        var br = new RectangleF(W - 24 - 180, H - 24 - 44, 180, 44);
        if (_done)
            DrawText(g, "Kuruldu. Panel saatin yanında çalışıyor.", Bold(13), P.Text, new RectangleF(24, br.Y, W - 48, 44), StringAlignment.Center, StringAlignment.Center);
        else if (_busy)
            DrawText(g, _status ?? "Kuruluyor…", F(13), P.Sub, new RectangleF(24, br.Y, W - 48, 44), StringAlignment.Center, StringAlignment.Center);
        else
        {
            DrawText(g, $"Yer: {Installer.Dir}", F(11), P.Sub, new RectangleF(24, br.Y, W - 48 - 200, 44), v: StringAlignment.Center, wrap: true);
            FillRound(g, br, 14, IsHover("go") ? P.Accent2 : P.ChipOn);
            DrawText(g, Installer.AlreadyInstalled ? "Güncelle" : "Kur", Bold(14), P.OnAccent, br, StringAlignment.Center, StringAlignment.Center);
            if (_found != null) AddHot("go", br, Go);
        }
    }

    void Row(Graphics g, RectangleF card, ref float y, string glyph, string title, string value, string note)
    {
        Glyph(g, glyph, 16, P.Accent, new RectangleF(card.X + 16, y + 2, 26, 26));
        DrawText(g, title, Bold(12.5f), P.Text, new RectangleF(card.X + 50, y, 120, 20));
        DrawText(g, value, F(12.5f), P.Text, new RectangleF(card.X + 170, y, card.Width - 186, 20));
        DrawText(g, note, F(11), P.Sub, new RectangleF(card.X + 50, y + 20, card.Width - 66, 18));
        y += 46;
    }

    float Switch(Graphics g, string key, float W, float y, string title, string desc, bool on, bool enabled, Action<bool> set)
    {
        var r = new RectangleF(24, y, W - 48, 64);
        Card(g, r, 16);
        if (enabled && !_busy && IsHover(key)) FillRound(g, RectangleF.Inflate(r, -1, -1), 15, P.Hover);
        DrawText(g, title, Bold(13.5f), enabled ? P.Text : P.Sub, new RectangleF(r.X + 18, r.Y + 11, r.Width - 100, 22));
        DrawText(g, desc, F(11.5f), P.Sub, new RectangleF(r.X + 18, r.Y + 34, r.Width - 100, 20));
        var sw = new RectangleF(r.Right - 18 - 46, r.Y + (r.Height - 26) / 2, 46, 26);
        FillRound(g, sw, 13, on ? P.ChipOn : P.Track);
        if (!on) StrokeRound(g, sw, 13, P.CardBorder);
        using (var kb = new SolidBrush(enabled ? Color.White : Color.FromArgb(160, 255, 255, 255)))
            g.FillEllipse(kb, new RectangleF(on ? sw.Right - 23 : sw.X + 3, sw.Y + 3, 20, 20));
        if (enabled && !_busy) AddHot(key, r, () => { set(!on); Invalidate(); });
        return y + r.Height + 10;
    }

    void Go()
    {
        if (_busy || _found == null) return;
        _busy = true;
        bool sensors = _found.CpuKind != null && _sensors && !(_found.PawnInstalled && _found.TaskExists);
        bool startup = _startup;
        Task.Run(() =>
        {
            try
            {
                Installer.Install(startup, sensors, s => Ui(() => _status = s));
                Ui(() =>
                {
                    _done = true; _busy = false;
                    var t = new System.Windows.Forms.Timer { Interval = 2500 };
                    t.Tick += (_, _) => { t.Dispose(); Close(); };
                    t.Start();
                });
            }
            catch (Exception ex) { Ui(() => { _busy = false; _status = null; MessageBox.Show(this, "Kurulamadı: " + ex.Message, AppConfig.AppName); }); }
        });
    }
}
