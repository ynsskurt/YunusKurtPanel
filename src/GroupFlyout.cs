using System.Diagnostics;
using System.Drawing;

namespace YNSPanel;

/// <summary>The "folder" panel that pops up above a pinned group button — Buzlu Cam style.</summary>
internal sealed class GroupFlyout : GlassWindow
{
    sealed record Entry(string Path, string Title);

    const float Pad = 20, Header = 78, CellW = 100, CellH = 110, IconSize = 48;   // Pad: box at 10 + 10 px breathing room inside it
    GroupConfig? _group;
    List<Entry> _entries = new();
    int _cols = 1;
    string? _lastHiddenId;
    DateTime _hiddenAt;

    public GroupFlyout() : base(true, new Size(300, 200)) { TopMost = true; }

    protected override Color BodyColor => P.Card;   // one single card, like a macOS popover

    /// <summary>Fills the panel for <paramref name="g"/> and shows it next to <paramref name="anchor"/>.</summary>
    public void ShowGroup(GroupConfig g, Point? anchor)
    {
        // Clicking the pinned button while the panel is open first deactivates (hides) it, then the click
        // arrives here: treat that as "close", so the button works as a toggle.
        if (anchor != null && !Visible && _lastHiddenId == g.Id && (DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 600)
        {
            _lastHiddenId = null;
            return;
        }
        if (!IsHandleCreated) CreateHandle();
        RefreshTheme();                       // Windows may have switched light/dark while we were hidden
        Prepare(g);
        Place(anchor);
        if (!Visible) { CaptureBackdrop(); Show(); }   // photograph what's behind before we cover it: our glass
        Activate();
        Native.SetForegroundWindow(Handle);
        Invalidate();
    }

    /// <summary>Loads the group's items and sizes the panel (also used for off-screen snapshots).</summary>
    internal void Prepare(GroupConfig g)
    {
        _group = g;
        _entries = AppConfig.ResolveItems(g).Select(p => new Entry(p, TitleOf(p))).ToList();
        _cols = Math.Clamp(Math.Min(g.Columns, Math.Max(1, _entries.Count)), 1, 12);
        int rows = Math.Max(1, (int)Math.Ceiling(_entries.Count / (double)_cols));
        float w = Math.Max(260, Pad * 2 + _cols * CellW), h = _entries.Count == 0 ? Header + 80 : Header + 10 + rows * CellH + 6 + 10;
        SetLogicalSize(new Size((int)Math.Ceiling(w), (int)Math.Ceiling(h)));
    }

    static string TitleOf(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('\\'));
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".lnk" or ".url" or ".exe" or ".appref-ms" ? Path.GetFileNameWithoutExtension(name) : name;
    }

    void Place(Point? anchor)
    {
        var (tb, edge) = Native.GetTaskbar();
        var scr = Screen.FromPoint(anchor ?? Cursor.Position).Bounds;
        int gap = (int)((10 - Inset) * S), x, y;   // 10 px between the visible body and the taskbar (the shadow margin may overlap it)
        if (anchor is { } a && tb.Contains(a))
        {
            switch (edge)
            {
                case Native.ABE_TOP: x = a.X - Width / 2; y = tb.Bottom + gap; break;
                case Native.ABE_LEFT: x = tb.Right + gap; y = a.Y - Height / 2; break;
                case Native.ABE_RIGHT: x = tb.Left - Width - gap; y = a.Y - Height / 2; break;
                default: x = a.X - Width / 2; y = tb.Top - Height - gap; break;
            }
        }
        else
        {
            var wa = Screen.FromPoint(anchor ?? Cursor.Position).WorkingArea;
            x = wa.Left + (wa.Width - Width) / 2; y = wa.Top + (wa.Height - Height) / 2;
        }
        x = Math.Clamp(x, scr.Left + gap, scr.Right - Width - gap);
        y = Math.Clamp(y, scr.Top + gap, scr.Bottom - Height - gap);
        Location = new Point(x, y);
    }

