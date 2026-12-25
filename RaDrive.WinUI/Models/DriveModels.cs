using System.Text.Json.Serialization;

namespace RaDrive.Models;

public enum StorageCategory
{
    Personal,
    Enterprise,
    Object,
    Nas,
    Local
}

public sealed class DriveConfig
{
    [JsonPropertyName("provider")]
    public string? Provider { get; set; }

    [JsonPropertyName("server")]
    public string? Server { get; set; }

    [JsonPropertyName("port")]
    public int? Port { get; set; }

    [JsonPropertyName("remotePath")]
    public string? RemotePath { get; set; }

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("token")]
    public string? Token { get; set; }

    [JsonPropertyName("bucket")]
    public string? Bucket { get; set; }

    [JsonPropertyName("region")]
    public string? Region { get; set; }

    [JsonPropertyName("endpoint")]
    public string? Endpoint { get; set; }

    [JsonPropertyName("useSsl")]
    public bool? UseSsl { get; set; }

    [JsonPropertyName("localPath")]
    public string? LocalPath { get; set; }

    [JsonPropertyName("driveId")]
    public string? DriveId { get; set; }

    [JsonPropertyName("driveType")]
    public string? DriveType { get; set; }

    [JsonPropertyName("teamDriveId")]
    public string? TeamDriveId { get; set; }

    [JsonPropertyName("clientId")]
    public string? ClientId { get; set; }

    [JsonPropertyName("clientSecret")]
    public string? ClientSecret { get; set; }

    [JsonPropertyName("sshKeyFile")]
    public string? SshKeyFile { get; set; }

    [JsonPropertyName("sshKeyPassphrase")]
    public string? SshKeyPassphrase { get; set; }

    [JsonPropertyName("vfsCacheMode")]
    public string? VfsCacheMode { get; set; }

    [JsonPropertyName("dirCacheTime")]
    public string? DirCacheTime { get; set; }

    [JsonPropertyName("vfsReadAhead")]
    public string? VfsReadAhead { get; set; }

    [JsonPropertyName("customMountFlags")]
    public string? CustomMountFlags { get; set; }

    [JsonPropertyName("enableCrypt")]
    public bool EnableCrypt { get; set; }

    [JsonPropertyName("cryptPassword")]
    public string? CryptPassword { get; set; }

    [JsonPropertyName("cryptPassword2")]
    public string? CryptPassword2 { get; set; }

    [JsonPropertyName("cryptFilenameEncryption")]
    public string? CryptFilenameEncryption { get; set; }

    [JsonPropertyName("ignoreSslErrors")]
    public bool IgnoreSslErrors { get; set; }

    [JsonPropertyName("ftpTlsMode")]
    public string? FtpTlsMode { get; set; } // "none", "explicit", "implicit"

    [JsonPropertyName("ftpDisableEpsv")]
    public bool FtpDisableEpsv { get; set; }

    [JsonPropertyName("useTrash")]
    public bool UseTrash { get; set; } = true;

    [JsonPropertyName("proxyUrl")]
    public string? ProxyUrl { get; set; }

    [JsonPropertyName("smbDomain")]
    public string? SmbDomain { get; set; }

    public DriveConfig Clone() => new()
    {
        Provider = Provider,
        Server = Server,
        Port = Port,
        RemotePath = RemotePath,
        Username = Username,
        Password = Password,
        Token = Token,
        Bucket = Bucket,
        Region = Region,
        Endpoint = Endpoint,
        UseSsl = UseSsl,
        LocalPath = LocalPath,
        DriveId = DriveId,
        DriveType = DriveType,
        TeamDriveId = TeamDriveId,
        ClientId = ClientId,
        ClientSecret = ClientSecret,
        SshKeyFile = SshKeyFile,
        SshKeyPassphrase = SshKeyPassphrase,
        VfsCacheMode = VfsCacheMode,
        DirCacheTime = DirCacheTime,
        VfsReadAhead = VfsReadAhead,
        CustomMountFlags = CustomMountFlags,
        EnableCrypt = EnableCrypt,
        CryptPassword = CryptPassword,
        CryptPassword2 = CryptPassword2,
        CryptFilenameEncryption = CryptFilenameEncryption,
        IgnoreSslErrors = IgnoreSslErrors,
        FtpTlsMode = FtpTlsMode,
        FtpDisableEpsv = FtpDisableEpsv,
        UseTrash = UseTrash,
        ProxyUrl = ProxyUrl,
        SmbDomain = SmbDomain
    };
}

