using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaDrive.Models;
using RaDrive.Services;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace RaDrive.Views;

public static class DriveDialogs
{
    public static async Task<DriveItem?> ShowAddOrEditDriveAsync(
        XamlRoot xamlRoot,
        DriveItem? existing = null,
        string? preselectedProviderId = null)
    {
        var isEdit = existing is not null;
        var sysInfo = await App.DriveEngine.GetSystemInfoAsync();
        var occupiedByWindows = new HashSet<string>(sysInfo.OccupiedDriveLetters, StringComparer.OrdinalIgnoreCase);
        var assignedInRaDrive = App.DriveEngine.GetDrives()
            .Where(d => !isEdit || !string.Equals(d.Id, existing!.Id, StringComparison.OrdinalIgnoreCase))
            .GroupBy(d => d.Letter.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);

        var currentEditLetter = isEdit ? existing!.Letter.ToUpperInvariant() : null;
        var allCandidateLetters = Enumerable.Range('D', 'Z' - 'D' + 1)
            .Select(c => ((char)c).ToString())
            .ToList();
        if (currentEditLetter is not null && !allCandidateLetters.Contains(currentEditLetter))
        {
            allCandidateLetters.Insert(0, currentEditLetter);
        }

        var selectedProvider = ProviderCatalog.GetById(existing?.Provider ?? preselectedProviderId ?? "webdav");
        var startOnPicker = !isEdit && string.IsNullOrWhiteSpace(preselectedProviderId);

        // ============================================================
        // STEP 1: VISUAL CATEGORIZED PROVIDER PICKER
        // ============================================================
        StorageCategory? activeCategory = StorageCategory.Nas;
        var searchBox = new TextBox
        {
            PlaceholderText = "Search 25 providers (e.g. SFTP, S3, WebDAV, Google Drive...)",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var categoryTabsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        var providerGridPanel = new Grid
        {
            ColumnSpacing = 10,
            RowSpacing = 10
        };
        providerGridPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        providerGridPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pickerScroll = new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 10, 0),
            Content = providerGridPanel
        };

        var pickerView = new StackPanel
        {
            Spacing = 12,
            Width = 488,
            Children =
            {
                searchBox,
                categoryTabsPanel,
                pickerScroll
            }
        };

