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
            if (path == "/market/submit")
            {
                var parts = ((MultipartFormDataContent)request.Content!)
                    .ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
                Check(await parts["__RequestVerificationToken"].ReadAsStringAsync(ct) == TestToken &&
                      await parts["requestId"].ReadAsStringAsync(ct) == TestRequest,
                    "原生投稿保留服务端防伪字段及操作编号");
                var upload = parts["package"];
                Check(await parts["minimumManagerVersion"].ReadAsStringAsync(ct) == (expectedMinimum ?? requestedMinimum) &&
                      upload.Headers.ContentType?.MediaType == "application/zip" &&
                      upload.Headers.ContentDisposition!.FileName!.Trim('"') == "package.zip" &&
                      (await upload.ReadAsByteArrayAsync(ct)).AsSpan().SequenceEqual(zipBytes),
                    "原生投稿最低版本正确，multipart 上传的 ZIP 与原件逐字节一致");
                return Redirect("/market/submissions/987");
            }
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
        var sessionInvalidations = 0;
        var authenticated = true;
        var includeForm = true;
        var issueCookie = true;
        var writeStatus = HttpStatusCode.Unauthorized;
        using var client = new SkinMarketClient(new StubHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/session")
                return JsonResponse(authenticated ? """{"authenticated":true,"displayName":"QA"}""" : """{"authenticated":false}""");
            if (request.RequestUri?.AbsolutePath == "/api/v1/skins/ayanami/comments")
            {
                Check(Header(request, "Cookie") is null, "公开评论失败时也未发送账号 Cookie");
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }
            if (request.Method == HttpMethod.Get)
                return NativeFormResponse(includeForm ? ["/market/ayanami/like"] : [], issueCookie);
            writes++;
            return writeStatus == HttpStatusCode.Found
                ? Redirect("https://evil.example/account/login")
                : new HttpResponseMessage(writeStatus);
        }));
        client.SessionInvalidated += (_, _) => sessionInvalidations++;

        await ThrowsAsync<InvalidOperationException>(() => client.SetLikeAsync("ayanami", true), "匿名点赞不发写请求");
        await client.RefreshAccountAsync(TestCookie);
        issueCookie = false;
        Check(await client.GetLikeStateAsync("ayanami") && await client.GetLikeStateAsync("ayanami") && client.Account is not null,
            "重复打开真实表单形态的详情不依赖防伪 Cookie，保留本地账号");
        await ThrowsAsync<InvalidDataException>(() => client.SetLikeAsync("ayanami", true), "缺少防伪 Cookie 时不写入");
        Check(writes == 0 && client.Account is not null && sessionInvalidations == 0, "防伪信息缺失不退出账号");
        await ThrowsAsync<SkinMarketReauthenticationException>(() => client.GetCommentsAsync("ayanami"), "公开评论错误按 HTTP 状态报告");
        Check(client.Account is not null && sessionInvalidations == 0, "公开评论响应不得清除会话");
        includeForm = false;
        await ThrowsAsync<InvalidDataException>(() => client.GetLikeStateAsync("ayanami"), "详情表单未匹配时复核会话");
        Check(client.Account is not null && sessionInvalidations == 0, "表单不匹配但真实会话仍有效");
        authenticated = false;
        await ThrowsAsync<SkinMarketReauthenticationException>(() => client.GetLikeStateAsync("ayanami"), "详情在服务端确认会话过期后提示重登录");
        Check(client.Account is null && sessionInvalidations == 1, "会话接口确认过期后清除账号");
        authenticated = true;
        includeForm = true;
        issueCookie = true;
        await client.RefreshAccountAsync(TestCookie);
        writeStatus = HttpStatusCode.Forbidden;
        await ThrowsAsync<HttpRequestException>(() => client.SetLikeAsync("ayanami", true), "403 保留为写请求错误");
        Check(client.Account is not null && sessionInvalidations == 1, "防伪校验拒绝不退出账号");
        writeStatus = HttpStatusCode.Unauthorized;
        await ThrowsAsync<SkinMarketReauthenticationException>(() => client.SetLikeAsync("ayanami", true), "401 清除原生会话");
        Check(client.Account is null && writes == 2 && sessionInvalidations == 2, "失效会话不会自动重试请求");
        await client.RefreshAccountAsync(TestCookie);
        writeStatus = HttpStatusCode.Found;
        await ThrowsAsync<InvalidDataException>(() => client.SetLikeAsync("ayanami", true), "拒绝保护操作的跨源跳转");
        Check(writes == 3 && client.Account is not null && sessionInvalidations == 2, "跨源跳转不转发凭据或清除会话");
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

        var releaseDetails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lateDetailsClient = new SkinMarketClient(new AsyncStubHandler(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/session")
                return JsonResponse("""{"authenticated":true,"displayName":"QA"}""");
            await releaseDetails.Task;
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }));
        await lateDetailsClient.RefreshAccountAsync(TestCookie);
        var oldDetail = lateDetailsClient.GetLikeStateAsync("ayanami");
        var current = await lateDetailsClient.RefreshAccountAsync(TestCookie);
        releaseDetails.SetResult();
        await ThrowsAsync<SkinMarketReauthenticationException>(() => oldDetail, "过时详情仍结束原请求");
        Check(ReferenceEquals(lateDetailsClient.Account, current), "旧页面 401 不清除已重新验证的会话");
    }

    private static HttpResponseMessage NativeFormResponse(string[] paths, bool issueCookie = true)
    {
        var html = string.Concat(paths.Select(path => $"""
            <form method="post" data-community-like action="{path}">
              <input type="hidden" name="Liked" value="false" />
              <input type="hidden" name="RequestId" value="{TestRequest}" />
              <input name="__RequestVerificationToken" type="hidden" value="{TestToken}" />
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
