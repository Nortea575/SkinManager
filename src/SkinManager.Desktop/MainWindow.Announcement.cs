using System.Windows;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private AnnouncementWindow? _announcementWindow;

    private void AnnouncementButton_Click(object sender, RoutedEventArgs e) => OpenAnnouncementWindow();

    internal AnnouncementWindow OpenAnnouncementWindow(AnnouncementClient? client = null)
    {
        if (_announcementWindow is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new AnnouncementWindow(client ?? AnnouncementClient.Default) { Owner = this };
        _announcementWindow = window;
        window.Closed += (_, _) => _announcementWindow = null;
        window.Show();
        return window;
    }
}
