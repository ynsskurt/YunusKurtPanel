using System.Diagnostics;

namespace YNSPanel;

/// <summary>
/// A light copy of a wallpaper video made for one monitor: already cropped to its framing ("Kadraj") and scaled to its
/// exact size, encoded with a single reference frame and no B-frames. The graphics card's decoder sizes its buffers from
/// the video's resolution and H.264 level — a 3414×1920 level 5.1 clip shown on a 1080×1920 monitor made it hold ~16
/// full frames; the fitted copy needs two small ones. Made once in the background with ffmpeg (when the PC has it, at
/// idle priority) and kept next to the stills; without ffmpeg the original simply plays as before.
/// </summary>
internal static class WallpaperFit
{
    static readonly object Gate = new();
    static readonly HashSet<string> Busy = new(StringComparer.OrdinalIgnoreCase);

    static string Dir => WallpaperStill.Dir;

    /// <summary>The video's size, read from the still frame the panel already keeps of it (no decoding here).</summary>
    public static Size? VideoSize(string video)
    {
        try
        {
            string? poster = WallpaperStill.PosterIfMade(video);
            if (poster == null) return null;
            using var fs = File.OpenRead(poster);
            using var img = Image.FromStream(fs, false, false);   // header only
            return img.Size;
        }
        catch { return null; }
    }

    /// <summary>The video is wider (or taller) than the monitor, so the Kadraj slider has something to move.</summary>
    public static bool? Pannable(string video, Size monitor)
    {
        if (VideoSize(video) is not Size v || v.Width == 0 || v.Height == 0) return null;
        double scale = Math.Max(monitor.Width / (double)v.Width, monitor.Height / (double)v.Height);
        return monitor.Width / scale / v.Width < 0.999;
    }

    static string? FileFor(string video, string device, Size monitor, float pan)
    {
        string? poster = WallpaperStill.PosterIfMade(video);
        if (poster == null) return null;
        string id = Path.GetFileNameWithoutExtension(poster).Replace("poster_", "");
        return Path.Combine(Dir, $"fit_{id}_{WallpaperStill.Clean(device)}_{monitor.Width}x{monitor.Height}_{(int)Math.Round(pan * 1000)}.mp4");
    }

    /// <summary>The fitted copy, if it has been made.</summary>
    public static string? Ready(string video, string device, Size monitor, float pan) => FileFor(video, device, monitor, pan) is string f && File.Exists(f) ? f : null;

    /// <summary>Makes the fitted copy in the background and calls <paramref name="done"/> with it (on that thread).</summary>
    public static void Make(string video, string device, Size monitor, float pan, Action<string> done)
    {
        var t = new Thread(() =>
        {
            try
            {
                if (WallpaperStill.Poster(video) == null) return;             // also tells us the video's size
                if (FileFor(video, device, monitor, pan) is not string file) return;
                if (File.Exists(file)) { done(file); return; }
                lock (Gate) if (!Busy.Add(file)) return;
                try
                {
                    if (Encode(video, monitor, pan, file)) { RemoveOthers(file); done(file); }
                }
                finally { lock (Gate) Busy.Remove(file); }
            }
            catch { }
        }) { IsBackground = true, Name = "Wallpaper fit", Priority = ThreadPriority.Lowest };
        t.Start();
    }

    static bool Encode(string video, Size monitor, float pan, string file)
    {
        if (WallpaperStill.FindFfmpeg() is not string ffmpeg || VideoSize(video) is not Size v) return false;
        int W = monitor.Width & ~1, H = monitor.Height & ~1;
        double scale = Math.Max(W / (double)v.Width, H / (double)v.Height);   // cover the monitor, like VideoWallpaper.FillMonitor
        int sw = Math.Max(W, (int)Math.Ceiling(v.Width * scale / 2) * 2), sh = Math.Max(H, (int)Math.Ceiling(v.Height * scale / 2) * 2);
        int x = (int)Math.Round((sw - W) * Math.Clamp(pan, 0, 1)), y = (sh - H) / 2;
        string tmp = file + ".tmp.mp4";
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[]
        {
            "-v", "error", "-y", "-i", video, "-an",
            "-vf", $"scale={sw}:{sh}:flags=lanczos,crop={W}:{H}:{x}:{y},setsar=1",
            "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-profile:v", "high", "-level", "4.1",
            "-refs", "1", "-bf", "0", "-x264-params", "ref=1", "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-threads", "2", tmp,
        }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return false;
        try { p.PriorityClass = ProcessPriorityClass.Idle; } catch { }
        p.StandardError.ReadToEnd();
        if (!p.WaitForExit(15 * 60_000)) { try { p.Kill(); } catch { } return false; }
        if (p.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length < 1024) { try { File.Delete(tmp); } catch { } return false; }
        File.Move(tmp, file, true);
        return true;
    }

    /// <summary>Older framings of the same video on the same monitor are no longer needed.</summary>
    static void RemoveOthers(string keep)
    {
        string name = Path.GetFileNameWithoutExtension(keep);
        string prefix = name[..name.LastIndexOf('_')];
        foreach (var f in Directory.GetFiles(Dir, prefix + "_*.mp4"))
            if (!f.Equals(keep, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch { }
    }
}
