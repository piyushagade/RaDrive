using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RaDrive.Models;

namespace RaDrive.Services;

public sealed class DriveEngineService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsService _settings;
    private readonly ConcurrentDictionary<string, int> _mountPids = new();
    private readonly List<ActivityLogEntry> _activityLog = new();
    private readonly object _logLock = new();

    public event EventHandler? DrivesChanged;
    public event EventHandler? ActivityChanged;

    public DriveEngineService(SettingsService settings)
    {
        _settings = settings;
        AddActivity("RaDrive", "", "Startup", "RaDrive native Windows 11 gateway initialized.", "Info");
    }

    public string DrivesFilePath => Path.Combine(_settings.AppDataDirectory, "drives.json");
    public string RcloneConfigPath => Path.Combine(_settings.AppDataDirectory, "rclone.conf");

    public IReadOnlyList<ActivityLogEntry> GetActivityLog()
    {
        lock (_logLock)
        {
            return _activityLog.ToList();
        }
    }

    public void ClearActivityLog()
    {
        lock (_logLock)
        {
            _activityLog.Clear();
        }
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddActivity(string driveName, string driveLetter, string action, string message, string severity = "Info")
    {
        lock (_logLock)
        {
            _activityLog.Insert(0, new ActivityLogEntry
            {
                Timestamp = DateTimeOffset.Now,
                DriveName = driveName,
                DriveLetter = driveLetter,
                Action = action,
                Message = message,
                Severity = severity
            });
            if (_activityLog.Count > 200)
            {
                _activityLog.RemoveRange(200, _activityLog.Count - 200);
            }
        }
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<DriveItem> GetDrives()
    {
        try
        {
            if (File.Exists(DrivesFilePath))
            {
                var json = File.ReadAllText(DrivesFilePath);
                var drives = JsonSerializer.Deserialize<List<DriveItem>>(json, JsonOptions) ?? new();
                var modified = false;

                foreach (var drive in drives)
                {
                    var letter = drive.Letter.ToUpperInvariant();
                    var rootPath = $"{letter}:\\";
                    var exists = Directory.Exists(rootPath);

                    if (exists)
                    {
                        if (drive.Status != "mounted")
                        {
                            drive.Status = "mounted";
                            drive.StatusMessage = null;
                            modified = true;
                        }

                        var space = GetDiskSpace(letter);
                        if (space is not null &&
                            (drive.Stats.UsedBytes != space.Value.Used || drive.Stats.TotalBytes != space.Value.Total))
                        {
                            drive.Stats.UsedBytes = space.Value.Used;
                            drive.Stats.TotalBytes = space.Value.Total;
                            modified = true;
                        }
                    }
                    else if (drive.Status == "mounted")
                    {
                        drive.Status = "unmounted";
                        drive.Stats.ReadSpeedBps = 0;
                        drive.Stats.WriteSpeedBps = 0;
                        drive.Stats.ActiveTransfers = 0;
                        modified = true;
                    }
                }

                if (modified)
                {
                    PersistDrives(drives);
                }

                return drives;
            }
        }
        catch
        {
            // Ignore malformed file
        }

        return new List<DriveItem>();
    }

    public DriveItem SaveDrive(DriveItem drive)
    {
        var drives = GetDrives();
        var idx = drives.FindIndex(d => d.Id == drive.Id);
        if (idx >= 0)
        {
            drives[idx] = drive;
            AddActivity(drive.Name, drive.Letter, "Updated", $"Saved configuration for {drive.Name} ({drive.Letter}:).", "Info");
        }
        else
        {
            drives.Insert(0, drive);
            AddActivity(drive.Name, drive.Letter, "Added", $"Created new {ProviderCatalog.GetById(drive.Provider).Name} drive on {drive.Letter}:.", "Success");
        }

        PersistDrives(drives);
        DrivesChanged?.Invoke(this, EventArgs.Empty);
        return drive;
    }

    public async Task DeleteDriveAsync(string id)
    {
        var drives = GetDrives();
        var target = drives.FirstOrDefault(d => d.Id == id);
        if (target is not null && target.Status == "mounted")
        {
            try { await UnmountDriveAsync(id); } catch { }
        }

        drives = GetDrives();
        drives.RemoveAll(d => d.Id == id);
        PersistDrives(drives);
        if (target is not null)
        {
            AddActivity(target.Name, target.Letter, "Removed", $"Removed drive {target.Name} ({target.Letter}:).", "Warning");
        }
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<SystemInfo> GetSystemInfoAsync() => Task.Run(() =>
    {
        var occupied = new List<string>();
        var available = new List<string>();

        for (char c = 'A'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            if (Directory.Exists($"{c}:\\"))
            {
                occupied.Add(letter);
            }
            else if (c >= 'D') // Reserve A, B, C from default suggestions unless needed
            {
                available.Add(letter);
            }
        }

        var enginePath = FindEnginePath();
        return new SystemInfo
        {
            OsVersion = $"Windows {Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Minor} (Build {Environment.OSVersion.Version.Build})",
            WebClientServiceRunning = IsWebClientRunning(),
            WinFspAvailable = IsWinFspAvailable(),
            EngineAvailable = enginePath is not null,
            EnginePath = enginePath,
            DriverInstallerAvailable = FindDriverInstallerPath() is not null,
            OccupiedDriveLetters = occupied,
            AvailableDriveLetters = available
        };
    });

    public async Task<TestConnectionResult> TestConnectionAsync(DriveConfig config)
    {
        return await Task.Run(() =>
        {
            var provider = config.Provider ?? string.Empty;

            // 1. Local path check
            if (provider == "local_disk" ||
                (string.IsNullOrEmpty(provider) && !string.IsNullOrWhiteSpace(config.LocalPath) && string.IsNullOrWhiteSpace(config.Server)))
            {
                if (!string.IsNullOrWhiteSpace(config.LocalPath) && Directory.Exists(config.LocalPath))
                {
                    return new TestConnectionResult
                    {
                        Success = true,
                        Message = $"Local directory verified: {config.LocalPath}"
                    };
                }
                return new TestConnectionResult
                {
                    Success = false,
                    Message = $"Local folder does not exist: {config.LocalPath ?? "(empty)"}"
                };
            }

            // 2. Pre-validate required fields for remote providers
            var validationError = ValidateProviderConfig(provider, config);
            if (validationError is not null)
            {
                return new TestConnectionResult { Success = false, Message = validationError };
            }

            // 3. Test via bundled engine / rclone
            var enginePath = FindEnginePath();
            if (enginePath is not null && provider != "local_disk" && !string.IsNullOrWhiteSpace(provider))
            {
                var tempDrive = new DriveItem
                {
                    Id = "temp_test",
                    Name = "Test",
                    Provider = provider,
                    Letter = "Z",
                    Config = config.Clone()
                };

                var confPath = UpdateRcloneConfig(tempDrive, enginePath);
                var remote = GetRcloneRemote(tempDrive);

                var (exitCode, _, stderr) = RunHiddenProcess(
                    enginePath,
                    $"lsf \"{remote}\" --max-depth 1 --config \"{confPath}\" --contimeout 5s --timeout 8s",
                    timeoutMs: 15000);

                if (exitCode != 0)
                {
                    return new TestConnectionResult
                    {
                        Success = false,
                        Message = ParseRcloneError(stderr)
                    };
                }

                return new TestConnectionResult
                {
                    Success = true,
                    Message = $"{ProviderCatalog.GetById(provider).Name} verified & authenticated successfully."
                };
            }

            // 3. Fallback TCP SSH banner check for SFTP
            if (provider == "sftp" || config.Port == 22)
            {
                if (string.IsNullOrWhiteSpace(config.Server))
                {
                    return new TestConnectionResult { Success = false, Message = "Please enter an SFTP host address." };
                }

                var port = config.Port ?? 22;
                try
                {
                    using var client = new TcpClient();
                    var connectTask = client.ConnectAsync(config.Server, port);
                    if (!connectTask.Wait(TimeSpan.FromSeconds(5)))
                    {
                        return new TestConnectionResult { Success = false, Message = $"Connection timed out to {config.Server}:{port}." };
                    }

                    using var stream = client.GetStream();
                    stream.ReadTimeout = 5000;
                    var buffer = new byte[512];
                    var read = stream.Read(buffer, 0, buffer.Length);
                    var banner = Encoding.UTF8.GetString(buffer, 0, read);

                    if (!banner.StartsWith("SSH-", StringComparison.Ordinal))
                    {
                        return new TestConnectionResult { Success = false, Message = $"Port {port} is not an SSH/SFTP server." };
                    }

                    var firstLine = banner.Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "SSH";
                    return new TestConnectionResult
                    {
                        Success = true,
                        Message = $"SSH/SFTP server verified: {config.Server} ({firstLine.Trim()})"
                    };
                }
                catch (Exception ex)
                {
                    return new TestConnectionResult { Success = false, Message = $"Could not connect to {config.Server}:{port}: {ex.Message}" };
                }
            }

            return new TestConnectionResult
            {
                Success = true,
                Message = "Connection parameters look valid."
            };
        });
    }

    public async Task<(bool Success, string Message, DriveItem? Drive)> MountDriveAsync(string id)
    {
        return await Task.Run(async () =>
        {
            var drives = GetDrives();
            var idx = drives.FindIndex(d => d.Id == id);
            if (idx < 0) return (false, "Drive not found.", (DriveItem?)null);

            var drive = drives[idx];
            var letter = drive.Letter.ToUpperInvariant();
            var letterColon = $"{letter}:";
            var drivePath = $"{letter}:\\";

            // Verify credentials first for remote servers
            if (drive.Provider != "local_disk")
            {
                var testCfg = drive.Config.Clone();
                testCfg.Provider = drive.Provider;
                var testRes = await TestConnectionAsync(testCfg);
                if (!testRes.Success)
                {
                    SetDriveError(drives, idx, testRes.Message);
                    AddActivity(drive.Name, letter, "Mount Failed", testRes.Message, "Error");
                    return (false, testRes.Message, drives[idx]);
                }
            }

            _mountPids.TryRemove(drive.Id, out _);
            KillMountProcessForDrive(letter);

            // 1. Local Disk via subst
            if (drive.Provider == "local_disk" || !string.IsNullOrWhiteSpace(drive.Config.LocalPath))
            {
                var targetPath = string.IsNullOrWhiteSpace(drive.Config.LocalPath) ? "C:\\" : drive.Config.LocalPath;
                if (!Directory.Exists(targetPath))
                {
                    var err = $"Directory path does not exist: {targetPath}";
                    SetDriveError(drives, idx, err);
                    AddActivity(drive.Name, letter, "Mount Failed", err, "Error");
                    return (false, err, drives[idx]);
                }

                var (code, stdout, stderr) = RunHiddenProcess("subst", $"{letterColon} \"{targetPath}\"");
                if (code != 0)
                {
                    var err = $"subst error: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}";
                    SetDriveError(drives, idx, err);
                    AddActivity(drive.Name, letter, "Mount Failed", err, "Error");
                    return (false, err, drives[idx]);
                }
            }
            else if (FindEnginePath() is { } enginePath)
            {
                // 2. Virtual Mount with Bundled Engine + WinFsp
                if (!IsWinFspAvailable())
                {
                    const string err = "WinFsp virtual disk driver is required. Install it from Settings to mount cloud drives.";
                    SetDriveError(drives, idx, err);
                    AddActivity(drive.Name, letter, "Mount Failed", err, "Warning");
                    return (false, err, drives[idx]);
                }

                var confPath = UpdateRcloneConfig(drive, enginePath);
                var remote = GetRcloneRemote(drive);
                var logFile = Path.Combine(_settings.AppDataDirectory, $"rclone_{drive.Id}.log");

                var finalPid = 0;
                var lastError = string.Empty;

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try { if (File.Exists(logFile)) File.Delete(logFile); } catch { }

                    var args = new StringBuilder();
                    args.Append($"mount \"{remote}\" {letterColon} ");
                    args.Append($"--config \"{confPath}\" ");
                    args.Append($"--volname \"{drive.Name}\" ");
                    args.Append("--vfs-cache-mode full --links ");
                    args.Append($"--cache-dir \"{_settings.Current.CacheDirectory}\" ");
                    args.Append($"--vfs-cache-max-size {_settings.Current.MaxCacheSizeGb}G ");
                    args.Append($"--log-file \"{logFile}\" --log-level NOTICE ");

                    if (drive.ReadOnly)
                    {
                        args.Append("--read-only ");
                    }

                    if (_settings.Current.DownloadBandwidthLimitKbps > 0 || _settings.Current.UploadBandwidthLimitKbps > 0)
                    {
                        var dl = _settings.Current.DownloadBandwidthLimitKbps > 0 ? $"{_settings.Current.DownloadBandwidthLimitKbps}k" : "off";
                        var ul = _settings.Current.UploadBandwidthLimitKbps > 0 ? $"{_settings.Current.UploadBandwidthLimitKbps}k" : "off";
                        args.Append($"--bwlimit {ul}:{dl} ");
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = enginePath,
                        Arguments = args.ToString(),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };

                    Process? proc;
                    try
                    {
                        proc = Process.Start(psi);
                    }
                    catch (Exception ex)
                    {
                        lastError = $"Failed to spawn RaDrive engine: {ex.Message}";
                        break;
                    }

                    if (proc is null)
                    {
                        lastError = "Failed to start RaDrive engine process.";
                        break;
                    }

                    var mountedOk = false;
                    for (int i = 0; i < 40; i++)
                    {
                        Thread.Sleep(200);
                        if (Directory.Exists(drivePath))
                        {
                            mountedOk = true;
                            break;
                        }
                        if (proc.HasExited) break;
                    }

                    if (mountedOk)
                    {
                        finalPid = proc.Id;
                        break;
                    }

                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }

                    var logText = File.Exists(logFile) ? File.ReadAllText(logFile) : string.Empty;
                    lastError = !string.IsNullOrWhiteSpace(logText)
                        ? ParseRcloneError(logText)
                        : $"Drive letter {letterColon} was not created by the RaDrive Engine. Check credentials and server status.";

                    if (attempt == 0) Thread.Sleep(800);
                }

                if (finalPid == 0)
                {
                    SetDriveError(drives, idx, lastError);
                    AddActivity(drive.Name, letter, "Mount Failed", lastError, "Error");
                    return (false, lastError, drives[idx]);
                }

                _mountPids[drive.Id] = finalPid;
            }
            else if (drive.Provider is "webdav" or "nextcloud")
            {
                // 3. Fallback native WebDAV via net use
                var proto = (drive.Config.UseSsl ?? true) ? "https" : "http";
                var server = string.IsNullOrWhiteSpace(drive.Config.Server) ? "localhost" : drive.Config.Server;
                var portStr = drive.Config.Port.HasValue ? $":{drive.Config.Port.Value}" : "";
                var remotePath = drive.Config.RemotePath ?? "";
                var url = $"{proto}://{server}{portStr}{remotePath}";

                var netArgs = new StringBuilder($"use {letterColon} \"{url}\"");
                if (!string.IsNullOrEmpty(drive.Config.Password))
                {
                    netArgs.Append($" \"{drive.Config.Password}\"");
                }
                if (!string.IsNullOrEmpty(drive.Config.Username))
                {
                    netArgs.Append($" /user:\"{drive.Config.Username}\"");
                }
                netArgs.Append(" /persistent:no");

                var (code, stdout, stderr) = RunHiddenProcess("net", netArgs.ToString());
                if (code != 0)
                {
                    var err = $"Windows net use error: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}";
                    SetDriveError(drives, idx, err);
                    AddActivity(drive.Name, letter, "Mount Failed", err, "Error");
                    return (false, err, drives[idx]);
                }
            }
            else
            {
                const string err = "RaDrive Engine (rclone) or WinFsp driver is required for this provider. Check Settings.";
                SetDriveError(drives, idx, err);
                AddActivity(drive.Name, letter, "Mount Failed", err, "Warning");
                return (false, err, drives[idx]);
            }

            if (!Directory.Exists(drivePath))
            {
                var err = $"Drive letter {letterColon} was not created by the system.";
                SetDriveError(drives, idx, err);
                AddActivity(drive.Name, letter, "Mount Failed", err, "Error");
                return (false, err, drives[idx]);
            }

            drive.Status = "mounted";
            drive.StatusMessage = null;
            drive.LastMountedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            for (int i = 0; i < 5; i++)
            {
                var space = GetDiskSpace(letter);
                if (space is not null)
                {
                    drive.Stats.UsedBytes = space.Value.Used;
                    drive.Stats.TotalBytes = space.Value.Total;
                    break;
                }
                Thread.Sleep(200);
            }

            drives[idx] = drive;
            PersistDrives(drives);
            AddActivity(drive.Name, letter, "Mounted", $"Mounted {drive.Name} as {letter}:\\.", "Success");
            DrivesChanged?.Invoke(this, EventArgs.Empty);
            return (true, $"Mounted {drive.Name} as {letter}:\\", drive);
        });
    }

    public async Task<(bool Success, string Message, DriveItem? Drive)> UnmountDriveAsync(string id)
    {
        return await Task.Run(() =>
        {
            var drives = GetDrives();
            var idx = drives.FindIndex(d => d.Id == id);
            if (idx < 0) return (false, "Drive not found.", (DriveItem?)null);

            var drive = drives[idx];
            var letter = drive.Letter.ToUpperInvariant();
            var drivePath = $"{letter}:\\";

            if (_mountPids.TryRemove(drive.Id, out var pid))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    p.Kill(entireProcessTree: true);
                }
                catch { }
            }

            KillMountProcessForDrive(letter);

            for (int i = 0; i < 15; i++)
            {
                if (!Directory.Exists(drivePath)) break;
                Thread.Sleep(200);
            }

            if (Directory.Exists(drivePath))
            {
                KillMountProcessForDrive(letter);
            }

            drive.Status = "unmounted";
            drive.StatusMessage = null;
            drive.Stats.ReadSpeedBps = 0;
            drive.Stats.WriteSpeedBps = 0;
            drive.Stats.ActiveTransfers = 0;

            drives[idx] = drive;
            PersistDrives(drives);
            AddActivity(drive.Name, letter, "Unmounted", $"Disconnected {drive.Name} ({letter}:).", "Info");
            DrivesChanged?.Invoke(this, EventArgs.Empty);
            return (true, $"Unmounted {drive.Name} ({letter}:)", drive);
        });
    }

    public void OpenInExplorer(string letter)
    {
        var target = $"{letter.ToUpperInvariant()}:\\";
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = target,
            UseShellExecute = true
        });
    }

    public async Task<(bool Success, string Message)> InstallWinFspDriverAsync()
    {
        return await Task.Run(() =>
        {
            var msiPath = FindDriverInstallerPath();
            if (msiPath is null)
            {
                return (false, "Driver installer package (winfsp-installer.msi) was not found.");
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "msiexec",
                    Arguments = $"/i \"{msiPath}\" /passive /norestart",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit();
                if (proc is not null && proc.ExitCode == 0)
                {
                    AddActivity("WinFsp", "", "Driver Installed", "WinFsp virtual filesystem driver installed successfully.", "Success");
                    return (true, "WinFsp virtual disk driver installed successfully.");
                }
                return (false, $"Driver installer exited with code {proc?.ExitCode}.");
            }
            catch (Exception ex)
            {
                return (false, $"Failed to launch driver installer: {ex.Message}");
            }
        });
    }

    public Task<List<LockedFileItem>> ScanOfficeFileLocksAsync() => Task.Run(() =>
    {
        var locks = new List<LockedFileItem>();
        var drives = GetDrives().Where(d => d.Status == "mounted" && d.FileLock).ToList();

        foreach (var drive in drives)
        {
            var root = $"{drive.Letter.ToUpperInvariant()}:\\";
            if (!Directory.Exists(root)) continue;

            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 3,
                    AttributesToSkip = FileAttributes.System
                };

                foreach (var file in Directory.EnumerateFiles(root, "~$*", options).Take(20))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        var ext = fi.Extension.ToLowerInvariant();
                        var appName = ext switch
                        {
                            ".docx" or ".doc" => "WINWORD.EXE",
                            ".xlsx" or ".xls" => "EXCEL.EXE",
                            ".pptx" or ".ppt" => "POWERPNT.EXE",
                            _ => "Office / LibreOffice"
                        };

                        locks.Add(new LockedFileItem
                        {
                            DriveLetter = drive.Letter.ToUpperInvariant(),
                            DriveName = drive.Name,
                            FilePath = file,
                            LockedBy = appName,
                            LockedAt = fi.LastWriteTime,
                            SizeBytes = (ulong)Math.Max(0, fi.Length)
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        return locks;
    });

    public async Task DisconnectAllMountedAsync()
    {
        var mounted = GetDrives().Where(d => d.Status == "mounted").ToList();
        foreach (var d in mounted)
        {
            await UnmountDriveAsync(d.Id);
        }
    }

    public string? FindEnginePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "engine", "radrive-engine.exe"),
            Path.Combine(baseDir, "radrive-engine.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "engine", "radrive-engine.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "engine", "radrive-engine.exe")),
            Path.Combine(Directory.GetCurrentDirectory(), "RaDrive.WinUI", "engine", "radrive-engine.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "rclone.exe")
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        var (code, stdout, _) = RunHiddenProcess("where.exe", "rclone");
        if (code == 0)
        {
            var first = stdout.Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(first) && File.Exists(first)) return first;
        }

        return null;
    }

    public string? FindDriverInstallerPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "engine", "winfsp-installer.msi"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "engine", "winfsp-installer.msi")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "engine", "winfsp-installer.msi")),
            Path.Combine(Directory.GetCurrentDirectory(), "RaDrive.WinUI", "engine", "winfsp-installer.msi")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool IsWinFspAvailable() =>
        Directory.Exists(@"C:\Program Files (x86)\WinFsp") ||
        Directory.Exists(@"C:\Program Files\WinFsp");

    public static bool IsWebClientRunning()
    {
        var (code, stdout, _) = RunHiddenProcess("sc.exe", "query WebClient");
        return code == 0 && stdout.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private void SetDriveError(List<DriveItem> drives, int idx, string errorMessage)
    {
        drives[idx].Status = "error";
        drives[idx].StatusMessage = errorMessage;
        PersistDrives(drives);
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PersistDrives(List<DriveItem> drives)
    {
        try
        {
            Directory.CreateDirectory(_settings.AppDataDirectory);
            File.WriteAllText(DrivesFilePath, JsonSerializer.Serialize(drives, JsonOptions));
        }
        catch { }
    }

    public async Task<(bool Success, string? TokenJson, string Message)> AuthorizeProviderAsync(
        string providerId,
        string? clientId = null,
        string? clientSecret = null,
        CancellationToken cancellationToken = default)
    {
        var backend = ProviderCatalog.GetRcloneAuthorizeBackend(providerId);
        if (backend is null)
        {
            return (false, null, "This provider does not use browser OAuth authorization.");
        }

        var enginePath = FindEnginePath();
        if (enginePath is null)
        {
            return (false, null, "RaDrive engine (radrive-engine.exe) was not found.");
        }

        // Ensure no stale authorize process is holding port 53682
        var killAuthPs = "Get-CimInstance Win32_Process | Where-Object { ($_.Name -eq 'radrive-engine.exe' -or $_.Name -eq 'rclone.exe') -and $_.CommandLine -like '*authorize*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }";
        RunHiddenProcess("powershell", $"-NoProfile -Command \"{killAuthPs}\"", timeoutMs: 4000);

        var templatePath = EnsureOAuthTemplateFile();

        var args = new StringBuilder($"authorize \"{backend}\"");
        if (!string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret))
        {
            args.Append($" \"{clientId.Trim().Replace("\"", "\\\"")}\" \"{clientSecret.Trim().Replace("\"", "\\\"")}\"");
        }
        args.Append($" --auth-no-open-browser --template \"{templatePath}\" -vv");

        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = enginePath,
            Arguments = args.ToString(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            return (false, null, $"Failed to start OAuth sign-in: {ex.Message}");
        }

        using var reg = cancellationToken.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        try
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrBuilder = new StringBuilder();
            var browserOpened = 0;
            var fallbackServerStarted = 0;
            var probedLocalAuth = false;

            var stderrTask = Task.Run(async () =>
            {
                while (await proc.StandardError.ReadLineAsync(cancellationToken) is { } line)
                {
                    stderrBuilder.AppendLine(line);

                    // Trigger rclone's /auth endpoint silently so rclone logs the real provider OAuth URL.
                    // This bypasses rclone v1.75.1 resetting the browser connection on /auth for Drive & OneDrive.
                    if (!probedLocalAuth && line.Contains("http://127.0.0.1:53682/auth?", StringComparison.OrdinalIgnoreCase))
                    {
                        var idx = line.IndexOf("http://127.0.0.1:53682/auth?", StringComparison.OrdinalIgnoreCase);
                        var localUrl = line[idx..].Trim().TrimEnd('"', '\'');
                        probedLocalAuth = true;
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                                using var probeClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
                                using var resp = await probeClient.GetAsync(localUrl, cancellationToken);
                                var loc = resp.Headers.Location?.ToString();
                                if (!string.IsNullOrWhiteSpace(loc) && Interlocked.Exchange(ref browserOpened, 1) == 0)
                                {
                                    OpenUrlInBrowser(loc);
                                }
                            }
                            catch
                            {
                                // Expected when rclone resets /auth; we will open the URL from the debug log line below.
                            }
                        }, cancellationToken);
                    }

                    const string redirectMarker = "Redirecting browser to: ";
                    if (Volatile.Read(ref browserOpened) == 0 && line.Contains(redirectMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        var rIdx = line.IndexOf(redirectMarker, StringComparison.OrdinalIgnoreCase) + redirectMarker.Length;
                        var targetUrl = line[rIdx..].Trim();
                        if ((targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                             targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
                            Interlocked.Exchange(ref browserOpened, 1) == 0)
                        {
                            OpenUrlInBrowser(targetUrl);
                        }
                    }

                    if ((line.Contains("Closing auth server", StringComparison.OrdinalIgnoreCase) ||
                         line.Contains("Received GET request on auth server to \"/?", StringComparison.OrdinalIgnoreCase)) &&
                        Interlocked.Exchange(ref fallbackServerStarted, 1) == 0)
                    {
                        // Grab port 53682 immediately once rclone releases it so browser retries see a clean success page.
                        _ = Task.Factory.StartNew(
                            () => ServeTransientOAuthSuccessPage(),
                            TaskCreationOptions.LongRunning);
                    }
                }
            }, cancellationToken);

            await proc.WaitForExitAsync(cancellationToken);
            var stdout = await stdoutTask;
            await stderrTask;
            var stderr = stderrBuilder.ToString();

            var token = ExtractAuthorizedToken(stdout) ?? ExtractAuthorizedToken(stderr);

            if (!string.IsNullOrWhiteSpace(token))
            {
                return (true, token, "Authorized successfully.");
            }

            if (proc.ExitCode != 0)
            {
                var errMsg = ParseRcloneError(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
                return (false, null, errMsg);
            }

            return (false, null, "Sign-in completed, but no OAuth token was returned.");
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return (false, null, "Sign-in cancelled.");
        }
        catch (Exception ex)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return (false, null, $"OAuth error: {ex.Message}");
        }
    }

    private static void OpenUrlInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private static string BuildOAuthSuccessHtml()
    {
        var logoImgHtml = string.Empty;
        try
        {
            var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "logo-128.png");
            if (File.Exists(logoPath))
            {
                var b64 = Convert.ToBase64String(File.ReadAllBytes(logoPath));
                logoImgHtml = $"<img class=\"logo\" src=\"data:image/png;base64,{b64}\" alt=\"RaDrive\" />";
            }
        }
        catch { }

        var badgeHtml = string.IsNullOrEmpty(logoImgHtml)
            ? "<div class=\"icon-only\">&#10003;</div>"
            : $"<div class=\"brand-wrap\">{logoImgHtml}<span class=\"check-badge\">&#10003;</span></div>";

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>RaDrive — Authorization Complete</title>
<style>
  body { margin:0; font-family:'Segoe UI',system-ui,sans-serif; background:#141417; color:#f4f4f6; display:flex; align-items:center; justify-content:center; min-height:100vh; }
  .card { background:#1e1e24; border:1px solid #2e2e38; border-radius:14px; padding:36px 42px; max-width:420px; text-align:center; box-shadow:0 16px 40px rgba(0,0,0,.45); }
  .brand-wrap { position:relative; display:inline-block; margin-bottom:18px; }
  .logo { width:64px; height:64px; display:block; filter:drop-shadow(0 6px 14px rgba(0,0,0,.35)); }
  .check-badge { position:absolute; right:-6px; bottom:-4px; width:24px; height:24px; border-radius:50%; background:#10b981; color:#0b1410; border:3px solid #1e1e24; display:inline-flex; align-items:center; justify-content:center; font-size:13px; font-weight:700; }
  .icon-only { width:56px; height:56px; border-radius:50%; background:rgba(16,185,129,.16); color:#10b981; display:inline-flex; align-items:center; justify-content:center; font-size:28px; margin-bottom:16px; }
  h1 { margin:0 0 8px; font-size:20px; font-weight:600; }
  p { margin:0; font-size:14px; color:#a1a1aa; line-height:1.5; }
</style>
</head>
<body>
  <div class="card">
    {{badgeHtml}}
    <h1>Authorization Complete</h1>
    <p>Your account is now connected to <strong>RaDrive</strong>.<br/>You can safely close this browser tab and return to the app.</p>
  </div>
</body>
</html>
""";
    }

    private string EnsureOAuthTemplateFile()
    {
        var path = Path.Combine(_settings.AppDataDirectory, "oauth_success.html");
        try
        {
            Directory.CreateDirectory(_settings.AppDataDirectory);
            File.WriteAllText(path, BuildOAuthSuccessHtml(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch { }
        return path;
    }

    private static void ServeTransientOAuthSuccessPage()
    {
        TcpListener? listener = null;
        var bindDeadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < bindDeadline)
        {
            try
            {
                listener = new TcpListener(System.Net.IPAddress.Loopback, 53682);
                listener.Start();
                break;
            }
            catch
            {
                listener = null;
                Thread.Sleep(1);
            }
        }

        if (listener is null) return;

        try
        {
            var bodyBytes = Encoding.UTF8.GetBytes(BuildOAuthSuccessHtml());
            var headerBytes = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");

            var serveDeadline = Environment.TickCount64 + 6000;
            var served = 0;
            while (served < 3 && Environment.TickCount64 < serveDeadline)
            {
                if (!listener.Pending())
                {
                    Thread.Sleep(5);
                    continue;
                }

                using var client = listener.AcceptTcpClient();
                client.ReceiveTimeout = 1000;
                client.SendTimeout = 1000;
                using var stream = client.GetStream();
                var reqBuf = new byte[2048];
                try { _ = stream.Read(reqBuf, 0, reqBuf.Length); } catch { }
                stream.Write(headerBytes, 0, headerBytes.Length);
                stream.Write(bodyBytes, 0, bodyBytes.Length);
                stream.Flush();
                served++;
            }
        }
        catch
        {
            // Timed out or client disconnected
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    public async Task<(bool Success, List<CloudDriveChoice> Drives, string Message)> DiscoverCloudDrivesAsync(
        string providerId,
        string? tokenJson,
        string? siteFilter = null,
        CancellationToken cancellationToken = default)
    {
        var accessToken = ExtractAccessToken(tokenJson);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return (false, new(), "Sign in first to discover available drives.");
        }

        try
        {
            return providerId switch
            {
                "onedrive" or "microsoft_365" => await DiscoverMicrosoftDrivesAsync(accessToken, providerId, cancellationToken),
                "sharepoint" => await DiscoverSharePointLibrariesAsync(accessToken, siteFilter, cancellationToken),
                "google_workspace" => await DiscoverGoogleSharedDrivesAsync(accessToken, cancellationToken),
                _ => (true, new(), "No additional drive selection required.")
            };
        }
        catch (OperationCanceledException)
        {
            return (false, new(), "Discovery cancelled.");
        }
        catch (Exception ex)
        {
            return (false, new(), $"Could not discover drives: {ex.Message}");
        }
    }

    private static async Task<(bool Success, List<CloudDriveChoice> Drives, string Message)> DiscoverMicrosoftDrivesAsync(
        string accessToken,
        string providerId,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me/drives");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            return (false, new(), $"Microsoft Graph returned {(int)resp.StatusCode}. Re-sign in and try again.");
        }

        var choices = new List<CloudDriveChoice>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : "OneDrive";
                var type = item.TryGetProperty("driveType", out var tEl) ? tEl.GetString() : (providerId == "microsoft_365" ? "business" : "personal");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    choices.Add(new CloudDriveChoice
                    {
                        Id = id,
                        DriveType = type,
                        Label = $"{name} ({type})"
                    });
                }
            }
        }

        return choices.Count > 0
            ? (true, choices, $"Found {choices.Count} OneDrive drive(s).")
            : (false, choices, "No OneDrive drives found on this account.");
    }

    private static async Task<(bool Success, List<CloudDriveChoice> Drives, string Message)> DiscoverSharePointLibrariesAsync(
        string accessToken,
        string? siteFilter,
        CancellationToken ct)
    {
        var choices = new List<CloudDriveChoice>();
        var query = string.IsNullOrWhiteSpace(siteFilter) ? "*" : Uri.EscapeDataString(siteFilter.Trim());
        var sitesUrl = $"https://graph.microsoft.com/v1.0/sites?search={query}&$top=15";

        using var sitesReq = new HttpRequestMessage(HttpMethod.Get, sitesUrl);
        sitesReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var sitesResp = await Http.SendAsync(sitesReq, ct);
        var sitesBody = await sitesResp.Content.ReadAsStringAsync(ct);

        if (!sitesResp.IsSuccessStatusCode)
        {
            return (false, new(), $"SharePoint site search returned {(int)sitesResp.StatusCode}. Check permissions and re-sign in.");
        }

        using var sitesDoc = JsonDocument.Parse(sitesBody);
        if (sitesDoc.RootElement.TryGetProperty("value", out var sitesArr) && sitesArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var site in sitesArr.EnumerateArray().Take(10))
            {
                var siteId = site.TryGetProperty("id", out var sidEl) ? sidEl.GetString() : null;
                var siteName = site.TryGetProperty("displayName", out var snEl) ? snEl.GetString()
                    : site.TryGetProperty("name", out var nEl) ? nEl.GetString() : "Site";
                if (string.IsNullOrWhiteSpace(siteId)) continue;

                using var drvReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.microsoft.com/v1.0/sites/{siteId}/drives");
                drvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using var drvResp = await Http.SendAsync(drvReq, ct);
                if (!drvResp.IsSuccessStatusCode) continue;

                var drvBody = await drvResp.Content.ReadAsStringAsync(ct);
                using var drvDoc = JsonDocument.Parse(drvBody);
                if (drvDoc.RootElement.TryGetProperty("value", out var drvArr) && drvArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var drv in drvArr.EnumerateArray())
                    {
                        var id = drv.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        var libName = drv.TryGetProperty("name", out var lnEl) ? lnEl.GetString() : "Documents";
                        var type = drv.TryGetProperty("driveType", out var tEl) ? tEl.GetString() : "documentLibrary";
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            choices.Add(new CloudDriveChoice
                            {
                                Id = id,
                                DriveType = type,
                                Label = $"{siteName} — {libName}"
                            });
                        }
                    }
                }
            }
        }

        return choices.Count > 0
            ? (true, choices, $"Found {choices.Count} SharePoint document librar{(choices.Count == 1 ? "y" : "ies")}.")
            : (false, choices, "No SharePoint document libraries found. Try entering a site keyword in Server / Host.");
    }

    private static async Task<(bool Success, List<CloudDriveChoice> Drives, string Message)> DiscoverGoogleSharedDrivesAsync(
        string accessToken,
        CancellationToken ct)
    {
        var choices = new List<CloudDriveChoice>
        {
            new() { Id = string.Empty, Label = "My Drive (Personal / Default)" }
        };

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/drive/v3/drives?pageSize=50");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            return (true, choices, "Could not list Shared Drives; defaulting to My Drive.");
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("drives", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : "Shared Drive";
                if (!string.IsNullOrWhiteSpace(id))
                {
                    choices.Add(new CloudDriveChoice
                    {
                        Id = id,
                        Label = $"Shared Drive: {name}"
                    });
                }
            }
        }

        return (true, choices, choices.Count > 1
            ? $"Found {choices.Count - 1} Shared Drive(s)."
            : "No Shared Drives found; using My Drive.");
    }

    private static string? ValidateProviderConfig(string provider, DriveConfig config)
    {
        if (string.IsNullOrWhiteSpace(provider) || provider == "local_disk") return null;

        if (ProviderCatalog.IsOAuthProvider(provider))
        {
            if (string.IsNullOrWhiteSpace(config.Token))
            {
                return $"Please sign in to authorize {ProviderCatalog.GetById(provider).Name} first.";
            }
            if (provider is "onedrive" or "microsoft_365" or "sharepoint" && string.IsNullOrWhiteSpace(config.DriveId))
            {
                return $"Please select a {ProviderCatalog.GetById(provider).Name} drive or document library after signing in.";
            }
            return null;
        }

        return provider switch
        {
            "mega" or "yandex" when string.IsNullOrWhiteSpace(config.Username) || string.IsNullOrWhiteSpace(config.Password)
                => $"Please enter both username and password for {ProviderCatalog.GetById(provider).Name}.",
            "azure_blob" when string.IsNullOrWhiteSpace(config.Endpoint) &&
                              (string.IsNullOrWhiteSpace(config.Username) || string.IsNullOrWhiteSpace(config.Password))
                => "Please enter an Azure Storage Account Name & Key, or a SAS URL in Endpoint.",
            "webdav" or "nextcloud" or "synology" or "qnap" or "sftp" or "ftp" when string.IsNullOrWhiteSpace(config.Server)
                => "Please enter a server host address.",
            _ => null
        };
    }

    private static string? ExtractAuthorizedToken(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var startMarker = text.IndexOf("--->", StringComparison.Ordinal);
        var endMarker = text.IndexOf("<---", StringComparison.Ordinal);
        if (startMarker >= 0 && endMarker > startMarker)
        {
            var inner = text[(startMarker + 4)..endMarker].Trim();
            if (inner.StartsWith("{", StringComparison.Ordinal) && inner.EndsWith("}", StringComparison.Ordinal))
            {
                return inner;
            }
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("{", StringComparison.Ordinal) &&
                line.EndsWith("}", StringComparison.Ordinal) &&
                line.Contains("access_token", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }
        }

        return null;
    }

    private static string? ExtractAccessToken(string? tokenJson)
    {
        if (string.IsNullOrWhiteSpace(tokenJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(tokenJson);
            if (doc.RootElement.TryGetProperty("access_token", out var at))
            {
                return at.GetString();
            }
        }
        catch { }
        return null;
    }

    private static DateTimeOffset? ExtractTokenExpiry(string? tokenJson)
    {
        if (string.IsNullOrWhiteSpace(tokenJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(tokenJson);
            if (doc.RootElement.TryGetProperty("expiry", out var exp) &&
                DateTimeOffset.TryParse(exp.GetString(), out var parsed))
            {
                return parsed;
            }
        }
        catch { }
        return null;
    }

    private static string? ExtractExistingTokenFromSection(string sectionText)
    {
        foreach (var rawLine in sectionText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("token =", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("token=", StringComparison.OrdinalIgnoreCase))
            {
                var eq = line.IndexOf('=');
                if (eq >= 0) return line[(eq + 1)..].Trim();
            }
        }
        return null;
    }

    private static string ResolveEffectiveToken(string? configuredToken, string? existingConfToken)
    {
        if (string.IsNullOrWhiteSpace(existingConfToken)) return configuredToken?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(configuredToken)) return existingConfToken.Trim();

        // Preserve rclone's auto-refreshed token when its expiry is newer than the saved copy.
        var confExp = ExtractTokenExpiry(existingConfToken);
        var cfgExp = ExtractTokenExpiry(configuredToken);
        if (confExp.HasValue && cfgExp.HasValue && confExp.Value > cfgExp.Value)
        {
            return existingConfToken.Trim();
        }
        return configuredToken.Trim();
    }

    private string ObscurePassword(string rclonePath, string pass)
    {
        if (string.IsNullOrEmpty(pass)) return string.Empty;
        var (code, stdout, _) = RunHiddenProcess(rclonePath, $"obscure \"{pass.Replace("\"", "\\\"")}\"");
        return code == 0 && !string.IsNullOrWhiteSpace(stdout) ? stdout.Trim() : pass;
    }

    private string UpdateRcloneConfig(DriveItem drive, string rclonePath)
    {
        var content = File.Exists(RcloneConfigPath) ? File.ReadAllText(RcloneConfigPath) : string.Empty;
        var sectionName = $"drive_{drive.Id}";
        var sectionHeader = $"[{sectionName}]";
        string? existingSectionToken = null;

        var start = content.IndexOf(sectionHeader, StringComparison.Ordinal);
        if (start >= 0)
        {
            var next = content.IndexOf("\n[", start + sectionHeader.Length, StringComparison.Ordinal);
            var end = next >= 0 ? next : content.Length;
            existingSectionToken = ExtractExistingTokenFromSection(content[start..end]);
            content = content.Remove(start, end - start);
        }

        var pass = drive.Config.Password ?? string.Empty;
        var needsObscure = drive.Provider is "sftp" or "webdav" or "nextcloud" or "synology" or "qnap" or "ftp" or "mega" or "yandex";
        var obscured = needsObscure ? ObscurePassword(rclonePath, pass) : string.Empty;
        var effectiveToken = ResolveEffectiveToken(drive.Config.Token, existingSectionToken);

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine(sectionHeader);

        switch (drive.Provider)
        {
            case "sftp":
                sb.AppendLine("type = sftp");
                sb.AppendLine($"host = {drive.Config.Server ?? "localhost"}");
                sb.AppendLine($"port = {drive.Config.Port ?? 22}");
                sb.AppendLine($"user = {drive.Config.Username ?? ""}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                sb.AppendLine($"path = {drive.Config.RemotePath ?? "/"}");
                sb.AppendLine("known_hosts_file = none");
                break;

            case "webdav":
            case "nextcloud":
            case "synology":
            case "qnap":
                var proto = (drive.Config.UseSsl ?? true) ? "https" : "http";
                var server = drive.Config.Server ?? "localhost";
                var portStr = drive.Config.Port.HasValue ? $":{drive.Config.Port.Value}" : "";
                var remotePath = drive.Config.RemotePath ?? "/";
                sb.AppendLine("type = webdav");
                sb.AppendLine($"url = {proto}://{server}{portStr}{remotePath}");
                sb.AppendLine($"user = {drive.Config.Username ?? ""}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                if (drive.Provider == "nextcloud") sb.AppendLine("vendor = nextcloud");
                break;

            case "ftp":
                sb.AppendLine("type = ftp");
                sb.AppendLine($"host = {drive.Config.Server ?? "localhost"}");
                sb.AppendLine($"port = {drive.Config.Port ?? 21}");
                sb.AppendLine($"user = {drive.Config.Username ?? "anonymous"}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                break;

            case "s3":
            case "minio":
            case "r2":
            case "wasabi":
            case "b2":
            case "digitalocean":
                sb.AppendLine("type = s3");
                var s3Provider = drive.Provider switch
                {
                    "s3" => "AWS",
                    "minio" => "Minio",
                    "r2" => "Cloudflare",
                    "wasabi" => "Wasabi",
                    "digitalocean" => "DigitalOcean",
                    _ => "Other"
                };
                sb.AppendLine($"provider = {s3Provider}");

                var region = drive.Config.Region?.Trim() ?? string.Empty;
                var endpoint = drive.Config.Endpoint?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(endpoint))
                {
                    if (drive.Provider == "wasabi")
                    {
                        endpoint = string.IsNullOrEmpty(region) || region.Equals("us-east-1", StringComparison.OrdinalIgnoreCase)
                            ? "s3.wasabisys.com"
                            : $"s3.{region}.wasabisys.com";
                    }
                    else if (drive.Provider == "digitalocean")
                    {
                        var doRegion = string.IsNullOrEmpty(region) ? "nyc3" : region;
                        endpoint = $"{doRegion}.digitaloceanspaces.com";
                    }
                }

                if (!string.IsNullOrWhiteSpace(endpoint)) sb.AppendLine($"endpoint = {endpoint}");
                if (!string.IsNullOrWhiteSpace(region)) sb.AppendLine($"region = {region}");
                if (!string.IsNullOrWhiteSpace(drive.Config.Username)) sb.AppendLine($"access_key_id = {drive.Config.Username.Trim()}");
                if (!string.IsNullOrEmpty(pass)) sb.AppendLine($"secret_access_key = {pass}");
                break;

            case "azure_blob":
                sb.AppendLine("type = azureblob");
                var azEndpoint = drive.Config.Endpoint?.Trim() ?? string.Empty;
                if (azEndpoint.Contains("sig=", StringComparison.OrdinalIgnoreCase) || azEndpoint.Contains('?'))
                {
                    sb.AppendLine($"sas_url = {azEndpoint}");
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(drive.Config.Username)) sb.AppendLine($"account = {drive.Config.Username.Trim()}");
                    if (!string.IsNullOrEmpty(pass)) sb.AppendLine($"key = {pass}");
                    if (!string.IsNullOrWhiteSpace(azEndpoint)) sb.AppendLine($"endpoint = {azEndpoint}");
                }
                break;

            case "mega":
                sb.AppendLine("type = mega");
                if (!string.IsNullOrWhiteSpace(drive.Config.Username)) sb.AppendLine($"user = {drive.Config.Username.Trim()}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                break;

            case "yandex":
                sb.AppendLine("type = webdav");
                sb.AppendLine("url = https://webdav.yandex.com");
                sb.AppendLine("vendor = other");
                if (!string.IsNullOrWhiteSpace(drive.Config.Username)) sb.AppendLine($"user = {drive.Config.Username.Trim()}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                break;

            case "google_drive":
            case "google_workspace":
                sb.AppendLine("type = drive");
                sb.AppendLine("scope = drive");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientId)) sb.AppendLine($"client_id = {drive.Config.ClientId.Trim()}");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientSecret)) sb.AppendLine($"client_secret = {drive.Config.ClientSecret.Trim()}");
                if (!string.IsNullOrWhiteSpace(effectiveToken)) sb.AppendLine($"token = {effectiveToken}");
                if (drive.Provider == "google_workspace" && !string.IsNullOrWhiteSpace(drive.Config.TeamDriveId))
                {
                    sb.AppendLine($"team_drive = {drive.Config.TeamDriveId.Trim()}");
                }
                break;

            case "onedrive":
            case "microsoft_365":
            case "sharepoint":
                sb.AppendLine("type = onedrive");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientId)) sb.AppendLine($"client_id = {drive.Config.ClientId.Trim()}");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientSecret)) sb.AppendLine($"client_secret = {drive.Config.ClientSecret.Trim()}");
                if (!string.IsNullOrWhiteSpace(effectiveToken)) sb.AppendLine($"token = {effectiveToken}");
                if (!string.IsNullOrWhiteSpace(drive.Config.DriveId)) sb.AppendLine($"drive_id = {drive.Config.DriveId.Trim()}");
                var defaultDriveType = drive.Provider switch
                {
                    "microsoft_365" => "business",
                    "sharepoint" => "documentLibrary",
                    _ => "personal"
                };
                sb.AppendLine($"drive_type = {(string.IsNullOrWhiteSpace(drive.Config.DriveType) ? defaultDriveType : drive.Config.DriveType.Trim())}");
                break;

            case "dropbox":
                sb.AppendLine("type = dropbox");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientId)) sb.AppendLine($"client_id = {drive.Config.ClientId.Trim()}");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientSecret)) sb.AppendLine($"client_secret = {drive.Config.ClientSecret.Trim()}");
                if (!string.IsNullOrWhiteSpace(effectiveToken)) sb.AppendLine($"token = {effectiveToken}");
                break;

            case "box":
            case "box_business":
                sb.AppendLine("type = box");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientId)) sb.AppendLine($"client_id = {drive.Config.ClientId.Trim()}");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientSecret)) sb.AppendLine($"client_secret = {drive.Config.ClientSecret.Trim()}");
                if (!string.IsNullOrWhiteSpace(effectiveToken)) sb.AppendLine($"token = {effectiveToken}");
                break;

            case "pcloud":
                sb.AppendLine("type = pcloud");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientId)) sb.AppendLine($"client_id = {drive.Config.ClientId.Trim()}");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientSecret)) sb.AppendLine($"client_secret = {drive.Config.ClientSecret.Trim()}");
                if (!string.IsNullOrWhiteSpace(effectiveToken)) sb.AppendLine($"token = {effectiveToken}");
                break;
        }

        content += sb.ToString();
        Directory.CreateDirectory(_settings.AppDataDirectory);
        File.WriteAllText(RcloneConfigPath, content);
        return RcloneConfigPath;
    }

    private static string GetRcloneRemote(DriveItem drive)
    {
        var section = $"drive_{drive.Id}:";
        if (drive.Provider is "s3" or "minio" or "r2" or "wasabi" or "b2" or "digitalocean" or "azure_blob")
        {
            var bucket = drive.Config.Bucket?.Trim('/');
            return string.IsNullOrWhiteSpace(bucket) ? section : $"{section}{bucket}";
        }
        if (drive.Provider is "sftp" or "ftp")
        {
            var path = drive.Config.RemotePath?.Trim();
            return (!string.IsNullOrWhiteSpace(path) && path != "/") ? $"{section}{path}" : section;
        }
        if (drive.Provider == "sharepoint")
        {
            var path = drive.Config.RemotePath?.Trim().TrimStart('/');
            return !string.IsNullOrWhiteSpace(path) ? $"{section}{path}" : section;
        }
        return section;
    }

    private static string ParseRcloneError(string errStr)
    {
        foreach (var line in errStr.Split('\n'))
        {
            var l = line.ToLowerInvariant();
            if (l.Contains("invalid_grant") || l.Contains("token expired") || l.Contains("token has been expired or revoked") ||
                l.Contains("oauth2: cannot fetch token"))
            {
                return "OAuth session expired or revoked. Please sign in again.";
            }
            if (l.Contains("429") || l.Contains("ratelimitexceeded") || l.Contains("userratelimitexceeded") || l.Contains("too many requests"))
            {
                return "Provider rate limit reached (HTTP 429). Wait a moment or configure a custom OAuth Client ID.";
            }
            if (l.Contains("containernotfound") || l.Contains("nosuchbucket") || l.Contains("bucket doesn't exist"))
            {
                return "Bucket or container not found. Check the Bucket / Container name.";
            }
            if (l.Contains("failed to get drive") || l.Contains("drive_id"))
            {
                return "OneDrive / SharePoint drive could not be resolved. Re-sign in and select a drive.";
            }
            if (l.Contains("handshake failed") || l.Contains("unable to authenticate") ||
                l.Contains("unexpected message type 51") || l.Contains("userauth_failure") ||
                l.Contains("bad username or password") || l.Contains("401 unauthorized") ||
                l.Contains("530 login incorrect") || l.Contains("accessdenied") ||
                l.Contains("invalidaccesskeyid") || l.Contains("signaturedoesnotmatch") ||
                l.Contains("authenticationfailed"))
            {
                return "Authentication failed: Invalid credentials or access key.";
            }
            if (l.Contains("no such host") || l.Contains("lookup ") || l.Contains("name or service not known"))
            {
                return "Host not found: Could not resolve hostname. Please check server address.";
            }
            if (l.Contains("unexpected packet in response to channel open"))
            {
                return "SFTP channel busy or session locked by another connection. Please retry in a moment.";
            }
            if (l.Contains("forbidden by its access permissions"))
            {
                return "Connection blocked by local socket policy or firewall.";
            }
            if (l.Contains("connection refused") || l.Contains("connectex:"))
            {
                return "Connection refused: Server is not accepting connections on this port.";
            }
            if (l.Contains("timeout") || l.Contains("timed out"))
            {
                return "Connection timed out: Server did not respond.";
            }
            if (l.Contains("directory not found") || l.Contains("no such file") || l.Contains("404 not found"))
            {
                return "Remote path not found: The specified directory does not exist on the server.";
            }
            if (l.Contains("permission denied"))
            {
                return "Permission denied: Server refused access to the target path.";
            }
        }

        foreach (var line in Enumerable.Reverse(errStr.Split('\n')))
        {
            var trimmed = line.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && !trimmed.Contains("NOTICE: Config file"))
            {
                return trimmed;
            }
        }

        return "Connection failed. Please check server settings and credentials.";
    }

    private static void KillMountProcessForDrive(string driveLetter)
    {
        var letter = driveLetter.ToUpperInvariant();
        var letterColon = $"{letter}:";
        var drivePath = $"{letter}:\\";

        var killPs = $"Get-CimInstance Win32_Process | Where-Object {{ ($_.Name -eq 'radrive-engine.exe' -or $_.Name -eq 'rclone.exe') -and $_.CommandLine -like '*{letterColon}*' }} | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force }}";
        RunHiddenProcess("powershell", $"-NoProfile -Command \"{killPs}\"");
        RunHiddenProcess("subst", $"{letterColon} /d");
        RunHiddenProcess("net", $"use {letterColon} /delete /y");

        try
        {
            WNetCancelConnection2W(drivePath, 1, 1);
            SHChangeNotify(0x00000080, 0x0005, drivePath, IntPtr.Zero);
            SHChangeNotify(0x08000000, 0, null, IntPtr.Zero);
        }
        catch { }
    }

    private static (ulong Used, ulong Total)? GetDiskSpace(string driveLetter)
    {
        try
        {
            var path = $"{driveLetter.ToUpperInvariant()}:\\";
            if (GetDiskFreeSpaceExW(path, out _, out var totalBytes, out var totalFreeBytes) && totalBytes > 0)
            {
                var used = totalBytes >= totalFreeBytes ? totalBytes - totalFreeBytes : 0;
                return (used, totalBytes);
            }
        }
        catch { }
        return null;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunHiddenProcess(string fileName, string arguments, int timeoutMs = 8000)
    {
        try
        {
            using var proc = new Process();
            proc.StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            proc.Start();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, string.Empty, "Process timed out.");
            }

            return (proc.ExitCode, stdoutTask.Result, stderrTask.Result);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    public static string FormatBytes(ulong bytes)
    {
        if (bytes == 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double val = bytes;
        int unit = 0;
        while (val >= 1024 && unit < units.Length - 1)
        {
            val /= 1024;
            unit++;
        }
        return $"{val:0.#} {units[unit]}";
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern uint WNetCancelConnection2W(string lpName, uint dwFlags, int fForce);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, string? dwItem1, IntPtr dwItem2);
}
