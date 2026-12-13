using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;
using Screen = System.Windows.Forms.Screen;

namespace SkinManager.Preview.Tests;

internal static class FullscreenPreviewChecks
{
    public static async Task RunAsync(string testRoot, SkinPackage package)
    {
        var store = new SkinStore(Path.Combine(testRoot, "skins"));
        store.Initialize();
        store.Save(package, replaceExisting: false);

        var screenshots = Path.Combine(Program.FindTestOutputDirectory(), "fullscreen");
        Directory.CreateDirectory(screenshots);
        var window = new MainWindow(store, App.ReadEmbeddedBasePackage(),
            previewProfileDirectory: Path.Combine(testRoot, "browser"), readRuntimeStatusOnLoad: false,
            editorClosePrompt: _ => MessageBoxResult.No)
        {
            ShowInTaskbar = false,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 32,
            Top = 32,
            Width = 960,
            Height = 640
        };

        try
        {
            window.Show();
            var browser = Find<WebView2>(window, "PreviewBrowser");
            await WaitAsync(() => browser.CoreWebView2 is not null && browser.IsVisible, "打开隔离的库预览");
            var renderer = ReadField<ThemePreviewRenderer>(window, "_previewRenderer");
            var toggle = Find<Button>(window, "PreviewFullscreenButton");
            var handle = new WindowInteropHelper(window).Handle;
            var previewStatus = Find<TextBlock>(window, "PreviewStatus");
            await WaitAsync(() => !previewStatus.IsVisible, "加载默认首页后收起状态提示");
            var home = await PreviewViewportChecks.WaitForFitAsync(browser);
            Click(toggle);
            await WaitAsync(() => browser.ActualHeight > home.HostHeight + 100, "放大全屏首页");
            await PreviewViewportChecks.WaitForFitAsync(browser);
            await Program.SaveManagerWindowScreenshotAsync(window, browser, Path.Combine(screenshots, "skin-preview-fullscreen-home.png"));
            Click(toggle);
            await WaitAsync(() => browser.ActualHeight < home.HostHeight + 2, "恢复首页内嵌布局");

            var appearance = Find<ComboBox>(window, "PreviewAppearanceBox");
            var scene = Find<ComboBox>(window, "PreviewSceneBox");
            var sidebar = Find<CheckBox>(window, "PreviewSidebarCheckBox");
            appearance.SelectedIndex = 2;
            scene.SelectedIndex = 1;
            sidebar.IsChecked = false;
            var displayGate = ReadField<SemaphoreSlim>(window, "_previewDisplayGate");
            await displayGate.WaitAsync();
            displayGate.Release();
            await WaitAsync(async () => await renderer.ExecuteScriptAsync(
                "document.documentElement.dataset.fixturePage === 'task'") == "true", "预览离线对话场景");
            await WaitAsync(() => !previewStatus.IsVisible, "等待库预览更新提示收起");

            var embedded = await PreviewViewportChecks.WaitForFitAsync(browser);
            var normalBounds = ReadWindowBounds(handle);
            var originalWindowStyle = window.WindowStyle;
            var originalResizeMode = window.ResizeMode;
            var originalDocument = browser.Source;
            var monitor = Screen.FromHandle(handle);
            await Program.SaveManagerWindowScreenshotAsync(window, browser, Path.Combine(screenshots, "skin-preview-embedded.png"));
            Click(toggle);
            await WaitAsync(() => browser.ActualHeight > embedded.HostHeight + 100 &&
                !Find<Border>(window, "LibraryBorder").IsVisible, "管理器完成全屏布局");
            var fullscreen = await PreviewViewportChecks.WaitForFitAsync(browser);
            Require(window.IsPreviewFullscreen && window.WindowStyle == WindowStyle.None &&
                ReadWindowBounds(handle) == monitor.Bounds && toggle.Content?.ToString() == "退出全屏", "无边框窗口覆盖当前显示器");
            Require(!Find<Border>(window, "LibraryBorder").IsVisible && !Find<Border>(window, "RuntimeControlsBorder").IsVisible &&
                !Find<Button>(window, "PreviewPowerButton").IsVisible, "全屏模式折叠管理器操作区");
            Require(fullscreen.Height > embedded.Height + 100 && fullscreen.CanvasWidth == embedded.CanvasWidth &&
                fullscreen.CanvasHeight == embedded.CanvasHeight, $"画布等比扩大（{embedded.Height:0} → {fullscreen.Height:0} DIP）");
            Require(browser.Source == originalDocument && ReferenceEquals(browser, Find<WebView2>(window, "PreviewBrowser")) &&
                ReferenceEquals(renderer, ReadField<ThemePreviewRenderer>(window, "_previewRenderer")), "复用原 WebView2、渲染器与当前预览文档");
            var dpi = VisualTreeHelper.GetDpi(browser).DpiScaleX;
            Require(Math.Abs(fullscreen.DevicePixelRatio - dpi) < 0.01, "全屏浏览器与 WPF 使用同一显示 DPI");
            await Program.SaveManagerWindowScreenshotAsync(window, browser, Path.Combine(screenshots, "skin-preview-fullscreen.png"));

            window.Activate();
            browser.Focus();
            var point = fullscreen.ToHostPoint(710, 225);
            PreviewViewportChecks.SendWindowPointer(browser, "mousePressed", point, 1);
            PreviewViewportChecks.SendWindowPointer(browser, "mouseReleased", point, 0);
            await WaitAsync(async () => GetForegroundWindow() == handle &&
                await renderer.ExecuteScriptAsync("document.hasFocus()") == "true", "让隔离预览 WebView2 取得真实键盘焦点");
            System.Windows.Forms.SendKeys.SendWait("{ESC}");
            await WaitAsync(() => !window.IsPreviewFullscreen && Keyboard.FocusedElement == toggle, "在浏览器内按 Esc 恢复窗口与入口焦点");
            Require(window.WindowState == WindowState.Normal && ReadWindowBounds(handle) == normalBounds &&
                window.WindowStyle == originalWindowStyle && window.ResizeMode == originalResizeMode &&
                appearance.SelectedIndex == 2 && scene.SelectedIndex == 1 && sidebar.IsChecked == false &&
                browser.Source == originalDocument, "退出全屏恢复普通窗口和所选预览选项");

            window.WindowState = WindowState.Maximized;
            await WaitAsync(() => window.WindowState == WindowState.Maximized, "最大化管理器");
            var maximizedBounds = ReadWindowBounds(handle);
            Click(toggle);
            await WaitAsync(() => window.IsPreviewFullscreen, "从最大化管理器进入全屏");
            Click(toggle);
            await WaitAsync(() => window.WindowState == WindowState.Maximized && Keyboard.FocusedElement == toggle,
                "使用原生按钮退出并恢复最大化与焦点");
            Require(ReadWindowBounds(handle) == maximizedBounds, "恢复精确的最大化窗口位置");
            window.WindowState = WindowState.Normal;
            Require(ReadWindowBounds(handle) == normalBounds, "恢复最大化后的普通窗口位置");

            foreach (var otherMonitor in Screen.AllScreens.Where(screen => screen.DeviceName != monitor.DeviceName))
            {
                var workArea = otherMonitor.WorkingArea;
                const uint keepSizeAndZOrder = 0x0001 | 0x0004;
                Require(SetWindowPos(handle, 0, workArea.Left + 24, workArea.Top + 24, 0, 0, keepSizeAndZOrder), "将验收窗口移到其他显示器");
                await WaitAsync(() => Screen.FromHandle(handle).DeviceName == otherMonitor.DeviceName, "等待窗口切换显示器");
                var otherNormalBounds = ReadWindowBounds(handle);
                Click(toggle);
                await WaitAsync(() => window.IsPreviewFullscreen && ReadWindowBounds(handle) == otherMonitor.Bounds, "在选择的显示器上全屏");
                var otherFullscreen = await PreviewViewportChecks.WaitForFitAsync(browser);
                var otherDpi = VisualTreeHelper.GetDpi(browser).DpiScaleX;
                Require(Math.Abs(otherFullscreen.DevicePixelRatio - otherDpi) < 0.01 &&
                    Math.Abs(otherFullscreen.HostWidth * otherDpi - otherMonitor.Bounds.Width) <= 4,
                    $"其他显示器全屏的浏览器栅格与物理像素边界一致（{otherDpi:P0}）");
                Click(toggle);
                await WaitAsync(() => !window.IsPreviewFullscreen && ReadWindowBounds(handle) == otherNormalBounds, "恢复其他显示器上的窗口位置");
                Console.WriteLine($"通过：显示器 {otherMonitor.Bounds}、DPI {otherDpi:P0} 的全屏和窗口恢复。");
            }

            var originalButton = Find<Button>(window, "OriginalButton");
            var originalImage = Find<Image>(window, "OriginalImageSource");
            Click(originalButton);
            await WaitAsync(() => originalImage.IsVisible && originalImage.Source is not null, "静态原图已可见");
            var image = originalImage.Source;
            Click(toggle);
            Require(window.IsPreviewFullscreen && originalImage.IsVisible && ReferenceEquals(originalImage.Source, image),
                "静态原图复用同一个图层和位图");
            Click(toggle);
            Require(originalImage.IsVisible && ReferenceEquals(originalImage.Source, image), "退出全屏保留当前原图");
            Click(originalButton);
            await WaitAsync(() => !originalImage.IsVisible && browser.IsVisible, "从静态原图返回对话预览");

            Click(Find<Button>(window, "EditSkinButton"));
            var editor = Find<SkinEditorView>(window, "SkinEditor");
            await WaitAsync(() => editor.IsVisible && Find<TextBlock>(window, "PreviewStatus").Text.StartsWith("预览草稿"), "打开编辑器草稿");
            Find<TextBox>(editor, "NameInput").Text = "全屏草稿验收";
            editor.SelectComponent("composer");
            scene.SelectedIndex = 1;
            await WaitAsync(async () => editor.IsDirty && editor.SelectedCanvasComponent == "composer" &&
                renderer.CurrentResolvedSkin?.Scene == SkinScene.Conversation &&
                await renderer.ExecuteScriptAsync("window.__SKIN_MANAGER_COMPONENT_PICKER__?.enabled === true") == "true", "编辑未保存草稿并选择组件与场景");
            var draft = editor.Draft;
            var manifest = draft.Manifest.ToJsonString();
            Click(toggle);
            await PreviewViewportChecks.WaitForFitAsync(browser);
            Require(window.IsPreviewFullscreen && !editor.IsVisible && editor.IsDirty && scene.SelectedIndex == 1 &&
                await renderer.ExecuteScriptAsync("window.__SKIN_MANAGER_COMPONENT_PICKER__?.enabled === true") == "true",
                "编辑器全屏使用原有草稿画布与组件选择通路");
            await Program.SaveManagerWindowScreenshotAsync(window, browser, Path.Combine(screenshots, "draft-preview-fullscreen.png"));
            Click(toggle);
            Require(editor.IsVisible && ReferenceEquals(editor.Draft, draft) && editor.Draft.Manifest.ToJsonString() == manifest &&
                editor.IsDirty && editor.SelectedCanvasComponent == "composer" && scene.SelectedIndex == 1,
                "退出全屏恢复编辑器和未保存草稿、场景与组件选中");

            Console.WriteLine($"全屏绘制验证：视口 {embedded.HostWidth:0}×{embedded.HostHeight:0} → {fullscreen.HostWidth:0}×{fullscreen.HostHeight:0} DIP，当前屏 {monitor.Bounds.Width}×{monitor.Bounds.Height} 像素，DPI {dpi:P0}，屏幕数 {Screen.AllScreens.Length}");
        }
        finally
        {
            window.Close();
        }

        var animation = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "images", "transparent-animation.gif"));
        await VerifyAnimatedOriginalAsync(testRoot, "GIF", GifBackgroundChecks.CreatePackage(animation, "#18202A"),
            "document.getElementById('skin-manager-original-image')?.naturalWidth === 16");
        var video = SkinCreation.Create("fullscreen-video", "Fullscreen video");
        video.SetBackgroundImage(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4")), "loop.mp4");
        await VerifyAnimatedOriginalAsync(testRoot, "MP4", video.BuildPackage(),
            "document.getElementById('skin-manager-original-image')?.videoWidth === 160 && !document.querySelector('video').paused");
        Console.WriteLine("通过：全屏预览窗口与键盘还原、静态原图、草稿、GIF 与 MP4 播放。");
    }

    private static async Task VerifyAnimatedOriginalAsync(string testRoot, string format, SkinPackage package, string ready)
    {
        var store = new SkinStore(Path.Combine(testRoot, $"{format}-skins"));
        store.Initialize();
        store.Save(package, replaceExisting: false);
        var window = new MainWindow(store, App.ReadEmbeddedBasePackage(),
            previewProfileDirectory: Path.Combine(testRoot, $"{format}-browser"), readRuntimeStatusOnLoad: false)
        {
            ShowInTaskbar = false,
            Topmost = true
        };
        try
        {
            window.Show();
            var browser = Find<WebView2>(window, "PreviewBrowser");
            var original = Find<Button>(window, "OriginalButton");
            await WaitAsync(() => browser.CoreWebView2 is not null && browser.IsVisible && original.IsEnabled, $"加载 {format} 的内嵌聊天预览");
            var renderer = ReadField<ThemePreviewRenderer>(window, "_previewRenderer");
            Click(original);
            await WaitAsync(async () => renderer.IsShowingOriginalImage && await renderer.ExecuteScriptAsync(ready) == "true",
                $"浏览器加载 {format} 原始素材");
            await renderer.ExecuteScriptAsync("window.originalMedia = document.getElementById('skin-manager-original-image')");
            var toggle = Find<Button>(window, "PreviewFullscreenButton");
            Click(toggle);
            await PreviewViewportChecks.WaitForFitAsync(browser);
            Require(window.IsPreviewFullscreen && renderer.IsShowingOriginalImage &&
                (await GifBackgroundChecks.CaptureAnimationAsync(renderer)).FrameChanged, $"{format} 在全屏浏览器持续播放");
            Click(toggle);
            Require(!window.IsPreviewFullscreen && renderer.IsShowingOriginalImage && ReferenceEquals(browser, Find<WebView2>(window, "PreviewBrowser")) &&
                original.Content?.ToString() == "返回聊天预览" &&
                await renderer.ExecuteScriptAsync("window.originalMedia === document.getElementById('skin-manager-original-image')") == "true" &&
                await renderer.ExecuteScriptAsync(ready) == "true", $"退出全屏保留 {format} 原始素材与播放状态");
        }
        finally
        {
            window.Close();
        }
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"找不到全屏预览验收控件 {name}。");

    private static T ReadField<T>(MainWindow window, string name) where T : class =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window) as T
        ?? throw new InvalidOperationException($"找不到全屏预览验收状态 {name}。");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Task WaitAsync(Func<bool> predicate, string label) => WaitAsync(() => Task.FromResult(predicate()), label);

    private static async Task WaitAsync(Func<Task<bool>> predicate, string label)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await predicate())
        {
            try
            {
                await Task.Delay(25, timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw new TimeoutException($"全屏预览：{label}。");
            }
        }
    }

    private static void Require(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"全屏预览：{label}。");
        }
    }

    private static System.Drawing.Rectangle ReadWindowBounds(nint window)
    {
        Require(GetWindowRect(window, out var bounds), "读取窗口屏幕位置");
        return System.Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct WindowRect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WindowRect bounds);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
