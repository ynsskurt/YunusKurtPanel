using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace YNSPanel;

/// <summary>The program's identity: version, where it is published, its links.</summary>
internal static class AppInfo
{
    public const string Repo = "ynsskurt/YunusKurtPanel";
    public const string RepoUrl = "https://github.com/" + Repo;
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string IssuesUrl = RepoUrl + "/issues";
    public const string LicenseUrl = RepoUrl + "/blob/main/LICENSE.md";
    public const string NoticesUrl = RepoUrl + "/blob/main/THIRD-PARTY-NOTICES.md";
    public const string Author = "Yunus Kurt";

    public static Version Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }
    public static string VersionText => $"{Version.Major}.{Version.Minor}.{Version.Build}";

    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); } catch { }
    }
}

/// <summary>
/// "Güncelleştirmeleri denetle": one small request to GitHub's public releases API (no account, no data about the PC
/// sent — only a generic program name as the user agent). If a newer release carries YunusKurtPanel.exe, it is
/// downloaded to a temporary file, its SHA-256 checked against the digest GitHub publishes for it, and started with
/// "--apply-update": the new exe closes this one, puts itself in place and starts again. Settings are kept.
/// Automatic checks (if on): a minute after start, then at most once a day.
/// </summary>
internal static class Updater
{
    public enum State { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

    public static State Current { get; private set; } = State.Idle;
    public static string? LatestVersion { get; private set; }
    public static string? Notes { get; private set; }
    public static int Percent { get; private set; }
    public static string? Error { get; private set; }
    public static DateTime? LastCheck { get; private set; }
    public static event Action? Changed;

    static string? _assetUrl, _assetDigest;
    static long _assetSize;
    static System.Windows.Forms.Timer? _timer;

    static void Set(State s) { Current = s; try { Changed?.Invoke(); } catch { } }

    static HttpClient Client()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"YunusKurtPanel/{AppInfo.VersionText}");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// <summary>Automatic checks while the panel runs (the setting is read each time).</summary>
    public static void StartAuto(AppConfig cfg, Action<string> notify)
    {
        _timer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = 60 * 60_000;   // after the first check: look hourly whether a day has passed
            if (!cfg.AutoUpdateCheck || Current is State.Checking or State.Downloading or State.Installing) return;
            if (cfg.LastUpdateCheck is DateTime last && DateTime.UtcNow - last < TimeSpan.FromDays(1)) return;
            await CheckAsync();
            cfg.LastUpdateCheck = DateTime.UtcNow;
            try { cfg.Save(); } catch { }
            if (Current == State.Available) notify($"Yeni sürüm hazır: {LatestVersion}. Ayarlar → Genel'den güncelleyebilirsiniz.");
        };
        _timer.Start();
    }

    public static async Task CheckAsync()
    {
        if (Current is State.Checking or State.Downloading or State.Installing) return;
        Set(State.Checking);
        try
        {
            using var h = Client();
            using var doc = JsonDocument.Parse(await h.GetStringAsync($"https://api.github.com/repos/{AppInfo.Repo}/releases/latest"));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            Notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
            _assetUrl = null; _assetDigest = null; _assetSize = 0;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(a.GetProperty("name").GetString(), "YunusKurtPanel.exe", StringComparison.OrdinalIgnoreCase)) continue;
                _assetUrl = a.GetProperty("browser_download_url").GetString();
                _assetSize = a.GetProperty("size").GetInt64();
                if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String) _assetDigest = d.GetString();
            }
            LastCheck = DateTime.Now;
            LatestVersion = tag.TrimStart('v', 'V');
            bool newer = Version.TryParse(LatestVersion, out var v) && v > AppInfo.Version && _assetUrl != null;
            Error = null;
            Set(newer ? State.Available : State.UpToDate);
        }
        catch (Exception ex)
        {
            Error = ex is HttpRequestException or TaskCanceledException ? "GitHub'a ulaşılamadı. İnternet bağlantısını kontrol edin." : "Sürüm bilgisi okunamadı.";
            Set(State.Failed);
        }
    }

    /// <summary>Downloads, verifies and starts the new version (which then replaces this one).</summary>
    public static async Task InstallAsync()
    {
        if (Current != State.Available || _assetUrl == null) return;
        Set(State.Downloading);
        string file = Path.Combine(Path.GetTempPath(), $"YunusKurtPanel-{LatestVersion}.exe");
        try
        {
            using (var h = Client())
            using (var resp = await h.GetAsync(_assetUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? _assetSize;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(file);
                var buf = new byte[1 << 16];
                long got = 0; int n, last = -1;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    got += n;
                    int pct = total > 0 ? (int)(got * 100 / total) : 0;
                    if (pct != last) { last = pct; Percent = pct; Set(State.Downloading); }
                }
            }
            if (_assetSize > 0 && new FileInfo(file).Length != _assetSize) throw new InvalidDataException("size");
            if (_assetDigest is string digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                await using var fs = File.OpenRead(file);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                if (!string.Equals(hash, digest[7..], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("hash");
            }
            Set(State.Installing);
            var psi = new ProcessStartInfo(file) { UseShellExecute = false };
            psi.ArgumentList.Add("--apply-update");
            Process.Start(psi)?.Dispose();   // it closes this panel and takes its place
        }
        catch (Exception ex)
        {
            try { File.Delete(file); } catch { }
            Error = ex is InvalidDataException ? "İndirilen dosya doğrulanamadı; güncelleme yapılmadı." : "Güncelleme indirilemedi. İnternet bağlantısını kontrol edin.";
            Set(State.Failed);
        }
    }
}
