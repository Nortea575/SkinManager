using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using SkinManager.Core;

namespace SkinManager.Desktop;

internal sealed record WallpaperImportResult(SkinDraft Draft, SkinSource Source, Guid? FolderId, string? LegacyFolderName);

internal partial class WallpaperImportWindow : Window
{
    private readonly WallpaperCatalogStore _catalog;
    private readonly SkinSourceStore _sources;
    private readonly string _legacyPath;
    private readonly Guid? _currentFolder;
    private readonly Func<WallpaperImportResult, Task<bool>> _save;
    private readonly WallpaperProject? _initial;
    private readonly SkinSource? _originalSource;
    private readonly SkinPackage? _previousPackage;
    private readonly IReadOnlyList<SkinLibraryFolder> _folders;
    private IReadOnlyList<ProjectRow> _rows = [];
    private IReadOnlyList<string>? _lastRoots;
    private bool _scanned;
    private WallpaperScanScope _scope;
    private WallpaperAsset? _pendingAsset;
    private CancellationTokenSource? _operation;
    private bool _binding;
    private bool _loaded;
    internal WallpaperImportResult? EditResult { get; private set; }
    internal bool IsBusy => _operation is not null;

    private enum Status { Direct, Transcode, Extract, Choose, Cover, Imported, Updated, Unsupported, Failed, Compose, Previewed }

    private static string StatusText(Status status) => AppLocalization.Get(status switch
    {
        Status.Direct => "可直接导入",
        Status.Transcode => "需要转码",
        Status.Extract => "可提取背景",
        Status.Choose => "请选择素材",
        Status.Cover => "仅有封面",
        Status.Imported => "已导入",
        Status.Updated => "原项目已更新",
        Status.Failed => "转换失败",
        Status.Compose => "待合成",
        Status.Previewed => "已合成",
        _ => "暂不支持"
    });

    private sealed record FolderChoice(Guid? Id, string Label);
    private sealed record MediaChoice(WallpaperAsset Asset, string Label);
    private static readonly (int Width, int Height)[] Sizes = [(1920, 1080), (1280, 720), (854, 480), (960, 540), (2560, 1440), (3840, 2160)];
    private static readonly int[] Rates = [30, 24, 15, 60, 90, 120];
    private readonly IStartupPreferencesService _preferences;

    internal sealed class ProjectRow(WallpaperProject project) : INotifyPropertyChanged
    {
        public WallpaperProject Project { get; } = project;
        public string Metadata { get; } = string.Join("  ·  ", new[] { AppLocalization.Get(project.Type switch
        {
            "scene" => "场景",
            "web" => "网页",
            "video" => "视频",
            "application" => "应用程序",
            _ => "未知类型"
        }), project.WorkshopId, project.Rating switch
        {
            WallpaperRating.Unrated => AppLocalization.Get("未分级"),
            WallpaperRating.Restricted => AppLocalization.Get("非大众级"),
            _ => null
        } }.OfType<string>());

        public string? LegacyFolder { get; set; }
        public List<WallpaperAsset> Assets { get; } = [];
        public WallpaperAsset? Asset { get; private set; }
        public bool IsVideo => Asset is not null && WallpaperConverter.IsVideo(Asset.Name);
        public bool Marked { get; set; }
        public bool Imported { get; set; }
        public bool Updated { get; set; }
        public string? Issue { get; set; }
        public string? Failure { get; set; }
        public bool Failed => Failure is not null;
        public bool Required { get; private set; }
        public bool Compress { get; set; }
        public string Start { get; set; } = "0";
        public string End { get; set; } = "20";
        public int SizeIndex { get; set; }
        public int FpsIndex { get; set; }
        public double Duration { get; set; }
        public bool IsProject => Project.Type is "scene" or "web";
        public bool Compose { get; set; } = project.Type is "scene" or "web";
        public WallpaperRenderEngine Engine { get; set; }
        public WallpaperSceneSource SceneSource { get; set; }
        public string? HiddenLayers { get; set; }
        public bool Motion { get; set; }
        public string Warmup { get; set; } = "1.8";
        public string Offset { get; set; } = "0";
        public string Seconds { get; set; } = "20";
        public int CanvasIndex { get; set; }
        public int RateIndex { get; set; }
        public bool Trusted { get; set; } = true;
        public bool IncludeAudio { get; set; }
        public bool SeparateAudio { get; set; }
        public string? AudioPath { get; set; }
        public bool Accepted { get; set; }
        public WallpaperRender? Render { get; set; }
        public bool CanConvert => Compose ? Render is not null && (string.IsNullOrEmpty(Render.Settings.Diagnostics) || Accepted)
            : Asset is not null && (!Compress || WallpaperMediaService.CanTranscode);
        public bool CanImport => CanConvert;
        public string StatusLabel => StatusText(State);
        public string Hint => Failure ?? Issue ?? Project.ProjectPath;

