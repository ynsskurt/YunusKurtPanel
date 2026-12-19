using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace YNSPanel;

/// <summary>One program that starts with Windows, as Task Manager's "Başlangıç uygulamaları" lists it.</summary>
internal sealed record StartupEntry(string Name, string Detail, bool Enabled, bool Machine, string ApprovedKey, string ValueName);

/// <summary>
/// "Başlangıç uygulamaları": the Run keys and Startup folders of this PC, switched on and off exactly the way Task
/// Manager does it (the StartupApproved flags; the entry itself is never deleted, so turning it back on always works).
/// Entries for all users live under HKLM: changing those needs one administrator approval, done by this same exe
/// started with "--startup-approve".
/// </summary>
internal static class StartupApps
{
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        void FromRun(RegistryKey hive, string runPath, string approved, bool machine)
        {
            try
            {
                using var run = hive.OpenSubKey(runPath);
                if (run == null) return;
                foreach (var name in run.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name) || run.GetValue(name) is not string cmd || cmd.Length == 0) continue;
                    list.Add(Make(name, ExeOf(cmd), hive, approved, machine));
                }
            }
            catch { }
        }
        void FromFolder(string folder, RegistryKey hive, bool machine)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var f in Directory.EnumerateFiles(folder))
                {
                    if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(Make(Path.GetFileName(f), f, hive, Approved + "StartupFolder", machine, Path.GetFileNameWithoutExtension(f)));
                }
            }
            catch { }
        }
        FromRun(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", Approved + "Run", false);
        FromRun(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", Approved + "Run", true);
        FromRun(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Approved + "Run32", true);
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, false);
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, true);
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static StartupEntry Make(string valueName, string? file, RegistryKey hive, string approvedKey, bool machine, string? display = null)
    {
        string name = display ?? valueName, detail = machine ? "Tüm kullanıcılar" : "Bu kullanıcı";
        try
        {
            if (file != null && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
            {
                var vi = FileVersionInfo.GetVersionInfo(file);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription) && display == null) name = vi.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(vi.CompanyName)) detail = vi.CompanyName.Trim() + " · " + detail;
            }
        }
        catch { }
        bool enabled = true;
        try
        {
            using var k = hive.OpenSubKey(approvedKey);
            if (k?.GetValue(valueName) is byte[] b && b.Length > 0) enabled = (b[0] & 1) == 0;
        }
        catch { }
        return new StartupEntry(name, detail, enabled, machine, approvedKey, valueName);
    }

    /// <summary>The program file in a Run command line ("C:\x\a.exe" -min, C:\x\a.exe /b, %ProgramFiles%\...).</summary>
    static string? ExeOf(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"')) { int e = cmd.IndexOf('"', 1); return e > 1 ? cmd[1..e] : null; }
        int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return x > 0 ? cmd[..(x + 4)] : cmd.Split(' ')[0];
    }

    /// <summary>Turns an entry on or off. Machine-wide entries ask for administrator approval once (UAC); returns false
    /// if that was refused.</summary>
    public static bool Set(StartupEntry e, bool on)
    {
        if (!e.Machine) return Write(Registry.CurrentUser, e.ApprovedKey, e.ValueName, on);
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            psi.ArgumentList.Add("--startup-approve"); psi.ArgumentList.Add(e.ApprovedKey); psi.ArgumentList.Add(e.ValueName); psi.ArgumentList.Add(on ? "1" : "0");
            using var p = Process.Start(psi);
            p?.WaitForExit(15000);
            return p?.ExitCode == 0;
        }
        catch { return false; }   // UAC refused
    }

    /// <summary>The elevated side of <see cref="Set"/>.</summary>
    public static int ApproveElevated(string[] args)
    {
        int i = Array.IndexOf(args, "--startup-approve");
        if (i < 0 || i + 3 >= args.Length || !args[i + 1].StartsWith(Approved, StringComparison.OrdinalIgnoreCase)) return 2;
        return Write(Registry.LocalMachine, args[i + 1], args[i + 2], args[i + 3] == "1") ? 0 : 1;
    }

    static bool Write(RegistryKey hive, string key, string name, bool on)
    {
        try
        {
            using var k = hive.CreateSubKey(key, true);
            var b = new byte[12];
            b[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.TryWriteBytes(b.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
            k.SetValue(name, b, RegistryValueKind.Binary);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>One kind of leftover the "Temizlik" page can remove.</summary>
internal sealed class CleanItem
{
    public required string Key, Title, Desc;
    public bool Admin;
    public long Size = -1;          // -1 = still measuring, -2 = only an administrator can look inside
    public bool Selected = true;
}

/// <summary>
/// "Temizlik": measures first, removes only what was chosen. User temp files and the recycle bin need no rights;
/// Windows' own temp folder and the leftovers of Windows Update are cleaned by this same exe started elevated with
/// "--clean" (one UAC approval). Files in use and anything newer than a day are left alone.
/// </summary>
internal static class DiskCleanup
{
    static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static string? Folder(string key) => key switch
    {
        "temp" => Path.GetTempPath(),
        "wintemp" => Path.Combine(WinDir, "Temp"),
        "wu" => Path.Combine(WinDir, "SoftwareDistribution", "Download"),
        _ => null,
    };

    public static List<CleanItem> Items() => new()
    {
        new() { Key = "temp", Title = "Geçici dosyalar", Desc = "Programların bıraktığı, bir günden eski geçici dosyalar" },
        new() { Key = "bin", Title = "Geri dönüşüm kutusu", Desc = "Silinmiş dosyalar kalıcı olarak kaldırılır" },
        new() { Key = "wintemp", Title = "Windows geçici dosyaları", Desc = "Windows klasöründeki geçici dosyalar", Admin = true },
        new() { Key = "wu", Title = "Windows Update artıkları", Desc = "Kurulmuş güncellemelerin indirme dosyaları", Admin = true },
    };

    public static void Measure(CleanItem item)
    {
        if (item.Key == "bin")
        {
            var q = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            item.Size = SHQueryRecycleBin(null, ref q) == 0 ? q.i64Size : 0;
            return;
        }
        if (item.Admin && Folder(item.Key) is string dir && Directory.Exists(dir))
        {
            try { using var e = Directory.EnumerateFileSystemEntries(dir).GetEnumerator(); e.MoveNext(); }
            catch (UnauthorizedAccessException) { item.Size = -2; item.Selected = false; return; }
        }
        long total = 0;
        var cutoff = DateTime.Now.AddDays(-1);
        foreach (var f in Files(item.Key)) try { if (f.LastWriteTime < cutoff) total += f.Length; } catch { }
        item.Size = total;
    }

    static IEnumerable<FileInfo> Files(string key)
    {
        string? dir = Folder(key);
        if (dir == null || !Directory.Exists(dir)) return Array.Empty<FileInfo>();
        try { return new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }); }
        catch { return Array.Empty<FileInfo>(); }
    }

    /// <summary>Removes the chosen kinds; the admin ones in one elevated run. Returns bytes freed (approximate).</summary>
    public static long Clean(IEnumerable<CleanItem> chosen)
    {
        long freed = 0;
        var admin = new List<string>();
        foreach (var it in chosen)
        {
            if (it.Admin) { admin.Add(it.Key); continue; }
            freed += it.Key == "bin" ? EmptyBin() : Delete(it.Key);
        }
        if (admin.Count > 0)
        {
            try
            {
                var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                psi.ArgumentList.Add("--clean"); psi.ArgumentList.Add(string.Join(",", admin));
                using var p = Process.Start(psi);
                p?.WaitForExit(120_000);
            }
            catch { }
        }
        return freed;
    }

    /// <summary>The elevated side of <see cref="Clean"/>.</summary>
    public static int CleanElevated(string[] args)
    {
        int i = Array.IndexOf(args, "--clean");
        if (i < 0 || i + 1 >= args.Length) return 2;
        foreach (var key in args[i + 1].Split(','))
            if (key is "wintemp" or "wu") Delete(key);
        return 0;
    }

    static long Delete(string key)
    {
        long freed = 0;
        var cutoff = DateTime.Now.AddDays(-1);
        foreach (var f in Files(key).ToList())
            try { if (f.LastWriteTime < cutoff) { long n = f.Length; f.Delete(); freed += n; } } catch { }
        // empty folders left behind (deepest first), never the root itself
        string? root = Folder(key);
        if (root != null)
            try
            {
                foreach (var d in Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).OrderByDescending(d => d.Length))
                    try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            }
            catch { }
        return freed;
    }

    static long EmptyBin()
    {
        var q = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        long size = SHQueryRecycleBin(null, ref q) == 0 ? q.i64Size : 0;
        return SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4) == 0 ? size : 0;   // no confirmation, no progress, no sound
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)] struct SHQUERYRBINFO { public int cbSize; public long i64Size, i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, int flags);
}
