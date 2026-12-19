using System.Diagnostics;
using System.Drawing;
using static YNSPanel.CoreAudio;

namespace YNSPanel;

/// <summary>
/// "Ayarlar" in the Buzlu Cam style: taskbar groups and sound, in one window. Everything is drawn on
/// the glass (no classic controls); every change is saved immediately.
/// </summary>
internal sealed class SettingsWindow : GlassWindow
{
    const float BaseW = 940, BaseH = 640, NavW = 196, Gap = 16;
    float W = BaseW, H = BaseH;
    readonly AppConfig _cfg;
    readonly AudioManager _audio;
    readonly VolumeFollower _vf;
    string _page;
    int _sel;                 // selected group
    float _scroll;            // item grid scroll (logical px)
    float _gridViewH = 1, _gridContentH;
    string? _toast; long _toastUntil;
    long _deleteArmedUntil;
    bool _editing; string _editText = "";

    readonly Action? _lookChanged, _wallpaperChanged;
    readonly WallpaperManager? _wall;

    public SettingsWindow(AppConfig cfg, AudioManager audio, string page, Action? lookChanged = null, Action? wallpaperChanged = null,
                          WallpaperManager? wallpaper = null) : base(false, new Size((int)BaseW, (int)BaseH))
    {
        _cfg = cfg; _audio = audio; _page = page; _lookChanged = lookChanged; _wallpaperChanged = wallpaperChanged; _wall = wallpaper;
        Text = "Ayarlar — " + AppConfig.AppName;
        AllowDrop = true;
        _vf = new VolumeFollower(this, (_, _) => Invalidate());
        _audio.StatusChanged += OnAudio;
        var blink = new System.Windows.Forms.Timer { Interval = 530 };
        blink.Tick += (_, _) => { if (_editing || _toast != null || _deleteArmedUntil != 0) Invalidate(); };
        blink.Start();
        Updater.Changed += OnUpdater;
        _cleanup = () => { blink.Dispose(); _vf.Dispose(); _audio.StatusChanged -= OnAudio; Updater.Changed -= OnUpdater; };
        FormClosed += (_, _) => Cleanup();
    }

    Action? _cleanup;
    void Cleanup() { var c = _cleanup; _cleanup = null; c?.Invoke(); }
    protected override void Dispose(bool disposing) { if (disposing) Cleanup(); base.Dispose(disposing); }   // also when never shown (snapshots)

    public void ShowPage(string page)
    {
        _page = page; _editing = false; _listScroll = 0;
        if (page == "startup" && !_startupBusy) _startup = null;   // read again: something may have changed meanwhile
        if (page == "clean" && !_cleanBusy) _clean = null;
        Invalidate();
    }

