using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace SkinManager.Desktop;

public partial class TrayPopupWindow : Window
{
    private readonly Func<(SkinAppearance Appearance, bool CanSwitch)> _getAppearance;
    private readonly Func<SkinAppearance, Task> _setAppearance;
    private readonly Action _restore;
    private SkinAppearance _nextAppearance;
    private bool _switching;
    private bool _dismissing;

    internal TrayPopupWindow(
        Func<(SkinAppearance Appearance, bool CanSwitch)> getAppearance,
        Func<SkinAppearance, Task> setAppearance,
        Action restore)
    {
        _getAppearance = getAppearance;
        _setAppearance = setAppearance;
        _restore = restore;
        InitializeComponent();
        RefreshAppearance();
        Closing += (_, _) => _dismissing = true;
        Deactivated += (_, _) => Dismiss();
        PreviewMouseDown += Window_PreviewMouseDown;
        PreviewKeyDown += Window_PreviewKeyDown;
    }

    internal void ShowAt(Rectangle workArea)
    {
        const uint moveOnly = 0x0001 | 0x0004 | 0x0010; // NOSIZE | NOZORDER | NOACTIVATE
        var handle = new WindowInteropHelper(this).EnsureHandle();
        SetWindowPos(handle, 0, workArea.Left + workArea.Width / 2, workArea.Top + workArea.Height / 2, 0, 0, moveOnly);
        Show();
        GetWindowRect(handle, out var bounds);
        var gap = (int)Math.Round(12 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        SetWindowPos(handle, 0,
            workArea.Right - (bounds.Right - bounds.Left) - gap,
            workArea.Bottom - (bounds.Bottom - bounds.Top) - gap, 0, 0, moveOnly);
        Opacity = 1;
        Activate();
        if (!AppearanceButton.Focus())
        {
            RestoreButton.Focus();
        }
        Mouse.Capture(this, CaptureMode.SubTree);
    }

    internal void Dismiss()
    {
        if (_dismissing)
        {
            return;
        }

        _dismissing = true;
        if (ReferenceEquals(Mouse.Captured, this))
        {
            ReleaseMouseCapture();
        }

        Close();
    }

    private void RefreshAppearance()
    {
        var (appearance, canSwitch) = _getAppearance();
        _nextAppearance = appearance == SkinAppearance.Light ? SkinAppearance.Dark : SkinAppearance.Light;
        var light = AppLocalization.Get("浅色");
        var dark = AppLocalization.Get("深色");
        AppearanceText.Text = appearance switch
        {
            SkinAppearance.Light => light,
            SkinAppearance.Dark => dark,
            _ => AppLocalization.Get("浅色 / 深色")
        };
        LightIcon.Visibility = appearance == SkinAppearance.Light ? Visibility.Visible : Visibility.Collapsed;
        DarkIcon.Visibility = appearance == SkinAppearance.Dark ? Visibility.Visible : Visibility.Collapsed;
        NeutralIcon.Visibility = appearance == SkinAppearance.System ? Visibility.Visible : Visibility.Collapsed;
        var tooltip = canSwitch
            ? AppLocalization.Format("切换到{0}皮肤外观", _nextAppearance == SkinAppearance.Light ? light : dark)
            : AppLocalization.Get("此皮肤没有可切换的浅色与深色外观。");
        AppearanceButton.IsEnabled = canSwitch && !_switching;
        AppearanceButton.ToolTip = tooltip;
        AutomationProperties.SetName(AppearanceButton, canSwitch ? tooltip : AppearanceText.Text);
    }

    private async void AppearanceButton_Click(object sender, RoutedEventArgs e)
    {
        _switching = true;
        AppearanceButton.IsEnabled = false;
        Mouse.Capture(this, CaptureMode.SubTree);
        try
        {
            await _setAppearance(_nextAppearance);
        }
        finally
        {
            _switching = false;
            if (!_dismissing)
            {
                RefreshAppearance();
            }
        }
    }

    private void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _restore();
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (point.X < 0 || point.Y < 0 || point.X >= ActualWidth || point.Y >= ActualHeight)
        {
            Dismiss();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