        private Status State => Failed ? Status.Failed : Updated ? Status.Updated : Imported ? Status.Imported :
            Compose ? (Render is null ? Status.Compose : Status.Previewed) :
            Asset is null ? (Assets.Count == 0 ? Status.Unsupported : Assets.Any(a => !a.IsCover) ? Status.Choose : Status.Cover) :
            Asset.IsCover ? Status.Cover : Compress ? Status.Transcode :
            Project.Type == "scene" ? Status.Extract : Status.Direct;

        public bool Matches(int status) => status <= 0 || (int)State + 1 == status;

        public void SetAsset(WallpaperAsset asset, bool transcode, WallpaperVideoOptions? prior = null)
        {
            Compose = false;
            Asset = asset;
            Required = transcode;
            Compress = transcode || prior is not null;
            Duration = 0;
            Start = prior?.StartSeconds.ToString("0.######", CultureInfo.InvariantCulture) ?? "0";
            End = prior is null ? "20" : (prior.StartSeconds + prior.DurationSeconds).ToString("0.######", CultureInfo.InvariantCulture);
            SizeIndex = prior is null ? 0 : Math.Max(0, Array.IndexOf(Sizes, (prior.MaxWidth, prior.MaxHeight)));
            FpsIndex = prior is null ? 0 : Math.Max(0, Array.IndexOf(Rates, prior.FrameRate));
            IncludeAudio = prior?.IncludeAudio == true;
            SeparateAudio = prior?.SeparateAudio == true;
            AudioPath = prior?.AudioPath;
            Failure = Issue = null;
            if (!CanImport) Marked = false;
            Refresh();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    internal WallpaperImportWindow(string dataDirectory, SkinSourceStore sources, IReadOnlyList<SkinLibraryFolder> folders,
        Guid? currentFolderId, Func<WallpaperImportResult, Task<bool>> saveAsync, WallpaperProject? initialProject = null,
        string? previewProfileDirectory = null, SkinSource? originalSource = null, SkinPackage? previousPackage = null,
        IStartupPreferencesService? preferences = null)
    {
        _catalog = new WallpaperCatalogStore(Path.Combine(dataDirectory, ".wallpaper-catalog.json"));
        _legacyPath = Path.Combine(dataDirectory, ".wallpaper-folders.json");
        _sources = sources;
        _currentFolder = currentFolderId == Guid.Empty ? null : currentFolderId;
        _save = saveAsync;
        _initial = initialProject;
        _originalSource = originalSource;
        _previousPackage = previousPackage;
        _preferences = preferences ?? StartupPreferencesService.CreatePreview(dataDirectory);
        _folders = folders;
        _videoProfile = previewProfileDirectory ?? Path.Combine(SkinManagerPaths.UserDataDirectory, "PreviewBrowser");
        InitializeComponent();
        Resolution.ItemsSource = CanvasPicker.ItemsSource = Sizes.Select(size => $"{size.Width} × {size.Height}").ToArray();
        FrameRate.ItemsSource = ComposeRate.ItemsSource = Rates.Select(fps => $"{fps} fps").ToArray();
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateClose: false);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Details.SizeChanged += (_, _) => OptionsScroll.MaxHeight = Math.Max(0, Math.Min(Details.ActualHeight * .59, Details.ActualHeight - 210));
        TypeFilter.SelectedIndex = 0;
        StatusFilter.ItemsSource = Enum.GetValues<Status>().Select(StatusText).Prepend(AppLocalization.Get("全部状态"));
        StatusFilter.SelectedIndex = 0;
        FolderChoice[] destinations =
        [
            new(null, AppLocalization.Get("沿用原分类")),
            new(Guid.Empty, AppLocalization.Get("未分类")),
            .. folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => new FolderChoice(f.Id, f.Name))
        ];
        Folder.ItemsSource = destinations;
        Folder.SelectedIndex = 0;
        if (_initial is not null)
        {
            LibraryColumn.MinWidth = 0;
            LibraryColumn.Width = new GridLength(0);
            LibraryPanel.Visibility = ScanActions.Visibility = Destination.Visibility = ImportButton.Visibility = Visibility.Collapsed;
            Width = 790;
            MinWidth = 560;
            LocalizedUiText.SetText(ImportTitle, "重新转换背景");
            EditButton.Style = (Style)FindResource("PrimaryButton");
        }
        Loaded += async (_, _) => await ReadCatalogAsync();
        Closed += (_, _) => DisposePreview();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_operation is not null)
        {
            e.Cancel = true;
            _operation.Cancel();
        }
        base.OnClosing(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        base.OnKeyDown(e);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();
    private async void SteamScan_Click(object sender, RoutedEventArgs e) => await ScanAsync(null);
    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanAsync(_lastRoots);

    private async void RevealProject_Click(object sender, RoutedEventArgs e)
    {
        _scope = new(true, true);
        await ReadCatalogAsync();
    }

    private async void Scope_Click(object sender, RoutedEventArgs e)
    {
        _scope = new(ScanUnrated.IsChecked == true, ScanRestricted.IsChecked == true);
        if (((CheckBox)sender).IsChecked == true)
        {
            if (_scanned) await ScanAsync(_lastRoots);
            else LocalizedUiText.SetText(StatusMessage, "请扫描 Steam 库或选择文件夹，仅本次使用所选分级。");
            return;
        }

        // Remove previews and marked projects synchronously, even if a subsequent scan fails.
        ProjectList.SelectedItem = null;
        foreach (var hidden in _rows.Where(r => !_scope.Allows(r.Project.Rating))) DiscardRender(hidden);
        _rows = _rows.Where(r => _scope.Allows(r.Project.Rating)).ToArray();
        SearchBox.Clear();
        RefreshFilter();
        LocalizedUiText.SetText(StatusMessage, "已隐藏未选分级的壁纸。");
    }

    private async void ChooseFolders_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = AppLocalization.Get("选择包含 project.json 的项目文件夹或上级目录"),
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
            await ScanAsync(dialog.FolderNames);
    }

