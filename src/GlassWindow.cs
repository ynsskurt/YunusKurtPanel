using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace YNSPanel;

/// <summary>
/// Base for the "Buzlu Cam" windows. Windows 11 itself draws the frosted glass (DWM system acrylic:
/// a live blur of whatever is behind, plus the rounded corners, edge and shadow). We paint everything
/// else with GDI+ into one premultiplied DIB and blit it, so our translucent tint, cards and
/// anti-aliased text keep their alpha on top of the glass.
/// Layout is in logical (96-dpi) pixels; clickable areas are registered while painting (<see cref="AddHot"/>).
/// </summary>
internal abstract class GlassWindow : Form
{
    public static string ThemeMode = "auto";
    /// <summary>Look of the inner group box in folder panels (Settings → Tema).</summary>
    public static string BoxStyle = "standart";
    protected GlassPalette P = GlassPalette.For(ThemeMode);
    protected float S = 1f;
    readonly bool _popup;
    Size _logical;

    protected GlassWindow(bool popup, Size logical)
    {
        _popup = popup; _logical = logical;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = false;
        // A normal (captioned) window gets Windows 11's rounded corners, edge and shadow; we hide the caption below.
        FormBorderStyle = popup ? FormBorderStyle.None : FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;   // our own buttons; otherwise DWM paints caption buttons over the glass
        ShowInTaskbar = !popup;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        Icon = Theme.AppIcon;
        Text = AppConfig.AppName;
        KeyPreview = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_popup) cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW: not in Alt+Tab / taskbar
            else cp.Style |= 0x00020000;          // WS_MINIMIZEBOX: clicking the taskbar button minimises/restores
            cp.ExStyle |= 0x80000;                // WS_EX_LAYERED: we hand Windows the finished picture, alpha and all
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyBackdrop();
        ApplyScale();
        Redraw();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); ApplyScale(); Redraw(); }

    /// <summary>Space around the body for the soft shadow (logical px); none when full screen.</summary>
    protected float Inset => Maximized ? 0f : ShadowMargin;
    const float ShadowMargin = 18f;
    /// <summary>macOS-like corner radius of the window body (logical px). Inner cards use concentric radii.</summary>
    public const float WindowRadius = 26f;

    /// <summary>Sets the body size in logical pixels (the shadow margin is added around it).</summary>
    protected void SetLogicalSize(Size logical) { _logical = logical; if (IsHandleCreated) ApplyScale(); }
    Size WindowSizeFor(float s) => new((int)Math.Round((_logical.Width + 2 * ShadowMargin) * s), (int)Math.Round((_logical.Height + 2 * ShadowMargin) * s));
    void ApplyScale()
    {
        S = DeviceDpi / 96f * _zoom;
        if (!Maximized) Size = WindowSizeFor(S);
    }

    // ------------------------------------------------------------------ full screen
    float _zoom = 1f;
    Rectangle _restore;
    /// <summary>Filling the working area; the content is scaled up to match (square corners then).</summary>
    protected bool Maximized { get; private set; }

    protected void ToggleMaximize()
    {
        float baseS = DeviceDpi / 96f;
        if (!Maximized)
        {
            _restore = Bounds;
            var wa = Screen.FromHandle(Handle).WorkingArea;
            _zoom = Math.Min(wa.Width / (_logical.Width * baseS), wa.Height / (_logical.Height * baseS));
            Maximized = true;
            S = baseS * _zoom;
            Bounds = wa;
        }
        else
        {
            Maximized = false;
            _zoom = 1f;
            S = baseS;
            Bounds = new Rectangle(_restore.Location, WindowSizeFor(S));
        }
        ApplyBackdrop();
        Redraw();
    }

    // ------------------------------------------------------------------ frame
    // The window is a layered window that we paint completely ourselves: big anti-aliased rounded body,
    // soft shadow, solid theme surface. (Windows' acrylic blur only comes with its own 8 px corners:
    // a window region does not clip it, so the user chose big corners over the blur.)
    void ApplyBackdrop()
    {
        int dark = P.Dark ? 1 : 0; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);              // DWMWA_USE_IMMERSIVE_DARK_MODE
        int corner = 1; Native.DwmSetWindowAttribute(Handle, 33, ref corner, 4);                       // no DWM corners/border: ours are drawn
        int border = unchecked((int)0xFFFFFFFE); Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
    }

    /// <summary>The body colour; popups that are one single card can use the card colour.</summary>
    protected virtual Color BodyColor => P.Window;

    static int Mix(int a, int b, float t) => (int)Math.Round(a + (b - a) * t);

    /// <summary>Blurred copy of the screen behind the window (device pixels, whole window rect), taken
    /// just before showing. Popups use it as their glass; null = solid surface.</summary>
    protected Bitmap? Backdrop { get; private set; }

    /// <summary>Photographs what is behind the (still hidden) window and blurs it: two downscales and a
    /// smooth upscale, a few milliseconds once per opening.</summary>
    protected void CaptureBackdrop()
    {
        Backdrop?.Dispose(); Backdrop = null;
        var r = Bounds;
        if (r.Width < 2 || r.Height < 2 || Visible) return;
        try
        {
            using var shot = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            int w1 = Math.Max(1, r.Width / 6), h1 = Math.Max(1, r.Height / 6), w2 = Math.Max(1, w1 / 3), h2 = Math.Max(1, h1 / 3);
            using var small = new Bitmap(w1, h1);
            using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(shot, 0, 0, w1, h1); }
            using var tiny = new Bitmap(w2, h2);
            using (var g = Graphics.FromImage(tiny)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(small, 0, 0, w2, h2); }
            var blurred = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(blurred))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                using var ia = new ImageAttributes(); ia.SetWrapMode(WrapMode.TileFlipXY);   // no dark fringe at the edges
                g.DrawImage(tiny, new Rectangle(0, 0, r.Width, r.Height), 0, 0, w2, h2, GraphicsUnit.Pixel, ia);
            }
            Backdrop = blurred;
        }
        catch { Backdrop = null; }
    }

    protected void ReleaseBackdrop() { Backdrop?.Dispose(); Backdrop = null; _frame = null; _frameKey = null; }

    /// <summary>Windows switched light/dark (or the user changed our setting): repaint in the other palette.</summary>
    public void RefreshTheme()
    {
        P = GlassPalette.For(ThemeMode);
        if (IsHandleCreated) { ApplyBackdrop(); Redraw(); }
    }

    // ------------------------------------------------------------------ window messages
    protected override void WndProc(ref Message m)
    {
        const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_SETTINGCHANGE = 0x1A;
        if (m.Msg is 0x200 or 0x201 or 0x202 or 0x21 or 0xA0 or 0xA1 or 0x2A3 && Trace.On) Trace.Log($"{GetType().Name} msg {m.Msg:X} lp={(long)m.LParam:X} hover={HoverKey} hots={_hots.Count}");
        if (!_popup && m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }   // no title bar
        if (m.Msg == WM_NCHITTEST) MenuModeGuard.Check();
        if (!_popup && m.Msg == WM_NCHITTEST)
        {
            int x = unchecked((short)(long)m.LParam), y = unchecked((short)((long)m.LParam >> 16));
            var pt = Logical(PointToClient(new Point(x, y)));
            m.Result = (IntPtr)(!Maximized && IsDragArea(pt) && HitHot(pt) == null ? 2 /* HTCAPTION */ : 1 /* HTCLIENT */);
            return;
        }
        if (m.Msg == 0xA3 /* WM_NCLBUTTONDBLCLK */ && !_popup && (long)m.WParam == 2 /* HTCAPTION */)
        {
            ToggleMaximize();   // double-click the header: full screen
            return;
        }
        if (m.Msg == WM_SETTINGCHANGE && m.LParam != IntPtr.Zero && Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet")
            RefreshTheme();
        base.WndProc(ref m);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        // when full screen the header is client area (no dragging): a double-click there returns to normal size
        if (!_popup && Maximized && IsDragArea(Logical(e.Location)) && HitHot(Logical(e.Location)) == null) ToggleMaximize();
    }

    /// <summary>Where the window can be dragged (logical coordinates). Default: nowhere.</summary>
    protected virtual bool IsDragArea(PointF p) => false;

    // ------------------------------------------------------------------ painting into a premultiplied DIB
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int Size, Width, Height; public short Planes, Bits; public int Compression, SizeImage, XPpm, YPpm, ClrUsed, ClrImportant; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr sec, uint off);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);

    IntPtr _memDC, _dib, _oldBmp;
    Bitmap? _canvas;
    Size _dibSize;

    void EnsureDib(int w, int h)
    {
        if (_canvas != null && _dibSize.Width == w && _dibSize.Height == h) return;
        FreeDib();
        var bi = new BITMAPINFOHEADER { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        _memDC = CreateCompatibleDC(IntPtr.Zero);
        _dib = CreateDIBSection(_memDC, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
        _oldBmp = SelectObject(_memDC, _dib);
        _canvas = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
        _bits = bits;
        _dibSize = new Size(w, h);
    }

    IntPtr _bits;
    [ThreadStatic] static GlassWindow? _painting;   // the window whose canvas is being drawn right now

    /// <summary>
    /// Real Windows ClearType text (GDI, like every native app) where the text sits on something opaque
    /// (cards, buttons, chips). GDI clears the alpha byte of the pixels it touches; since the background
    /// there was opaque we simply set it back to 255. On see-through glass we fall back to GDI+ grayscale.
    /// </summary>
    unsafe bool TryClearType(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v, bool wrap)
    {
        if (_canvas == null || _bits == IntPtr.Zero || c.A != 255 || string.IsNullOrEmpty(s)) return false;
        float o = Inset;
        var dr = Rectangle.Round(new RectangleF((r.X + o) * S, (r.Y + o) * S, r.Width * S, r.Height * S));
        dr.Intersect(new Rectangle(0, 0, _dibSize.Width, _dibSize.Height));
        if (dr.Width <= 0 || dr.Height <= 0) return false;
        int stride = _dibSize.Width * 4;
        byte* p = (byte*)_bits;
        // everything under the text box must already be opaque
        foreach (var (x, y) in new[] { (dr.Left, dr.Top), (dr.Right - 1, dr.Top), (dr.Left, dr.Bottom - 1), (dr.Right - 1, dr.Bottom - 1),
                                       (dr.Left + dr.Width / 2, dr.Top + dr.Height / 2), (dr.Left + dr.Width / 2, dr.Top), (dr.Left + dr.Width / 2, dr.Bottom - 1) })
            if (p[y * stride + x * 4 + 3] != 255) return false;

        // GDI straight onto our DIB section with a font that asks for ClearType. (Going through
        // TextRenderer on the GDI+ Graphics gave GDI a temporary surface where ClearType was switched
        // off: grey smoothing that squeezed small Segoe UI text together at 100 % scale.)
        g.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);   // the pixels underneath must be finished first
        IntPtr oldFont = SelectObject(_memDC, GdiFont(f, S));
        SetBkMode(_memDC, 1 /* TRANSPARENT */);
        SetTextColor(_memDC, c.R | (c.G << 8) | (c.B << 16));
        uint fmt = DT_NOPREFIX | DT_END_ELLIPSIS | (wrap ? DT_WORDBREAK : DT_SINGLELINE)
                 | (h == StringAlignment.Center ? DT_CENTER : h == StringAlignment.Far ? DT_RIGHT : 0u);
        var rc = new RECT { L = dr.Left, T = dr.Top, R = dr.Right, B = dr.Bottom };
        if (!wrap) fmt |= v == StringAlignment.Center ? DT_VCENTER : v == StringAlignment.Far ? DT_BOTTOM : 0u;
        else if (v != StringAlignment.Near)
        {
            var m = rc; DrawTextW(_memDC, s, -1, ref m, fmt | DT_CALCRECT);
            int th = m.B - m.T, off = v == StringAlignment.Center ? (dr.Height - th) / 2 : dr.Height - th;
            if (off > 0) rc.T += off;
        }
        DrawTextW(_memDC, s, -1, ref rc, fmt);
        SelectObject(_memDC, oldFont);
        for (int y = dr.Top; y < dr.Bottom; y++)
        {
            byte* row = p + y * stride + dr.Left * 4 + 3;
            for (int x = 0; x < dr.Width; x++) row[x * 4] = 255;
        }
        return true;
    }

    const uint DT_CENTER = 0x1, DT_RIGHT = 0x2, DT_VCENTER = 0x4, DT_BOTTOM = 0x8, DT_WORDBREAK = 0x10, DT_SINGLELINE = 0x20,
               DT_CALCRECT = 0x400, DT_NOPREFIX = 0x800, DT_END_ELLIPSIS = 0x8000;
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    sealed class LOGFONT
    {
        public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
        public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName = "";
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawTextW(IntPtr hdc, string s, int n, ref RECT r, uint fmt);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr hdc, int color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFontIndirectW(LOGFONT lf);

    static readonly Dictionary<(string, float, FontStyle), IntPtr> GdiFonts = new();
    /// <summary>A GDI font of the device-pixel size that explicitly asks for ClearType (kept for the app's life).</summary>
    static IntPtr GdiFont(Font f, float scale)
    {
        var df = DeviceFont(f, scale);
        var key = (df.FontFamily.Name, df.Size, df.Style);
        if (GdiFonts.TryGetValue(key, out var h)) return h;
        var lf = new LOGFONT();
        df.ToLogFont(lf);
        lf.lfQuality = 5;                                  // CLEARTYPE_QUALITY
        h = CreateFontIndirectW(lf);
        GdiFonts[key] = h;
        return h;
    }

    static readonly Dictionary<(string, float, FontStyle), Font> DeviceFonts = new();
    static Font DeviceFont(Font f, float scale)
    {
        float size = MathF.Round(f.Size * scale);
        var key = (f.FontFamily.Name, size, f.Style);
        if (!DeviceFonts.TryGetValue(key, out var df)) DeviceFonts[key] = df = new Font(f.FontFamily, size, f.Style, GraphicsUnit.Pixel);
        return df;
    }

    void FreeDib()
    {
        _canvas?.Dispose(); _canvas = null; _frame = null; _frameKey = null;
        if (_memDC != IntPtr.Zero) { SelectObject(_memDC, _oldBmp); Native.DeleteObject(_dib); DeleteDC(_memDC); _memDC = IntPtr.Zero; }
    }

    protected override void Dispose(bool disposing) { FreeDib(); base.Dispose(disposing); }

    /// <summary>Repaint soon (several requests in a row become one paint).</summary>
    protected void Redraw() { if (IsHandleCreated && !IsDisposed) Invalidate(); }

    // A layered window gets no WM_PAINT: every Invalidate() (ours or a subclass's) schedules one render.
    bool _renderQueued;
    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        base.OnInvalidated(e);
        if (_renderQueued || !IsHandleCreated || IsDisposed) return;
        _renderQueued = true;
        BeginInvoke(() => { _renderQueued = false; if (!IsDisposed) RenderLayered(); });
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Redraw(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Redraw(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);

    void RenderLayered()
    {
        int w = Width, h = Height;
        if (w <= 0 || h <= 0) return;
        Trace.Time(GetType().Name + " paint", () => PaintCanvas(w, h));
        IntPtr screen = GetDC(IntPtr.Zero);
        var sz = new SZ { W = w, H = h }; var src = new PT();
        var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };   // AC_SRC_OVER, per-pixel alpha
        UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref sz, _memDC, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        ReleaseDC(IntPtr.Zero, screen);
    }

    /// <summary>Test aid: paints the window off screen at the given scale, exactly as it would appear,
    /// and returns a copy (premultiplied ARGB). Nothing is shown.</summary>
    internal Bitmap Snapshot(float scale)
    {
        float old = S; S = scale;
        try
        {
            var sz = WindowSizeFor(S);
            PaintCanvas(sz.Width, sz.Height);
            return _canvas!.Clone(new Rectangle(0, 0, sz.Width, sz.Height), PixelFormat.Format32bppPArgb);
        }
        finally { S = old; }
    }

    byte[]? _frame;
    object? _frameKey;

    void PaintCanvas(int w, int h)
    {
        EnsureDib(w, h);
        float inset = Inset;
        // The frame (shadow, body, rim) only changes with size, scale, theme or backdrop, but drawing it is most of a
        // paint (14 anti-aliased layers over the whole window): keep a copy of the finished pixels and reuse it.
        var frameKey = (w, h, S, P, Backdrop, Maximized, BodyColor);
        bool reuse = _frame != null && frameKey.Equals(_frameKey);
        if (reuse) Marshal.Copy(_frame!, 0, _bits, _frame!.Length);
        using (var g = Graphics.FromImage(_canvas!))
        {
            if (!reuse) g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.None;   // HighQuality shifts by half a pixel and blurs text
            g.ScaleTransform(S, S);
            var size = new SizeF(w / S - 2 * inset, h / S - 2 * inset);
            var body = new RectangleF(inset, inset, size.Width, size.Height);
            if (reuse) { }
            else if (Maximized)
                using (var b = new SolidBrush(BodyColor)) g.FillRectangle(b, body);
            else
            {
                // soft shadow: stacked, slightly lowered rounded rects fading outwards
                const int layers = 14;
                for (int i = layers; i >= 1; i--)
                {
                    float grow = i * (ShadowMargin - 4) / layers;
                    var r = RectangleF.Inflate(body, grow, grow); r.Offset(0, 4);
                    int a = (int)((P.Dark ? 16 : 10) * (1f - (i - 1f) / layers)) + 1;
                    FillRound(g, r, WindowRadius + grow, Color.FromArgb(a, 0, 0, 0));
                }
                using var bodyPath = Round(body, WindowRadius);
                if (Backdrop != null)
                {
                    // glass: what was behind the window, blurred, under a translucent tint that is a touch
                    // clearer at the top (like light falling on glass)
                    using (var tex = new TextureBrush(Backdrop, WrapMode.Clamp)) { tex.ScaleTransform(1f / S, 1f / S); g.FillPath(tex, bodyPath); }
                    var c = P.Glass;
                    using var tint = new LinearGradientBrush(body, Color.FromArgb(P.Dark ? 168 : 178, c), Color.FromArgb(P.Dark ? 214 : 222, c), LinearGradientMode.Vertical);
                    g.FillPath(tint, bodyPath);
                }
                else
                {
                    // solid windows: a soft diagonal sheen instead of one flat colour
                    var top = Color.FromArgb(255, Mix(BodyColor.R, 255, 0.05f), Mix(BodyColor.G, 255, 0.05f), Mix(BodyColor.B, 255, 0.06f));
                    using var sheen = new LinearGradientBrush(body, top, BodyColor, LinearGradientMode.ForwardDiagonal);
                    g.FillPath(sheen, bodyPath);
                }
                // rim light: bright along the top edge, fading downwards
                using (var rimBrush = new LinearGradientBrush(RectangleF.Inflate(body, 0, 1), Color.FromArgb(P.Dark ? 90 : 150, 255, 255, 255), Color.FromArgb(P.Dark ? 14 : 40, 255, 255, 255), LinearGradientMode.Vertical))
                using (var rimPen = new Pen(rimBrush, 1f / S))
                using (var rimPath = Round(RectangleF.Inflate(body, -0.5f / S, -0.5f / S), WindowRadius))
                    g.DrawPath(rimPen, rimPath);
                if (!P.Dark) StrokeRound(g, body, WindowRadius, Color.FromArgb(30, 0, 0, 0), 1f / S);
            }
            if (!reuse)
            {
                g.Flush(FlushIntention.Sync);
                int len = w * h * 4;
                if (_frame?.Length != len) _frame = new byte[len];
                Marshal.Copy(_bits, _frame, 0, len);
                _frameKey = frameKey;
            }
            g.TranslateTransform(inset, inset);
            _hots.Clear();
            _painting = this;
            try { Render(g, size); }
            finally { _painting = null; }
        }
    }

    /// <summary>Test aid: use this picture as the glass backdrop (instead of photographing the screen).</summary>
    internal void SetBackdropForSnapshot(Bitmap b) { Backdrop?.Dispose(); Backdrop = b; }

    /// <summary>Draw the window content in logical coordinates (the glass tint is already there).</summary>
    protected abstract void Render(Graphics g, SizeF size);

    // ------------------------------------------------------------------ hit areas
    protected sealed class Hot
    {
        public string Key = "";
        public RectangleF R;
        public Action? Click, RightClick;
        public Action<PointF>? Drag;
        public bool Hand = true;
    }

    readonly List<Hot> _hots = new();
    protected string? HoverKey, PressedKey;
    Hot? _pressed;

    protected void AddHot(string key, RectangleF r, Action? click = null, Action<PointF>? drag = null, Action? right = null)
        => _hots.Add(new Hot { Key = key, R = r, Click = click, Drag = drag, RightClick = right });

    protected bool IsHover(string key) => HoverKey == key;
    protected bool IsPressed(string key) => PressedKey == key;

    PointF Logical(Point p) => new(p.X / S - Inset, p.Y / S - Inset);
    Hot? HitHot(PointF p) { for (int i = _hots.Count - 1; i >= 0; i--) if (_hots[i].R.Contains(p)) return _hots[i]; return null; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = Logical(e.Location);
        if (_pressed?.Drag != null && e.Button == MouseButtons.Left) { _pressed.Drag(p); Redraw(); return; }
        var h = HitHot(p);
        if (h?.Key != HoverKey)
        {
            HoverKey = h?.Key;
            Cursor = h?.Hand == true ? Cursors.Hand : Cursors.Default;
            Redraw();
        }
    }

    protected override void OnMouseLeave(EventArgs e) { HoverKey = null; Redraw(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressed = HitHot(Logical(e.Location));
        PressedKey = _pressed?.Key;
        if (e.Button == MouseButtons.Left) _pressed?.Drag?.Invoke(Logical(e.Location));
        Redraw();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var h = HitHot(Logical(e.Location));
        var pressed = _pressed;
        Trace.Log($"{GetType().Name} up {e.Location} hit={h?.Key} pressed={pressed?.Key}");
        _pressed = null; PressedKey = null;
        if (h != null && pressed != null && h.Key == pressed.Key && pressed.Drag == null)
        {
            if (e.Button == MouseButtons.Right) h.RightClick?.Invoke();
            else h.Click?.Invoke();
        }
        if (!IsDisposed) Redraw();
    }

    // ------------------------------------------------------------------ macOS-style icon tiles
    /// <summary>Shared by every window (UI thread only): reopening a panel reuses the finished tiles.</summary>
    static readonly Dictionary<(string, int, bool), Bitmap?> _tiles = new();

    enum IconShape { Square, RoundedSquare, Round, Free }

    /// <summary>
    /// Puts an icon into the macOS grid without double frames. The icon's own shape decides:
    /// a full square picture is clipped to the squircle (superellipse n = 5, Apple's ~22 % continuous
    /// corner); an icon that brings its own rounded square is enlarged until that background fills the
    /// squircle, then clipped; circles/rings and free-form logos get no tile at all, only their empty
    /// margin trimmed so they appear as large as the rest.
    /// </summary>
    protected Bitmap? Tile(string path, int px)
    {
        var key = (path, px, P.Dark);
        if (_tiles.TryGetValue(key, out var cached)) return cached;
        Bitmap? result = null;
        var src = IconCache.Get(path, px * 2) ?? IconCache.Get(path, px);   // larger source: we crop and rescale
        if (src != null)
        {
            var (shape, bb) = Analyse(src);
            result = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            bool loose = false;
            using (var g = Graphics.FromImage(result))
            {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            if (shape is IconShape.Square or IconShape.RoundedSquare)
            {
                float side = px * (shape == IconShape.RoundedSquare ? 1.10f : 1f);
                using var scaled = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var sg = Graphics.FromImage(scaled))
                {
                    sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    sg.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    sg.DrawImage(src, new RectangleF((px - side) / 2, (px - side) / 2, side, side), bb, GraphicsUnit.Pixel);
                }
                using var squircle = Squircle(new RectangleF(0.5f, 0.5f, px - 1f, px - 1f));
                using var tex = new TextureBrush(scaled, System.Drawing.Drawing2D.WrapMode.Clamp);
                g.FillPath(tex, squircle);
                using var rim = new Pen(P.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0), 1f);
                g.DrawPath(rim, squircle);
            }
            else
            {
                float target = px * (shape == IconShape.Round ? 0.96f : 0.92f);
                float k = target / Math.Max(bb.Width, bb.Height);
                float w = bb.Width * k, h = bb.Height * k;
                g.DrawImage(src, new RectangleF((px - w) / 2, (px - h) / 2, w, h), bb, GraphicsUnit.Pixel);
                loose = true;
            }
            }
            // a free-standing logo about as light (or dark) as the panel would melt into it: trace its outline faintly
            if (loose)
            {
                double lum = MeanLuminance(result);
                if (P.Dark ? lum < 0.16 : lum > 0.84)
                    Outline(result, P.Dark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(80, 0, 0, 0));
            }
        }
        _tiles[key] = result;
        return result;
    }

    /// <summary>Average brightness (0 … 1) of the clearly visible pixels of a premultiplied bitmap.</summary>
    static unsafe double MeanLuminance(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            double sum = 0; int n = 0;
            for (int y = 0; y < b.Height; y++)
            {
                byte* row = (byte*)d.Scan0 + y * d.Stride;
                for (int x = 0; x < b.Width; x++)
                {
                    int a = row[x * 4 + 3];
                    if (a < 160) continue;
                    sum += (0.0722 * row[x * 4] + 0.7152 * row[x * 4 + 1] + 0.2126 * row[x * 4 + 2]) / a; n++;
                }
            }
            return n == 0 ? 0.5 : sum / n;
        }
        finally { b.UnlockBits(d); }
    }

    /// <summary>Paints a 1-px ring of <paramref name="c"/> just outside the visible shape.</summary>
    static unsafe void Outline(Bitmap b, Color c)
    {
        int W = b.Width, H = b.Height;
        var d = b.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var alpha = new byte[W * H];
            for (int y = 0; y < H; y++) { byte* row = (byte*)d.Scan0 + y * d.Stride; for (int x = 0; x < W; x++) alpha[y * W + x] = row[x * 4 + 3]; }
            for (int y = 0; y < H; y++)
            {
                byte* row = (byte*)d.Scan0 + y * d.Stride;
                for (int x = 0; x < W; x++)
                {
                    int own = alpha[y * W + x], near = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx >= 0 && yy >= 0 && xx < W && yy < H) near = Math.Max(near, alpha[yy * W + xx]);
                        }
                    int ring = Math.Max(0, near - own) * c.A / 255;
                    if (ring == 0) continue;
                    // premultiplied "ring under the existing pixel"
                    int inv = 255 - own;
                    byte* p = row + x * 4;
                    p[0] = (byte)(p[0] + c.B * ring / 255 * inv / 255);
                    p[1] = (byte)(p[1] + c.G * ring / 255 * inv / 255);
                    p[2] = (byte)(p[2] + c.R * ring / 255 * inv / 255);
                    p[3] = (byte)(own + ring * inv / 255);
                }
            }
        }
        finally { b.UnlockBits(d); }
    }

    /// <summary>Measures the icon's alpha: visible bounds, how much of them is filled, the corners, and
    /// whether everything outside the inscribed circle is empty.</summary>
    static unsafe (IconShape, Rectangle) Analyse(Bitmap b)
    {
        int W = b.Width, H = b.Height;
        var data = b.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            byte A(int x, int y) => ((byte*)data.Scan0)[y * data.Stride + x * 4 + 3];
            int x0 = W, y0 = H, x1 = -1, y1 = -1;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    if (A(x, y) > 40) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            if (x1 < 0) return (IconShape.Free, new Rectangle(0, 0, W, H));
            var bb = Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
            int cw = bb.Width, ch = bb.Height;
            int filled = 0, inN = 0, inFilled = 0, outN = 0, outFilled = 0;
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    bool on = A(x0 + x, y0 + y) > 128;
                    if (on) filled++;
                    double dx = (x + 0.5 - cw / 2.0) / (cw / 2.0), dy = (y + 0.5 - ch / 2.0) / (ch / 2.0), r = dx * dx + dy * dy;
                    if (r <= 0.92) { inN++; if (on) inFilled++; }
                    else if (r >= 1.08) { outN++; if (on) outFilled++; }
                }
            double coverage = filled / (double)(cw * ch), outside = outN == 0 ? 0 : outFilled / (double)outN;
            double aspect = cw / (double)ch;
            int k = Math.Max(2, cw / 20);
            int[] corners = { A(x0 + k, y0 + k), A(x1 - k, y0 + k), A(x0 + k, y1 - k), A(x1 - k, y1 - k) };
            bool square = aspect > 0.9 && aspect < 1.1;
            if (square && corners.All(c => c >= 120) && coverage > 0.95) return (IconShape.Square, bb);   // slightly rounded corners still count
            if (square && corners.All(c => c < 120) && coverage >= 0.86 && outside >= 0.3) return (IconShape.RoundedSquare, bb);
            if (square && outside <= 0.06 && coverage >= 0.4) return (IconShape.Round, bb);
            return (IconShape.Free, bb);
        }
        finally { b.UnlockBits(data); }
    }

    static System.Drawing.Drawing2D.GraphicsPath Squircle(RectangleF r)
    {
        const double n = 5;
        var pts = new PointF[180];
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, a = r.Width / 2, bb = r.Height / 2;
        for (int i = 0; i < pts.Length; i++)
        {
            double t = 2 * Math.PI * i / pts.Length, c = Math.Cos(t), s = Math.Sin(t);
            pts[i] = new PointF((float)(cx + a * Math.Sign(c) * Math.Pow(Math.Abs(c), 2 / n)),
                                (float)(cy + bb * Math.Sign(s) * Math.Pow(Math.Abs(s), 2 / n)));
        }
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        p.AddPolygon(pts);
        return p;
    }

    /// <summary>The inner box holding the items, in the style chosen under Settings → Tema.</summary>
    protected void DrawGroupBox(Graphics g, RectangleF box, float r, string? style = null)
    {
        Color border = P.CardBorder;
        static Color white(int a) => Color.FromArgb(a, 255, 255, 255);
        static Color A(int a, Color c) => Color.FromArgb(a, c.R, c.G, c.B);
        static Color Lift(Color c, float t) => Color.FromArgb((int)(c.R + (255 - c.R) * t), (int)(c.G + (255 - c.G) * t), (int)(c.B + (255 - c.B) * t));
        switch (style ?? BoxStyle)
        {
            case "gomuk":   // sunk into the panel: darker, a shadow falling in from the top edge
                FillRound(g, box, r, P.Dark ? Color.FromArgb(150, P.Window.R / 2, P.Window.G / 2, P.Window.B / 2) : Color.FromArgb(22, 0, 0, 0));
                using (var path = Round(box, r))
                {
                    var st = g.Save(); g.SetClip(path);
                    var band = new RectangleF(box.X, box.Y, box.Width, 16);
                    using (var sh = new LinearGradientBrush(band, Color.FromArgb(P.Dark ? 110 : 40, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90f))
                        g.FillRectangle(sh, band.X, band.Y, band.Width, band.Height - 1);
                    g.Restore(st);
                }
                StrokeRound(g, RectangleF.Inflate(box, -0.5f, -0.5f), r, P.Dark ? white(22) : Color.FromArgb(20, 0, 0, 0));
                break;
            case "kart":    // lifted card: lighter, light along its top edge, soft shadow under it
                for (int i = 3; i >= 1; i--)
                {
                    var s = RectangleF.Inflate(box, i * 1.5f, i * 1.5f); s.Offset(0, 3 + i);
                    FillRound(g, s, r + i * 1.5f, Color.FromArgb(P.Dark ? 26 : 12, 0, 0, 0));
                }
                using (var fill = new LinearGradientBrush(box, P.Dark ? A(185, Lift(border, 0.16f)) : white(235), P.Dark ? A(185, border) : white(205), 90f))
                using (var path = Round(box, r)) g.FillPath(fill, path);
                TopLight(g, box, r, P.Dark ? 110 : 200);
                break;
            case "bosluk":  // set apart by space only: further in from the edges, no outline
                box = RectangleF.Inflate(box, -5, -3);
                FillRound(g, box, r, P.Dark ? A(110, border) : white(150));
                break;
            case "buzlu":   // a second pane of frosted glass inside the first
                using (var fill = new LinearGradientBrush(box, white(P.Dark ? 30 : 150), white(P.Dark ? 14 : 110), 90f))
                using (var path = Round(box, r)) g.FillPath(fill, path);
                StrokeRound(g, RectangleF.Inflate(box, -0.5f, -0.5f), r, P.Dark ? white(40) : Color.FromArgb(26, 0, 0, 0));
                TopLight(g, box, r, P.Dark ? 140 : 230);
                break;
            default:        // "standart"
                FillRound(g, box, r, P.Dark ? A(120, border) : white(170));
                StrokeRound(g, RectangleF.Inflate(box, -0.5f, -0.5f), r, P.Dark ? white(34) : Color.FromArgb(24, 0, 0, 0));
                break;
        }
    }

    /// <summary>A bright rim along the top of a rounded box, fading out downwards (light on glass).</summary>
    static void TopLight(Graphics g, RectangleF box, float r, int alpha)
    {
        using var b = new LinearGradientBrush(RectangleF.Inflate(box, 0, 1), Color.FromArgb(alpha, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f);
        using var pen = new Pen(b, 1f);
        using var path = Round(RectangleF.Inflate(box, -0.5f, -0.5f), r);
        g.DrawPath(pen, path);
    }

    // ------------------------------------------------------------------ drawing helpers
    static readonly Dictionary<(string, float), Font> Fonts = new();
    protected static Font F(float size, string face = "Segoe UI")
    {
        size = MathF.Round(size);   // whole-pixel sizes land on the pixel grid (11.5 px text looks soft)
        if (!Fonts.TryGetValue((face, size), out var f)) Fonts[(face, size)] = f = new Font(face, size, GraphicsUnit.Pixel);
        return f;
    }
    protected static Font Bold(float size) => F(size, "Segoe UI Semibold");
    protected static Font Light(float size) => F(size, "Segoe UI Light");
    protected static Font Icons(float size) => F(size, IconFace);
    static readonly string IconFace = new InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    protected static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected static void FillRound(Graphics g, RectangleF r, float radius, Color c)
    {
        using var p = Round(r, radius); using var b = new SolidBrush(c); g.FillPath(b, p);
    }

    protected static void StrokeRound(Graphics g, RectangleF r, float radius, Color c, float width = 1f)
    {
        using var p = Round(r, radius); using var pen = new Pen(c, width); g.DrawPath(pen, p);
    }

    protected void Card(Graphics g, RectangleF r, float radius = 20f)
    {
        FillRound(g, r, radius, P.Card);
        StrokeRound(g, RectangleF.Inflate(r, -0.5f, -0.5f), radius, P.CardBorder);
    }

    protected Brush AccentBrush(RectangleF r) => new LinearGradientBrush(new RectangleF(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height)), P.Accent, P.Accent2, LinearGradientMode.ForwardDiagonal);

    static readonly StringFormat Fmt = new(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

    protected static void DrawText(Graphics g, string s, Font f, Color c, RectangleF r,
        StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Near, bool wrap = false)
    {
        if (_painting?.TryClearType(g, s, f, c, r, h, v, wrap) == true) return;   // crisp ClearType on opaque surfaces
        using var fmt = (StringFormat)Fmt.Clone();
        fmt.Alignment = h; fmt.LineAlignment = v;
        if (wrap) fmt.FormatFlags &= ~StringFormatFlags.NoWrap;
        using var b = new SolidBrush(c);
        g.DrawString(s, f, b, r, fmt);
    }

    protected static void Glyph(Graphics g, string glyph, float size, Color c, RectangleF r)
        => DrawText(g, glyph, Icons(size), c, r, StringAlignment.Center, StringAlignment.Center);

    protected void Bar(Graphics g, RectangleF r, float value)
    {
        FillRound(g, r, r.Height / 2, P.Track);
        var fill = new RectangleF(r.X, r.Y, Math.Max(r.Height, r.Width * Math.Clamp(value, 0, 1)), r.Height);
        using var path = Round(fill, r.Height / 2);
        using var b = AccentBrush(fill);
        g.FillPath(b, path);
    }

    protected void Ring(Graphics g, PointF c, float radius, float thickness, float value)
    {
        var r = new RectangleF(c.X - radius, c.Y - radius, radius * 2, radius * 2);
        using (var track = new Pen(P.Track, thickness)) g.DrawEllipse(track, r);
        float sweep = 360f * Math.Clamp(value, 0f, 1f);
        if (sweep < 1) return;
        using var br = AccentBrush(r);
        using var pen = new Pen(br, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, r, -90, sweep);
    }
}
