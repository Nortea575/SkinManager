using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Point = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private static readonly DependencyPropertyKey IsPreviewFullscreenPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsPreviewFullscreen), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public static readonly DependencyProperty IsPreviewFullscreenProperty = IsPreviewFullscreenPropertyKey.DependencyProperty;

    private (WindowStyle Style, ResizeMode ResizeMode, double MinWidth, double MinHeight, WindowPlacement Placement) _previewWindow;

    public bool IsPreviewFullscreen => (bool)GetValue(IsPreviewFullscreenProperty);

    private void PreviewFullscreenButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsPreviewFullscreen)
        {
            ExitPreviewFullscreen();
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        var placement = new WindowPlacement { Size = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(handle, ref placement))
        {
            ShowOperationError(AppLocalization.Get("无法打开全屏预览"), new Win32Exception(Marshal.GetLastWin32Error()));
            return;
        }

        var monitor = Screen.FromHandle(handle).Bounds;
        _previewWindow = (WindowStyle, ResizeMode, MinWidth, MinHeight, placement);
        SetValue(IsPreviewFullscreenPropertyKey, true);
        WindowState = WindowState.Normal;
        MinWidth = 0;
        MinHeight = 0;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;

        const uint keepZOrder = 0x0004;
        const uint applyFrameChanges = 0x0020;
        if (!SetWindowPos(handle, 0, monitor.Left, monitor.Top, monitor.Width, monitor.Height, keepZOrder | applyFrameChanges))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            ExitPreviewFullscreen();
            ShowOperationError(AppLocalization.Get("无法打开全屏预览"), error);
            return;
        }

        PreviewFullscreenButton.Focus();
    }

    private void ExitPreviewFullscreen()
    {
        if (!IsPreviewFullscreen)
        {
            return;
        }

        var (windowStyle, resizeMode, minWidth, minHeight, placement) = _previewWindow;
        WindowStyle = windowStyle;
        ResizeMode = resizeMode;
        MinWidth = minWidth;
        MinHeight = minHeight;
        SetValue(IsPreviewFullscreenPropertyKey, false);

        if (!SetWindowPlacement(new WindowInteropHelper(this).Handle, in placement))
        {
            ShowOperationError(AppLocalization.Get("无法恢复预览窗口位置"), new Win32Exception(Marshal.GetLastWin32Error()));
        }

        PreviewFullscreenButton.Focus();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Size;
        public int Flags;
        public int ShowCommand;
        public Point MinPosition;
        public Point MaxPosition;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint window, in WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
