using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SkinManager.Core;
using SkiaSharp;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private readonly WallpaperCatalogStore _wallpaperCatalog;
    private readonly SemaphoreSlim _wallpaperPreviewLock = new(1);
    private IReadOnlyList<WallpaperProject> _wallpapers = [];
    private SkinFolderStore? _wallpaperFolders;
    private Task? _wallpaperLibraryTask;
    private CancellationTokenSource? _wallpaperScan;
    private bool _updatingWallpaperFolders;

    private Guid? WallpaperFolderId => (WallpaperFolderBox.SelectedItem as LibraryFolderChoice)?.Id;

    private async void WallpaperLibraryTab_Changed(object sender, RoutedEventArgs e)
    {
        var showWallpapers = WallpaperLibraryTab.IsChecked == true;
        LibraryPanel.Visibility = MainContentGrid.Visibility = showWallpapers ? Visibility.Collapsed : Visibility.Visible;
        WallpaperLibraryPanel.Visibility = WallpaperContentGrid.Visibility = showWallpapers ? Visibility.Visible : Visibility.Collapsed;
        QueuePreviewActivityUpdate();
        if (showWallpapers)
            await (_wallpaperLibraryTask ??= LoadWallpaperLibraryAsync());
    }

    private async Task LoadWallpaperLibraryAsync()
    {
        WallpaperLibraryPanel.IsEnabled = false;
        try
        {
            var path = Path.Combine(_store.DataDirectory, ".wallpaper-folders.json");
            _wallpaperFolders = await Task.Run(() => new SkinFolderStore(path));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            WallpaperFolderWarning.Visibility = Visibility.Visible;
        }

        UpdateWallpaperFolders();
        LocalizedUiText.SetText(WallpaperStatusText, "正在读取壁纸列表…");
        try
        {
            _wallpapers = await Task.Run(_wallpaperCatalog.Load);
            LocalizedUiText.SetRawText(WallpaperStatusText, string.Empty);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            LocalizedUiText.SetText(WallpaperStatusText, "无法读取壁纸列表，请重新扫描。");
        }
        RefreshWallpaperList();
        WallpaperLibraryPanel.IsEnabled = true;
    }

    private async void ScanSteamWallpapers_Click(object sender, RoutedEventArgs e) =>
        await ScanWallpapersAsync(null);

    private async void ChooseWallpaperFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = AppLocalization.Get("选择包含 project.json 的项目文件夹或上级目录"),
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
            await ScanWallpapersAsync(dialog.FolderNames);
    }

    internal async Task ScanWallpapersAsync(IReadOnlyList<string>? roots)
    {
        if (!WallpaperScanButton.IsEnabled) return;

        using var scan = new CancellationTokenSource();
        _wallpaperScan = scan;
        UpdateRuntimeControls();
        WallpaperLibraryTab.IsChecked = true;
        try
        {
            await _wallpaperLibraryTask!;
            LocalizedUiText.SetText(WallpaperStatusText, "正在扫描 Wallpaper Engine 项目…");
            var result = await Task.Run(() =>
            {
                var directories = roots ?? WallpaperScanner.FindSteamRoots();
                if (directories.Count == 0) return null;

                var found = WallpaperScanner.Scan(directories, scan.Token);
                // A partial scan must not evict projects in unreadable or unrelated directories.
                var prefixes = directories.Select(Path.GetFullPath)
                    .Select(path => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar).ToArray();
                var retained = _wallpapers.Where(project => found.SkippedCount != 0 ||
                    !prefixes.Any(prefix => project.ProjectPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
                var merged = found.Projects.Concat(retained)
                    .DistinctBy(project => project.Id, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(project => project.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
                scan.Token.ThrowIfCancellationRequested();
                _wallpaperCatalog.Save(merged);
                return new { Projects = merged, Count = found.Projects.Count, found.SkippedCount };
            }, scan.Token);

            if (_windowClosed) return;
            if (result is null)
            {
                LocalizedUiText.SetText(WallpaperStatusText, "没有找到 Wallpaper Engine 目录，请手动选择壁纸文件夹。");
                return;
            }

            _wallpapers = result.Projects;
            RefreshWallpaperList();
            LocalizedUiText.SetText(WallpaperStatusText, result.SkippedCount == 0
                ? "本次扫描识别 {0} 个项目，跳过 {1} 个。"
                : "本次扫描识别 {0} 个项目，跳过 {1} 个。已保留未能确认的旧记录。", result.Count, result.SkippedCount);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            LocalizedUiText.SetText(WallpaperStatusText, "无法扫描或保存壁纸列表。{0}", exception.Message);
        }
        finally
        {
            _wallpaperScan = null;
            if (!_windowClosed) UpdateRuntimeControls();
        }
    }

    private void WallpaperSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        WallpaperSearchHint.Visibility = WallpaperSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshWallpaperList();
    }

    private void WallpaperFolderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingWallpaperFolders)
            RefreshWallpaperList();
    }

    private void WallpaperShowAll_Click(object sender, RoutedEventArgs e)
    {
        WallpaperFolderBox.SelectedIndex = 0;
        WallpaperSearchBox.Clear();
    }

    private void RefreshWallpaperList()
    {
        var selected = WallpaperList.SelectedItem as WallpaperProject;
        var query = WallpaperSearchBox.Text.Trim();
        var folderId = WallpaperFolderId;
        var canEdit = folderId.HasValue && folderId != Guid.Empty;
        RenameWallpaperFolderButton.IsEnabled = DeleteWallpaperFolderButton.IsEnabled = canEdit;
        LocalizedUiText.SetToolTip(RenameWallpaperFolderButton, canEdit ? "重命名当前分类" : "请先在上方选择自建分类");
        LocalizedUiText.SetToolTip(DeleteWallpaperFolderButton, canEdit ? "删除当前分类" : "请先在上方选择自建分类");
        var filtered = _wallpapers.Where(project =>
            (folderId is null || (_wallpaperFolders?.FolderFor(project.Id) ?? Guid.Empty) == folderId) &&
            (query.Length == 0 || project.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                project.WorkshopId?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)).ToArray();

        WallpaperList.ItemsSource = filtered;
        WallpaperList.SelectedItem = filtered.FirstOrDefault(project => project.Id == selected?.Id) ?? filtered.FirstOrDefault();
        LocalizedUiText.SetText(WallpaperCountText, "显示 {0} / {1} 张壁纸", filtered.Length, _wallpapers.Count);
        WallpaperShowAllButton.Visibility = filtered.Length < _wallpapers.Count ? Visibility.Visible : Visibility.Collapsed;
        WallpaperListEmptyText.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (filtered.Length != 0) return;

        var empty = _wallpapers.Count == 0;
        LocalizedUiText.SetText(WallpaperListEmptyText, empty ? "暂无壁纸" : "没有匹配的壁纸");
        LocalizedUiText.SetText(WallpaperEmptyTitle, empty ? "扫描本地壁纸" : "没有匹配的壁纸");
        LocalizedUiText.SetText(WallpaperEmptyMessage, empty
            ? "自动查找 Steam 库，或选择包含 project.json 的项目文件夹或上级目录。扫描不会修改原文件。"
            : "请清空搜索或切换到“全部壁纸”。选中壁纸后，可在右侧为它指定分类。");
    }

    private async void WallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        WallpaperPreviewImage.Source = null;
        var project = WallpaperList.SelectedItem as WallpaperProject;
        WallpaperDetails.Visibility = project is null ? Visibility.Collapsed : Visibility.Visible;
        WallpaperEmptyState.Visibility = project is null ? Visibility.Visible : Visibility.Collapsed;
        if (project is null) return;

        WallpaperPathText.Text = Path.GetFileName(Path.GetDirectoryName(project.ProjectPath));
        WallpaperPathText.ToolTip = project.ProjectPath;
        WallpaperEntryText.Text = Path.GetFileName(project.EntryFile) ?? "—";
        WallpaperEntryText.ToolTip = project.EntryFile;
        WallpaperCategoryBox.SelectedValue = _wallpaperFolders?.FolderFor(project.Id) ?? Guid.Empty;

        WallpaperPreviewPlaceholder.Visibility = Visibility.Visible;
        if (project.PreviewPath is null)
        {
            LocalizedUiText.SetText(WallpaperPreviewPlaceholder, "项目未提供静态封面");
            return;
        }

        LocalizedUiText.SetText(WallpaperPreviewPlaceholder, "正在加载封面…");
        await _wallpaperPreviewLock.WaitAsync();
        try
        {
            if (_windowClosed || !ReferenceEquals(project, WallpaperList.SelectedItem)) return;
            var cover = await Task.Run(() => ReadWallpaperCover(project));
            if (_windowClosed || !ReferenceEquals(project, WallpaperList.SelectedItem)) return;
            WallpaperPreviewImage.Source = cover;
            if (cover is null)
                LocalizedUiText.SetText(WallpaperPreviewPlaceholder, "无法显示静态封面");
            else
                WallpaperPreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(project, WallpaperList.SelectedItem))
                LocalizedUiText.SetText(WallpaperPreviewPlaceholder, "无法显示静态封面");
        }
        finally
        {
            _wallpaperPreviewLock.Release();
        }
    }

    private static BitmapSource? ReadWallpaperCover(WallpaperProject project)
    {
        if (WallpaperScanner.GetSafePreviewPath(project) is not { } path) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length is 0 or > 16 * 1024 * 1024) return null;
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Gif or SKEncodedImageFormat.Webp)
            || (long)codec.Info.Width * codec.Info.Height > 16_000_000) return null;

        var size = codec.GetScaledDimensions(Math.Min(1f, 1600f / Math.Max(codec.Info.Width, codec.Info.Height)));
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(info, out var pixels) != SKCodecResult.Success) return null;
        var image = BitmapSource.Create(size.Width, size.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, info.RowBytes);
        image.Freeze();
        return image;
    }

    private void UpdateWallpaperFolders()
    {
        var selected = WallpaperFolderId;
        List<LibraryFolderChoice> choices =
        [
            new(null, AppLocalization.Get("全部壁纸")),
            new(Guid.Empty, AppLocalization.Get("未分类"))
        ];
        CreateWallpaperFolderButton.IsEnabled = WallpaperCategoryBox.IsEnabled = _wallpaperFolders is not null;
        if (_wallpaperFolders is { } folders)
        {
            choices.AddRange(folders.Folders.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(folder => new LibraryFolderChoice(folder.Id, folder.Name)));
        }

        _updatingWallpaperFolders = true;
        try
        {
            WallpaperFolderBox.ItemsSource = choices;
            WallpaperFolderBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selected) ?? choices[0];
            WallpaperCategoryBox.ItemsSource = choices.Skip(1).ToArray();
            if (WallpaperList.SelectedItem is WallpaperProject project)
                WallpaperCategoryBox.SelectedValue = _wallpaperFolders?.FolderFor(project.Id) ?? Guid.Empty;
        }
        finally
        {
            _updatingWallpaperFolders = false;
        }
    }

    private void WallpaperCategoryBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingWallpaperFolders || _wallpaperFolders is not { } folders ||
            WallpaperList.SelectedItem is not WallpaperProject project ||
            WallpaperCategoryBox.SelectedValue is not Guid target || (folders.FolderFor(project.Id) ?? Guid.Empty) == target)
            return;

        try
        {
            folders.MoveSkin(project.Id, target == Guid.Empty ? null : target);
            if (WallpaperFolderId.HasValue) RefreshWallpaperList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WallpaperCategoryBox.SelectedValue = folders.FolderFor(project.Id) ?? Guid.Empty;
            ShowOperationError(AppLocalization.Get("无法保存壁纸分类"), exception);
        }
    }

    private void CreateWallpaperFolder_Click(object sender, RoutedEventArgs e) =>
        EditFolderName(null, CreateWallpaperFolder);

    private void RenameWallpaperFolder_Click(object sender, RoutedEventArgs e) =>
        EditFolderName(_wallpaperFolders!.Folders.Single(folder => folder.Id == WallpaperFolderId), RenameWallpaperFolder);

    private void DeleteWallpaperFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _wallpaperFolders!.Folders.Single(folder => folder.Id == WallpaperFolderId);
        if (MessageBox.Show(this, AppLocalization.Format("删除分类“{0}”？其中的壁纸将移到“未分类”，原文件不会被删除。", folder.Name),
                AppLocalization.Get("删除文件夹？"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            DeleteWallpaperFolder();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowOperationError(AppLocalization.Get("无法删除文件夹"), exception);
        }
    }

    internal void CreateWallpaperFolder(string name)
    {
        _wallpaperFolders!.Create(ValidateWallpaperFolderName(name));
        UpdateWallpaperFolders();
    }

    internal void RenameWallpaperFolder(string name)
    {
        _wallpaperFolders!.Rename(WallpaperFolderId!.Value, ValidateWallpaperFolderName(name));
        UpdateWallpaperFolders();
    }

    private static string ValidateWallpaperFolderName(string name)
    {
        if (name.Trim() == "全部壁纸" || name.Trim().Equals("All wallpapers", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(AppLocalization.Get("已有同名的文件夹。"));
        return name;
    }

    internal void DeleteWallpaperFolder()
    {
        _wallpaperFolders!.Delete(WallpaperFolderId!.Value);
        UpdateWallpaperFolders();
        RefreshWallpaperList();
    }
}