public sealed class CloudDriveChoice
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? DriveType { get; init; }
    public override string ToString() => Label;
}

public sealed class DriveStats
{
    [JsonPropertyName("readSpeedBps")]
    public ulong ReadSpeedBps { get; set; }

    [JsonPropertyName("writeSpeedBps")]
    public ulong WriteSpeedBps { get; set; }

    [JsonPropertyName("usedBytes")]
    public ulong UsedBytes { get; set; }

    [JsonPropertyName("totalBytes")]
    public ulong TotalBytes { get; set; }

    [JsonPropertyName("activeTransfers")]
    public uint ActiveTransfers { get; set; }

    [JsonPropertyName("cacheUsedBytes")]
    public ulong CacheUsedBytes { get; set; }
}

public sealed class DriveItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("provider")]
    public string Provider { get; set; } = "webdav";

    [JsonPropertyName("letter")]
    public string Letter { get; set; } = "Z";

    [JsonPropertyName("mountType")]
    public string MountType { get; set; } = "network";

    [JsonPropertyName("readOnly")]
    public bool ReadOnly { get; set; }

    [JsonPropertyName("autoMount")]
    public bool AutoMount { get; set; } = true;

    [JsonPropertyName("fileLock")]
    public bool FileLock { get; set; } = true;

    [JsonPropertyName("status")]
    public string Status { get; set; } = "unmounted";

    [JsonPropertyName("statusMessage")]
    public string? StatusMessage { get; set; }

    [JsonPropertyName("config")]
    public DriveConfig Config { get; set; } = new();

    [JsonPropertyName("stats")]
    public DriveStats Stats { get; set; } = new();

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [JsonPropertyName("lastMountedAt")]
    public long? LastMountedAt { get; set; }

    [JsonPropertyName("customIconPath")]
    public string? CustomIconPath { get; set; }

    [JsonPropertyName("mountAsNetworkDrive")]
    public bool MountAsNetworkDrive { get; set; } = true;

    [JsonPropertyName("mountFolderPath")]
    public string? MountFolderPath { get; set; }

    [JsonPropertyName("mountAsPublicDrive")]
    public bool MountAsPublicDrive { get; set; }

    [JsonPropertyName("groupName")]
    public string? GroupName { get; set; }

    public bool IsFolderMount => !string.IsNullOrWhiteSpace(MountFolderPath);
    public string MountTargetDisplay => IsFolderMount ? MountFolderPath! : $"{Letter.ToUpperInvariant()}:\\";
}

public sealed class LiveTransferItem
{
    public string DriveId { get; init; } = string.Empty;
    public string DriveLetter { get; init; } = string.Empty;
    public string DriveName { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public ulong BytesTransferred { get; init; }
    public ulong TotalBytes { get; init; }
    public double SpeedBps { get; init; }
    public double Percent { get; init; }
}

public sealed class LiveTelemetrySnapshot
{
    public ulong TotalSpeedBps { get; init; }
    public ulong TotalCacheUsedBytes { get; init; }
    public List<LiveTransferItem> ActiveTransfers { get; init; } = new();
    public Dictionary<string, (ulong SpeedBps, ulong CacheBytes, int ActiveCount)> PerDrive { get; init; } = new();
}

public sealed class AppSettings
{
    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "System";

    [JsonPropertyName("accentColor")]
    public string AccentColor { get; set; } = "neutral";

    [JsonPropertyName("paneOpen")]
    public bool PaneOpen { get; set; }

    [JsonPropertyName("windowX")]
    public int? WindowX { get; set; }

    [JsonPropertyName("windowY")]
    public int? WindowY { get; set; }

    [JsonPropertyName("windowWidth")]
    public int WindowWidth { get; set; } = 1120;

