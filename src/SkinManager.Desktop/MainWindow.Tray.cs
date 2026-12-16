using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using SkinManager.Runtime;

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
        var popup = new TrayPopupWindow(GetTraySkinAppearance, SetTraySkinAppearanceAsync, RestoreFromTray,
            ReadVideoSound(), SetVideoSoundAsync, UsingExtension ? TargetName : null);
        _trayPopup = popup;
        popup.Closed += (_, _) => _trayPopup = null;
        popup.ShowAt(workArea);
    }

    private VideoSound ReadVideoSound()
    {
        try { return _startupPreferencesService.ReadVideoSound(TargetId); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            SetStartupStatus(AppLocalization.Format("无法读取皮肤音量。{0}", ex.Message));
            return new VideoSound();
        }
    }

    internal async Task<string?> SetVideoSoundAsync(VideoSound sound)
    {
        var target = _extension;
        if (target is not null && UnavailableReason(target) is { } reason)
        {
            ShowExtensionError(reason);
            return reason;
        }
        string? error = null;
        try { _startupPreferencesService.SetVideoSound(sound, TargetId); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            error = AppLocalization.Format("无法保存皮肤音量。{0}", ex.Message);
        }
        if (target is not null)
        {
            try { await target.SetVolumeAsync(sound.EffectiveVolume / 100d, CancellationToken.None); }
            catch (Exception ex)
            {
                error = AppLocalization.Format("无法调整皮肤音量。{0}", ex.Message);
            }
        }
        else if (_lastRuntimeStatus?.State is RuntimeStatusState.Connected or RuntimeStatusState.Applying)
        {
            var result = await _runtimeController.SetVideoVolumeAsync(sound.EffectiveVolume);
            if (result.State == RuntimeStatusState.Error)
                error = AppLocalization.Format("无法调整皮肤音量。{0}", result.Message);
        }
        if (error is not null && ReferenceEquals(target, _extension)) SetStartupStatus(error);
        return error;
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
