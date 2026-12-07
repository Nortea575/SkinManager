using System.Net;
using System.Text;
using SkinManager.Core;

namespace SkinManager.Market.Tests;

internal static partial class Program
{
    private const string TestCookie = "__Host-Ancimen.Session=synthetic";
    private const string TestFormCookie = "__Host-Ancimen.Form=synthetic-form-cookie";
    private const string TestToken = "synthetic-verification-token";
    private const string TestRequest = "01234567-89ab-cdef-0123-456789abcdef";

    private static async Task CommunitySessionAndActionsAsync(SkinPackage package, byte[] zipBytes,
        string requestedMinimum = "1.0.0", string? expectedMinimum = null)
    {
        var item = CreateItem(package, zipBytes);
        var writes = 0;
        using var client = new SkinMarketClient(new AsyncStubHandler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var cookie = Header(request, "Cookie");
            Check(request.RequestUri.Host == "ancimen.top", "市场请求使用站点 HTTPS 同源");
            Check(request.Headers.AcceptLanguage.Count == 1, "市场请求使用原生语言请求头");
            if (request.Method == HttpMethod.Get)
            {
                if (path == "/api/v1/session")
                {
                    Check(cookie == TestCookie, "原生会话请求带应用账号 Cookie");
                    return JsonResponse("""{"authenticated":true,"displayName":"离线测试用户"}""");
                }
                if (path == "/api/v1/skins")
                {
                    Check(cookie is null, "公共目录请求不携带账号 Cookie");
                    return JsonResponse(CreateCatalogJson(item, 1, 12, 1, 1));
                }
                if (path.EndsWith("/comments", StringComparison.Ordinal))
                {
                    Check(cookie is null, "公开评论请求不携带账号 Cookie");
                    return JsonResponse("""{"items":[],"pagination":{"page":1,"perPage":20,"total":0,"totalPages":0}}""");
                }
                Check(cookie == TestCookie, "原生表单 GET 只带账号 Cookie");
                return NativeFormResponse(path == "/market/submit" || path == "/market/feedback"
                    ? [path] : [$"{path}/like", $"{path}/comments"]);
            }

            Interlocked.Increment(ref writes);
            Check(cookie == $"{TestCookie}; {TestFormCookie}", "原生写请求带账户和防伪 Cookie");
            var content = await request.Content!.ReadAsStringAsync(ct);
            if (path.EndsWith("/like", StringComparison.Ordinal))
            {
                Check(Header(request, "RequestVerificationToken") == TestToken && content == """{"liked":false}""",
                    "点赞 JSON 请求附带防伪请求头");
                return JsonResponse("""{"liked":false,"likeCount":7}""");
            }
            if (path.EndsWith("/comments", StringComparison.Ordinal))
            {
                Check(Header(request, "RequestVerificationToken") == TestToken && content.Contains("\"requestId\":", StringComparison.Ordinal),
                    "评论 JSON 请求附带防伪请求头和操作编号");
                return JsonResponse("""{"comment":{"id":15,"author":"QA","content":"待审核","date":null},"pending":true,"message":"审核后显示"}""");
            }
            Check(content.Contains(TestToken, StringComparison.Ordinal) && content.Contains(TestRequest, StringComparison.Ordinal),
                "Multipart 表单保留服务端防伪字段及操作编号");
            if (path == "/market/submit")
            {
                Check(content.Contains("minimumManagerVersion", StringComparison.Ordinal) &&
                      content.Contains(expectedMinimum ?? requestedMinimum, StringComparison.Ordinal) &&
                      content.Contains("application/zip", StringComparison.Ordinal),
                    "投稿打包内容、原生最小版本字段及最低兼容版本");
                return Redirect("/market/submissions/987");
            }
            Check(path == "/market/feedback" && content.Contains("attachment", StringComparison.Ordinal) &&
                  content.Contains("diagnostics.txt", StringComparison.Ordinal) &&
                  content.Contains("isolated feedback", StringComparison.Ordinal), "反馈保留附件和正文");
            return Redirect("/market/feedback/654");
        }));

        var account = await client.RefreshAccountAsync(TestCookie);
        Check(account is { DisplayName: "离线测试用户", CanSubmit: true }, "原生会话接口识别本站登录");
        var repeated = await client.RefreshAccountAsync(TestCookie);
        Check(repeated?.SessionId == account?.SessionId && client.LoginUri.AbsolutePath.StartsWith("/language/") &&
              client.RegistrationUri.Query.Contains("account%2Fregister", StringComparison.OrdinalIgnoreCase),
            "重复会话校验保留标识，登录及注册使用本站语言入口");
        await client.GetPageAsync();
        await client.GetCommentsAsync(package.Id);
        Check(await client.GetLikeStateAsync(package.Id), "解析详情页当前点赞状态");
        Check((await client.SetLikeAsync(package.Id, false)).LikeCount == 7, "原生点赞返回更新后计数");
        Check((await client.CreateCommentAsync(package.Id, "待审核")).Pending, "原生评论返回待审核结果");

        var folder = Directory.CreateTempSubdirectory("skinmanager-native-market-fixture-");
        try
        {
            var zipPath = Path.Combine(folder.FullName, "package.zip");
            var attachment = Path.Combine(folder.FullName, "diagnostics.txt");
            await File.WriteAllBytesAsync(zipPath, zipBytes);
            await File.WriteAllTextAsync(attachment, "isolated diagnostics");
            var draft = new SkinMarketSubmissionDraft(zipPath, "", "", "", requestedMinimum, ["fixture"]);
            var submission = await client.SubmitSkinAsync(draft);
            Check(submission is { PostId: 987, Status: "pending" } && submission.SkinId == package.Id,
                "原生投稿通过同源审核回执确认");
            await client.SubmitFeedbackAsync("QA", "isolated feedback", "2.0.0", attachment, CancellationToken.None);
            Check(writes == 4, "每项市场写请求只执行一次");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task NativeAuthenticationFailuresAsync()
    {
        var writes = 0;
        var issueCookie = true;
        var rejectRedirect = false;
        using var client = new SkinMarketClient(new StubHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/session")
                return JsonResponse("""{"authenticated":true,"displayName":"QA"}""");
            if (request.Method == HttpMethod.Get)
                return NativeFormResponse(["/market/ayanami/like"], issueCookie);
            writes++;
            if (rejectRedirect) return Redirect("https://evil.example/account/login");
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }));

        await ThrowsAsync<InvalidOperationException>(() => client.SetLikeAsync("ayanami", true), "匿名点赞不发写请求");
        await client.RefreshAccountAsync(TestCookie);
        issueCookie = false;
        await ThrowsAsync<SkinMarketReauthenticationException>(() => client.SetLikeAsync("ayanami", true), "缺少防伪 Cookie 时不写入");
        Check(writes == 0, "缺少防伪令牌未发出 POST");
        issueCookie = true;
        await client.RefreshAccountAsync(TestCookie);
        await ThrowsAsync<SkinMarketReauthenticationException>(() => client.SetLikeAsync("ayanami", true), "401 清除原生会话");
        Check(client.Account is null && writes == 1, "失效会话不会自动重试请求");
        await client.RefreshAccountAsync(TestCookie);
        rejectRedirect = true;
        await ThrowsAsync<InvalidDataException>(() => client.SetLikeAsync("ayanami", true), "拒绝保护操作的跨源跳转");
        Check(writes == 2, "跨源跳转不转发凭据");
    }

    private static async Task IgnoreLateAccountRefreshAsync()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new SkinMarketClient(new AsyncStubHandler(async (_, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return JsonResponse("""{"authenticated":true,"displayName":"QA"}""");
        }));
        var pending = client.RefreshAccountAsync(TestCookie);
        client.ClearAccount();
        release.SetResult();
        Check(await pending is null && client.Account is null, "退出后延迟会话响应不能恢复账号");
    }

    private static HttpResponseMessage NativeFormResponse(string[] paths, bool issueCookie = true)
    {
        var html = string.Concat(paths.Select(path => $"""
            <form action="{path}" method="post">
              <input name="liked" value="false" type="hidden">
              <input name="requestId" value="{TestRequest}" type="hidden">
              <input name="__RequestVerificationToken" value="{TestToken}" type="hidden">
            </form>
            """));
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
        if (issueCookie)
            response.Headers.TryAddWithoutValidation("Set-Cookie", TestFormCookie + "; Path=/; Secure; HttpOnly; SameSite=Strict");
        return response;
    }

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? values.SingleOrDefault() : null;

    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) }
    };

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
