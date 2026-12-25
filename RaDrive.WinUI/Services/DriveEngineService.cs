using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using RaDrive.Models;

namespace RaDrive.Services;

public sealed class DriveEngineService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly HttpClient RcHttp = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsService _settings;
    private readonly ConcurrentDictionary<string, int> _mountPids = new();
    private readonly ConcurrentDictionary<string, int> _mountRcPorts = new();
    private readonly ConcurrentDictionary<string, string> _daemonMountedPoints = new();
    private readonly ConcurrentDictionary<string, byte> _intendedMountedIds = new();
    private readonly ConcurrentDictionary<string, byte> _activeMountOps = new();
    private readonly ConcurrentDictionary<string, (int Attempts, DateTimeOffset NextRetryUtc)> _watchdogBackoff = new();
    private readonly object _daemonLock = new();
    private int _sharedDaemonPid;
    private int _sharedDaemonPort;
    private readonly List<ActivityLogEntry> _activityLog = new();
    private readonly object _logLock = new();
    private readonly object _drivesLock = new();
    private List<DriveItem>? _drivesCache;
    private string? _cachedEnginePath;
    private bool _enginePathChecked;
    private string? _cachedDriverInstallerPath;
    private bool _driverInstallerChecked;
    private SystemInfo? _cachedSystemInfo;
    private DateTimeOffset _systemInfoCachedAt = DateTimeOffset.MinValue;

    public event EventHandler? DrivesChanged;
    public event EventHandler? ActivityChanged;

    public DriveEngineService(SettingsService settings)
    {
        _settings = settings;
        AddActivity("RaDrive", "", "Startup", "RaDrive native Windows 11 gateway initialized.", "Info");
    }

    public string DrivesFilePath => Path.Combine(_settings.AppDataDirectory, "drives.json");
    public string RcloneConfigPath => Path.Combine(_settings.AppDataDirectory, "rclone.conf");
    public string AuditLogPath => Path.Combine(_settings.AppDataDirectory, "audit.log");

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
        try
        {
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} [{severity.ToUpperInvariant()}] {(string.IsNullOrEmpty(driveLetter) ? driveName : $"{driveName} ({driveLetter}:)")} | {action}: {message}";
            File.AppendAllText(AuditLogPath, line + Environment.NewLine);
        }
        catch { }
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Fast, non-blocking in-memory snapshot of configured drives (loads &amp; DPAPI-decrypts from disk once).
    /// Call <see cref="RefreshDriveStatesAsync"/> to probe Windows mount points and disk space off the UI thread.
    /// </summary>
    public List<DriveItem> GetDrives()
    {
        lock (_drivesLock)
        {
            if (_drivesCache is null)
            {
                _drivesCache = LoadDrivesFromDisk();
            }
            return _drivesCache.ToList();
        }
    }

    private List<DriveItem> LoadDrivesFromDisk()
    {
        try
        {
            if (File.Exists(DrivesFilePath))
            {
                var json = File.ReadAllText(DrivesFilePath);
                var drives = JsonSerializer.Deserialize<List<DriveItem>>(json, JsonOptions) ?? new();
                foreach (var drive in drives)
                {
                    UnprotectDriveSecrets(drive);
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

    /// <summary>
    /// Probes live Windows mount status and disk capacity in parallel off the UI thread.
    /// </summary>
    public async Task<List<DriveItem>> RefreshDriveStatesAsync()
    {
        var drives = GetDrives();
        if (drives.Count == 0) return drives;

        var results = await Task.WhenAll(drives.Select(drive => Task.Run(() =>
        {
            if (drive.IsFolderMount)
            {
                var existsFolder = _mountPids.TryGetValue(drive.Id, out var pid) && IsProcessAlive(pid) && Directory.Exists(drive.MountFolderPath);
                return (Drive: drive, Exists: existsFolder, Space: ((ulong Used, ulong Total)?)null);
            }
            var letter = drive.Letter.ToUpperInvariant();
            var exists = Directory.Exists($"{letter}:\\");
            (ulong Used, ulong Total)? space = exists ? GetDiskSpace(letter) : null;
            return (Drive: drive, Exists: exists, Space: space);
        })));

        bool modified = false;
        lock (_drivesLock)
        {
            foreach (var (drive, exists, space) in results)
            {
                if (exists)
                {
                    if (drive.Status != "mounted")
                    {
                        drive.Status = "mounted";
                        drive.StatusMessage = null;
                        modified = true;
                    }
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

            if (modified && _drivesCache is not null)
            {
                PersistDrives(_drivesCache);
            }

            return _drivesCache?.ToList() ?? drives;
        }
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
        if (drive.Status == "mounted")
        {
            ApplyCustomDriveIcon(drive.Letter, drive.CustomIconPath);
        }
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

    public Task<SystemInfo> GetSystemInfoAsync(bool forceRefresh = false) => Task.Run(() =>
    {
        if (!forceRefresh && _cachedSystemInfo is not null &&
            (DateTimeOffset.UtcNow - _systemInfoCachedAt).TotalSeconds < 20)
        {
            // Refresh drive letters cheaply via DriveInfo (in-process, no child process spawn)
            var existingLetters = DriveInfo.GetDrives()
                .Select(d => d.Name[..1].ToUpperInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var occ = new List<string>();
            var avail = new List<string>();
            for (char c = 'A'; c <= 'Z'; c++)
            {
                var l = c.ToString();
                if (existingLetters.Contains(l)) occ.Add(l);
                else if (c >= 'D') avail.Add(l);
            }

            return new SystemInfo
            {
                OsVersion = _cachedSystemInfo.OsVersion,
                WebClientServiceRunning = _cachedSystemInfo.WebClientServiceRunning,
                WinFspAvailable = _cachedSystemInfo.WinFspAvailable,
                EngineAvailable = _cachedSystemInfo.EngineAvailable,
                EnginePath = _cachedSystemInfo.EnginePath,
                DriverInstallerAvailable = _cachedSystemInfo.DriverInstallerAvailable,
                OccupiedDriveLetters = occ,
                AvailableDriveLetters = avail
            };
        }

        var existingSet = DriveInfo.GetDrives()
            .Select(d => d.Name[..1].ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var occupied = new List<string>();
        var available = new List<string>();
        for (char c = 'A'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            if (existingSet.Contains(letter)) occupied.Add(letter);
            else if (c >= 'D') available.Add(letter);
        }

        var enginePath = FindEnginePath(forceRefresh);
        var info = new SystemInfo
        {
            OsVersion = $"Windows {Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Minor} (Build {Environment.OSVersion.Version.Build})",
            WebClientServiceRunning = IsWebClientRunning(),
            WinFspAvailable = IsWinFspAvailable(),
            EngineAvailable = enginePath is not null,
            EnginePath = enginePath,
            DriverInstallerAvailable = FindDriverInstallerPath(forceRefresh) is not null,
            OccupiedDriveLetters = occupied,
            AvailableDriveLetters = available
        };

        _cachedSystemInfo = info;
        _systemInfoCachedAt = DateTimeOffset.UtcNow;
        return info;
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

            // Fast pre-flight check for disconnected Tailscale
            var preflightErr = NetworkDiagnosticsService.CheckPreFlightBlocker(config);
            if (!string.IsNullOrWhiteSpace(preflightErr))
            {
                return new TestConnectionResult { Success = false, Message = preflightErr };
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
                    var err = ParseRcloneError(stderr);
                    if (string.IsNullOrWhiteSpace(err)) err = "Connection failed. Please check server settings and credentials.";
                    return new TestConnectionResult
                    {
                        Success = false,
                        Message = NetworkDiagnosticsService.AppendHintIfRelevant(config, err)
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

    public bool IsDriveBusy(string id) => _activeMountOps.ContainsKey(id);

    public async Task<(bool Success, string Message, DriveItem? Drive)> MountDriveAsync(string id)
    {
        if (!_activeMountOps.TryAdd(id, 1))
        {
            return (false, "Mount operation already in progress for this drive.", null);
        }

        DrivesChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            return await MountDriveCoreAsync(id);
        }
        finally
        {
            _activeMountOps.TryRemove(id, out _);
            DrivesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<(bool Success, string Message, DriveItem? Drive)> MountDriveCoreAsync(string id)
    {
        return await Task.Run(async () =>
        {
            var drives = GetDrives();
            var idx = drives.FindIndex(d => d.Id == id);
            if (idx < 0) return (false, "Drive not found.", (DriveItem?)null);

            var drive = drives[idx];
            var isFolderMount = drive.IsFolderMount;
            var letter = drive.Letter.ToUpperInvariant();
            var letterColon = $"{letter}:";
            var mountTargetArg = isFolderMount ? drive.MountFolderPath!.TrimEnd('\\') : letterColon;
            var drivePath = isFolderMount ? mountTargetArg : $"{letter}:\\";

            // Fast pre-flight check: fail immediately (<50ms) if Tailscale address & Tailscale is disconnected
            if (drive.Provider != "local_disk")
            {
                var blocker = NetworkDiagnosticsService.CheckPreFlightBlocker(drive.Config);
                if (!string.IsNullOrWhiteSpace(blocker))
                {
                    SetDriveError(drives, idx, blocker);
                    AddActivity(drive.Name, isFolderMount ? "" : letter, "Mount Failed", blocker, "Warning");
                    return (false, blocker, drives[idx]);
                }
            }

            // Only run pre-mount TestConnection for fallback non-engine mounts;
            // rclone mount validates credentials directly and reports parsed errors from its log (saves 1-2s per mount).
            if (drive.Provider != "local_disk" && FindEnginePath() is null)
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

            if (_mountPids.TryRemove(drive.Id, out var oldPid))
            {
                try { using var p = Process.GetProcessById(oldPid); p.Kill(entireProcessTree: true); } catch { }
            }
            if (Directory.Exists(drivePath))
            {
                KillMountProcessForDrive(letter);
            }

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

                // For folder mounts, WinFsp requires the target folder NOT to exist (or parent must exist)
                if (isFolderMount)
                {
                    var parent = Path.GetDirectoryName(mountTargetArg);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    if (Directory.Exists(mountTargetArg) && !Directory.EnumerateFileSystemEntries(mountTargetArg).Any())
                    {
                        try { Directory.Delete(mountTargetArg); } catch { }
                    }
                }

                // 2a. Try Single-Process Shared Daemon (rclone rcd) when eligible (saves ~40-60MB RAM per mount)
                var canUseDaemon = _settings.Current.UseSharedDaemon
                    && string.IsNullOrWhiteSpace(drive.Config.CustomMountFlags)
                    && string.IsNullOrWhiteSpace(drive.Config.ProxyUrl)
                    && !drive.Config.IgnoreSslErrors
                    && !(drive.Provider is "google_drive" or "google_workspace" && !drive.Config.UseTrash);

                var mountedViaDaemon = false;
                if (canUseDaemon && await EnsureSharedDaemonAsync(enginePath, confPath))
                {
                    mountedViaDaemon = await TryMountViaSharedDaemonAsync(drive, remote, mountTargetArg, drivePath);
                }

                var finalPid = 0;
                var finalRcPort = 0;
                var lastError = string.Empty;

                if (!mountedViaDaemon)
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try { if (File.Exists(logFile)) File.Delete(logFile); } catch { }

                    var rcPort = AllocateLoopbackPort();
                    var vfsMode = string.IsNullOrWhiteSpace(drive.Config.VfsCacheMode) ? "full" : drive.Config.VfsCacheMode.Trim();
                    var dirCache = string.IsNullOrWhiteSpace(drive.Config.DirCacheTime) ? "5m" : drive.Config.DirCacheTime.Trim();

                    var args = new StringBuilder();
                    var useNetworkMode = drive.MountAsNetworkDrive && !isFolderMount;
                    var volName = useNetworkMode && !drive.Name.StartsWith(@"\\", StringComparison.Ordinal)
                        ? $@"\\RaDrive\{drive.Name.Replace('\\', '_').Replace('/', '_')}"
                        : drive.Name;
                    args.Append($"mount \"{remote}\" \"{mountTargetArg}\" ");
                    args.Append($"--config \"{confPath}\" ");
                    args.Append($"--volname \"{volName}\" ");
                    args.Append($"--vfs-cache-mode {vfsMode} --links ");
                    args.Append($"--dir-cache-time {dirCache} ");
                    if (!string.IsNullOrWhiteSpace(drive.Config.VfsReadAhead))
                    {
                        args.Append($"--vfs-read-ahead {drive.Config.VfsReadAhead.Trim()} ");
                    }
                    if (useNetworkMode)
                    {
                        args.Append("--network-mode ");
                    }
                    if (drive.MountAsPublicDrive)
                    {
                        args.Append("-o uid=-1,gid=-1 ");
                    }
                    if (drive.Config.IgnoreSslErrors)
                    {
                        args.Append("--no-check-certificate ");
                    }
                    if (drive.Provider is "google_drive" or "google_workspace" && !drive.Config.UseTrash)
                    {
                        args.Append("--drive-use-trash=false ");
                    }
                    args.Append($"--cache-dir \"{_settings.Current.CacheDirectory}\" ");
                    args.Append($"--vfs-cache-max-size {_settings.Current.MaxCacheSizeGb}G ");
                    args.Append($"--rc --rc-addr 127.0.0.1:{rcPort} --rc-no-auth ");
                    args.Append($"--log-file \"{logFile}\" --log-level NOTICE ");

                    if (drive.ReadOnly)
                    {
                        args.Append("--read-only ");
                    }

                    var (dlLimit, ulLimit) = GetEffectiveBandwidthLimitsKbps();
                    if (dlLimit > 0 || ulLimit > 0)
                    {
                        var dl = dlLimit > 0 ? $"{dlLimit}k" : "off";
                        var ul = ulLimit > 0 ? $"{ulLimit}k" : "off";
                        args.Append($"--bwlimit {ul}:{dl} ");
                    }

                    if (!string.IsNullOrWhiteSpace(drive.Config.CustomMountFlags))
                    {
                        args.Append(drive.Config.CustomMountFlags.Trim()).Append(' ');
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = enginePath,
                        Arguments = args.ToString(),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    ApplyProxyEnvironment(psi, drive.Config.ProxyUrl);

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
                    for (int i = 0; i < 130; i++)
                    {
                        Thread.Sleep(i < 10 ? 50 : 150);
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
                        finalRcPort = rcPort;
                        break;
                    }

                    var timedOutWhileRunning = !proc.HasExited;
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }

                    var logText = File.Exists(logFile) ? File.ReadAllText(logFile) : string.Empty;
                    var parsedErr = !string.IsNullOrWhiteSpace(logText) ? ParseRcloneError(logText) : string.Empty;
                    if (!string.IsNullOrWhiteSpace(parsedErr))
                    {
                        lastError = parsedErr;
                    }
                    else if (timedOutWhileRunning)
                    {
                        lastError = $"Timed out waiting for {mountTargetArg} to initialize. The server may be slow or unreachable.";
                    }
                    else
                    {
                        lastError = $"Drive {mountTargetArg} was not created by the RaDrive Engine. Check credentials and server status.";
                    }

                    if (attempt == 0) Thread.Sleep(800);
                }

                if (!mountedViaDaemon && finalPid == 0)
                {
                    var finalErr = NetworkDiagnosticsService.AppendHintIfRelevant(drive.Config, lastError);
                    SetDriveError(drives, idx, finalErr);
                    AddActivity(drive.Name, letter, "Mount Failed", finalErr, "Error");
                    return (false, finalErr, drives[idx]);
                }

                if (mountedViaDaemon)
                {
                    _daemonMountedPoints[drive.Id] = mountTargetArg;
                    _mountRcPorts[drive.Id] = _sharedDaemonPort;
                }
                else
                {
                    _mountPids[drive.Id] = finalPid;
                    if (finalRcPort > 0) _mountRcPorts[drive.Id] = finalRcPort;
                }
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

            _intendedMountedIds[drive.Id] = 1;
            _watchdogBackoff.TryRemove(drive.Id, out _);
            drives[idx] = drive;
            PersistDrives(drives);
            if (!isFolderMount)
            {
                ApplyCustomDriveIcon(letter, drive.CustomIconPath);
                try { SHChangeNotify(0x00000100, 0x0005, drivePath, IntPtr.Zero); } catch { }
            }
            AddActivity(drive.Name, isFolderMount ? "" : letter, "Mounted", $"Mounted {drive.Name} at {drive.MountTargetDisplay}.", "Success");
            DrivesChanged?.Invoke(this, EventArgs.Empty);
            return (true, $"Mounted {drive.Name} at {drive.MountTargetDisplay}", drive);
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
            var isFolderMount = drive.IsFolderMount;
            var letter = drive.Letter.ToUpperInvariant();
            var drivePath = isFolderMount ? drive.MountFolderPath!.TrimEnd('\\') : $"{letter}:\\";

            _intendedMountedIds.TryRemove(drive.Id, out _);
            _mountRcPorts.TryRemove(drive.Id, out _);
            var hadTrackedPid = false;

            if (_daemonMountedPoints.TryRemove(drive.Id, out var daemonMountPt) && _sharedDaemonPort > 0)
            {
                hadTrackedPid = true;
                try
                {
                    var payload = JsonSerializer.Serialize(new { mountPoint = daemonMountPt });
                    using var resp = RcHttp.PostAsync(
                        $"http://127.0.0.1:{_sharedDaemonPort}/mount/unmount",
                        new StringContent(payload, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                }
                catch { }
            }

            if (_mountPids.TryRemove(drive.Id, out var pid))
            {
                hadTrackedPid = true;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    p.Kill(entireProcessTree: true);
                }
                catch { }
            }

            // Fast path: if we killed the tracked engine PID, wait briefly before falling back to PowerShell/net/subst cleanup
            if (hadTrackedPid)
            {
                for (int i = 0; i < 12; i++)
                {
                    if (!Directory.Exists(drivePath)) break;
                    Thread.Sleep(i < 6 ? 50 : 150);
                }
            }

            if (Directory.Exists(drivePath) && !isFolderMount)
            {
                KillMountProcessForDrive(letter);
                for (int i = 0; i < 10; i++)
                {
                    if (!Directory.Exists(drivePath)) break;
                    Thread.Sleep(150);
                }
            }
            else if (!isFolderMount)
            {
                try
                {
                    SHChangeNotify(0x00000080, 0x0005, drivePath, IntPtr.Zero);
                }
                catch { }
            }

            drive.Status = "unmounted";
            drive.StatusMessage = null;
            drive.Stats.ReadSpeedBps = 0;
            drive.Stats.WriteSpeedBps = 0;
            drive.Stats.ActiveTransfers = 0;

            drives[idx] = drive;
            PersistDrives(drives);
            if (!isFolderMount) ClearCustomDriveIcon(letter);
            AddActivity(drive.Name, isFolderMount ? "" : letter, "Unmounted", $"Disconnected {drive.Name} ({drive.MountTargetDisplay}).", "Info");
            DrivesChanged?.Invoke(this, EventArgs.Empty);
            return (true, $"Unmounted {drive.Name} ({drive.MountTargetDisplay})", drive);
        });
    }

    public void OpenInExplorer(string letterOrPath)
    {
        var target = letterOrPath.Length <= 2
            ? $"{letterOrPath.TrimEnd(':').ToUpperInvariant()}:\\"
            : letterOrPath;
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{target}\"",
            UseShellExecute = true
        });
    }

    public void OpenDriveInExplorer(DriveItem drive) =>
        OpenInExplorer(drive.IsFolderMount ? drive.MountFolderPath! : drive.Letter);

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

    public string? FindEnginePath(bool forceRefresh = false)
    {
        if (!forceRefresh && _enginePathChecked) return _cachedEnginePath;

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
            if (File.Exists(c))
            {
                _cachedEnginePath = c;
                _enginePathChecked = true;
                return c;
            }
        }

        var (code, stdout, _) = RunHiddenProcess("where.exe", "rclone");
        if (code == 0)
        {
            var first = stdout.Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(first) && File.Exists(first))
            {
                _cachedEnginePath = first;
                _enginePathChecked = true;
                return first;
            }
        }

        _cachedEnginePath = null;
        _enginePathChecked = true;
        return null;
    }

    public string? FindDriverInstallerPath(bool forceRefresh = false)
    {
        if (!forceRefresh && _driverInstallerChecked) return _cachedDriverInstallerPath;

        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "engine", "winfsp-installer.msi"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "engine", "winfsp-installer.msi")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "engine", "winfsp-installer.msi")),
            Path.Combine(Directory.GetCurrentDirectory(), "RaDrive.WinUI", "engine", "winfsp-installer.msi")
        };

        _cachedDriverInstallerPath = candidates.FirstOrDefault(File.Exists);
        _driverInstallerChecked = true;
        return _cachedDriverInstallerPath;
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
            lock (_drivesLock)
            {
                _drivesCache = drives.ToList();
                Directory.CreateDirectory(_settings.AppDataDirectory);
                var protectedCopy = drives.Select(CloneWithProtectedSecrets).ToList();
                File.WriteAllText(DrivesFilePath, JsonSerializer.Serialize(protectedCopy, JsonOptions));
            }
        }
        catch { }
    }

    private static void UnprotectDriveSecrets(DriveItem drive)
    {
        var c = drive.Config;
        c.Password = CredentialProtector.Unprotect(c.Password);
        c.Token = CredentialProtector.Unprotect(c.Token);
        c.ClientSecret = CredentialProtector.Unprotect(c.ClientSecret);
        c.SshKeyPassphrase = CredentialProtector.Unprotect(c.SshKeyPassphrase);
        c.CryptPassword = CredentialProtector.Unprotect(c.CryptPassword);
        c.CryptPassword2 = CredentialProtector.Unprotect(c.CryptPassword2);
    }

    private static DriveItem CloneWithProtectedSecrets(DriveItem src)
    {
        var cfg = src.Config.Clone();
        cfg.Password = CredentialProtector.Protect(cfg.Password);
        cfg.Token = CredentialProtector.Protect(cfg.Token);
        cfg.ClientSecret = CredentialProtector.Protect(cfg.ClientSecret);
        cfg.SshKeyPassphrase = CredentialProtector.Protect(cfg.SshKeyPassphrase);
        cfg.CryptPassword = CredentialProtector.Protect(cfg.CryptPassword);
        cfg.CryptPassword2 = CredentialProtector.Protect(cfg.CryptPassword2);

        return new DriveItem
        {
            Id = src.Id,
            Name = src.Name,
            Provider = src.Provider,
            Letter = src.Letter,
            MountType = src.MountType,
            ReadOnly = src.ReadOnly,
            AutoMount = src.AutoMount,
            FileLock = src.FileLock,
            Status = src.Status,
            StatusMessage = src.StatusMessage,
            Config = cfg,
            Stats = src.Stats,
            CreatedAt = src.CreatedAt,
            LastMountedAt = src.LastMountedAt,
            CustomIconPath = src.CustomIconPath,
            MountAsNetworkDrive = src.MountAsNetworkDrive,
            MountFolderPath = src.MountFolderPath,
            MountAsPublicDrive = src.MountAsPublicDrive,
            GroupName = src.GroupName
        };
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
        var needsObscure = drive.Provider is "sftp" or "webdav" or "nextcloud" or "synology" or "qnap" or "ftp" or "mega" or "yandex" or "smb" or "koofr" or "hidrive";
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
                if (!string.IsNullOrWhiteSpace(drive.Config.SshKeyFile))
                {
                    sb.AppendLine($"key_file = {drive.Config.SshKeyFile}");
                    if (!string.IsNullOrEmpty(drive.Config.SshKeyPassphrase))
                    {
                        var keyPass = ObscurePassword(rclonePath, drive.Config.SshKeyPassphrase);
                        if (!string.IsNullOrEmpty(keyPass)) sb.AppendLine($"key_file_pass = {keyPass}");
                    }
                }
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
                if (drive.Config.FtpTlsMode == "explicit" || (string.IsNullOrEmpty(drive.Config.FtpTlsMode) && drive.Config.UseSsl == true))
                    sb.AppendLine("explicit_tls = true");
                else if (drive.Config.FtpTlsMode == "implicit")
                    sb.AppendLine("tls = true");
                if (drive.Config.FtpDisableEpsv)
                    sb.AppendLine("disable_epsv = true");
                break;

            case "smb":
                sb.AppendLine("type = smb");
                sb.AppendLine($"host = {drive.Config.Server ?? "localhost"}");
                if (drive.Config.Port.HasValue) sb.AppendLine($"port = {drive.Config.Port.Value}");
                sb.AppendLine($"user = {drive.Config.Username ?? "guest"}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                if (!string.IsNullOrWhiteSpace(drive.Config.SmbDomain)) sb.AppendLine($"domain = {drive.Config.SmbDomain.Trim()}");
                break;

            case "google_photos":
                sb.AppendLine("type = google photos");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientId)) sb.AppendLine($"client_id = {drive.Config.ClientId.Trim()}");
                if (!string.IsNullOrWhiteSpace(drive.Config.ClientSecret)) sb.AppendLine($"client_secret = {drive.Config.ClientSecret.Trim()}");
                if (!string.IsNullOrWhiteSpace(effectiveToken)) sb.AppendLine($"token = {effectiveToken}");
                break;

            case "koofr":
                sb.AppendLine("type = koofr");
                sb.AppendLine("provider = koofr");
                sb.AppendLine($"user = {drive.Config.Username ?? ""}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"password = {obscured}");
                break;

            case "hidrive":
                sb.AppendLine("type = webdav");
                sb.AppendLine("url = https://webdav.hidrive.strato.com");
                sb.AppendLine("vendor = other");
                sb.AppendLine($"user = {drive.Config.Username ?? ""}");
                if (!string.IsNullOrEmpty(obscured)) sb.AppendLine($"pass = {obscured}");
                break;

            case "s3":
            case "minio":
            case "r2":
            case "wasabi":
            case "b2":
            case "digitalocean":
            case "linode":
            case "oracle_s3":
                sb.AppendLine("type = s3");
                var s3Provider = drive.Provider switch
                {
                    "s3" => "AWS",
                    "minio" => "Minio",
                    "r2" => "Cloudflare",
                    "wasabi" => "Wasabi",
                    "digitalocean" => "DigitalOcean",
                    "linode" => "Linode",
                    "oracle_s3" => "Other",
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

        // Remove any previous crypt wrapper section for this drive
        var cryptSectionHeader = $"[drive_{drive.Id}_crypt]";
        var cryptStart = content.IndexOf(cryptSectionHeader, StringComparison.Ordinal);
        if (cryptStart >= 0)
        {
            var next = content.IndexOf("\n[", cryptStart + cryptSectionHeader.Length, StringComparison.Ordinal);
            var end = next >= 0 ? next : content.Length;
            content = content.Remove(cryptStart, end - cryptStart);
        }

        if (drive.Config.EnableCrypt && !string.IsNullOrEmpty(drive.Config.CryptPassword))
        {
            var baseRemote = GetBaseRcloneRemote(drive);
            var cryptPass = ObscurePassword(rclonePath, drive.Config.CryptPassword);
            var cryptSalt = !string.IsNullOrEmpty(drive.Config.CryptPassword2)
                ? ObscurePassword(rclonePath, drive.Config.CryptPassword2)
                : string.Empty;
            var fnEnc = string.IsNullOrWhiteSpace(drive.Config.CryptFilenameEncryption)
                ? "standard"
                : drive.Config.CryptFilenameEncryption;

            sb.AppendLine();
            sb.AppendLine(cryptSectionHeader);
            sb.AppendLine("type = crypt");
            sb.AppendLine($"remote = {baseRemote}");
            sb.AppendLine($"filename_encryption = {fnEnc}");
            sb.AppendLine("directory_name_encryption = true");
            sb.AppendLine($"password = {cryptPass}");
            if (!string.IsNullOrEmpty(cryptSalt))
            {
                sb.AppendLine($"password2 = {cryptSalt}");
            }
        }

        content += sb.ToString();
        Directory.CreateDirectory(_settings.AppDataDirectory);
        File.WriteAllText(RcloneConfigPath, content);
        return RcloneConfigPath;
    }

    private static string GetBaseRcloneRemote(DriveItem drive)
    {
        var section = $"drive_{drive.Id}:";
        if (drive.Provider is "s3" or "minio" or "r2" or "wasabi" or "b2" or "digitalocean" or "azure_blob" or "linode" or "oracle_s3")
        {
            var bucket = drive.Config.Bucket?.Trim('/');
            return string.IsNullOrWhiteSpace(bucket) ? section : $"{section}{bucket}";
        }
        if (drive.Provider is "sftp" or "ftp" or "smb")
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

    private static string GetRcloneRemote(DriveItem drive) =>
        drive.Config.EnableCrypt && !string.IsNullOrEmpty(drive.Config.CryptPassword)
            ? $"drive_{drive.Id}_crypt:"
            : GetBaseRcloneRemote(drive);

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
            if (string.IsNullOrWhiteSpace(trimmed)) continue;
            if (trimmed.Contains(" NOTICE:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("NOTICE:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("The service radrive-engine has been started", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            return trimmed;
        }

        return string.Empty;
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

    public string? PrepareDriveIconFile(string driveId, string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;

        var iconsDir = Path.Combine(_settings.AppDataDirectory, "Icons");
        Directory.CreateDirectory(iconsDir);
        var destIcoPath = Path.Combine(iconsDir, $"{driveId}.ico");

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (ext == ".ico")
        {
            if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destIcoPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourcePath, destIcoPath, overwrite: true);
            }
            return destIcoPath;
        }

        if (ext == ".png")
        {
            // Wrap PNG directly inside a valid single-image Windows Vista+ ICO container
            var pngBytes = File.ReadAllBytes(sourcePath);
            int width = 0, height = 0;
            if (pngBytes.Length >= 24 && pngBytes[0] == 0x89 && pngBytes[1] == 0x50)
            {
                width = (pngBytes[16] << 24) | (pngBytes[17] << 16) | (pngBytes[18] << 8) | pngBytes[19];
                height = (pngBytes[20] << 24) | (pngBytes[21] << 16) | (pngBytes[22] << 8) | pngBytes[23];
            }

            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            // ICONDIR (6 bytes)
            bw.Write((ushort)0); // Reserved
            bw.Write((ushort)1); // Type: ICO
            bw.Write((ushort)1); // Count: 1 image
            // ICONDIRENTRY (16 bytes)
            bw.Write((byte)(width >= 256 || width <= 0 ? 0 : width));
            bw.Write((byte)(height >= 256 || height <= 0 ? 0 : height));
            bw.Write((byte)0);   // Color count
            bw.Write((byte)0);   // Reserved
            bw.Write((ushort)1); // Color planes
            bw.Write((ushort)32);// Bits per pixel
            bw.Write((uint)pngBytes.Length);
            bw.Write((uint)22);  // Offset to PNG data (6 + 16)
            bw.Write(pngBytes);
            bw.Flush();

            File.WriteAllBytes(destIcoPath, ms.ToArray());
            return destIcoPath;
        }

        return null;
    }

    public static void ApplyCustomDriveIcon(string driveLetter, string? icoPath)
    {
        var letter = driveLetter.TrimEnd(':', '\\').ToUpperInvariant();
        if (string.IsNullOrEmpty(letter)) return;

        if (string.IsNullOrWhiteSpace(icoPath) || !File.Exists(icoPath))
        {
            ClearCustomDriveIcon(letter);
            return;
        }

        try
        {
            var value = $"{icoPath},0";
            string[] regPaths =
            [
                $@"Software\Classes\Applications\Explorer.exe\Drives\{letter}\DefaultIcon",
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\DriveIcons\{letter}\DefaultIcon"
            ];

            foreach (var regPath in regPaths)
            {
                using var key = Registry.CurrentUser.CreateSubKey(regPath);
                key?.SetValue(string.Empty, value, RegistryValueKind.String);
            }

            var drivePath = $"{letter}:\\";
            SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, drivePath, IntPtr.Zero);
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, null, IntPtr.Zero);
        }
        catch { }
    }

    public static void ClearCustomDriveIcon(string driveLetter)
    {
        var letter = driveLetter.TrimEnd(':', '\\').ToUpperInvariant();
        if (string.IsNullOrEmpty(letter)) return;

        try
        {
            string[] regPaths =
            [
                $@"Software\Classes\Applications\Explorer.exe\Drives\{letter}",
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\DriveIcons\{letter}"
            ];

            foreach (var regPath in regPaths)
            {
                Registry.CurrentUser.DeleteSubKeyTree(regPath, throwOnMissingSubKey: false);
            }

            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, null, IntPtr.Zero);
        }
        catch { }
    }

    private static int AllocateLoopbackPort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async Task<LiveTelemetrySnapshot> PollLiveTelemetryAsync()
    {
        // Zero overhead when no mounted drives have an active RC endpoint
        if (_mountRcPorts.IsEmpty)
        {
            return new LiveTelemetrySnapshot();
        }

        var drives = GetDrives();
        var targets = drives
            .Where(d => d.Status == "mounted" && _mountRcPorts.ContainsKey(d.Id))
            .ToList();

        if (targets.Count == 0)
        {
            return new LiveTelemetrySnapshot();
        }

        var tasks = targets.Select(async drive =>
        {
            if (!_mountRcPorts.TryGetValue(drive.Id, out var port))
                return (DriveId: drive.Id, Speed: 0UL, Cache: 0UL, Transfers: new List<LiveTransferItem>());

            var localTransfers = new List<LiveTransferItem>();
            ulong driveSpeed = 0;
            ulong driveCache = 0;

            var coreTask = Task.Run(async () =>
            {
                try
                {
                    using var resp = await RcHttp.PostAsync(
                        $"http://127.0.0.1:{port}/core/stats",
                        new StringContent("{}", Encoding.UTF8, "application/json"));

                    if (resp.IsSuccessStatusCode)
                    {
                        var body = await resp.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(body);
                        var root = doc.RootElement;

                        if (root.TryGetProperty("speed", out var speedEl) && speedEl.TryGetDouble(out var spd) && spd > 0)
                            driveSpeed = (ulong)spd;

                        if (root.TryGetProperty("transferring", out var txArr) && txArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tx in txArr.EnumerateArray())
                            {
                                var name = tx.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "File" : "File";
                                var bytes = tx.TryGetProperty("bytes", out var bEl) && bEl.TryGetUInt64(out var bv) ? bv : 0UL;
                                var size = tx.TryGetProperty("size", out var sEl) && sEl.TryGetUInt64(out var sv) ? sv : 0UL;
                                var pct = tx.TryGetProperty("percentage", out var pEl) && pEl.TryGetDouble(out var pv) ? pv : (size > 0 ? bytes * 100.0 / size : 0);
                                var txSpd = tx.TryGetProperty("speedAvg", out var saEl) && saEl.TryGetDouble(out var sav) ? sav
                                          : tx.TryGetProperty("speed", out var spEl) && spEl.TryGetDouble(out var spv) ? spv : 0;

                                localTransfers.Add(new LiveTransferItem
                                {
                                    DriveId = drive.Id,
                                    DriveLetter = drive.Letter.ToUpperInvariant(),
                                    DriveName = drive.Name,
                                    FileName = name,
                                    BytesTransferred = bytes,
                                    TotalBytes = size,
                                    SpeedBps = Math.Max(0, txSpd),
                                    Percent = Math.Clamp(pct, 0, 100)
                                });
                            }
                        }
                    }
                }
                catch { }
            });

            var vfsTask = Task.Run(async () =>
            {
                try
                {
                    using var vfsResp = await RcHttp.PostAsync(
                        $"http://127.0.0.1:{port}/vfs/stats",
                        new StringContent("{}", Encoding.UTF8, "application/json"));

                    if (vfsResp.IsSuccessStatusCode)
                    {
                        var vfsBody = await vfsResp.Content.ReadAsStringAsync();
                        using var vfsDoc = JsonDocument.Parse(vfsBody);
                        if (vfsDoc.RootElement.TryGetProperty("diskCache", out var dc) &&
                            dc.TryGetProperty("bytesUsed", out var bu) && bu.TryGetUInt64(out var cacheUsed))
                        {
                            driveCache = cacheUsed;
                        }
                    }
                }
                catch { }
            });

            await Task.WhenAll(coreTask, vfsTask);
            return (DriveId: drive.Id, Speed: driveSpeed, Cache: driveCache, Transfers: localTransfers);
        });

        var results = await Task.WhenAll(tasks);

        var transfers = new List<LiveTransferItem>();
        var perDrive = new Dictionary<string, (ulong SpeedBps, ulong CacheBytes, int ActiveCount)>();
        ulong totalSpeed = 0;
        ulong totalCache = 0;

        foreach (var r in results)
        {
            transfers.AddRange(r.Transfers);
            perDrive[r.DriveId] = (r.Speed, r.Cache, r.Transfers.Count);
            totalSpeed += r.Speed;
            totalCache += r.Cache;
        }

        return new LiveTelemetrySnapshot
        {
            TotalSpeedBps = totalSpeed,
            TotalCacheUsedBytes = totalCache,
            ActiveTransfers = transfers,
            PerDrive = perDrive
        };
    }

    public async Task<int> AutoMountEnabledDrivesAsync(string reason)
    {
        var candidates = GetDrives()
            .Where(d => d.AutoMount && d.Status != "mounted")
            .ToList();

        if (candidates.Count == 0) return 0;

        int mounted = 0;
        foreach (var d in candidates)
        {
            var (ok, _, _) = await MountDriveAsync(d.Id);
            if (ok) mounted++;
        }

        if (mounted > 0)
        {
            AddActivity("Auto-Mount", "", reason, $"Reconnected {mounted} of {candidates.Count} auto-mount drive(s) ({reason}).", "Success");
        }
        return mounted;
    }

    public string GetDriveLog(string driveId, int maxLines = 150)
    {
        var logPath = Path.Combine(_settings.AppDataDirectory, $"rclone_{driveId}.log");
        if (!File.Exists(logPath)) return "No engine log recorded for this drive yet.";
        try
        {
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            var lines = new List<string>();
            while (sr.ReadLine() is { } line) lines.Add(line);
            if (lines.Count == 0) return "Engine log is empty (no warnings or errors).";
            return string.Join(Environment.NewLine, lines.TakeLast(maxLines));
        }
        catch (Exception ex)
        {
            return $"Unable to read log: {ex.Message}";
        }
    }

    public string BuildDiagnosticsReport(DriveItem drive)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== RaDrive Diagnostics ({DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}) ===");
        sb.AppendLine($"Drive: {drive.Name} ({drive.Letter}:)");
        sb.AppendLine($"Provider: {drive.Provider} | Status: {drive.Status}");
        sb.AppendLine($"Mode: {(drive.MountAsNetworkDrive ? "Network Drive" : "Local Fixed Disk")} | ReadOnly: {drive.ReadOnly} | Crypt: {drive.Config.EnableCrypt}");
        sb.AppendLine($"VFS Cache: {drive.Config.VfsCacheMode ?? "full"} | DirCache: {drive.Config.DirCacheTime ?? "5m"} | ReadAhead: {drive.Config.VfsReadAhead ?? "default"}");
        if (!string.IsNullOrWhiteSpace(drive.StatusMessage))
            sb.AppendLine($"Last Error: {drive.StatusMessage}");
        sb.AppendLine($"Engine: {FindEnginePath() ?? "Not Found"} | WinFsp: {IsWinFspAvailable()}");
        sb.AppendLine();
        sb.AppendLine("--- Engine Log ---");
        sb.AppendLine(GetDriveLog(drive.Id, 100));
        return sb.ToString();
    }

    public Task<int> ExportProfilesAsync(string filePath, bool includeSecrets) => Task.Run(() =>
    {
        var drives = GetDrives();
        var exportList = drives.Select(d =>
        {
            var cfg = d.Config.Clone();
            if (!includeSecrets)
            {
                cfg.Password = null;
                cfg.Token = null;
                cfg.ClientSecret = null;
                cfg.SshKeyPassphrase = null;
                cfg.CryptPassword = null;
                cfg.CryptPassword2 = null;
            }
            return new DriveItem
            {
                Id = d.Id,
                Name = d.Name,
                Provider = d.Provider,
                Letter = d.Letter,
                MountType = d.MountType,
                ReadOnly = d.ReadOnly,
                AutoMount = d.AutoMount,
                FileLock = d.FileLock,
                Status = "unmounted",
                Config = cfg,
                CustomIconPath = d.CustomIconPath,
                MountAsNetworkDrive = d.MountAsNetworkDrive
            };
        }).ToList();

        File.WriteAllText(filePath, JsonSerializer.Serialize(exportList, JsonOptions));
        AddActivity("Profiles", "", "Exported", $"Exported {exportList.Count} drive profile(s) to {Path.GetFileName(filePath)}.", "Success");
        return exportList.Count;
    });

    public async Task<(int Imported, int Skipped)> ImportProfilesAsync(string filePath)
    {
        var json = await File.ReadAllTextAsync(filePath);
        var incoming = JsonSerializer.Deserialize<List<DriveItem>>(json, JsonOptions) ?? new();
        if (incoming.Count == 0) return (0, 0);

        var existing = GetDrives();
        var sys = await GetSystemInfoAsync();
        var usedLetters = existing.Select(d => d.Letter.ToUpperInvariant())
            .Concat(sys.OccupiedDriveLetters)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int imported = 0, skipped = 0;
        foreach (var item in incoming)
        {
            if (existing.Any(e => e.Id == item.Id))
            {
                skipped++;
                continue;
            }

            UnprotectDriveSecrets(item);
            item.Status = "unmounted";
            item.StatusMessage = null;
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N")[..12];

            var letter = (item.Letter ?? "Z").ToUpperInvariant();
            if (usedLetters.Contains(letter))
            {
                var free = Enumerable.Range('D', 23).Select(c => ((char)c).ToString()).LastOrDefault(l => !usedLetters.Contains(l));
                if (free is not null) letter = free;
            }
            item.Letter = letter;
            usedLetters.Add(letter);

            existing.Insert(0, item);
            imported++;
        }

        if (imported > 0)
        {
            PersistDrives(existing);
            AddActivity("Profiles", "", "Imported", $"Imported {imported} drive profile(s) from {Path.GetFileName(filePath)}.", "Success");
            DrivesChanged?.Invoke(this, EventArgs.Empty);
        }

        return (imported, skipped);
    }

    private async Task<bool> EnsureSharedDaemonAsync(string enginePath, string confPath)
    {
        lock (_daemonLock)
        {
            if (_sharedDaemonPid > 0 && _sharedDaemonPort > 0 && IsProcessAlive(_sharedDaemonPid))
                return true;
        }

        var port = AllocateLoopbackPort();
        var logFile = Path.Combine(_settings.AppDataDirectory, "rclone_daemon.log");
        var (dl, ul) = GetEffectiveBandwidthLimitsKbps();
        var bwArg = (dl > 0 || ul > 0)
            ? $" --bwlimit {(ul > 0 ? $"{ul}k" : "off")}:{(dl > 0 ? $"{dl}k" : "off")}"
            : "";

        var psi = new ProcessStartInfo
        {
            FileName = enginePath,
            Arguments = $"rcd --rc-addr 127.0.0.1:{port} --rc-no-auth --config \"{confPath}\" --cache-dir \"{_settings.Current.CacheDirectory}\" --vfs-cache-max-size {_settings.Current.MaxCacheSizeGb}G --log-file \"{logFile}\" --log-level NOTICE{bwArg}",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        ApplyProxyEnvironment(psi, null);

        Process? proc;
        try { proc = Process.Start(psi); }
        catch { return false; }
        if (proc is null) return false;

        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            if (proc.HasExited) return false;
            try
            {
                using var resp = await RcHttp.PostAsync($"http://127.0.0.1:{port}/rc/noop", new StringContent("{}", Encoding.UTF8, "application/json"));
                if (resp.IsSuccessStatusCode)
                {
                    lock (_daemonLock)
                    {
                        _sharedDaemonPid = proc.Id;
                        _sharedDaemonPort = port;
                    }
                    return true;
                }
            }
            catch { }
        }

        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        return false;
    }

    private async Task<bool> TryMountViaSharedDaemonAsync(DriveItem drive, string remote, string mountTargetArg, string drivePath)
    {
        if (_sharedDaemonPort <= 0) return false;

        var vfsMode = (drive.Config.VfsCacheMode ?? "full").Trim().ToLowerInvariant() switch
        {
            "off" => 0,
            "minimal" => 1,
            "writes" => 2,
            _ => 3
        };

        var extraOpts = new List<string>();
        if (drive.MountAsPublicDrive)
        {
            extraOpts.Add("uid=-1");
            extraOpts.Add("gid=-1");
        }

        var useNetworkMode = drive.MountAsNetworkDrive && !drive.IsFolderMount;
        var volName = useNetworkMode && !drive.Name.StartsWith(@"\\", StringComparison.Ordinal)
            ? $@"\\RaDrive\{drive.Name.Replace('\\', '_').Replace('/', '_')}"
            : drive.Name;

        var body = new Dictionary<string, object>
        {
            ["fs"] = remote,
            ["mountPoint"] = mountTargetArg,
            ["mountOpt"] = new Dictionary<string, object>
            {
                ["VolumeName"] = volName,
                ["NetworkMode"] = useNetworkMode,
                ["AllowOther"] = drive.MountAsPublicDrive,
                ["ExtraOptions"] = extraOpts
            },
            ["vfsOpt"] = new Dictionary<string, object>
            {
                ["CacheMode"] = vfsMode,
                ["ReadOnly"] = drive.ReadOnly
            }
        };

        try
        {
            var json = JsonSerializer.Serialize(body);
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var resp = await client.PostAsync(
                $"http://127.0.0.1:{_sharedDaemonPort}/mount/mount",
                new StringContent(json, Encoding.UTF8, "application/json"));

            if (!resp.IsSuccessStatusCode) return false;

            for (int i = 0; i < 80; i++)
            {
                if (Directory.Exists(drivePath)) return true;
                await Task.Delay(i < 10 ? 50 : 150);
            }
        }
        catch { }

        return false;
    }

    public async Task<int> RunHealthWatchdogAsync()
    {
        if (!_settings.Current.HealthWatchdogEnabled || _intendedMountedIds.IsEmpty) return 0;

        var now = DateTimeOffset.UtcNow;
        var drives = GetDrives();
        int recovered = 0;
        foreach (var drive in drives)
        {
            if (!_intendedMountedIds.ContainsKey(drive.Id)) continue;
            if (_activeMountOps.ContainsKey(drive.Id)) continue;

            var target = drive.IsFolderMount ? drive.MountFolderPath! : $"{drive.Letter.ToUpperInvariant()}:\\";
            if (Directory.Exists(target))
            {
                _watchdogBackoff.TryRemove(drive.Id, out _);
                continue;
            }

            if (_watchdogBackoff.TryGetValue(drive.Id, out var state))
            {
                if (state.Attempts >= 3 || now < state.NextRetryUtc) continue;
            }

            var nextAttempt = state.Attempts + 1;
            var backoffSecs = nextAttempt switch { 1 => 60, 2 => 180, _ => 300 };
            _watchdogBackoff[drive.Id] = (nextAttempt, now.AddSeconds(backoffSecs));

            AddActivity(drive.Name, drive.IsFolderMount ? "" : drive.Letter, "Watchdog", $"Detected dropped mount on {drive.MountTargetDisplay}; reconnecting (attempt {nextAttempt}/3)...", "Warning");
            var (ok, _, _) = await MountDriveAsync(drive.Id);
            if (ok)
            {
                _watchdogBackoff.TryRemove(drive.Id, out _);
                recovered++;
            }
        }
        return recovered;
    }

    public void ShutdownSharedDaemon()
    {
        lock (_daemonLock)
        {
            if (_sharedDaemonPid > 0)
            {
                try { using var p = Process.GetProcessById(_sharedDaemonPid); p.Kill(entireProcessTree: true); } catch { }
                _sharedDaemonPid = 0;
                _sharedDaemonPort = 0;
            }
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private void ApplyProxyEnvironment(ProcessStartInfo psi, string? driveProxyUrl)
    {
        var effectiveProxy = !string.IsNullOrWhiteSpace(driveProxyUrl)
            ? driveProxyUrl.Trim()
            : _settings.Current.ProxyUrl?.Trim();

        if (!string.IsNullOrWhiteSpace(effectiveProxy))
        {
            psi.Environment["HTTP_PROXY"] = effectiveProxy;
            psi.Environment["HTTPS_PROXY"] = effectiveProxy;
            psi.Environment["ALL_PROXY"] = effectiveProxy;
        }
    }

    public (int DownloadKbps, int UploadKbps) GetEffectiveBandwidthLimitsKbps()
    {
        var s = _settings.Current;
        if (s.BandwidthScheduleEnabled)
        {
            var hour = DateTime.Now.Hour;
            var inWindow = s.BandwidthScheduleStartHour <= s.BandwidthScheduleEndHour
                ? hour >= s.BandwidthScheduleStartHour && hour < s.BandwidthScheduleEndHour
                : hour >= s.BandwidthScheduleStartHour || hour < s.BandwidthScheduleEndHour;

            if (inWindow)
            {
                return (s.ScheduledDownloadLimitKbps, s.ScheduledUploadLimitKbps);
            }
        }
        return (s.DownloadBandwidthLimitKbps, s.UploadBandwidthLimitKbps);
    }

    public async Task ApplyBandwidthLimitsToRunningMountsAsync()
    {
        if (_mountRcPorts.IsEmpty) return;

        var (dl, ul) = GetEffectiveBandwidthLimitsKbps();
        var rate = (dl <= 0 && ul <= 0)
            ? "off"
            : $"{(ul > 0 ? $"{ul}k" : "off")}:{(dl > 0 ? $"{dl}k" : "off")}";

        var payload = JsonSerializer.Serialize(new { rate });
        var tasks = _mountRcPorts.Values.Select(async port =>
        {
            try
            {
                await RcHttp.PostAsync(
                    $"http://127.0.0.1:{port}/core/bwlimit",
                    new StringContent(payload, Encoding.UTF8, "application/json"));
            }
            catch { }
        });
        await Task.WhenAll(tasks);
    }

    public Task<(bool Success, List<string> Folders, string Message)> ListRemoteDirectoriesAsync(DriveConfig config, string subPath = "") => Task.Run(() =>
    {
        var enginePath = FindEnginePath();
        if (enginePath is null) return (false, new List<string>(), "RaDrive Engine (rclone) was not found.");

        var tempDrive = new DriveItem
        {
            Id = "temp_browse",
            Name = "Browse",
            Provider = config.Provider ?? "webdav",
            Letter = "Z",
            Config = config.Clone()
        };
        tempDrive.Config.EnableCrypt = false;

        var confPath = UpdateRcloneConfig(tempDrive, enginePath);
        var baseRemote = GetBaseRcloneRemote(tempDrive).TrimEnd('/');
        var cleanSub = (subPath ?? string.Empty).Trim('/');
        var target = string.IsNullOrEmpty(cleanSub)
            ? baseRemote
            : baseRemote.EndsWith(':') ? $"{baseRemote}{cleanSub}" : $"{baseRemote}/{cleanSub}";

        var extra = config.IgnoreSslErrors ? " --no-check-certificate" : "";
        var psi = new ProcessStartInfo
        {
            FileName = enginePath,
            Arguments = $"lsf \"{target}\" --dirs-only --max-depth 1 --config \"{confPath}\" --contimeout 6s --timeout 10s{extra}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        ApplyProxyEnvironment(psi, config.ProxyUrl);

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return (false, new List<string>(), "Failed to launch engine.");
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(14000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (false, new List<string>(), "Remote folder listing timed out.");
            }
            if (proc.ExitCode != 0)
            {
                return (false, new List<string>(), ParseRcloneError(errTask.Result));
            }
            var dirs = outTask.Result
                .Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim().TrimEnd('/'))
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return (true, dirs, $"Found {dirs.Count} folder(s).");
        }
        catch (Exception ex)
        {
            return (false, new List<string>(), ex.Message);
        }
    });

    public async Task<(bool Success, string Message)> ForceRefreshMountPathAsync(string localPath)
    {
        var drive = FindDriveForLocalPath(localPath);
        if (drive is null) return (false, "Target path is not inside a mounted RaDrive volume.");
        if (!_mountRcPorts.TryGetValue(drive.Id, out var port)) return (false, "Mount does not have an active RC endpoint.");

        try
        {
            using var resp = await RcHttp.PostAsync(
                $"http://127.0.0.1:{port}/vfs/forget",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            if (resp.IsSuccessStatusCode)
            {
                AddActivity(drive.Name, drive.IsFolderMount ? "" : drive.Letter, "Refreshed", $"Forced VFS cache refresh for {localPath}.", "Success");
                return (true, $"Refreshed {drive.Name} from cloud.");
            }
            return (false, $"Engine returned HTTP {(int)resp.StatusCode}.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public Task<(bool Success, string? Url, string Message)> GetShareLinkForPathAsync(string localPath) => Task.Run(() =>
    {
        var drive = FindDriveForLocalPath(localPath);
        if (drive is null) return (false, (string?)null, "Target path is not inside a mounted RaDrive volume.");

        var enginePath = FindEnginePath();
        if (enginePath is null) return (false, (string?)null, "RaDrive Engine not found.");

        var root = drive.MountTargetDisplay.TrimEnd('\\');
        var rel = localPath.Length > root.Length
            ? localPath[root.Length..].TrimStart('\\').Replace('\\', '/')
            : string.Empty;

        var confPath = UpdateRcloneConfig(drive, enginePath);
        var remoteRoot = GetRcloneRemote(drive).TrimEnd('/');
        var remotePath = string.IsNullOrEmpty(rel)
            ? remoteRoot
            : remoteRoot.EndsWith(':') ? $"{remoteRoot}{rel}" : $"{remoteRoot}/{rel}";

        var (code, stdout, stderr) = RunHiddenProcess(enginePath, $"link \"{remotePath}\" --config \"{confPath}\"", timeoutMs: 15000);
        if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            var url = stdout.Trim();
            AddActivity(drive.Name, drive.IsFolderMount ? "" : drive.Letter, "Share Link", $"Created share link for {rel}.", "Success");
            return (true, url, "Share link copied to clipboard.");
        }
        return (false, (string?)null, ParseRcloneError(stderr));
    });

    private DriveItem? FindDriveForLocalPath(string localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath)) return null;
        var norm = localPath.Trim().TrimEnd('\\');
        return GetDrives().FirstOrDefault(d =>
            d.Status == "mounted" &&
            norm.StartsWith(d.MountTargetDisplay.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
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
