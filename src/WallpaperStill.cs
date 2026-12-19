using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// Keeps each monitor's ordinary (still) Windows wallpaper in step with its moving one: a frame of the video,
/// cropped exactly like the video is (same fill and "Kadraj" pan). The still picture sits hidden behind the
/// video, but other programs read it — Snowhush lays its snow on the picture's ground, ridges and slopes, so
/// without this its snow stayed where the old picture was after sliding the framing (user report 2026-12-06).
/// The person's own wallpaper is saved first and put back when the moving wallpaper is turned off.
/// </summary>
internal static class WallpaperStill
{
    internal static readonly string Dir = Path.Combine(AppConfig.DataDir, "still");

    const string OverrideKey = @"Software\Snowhush\Override";

    /// <summary>
    /// Tells Snowhush (our own build) which picture each monitor shows: a frame of the video cropped exactly like the
    /// video ("Kadraj" included), under HKCU\Software\Snowhush\Override as "left,top,right,bottom" = path. Snowhush
    /// watches that key and lays its snow on the new picture at once — no restart, the snow already lying stays.
    /// Windows' own wallpaper is not touched (changing it made Explorer drop the video windows). Off the UI thread.
    /// Also gives back the person's wallpaper where an earlier version had put a video frame.
    /// </summary>
    public static void Sync(AppConfig cfg, Action save, bool snowAnyway = false, Action? pictureChanged = null)
    {
        var screens = Screen.AllScreens.Select(s => (s.DeviceName, s.Bounds)).ToList();
        var videos = cfg.WallpaperOn ? new Dictionary<string, string>(cfg.WallpaperVideos) : new();
        var pans = new Dictionary<string, float>(cfg.WallpaperPanX);
        var originals = new Dictionary<string, string>(cfg.WallpaperStillOriginal);
        var t = new Thread(() =>
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(OverrideKey);
                var wanted = new HashSet<string>();
                foreach (var (device, b) in screens)
                {
                    string name = $"{b.Left},{b.Top},{b.Right},{b.Bottom}";
                    if (!videos.TryGetValue(device, out var video) || string.IsNullOrEmpty(video) || !File.Exists(video)) continue;
                    string? still = Still(video, device, b.Size, pans.TryGetValue(device, out var p) ? p : 0.5f);
                    if (still == null) continue;
                    wanted.Add(name);
                    if (!string.Equals(key.GetValue(name) as string, still, StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(name, still);
                        Log($"{device}: {still}");
                    }
                }
                foreach (var name in key.GetValueNames())
                    if (!wanted.Contains(name)) key.DeleteValue(name, false);   // no video there (any more): Snowhush reads Windows' wallpaper

                RestoreOldStills(screens.Select(x => x.Bounds).ToList(), screens.ToDictionary(x => x.Bounds, x => x.DeviceName), originals, pictureChanged);
            }
            catch (Exception ex) { Log("hata: " + ex); }
        });
        t.IsBackground = true; t.Name = "Wallpaper still";
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>An earlier version set a video frame as Windows' wallpaper: put the person's own picture back.</summary>
    static void RestoreOldStills(List<Rectangle> screens, Dictionary<Rectangle, string> devices, Dictionary<string, string> originals, Action? pictureChanged)
    {
        if (originals.Count == 0) return;
        var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
        bool restored = false;
        foreach (var bounds in screens)
        {
            string? id = MonitorId(dw, bounds);
            if (id == null) continue;
            dw.GetWallpaper(id, out var current);
            bool ours = current?.StartsWith(Dir, StringComparison.OrdinalIgnoreCase) == true;
            if (ours && originals.TryGetValue(devices[bounds], out var own) && File.Exists(own))
            {
                dw.SetWallpaper(id, own);
                restored = true;
            }
        }
        Marshal.ReleaseComObject(dw);
        if (restored)
        {
            Thread.Sleep(1500);          // Explorer rebuilds its wallpaper layer: put the videos back on top
            pictureChanged?.Invoke();
        }
    }

