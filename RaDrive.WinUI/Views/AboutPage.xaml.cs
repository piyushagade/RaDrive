using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RaDrive.Views;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadInfoAsync();
    }

    private async Task LoadInfoAsync()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Split('+')[0]
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "2.1.0";

        VersionText.Text = $"v{version}";
        DetailedVersionText.Text = $"{version} (x64)";
        AppDataText.Text = App.Settings.AppDataDirectory;
        ToolTipService.SetToolTip(AppDataText, App.Settings.AppDataDirectory);

        var sys = await App.DriveEngine.GetSystemInfoAsync();
        PlatformText.Text = $"{sys.OsVersion} · .NET 8 · WinUI 3";

        EngineStatusText.Text = sys.EngineAvailable
            ? $"Available ({Path.GetFileName(sys.EnginePath)})"
            : "Not detected";
        EngineStatusText.Foreground = sys.EngineAvailable
            ? (Brush)Application.Current.Resources["SuccessDotBrush"]
            : (Brush)Application.Current.Resources["DangerDotBrush"];
        if (!string.IsNullOrWhiteSpace(sys.EnginePath))
        {
            ToolTipService.SetToolTip(EngineStatusText, sys.EnginePath);
        }

        WinFspStatusText.Text = sys.WinFspAvailable
            ? "WinFsp installed"
            : "WinFsp not installed (install from Settings)";
        WinFspStatusText.Foreground = sys.WinFspAvailable
            ? (Brush)Application.Current.Resources["SuccessDotBrush"]
            : (Brush)Application.Current.Resources["DangerDotBrush"];
    }

    private void OpenWhatsNew_Click(object sender, RoutedEventArgs e)
    {
        App.MainWin?.NavigateTo("whatsnew");
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(App.Settings.AppDataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{App.Settings.AppDataDirectory}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }
}