    [JsonPropertyName("windowHeight")]
    public int WindowHeight { get; set; } = 740;

    [JsonPropertyName("windowMaximized")]
    public bool WindowMaximized { get; set; }

    [JsonPropertyName("autoStartOnBoot")]
    public bool AutoStartOnBoot { get; set; } = true;

    [JsonPropertyName("minimizeToTray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("cacheDirectory")]
    public string CacheDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaDrive", "Cache");

    [JsonPropertyName("maxCacheSizeGb")]
    public int MaxCacheSizeGb { get; set; } = 20;

    [JsonPropertyName("downloadBandwidthLimitKbps")]
    public int DownloadBandwidthLimitKbps { get; set; }

    [JsonPropertyName("uploadBandwidthLimitKbps")]
    public int UploadBandwidthLimitKbps { get; set; }

    [JsonPropertyName("mountEngine")]
    public string MountEngine { get; set; } = "radrive_vfs";

    [JsonPropertyName("proxyUrl")]
    public string? ProxyUrl { get; set; }

    [JsonPropertyName("bandwidthScheduleEnabled")]
    public bool BandwidthScheduleEnabled { get; set; }

    [JsonPropertyName("bandwidthScheduleStartHour")]
    public int BandwidthScheduleStartHour { get; set; } = 9;

    [JsonPropertyName("bandwidthScheduleEndHour")]
    public int BandwidthScheduleEndHour { get; set; } = 18;

    [JsonPropertyName("scheduledDownloadLimitKbps")]
    public int ScheduledDownloadLimitKbps { get; set; } = 5120;

    [JsonPropertyName("scheduledUploadLimitKbps")]
    public int ScheduledUploadLimitKbps { get; set; } = 2048;

    [JsonPropertyName("explorerContextMenuEnabled")]
    public bool ExplorerContextMenuEnabled { get; set; }

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en";

    [JsonPropertyName("languageSelected")]
    public bool LanguageSelected { get; set; }

    [JsonPropertyName("useSharedDaemon")]
    public bool UseSharedDaemon { get; set; } = true;

    [JsonPropertyName("healthWatchdogEnabled")]
    public bool HealthWatchdogEnabled { get; set; } = true;

    [JsonPropertyName("autoCheckUpdates")]
    public bool AutoCheckUpdates { get; set; } = true;
}

public sealed class SystemInfo
{
    public string OsVersion { get; set; } = "Windows 11";
    public bool WebClientServiceRunning { get; set; }
    public bool WinFspAvailable { get; set; }
    public bool EngineAvailable { get; set; }
    public string? EnginePath { get; set; }
    public bool DriverInstallerAvailable { get; set; }
    public List<string> OccupiedDriveLetters { get; set; } = new();
    public List<string> AvailableDriveLetters { get; set; } = new();
}

public sealed class TestConnectionResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class LockedFileItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string DriveLetter { get; set; } = string.Empty;
    public string DriveName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string LockedBy { get; set; } = "Office";
    public DateTimeOffset LockedAt { get; set; } = DateTimeOffset.Now;
    public ulong SizeBytes { get; set; }
}

public sealed class ActivityLogEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string DriveName { get; set; } = string.Empty;
    public string DriveLetter { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Severity { get; set; } = "Info"; // Info, Success, Warning, Error
}

public sealed class ProviderFields
{
    public bool Server { get; init; }
    public bool Port { get; init; }
    public bool Path { get; init; }
    public bool Username { get; init; }
    public bool Password { get; init; }
    public bool Token { get; init; }
    public bool Bucket { get; init; }
    public bool Region { get; init; }
    public bool Endpoint { get; init; }
    public bool UseSsl { get; init; }
    public bool LocalPath { get; init; }
}

public sealed class ProviderDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public StorageCategory Category { get; init; }
    public string Description { get; init; } = string.Empty;
    public string Glyph { get; init; } = "\uE753";
    public string ColorHex { get; init; } = "#E05A2B";
    public int? DefaultPort { get; init; }
    public bool SupportsFileLock { get; init; }
    public ProviderFields Fields { get; init; } = new();
}
