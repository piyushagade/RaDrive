using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaDrive.Models;
using RaDrive.Services;
using Windows.UI;

namespace RaDrive.Views;

public sealed partial class ProvidersPage : Page
{
    private readonly ToastController _toast;
    private StorageCategory? _selectedCategory;

    public ProvidersPage()
    {
        InitializeComponent();
        _toast = new ToastController(ToastInfoBar);
        Loaded += async (_, _) =>
        {
            BuildCategoryPills();
            RenderProviders();
            await RenderDriveLetterMapAsync();
        };
    }

    private void BuildCategoryPills()
    {
        CategoryFilterPanel.Children.Clear();

        void AddPill(string label, StorageCategory? category)
        {
            var isSelected = _selectedCategory == category;
            var btn = new Button
            {
                Content = label,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12
            };
            if (isSelected)
            {
                btn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            }
            btn.Click += (_, _) =>
            {
                _selectedCategory = category;
                BuildCategoryPills();
                RenderProviders();
            };
            CategoryFilterPanel.Children.Add(btn);
        }

        AddPill("All", null);
        foreach (var (cat, label, _) in ProviderCatalog.Categories)
        {
            AddPill(label, cat);
        }
    }

    private void RenderProviders()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var filtered = ProviderCatalog.All
            .Where(p => _selectedCategory is null || p.Category == _selectedCategory.Value)
            .Where(p => string.IsNullOrEmpty(query) ||
                        p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        p.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        CatalogHeaderTitle.Text = _selectedCategory is null
            ? "All Supported Providers"
            : ProviderCatalog.Categories.First(c => c.Category == _selectedCategory.Value).Label;
        ProviderCountBadge.Text = filtered.Count == 1 ? "1 provider" : $"{filtered.Count} providers";

        ProvidersListPanel.Children.Clear();
        var divider = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        var mutedBg = (Brush)Application.Current.Resources["MutedPillBrush"];

        for (int i = 0; i < filtered.Count; i++)
        {
            var provider = filtered[i];
            var accentColor = ParseHexColor(provider.ColorHex);

            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBadge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(0x28, accentColor.R, accentColor.G, accentColor.B)),
                Child = new FontIcon
                {
                    Glyph = provider.Glyph,
                    FontSize = 15,
                    Foreground = new SolidColorBrush(accentColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBadge, 0);
            row.Children.Add(iconBadge);

            var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            nameRow.Children.Add(new TextBlock
            {
                Text = provider.Name,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            if (provider.SupportsFileLock)
            {
                nameRow.Children.Add(new Border
                {
                    Background = mutedBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "File Lock", FontSize = 10, Opacity = 0.75 }
                });
            }
            textStack.Children.Add(nameRow);

            var desc = new TextBlock
            {
                Text = provider.Description,
                FontSize = 12,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTipService.SetToolTip(desc, provider.Description);
            textStack.Children.Add(desc);
            Grid.SetColumn(textStack, 1);
            row.Children.Add(textStack);

            var connectBtn = new Button
            {
                Content = "Connect",
                Padding = new Thickness(12, 5, 12, 5),
                Height = 30,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            connectBtn.Click += async (_, _) =>
            {
                var added = await DriveDialogs.ShowAddOrEditDriveAsync(XamlRoot, preselectedProviderId: provider.Id);
                if (added is not null)
                {
                    _toast.Show(
                        "Drive Created",
                        $"Added {added.Name} ({added.Letter}:). Switch to Dashboard to mount.",
                        InfoBarSeverity.Success,
                        actionLabel: "Go to Dashboard",
                        onAction: () => App.MainWin?.NavigateTo("dashboard"));
                    await RenderDriveLetterMapAsync();
                }
            };
            Grid.SetColumn(connectBtn, 2);
            row.Children.Add(connectBtn);

            ProvidersListPanel.Children.Add(row);
            if (i < filtered.Count - 1)
                ProvidersListPanel.Children.Add(new Border { Height = 1, Background = divider });
        }
    }

    private async Task RenderDriveLetterMapAsync()
    {
        var sys = await App.DriveEngine.GetSystemInfoAsync();
        var radriveLetters = App.DriveEngine.GetDrives()
            .Where(d => d.Status == "mounted")
            .Select(d => d.Letter.ToUpperInvariant())
            .ToHashSet();

        FreeLettersBadge.Text = $"{sys.AvailableDriveLetters.Count} available";
        DriveLetterGrid.Children.Clear();

        var successSubtle = (Brush)Application.Current.Resources["SuccessSubtleBrush"];
        var successDot = (Brush)Application.Current.Resources["SuccessDotBrush"];
        var mutedBg = (Brush)Application.Current.Resources["MutedPillBrush"];

        for (char c = 'A'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            var isRaDrive = radriveLetters.Contains(letter);
            var isOccupied = sys.OccupiedDriveLetters.Contains(letter);

            var chip = new Border
            {
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(6),
                Background = isRaDrive ? successSubtle : isOccupied ? mutedBg : new SolidColorBrush(Color.FromArgb(0x12, 0x80, 0x80, 0x80)),
                BorderThickness = new Thickness(1),
                BorderBrush = isRaDrive ? successDot : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Child = new TextBlock
                {
                    Text = $"{letter}:",
                    FontSize = 12,
                    FontWeight = isRaDrive || isOccupied ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Opacity = isRaDrive ? 1.0 : isOccupied ? 0.85 : 0.45,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = isRaDrive ? successDot : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                }
            };

            ToolTipService.SetToolTip(chip, isRaDrive
                ? $"{letter}: Mounted by RaDrive"
                : isOccupied
                    ? $"{letter}: In use by Windows"
                    : $"{letter}: Available");

            DriveLetterGrid.Children.Add(chip);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderProviders();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RenderDriveLetterMapAsync();
        _toast.Show("Refreshed", "Updated Windows drive letter availability.", InfoBarSeverity.Informational);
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
        return Color.FromArgb(255, 0xE0, 0x5A, 0x2B);
    }
}
