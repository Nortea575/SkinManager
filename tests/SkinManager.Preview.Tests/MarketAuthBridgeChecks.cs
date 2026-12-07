using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Desktop;
using SkinManager.Market;

namespace SkinManager.Preview.Tests;

internal static class MarketAuthBridgeChecks
{
    internal static async Task RunAsync()
    {
        var origin = SkinMarketClient.SiteOrigin;
        var login = new Uri(origin, "/account/login");
        var register = new Uri(origin, "/account/register");
        var destination = new Uri(origin, SkinMarketClient.AccountReturnPath);
        Require(MarketAccountNavigationPolicy.IsAllowed(MarketLanguageUri.ForLogin(login), origin),
            "原生登录可经本站语言入口打开");
        Require(MarketAccountNavigationPolicy.IsAllowed(register, origin) &&
                MarketAccountNavigationPolicy.IsAllowed(new Uri(origin, "/account/forgot-password"), origin) &&
                MarketAccountNavigationPolicy.IsReturnToMarket(destination, origin),
            "允许原生注册、密码找回及市场回跳");
        Require(!MarketAccountNavigationPolicy.IsAllowed(new Uri("https://evil.example/account/login"), origin) &&
                !MarketAccountNavigationPolicy.IsAllowed(new Uri(origin, "/market/ayanami"), origin) &&
                !MarketAccountNavigationPolicy.IsAllowed(new Uri(origin, "/language/en?returnUrl=%2F%2Fevil.example"), origin),
            "拒绝跨源路径、错误回跳与语言中转外跳");
        var cookies = WebView2MarketAccountAuthProvider.BuildCookieHeader([
            ("__Host-Ancimen.Session", "chunks-2"),
            ("__Host-Ancimen.SessionC1", "first"),
            ("__Host-Ancimen.SessionC2", "second"),
            ("__Host-Ancimen.Form", "form-value"),
            ("ancimen.lang", "en"),
            ("__Host-Ancimen.SessionC3", "bad;cookie")]);
        Require(cookies == "__Host-Ancimen.Session=chunks-2; __Host-Ancimen.SessionC1=first; __Host-Ancimen.SessionC2=second",
            "从登录窗口仅交接原生账号 Cookie，支持分片");
        var unusedPath = Path.Combine(Path.GetTempPath(), $"sm-market-lazy-fixture-{Guid.NewGuid():N}");
        await using var provider = new WebView2MarketAccountAuthProvider(unusedPath);
        Require(provider.ReadCookieHeader() is null && !Directory.Exists(unusedPath),
            "匿名会话不创建浏览器配置目录");
        await VerifyPersistentSessionAsync();
        await VerifyAccountWindowAsync(unusedPath, login);
    }

