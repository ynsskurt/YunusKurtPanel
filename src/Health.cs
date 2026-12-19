using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace YNSPanel;

/// <summary>One line of "Bilgisayar sağlığı": 0 = fine, 1 = worth a look, 2 = needs attention.</summary>
internal sealed record HealthItem(string Key, string Glyph, string Title, string Text, int Level, string? Open);

/// <summary>
/// "Bilgisayar sağlığı" on the Kontrol paneli, after Microsoft PC Manager's health check: updates, disk space
/// and health, and temperatures — all read from Windows (Security Center,
/// WMI, the registry), so it works on any PC. The slow checks run in the background at most every 10 minutes.
/// </summary>
internal static class Health
{
    static readonly object Gate = new();
    static List<HealthItem> _slow = new();
    static DateTime _ran = DateTime.MinValue;
    static bool _running;
    public static event Action? Changed;

    /// <summary>The items, slow ones from the last background check plus the live temperatures.</summary>
    public static List<HealthItem> Items(float cpuTemp, float gpuTemp)
    {
        if (!_running && DateTime.UtcNow - _ran > TimeSpan.FromMinutes(10)) Start();
        var list = new List<HealthItem>();
        lock (Gate) list.AddRange(_slow);

        // temperatures (live)
        float hot = Math.Max(cpuTemp, gpuTemp);
        string temps = string.Join(" · ", new[] { cpuTemp > 0 ? $"İşlemci {cpuTemp:0}°" : null, gpuTemp > 0 ? $"Ekran kartı {gpuTemp:0}°" : null }.Where(t => t != null));
        list.Insert(Math.Min(3, list.Count), new HealthItem("h:temp", "", "Sıcaklık", temps.Length > 0 ? temps : "Okunamıyor",
            hot >= 95 ? 2 : hot >= 85 ? 1 : 0, null));

        return list;
    }

    static void Start()
    {
        _running = true;
        var t = new Thread(() =>
        {
            var items = new List<HealthItem>();
            try { items.Add(Updates()); } catch { }
            try { items.Add(DiskSpace()); } catch { }
            try { items.Add(DiskHealth()); } catch { }
            lock (Gate) _slow = items;
            _ran = DateTime.UtcNow;
            _running = false;
            Changed?.Invoke();
        }) { IsBackground = true, Name = "Health", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    // ------------------------------------------------------------------ Windows Update
    static HealthItem Updates()
    {
        bool reboot = KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")
                   || KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        return new HealthItem("h:upd", "", "Güncelleme", reboot ? "Güncellemeleri bitirmek için yeniden başlatın" : "Bekleyen yeniden başlatma yok",
            reboot ? 1 : 0, "ms-settings:windowsupdate");
    }

    static bool KeyExists(string path) { using var k = Registry.LocalMachine.OpenSubKey(path); return k != null; }

    // ------------------------------------------------------------------ disks
    static HealthItem DiskSpace()
    {
        var sys = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        double free = sys.AvailableFreeSpace / (double)sys.TotalSize;
        double gb = sys.AvailableFreeSpace / 1073741824.0;
        int level = free < 0.05 || gb < 5 ? 2 : free < 0.10 || gb < 15 ? 1 : 0;
        return new HealthItem("h:space", "", "Disk alanı", $"{sys.Name.TrimEnd('\\')} sürücüsünde {gb:0} GB boş", level, "ms-settings:storagesense");
    }

    static HealthItem DiskHealth()
    {
        int worst = 0, count = 0; string? bad = null;
        foreach (var d in Wmi(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk"))
        {
            count++;
            int h = Convert.ToInt32(Prop(d, "HealthStatus") ?? 0);           // 0 healthy, 1 warning, 2 unhealthy
            if (h > worst) { worst = Math.Min(h, 2); bad = Prop(d, "FriendlyName") as string; }
        }
        string text = count == 0 ? "Okunamıyor" : worst == 0 ? $"{count} disk sağlıklı" : $"{bad}: {(worst == 2 ? "arızalı" : "uyarı veriyor")}";
        return new HealthItem("h:disk", "", "Disk sağlığı", text, worst, "ms-settings:disksandvolumes");
    }

    static IEnumerable<dynamic> Wmi(string ns, string query)
    {
        var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (type == null) yield break;
        dynamic locator = Activator.CreateInstance(type)!;
        dynamic service = locator.ConnectServer(".", ns);
        dynamic set = service.ExecQuery(query);
        foreach (dynamic o in set) yield return o;
    }

    /// <summary>SWbemObject properties are read through Properties_ (late-bound member access finds nothing).</summary>
    static object? Prop(dynamic o, string name)
    {
        try { return o.Properties_.Item(name).Value; } catch { return null; }
    }

    public static void Open(HealthItem item)
    {
        if (item.Open == null) return;
        try { Process.Start(new ProcessStartInfo(item.Open) { UseShellExecute = true })?.Dispose(); } catch { }
    }
}
