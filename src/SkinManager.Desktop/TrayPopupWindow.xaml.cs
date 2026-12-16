using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SkinManager.Desktop;

public partial class TrayPopupWindow : Window
{
    private readonly Func<(SkinAppearance Appearance, bool CanSwitch)> _getAppearance;
    private readonly Func<SkinAppearance, Task> _setAppearance;
    private readonly Action _restore;
    private readonly Func<VideoSound, Task<string?>> _setSound;
    private readonly DispatcherTimer _soundDelay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private VideoSound _sound;
    private SkinAppearance _nextAppearance;
    private bool _switching;
    private bool _dismissing;

    internal TrayPopupWindow(
        Func<(SkinAppearance Appearance, bool CanSwitch)> getAppearance,
        Func<SkinAppearance, Task> setAppearance,
        Action restore,
        VideoSound sound,
        Func<VideoSound, Task<string?>> setSound,
        string? targetName = null)
    {
        _getAppearance = getAppearance;
        _setAppearance = setAppearance;
        _restore = restore;
        _setSound = setSound;
        _sound = sound;
        InitializeComponent();
        if (targetName is not null)
        {
            TargetLabel.Text = targetName;
            TargetLabel.Visibility = Visibility.Visible;
            SoundPanel.ToolTip = AppLocalization.Format("{0} 皮肤音量", targetName);
        }
        RefreshAppearance();
        VolumeSlider.Value = sound.Volume;
        RefreshSound();
        VolumeSlider.ValueChanged += VolumeSlider_ValueChanged;
        _soundDelay.Tick += CommitSound;
        Closing += (_, _) =>
        {
            _dismissing = true;
            if (_soundDelay.IsEnabled) CommitSound(this, EventArgs.Empty);
        };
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

    private void RefreshSound()
    {
        var muted = _sound.EffectiveVolume == 0;
        MutedIcon.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
        SoundIcon.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
        VolumeSlider.Opacity = muted ? .6 : 1;
        VolumeText.Text = muted ? AppLocalization.Get("已静音") : $"{_sound.Volume}%";
        var action = AppLocalization.Get(muted ? "取消皮肤视频静音" : "静音皮肤视频");
        MuteButton.ToolTip = action;
        AutomationProperties.SetName(MuteButton, action);
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_sound.Volume == 0) VolumeSlider.Value = 50;
        else _sound = _sound with { Muted = !_sound.Muted };
        RefreshSound();
        CommitSound(this, EventArgs.Empty);
        Mouse.Capture(this, CaptureMode.SubTree);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _sound = new VideoSound((int)e.NewValue, e.NewValue == 0);
        RefreshSound();
        _soundDelay.Start();
    }

    private async void CommitSound(object? sender, EventArgs e)
    {
        _soundDelay.Stop();
        var sound = _sound;
        var error = await _setSound(sound);
        if (_dismissing || _sound != sound) return;
        SoundError.Text = error;
        SoundError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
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
