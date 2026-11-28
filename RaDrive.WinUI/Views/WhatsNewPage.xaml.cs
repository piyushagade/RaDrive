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
            Version: "v2.1.0",
            Date: "Current Release",
            Headline: "All 25 Storage Providers, OAuth2 Browser Sign-In & Fluent Redesign",
            IsLatest: true,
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
