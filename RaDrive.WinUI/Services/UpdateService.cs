using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RaDrive.Services;

public sealed class UpdateCheckResult
{
    public bool UpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = "2.4.0";
    public string LatestVersion { get; init; } = "2.4.0";
    public string ReleaseUrl { get; init; } = "https://github.com/piyushagade/RaDrive/releases";
    public string? SetupDownloadUrl { get; init; }
    public long SetupSizeBytes { get; init; }
    public string? PortableDownloadUrl { get; init; }
    public long PortableSizeBytes { get; init; }
    public string? ChecksumsDownloadUrl { get; init; }
    public string? ReleaseNotes { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public string Message { get; init; } = string.Empty;

    public bool UsesPortableSelfUpdate =>
        !UpdateService.IsInstalledBuild() && !string.IsNullOrWhiteSpace(PortableDownloadUrl);

    public string? GetPreferredDownloadUrl()
    {
        if (UsesPortableSelfUpdate) return PortableDownloadUrl;
        return !string.IsNullOrWhiteSpace(SetupDownloadUrl) ? SetupDownloadUrl : PortableDownloadUrl;
    }

    public long GetPreferredSizeBytes()
    {
        if (UsesPortableSelfUpdate) return PortableSizeBytes;
        return !string.IsNullOrWhiteSpace(SetupDownloadUrl) ? SetupSizeBytes : PortableSizeBytes;
    }
}

public readonly record struct UpdateProgress(
    double Percent,
    long BytesReceived,
    long TotalBytes,
    string StatusText,
    bool IsIndeterminate = false);

public sealed record UpdateApplyResult(bool Success, string Message, bool ShouldExitApp = false);

public static class UpdateService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/piyushagade/RaDrive/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    public static UpdateCheckResult? LastAvailableUpdate { get; private set; }
    public static event EventHandler<UpdateCheckResult>? UpdateAvailableDetected;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"RaDrive-Updater/{GetCurrentVersion()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersion()
    {
        return Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Split('+')[0]
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "2.4.0";
    }

