using System.Text.Json;
using Microsoft.Win32;

namespace YNSPanel;

internal sealed class GroupConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Yeni grup";
    /// <summary>.ico / .exe / .dll used for the taskbar pin and the flyout header.</summary>
    public string? IconPath { get; set; }
    /// <summary>Optional folder whose contents are shown live (new shortcuts appear automatically).</summary>
    public string? FolderPath { get; set; }
    /// <summary>Extra items added by hand (files, programs, folders).</summary>
    public List<string> Items { get; set; } = new();
    public int Columns { get; set; } = 4;
}

internal sealed class AppConfig
{
    public List<GroupConfig> Groups { get; set; } = new();
    public bool StartWithWindows { get; set; } = true;
    /// <summary>"auto" (follow Windows), "light" or "dark".</summary>
    public string ThemeMode { get; set; } = "auto";
    /// <summary>Show the welcome dashboard once after signing in to Windows.</summary>
    public bool ShowWelcome { get; set; } = true;
    /// <summary>"Sistem tepsisinde başlat": at sign-in no window opens, the panel only sits next to the clock.</summary>
    public bool StartMinimized { get; set; } = true;
    /// <summary>Off (default): the dashboard's close button closes the window and the panel keeps running
    /// in the tray. On: it only minimises the window to the taskbar.</summary>
    public bool CloseToMinimize { get; set; }
    /// <summary>Colour palette: "gece" (night blue), "mor", "grafit", "komur", "espresso".</summary>
    public string Palette { get; set; } = "gece";
    /// <summary>Look of the inner group box in folder panels: "standart", "gomuk", "kart", "bosluk", "buzlu".</summary>
    public string BoxStyle { get; set; } = "standart";
    public bool TaskbarTransparent { get; set; } = true;
    /// <summary>Off by default (user's choice 2026-12-05): the taskbar always stays visible — clear over
    /// the desktop, frosted glass when a window is behind it.</summary>
    public bool TaskbarAutoHide { get; set; }
    public bool HideDesktopIcons { get; set; } = true;

    // Hareketli duvar kağıdı: a looping muted video per monitor (key: Screen.DeviceName)
    public bool WallpaperOn { get; set; }
    public Dictionary<string, string> WallpaperVideos { get; set; } = new();
    /// <summary>Per monitor: which part of a wider video is shown (0 = left edge, 0.5 = centre, 1 = right edge).</summary>
    public Dictionary<string, float> WallpaperPanX { get; set; } = new();
    /// <summary>Pause a monitor's video while a full-screen or maximised window covers it.</summary>
    public bool WallpaperPauseCovered { get; set; } = true;
    /// <summary>Per monitor: the person's own still wallpaper, put back when the moving one is turned off
    /// (while it is on, the still wallpaper is a matching frame of the video — see WallpaperStill).</summary>
    public Dictionary<string, string> WallpaperStillOriginal { get; set; } = new();

    /// <summary>Kar yağdır: Snowhush runs while the panel does.</summary>
    public bool SnowOn { get; set; }

    /// <summary>Oyun modu by itself when a full-screen game starts (the fastest power plan; not on battery).</summary>
    public bool GamePower { get; set; } = true;
    /// <summary>Turbo: in Oyun modu the processor's boost at its most eager.</summary>
    public bool GameTurbo { get; set; } = true;
    /// <summary>Sessiz mod on the desktop (user's wish 2026-12-19): turbo off, passive cooling → slower fans.</summary>
    public bool QuietOnDesktop { get; set; } = true;
    /// <summary>The plan to put back after Oyun modu; set only while it is on (survives a crash).</summary>
    public string? GamePowerRestore { get; set; }
    /// <summary>Power values a mode changed, as "scheme|setting|ac/dc|old value", put back when it ends.</summary>
    public List<string> PowerUndo { get; set; } = new();
    /// <summary>Look for a new version on GitHub once a day (one small request).</summary>
    public bool AutoUpdateCheck { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>A Windows notification when the CPU or graphics card runs too hot.</summary>
    public bool HeatAlerts { get; set; } = true;

    // YK-Audio: main speaker plays, its sound is copied to the target speakers
    public bool AudioDual { get; set; }
    public string? AudioPrimaryId { get; set; }
    public List<string> AudioTargetIds { get; set; } = new();
    public List<float> AudioGains { get; set; } = new();

    // ---------- locations ----------
    public const string AppName = "Yunus Kurt Yönetim Paneli";
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YunusKurtPanel");
    /// <summary>Group shortcuts live in the Start menu: search the group name, right-click, "Görev çubuğuna sabitle".</summary>
    public static readonly string PinsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
    static readonly string FilePath = Path.Combine(DataDir, "config.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json) ?? CreateDefault();
        }
        catch { /* broken file: fall back to defaults, the old file is kept as .bak on next save */ }
        var cfg = CreateDefault();
        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        ApplyStartup();
        SyncPins();
    }

    /// <summary>First run: turn the existing Desktop\Oyunlar folder into the first group.</summary>
    static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        string desktopGames = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Oyunlar");
        if (Directory.Exists(desktopGames))
            cfg.Groups.Add(new GroupConfig { Id = "oyunlar", Name = "Oyunlar", FolderPath = desktopGames, Columns = 6 });
        return cfg;
    }

    public GroupConfig? Find(string id) => Groups.FirstOrDefault(g => g.Id == id);

    // ---------- start with Windows ----------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    void ApplyStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (key == null) return;
        key.DeleteValue("YNSPanel", false);   // value written by the first test build
        if (StartWithWindows) key.SetValue("YunusKurtPanel", $"\"{Environment.ProcessPath}\" --tray");
        else key.DeleteValue("YunusKurtPanel", false);
    }

    // ---------- one pinnable shortcut per group ----------
    public static string PinPath(GroupConfig g) => Path.Combine(PinsDir, Sanitize(g.Name) + ".lnk");

    void SyncPins()
    {
        Directory.CreateDirectory(PinsDir);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // the app itself, so it can be found in Start (opens the group editor)
        string main = Path.Combine(PinsDir, AppName + ".lnk");
        keep.Add(main);
        Native.CreateShortcut(main, Environment.ProcessPath!, "", Environment.ProcessPath!, AppName, Program.AppId);

        foreach (var g in Groups)
        {
            string lnk = PinPath(g);
            keep.Add(lnk);
            string icon = g.IconPath is { Length: > 0 } p && File.Exists(p) ? p : Environment.ProcessPath!;
            Native.CreateShortcut(lnk, Environment.ProcessPath!, $"--group {g.Id}", icon, $"Yunus Kurt Yönetim Paneli - {g.Name}", $"YunusKurt.Panel.Group.{g.Id}");
        }
        foreach (var f in Directory.GetFiles(PinsDir, "*.lnk"))
            if (!keep.Contains(f)) File.Delete(f);
    }

    static string Sanitize(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "Grup" : s.Trim();
    }

    /// <summary>Everything a group shows, folder contents first, then hand-picked items.</summary>
    public static List<string> ResolveItems(GroupConfig g)
    {
        var list = new List<string>();
        if (g.FolderPath is { Length: > 0 } dir && Directory.Exists(dir))
        {
            var entries = new DirectoryInfo(dir).EnumerateFileSystemInfos()
                .Where(e => (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase);
            list.AddRange(entries.Select(e => e.FullName));
        }
        list.AddRange(g.Items.Where(p => File.Exists(p) || Directory.Exists(p)));
        return list;
    }
}
