using System.Windows;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private void MainWindow_MenuLayoutChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyMenuLayout();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(new Action(ApplyMenuLayout));
        }
    }

    private void ApplyMenuLayout()
    {
        var multi = AppThemeService.MenuLayout == AppMenuLayout.MultiMenu;
        var multiVisibility = multi ? Visibility.Visible : Visibility.Collapsed;
        var compactVisibility = multi ? Visibility.Collapsed : Visibility.Visible;

        MultiMenuCommunityActions.Visibility = multiVisibility;
        MultiMenuAppActions.Visibility = multiVisibility;
        MultiMenuLibraryActions.Visibility = multiVisibility;
        DetailsOriginalButton.Visibility = multiVisibility;
        AppMenuButton.Visibility = compactVisibility;
        ImportButton.Visibility = compactVisibility;
    }
}
