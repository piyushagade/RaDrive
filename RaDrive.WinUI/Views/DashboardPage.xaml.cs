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
    private string? _activeGroupFilter;
    private UpdateCheckResult? _pendingUpdate;
    private static bool _startupUpdateChecked;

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
            if (!_startupUpdateChecked)
            {
                _startupUpdateChecked = true;
                _ = CheckForStartupUpdateAsync();
            }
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
        RenderWorkspaceGroupTabs(drives);
        RenderDriveRows(ApplyDriveFilters(drives));
    }

    private List<DriveItem> ApplyDriveFilters(List<DriveItem> drives)
    {
        var filter = DriveFilterBox?.Text?.Trim() ?? string.Empty;
        return drives.Where(d =>
            (string.IsNullOrEmpty(_activeGroupFilter) || string.Equals(d.GroupName, _activeGroupFilter, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(filter) ||
             d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
             d.Letter.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
             d.Provider.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
             (d.GroupName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
             (d.MountFolderPath?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)))
          .ToList();
    }

    private void RenderWorkspaceGroupTabs(List<DriveItem> drives)
    {
        var groups = drives
            .Select(d => d.GroupName?.Trim())
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (groups.Count == 0)
        {
            _activeGroupFilter = null;
            WorkspaceGroupsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        WorkspaceGroupsPanel.Visibility = Visibility.Visible;
        WorkspaceGroupsPanel.Children.Clear();

        void AddTab(string label, string? groupKey)
        {
            var isSelected = string.Equals(_activeGroupFilter, groupKey, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = label,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 3, 10, 3),
                FontSize = 11
            };
            if (isSelected) btn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            btn.Click += (_, _) =>
            {
                _activeGroupFilter = groupKey;
                RenderWorkspaceGroupTabs(drives);
                RenderDriveRows(ApplyDriveFilters(drives));
            };
            WorkspaceGroupsPanel.Children.Add(btn);
        }

        AddTab("All Workspaces", null);
        foreach (var g in groups) AddTab(g!, g);

        if (!string.IsNullOrEmpty(_activeGroupFilter))
        {
            var grpName = _activeGroupFilter;
            var mountGrpBtn = new Button { Content = $"Mount {grpName}", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            mountGrpBtn.Click += async (_, _) =>
            {
                var targets = App.DriveEngine.GetDrives()
                    .Where(d => string.Equals(d.GroupName, grpName, StringComparison.OrdinalIgnoreCase) && d.Status != "mounted")
                    .ToList();
                int okCount = 0;
                foreach (var d in targets)
                {
                    var (ok, _, _) = await App.DriveEngine.MountDriveAsync(d.Id);
                    if (ok) okCount++;
                }
                await RefreshAllAsync();
                _toast.Show("Workspace Mounted", $"Mounted {okCount} of {targets.Count} drive(s) in {grpName}.", InfoBarSeverity.Success);
            };
            WorkspaceGroupsPanel.Children.Add(mountGrpBtn);

            var unmountGrpBtn = new Button { Content = $"Unmount {grpName}", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            unmountGrpBtn.Click += async (_, _) =>
            {
                var targets = App.DriveEngine.GetDrives()
                    .Where(d => string.Equals(d.GroupName, grpName, StringComparison.OrdinalIgnoreCase) && d.Status == "mounted")
                    .ToList();
                if (targets.Count == 0) return;
                if (!await DriveDialogs.ConfirmUnmountAllAsync(XamlRoot, targets)) return;
                foreach (var d in targets) await App.DriveEngine.UnmountDriveAsync(d.Id);
                await RefreshAllAsync();
                _toast.Show("Workspace Unmounted", $"Disconnected {targets.Count} drive(s) in {grpName}.", InfoBarSeverity.Informational);
            };
            WorkspaceGroupsPanel.Children.Add(unmountGrpBtn);
        }
    }

    private async Task CheckForStartupUpdateAsync()
    {
        var result = await UpdateService.CheckForUpdatesAsync();
        if (result.UpdateAvailable)
        {
            _pendingUpdate = result;
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateBannerBar.Title = $"RaDrive v{result.LatestVersion} Available";
                UpdateBannerBar.Message = result.Message;
                UpdateBannerBar.IsOpen = true;
            });
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null) return;
        InstallUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.Content = "Downloading...";
        var (ok, msg) = await UpdateService.DownloadAndLaunchInstallerAsync(_pendingUpdate);
        InstallUpdateBtn.IsEnabled = true;
        InstallUpdateBtn.Content = "Download & Install";
        _toast.Show(ok ? "Update Ready" : "Update Failed", msg, ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private void DriveFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderDriveRows(ApplyDriveFilters(App.DriveEngine.GetDrives()));
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        _activeGroupFilter = null;
        DriveFilterBox.Text = string.Empty;
        var all = App.DriveEngine.GetDrives();
        RenderWorkspaceGroupTabs(all);
        RenderDriveRows(all);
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
        var totalConfigured = App.DriveEngine.GetDrives().Count;
        EmptyStatePanel.Visibility = totalConfigured == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoMatchesPanel.Visibility = totalConfigured > 0 && drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
            var isBusy = _busyDriveIds.Contains(drive.Id) || App.DriveEngine.IsDriveBusy(drive.Id);

            var rowGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Letter badge
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name & target
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) }); // Storage / status
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(246) }); // Fixed-width Actions column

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
            if (drive.MountAsPublicDrive)
            {
                titleRow.Children.Add(new Border
                {
                    Background = mutedBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "Public", FontSize = 11, Opacity = 0.75 }
                });
            }
            if (!string.IsNullOrWhiteSpace(drive.GroupName))
            {
                titleRow.Children.Add(new Border
                {
                    Background = mutedBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = drive.GroupName, FontSize = 11, Opacity = 0.75 }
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

            // Status & Storage column (uniform 3-part layout across mounted & disconnected rows)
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
                Text = isBusy
                    ? (isMounted ? "Unmounting..." : "Mounting...")
                    : isMounted ? "Mounted" : isError ? "Error" : "Disconnected",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Opacity = isMounted || isBusy || isError ? 1.0 : 0.55
            });
            statusStack.Children.Add(statusRow);

            var hasSpace = drive.Stats.TotalBytes > 0;
            var pct = hasSpace ? Math.Clamp((double)drive.Stats.UsedBytes / drive.Stats.TotalBytes * 100.0, 0, 100) : 0;
            statusStack.Children.Add(new ProgressBar
            {
                Value = isMounted ? pct : 0,
                Maximum = 100,
                Height = 4,
                Opacity = isMounted ? 1.0 : 0.3
            });
            statusStack.Children.Add(new TextBlock
            {
                Text = isMounted && hasSpace
                    ? $"{DriveEngineService.FormatBytes(drive.Stats.UsedBytes)} / {DriveEngineService.FormatBytes(drive.Stats.TotalBytes)}"
                    : hasSpace
                        ? $"{DriveEngineService.FormatBytes(drive.Stats.UsedBytes)} / {DriveEngineService.FormatBytes(drive.Stats.TotalBytes)}"
                        : "— / —",
                FontSize = 11,
                Opacity = isMounted ? 0.65 : 0.35
            });
            Grid.SetColumn(statusStack, 2);
            rowGrid.Children.Add(statusStack);

            // Compact inline action buttons (fixed-width right-aligned for pixel-perfect column alignment)
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var mountBtn = new Button
            {
                Content = isBusy
                    ? (object)new ProgressRing
                    {
                        Width = 14,
                        Height = 14,
                        IsActive = true,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                    : (isMounted ? "Unmount" : "Mount"),
                Width = 88,
                Height = 30,
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 12,
                IsEnabled = !isBusy
            };
            if (!isMounted && !isBusy) mountBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            mountBtn.Click += async (_, _) => await ToggleMountAsync(drive);
            actions.Children.Add(mountBtn);

            var explorerBtn = new Button
            {
                Width = 32,
                Height = 30,
                Padding = new Thickness(0),
                IsEnabled = isMounted && !isBusy,
                Content = new FontIcon { Glyph = "\uE8B7", FontSize = 13 }
            };
            ToolTipService.SetToolTip(explorerBtn, isMounted
                ? $"Open {drive.MountTargetDisplay} in File Explorer"
                : "Mount drive to open in File Explorer");
            explorerBtn.Click += (_, _) => App.DriveEngine.OpenDriveInExplorer(drive);
            actions.Children.Add(explorerBtn);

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
                IsEnabled = !isMounted && !isBusy
            };
            ToolTipService.SetToolTip(deleteBtn, isMounted ? "Unmount drive to remove it" : "Remove drive");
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
        RenderDriveRows(ApplyDriveFilters(App.DriveEngine.GetDrives()));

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
                    var showTailscaleAction = msg.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                                           && NetworkDiagnosticsService.IsTailscaleInstalled();
                    _toast.Show(
                        "Mount Failed",
                        msg,
                        InfoBarSeverity.Error,
                        actionLabel: showTailscaleAction ? "Open Tailscale" : null,
                        onAction: showTailscaleAction ? () => NetworkDiagnosticsService.LaunchTailscale() : null);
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
