using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RaDrive.Models;
using RaDrive.Services;

namespace RaDrive.Views;

public sealed partial class DashboardPage : Page
{
    private readonly ToastController _toast;
    private readonly HashSet<string> _busyDriveIds = new();
    private readonly DispatcherTimer _telemetryTimer;

    public DashboardPage()
    {
        InitializeComponent();
        _toast = new ToastController(ToastInfoBar);
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _telemetryTimer.Tick += async (_, _) => await UpdateLiveTelemetryAsync();

        Loaded += async (_, _) =>
        {
            await RefreshAllAsync();
            _telemetryTimer.Start();
        };
        App.DriveEngine.DrivesChanged += OnDrivesChanged;
        Unloaded += (_, _) =>
        {
            _telemetryTimer.Stop();
            App.DriveEngine.DrivesChanged -= OnDrivesChanged;
        };
    }

    private async Task UpdateLiveTelemetryAsync()
    {
        if (App.MainWin?.IsWindowVisible != true) return;
        var snap = await App.DriveEngine.PollLiveTelemetryAsync();
        if (snap.TotalCacheUsedBytes > 0)
        {
            MetricCacheSub.Text = $"{DriveEngineService.FormatBytes(snap.TotalCacheUsedBytes)} used • {DriveEngineService.FormatBytes(snap.TotalSpeedBps)}/s";
        }
        else if (snap.TotalSpeedBps > 0)
        {
            MetricCacheSub.Text = $"Live I/O: {DriveEngineService.FormatBytes(snap.TotalSpeedBps)}/s";
        }
    }

