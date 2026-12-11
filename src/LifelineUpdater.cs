using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skua.Core.Interfaces;
using Skua.Core.Models;

namespace Lifeline;

internal enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NoDownloadAsset,
    Failed,
}

internal sealed class UpdateCheckResult
{
    public UpdateCheckStatus Status { get; init; }
    public string CurrentVersion { get; init; } = "";
    public string LatestVersion { get; init; } = "";
    public string DownloadUrl { get; init; } = "";
    public string? Error { get; init; }
}

internal static class LifelineUpdater
{
    private const string GithubApiUrl = "https://api.github.com/repos/idragknight/Lifeline/releases/latest";

    public class GithubRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
        [JsonPropertyName("assets")] public List<GithubAsset> Assets { get; set; } = new();
    }

    public class GithubAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string DownloadUrl { get; set; } = "";
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(string currentVersion)
    {
        string current = CleanVersion(currentVersion);
        try
        {
            using HttpClient client = new();
            client.DefaultRequestHeaders.Add("User-Agent", "Lifeline-Plugin");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string json = await client.GetStringAsync(GithubApiUrl, timeout.Token);
            var release = JsonSerializer.Deserialize<GithubRelease>(json);

            if (release == null || string.IsNullOrEmpty(release.TagName))
            {
                const string error = "GitHub returned no release tag.";
                LifelineLog.Write("updater", $"Update check failed: {error}");
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Failed,
                    CurrentVersion = current,
                    Error = error,
                };
            }

            string latestVersion = CleanVersion(release.TagName);
            string preferredName = $"Lifeline-v{latestVersion}.zip";
            GithubAsset? asset =
                release.Assets.FirstOrDefault(a => a.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase))
                ?? release.Assets.FirstOrDefault(a =>
                        a.Name.StartsWith("Lifeline", StringComparison.OrdinalIgnoreCase)
                        && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            string downloadUrl = asset?.DownloadUrl ?? "";

            if (!Version.TryParse(latestVersion, out var latest) || !Version.TryParse(current, out var installed))
            {
                string error = $"Could not parse versions (current='{current}', latest='{latestVersion}').";
                LifelineLog.Write("updater", $"Update check failed: {error}");
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Failed,
                    CurrentVersion = current,
                    LatestVersion = latestVersion,
                    Error = error,
                };
            }

            if (latest <= installed)
            {
                LifelineLog.Write("updater",
                    $"Update check: current={current}, latest={latestVersion}; up to date.");
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.UpToDate,
                    CurrentVersion = current,
                    LatestVersion = latestVersion,
                };
            }

            if (string.IsNullOrEmpty(downloadUrl))
            {
                string assets = release.Assets.Count == 0
                    ? "none"
                    : string.Join(", ", release.Assets.Select(a => a.Name));
                LifelineLog.Write("updater",
                    $"Update check: current={current}, latest={latestVersion}; no compatible zip asset (assets: {assets}).");
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.NoDownloadAsset,
                    CurrentVersion = current,
                    LatestVersion = latestVersion,
                };
            }

            LifelineLog.Write("updater",
                $"Update check: current={current}, latest={latestVersion}; asset={asset!.Name}.");
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.UpdateAvailable,
                CurrentVersion = current,
                LatestVersion = latestVersion,
                DownloadUrl = downloadUrl,
            };
        }
        catch (Exception ex)
        {
            LifelineLog.Write("updater", $"Update check failed: {ex.Message}");
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.Failed,
                CurrentVersion = current,
                Error = ex.Message,
            };
        }
    }

    private static string CleanVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string cleaned = value.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V')) cleaned = cleaned[1..];
        int metadata = cleaned.IndexOf('+');
        if (metadata >= 0) cleaned = cleaned[..metadata];
        return cleaned.Trim();
    }

    public static async Task<bool> DownloadAndTriggerUpdateAsync(string downloadUrl, Action<string> log, RestartTheme? theme = null)
    {
        return await DownloadAndRequestUpdateAsync(downloadUrl, log, theme);
    }

    public static async Task<bool> DownloadAndRequestUpdateAsync(string downloadUrl, Action<string> log, RestartTheme? theme = null)
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string stagingDir = Path.Combine(appData, "VibeSkua", "lifeline",
                "update_staging_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(stagingDir);

            log("Downloading update from GitHub...");
            using HttpClient client = new();
            client.DefaultRequestHeaders.Add("User-Agent", "Lifeline-Plugin");
            byte[] zipData = await client.GetByteArrayAsync(downloadUrl);
            string zipPath = Path.Combine(stagingDir, "Lifeline.zip");
            File.WriteAllBytes(zipPath, zipData);

            log("Extracting files...");
            ZipFile.ExtractToDirectory(zipPath, stagingDir, true);
            File.Delete(zipPath);

            if (!VerifyManifest(stagingDir, log))
            {
                try { Directory.Delete(stagingDir, true); } catch { }
                return false;
            }

            log("Writing update request...");
            var bot = IScriptInterface.Instance;
            string[] args = RestartRequestWriter.StripHostArgs(Environment.GetCommandLineArgs().Skip(1));
            var req = new RestartRequest
            {
                Action = "update",
                Pid = Environment.ProcessId,
                Username = bot?.Player?.Username ?? "unknown",
                Exe = Environment.ProcessPath ?? "",
                Args = args,
                Reason = "User triggered auto-update",
                LoadedScript = bot?.Manager?.LoadedScript,
                ScriptWasRunning = bot?.Manager?.ScriptRunning ?? false,
                StagingDir = stagingDir,
                Theme = theme,
                WrittenAt = DateTime.UtcNow.ToString("O"),
            };

            string reqDir = Path.Combine(appData, "VibeSkua", "lifeline", "requests");
            Directory.CreateDirectory(reqDir);
            string reqPath = Path.Combine(reqDir, $"update-{Guid.NewGuid():N}.restart.json");
            File.WriteAllText(reqPath, JsonSerializer.Serialize(req, new JsonSerializerOptions { WriteIndented = true }));

            log("Update request written. Helper will apply it.");
            return true;
        }
        catch (Exception ex)
        {
            log($"Quick update preparation failed: {ex.Message}");
            return false;
        }
    }

    private static bool VerifyManifest(string stagingDir, Action<string> log)
    {
        string manifestPath = Path.Combine(stagingDir, "version.json");
        if (!File.Exists(manifestPath))
        {
            log("No version.json in zip — skipping hash verification.");
            return true;
        }

        try
        {
            log("Verifying manifest...");
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!doc.RootElement.TryGetProperty("files", out var filesElement))
            {
                log("version.json has no 'files' property; skipping.");
                return true;
            }

            int verified = 0, failed = 0;
            foreach (var prop in filesElement.EnumerateObject())
            {
                string relPath = prop.Name.Replace('/', Path.DirectorySeparatorChar);
                string fullPath = Path.Combine(stagingDir, relPath);
                string expectedHash = prop.Value.GetString() ?? "";

                if (!File.Exists(fullPath))
                {
                    log($"  MISSING: {relPath}");
                    failed++;
                    continue;
                }

                string actualHash;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(fullPath))
                {
                    actualHash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                }

                if (actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                    verified++;
                else
                {
                    log($"  HASH MISMATCH: {relPath} (expected {expectedHash[..8]}…, got {actualHash[..8]}…)");
                    failed++;
                }
            }

            log($"Manifest: {verified} verified, {failed} failed.");
            if (failed > 0)
            {
                log("Aborting update due to hash mismatches.");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            log($"Manifest verification error: {ex.Message} (continuing without verification).");
            return true;
        }
    }
}
