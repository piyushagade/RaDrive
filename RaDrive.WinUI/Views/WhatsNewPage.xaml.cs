using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RaDrive.Views;

public sealed partial class WhatsNewPage : Page
{
    private sealed record ReleaseNotesEntry(
        string Version,
        string Date,
        string Headline,
        bool IsLatest,
        string[] Highlights);

    private static readonly ReleaseNotesEntry[] Releases =
    [
        new(
            Version: "v2.4.0",
            Date: "Current Release",
            Headline: "In-App Auto-Updater, Shared rclone rcd Daemon, Public Drives, Workspaces, Watchdog & i18n",
            IsLatest: true,
            Highlights:
            [
                "Added an in-app GitHub Release Auto-Updater with automatic startup check, Check for Updates button in About, SHA-256 verification against SHA256SUMS.txt, and guided installer launch.",
                "Added a Single-Process Multi-Mount Engine (rclone rcd) that shares one background engine daemon across mounted drives via RC /mount/mount and /mount/unmount, cutting memory footprint and speeding up mounts.",
                "Added Public Drive mode (-o uid=-1,gid=-1 / AllowOther) so mounted drives are visible to elevated Administrator applications.",
                "Added Workspace Groups to organize drives (e.g., Work, Home NAS, Media) with 1-click Mount Group / Unmount Group pills on the Dashboard.",
                "Added a 30-second Auto-Reconnect Health Watchdog that automatically recovers dropped VPN or remote mounts.",
                "Added Multi-Language UI support (English, Español, Français, Deutsch, 日本語, 한국어, 中文, हिन्दी) selectable live in Settings."
            ]),
        new(
            Version: "v2.3.1",
            Date: "Previous Release",
            Headline: "Folder Mounts, Remote Browser, Proxy & Bandwidth Schedules, Explorer Menu & 31 Providers",
            IsLatest: false,
            Highlights:
            [
                "Added Mount to Local Folder (NTFS Mount Point) so remote drives can mount directly into a folder path without consuming a Windows drive letter.",
                "Added an interactive Remote Folder Browser (Browse...) inside Add / Edit Drive to navigate remote directories before saving.",
                "Added Global and Per-Drive HTTP/HTTPS/SOCKS5 Proxy support, Ignore Self-Signed SSL Certificates, FTP Explicit/Implicit TLS & EPSV options, and Cloud Trash toggle.",
                "Added Time-of-Day Bandwidth Scheduling in Settings applied live to running mounts via rclone RC without disconnecting.",
                "Added a per-user File Explorer Context Menu (Force Refresh from Cloud, Copy Cloud Share Link, Open RaDrive) requiring zero admin elevation.",
                "Added Dashboard drive filter/search (Ctrl+F), keyboard shortcuts (Ctrl+N, F5), persistent audit.log export, and 6 new storage providers: SMB/CIFS, Google Photos, Koofr, STRATO HiDrive, Linode Object Storage, and Oracle Cloud S3."
            ]),
        new(
            Version: "v2.2.0",
            Date: "Previous Release",
            Headline: "Zero-Knowledge Encryption, Live RC Telemetry, Custom Icons & Profile Backup",
            IsLatest: false,
            Highlights:
            [
                "Added optional Zero-Knowledge Encryption (rclone crypt) with password, salt, and filename encryption modes, plus per-user Windows DPAPI protection for saved credentials in drives.json.",
                "Added real-time rclone RC API telemetry displaying live file transfers with progress bars, throughput speeds (MB/s), and VFS cache usage on Dashboard and Activity.",
                "Added automatic drive reconnection on app startup, wake-from-sleep (WM_POWERBROADCAST), and network recovery for auto-mount drives.",
                "Added SSH private key authentication (.pem / OpenSSH + optional passphrase), Network Drive vs. Local Fixed Disk mount mode, and per-drive VFS tuning (cache mode, dir-cache TTL, read-ahead, custom flags).",
                "Added custom Windows Explorer drive icons (.ico, .png, or 6 built-in presets: Cloud, NAS, Vault, Media, Work, Dev) applied via per-user registry with zero admin prompts.",
                "Added per-drive quick actions in the system tray flyout, live engine log viewer with Copy Diagnostics in Drive Details, and JSON Export / Import for drive profiles in Settings."
            ]),
        new(
            Version: "v2.1.0",
            Date: "Previous Release",
            Headline: "All 25 Storage Providers, OAuth2 Browser Sign-In & Fluent Redesign",
            IsLatest: false,
            Highlights:
            [
                "Implemented all remaining cloud, enterprise, and object storage providers: Google Drive, OneDrive, Dropbox, Box, Box Business, pCloud, Google Workspace, Microsoft 365, SharePoint, Azure Blob Storage, MEGA, Yandex Disk, Wasabi, and DigitalOcean Spaces.",
                "Added browser-based OAuth2 sign-in with automatic drive and document library discovery for OneDrive, Microsoft 365, SharePoint, and Google Workspace Shared Drives, complete with a RaDrive-branded authorization confirmation page.",
                "Redesigned the RaDrive app logo in a crisp flat-front Windows 11 Fluent style with a brushed-silver drive dock and sky-cyan cloud for clear taskbar legibility.",
                "Upgraded the system tray flyout with DPI-aware dynamic sizing, native Windows 11 DWM rounded corners, acrylic backdrop, and a Quit RaDrive menu item.",
                "Polished the Add / Edit Drive dialog with grouped Mount Options and Test Connection cards, plus disabled indicators for occupied Windows drive letters and already-assigned RaDrive letters.",
                "Added dedicated What's New and About RaDrive views in the sidebar."
            ]),
        new(
            Version: "v2.0.0",
            Date: "Initial WinUI 3 Release",
            Headline: "Native Windows 11 WinUI 3 Gateway",
            IsLatest: false,
            Highlights:
            [
                "Built RaDrive as a native Windows 11 WinUI 3 desktop app featuring Mica backdrop, custom extended title bar, and customizable Fluent accent themes.",
                "Integrated rclone + WinFsp virtual filesystem mounting for WebDAV, SFTP, FTP/FTPS, Nextcloud, Synology NAS, QNAP NAS, AWS S3, MinIO, Cloudflare R2, Backblaze B2, and Local Directories.",
                "Added Dashboard drive management cards, live Activity & Office File Lock inspector, configurable cache/bandwidth limits, and system tray integration."
            ])
    ];

