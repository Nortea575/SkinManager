using System.Windows;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private MarketPreviewWindow? _marketPreviewWindow;
    private string? _marketPreviewSlug;

    private Task OpenNativeMarketPreviewAsync(Window owner, string slug, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_marketPreviewWindow is { IsVisible: true } existing && _marketPreviewSlug == slug)
        {
            existing.Activate();
            return Task.CompletedTask;
        }

        _marketPreviewWindow?.Close();
        var window = new MarketPreviewWindow(_basePackage, slug) { Owner = owner };
        _marketPreviewWindow = window;
        _marketPreviewSlug = slug;
        window.Closed += (_, _) =>
        {
            _marketPreviewWindow = null;
            _marketPreviewSlug = null;
        };
        window.Show();
        return Task.CompletedTask;
    }
}
