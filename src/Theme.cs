using System.Drawing;

namespace YNSPanel;

/// <summary>Colours shared by every window: dark base with the violet → blue accent of the folder icons.</summary>
internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(24, 23, 38);
    public static readonly Color Surface = Color.FromArgb(34, 32, 54);
    public static readonly Color Hover = Color.FromArgb(52, 48, 84);
    public static readonly Color Pressed = Color.FromArgb(70, 62, 120);
    public static readonly Color Border = Color.FromArgb(78, 64, 150);
    public static readonly Color Text = Color.FromArgb(236, 236, 245);
    public static readonly Color SubText = Color.FromArgb(160, 158, 190);
    public static readonly Color Violet = Color.FromArgb(124, 58, 237);
    public static readonly Color Blue = Color.FromArgb(37, 99, 235);

    public static Icon AppIcon { get; } = LoadAppIcon();

    static Icon LoadAppIcon()
    {
        using var s = typeof(Theme).Assembly.GetManifestResourceStream("app.ico");
        return s != null ? new Icon(s) : SystemIcons.Application;
    }

    /// <summary>Dark styling for the standard WinForms controls used in the editor.</summary>
    public static void Apply(Control root)
    {
        root.BackColor = root is Form ? Back : Surface;
        root.ForeColor = Text;
        foreach (Control c in root.Controls)
        {
            switch (c)
            {
                case Button b:
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderColor = Border;
                    b.FlatAppearance.MouseOverBackColor = Hover;
                    b.FlatAppearance.MouseDownBackColor = Pressed;
                    b.BackColor = Surface; b.ForeColor = Text;
                    break;
                case TextBox or ListBox or ListView or NumericUpDown:
                    c.BackColor = Surface; c.ForeColor = Text;
                    if (c is TextBox t) t.BorderStyle = BorderStyle.FixedSingle;
                    if (c is ListBox lb) lb.BorderStyle = BorderStyle.None;
                    break;
                case Label or CheckBox:
                    c.BackColor = Color.Transparent; c.ForeColor = c.Tag as string == "sub" ? SubText : Text;
                    break;
                default:
                    Apply(c);
                    break;
            }
        }
    }
}