    private static async Task VerifyPersistentSessionAsync()
    {
        var root = Directory.CreateTempSubdirectory("sm-market-session-fixture-");
        var installed = Path.Combine(root.FullName, "installed");
        var portable = Path.Combine(root.FullName, "portable");
        var cookieFile = Path.Combine(installed, "session.dat");
        var requests = 0;
        var backend = HttpStatusCode.OK;
        var authenticated = true;
        TaskCompletionSource? release = null;
        var lifetime = new Window();

        MarketAccountSession NewSession(string path) => new(new SkinMarketClient(new SessionFixture(async request =>
        {
            Require(request.Headers.GetValues("Cookie").Single() == StoredAuthFixture.Cookie,
                "原生复核仅发送合成账号 Cookie");
            requests++;
            if (request.RequestUri!.AbsolutePath != "/api/v1/session")
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (release is { } blocked) await blocked.Task.ConfigureAwait(false);
            return new HttpResponseMessage(backend)
            {
                Content = new StringContent(authenticated
                    ? """{"authenticated":true,"displayName":"DPAPI Fixture"}"""
                    : """{"authenticated":false}""", Encoding.UTF8, "application/json")
            };
        })), new StoredAuthFixture(path), ownsClient: true, ownsAuthProvider: true);

        try
        {
            await using (var first = NewSession(installed))
            {
                Require(await first.RefreshAsync() is null && requests == 0 && !Directory.Exists(installed),
                    "旧版本没有会话文件时跳过网络和 WebView2");
                backend = HttpStatusCode.ServiceUnavailable;
                await ThrowsAsync<HttpRequestException>(() => first.SignInAsync(lifetime, first.Client.LoginUri));
                Require(first.Account is null && !File.Exists(cookieFile), "登录票据通过服务端验证前不会落盘");

                backend = HttpStatusCode.OK;
                Require(await first.SignInAsync(lifetime, first.Client.LoginUri) is { DisplayName: "DPAPI Fixture" },
                    "首次登录通过原生会话验证");
                var encrypted = File.ReadAllBytes(cookieFile);
                Require(!Encoding.UTF8.GetString(encrypted).Contains(StoredAuthFixture.Cookie, StringComparison.Ordinal),
                    "登录票据以 Windows DPAPI 密文持久化");
                Directory.CreateDirectory(portable);
                File.Copy(cookieFile, Path.Combine(portable, Path.GetFileName(cookieFile)));
            }

            await using (var otherProfile = NewSession(portable))
            {
                var beforeCopyCheck = requests;
                Require(await otherProfile.RefreshAsync() is null && requests == beforeCopyCheck,
                    "将安装版密文复制给便携版资料后仍不能读取");
            }

            await using (var restarted = NewSession(installed))
            {
                Require(await restarted.RefreshAsync() is { DisplayName: "DPAPI Fixture" } &&
                        !Directory.Exists(Path.Combine(installed, "EBWebView")),
                    "新客户端重新解密并验证登录，无需启动账号窗口");
                backend = HttpStatusCode.ServiceUnavailable;
                await ThrowsAsync<HttpRequestException>(() => restarted.RefreshAsync());
                Require(restarted.Account is not null && File.Exists(cookieFile), "临时服务错误保留已知账号和本地票据");
                backend = HttpStatusCode.OK;
                authenticated = false;
                Require(await restarted.RefreshAsync() is null && !File.Exists(cookieFile),
                    "服务端确认票据过期后清除会话和本地文件");

                authenticated = true;
                await restarted.SignInAsync(lifetime, restarted.Client.LoginUri);
                await ThrowsAsync<SkinMarketReauthenticationException>(() => restarted.Client.GetLikeStateAsync("ayanami"));
                Require(restarted.Account is null && !File.Exists(cookieFile), "受保护请求的 401 同步清除持久会话");

                await restarted.SignInAsync(lifetime, restarted.Client.LoginUri);
            }

            await using (var canceled = NewSession(installed))
            {
                using var cancellation = new CancellationTokenSource();
                release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var pending = canceled.RefreshAsync(cancellation.Token);
                cancellation.Cancel();
                release.SetResult();
                await ThrowsAsync<OperationCanceledException>(() => pending);
                release = null;
                Require(canceled.Account is null && File.Exists(cookieFile), "取消恢复时丢弃迟到响应并保留票据");

                await canceled.RefreshAsync();
                await canceled.SignOutAsync();
                Require(canceled.Account is null && !File.Exists(cookieFile), "显式退出清除本地票据");
            }

            await using var afterSignOut = NewSession(installed);
            var beforeSignOutCheck = requests;
            Require(await afterSignOut.RefreshAsync() is null && requests == beforeSignOutCheck,
                "退出后重启保持匿名且不发会话请求");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException($"预期异常 {typeof(T).Name}。");
    }

    private sealed class StoredAuthFixture(string profile) : IMarketAccountAuthProvider
    {
        internal const string Cookie = "__Host-Ancimen.Session=synthetic-persisted-session";
        private readonly WebView2MarketAccountAuthProvider _storage = new(profile);

        public string? ReadCookieHeader() => _storage.ReadCookieHeader();
        public Task<string?> OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(Cookie);
        public void SaveCookieHeader(string cookieHeader) => _storage.SaveCookieHeader(cookieHeader);
        public void ClearCookies() => _storage.ClearCookies();
        public ValueTask DisposeAsync() => _storage.DisposeAsync();
    }

    private sealed class SessionFixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }

    private static async Task VerifyAccountWindowAsync(string profilePath, Uri login)
    {
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profilePath);
        var window = new MarketAccountWindow(environment, login)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -2_000,
            Top = -2_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var browser = (WebView2)window.FindName("AccountBrowser");
        var observedPosts = 0;
        browser.CoreWebView2InitializationCompleted += (_, args) =>
        {
            if (!args.IsSuccess) return;
            var core = browser.CoreWebView2;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, request) =>
            {
                var uri = new Uri(request.Request.Uri);
                if (uri != login)
                {
                    request.Response = environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", "");
                    return;
                }
                if (request.Request.Method == "POST")
                {
                    observedPosts++;
                    var cookie = core.CookieManager.CreateCookie("__Host-Ancimen.Session", "synthetic-popup-session", uri.Host, "/");
                    cookie.IsSecure = true;
                    cookie.IsHttpOnly = true;
                    core.CookieManager.AddOrUpdateCookie(cookie);
                    request.Response = environment.CreateWebResourceResponse(Stream.Null, 303, "See Other",
                        $"Location: {SkinMarketClient.AccountReturnPath}\r\nCache-Control: no-store");
                    return;
                }
                var page = "<html><form method='post' action='/account/login'></form><script>document.forms[0].submit()</script></html>";
                request.Response = environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(page)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
        };
        window.Show();
        try
        {
            Require(await window.Completion.WaitAsync(TimeSpan.FromSeconds(15)) && observedPosts == 1 &&
                    window.CookieHeader == "__Host-Ancimen.Session=synthetic-popup-session" && !window.IsVisible,
                "WebView2 合成登录在市场回跳时交接会话并释放窗口");
        }
        finally
        {
            if (window.IsVisible) window.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"通过：{message}");
    }
}
