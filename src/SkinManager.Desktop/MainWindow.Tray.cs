using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private ManagerTrayIcon? _trayIcon;
    private TrayPopupWindow? _trayPopup;
    private WindowState _lastVisibleWindowState;

    private void TraySourceInitialized(object? sender, EventArgs e) =>
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook(TrayWindowProc);

    private nint TrayWindowProc(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int wmSysCommand = 0x0112;
        const int scClose = 0xF060;
        if (message == wmSysCommand && (wParam.ToInt64() & 0xFFF0) == scClose &&
            AppThemeService.CloseToTray && !_closePreparationInProgress && !_allowWindowClose && IsVisible)
        {
            HideToTray(window);
            handled = true;
        }

        return 0;
    }

    private void HideToTray(nint window)
    {
        _trayIcon = new ManagerTrayIcon(Dispatcher, ShowTrayPopup, Close);
        ShowOwnedPopups(window, false);
        Hide();
    }

    internal void ShowTrayPopup(Rectangle workArea)
    {
        if (_trayIcon is null)
        {
            return;
        }

        _trayPopup?.Dismiss();
        var popup = new TrayPopupWindow(GetTraySkinAppearance, SetTraySkinAppearanceAsync, RestoreFromTray);
        _trayPopup = popup;
        popup.Closed += (_, _) => _trayPopup = null;
        popup.ShowAt(workArea);
    }

    private void RestoreFromTray()
    {
        CloseTrayResources();
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _lastVisibleWindowState;
        }
        ShowOwnedPopups(new WindowInteropHelper(this).Handle, true);
        Activate();
    }

    private void CloseTrayResources()
    {
        _trayPopup?.Dismiss();
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowOwnedPopups(nint window, [MarshalAs(UnmanagedType.Bool)] bool show);
}
