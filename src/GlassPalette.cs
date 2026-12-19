using System.Drawing;
using Microsoft.Win32;

namespace YNSPanel;

/// <summary>"Buzlu Cam" colours, in a light and a dark variant. Which one is used follows Windows'
/// app theme (or the user's fixed choice).</summary>
internal sealed class GlassPalette
{
    public bool Dark { get; init; }
    public Color Panel { get; init; }      // tint over the blurred backdrop (unused since the solid windows)
    public Color Window { get; init; }     // solid window surface
    public Color Glass { get; init; }      // tint laid over the blurred backdrop (popups)
    public Color Card { get; init; }
    public Color CardBorder { get; init; }
    public Color Text { get; init; }
    public Color Sub { get; init; }
    public Color Accent { get; init; }
    public Color Accent2 { get; init; }
    public Color Track { get; init; }
    public Color Chip { get; init; }
    public Color ChipOn { get; init; }
    /// <summary>Text/glyph colour on accent-filled surfaces: white on deep accents (blue, purple),
    /// near-black on bright ones (orange, teal) where white would be hard to read.</summary>
    public Color OnAccent { get; init; } = Color.White;
    /// <summary>Background of a selected navigation row.</summary>
    public Color NavOn { get; init; }
    public Color Hover { get; init; }
    public Color Danger { get; init; }

    public static readonly GlassPalette Light = new()
    {
        Dark = false,
        Panel = Color.FromArgb(96, 255, 255, 255),
        Window = Color.FromArgb(255, 236, 235, 242),
        // cards are opaque so text on them can use real ClearType; the glass shows around them
        Card = Color.FromArgb(255, 250, 249, 253),
        CardBorder = Color.FromArgb(255, 226, 224, 236),
        Glass = Color.FromArgb(255, 238, 242, 250),
        Text = Color.FromArgb(27, 27, 43),
        Sub = Color.FromArgb(255, 104, 110, 130),
        Accent = Color.FromArgb(0, 122, 255),
        Accent2 = Color.FromArgb(70, 190, 245),
        Track = Color.FromArgb(32, 27, 27, 43),
        Chip = Color.FromArgb(150, 255, 255, 255),
        ChipOn = Color.FromArgb(0, 122, 255),
        Hover = Color.FromArgb(16, 0, 0, 0),        // a faint grey veil: white-on-white hover showed nothing
        Danger = Color.FromArgb(220, 60, 80),
    };

    public static readonly GlassPalette DarkPalette = new()
    {
        Dark = true,
        // "Gece mavisi" (night blue), chosen 2026-12-05
        Panel = Color.FromArgb(92, 22, 20, 34),
        Window = Color.FromArgb(255, 14, 19, 30),
        Card = Color.FromArgb(255, 24, 32, 48),
        CardBorder = Color.FromArgb(255, 40, 52, 74),
        Glass = Color.FromArgb(255, 14, 22, 40),
        Text = Color.FromArgb(236, 242, 252),
        Sub = Color.FromArgb(255, 150, 165, 190),
        Accent = Color.FromArgb(64, 156, 255),
        Accent2 = Color.FromArgb(90, 200, 250),
        Track = Color.FromArgb(32, 255, 255, 255),
        Chip = Color.FromArgb(28, 255, 255, 255),
        ChipOn = Color.FromArgb(64, 156, 255),
        Hover = Color.FromArgb(26, 255, 255, 255),
        Danger = Color.FromArgb(255, 110, 125),
    };

    // ------------------------------------------------------------------ colour palettes (Settings → Tema)
    /// <summary>The chosen palette: "gece" (default), "mor", "grafit", "komur", "espresso".</summary>
    public static string Name = "gece";

