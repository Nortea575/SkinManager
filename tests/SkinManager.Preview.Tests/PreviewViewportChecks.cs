using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class PreviewViewportChecks
{
    public static async Task RunAsync(string testRoot)
    {
        var basePackage = App.ReadEmbeddedBasePackage();
        var browser = new WebView2 { Width = 632, Height = 130 };
        var window = new Window
        {
            Content = browser,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false
        };

        using var renderer = new ThemePreviewRenderer(browser, Path.Combine(testRoot, "fixed-viewport-browser"), basePackage);
        window.Show();
        try
        {
            Require(await renderer.DisplayBaseAsync(new PreviewOptions("home", "light")), "加载原版首页");
            var small = await WaitForFitAsync(browser);
            await VerifySceneAsync(renderer, "home");
            var dpi = VisualTreeHelper.GetDpi(browser);
            Require(Math.Abs(small.DevicePixelRatio - dpi.DpiScaleX) < 0.01, "实际 WebView2 DPI 对应 WPF 当前显示器");
            await VerifyRasterBoundsAsync(browser, renderer, small);

            browser.Width = 912;
            browser.Height = 324;
            window.UpdateLayout();
            var large = await WaitForFitAsync(browser);
            Require(large.Height > small.Height + 150, "扩大外框时实际画面等比放大");
            await VerifySceneAsync(renderer, "home");

            Require(await renderer.DisplayBaseAsync(new PreviewOptions("conversation", "dark", SidebarVisible: false)),
                "加载关闭侧栏后的深色原版对话");
            await VerifySceneAsync(renderer, "task");
            await WaitForFitAsync(browser);

            window.Activate();
            await browser.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.bringToFront", "{}");
            await BackgroundDragChecks.RunAsync(browser, renderer);
            await VerifyComponentClickAsync(browser, renderer);
            await VerifyEmulatedDpiAsync(browser, large);
            Console.WriteLine($"通过：预览固定画布为 1280 × 800；实际 DPI 比例 {dpi.DpiScaleX:0.##}；外框 {small.HostWidth:0} × {small.HostHeight:0} 和 {large.HostWidth:0} × {large.HostHeight:0}");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    internal static async Task<CanvasGeometry> ReadGeometryAsync(WebView2 browser)
    {
        var json = await browser.CoreWebView2.ExecuteScriptAsync($$"""
            (() => {
              const frame = document.querySelector('iframe[name="{{PreviewDocumentBuilder.FrameName}}"]');
              const rect = frame?.getBoundingClientRect();
              return rect && {
                X: rect.x, Y: rect.y, Width: rect.width, Height: rect.height,
                HostWidth: innerWidth, HostHeight: innerHeight, DevicePixelRatio: devicePixelRatio,
                CanvasWidth: frame.contentWindow.innerWidth, CanvasHeight: frame.contentWindow.innerHeight,
              };
            })()
            """);
        return JsonSerializer.Deserialize<CanvasGeometry>(json);
    }

    internal static async Task<CanvasGeometry> WaitForFitAsync(WebView2 browser)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var geometry = await ReadGeometryAsync(browser);
            var scale = Math.Min(geometry.HostWidth / PreviewDocumentBuilder.CanvasWidth,
                geometry.HostHeight / PreviewDocumentBuilder.CanvasHeight);
            if (geometry.CanvasWidth == PreviewDocumentBuilder.CanvasWidth && geometry.CanvasHeight == PreviewDocumentBuilder.CanvasHeight &&
                Math.Abs(geometry.HostWidth - browser.ActualWidth) < 2 && Math.Abs(geometry.HostHeight - browser.ActualHeight) < 2 &&
                Math.Abs(geometry.Width - PreviewDocumentBuilder.CanvasWidth * scale) < 1 &&
                Math.Abs(geometry.Height - PreviewDocumentBuilder.CanvasHeight * scale) < 1 &&
                Math.Abs(2 * geometry.X + geometry.Width - geometry.HostWidth) < 1 &&
                Math.Abs(2 * geometry.Y + geometry.Height - geometry.HostHeight) < 1)
            {
                return geometry;
            }

            await Task.Delay(25, timeout.Token);
        }
    }

    private static async Task VerifySceneAsync(ThemePreviewRenderer renderer, string scene)
    {
        var json = await renderer.ExecuteScriptAsync($$"""
            (() => {
              const composer = document.querySelector('[data-skin-part="composer"]').getBoundingClientRect();
              return document.documentElement.dataset.fixturePage === '{{scene}}' &&
                composer.top > 0 && composer.bottom <= innerHeight && composer.right <= innerWidth;
            })()
            """);
        Require(json == "true", $"{scene} 输入区全部显示在逻辑画布内");
    }

    private static async Task VerifyRasterBoundsAsync(WebView2 browser, ThemePreviewRenderer renderer, CanvasGeometry geometry)
    {
        await renderer.ExecuteScriptAsync("""
            (() => {
              for (const x of [16, innerWidth - 48]) {
                for (const y of [16, innerHeight - 48]) {
                  const square = document.createElement('div');
                  square.style.cssText = `position:fixed;left:${x}px;top:${y}px;width:32px;height:32px;z-index:2147483647;background:#f20af1`;
                  document.body.appendChild(square);
                }
              }
            })()
            """);
        await WaitForRenderedFrameAsync(browser);
        await using var stream = new MemoryStream();
        await renderer.CapturePreviewAsync(stream);
        stream.Position = 0;
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var raster = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var dpi = VisualTreeHelper.GetDpi(browser);
        Require(Math.Abs(raster.PixelWidth - browser.ActualWidth * dpi.DpiScaleX) < 2 &&
                Math.Abs(raster.PixelHeight - browser.ActualHeight * dpi.DpiScaleY) < 2,
            "浏览器栅格尺寸按系统 DPI 映射");
        foreach (var x in new[] { 32d, geometry.CanvasWidth - 32 })
        {
            foreach (var y in new[] { 32d, geometry.CanvasHeight - 32 })
            {
                var point = geometry.ToHostPoint(x, y);
                var sampleX = (int)Math.Floor(point.X * raster.PixelWidth / geometry.HostWidth);
                var sampleY = (int)Math.Floor(point.Y * raster.PixelHeight / geometry.HostHeight);
                var color = new byte[4];
                raster.CopyPixels(new Int32Rect(sampleX, sampleY, 1, 1), color, 4, 0);
                Require(color[0] == 241 && color[1] == 10 && color[2] == 242 && color[3] == 255,
                    $"缩小后截图能采到逻辑画布角落 {x:0}/{y:0} 的标记");
            }
        }
    }

    internal static Task<string> WaitForRenderedFrameAsync(WebView2 browser) =>
        browser.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            """{"expression":"new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))","awaitPromise":true}""");

    internal static void SendWindowPointer(WebView2 browser, string type, Point point, int buttons)
    {
        var screen = browser.PointToScreen(point);
        var pixel = new PixelPoint((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
        var window = new WindowInteropHelper(Window.GetWindow(browser)).Handle;
        var target = WindowFromPoint(pixel);
        if (target == 0 || GetAncestor(target, 2) != window)
        {
            throw new InvalidOperationException("预览点位没有落在当前隔离测试窗口中。");
        }

        ScreenToClient(target, ref pixel);
        var message = type switch
        {
            "mouseMoved" => 0x0200u,
            "mousePressed" => 0x0201u,
            "mouseReleased" => 0x0202u,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        var coordinates = (nint)(((pixel.Y & 0xffff) << 16) | (pixel.X & 0xffff));
        _ = SendMessage(target, message, buttons, coordinates);
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct PixelPoint(int X, int Y);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PixelPoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint window, ref PixelPoint point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    private static async Task VerifyComponentClickAsync(WebView2 browser, ThemePreviewRenderer renderer)
    {
        var geometry = await ReadGeometryAsync(browser);
        const string buttonState = """
            (() => {
              const button = document.querySelector('[data-skin-part="button.primary"]:disabled');
              if (!button) return null;
              const style = getComputedStyle(button);
              return [style.backgroundColor, style.color, style.opacity, style.borderRadius];
            })()
            """;
        var disabled = await renderer.ExecuteScriptAsync(buttonState);
        Require(disabled != "null", "空输入框的发送按钮处于禁用状态");
        await renderer.SetComponentSelectionModeAsync(true);
        await ClickAsync("composer.editor", "composer");
        await ClickAsync("button.primary", "button.primary");
        await ClickAsync("button.primary", "button.primary", -11);
        Require(await renderer.ExecuteScriptAsync(buttonState) == disabled &&
                await renderer.ExecuteScriptAsync("""!!document.querySelector('button:disabled[data-skin-editor-picked="true"]')""") == "true",
            "点选发送图标与按钮边缘都能高亮主按钮并保留原有禁用外观");
        await renderer.SetComponentSelectionModeAsync(false);
        Require(await renderer.ExecuteScriptAsync(buttonState) == disabled &&
                await renderer.ExecuteScriptAsync("!document.querySelector('[data-skin-editor-picked]')") == "true",
            "退出点选后清除高亮，不改变发送按钮状态");

        async Task ClickAsync(string part, string expected, int xOffset = 0)
        {
            var center = JsonSerializer.Deserialize<double[]>(await renderer.ExecuteScriptAsync($$"""
                (() => {
                  const rect = document.querySelector('[data-skin-part="{{part}}"]').getBoundingClientRect();
                  return [rect.x + rect.width / 2, rect.y + rect.height / 2];
                })()
                """))!;
            var point = geometry.ToHostPoint(center[0] + xOffset, center[1]);
            var picked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            renderer.ComponentSelected += OnComponentSelected;
            try
            {
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                {
                    await browser.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
                    {
                        type,
                        x = point.X,
                        y = point.Y,
                        button = "left",
                        clickCount = 1
                    }));
                }

                Require(await picked.Task.WaitAsync(TimeSpan.FromSeconds(5)) == expected, $"缩放后命中 {part} 并向宿主报告 {expected}");
            }
            finally
            {
                renderer.ComponentSelected -= OnComponentSelected;
            }

            void OnComponentSelected(object? sender, PreviewComponentSelectedEventArgs args) => picked.TrySetResult(args.ComponentId);
        }
    }

    private static async Task VerifyEmulatedDpiAsync(WebView2 browser, CanvasGeometry available)
    {
        var core = browser.CoreWebView2;
        try
        {
            foreach (var deviceScaleFactor in new[] { 1.0, 1.5, 2.0 })
            {
                await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", JsonSerializer.Serialize(new
                {
                    width = 0,
                    height = 0,
                    deviceScaleFactor,
                    mobile = false
                }));
                var geometry = await WaitForFitAsync(browser);
                Require(Math.Abs(geometry.DevicePixelRatio - deviceScaleFactor) < 0.01 &&
                        Math.Abs(geometry.Width - available.Width) < 1 && Math.Abs(geometry.Height - available.Height) < 1,
                    $"模拟浏览器 DPR {deviceScaleFactor:0.##} 后保持同一 CSS 画布和等比缩放");
            }
        }
        finally
        {
            await core.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"固定预览画布：{message}。");
        }
    }

    internal readonly record struct CanvasGeometry(
        double X, double Y, double Width, double Height,
        double HostWidth, double HostHeight, double DevicePixelRatio,
        double CanvasWidth, double CanvasHeight)
    {
        public Point ToHostPoint(double x, double y) => new(X + x * Width / CanvasWidth, Y + y * Height / CanvasHeight);
    }
}
