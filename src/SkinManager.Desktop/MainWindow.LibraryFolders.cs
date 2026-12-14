using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SkinManager.Core;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private SkinFolderStore? _skinFolders;
    private Guid? _activeLibraryFolderId;
    private string? _folderWarning;
    private bool _rebuildingSkinCards;

    private Guid? CurrentCustomFolderId =>
        _activeLibraryFolderId == Guid.Empty ? null : _activeLibraryFolderId;

    private void InitializeLibraryUi()
    {
        ReadLibraryFolders();
        ReadLibrarySources();
        SkinList.SizeChanged += (_, _) => QueueLibraryThumbnailLoading();
        SkinList.IsVisibleChanged += (_, _) =>
        {
            if (SkinList.IsVisible)
            {
                QueueLibraryThumbnailLoading();
            }
            else
            {
                StopLibraryThumbnailLoading();
            }
        };
    }

    private void ReadLibraryFolders()
    {
        try
        {
            _skinFolders = new SkinFolderStore(Path.Combine(_store.DataDirectory, ".skin-folders.json"));
            _folderWarning = null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _skinFolders = null;
            _folderWarning = "无法读取皮肤文件夹。";
        }

        UpdateLibraryFolderChoices(_activeLibraryFolderId);
    }

    private void UpdateLibraryFolderChoices(Guid? selectedId)
    {
        var choices = LibraryFolders(_skinFolders);
        LibraryFolderBox.ItemsSource = choices;
        LibraryFolderBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selectedId) ?? choices[0];
    }

    internal static LibraryFolderChoice[] LibraryFolders(SkinFolderStore? folders) =>
        [
            new(null, AppLocalization.Get("全部皮肤")),
            new(Guid.Empty, AppLocalization.Get("未分类")),
            .. (folders?.Folders ?? []).OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(folder => new LibraryFolderChoice(folder.Id, folder.Name))
        ];

    private void LibraryFolderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LibraryFolderBox.SelectedItem is not LibraryFolderChoice choice || choice.Id == _activeLibraryFolderId)
        {
            return;
        }

        _activeLibraryFolderId = choice.Id;
        UpdateSortStatus();
        RefreshLibraryFilter();
    }

    private bool MatchesLibraryFolder(string skinId) => _activeLibraryFolderId is null ||
        (_skinFolders?.FolderFor(skinId) ?? Guid.Empty) == _activeLibraryFolderId;

    private void RefreshLibraryFilter()
    {
        var preferred = SkinList.SelectedItem as SkinCard;
        var wasSuppressing = _suppressLastSelectedSkinPersistence;
        _suppressLastSelectedSkinPersistence = true;
        try
        {
            _skinsView.Refresh();
            SkinList.SelectedItem = preferred is not null && _skinsView.Contains(preferred)
                ? preferred
                : _skinsView.Cast<SkinCard>().FirstOrDefault();
        }
        finally
        {
            _suppressLastSelectedSkinPersistence = wasSuppressing;
        }

        if (SkinList.SelectedItem is null)
        {
            ShowLibraryEmptyDetails();
        }

        UpdateListEmptyState();
        QueueLibraryThumbnailLoading();
    }

    private void OpenActionMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.Placement = PlacementMode.Bottom;
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void LibraryAddMenu_Opened(object sender, RoutedEventArgs e)
    {
        MoreActionsContextMenu_Opened(sender, e);
        CreateLibraryFolderMenuItem.IsEnabled = CreateMultiMenuLibraryFolder.IsEnabled = _skinFolders is not null;
        var customFolderVisible = CurrentCustomFolderId is not null ? Visibility.Visible : Visibility.Collapsed;
        RenameLibraryFolderMenuItem.Visibility = RenameMultiMenuLibraryFolder.Visibility = customFolderVisible;
        DeleteLibraryFolderMenuItem.Visibility = DeleteMultiMenuLibraryFolder.Visibility = customFolderVisible;
    }

    private void CreateLibraryFolder_Click(object sender, RoutedEventArgs e) =>
        EditLibraryFolderName(null);

    private void RenameLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_skinFolders is { } folders && CurrentCustomFolderId is Guid id)
        {
            EditLibraryFolderName(folders.Folders.Single(folder => folder.Id == id));
        }
    }

    private void EditLibraryFolderName(SkinLibraryFolder? folder)
    {
        if (_skinFolders is not { } folders || _isBusy || _isEditing)
        {
            return;
        }

        EditFolderName(this, folder, name =>
        {
            if (folder is null)
            {
                UpdateLibraryFolderChoices(folders.Create(name).Id);
            }
            else
            {
                folders.Rename(folder.Id, name);
                UpdateLibraryFolderChoices(folder.Id);
            }
        });
    }

    internal static void EditFolderName(Window owner, SkinLibraryFolder? folder, Action<string> saveName)
    {
        var title = AppLocalization.Get(folder is null ? "新建分类文件夹" : "重命名文件夹");
        var input = new TextBox { Text = folder?.Name ?? string.Empty, MaxLength = 80, Margin = new Thickness(0, 6, 0, 0) };
        var label = AppLocalization.Get("文件夹名称");
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        var message = new TextBlock { Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        message.SetResourceReference(TextBlock.ForegroundProperty, "DangerText");
        var save = new Button { Content = AppLocalization.Get(folder is null ? "新建" : "保存"), IsDefault = true, MinWidth = 72 };
        save.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = AppLocalization.Get("取消"), IsCancel = true, MinWidth = 72, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0), Children = { save, cancel }
        };
        var dialog = new Window
        {
            Owner = owner, Title = title, Width = 390, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, FontFamily = owner.FontFamily, Icon = owner.Icon,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Children = { new TextBlock { Text = label }, input, message, buttons }
            }
        };
        dialog.SetResourceReference(BackgroundProperty, "WindowSurface");
        dialog.SetResourceReference(ForegroundProperty, "PrimaryText");
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        save.Click += (_, _) =>
        {
            try
            {
                saveName(input.Text);
                dialog.DialogResult = true;
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
            {
                message.Text = exception is ArgumentException
                    ? exception.Message
                    : AppLocalization.Get("无法保存分类文件夹。");
                message.Visibility = Visibility.Visible;
                input.Focus();
            }
        };
        dialog.ShowDialog();
    }

    private void DeleteLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_skinFolders is not { } folders || CurrentCustomFolderId is not Guid id || _isBusy || _isEditing)
        {
            return;
        }

        var folder = folders.Folders.Single(candidate => candidate.Id == id);
        if (MessageBox.Show(this, AppLocalization.Format("删除文件夹“{0}”？其中的皮肤会移到“未分类”。", folder.Name),
                AppLocalization.Get("删除文件夹？"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            folders.Delete(id);
            UpdateLibraryFolderChoices(Guid.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowOperationError(AppLocalization.Get("无法删除文件夹"), exception);
        }
    }

    private void PopulateSkinActionMenu()
    {
        OriginalWhenPreviewClosedMenuItem.Header = OriginalButton.Content;
        OriginalWhenPreviewClosedMenuItem.Visibility =
            AppThemeService.MenuLayout == AppMenuLayout.Compact && _previewClosed && _selectedBackground is not null
                ? Visibility.Visible : Visibility.Collapsed;
        OriginalWhenPreviewClosedMenuItem.IsEnabled = OriginalButton.IsEnabled;
        MoveSkinMenuItem.Items.Clear();
        MoveSkinMenuItem.IsEnabled = _skinFolders is not null && _selectedPackage is not null;
        if (_skinFolders is not { } folders || _selectedPackage is not { } package)
        {
            return;
        }

        var currentFolder = folders.FolderFor(package.Id);
        foreach (var destination in folders.Folders.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                     .Select(folder => new LibraryFolderChoice(folder.Id, folder.Name))
                     .Prepend(new LibraryFolderChoice(null, AppLocalization.Get("未分类"))))
        {
            var atDestination = currentFolder == destination.Id;
            var item = new MenuItem
            {
                Header = new TextBlock { Text = destination.Label, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = destination.Label,
                Icon = atDestination ? new TextBlock { Text = "✓" } : null,
                IsEnabled = !atDestination
            };
            System.Windows.Automation.AutomationProperties.SetName(item, destination.Label);
            item.Click += (_, _) => MoveSkinToFolder(package.Id, destination.Id);
            MoveSkinMenuItem.Items.Add(item);
        }
    }

    private void MoveSkinToFolder(string skinId, Guid? folderId)
    {
        try
        {
            _skinFolders!.MoveSkin(skinId, folderId);
            RefreshLibraryFilter();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowOperationError(AppLocalization.Get("无法移动皮肤"), exception);
        }
    }

    private async void RefreshSkinLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isEditing)
        {
            return;
        }

        SetBusy(true);
        try
        {
            _store.InvalidateCatalog();
            await Task.Run(_store.GetCatalog);
            ReadLibraryFolders();
            ReadLibrarySources();
            RefreshList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowOperationError(AppLocalization.Get("无法刷新皮肤库"), exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void UpdateSavedPackageFolder(string id, bool isNewToLibrary, Guid? destinationId)
    {
        if (isNewToLibrary && destinationId.HasValue)
        {
            UpdatePackageFolder(id, destinationId);
        }

        if (!MatchesLibraryFolder(id))
        {
            UpdateLibraryFolderChoices(_skinFolders?.FolderFor(id) ?? Guid.Empty);
        }
    }

    private void UpdatePackageFolder(string id, Guid? folderId)
    {
        try
        {
            _skinFolders?.MoveSkin(id, folderId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _folderWarning = "无法保存皮肤文件夹。";
            UpdateLibraryWarning();
        }
    }

    private void ShowLibraryEmptyDetails()
    {
        if (_skins.Count == 0)
        {
            ShowNoSelection(AppLocalization.Get("皮肤库还是空的"),
                AppLocalization.Get("打开皮肤市场下载皮肤，或通过“添加”新建和导入。"));
        }
        else if (_activeSource is not null)
        {
            ShowNoSelection(AppLocalization.Get("没有匹配的皮肤"),
                AppLocalization.Get("请更换来源、分类，或清空搜索内容。"));
        }
        else if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            ShowNoSelection(AppLocalization.Get("没有匹配的皮肤"),
                AppLocalization.Get("试试其他名称或 ID，或者清空搜索内容。"));
        }
        else
        {
            ShowNoSelection(AppLocalization.Get("这个文件夹没有皮肤"),
                AppLocalization.Get("可新建或导入皮肤，也可从“全部皮肤”移动现有皮肤。"));
        }
    }

    internal sealed record LibraryFolderChoice(Guid? Id, string Label)
    {
        public override string ToString() => Label;
    }
}
