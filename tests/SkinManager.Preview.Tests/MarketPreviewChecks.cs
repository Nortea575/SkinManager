using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class MarketPreviewChecks
{
    private static readonly string GifKey = "sha256-" + new string('a', 64);
    private static readonly string PngKey = "sha256-" + new string('b', 64);

    internal static async Task RunAsync(string testRoot)
    {
        var basePackage = App.ReadEmbeddedBasePackage();
        var still = MakeStillImage();
        var gif = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "images", "transparent-animation.gif"));
        using var handler = new PreviewHandler(basePackage.SourceVersion, still, gif);
        using var http = new HttpClient(handler);
        var client = new MarketPreviewClient(http);

        var manifest = await client.ReadManifestAsync("current", default)
            ?? throw new InvalidOperationException("Expected public current preview.");
        Require(manifest.Appearances.SequenceEqual(new[] { "dark" }), "新清单仅提供已发布的深色外观。");
        var homeStyle = manifest.Runtime.Styles["dark"]["home"];
        var gifPath = manifest.GetBackgroundPath(homeStyle)!;
        Require(handler.Requests.SequenceEqual([$"/market/current/preview/preview.json?base={App.PreviewBaseVersion}"]),
            "只协商当前预览基础版本，不预取背景素材。");
        Require(manifest.BaseVersion == basePackage.SourceVersion && manifest.RendererVersion == "1.3.0",
            "新清单对应已内嵌的新版静态样板。");
        var poster = await client.ReadImageAsync("current", gifPath, poster: true, default)
            ?? throw new InvalidOperationException("Expected a GIF poster.");
        var animation = await client.ReadImageAsync("current", gifPath, poster: false, default)
            ?? throw new InvalidOperationException("Expected a GIF display variant.");
        Require(handler.Requests.Count == 3 && handler.Requests[1].EndsWith("?display=poster") &&
            handler.Requests[2].EndsWith("?display=1"), "冷缓存按清单、首帧、动画顺序获取所选素材。");
        await client.ReadManifestAsync("current", default);
        await client.ReadImageAsync("current", gifPath, poster: true, default);
        await client.ReadImageAsync("current", gifPath, poster: false, default);
        Require(handler.Requests.Count == 3, "热缓存复用清单、首帧和动画数据，无额外请求。");

        var conversationStyle = manifest.Runtime.Styles["dark"]["conversation"];
        var conversation = await client.ReadImageAsync("current", manifest.GetBackgroundPath(conversationStyle)!, poster: false, default);
        Require(conversation?.MediaType == "image/png" && handler.Requests.Count == 4,
            "切换到对话只请求该场景使用的背景。");

        var legacy = await client.ReadManifestAsync("legacy", default);
        Require(legacy?.Appearances.SequenceEqual(new[] { "light", "dark" }) == true,
            "旧清单缺少 availableAppearances 时兼容浅色、深色两种外观。");
        Require(await client.ReadImageAsync("legacy", gifPath, poster: true, default) is null,
            "旧 GIF 的首帧 404 不阻断预览。");
        var original = await client.ReadImageAsync("legacy", gifPath, poster: false, default);
        Require(original?.MediaType == "image/gif" && handler.Requests[^1].EndsWith(".gif"),
            "显示变体 404 后使用原始 GIF。");
        Require(await client.ReadManifestAsync("missing", default) is null,
            "预览资格由公开清单决定。");

        var previous = await client.ReadManifestAsync("previous", default)
            ?? throw new InvalidOperationException("Expected the previous renderer.");
        var oldBase = App.ReadEmbeddedBasePackage(previous.BaseVersion);
        Require(previous.RendererVersion == "1.2.0" && legacy!.BaseVersion == oldBase.SourceVersion &&
            oldBase.SourceVersion == App.LegacyPreviewBaseVersion, "旧站点返回的清单仍能选择对应的历史样板。");
        foreach (var slug in new[] { "wrong-base", "wrong-renderer", "unknown" })
        {
            try
            {
                await client.ReadManifestAsync(slug, default);
                throw new InvalidOperationException($"Unexpected manifest accepted for {slug}.");
            }
            catch (InvalidDataException ex) when (ex.Message == "Unsupported market preview manifest.")
            {
                Console.WriteLine($"通过：拒绝不支持的市场预览组合 {slug}");
            }
        }

        await VerifyNativeCanvasAsync(testRoot, basePackage, homeStyle, conversationStyle, poster, animation);
        await VerifyNativeCanvasAsync(testRoot, oldBase, previous.Runtime.Styles["dark"]["home"],
            previous.Runtime.Styles["dark"]["conversation"], poster, animation);
        Console.WriteLine("通过：市场原生预览，冷缓存 3 次 GET，热缓存 0 次 GET，场景切换 1 次 GET；旧版 GIF 回退和本地画布。");
    }

    private static async Task VerifyNativeCanvasAsync(string testRoot, BasePackage basePackage, NativeSkinStylePayload home,
        NativeSkinStylePayload conversation, MarketPreviewResource poster, MarketPreviewResource animation)
    {
        var browser = new WebView2();
        var window = new Window { Content = browser, Width = 950, Height = 650, ShowInTaskbar = false };
        using var renderer = new ThemePreviewRenderer(browser, Path.Combine(testRoot, "market-preview-browser"), basePackage);
        window.Show();
        try
        {
            Require(await renderer.DisplayMarketAsync(home, new PreviewOptions("home", "dark"), default),
                "市场首页渲染到本机 WebView2。");
            var initial = await ReadCanvasAsync(renderer);
            Require(initial == "dark|home|1|", "首屏渲染市场样式及首页结构，等待所选背景。");

            Require(await renderer.SetMarketImageAsync(poster, default), "WebView2 解码并呈现静态首帧。");
            var still = await ReadCanvasAsync(renderer);
            Require(still.StartsWith("dark|home|1|url(") && still.Contains("codex-preview.invalid"),
                "静态背景使用本地虚拟源。");
            var invalid = new MarketPreviewResource("image/png", [1, 2, 3]);
            Require(!await renderer.SetMarketImageAsync(invalid, default) && await ReadCanvasAsync(renderer) == still,
                "后续无法解码的素材保留静态首帧。");

            Require(await renderer.SetMarketImageAsync(animation, default), "WebView2 解码并切换 GIF 背景。");
            var moving = await ReadCanvasAsync(renderer);
            Require(moving.StartsWith("dark|home|1|url(") && still != moving, "同一画布上切换到动画素材。");

            using var superseded = new CancellationTokenSource();
            var oldImage = renderer.SetMarketImageAsync(animation, superseded.Token);
            superseded.Cancel();
            try
            {
                await oldImage;
                throw new InvalidOperationException("An outdated background decoding request completed after selection cancellation.");
            }
            catch (OperationCanceledException) when (superseded.IsCancellationRequested)
            {
            }

            Require(await renderer.DisplayMarketAsync(conversation, new PreviewOptions("conversation", "light"), default),
                "市场对话场景可切换为浅色。");
            Require(await ReadCanvasAsync(renderer) == "light|task|2|",
                "对话画布使用新的外观与样式，未继承上一场景的 GIF。");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    private static async Task<string> ReadCanvasAsync(ThemePreviewRenderer renderer) =>
        JsonSerializer.Deserialize<string>(await renderer.ExecuteScriptAsync("""
            (() => {
              const root = document.documentElement;
              const image = document.querySelector(".skin-manager-image");
              return [root.dataset.theme, root.dataset.fixturePage,
                getComputedStyle(root).getPropertyValue("--market-test").trim(),
                image?.style.backgroundImage || ""].join("|");
            })()
            """))!;

    private static byte[] MakeStillImage()
    {
        var pixels = new byte[] { 60, 120, 240, 255 };
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new MemoryStream();
        encoder.Save(file);
        return file.ToArray();
    }

    private sealed class PreviewHandler(string baseVersion, byte[] still, byte[] gif) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Require(request.Method == HttpMethod.Get && uri.Scheme == "https" && uri.Host == "ancimen.top" &&
                uri.AbsolutePath.Contains("/preview/") && !uri.AbsolutePath.Contains(".zip"), "市场预览只读取同源公开资源。");
            Requests.Add(uri.PathAndQuery);
            var legacy = uri.AbsolutePath.StartsWith("/market/legacy/");
            if (uri.AbsolutePath.StartsWith("/market/missing/") || (legacy && uri.Query.StartsWith("?display=")))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (uri.AbsolutePath.EndsWith("preview.json"))
            {
                var home = new NativeSkinStylePayload(":root { --market-test: 1; }",
                    new Dictionary<string, NativeFillOpacity>(), new NativeBackgroundStyle(null, GifKey, "cover", .5, .5, 1, null, null), null);
                var conversation = home with { Css = ":root { --market-test: 2; }", Background = home.Background! with { ImageUrl = PngKey } };
                var scenes = new Dictionary<string, IReadOnlyDictionary<string, NativeSkinStylePayload>>
                {
                    ["dark"] = new Dictionary<string, NativeSkinStylePayload> { ["home"] = home, ["conversation"] = conversation }
                };
                if (legacy)
                {
                    scenes.Add("light", scenes["dark"]);
                }

                var runtime = new PreviewRuntimePackage(true, legacy ? "system" : "dark", scenes,
                    new Dictionary<string, string> { [GifKey] = $"images/{GifKey}.gif", [PngKey] = $"images/{PngKey}.png" },
                    new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, NativeFillOpacity>>>());
                var (source, renderer) = uri.Segments[2] switch
                {
                    "legacy/" => (App.LegacyPreviewBaseVersion, "1.0.0"),
                    "previous/" => (App.LegacyPreviewBaseVersion, "1.2.0"),
                    "wrong-base/" => (App.LegacyPreviewBaseVersion, "1.3.0"),
                    "wrong-renderer/" => (baseVersion, "1.2.0"),
                    "unknown/" => ("99.1.0.0", "1.3.0"),
                    _ => (baseVersion, "1.3.0")
                };
                var manifest = new MarketPreviewManifest(1, source, renderer,
                    new MarketPreviewSkin("Preview test", runtime.Appearance, legacy ? null : ["dark"]), runtime);
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                };
                return Task.FromResult(Response(JsonSerializer.SerializeToUtf8Bytes(manifest, options), "application/json"));
            }

            return Task.FromResult(uri.Query == "?display=poster" || uri.AbsolutePath.EndsWith(".png")
                ? Response(still, "image/png")
                : Response(gif, "image/gif"));
        }

        private static HttpResponseMessage Response(byte[] content, string mediaType)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return response;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
