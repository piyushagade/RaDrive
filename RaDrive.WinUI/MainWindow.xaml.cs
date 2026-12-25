using System.Net.NetworkInformation;
using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using RaDrive.Services;
using RaDrive.Views;
using Windows.Graphics;
using WinRT.Interop;

namespace RaDrive;

public sealed partial class MainWindow : Window
{
    private readonly AppWindow _appWindow;
    private readonly OverlappedPresenter? _presenter;
    private readonly SystemTrayService _trayService;
    private TrayFlyoutWindow? _trayFlyout;
    private bool _isExplicitExit;
    private bool _wasMaximizedBeforeHide;
    private RectInt32 _lastRestoredBounds;
    private bool _isRestoringState;

    public bool IsWindowVisible => _appWindow.IsVisible;

    public MainWindow()
    {
        InitializeComponent();

        // Mica Backdrop
        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _presenter = _appWindow.Presenter as OverlappedPresenter;

        // Set native window icon
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(icoPath))
        {
            _appWindow.SetIcon(icoPath);
        }

        // Custom Extended Title Bar
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (_appWindow.TitleBar is not null)
        {
            _appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
            _appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
            _appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }

        // Version from Directory.Build.props assembly metadata
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Split('+')[0]
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "2.0.0";
        VersionBadgeText.Text = $"v{version}";

        // Restore saved sidebar state & window bounds
        _isRestoringState = true;
        NavView.IsPaneOpen = App.Settings.Current.PaneOpen;
        RestoreWindowState();
        _isRestoringState = false;

        _appWindow.Changed += AppWindow_Changed;
        _appWindow.Closing += AppWindow_Closing;

        // System Tray
        _trayService = new SystemTrayService(icoPath, "RaDrive — Cloud Drive Gateway");
        _trayService.LeftClicked += () => DispatcherQueue.TryEnqueue(ToggleShowHideFromTray);
        _trayService.RightClicked += (x, y) => DispatcherQueue.TryEnqueue(() => ShowTrayFlyout(x, y));

