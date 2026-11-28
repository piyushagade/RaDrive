using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace RaDrive.Views;

public sealed partial class TrayFlyoutWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private readonly Action _onOpen;
    private readonly Action _onMountAll;
    private readonly Action _onUnmountAll;
    private readonly Action _onExit;

    public TrayFlyoutWindow(Action onOpen, Action onMountAll, Action onUnmountAll, Action onExit)
    {
        InitializeComponent();
        _onOpen = onOpen;
        _onMountAll = onMountAll;
        _onUnmountAll = onUnmountAll;
        _onExit = onExit;

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        appWindow.IsShownInSwitchers = false;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        int cornerPref = DwmwcpRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                appWindow.Hide();
            }
        };
    }

    public void ShowAt(int screenX, int screenY, ElementTheme theme, int mountedCount, int totalCount)
    {
        RootGrid.RequestedTheme = theme;
        StatusSummaryText.Text = mountedCount == 1
            ? $"1 of {totalCount} drive mounted"
            : $"{mountedCount} of {totalCount} drives mounted";
        StatusDot.Fill = mountedCount > 0
            ? (Brush)Application.Current.Resources["SuccessDotBrush"]
            : (Brush)Application.Current.Resources["MutedPillBrush"];

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        var isDark = theme == ElementTheme.Dark ||
                     (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
        int useDark = isDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;

        const double logicalWidth = 244;
        RootGrid.Measure(new Size(logicalWidth, double.PositiveInfinity));
        var logicalHeight = Math.Max(220, RootGrid.DesiredSize.Height + 6);

        var width = (int)Math.Ceiling(logicalWidth * scale);
        var height = (int)Math.Ceiling(logicalHeight * scale);
        var margin = (int)Math.Ceiling(8 * scale);

        var display = DisplayArea.GetFromPoint(new PointInt32(screenX, screenY), DisplayAreaFallback.Nearest);
        var work = display.WorkArea;

        var x = Math.Clamp(screenX - width / 2, work.X + margin, work.X + work.Width - width - margin);
        var y = Math.Clamp(screenY - height - margin, work.Y + margin, work.Y + work.Height - height - margin);

        appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        appWindow.Show();
        SetForegroundWindow(hwnd);
        Activate();
    }

    public void HideFlyout()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        AppWindow.GetFromWindowId(windowId).Hide();
    }

    private void OpenApp_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _onOpen();
    }

    private void MountAll_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _onMountAll();
    }

    private void UnmountAll_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _onUnmountAll();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _onExit();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
