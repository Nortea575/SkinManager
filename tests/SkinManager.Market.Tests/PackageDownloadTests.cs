using System.Diagnostics;
using System.Net;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Market.Tests;

internal static partial class Program
{
    private static async Task PackageDownloadIdleTimeoutAsync(SkinPackage package, byte[] zipBytes)
    {
        var item = CreateItem(package, zipBytes);
        var idleTimeout = TimeSpan.FromMilliseconds(500);
        var directory = Directory.CreateTempSubdirectory("skin-market-package-");
        var stall = true;
        try
        {
            using var client = new SkinMarketClient(new StubHandler(_ =>
            {
                var content = new StreamContent(new PacedPackageStream(zipBytes, stall));
                content.Headers.ContentLength = zipBytes.LongLength;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }), directory.FullName);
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
