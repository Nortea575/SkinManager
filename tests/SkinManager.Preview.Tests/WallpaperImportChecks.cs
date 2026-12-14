using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class WallpaperImportChecks
{
    internal static async Task RunAsync(string testRoot)
    {
        var root = Directory.CreateDirectory(Path.Combine(testRoot, "we-import")).FullName;
        var projects = Directory.CreateDirectory(Path.Combine(root, "projects")).FullName;
        var captures = Directory.CreateDirectory(Path.Combine(Program.FindTestOutputDirectory(), "wallpapers")).FullName;
        var library = Directory.CreateDirectory(Path.Combine(root, "skins")).FullName;
        using var archive = new ZipArchive(typeof(WallpaperImportChecks).Assembly.GetManifestResourceStream(
            "SkinManager.Preview.Tests.Resources.Ayanami.zip")!);
        var poster = archive.Entries.Single(item => item.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4");

        foreach (var (title, type, file, id) in new[]
        {
            ("Alpine", "video", "mountain.mp4", "12001"),
            ("Breeze", "web", "index.html", "12002"),
            ("Cloud", "video", "missing.mp4", "12003"),
            ("Daylight", "video", "loop.mp4", "12004"),
            ("Engine", "application", "app.exe", "12005"),
            ("Fog", "video", "loop.mp4", "12006")
        })
        {
            var dir = Directory.CreateDirectory(Path.Combine(projects, title)).FullName;
            File.WriteAllBytes(Path.Combine(dir, "project.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                title, type, file, workshopid = id, preview = "poster.png", contentrating = "Everyone"
            }));
            poster.ExtractToFile(Path.Combine(dir, "poster.png"));
            if (type == "video" && title != "Cloud") File.Copy(fixture, Path.Combine(dir, file));
            if (type == "web")
            {
                File.WriteAllText(Path.Combine(dir, file), "<script>throw new Error('project script')</script>");
                poster.ExtractToFile(Path.Combine(dir, "first.png"));
                poster.ExtractToFile(Path.Combine(dir, "second.png"));
            }
        }
        var folder = new SkinLibraryFolder(Guid.NewGuid(), "Favorites");
        var old = new SkinFolderStore(Path.Combine(library, ".wallpaper-folders.json"));
        var alpine = WallpaperScanner.LoadProject(Path.Combine(projects, "Alpine", "project.json"));
        old.MoveSkin(alpine.Id, old.Create("Mountains").Id);
        var sources = new SkinSourceStore(library);
        var results = new List<WallpaperImportResult>();
        Action? onSaved = null;
        var previousLanguage = AppLocalization.Preference;
        var previousTheme = AppThemeService.Mode;
        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        AppThemeService.SetMode(AppThemeMode.Day);
        var window = CreateWindow();
        try
        {
            await CheckPrivacyAndLayersAsync(root, captures);
            window.Show();
            await WaitAsync(() => window.IsLoaded && !window.IsBusy && window.StatusMessage.Text.Length > 0);
            Require(window.EmptyPanel.IsVisible && !window.ImportButton.IsEnabled, "首次打开不自动扫描或导入");
            await window.ScanAsync([projects]);
            Require(window.ProjectList.Items.Count == 6 && window.ImportButton.IsEnabled, "扫描并展示六个项目");
            var rows = window.ProjectList.Items.Cast<WallpaperImportWindow.ProjectRow>().ToArray();
            await WaitAsync(() => window.Video.CoreWebView2 is not null && rows[0].Duration > 0 ||
                window.Video.Visibility == Visibility.Collapsed && window.PreviewHint.Text.Length > 0);
            Require(rows[0].Duration > 0, "视频预览没有返回时长。" + window.PreviewHint.Text);
            var playback = await window.Video.ExecuteScriptAsync(
                "(()=>{const v=document.querySelector('video');return v && v.muted && v.controls && v.videoWidth>0;})()");
            Require(playback == "true", "本地视频可预览且带静音播放控件");
            Require(rows[0].Asset?.Name == "mountain.mp4" && !rows[0].Required && rows[0].LegacyFolder == "Mountains",
                "合规视频默认直转且带入旧分类");
            if (WallpaperMediaService.CanTranscode)
            {
                window.Transcode.IsChecked = true;
                window.Transcode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                window.StartInput.Text = "0.2";
                window.EndInput.Text = "0.8";
                window.Resolution.SelectedIndex = 1;
                window.FrameRate.SelectedIndex = 1;
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                await Task.Delay(200);
                var loop = await window.Video.ExecuteScriptAsync("""
                    (() => {
                        const v = document.querySelector("video");
                        v.pause();
                        v.currentTime = .9;
                        v.dispatchEvent(new Event("timeupdate"));
                        return v.paused && Math.abs(v.currentTime - .2) < .02;
                    })()
                    """);
                Require(loop == "true" && window.ClipSettings.IsVisible && window.Estimate.Text.Contains("0.6"),
                    "截取区间、暂停和片段循环回到起点");
                await Program.SaveManagerWindowScreenshotAsync(window, window.Video, Path.Combine(captures, "import-video-zh.png"));
                window.IncludeSound.IsChecked = true;
                window.IncludeSound.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                window.SeparateSound.IsChecked = true;
                window.SeparateSound.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Require(rows[0].SeparateAudio && window.SeparateSound.IsVisible && window.SoundNote.Text.Contains("3.1.0"),
                    "整曲循环选项和兼容性提示");
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                await Program.SaveManagerWindowScreenshotAsync(window, window.Video, Path.Combine(captures, "import-song-zh.png"));
                window.IncludeSound.IsChecked = false;
                window.IncludeSound.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Require(!window.SeparateSound.IsVisible, "关闭音频后隐藏整曲循环");
                window.Transcode.IsChecked = false;
                window.Transcode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            window.TypeFilter.SelectedIndex = 3;
            Require(window.ProjectList.Items.Count == 1 && !window.ImportButton.IsEnabled && window.AssetPicker.Items.Count == 3,
                "网页保留全部提取项，默认不运行项目");
            Require(window.ComposeControls.IsVisible && !window.AssetPicker.IsVisible && window.TrustProject.IsChecked == true &&
                    rows[1].Render is null && window.ModePicker.SelectedIndex == 0, "打开时默认勾选信任，未点击合成时仍不执行项目");
            await WaitAsync(() => window.Still.Source is not null);
            Require(window.MediaLine.Text.Contains("原项目预览") && rows[1].Render is null &&
                    !window.LayerPicker.IsVisible, "网页直接显示项目预览，无需执行项目或选择图层");
            window.TrustProject.IsChecked = false;
            window.TrustProject.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Require(!window.ComposeButton.IsEnabled, "取消信任后禁止合成");
            window.ModePicker.SelectedIndex = 1;
            window.AssetPicker.SelectedIndex = 1;
            await WaitAsync(() => rows[1].Asset?.Name == "second.png" && window.Still.Source is not null);
            Require(window.ImportButton.IsEnabled && window.Video.Visibility == Visibility.Collapsed, "可从网页选择本地图片");
            window.TypeFilter.SelectedIndex = 0;
            window.SearchBox.Text = "12003";
            Require(window.ProjectList.Items.Count == 1 && !window.ImportButton.IsEnabled && rows[2].Asset is null,
                "缺失入口不得自动改用封面");
            window.AssetPicker.SelectedIndex = 0;
            await WaitAsync(() => rows[2].Asset?.IsCover == true && window.ImportButton.IsEnabled);
            window.SearchBox.Clear();
            window.ProjectList.SelectedItem = rows[4];
            Require(!window.ImportButton.IsEnabled && !window.BrowseButton.IsEnabled, "应用程序不运行也不转换");
            window.ProjectList.SelectedItem = rows[1];
            await WaitAsync(() => window.Still.Source is not null);
            await CaptureAsync(window, captures, "import-zh");

            rows[0].Marked = rows[3].Marked = rows[5].Marked = true;
            window.ProjectList.SelectedItem = rows[0];
            File.Delete(Path.Combine(projects, "Daylight", "loop.mp4"));
            await window.ConvertAsync(false);
            Require(results.Select(r => r.Source.Project!.Title).SequenceEqual(["Alpine", "Fog"]) &&
                    results[0].LegacyFolderName == "Mountains" && results[0].FolderId is null &&
                    results[1].FolderId == folder.Id && rows[3].Failed && rows[3].Marked,
                "逐项保存，保留失败项，沿用原分类或当前分类，中途失败仍继续");
            Require(results[0].Draft.BuildPackage().ImageBytes!.SequenceEqual(File.ReadAllBytes(fixture)),
                "直转保留视频内容");
            window.ClearMarks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ProjectList.SelectedItem = rows[2];
            window.Folder.SelectedIndex = 1;
            await window.ConvertAsync(false);
            Require(results[^1].Source.ConversionMode == "cover" && results[^1].FolderId is null &&
                    results[^1].LegacyFolderName is null, "明确选择封面及未分类");
            window.ProjectList.SelectedItem = rows[1];
            window.MarkVisible.IsChecked = true;
            window.MarkVisible.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            onSaved = () => window.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ConvertAsync(false);
            onSaved = null;
            Require(results.Count == 4 && rows[1].Imported && rows[3].Marked && window.IsVisible &&
                    window.StatusMessage.Text.Contains("已取消转换"), "中断串行导入，保留已保存的项目");
            window.Close();

            AppLocalization.SetLanguage(AppLanguage.English);
            AppThemeService.SetMode(AppThemeMode.Night);
            window = CreateWindow();
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Show();
            await WaitAsync(() => !window.IsBusy && window.ProjectList.Items.Count == 6);
            Require(window.ImportButton.IsEnabled && window.ImportButton.Content?.ToString() == "Overwrite skin" &&
                    window.EditButton.IsEnabled && window.EditButton.Content?.ToString() == "Edit a copy",
                    "重开保留来源，可覆盖导入或编辑副本");
            window.StatusFilter.SelectedIndex = 5;
            Require(window.ProjectList.Items.Count == 1 &&
                    ((WallpaperImportWindow.ProjectRow)window.ProjectList.Items[0]).Project.Title == "Daylight",
                "仅有封面时已导入条目按导入状态显示");
            window.StatusFilter.SelectedIndex = 0;
            window.ProjectList.SelectedIndex = 1;
            await WaitAsync(() => window.Still.Source is not null);
            await CaptureAsync(window, captures, "import-en-minimum");
            if (WallpaperMediaService.CanTranscode)
            {
                window.ProjectList.SelectedIndex = 0;
                await WaitAsync(() => window.Video.CoreWebView2 is not null &&
                    ((WallpaperImportWindow.ProjectRow)window.ProjectList.SelectedItem).Duration > 0);
                window.Transcode.IsChecked = true;
                window.Transcode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                await Task.Delay(200);
                await Program.SaveManagerWindowScreenshotAsync(window, window.Video, Path.Combine(captures, "import-video-en-minimum.png"));
            }
            window.Close();

            var source = results[2].Source;
            window = CreateWindow(source);
            var reselect = window;
            var edit = reselect.Dispatcher.InvokeAsync(async () =>
            {
                await WaitAsync(() => reselect.IsLoaded && !reselect.IsBusy && reselect.EditButton.IsEnabled);
                await reselect.ConvertAsync(true);
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
            _ = edit.ContinueWith(_ => reselect.Dispatcher.InvokeAsync(reselect.Close), TaskContinuationOptions.OnlyOnFaulted);
            var confirmed = window.ShowDialog();
            await edit;
            Require(confirmed == true && window.EditResult?.Source.ConversionMode == "cover" &&
                    results.Count == 4, "重转选中上次显式选择的素材，仅返回编辑草稿");
            window = CreateWindow(results[0].Source with
            {
                VideoOptions = new WallpaperVideoOptions(.2, .6, 1280, 720, 24, IncludeAudio: true, SeparateAudio: true)
            });
            window.Show();
            await WaitAsync(() => !window.IsBusy && window.ClipSettings.IsVisible);
            Require(window.StartInput.Text == "0.2" && window.EndInput.Text == "0.8" &&
                    window.Resolution.SelectedIndex == 1 && window.FrameRate.SelectedIndex == 1 &&
                    window.IncludeSound.IsChecked == true && window.SeparateSound.IsChecked == true,
                "重新转换沿用上一版本的裁剪与压缩参数");
            if (!WallpaperMediaService.CanTranscode)
            {
                Require(!window.EditButton.IsEnabled && window.Transcode.IsEnabled, "没有转码程序时仍可取消压缩");
                window.Transcode.IsChecked = false;
                window.Transcode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Require(window.EditButton.IsEnabled, "取消压缩后恢复直转");
            }
        }
        finally
        {
            if (window.IsVisible) window.Close();
            AppLocalization.SetLanguage(previousLanguage);
            AppThemeService.SetMode(previousTheme);
        }

        WallpaperImportWindow CreateWindow(SkinSource? existing = null) =>
            new(library, sources, [folder], folder.Id, result =>
            {
                Require(Application.Current.Dispatcher.CheckAccess(), "在 UI 线程回调入库");
                sources.Set(result.Source);
                results.Add(result);
                onSaved?.Invoke();
                return Task.FromResult(true);
            }, existing?.Project, Path.Combine(root, "browser"), existing)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2400, Top = -2400,
                ShowInTaskbar = false, ShowActivated = false
            };
    }

    private static async Task CheckPrivacyAndLayersAsync(string root, string captures)
    {
        var library = Directory.CreateDirectory(Path.Combine(root, "rating-library")).FullName;
        var projects = Directory.CreateDirectory(Path.Combine(root, "rating-projects")).FullName;
        var sources = new SkinSourceStore(library);
        var gif = Path.Combine(AppContext.BaseDirectory, "fixtures", "images", "transparent-animation.gif");
        var manifest = Path.Combine(projects, "Preview", "project.json");
        foreach (var (title, rating) in new[] { ("Preview", "Everyone"), ("Limited", "Mature"), ("Other", (string?)null) })
        {
            var folder = Directory.CreateDirectory(Path.Combine(projects, title)).FullName;
            File.WriteAllBytes(Path.Combine(folder, "project.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                title, type = "scene", file = "scene.json", contentrating = rating, preview = "preview.gif"
            }));
            File.Copy(gif, Path.Combine(folder, "preview.gif"));
            File.WriteAllText(Path.Combine(folder, "scene.json"), """
                {"objects":[{"id":5,"name":"Sky","image":"sky.png"},{"id":7,"name":"Clock","text":"12:00"}]}
                """);
        }
        var prior = WallpaperScanner.LoadProject(Path.Combine(projects, "Limited", "project.json"));
        var catalog = Path.Combine(library, ".wallpaper-catalog.json");
        File.WriteAllBytes(catalog, JsonSerializer.SerializeToUtf8Bytes(new[] { prior with { Rating = WallpaperRating.Everyone } }));
        WallpaperImportWindow Create(WallpaperProject? initial = null) =>
            new(library, sources, [], null, _ => throw new Exception("Unexpected import"), initial, Path.Combine(root, "rating-profile"))
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000, Top = -3000,
                ShowInTaskbar = false, ShowActivated = false
            };
        var window = Create();
        try
        {
            window.Show();
            await WaitAsync(() => window.IsLoaded && !window.IsBusy && window.StatusMessage.Text.Length > 0);
            Require(window.ProjectList.Items.Count == 0 && !File.ReadAllText(catalog).Contains("Limited") &&
                window.Video.CoreWebView2 is null && window.Still.Source is null, "旧缓存及过期分级不能抢先显示项目或封面");
            await window.ScanAsync([projects]);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            Require(window.ProjectList.Items.Count == 1 && window.LayerPicker.IsVisible &&
                window.ComposeControls.IsVisible && !window.ImportButton.IsEnabled,
                $"默认只扫描大众级，不把预览当作合成结果。{window.ProjectList.Items.Count} 项，图层 {window.LayerPicker.IsVisible}，合成 {window.ComposeControls.IsVisible}，导入 {window.ImportButton.IsEnabled}。{window.StatusMessage.Text}");
            await WaitAsync(() => window.Video.CoreWebView2 != null && window.Video.IsVisible);
            var loaded = false;
            for (var i = 0; i < 80 && !loaded; i++)
            {
                loaded = await window.Video.ExecuteScriptAsync("document.querySelector('img')?.naturalWidth > 0") == "true";
                if (!loaded) await Task.Delay(75);
            }
            Require(loaded && window.MediaLine.Text.Contains("原项目预览"), "浏览器直接加载 GIF 动图，不运行项目脚本");
            await Program.SaveManagerWindowScreenshotAsync(window, window.Video, Path.Combine(captures, "scene-preview-zh.png"));
            var before = File.ReadAllBytes(manifest);
            window.LayerPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => window.OwnedWindows.OfType<WallpaperLayersWindow>().Any());
            var picker = window.OwnedWindows.OfType<WallpaperLayersWindow>().Single();
            picker.SelectClocks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(170);
            await Program.SaveWindowScreenshotAsync(picker, Path.Combine(captures, "layers-zh.png"));
            picker.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => !window.IsBusy);
            Require(((WallpaperImportWindow.ProjectRow)window.ProjectList.SelectedItem).HiddenLayers == "7" &&
                File.ReadAllBytes(manifest).SequenceEqual(before), "时钟选择保存在合成设置中，原项目不变");
            window.ScanUnrated.IsChecked = true;
            window.ScanUnrated.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await WaitAsync(() => !window.IsBusy && window.ProjectList.Items.Count == 2);
            window.ScanRestricted.IsChecked = true;
            window.ScanRestricted.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await WaitAsync(() => !window.IsBusy && window.ProjectList.Items.Count == 3);
            window.ProjectList.SelectedIndex = 0;
            Require(window.ProjectTitle.Text == "Limited", "主动打开非大众分级后才可查看");
            window.ScanRestricted.IsChecked = false;
            window.ScanRestricted.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Require(window.ProjectTitle.Text != "Limited" && window.ProjectList.Items.Count == 2 &&
                !File.ReadAllText(catalog).Contains("Limited"), "关闭后立即隐藏项目并清除缓存");
        }
        finally { window.Close(); }
        window = Create(prior);
        try
        {
            window.Show();
            await WaitAsync(() => window.IsLoaded && !window.IsBusy && window.RevealProject.IsVisible);
            Require(window.ProjectList.Items.Count == 0 && !window.Details.IsVisible && window.Video.CoreWebView2 is null,
                "从旧来源重新转换仍需单次授权");
            window.RevealProject.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => !window.IsBusy && window.ProjectList.Items.Count == 1 && window.Video.IsVisible);
            Require(window.ProjectTitle.Text == "Limited", "仅本次查看该项目");
        }
        finally { window.Close(); }
    }

    private static async Task CaptureAsync(WallpaperImportWindow window, string captures, string name)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        await Task.Delay(180);
        var bounds = new Rect(new Point(), window.RenderSize);
        foreach (var control in new FrameworkElement[] { window.SteamScan, window.SearchBox, window.ProjectList,
            window.AssetPicker, window.ImportButton, window.EditButton, window.Folder, window.StatusMessage })
        {
            var position = control.TransformToAncestor(window).TransformBounds(new Rect(new Point(), control.RenderSize));
            Require(control.IsVisible && control.ActualWidth > 0 && bounds.Contains(position), $"{name} {control.Name}");
        }
        await Program.SaveWindowScreenshotAsync(window, Path.Combine(captures, name + ".png"));
    }

    private static async Task WaitAsync(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        for (var i = 0; i < 220; i++)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"Wallpaper import state transition timed out. {expression}");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException($"Wallpaper import check: {description}");
    }
}