    void OnUpdater() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(Invalidate); } catch { } }

    void OnAudio() { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { _vf.Rehook(); Invalidate(); }); }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
    }

    protected override bool IsDragArea(PointF p) => p.Y < 64;

    GroupConfig? Current => _sel >= 0 && _sel < _cfg.Groups.Count ? _cfg.Groups[_sel] : null;

    void Save()
    {
        try { _cfg.Save(); }
        catch (Exception ex) { Toast("Kaydedilemedi: " + ex.Message); }
    }

    void Toast(string s, int ms = 4500) { _toast = s; _toastUntil = Environment.TickCount64 + ms; Invalidate(); }

    // ------------------------------------------------------------------ render
    protected override void Render(Graphics g, SizeF size)
    {
        W = size.Width; H = size.Height;
        DrawText(g, "Ayarlar", Bold(24), P.Text, new RectangleF(28, 20, 300, 34));

        float bx = W - 12 - 32;
        TopButton(g, "close", "", ref bx, Close, danger: true);
        TopButton(g, "max", Maximized ? "" : "", ref bx, ToggleMaximize);
        TopButton(g, "min", "", ref bx, () => WindowState = FormWindowState.Minimized);

        // navigation (on an opaque card, so its text is ClearType too)
        Card(g, new RectangleF(10, 64, NavW - 4, H - 64 - 24), 16);
        NavItem(g, "nav:general", "", "Genel", 72, _page == "general", () => ShowPage("general"));
        NavItem(g, "nav:update", "\uE895", "Güncelleştirmeler", 116, _page == "update", () => ShowPage("update"));
        NavItem(g, "nav:theme", "", "Tema", 160, _page == "theme", () => ShowPage("theme"));
        NavItem(g, "nav:wall", "", "Duvar kağıdı", 204, _page == "wallpaper", () => ShowPage("wallpaper"));
        NavItem(g, "nav:snow", "", "Kar", 248, _page == "snow", () => ShowPage("snow"));
        NavItem(g, "nav:groups", "", "Gruplar", 292, _page == "groups", () => ShowPage("groups"));
        NavItem(g, "nav:audio", "", "Ses", 336, _page == "audio", () => ShowPage("audio"));
        NavItem(g, "nav:perf", "\uE945", "Performans", 380, _page == "perf", () => ShowPage("perf"));
        NavItem(g, "nav:startup", "\uE768", "Başlangıç", 424, _page == "startup", () => ShowPage("startup"));
        NavItem(g, "nav:clean", "\uE74D", "Temizlik", 468, _page == "clean", () => ShowPage("clean"));
        NavItem(g, "nav:about", "\uE946", "Hakkında", 512, _page == "about", () => ShowPage("about"));

        var content = new RectangleF(NavW + Gap, 72, W - NavW - Gap - 24, H - 72 - 24);
        switch (_page)
        {
            case "audio": AudioPage(g, content); break;
            case "general": GeneralPage(g, content); break;
            case "theme": ThemePage(g, content); break;
            case "wallpaper": WallpaperPage(g, content); break;
            case "snow": SnowPage(g, content); break;
            case "startup": StartupPage(g, content); break;
            case "clean": CleanPage(g, content); break;
            case "perf": PerformancePage(g, content); break;
            case "update": UpdatePage(g, content); break;
            case "about": AboutPage(g, content); break;
            case "groups": GroupsPage(g, content); break;
            default: GeneralPage(g, content); break;
        }

        if (_toast != null && Environment.TickCount64 < _toastUntil)
        {
            float tw = Math.Min(W - 80, g.MeasureString(_toast, F(12.5f)).Width + 36);
            var r = new RectangleF((W - tw) / 2, H - 52, tw, 34);
            FillRound(g, r, 17, P.ChipOn);
            DrawText(g, _toast, F(12.5f), P.OnAccent, r, StringAlignment.Center, StringAlignment.Center);
        }
        else _toast = null;
    }

    void TopButton(Graphics g, string key, string glyph, ref float x, Action click, bool danger = false)
    {
        var r = new RectangleF(x, 10, 34, 28);
        if (IsHover(key)) FillRound(g, r, 8, danger ? Color.FromArgb(200, P.Danger) : P.Hover);
        Glyph(g, glyph, 13, IsHover(key) && danger ? Color.White : P.Sub, r);
        AddHot(key, r, click);
        x -= 36;
    }

    void NavItem(Graphics g, string key, string glyph, string text, float y, bool on, Action click)
    {
        var r = new RectangleF(16, y, NavW - 24, 38);
        if (on) FillRound(g, r, 12, P.NavOn);
        else if (IsHover(key)) FillRound(g, r, 12, P.Hover);
        if (on) { using var b = AccentBrush(r); g.FillRectangle(b, r.X + 2, r.Y + 10, 3, r.Height - 20); }
        Glyph(g, glyph, 15, on ? P.Text : P.Sub, new RectangleF(r.X + 10, r.Y, 26, r.Height));
        DrawText(g, text, on ? Bold(14) : F(14), on ? P.Text : P.Sub, new RectangleF(r.X + 44, r.Y, r.Width - 48, r.Height), v: StringAlignment.Center);
        AddHot(key, r, click);
    }

    bool Button(Graphics g, string key, string text, RectangleF r, Action click, bool primary = false, bool danger = false, string? glyph = null)
    {
        Color bg = primary ? P.ChipOn : danger ? Color.FromArgb(IsHover(key) ? 230 : 190, P.Danger) : IsHover(key) ? P.Hover : P.Chip;
        FillRound(g, r, 12, bg);
        if (!primary && !danger) StrokeRound(g, r, 12, P.CardBorder);
        Color fg = primary ? P.OnAccent : danger ? Color.White : P.Text;
        if (glyph != null)
        {
            float tw = g.MeasureString(text, F(12.5f)).Width;
            float start = r.X + (r.Width - tw - 22) / 2;
            Glyph(g, glyph, 12.5f, fg, new RectangleF(start, r.Y, 18, r.Height));
            DrawText(g, text, F(12.5f), fg, new RectangleF(start + 22, r.Y, tw + 4, r.Height), v: StringAlignment.Center);
        }
        else DrawText(g, text, F(12.5f), fg, r, StringAlignment.Center, StringAlignment.Center);
        AddHot(key, r, click);
        return true;
    }

    float ButtonWidth(Graphics g, string text, bool glyph = false) => g.MeasureString(text, F(12.5f)).Width + (glyph ? 46 : 28);

    // ------------------------------------------------------------------ general
    void GeneralPage(Graphics g, RectangleF c)
    {
        DrawText(g, "BAŞLANGIÇ", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 300, 18));
        float y = c.Y + 24;
        y = SwitchRow(g, "sw:startup", c, y, "Windows ile başlat", "Bilgisayar açılınca panel arka planda kendiliğinden çalışır.",
            _cfg.StartWithWindows, v => _cfg.StartWithWindows = v);
        y = SwitchRow(g, "sw:startmin", c, y, "Sistem tepsisinde başlat", "Windows açılınca hiçbir pencere açılmaz; panel saatin yanındaki simgede bekler. Kapalıyken kontrol paneli bir kez açılır.",
            _cfg.StartMinimized || !_cfg.ShowWelcome, v => { _cfg.StartMinimized = v; _cfg.ShowWelcome = true; });

        DrawText(g, "PENCERE", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y + 14, 300, 18));
        y += 38;
        y = SwitchRow(g, "sw:closemin", c, y, "Kapat düğmesi yalnızca küçültsün", "Kapalıyken kapat düğmesi pencereyi kapatır, panel saatin yanında çalışmaya devam eder. Açıkken pencere görev çubuğuna küçülür.",
            _cfg.CloseToMinimize, v => { _cfg.CloseToMinimize = v; _lookChanged?.Invoke(); });

        DrawText(g, "GÖREV ÇUBUĞU", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y + 4, 300, 18));
        y += 28;
        SwitchRow(g, "sw:autohide", c, y, "Görev çubuğunu otomatik gizle", "Fare ekranın altına gidince görünür; masaüstünde daha çok yer kalır.",
            _cfg.TaskbarAutoHide, v => { _cfg.TaskbarAutoHide = v; Taskbar.AutoHide = v; });
    }

    // ------------------------------------------------------------------ updates
    void UpdatePage(Graphics g, RectangleF c)
    {
        DrawText(g, "GÜNCELLEŞTİRMELER", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 300, 18));
        var card = new RectangleF(c.X, c.Y + 24, c.Width, 104);
        Card(g, card, 16);
        _appIcon ??= new Icon(Theme.AppIcon, 48, 48);
        g.DrawIcon(_appIcon, new Rectangle((int)card.X + 20, (int)card.Y + 28, 48, 48));
        DrawText(g, AppConfig.AppName, Bold(15), P.Text, new RectangleF(card.X + 84, card.Y + 22, card.Width - 330, 24));
        DrawText(g, $"Yüklü sürüm: {AppInfo.VersionText}", F(12.5f), P.Sub, new RectangleF(card.X + 84, card.Y + 47, card.Width - 330, 20));
        string status = Updater.Current switch
        {
            Updater.State.Checking => "GitHub'da yeni sürüm aranıyor…",
            Updater.State.UpToDate => $"Program güncel. Son denetim: {Updater.LastCheck:HH:mm}",
            Updater.State.Available => $"Yeni sürüm hazır: {Updater.LatestVersion}",
            Updater.State.Downloading => $"İndiriliyor… %{Updater.Percent}",
            Updater.State.Installing => "Kuruluyor; panel birazdan yeniden açılacak…",
            Updater.State.Failed => Updater.Error ?? "Bir sorun oluştu.",
            _ => "Yeni bir sürüm olup olmadığını denetleyebilirsiniz.",
        };
        Color sc = Updater.Current == Updater.State.Available ? P.Accent : Updater.Current == Updater.State.Failed ? P.Danger : P.Sub;
        DrawText(g, status, F(12.5f), sc, new RectangleF(card.X + 84, card.Y + 68, card.Width - 330, 20));
        if (Updater.Current == Updater.State.Downloading)
        {
            var bar = new RectangleF(card.X + 84, card.Bottom - 12, card.Width - 330, 4);
            FillRound(g, bar, 2, P.Track);
            FillRound(g, new RectangleF(bar.X, bar.Y, bar.Width * Updater.Percent / 100f, bar.Height), 2, P.Accent);
        }

        bool busy = Updater.Current is Updater.State.Checking or Updater.State.Downloading or Updater.State.Installing;
        string label = Updater.Current == Updater.State.Available ? $"{Updater.LatestVersion} sürümünü yükle" : busy ? "Lütfen bekleyin…" : "Güncelleştirmeleri denetle";
        float bw = Math.Max(210, ButtonWidth(g, label, true));
        var br = new RectangleF(card.Right - 20 - bw, card.Y + (card.Height - 40) / 2, bw, 40);
        if (busy) { FillRound(g, br, 12, P.Chip); DrawText(g, label, F(12.5f), P.Sub, br, StringAlignment.Center, StringAlignment.Center); }
        else if (Updater.Current == Updater.State.Available) Button(g, "up:install", label, br, () => _ = Updater.InstallAsync(), primary: true, glyph: "\uE896");
        else Button(g, "up:check", label, br, () => _ = Updater.CheckAsync(), primary: true, glyph: "\uE895");

        float y = card.Bottom + 12;
        if (Updater.Current == Updater.State.Available && !string.IsNullOrWhiteSpace(Updater.Notes))
        {
            var notes = new RectangleF(c.X, y, c.Width, 150);
            Card(g, notes, 16);
            DrawText(g, "Bu sürümde", Bold(12.5f), P.Text, new RectangleF(notes.X + 18, notes.Y + 12, 300, 20));
            string text = string.Join("\n", PlainNotes(Updater.Notes).Take(7));
            DrawText(g, text, F(11.5f), P.Sub, new RectangleF(notes.X + 18, notes.Y + 36, notes.Width - 36, notes.Height - 44), wrap: true);
            y = notes.Bottom + 12;
        }
        y = SwitchRow(g, "sw:autoupdate", c, y, "Güncelleştirmeleri kendiliğinden denetle",
            "Günde bir kez GitHub'a bakar ve yeni sürüm olunca bildirir. Kurmadan önce her zaman sizin onayınızı bekler.",
            _cfg.AutoUpdateCheck, v => _cfg.AutoUpdateCheck = v);
        float lw = ButtonWidth(g, "Sürüm geçmişi", true);
        Button(g, "up:history", "Sürüm geçmişi", new RectangleF(c.X, y + 2, lw, 36), () => AppInfo.Open(AppInfo.ReleasesUrl), glyph: "\uE81C");
    }
    Icon? _appIcon;

    /// <summary>Release notes (Markdown) as plain lines: headings without "#", list items with "•", no bold marks or quotes.</summary>
    static IEnumerable<string> PlainNotes(string md)
    {
        foreach (var raw in md.Replace("\r", "").Split('\n'))
        {
            string l = raw.Trim().Replace("**", "").Replace("`", "");
            if (l.Length == 0 || l.StartsWith(">")) continue;
            if (l.StartsWith("#")) { l = l.TrimStart('#').Trim(); if (l.Length > 0) yield return l; continue; }
            if (l.StartsWith("- ") || l.StartsWith("* ")) l = "• " + l[2..];
            yield return l;
        }
    }

    // ------------------------------------------------------------------ about
    void AboutPage(Graphics g, RectangleF c)
    {
        var head = new RectangleF(c.X, c.Y, c.Width, 132);
        Card(g, head, 16);
        _appIconBig ??= new Icon(Theme.AppIcon, 96, 96);
        g.DrawIcon(_appIconBig, new Rectangle((int)head.X + 22, (int)head.Y + 22, 88, 88));
        DrawText(g, AppConfig.AppName, Bold(19), P.Text, new RectangleF(head.X + 128, head.Y + 24, head.Width - 150, 30));
        DrawText(g, $"Sürüm {AppInfo.VersionText}  ·  Geliştiren: {AppInfo.Author}", F(12.5f), P.Sub, new RectangleF(head.X + 128, head.Y + 56, head.Width - 150, 20));
        DrawText(g, "Windows için hafif, sistem tepsisinde çalışan kişisel kontrol merkezi: sistem durumu, oyun ve sessiz mod, görev çubuğu, hareketli duvar kâğıdı ve daha fazlası.",
            F(12), P.Sub, new RectangleF(head.X + 128, head.Y + 80, head.Width - 150, 40), wrap: true);

        float y = head.Bottom + 16;
        DrawText(g, "BİLGİ", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y, 300, 18));
        y += 24;
        var info = new RectangleF(c.X, y, c.Width, 4 * 26 + 18);
        Card(g, info, 16);
        var osv = Environment.OSVersion.Version;   // Windows 11 still reports 10.0; its builds start at 22000
        string os = $"Windows {(osv.Major == 10 && osv.Build >= 22000 ? 11 : osv.Major)} (derleme {osv.Build})";
        var rows = new[]
        {
            ("Sürüm", AppInfo.VersionText),
            ("Çalışma ortamı", $".NET {Environment.Version} (programın içinde)"),
            ("İşletim sistemi", os),
            ("Lisans", "GPL-3.0 · ticari olmayan kullanım"),
        };
        for (int i = 0; i < rows.Length; i++)
        {
            var r = new RectangleF(info.X + 18, info.Y + 9 + i * 26, info.Width - 36, 26);
            DrawText(g, rows[i].Item1, F(12.5f), P.Sub, new RectangleF(r.X, r.Y, 160, r.Height), v: StringAlignment.Center);
            DrawText(g, rows[i].Item2, F(12.5f), P.Text, new RectangleF(r.X + 160, r.Y, r.Width - 160, r.Height), v: StringAlignment.Center);
        }

        y = info.Bottom + 16;
        float x = c.X;
        void Link(string key, string text, string glyph, Action a)
        {
            float w = ButtonWidth(g, text, true);
            if (x + w > c.Right) { x = c.X; y += 46; }
            Button(g, key, text, new RectangleF(x, y, w, 36), a, glyph: glyph);
            x += w + 10;
        }
        Link("ab:github", "GitHub sayfası", "\uE774", () => AppInfo.Open(AppInfo.RepoUrl));
        Link("ab:issue", "Sorun bildir", "\uE8F2", () => AppInfo.Open(AppInfo.IssuesUrl));
        Link("ab:license", "Lisans", "\uE8A5", () => AppInfo.Open(AppInfo.LicenseUrl));
        Link("ab:notices", "Üçüncü taraf bileşenler", "\uE8FD", () => AppInfo.Open(AppInfo.NoticesUrl));
        Link("ab:data", "Ayar klasörünü aç", "\uE8B7", () => AppInfo.Open(AppConfig.DataDir));
        y += 46; x = c.X;
        float dw = ButtonWidth(g, "Programı kaldır", true);
        Button(g, "ab:uninstall", "Programı kaldır", new RectangleF(c.X, y, dw, 36), Uninstall, danger: true, glyph: "\uE74D");

        DrawText(g, $"© {DateTime.Now.Year} {AppInfo.Author}. Kar özelliği Snowhush'ı, sıcaklık okuma PawnIO'yu kullanır; görev çubuğu boyama TranslucentTB'den esinlenmiştir.",
            F(11), P.Sub, new RectangleF(c.X + 6, c.Bottom - 34, c.Width - 12, 34), wrap: true);
    }
    Icon? _appIconBig;

    void Uninstall()
    {
        string exe = Installer.IsInstalledCopy ? Environment.ProcessPath! : Installer.Exe;
        if (!File.Exists(exe)) { Toast("Program kurulu değil; kaldırılacak bir şey yok."); return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--uninstall") { UseShellExecute = true })?.Dispose(); } catch { }
    }

    // ------------------------------------------------------------------ performance
    void PerformancePage(Graphics g, RectangleF c)
    {
        DrawText(g, "OYUN MODU", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 300, 18));
        float y = c.Y + 24;
        bool canBoost = _fastestPlan ??= PowerPlans.Fastest() != null;
        y = SwitchRow(g, "sw:gamepower", c, y, "Oyun açılınca kendiliğinden aç",
            canBoost ? "Tam ekran oyunda en hızlı güç planına geçer, oyun kapanınca eski hale döner. Pilde çalışırken dokunmaz."
                     : "Tam ekran oyunda oyun modu açılır (bu bilgisayarda ayrı bir yüksek performans planı yok).",
            _cfg.GamePower, v => { _cfg.GamePower = v; PowerModes.Update(); });
        y = SwitchRow(g, "sw:turbo", c, y, "Turbo", "Oyun modunda işlemcinin hızlandırması en atak düzeyde çalışır.",
            _cfg.GameTurbo, v => { _cfg.GameTurbo = v; PowerModes.Update(); });

        DrawText(g, "SESSİZ MOD", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y + 4, 300, 18));
        y += 28;
        y = SwitchRow(g, "sw:quiet", c, y, "Masaüstünde sessiz mod",
            "Oyun dışında işlemcinin turbosu kapanır ve soğutma sakin moda geçer; işlemci serin kalır, fanlar yavaşlar.",
            _cfg.QuietOnDesktop, v => { _cfg.QuietOnDesktop = v; PowerModes.Update(); });

        DrawText(g, "SICAKLIK", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y + 4, 300, 18));
        y += 28;
        SwitchRow(g, "sw:heat", c, y, "Aşırı ısınma uyarısı", "İşlemci ya da ekran kartı çok ısınırsa Windows bildirimi gösterir.",
            _cfg.HeatAlerts, v => _cfg.HeatAlerts = v);
    }
    bool? _fastestPlan;

    /// <summary>One setting on its own card: title, a grey explanation and an on/off switch.</summary>
    float SwitchRow(Graphics g, string key, RectangleF c, float y, string title, string desc, bool on, Action<bool> set, bool enabled = true)
    {
        var r = new RectangleF(c.X, y, c.Width, 66);
        Card(g, r, 16);
        if (enabled && IsHover(key)) FillRound(g, RectangleF.Inflate(r, -1, -1), 15, P.Hover);
        Color tc = enabled ? P.Text : P.Sub;
        DrawText(g, title, Bold(14), tc, new RectangleF(r.X + 18, r.Y + 12, r.Width - 110, 22));
        DrawText(g, desc, F(12), P.Sub, new RectangleF(r.X + 18, r.Y + 35, r.Width - 110, 20));
        var sw = new RectangleF(r.Right - 18 - 46, r.Y + (r.Height - 26) / 2, 46, 26);
        bool shown = on && enabled;
        FillRound(g, sw, 13, shown ? P.ChipOn : P.Track);
        if (!shown) StrokeRound(g, sw, 13, P.CardBorder);
        var knob = new RectangleF(shown ? sw.Right - 23 : sw.X + 3, sw.Y + 3, 20, 20);
        using (var kb = new SolidBrush(enabled ? Color.White : Color.FromArgb(160, 255, 255, 255))) g.FillEllipse(kb, knob);
        if (enabled) AddHot(key, r, () => { set(!on); Save(); Invalidate(); });
        return y + r.Height + 10;
    }

    // ------------------------------------------------------------------ startup apps
    List<StartupEntry>? _startup; bool _startupBusy;
    float _listScroll, _listContentH, _listViewH = 1;

    void StartupPage(Graphics g, RectangleF c)
    {
        DrawText(g, "BAŞLANGIÇ UYGULAMALARI", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 400, 18));
        DrawText(g, "Windows açılırken kendiliğinden başlayan programlar. Kapattığın program silinmez; yalnızca açılışta başlamaz, istediğin an yeniden açabilirsin.",
            F(12), P.Sub, new RectangleF(c.X + 6, c.Y + 22, c.Width - 12, 36), wrap: true);
        var view = new RectangleF(c.X, c.Y + 64, c.Width, c.Bottom - c.Y - 64);
        if (_startup == null)
        {
            if (!_startupBusy) { _startupBusy = true; Task.Run(() => { var l = StartupApps.List(); Ui(() => { _startup = l; _startupBusy = false; }); }); }
            DrawText(g, "Okunuyor…", F(13), P.Sub, view, StringAlignment.Center, StringAlignment.Center);
            return;
        }
        if (_startup.Count == 0) { DrawText(g, "Windows ile başlayan program yok.", F(13), P.Sub, view, StringAlignment.Center, StringAlignment.Center); return; }

        const float rowH = 58, gap = 8;
        _listContentH = _startup.Count * (rowH + gap) - gap; _listViewH = view.Height;
        _listScroll = Math.Clamp(_listScroll, 0, Math.Max(0, _listContentH - _listViewH));
        var oldClip = g.Clip;
        g.SetClip(view);
        for (int i = 0; i < _startup.Count; i++)
        {
            var e = _startup[i];
            var r = new RectangleF(c.X, view.Y + i * (rowH + gap) - _listScroll, c.Width - (_listContentH > _listViewH ? 10 : 0), rowH);
            if (r.Bottom < view.Y || r.Y > view.Bottom) continue;
            string key = "su:" + i;
            Card(g, r, 14);
            if (IsHover(key) && !_startupBusy) FillRound(g, RectangleF.Inflate(r, -1, -1), 13, P.Hover);
            DrawText(g, e.Name, Bold(13.5f), P.Text, new RectangleF(r.X + 16, r.Y + 9, r.Width - 110, 22));
            DrawText(g, e.Detail + (e.Machine ? " · yönetici izni ister" : ""), F(11.5f), P.Sub, new RectangleF(r.X + 16, r.Y + 31, r.Width - 110, 18));
            DrawSwitch(g, new RectangleF(r.Right - 16 - 46, r.Y + (r.Height - 26) / 2, 46, 26), e.Enabled, !_startupBusy);
            var hit = RectangleF.Intersect(r, view);
            if (!_startupBusy && hit.Height > 8) AddHot(key, hit, () => ToggleStartup(e));
        }
        g.Clip = oldClip;
        if (_listContentH > _listViewH)
        {
            float th = view.Height * _listViewH / _listContentH, ty = view.Y + (view.Height - th) * (_listScroll / (_listContentH - _listViewH));
            FillRound(g, new RectangleF(c.Right - 5, ty, 4, th), 2, P.Track);
        }
    }

    void ToggleStartup(StartupEntry e)
    {
        _startupBusy = true; Invalidate();
        Task.Run(() =>
        {
            bool ok = StartupApps.Set(e, !e.Enabled);
            var l = StartupApps.List();
            Ui(() =>
            {
                _startup = l; _startupBusy = false;
                Toast(!ok ? "Değiştirilemedi (yönetici izni verilmedi)" : e.Enabled ? $"{e.Name} artık açılışta başlamayacak" : $"{e.Name} açılışta başlayacak");
            });
        });
    }

    // ------------------------------------------------------------------ cleanup
    List<CleanItem>? _clean; bool _cleanBusy;

    void CleanPage(Graphics g, RectangleF c)
    {
        DrawText(g, "TEMİZLİK", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 400, 18));
        DrawText(g, "Önce ne kadar yer açılacağı ölçülür; yalnızca seçtiklerin silinir. Kullanımdaki dosyalara ve bir günden yeni olanlara dokunulmaz.",
            F(12), P.Sub, new RectangleF(c.X + 6, c.Y + 22, c.Width - 12, 36), wrap: true);
        if (_clean == null)
        {
            var items = DiskCleanup.Items();
            _clean = items;
            Task.Run(() => { foreach (var it in items) { DiskCleanup.Measure(it); Ui(() => { }); } });
        }
        float y = c.Y + 64;
        const float rowH = 62;
        foreach (var it in _clean)
        {
            var r = new RectangleF(c.X, y, c.Width, rowH);
            string key = "cl:" + it.Key;
            Card(g, r, 14);
            bool has = it.Size > 0 || it.Size == -2;
            bool can = !_cleanBusy && has;
            if (can && IsHover(key)) FillRound(g, RectangleF.Inflate(r, -1, -1), 13, P.Hover);
            DrawText(g, it.Title, Bold(13.5f), can ? P.Text : P.Sub, new RectangleF(r.X + 16, r.Y + 9, r.Width - 220, 22));
            DrawText(g, it.Desc + (it.Admin ? " · yönetici izni ister" : ""), F(11.5f), P.Sub, new RectangleF(r.X + 16, r.Y + 33, r.Width - 220, 18));
            string size = it.Size == -2 ? "boyutu bilinmiyor" : it.Size < 0 ? "ölçülüyor…" : it.Size == 0 ? "boş" : Bytes(it.Size);
            DrawText(g, size, Bold(13), it.Size > 0 ? P.Text : P.Sub, new RectangleF(r.Right - 200, r.Y, 120, r.Height), StringAlignment.Far, StringAlignment.Center);
            DrawSwitch(g, new RectangleF(r.Right - 16 - 46, r.Y + (r.Height - 26) / 2, 46, 26), it.Selected && has, can);
            if (can) AddHot(key, r, () => { it.Selected = !it.Selected; Invalidate(); });
            y += rowH + 8;
        }
        long total = _clean.Where(i => i.Selected && i.Size > 0).Sum(i => i.Size);
        bool unknown = _clean.Any(i => i.Selected && i.Size == -2);
        bool measuring = _clean.Any(i => i.Size == -1);
        string label = _cleanBusy ? "Temizleniyor…" : measuring ? "Ölçülüyor…" : total == 0 && !unknown ? "Temizlenecek bir şey yok"
            : total > 0 ? $"Seçilenleri temizle ({Bytes(total)})" : "Seçilenleri temizle";
        var br = new RectangleF(c.Right - ButtonWidth(g, label, true), y + 8, ButtonWidth(g, label, true), 40);
        if (!_cleanBusy && !measuring && (total > 0 || unknown)) Button(g, "cl:run", label, br, RunClean, primary: true, glyph: "\uE74D");
        else { FillRound(g, br, 12, P.Chip); DrawText(g, label, F(12.5f), P.Sub, br, StringAlignment.Center, StringAlignment.Center); }
    }

    void RunClean()
    {
        if (_clean == null) return;
        var chosen = _clean.Where(i => i.Selected && (i.Size > 0 || i.Size == -2)).ToList();
        long before = chosen.Sum(i => Math.Max(0, i.Size));
        _cleanBusy = true; Invalidate();
        Task.Run(() =>
        {
            DiskCleanup.Clean(chosen);
            foreach (var it in chosen) DiskCleanup.Measure(it);
            long after = chosen.Sum(i => Math.Max(0, i.Size));
            bool admin = chosen.Any(i => i.Size == -2);
            Ui(() => { _cleanBusy = false; Toast(before - after > 0 ? $"{Bytes(before - after)} yer açıldı" + (admin ? ", Windows klasörleri de temizlendi" : "") : admin ? "Windows klasörleri temizlendi" : "Temizlendi"); });
        });
    }

    static string Bytes(long b) => b >= 1L << 30 ? $"{(b / (double)(1L << 30)).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"))} GB"
        : b >= 1L << 20 ? $"{b / (double)(1L << 20):0} MB" : $"{Math.Max(1, b / 1024)} KB";

    /// <summary>Runs on the window's thread and repaints (ignored once the window is gone).</summary>
    void Ui(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { a(); Invalidate(); }); } catch { }
    }

    void DrawSwitch(Graphics g, RectangleF sw, bool on, bool enabled)
    {
        bool shown = on && enabled;
        FillRound(g, sw, 13, on ? P.ChipOn : P.Track);
        if (!on) StrokeRound(g, sw, 13, P.CardBorder);
        var knob = new RectangleF(on ? sw.Right - 23 : sw.X + 3, sw.Y + 3, 20, 20);
        using var kb = new SolidBrush(enabled ? Color.White : Color.FromArgb(160, 255, 255, 255));
        g.FillEllipse(kb, knob);
        _ = shown;
    }

    // ------------------------------------------------------------------ snow (Snowhush)
    void SnowPage(Graphics g, RectangleF c)
    {
        DrawText(g, "KAR", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 400, 18));
        float y = SwitchRow(g, "sw:snow", c, c.Y + 24, "Kar yağdır",
            "Pencerelerin üstüne yağar, kenarlarda ve görev çubuğunda birikir; imleçle süpürülür.",
            _cfg.SnowOn, v =>
            {
                _cfg.SnowOn = v;
                SnowHost.Apply(_cfg);
                // Snowhush needs a moment to open its window; refresh the button then
                var t = new System.Windows.Forms.Timer { Interval = 1500 };
                t.Tick += (_, _) => { t.Stop(); t.Dispose(); if (!IsDisposed) Invalidate(); };
                t.Start();
            }, enabled: SnowHost.Installed);

        bool running = SnowHost.Running;
        var r = new RectangleF(c.X, y, c.Width, 96);
        Card(g, r, 16);
        DrawText(g, "Kar ayarları", Bold(14), running ? P.Text : P.Sub, new RectangleF(r.X + 18, r.Y + 14, r.Width - 240, 22));
        DrawText(g, running ? "Yoğunluk, mod (kar, yaprak, yağmur, kiraz çiçeği), birikme, erime ve görünüm ayarları."
                            : "Ayarlar, kar yağarken açılır.", F(12), P.Sub, new RectangleF(r.X + 18, r.Y + 38, r.Width - 240, 40));
        float bw = ButtonWidth(g, "Ayarları aç");
        if (running)
            Button(g, "snow-menu", "Ayarları aç", new RectangleF(r.Right - 18 - bw, r.Y + 30, bw, 36), () => SnowHost.ShowMenu(), primary: true);
        y = r.Bottom + 10;

        var n = new RectangleF(c.X, y, c.Width, 74);
        Card(g, n, 16);
        DrawText(g, "Snowhush", Bold(13), P.Text, new RectangleF(n.X + 18, n.Y + 12, 300, 20));
        DrawText(g, "© 2026 Mykhailo Bezruchko · PolyForm Noncommercial lisansıyla, kişisel kullanım için kaynağından derlendi.",
            F(12), P.Sub, new RectangleF(n.X + 18, n.Y + 36, n.Width - 36, 22));
    }

        // ------------------------------------------------------------------ moving wallpaper
    Dictionary<string, string>? _monitorNames;

    void WallpaperPage(Graphics g, RectangleF c)
    {
        void Changed() { Save(); _wallpaperChanged?.Invoke(); }

        DrawText(g, "HAREKETLİ DUVAR KAĞIDI", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 400, 18));
        float y = SwitchRow(g, "sw:wall", c, c.Y + 24, "Hareketli duvar kağıdı",
            "Seçtiğin video, masaüstü simgelerinin arkasında sessizce döngüde oynar. Ekran kartı çözer, işlemciyi yormaz.",
            _cfg.WallpaperOn, v => { _cfg.WallpaperOn = v; Changed(); });

        DrawText(g, "MONİTÖRLER", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y + 6, 300, 18));
        y += 30;
        var monitorNames = _monitorNames ??= SystemInfo.MonitorNames();   // read once per window (DisplayConfig calls)
        foreach (var scr in Screen.AllScreens.OrderByDescending(s => s.Primary))
        {
            bool canPan = _cfg.WallpaperOn && _wall?.CanPan(scr.DeviceName) == true;
            var r = new RectangleF(c.X, y, c.Width, canPan ? 116 : 74);
            Card(g, r, 16);
            if (canPan) PanSlider(g, r, scr.DeviceName);
            var b = scr.Bounds;
            string name = SystemInfo.MonitorName(scr, monitorNames) + (scr.Primary ? " · ana" : "") + (b.Height > b.Width ? " · dikey" : "");
            DrawText(g, name, Bold(14), P.Text, new RectangleF(r.X + 18, r.Y + 13, 260, 22));
            DrawText(g, $"{b.Width}×{b.Height}", F(12), P.Sub, new RectangleF(r.X + 18 + 160, r.Y + 15, 120, 20));
            string device = scr.DeviceName;
            bool has = _cfg.WallpaperVideos.TryGetValue(device, out var path) && !string.IsNullOrEmpty(path);
            string fileLine = !has ? "Video seçilmedi; bu monitörde duvar kağıdın olduğu gibi kalır."
                            : File.Exists(path) ? Path.GetFileName(path) : "Video bulunamadı: " + Path.GetFileName(path);
            DrawText(g, fileLine, F(12), has && File.Exists(path) ? P.Text : P.Sub, new RectangleF(r.X + 18, r.Y + 40, r.Width - 290, 20));

            float bx = r.Right - 14;
            if (has)
            {
                float rw = ButtonWidth(g, "Kaldır");
                bx -= rw;
                Button(g, "wall-del:" + device, "Kaldır", new RectangleF(bx, r.Y + 21, rw, 32), () => { _cfg.WallpaperVideos.Remove(device); Changed(); Invalidate(); });
                bx -= 8;
            }
            float pw = ButtonWidth(g, "Video seç…", glyph: true);
            bx -= pw;
            Button(g, "wall-pick:" + device, "Video seç…", new RectangleF(bx, r.Y + 21, pw, 32), () => PickVideo(device), primary: !has, glyph: "");
            y += r.Height + 10;
        }

        DrawText(g, "PERFORMANS", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y + 6, 300, 18));
        SwitchRow(g, "sw:wallpause", c, y + 30, "Ekran kaplanınca durdur",
            "Oyun, tam ekran video ya da büyütülmüş bir pencere monitörü kaplayınca o monitördeki video durur.",
            _cfg.WallpaperPauseCovered, v => { _cfg.WallpaperPauseCovered = v; Changed(); });
    }

    /// <summary>"Kadraj": slides which part of a wider video this monitor shows; the wallpaper follows live.</summary>
    void PanSlider(Graphics g, RectangleF card, string device)
    {
        float pan = _cfg.WallpaperPanX.TryGetValue(device, out var v) ? v : 0.5f;
        var bar = new RectangleF(card.X + 92, card.Y + 89, card.Width - 92 - 130, 6);
        DrawText(g, "Kadraj", Bold(12.5f), P.Text, new RectangleF(card.X + 18, bar.Y - 8, 70, 22));
        FillRound(g, bar, 3, P.Track);
        float kx = bar.X + bar.Width * pan;
        var knob = new RectangleF(kx - 9, bar.Y + bar.Height / 2 - 9, 18, 18);
        using (var kb = new SolidBrush(P.Accent)) g.FillEllipse(kb, knob);
        using (var kp = new Pen(Color.FromArgb(P.Dark ? 90 : 255, 255, 255, 255), 2f)) g.DrawEllipse(kp, RectangleF.Inflate(knob, -1, -1));
        string where = pan < 0.4f ? "Sola yakın" : pan > 0.6f ? "Sağa yakın" : "Ortada";
        DrawText(g, where, F(12), P.Sub, new RectangleF(bar.Right + 16, bar.Y - 7, 110, 20));
        AddHot("pan:" + device, RectangleF.Inflate(bar, 10, 14), drag: p =>
        {
            float nv = Math.Clamp((p.X - bar.X) / bar.Width, 0, 1);
            _cfg.WallpaperPanX[device] = nv;
            _wall?.SetPan(device, nv);       // the desktop moves while you drag
            SaveSoon();                      // written once the slider has rested for a moment
        });
    }

    System.Windows.Forms.Timer? _saveTimer;
    /// <summary>Saves 400 ms after the last change, so dragging writes the file once — and always the final value.</summary>
    void SaveSoon()
    {
        _saveTimer ??= new System.Windows.Forms.Timer { Interval = 400 };
        _saveTimer.Tick -= SaveTick; _saveTimer.Tick += SaveTick;
        _saveTimer.Stop(); _saveTimer.Start();
    }
    /// <summary>Puts the video windows back on top after Explorer rebuilt its wallpaper layer (any thread).</summary>
    void _wallRebuild()
    {
        var wall = _wall;
        if (wall == null) return;
        var ui = Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null;
        if (ui != null && !ui.IsDisposed) ui.BeginInvoke(() => wall.Apply(_cfg));
    }

    void SaveTick(object? s, EventArgs e)
    {
        _saveTimer!.Stop();
        Save();
        // Snowhush lays its snow on a frame cropped like the video: tell it the new framing
        if (_page == "wallpaper") WallpaperStill.Sync(_cfg, _cfg.Save);
        // the still wallpaper behind the video follows the new framing (Snowhush reads it)

    }

    void PickVideo(string device)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Duvar kağıdı için video seç",
            Filter = "Videolar|*.mp4;*.m4v;*.mov;*.wmv;*.mkv;*.webm|Tüm dosyalar|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _cfg.WallpaperVideos[device] = dlg.FileName;
        _cfg.WallpaperOn = true;              // picking a video means "I want it": switch the feature on
        Save(); _wallpaperChanged?.Invoke();
        Toast("Video duvar kağıdı ayarlandı");
        Invalidate();
    }

    // ------------------------------------------------------------------ theme
    static readonly (string Id, string Title)[] BoxStyles =
        { ("standart", "Standart"), ("gomuk", "İçe gömük"), ("kart", "Kabarık kart"), ("bosluk", "Geniş boşluk"), ("buzlu", "Buzlu iç cam") };

    void ThemePage(Graphics g, RectangleF c)
    {
        void Changed() { Save(); _lookChanged?.Invoke(); }

        // light / dark
        DrawText(g, "GÖRÜNÜM", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, c.Y, 300, 18));
        float x = c.X, y = c.Y + 24;
        foreach (var (id, title) in new[] { ("auto", "Windows'a göre"), ("dark", "Koyu"), ("light", "Açık") })
        {
            bool on = _cfg.ThemeMode == id; string key = "mode:" + id;
            var r = new RectangleF(x, y, 150, 36);
            FillRound(g, r, 18, on ? P.ChipOn : IsHover(key) ? P.Hover : P.Chip);
            if (!on) StrokeRound(g, r, 18, P.CardBorder);
            DrawText(g, title, on ? Bold(13) : F(13), on ? P.OnAccent : P.Text, r, StringAlignment.Center, StringAlignment.Center);
            AddHot(key, r, () => { _cfg.ThemeMode = id; Changed(); });
            x += 160;
        }

        // colour palettes: each swatch shows the palette's own window, card and accent colours
        y += 58;
        DrawText(g, "RENK PALETİ", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y, 300, 18));
        y += 24;
        int n = GlassPalette.Palettes.Length;
        float gap = 10, sw = (c.Width - gap * (n - 1)) / n, sh = 92;
        for (int i = 0; i < n; i++)
        {
            var p = GlassPalette.Palettes[i]; string key = "pal:" + p.Id; bool on = _cfg.Palette == p.Id;
            var r = new RectangleF(c.X + i * (sw + gap), y, sw, sh);
            FillRound(g, r, 16, p.Window);
            FillRound(g, new RectangleF(r.X + 10, r.Y + 10, r.Width - 20, 38), 10, p.Card);
            FillRound(g, new RectangleF(r.X + 18, r.Y + 22, 34, 14), 7, p.Accent);
            FillRound(g, new RectangleF(r.X + 58, r.Y + 24, r.Width - 86, 10), 5, Color.FromArgb(70, p.Text));
            DrawText(g, p.Title, on ? Bold(12.5f) : F(12.5f), p.Text, new RectangleF(r.X, r.Y + 56, r.Width, 26), StringAlignment.Center, StringAlignment.Center);
            if (on) StrokeRound(g, RectangleF.Inflate(r, 1.5f, 1.5f), 17.5f, P.Accent, 2.5f);
            else if (IsHover(key)) StrokeRound(g, RectangleF.Inflate(r, 1, 1), 17, P.Sub, 1.5f);
            else StrokeRound(g, r, 16, P.CardBorder);
            AddHot(key, r, () => { _cfg.Palette = p.Id; Changed(); });
        }
        DrawText(g, "Palet koyu temada yüzeyleri ve vurgu rengini, açık temada yalnız vurgu rengini değiştirir.", F(11.5f), P.Sub,
            new RectangleF(c.X + 6, y + sh + 8, c.Width - 12, 18));

        // inner box of the folder panels: a small live preview of each style
        y += sh + 44;
        DrawText(g, "KLASÖR PANELİNDEKİ KUTU", Bold(11.5f), P.Sub, new RectangleF(c.X + 6, y, 400, 18));
        y += 24;
        n = BoxStyles.Length; sw = (c.Width - gap * (n - 1)) / n; sh = 118;
        for (int i = 0; i < n; i++)
        {
            var (id, title) = BoxStyles[i]; string key = "box:" + id; bool on = _cfg.BoxStyle == id;
            var r = new RectangleF(c.X + i * (sw + gap), y, sw, sh);
            FillRound(g, r, 16, P.Card);
            var inner = new RectangleF(r.X + 8, r.Y + 10, r.Width - 16, 64);
            DrawGroupBox(g, inner, 10, id);
            for (int k = 0; k < 3; k++)
            {
                float s = 16, gx = inner.X + (inner.Width - 3 * s - 2 * 9) / 2 + k * (s + 9);
                FillRound(g, new RectangleF(gx, inner.Y + (inner.Height - s) / 2, s, s), 4.5f, Color.FromArgb(200, k == 1 ? P.Accent : P.Accent2));
            }
            DrawText(g, title, on ? Bold(12.5f) : F(12.5f), on ? P.Text : P.Sub, new RectangleF(r.X, r.Y + 80, r.Width, 28), StringAlignment.Center, StringAlignment.Center);
            if (on) StrokeRound(g, RectangleF.Inflate(r, 1.5f, 1.5f), 17.5f, P.Accent, 2.5f);
            else if (IsHover(key)) StrokeRound(g, RectangleF.Inflate(r, 1, 1), 17, P.Sub, 1.5f);
            else StrokeRound(g, r, 16, P.CardBorder);
            AddHot(key, r, () => { _cfg.BoxStyle = id; Changed(); });
        }
    }

    // ------------------------------------------------------------------ groups
    void GroupsPage(Graphics g, RectangleF c)
    {
        // group list
        var list = new RectangleF(c.X, c.Y, 200, c.Height);
        Card(g, list);
        DrawText(g, "Gruplar", F(13), P.Sub, new RectangleF(list.X + 16, list.Y + 14, 150, 18));
        float y = list.Y + 42;
        for (int i = 0; i < _cfg.Groups.Count; i++)
        {
            var grp = _cfg.Groups[i];
            var r = new RectangleF(list.X + 8, y, list.Width - 16, 42);
            string key = "grp" + i;
            if (i == _sel) FillRound(g, r, 12, P.ChipOn);
            else if (IsHover(key)) FillRound(g, r, 12, P.Hover);
            if (grp.IconPath is { Length: > 0 } ip && IconCache.Get(ip, (int)Math.Round(26 * S)) is { } bmp)
                g.DrawImage(bmp, new RectangleF(r.X + 10, r.Y + 8, 26, 26));
            DrawText(g, grp.Name, i == _sel ? Bold(13.5f) : F(13.5f), i == _sel ? P.OnAccent : P.Text, new RectangleF(r.X + 46, r.Y, r.Width - 52, r.Height), v: StringAlignment.Center);
            int idx = i;
            AddHot(key, r, () => { _sel = idx; _scroll = 0; _editing = false; _deleteArmedUntil = 0; Invalidate(); });
            y += 46;
        }
        Button(g, "newgroup", "Yeni grup", new RectangleF(list.X + 12, list.Bottom - 50, list.Width - 24, 36), NewGroup, glyph: "");

        var d = new RectangleF(list.Right + Gap, c.Y, c.Right - list.Right - Gap, c.Height);
        if (Current is not { } grpSel)
        {
            Card(g, d);
            DrawText(g, "Soldan bir grup seç ya da yeni bir grup oluştur.", F(14), P.Sub, d, StringAlignment.Center, StringAlignment.Center);
            return;
        }
        GroupDetails(g, d, grpSel);
    }

    void GroupDetails(Graphics g, RectangleF d, GroupConfig grp)
    {
        // header card: icon, name, folder, columns
        var head = new RectangleF(d.X, d.Y, d.Width, 128);
        Card(g, head);
        var iconR = new RectangleF(head.X + 18, head.Y + 18, 64, 64);
        if (IsHover("icon")) FillRound(g, RectangleF.Inflate(iconR, 6, 6), 16, P.Hover);
        if (grp.IconPath is { Length: > 0 } ip && IconCache.Get(ip, (int)Math.Round(64 * S)) is { } big) g.DrawImage(big, iconR);
        else { FillRound(g, iconR, 16, P.Chip); Glyph(g, "", 24, P.Sub, iconR); }
        DrawText(g, IsHover("icon") ? "Değiştir" : "Simge", F(11), P.Sub, new RectangleF(iconR.X - 8, iconR.Bottom + 8, iconR.Width + 16, 16), StringAlignment.Center);
        AddHot("icon", RectangleF.Inflate(iconR, 6, 6), PickIcon);

        // name (click to type)
        var nameR = new RectangleF(head.X + 104, head.Y + 16, head.Width - 104 - 150, 36);
        if (_editing)
        {
            FillRound(g, nameR, 10, P.Chip);
            StrokeRound(g, nameR, 10, P.Accent, 1.5f);
            string shown = _editText + ((Environment.TickCount64 / 530) % 2 == 0 ? "|" : " ");
            DrawText(g, shown, Bold(20), P.Text, new RectangleF(nameR.X + 10, nameR.Y, nameR.Width - 20, nameR.Height), v: StringAlignment.Center);
        }
        else
        {
            if (IsHover("name")) FillRound(g, nameR, 10, P.Hover);
            DrawText(g, grp.Name, Bold(20), P.Text, new RectangleF(nameR.X + 10, nameR.Y, nameR.Width - 40, nameR.Height), v: StringAlignment.Center);
            Glyph(g, "", 12, P.Sub, new RectangleF(nameR.Right - 30, nameR.Y, 24, nameR.Height));
        }
        AddHot("name", nameR, StartRename);

        // columns stepper
        float sx = head.Right - 140;
        DrawText(g, "Sütun", F(12), P.Sub, new RectangleF(sx, head.Y + 16, 120, 16), StringAlignment.Center);
        Button(g, "col-", "−", new RectangleF(sx + 8, head.Y + 36, 34, 30), () => { grp.Columns = Math.Max(1, grp.Columns - 1); Save(); Invalidate(); });
        DrawText(g, grp.Columns.ToString(), Bold(16), P.Text, new RectangleF(sx + 44, head.Y + 36, 36, 30), StringAlignment.Center, StringAlignment.Center);
        Button(g, "col+", "+", new RectangleF(sx + 82, head.Y + 36, 34, 30), () => { grp.Columns = Math.Min(12, grp.Columns + 1); Save(); Invalidate(); });

        // folder
        string folder = string.IsNullOrEmpty(grp.FolderPath) ? "Klasör bağlı değil" : grp.FolderPath!;
        DrawText(g, "Klasör", F(12), P.Sub, new RectangleF(head.X + 114, head.Y + 62, 60, 16));
        DrawText(g, folder, F(12.5f), P.Text, new RectangleF(head.X + 114, head.Y + 80, head.Width - 114 - 230, 18));
        float fx = head.Right - 18 - 100;
        if (!string.IsNullOrEmpty(grp.FolderPath))
        {
            Button(g, "folderclear", "Kaldır", new RectangleF(fx, head.Y + 82, 100, 30), () => { grp.FolderPath = null; Save(); Invalidate(); });
            fx -= 108;
        }
        Button(g, "folder", "Klasör seç", new RectangleF(fx, head.Y + 82, 100, 30), PickFolder);

        // items card
        var itemsR = new RectangleF(d.X, head.Bottom + 12, d.Width, d.Height - 128 - 12 - 52);
        Card(g, itemsR);
        var items = AppConfig.ResolveItems(grp);
        DrawText(g, $"İçindekiler · {items.Count} öğe", F(13), P.Sub, new RectangleF(itemsR.X + 16, itemsR.Y + 14, 300, 18));
        float aw = ButtonWidth(g, "Öğe ekle", true);
        Button(g, "additem", "Öğe ekle", new RectangleF(itemsR.Right - 16 - aw, itemsR.Y + 8, aw, 30), AddItems, glyph: "");

        var view = new RectangleF(itemsR.X + 10, itemsR.Y + 46, itemsR.Width - 20, itemsR.Height - 56);
        _gridViewH = view.Height;
        const float cw = 86, ch = 84;
        int cols = Math.Max(1, (int)(view.Width / cw));
        float offsetX = view.X + (view.Width - cols * cw) / 2;
        int rows = (int)Math.Ceiling(items.Count / (double)cols);
        _gridContentH = rows * ch;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _gridContentH - _gridViewH));

        if (items.Count == 0)
            DrawText(g, "Henüz öğe yok. Klasör seç, \"Öğe ekle\"ye bas ya da dosyaları bu pencereye sürükle.", F(13), P.Sub, view, StringAlignment.Center, StringAlignment.Center, wrap: true);

        var oldClip = g.Clip;
        g.SetClip(view);
        int px = (int)Math.Round(32 * S);
        for (int i = 0; i < items.Count; i++)
        {
            int col = i % cols, row = i / cols;
            var cell = new RectangleF(offsetX + col * cw, view.Y + row * ch - _scroll, cw, ch - 4);
            if (cell.Bottom < view.Y || cell.Y > view.Bottom) continue;
            string path = items[i];
            bool manual = grp.Items.Contains(path, StringComparer.OrdinalIgnoreCase);
            string key = "item" + i;
            if (IsHover(key)) FillRound(g, RectangleF.Inflate(cell, -3, -1), 12, P.Hover);
            if (Tile(path, px) is { } ic) g.DrawImage(ic, new RectangleF(cell.X + (cell.Width - 32) / 2, cell.Y + 8, 32, 32));
            DrawText(g, Title(path), F(11), manual ? P.Text : P.Sub, new RectangleF(cell.X + 3, cell.Y + 46, cell.Width - 6, 30), StringAlignment.Center, wrap: true);
            var visible = RectangleF.Intersect(cell, view);
            AddHot(key, visible, () => Launcher.Open(this, path),
                right: () =>
                {
                    if (manual) { grp.Items.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)); Save(); Toast($"\"{Title(path)}\" gruptan çıkarıldı"); }
                    else Toast("Bu öğe klasörden geliyor; kaldırmak için klasörden sil.");
                });
        }
        g.Clip = oldClip;
        if (_gridContentH > _gridViewH)   // thin scroll indicator
        {
            float th = view.Height * _gridViewH / _gridContentH, ty = view.Y + (view.Height - th) * (_scroll / (_gridContentH - _gridViewH));
            FillRound(g, new RectangleF(view.Right - 4, ty, 4, th), 2, P.Track);
        }

        // bottom actions
        float by = d.Bottom - 40;
        float pw = ButtonWidth(g, "Görev çubuğuna sabitle", true);
        Button(g, "pin", "Görev çubuğuna sabitle", new RectangleF(d.X, by, pw, 36), ShowPin, primary: true, glyph: "");
        bool armed = Environment.TickCount64 < _deleteArmedUntil;
        if (!armed) _deleteArmedUntil = 0;
        string delText = armed ? "Silmek için tekrar bas" : "Grubu sil";
        float dw = ButtonWidth(g, delText, true);
        Button(g, "delete", delText, new RectangleF(d.Right - dw, by, dw, 36), DeleteGroup, danger: armed, glyph: "");
        DrawText(g, "Elle eklenen bir öğeyi kaldırmak için sağ tıkla.", F(11.5f), P.Sub, new RectangleF(d.X + pw + 14, by, d.Width - pw - dw - 28, 36), v: StringAlignment.Center);
    }

    static string Title(string p)
    {
        string name = Path.GetFileName(p.TrimEnd('\\'));
        return Path.GetExtension(name).ToLowerInvariant() is ".lnk" or ".url" or ".exe" ? Path.GetFileNameWithoutExtension(name) : name;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_page == "startup")
        {
            _listScroll = Math.Clamp(_listScroll - e.Delta / 120f * 60, 0, Math.Max(0, _listContentH - _listViewH));
            Invalidate();
            return;
        }
        if (_page != "groups") return;
        _scroll = Math.Clamp(_scroll - e.Delta / 120f * 60, 0, Math.Max(0, _gridContentH - _gridViewH));
        Invalidate();
    }

    void NewGroup()
    {
        var grp = new GroupConfig { Name = "Yeni grup" };
        _cfg.Groups.Add(grp);
        _sel = _cfg.Groups.Count - 1;
        Save();
        StartRename();
    }

    void StartRename()
    {
        if (Current is not { } grp) return;
        _editing = true; _editText = grp.Name;
        Invalidate();
    }

    void CommitRename()
    {
        if (!_editing || Current is not { } grp) return;
        _editing = false;
        string name = _editText.Trim();
        if (name.Length > 0 && name != grp.Name) { grp.Name = name; Save(); Toast("Grup adı kaydedildi"); }
        Invalidate();
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (_editing && !char.IsControl(e.KeyChar) && _editText.Length < 40) { _editText += e.KeyChar; Invalidate(); e.Handled = true; }
        base.OnKeyPress(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_editing)
        {
            if (e.KeyCode == Keys.Back && _editText.Length > 0) { _editText = _editText[..^1]; Invalidate(); }
            else if (e.KeyCode == Keys.Enter) CommitRename();
            else if (e.KeyCode == Keys.Escape) { _editing = false; Invalidate(); }
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Escape) Close();
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        bool onName = HoverKey == "name";
        if (_editing && !onName) CommitRename();   // clicking anywhere else finishes the rename
        base.OnMouseDown(e);
    }

    void PickIcon()
    {
        if (Current is not { } grp) return;
        string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        using var dlg = new OpenFileDialog
        {
            Title = "Grup simgesi seç",
            Filter = "Simgeler (*.ico;*.exe;*.dll)|*.ico;*.exe;*.dll|Tüm dosyalar|*.*",
            InitialDirectory = Directory.Exists(pics) ? pics : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        grp.IconPath = dlg.FileName; Save(); Toast("Simge değişti"); Invalidate();
    }

    void PickFolder()
    {
        if (Current is not { } grp) return;
        using var dlg = new FolderBrowserDialog { Description = "Grubun içeriği bu klasörden gelsin", UseDescriptionForTitle = true };
        if (Directory.Exists(grp.FolderPath)) dlg.InitialDirectory = grp.FolderPath!;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        grp.FolderPath = dlg.SelectedPath; Save(); Invalidate();
    }

    void AddItems()
    {
        using var dlg = new OpenFileDialog { Title = "Gruba öğe ekle", Multiselect = true, DereferenceLinks = false, Filter = "Programlar ve kısayollar|*.lnk;*.url;*.exe;*.bat;*.cmd|Tüm dosyalar|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) AddPaths(dlg.FileNames);
    }

    void AddPaths(IEnumerable<string> paths)
    {
        if (Current is not { } grp) return;
        int n = 0;
        foreach (var p in paths)
            if (!grp.Items.Contains(p, StringComparer.OrdinalIgnoreCase)) { grp.Items.Add(p); n++; }
        if (n > 0) { Save(); Toast($"{n} öğe eklendi"); }
        Invalidate();
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        e.Effect = _page == "groups" && Current != null && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Link : DragDropEffects.None;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) AddPaths(files);
    }

    void ShowPin()
    {
        if (Current is not { } grp) return;
        Save();   // makes sure the Start-menu shortcut exists
        Toast($"Başlat'ı aç, \"{grp.Name}\" yaz, sağ tıkla → Görev çubuğuna sabitle", 9000);
    }

    void DeleteGroup()
    {
        if (Current is not { } grp) return;
        if (Environment.TickCount64 >= _deleteArmedUntil) { _deleteArmedUntil = Environment.TickCount64 + 3500; Invalidate(); return; }
        _deleteArmedUntil = 0;
        _cfg.Groups.Remove(grp);
        _sel = Math.Min(_sel, _cfg.Groups.Count - 1);
        Save();
        Toast($"\"{grp.Name}\" silindi. Klasördeki dosyalara dokunulmadı.");
    }

    // ------------------------------------------------------------------ sound
    void AudioPage(Graphics g, RectangleF c)
    {
        bool dual = false; string? def = null; List<Device> devices = new();
        { var o = _audio.Outputs; dual = _audio.DualActive; def = o.DefaultId; devices = o.Devices; }   // cached: no audio-service calls while painting

        // output + volume
        var outR = new RectangleF(c.X, c.Y, c.Width, 168);
        Card(g, outR);
        DrawText(g, "Ses çıkışı", F(13), P.Sub, new RectangleF(outR.X + 16, outR.Y + 14, 200, 18));
        float x = outR.X + 16, y = outR.Y + 40;
        // YK-Audio only makes sense with a second output connected: on a one-speaker PC it is not offered at all
        bool canDual = devices.Count >= 2;
        if (canDual) Chip(g, "o:dual", "YK-Audio (iki monitör)", dual, ref x, ref y, outR, () => _audio.SelectDual());
        foreach (var dv in devices)
        {
            string id = dv.Id;
            Chip(g, "o:" + id, Short(dv.Name), !dual && id == def, ref x, ref y, outR, () => _audio.SelectSingle(id));
        }
        DrawText(g, _audio.Status, Bold(12.5f), P.Text, new RectangleF(outR.X + 16, outR.Bottom - 66, outR.Width - 32, 18));
        var bar = new RectangleF(outR.X + 56, outR.Bottom - 30, outR.Width - 56 - 70, 7);
        DrawText(g, "Ses", F(12), P.Sub, new RectangleF(outR.X + 16, bar.Y - 6, 40, 18));
        Bar(g, bar, Math.Max(0, _vf.Level));
        DrawText(g, _vf.Level >= 0 ? $"%{_vf.Level * 100:0}" : "—", F(12.5f), P.Text, new RectangleF(bar.Right + 10, bar.Y - 7, 50, 20));
        AddHot("vol", RectangleF.Inflate(bar, 0, 9), drag: p => _vf.Set((p.X - bar.X) / bar.Width));

        // YK-Audio speakers
        if (!canDual) { WinSoundButton(g, c); return; }
        var ykR = new RectangleF(c.X, outR.Bottom + 12, c.Width, c.Bottom - outR.Bottom - 12 - 52);
        Card(g, ykR);
        DrawText(g, "YK-Audio · ana hoparlör (Windows bundan çalar)", F(13), P.Sub, new RectangleF(ykR.X + 16, ykR.Y + 14, ykR.Width - 32, 18));
        x = ykR.X + 16; y = ykR.Y + 40;
        foreach (var dv in devices)
        {
            string id = dv.Id;
            Chip(g, "p:" + id, Short(dv.Name), id == _cfg.AudioPrimaryId, ref x, ref y, ykR, () =>
            {
                _cfg.AudioPrimaryId = id; _cfg.AudioTargetIds.Remove(id); Save();
                if (_cfg.AudioDual) _audio.SelectDual(); else _audio.Reevaluate();
            });
        }
        y += 48;
        DrawText(g, "Sesin kopyalanacağı hoparlörler (birden fazla seçilebilir)", F(13), P.Sub, new RectangleF(ykR.X + 16, y, ykR.Width - 32, 18));
        x = ykR.X + 16; y += 26;
        foreach (var dv in devices.Where(dv => dv.Id != _cfg.AudioPrimaryId))
        {
            string id = dv.Id;
            bool on = _cfg.AudioTargetIds.Contains(id);
            Chip(g, "t:" + id, (on ? "✓ " : "") + Short(dv.Name), on, ref x, ref y, ykR, () =>
            {
                if (on) { int k = _cfg.AudioTargetIds.IndexOf(id); _cfg.AudioTargetIds.RemoveAt(k); if (k < _cfg.AudioGains.Count) _cfg.AudioGains.RemoveAt(k); }
                else { _cfg.AudioTargetIds.Add(id); _cfg.AudioGains.Add(1f); }
                Save(); _audio.Reevaluate();
            });
        }
        y += 50;
        var names = devices.ToDictionary(dv => dv.Id, dv => Short(dv.Name));
        // only speakers connected now: an unplugged one (monitor off) keeps its level and shows again when it is back
        var present = _cfg.AudioTargetIds.Where(names.ContainsKey).ToList();
        if (present.Count > 0) DrawText(g, "Kopya hoparlörlerin seviyesi (ana hoparlöre göre)", F(13), P.Sub, new RectangleF(ykR.X + 16, y, ykR.Width - 32, 18));
        y += 28;
        foreach (var id in present)
        {
            if (y + 20 > ykR.Bottom) break;
            DrawText(g, names[id], F(13), P.Text, new RectangleF(ykR.X + 16, y - 4, 160, 20));
            var gb = new RectangleF(ykR.X + 180, y + 2, ykR.Width - 180 - 80, 7);
            Bar(g, gb, _audio.GainOf(id));
            DrawText(g, $"%{_audio.GainOf(id) * 100:0}", F(12.5f), P.Text, new RectangleF(gb.Right + 10, y - 5, 60, 20));
            string gid = id;
            AddHot("g:" + id, RectangleF.Inflate(gb, 0, 9), drag: p => _audio.SetGain(gid, (p.X - gb.X) / gb.Width));
            y += 30;
        }
        if (_cfg.AudioTargetIds.Count == 0) DrawText(g, "Kopya hoparlör seçilmedi.", F(12.5f), P.Sub, new RectangleF(ykR.X + 16, y - 4, 300, 20));
        WinSoundButton(g, c);
    }

    void WinSoundButton(Graphics g, RectangleF c)
    {
        float sw = ButtonWidth(g, "Windows ses ayarları", true);
        Button(g, "winsound", "Windows ses ayarları", new RectangleF(c.X, c.Bottom - 40, sw, 36),
            () => Launcher.Open(this, "ms-settings:sound"), glyph: "");
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool gainDrag = PressedKey?.StartsWith("g:") == true;
        base.OnMouseUp(e);
        if (gainDrag) Save();   // keep the last speaker level
    }

    static string Short(string name) => CoreAudio.ShortName(name) is var s && s.StartsWith("Kulaklık", StringComparison.OrdinalIgnoreCase) ? "Kulaklık" : CoreAudio.ShortName(name);

    void Chip(Graphics g, string key, string text, bool on, ref float x, ref float y, RectangleF card, Action click)
    {
        float w = g.MeasureString(text, F(12.5f)).Width + 28;
        if (x + w > card.Right - 16) { x = card.X + 16; y += 38; }
        var r = new RectangleF(x, y, w, 32);
        FillRound(g, r, 16, on ? P.ChipOn : IsHover(key) ? P.Hover : P.Chip);
        if (!on) StrokeRound(g, r, 16, P.CardBorder);
        DrawText(g, text, F(12.5f), on ? P.OnAccent : P.Text, r, StringAlignment.Center, StringAlignment.Center);
        AddHot(key, r, click);
        x += w + 8;
    }
}
