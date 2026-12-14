using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class WallpaperEngineChecks
{
    internal static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "unified-library");
        var projects = Path.Combine(root, "projects");
        var screenshots = Directory.CreateDirectory(Path.Combine(Program.FindTestOutputDirectory(), "wallpapers")).FullName;
        foreach (var name in new[] { "Moonlight", "Sunrise", "Twilight" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(projects, name)).FullName;
            using var archive = new ZipArchive(typeof(WallpaperEngineChecks).Assembly.GetManifestResourceStream(
                "SkinManager.Preview.Tests.Resources.Ayanami.zip")!);
            archive.Entries.Single(entry => entry.Name.EndsWith(".png")).ExtractToFile(Path.Combine(folder, "poster.png"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4"), Path.Combine(folder, "clip.mp4"));
            File.WriteAllBytes(Path.Combine(folder, "project.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                title = name, type = "video", file = "clip.mp4", preview = "poster.png", contentrating = "Everyone",
                workshopid = "990000123", author = name == "Moonlight" ? "Nova" : "Dawn"
            }));
        }
        var original = Snapshot(projects);
        var store = new SkinStore(Path.Combine(root, "library"));
        store.Initialize();
        store.Save(SkinDraft.CreateNew("local", "Existing").BuildPackage(), replaceExisting: false);
        var catalog = WallpaperScanner.Scan([projects]).Projects.OrderBy(project => project.Title).ToArray();
        new WallpaperCatalogStore(Path.Combine(store.DataDirectory, ".wallpaper-catalog.json")).Save(catalog);
        var legacy = new SkinFolderStore(Path.Combine(store.DataDirectory, ".wallpaper-folders.json"));
        var folderId = legacy.Create("静海").Id;
        foreach (var project in catalog)
            legacy.MoveSkin(project.Id, folderId);

        var previousMode = AppThemeService.Mode;
        var previousLayout = AppThemeService.MenuLayout;
        var previousLanguage = AppLocalization.Preference;
        AppThemeService.Initialize(Path.Combine(root, "preferences.json"));
        AppThemeService.SetMode(AppThemeMode.Day);
        AppThemeService.SetMenuLayout(AppMenuLayout.MultiMenu);
        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        var basePackage = App.ReadEmbeddedBasePackage();
        var preferences = StartupPreferencesService.CreatePreview(Path.Combine(root, "startup"));
        MainWindow CreateWindow(string profile) => new(store, basePackage, Path.Combine(root, profile),
            readRuntimeStatusOnLoad: false, startupPreferencesService: preferences)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000,
            ShowInTaskbar = false, ShowActivated = false
        };

        var window = CreateWindow("initial");
        try
        {
            window.Show();
            await WaitAsync(() => window.SkinList.SelectedIndex == 0, "load the existing skin");
            Require(window.SkinList.Items.Count == 1 && window.LibraryPanel.IsVisible && window.MainContentGrid.IsVisible &&
                    window.FindName("WallpaperLibraryTab") is null && window.FindName("WallpaperScanButton") is null &&
                    window.LibraryFolderBox.Items.Count == 2,
                "升级只显示现有皮肤，不创建 WE 分类或自动转换");
            Require(window.LibraryImportSkinButton.ContextMenu.Items.Contains(window.ImportWallpaperMenuItem) &&
                    window.ImportButton.ContextMenu.Items.Contains(window.CompactImportWallpaperMenuItem) &&
                    window.ImportWallpaperMenuItem.IsEnabled && window.CompactImportWallpaperMenuItem.IsEnabled,
                "多菜单与精简布局都提供 WE 导入入口");

            var first = Convert(catalog[0], cover: false);
            var id = first.Source.SkinId;
            window.EditWallpaper(first);
            await WaitAsync(() => window.SkinEditor.WallpaperSourcePanel.IsVisible, "open the unsaved wallpaper draft");
            var editor = window.SkinEditor;
            Require(editor.WallpaperSourcePanel.IsVisible && editor.IsNew && !store.ContainsId(id) &&
                    new SkinSourceStore(store.DataDirectory).Find(id) is null, "转换并编辑只创建草稿");
            Click(editor.CancelButton);
            await WaitAsync(() => window.SkinList.IsVisible && !editor.IsVisible, "cancel the unsaved draft");
            Require(!store.ContainsId(id) && window.LibraryFolderBox.Items.Count == 2,
                "取消后无新皮肤和空分类");

            Require(await window.SaveWallpaperAsync(first) && await window.SaveWallpaperAsync(Convert(catalog[0], true)) &&
                    store.GetSkins().Count == 2 && store.ContainsId(id) &&
                    new SkinSourceStore(store.DataDirectory).Find(id)?.ConversionMode == "cover" &&
                    await window.SaveWallpaperAsync(Convert(catalog[0], false)) &&
                    new SkinSourceStore(store.DataDirectory).Find(id)?.ConversionMode == "direct",
                "同项目连续覆盖导入时视频与封面可相互替换，保留原 ID 且不增加库条目");
            await WaitForVideoAsync(window);
            Require(window.SelectedId.Text.Contains("Nova") && window.SelectedId.Text.Contains("990000123") &&
                    window.SelectedId.Text.Contains("Wallpaper Engine") && !window.SelectedId.Text.Contains(id) &&
                    window.SelectedId.ToolTip.ToString()!.Contains(id), "详情显示作者、工坊 ID 与来源，完整皮肤 ID 放在提示中");
            var second = Convert(catalog[1], cover: true);
            window.EditWallpaper(second);
            await WaitAsync(() => editor.WallpaperSourcePanel.IsVisible, "edit another project with the same Workshop ID");
            Click(editor.SaveButton);
            await WaitAsync(() => window.SkinList.IsVisible && window.SkinList.Items.Count == 3 && !editor.IsVisible,
                "save the independent draft");
            var folders = new SkinFolderStore(Path.Combine(store.DataDirectory, ".skin-folders.json"));
            Require(folders.Folders.Single().Name == "静海" && folders.FolderFor(id) == folders.Folders.Single().Id &&
                    folders.FolderFor(id) == folders.FolderFor(second.Source.SkinId) &&
                    new SkinSourceStore(store.DataDirectory).Find(second.Source.SkinId)?.ConversionMode == "cover",
                "工坊 ID 相同的不同副本独立入库、复用旧分类，保留封面转换方式");

            window.LibrarySourceBox.SelectedIndex = window.LibrarySourceBox.Items.Count - 1;
            window.SearchBox.Text = "990000123";
            Require(window.SkinList.Items.Count == 2, "按来源与工坊 ID 联合筛选");
            window.SearchBox.Text = id;
            Require(window.SkinList.Items.Count == 1 && window.SelectedName.Text == "Moonlight", "按完整皮肤 ID 搜索");
            window.SearchBox.Text = "nova";
            Require(window.SkinList.Items.Count == 1 && window.SelectedName.Text == "Moonlight", "按作者忽略大小写搜索");
            window.SearchBox.Clear();
            window.LibraryFolderBox.SelectedIndex = 2;
            window.SkinList.SelectedIndex = 0;
            await WaitForVideoAsync(window);
            await CaptureAsync(window, screenshots, "library-zh", minimum: false);
            AppThemeService.SetMode(AppThemeMode.Night);
            AppThemeService.SetMenuLayout(AppMenuLayout.Compact);
            AppLocalization.SetLanguage(AppLanguage.English);
            await CaptureAsync(window, screenshots, "library-en-minimum", minimum: true);
            Require(window.SkinList.Items.Count == 2 && window.LibrarySourceBox.Text == "Wallpaper Engine" &&
                    window.ImportButton.IsVisible && window.CompactImportWallpaperMenuItem.Header?.ToString() == "Import from Wallpaper Engine…",
                "切换语言、主题和菜单后保留皮肤与来源筛选");

            Click(window.EditSkinButton);
            await WaitAsync(() => editor.WallpaperSourcePanel.IsVisible, "open source settings on the overall editor tab");
            Require(editor.WallpaperSourceTitle.Text.Contains("990000123") && editor.WallpaperSourceInfo.Text.Contains("Original media") &&
                    editor.OpenWallpaperSourceButton.IsVisible && editor.ReconvertWallpaperButton.IsVisible &&
                    editor.CreationChooseBackgroundButton.IsVisible && editor.SaveAsButton.IsVisible,
                "编辑器显示来源、重转、替换与独立副本入口");
            await WaitAsync(() => !window.SkinList.IsVisible && !window.SelectedSummary.IsVisible &&
                editor.Opacity >= 0.99 && window.PreviewStatus.Opacity >= 0.99, "settle the editor layout");
            await WaitForVideoAsync(window);
            var closeButton = window.PreviewPowerButton;
            Require(closeButton.TransformToAncestor(window.PreviewActiveHeader).Transform(new Point(closeButton.ActualWidth, 0)).X
                    <= window.PreviewActiveHeader.ActualWidth + 1, "最小窗口下制作器预览工具栏完整显示关闭按钮");
            await Program.SaveManagerWindowScreenshotAsync(window, window.PreviewBrowser,
                Path.Combine(screenshots, "editor-en-minimum.png"));
            editor.CreationAccentHexInput.Text = "#4A6D81";
            var cover = Convert(catalog[0], cover: true);
            editor.ApplyWallpaper(cover);
            Require(editor.Draft.BuildPackage().ImagePath!.EndsWith(".png") && editor.WallpaperSource?.ConversionMode == "cover" &&
                    editor.WallpaperSource.SkinId == id, "重转替换共享背景并保留 ID");
            Click(editor.UndoButton);
            Require(editor.Draft.BuildPackage().ImagePath!.EndsWith(".mp4") && editor.WallpaperSource?.ConversionMode == "direct",
                "撤销同时恢复原素材和来源元数据");
            Click(editor.RedoButton);
            Click(editor.SaveButton);
            await WaitAsync(() => window.SkinList.IsVisible && !editor.IsVisible, "commit the reconverted skin");
            var saved = store.LoadSkin(id);
            Require(saved.ImagePath!.EndsWith(".png") && saved.Files.Count == 2 &&
                    saved.Colors["color.accent"] == "#4A6D81" &&
                    new SkinSourceStore(store.DataDirectory).Find(id)?.ConversionMode == "cover" &&
                    new SkinFolderStore(Path.Combine(store.DataDirectory, ".skin-folders.json")).FolderFor(id) == folders.FolderFor(id),
                "重转保留强调色和分类，保存后不残留旧视频");
            var third = Convert(catalog[2], cover: true) with { FolderId = Guid.Empty, LegacyFolderName = null };
            Require(window.LibraryFolderBox.SelectedIndex == 2 && await window.SaveWallpaperAsync(third) &&
                    window.LibraryFolderBox.SelectedIndex == 1 && window.SelectedName.Text == "Twilight" &&
                    new SkinFolderStore(Path.Combine(store.DataDirectory, ".skin-folders.json")).FolderFor(third.Source.SkinId) is null,
                "显式未分类优先于当前分类和旧分类");
            Require(original.SequenceEqual(Snapshot(projects)), "原始项目字节与修改时间保持不变");

            window.Close();
            File.Move(catalog[0].ProjectPath, catalog[0].ProjectPath + ".offline");
            window = CreateWindow("reopen");
            window.Show();
            await WaitAsync(() => window.SkinList.Items.Count == 4, "reopen the standalone library");
            window.SearchBox.Text = "Nova";
            Require(window.SelectedName.Text == "Moonlight" && window.SelectedId.Text.Contains("990000123"),
                "重启并移除源项目后仍可读取来源与皮肤");
            Click(window.EditSkinButton);
            await WaitAsync(() => window.SkinEditor.WallpaperSourcePanel.IsVisible, "edit the saved skin offline");
            Click(window.SkinEditor.ReconvertWallpaperButton);
            Require(window.SkinEditor.ValidationErrorText.Visibility == Visibility.Visible &&
                    window.SkinEditor.Draft.BuildPackage().ImageBytes!.SequenceEqual(saved.ImageBytes!),
                "无法重新读取原项目时说明原因，草稿背景不变");
            Click(window.SkinEditor.SaveAsButton);
            await WaitAsync(() => window.SkinList.IsVisible && !window.SkinEditor.IsVisible, "save an offline independent copy");
            var copy = store.GetCatalog().Single(entry => entry.Id.EndsWith("-copy"));
            var copiedSources = new SkinSourceStore(store.DataDirectory);
            Require(copiedSources.Find(copy.Id) is { Kind: SkinSourceKind.Created, Project: null } &&
                    copiedSources.FindByProject(catalog[0].Id)?.SkinId == id &&
                    store.LoadSkin(copy.Id).ImageBytes!.SequenceEqual(saved.ImageBytes!) && window.SearchBox.Text == "Nova",
                "离线另存副本独立于原始关联，保留匹配的搜索条件");
        }
        finally
        {
            window.Close();
            AppLocalization.SetLanguage(previousLanguage);
            AppThemeService.SetMenuLayout(previousLayout);
            AppThemeService.SetMode(previousMode);
        }
        await WallpaperImportChecks.RunAsync(testRoot);
        await WallpaperMediaChecks.RunAsync(testRoot);
    }

    private static WallpaperImportResult Convert(WallpaperProject project, bool cover)
    {
        var asset = WallpaperConverter.Inspect(project).Single(candidate => candidate.IsCover == cover);
        var (draft, source) = WallpaperConverter.Create(project, asset, WallpaperConverter.ReadBytes(asset),
            asset.Name, SkinAppearance.Light, transcoded: false);
        return new WallpaperImportResult(draft, source, null, "静海");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task CaptureAsync(MainWindow window, string directory, string name, bool minimum)
    {
        window.Width = minimum ? 960 : 1240;
        window.Height = minimum ? 640 : 840;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        await Task.Delay(200);
        Rect Bounds(FrameworkElement control) => control.TransformToAncestor(window)
            .TransformBounds(new Rect(new Point(), control.RenderSize));
        var area = new Rect(new Point(), window.RenderSize);
        area.Inflate(1, 1);
        foreach (var control in new FrameworkElement[]
        {
            window.LibraryFolderBox, window.LibrarySourceBox, window.SkinList,
            window.SearchBox, window.MarketEntryButton, window.PersonalCenterEntryButton, window.ApplyRuntimeButton,
            minimum ? window.ImportButton : window.LibraryImportSkinButton
        })
        {
            Require(control.IsVisible && control.ActualWidth > 0 && area.Contains(Bounds(control)),
                $"{name} 显示窗口内的 {control.Name}");
        }
        Require(Bounds(window.MarketEntryButton).Right < Bounds(window.PersonalCenterEntryButton).Left &&
                Bounds(window.SkinList).Height > 120, "市场入口与个人中心互不遮挡，列表有可用高度");
        foreach (var button in new[] { window.MarketEntryButton, window.PersonalCenterEntryButton,
                     window.PreviewFullscreenButton, window.PreviewPowerButton })
        {
            var text = new TextBlock
            {
                Text = button.Content is StackPanel panel ? panel.Children.OfType<TextBlock>().Single().Text : (string)button.Content,
                FontFamily = button.FontFamily, FontWeight = button.FontWeight, FontSize = button.FontSize
            };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var iconWidth = button.Content is StackPanel icons ? icons.Children[0].DesiredSize.Width : 0;
            Require(button.ActualWidth + 1 >= iconWidth + text.DesiredSize.Width + button.Padding.Left + button.Padding.Right,
                $"{name} 的 {button.Name} 完整显示按钮文字");
        }
        await Program.SaveManagerWindowScreenshotAsync(window, window.PreviewBrowser, Path.Combine(directory, $"{name}.png"));
    }

    private static string[] Snapshot(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Order().Select(path => $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}")
        .ToArray();

    private static async Task WaitForVideoAsync(MainWindow window)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (window.PreviewBrowser.CoreWebView2 is { IsSuspended: false } browser &&
                await browser.ExecuteScriptAsync("""
                    (() => {
                      const video = window.frames[0]?.document.querySelector("video.skin-manager-image");
                      return !!video && !video.paused && video.currentTime > 0;
                    })()
                    """) == "true") return;
            await Task.Delay(60);
        }
        throw new TimeoutException("统一皮肤库中的视频未开始播放。");
    }

    private static async Task WaitAsync(Func<bool> ready, string operation)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            if (ready()) return;
            await Task.Delay(60);
        }
        throw new TimeoutException($"Wallpaper test timed out while attempting to {operation}.");
    }

    private static void Require(bool passed, string operation)
    {
        if (!passed) throw new InvalidOperationException($"Wallpaper test failed. {operation}");
    }
}
