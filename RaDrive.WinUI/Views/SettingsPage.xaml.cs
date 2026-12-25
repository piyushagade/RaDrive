using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaDrive.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RaDrive.Views;

public sealed partial class SettingsPage : Page
{
    private readonly ToastController _toast;
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        _toast = new ToastController(ToastInfoBar);
        Loaded += async (_, _) =>
        {
            LoadSettingsIntoUi();
            await RefreshSystemHealthAsync();
        };
    }

    private void LoadSettingsIntoUi()
    {
        _loading = true;
        var s = App.Settings.Current;

        ThemeCombo.SelectedIndex = s.Theme switch
        {
            "Dark" => 1,
            "Light" => 2,
            _ => 0
        };

        LanguageCombo.Items.Clear();
        int selectedLangIdx = 0;
        for (int i = 0; i < LocalizationService.SupportedLanguages.Count; i++)
        {
            var (code, label) = LocalizationService.SupportedLanguages[i];
            LanguageCombo.Items.Add(new ComboBoxItem { Content = label, Tag = code });
            if (string.Equals(code, s.Language, StringComparison.OrdinalIgnoreCase)) selectedLangIdx = i;
        }
        LanguageCombo.SelectedIndex = selectedLangIdx;

        MinimizeToTrayToggle.IsOn = s.MinimizeToTray;
        AutoStartToggle.IsOn = s.AutoStartOnBoot;
        ContextMenuToggle.IsOn = s.ExplorerContextMenuEnabled;
        AutoCheckUpdatesToggle.IsOn = s.AutoCheckUpdates;
        SharedDaemonToggle.IsOn = s.UseSharedDaemon;
        HealthWatchdogToggle.IsOn = s.HealthWatchdogEnabled;

        MountEngineCombo.SelectedIndex = s.MountEngine == "native_loopback" ? 1 : 0;
        CacheDirBox.Text = s.CacheDirectory;
        MaxCacheBox.Value = s.MaxCacheSizeGb;
        DownloadLimitBox.Value = s.DownloadBandwidthLimitKbps;
        UploadLimitBox.Value = s.UploadBandwidthLimitKbps;
        ProxyUrlBox.Text = s.ProxyUrl ?? string.Empty;
        BwScheduleToggle.IsOn = s.BandwidthScheduleEnabled;
        ScheduleStartHourBox.Value = s.BandwidthScheduleStartHour;
        ScheduleEndHourBox.Value = s.BandwidthScheduleEndHour;
        ScheduledDlBox.Value = s.ScheduledDownloadLimitKbps;
        ScheduledUlBox.Value = s.ScheduledUploadLimitKbps;

        RenderAccentPalette();
        _loading = false;
    }

    private void RenderAccentPalette()
    {
        AccentPalettePanel.Children.Clear();
        var current = App.Settings.Current.AccentColor;

        foreach (var (name, key) in App.AccentPalette)
        {
            var isSelected = string.Equals(current, key, StringComparison.OrdinalIgnoreCase);
            var isNeutral = string.Equals(key, "neutral", StringComparison.OrdinalIgnoreCase);

            Windows.UI.Color swatchColor;
            if (isNeutral)
            {
                swatchColor = Windows.UI.Color.FromArgb(255, 0x71, 0x71, 0x7A);
            }
            else
            {
                var clean = key.TrimStart('#');
                swatchColor = Windows.UI.Color.FromArgb(
                    255,
                    byte.Parse(clean[..2], System.Globalization.NumberStyles.HexNumber),
                    byte.Parse(clean[2..4], System.Globalization.NumberStyles.HexNumber),
                    byte.Parse(clean[4..6], System.Globalization.NumberStyles.HexNumber));
            }

            var btn = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(swatchColor),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                BorderBrush = isSelected
                    ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Content = isSelected
                    ? new FontIcon
                    {
                        Glyph = "\uE73E",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255))
                    }
                    : null
            };

            ToolTipService.SetToolTip(btn, name);
            AutomationProperties.SetName(btn, $"Accent color {name}");

            btn.Click += (_, _) =>
            {
                App.Settings.Current.AccentColor = key;
                App.Settings.Save();
                App.ApplyAccentColor(key);
                RenderAccentPalette();
                _toast.Show("Accent Updated", $"Switched accent color to {name}.", InfoBarSeverity.Informational);
            };

            AccentPalettePanel.Children.Add(btn);
        }
    }

    private async Task RefreshSystemHealthAsync(bool forceRefresh = false)
    {
        var sys = await App.DriveEngine.GetSystemInfoAsync(forceRefresh);
        var successDot = (Brush)Application.Current.Resources["SuccessDotBrush"];
        var warnDot = (Brush)Application.Current.Resources["WarningDotBrush"];
        var dangerDot = (Brush)Application.Current.Resources["DangerDotBrush"];

        if (sys.WinFspAvailable)
        {
            WinFspStatusDesc.Text = "WinFsp is installed and ready for high-performance virtual drive mounting.";
            InstallDriverBtn.Content = "Installed";
            InstallDriverBtn.IsEnabled = false;
        }
        else
        {
            WinFspStatusDesc.Text = sys.DriverInstallerAvailable
                ? "WinFsp is not installed. Click Install WinFsp to run the bundled driver installer."
                : "WinFsp is not installed and no bundled MSI was found. Install WinFsp from winfsp.dev.";
            InstallDriverBtn.Content = "Install WinFsp";
            InstallDriverBtn.IsEnabled = sys.DriverInstallerAvailable;
        }

        if (sys.EngineAvailable)
        {
            EngineStatusDesc.Text = $"Engine detected at {sys.EnginePath}";
            EngineDot.Fill = successDot;
            EnginePillLabel.Text = "Ready";
        }
        else
        {
            EngineStatusDesc.Text = "Bundled radrive-engine.exe / rclone was not found in the application directory or PATH.";
            EngineDot.Fill = dangerDot;
            EnginePillLabel.Text = "Missing";
        }

        DriverHealthBadge.Text = sys.WinFspAvailable && sys.EngineAvailable
            ? "All Ready"
            : sys.EngineAvailable
                ? "Driver Needed"
                : "Attention";

        if (!sys.WinFspAvailable && !sys.EngineAvailable)
            EngineDot.Fill = warnDot;
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (LanguageCombo.SelectedItem is ComboBoxItem item && item.Tag is string code)
        {
            App.Settings.Current.Language = code;
            App.Settings.Save();
            LocalizationService.SetLanguage(code);
            _toast.Show("Language Updated", $"Switched UI language to {item.Content}.", InfoBarSeverity.Informational);
        }
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (ThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string theme)
        {
            App.Settings.Current.Theme = theme;
            App.Settings.Save();
            App.ApplyTheme(theme);
            _toast.Show("Theme Updated", $"Switched appearance to {theme} theme.", InfoBarSeverity.Informational);
        }
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Settings.Current;
        if (ThemeCombo.SelectedItem is ComboBoxItem themeItem && themeItem.Tag is string theme)
            s.Theme = theme;
        if (MountEngineCombo.SelectedItem is ComboBoxItem engineItem && engineItem.Tag is string eng)
            s.MountEngine = eng;

        s.MinimizeToTray = MinimizeToTrayToggle.IsOn;
        s.AutoStartOnBoot = AutoStartToggle.IsOn;
        s.ExplorerContextMenuEnabled = ContextMenuToggle.IsOn;
        s.AutoCheckUpdates = AutoCheckUpdatesToggle.IsOn;
        s.UseSharedDaemon = SharedDaemonToggle.IsOn;
        s.HealthWatchdogEnabled = HealthWatchdogToggle.IsOn;
        if (LanguageCombo.SelectedItem is ComboBoxItem langItem && langItem.Tag is string langCode)
        {
            s.Language = langCode;
            LocalizationService.SetLanguage(langCode);
        }
        s.CacheDirectory = string.IsNullOrWhiteSpace(CacheDirBox.Text)
            ? Path.Combine(App.Settings.AppDataDirectory, "Cache")
            : CacheDirBox.Text.Trim();
        s.MaxCacheSizeGb = double.IsNaN(MaxCacheBox.Value) ? 20 : Math.Max(1, (int)MaxCacheBox.Value);
        s.DownloadBandwidthLimitKbps = double.IsNaN(DownloadLimitBox.Value) ? 0 : Math.Max(0, (int)DownloadLimitBox.Value);
        s.UploadBandwidthLimitKbps = double.IsNaN(UploadLimitBox.Value) ? 0 : Math.Max(0, (int)UploadLimitBox.Value);
        s.ProxyUrl = string.IsNullOrWhiteSpace(ProxyUrlBox.Text) ? null : ProxyUrlBox.Text.Trim();
        s.BandwidthScheduleEnabled = BwScheduleToggle.IsOn;
        s.BandwidthScheduleStartHour = double.IsNaN(ScheduleStartHourBox.Value) ? 9 : Math.Clamp((int)ScheduleStartHourBox.Value, 0, 23);
        s.BandwidthScheduleEndHour = double.IsNaN(ScheduleEndHourBox.Value) ? 18 : Math.Clamp((int)ScheduleEndHourBox.Value, 0, 23);
        s.ScheduledDownloadLimitKbps = double.IsNaN(ScheduledDlBox.Value) ? 0 : Math.Max(0, (int)ScheduledDlBox.Value);
        s.ScheduledUploadLimitKbps = double.IsNaN(ScheduledUlBox.Value) ? 0 : Math.Max(0, (int)ScheduledUlBox.Value);

        App.Settings.Save(s);
        ExplorerContextMenuService.SetEnabled(s.ExplorerContextMenuEnabled);
        App.ApplyAccentColor(s.AccentColor);
        App.ApplyTheme(s.Theme);
        await App.DriveEngine.ApplyBandwidthLimitsToRunningMountsAsync();
        _toast.Show("Settings Saved", "Preferences persisted and applied to active mounts.", InfoBarSeverity.Success);
    }

    private async void CheckUpdatesNow_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesNowBtn.IsEnabled = false;
        CheckUpdatesNowBtn.Content = "Checking...";
        var res = await UpdateService.CheckForUpdatesAsync();
        CheckUpdatesNowBtn.IsEnabled = true;
        CheckUpdatesNowBtn.Content = "Check Now";

        if (res.UpdateAvailable)
        {
            await DriveDialogs.ShowUpdateDialogAsync(XamlRoot, res);
        }
        else
        {
            _toast.Show("Updates", res.Message, InfoBarSeverity.Informational);
        }
    }

    private async void InstallDriver_Click(object sender, RoutedEventArgs e)
    {
        InstallDriverBtn.IsEnabled = false;
        InstallDriverBtn.Content = "Installing...";
        var (ok, msg) = await App.DriveEngine.InstallWinFspDriverAsync();
        await RefreshSystemHealthAsync();
        _toast.Show(ok ? "WinFsp Installed" : "Installation Failed", msg, ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private void OpenCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = string.IsNullOrWhiteSpace(CacheDirBox.Text) ? App.Settings.Current.CacheDirectory : CacheDirBox.Text.Trim();
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dir}\"", UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _toast.Show("Could Not Open Folder", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void PurgeCache_Click(object sender, RoutedEventArgs e)
    {
        var dir = string.IsNullOrWhiteSpace(CacheDirBox.Text) ? App.Settings.Current.CacheDirectory : CacheDirBox.Text.Trim();
        try
        {
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.Delete(file); } catch { }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    try { Directory.Delete(sub, recursive: true); } catch { }
                }
            }
            _toast.Show("Cache Purged", "Cleared unused VFS cache files.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            _toast.Show("Cache Purge Warning", ex.Message, InfoBarSeverity.Warning);
        }
    }

    private async void ExportProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWin is null) return;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"radrive-profiles-{DateTime.Now:yyyyMMdd}"
            };
            picker.FileTypeChoices.Add("RaDrive Profile JSON", new List<string> { ".json" });
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWin));

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var includeSecrets = IncludeSecretsCheck.IsChecked ?? false;
            var count = await App.DriveEngine.ExportProfilesAsync(file.Path, includeSecrets);
            _toast.Show(
                "Profiles Exported",
                $"Exported {count} drive(s) to {file.Name}{(includeSecrets ? " (including secrets)" : " (secrets stripped)")}.",
                InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            _toast.Show("Export Failed", ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void ImportProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWin is null) return;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWin));

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var (imported, skipped) = await App.DriveEngine.ImportProfilesAsync(file.Path);
            _toast.Show(
                "Profiles Imported",
                $"Imported {imported} drive(s){(skipped > 0 ? $" ({skipped} duplicate skipped)" : "")}.",
                imported > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
        }
        catch (Exception ex)
        {
            _toast.Show("Import Failed", ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshSystemHealthAsync(forceRefresh: true);
        _toast.Show("Refreshed", "Driver and storage engine status updated.", InfoBarSeverity.Informational);
    }
}