        App.DriveEngine.DrivesChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateTrayTooltip);
        UpdateTrayTooltip();

        // Navigate to Dashboard initially
        NavView.SelectedItem = NavView.MenuItems[0];
        ContentFrame.Navigate(typeof(DashboardPage));

        // Auto-mount enabled drives on startup, wake-from-sleep, and network/VPN reconnect
        _trayService.SystemResumed += OnSystemResumed;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

        // Periodic bandwidth schedule enforcement (every 5 minutes)
        var scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        scheduleTimer.Tick += async (_, _) =>
        {
            if (App.Settings.Current.BandwidthScheduleEnabled)
                await App.DriveEngine.ApplyBandwidthLimitsToRunningMountsAsync();
        };
        scheduleTimer.Start();

        // Background Health Watchdog (every 30 seconds)
        var watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        watchdogTimer.Tick += async (_, _) => await App.DriveEngine.RunHealthWatchdogAsync();
        watchdogTimer.Start();

        // Apply saved UI language
        LocalizationService.SetLanguage(App.Settings.Current.Language);
        LocalizationService.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLocalizedNavLabels);
        ApplyLocalizedNavLabels();

        // Sync sidebar update indicator whenever an update is detected
        UpdateService.UpdateAvailableDetected += (_, res) => DispatcherQueue.TryEnqueue(() => ShowSidebarUpdateBadge(res));
        if (UpdateService.LastAvailableUpdate is not null)
        {
            ShowSidebarUpdateBadge(UpdateService.LastAvailableUpdate);
        }

        // First-run language selection popup (default: English)
        RootLayout.Loaded += async (_, _) =>
        {
            if (!App.Settings.Current.LanguageSelected)
            {
                var chosen = await DriveDialogs.ShowFirstRunLanguagePickerAsync(Content.XamlRoot);
                App.Settings.Current.Language = chosen;
                App.Settings.Current.LanguageSelected = true;
                App.Settings.Save();
                LocalizationService.SetLanguage(chosen);
            }
        };

        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            await App.DriveEngine.AutoMountEnabledDrivesAsync("Startup");
        });
    }

    private void ApplyLocalizedNavLabels()
    {
        foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>())
        {
            item.Content = item.Tag?.ToString() switch
            {
                "dashboard" => LocalizationService.T("Nav.Dashboard"),
                "activity" => LocalizationService.T("Nav.Activity"),
                "providers" => LocalizationService.T("Nav.Providers"),
                _ => item.Content
            };
        }
        foreach (var item in NavView.FooterMenuItems.OfType<NavigationViewItem>())
        {
            item.Content = item.Tag?.ToString() switch
            {
                "whatsnew" => LocalizationService.T("Nav.WhatsNew"),
                "about" => LocalizationService.T("Nav.About"),
                _ => item.Content
            };
        }
    }

    private void OnSystemResumed()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            await App.DriveEngine.AutoMountEnabledDrivesAsync("Wake from Sleep");
        });
    }

    private CancellationTokenSource? _netChangeCts;

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
        {
            ScheduleNetworkReconnect("Network Reconnected");
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        // Fires when Tailscale, WireGuard, ZeroTier, or Wi-Fi/Ethernet acquires a new IP
        ScheduleNetworkReconnect("VPN / Network Connected");
    }

    private void ScheduleNetworkReconnect(string reason)
    {
        _netChangeCts?.Cancel();
        _netChangeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _netChangeCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3500, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    await App.DriveEngine.AutoMountEnabledDrivesAsync(reason);
                }
            }
            catch (TaskCanceledException) { }
        }, cts.Token);
    }

    public void ApplyLiveAccentBrushes(
        Windows.UI.Color darkFill, Windows.UI.Color darkHover, Windows.UI.Color darkPressed, Windows.UI.Color darkFg,
        Windows.UI.Color lightFill, Windows.UI.Color lightHover, Windows.UI.Color lightPressed, Windows.UI.Color lightFg)
    {
        var isDark = RootLayout.ActualTheme == ElementTheme.Dark;
        var fill = isDark ? darkFill : lightFill;
        var hover = isDark ? darkHover : lightHover;
        var pressed = isDark ? darkPressed : lightPressed;
        var fg = isDark ? darkFg : lightFg;

        void Set(string key, Windows.UI.Color color)
        {
            RootLayout.Resources[key] = new SolidColorBrush(color);
        }

        Set("AccentFillColorDefaultBrush", fill);
        Set("AccentFillColorSecondaryBrush", hover);
        Set("AccentFillColorTertiaryBrush", pressed);
        Set("TextOnAccentFillColorPrimaryBrush", fg);
        Set("TextOnAccentFillColorSecondaryBrush", fg);
        Set("AccentButtonBackground", fill);
        Set("AccentButtonBackgroundPointerOver", hover);
        Set("AccentButtonBackgroundPressed", pressed);
        Set("AccentButtonForeground", fg);
        Set("AccentButtonForegroundPointerOver", fg);
        Set("AccentButtonForegroundPressed", fg);
        Set("NavigationViewSelectionIndicatorForeground", fill);
        Set("ToggleSwitchFillOn", fill);
        Set("ToggleSwitchFillOnPointerOver", hover);
        Set("ToggleSwitchFillOnPressed", pressed);
        Set("ToggleSwitchKnobFillOn", fg);
        Set("ToggleSwitchKnobFillOnPointerOver", fg);
        Set("ToggleSwitchKnobFillOnPressed", fg);
        Set("ProgressBarForegroundThemeBrush", fill);
    }

    public void RefreshThemeResources(string themeName)
    {
        var target = themeName switch
        {
            "Dark" => ElementTheme.Dark,
            "Light" => ElementTheme.Light,
            _ => ElementTheme.Default
        };

        var opposite = RootLayout.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        RootLayout.RequestedTheme = opposite;
        DispatcherQueue.TryEnqueue(() =>
        {
            RootLayout.RequestedTheme = target;
            ApplyTheme(target);
        });
    }

    public void ApplyTheme(ElementTheme theme)
    {
        RootLayout.RequestedTheme = theme;

        if (_appWindow.TitleBar is not null)
        {
            var isDark = theme == ElementTheme.Dark ||
                         (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            _appWindow.TitleBar.ButtonForegroundColor = isDark ? Colors.White : Colors.Black;
            _appWindow.TitleBar.ButtonHoverForegroundColor = isDark ? Colors.White : Colors.Black;
            _appWindow.TitleBar.ButtonHoverBackgroundColor = isDark
                ? Windows.UI.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x18, 0x00, 0x00, 0x00);
        }
    }

    public void NavigateTo(string tag, object? parameter = null)
    {
        if (tag == "settings")
        {
            NavView.SelectedItem = NavView.SettingsItem;
            ContentFrame.Navigate(typeof(SettingsPage), parameter);
            return;
        }

        foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>()
                     .Concat(NavView.FooterMenuItems.OfType<NavigationViewItem>()))
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                NavView.SelectedItem = item;
                break;
            }
        }

        var pageType = tag switch
        {
            "activity" => typeof(ActivityPage),
            "providers" => typeof(ProvidersPage),
            "whatsnew" => typeof(WhatsNewPage),
            "about" => typeof(AboutPage),
            _ => typeof(DashboardPage)
        };
        ContentFrame.Navigate(pageType, parameter);
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            if (ContentFrame.CurrentSourcePageType != typeof(SettingsPage))
                ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItem is NavigationViewItem item)
        {
            if (string.Equals(item.Tag?.ToString(), "update", StringComparison.OrdinalIgnoreCase))
                return;

            var targetType = item.Tag?.ToString() switch
            {
                "activity" => typeof(ActivityPage),
                "providers" => typeof(ProvidersPage),
                "whatsnew" => typeof(WhatsNewPage),
                "about" => typeof(AboutPage),
                _ => typeof(DashboardPage)
            };
            if (ContentFrame.CurrentSourcePageType != targetType)
            {
                ContentFrame.Navigate(targetType);
            }
        }
    }

    private async void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == UpdateNavItem && UpdateService.LastAvailableUpdate is { } update)
        {
            await DriveDialogs.ShowUpdateDialogAsync(Content.XamlRoot, update);
        }
    }

    private void ShowSidebarUpdateBadge(UpdateCheckResult update)
    {
        UpdateNavItem.Content = $"Update to v{update.LatestVersion}";
        ToolTipService.SetToolTip(UpdateNavItem, $"RaDrive v{update.LatestVersion} is available — click for 1-click update");
        UpdateNavItem.Visibility = Visibility.Visible;
    }

    public void ExitForUpdate()
    {
        _isExplicitExit = true;
        Close();
    }

    private void NavView_PaneChanged(NavigationView sender, object args)
    {
        if (_isRestoringState) return;
        App.Settings.Current.PaneOpen = sender.IsPaneOpen;
        App.Settings.Save(notify: false);
    }

    private void RestoreWindowState()
    {
        var s = App.Settings.Current;
        var width = Math.Max(780, s.WindowWidth);
        var height = Math.Max(520, s.WindowHeight);

        DisplayArea display;
        if (s.WindowX.HasValue && s.WindowY.HasValue)
        {
            display = DisplayArea.GetFromPoint(new PointInt32(s.WindowX.Value, s.WindowY.Value), DisplayAreaFallback.Nearest);
        }
        else
        {
            display = DisplayArea.Primary;
        }

        var work = display.WorkArea;
        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);

        var x = s.WindowX ?? work.X + (work.Width - width) / 2;
        var y = s.WindowY ?? work.Y + (work.Height - height) / 2;

        // Clamp strictly inside the nearest connected DisplayArea.WorkArea
        x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - width));
        y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - height));

        _lastRestoredBounds = new RectInt32(x, y, width, height);
        _appWindow.MoveAndResize(_lastRestoredBounds);

        if (s.WindowMaximized && _presenter is not null)
        {
            _presenter.Maximize();
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isRestoringState) return;
        if (!args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange) return;

        var state = _presenter?.State ?? OverlappedPresenterState.Restored;
        if (state == OverlappedPresenterState.Minimized) return;

        if (state == OverlappedPresenterState.Restored)
        {
            var pos = _appWindow.Position;
            var size = _appWindow.Size;
            if (size.Width >= 600 && size.Height >= 400)
            {
                _lastRestoredBounds = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
                App.Settings.Current.WindowX = pos.X;
                App.Settings.Current.WindowY = pos.Y;
                App.Settings.Current.WindowWidth = size.Width;
                App.Settings.Current.WindowHeight = size.Height;
            }
            App.Settings.Current.WindowMaximized = false;
        }
        else if (state == OverlappedPresenterState.Maximized)
        {
            App.Settings.Current.WindowMaximized = true;
        }

        App.Settings.ScheduleDeferredSave();
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isExplicitExit)
        {
            _trayService.Dispose();
            _trayFlyout?.Close();
            ((App)Application.Current).ShutdownCleanly();
            return;
        }

        args.Cancel = true;

        if (App.Settings.Current.MinimizeToTray)
        {
            HideToTray();
        }
        else
        {
            await PromptExitAsync();
        }
    }

    private void HideToTray()
    {
        _wasMaximizedBeforeHide = _presenter?.State == OverlappedPresenterState.Maximized;
        _appWindow.Hide();
    }

    public void RestoreAndFocusFromTray()
    {
        _appWindow.Show();
        if (_wasMaximizedBeforeHide || App.Settings.Current.WindowMaximized)
        {
            _presenter?.Maximize();
        }
        else if (_presenter?.State == OverlappedPresenterState.Minimized)
        {
            _presenter.Restore();
        }
        Activate();
    }

    private void ToggleShowHideFromTray()
    {
        if (_appWindow.IsVisible)
        {
            HideToTray();
        }
        else
        {
            RestoreAndFocusFromTray();
        }
    }

    private void ShowTrayFlyout(int x, int y)
    {
        _trayFlyout ??= new TrayFlyoutWindow(
            onOpen: RestoreAndFocusFromTray,
            onMountAll: () => _ = MountAllFromTrayAsync(),
            onUnmountAll: () => _ = UnmountAllFromTrayAsync(),
            onExit: () => _ = PromptExitFromTrayAsync());

        var drives = App.DriveEngine.GetDrives();
        var mounted = drives.Count(d => d.Status == "mounted");
        _trayFlyout.ShowAt(x, y, RootLayout.RequestedTheme, mounted, drives.Count);
    }

    private async Task MountAllFromTrayAsync()
    {
        var drives = App.DriveEngine.GetDrives().Where(d => d.Status != "mounted").ToList();
        foreach (var d in drives)
        {
            await App.DriveEngine.MountDriveAsync(d.Id);
        }
    }

    private async Task UnmountAllFromTrayAsync()
    {
        var mounted = App.DriveEngine.GetDrives().Where(d => d.Status == "mounted").ToList();
        if (mounted.Count == 0) return;

        RestoreAndFocusFromTray();
        var confirmed = await DriveDialogs.ConfirmUnmountAllAsync(Content.XamlRoot, mounted);
        if (!confirmed) return;

        await App.DriveEngine.DisconnectAllMountedAsync();
    }

    private async Task PromptExitFromTrayAsync()
    {
        RestoreAndFocusFromTray();
        await PromptExitAsync();
    }

    public async Task PromptExitAsync()
    {
        var mountedCount = App.DriveEngine.GetDrives().Count(d => d.Status == "mounted");
        if (mountedCount == 0)
        {
            ExitNow();
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Exit RaDrive",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"You currently have {mountedCount} mounted drive(s). Would you like to disconnect them before exiting, or keep them mounted in the background?",
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            },
            PrimaryButtonText = "Disconnect & Exit",
            SecondaryButtonText = "Keep Mounted & Exit",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await App.DriveEngine.DisconnectAllMountedAsync();
            App.DriveEngine.ShutdownSharedDaemon();
            ExitNow();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            ExitNow();
        }
    }

    private void ExitNow()
    {
        _isExplicitExit = true;
        _trayService.SystemResumed -= OnSystemResumed;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _trayService.Dispose();
        _trayFlyout?.Close();
        ((App)Application.Current).ShutdownCleanly();
        Close();
    }

    private void UpdateTrayTooltip()
    {
        var drives = App.DriveEngine.GetDrives();
        var mounted = drives.Count(d => d.Status == "mounted");
        _trayService.UpdateTooltip($"RaDrive — {mounted} of {drives.Count} drives mounted");
    }
}