    public WhatsNewPage()
    {
        InitializeComponent();
        Loaded += (_, _) => RenderReleases();
    }

    private void RenderReleases()
    {
        ReleasesPanel.Children.Clear();

        var cardBg = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        var cardStroke = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var mutedBg = (Brush)Application.Current.Resources["MutedPillBrush"];
        var accentBg = (Brush)Application.Current.Resources["SuccessSubtleBrush"];
        var accentFg = (Brush)Application.Current.Resources["SuccessDotBrush"];
        var divider = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

        foreach (var rel in Releases)
        {
            var stack = new StackPanel { Spacing = 10 };

            // Top row: Version badge + Latest pill + Headline + Date
            var headerRow = new Grid { ColumnSpacing = 10 };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            badges.Children.Add(new Border
            {
                Background = mutedBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Child = new TextBlock
                {
                    Text = rel.Version,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                }
            });

            if (rel.IsLatest)
            {
                badges.Children.Add(new Border
                {
                    Background = accentBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 3, 8, 3),
                    Child = new TextBlock
                    {
                        Text = "Latest",
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = accentFg
                    }
                });
            }

            Grid.SetColumn(badges, 0);
            headerRow.Children.Add(badges);

            var headline = new TextBlock
            {
                Text = rel.Headline,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(headline, 1);
            headerRow.Children.Add(headline);

            var dateText = new TextBlock
            {
                Text = rel.Date,
                FontSize = 12,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dateText, 2);
            headerRow.Children.Add(dateText);

            stack.Children.Add(headerRow);
            stack.Children.Add(new Border { Height = 1, Background = divider });

            var bullets = new StackPanel { Spacing = 6 };
            foreach (var h in rel.Highlights)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new Border
                {
                    Width = 5,
                    Height = 5,
                    CornerRadius = new CornerRadius(3),
                    Background = rel.IsLatest ? accentFg : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    Margin = new Thickness(2, 7, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(dot, 0);

                var text = new TextBlock
                {
                    Text = h,
                    FontSize = 13,
                    Opacity = 0.85,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(text, 1);

                row.Children.Add(dot);
                row.Children.Add(text);
                bullets.Children.Add(row);
            }

            stack.Children.Add(bullets);

            ReleasesPanel.Children.Add(new Border
            {
                Background = cardBg,
                BorderBrush = cardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 16, 18, 16),
                Child = stack
            });
        }
    }
}
