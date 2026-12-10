using System.Windows;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private MarketPreviewWindow? _marketPreviewWindow;
    private string? _marketPreviewSlug;

    private async Task OpenNativeMarketPreviewAsync(Window owner, string slug, CancellationToken cancellationToken)
    {
        var package = _basePackage.IsValueCreated
            ? _basePackage.Value
            : await Task.Run(() => _basePackage.Value, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (_marketPreviewWindow is { IsVisible: true } existing && _marketPreviewSlug == slug)
        {
            existing.Activate();
            return;
        }

        _marketPreviewWindow?.Close();
        var window = new MarketPreviewWindow(package, slug) { Owner = owner };
        _marketPreviewWindow = window;
        _marketPreviewSlug = slug;
        window.Closed += (_, _) =>
        {
            _marketPreviewWindow = null;
            _marketPreviewSlug = null;
        };
        window.Show();
    }
}
