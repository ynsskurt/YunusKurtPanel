namespace YNSPanel;

/// <summary>
/// The panel is one exe. The few parts that Windows needs as files of their own — the taskbar DLL Explorer loads and
/// the Snowhush program — travel inside it and are written out only when first used, into
/// %LOCALAPPDATA%\YunusKurtPanel\bin\&lt;build&gt;. A new build gets a new folder (Explorer may still hold the old DLL), and
/// folders of older builds are removed once nothing uses them.
/// </summary>
internal static class Components
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YunusKurtPanel", "bin");
    static readonly string Build = typeof(Components).Assembly.ManifestModule.ModuleVersionId.ToString("N")[..10];
    static readonly string Dir = Path.Combine(Root, Build);
    static readonly object Gate = new();

    /// <summary>Path of an embedded part ("yktaskbar.dll", "Snowhush/Snowhush.exe"); a part in a subfolder brings that
    /// folder's other files with it (Snowhush's licence files). Null if this build does not carry it.</summary>
    public static string? Get(string relative)
    {
        relative = relative.Replace('\\', '/');
        string target = Path.Combine(Dir, relative.Replace('/', Path.DirectorySeparatorChar));
        lock (Gate)
        {
            if (File.Exists(target)) return target;
            var asm = typeof(Components).Assembly;
            string folder = relative.Contains('/') ? relative[..(relative.LastIndexOf('/') + 1)] : "";
            bool found = false;
            foreach (var res in asm.GetManifestResourceNames())
            {
                if (!res.StartsWith("c/" + folder, StringComparison.Ordinal)) continue;
                string rel = res[2..];
                if (folder.Length == 0 && rel != relative) continue;   // a top-level part comes alone
                string path = Path.Combine(Dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path)) { found |= rel == relative; continue; }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var src = asm.GetManifestResourceStream(res)!;
                    string tmp = path + ".tmp";
                    using (var dst = File.Create(tmp)) src.CopyTo(dst);
                    File.Move(tmp, path, true);
                    found |= rel == relative;
                }
                catch { }
            }
            return found && File.Exists(target) ? target : null;
        }
    }

    /// <summary>This build carries the part (nothing is written).</summary>
    public static bool Has(string relative) => typeof(Components).Assembly.GetManifestResourceInfo("c/" + relative.Replace('\\', '/')) != null;

    /// <summary>Writes an embedded part to a temporary file (the PawnIO installer); the caller deletes it.</summary>
    public static string? ToTemp(string relative)
    {
        try
        {
            using var src = typeof(Components).Assembly.GetManifestResourceStream("c/" + relative);
            if (src == null) return null;
            string path = Path.Combine(Path.GetTempPath(), "YunusKurtPanel-" + Guid.NewGuid().ToString("N")[..8] + "-" + Path.GetFileName(relative));
            using var dst = File.Create(path);
            src.CopyTo(dst);
            return path;
        }
        catch { return null; }
    }

    /// <summary>Removes the folders of older builds (skips what Explorer or a running Snowhush still holds).</summary>
    public static void RemoveOld()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var d in Directory.GetDirectories(Root))
                if (!Path.GetFileName(d).Equals(Build, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(d, true); } catch { }
        }
        catch { }
        // files the multi-file versions kept next to the exe (an update from one of those)
        string own = AppContext.BaseDirectory;
        foreach (var f in new[] { "yktaskbar.dll", "IntelMSR.bin", "YunusKurtPanel.dll", "YunusKurtPanel.pdb", "YunusKurtPanel.deps.json", "YunusKurtPanel.runtimeconfig.json" })
            try { if (File.Exists(Path.Combine(own, f))) File.Delete(Path.Combine(own, f)); } catch { }
        try { if (Directory.Exists(Path.Combine(own, "Snowhush"))) Directory.Delete(Path.Combine(own, "Snowhush"), true); } catch { }
    }
}