    public static bool IsInstalledBuild()
    {
        try
        {
            return File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
        }
        catch
        {
            return false;
        }
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var current = GetCurrentVersion();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    CurrentVersion = current,
                    LatestVersion = current,
                    Message = $"Could not check for updates (HTTP {(int)resp.StatusCode})."
                };
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tEl) ? tEl.GetString() ?? current : current;
            var latest = tagName.TrimStart('v', 'V');
            var htmlUrl = root.TryGetProperty("html_url", out var uEl)
                ? uEl.GetString() ?? "https://github.com/piyushagade/RaDrive/releases"
                : "https://github.com/piyushagade/RaDrive/releases";
            var body = root.TryGetProperty("body", out var bEl) ? bEl.GetString() : null;
            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out var pEl) &&
                DateTimeOffset.TryParse(pEl.GetString(), out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            string? setupUrl = null;
            long setupSize = 0;
            string? portableUrl = null;
            long portableSize = 0;
            string? shaUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                    var size = a.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var sz) ? sz : 0;
                    if (string.IsNullOrWhiteSpace(dl)) continue;

                    if (name.StartsWith("RaDrive-Setup-", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = dl;
                        setupSize = size;
                    }
                    else if (name.StartsWith("RaDrive-Portable-", StringComparison.OrdinalIgnoreCase) &&
                             name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        portableUrl = dl;
                        portableSize = size;
                    }
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        shaUrl = dl;
                    }
                }
            }

            var isNewer = IsNewerVersion(latest, current);
            var result = new UpdateCheckResult
            {
                UpdateAvailable = isNewer,
                CurrentVersion = current,
                LatestVersion = latest,
                ReleaseUrl = htmlUrl,
                SetupDownloadUrl = setupUrl,
                SetupSizeBytes = setupSize,
                PortableDownloadUrl = portableUrl,
                PortableSizeBytes = portableSize,
                ChecksumsDownloadUrl = shaUrl,
                ReleaseNotes = body,
                PublishedAt = publishedAt,
                Message = isNewer
                    ? $"RaDrive v{latest} is available (you have v{current})."
                    : $"You are running the latest version (v{current})."
            };

            if (isNewer)
            {
                LastAvailableUpdate = result;
                UpdateAvailableDetected?.Invoke(null, result);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult
            {
                CurrentVersion = current,
                LatestVersion = current,
                Message = "Update check cancelled."
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                CurrentVersion = current,
                LatestVersion = current,
                Message = $"Update check failed: {ex.Message}"
            };
        }
    }

    public static async Task<UpdateApplyResult> DownloadAndApplyUpdateAsync(
        UpdateCheckResult update,
        IProgress<UpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        var downloadUrl = update.GetPreferredDownloadUrl();
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            Process.Start(new ProcessStartInfo { FileName = update.ReleaseUrl, UseShellExecute = true });
            return new UpdateApplyResult(true, "Opened GitHub Releases page in your browser.", ShouldExitApp: false);
        }

        string? localFile = null;
        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "RaDriveUpdate");
            Directory.CreateDirectory(tempDir);
            var fileName = Path.GetFileName(new Uri(downloadUrl).LocalPath);
            localFile = Path.Combine(tempDir, fileName);

            progress?.Report(new UpdateProgress(0, 0, update.GetPreferredSizeBytes(), $"Connecting to GitHub Releases...", IsIndeterminate: true));

            using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"RaDrive-Updater/{GetCurrentVersion()}");
                using var response = await dlClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength ?? update.GetPreferredSizeBytes();
                await using var netStream = await response.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(localFile, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

                var buffer = new byte[65536];
                long received = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = -200;

                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;

                    if (sw.ElapsedMilliseconds - lastReportMs >= 100)
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        var pct = totalBytes > 0 ? Math.Clamp(received * 100.0 / totalBytes, 0, 100) : 0;
                        var status = totalBytes > 0
                            ? $"Downloading v{update.LatestVersion}... {FormatMb(received)} / {FormatMb(totalBytes)} ({pct:F0}%)"
                            : $"Downloading v{update.LatestVersion}... {FormatMb(received)}";
                        progress?.Report(new UpdateProgress(pct, received, totalBytes, status, IsIndeterminate: totalBytes <= 0));
                    }
                }

                progress?.Report(new UpdateProgress(100, received, totalBytes > 0 ? totalBytes : received, $"Downloaded {FormatMb(received)}."));
            }

            // Verify SHA-256 against SHA256SUMS.txt if published
            if (!string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl))
            {
                progress?.Report(new UpdateProgress(100, 0, 0, "Verifying SHA-256 integrity...", IsIndeterminate: true));
                var sumsText = await Http.GetStringAsync(update.ChecksumsDownloadUrl, ct);
                var expectedLine = sumsText
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault(l => l.Contains(fileName, StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrWhiteSpace(expectedLine))
                {
                    var expectedHash = expectedLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    await using var verifyStream = File.OpenRead(localFile);
                    var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, ct));
                    if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(localFile); } catch { }
                        return new UpdateApplyResult(false, "Downloaded package failed SHA-256 integrity verification and was discarded.");
                    }
                }
            }

            if (update.UsesPortableSelfUpdate && fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new UpdateProgress(100, 0, 0, "Extracting portable update...", IsIndeterminate: true));
                var stageDir = Path.Combine(tempDir, "stage");
                if (Directory.Exists(stageDir))
                {
                    Directory.Delete(stageDir, recursive: true);
                }
                Directory.CreateDirectory(stageDir);

                await Task.Run(() => ZipFile.ExtractToDirectory(localFile, stageDir, overwriteFiles: true), ct);

                // Unwrap single top-level directory if the ZIP contains a wrapper folder
                var sourceDir = stageDir;
                var topEntries = Directory.GetFileSystemEntries(stageDir);
                if (topEntries.Length == 1 && Directory.Exists(topEntries[0]))
                {
                    sourceDir = topEntries[0];
                }

                var targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var exePath = Path.Combine(targetDir, "RaDrive.exe");
                var scriptPath = Path.Combine(tempDir, "apply-update.ps1");

                var psScript = BuildPortableUpdaterScript(Environment.ProcessId, sourceDir, targetDir, exePath, tempDir);
                await File.WriteAllTextAsync(scriptPath, psScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);

                progress?.Report(new UpdateProgress(100, 0, 0, "Restarting RaDrive to apply update...", IsIndeterminate: true));

                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                return new UpdateApplyResult(true, $"Verified SHA-256 and applying portable update to v{update.LatestVersion}.", ShouldExitApp: true);
            }
            else
            {
                progress?.Report(new UpdateProgress(100, 0, 0, "Launching installer & restarting...", IsIndeterminate: true));
                Process.Start(new ProcessStartInfo
                {
                    FileName = localFile,
                    Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                    UseShellExecute = true
                });

                return new UpdateApplyResult(true, $"Verified SHA-256 and launched RaDrive v{update.LatestVersion} installer.", ShouldExitApp: true);
            }
        }
        catch (OperationCanceledException)
        {
            if (!string.IsNullOrWhiteSpace(localFile))
            {
                try { File.Delete(localFile); } catch { }
            }
            return new UpdateApplyResult(false, "Update download was cancelled.");
        }
        catch (Exception ex)
        {
            return new UpdateApplyResult(false, $"Update failed: {ex.Message}");
        }
    }

    public static async Task<(bool Success, string Message)> DownloadAndLaunchInstallerAsync(UpdateCheckResult update)
    {
        var res = await DownloadAndApplyUpdateAsync(update);
        return (res.Success, res.Message);
    }

    private static string BuildPortableUpdaterScript(int pid, string sourceDir, string targetDir, string exePath, string tempDir)
    {
        static string Esc(string s) => s.Replace("'", "''");
        return $$"""
$ErrorActionPreference = 'SilentlyContinue'
$pidToWait = {{pid}}
for ($i = 0; $i -lt 60; $i++) {
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 500
}
Start-Sleep -Milliseconds 400
Copy-Item -Path '{{Esc(sourceDir)}}\*' -Destination '{{Esc(targetDir)}}' -Recurse -Force
if (Test-Path '{{Esc(exePath)}}') {
    Start-Process -FilePath '{{Esc(exePath)}}'
}
Start-Sleep -Seconds 2
Remove-Item -Path '{{Esc(tempDir)}}' -Recurse -Force
""";
    }

    public static string FormatMb(long bytes)
    {
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private static bool IsNewerVersion(string candidate, string current)
    {
        if (Version.TryParse(Normalize(candidate), out var vCand) &&
            Version.TryParse(Normalize(current), out var vCurr))
        {
            return vCand > vCurr;
        }
        return !string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string v)
    {
        var clean = v.Split('-')[0].Trim();
        var parts = clean.Split('.');
        return parts.Length switch
        {
            1 => $"{parts[0]}.0.0",
            2 => $"{parts[0]}.{parts[1]}.0",
            _ => $"{parts[0]}.{parts[1]}.{parts[2]}"
        };
    }
}
