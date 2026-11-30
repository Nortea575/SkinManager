using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace SkinManager.Desktop;

internal sealed class ManagerTrayIcon : IDisposable
{
    private readonly Icon _icon;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Forms.NotifyIcon _notification;

    internal ManagerTrayIcon(Dispatcher dispatcher, Action<Rectangle> showPopup, Action exit)
    {
        var resource = Application.GetResourceStream(new Uri(
            "pack://application:,,,/SkinManager;component/SkinManager.ico", UriKind.Absolute))
            ?? throw new InvalidOperationException(AppLocalization.Get("应用程序图标资源不可用。"));
        using (resource.Stream)
        using (var source = new Icon(resource.Stream, Forms.SystemInformation.SmallIconSize))
        {
            _icon = (Icon)source.Clone();
        }

        _menu.Items.Add(AppLocalization.Get("退出管理器"), null, (_, _) => dispatcher.BeginInvoke(exit));
        _notification = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = AppLocalization.Get("ChatGPT 皮肤管理器"),
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notification.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                var workArea = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
                _ = dispatcher.BeginInvoke(() => showPopup(workArea));
            }
        };
    }

    public void Dispose()
    {
        _notification.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