    protected override void Render(Graphics g, SizeF size)
    {
        if (_group == null) return;

        // header like an iPhone Settings page: big bold title with the group's logo, a small grey count
        // line under it, and the items in a rounded group box below
        float hx = 20;
        if (_group.IconPath is { Length: > 0 } ip && IconCache.Get(ip, (int)Math.Round(30 * S)) is { } hIcon)
        {
            g.DrawImage(hIcon, new RectangleF(hx, 17, 30, 30));
            hx += 40;
        }
        DrawText(g, _group.Name, Bold(25), P.Text, new RectangleF(hx, 13, size.Width - hx - Pad, 38), v: StringAlignment.Center);
        bool games = _group.Name.Contains("oyun", StringComparison.OrdinalIgnoreCase);
        DrawText(g, $"{_entries.Count} {(games ? "OYUN" : "ÖĞE")}", Bold(11.5f), P.Sub, new RectangleF(22, 54, size.Width - 44, 16));

        var box = new RectangleF(10, Header, size.Width - 20, size.Height - Header - 10);
        DrawGroupBox(g, box, WindowRadius - 10);

        if (_entries.Count == 0)
        {
            DrawText(g, "Bu grup boş. Saatin yanındaki simgeden düzenleyebilirsin.", F(12.5f), P.Sub,
                RectangleF.Inflate(box, -12, 0), StringAlignment.Center, StringAlignment.Center, wrap: true);
            return;
        }

        int px = (int)Math.Round(IconSize * S);
        for (int i = 0; i < _entries.Count; i++)
        {
            int col = i % _cols, row = i / _cols;
            var cell = new RectangleF(Pad + col * CellW, Header + 10 + row * CellH, CellW, CellH - 4);
            string key = "e" + i;
            if (IsHover(key) || IsPressed(key))
            {
                var hl = RectangleF.Inflate(cell, -4, -1);
                FillRound(g, hl, 14, IsPressed(key) ? P.NavOn : P.Dark ? P.Chip : P.Hover);
                StrokeRound(g, hl, 14, P.CardBorder);
            }
            var e = _entries[i];
            if (Tile(e.Path, px) is { } icon)
            {
                // draw 1:1 on whole device pixels: no resampling, so the icon stays as sharp as Windows made it
                var state = g.Save();
                g.ResetTransform();
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                int dx = (int)Math.Round((Inset + cell.X + (cell.Width - IconSize) / 2) * S), dy = (int)Math.Round((Inset + cell.Y + 10) * S);
                g.DrawImage(icon, new Rectangle(dx, dy, px, px), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel);
                g.Restore(state);
            }
            DrawText(g, e.Title, F(11.5f), P.Text, new RectangleF(cell.X + 6, cell.Y + 66, cell.Width - 12, 34), StringAlignment.Center, wrap: true);
            string path = e.Path;
            AddHot(key, cell, () => { HidePanel(); Launch(path, null); }, right: () => { HidePanel(); Launch("explorer.exe", $"/select,\"{path}\""); });
        }
    }

    void Launch(string file, string? args)
    {
        // the panel is already closed; the shell starts the program on a thread of its own
        string? dir = args == null ? Path.GetDirectoryName(file) : null;
        if (dir != null && !Directory.Exists(dir)) dir = null;
        Launcher.Open(this, file, args, dir, ex =>
        {
            MessageBox.Show($"Açılamadı:\n{file}\n\n{ex.Message}", AppConfig.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) HidePanel();
        base.OnKeyDown(e);
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); HidePanel(); }

    void HidePanel()
    {
        if (!Visible) return;
        Trace.Log("flyout hidden");
        Hide();
        _lastHiddenId = _group?.Id;
        _hiddenAt = DateTime.UtcNow;
        ReleaseBackdrop();
        Native.TrimWorkingSet();
    }
}
