using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using JeetScreenRecorder.Utils;

namespace JeetScreenRecorder.Updating;

public sealed record UpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string ReleaseNotes,
    string DownloadUrl,
    long SizeBytes,
    bool IsUpdateAvailable);

public sealed class UpdateService
{
    private const string LatestReleaseApi =
        "https://api.github.com/repos/Amarjeet786/JeetScreenRecorder/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("JSRecorder-Updater/1.0");
        return c;
    }

    public static string CurrentVersionString
    {
        get
        {
            var infoVer = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
                return infoVer.Split('+')[0].TrimStart('v');
            return AppInfo.Version;
        }
    }

    public UpdateInfo? Latest { get; private set; }
    public event EventHandler? UpdateAvailable;

    public async Task<UpdateInfo?> CheckForUpdatesAsync()
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            var tag = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
            var notes = root.TryGetProperty("body", out var bEl) ? (bEl.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(notes))
                notes = "• Performance improvements, bug fixes, and latest features.";

            string? zipUrl = null;
            long zipSize = 0;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = a.GetProperty("browser_download_url").GetString();
                        zipSize = a.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var sv) ? sv : 0;
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(zipUrl)) return null;

            var cur = CurrentVersionString;
            bool newer = Version.TryParse(tag, out var vNew) && Version.TryParse(cur, out var vCur)
                ? vNew > vCur
                : !string.Equals(tag, cur, StringComparison.OrdinalIgnoreCase);

            Latest = new UpdateInfo(cur, tag, notes, zipUrl, zipSize, newer);
            if (newer) UpdateAvailable?.Invoke(this, EventArgs.Empty);
            return Latest;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update check failed: {ex.Message}");
            return null;
        }
    }

    public static async Task DownloadAndApplyUpdateAsync(
        UpdateInfo info,
        IProgress<(double Percent, string Status)> progress,
        CancellationToken ct = default)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "JSRecorder_Update_" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(tempRoot);
        var zipPath = Path.Combine(tempRoot, "update.zip");
        var extractDir = Path.Combine(tempRoot, "files");

        progress.Report((0, "Connecting to update server..."));

        using (var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? info.SizeBytes;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zipPath);
            var buf = new byte[81920];
            long read = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                read += n;
                double pct = total > 0 ? Math.Min(95, read * 95.0 / total) : 50;
                progress.Report((pct, $"Downloading update... {read / 1048576.0:0.1} MB"));
            }
        }

        progress.Report((96, "Extracting update files..."));
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        progress.Report((99, "Applying update and restarting..."));
        var appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var exePath = Environment.ProcessPath ?? Path.Combine(appDir, "JeetScreenRecorder.exe");
        var pid = Environment.ProcessId;

        var scriptPath = Path.Combine(tempRoot, "apply_update.ps1");
        var script = $@"
Start-Sleep -Milliseconds 800
try {{ Wait-Process -Id {pid} -Timeout 10 -ErrorAction SilentlyContinue }} catch {{}}
Copy-Item -Path '{extractDir}\*' -Destination '{appDir}\' -Recurse -Force
Start-Process -FilePath '{exePath}'
Start-Sleep -Seconds 2
Remove-Item -Path '{tempRoot}' -Recurse -Force -ErrorAction SilentlyContinue
";
        File.WriteAllText(scriptPath, script);

        bool needsAdmin = !IsDirectoryWritable(appDir);
        Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
        {
            UseShellExecute = needsAdmin,
            Verb = needsAdmin ? "runas" : "",
            CreateNoWindow = !needsAdmin
        });
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
