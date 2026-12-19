using System.Diagnostics;
using Microsoft.Win32;

namespace YNSPanel;

/// <summary>
/// The exe installs itself: started from anywhere but its install folder it shows what it found on this PC and puts
/// itself in %LOCALAPPDATA%\Programs\YunusKurtPanel (no administrator rights), with a Start menu entry and an entry in
/// Windows' "Yüklü uygulamalar" list. Only the CPU temperature needs an administrator once: the PawnIO driver it
/// carries is installed silently and the reader's scheduled task is created — and only on a CPU it can read.
/// Removing ("--uninstall") puts back everything the panel changed and leaves nothing behind.
/// </summary>
internal static class Installer
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "YunusKurtPanel");
    public static readonly string Exe = Path.Combine(Dir, "YunusKurtPanel.exe");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\YunusKurtPanel";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string SensorTask = @"YunusKurtPanel\Sensors";
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppConfig.AppName + ".lnk");

    /// <summary>This process is the installed copy.</summary>
    public static bool IsInstalledCopy => string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);
    public static bool AlreadyInstalled => File.Exists(Exe);

    // ------------------------------------------------------------------ what this PC has
    public sealed record Found(string Cpu, string? CpuKind, bool PawnInstalled, bool TaskExists, string Gpu, bool GpuTemp, int Outputs, List<string> Monitors);

    public static Found Detect()
    {
        string cpu = "İşlemci";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpu = (k?.GetValue("ProcessorNameString") as string ?? cpu).Trim();
        }
        catch { }
        string gpu = "Ekran kartı bulunamadı"; bool gpuTemp = false;
        using (var g = GpuSensor.TryCreate())
            if (g != null) { gpu = g.Name; g.Read(); gpuTemp = g.HasTemp; }
        int outputs = 0;
        try { outputs = CoreAudio.RenderDevices().Count; } catch { }
        var names = SystemInfo.MonitorNames();
        var monitors = Screen.AllScreens.Select(s => SystemInfo.MonitorName(s, names)).ToList();
        return new Found(cpu, CpuSensor.Kind(), CpuSensor.PawnInstalled, TaskExists(), gpu, gpuTemp, outputs, monitors);
    }

    static bool TaskExists() => Run("schtasks.exe", $"/Query /TN \"{SensorTask}\"", 5000) == 0;

    // ------------------------------------------------------------------ install
    public static void Install(bool startWithWindows, bool sensors, Action<string> progress)
    {
        progress("Çalışan panel kapatılıyor…");
        StopRunningPanel();

        progress("Dosya kopyalanıyor…");
        Directory.CreateDirectory(Dir);
        if (!IsInstalledCopy) CopyWithRetry(Environment.ProcessPath!, Exe);

        progress("Başlat menüsü ve uygulama listesi…");
        CreateShortcut(StartMenuLink, Exe, "");
        using (var u = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            u.SetValue("DisplayName", AppConfig.AppName);
            u.SetValue("DisplayIcon", Exe);
            u.SetValue("DisplayVersion", AppInfo.VersionText);
            u.SetValue("URLInfoAbout", AppInfo.RepoUrl);
            u.SetValue("URLUpdateInfo", AppInfo.ReleasesUrl);
            u.SetValue("HelpLink", AppInfo.IssuesUrl);
            u.SetValue("Publisher", "Yunus Kurt");
            u.SetValue("InstallLocation", Dir);
            u.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
            u.SetValue("NoModify", 1, RegistryValueKind.DWord);
            u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            u.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
        }

        // the panel's own setting decides from now on; this only sets the first value
        var cfg = AppConfig.Load();
        cfg.StartWithWindows = startWithWindows;
        cfg.Save();
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (startWithWindows) run.SetValue("YunusKurtPanel", $"\"{Exe}\" --tray");
            else run.DeleteValue("YunusKurtPanel", false);
        }

        if (sensors)
        {
            progress("İşlemci sıcaklığı için yönetici izni isteniyor…");
            if (RunElevated(Exe, "--install-sensors") == 0)
                using (var u = Registry.CurrentUser.CreateSubKey(UninstallKey)) u.SetValue("SensorsInstalled", 1, RegistryValueKind.DWord);
        }

        progress("Panel başlatılıyor…");
        Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, WorkingDirectory = Dir })?.Dispose();
    }

    /// <summary>Elevated: installs the carried PawnIO driver silently (unless it is there) and the reader's task.</summary>
    public static int InstallSensorsElevated()
    {
        try
        {
            if (!CpuSensor.PawnInstalled && Components.ToTemp("PawnIO_setup.exe") is string setup)
            {
                try { Run(setup, "-install -silent", 180_000); }
                finally { try { File.Delete(setup); } catch { } }
                using var k = Registry.LocalMachine.CreateSubKey(@"Software\YunusKurtPanel");
                k.SetValue("PawnIOByPanel", 1, RegistryValueKind.DWord);   // removed with the panel, unless it was there before
            }
            if (!CpuSensor.PawnInstalled) return 1;
            return Run("schtasks.exe", $"/Create /TN \"{SensorTask}\" /TR \"\\\"{Exe}\\\" --sensors\" /SC ONLOGON /RL HIGHEST /F", 15000) == 0 ? 0 : 2;
        }
        catch { return 3; }
    }

    // ------------------------------------------------------------------ update
    /// <summary>
    /// "--apply-update": this (newly downloaded) exe replaces the installed one — the panel is closed, the file copied,
    /// the version in "Yüklü uygulamalar" updated and the panel started again. Settings, shortcuts and the sensor task
    /// stay as they are (same path).
    /// </summary>
    public static int ApplyUpdate()
    {
        try
        {
            StopRunningPanel();
            Directory.CreateDirectory(Dir);
            CopyWithRetry(Environment.ProcessPath!, Exe);
            try
            {
                using var u = Registry.CurrentUser.CreateSubKey(UninstallKey);
                u.SetValue("DisplayVersion", AppInfo.VersionText);
                u.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
            }
            catch { }
            Process.Start(new ProcessStartInfo(Exe, "--updated") { UseShellExecute = true, WorkingDirectory = Dir })?.Dispose();
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Güncelleme kurulamadı: " + ex.Message, AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    /// <summary>Downloaded update files left in the temp folder (the updater cannot delete itself).</summary>
    public static void RemoveDownloadedUpdates()
    {
        try
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), "YunusKurtPanel-*.exe"))
                try { File.Delete(f); } catch { }
        }
        catch { }
    }

    // ------------------------------------------------------------------ uninstall
    public static int Uninstall()
    {
        if (MessageBox.Show($"{AppConfig.AppName} bu bilgisayardan kaldırılsın mı?\n\nPanelin değiştirdiği her şey (görev çubuğu, masaüstü simgeleri) eski haline döner; ayarları ve kısayolları silinir.",
                AppConfig.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;

        StopRunningPanel();

        // what the panel changed in Windows
        try { Taskbar.AutoHide = false; } catch { }
        try { Taskbar.DesktopIconsVisible = true; } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Snowhush", false); } catch { }
        try { using var run = Registry.CurrentUser.OpenSubKey(RunKey, true); run?.DeleteValue("YunusKurtPanel", false); } catch { }
        try
        {
            using var ap = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true);
            ap?.DeleteValue("YunusKurtPanel", false);
        }
        catch { }

        // the elevated part: the reader's task, its data folder and (if we brought it) PawnIO
        bool elevated = false;
        try
        {
            using var u = Registry.CurrentUser.OpenSubKey(UninstallKey);
            elevated = u?.GetValue("SensorsInstalled") is int i && i == 1 || TaskExists();
        }
        catch { }
        if (elevated) RunElevated(Environment.ProcessPath!, "--uninstall-sensors");

        try { File.Delete(StartMenuLink); } catch { }
        try { if (Directory.Exists(AppConfig.PinsDir)) Directory.Delete(AppConfig.PinsDir, true); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        try { if (Directory.Exists(AppConfig.DataDir)) Directory.Delete(AppConfig.DataDir, true); } catch { }

        // the exe itself, its parts and their folders: once this process has ended
        string local = Path.GetDirectoryName(Components.Root)!;
        MessageBox.Show($"{AppConfig.AppName} kaldırıldı.", AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        string cmd = $"/c timeout /t 3 /nobreak >nul & rmdir /s /q \"{Dir}\" & rmdir /s /q \"{local}\"";
        Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })?.Dispose();
        return 0;
    }

    /// <summary>Elevated: removes the reader's task and data, and PawnIO if the panel installed it.</summary>
    public static int UninstallSensorsElevated()
    {
        Run("schtasks.exe", $"/Delete /TN \"{SensorTask}\" /F", 15000);
        Run("schtasks.exe", "/Delete /TN \"YunusKurtPanel\" /F", 5000);   // the empty folder
        try { Directory.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "YunusKurtPanel"), true); } catch { }
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"Software\YunusKurtPanel");
            bool ours = k?.GetValue("PawnIOByPanel") is int v && v == 1;
            k?.Dispose();
            Registry.LocalMachine.DeleteSubKeyTree(@"Software\YunusKurtPanel", false);
            string un = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "uninstall.exe");
            if (ours && File.Exists(un)) Run(un, "-uninstall -silent", 120_000);
        }
        catch { }
        return 0;
    }

    // ------------------------------------------------------------------ helpers
    static void StopRunningPanel()
    {
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("YunusKurtPanel"))
        {
            using (p)
            {
                if (p.Id == me) continue;
                try { p.CloseMainWindow(); } catch { }
            }
        }
        Program.Send("quit");
        for (int i = 0; i < 60; i++)
        {
            var others = Process.GetProcessesByName("YunusKurtPanel").Where(p => p.Id != me).ToList();
            bool any = others.Count > 0;
            foreach (var p in others)
            {
                // the elevated temperature reader quits by itself ~15 s after the panel; the rest we may end
                if (i == 20) try { p.Kill(); } catch { }
                p.Dispose();
            }
            if (!any) return;
            Thread.Sleep(500);
        }
    }

    static void CopyWithRetry(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try { File.Copy(from, to, true); return; }
            catch when (i < 120) { Thread.Sleep(500); }   // the old exe may still be closing (the sensor reader holds it ~15 s)
        }
    }

    static int Run(string exe, string args, int waitMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false });
            if (p == null) return -1;
            return p.WaitForExit(waitMs) ? p.ExitCode : -2;
        }
        catch { return -1; }
    }

    static int RunElevated(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p == null) return -1;
            p.WaitForExit(240_000);
            return p.ExitCode;
        }
        catch { return -1; }   // UAC refused
    }

    static void CreateShortcut(string link, string target, string args)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic sc = shell.CreateShortcut(link);
            sc.TargetPath = target;
            sc.Arguments = args;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.IconLocation = target + ",0";
            sc.Description = AppConfig.AppName;
            sc.Save();
        }
        catch { }
    }
}
