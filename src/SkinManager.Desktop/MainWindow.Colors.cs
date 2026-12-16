using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private bool _editingColor;

    private async void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isEditing || _editingColor || _runtimeOperationInProgress ||
            sender is not Button { DataContext: ColorSwatch swatch } || _selectedPackage is not { } package ||
            _previewRenderer is not { CurrentResolvedSkin: { } resolved } renderer ||
            !renderer.IsCurrentPackageReady(package, _extensionPreview) || !resolved.Colors.ContainsKey(swatch.RawName)) return;

        var draft = SkinDraft.FromPackage(package);
        var key = swatch.RawName;
        var target = draft.Manifest;
        var scope = AppLocalization.Get("此皮肤的通用配色");
        var scene = resolved.Scene == SkinScene.Home ? "home" : "conversation";
        var mode = resolved.Appearance == SkinAppearance.Dark ? "dark" : "light";
        // A scene patch wins over a variant. Otherwise isolate changes to the current appearance.
        if (target["scenes"]?[scene] is JsonObject stage && stage["tokens"]?[key] is not null)
        {
            target = stage;
            scope = AppLocalization.Format("适用于{0}场景的所有外观", AppLocalization.Get(scene == "home" ? "首页" : "对话"));
        }
        else if (target["variants"]?[mode] is JsonObject variant &&
                 (package.IsDualAppearance || variant["tokens"]?[key] is not null))
        {
            target = variant;
            scope = AppLocalization.Format("适用于{0}外观", TranslateAppearance(resolved.Appearance));
        }

        target["tokens"] ??= new JsonObject();
        var tokens = target["tokens"]!;
        var manifestPath = Path.Combine(_store.SkinsDirectory, package.Id, "skin.json");
        var previewed = false;
        _editingColor = true;
        try
        {
            var readOnly = !File.Exists(manifestPath) || File.GetAttributes(manifestPath).HasFlag(FileAttributes.ReadOnly);
            var origin = PointToScreen(new Point(24, Math.Max(12, (ActualHeight - 460) / 2)));
            var dpi = VisualTreeHelper.GetDpi(this);
            var dialog = new QuickColorWindow(key, TranslateColorName(key), scope, resolved, readOnly, async value =>
            {
                previewed = true;
                tokens[key] = value;
                await renderer.UpdatePackageStylesAsync(draft.BuildPackage(), GetPreviewOptions(package));
            })
            {
                Owner = this, Left = origin.X / dpi.DpiScaleX, Top = origin.Y / dpi.DpiScaleY
            };

            if (dialog.ShowDialog() != true) return;
            SetBusy(true);
            tokens[key] = dialog.ColorValue;
            var edited = draft.BuildPackage();
            await Task.Run(() => _store.Save(edited, replaceExisting: true));
            _selectedPackage = edited;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            ShowOperationError(AppLocalization.Get("无法保存配色"), error);
        }
        finally
        {
            _editingColor = false;
            if ((previewed || _selectedPackage != package) && _selectedPackage is { } current && !_previewClosed)
            {
                try
                {
                    if (await renderer.UpdatePackageStylesAsync(current, GetPreviewOptions(current)))
                        UpdateColorItemsFromResolvedSkin(current);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException)
                {
                    if (!_windowClosed && !_previewClosed) ShowPreviewError(error);
                }
            }
            if (_isBusy) SetBusy(false);
        }
    }
}
