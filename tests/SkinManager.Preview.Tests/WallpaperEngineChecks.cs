using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Desktop;
using SkinManager.Market;
using SkinManager.Runtime;

namespace SkinManager.Preview.Tests;

internal static class WallpaperEngineChecks
{
    internal static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "wallpapers");
        var projects = Path.Combine(root, "projects");
        var screenshots = Path.Combine(Program.FindTestOutputDirectory(), "wallpapers");
        Directory.CreateDirectory(screenshots);
        foreach (var (name, title, type, file) in new[]
        {
            ("Ayanami", "绫波 · 浅海", "scene", "scene.pkg"),
            ("Saya", "沙耶 · 夜景", "video", "loop.mp4")
        })
        {
            var folder = Directory.CreateDirectory(Path.Combine(projects, name)).FullName;
            using var archive = new ZipArchive(typeof(WallpaperEngineChecks).Assembly.GetManifestResourceStream(
                $"SkinManager.Preview.Tests.Resources.{name}.zip")!);
            archive.Entries.Single(entry => entry.Name.EndsWith(".png")).ExtractToFile(Path.Combine(folder, "preview.png"));
            File.WriteAllBytes(Path.Combine(folder, "project.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                title, type, file, preview = "preview.png"
            }));
        }
        File.WriteAllText(Path.Combine(projects, "Ayanami", "scene.pkg"), "Synthetic scene");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4"), Path.Combine(projects, "Saya", "loop.mp4"));
        var web = Directory.CreateDirectory(Path.Combine(projects, "Rain")).FullName;
        File.WriteAllText(Path.Combine(web, "project.json"),
            """{"title":"Rain Clock","type":"web","file":"index.html","workshopid":"990000123"}""");
        File.WriteAllText(Path.Combine(web, "index.html"), "<title>Rain Clock</title>");
        var original = Snapshot(projects);

        var store = new SkinStore(Path.Combine(root, "library"));
        store.Initialize();
        store.Save(SkinDraft.CreateNew("dawn", "Dawn").BuildPackage(), replaceExisting: false);
        var movie = SkinDraft.CreateNew("moon", "Moonlight");
        movie.SetBackgroundImage(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4")), "moon.mp4");
        store.Save(movie.BuildPackage(), replaceExisting: false);
        var preferences = StartupPreferencesService.CreatePreview(Path.Combine(root, "startup"));
        var basePackage = App.ReadEmbeddedBasePackage();
        var runtimeCalls = 0;
        Task<RuntimeStatus> OnRuntimeCall()
        {
            Interlocked.Increment(ref runtimeCalls);
            return Task.FromResult(new RuntimeStatus(RuntimeStatusState.Stopped, null, null, null, null));
        }

        MainWindow CreateWindow(string profile)
        {
            var manager = new MainWindow(store, basePackage, Path.Combine(root, profile),
                readRuntimeStatusOnLoad: false, runtimeStatusReader: _ => OnRuntimeCall(),
                startupPreferencesService: preferences, skinMarketClientFactory: () => new SkinMarketClient())
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000,
                ShowInTaskbar = false, ShowActivated = false
            };
            manager.SetRuntimeApplyWorkflowForTesting(new RuntimeApplyWorkflow(
                (_, _) => OnRuntimeCall(), (_, _) => OnRuntimeCall(), null,
                progress: _ => Interlocked.Increment(ref runtimeCalls)));
            return manager;
        }

        var previousMode = AppThemeService.Mode;
        var previousLayout = AppThemeService.MenuLayout;
        var previousLanguage = AppLocalization.Preference;
        AppThemeService.Initialize(Path.Combine(root, "preferences.json"));
        AppThemeService.SetMode(AppThemeMode.Day);
        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        var window = CreateWindow("initial");
        try
        {
            window.Show();
            await WaitAsync(() => window.SkinList.Items.Count == 2 && window.SkinList.SelectedIndex == 0, "load skin library");
            Require(window.SkinLibraryTab.IsChecked == true && window.LibraryPanel.IsVisible && window.MainContentGrid.IsVisible &&
                    !window.WallpaperLibraryPanel.IsVisible && !window.WallpaperContentGrid.IsVisible,
                "普通皮肤库是默认页");
            window.SkinList.SelectedIndex = 1;
            window.SearchBox.Text = "Moon";
            await WaitAsync(() => window.SelectedName.Text == "Moonlight" && preferences.Read().LastSelectedSkinId == "moon",
                "select second skin");
            await WaitForVideoAsync(window, resumed: false);
            var selected = window.SkinList.SelectedItem;
            var scanMenu = window.WallpaperScanButton.ContextMenu.Items.OfType<MenuItem>().Select(item => item.Name).ToArray();
            Require(scanMenu.Contains("ChooseWallpaperFolderMenuItem") && scanMenu.Contains("ScanSteamWallpapersMenuItem"),
                "扫描菜单提供 Steam 和手动选择目录两个入口");
            window.WallpaperLibraryTab.IsChecked = true;
            await WaitAsync(() => window.PreviewBrowser.CoreWebView2.IsSuspended, "suspend the hidden skin preview");
            await CaptureAsync(window, screenshots, "empty-zh", minimum: false);
            Require(window.WallpaperEmptyState.IsVisible && window.WallpaperList.Items.Count == 0,
                "切换壁纸页时不自动扫描任何目录");
            window.SkinLibraryTab.IsChecked = true;
            await WaitForVideoAsync(window, resumed: true);
            Require(window.SkinList.SelectedItem == selected && window.SearchBox.Text == "Moon",
                "切回普通皮肤库保留原选择与搜索");

            await window.ScanWallpapersAsync([projects]);
            var list = window.WallpaperList;
            Require(window.WallpaperLibraryTab.IsChecked == true && list.Items.Count == 3 &&
                    list.Items.Cast<WallpaperProject>().Select(project => project.Type).Order().SequenceEqual(["scene", "video", "web"]),
                "扫描合成的场景、视频和网页项目并打开第二页");
            var scene = list.Items.Cast<WallpaperProject>().Single(project => project.Type == "scene");
            list.SelectedItem = scene;
            await WaitAsync(() => window.WallpaperPreviewImage.Source is not null, "decode wallpaper cover");
            Require(window.WallpaperTitle.Text == scene.Title && window.WallpaperEntryText.Text == "scene.pkg" &&
                    window.WallpaperPathText.ToolTip?.ToString() == scene.ProjectPath,
                "详情显示标题、文件名与项目路径");
            await CaptureAsync(window, screenshots, "scene-zh-day", minimum: false);
            await CaptureAsync(window, screenshots, "scene-zh-minimum", minimum: true);

            var folders = window.WallpaperFolderBox;
            var category = window.WallpaperCategoryBox;
            window.CreateWallpaperFolder("收藏");
            Require(folders.SelectedIndex == 0 && (WallpaperProject)list.SelectedItem == scene && category.Items.Count == 2,
                "新建分类后无需重新选择项目");
            category.SelectedIndex = 1;
            folders.SelectedIndex = 2;
            Require(list.Items.Count == 1 && ((WallpaperProject)list.Items[0]).Id == scene.Id,
                "将场景移动到新建分类并按分类筛选");
            window.RenameWallpaperFolder("静海");
            folders.SelectedIndex = 0;
            await window.ScanWallpapersAsync([projects, Path.Combine(projects, "Ayanami")]);
            await window.ScanWallpapersAsync([Path.Combine(projects, "Saya")]);
            Require(list.Items.Count == 3 && list.Items.Cast<WallpaperProject>().Select(project => project.Id).Distinct().Count() == 3,
                "重扫重复路径去重，局部重扫保留其他目录");
            folders.SelectedIndex = 2;
            Require(list.Items.Count == 1 && ((WallpaperProject)list.Items[0]).Id == scene.Id && folders.Text.Contains("静海"),
                "重扫后保留场景归属和分类名称");
            folders.SelectedIndex = 0;
            list.SelectedItem = list.Items.Cast<WallpaperProject>().Single(project => project.Id == scene.Id);
            await WaitAsync(() => window.WallpaperPreviewImage.Source is not null, "load a categorized scene");
            AppThemeService.SetMode(AppThemeMode.Night);
            await CaptureAsync(window, screenshots, "scene-zh-night-categorized", minimum: false);
            window.WallpaperSearchBox.Text = "rain";
            Require(list.Items.Count == 1 && ((WallpaperProject)list.Items[0]).WorkshopId == "990000123",
                "按标题搜索合成项目，识别创意工坊 ID");
            list.SelectedIndex = 0;
            Require(window.WallpaperPreviewImage.Source is null && window.WallpaperWorkshopText.Text.Contains("990000123"),
                "缺封面的项目不沿用前一个项目的封面");
            window.WallpaperSearchBox.Text = "990000123";
            Require(list.Items.Count == 1 && ((WallpaperProject)list.Items[0]).Type == "web", "按创意工坊 ID 搜索");
            window.WallpaperSearchBox.Clear();
            var video = list.Items.Cast<WallpaperProject>().Single(project => project.Type == "video");
            list.SelectedItem = video;
            await WaitAsync(() => window.WallpaperPreviewImage.Source is not null, "decode video project poster");
            AppLocalization.SetLanguage(AppLanguage.English);
            await CaptureAsync(window, screenshots, "video-en-night-minimum", minimum: true);
            await CaptureAsync(window, screenshots, "video-en-night", minimum: false);
            AppThemeService.SetMenuLayout(AppMenuLayout.Compact);
            await CaptureAsync(window, screenshots, "video-en-compact", minimum: true);
            AppThemeService.SetMenuLayout(AppMenuLayout.MultiMenu);
            Require(window.WallpaperTitle.Text == video.Title && window.WallpaperEntryText.Text == "loop.mp4" &&
                    window.SkinList.SelectedItem == selected && window.SearchBox.Text == "Moon",
                "英文和深色主题保留用户标题、入口名与原皮肤选择");
            window.SkinLibraryTab.IsChecked = true;
            await WaitAsync(() => window.MainContentGrid.IsVisible && window.SelectedName.Text == "Moonlight", "return to skin library");
            Require(window.SkinList.Items.Count == 1 && window.LibraryFolderBox.Items.Count == 2 &&
                    preferences.Read().LastSelectedSkinId == "moon" && store.GetSkins().Count == 2,
                "未混入壁纸分类或皮肤文件，保持原搜索结果与启动偏好");
            window.Close();

            window = CreateWindow("restarted");
            window.Show();
            await WaitAsync(() => window.SelectedName.Text == "Moonlight", "restore skin selection after restart");
            window.WallpaperLibraryTab.IsChecked = true;
            await WaitAsync(() => window.WallpaperList.Items.Count == 3, "reload saved wallpaper catalog");
            window.WallpaperFolderBox.SelectedIndex = 2;
            Require(window.WallpaperFolderBox.Text.Contains("静海") && window.WallpaperList.Items.Count == 1 &&
                    ((WallpaperProject)window.WallpaperList.Items[0]).Id == scene.Id, "重启后目录、分类、归属全部保留");
            window.DeleteWallpaperFolder();
            window.WallpaperFolderBox.SelectedIndex = 1;
            Require(window.WallpaperFolderBox.Items.Count == 2 && window.WallpaperList.Items.Count == 3,
                "删除分类只将壁纸移回未分类");
            Require(runtimeCalls == 0 && original.SequenceEqual(Snapshot(projects)),
                "全程未连接或应用皮肤，原始项目文件、内容和修改时间保持不变");
        }
        finally
        {
            window.Close();
            AppLocalization.SetLanguage(previousLanguage);
            AppThemeService.SetMenuLayout(previousLayout);
            AppThemeService.SetMode(previousMode);
        }
    }

    private static async Task CaptureAsync(MainWindow window, string directory, string name, bool minimum)
    {
        window.Width = minimum ? 960 : 1240;
        window.Height = minimum ? 640 : 840;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        await Task.Delay(120);
        await Program.SaveWindowScreenshotAsync(window, Path.Combine(directory, $"{name}.png"));
        Require(Math.Abs(window.ActualWidth - window.Width) < 2 && Math.Abs(window.ActualHeight - window.Height) < 2,
            $"{name} 主窗口采用指定验收尺寸");
        Require(window.WallpaperLibraryPanel.IsVisible && window.WallpaperContentGrid.IsVisible &&
                !window.LibraryPanel.IsVisible && !window.MainContentGrid.IsVisible && !window.RuntimeControlsBorder.IsVisible &&
                !window.ApplyRuntimeButton.IsVisible && !window.SelectRuntimeTargetButton.IsVisible && !window.PreviewBrowser.IsVisible,
            "壁纸页隐藏皮肤操作、连接和动态预览");
        Rect Bounds(FrameworkElement control) => control.TransformToAncestor(window)
            .TransformBounds(new Rect(new Point(), control.RenderSize));
        var market = Bounds(window.MarketEntryButton);
        var scan = Bounds(window.WallpaperScanButton);
        var compact = AppThemeService.MenuLayout == AppMenuLayout.Compact;
        var version = Bounds(window.AppVersionLabel);
        var first = compact ? market : Bounds(window.TopSuggestionsButton);
        var account = Bounds(window.PersonalCenterEntryButton);
        var label = ((StackPanel)window.WallpaperScanButton.Content).Children.OfType<TextBlock>().Single();
        var expectedButton = AppLocalization.IsEnglish ? "Wallpaper Engine" : "壁纸引擎";
        var expectedTab = AppLocalization.IsEnglish ? "Wallpaper Engine" : "WE壁纸引擎";
        Require(label.Text == expectedButton && AutomationProperties.GetName(window.WallpaperScanButton) == expectedButton &&
                window.WallpaperLibraryTab.Content?.ToString() == expectedTab,
            $"{name} 顶栏按钮和第二个标签分别显示「{expectedButton}」与「{expectedTab}」");
        Require(window.AppMenuButton.IsVisible == compact && window.TopSettingsButton.IsVisible != compact &&
                window.TopSuggestionsButton.IsVisible != compact, "精简和多菜单模式均保留扫描入口");
        Require(scan.Left - market.Right >= 4 && account.Left - scan.Right >= 4 && Bounds(label).Right <= scan.Right - 2 &&
                Math.Abs(scan.Top - market.Top) < 2 && first.Left - version.Right >= 8,
            $"{name} 扫描入口紧邻市场右侧且不与顶栏重叠。版本 {version}，首按钮 {first}，市场 {market}，扫描 {scan}，账户 {account}");
        if (minimum)
        {
            Console.WriteLine($"{name} 顶栏间距，版本至首按钮 {first.Left - version.Right:0.##}，市场至壁纸引擎 {scan.Left - market.Right:0.##}，壁纸引擎至账户 {account.Left - scan.Right:0.##}。");
        }
        var area = new Rect(new Point(), window.RenderSize);
        area.Inflate(1, 1);
        foreach (var control in new FrameworkElement[]
        {
            window.WallpaperScanButton, compact ? window.AppMenuButton : window.TopSettingsButton,
            window.SkinLibraryTab, window.WallpaperLibraryTab,
            window.WallpaperFolderBox, window.WallpaperSearchBox, window.CreateWallpaperFolderButton,
            window.RenameWallpaperFolderButton, window.DeleteWallpaperFolderButton
        })
        {
            Require(control.IsVisible && control.ActualWidth > 0 && area.Contains(Bounds(control)),
                $"{name} 显示窗口内的 {control.Name}");
        }
        var notice = window.WallpaperReadOnlyNotice;
        var expected = AppLocalization.IsEnglish
            ? "You can identify and organize wallpapers here. Applying them is not supported yet."
            : "仅支持识别和分类，暂不支持应用。";
        Require(notice.Text == expected && notice.IsVisible && area.Contains(Bounds(notice)), $"{name} 只读提示随语言切换");
        if (window.WallpaperList.Items.Count != 0)
        {
            Require(window.WallpaperDetails.IsVisible && area.Contains(Bounds(window.WallpaperCategoryBox)) &&
                    Bounds(window.WallpaperPreviewImage).Height > 80 && area.Contains(Bounds(window.WallpaperPathText)) &&
                    Bounds(window.WallpaperTitle).Right <= Bounds(window.WallpaperCategoryBox).Left &&
                    window.WallpaperTypeText.Text == (AppLocalization.IsEnglish ? "Video" : "场景"),
                $"{name} 封面、分类、标题和本地化类型显示在各自区域");
        }
    }

    private static string[] Snapshot(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Order().Select(path => $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}")
        .ToArray();

    private static async Task WaitForVideoAsync(MainWindow window, bool resumed)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            if (window.PreviewBrowser.CoreWebView2 is { IsSuspended: false } browser &&
                await browser.ExecuteScriptAsync($$"""
                    (() => {
                      const video = window.frames[0]?.document.querySelector("video.skin-manager-image");
                      if (!video || video.paused || video.currentTime <= 0) return false;
                      if ({{JsonSerializer.Serialize(resumed)}}) return video === window.beforeSwitch && window.didPause;
                      window.beforeSwitch = video;
                      video.addEventListener("pause", () => window.didPause = true, { once: true });
                      return true;
                    })()
                    """) == "true") return;
            await Task.Delay(50);
        }
        throw new TimeoutException(resumed ? "切回皮肤库后原视频未暂停并恢复。" : "未开始播放普通视频皮肤。");
    }

    private static async Task WaitAsync(Func<bool> ready, string operation)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            if (ready()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Wallpaper test timed out while attempting to {operation}.");
    }

    private static void Require(bool passed, string operation)
    {
        if (!passed) throw new InvalidOperationException($"Wallpaper test failed. {operation}");
    }
}
