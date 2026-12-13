using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Compression;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Market.Tests;

internal static partial class Program
{
    private const string PackageResource = "SkinManager.Market.Tests.Resources.Ayanami.zip";
    private const string SayaPackageResource = "SkinManager.Market.Tests.Resources.Saya.zip";
    private const string GifResource = "SkinManager.Market.Tests.Resources.transparent-animation.gif";

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--live"])
            {
                using var live = new SkinMarketClient();
                var gallery = await live.GetPageAsync(perPage: 50);
                Check(gallery.Items.Count == gallery.Pagination.Total && gallery.Items.Count > 0, "正式站原生市场目录与条目数量一致");
                foreach (var entry in gallery.Items)
                {
                    var image = await live.GetThumbnailImageAsync(entry);
                    Check(image is { Length: > 12 } && image.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                          image.AsSpan(8, 4).SequenceEqual("WEBP"u8), $"正式站 WebP：{entry.Id}");
                }
                Console.WriteLine($"正式站读取 {gallery.Items.Count} 个 WebP 封面。");
                return 0;
            }
            var zipBytes = ReadEmbeddedPackage();
            var package = SkinPackageReader.ReadZipBytes(zipBytes);
            await CatalogContractAsync(package, zipBytes);
            await ExtendedCatalogContractAsync(package, zipBytes);
            await LegacyCatalogCompatibilityAsync(package, zipBytes);
            await SkipMalformedOptionalCountsAsync(package, zipBytes);
            await PreserveDirectoryWithMalformedEntriesAsync(package, zipBytes);
            await ValidateDetailUriAsync();
            await PreferThumbnailUrlAsync(package, zipBytes);
            await RejectCrossOriginThumbnailAsync(package, zipBytes);
            await RejectOversizedThumbnailAsync(package, zipBytes);
            await RetryConnectionFailureAsync(package, zipBytes);
            await RetryInterruptedThumbnailReadAsync(package, zipBytes);
            await RetryTruncatedThumbnailReadAsync(package, zipBytes);
            await LimitPersistentThumbnailRetriesAsync(package, zipBytes);
            await CancelThumbnailReadWithoutRetryAsync(package, zipBytes);
            await ValidDownloadAsync(package, zipBytes);
            await DownloadAuthenticationFailureAsync(package, zipBytes);
            await RejectWrongHashAsync(package, zipBytes);
            await RejectWrongSizeAsync(package, zipBytes);
            await RejectInvalidArchiveAsync(package);
            await RejectUnsupportedSkinFormatAsync(package, zipBytes);
            await RejectManifestVersionMismatchAsync(package, zipBytes);
            await RejectIncompatibleManagerAsync(package, zipBytes);
            await SkinV2MarketFlowAsync(package);
            await GifPackageMarketFlowAsync();
            var videoDraft = SkinCreation.Create("video-market", "Video");
            var videoBytes = ReadEmbeddedPackage("SkinManager.Market.Tests.Resources.loop.mp4");
            videoDraft.SetBackgroundImage(videoBytes, "loop.mp4");
            Check(!SkinMarketClient.HasSubmissionBackground(videoDraft.BuildPackage()), "本地视频皮肤不进入图片投稿流程");
            var mixed = new Dictionary<string, byte[]>(package.Files)
            {
                ["assets/extra.mp4"] = videoBytes
            };
            Check(!SkinMarketClient.HasSubmissionBackground(SkinPackageReader.ReadFiles(mixed)), "有封面的含视频包同样不进入投稿流程");
            await PackageDownloadIdleTimeoutAsync(package, zipBytes);
            await CancelStreamingDownloadAsync(package, zipBytes);
            await RejectRedirectAsync(package, zipBytes);
            await RejectCrossOriginUrlAsync(package, zipBytes);
            await CommunitySessionAndActionsAsync(package, zipBytes);
            var gifBytes = ReadEmbeddedGif();
            var gifZipBytes = CreateGifPackage(gifBytes);
            var gifPackage = SkinPackageReader.ReadZipBytes(gifZipBytes);
            await CommunitySessionAndActionsAsync(gifPackage, gifZipBytes, "1.0.0", "1.1.4");
            await CommunitySessionAndActionsAsync(gifPackage, gifZipBytes, "2.6.0", "2.6.0");
            await NativeAuthenticationFailuresAsync();
            await IgnoreLateAccountRefreshAsync();
            Console.WriteLine("市场客户端离线验收通过。");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"市场客户端验收失败：{exception}");
            return 1;
        }
    }

    private static async Task CatalogContractAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        HttpRequestMessage? received = null;
        using var client = new SkinMarketClient(new StubHandler(request =>
        {
            received = request;
            return JsonResponse(CreateCatalogJson(item, page: 2, perPage: 50, total: 68, totalPages: 2));
        }));

        var page = await client.GetPageAsync(2, 50, "Ayanami + light", "dark");
        Check(page.Items.Count == 1 && page.Items[0].Id == package.Id, "读取市场目录条目");
        Check(page.Pagination is { Page: 2, PerPage: 50, Total: 68, TotalPages: 2 }, "读取分页数据");
        Check(page.AvailableTags is { Count: 0 }, "旧目录缺少标签列表时按空列表兼容");
        var query = received?.RequestUri?.Query ?? string.Empty;
        Check(received?.RequestUri?.AbsolutePath == "/api/v1/skins" &&
              query.Contains("page=2", StringComparison.Ordinal) && query.Contains("per_page=50", StringComparison.Ordinal) &&
              query.Contains("appearance=dark", StringComparison.Ordinal) && query.Contains("sort=latest", StringComparison.Ordinal) &&
              query.Contains("q=Ayanami%20%2B%20light", StringComparison.OrdinalIgnoreCase),
            "按查询、外观、默认排序与分页参数调用同源 REST 接口");
    }

    private static async Task ExtendedCatalogContractAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var json = CreateCatalogJson(item, page: 1, perPage: 12, total: 1, totalPages: 1);
        var root = JsonNode.Parse(json)!.AsObject();
        var entry = root["items"]!.AsArray()[0]!.AsObject();
        entry["thumbnailUrl"] = "https://ancimen.top/media/ayanami-thumb.jpg";
        entry["preview"] = new JsonObject { ["html"] = "fake runtime payload that the manager ignores" };
        entry["fullDescription"] = "完整的皮肤说明。\n支持第二段内容。";
        entry["submitter"] = "AyanamiSubmitter";
        entry["detailUrl"] = "https://ancimen.top/market/ayanami";
        entry["tags"] = new JsonArray(new JsonObject { ["id"] = 12, ["name"] = "轻量" });
        entry["likeCount"] = 37;
        entry["downloadCount"] = 3_000_000_000L;
        entry["commentCount"] = 4;
        entry["likedByMe"] = true;
        root["availableTags"] = new JsonArray(
            new JsonObject { ["id"] = 12, ["name"] = "轻量" },
            new JsonObject { ["id"] = 18, ["name"] = "浅色" });

        HttpRequestMessage? received = null;
        using var client = new SkinMarketClient(new StubHandler(request =>
        {
            received = request;
            return JsonResponse(root.ToJsonString());
        }));
        var page = await client.GetPageAsync(1, 12, "ayanami", "light", CancellationToken.None, "likes", "12");
        var parsed = page.Items.Single();
        Check(parsed.EffectiveDescription == "完整的皮肤说明。\n支持第二段内容。" && parsed.Submitter == "AyanamiSubmitter",
            "读取完整说明与投稿人可选字段");
        Check(parsed.Tags is { Count: 1 } && parsed.Tags[0] == new SkinMarketTag("12", "轻量") &&
              page.AvailableTags is { Count: 2 } && page.AvailableTags[0].Id == "12",
            "读取皮肤标签和可用标签列表");
        Check(parsed.LikeCount == 37 && parsed.CommentCount == 4 && parsed.LikedByMe,
            "读取点赞与评论展示计数");
        Check(parsed.DownloadCount == 3_000_000_000L, "读取超出 Int32 范围的服务器下载量");
        Check(parsed.EffectiveThumbnailUrl == "https://ancimen.top/media/ayanami-thumb.jpg" &&
              parsed.DetailUrl == "https://ancimen.top/market/ayanami",
            "读取封面缩略图与网站详情链接");
        var query = received?.RequestUri?.Query ?? string.Empty;
        Check(query.Contains("sort=likes", StringComparison.Ordinal) && query.Contains("tag=12", StringComparison.Ordinal),
            "将最多点赞排序和标签 ID 发送到目录接口");
    }

    private static async Task LegacyCatalogCompatibilityAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        using var client = new SkinMarketClient(new StubHandler(_ =>
            JsonResponse(CreateCatalogJson(item, page: 1, perPage: 12, total: 1, totalPages: 1))));
        var parsed = (await client.GetPageAsync()).Items.Single();
        Check(parsed.FullDescription == string.Empty && parsed.Submitter == string.Empty && parsed.Tags is { Count: 0 } &&
              parsed.DetailUrl is null && parsed.LikeCount == 0 && parsed.CommentCount == 0 && !parsed.LikedByMe && parsed.DownloadCount == 0,
            "旧 schema v1 缺少新增字段时使用空值默认值");
    }

    private static async Task SkipMalformedOptionalCountsAsync(SkinPackage package, byte[] zipBytes)
    {
        var root = JsonNode.Parse(CreateCatalogJson(CreateItem(package, zipBytes), 1, 12, 1, 1))!.AsObject();
        var item = root["items"]!.AsArray()[0]!.AsObject();
        using var client = new SkinMarketClient(new StubHandler(_ => JsonResponse(root.ToJsonString())));
        foreach (var countField in new[] { "likeCount", "downloadCount" })
        {
            item[countField] = -1;
            var page = await client.GetPageAsync();
            Check(page.Items.Count == 0 && page.Pagination is { Page: 1, PerPage: 12, Total: 1, TotalPages: 1 },
                $"跳过计数 {countField} 为负的条目，保留目录原始分页");
            item.Remove(countField);
        }
    }

    private static async Task PreserveDirectoryWithMalformedEntriesAsync(SkinPackage package, byte[] zipBytes)
    {
        var ayaItem = CreateItem(package, zipBytes);
        var sayaBytes = ReadEmbeddedPackage(SayaPackageResource);
        var sayaItem = CreateItem(SkinPackageReader.ReadZipBytes(sayaBytes), sayaBytes);
        var mixedPage = JsonNode.Parse(CreateCatalogJson(ayaItem, page: 2, perPage: 4, total: 11, totalPages: 3))!.AsObject();
        var mixedItems = mixedPage["items"]!.AsArray();
        var zhipu = mixedItems[0]!.DeepClone().AsObject();
        zhipu["id"] = "zhipu";
        zhipu["name"] = "智谱";
        zhipu["downloadUrl"] = "https://ancimen.top/api/v1/skins/zhipu/download";
        zhipu["minManagerVersion"] = string.Empty;
        var sayaEntry = JsonNode.Parse(CreateCatalogJson(sayaItem, page: 2, perPage: 4, total: 11, totalPages: 3))!["items"]![0]!;
        mixedItems.Add(zhipu);
        mixedItems.Add(42);
        mixedItems.Add(sayaEntry.DeepClone());
        mixedPage["availableTags"] = new JsonArray(new JsonObject { ["id"] = "daily", ["name"] = "日常" });

        using var mixedClient = new SkinMarketClient(new StubHandler(_ => JsonResponse(mixedPage.ToJsonString())));
        var mixed = await mixedClient.GetPageAsync(page: 2, perPage: 4);
        Check(mixed.Items.Select(item => item.Id).SequenceEqual(["ayanami", "saya"]) &&
              mixed.Pagination is { Page: 2, PerPage: 4, Total: 11, TotalPages: 3 } &&
              mixed.AvailableTags is { Count: 1 } && mixed.AvailableTags[0].Id == "daily",
            "跳过最低版本为空的 zhipu 和非对象记录，保留 Ayanami、Saya 的顺序、原始分页与可用标签");

        mixedPage["pagination"]!["perPage"] = 2;
        await ThrowsAsync<InvalidDataException>(() => mixedClient.GetPageAsync(page: 2, perPage: 2),
            "目录原始条目超出每页上限仍拒绝整个响应");

        var rejectedPage = JsonNode.Parse(CreateCatalogJson(ayaItem, page: 1, perPage: 2, total: 3, totalPages: 2))!.AsObject();
        rejectedPage["items"] = new JsonArray(zhipu.DeepClone(), null);
        using var pagedClient = new SkinMarketClient(new StubHandler(request =>
            request.RequestUri!.Query.TrimStart('?').Split('&').Contains("page=2", StringComparer.Ordinal)
                ? JsonResponse(CreateCatalogJson(sayaItem, page: 2, perPage: 2, total: 3, totalPages: 2))
                : JsonResponse(rejectedPage.ToJsonString())));

        var first = await pagedClient.GetPageAsync(page: 1, perPage: 2);
        Check(first.Items.Count == 0 && first.Pagination is { Page: 1, PerPage: 2, Total: 3, TotalPages: 2 },
            "整页条目都无效时仍返回服务器分页信息");
        var next = await pagedClient.GetPageAsync(page: first.Pagination.Page + 1, perPage: first.Pagination.PerPage);
        Check(next.Items.Count == 1 && next.Items[0].Id == "saya" && next.Pagination.Page == 2,
            "整页条目都无效后仍可以读取下一页的 Saya");
    }

    private static Task ValidateDetailUriAsync()
    {
        var relative = SkinMarketClient.GetDetailUri("/market/ayanami");
        Check(relative.AbsoluteUri == "https://ancimen.top/market/ayanami", "相对详情地址解析为本站 HTTPS 页面");
        try
        {
            _ = SkinMarketClient.GetDetailUri("https://evil.example/skins/ayanami");
        }
        catch (InvalidDataException)
        {
            Check(true, "拒绝跨源网站详情链接");
            return Task.CompletedTask;
        }

        throw new InvalidDataException("跨源网站详情链接没有被拒绝。");
    }

    private static async Task PreferThumbnailUrlAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with
        {
            ThumbnailUrl = "https://ancimen.top/media/ayanami-thumb.jpg"
        };
        Uri? requested = null;
        using var client = new SkinMarketClient(new StubHandler(request =>
        {
            requested = request.RequestUri;
            return ThumbnailResponse(package.ImageBytes ?? throw new InvalidDataException("缺少 Ayanami 测试缩略图。"));
        }));
        var image = await client.GetThumbnailImageAsync(item);
        Check(image is { Length: > 0 } && requested?.AbsolutePath.EndsWith("ayanami-thumb.jpg", StringComparison.Ordinal) == true,
            "优先使用 thumbnailUrl 获取封面，并保留旧 previewUrl 回退入口");
    }

    private static async Task ValidDownloadAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var downloads = 0;
        using var client = new SkinMarketClient(new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var cookie = request.Headers.TryGetValues("Cookie", out var values) ? values.Single() : null;
            if (path == "/api/v1/session")
            {
                Check(cookie == TestDownloadCookie, "登录校验使用市场会话 Cookie");
                return JsonResponse(DownloadSessionJson);
            }
            if (path.EndsWith("/download", StringComparison.Ordinal))
            {
                downloads++;
                Check(cookie == TestDownloadCookie, "市场 ZIP 使用市场会话 Cookie");
                return ZipResponse(zipBytes);
            }

            Check(cookie is null, "登录后的目录搜索和封面预览仍使用匿名请求");
            return path == "/api/v1/skins"
                ? JsonResponse(CreateCatalogJson(item, 1, 12, 1, 1))
                : ThumbnailResponse(package.ImageBytes!);
        }));
        var managerVersion = new Version(1, 0, 0);
        await ThrowsAsync<SkinMarketReauthenticationException>(
            () => client.DownloadPackageAsync(item, managerVersion), "未登录下载返回可重认证错误");
        Check(downloads == 0, "未登录不会发送 ZIP 请求");
        await client.RefreshAccountAsync(TestDownloadCookie);
        await client.GetPageAsync(query: item.Name);
        await client.GetThumbnailImageAsync(item);
        var reported = new List<SkinMarketDownloadProgress>();
        var result = await client.DownloadPackageAsync(item, managerVersion, new InlineProgress<SkinMarketDownloadProgress>(reported.Add));
        Check(downloads == 1 && result.Id == package.Id && result.Version == package.Version, "流式下载后验证 SHA-256、ZIP 与 manifest");
        Check(reported.Count > 0 && reported[^1].BytesReceived == zipBytes.Length, "报告下载进度");
    }

    private static async Task RejectCrossOriginThumbnailAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { PreviewUrl = "https://evil.example/preview.png" };
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        await ThrowsAsync<InvalidDataException>(
            () => client.GetThumbnailImageAsync(item), "拒绝跨源封面缩略图地址");
        Check(requestCount == 0, "跨源封面缩略图地址未被请求");
    }

    private static async Task RejectOversizedThumbnailAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[SkinMarketClient.MaxThumbnailBytes + 1])
            };
        }));
        await ThrowsAsync<InvalidDataException>(
            () => client.GetThumbnailImageAsync(item), "限制市场封面缩略图大小");
        Check(requestCount == 1, "超过缩略图上限时不重试");
    }

    private static async Task RetryInterruptedThumbnailReadAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var imageBytes = package.ImageBytes ?? throw new InvalidDataException("Ayanami 验收包缺少背景图片。");
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            if (requestCount == 1)
            {
                var content = new StreamContent(new InterruptedReadStream(imageBytes));
                content.Headers.ContentLength = imageBytes.LongLength;
                content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            return ThumbnailResponse(imageBytes);
        }));

        var result = await client.GetThumbnailImageAsync(item);
        Check(requestCount == 2 && result is not null && result.SequenceEqual(imageBytes),
            "中途读流中断时仅重试一次并读取完整缩略图");
    }

    private static async Task RetryConnectionFailureAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var imageBytes = package.ImageBytes ?? throw new InvalidDataException("Ayanami 验收包缺少背景图片。");
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            if (requestCount == 1)
            {
                throw new HttpRequestException("Injected offline connection failure.");
            }

            return ThumbnailResponse(imageBytes);
        }));

        var result = await client.GetThumbnailImageAsync(item);
        Check(requestCount == 2 && result is not null && result.SequenceEqual(imageBytes),
            "连接失败时仅重试一次并读取完整缩略图");
    }

    private static async Task RetryTruncatedThumbnailReadAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var imageBytes = package.ImageBytes ?? throw new InvalidDataException("Ayanami 验收包缺少背景图片。");
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            if (requestCount == 1)
            {
                var content = new StreamContent(new MemoryStream(imageBytes, 0, imageBytes.Length / 2, writable: false));
                content.Headers.ContentLength = imageBytes.LongLength;
                content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            return ThumbnailResponse(imageBytes);
        }));

        var result = await client.GetThumbnailImageAsync(item);
        Check(requestCount == 2 && result is not null && result.SequenceEqual(imageBytes),
            "Content-Length 不匹配时只重取一次完整缩略图");
    }

    private static async Task LimitPersistentThumbnailRetriesAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var imageBytes = package.ImageBytes ?? throw new InvalidDataException("Ayanami 验收包缺少背景图片。");
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            return InterruptedThumbnailResponse(imageBytes);
        }));

        try
        {
            _ = await client.GetThumbnailImageAsync(item);
        }
        catch (AggregateException exception)
        {
            Check(requestCount == 2 && exception.Flatten().InnerExceptions.Count == 2,
                "持续断流最多发送两次请求并保留两次异常");
            return;
        }

        throw new InvalidDataException("持续断流时没有在两次请求后失败。");
    }

    private static async Task CancelThumbnailReadWithoutRetryAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var stream = new BlockingReadStream();
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            var content = new StreamContent(stream);
            content.Headers.ContentLength = 128;
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));
        using var cancellation = new CancellationTokenSource();
        var read = client.GetThumbnailImageAsync(item, cancellation.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => read, "取消封面缩略图读流");
        Check(requestCount == 1, "取消后不启动第二次缩略图请求");
    }

    private static HttpResponseMessage InterruptedThumbnailResponse(byte[] imageBytes)
    {
        var content = new StreamContent(new InterruptedReadStream(imageBytes));
        content.Headers.ContentLength = imageBytes.LongLength;
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task RejectWrongHashAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { Sha256 = new string('0', 64) };
        using var client = await CreateSignedInDownloadClientAsync(_ => ZipResponse(zipBytes));
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝 SHA-256 不匹配的文件");
    }

    private static async Task RejectWrongSizeAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { Size = zipBytes.LongLength - 1 };
        using var client = await CreateSignedInDownloadClientAsync(_ => ZipResponse(zipBytes));
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝与目录大小不一致的文件");
    }

    private static async Task RejectInvalidArchiveAsync(SkinPackage package)
    {
        var bytes = Encoding.UTF8.GetBytes("not a skin zip");
        var item = CreateItem(package, bytes);
        using var client = await CreateSignedInDownloadClientAsync(_ => ZipResponse(bytes));
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝哈希正确但 ZIP 格式无效的包");
    }

    private static async Task RejectManifestVersionMismatchAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { Version = "99.0.0" };
        using var client = await CreateSignedInDownloadClientAsync(_ => ZipResponse(zipBytes));
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝 manifest 版本与目录不一致的包");
    }

    private static async Task RejectUnsupportedSkinFormatAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { SkinFormatVersion = 3 };
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            return ZipResponse(zipBytes);
        }));
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝不支持的皮肤包格式版本");
        Check(requestCount == 0, "格式不兼容时不启动下载");
    }

    private static async Task RejectIncompatibleManagerAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { MinimumManagerVersion = "2.6.0" };
        var requestCount = 0;
        using var client = new SkinMarketClient(new StubHandler(_ =>
        {
            requestCount++;
            return ZipResponse(zipBytes);
        }));
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝最低管理器版本不兼容的条目");
        Check(requestCount == 0, "不兼容时不启动下载");
    }

    private static async Task SkinV2MarketFlowAsync(SkinPackage original)
    {
        var draft = SkinDraft.FromPackage(original);
        draft.Manifest["formatVersion"] = 2;
        draft.Manifest["appearance"] = "system";
        draft.Manifest["variants"] = new JsonObject { ["light"] = new JsonObject() };
        var package = draft.BuildPackage();
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in package.Files)
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        }
        var zipBytes = memory.ToArray();
        var item = CreateItem(package, zipBytes);
        var downloads = 0;
        using var client = await CreateSignedInDownloadClientAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/download", StringComparison.Ordinal))
            {
                downloads++;
                return ZipResponse(zipBytes);
            }

            return JsonResponse(CreateCatalogJson(item, 1, 12, 1, 1));
        });

        var row = (await client.GetPageAsync(1, 12)).Items.Single();
        Check(row is { Appearance: "light", SkinFormatVersion: 2, EffectiveMinimumManagerVersion: "1.1.6" } &&
              row.AvailableAppearances!.SequenceEqual(new[] { "light" }),
            "从同一目录结构读取仅浅色 Skin v2 并提升最低管理器版本");
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(row, new Version(1, 1, 5)),
            "Skin v2 在下载前阻止管理器 1.1.5");
        Check(downloads == 0, "Skin v2 版本不兼容时未请求压缩包");
        var downloaded = await client.DownloadPackageAsync(row, new Version(1, 1, 6));
        Check(downloads == 1 && downloaded.ResolveAppearance(SkinAppearance.Dark) == SkinAppearance.Light,
            "管理器 1.1.6 下载单档 Skin v2 并解析浅色回退");
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(row with { AvailableAppearances = ["light", "dark"] }, new Version(1, 1, 6)),
            "下载时检查市场声明的外观与 ZIP 实际外观一致");
        Check(SkinMarketClient.MinimumManagerVersionForPackage("1.1.8", package.Files.Keys, 2) == "1.1.8",
            "Skin v2 保留投稿者设置的更高最低版本");
        await CommunitySessionAndActionsAsync(package, zipBytes, "1.0.0", "1.1.6");
    }

    private static async Task GifPackageMarketFlowAsync()
    {
        var gifBytes = ReadEmbeddedGif();
        var zipBytes = CreateGifPackage(gifBytes);
        var package = SkinPackageReader.ReadZipBytes(zipBytes);
        Check(package.ImagePath == "assets/transparent-animation.gif" &&
              package.Files.TryGetValue(package.ImagePath, out var storedGif) && storedGif.SequenceEqual(gifBytes),
            "Core 保留市场下载包内的原始多帧 GIF 字节");
        Check(SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", package.Files.Keys) == "1.1.4",
            "投稿中的任意 GIF 资源自动将最低版本提升到 1.1.4");
        Check(SkinMarketClient.MinimumManagerVersionForPackage("2.6.0", package.Files.Keys) == "2.6.0" &&
              SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", new[] { "assets/background.png" }) == "1.0.0" &&
              SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", new[] { "assets/background.jpg" }) == "1.0.0" &&
              SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", new[] { "assets/background.jpeg" }) == "1.0.0",
            "自动最低版本保留用户的更高要求且不改变 PNG、JPG、JPEG 包");

        var item = CreateItem(package, zipBytes) with { MinimumManagerVersion = SkinMarketClient.GifMinimumManagerVersion };
        var requestCount = 0;
        using var client = await CreateSignedInDownloadClientAsync(_ =>
        {
            requestCount++;
            return ZipResponse(zipBytes);
        });
        Check(!SkinMarketClient.IsManagerCompatible(item.MinimumManagerVersion, new Version(1, 1, 3), out _) &&
              SkinMarketClient.IsManagerCompatible(item.MinimumManagerVersion, new Version(1, 1, 4, 0), out _),
            "市场兼容性阻挡 1.1.3 并允许 Beta 1 程序版本 1.1.4.0");
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 1, 3)), "GIF 皮肤在下载前阻挡 1.1.3");
        Check(requestCount == 0, "版本不兼容时未请求 GIF ZIP");

        var downloaded = await client.DownloadPackageAsync(item, new Version(1, 1, 4, 0));
        Check(requestCount == 1 && downloaded.Files.TryGetValue("assets/transparent-animation.gif", out var downloadedGif) &&
              downloadedGif.SequenceEqual(gifBytes), "1.1.4.0 下载 GIF 包并保留原始资源字节");
        Check(item.Sha256 == Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant() && item.Size == zipBytes.LongLength,
            "GIF ZIP 目录 SHA-256 和文件长度覆盖原始包字节");
    }

    private static async Task CancelStreamingDownloadAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var stream = new BlockingReadStream();
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), "SkinManagerMarketTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);
        try
        {
            using var client = await CreateSignedInDownloadClientAsync(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
                response.Content.Headers.ContentLength = zipBytes.LongLength;
                return response;
            }, temporaryDirectory);
            using var cancellation = new CancellationTokenSource();
            var download = client.DownloadPackageAsync(item, new Version(1, 0, 0), cancellationToken: cancellation.Token);
            await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await ThrowsAsync<OperationCanceledException>(() => download, "取消响应流读取");
            Check(!Directory.EnumerateFileSystemEntries(temporaryDirectory).Any(), "取消后删除不完整的临时 ZIP");
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    private static async Task RejectRedirectAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var requestCount = 0;
        using var client = await CreateSignedInDownloadClientAsync(_ =>
        {
            requestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://evil.example/skin.zip");
            return response;
        });
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝 HTTP 重定向");
        Check(requestCount == 1 && client.Account is not null, "重定向目标未被请求，市场会话保留");
    }

    private static async Task RejectCrossOriginUrlAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes) with { DownloadUrl = "https://evil.example/package.zip" };
        var requestCount = 0;
        using var client = await CreateSignedInDownloadClientAsync(_ =>
        {
            requestCount++;
            return ZipResponse(zipBytes);
        });
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item, new Version(1, 0, 0)), "拒绝跨源下载地址");
        await ThrowsAsync<InvalidDataException>(
            () => client.DownloadPackageAsync(item with { DownloadUrl = "https://ancimen.top/api/v1/session" }, new Version(1, 0, 0)),
            "拒绝同源但与皮肤 ZIP 不匹配的地址");
        Check(requestCount == 0, "无效下载地址未被请求");
    }

    private static SkinMarketItem CreateItem(SkinPackage package, byte[] bytes) => new(
        package.Id,
        package.Name,
        package.Version,
        package.Appearance switch
        {
            SkinAppearance.Light => "light",
            SkinAppearance.Dark => "dark",
            _ => "system"
        },
        "离线皮肤测试样例",
        "Ancimen",
        "保留所有权利。",
        "https://ancimen.top/media/market-preview.png",
        $"https://ancimen.top/api/v1/skins/{package.Id}/download",
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
        bytes.LongLength,
        package.Definition.FormatVersion,
        "1.0.0",
        "2026-11-03T00:00:00Z",
        AvailableAppearances: package.Definition.FormatVersion == 2
            ? package.Definition.Variants.Keys.Select(appearance => appearance.ToString().ToLowerInvariant()).ToArray()
            : null);

    private static string CreateCatalogJson(SkinMarketItem item, int page, int perPage, int total, int totalPages) =>
        JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            schemaVersion = 1,
            items = new[]
            {
                new
                {
                    id = item.Id,
                    name = item.Name,
                    version = item.Version,
                    appearance = item.Appearance,
                    description = item.Description,
                    author = item.Author,
                    licenseNotes = item.LicenseNotes,
                    previewUrl = item.PreviewUrl,
                    downloadUrl = item.DownloadUrl,
                    sha256 = item.Sha256,
                    size = item.Size,
                    skinFormatVersion = item.SkinFormatVersion,
                    availableAppearances = item.AvailableAppearances,
                    minManagerVersion = item.MinimumManagerVersion,
                    updatedAt = item.UpdatedAt
                }
            },
            pagination = new { page, perPage, total, totalPages }
        });

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage ZipResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("application/zip") } }
    };

    private static HttpResponseMessage ThumbnailResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }
    };

    private static byte[] ReadEmbeddedPackage(string resourceName = PackageResource)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"缺少离线验收包资源：{resourceName}");
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] ReadEmbeddedGif()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(GifResource)
            ?? throw new FileNotFoundException($"缺少共享 GIF 验收资源：{GifResource}");
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] CreateGifPackage(byte[] gifBytes)
    {
        using var source = new MemoryStream(ReadEmbeddedPackage(), writable: false);
        using var sourceArchive = new ZipArchive(source, ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var targetArchive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in sourceArchive.Entries)
            {
                if (entry.FullName.Equals("assets/ayanami-background.png", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var targetEntry = targetArchive.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var sourceStream = entry.Open();
                using var targetStream = targetEntry.Open();
                if (entry.FullName.Equals("skin.json", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = new StreamReader(sourceStream, Encoding.UTF8);
                    var manifest = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
                    manifest["background"]!["image"] = "assets/transparent-animation.gif";
                    var manifestBytes = Encoding.UTF8.GetBytes(manifest.ToJsonString());
                    targetStream.Write(manifestBytes);
                }
                else
                {
                    sourceStream.CopyTo(targetStream);
                }
            }

            var gifEntry = targetArchive.CreateEntry("assets/transparent-animation.gif", CompressionLevel.NoCompression);
            using var gifStream = gifEntry.Open();
            gifStream.Write(gifBytes);
        }

        return output.ToArray();
    }

    private static async Task ThrowsAsync<TException>(Func<Task> action, string label) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            Console.WriteLine($"通过：{label}");
            return;
        }

        throw new InvalidDataException($"未拒绝预期的无效输入：{label}");
    }

    private static void Check(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidDataException($"{label}失败。");
        }

        Console.WriteLine($"通过：{label}");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class BlockingReadStream : Stream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class InterruptedReadStream(byte[] bytes) : Stream
    {
        private int _position;
        private bool _interrupted;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_position > 0 && !_interrupted)
            {
                _interrupted = true;
                throw new IOException("Injected offline-test stream interruption.");
            }

            var count = Math.Min(buffer.Length, bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return ValueTask.FromResult(count);
        }
    }
}
