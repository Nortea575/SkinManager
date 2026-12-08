using System.Diagnostics;
using System.Net;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Market.Tests;

internal static partial class Program
{
    private const string TestDownloadCookie = "__Host-Ancimen.Session=download-fixture";
    private const string DownloadSessionJson = """{"authenticated":true,"displayName":"Download fixture"}""";

    private static async Task<SkinMarketClient> CreateSignedInDownloadClientAsync(
        Func<HttpRequestMessage, HttpResponseMessage> handler,
        string? temporaryDirectory = null)
    {
        var client = new SkinMarketClient(new StubHandler(request => request.RequestUri!.AbsolutePath == "/api/v1/session"
            ? JsonResponse(DownloadSessionJson)
            : handler(request)), temporaryDirectory ?? Path.GetTempPath());
        await client.RefreshAccountAsync(TestDownloadCookie);
        return client;
    }

    private static async Task DownloadAuthenticationFailureAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var managerVersion = new Version(2, 1, 0);
        var firstDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloads = 0;
        var status = HttpStatusCode.Unauthorized;
        using var client = new SkinMarketClient(new AsyncStubHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/session")
                return JsonResponse(DownloadSessionJson);

            if (++downloads == 1)
            {
                Check(request.Headers.GetValues("Cookie").Single() == TestDownloadCookie, "旧 ZIP 请求携带发起时的会话 Cookie");
                firstDownload.SetResult();
                await releaseFirstDownload.Task.WaitAsync(cancellationToken);
            }

            if (status == HttpStatusCode.ServiceUnavailable)
                throw new HttpRequestException("Injected download connection failure.");

            return new HttpResponseMessage(status);
        }));
        var invalidations = 0;
        client.SessionInvalidated += (_, _) => invalidations++;
        await client.RefreshAccountAsync(TestDownloadCookie);
        var staleDownload = client.DownloadPackageAsync(item, managerVersion);
        await firstDownload.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var newAccount = await client.RefreshAccountAsync("__Host-Ancimen.Session=new-download-fixture");
        releaseFirstDownload.SetResult();
        await ThrowsAsync<SkinMarketReauthenticationException>(() => staleDownload, "旧会话 ZIP 返回 401 时要求重新认证");
        Check(downloads == 1 && newAccount is not null && client.Account == newAccount && invalidations == 0,
            "迟到的 ZIP 401 不清除新会话或自动重试");

        status = HttpStatusCode.Forbidden;
        await ThrowsAsync<HttpRequestException>(() => client.DownloadPackageAsync(item, managerVersion), "ZIP 403 作为 HTTP 错误报告");
        Check(client.Account == newAccount && invalidations == 0, "ZIP 403 保留当前市场会话");
        status = HttpStatusCode.ServiceUnavailable;
        await ThrowsAsync<HttpRequestException>(() => client.DownloadPackageAsync(item, managerVersion), "连接错误保持传输错误类型");
        Check(client.Account == newAccount && invalidations == 0, "传输错误保留当前市场会话");

        status = HttpStatusCode.Unauthorized;
        await ThrowsAsync<SkinMarketReauthenticationException>(
            () => client.DownloadPackageAsync(item, managerVersion), "当前会话 ZIP 返回 401 时要求重新认证");
        Check(downloads == 4 && client.Account is null && invalidations == 1, "ZIP 401 清除当前会话且只请求一次");
    }

    private static async Task PackageDownloadIdleTimeoutAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var idleTimeout = TimeSpan.FromMilliseconds(500);
        var directory = Directory.CreateTempSubdirectory("skin-market-package-");
        var stall = true;
        try
        {
            using var client = await CreateSignedInDownloadClientAsync(_ =>
            {
                var content = new StreamContent(new PacedPackageStream(zipBytes, stall));
                content.Headers.ContentLength = zipBytes.LongLength;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }, directory.FullName);
            using var testDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var received = 0L;
            var progress = new InlineProgress<SkinMarketDownloadProgress>(value => received = value.BytesReceived);
            await ThrowsAsync<TimeoutException>(
                () => client.DownloadPackageAsync(item, new Version(2, 0, 1), idleTimeout, progress, testDeadline.Token),
                "市场下载在收到部分 ZIP 后停止读到字节时超时");
            Check(received > 0 && received < zipBytes.Length && !directory.EnumerateFileSystemInfos().Any(),
                "停滞超时保留已报告的进度并删除残缺 ZIP");

            stall = false;
            var elapsed = Stopwatch.StartNew();
            var result = await client.DownloadPackageAsync(
                item, new Version(2, 0, 1), idleTimeout, progress, testDeadline.Token);
            Check(elapsed.Elapsed > idleTimeout && received == zipBytes.Length && result.Id == package.Id,
                "持续收到字节的下载超过单次停滞期限后仍可完成验证");
            Check(!directory.EnumerateFileSystemInfos().Any(), "慢速下载通过校验后移除临时 ZIP");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class PacedPackageStream(byte[] bytes, bool stall) : MemoryStream(bytes, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length)
            {
                var delay = stall && Position > 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(25);
                await Task.Delay(delay, cancellationToken);
            }

            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