    /// <summary>The cropped frame for one monitor and framing; made once and kept.</summary>
    static string? Still(string video, string device, Size monitor, float pan)
    {
        string poster = Poster(video) ?? "";
        if (!File.Exists(poster)) return null;
        string key = $"{Path.GetFileNameWithoutExtension(poster)}_{Clean(device)}_{monitor.Width}x{monitor.Height}_{(int)Math.Round(pan * 1000)}";
        string file = Path.Combine(Dir, key + ".jpg");
        if (File.Exists(file)) return file;

        using var src = new Bitmap(poster);
        double cx = src.Width, cy = src.Height, w = monitor.Width, h = monitor.Height;
        double scale = Math.Max(w / cx, h / cy);                          // same arithmetic as the video (VideoWallpaper.FillMonitor)
        double fw = Math.Min(1, w / scale / cx), fh = Math.Min(1, h / scale / cy);
        double left = (1 - fw) * pan, top = (1 - fh) / 2;
        var crop = new RectangleF((float)(left * cx), (float)(top * cy), (float)(fw * cx), (float)(fh * cy));

        using var dst = new Bitmap(monitor.Width, monitor.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, monitor.Width, monitor.Height), crop, GraphicsUnit.Pixel);
        }
        // old framings of this monitor are no longer needed
        foreach (var old in Directory.GetFiles(Dir, $"*_{Clean(device)}_*.jpg")) { try { File.Delete(old); } catch { } }
        var jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        dst.Save(file, jpeg, ps);
        return file;
    }

    /// <summary>The video's first frame at full size, taken once with ffmpeg.</summary>
    internal static string? Poster(string video)
    {
        Directory.CreateDirectory(Dir);
        string file = PosterPath(video);
        if (File.Exists(file)) return file;
        string? ffmpeg = FindFfmpeg();
        if (ffmpeg == null) return null;
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-v", "error", "-y", "-ss", "0", "-i", video, "-frames:v", "1", file }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return null;
        p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        return File.Exists(file) ? file : null;
    }

    /// <summary>The still frame's file name: stable for the same video (string.GetHashCode changes every run).</summary>
    static string PosterPath(string video)
    {
        var fi = new FileInfo(video);
        byte[] id = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"));
        return Path.Combine(Dir, "poster_" + Convert.ToHexString(id, 0, 6).ToLowerInvariant() + ".png");
    }

    /// <summary>The still frame if it was made already (never runs ffmpeg).</summary>
    internal static string? PosterIfMade(string video)
    {
        try { string f = PosterPath(video); return File.Exists(f) ? f : null; } catch { return null; }
    }

    internal static string? FindFfmpeg()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try { string f = Path.Combine(dir.Trim(), "ffmpeg.exe"); if (File.Exists(f)) return f; } catch { }
        }
        // winget installs it here without always reaching this process's PATH
        string wg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        try { return Directory.EnumerateFiles(wg, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault(); } catch { return null; }
    }

    static void Log(string s) { try { Directory.CreateDirectory(Dir); File.AppendAllText(Path.Combine(Dir, "still.log"), $"{DateTime.Now:HH:mm:ss} {s}{Environment.NewLine}"); } catch { } }

    internal static string Clean(string device) => new(device.Where(char.IsLetterOrDigit).ToArray());

    static string? MonitorId(IDesktopWallpaper dw, Rectangle bounds)
    {
        dw.GetMonitorDevicePathCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            dw.GetMonitorDevicePathAt(i, out var id);
            if (string.IsNullOrEmpty(id)) continue;
            try
            {
                dw.GetMonitorRECT(id, out var r);
                if (r.L == bounds.Left && r.T == bounds.Top && r.R == bounds.Right && r.B == bounds.Bottom) return id;
            }
            catch { }
        }
        return null;
    }

    // ------------------------------------------------------------------ IDesktopWallpaper
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")] class DesktopWallpaperClass { }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string? wallpaper);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string? monitorId);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out RECT rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int position);
        void GetPosition(out int position);
    }
}
