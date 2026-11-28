using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RaDrive.Models;
using RaDrive.Services;

namespace RaDrive.Views;

public sealed partial class ActivityPage : Page
{
    private readonly ToastController _toast;
    private readonly DispatcherTimer _telemetryTimer;

    public ActivityPage()
    {
        InitializeComponent();
        _toast = new ToastController(ToastInfoBar);
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _telemetryTimer.Tick += async (_, _) => await RefreshLiveTransfersAsync();

        Loaded += async (_, _) =>
        {
            await RefreshAsync();
            _telemetryTimer.Start();
        };
        App.DriveEngine.ActivityChanged += OnActivityChanged;
        Unloaded += (_, _) =>
        {
            _telemetryTimer.Stop();
            App.DriveEngine.ActivityChanged -= OnActivityChanged;
        };
    }

    private void OnActivityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(RenderEvents);
    }

    private async Task RefreshAsync()
    {
        RenderEvents();
        await RefreshLiveTransfersAsync();
        var locks = await App.DriveEngine.ScanOfficeFileLocksAsync();
        RenderLocks(locks);
    }

    private async Task RefreshLiveTransfersAsync()
    {
        if (App.MainWin?.IsWindowVisible != true) return;
        var snap = await App.DriveEngine.PollLiveTelemetryAsync();
        TransfersListPanel.Children.Clear();

        var count = snap.ActiveTransfers.Count;
        TransfersCountBadge.Text = count == 0
            ? $"Idle • {DriveEngineService.FormatBytes(snap.TotalSpeedBps)}/s"
            : $"{count} active • {DriveEngineService.FormatBytes(snap.TotalSpeedBps)}/s";

        NoTransfersText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TransfersListPanel.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var divider = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        var mutedBg = (Brush)Application.Current.Resources["MutedPillBrush"];

        for (int i = 0; i < count; i++)
        {
            var tx = snap.ActiveTransfers[i];
            var stack = new StackPanel { Spacing = 4 };
            var top = new Grid { ColumnSpacing = 10 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Background = mutedBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock { Text = $"{tx.DriveLetter}:", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }
            };
            Grid.SetColumn(badge, 0);
            top.Children.Add(badge);

            var nameTxt = new TextBlock { Text = tx.FileName, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(nameTxt, tx.FileName);
            Grid.SetColumn(nameTxt, 1);
            top.Children.Add(nameTxt);

            var speedTxt = new TextBlock
            {
                Text = $"{DriveEngineService.FormatBytes((ulong)tx.SpeedBps)}/s • {tx.Percent:0}% ({DriveEngineService.FormatBytes(tx.BytesTransferred)} / {DriveEngineService.FormatBytes(tx.TotalBytes)})",
                FontSize = 11,
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(speedTxt, 2);
            top.Children.Add(speedTxt);

            stack.Children.Add(top);
            stack.Children.Add(new ProgressBar { Value = tx.Percent, Maximum = 100, Height = 4 });
            TransfersListPanel.Children.Add(stack);

            if (i < count - 1)
                TransfersListPanel.Children.Add(new Border { Height = 1, Background = divider });
        }
    }

    private void RenderLocks(List<LockedFileItem> locks)
    {
        LocksListPanel.Children.Clear();
        LocksCountBadge.Text = locks.Count == 1 ? "1 lock" : $"{locks.Count} locks";
        NoLocksText.Visibility = locks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LocksListPanel.Visibility = locks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var divider = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        var warnDot = (Brush)Application.Current.Resources["WarningDotBrush"];
        var mutedBg = (Brush)Application.Current.Resources["MutedPillBrush"];

        for (int i = 0; i < locks.Count; i++)
        {
            var item = locks[i];
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Background = mutedBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = $"{item.DriveLetter}:", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var pathStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var pathText = new TextBlock { Text = item.FilePath, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(pathText, item.FilePath);
            pathStack.Children.Add(pathText);
            pathStack.Children.Add(new TextBlock
            {
                Text = $"{item.DriveName} • Locked at {item.LockedAt:HH:mm:ss}",
                FontSize = 11,
                Opacity = 0.65
            });
            Grid.SetColumn(pathStack, 1);
            row.Children.Add(pathStack);

            var ownerPill = new Border
            {
                Background = mutedBg,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new Ellipse { Width = 8, Height = 8, Fill = warnDot, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = item.LockedBy, FontSize = 12 }
                    }
                }
            };
            Grid.SetColumn(ownerPill, 2);
            row.Children.Add(ownerPill);

            LocksListPanel.Children.Add(row);
            if (i < locks.Count - 1)
                LocksListPanel.Children.Add(new Border { Height = 1, Background = divider });
        }
    }

    private void RenderEvents()
    {
        var events = App.DriveEngine.GetActivityLog();
        EventsListPanel.Children.Clear();
        EventsCountBadge.Text = events.Count == 1 ? "1 event" : $"{events.Count} events";
        NoEventsText.Visibility = events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EventsListPanel.Visibility = events.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var successDot = (Brush)Application.Current.Resources["SuccessDotBrush"];
        var dangerDot = (Brush)Application.Current.Resources["DangerDotBrush"];
        var warnDot = (Brush)Application.Current.Resources["WarningDotBrush"];
        var brandDot = (Brush)Application.Current.Resources["BrandAccentBrush"];
        var divider = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

        for (int i = 0; i < events.Count; i++)
        {
            var entry = events[i];
            var dotBrush = entry.Severity switch
            {
                "Success" => successDot,
                "Error" => dangerDot,
                "Warning" => warnDot,
                _ => brandDot
            };

            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Ellipse { Width = 8, Height = 8, Fill = dotBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dot, 0);
            row.Children.Add(dot);

            var actionText = new TextBlock
            {
                Text = entry.Action,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(actionText, 1);
            row.Children.Add(actionText);

            var msgText = new TextBlock
            {
                Text = entry.Message,
                FontSize = 12,
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTipService.SetToolTip(msgText, entry.Message);
            Grid.SetColumn(msgText, 2);
            row.Children.Add(msgText);

            var timeText = new TextBlock
            {
                Text = entry.Timestamp.ToString("HH:mm:ss"),
                FontSize = 11,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeText, 3);
            row.Children.Add(timeText);

            EventsListPanel.Children.Add(row);
            if (i < events.Count - 1)
                EventsListPanel.Children.Add(new Border { Height = 1, Background = divider });
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
        _toast.Show("Activity Updated", "Scanned mounted drives for file locks and refreshed events.", InfoBarSeverity.Informational);
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        App.DriveEngine.ClearActivityLog();
        _toast.Show("Log Cleared", "Session event history has been cleared.", InfoBarSeverity.Informational);
    }

    private void OpenAuditLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = App.DriveEngine.AuditLogPath;
            if (!File.Exists(path)) File.WriteAllText(path, string.Empty);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _toast.Show("Could Not Open Audit Log", ex.Message, InfoBarSeverity.Error);
        }
    }
}