    private static bool IsInputError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or ArgumentException or JsonException or NotSupportedException
        or Win32Exception or TimeoutException or System.Runtime.InteropServices.COMException;

    private void SetBusy(CancellationTokenSource? operation)
    {
        _operation = operation;
        Workspace.IsEnabled = ScanActions.IsEnabled = !IsBusy;
        Progress.Visibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = 0;
        Progress.IsIndeterminate = IsBusy;
        LocalizedUiText.SetContent(CancelButton, IsBusy ? "取消" : "关闭");
        UpdateCommands();
    }

    private Task ReadCatalogAsync() => RefreshAsync(false, null);
    internal Task ScanAsync(IReadOnlyList<string>? roots) => RefreshAsync(true, roots);

    private async Task RefreshAsync(bool scan, IReadOnlyList<string>? roots)
    {
        if (IsBusy) return;
        using var job = new CancellationTokenSource();
        SetBusy(job);
        LocalizedUiText.SetText(StatusMessage, scan ? "正在扫描 Wallpaper Engine 项目…" : "正在读取壁纸列表…");
        try
        {
            var result = await Task.Run(() =>
            {
                IReadOnlyList<WallpaperProject> projects;
                WallpaperScanResult? found = null;
                if (_initial is not null)
                    projects = WallpaperScanner.LoadVisibleProject(_initial.ProjectPath, _scope) is { } original
                        ? [original] : [];
                else if (!scan)
                    projects = _catalog.Load(job.Token);
                else
                {
                    var locations = roots ?? WallpaperScanner.FindSteamRoots();
                    if (locations.Count == 0)
                        throw new InvalidDataException(AppLocalization.Get("没有找到 Wallpaper Engine 目录，请手动选择壁纸文件夹。"));
                    found = WallpaperScanner.Scan(locations, job.Token, _scope);
                    var prefixes = locations.Select(Path.GetFullPath)
                        .Select(dir => Path.EndsInDirectorySeparator(dir) ? dir : dir + Path.DirectorySeparatorChar).ToArray();
                    var retained = _rows.Select(r => r.Project).Where(project => found.SkippedCount != 0 ||
                        !prefixes.Any(prefix => project.ProjectPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
                    projects = found.Projects.Concat(WallpaperScanner.RefreshVisible(retained, _scope, job.Token))
                        .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                        .OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
                }

                SkinFolderStore? legacy = null;
                string? warning = null;
                if (_initial is null)
                {
                    try { legacy = new SkinFolderStore(_legacyPath); }
                    catch (Exception error) when (IsInputError(error))
                    {
                        warning = AppLocalization.Get("无法读取壁纸分类。");
                    }
                }
                var rows = new List<ProjectRow>(projects.Count);
                foreach (var project in projects)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var row = Inspect(project, job.Token);
                    if (legacy?.FolderFor(project.Id) is { } folderId)
                        row.LegacyFolder = legacy.Folders.First(f => f.Id == folderId).Name;
                    rows.Add(row);
                }
                job.Token.ThrowIfCancellationRequested();
                if (scan) _catalog.Save(projects);
                return (Rows: rows, Found: found, Warning: warning);
            }, job.Token);
            foreach (var old in _rows) DiscardRender(old);
            _rows = result.Rows;
            _scanned |= scan;
            _lastRoots = scan ? roots : _rows.Select(r => Path.GetDirectoryName(r.Project.ProjectPath)!)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (_lastRoots?.Count == 0) _lastRoots = null;
            _loaded = true;
            RefreshFilter();
            if (result.Warning is not null)
                LocalizedUiText.SetRawText(StatusMessage, result.Warning);
            else if (result.Found is { } found)
                LocalizedUiText.SetText(StatusMessage, found.SkippedCount == 0 ? "本次扫描识别 {0} 个项目，跳过 {1} 个。" :
                    "本次扫描识别 {0} 个项目，跳过 {1} 个。已保留未能确认的旧记录。", found.Projects.Count, found.SkippedCount);
            else
                LocalizedUiText.SetText(StatusMessage, _initial is null ? "扫描与转换不会改写原始壁纸。" : "仅替换背景，保留现有皮肤样式和分类。");
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            LocalizedUiText.SetText(StatusMessage, "已取消扫描。");
        }
        catch (Exception error) when (IsInputError(error))
        {
            LocalizedUiText.SetText(StatusMessage, "无法扫描或保存壁纸列表。{0}", error.Message);
        }
        finally { SetBusy(null); }
    }

    private ProjectRow Inspect(WallpaperProject project, CancellationToken token)
    {
        var row = new ProjectRow(project);
        try
        {
            var current = project;
            var source = _originalSource ?? _sources.FindByProject(current.Id);
            if (source is not null)
            {
                row.Imported = true;
                row.Updated = WallpaperConverter.HasChanged(source, token);
                if (source.Composition is { } prior) RestoreComposition(row, prior);
            }
            row.Assets.AddRange(WallpaperConverter.Inspect(current, token));
            var media = row.Assets.Where(a => !a.IsCover).ToArray();
            if (source?.AssetPath is { } path)
            {
                row.Compose = false;
                var original = WallpaperScanner.GetSafeAssetPath(current, path);
                var match = row.Assets.FirstOrDefault(a =>
                    string.Equals(a.FilePath, original, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Entry, source.AssetEntry, StringComparison.OrdinalIgnoreCase));
                if (match is null && original is not null && source.AssetEntry is null)
                {
                    match = WallpaperConverter.SelectFile(current, original);
                    row.Assets.Insert(0, match);
                }
                if (match is not null)
                    row.SetAsset(match, WallpaperConverter.NeedsTranscode(match),
                        WallpaperConverter.IsVideo(match.Name) ? source.VideoOptions : null);
                else
                    row.Issue = AppLocalization.Get("未找到上次使用的素材，请重新选择。");
            }
            else if (row.IsProject)
                row.Issue = null;
            else if (media.Length == 1)
                row.SetAsset(media[0], WallpaperConverter.NeedsTranscode(media[0]));
            else if (media.Length == 0)
                row.Issue = AppLocalization.Get(current.Type switch
                {
                    "video" => "未找到入口视频，请在项目目录内指定文件。",
                    "scene" or "web" => "未找到可提取的媒体。可指定项目内文件或选用已有封面。",
                    _ => "暂不支持转换这类壁纸。"
                });
        }
        catch (Exception error) when (IsInputError(error))
        {
            row.Issue = error.Message;
            if (row.Assets.Count == 0 && project.Type is "video" or "scene" or "web" &&
                WallpaperScanner.GetSafePreviewPath(project) is { } cover)
                row.Assets.Add(new WallpaperAsset(Path.GetFileName(cover), cover, IsCover: true));
        }
        return row;
    }

    private ProjectRow? Selected => ProjectList.SelectedItem as ProjectRow;
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshFilter();
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => RefreshFilter();

    private void RefreshFilter()
    {
        if (!_loaded) return;
        var type = (string)TypeFilter.SelectedValue;
        var status = StatusFilter.SelectedIndex;
        var search = SearchBox.Text.Trim();
        var selected = Selected?.Project.Id;
        var visible = _rows.Where(row => row.Matches(status) && (type.Length == 0 || row.Project.Type == type) &&
            (search.Length == 0 || row.Project.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
             row.Project.WorkshopId?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
             row.Project.Author?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true)).ToArray();
        ProjectList.ItemsSource = visible;
        ProjectList.SelectedItem = visible.FirstOrDefault(row => row.Project.Id == selected) ?? visible.FirstOrDefault();
        ListEmpty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LocalizedUiText.SetText(ListEmpty, _rows.Count == 0 ? "暂无壁纸" : "没有匹配的壁纸");
        EmptyPanel.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LocalizedUiText.SetText(EmptyHeading, _rows.Count == 0 ? "扫描本地壁纸" : "没有匹配的壁纸");
        LocalizedUiText.SetText(EmptyDescription, _rows.Count == 0
            ? "自动查找 Steam 库，或选择包含 project.json 的项目文件夹或上级目录。扫描不会修改原文件。"
            : "请更换筛选条件或清空搜索。");
        if (_initial is not null && _rows.Count == 0)
        {
            LocalizedUiText.SetText(EmptyHeading, "已隐藏此项目");
            LocalizedUiText.SetText(EmptyDescription, "此项目未标明大众级，可能含成人内容。确认环境合适后再查看。");
            RevealProject.Visibility = Visibility.Visible;
        }
        UpdateCommands();
    }

    private void Mark_Click(object sender, RoutedEventArgs e)
    {
        ProjectList.SelectedItem = ((CheckBox)sender).DataContext;
        UpdateCommands();
    }

    private void MarkVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in ProjectList.Items.Cast<ProjectRow>().Where(r => r.CanImport && !r.Imported))
        {
            row.Marked = MarkVisible.IsChecked == true;
            row.Refresh();
        }
        UpdateCommands();
    }

    private void ClearMarks_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.Where(r => r.Marked))
        {
            row.Marked = false;
            row.Refresh();
        }
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        var marked = _rows.Count(row => row.Marked);
        var available = ProjectList.Items.Cast<ProjectRow>().Where(row => row.CanImport && !row.Imported).ToArray();
        MarkVisible.IsEnabled = available.Length > 0;
        MarkVisible.IsChecked = available.Length > 0 && available.All(r => r.Marked);
        ClearMarks.IsEnabled = marked > 0;
        LocalizedUiText.SetText(SelectionCount, "显示 {0} / {1} 项 · 已勾选 {2} 项", ProjectList.Items.Count, _rows.Count, marked);
        if (_initial is not null) SelectionCount.Visibility = Visibility.Collapsed;
        var ready = !IsBusy && _pendingAsset is null && ComparePrevious.IsChecked != true;
        EditButton.IsEnabled = ready && Selected is { CanConvert: true } active && (marked == 0 || marked == 1 && active.Marked);
        ImportButton.IsEnabled = ready && (marked > 0 || Selected is { CanImport: true });
        LocalizedUiText.SetContent(EditButton, _initial is not null ? "替换背景" :
            Selected?.Imported == true ? "创建副本并编辑" : "转换并编辑");
        var replaceCount = _rows.Count(row => row.Marked && row.Imported);
        if (marked == 0)
            LocalizedUiText.SetContent(ImportButton, Selected?.Imported == true ? "覆盖导入" : "转换并导入");
        else if (replaceCount > 0)
            LocalizedUiText.SetContent(ImportButton, "导入 {0} 项 · 覆盖 {1} 项", marked, replaceCount);
        else
            LocalizedUiText.SetContent(ImportButton, "导入勾选的 {0} 项", marked);
    }

    private async void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _pendingAsset = null;
        StopPreview();
        Details.Visibility = Selected is null ? Visibility.Collapsed : Visibility.Visible;
        if (Selected is { } row)
        {
            ProjectTitle.Text = row.Project.Title;
            ProjectTitle.ToolTip = row.Project.Title;
            SourceLine.Text = string.Join("  ·  ", new[] { row.Metadata, row.Project.Author,
                Path.GetFileName(Path.GetDirectoryName(row.Project.ProjectPath)) }.OfType<string>());
            SourceLine.ToolTip = row.Project.ProjectPath;
            BrowseButton.IsEnabled = row.Project.Type is "video" or "scene" or "web";
            LocalizedUiText.SetText(FolderLabel, row.LegacyFolder is null ? "目标分类" : "目标分类 · 原分类 {0}", row.LegacyFolder);
            BindAssets(row);
            OptionsScroll.ScrollToHome();
            UpdateCommands();
            await ShowAssetAsync(row);
        }
        else
        {
            ProjectTitle.Text = SourceLine.Text = Notice.Text = "";
            ProjectTitle.ToolTip = SourceLine.ToolTip = null;
            AssetPicker.ItemsSource = null;
        }
        UpdateCommands();
    }

    private void BindAssets(ProjectRow row)
    {
        _binding = true;
        var root = Path.GetDirectoryName(row.Project.ProjectPath)!;
        AssetPicker.ItemsSource = row.Assets.Select(asset => new MediaChoice(asset, asset.IsCover
            ? AppLocalization.Get("使用封面创建皮肤") : asset.Entry ?? Path.GetRelativePath(root, asset.FilePath))).ToArray();
        AssetPicker.SelectedIndex = row.Asset is null ? -1 : row.Assets.IndexOf(row.Asset);
        AssetPicker.IsEnabled = row.Assets.Count > 0;
        _binding = false;
    }

    private async void AssetPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_binding && Selected is { } row && AssetPicker.SelectedItem is MediaChoice selection)
            await SelectAssetAsync(row, selection.Asset);
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var dialog = new OpenFileDialog
        {
            InitialDirectory = Path.GetDirectoryName(row.Project.ProjectPath),
            Title = AppLocalization.Get("选择项目内的媒体文件"),
            Filter = AppLocalization.Get("图片或视频|*.jpg;*.jpeg;*.png;*.gif;*.webp;*.mp4;*.webm;*.avi;*.mkv;*.mov;*.wmv;*.m4v;*.mpg;*.mpeg;*.ogv")
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var asset = WallpaperConverter.SelectFile(row.Project, dialog.FileName);
            if (!row.Assets.Contains(asset)) row.Assets.Insert(0, asset);
            await SelectAssetAsync(row, asset);
        }
        catch (Exception error) when (IsInputError(error))
        {
            LocalizedUiText.SetRawText(StatusMessage, error.Message);
        }
    }

    private async Task SelectAssetAsync(ProjectRow row, WallpaperAsset asset)
    {
        _pendingAsset = asset;
        UpdateCommands();
        try
        {
            var transcode = WallpaperConverter.IsVideo(asset.Name) && await Task.Run(() =>
            {
                WallpaperConverter.CheckedPath(row.Project, asset.FilePath);
                return WallpaperConverter.NeedsTranscode(asset);
            });
            if (_pendingAsset != asset || _closed) return;
            row.SetAsset(asset, transcode);
            BindAssets(row);
            _pendingAsset = null;
            await ShowAssetAsync(row);
        }
        catch (Exception error) when (IsInputError(error))
        {
            if (_pendingAsset != asset || _closed) return;
            _pendingAsset = null;
            BindAssets(row);
            LocalizedUiText.SetRawText(StatusMessage, error.Message);
            UpdateCommands();
        }
    }
}
