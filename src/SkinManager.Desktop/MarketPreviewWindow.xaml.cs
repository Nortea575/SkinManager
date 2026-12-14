using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace SkinManager.Desktop;

internal partial class MarketPreviewWindow : Window
{
    private readonly Lazy<BasePackage> _currentBase;
    private readonly string _slug;
    private ThemePreviewRenderer? _renderer;
    private MarketPreviewManifest? _manifest;
    private CancellationTokenSource? _selection;

    internal MarketPreviewWindow(Lazy<BasePackage> currentBase, string slug)
    {
        _currentBase = currentBase;
        _slug = slug;
        InitializeComponent();
        Icon = App.ReadApplicationIcon();
        SetStatus("正在加载市场预览…");
    }

    private async void Window_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= Window_ContentRendered;
        await RenderSelectionAsync();
    }

    private async void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_manifest is not null)
        {
            await RenderSelectionAsync();
        }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await RenderSelectionAsync(refreshBackground: true);

    private void Window_Closed(object? sender, EventArgs e)
    {
        _selection?.Cancel();
        if (_renderer is null)
        {
            PreviewBrowser.Dispose();
        }
        else
        {
            _renderer.Dispose();
        }

        _renderer = null;
    }

    private async Task RenderSelectionAsync(bool refreshBackground = false)
    {
        _selection?.Cancel();
        using var selection = new CancellationTokenSource();
        _selection = selection;
        var cancellationToken = selection.Token;
        var backgroundLoading = false;
        var showingPoster = false;
        SetStatus("正在加载市场预览…");
        try
        {
            if (_manifest is null)
            {
                var manifest = await MarketPreviewClient.Shared.ReadManifestAsync(_slug, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (manifest is null)
                {
                    SetStatus("此皮肤暂未提供公开预览。", retry: true);
                    return;
                }

                var package = await Task.Run(() => manifest.BaseVersion == App.PreviewBaseVersion
                    ? _currentBase.Value
                    : App.ReadEmbeddedBasePackage(manifest.BaseVersion), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _renderer = new ThemePreviewRenderer(PreviewBrowser,
                    Path.Combine(SkinManagerPaths.UserDataDirectory, "PreviewBrowser"), package);
                SkinTitle.Text = manifest.Skin.Name;
                LightAppearance.Visibility = manifest.Appearances.Contains("light") ? Visibility.Visible : Visibility.Collapsed;
                DarkAppearance.Visibility = manifest.Appearances.Contains("dark") ? Visibility.Visible : Visibility.Collapsed;
                AppearanceSelector.SelectedValue = manifest.Skin.Appearance == "system"
                    ? AppThemeService.Mode == AppThemeMode.Night ? "dark" : "light"
                    : manifest.Skin.Appearance;
                AppearanceSelector.IsEnabled = manifest.Appearances.Count > 1;
                _manifest = manifest;
                PreviewControls.IsEnabled = true;
            }

            var appearance = (string)AppearanceSelector.SelectedValue;
            var scene = (string)SceneSelector.SelectedValue;
            var style = _manifest.Runtime.Styles[appearance][scene];
            var renderer = _renderer!;
            if (!await renderer.DisplayMarketAsync(style, new PreviewOptions(scene, appearance), cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                SetStatus("暂时无法显示市场预览。", retry: true);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            PreviewBrowser.Visibility = Visibility.Visible;
            var path = _manifest.GetBackgroundPath(style);
            if (path is null)
            {
                SetStatus(null);
                return;
            }

            backgroundLoading = true;
            SetStatus("正在加载预览背景…");
            if (path.EndsWith(".gif", StringComparison.Ordinal))
            {
                var poster = await MarketPreviewClient.Shared.ReadImageAsync(
                    _slug, path, poster: true, cancellationToken, refreshBackground);
                cancellationToken.ThrowIfCancellationRequested();
                if (poster is not null)
                {
                    showingPoster = await renderer.SetMarketImageAsync(poster, cancellationToken);
                }

                if (showingPoster)
                {
                    if (!SystemParameters.ClientAreaAnimation)
                    {
                        SetStatus(null);
                        return;
                    }

                    SetStatus("正在加载背景动画…");
                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
                }
            }

            var image = await MarketPreviewClient.Shared.ReadImageAsync(
                _slug, path, poster: false, cancellationToken, refreshBackground);
            cancellationToken.ThrowIfCancellationRequested();
            if (image is null || !await renderer.SetMarketImageAsync(image, cancellationToken))
            {
                throw new InvalidDataException("Market preview background is unavailable.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            SetStatus(null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A new selection or closing the window superseded this request.
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
            InvalidDataException or OperationCanceledException or TimeoutException or InvalidOperationException or
            COMException or WebView2RuntimeNotFoundException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            System.Diagnostics.Trace.TraceWarning($"Market preview for {_slug}: {ex.Message}");
            if (ex is WebView2RuntimeNotFoundException)
            {
                SetStatus("缺少 WebView2 运行时，安装后可打开市场预览。");
            }
            else if (_manifest is null && ex is (InvalidDataException or JsonException))
            {
                SetStatus("此皮肤的预览格式与当前版本不兼容。");
            }
            else
            {
                SetStatus(showingPoster ? "背景动画暂时不可用，当前显示静态图。" :
                    backgroundLoading ? "预览背景暂时不可用。" : "暂时无法显示市场预览。", retry: true);
            }
        }
        finally
        {
            if (ReferenceEquals(_selection, selection))
            {
                _selection = null;
            }
        }
    }

    private void SetStatus(string? source, bool retry = false)
    {
        PreviewStatus.Text = source is null ? "" : AppLocalization.Get(source);
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }
}
