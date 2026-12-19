using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>Loads crisp, alpha-correct shell icons once and keeps them until the file changes.</summary>
internal static class IconCache
{
    static readonly Dictionary<string, (DateTime stamp, Bitmap bmp)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? Get(string path, int size)
    {
        string key = path + "|" + size;
        DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit) && hit.stamp == stamp) return hit.bmp;

        Bitmap? bmp = Load(path, size);   // the slow part (the shell resolves the shortcut's icon): outside the lock
        if (bmp != null)
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var old))
                {
                    if (old.stamp == stamp) { bmp.Dispose(); return old.bmp; }   // made meanwhile by the other thread
                    // an older picture may still be drawn somewhere: let the GC have it rather than dispose it here
                }
                Cache[key] = (stamp, bmp);
            }
        return bmp;
    }

    static Bitmap? Load(string path, int size)
    {
        try
        {
            Native.SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(Native.IShellItemImageFactory).GUID, out var factory);
            try
            {
                int hr = factory.GetImage(new Native.SIZE { cx = size, cy = size }, Native.SIIGBF_ICONONLY | Native.SIIGBF_BIGGERSIZEOK, out IntPtr hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                try { return FromDib(hbm, size); }
                finally { Native.DeleteObject(hbm); }
            }
            finally { Marshal.FinalReleaseComObject(factory); }
        }
        catch { return null; }
    }

    /// <summary>Copies a 32-bit premultiplied DIB section into a straight-alpha bitmap (Image.FromHbitmap would drop alpha).</summary>
    static Bitmap FromDib(IntPtr hbm, int size)
    {
        Native.GetObject(hbm, Marshal.SizeOf<Native.DIBSECTION>(), out var ds);
        int w = ds.dsBm.bmWidth, h = ds.dsBm.bmHeight, stride = ds.dsBm.bmWidthBytes;
        if (ds.dsBm.bmBits == IntPtr.Zero || ds.dsBm.bmBitsPixel != 32)
            return Image.FromHbitmap(hbm);

        bool bottomUp = ds.dsBmih.biHeight > 0;
        var pixels = new byte[stride * h];
        for (int y = 0; y < h; y++)
            Marshal.Copy(ds.dsBm.bmBits + (bottomUp ? h - 1 - y : y) * stride, pixels, y * stride, stride);

        // Icons come with straight (not premultiplied) alpha; thumbnails sometimes premultiplied.
        // In premultiplied data no colour byte can exceed alpha, so one such pixel tells us it's straight.
        // Reading straight data as premultiplied is what put bright halos around every icon.
        bool straight = false;
        for (int i = 0; i + 3 < pixels.Length && !straight; i += 4)
        {
            byte a = pixels[i + 3];
            if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a) straight = true;
        }
        var fmt = straight ? PixelFormat.Format32bppArgb : PixelFormat.Format32bppPArgb;
        var src = new Bitmap(w, h, fmt);
        var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, fmt);
        for (int y = 0; y < h; y++)
            Marshal.Copy(pixels, y * stride, data.Scan0 + y * data.Stride, Math.Min(stride, data.Stride));
        src.UnlockBits(data);

        if (w == size && h == size) return src;
        var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, size, size));
        }
        src.Dispose();
        return dst;
    }

    public static void Clear()
    {
        lock (Cache)
        {
            foreach (var v in Cache.Values) v.bmp.Dispose();
            Cache.Clear();
        }
    }

    /// <summary>
    /// Fetches the icons of every group in the background, at the sizes the panels draw them, so Ayarlar and the
    /// group panels open at once (asking the shell for 20+ game shortcuts' icons took seconds on the UI thread).
    /// </summary>
    public static void Prewarm(IEnumerable<string> paths, int[] sizes)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var t = new Thread(() =>
        {
            foreach (var p in list)
                foreach (var size in sizes)
                    try { Get(p, size); } catch { }
        }) { IsBackground = true, Name = "Icon prewarm", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);   // the shell's image factory wants an STA
        t.Start();
    }
}
