using System.Drawing;
using System.Drawing.Drawing2D;

namespace YNSPanel;

/// <summary>
/// The tray menu in the panel's own look: the current palette's surface and text (light or dark),
/// rounded Windows 11 corners, a soft rounded highlight, accent-coloured check marks. Colours are read
/// at paint time, so a theme or palette change shows the next time the menu opens.
/// </summary>
internal static class MenuStyle
{
    static GlassPalette P => GlassPalette.For(GlassWindow.ThemeMode);

    public static void Apply(ContextMenuStrip menu)
    {
        menu.Renderer = new Renderer();
        menu.Font = new Font("Segoe UI", 10f);
        menu.ShowImageMargin = true;
        menu.Padding = new Padding(2, 6, 2, 6);
        Hook(menu);
    }

    /// <summary>Runs after the menu's own Opening handlers (which may refill items), so new items get styled too.</summary>
    static void Hook(ToolStripDropDown dd)
    {
        dd.Opening += (_, _) => Style(dd);
        dd.Opened += (_, _) => Round(dd);
    }

    static void Style(ToolStripDropDown dd)
    {
        dd.BackColor = P.Card;
        if (dd.Padding.Top < 6) dd.Padding = new Padding(2, 6, 2, 6);
        foreach (ToolStripItem it in dd.Items)
        {
            if (it is ToolStripSeparator) continue;
            it.Padding = new Padding(4, 5, 4, 5);
            if (it is ToolStripMenuItem mi && mi.DropDown is { } sub && sub.Tag as string != "styled")
            {
                sub.Tag = "styled";
                sub.Font = dd.Font;
                if (sub is ToolStripDropDownMenu m) m.ShowImageMargin = true;
                Hook(sub);
            }
        }
    }

    /// <summary>Windows 11 rounds popup menus when asked (and gives them its soft border and shadow).</summary>
    static void Round(ToolStripDropDown dd)
    {
        if (!dd.IsHandleCreated) return;
        int round = 2; Native.DwmSetWindowAttribute(dd.Handle, 33, ref round, 4);      // DWMWCP_ROUND
        var b = P.CardBorder;
        int border = b.R | (b.G << 8) | (b.B << 16); Native.DwmSetWindowAttribute(dd.Handle, 34, ref border, 4);
        int dark = P.Dark ? 1 : 0; Native.DwmSetWindowAttribute(dd.Handle, 20, ref dark, 4);
    }

    sealed class Renderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(P.Card);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }      // DWM draws the edge
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(5, 1, e.Item.Width - 10, e.Item.Height - 2);
            using var path = RoundRect(r, 7);
            using var b = new SolidBrush(P.Dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(34, P.Accent));
            g.FillPath(b, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? P.Text : P.Sub;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var ir = e.ImageRectangle;
            var r = new RectangleF(ir.X + (ir.Width - 18) / 2f, ir.Y + (ir.Height - 18) / 2f, 18, 18);
            using (var path = RoundRect(r, 5)) using (var b = new SolidBrush(P.Accent)) g.FillPath(b, path);
            using var pen = new Pen(P.OnAccent, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new PointF(r.X + 4.5f, r.Y + 9.5f), new PointF(r.X + 7.8f, r.Y + 12.6f), new PointF(r.X + 13.5f, r.Y + 6f) });
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(P.CardBorder);
            e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = P.Sub;
            base.OnRenderArrow(e);
        }

        static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = radius * 2; var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
    }
}