        // ============================================================
        // STEP 2: DRIVE CONFIGURATION FORM
        // ============================================================
        var selectedIconBadge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center
        };
        var selectedProviderName = new TextBlock { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var selectedProviderDesc = new TextBlock { FontSize = 11, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
        var changeProviderBtn = new Button
        {
            Content = "Change",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        var selectedBannerGrid = new Grid { ColumnSpacing = 12 };
        selectedBannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        selectedBannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        selectedBannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(selectedIconBadge, 0);
        var bannerTextStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        bannerTextStack.Children.Add(selectedProviderName);
        bannerTextStack.Children.Add(selectedProviderDesc);
        Grid.SetColumn(bannerTextStack, 1);
        Grid.SetColumn(changeProviderBtn, 2);
        selectedBannerGrid.Children.Add(selectedIconBadge);
        selectedBannerGrid.Children.Add(bannerTextStack);
        selectedBannerGrid.Children.Add(changeProviderBtn);

        var selectedBanner = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Padding = new Thickness(12, 10, 12, 10),
            Child = selectedBannerGrid
        };

        var nameBox = new TextBox
        {
            Header = "Drive Name",
            PlaceholderText = "e.g., Work NAS or Cloud Media",
            Text = existing?.Name ?? selectedProvider.Name
        };

        var letterCombo = new ComboBox
        {
            Header = "Drive Letter",
            Width = 130
        };
        ComboBoxItem? defaultLetterItem = null;
        ComboBoxItem? editLetterItem = null;
        foreach (var l in allCandidateLetters)
        {
            var isCurrentEdit = currentEditLetter is not null && string.Equals(l, currentEditLetter, StringComparison.OrdinalIgnoreCase);
            var isAssigned = !isCurrentEdit && assignedInRaDrive.TryGetValue(l, out var assignedName);
            var isWindowsUsed = !isCurrentEdit && !isAssigned && occupiedByWindows.Contains(l);
            var isUsed = isAssigned || isWindowsUsed;

            var label = isAssigned
                ? $"{l}: ({assignedInRaDrive[l]})"
                : isWindowsUsed
                    ? $"{l}: (In use)"
                    : $"{l}:";

            var item = new ComboBoxItem
            {
                Content = label,
                Tag = l,
                IsEnabled = !isUsed
            };
            letterCombo.Items.Add(item);

            if (isCurrentEdit) editLetterItem = item;
            if (!isUsed) defaultLetterItem = item;
        }
        letterCombo.SelectedItem = editLetterItem ?? defaultLetterItem ?? letterCombo.Items.LastOrDefault();

        var nameLetterGrid = new Grid { ColumnSpacing = 12 };
        nameLetterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameLetterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(letterCombo, 1);
        nameLetterGrid.Children.Add(nameBox);
        nameLetterGrid.Children.Add(letterCombo);

        // Dynamic config fields
        var serverBox = new TextBox { Header = "Server / Host", PlaceholderText = "nas.example.com", Text = existing?.Config.Server ?? "" };
        var portBox = new NumberBox
        {
            Header = "Port",
            Width = 120,
            Minimum = 1,
            Maximum = 65535,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Value = existing?.Config.Port ?? selectedProvider.DefaultPort ?? 443
        };
        var serverPortGrid = new Grid { ColumnSpacing = 12 };
        serverPortGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        serverPortGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(serverBox, 0);
        Grid.SetColumn(portBox, 1);
        serverPortGrid.Children.Add(serverBox);
        serverPortGrid.Children.Add(portBox);

        var endpointBox = new TextBox { Header = "Endpoint URL", PlaceholderText = "https://s3.amazonaws.com", Text = existing?.Config.Endpoint ?? "" };
        var bucketBox = new TextBox { Header = "Bucket / Container", PlaceholderText = "my-bucket", Text = existing?.Config.Bucket ?? "" };
        var regionBox = new TextBox { Header = "Region", PlaceholderText = "us-east-1", Text = existing?.Config.Region ?? "" };
        var remotePathBox = new TextBox { Header = "Remote Path", PlaceholderText = "/", Text = existing?.Config.RemotePath ?? "/" };

        // Local folder with Browse button
        var localPathBox = new TextBox { Header = "Local Directory Path", PlaceholderText = @"C:\Projects\Shared", Text = existing?.Config.LocalPath ?? "" };
        var browseFolderBtn = new Button
        {
            Content = "Browse...",
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 32
        };
        browseFolderBtn.Click += async (_, _) =>
        {
            if (App.MainWin is null) return;
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWin));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                localPathBox.Text = folder.Path;
                if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text == selectedProvider.Name)
                {
                    nameBox.Text = folder.Name;
                }
            }
        };
        var localPathGrid = new Grid { ColumnSpacing = 8 };
        localPathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        localPathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(localPathBox, 0);
        Grid.SetColumn(browseFolderBtn, 1);
        localPathGrid.Children.Add(localPathBox);
        localPathGrid.Children.Add(browseFolderBtn);

        var userBox = new TextBox { Header = "Username / Access Key", PlaceholderText = "user@example.com", Text = existing?.Config.Username ?? "" };
        var passBox = new PasswordBox { Header = "Password / Secret Key", Password = existing?.Config.Password ?? "" };
        var tokenBox = new TextBox { Header = "Token JSON (Advanced / Manual)", PlaceholderText = "{\"access_token\":\"...\"}", Text = existing?.Config.Token ?? "" };
        var clientIdBox = new TextBox { Header = "Custom OAuth Client ID (Optional)", PlaceholderText = "Leave blank to use built-in defaults", Text = existing?.Config.ClientId ?? "" };
        var clientSecretBox = new PasswordBox { Header = "Custom OAuth Client Secret (Optional)", Password = existing?.Config.ClientSecret ?? "" };

        // OAuth Browser Sign-In Panel (Stage 2 & 4)
        CancellationTokenSource? oauthCts = null;
        var oauthStatusText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85
        };
        var oauthSpinner = new ProgressRing { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed };
        var oauthSignInBtn = new Button
        {
            Content = "Sign in with Browser",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            Padding = new Thickness(14, 6, 14, 6)
        };
        var oauthCancelBtn = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed
        };

        var oauthActionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { oauthSignInBtn, oauthCancelBtn, oauthSpinner }
        };

        var oauthAdvancedExpander = new Expander
        {
            Header = "Advanced OAuth Options (Custom Client ID / Manual Token)",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = false,
            Content = new StackPanel
            {
                Spacing = 10,
                Children = { clientIdBox, clientSecretBox, tokenBox }
            }
        };

        var oauthPanel = new StackPanel
        {
            Spacing = 8,
            Children = { oauthActionRow, oauthStatusText, oauthAdvancedExpander }
        };

        // Cloud Drive / Library Discovery Panel (Stage 3: OneDrive, M365, SharePoint, Google Workspace)
        var discoveredChoices = new List<CloudDriveChoice>();
        var selectedDriveId = existing?.Config.DriveId;
        var selectedDriveType = existing?.Config.DriveType;
        var selectedTeamDriveId = existing?.Config.TeamDriveId;

        var drivePickerCombo = new ComboBox
        {
            Header = "Target Drive / Library",
            PlaceholderText = "Sign in and click Discover to choose a drive",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var discoverBtn = new Button
        {
            Content = "Discover",
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 32
        };
        var discoveryStatusText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        };
        var drivePickerRow = new Grid { ColumnSpacing = 8 };
        drivePickerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        drivePickerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(drivePickerCombo, 0);
        Grid.SetColumn(discoverBtn, 1);
        drivePickerRow.Children.Add(drivePickerCombo);
        drivePickerRow.Children.Add(discoverBtn);

        var discoveryPanel = new StackPanel
        {
            Spacing = 6,
            Children = { drivePickerRow, discoveryStatusText }
        };

        void UpdateOAuthStatusUI()
        {
            var hasToken = !string.IsNullOrWhiteSpace(tokenBox.Text);
            oauthSignInBtn.Content = hasToken
                ? $"Re-sign in to {selectedProvider.Name}"
                : $"Sign in with {selectedProvider.Name}";
            oauthStatusText.Text = hasToken
                ? "Authorized — OAuth token ready."
                : "Click Sign in to authorize in your browser.";
            oauthStatusText.Foreground = hasToken
                ? (Brush)Application.Current.Resources["SuccessDotBrush"]
                : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        }

        void PopulateDriveChoices(List<CloudDriveChoice> choices, string? preferredId)
        {
            discoveredChoices = choices;
            drivePickerCombo.ItemsSource = choices;
            if (choices.Count == 0) return;

            var match = !string.IsNullOrWhiteSpace(preferredId)
                ? choices.FirstOrDefault(c => string.Equals(c.Id, preferredId, StringComparison.OrdinalIgnoreCase))
                : null;
            if (match is null && selectedProvider.Id == "onedrive")
                match = choices.FirstOrDefault(c => string.Equals(c.DriveType, "personal", StringComparison.OrdinalIgnoreCase));
            else if (match is null && selectedProvider.Id == "microsoft_365")
                match = choices.FirstOrDefault(c => string.Equals(c.DriveType, "business", StringComparison.OrdinalIgnoreCase));

            drivePickerCombo.SelectedItem = match ?? choices[0];
        }

        async Task RunDriveDiscoveryAsync()
        {
            if (!ProviderCatalog.SupportsDriveDiscovery(selectedProvider.Id)) return;
            discoverBtn.IsEnabled = false;
            discoveryStatusText.Text = "Discovering available drives...";
            var (ok, drives, msg) = await App.DriveEngine.DiscoverCloudDrivesAsync(
                selectedProvider.Id,
                tokenBox.Text,
                selectedProvider.Id == "sharepoint" ? serverBox.Text : null);

            discoveryStatusText.Text = msg;
            if (ok && drives.Count > 0)
            {
                var preferred = selectedProvider.Id == "google_workspace" ? selectedTeamDriveId : selectedDriveId;
                PopulateDriveChoices(drives, preferred);
            }
            discoverBtn.IsEnabled = true;
        }

        drivePickerCombo.SelectionChanged += (_, _) =>
        {
            if (drivePickerCombo.SelectedItem is CloudDriveChoice choice)
            {
                if (selectedProvider.Id == "google_workspace")
                {
                    selectedTeamDriveId = string.IsNullOrWhiteSpace(choice.Id) ? null : choice.Id;
                }
                else
                {
                    selectedDriveId = string.IsNullOrWhiteSpace(choice.Id) ? null : choice.Id;
                    selectedDriveType = choice.DriveType;
                }
            }
        };

        discoverBtn.Click += async (_, _) => await RunDriveDiscoveryAsync();

        oauthSignInBtn.Click += async (_, _) =>
        {
            oauthCts?.Cancel();
            oauthCts = new CancellationTokenSource();

            oauthSignInBtn.IsEnabled = false;
            oauthCancelBtn.Visibility = Visibility.Visible;
            oauthSpinner.IsActive = true;
            oauthSpinner.Visibility = Visibility.Visible;
            oauthStatusText.ClearValue(TextBlock.ForegroundProperty);
            oauthStatusText.Text = "Waiting for browser authorization...";

            var (ok, tokenJson, msg) = await App.DriveEngine.AuthorizeProviderAsync(
                selectedProvider.Id,
                clientIdBox.Text,
                clientSecretBox.Password,
                oauthCts.Token);

            oauthSpinner.IsActive = false;
            oauthSpinner.Visibility = Visibility.Collapsed;
            oauthCancelBtn.Visibility = Visibility.Collapsed;
            oauthSignInBtn.IsEnabled = true;

            if (ok && !string.IsNullOrWhiteSpace(tokenJson))
            {
                tokenBox.Text = tokenJson;
                UpdateOAuthStatusUI();
                App.MainWin?.Activate();
                if (ProviderCatalog.SupportsDriveDiscovery(selectedProvider.Id))
                {
                    await RunDriveDiscoveryAsync();
                }
            }
            else
            {
                oauthStatusText.Text = msg;
                oauthStatusText.Foreground = (Brush)Application.Current.Resources["DangerDotBrush"];
            }
        };

        oauthCancelBtn.Click += (_, _) => oauthCts?.Cancel();
        tokenBox.TextChanged += (_, _) => UpdateOAuthStatusUI();

        var sslCheck = new CheckBox { Content = "Use SSL / TLS", IsChecked = existing?.Config.UseSsl ?? true, MinWidth = 0 };
        var readOnlyCheck = new CheckBox { Content = "Read-Only", IsChecked = existing?.ReadOnly ?? false, MinWidth = 0 };
        var autoMountCheck = new CheckBox { Content = "Auto-mount on boot", IsChecked = existing?.AutoMount ?? true, MinWidth = 0 };
        var fileLockCheck = new CheckBox { Content = "Office File Lock", IsChecked = existing?.FileLock ?? selectedProvider.SupportsFileLock, MinWidth = 0 };

        var optionsGrid = new Grid { ColumnSpacing = 16, RowSpacing = 2 };
        optionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var optionsCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Padding = new Thickness(14, 10, 14, 8),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Mount Options",
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Opacity = 0.7
                    },
                    optionsGrid
                }
            }
        };

        // Test connection row
        var testSpinner = new ProgressRing { Width = 14, Height = 14, IsActive = false, Visibility = Visibility.Collapsed };
        var testStatusText = new TextBlock
        {
            Text = "Verify credentials before saving",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.65
        };
        var testBtn = new Button
        {
            Padding = new Thickness(12, 6, 12, 6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE9D9", FontSize = 13 },
                    new TextBlock { Text = "Test Connection", FontSize = 13, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        var testRow = new Grid { ColumnSpacing = 10 };
        testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(testBtn, 0);
        Grid.SetColumn(testSpinner, 1);
        Grid.SetColumn(testStatusText, 2);
        testRow.Children.Add(testBtn);
        testRow.Children.Add(testSpinner);
        testRow.Children.Add(testStatusText);

        var testCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Padding = new Thickness(12, 10, 14, 10),
            Child = testRow
        };

        var fieldsPanel = new StackPanel { Spacing = 12 };

        var formScroll = new ScrollViewer
        {
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Spacing = 12,
                Width = 488,
                Padding = new Thickness(0, 0, 10, 0),
                Children =
                {
                    selectedBanner,
                    nameLetterGrid,
                    fieldsPanel,
                    optionsCard,
                    testCard
                }
            }
        };

        // Root container switching between Picker & Form
        var rootHost = new Grid();
        rootHost.Children.Add(pickerView);
        rootHost.Children.Add(formScroll);

        var dialog = new ContentDialog
        {
            Title = isEdit ? $"Edit Drive — {existing!.Name}" : "Add Cloud / Network Drive",
            Content = rootHost,
            PrimaryButtonText = isEdit ? "Save Changes" : "Add Drive",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        void ShowStep(bool showPicker)
        {
            pickerView.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
            formScroll.Visibility = showPicker ? Visibility.Collapsed : Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = !showPicker;
            dialog.Title = showPicker
                ? "Select Storage Provider"
                : isEdit
                    ? $"Edit Drive — {existing!.Name}"
                    : $"Configure {selectedProvider.Name}";
        }

        void ApplySelectedProvider(ProviderDefinition def, bool updateDefaults)
        {
            selectedProvider = def;

            var accentColor = ParseHexColor(def.ColorHex);
            selectedIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, accentColor.R, accentColor.G, accentColor.B));
            selectedIconBadge.Child = new FontIcon
            {
                Glyph = def.Glyph,
                FontSize = 16,
                Foreground = new SolidColorBrush(accentColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            selectedProviderName.Text = def.Name;
            selectedProviderDesc.Text = def.Description;

            fieldsPanel.Children.Clear();
            var f = def.Fields;

            // Contextual labels & placeholders per provider
            serverBox.Header = def.Id == "sharepoint" ? "SharePoint Site Filter (Optional)" : "Server / Host";
            serverBox.PlaceholderText = def.Id == "sharepoint" ? "e.g. Marketing or contoso (blank = all sites)" : "nas.example.com";
            endpointBox.Header = def.Id switch
            {
                "azure_blob" => "SAS URL or Custom Endpoint (Optional)",
                "wasabi" or "digitalocean" => "Custom Endpoint URL (Optional — auto-set from Region)",
                _ => "Endpoint URL"
            };
            endpointBox.PlaceholderText = def.Id switch
            {
                "azure_blob" => "Optional https://<account>.blob.core.windows.net/?sv=...",
                "wasabi" => "Auto: s3.<region>.wasabisys.com",
                "digitalocean" => "Auto: <region>.digitaloceanspaces.com",
                _ => "https://s3.amazonaws.com"
            };
            bucketBox.Header = def.Id == "azure_blob" ? "Container Name" : "Bucket / Container";
            userBox.Header = def.Id switch
            {
                "azure_blob" => "Storage Account Name",
                "mega" => "MEGA Email",
                "yandex" => "Yandex Email / Username",
                "s3" or "minio" or "r2" or "wasabi" or "b2" or "digitalocean" => "Access Key ID",
                _ => "Username"
            };
            passBox.Header = def.Id switch
            {
                "azure_blob" => "Account Key",
                "yandex" => "Yandex App Password",
                "s3" or "minio" or "r2" or "wasabi" or "b2" or "digitalocean" => "Secret Access Key",
                _ => "Password"
            };

            if (f.Server && f.Port)
            {
                if (updateDefaults && def.DefaultPort.HasValue) portBox.Value = def.DefaultPort.Value;
                fieldsPanel.Children.Add(serverPortGrid);
            }
            else if (f.Server)
            {
                fieldsPanel.Children.Add(serverBox);
            }
            if (f.Endpoint) fieldsPanel.Children.Add(endpointBox);
            if (f.Bucket) fieldsPanel.Children.Add(bucketBox);
            if (f.Region) fieldsPanel.Children.Add(regionBox);
            if (f.Path) fieldsPanel.Children.Add(remotePathBox);
            if (f.LocalPath) fieldsPanel.Children.Add(localPathGrid);
            if (f.Username) fieldsPanel.Children.Add(userBox);
            if (f.Password) fieldsPanel.Children.Add(passBox);
            if (f.Token)
            {
                fieldsPanel.Children.Add(oauthPanel);
                UpdateOAuthStatusUI();
            }
            if (ProviderCatalog.SupportsDriveDiscovery(def.Id))
            {
                drivePickerCombo.Header = def.Id switch
                {
                    "sharepoint" => "SharePoint Document Library",
                    "google_workspace" => "Google Drive / Shared Drive",
                    _ => "OneDrive Target Drive"
                };
                if (!string.IsNullOrWhiteSpace(selectedDriveId) && def.Id != "google_workspace" && discoveredChoices.Count == 0)
                {
                    PopulateDriveChoices(
                        [new CloudDriveChoice { Id = selectedDriveId, DriveType = selectedDriveType, Label = $"Saved Drive ({selectedDriveId})" }],
                        selectedDriveId);
                }
                else if (!string.IsNullOrWhiteSpace(selectedTeamDriveId) && def.Id == "google_workspace" && discoveredChoices.Count == 0)
                {
                    PopulateDriveChoices(
                        [new CloudDriveChoice { Id = selectedTeamDriveId, Label = $"Saved Shared Drive ({selectedTeamDriveId})" }],
                        selectedTeamDriveId);
                }
                fieldsPanel.Children.Add(discoveryPanel);
            }

            // Reflow visible mount options compactly in 2 columns with no empty gaps
            optionsGrid.Children.Clear();
            optionsGrid.RowDefinitions.Clear();
            var visibleOptions = new List<CheckBox> { autoMountCheck, readOnlyCheck };
            if (def.SupportsFileLock) visibleOptions.Add(fileLockCheck);
            if (f.UseSsl) visibleOptions.Add(sslCheck);

            var optRows = (visibleOptions.Count + 1) / 2;
            for (int r = 0; r < optRows; r++)
            {
                optionsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            for (int i = 0; i < visibleOptions.Count; i++)
            {
                Grid.SetRow(visibleOptions[i], i / 2);
                Grid.SetColumn(visibleOptions[i], i % 2);
                optionsGrid.Children.Add(visibleOptions[i]);
            }

            if (updateDefaults && !isEdit)
            {
                nameBox.Text = def.Name;
                fileLockCheck.IsChecked = def.SupportsFileLock;
                testStatusText.Text = "Verify credentials before saving";
                testStatusText.Opacity = 0.65;
                testStatusText.ClearValue(TextBlock.ForegroundProperty);
                discoveredChoices.Clear();
                drivePickerCombo.ItemsSource = null;
                selectedDriveId = null;
                selectedDriveType = null;
                selectedTeamDriveId = null;
                discoveryStatusText.Text = string.Empty;
            }
        }

        void RenderCategoryTabs()
        {
            categoryTabsPanel.Children.Clear();
            var isSearching = !string.IsNullOrWhiteSpace(searchBox.Text);

            var shortLabels = new Dictionary<StorageCategory, string>
            {
                [StorageCategory.Personal] = "Personal",
                [StorageCategory.Enterprise] = "Enterprise",
                [StorageCategory.Object] = "Object S3",
                [StorageCategory.Nas] = "NAS / SSH",
                [StorageCategory.Local] = "Local"
            };

            foreach (var (cat, label, _) in ProviderCatalog.Categories)
            {
                var isSelected = !isSearching && activeCategory == cat;
                var tabBtn = new Button
                {
                    Content = shortLabels.GetValueOrDefault(cat, label),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(12, 5, 12, 5),
                    FontSize = 12
                };
                if (isSelected)
                {
                    tabBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                }
                tabBtn.Click += (_, _) =>
                {
                    searchBox.Text = string.Empty;
                    activeCategory = cat;
                    RenderCategoryTabs();
                    RenderProviderTiles();
                };
                categoryTabsPanel.Children.Add(tabBtn);
            }
        }

        void RenderProviderTiles()
        {
            providerGridPanel.Children.Clear();
            providerGridPanel.RowDefinitions.Clear();

            var query = searchBox.Text?.Trim() ?? string.Empty;
            var items = ProviderCatalog.All
                .Where(p => !string.IsNullOrEmpty(query)
                    ? p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                      p.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                    : activeCategory is null || p.Category == activeCategory.Value)
                .ToList();

            var rowCount = (items.Count + 1) / 2;
            for (int r = 0; r < rowCount; r++)
            {
                providerGridPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            var cardBg = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
            var cardStroke = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];

            for (int i = 0; i < items.Count; i++)
            {
                var p = items[i];
                var color = ParseHexColor(p.ColorHex);
                var isCurrent = p.Id == selectedProvider.Id;

                var tileGrid = new Grid { ColumnSpacing = 10 };
                tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var badge = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.FromArgb(0x28, color.R, color.G, color.B)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon
                    {
                        Glyph = p.Glyph,
                        FontSize = 15,
                        Foreground = new SolidColorBrush(color),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetColumn(badge, 0);

                var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = p.Name,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = p.Description,
                    FontSize = 11,
                    Opacity = 0.65,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(textStack, 1);

                tileGrid.Children.Add(badge);
                tileGrid.Children.Add(textStack);

                Brush tileBorderBrush = cardStroke;
                Brush? tileBorderHoverBrush = null;
                if (isCurrent)
                {
                    if (Application.Current.Resources["AccentFillColorDefaultBrush"] is SolidColorBrush accentBrush)
                    {
                        var ac = accentBrush.Color;
                        tileBorderBrush = new SolidColorBrush(Color.FromArgb(0x55, ac.R, ac.G, ac.B));
                        tileBorderHoverBrush = new SolidColorBrush(Color.FromArgb(0x88, ac.R, ac.G, ac.B));
                    }
                }

                var tileBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(10, 10, 10, 10),
                    CornerRadius = new CornerRadius(8),
                    Background = cardBg,
                    BorderBrush = tileBorderBrush,
                    BorderThickness = new Thickness(1),
                    Content = tileGrid
                };
                if (tileBorderHoverBrush is not null)
                {
                    tileBtn.Resources["ButtonBorderBrushPointerOver"] = tileBorderHoverBrush;
                    tileBtn.Resources["ButtonBorderBrushPressed"] = tileBorderHoverBrush;
                }
                ToolTipService.SetToolTip(tileBtn, p.Description);

                tileBtn.Click += (_, _) =>
                {
                    ApplySelectedProvider(p, updateDefaults: true);
                    ShowStep(showPicker: false);
                };

                Grid.SetRow(tileBtn, i / 2);
                Grid.SetColumn(tileBtn, i % 2);
                providerGridPanel.Children.Add(tileBtn);
            }
        }

        searchBox.TextChanged += (_, _) =>
        {
            RenderCategoryTabs();
            RenderProviderTiles();
        };

        changeProviderBtn.Click += (_, _) =>
        {
            activeCategory = selectedProvider.Category;
            RenderCategoryTabs();
            RenderProviderTiles();
            ShowStep(showPicker: true);
        };

        DriveConfig BuildConfig(ProviderDefinition def)
        {
            var f = def.Fields;
            return new DriveConfig
            {
                Provider = def.Id,
                Server = f.Server && !string.IsNullOrWhiteSpace(serverBox.Text) ? serverBox.Text.Trim() : null,
                Port = f.Port && !double.IsNaN(portBox.Value) ? (int)portBox.Value : null,
                Endpoint = f.Endpoint && !string.IsNullOrWhiteSpace(endpointBox.Text) ? endpointBox.Text.Trim() : null,
                Bucket = f.Bucket && !string.IsNullOrWhiteSpace(bucketBox.Text) ? bucketBox.Text.Trim() : null,
                Region = f.Region && !string.IsNullOrWhiteSpace(regionBox.Text) ? regionBox.Text.Trim() : null,
                RemotePath = f.Path && !string.IsNullOrWhiteSpace(remotePathBox.Text) ? remotePathBox.Text.Trim() : null,
                LocalPath = f.LocalPath && !string.IsNullOrWhiteSpace(localPathBox.Text) ? localPathBox.Text.Trim() : null,
                Username = f.Username && !string.IsNullOrWhiteSpace(userBox.Text) ? userBox.Text.Trim() : null,
                Password = f.Password && !string.IsNullOrEmpty(passBox.Password) ? passBox.Password : null,
                Token = f.Token && !string.IsNullOrWhiteSpace(tokenBox.Text) ? tokenBox.Text.Trim() : null,
                UseSsl = f.UseSsl ? (sslCheck.IsChecked ?? true) : null,
                DriveId = def.Id is "onedrive" or "microsoft_365" or "sharepoint" ? selectedDriveId : null,
                DriveType = def.Id is "onedrive" or "microsoft_365" or "sharepoint" ? selectedDriveType : null,
                TeamDriveId = def.Id == "google_workspace" ? selectedTeamDriveId : null,
                ClientId = f.Token && !string.IsNullOrWhiteSpace(clientIdBox.Text) ? clientIdBox.Text.Trim() : null,
                ClientSecret = f.Token && !string.IsNullOrEmpty(clientSecretBox.Password) ? clientSecretBox.Password : null
            };
        }

        testBtn.Click += async (_, _) =>
        {
            testBtn.IsEnabled = false;
            testSpinner.IsActive = true;
            testSpinner.Visibility = Visibility.Visible;
            testStatusText.Text = "Testing connection...";
            testStatusText.Opacity = 0.85;
            testStatusText.ClearValue(TextBlock.ForegroundProperty);
            var result = await App.DriveEngine.TestConnectionAsync(BuildConfig(selectedProvider));
            testSpinner.IsActive = false;
            testSpinner.Visibility = Visibility.Collapsed;
            testStatusText.Text = result.Message;
            testStatusText.Opacity = 1.0;
            testStatusText.Foreground = result.Success
                ? (Brush)Application.Current.Resources["SuccessDotBrush"]
                : (Brush)Application.Current.Resources["DangerDotBrush"];
            testBtn.IsEnabled = true;
        };

        // Initialize state
        ApplySelectedProvider(selectedProvider, updateDefaults: false);
        RenderCategoryTabs();
        RenderProviderTiles();
        ShowStep(showPicker: startOnPicker);

        var res = await dialog.ShowAsync();
        oauthCts?.Cancel();
        if (res != ContentDialogResult.Primary) return null;

        var chosenLetter = ((letterCombo.SelectedItem as ComboBoxItem)?.Tag as string) ?? "Z";

        var drive = existing ?? new DriveItem();
        drive.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? selectedProvider.Name : nameBox.Text.Trim();
        drive.Provider = selectedProvider.Id;
        drive.Letter = chosenLetter;
        drive.MountType = selectedProvider.Id == "local_disk" ? "local" : "network";
        drive.ReadOnly = readOnlyCheck.IsChecked ?? false;
        drive.AutoMount = autoMountCheck.IsChecked ?? true;
        drive.FileLock = selectedProvider.SupportsFileLock && (fileLockCheck.IsChecked ?? false);
        drive.Config = BuildConfig(selectedProvider);

        return App.DriveEngine.SaveDrive(drive);
    }

    public static async Task ShowDriveDetailsAsync(XamlRoot xamlRoot, DriveItem drive)
    {
        var def = ProviderCatalog.GetById(drive.Provider);
        var endpoint = drive.Provider switch
        {
            "local_disk" => drive.Config.LocalPath ?? "—",
            "yandex" => "https://webdav.yandex.com",
            "mega" => "MEGA Cloud",
            _ when ProviderCatalog.IsOAuthProvider(drive.Provider) =>
                !string.IsNullOrWhiteSpace(drive.Config.DriveId) ? $"OAuth ({drive.Config.DriveType ?? "drive"}: {drive.Config.DriveId})"
                : !string.IsNullOrWhiteSpace(drive.Config.TeamDriveId) ? $"OAuth (Shared Drive: {drive.Config.TeamDriveId})"
                : "OAuth Connected",
            _ => drive.Config.Endpoint ?? $"{drive.Config.Server ?? "—"}{(drive.Config.Port.HasValue ? $":{drive.Config.Port}" : "")}{drive.Config.RemotePath ?? ""}"
        };

        var grid = new Grid { RowSpacing = 10, ColumnSpacing = 16, MinWidth = 400 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rows = new (string Label, string Value)[]
        {
            ("Drive Letter", $"{drive.Letter}:\\"),
            ("Provider", def.Name),
            ("Status", drive.Status.ToUpperInvariant()),
            ("Target / Endpoint", string.IsNullOrWhiteSpace(endpoint) ? "—" : endpoint),
            ("Username", string.IsNullOrWhiteSpace(drive.Config.Username) ? "—" : drive.Config.Username!),
            ("Storage Used", drive.Stats.TotalBytes > 0
                ? $"{DriveEngineService.FormatBytes(drive.Stats.UsedBytes)} of {DriveEngineService.FormatBytes(drive.Stats.TotalBytes)}"
                : "Not available until mounted"),
            ("Access Mode", drive.ReadOnly ? "Read-Only" : "Read / Write"),
            ("Office File Lock", drive.FileLock ? "Enabled" : "Disabled"),
            ("Auto-Mount", drive.AutoMount ? "Enabled" : "Disabled")
        };

        for (int i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var lbl = new TextBlock { Text = rows[i].Label, Opacity = 0.65, FontSize = 13 };
            var val = new TextBlock { Text = rows[i].Value, FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(lbl, i);
            Grid.SetColumn(lbl, 0);
            Grid.SetRow(val, i);
            Grid.SetColumn(val, 1);
            grid.Children.Add(lbl);
            grid.Children.Add(val);
        }

        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(grid);

        if (!string.IsNullOrWhiteSpace(drive.StatusMessage))
        {
            stack.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Error,
                Title = "Last Error",
                Message = drive.StatusMessage
            });
        }

        var dialog = new ContentDialog
        {
            Title = $"{drive.Name} ({drive.Letter}:)",
            Content = stack,
            CloseButtonText = "Close",
            PrimaryButtonText = drive.Status == "mounted" ? "Open in Explorer" : null,
            XamlRoot = xamlRoot
        };

        var res = await dialog.ShowAsync();
        if (res == ContentDialogResult.Primary && drive.Status == "mounted")
        {
            App.DriveEngine.OpenInExplorer(drive.Letter);
        }
    }

    public static async Task<bool> ConfirmUnmountDriveAsync(XamlRoot xamlRoot, DriveItem drive)
    {
        var dialog = new ContentDialog
        {
            Title = $"Unmount {drive.Name} ({drive.Letter}:)",
            Content = new TextBlock
            {
                Text = $"Disconnect \"{drive.Name}\" from drive {drive.Letter}:\\? Make sure any open files on this drive are saved before unmounting.",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "Unmount",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task<bool> ConfirmUnmountAllAsync(XamlRoot xamlRoot, IReadOnlyList<DriveItem> mountedDrives)
    {
        var listText = string.Join(", ", mountedDrives.Select(d => $"{d.Name} ({d.Letter}:)"));
        var dialog = new ContentDialog
        {
            Title = "Unmount All Drives",
            Content = new TextBlock
            {
                Text = $"Disconnect {mountedDrives.Count} mounted drive{(mountedDrives.Count == 1 ? "" : "s")} ({listText})? Make sure any open files are saved first.",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "Unmount All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task<bool> ConfirmDeleteDriveAsync(XamlRoot xamlRoot, DriveItem drive)
    {
        var mountedWarning = drive.Status == "mounted"
            ? $" It is currently mounted on {drive.Letter}:\\ and will be disconnected first."
            : string.Empty;

        var dialog = new ContentDialog
        {
            Title = $"Delete {drive.Name} ({drive.Letter}:)",
            Content = new TextBlock
            {
                Text = $"Delete \"{drive.Name}\" ({drive.Letter}:) from RaDrive?{mountedWarning} Your remote files will not be affected.",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static Color ParseHexColor(string hex)
    {
        var clean = hex.TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return Color.FromArgb(255, 0x71, 0x71, 0x7A);
    }
}