    /// <summary>Palettes offered in the settings: id, Turkish name, and its dark surface/accent colours.</summary>
    public static readonly (string Id, string Title, Color Window, Color Card, Color Border, Color Glass, Color Text, Color Sub, Color Accent, Color Accent2)[] Palettes =
    {
        ("gece", "Gece mavisi", Color.FromArgb(14, 19, 30), Color.FromArgb(24, 32, 48), Color.FromArgb(40, 52, 74), Color.FromArgb(14, 22, 40), Color.FromArgb(236, 242, 252), Color.FromArgb(150, 165, 190), Color.FromArgb(64, 156, 255), Color.FromArgb(90, 200, 250)),
        ("grafit", "Grafit", Color.FromArgb(26, 26, 28), Color.FromArgb(40, 40, 43), Color.FromArgb(62, 62, 66), Color.FromArgb(30, 30, 33), Color.FromArgb(245, 245, 247), Color.FromArgb(160, 160, 166), Color.FromArgb(10, 132, 255), Color.FromArgb(100, 210, 255)),
        ("komur", "Kömür siyahı", Color.FromArgb(10, 10, 11), Color.FromArgb(22, 22, 23), Color.FromArgb(46, 46, 48), Color.FromArgb(12, 12, 13), Color.FromArgb(240, 240, 240), Color.FromArgb(150, 150, 150), Color.FromArgb(48, 196, 170), Color.FromArgb(110, 230, 200)),
        ("espresso", "Espresso", Color.FromArgb(30, 25, 22), Color.FromArgb(44, 37, 33), Color.FromArgb(70, 60, 53), Color.FromArgb(36, 28, 24), Color.FromArgb(248, 242, 236), Color.FromArgb(180, 166, 154), Color.FromArgb(255, 166, 40), Color.FromArgb(255, 204, 90)),
        ("mor", "Mor", Color.FromArgb(27, 26, 35), Color.FromArgb(37, 35, 48), Color.FromArgb(58, 56, 72), Color.FromArgb(22, 20, 34), Color.FromArgb(244, 243, 251), Color.FromArgb(168, 166, 184), Color.FromArgb(124, 124, 246), Color.FromArgb(56, 189, 240)),
    };

    static readonly Dictionary<(string, bool), GlassPalette> Built = new();

    static GlassPalette Build(string name, bool dark)
    {
        if (Built.TryGetValue((name, dark), out var hit)) return hit;
        var p = Palettes.FirstOrDefault(x => x.Id == name);
        if (p.Id == null) p = Palettes[0];
        var baseP = dark ? DarkPalette : Light;
        var made = new GlassPalette
        {
            Dark = dark, Panel = baseP.Panel, Track = baseP.Track, Chip = baseP.Chip, Hover = baseP.Hover, Danger = baseP.Danger,
            // the light theme keeps its light surfaces and only takes the palette's accent
            Window = dark ? p.Window : baseP.Window,
            Card = dark ? p.Card : baseP.Card,
            CardBorder = dark ? p.Border : baseP.CardBorder,
            Glass = dark ? p.Glass : baseP.Glass,
            Text = dark ? p.Text : baseP.Text,
            Sub = dark ? p.Sub : baseP.Sub,
            Accent = p.Accent, Accent2 = p.Accent2, ChipOn = p.Accent,
            OnAccent = Contrast(Color.White, p.Accent) >= 2.8 ? Color.White : Color.FromArgb(22, 22, 26),
            // light theme: a soft tint of the accent (white-on-white showed nothing); dark: a light veil
            NavOn = dark ? baseP.Chip : Color.FromArgb(34, p.Accent),
        };
        Built[(name, dark)] = made;
        return made;
    }

    /// <summary>WCAG contrast ratio of two colours (1 … 21).</summary>
    public static double Contrast(Color a, Color b)
    {
        static double Lin(int c) { double s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        double la = Lum(a), lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>"auto" follows Windows' "app mode" (Settings → Personalisation → Colours).</summary>
    public static GlassPalette For(string mode) => mode switch
    {
        "light" => Build(Name, false),
        "dark" => Build(Name, true),
        _ => Build(Name, WindowsAppsDark()),
    };

    public static bool WindowsAppsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return true; }
    }
}