    private void OnDrivesChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => _ = RefreshAllAsync(forceSystemRefresh: false));
    }

    private async Task RefreshAllAsync(bool forceSystemRefresh = false)
    {
        var drivesTask = App.DriveEngine.RefreshDriveStatesAsync();
        var sysTask = App.DriveEngine.GetSystemInfoAsync(forceSystemRefresh);
        await Task.WhenAll(drivesTask, sysTask);
        var drives = drivesTask.Result;
        var sys = sysTask.Result;
        var settings = App.Settings.Current;

        var mounted = drives.Where(d => d.Status == "mounted").ToList();
        var totalUsed = mounted.Aggregate(0UL, (acc, d) => acc + d.Stats.UsedBytes);
        var totalCap = mounted.Aggregate(0UL, (acc, d) => acc + d.Stats.TotalBytes);

        // Persistent warning for missing WinFsp
        SystemWarningBar.IsOpen = !sys.WinFspAvailable;

        // Top status card
        if (drives.Count == 0)
        {
            StatusHeadlineText.Text = "Ready — No drives configured";
        }
        else if (mounted.Count > 0)
        {
            StatusHeadlineText.Text = $"{mounted.Count} of {drives.Count} drive{(drives.Count == 1 ? "" : "s")} mounted";
        }
        else
        {
            StatusHeadlineText.Text = $"{drives.Count} drive{(drives.Count == 1 ? "" : "s")} configured — None mounted";
        }

        var successBrush = (Brush)Application.Current.Resources["SuccessDotBrush"];
        var warnBrush = (Brush)Application.Current.Resources["WarningDotBrush"];
        var dangerBrush = (Brush)Application.Current.Resources["DangerDotBrush"];
        var mutedBrush = (Brush)Application.Current.Resources["MutedPillBrush"];

        TopEngineDot.Fill = sys.EngineAvailable ? successBrush : dangerBrush;
        TopEngineLabel.Text = sys.EngineAvailable ? "Engine ready" : "Engine missing";
        PillEngineDot.Fill = TopEngineDot.Fill;
        PillEngineText.Text = sys.EngineAvailable ? "RaDrive Engine: Ready" : "RaDrive Engine: Not Found";

        TopWinFspDot.Fill = sys.WinFspAvailable ? successBrush : warnBrush;
        TopWinFspLabel.Text = sys.WinFspAvailable ? "WinFsp active" : "WinFsp not installed";
        PillWinFspDot.Fill = TopWinFspDot.Fill;
        PillWinFspText.Text = sys.WinFspAvailable ? "WinFsp: Installed" : "WinFsp: Optional / Missing";

        TopWebClientDot.Fill = sys.WebClientServiceRunning ? successBrush : mutedBrush;
        TopWebClientLabel.Text = sys.WebClientServiceRunning ? "WebClient running" : "WebClient stopped";

        var bwLimited = settings.DownloadBandwidthLimitKbps > 0 || settings.UploadBandwidthLimitKbps > 0;
        PillThrottleDot.Fill = bwLimited ? warnBrush : successBrush;
        PillThrottleText.Text = bwLimited
            ? $"Throttle: ↓{(settings.DownloadBandwidthLimitKbps > 0 ? $"{settings.DownloadBandwidthLimitKbps} KB/s" : "∞")} ↑{(settings.UploadBandwidthLimitKbps > 0 ? $"{settings.UploadBandwidthLimitKbps} KB/s" : "∞")}"
            : "Bandwidth: Unlimited";

        // Metrics strip
        MetricMountedValue.Text = $"{mounted.Count} / {drives.Count}";
        MetricMountedSub.Text = mounted.Count > 0
            ? string.Join(", ", mounted.Select(d => $"{d.Letter}:")) + " active"
            : "No active drive letters";

        MetricStorageValue.Text = totalCap > 0 ? DriveEngineService.FormatBytes(totalUsed) : "0 B";
        MetricStorageSub.Text = totalCap > 0
            ? $"of {DriveEngineService.FormatBytes(totalCap)} total"
            : "Across mounted volumes";

        MetricCacheValue.Text = $"{settings.MaxCacheSizeGb} GB";
        MetricCacheSub.Text = "VFS full-cache limit";

        MetricLettersValue.Text = sys.AvailableDriveLetters.Count.ToString();
        MetricLettersSub.Text = $"{sys.OccupiedDriveLetters.Count} letters in use";

        MountAllBtn.IsEnabled = drives.Any(d => d.Status != "mounted");
        UnmountAllBtn.IsEnabled = mounted.Count > 0;

        DriveCountBadge.Text = drives.Count == 1 ? "1 drive" : $"{drives.Count} drives";
        var filter = DriveFilterBox?.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrEmpty(filter)
            ? drives
            : drives.Where(d =>
                d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                d.Letter.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                d.Provider.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (d.MountFolderPath?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false))
              .ToList();
        RenderDriveRows(filtered);
    }

    private void DriveFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var drives = App.DriveEngine.GetDrives();
        var filter = DriveFilterBox.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrEmpty(filter)
            ? drives
            : drives.Where(d =>
                d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                d.Letter.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                d.Provider.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (d.MountFolderPath?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false))
              .ToList();
        RenderDriveRows(filtered);
    }

    private void AddDriveAccelerator_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = OpenAddDriveAsync(null);
    }

    private void RefreshAccelerator_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = RefreshAllAsync(forceSystemRefresh: true);
    }

    private void SearchAccelerator_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        DriveFilterBox.Focus(FocusState.Programmatic);
    }

    private void RenderDriveRows(List<DriveItem> drives)
    {
        DrivesListPanel.Children.Clear();
        EmptyStatePanel.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrivesListPanel.Visibility = drives.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var successDot = (Brush)Application.Current.Resources["SuccessDotBrush"];
        var dangerDot = (Brush)Application.Current.Resources["DangerDotBrush"];
        var warnDot = (Brush)Application.Current.Resources["WarningDotBrush"];
        var mutedBg = (Brush)Application.Current.Resources["MutedPillBrush"];
        var divider = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

        for (int i = 0; i < drives.Count; i++)
        {
            var drive = drives[i];
            var def = ProviderCatalog.GetById(drive.Provider);
            var isMounted = drive.Status == "mounted";
            var isError = drive.Status == "error";
            var isBusy = _busyDriveIds.Contains(drive.Id);

            var rowGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Letter badge
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name & target
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) }); // Storage / status
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Actions

            // Drive letter or folder mount badge
            var letterBadge = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(8),
                Background = isMounted
                    ? (Brush)Application.Current.Resources["SuccessSubtleBrush"]
                    : isError
                        ? (Brush)Application.Current.Resources["DangerSubtleBrush"]
                        : mutedBg,
                Child = drive.IsFolderMount
                    ? new FontIcon
                    {
                        Glyph = "\uE8B7",
                        FontSize = 16,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = isMounted
                            ? successDot
                            : isError
                                ? dangerDot
                                : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                    }
                    : new TextBlock
                    {
                        Text = $"{drive.Letter.ToUpperInvariant()}:",
                        FontSize = 15,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = isMounted
                            ? successDot
                            : isError
                                ? dangerDot
                                : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                    }
            };
            Grid.SetColumn(letterBadge, 0);
            rowGrid.Children.Add(letterBadge);

            // Name, provider, target
            var targetSummary = drive.Provider == "local_disk"
                ? drive.Config.LocalPath ?? "Local folder"
                : drive.Config.Endpoint ?? $"{drive.Config.Server ?? def.Name}{(drive.Config.RemotePath is { Length: > 0 } rp ? rp : "")}";

            var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleRow.Children.Add(new TextBlock
            {
                Text = drive.Name,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            titleRow.Children.Add(new Border
            {
                Background = mutedBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = def.Name, FontSize = 11, Opacity = 0.8 }
            });
            if (drive.ReadOnly)
            {
                titleRow.Children.Add(new Border
                {
                    Background = mutedBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "Read-Only", FontSize = 11, Opacity = 0.75 }
                });
            }
            if (drive.Config.EnableCrypt)
            {
                titleRow.Children.Add(new Border
                {
                    Background = (Brush)Application.Current.Resources["SuccessSubtleBrush"],
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "Encrypted", FontSize = 11, Foreground = successDot }
                });
            }
            if (drive.MountAsNetworkDrive)
            {
                titleRow.Children.Add(new Border
                {
                    Background = mutedBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "Network", FontSize = 11, Opacity = 0.75 }
                });
            }
            infoStack.Children.Add(titleRow);

            var subText = new TextBlock
            {
                Text = isError && !string.IsNullOrWhiteSpace(drive.StatusMessage) ? drive.StatusMessage : targetSummary,
                FontSize = 12,
                Opacity = isError ? 1.0 : 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (isError) subText.Foreground = dangerDot;
            ToolTipService.SetToolTip(subText, subText.Text);
            infoStack.Children.Add(subText);

            Grid.SetColumn(infoStack, 1);
            rowGrid.Children.Add(infoStack);

            // Status & Storage column
            var statusStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            statusRow.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = isBusy ? warnDot : isMounted ? successDot : isError ? dangerDot : mutedBg,
                VerticalAlignment = VerticalAlignment.Center
            });
            statusRow.Children.Add(new TextBlock
            {
                Text = isBusy ? "Working..." : isMounted ? "Mounted" : isError ? "Error" : "Disconnected",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            statusStack.Children.Add(statusRow);

            if (isMounted && drive.Stats.TotalBytes > 0)
            {
                var pct = Math.Clamp((double)drive.Stats.UsedBytes / drive.Stats.TotalBytes * 100.0, 0, 100);
                statusStack.Children.Add(new ProgressBar { Value = pct, Maximum = 100, Height = 4 });
                statusStack.Children.Add(new TextBlock
                {
                    Text = $"{DriveEngineService.FormatBytes(drive.Stats.UsedBytes)} / {DriveEngineService.FormatBytes(drive.Stats.TotalBytes)}",
                    FontSize = 11,
                    Opacity = 0.65
                });
            }
            Grid.SetColumn(statusStack, 2);
            rowGrid.Children.Add(statusStack);

            // Compact inline action buttons
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            var mountBtn = new Button
            {
                Content = isMounted ? "Unmount" : "Mount",
                Padding = new Thickness(12, 5, 12, 5),
                Height = 30,
                FontSize = 12,
                IsEnabled = !isBusy
            };
            if (!isMounted) mountBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            mountBtn.Click += async (_, _) => await ToggleMountAsync(drive);
            actions.Children.Add(mountBtn);

            if (isMounted)
            {
                var explorerBtn = new Button
                {
                    Width = 32,
                    Height = 30,
                    Padding = new Thickness(0),
                    Content = new FontIcon { Glyph = "\uE8B7", FontSize = 13 }
                };
                ToolTipService.SetToolTip(explorerBtn, $"Open {drive.MountTargetDisplay} in File Explorer");
                explorerBtn.Click += (_, _) => App.DriveEngine.OpenDriveInExplorer(drive);
                actions.Children.Add(explorerBtn);
            }

            var detailsBtn = new Button
            {
                Width = 32,
                Height = 30,
                Padding = new Thickness(0),
                Content = new FontIcon { Glyph = "\uE946", FontSize = 13 }
            };
            ToolTipService.SetToolTip(detailsBtn, "Drive details");
            detailsBtn.Click += async (_, _) => await DriveDialogs.ShowDriveDetailsAsync(XamlRoot, drive);
            actions.Children.Add(detailsBtn);

            var editBtn = new Button
            {
                Width = 32,
                Height = 30,
                Padding = new Thickness(0),
                Content = new FontIcon { Glyph = "\uE70F", FontSize = 13 },
                IsEnabled = !isMounted && !isBusy
            };
            ToolTipService.SetToolTip(editBtn, isMounted ? "Unmount drive to edit settings" : "Edit drive");
            editBtn.Click += async (_, _) =>
            {
                var updated = await DriveDialogs.ShowAddOrEditDriveAsync(XamlRoot, drive);
                if (updated is not null)
                {
                    _toast.Show("Drive Saved", $"Updated configuration for {updated.Name} ({updated.Letter}:).", InfoBarSeverity.Success);
                    await RefreshAllAsync();
                }
            };
            actions.Children.Add(editBtn);

            var deleteBtn = new Button
            {
                Width = 32,
                Height = 30,
                Padding = new Thickness(0),
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 13 },
                IsEnabled = !isBusy
            };
            ToolTipService.SetToolTip(deleteBtn, "Remove drive");
            deleteBtn.Click += async (_, _) =>
            {
                if (await DriveDialogs.ConfirmDeleteDriveAsync(XamlRoot, drive))
                {
                    await App.DriveEngine.DeleteDriveAsync(drive.Id);
                    _toast.Show("Drive Removed", $"{drive.Name} ({drive.Letter}:) was removed.", InfoBarSeverity.Informational);
                    await RefreshAllAsync();
                }
            };
            actions.Children.Add(deleteBtn);

            Grid.SetColumn(actions, 3);
            rowGrid.Children.Add(actions);

            DrivesListPanel.Children.Add(rowGrid);

            if (i < drives.Count - 1)
            {
                DrivesListPanel.Children.Add(new Border { Height = 1, Background = divider });
            }
        }
    }

    private async Task ToggleMountAsync(DriveItem drive)
    {
        if (drive.Status == "mounted")
        {
            var confirmed = await DriveDialogs.ConfirmUnmountDriveAsync(XamlRoot, drive);
            if (!confirmed) return;
        }

        _busyDriveIds.Add(drive.Id);
        await RefreshAllAsync();

        try
        {
            if (drive.Status == "mounted")
            {
                var (ok, msg, _) = await App.DriveEngine.UnmountDriveAsync(drive.Id);
                _toast.Show(ok ? "Drive Unmounted" : "Unmount Failed", msg, ok ? InfoBarSeverity.Informational : InfoBarSeverity.Error);
            }
            else
            {
                var (ok, msg, _) = await App.DriveEngine.MountDriveAsync(drive.Id);
                if (ok)
                {
                    _toast.Show(
                        "Drive Mounted",
                        msg,
                        InfoBarSeverity.Success,
                        actionLabel: "Open Explorer",
                        onAction: () => App.DriveEngine.OpenInExplorer(drive.Letter));
                }
                else
                {
                    _toast.Show("Mount Failed", msg, InfoBarSeverity.Error);
                }
            }
        }
        finally
        {
            _busyDriveIds.Remove(drive.Id);
            await RefreshAllAsync();
        }
    }

    private async void AddDrive_Click(object sender, RoutedEventArgs e)
    {
        await OpenAddDriveAsync(null);
    }

    private async void QuickAddProvider_Click(object sender, RoutedEventArgs e)
    {
        var providerId = (sender as FrameworkElement)?.Tag as string;
        await OpenAddDriveAsync(providerId);
    }

    private async Task OpenAddDriveAsync(string? providerId)
    {
        var added = await DriveDialogs.ShowAddOrEditDriveAsync(XamlRoot, preselectedProviderId: providerId);
        if (added is not null)
        {
            _toast.Show(
                "Drive Added",
                $"{added.Name} ({added.Letter}:) is ready to mount.",
                InfoBarSeverity.Success,
                actionLabel: "Mount Now",
                onAction: () => _ = ToggleMountAsync(added));
            await RefreshAllAsync();
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAllAsync(forceSystemRefresh: true);
        _toast.Show("Refreshed", "Drive status and system health updated.", InfoBarSeverity.Informational);
    }

    private async void MountAll_Click(object sender, RoutedEventArgs e)
    {
        var unmounted = App.DriveEngine.GetDrives().Where(d => d.Status != "mounted").ToList();
        if (unmounted.Count == 0) return;

        int succeeded = 0;
        foreach (var d in unmounted)
        {
            _busyDriveIds.Add(d.Id);
            await RefreshAllAsync();
            var (ok, _, _) = await App.DriveEngine.MountDriveAsync(d.Id);
            if (ok) succeeded++;
            _busyDriveIds.Remove(d.Id);
        }

        await RefreshAllAsync();
        _toast.Show(
            "Mount All Complete",
            $"Mounted {succeeded} of {unmounted.Count} drive(s).",
            succeeded == unmounted.Count ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private async void UnmountAll_Click(object sender, RoutedEventArgs e)
    {
        var mounted = App.DriveEngine.GetDrives().Where(d => d.Status == "mounted").ToList();
        if (mounted.Count == 0) return;

        var confirmed = await DriveDialogs.ConfirmUnmountAllAsync(XamlRoot, mounted);
        if (!confirmed) return;

        await App.DriveEngine.DisconnectAllMountedAsync();
        await RefreshAllAsync();
        _toast.Show("All Drives Unmounted", "All mounted RaDrive volumes have been disconnected.", InfoBarSeverity.Informational);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        App.MainWin?.NavigateTo("settings");
    }
}
