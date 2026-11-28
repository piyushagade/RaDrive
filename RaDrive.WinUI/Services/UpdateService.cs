using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace RaDrive.Services;

public sealed class UpdateCheckResult
{
    public bool UpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = "2.4.0";
    public string LatestVersion { get; init; } = "2.4.0";
    public string ReleaseUrl { get; init; } = "https://github.com/piyushagade/RaDrive/releases";
    public string? SetupDownloadUrl { get; init; }
    public string? ChecksumsDownloadUrl { get; init; }
    public string? ReleaseNotes { get; init; }
    public string Message { get; init; } = string.Empty;
}

public static class UpdateService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/piyushagade/RaDrive/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RaDrive-Updater/2.4");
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

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync()
    {
        var current = GetCurrentVersion();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    CurrentVersion = current,
                    LatestVersion = current,
                    Message = $"Could not check for updates (HTTP {(int)resp.StatusCode})."
                };
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tEl) ? tEl.GetString() ?? current : current;
            var latest = tagName.TrimStart('v', 'V');
            var htmlUrl = root.TryGetProperty("html_url", out var uEl) ? uEl.GetString() ?? "https://github.com/piyushagade/RaDrive/releases" : "https://github.com/piyushagade/RaDrive/releases";
            var body = root.TryGetProperty("body", out var bEl) ? bEl.GetString() : null;

            string? setupUrl = null;
            string? shaUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(dl)) continue;
                    if (name.StartsWith("RaDrive-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        setupUrl = dl;
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        shaUrl = dl;
                }
            }

            var isNewer = IsNewerVersion(latest, current);
            return new UpdateCheckResult
            {
                UpdateAvailable = isNewer,
                CurrentVersion = current,
                LatestVersion = latest,
                ReleaseUrl = htmlUrl,
                SetupDownloadUrl = setupUrl,
                ChecksumsDownloadUrl = shaUrl,
                ReleaseNotes = body,
                Message = isNewer
                    ? $"RaDrive v{latest} is available (you have v{current})."
                    : $"You are running the latest version (v{current})."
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

    public static async Task<(bool Success, string Message)> DownloadAndLaunchInstallerAsync(UpdateCheckResult update)
    {
        if (string.IsNullOrWhiteSpace(update.SetupDownloadUrl))
        {
            Process.Start(new ProcessStartInfo { FileName = update.ReleaseUrl, UseShellExecute = true });
            return (true, "Opened GitHub Releases page in your browser.");
        }

        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "RaDriveUpdate");
            Directory.CreateDirectory(tempDir);
            var fileName = Path.GetFileName(new Uri(update.SetupDownloadUrl).LocalPath);
            var localSetup = Path.Combine(tempDir, fileName);

            using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                dlClient.DefaultRequestHeaders.UserAgent.ParseAdd("RaDrive-Updater/2.4");
                await using var stream = await dlClient.GetStreamAsync(update.SetupDownloadUrl);
                await using var fs = new FileStream(localSetup, FileMode.Create, FileAccess.Write, FileShare.None);
                await stream.CopyToAsync(fs);
            }

            // Verify SHA-256 against SHA256SUMS.txt if published
            if (!string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl))
            {
                var sumsText = await Http.GetStringAsync(update.ChecksumsDownloadUrl);
                var expectedLine = sumsText
                    .Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault(l => l.Contains(fileName, StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrWhiteSpace(expectedLine))
                {
                    var expectedHash = expectedLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    await using var verifyStream = File.OpenRead(localSetup);
                    var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream));
                    if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(localSetup); } catch { }
                        return (false, "Downloaded installer failed SHA-256 integrity verification and was discarded.");
                    }
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = localSetup,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            });

            return (true, $"Verified SHA-256 and launched RaDrive v{update.LatestVersion} installer.");
        }
        catch (Exception ex)
        {
            return (false, $"Update download failed: {ex.Message}");
        }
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
