using System.IO;
using System.Windows;
using SkinManager.Core;

namespace SkinManager.Desktop;

internal partial class WallpaperImportWindow
{
    private async void EditButton_Click(object sender, RoutedEventArgs e) => await ConvertAsync(true);
    private async void ImportButton_Click(object sender, RoutedEventArgs e) => await ConvertAsync(false);

    private (Guid? FolderId, string? LegacyName) ResolveFolder(ProjectRow row)
    {
        if (Folder.SelectedItem is FolderChoice { Id: { } id })
            return (id == Guid.Empty ? null : id, null);
        if (row.LegacyFolder is not { } name) return (_currentFolder, null);
        var folder = _folders.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        return folder is null ? (null, name) : (folder.Id, null);
    }

    internal async Task ConvertAsync(bool edit)
    {
        if (IsBusy || !(edit ? EditButton.IsEnabled : ImportButton.IsEnabled)) return;
        var queue = _rows.Where(r => r.Marked).ToArray();
        if (queue.Length == 0) queue = [Selected!];
        if (queue.Any(r => !r.Compose && r.Compress && HighLoad(r.SizeIndex, r.FpsIndex)) && !ConfirmHighLoad()) return;
        SkinAppearance? appearance = Appearance.SelectedIndex switch
        {
            1 => SkinAppearance.Light,
            2 => SkinAppearance.Dark,
            _ => null
        };

        using var job = new CancellationTokenSource();
        SetBusy(job);
        Progress.IsIndeterminate = false;
        StopPreview();
        var passed = 0;
        var failed = 0;
        try
        {
            for (var i = 0; i < queue.Length; ++i)
            {
                job.Token.ThrowIfCancellationRequested();
                var index = i;
                var row = queue[i];
                LocalizedUiText.SetText(StatusMessage, "正在转换 {0} / {1} · {2}", i + 1, queue.Length, row.Project.Title);
                var progress = new Progress<double>(value =>
                {
                    if (_operation == job) Progress.Value = Math.Max(Progress.Value, (index + value) / queue.Length);
                });
                row.Failure = null;
                try
                {
                    var (draft, source) = row.Compose
                        ? await WallpaperMediaService.UseRenderAsync(row.Project, row.Render!, appearance, job.Token)
                        : await WallpaperMediaService.ConvertAsync(row.Project, row.Asset!, appearance,
                            ReadClip(row), progress, job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    var (folder, legacy) = ResolveFolder(row);
                    var result = new WallpaperImportResult(draft, source, folder, legacy);
                    if (edit)
                    {
                        EditResult = result;
                        break;
                    }

                    if (!await _save(result))
                        throw new InvalidDataException(AppLocalization.Get("已存在关联皮肤，请在原皮肤中重新转换。"));
                    row.Imported = true;
                    row.Updated = false;
                    row.Marked = false;
                    passed++;
                }
                catch (Exception error) when (IsInputError(error) || error is FormatException or InvalidOperationException)
                {
                    row.Failure = error.Message;
                    failed++;
                }
                row.Refresh();
                Progress.Value = (i + 1d) / queue.Length;
            }
            if (!edit)
                LocalizedUiText.SetText(StatusMessage, "导入成功 {0} 项 · 失败 {1} 项", passed, failed);
            else if (EditResult is null)
                LocalizedUiText.SetText(StatusMessage, "转换失败。{0}", queue[0].Failure);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            LocalizedUiText.SetText(StatusMessage, "已取消转换，已导入 {0} 项。", passed);
        }
        finally { SetBusy(null); }

        if (EditResult is not null)
            DialogResult = true;
        else
            RefreshFilter();
    }
}
