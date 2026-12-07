using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class BackgroundDragChecks
{
    public static async Task RunAsync(WebView2 browser, ThemePreviewRenderer renderer)
    {
        var package = CreateContainPackage(400, 125);
        Assert(await renderer.DisplayPackageAsync(package, "light"), "加载包含横图背景的焦点测试皮肤");
        await VerifyDragAsync(browser, renderer, useWindowInput: false);
    }

    public static Task VerifyDraftDragAsync(WebView2 browser, ThemePreviewRenderer renderer) =>
        VerifyDragAsync(browser, renderer, useWindowInput: true);

    private static async Task VerifyDragAsync(WebView2 browser, ThemePreviewRenderer renderer, bool useWindowInput)
    {
        var core = browser.CoreWebView2;
        using var source = new MemoryStream(renderer.CurrentResolvedSkin?.Background?.ImageBytes ??
            throw new InvalidOperationException("测试皮肤的背景图片尚未进入预览。"));
        var image = BitmapFrame.Create(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var imageWidth = image.PixelWidth;
        var imageHeight = image.PixelHeight;

        var started = new TaskCompletionSource<PreviewBackgroundFocusEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var moved = new TaskCompletionSource<PreviewBackgroundFocusEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<PreviewBackgroundFocusEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var phases = new List<string>();
        var focusEvents = new List<string>();
        void OnBackgroundFocusChanged(object? sender, PreviewBackgroundFocusEventArgs args)
        {
            phases.Add(args.Phase);
            focusEvents.Add($"{args.Phase}({args.FocusX:F4},{args.FocusY:F4})");
            if (args.Phase == "begin")
            {
                started.TrySetResult(args);
            }
            else if (args.Phase == "move")
            {
                moved.TrySetResult(args);
            }
            else if (args.Phase == "end")
            {
                ended.TrySetResult(args);
            }
        }

        renderer.BackgroundFocusChanged += OnBackgroundFocusChanged;
        try
        {
            await renderer.ExecuteScriptAsync("""
                (() => {
                  const key = "__SKIN_MANAGER_BACKGROUND_DRAG_CHECKS__";
                  const records = [];
                  const handlers = {};
                  for (const type of ["pointerdown", "pointermove", "pointerup", "pointercancel", "lostpointercapture"]) {
                    handlers[type] = (event) => (type !== 'pointermove' || records.length < 24) && records.push({
                      type,
                      targetId: event.target?.id || "",
                      targetTag: event.target?.tagName || "",
                      pointerId: event.pointerId,
                      isPrimary: event.isPrimary,
                      button: event.button,
                      buttons: event.buttons,
                      x: event.clientX,
                      y: event.clientY,
                    });
                    window.addEventListener(type, handlers[type], true);
                  }
                  window[key] = { records, handlers };
                })();
                """);
            await renderer.SetBackgroundPositionModeAsync(true);
            await renderer.ExecuteScriptAsync("""
                (() => {
                  const mode = window["__SKIN_MANAGER_BACKGROUND_POSITION__"];
                  const measure = mode.measure;
                  mode.measure = async (...args) => {
                    await new Promise(resolve => setTimeout(resolve, 100));
                    return measure(...args);
                  };
                })();
                """);
            var layerResult = await renderer.ExecuteScriptAsync(
                "document.elementFromPoint(Math.floor(innerWidth / 2), Math.floor(innerHeight / 2))?.id || ''; ");
            var layerId = JsonSerializer.Deserialize<string>(layerResult);
            Assert(layerId == "skin-manager-background-position-layer",
                "elementFromPoint 命中透明焦点拖动层，而不是被其下方内容遮挡");

            var geometryJson = await renderer.ExecuteScriptAsync("""
                (() => {
                  const image = document.querySelector("#skin-manager-background .skin-manager-image");
                  if (!image) return { width: innerWidth, height: innerHeight, imageWidth: 0, imageHeight: 0, fit: "" };
                  const bounds = image.getBoundingClientRect();
                  return {
                    width: innerWidth,
                    height: innerHeight,
                    imageWidth: bounds.width,
                    imageHeight: bounds.height,
                    fit: getComputedStyle(image).backgroundSize,
                  };
                })();
                """);
            var geometry = JsonDocument.Parse(geometryJson);
            var viewportImageWidth = geometry.RootElement.GetProperty("imageWidth").GetDouble();
            var viewportImageHeight = geometry.RootElement.GetProperty("imageHeight").GetDouble();
            var fit = geometry.RootElement.GetProperty("fit").GetString();
            Assert(fit == "contain", "预览背景使用 contain 尺寸");
            var containScale = Math.Min(viewportImageWidth / imageWidth, viewportImageHeight / imageHeight);
            var spanY = viewportImageHeight - imageHeight * containScale;
            Assert(spanY > 1, "contain 横图在竖直方向留白，允许背景上下移动");

            var testViewportWidth = geometry.RootElement.GetProperty("width").GetDouble();
            var testViewportHeight = geometry.RootElement.GetProperty("height").GetDouble();
            var centerX = Math.Clamp((int)Math.Round(testViewportWidth / 2), 1, Math.Max(1, (int)testViewportWidth - 1));
            var centerY = Math.Clamp((int)Math.Round(testViewportHeight / 2), 1, Math.Max(1, (int)testViewportHeight - 21));
            var placement = await PreviewViewportChecks.ReadGeometryAsync(browser);
            System.Windows.Window.GetWindow(browser).Activate();
            browser.Focus();
            await core.CallDevToolsProtocolMethodAsync("Page.bringToFront", "{}");
            await PreviewViewportChecks.WaitForRenderedFrameAsync(browser);
            await DispatchAsync("mouseMoved", centerY, buttons: 0, button: "none");
            await DispatchAsync("mousePressed", centerY, buttons: 1, button: "left");
            if (useWindowInput)
            {
                await PreviewViewportChecks.WaitForRenderedFrameAsync(browser);
            }
            await DispatchAsync("mouseMoved", centerY + 20, buttons: 1, button: "none");
            await DispatchAsync("mouseReleased", centerY + 20, buttons: 0, button: "left");
            await DispatchAsync("mouseMoved", centerY + 60, buttons: 0, button: "none");

            Task DispatchAsync(string type, double y, int buttons, string button)
            {
                var point = placement.ToHostPoint(centerX, y);
                if (!useWindowInput)
                {
                    return DispatchMouseAsync(core, type, point, buttons, button);
                }

                PreviewViewportChecks.SendWindowPointer(browser, type, point, buttons);
                return Task.CompletedTask;
            }

            PreviewBackgroundFocusEventArgs moveArgs;
            try
            {
                moveArgs = await moved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException exception)
            {
                var diagnosticJson = await renderer.ExecuteScriptAsync($$"""
                    (() => {
                      const mode = window["__SKIN_MANAGER_BACKGROUND_POSITION__"];
                      const probe = window["__SKIN_MANAGER_BACKGROUND_DRAG_CHECKS__"];
                      return {
                        hit: document.elementFromPoint({{centerX}}, {{centerY}})?.id || document.elementFromPoint({{centerX}}, {{centerY}})?.tagName || "",
                        modeEnabled: mode?.enabled ?? false,
                        active: mode?.active ? {
                          pointerId: mode.active.pointerId,
                          focusX: mode.active.focusX,
                          focusY: mode.active.focusY,
                          geometry: mode.active.geometry,
                          pendingFinish: mode.active.pendingFinish,
                          lastX: mode.active.lastX,
                          lastY: mode.active.lastY,
                        } : null,
                        pointerEvents: probe?.records || [],
                      };
                    })();
                    """);
                throw new TimeoutException(
                    $"拖动未产生目标 move。焦点事件={string.Join(',', focusEvents)}；DOM诊断={diagnosticJson}",
                    exception);
            }
            var startArgs = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var endArgs = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(phases.Contains("begin") && phases.Contains("move") && phases.Contains("end"),
                "真实指针输入经过拖动层并收到 begin/move/end 消息");
            using var receivedDelta = JsonDocument.Parse(await renderer.ExecuteScriptAsync("""
                (() => {
                  const events = window.__SKIN_MANAGER_BACKGROUND_DRAG_CHECKS__.records;
                  const down = events.find(event => event.type === 'pointerdown');
                  const up = events.find(event => event.type === 'pointerup');
                  return { x: up.x - down.x, y: up.y - down.y };
                })()
                """));
            var delta = receivedDelta.RootElement;
            var pixelTolerance = useWindowInput ? placement.CanvasHeight / (placement.Height * placement.DevicePixelRatio) : 1;
            Assert(Math.Abs(delta.GetProperty("y").GetDouble() - 20) < pixelTolerance && Math.Abs(delta.GetProperty("x").GetDouble()) < 1,
                "缩放后的指针移动还原到逻辑画布的 20px");
            var expectedFocusY = Math.Clamp(startArgs.FocusY + delta.GetProperty("y").GetDouble() / spanY, 0, 1);
            Assert(Math.Abs(moveArgs.FocusY - expectedFocusY) < 0.0001 && Math.Abs(moveArgs.FocusX - startArgs.FocusX) < 0.0001 &&
                   Math.Abs(endArgs.FocusY - moveArgs.FocusY) < 0.0001,
                "contain 垂直焦点只累计释放前 20px，释放后额外指针移动不改变 focusY");
        }
        finally
        {
            await renderer.SetBackgroundPositionModeAsync(false);
            await renderer.ExecuteScriptAsync("""
                (() => {
                  const probe = window["__SKIN_MANAGER_BACKGROUND_DRAG_CHECKS__"];
                  if (!probe) return;
                  for (const [type, handler] of Object.entries(probe.handlers)) {
                    window.removeEventListener(type, handler, true);
                  }
                  delete window["__SKIN_MANAGER_BACKGROUND_DRAG_CHECKS__"];
                })();
                """);
            renderer.BackgroundFocusChanged -= OnBackgroundFocusChanged;
        }
    }

    private static SkinPackage CreateContainPackage(int width, int height)
    {
        var manifest = """
            {
              "formatVersion": 1,
              "id": "background-drag-check",
              "name": "Background drag check",
              "version": "1.0.0",
              "appearance": "light",
              "background": {
                "image": "assets/background.png",
                "fit": "contain",
                "focusX": 0.5,
                "focusY": 0.5
              }
            }
            """;
        return SkinPackageReader.ReadFiles(new Dictionary<string, byte[]>
        {
            ["skin.json"] = Encoding.UTF8.GetBytes(manifest),
            ["assets/background.png"] = CreatePng(width, height)
        });
    }

    private static byte[] CreatePng(int width, int height)
    {
        var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[checked(width * height * 4)];
        for (var offset = 3; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = byte.MaxValue;
        }

        bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static Task<string> DispatchMouseAsync(
        Microsoft.Web.WebView2.Core.CoreWebView2 core,
        string type,
        System.Windows.Point point,
        int buttons,
        string button) => core.CallDevToolsProtocolMethodAsync(
            "Input.dispatchMouseEvent",
            JsonSerializer.Serialize(new { type, x = point.X, y = point.Y, buttons, button, clickCount = 1 }));

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"FAIL 背景拖动检查：{message}。");
        }
    }
}
