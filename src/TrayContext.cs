using System.IO.Pipes;

namespace YNSPanel;

/// <summary>The resident part: tray icon, pipe listener, and the (lazily created) windows.</summary>
internal sealed class TrayContext : ApplicationContext
{
    readonly Control _ui = new();
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _groupsMenu = new("Gruplar");
    readonly ToolStripMenuItem _startup = new("Windows ile başlat") { CheckOnClick = true };
    AppConfig _cfg;
    GroupFlyout? _flyout;

    public TrayContext()
    {
        _ = _ui.Handle; // create the marshalling window on the UI thread
        _cfg = AppConfig.Load();
        ApplyLook();
        _audio = new AudioManager(_ui, _cfg);

        var menu = new ContextMenuStrip();
        MenuStyle.Apply(menu);   // the panel's own look: palette colours, rounded corners
        menu.ForeColor = Theme.Text;
        menu.Items.Add(new ToolStripMenuItem("Kontrol paneli", null, (_, _) => ShowDashboard()) { ForeColor = Theme.Text, Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_groupsMenu);
        menu.Items.Add("Ayarlar…", null, (_, _) => OpenSettings("general"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(BuildAudioMenu());
        menu.Items.Add(BuildTaskbarMenu());
        menu.Items.Add(BuildThemeMenu());
        menu.Items.Add(BuildSnowMenu());
        menu.Items.Add(new ToolStripSeparator());
        _startup.Checked = _cfg.StartWithWindows;
        _startup.CheckedChanged += (_, _) => { _cfg.StartWithWindows = _startup.Checked; _cfg.Save(); };
        menu.Items.Add(_startup);
        menu.Items.Add("Hakkında", null, (_, _) => OpenSettings("about"));
        menu.Items.Add("Çıkış", null, (_, _) => ExitApp());
        menu.Opening += (_, _) => { FillGroupsMenu(); if (_startup.Checked != _cfg.StartWithWindows) _startup.Checked = _cfg.StartWithWindows; };   // may have changed in Ayarlar

        _tray = new NotifyIcon { Icon = Theme.AppIcon, Text = "Yunus Kurt Yönetim Paneli", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(); };

        new Thread(PipeLoop) { IsBackground = true, Name = "Pipe" }.Start();

        // At sign-in Explorer may still be building the taskbar/desktop: apply our look a few seconds later.
        Taskbar.Painter = new TaskbarPainter(_ui);
        ApplyTaskbarSoon(4000);
        _wallpaper = new WallpaperManager(_ui);
        ApplyWallpaperSoon(4500);
        if (_cfg.SnowOn) SnowHost.Start();
        PrewarmIconsSoon();
        PowerModes.Init(_cfg);
        _game = new GameMode(_cfg);
        _heat = new HeatWatch(_cfg, _tray);
        Updater.StartAuto(_cfg, text => { _balloonOpensUpdate = true; _tray.ShowBalloonTip(10_000, "Güncelleştirme var", text, ToolTipIcon.Info); });
        _tray.BalloonTipClicked += (_, _) => { if (_balloonOpensUpdate) OpenSettings("update"); _balloonOpensUpdate = false; };
        _tray.BalloonTipClosed += (_, _) => _balloonOpensUpdate = false;
        // a monitor switched on/off, reconnected or rotated: rebuild the video windows for the new layout
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        // Explorer restarts (crash, update, settings change) rebuild the taskbar and forget auto-hide:
        // Windows broadcasts "TaskbarCreated" then, and we simply apply our settings again.
        _shellWatcher = new ShellWatcher(() => { ApplyTaskbarSoon(2500); ApplyWallpaperSoon(3000, explorerRestarted: true); });   // Explorer took our video windows with it
        _ready = true;
    }

    readonly ShellWatcher _shellWatcher;
    WallpaperManager _wallpaper = null!;

    // SystemEvents raises this on its own thread: hop to the UI thread; wait a little for Explorer to resize the desktop
    void OnDisplayChanged(object? s, EventArgs e) { try { _ui.BeginInvoke(() => ApplyWallpaperSoon(3000)); } catch { } }

    /// <summary>(Re)builds the moving wallpaper a moment later (Explorer needs time after sign-in / restart).</summary>
    /// <summary>Some seconds after start-up, fetch every group's icons in the background (see IconCache.Prewarm).</summary>
    void PrewarmIconsSoon()
    {
        var once = new System.Windows.Forms.Timer { Interval = 8000 };
        once.Tick += (_, _) =>
        {
            once.Stop(); once.Dispose();
            float s = _ui.DeviceDpi / 96f;
            // sources for the tiles: Ayarlar draws 32 px tiles, the group panels 48 px; Tile() asks for twice the size
            int[] sizes = { (int)Math.Round(64 * s), (int)Math.Round(96 * s), (int)Math.Round(32 * s), (int)Math.Round(48 * s) };
            IconCache.Prewarm(_cfg.Groups.SelectMany(Config_Items), sizes);
            if (Installer.IsInstalledCopy) Task.Run(() => { Components.RemoveOld(); Installer.RemoveDownloadedUpdates(); });   // parts of older builds, downloaded updates
        };
        once.Start();
    }

    static IEnumerable<string> Config_Items(GroupConfig g) => AppConfig.ResolveItems(g);

    /// <summary>A new still wallpaper made Explorer rebuild its wallpaper layer over the videos: rebuild them (any thread).</summary>
    void VideoBackOnTop() { try { _ui.BeginInvoke(() => _wallpaper.Apply(_cfg)); } catch { } }

    public void ApplyWallpaperSoon(int ms, bool explorerRestarted = false)
    {
        var once = new System.Windows.Forms.Timer { Interval = ms };
        once.Tick += (_, _) => { once.Stop(); once.Dispose(); _wallpaper.Apply(_cfg); WallpaperStill.Sync(_cfg, _cfg.Save, explorerRestarted, VideoBackOnTop); };
        once.Start();
    }
    readonly AudioManager _audio;
    GameMode? _game;
    HeatWatch? _heat;
    bool _balloonOpensUpdate;

    /// <summary>"Ses çıkışı": YK-Audio (both monitors) or a single speaker, plus the sound window.</summary>
    ToolStripMenuItem BuildAudioMenu()
    {
        var root = new ToolStripMenuItem("Ses çıkışı") { ForeColor = Theme.Text };
        root.DropDownItems.Add(new ToolStripMenuItem("…"));   // placeholder so the arrow shows
        root.DropDownOpening += (_, _) =>
        {
            root.DropDownItems.Clear();
            bool dual = _audio.DualActive;
            string? def = null;
            List<CoreAudio.Device> devices = new();
            { var o = _audio.Outputs; def = o.DefaultId; devices = o.Devices; }

            var yk = new ToolStripMenuItem(AudioManager.ModeName) { Checked = dual, ForeColor = Theme.Text, Font = new Font(root.Font, FontStyle.Bold) };
            yk.Click += (_, _) => _audio.SelectDual();
            if (devices.Count >= 2) root.DropDownItems.Add(yk);   // only with a second output connected
            foreach (var d in devices)
            {
                string id = d.Id;
                var item = new ToolStripMenuItem(CoreAudio.ShortName(d.Name)) { Checked = !dual && id == def, ForeColor = Theme.Text };
                item.Click += (_, _) => _audio.SelectSingle(id);
                root.DropDownItems.Add(item);
            }
            root.DropDownItems.Add(new ToolStripSeparator());
            root.DropDownItems.Add(new ToolStripMenuItem("Ses ayarları…", null, (_, _) => OpenAudioWindow()) { ForeColor = Theme.Text });
        };
        return root;
    }

    void OpenAudioWindow() => OpenSettings("audio");

    void ApplyTaskbarSoon(int ms)
    {
        var once = new System.Windows.Forms.Timer { Interval = ms };
        once.Tick += (_, _) => { once.Stop(); once.Dispose(); Taskbar.Apply(_cfg); };
        once.Start();
    }

    /// <summary>Invisible top-level window that only waits for the shell's "TaskbarCreated" broadcast.</summary>
    sealed class ShellWatcher : NativeWindow
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint RegisterWindowMessage(string name);

        readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        readonly Action _onRestart;

        public ShellWatcher(Action onRestart)
        {
            _onRestart = onRestart;
            CreateHandle(new CreateParams { Caption = "YunusKurtPanel.Shell", ExStyle = 0x80 /* tool window */ });
        }

        protected override void WndProc(ref Message m)
        {
            if ((uint)m.Msg == _taskbarCreated) _onRestart();
            base.WndProc(ref m);
        }
    }

    /// <summary>"Kar": on/off and Snowhush's own settings menu.</summary>
    ToolStripMenuItem BuildSnowMenu()
    {
        var root = new ToolStripMenuItem("Kar") { ForeColor = Theme.Text };
        var on = new ToolStripMenuItem("Kar yağdır") { CheckOnClick = true, ForeColor = Theme.Text };
        var settings = new ToolStripMenuItem("Kar ayarları…") { ForeColor = Theme.Text };
        root.DropDownItems.Add(on);
        root.DropDownItems.Add(settings);
        root.DropDownOpening += (_, _) =>
        {
            // Snowhush may have been quit from its own menu
            if (_cfg.SnowOn && !SnowHost.Running) { _cfg.SnowOn = false; _cfg.Save(); }
            on.Checked = _cfg.SnowOn;
            on.Enabled = SnowHost.Installed;
            settings.Enabled = SnowHost.Running;
        };
        on.Click += (_, _) => { _cfg.SnowOn = on.Checked; _cfg.Save(); SnowHost.Apply(_cfg); };
        settings.Click += (_, _) => SnowHost.ShowMenu();
        return root;
    }

    ToolStripMenuItem BuildTaskbarMenu()
    {
        var root = new ToolStripMenuItem("Görev çubuğu ve masaüstü") { ForeColor = Theme.Text };
        ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set)
        {
            var item = new ToolStripMenuItem(text) { CheckOnClick = true, ForeColor = Theme.Text };
            root.DropDownOpening += (_, _) => item.Checked = get();
            item.Click += (_, _) => { set(item.Checked); _cfg.Save(); Taskbar.Apply(_cfg); };
            root.DropDownItems.Add(item);
            return item;
        }
        Toggle("Şeffaf görev çubuğu", () => _cfg.TaskbarTransparent, v => _cfg.TaskbarTransparent = v);
        Toggle("Görev çubuğunu otomatik gizle", () => _cfg.TaskbarAutoHide, v => _cfg.TaskbarAutoHide = v);
        Toggle("Masaüstü simgelerini gizle", () => _cfg.HideDesktopIcons, v => _cfg.HideDesktopIcons = v);
        return root;
    }

    /// <summary>Queue a request onto the UI thread (used at start-up and by the pipe thread).</summary>
    public void Post(string msg) => _ui.BeginInvoke(() => Handle(msg));

    // ------------------------------------------------------------------ welcome dashboard
    Dashboard? _dashboard;

    public void ShowDashboard()
    {
        if (_dashboard is { IsDisposed: false })
        {
            if (_dashboard.WindowState == FormWindowState.Minimized) _dashboard.WindowState = FormWindowState.Normal;
            BringForward(_dashboard);
            return;
        }
        _dashboard = new Dashboard(_audio, () => OpenSettings("general"), OpenAudioWindow, () => OpenSettings("clean"));
        _dashboard.FormClosed += (_, _) =>
        {
            _dashboard = null;
            // give the dashboard's memory (bitmaps, fonts, sensor buffers) straight back to Windows
            ReleaseMemorySoon();
        };
        _dashboard.Show();
        BringForward(_dashboard);
    }

    /// <summary>Started with Windows: by default the panel only sits in the system tray (next to the
    /// clock); the welcome dashboard opens once only when "Sistem tepsisinde başlat" is switched off.</summary>
    public void WelcomeIfEnabled()
    {
        if (_cfg.StartMinimized || !_cfg.ShowWelcome) return;
        var t = new System.Windows.Forms.Timer { Interval = 5000 };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); ShowDashboard(); };
        t.Start();
    }

    /// <summary>Puts the look settings (theme, palette, box style, close behaviour) into effect on
    /// every open window. Called at start and whenever the settings change.</summary>
    public void ApplyLook()
    {
        GlassWindow.ThemeMode = _cfg.ThemeMode;
        GlassPalette.Name = _cfg.Palette;
        GlassWindow.BoxStyle = _cfg.BoxStyle;
        Dashboard.CloseMinimizes = _cfg.CloseToMinimize;
        _dashboard?.RefreshTheme(); _flyout?.RefreshTheme(); _settings?.RefreshTheme();
        if (_ready) ApplyTaskbarSoon(300);   // the taskbar glass is tinted with the palette too
    }
    bool _ready;

    ToolStripMenuItem BuildThemeMenu()
    {
        var root = new ToolStripMenuItem("Görünüm") { ForeColor = Theme.Text };
        void Mode(string text, string mode)
        {
            var item = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
            root.DropDownOpening += (_, _) => item.Checked = _cfg.ThemeMode == mode;
            item.Click += (_, _) =>
            {
                _cfg.ThemeMode = mode; _cfg.Save();
                ApplyLook();
            };
            root.DropDownItems.Add(item);
        }
        Mode("Windows temasına göre", "auto");
        Mode("Açık (Buzlu Cam)", "light");
        Mode("Koyu (Buzlu Cam)", "dark");
        root.DropDownItems.Add(new ToolStripSeparator());
        var welcome = new ToolStripMenuItem("Açılışta kontrol panelini göster") { CheckOnClick = true, ForeColor = Theme.Text };
        root.DropDownOpening += (_, _) => welcome.Checked = _cfg.ShowWelcome && !_cfg.StartMinimized;
        welcome.Click += (_, _) => { _cfg.ShowWelcome = true; _cfg.StartMinimized = !welcome.Checked; _cfg.Save(); };   // same switch as Ayarlar → Genel
        root.DropDownItems.Add(welcome);
        return root;
    }

    void PipeLoop()
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte);
                server.WaitForConnection();          // blocks without using CPU
                using var reader = new StreamReader(server);
                if (reader.ReadLine() is { } line) Post(line);
            }
            catch { Thread.Sleep(250); }
        }
    }

    void Handle(string msg)
    {
        Trace.Log("pipe " + msg);
        var parts = msg.Split('|');
        switch (parts[0])
        {
            case "group" when parts.Length >= 2:
                Point? anchor = parts.Length >= 4 && int.TryParse(parts[2], out int x) && int.TryParse(parts[3], out int y) ? new Point(x, y) : null;
                ShowGroup(parts[1], anchor);
                break;
            case "mem":   // diagnostics: where the memory goes (written next to the config)
                {
                    var gi = GC.GetGCMemoryInfo();
                    using var me = System.Diagnostics.Process.GetCurrentProcess();
                    File.WriteAllText(Path.Combine(AppConfig.DataDir, "mem.txt"),
                        $"private {me.PrivateMemorySize64 >> 20} MB, ws {me.WorkingSet64 >> 20} MB, heap {gi.HeapSizeBytes >> 20} MB, committed {gi.TotalCommittedBytes >> 20} MB, " +
                        $"managed {GC.GetTotalMemory(false) >> 20} MB, gen0/1/2 {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, threads {me.Threads.Count}, modules {me.Modules.Count}, handles {me.HandleCount}");
                }
                break;
            case "gc":   // diagnostics: give back what closed windows left behind, now
                ReleaseMemory();
                break;
            case "updated":   // started by the updater
                _tray.ShowBalloonTip(6000, "Güncellendi", $"{AppConfig.AppName} {AppInfo.VersionText} sürümüne güncellendi.", ToolTipIcon.Info);
                break;
            case "quit":   // the installer replaces or removes this copy
                ExitApp();
                break;
            case "dashboard":
                ShowDashboard();
                break;
            case "editor":
                OpenEditor();
                break;
            case "audio":
                OpenAudioWindow();
                break;
            case "snapshot" when parts.Length >= 2:
                Snapshots(parts[1]);
                break;
        }
    }

    /// <summary>Test aid ("--snapshot dir"): paints every window in every palette × light/dark off screen
    /// into PNG files, so the look can be checked without opening anything. Then restores the settings.</summary>
    void Snapshots(string dir)
    {
        string pal = GlassPalette.Name, mode = GlassWindow.ThemeMode;
        var log = new List<string>();
        try
        {
            Directory.CreateDirectory(dir);
            Bitmap? wall = null;
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                if (k?.GetValue("WallPaper") is string wp && File.Exists(wp)) wall = new Bitmap(wp);
            }
            catch { }
            float scale = _ui.DeviceDpi / 96f;   // the real display scale, as the windows will use it
            log.Add($"olcek {scale}");
            void Save(GlassWindow w, string name)
            {
                try { using var b = w.Snapshot(scale); b.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png); log.Add("ok " + name); }
                catch (Exception ex) { log.Add("HATA " + name + ": " + ex.Message); }
            }
            foreach (var p in GlassPalette.Palettes)
                foreach (var m in new[] { "dark", "light" })
                {
                    GlassPalette.Name = p.Id; GlassWindow.ThemeMode = m;
                    using (var d = new Dashboard(_audio, () => { }, () => { })) { d.WarmUp(); Save(d, $"dash_{p.Id}_{m}"); }
                    foreach (var page in new[] { "groups", "audio", "general", "theme", "wallpaper", "snow", "startup", "clean", "perf", "update", "about" })
                        using (var s = new SettingsWindow(_cfg, _audio, page)) Save(s, $"set-{page}_{p.Id}_{m}");
                    if (_cfg.Groups.Count > 0)
                        using (var f = new GroupFlyout())
                        {
                            f.Prepare(_cfg.Groups[0]);
                            using (var probe = f.Snapshot(scale))
                                if (wall != null) f.SetBackdropForSnapshot(BlurCover(wall, probe.Width, probe.Height));
                            Save(f, $"flyout_{p.Id}_{m}");
                        }
                }
            wall?.Dispose();
        }
        catch (Exception ex) { log.Add("HATA " + ex); }
        finally
        {
            GlassPalette.Name = pal; GlassWindow.ThemeMode = mode;
            try { File.WriteAllLines(Path.Combine(dir, "log.txt"), log); } catch { }
            GC.Collect(); Native.TrimWorkingSet();
        }
    }

    static Bitmap BlurCover(Image src, int w, int h)
    {
        float k = Math.Max(w / (float)src.Width, h / (float)src.Height);
        int sw = Math.Max(1, w / 18), sh = Math.Max(1, h / 18);
        using var small = new Bitmap(sw, sh);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            float dw = src.Width * k / 18, dh = src.Height * k / 18;
            g.DrawImage(src, (sw - dw) / 2, (sh - dh) / 2, dw, dh);
        }
        var big = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(small, 0, 0, w, h); }
        return big;
    }

    public void ShowGroup(string id, Point? anchor)
    {
        var g = _cfg.Find(id);
        if (g == null) { OpenEditor(); return; }
        _flyout ??= new GroupFlyout();
        _flyout.ShowGroup(g, anchor);
    }

    void FillGroupsMenu()
    {
        _groupsMenu.DropDownItems.Clear();
        foreach (var g in _cfg.Groups)
        {
            var item = new ToolStripMenuItem(g.Name) { ForeColor = Theme.Text };
            if (g.IconPath is { Length: > 0 } ip && IconCache.Get(ip, 16) is { } bmp) item.Image = bmp;
            string id = g.Id;
            item.Click += (_, _) => ShowGroup(id, null);
            _groupsMenu.DropDownItems.Add(item);
        }
        if (_cfg.Groups.Count == 0) _groupsMenu.DropDownItems.Add(new ToolStripMenuItem("(henüz grup yok)") { Enabled = false });
    }

    void OpenEditor() => OpenSettings("groups");

    // ------------------------------------------------------------------ settings (groups + sound), Buzlu Cam
    SettingsWindow? _settings;

    void OpenSettings(string page)
    {
        if (_settings is { IsDisposed: false })
        {
            _settings.ShowPage(page);
            if (_settings.WindowState == FormWindowState.Minimized) _settings.WindowState = FormWindowState.Normal;
            BringForward(_settings);
            return;
        }
        _settings = new SettingsWindow(_cfg, _audio, page, ApplyLook, () => { _wallpaper.Apply(_cfg); WallpaperStill.Sync(_cfg, _cfg.Save, pictureChanged: VideoBackOnTop); }, _wallpaper);   // works on the live config: changes apply at once
        _settings.FormClosed += (_, _) =>
        {
            _settings = null;
            // the icon cache stays (a few hundred KB): clearing it made every opening fetch 20+ icons again
            ReleaseMemorySoon();
        };
        _settings.Show();
        BringForward(_settings);
    }

    System.Windows.Forms.Timer? _release;
    /// <summary>A window closed: give its memory back a little later, when nothing is being clicked. (Done at once,
    /// with GC.WaitForPendingFinalizers, it held the UI thread right when the next window was being opened.)</summary>
    void ReleaseMemorySoon()
    {
        _release ??= new System.Windows.Forms.Timer { Interval = 2000 };
        _release.Tick -= ReleaseTick; _release.Tick += ReleaseTick;
        _release.Stop(); _release.Start();
    }
    void ReleaseTick(object? s, EventArgs e)
    {
        _release!.Stop();
        if (_dashboard != null || _settings != null) return;   // reopened meanwhile: keep what it uses
        GC.Collect();
        Native.TrimWorkingSet();
    }

    /// <summary>To the front even when another app is in front (Activate alone may only flash the taskbar button).</summary>
    static void BringForward(Form f)
    {
        if (!f.Visible) f.Show();
        f.BringToFront();
        f.Activate();
        Native.SetForegroundWindow(f.Handle);
    }

    /// <summary>
    /// The panel allocates almost no .NET memory, so the garbage collector would practically never run — and with it
    /// nothing frees the native memory behind closed windows (bitmaps, fonts, COM objects waiting for their finalizer).
    /// Called a little after a window closes: one full collection, finalizers, and the working set handed back.
    /// </summary>
    public static void ReleaseMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        Native.TrimWorkingSet();
    }

    void ExitApp()
    {
        _audio.Dispose();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _wallpaper.Dispose();
        Taskbar.Painter?.Dispose();
        _game?.Dispose();
        PowerModes.Shutdown();
        _heat?.Dispose();
        SnowHost.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        Application.Exit();
    }

}
