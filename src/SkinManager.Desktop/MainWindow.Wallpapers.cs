using System.IO;
using System.Windows;
using System.Windows.Controls;
using SkinManager.Core;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private SkinSourceStore? _sources;
    private string? _sourceWarning;
    private SkinSourceKind? _activeSource;
    private Guid? _editorDestination;
    private string? _editorLegacyFolder;

    private void ReadLibrarySources()
    {
        try
        {
            _sources = new SkinSourceStore(_store.DataDirectory);
            _sourceWarning = null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _sources = null;
            _sourceWarning = "无法读取皮肤来源。原索引已保留，请修复后刷新皮肤库。";
        }
        WallpaperEntryButton.IsEnabled = ImportWallpaperMenuItem.IsEnabled = CompactImportWallpaperMenuItem.IsEnabled =
            _sources is not null && !_isBusy && !_isEditing && !_runtimeOperationInProgress;
        LibrarySourceBox.IsEnabled = _sources is not null && !_isBusy && !_isEditing;
        if (_sources is null)
            _activeSource = null;
        UpdateSourceChoices();
    }

    private static string SourceLabel(SkinSourceKind kind) => kind switch
    {
        SkinSourceKind.Created => AppLocalization.Get("本地创建"),
        SkinSourceKind.Imported => AppLocalization.Get("本地导入"),
        SkinSourceKind.Market => AppLocalization.Get("皮肤市场"),
        SkinSourceKind.WallpaperEngine => "Wallpaper Engine",
        _ => AppLocalization.Get("本地皮肤")
    };

    internal sealed record LibrarySourceChoice(SkinSourceKind? Kind, string Label)
    {
        public override string ToString() => Label;
    }

    internal static LibrarySourceChoice[] LibrarySources() =>
        [
            new(null, AppLocalization.Get("全部来源")),
            .. Enum.GetValues<SkinSourceKind>().Select(kind => new LibrarySourceChoice(kind, SourceLabel(kind)))
        ];

    private void UpdateSourceChoices()
    {
        var choices = LibrarySources();
        LibrarySourceBox.ItemsSource = choices;
        LibrarySourceBox.SelectedItem = choices.Single(item => item.Kind == _activeSource);
    }

    private void LibrarySourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LibrarySourceBox.SelectedItem is LibrarySourceChoice choice && choice.Kind != _activeSource)
        {
            _activeSource = choice.Kind;
            RefreshLibraryFilter();
        }
    }

    private void ShowSkinDetails(SkinPackage package)
    {
        var source = _sources?.Find(package.Id);
        var details = new List<string> { SourceLabel(source?.Kind ?? SkinSourceKind.Local) };
        if (source?.Project?.WorkshopId is { } workshopId)
            details.Add(AppLocalization.Format("工坊 ID {0}", workshopId));
        if (package.Definition.Author is { } author)
            details.Add(author);
        var wallpaper = source?.Kind == SkinSourceKind.WallpaperEngine;
        details.Add(wallpaper ? $"v{package.Version}" :
            AppLocalization.Format("ID  {0} · 皮肤版本 {1}", package.Id, package.Version));
        SelectedId.Text = string.Join(" · ", details);
        SelectedId.ToolTip = wallpaper ? $"{SelectedId.Text}\nID  {package.Id}" : SelectedId.Text;
    }

    private WallpaperImportWindow CreateWallpaperWindow(WallpaperProject? initialProject = null) =>
        new(_store.DataDirectory, _sources!, _skinFolders?.Folders ?? [], CurrentCustomFolderId,
            SaveWallpaperAsync, initialProject, previewProfileDirectory: _previewProfileDirectory,
            originalSource: initialProject is null ? null : SkinEditor.WallpaperSource,
            previousPackage: initialProject is null ? null : SkinEditor.Draft.BuildPackage(),
            preferences: _startupPreferencesService)
        { Owner = this };

    private void ImportWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isEditing || _runtimeOperationInProgress || _sources is null) return;
        var dialog = CreateWallpaperWindow();
        if (dialog.ShowDialog() == true && dialog.EditResult is { } result)
            EditWallpaper(result);
    }

    internal void EditWallpaper(WallpaperImportResult result)
    {
        _editorDestination = result.FolderId;
        _editorLegacyFolder = result.LegacyFolderName;
        EnterEditor(result.Draft, isNew: true, result.Source);
    }

    private void SkinEditor_ReconvertRequested(object? sender, EventArgs e)
    {
        if (SkinEditor.WallpaperSource?.Project is not { } project) return;
        try
        {
            var current = WallpaperScanner.LoadVisibleProject(project.ProjectPath, default);
            var dialog = CreateWallpaperWindow(current ?? project);
            if (dialog.ShowDialog() == true && dialog.EditResult is { } result)
                SkinEditor.ApplyWallpaper(result);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            SkinEditor.SetValidationError(AppLocalization.Format("重新转换失败。{0}", error.Message));
        }
    }

    internal async Task<bool> SaveWallpaperAsync(WallpaperImportResult result)
    {
        var existing = _sources!.FindByProject(result.Source.Project!.Id);
        var prior = existing is not null && _store.ContainsId(existing.SkinId)
            ? await Task.Run(() => _store.LoadSkin(existing.SkinId)) : null;
        if (prior is not null)
        {
            result.Draft.Manifest["id"] = prior.Id;
            result.Draft.Manifest["version"] = prior.Version;
            if (prior.Name != existing!.Project!.Title)
                result.Draft.Manifest["name"] = prior.Name;
        }
        var package = await Task.Run(result.Draft.BuildPackage);
        ValidateImportedImage(package);
        await SavePackageAsync(package, prior is not null, result.Source, result.FolderId, result.LegacyFolderName, prior);
        RefreshList(package.Id);
        return true;
    }

    private async Task SavePackageAsync(SkinPackage package, bool replace, SkinSource? source,
        Guid? destination, string? legacyFolder = null, SkinPackage? previousImport = null)
    {
        await Task.Run(() => _store.Save(package, replace));
        try
        {
            if (source is not null)
                _sources?.Set(source with { SkinId = package.Id });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (previousImport is not null)
            {
                await Task.Run(() => _store.Save(previousImport, replaceExisting: true));
                throw;
            }
            if (!replace && source?.Kind == SkinSourceKind.WallpaperEngine)
            {
                _store.Delete(package.Id);
                throw;
            }
            _sourceWarning = "皮肤已保存，但无法更新来源记录。";
        }

        if (!replace && destination is null && legacyFolder is not null && _skinFolders is { } folders)
        {
            try
            {
                destination = (folders.Folders.FirstOrDefault(folder =>
                    string.Equals(folder.Name, legacyFolder, StringComparison.OrdinalIgnoreCase)) ??
                    folders.Create(legacyFolder)).Id;
                UpdateLibraryFolderChoices(_activeLibraryFolderId);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _folderWarning = "皮肤已导入，原壁纸分类未能迁移。";
            }
        }

        UpdateSavedPackageFolder(package.Id, !replace, destination == Guid.Empty ? null : destination);
        if (_activeSource is { } filter && (_sources?.Find(package.Id)?.Kind ?? SkinSourceKind.Local) != filter)
            LibrarySourceBox.SelectedIndex = 0;
        if (!MatchesQuery(package.Id, package.Name, package.Definition.Author, _sources?.Find(package.Id)?.Project?.WorkshopId))
            SearchBox.Clear();
    }
}
