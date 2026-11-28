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
    private const int GwlStyle = -16;
    private const int WsBorder = 0x00800000;
    private const int WsDlgFrame = 0x00400000;
    private const int WsThickFrame = 0x00040000;
    private const int WsCaption = 0x00C00000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    private readonly Action _onOpen;
    private readonly Action _onMountAll;
    private readonly Action _onUnmountAll;
    private readonly Action _onExit;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;

    public TrayFlyoutWindow(Action onOpen, Action onMountAll, Action onUnmountAll, Action onExit)
    {
        InitializeComponent();
        _onOpen = onOpen;
        _onMountAll = onMountAll;
        _onUnmountAll = onUnmountAll;
        _onExit = onExit;

        SystemBackdrop = new DesktopAcrylicBackdrop();
        ExtendsContentIntoTitleBar = true;

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        _appWindow.IsShownInSwitchers = false;
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        // Strip Win32 non-client border/frame styles so no white 1-2px host frame peeks around XAML content
        try
        {
            var style = GetWindowLong(_hwnd, GwlStyle);
            style &= ~(WsCaption | WsThickFrame | WsBorder | WsDlgFrame);
            SetWindowLong(_hwnd, GwlStyle, style);
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);

            int pref = DwmwcpRound;
            DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
            int noBorder = DwmwaColorNone;
            DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));
        }
        catch { }

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                _appWindow.Hide();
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

        // Match DWM dark mode and suppress the default white DWM border completely
        try
        {
            var isDark = theme == ElementTheme.Dark ||
                         (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            int darkVal = isDark ? 1 : 0;
            DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref darkVal, sizeof(int));
            int noBorder = DwmwaColorNone;
            DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));
        }
        catch { }

        const double logicalWidth = 236;
        RootGrid.Measure(new Size(logicalWidth, 600));
        var logicalHeight = Math.Max(204, Math.Ceiling(RootGrid.DesiredSize.Height) + 6);

        var dpi = GetDpiForWindow(_hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;

        var widthPx = (int)Math.Ceiling(logicalWidth * scale);
        var heightPx = (int)Math.Ceiling(logicalHeight * scale);
        var marginPx = (int)Math.Ceiling(8 * scale);

        var display = DisplayArea.GetFromPoint(new PointInt32(screenX, screenY), DisplayAreaFallback.Nearest);
        var work = display.WorkArea;

        var x = Math.Clamp(screenX - widthPx / 2, work.X + marginPx, Math.Max(work.X + marginPx, work.X + work.Width - widthPx - marginPx));
        var y = Math.Clamp(screenY - heightPx - marginPx, work.Y + marginPx, Math.Max(work.Y + marginPx, work.Y + work.Height - heightPx - marginPx));

        _appWindow.MoveAndResize(new RectInt32(x, y, widthPx, heightPx));
        _appWindow.Show();
        Activate();
    }

    public void HideFlyout()
    {
        _appWindow.Hide();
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
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
