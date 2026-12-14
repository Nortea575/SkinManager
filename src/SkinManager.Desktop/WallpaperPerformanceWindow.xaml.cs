using System.Windows;

namespace SkinManager.Desktop;

internal partial class WallpaperPerformanceWindow : Window
{
    internal WallpaperPerformanceWindow()
    {
        InitializeComponent();
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateWindow: true, animateClose: true, animateButtonPress: true);
    }

    private void Proceed_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
