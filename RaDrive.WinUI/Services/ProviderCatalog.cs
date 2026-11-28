using RaDrive.Models;

namespace RaDrive.Services;

public static class ProviderCatalog
{
    public static readonly IReadOnlyList<(StorageCategory Category, string Label, string Glyph)> Categories =
    [
        (StorageCategory.Personal, "Personal Cloud", "\uE77B"),
        (StorageCategory.Enterprise, "Enterprise", "\uE731"),
        (StorageCategory.Object, "Object Storage", "\uE968"),
        (StorageCategory.Nas, "NAS / Protocols", "\uE839"),
        (StorageCategory.Local, "Local / Cache", "\uEDA2")
    ];

    public static readonly IReadOnlyList<ProviderDefinition> All =
    [
        // Personal
        new ProviderDefinition
        {
            Id = "google_drive", Name = "Google Drive", Category = StorageCategory.Personal,
            Description = "Mount Google Drive personal account directly as a Windows disk.",
            Glyph = "\uE753", ColorHex = "#4285F4", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "onedrive", Name = "OneDrive", Category = StorageCategory.Personal,
            Description = "Microsoft OneDrive personal cloud drive.",
            Glyph = "\uE753", ColorHex = "#0078D4", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "dropbox", Name = "Dropbox", Category = StorageCategory.Personal,
            Description = "Dropbox cloud storage direct integration.",
            Glyph = "\uE7B8", ColorHex = "#0061FF", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "mega", Name = "MEGA", Category = StorageCategory.Personal,
            Description = "End-to-end encrypted MEGA cloud storage.",
            Glyph = "\uE72E", ColorHex = "#D9272E", SupportsFileLock = false,
            Fields = new() { Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "pcloud", Name = "pCloud", Category = StorageCategory.Personal,
            Description = "Secure European cloud storage with streaming support.",
            Glyph = "\uE753", ColorHex = "#13B5EA", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "box", Name = "Box", Category = StorageCategory.Personal,
            Description = "Box personal storage gateway.",
            Glyph = "\uE7B8", ColorHex = "#0061D5", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "yandex", Name = "Yandex Disk", Category = StorageCategory.Personal,
            Description = "Yandex Disk WebDAV / API mount.",
            Glyph = "\uEDA2", ColorHex = "#FC3F1D", SupportsFileLock = true,
            Fields = new() { Username = true, Password = true }
        },

        // Enterprise
        new ProviderDefinition
        {
            Id = "google_workspace", Name = "Google Workspace", Category = StorageCategory.Enterprise,
            Description = "Google Workspace Shared Drives & enterprise organization.",
            Glyph = "\uE731", ColorHex = "#0F9D58", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "microsoft_365", Name = "Microsoft 365", Category = StorageCategory.Enterprise,
            Description = "OneDrive for Business & Microsoft 365 enterprise storage.",
            Glyph = "\uE731", ColorHex = "#D83B01", SupportsFileLock = true,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "sharepoint", Name = "SharePoint", Category = StorageCategory.Enterprise,
            Description = "Microsoft SharePoint document libraries & team sites.",
            Glyph = "\uE72D", ColorHex = "#008272", SupportsFileLock = true,
            Fields = new() { Server = true, Token = true, Path = true }
        },
        new ProviderDefinition
        {
            Id = "box_business", Name = "Box Business", Category = StorageCategory.Enterprise,
            Description = "Enterprise Box workspaces with file locking compliance.",
            Glyph = "\uE821", ColorHex = "#0061D5", SupportsFileLock = true,
            Fields = new() { Token = true }
        },

        // Object Storage
        new ProviderDefinition
        {
            Id = "s3", Name = "AWS S3", Category = StorageCategory.Object,
            Description = "Amazon Simple Storage Service standard or Glacier buckets.",
            Glyph = "\uE968", ColorHex = "#FF9900", SupportsFileLock = false,
            Fields = new() { Bucket = true, Region = true, Username = true, Password = true, Endpoint = true }
        },
        new ProviderDefinition
        {
            Id = "minio", Name = "MinIO", Category = StorageCategory.Object,
            Description = "Self-hosted high-performance S3 compatible object storage.",
            Glyph = "\uE968", ColorHex = "#C72C41", DefaultPort = 9000, SupportsFileLock = false,
            Fields = new() { Endpoint = true, Bucket = true, Username = true, Password = true, UseSsl = true }
        },
        new ProviderDefinition
        {
            Id = "r2", Name = "Cloudflare R2", Category = StorageCategory.Object,
            Description = "Zero-egress fee object storage with S3 compatible API.",
            Glyph = "\uE945", ColorHex = "#F38020", SupportsFileLock = false,
            Fields = new() { Endpoint = true, Bucket = true, Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "wasabi", Name = "Wasabi Hot Cloud", Category = StorageCategory.Object,
            Description = "Affordable, predictable hot cloud storage.",
            Glyph = "\uE81E", ColorHex = "#00C853", SupportsFileLock = false,
            Fields = new() { Region = true, Bucket = true, Username = true, Password = true, Endpoint = true }
        },
        new ProviderDefinition
        {
            Id = "b2", Name = "Backblaze B2", Category = StorageCategory.Object,
            Description = "Backblaze B2 Cloud Storage S3 compatible endpoint.",
            Glyph = "\uE968", ColorHex = "#E02020", SupportsFileLock = false,
            Fields = new() { Endpoint = true, Bucket = true, Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "azure_blob", Name = "Azure Blob Storage", Category = StorageCategory.Object,
            Description = "Microsoft Azure Blob container storage.",
            Glyph = "\uE964", ColorHex = "#0089D6", SupportsFileLock = false,
            Fields = new() { Endpoint = true, Bucket = true, Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "digitalocean", Name = "DigitalOcean Spaces", Category = StorageCategory.Object,
            Description = "S3-compatible object storage with built-in CDN.",
            Glyph = "\uE774", ColorHex = "#0080FF", SupportsFileLock = false,
            Fields = new() { Region = true, Bucket = true, Username = true, Password = true, Endpoint = true }
        },

        // NAS / Protocols
        new ProviderDefinition
        {
            Id = "webdav", Name = "WebDAV", Category = StorageCategory.Nas,
            Description = "Standard WebDAV protocol server (Nextcloud, Apache, NGINX, IIS).",
            Glyph = "\uE774", ColorHex = "#6366F1", DefaultPort = 443, SupportsFileLock = true,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true, UseSsl = true }
        },
        new ProviderDefinition
        {
            Id = "sftp", Name = "SFTP (SSH)", Category = StorageCategory.Nas,
            Description = "Secure File Transfer Protocol over SSH.",
            Glyph = "\uE756", ColorHex = "#10B981", DefaultPort = 22, SupportsFileLock = true,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "ftp", Name = "FTP / FTPS", Category = StorageCategory.Nas,
            Description = "File Transfer Protocol standard / SSL.",
            Glyph = "\uE839", ColorHex = "#F59E0B", DefaultPort = 21, SupportsFileLock = false,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true, UseSsl = true }
        },
        new ProviderDefinition
        {
            Id = "nextcloud", Name = "Nextcloud", Category = StorageCategory.Nas,
            Description = "Nextcloud hub & self-hosted collaboration platform.",
            Glyph = "\uE753", ColorHex = "#0082C9", DefaultPort = 443, SupportsFileLock = true,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true, UseSsl = true }
        },
        new ProviderDefinition
        {
            Id = "synology", Name = "Synology NAS", Category = StorageCategory.Nas,
            Description = "Synology DiskStation WebDAV / FileStation gateway.",
            Glyph = "\uE968", ColorHex = "#2B579A", DefaultPort = 5006, SupportsFileLock = true,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true, UseSsl = true }
        },
        new ProviderDefinition
        {
            Id = "qnap", Name = "QNAP NAS", Category = StorageCategory.Nas,
            Description = "QNAP Turbo NAS WebDAV / remote access.",
            Glyph = "\uEDA2", ColorHex = "#00539B", DefaultPort = 8081, SupportsFileLock = true,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true, UseSsl = true }
        },
        new ProviderDefinition
        {
            Id = "smb", Name = "SMB / CIFS Share", Category = StorageCategory.Nas,
            Description = "Windows / Samba LAN & VPN network file shares.",
            Glyph = "\uE839", ColorHex = "#0EA5E9", DefaultPort = 445, SupportsFileLock = true,
            Fields = new() { Server = true, Port = true, Path = true, Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "google_photos", Name = "Google Photos", Category = StorageCategory.Personal,
            Description = "Browse and mount Google Photos media library.",
            Glyph = "\uE91B", ColorHex = "#34A853", SupportsFileLock = false,
            Fields = new() { Token = true }
        },
        new ProviderDefinition
        {
            Id = "koofr", Name = "Koofr", Category = StorageCategory.Personal,
            Description = "Privacy-first European cloud storage.",
            Glyph = "\uE753", ColorHex = "#10B981", SupportsFileLock = false,
            Fields = new() { Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "hidrive", Name = "STRATO HiDrive", Category = StorageCategory.Personal,
            Description = "STRATO HiDrive secure cloud storage over WebDAV.",
            Glyph = "\uE753", ColorHex = "#2563EB", SupportsFileLock = true,
            Fields = new() { Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "linode", Name = "Linode / Akamai Object Storage", Category = StorageCategory.Object,
            Description = "S3-compatible Akamai / Linode Object Storage.",
            Glyph = "\uE968", ColorHex = "#02B159", SupportsFileLock = false,
            Fields = new() { Endpoint = true, Region = true, Bucket = true, Username = true, Password = true }
        },
        new ProviderDefinition
        {
            Id = "oracle_s3", Name = "Oracle Cloud Object Storage", Category = StorageCategory.Object,
            Description = "Oracle Cloud Infrastructure S3-compatible buckets.",
            Glyph = "\uE968", ColorHex = "#C74634", SupportsFileLock = false,
            Fields = new() { Endpoint = true, Region = true, Bucket = true, Username = true, Password = true }
        },

        // Local
        new ProviderDefinition
        {
            Id = "local_disk", Name = "Local Directory / Cache", Category = StorageCategory.Local,
            Description = "Mount any local directory or network share as a dedicated drive letter.",
            Glyph = "\uE8B7", ColorHex = "#8B5CF6", SupportsFileLock = true,
            Fields = new() { LocalPath = true }
        }
    ];

    public static ProviderDefinition GetById(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? All.First(p => p.Id == "webdav");

    public static string? GetRcloneAuthorizeBackend(string providerId) => providerId switch
    {
        "google_drive" or "google_workspace" => "drive",
        "google_photos" => "google photos",
        "onedrive" or "microsoft_365" or "sharepoint" => "onedrive",
        "dropbox" => "dropbox",
        "box" or "box_business" => "box",
        "pcloud" => "pcloud",
        _ => null
    };

    public static bool IsOAuthProvider(string providerId) =>
        GetRcloneAuthorizeBackend(providerId) is not null;

    public static bool SupportsDriveDiscovery(string providerId) =>
        providerId is "onedrive" or "microsoft_365" or "sharepoint" or "google_workspace";
}
