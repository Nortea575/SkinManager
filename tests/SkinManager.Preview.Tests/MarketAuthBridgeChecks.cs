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
        Require(MarketAccountNavigationPolicy.PersonalCenterUri.AbsoluteUri == "https://ancimen.top/account" &&
                MarketAccountNavigationPolicy.IsSameOrigin(new Uri(origin, "/profile/redesigned?tab=downloads"), origin) &&
                MarketAccountNavigationPolicy.IsExternalHttps(new Uri("https://external.example/help"), origin) &&
                !MarketAccountNavigationPolicy.IsExternalHttps(new Uri("http://external.example/help"), origin) &&
                !MarketAccountNavigationPolicy.IsExternalHttps(new Uri("https://account@external.example/help"), origin),
            "个人中心直接打开本站账号地址，接受新同源路径并区分外部 HTTPS 链接");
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
        await VerifyPortalSessionAsync();
        await VerifyAccountWindowAsync(unusedPath, login, provider);
    }

    private static async Task VerifyPortalSessionAsync()
    {
        var root = Directory.CreateTempSubdirectory("sm-market-portal-session-fixture-");
        const string liveCookie = "__Host-Ancimen.Session=synthetic-live-portal-session";
        var lifetime = new Window();
        try
        {
            var provider = new StoredAuthFixture(root.FullName);
            await using var session = new MarketAccountSession(new SkinMarketClient(new SessionFixture(request =>
            {
                Require(request.RequestUri!.AbsolutePath == "/api/v1/session", "个人中心以服务端会话接口复核身份");
                var cookie = request.Headers.GetValues("Cookie").Single();
                var name = cookie == liveCookie ? "Portal Fixture" : "Restored Fixture";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"authenticated":true,"displayName":"{{name}}"}""",
                        Encoding.UTF8, "application/json")
                });
            })), provider, ownsClient: true, ownsAuthProvider: true);

            provider.SaveCookieHeader(StoredAuthFixture.Cookie);
            Require(await session.RefreshAsync() is { DisplayName: "Restored Fixture" }, "先复核旧版 DPAPI 票据");
            await session.OpenPortalAsync(lifetime);
            provider.BrowserCookieHeader = liveCookie;
            Require(await session.RefreshAsync() is { DisplayName: "Portal Fixture" } && provider.ReadCookieHeader() == liveCookie,
                "个人中心活动 Cookie 优先用于原生读取并更新加密快照");

            provider.BrowserCookieHeader = null;
            await provider.SynchronizePortalAsync();
            Require(session.Account is null && await session.RefreshAsync() is null && provider.ReadCookieHeader() is null,
                "网站退出同步清除原生账号和 DPAPI 票据，之后读取依然匿名");

            provider.BrowserCookieHeader = liveCookie;
            await provider.SynchronizePortalAsync();
            Require(session.Account is { DisplayName: "Portal Fixture" }, "网站登录经会话验证后恢复原生账号");
            await session.SignOutAsync();
            Require(session.Account is null && provider.BrowserCookieHeader is null && provider.ReadCookieHeader() is null,
                "原生退出同时清除网站 Cookie 和加密快照");
        }
        finally
        {
            root.Delete(recursive: true);
        }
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
        private Func<Task>? _synchronizePortal;
        internal string? BrowserCookieHeader { get; set; }

        public string? ReadCookieHeader() => _storage.ReadCookieHeader();
        public Task<string?> ReadCurrentCookieHeaderAsync() =>
            Task.FromResult(_synchronizePortal is null ? ReadCookieHeader() : BrowserCookieHeader);
        public Task<string?> OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(Cookie);
        public Task OpenPortalAsync(Window owner, Func<Task> synchronize, CancellationToken cancellationToken = default)
        {
            _synchronizePortal = synchronize;
            return Task.CompletedTask;
        }
        internal Task SynchronizePortalAsync() => _synchronizePortal!();
        public void SaveCookieHeader(string cookieHeader) => _storage.SaveCookieHeader(cookieHeader);
        public void ClearCookies() => _storage.ClearCookies();
        public Task ClearBrowserCookiesAsync(CancellationToken cancellationToken = default)
        {
            BrowserCookieHeader = null;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => _storage.DisposeAsync();
    }

    private sealed class SessionFixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }

    private static async Task VerifyAccountWindowAsync(string profilePath, Uri login, WebView2MarketAccountAuthProvider provider)
    {
        const string loginCookie = "__Host-Ancimen.Session=synthetic-popup-session";
        await using (var previous = new WebView2MarketAccountAuthProvider(profilePath))
            previous.SaveCookieHeader(StoredAuthFixture.Cookie);
        await using var session = new MarketAccountSession(new SkinMarketClient(new SessionFixture(request =>
        {
            var cookie = request.Headers.GetValues("Cookie").Single();
            Require(request.RequestUri!.AbsolutePath == "/api/v1/session" && (cookie == StoredAuthFixture.Cookie || cookie == loginCookie),
                "WebView2 用例只复核预设的本地会话数据");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"authenticated":true,"displayName":"Browser Fixture"}""", Encoding.UTF8, "application/json")
            });
        })), provider, ownsClient: true, ownsAuthProvider: false);
        Require(await session.RefreshAsync() is not null && !Directory.Exists(Path.Combine(profilePath, "EBWebView")),
            "启动验证旧版票据时无需新建 WebView2 资料");
        var environment = (await provider.GetBrowserSessionAsync()).Environment;
        Require(await provider.ReadCurrentCookieHeaderAsync() == StoredAuthFixture.Cookie,
            "初次启动 WebView2 时恢复已验证的旧版 DPAPI 会话");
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
                    window.CookieHeader == loginCookie && !window.IsVisible,
                "WebView2 合成登录在市场回跳时交接会话并释放窗口");
        }
        finally
        {
            if (window.IsVisible) window.Close();
        }

        var portalUri = MarketAccountNavigationPolicy.PersonalCenterUri;
        var redirectedUri = new Uri(portalUri, "/profile/redesigned?tab=downloads");
        var portal = new MarketAccountWindow(environment, portalUri, personalCenter: true)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -2_000,
            Top = -2_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var portalBrowser = (WebView2)portal.FindName("AccountBrowser");
        var requestedPages = new List<Uri>();
        var pageLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        portal.PageLoaded += (_, _) => pageLoaded.TrySetResult();
        portalBrowser.CoreWebView2InitializationCompleted += (_, args) =>
        {
            if (!args.IsSuccess) return;
            var core = portalBrowser.CoreWebView2;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, request) =>
            {
                var uri = new Uri(request.Request.Uri);
                if (uri != portalUri && uri != redirectedUri)
                {
                    request.Response = environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", "");
                    return;
                }

                requestedPages.Add(uri);
                request.Response = environment.CreateWebResourceResponse(
                    new MemoryStream(Encoding.UTF8.GetBytes("<html><body>Offline personal center</body></html>")),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
        };
        portal.Show();
        try
        {
            await pageLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var manager = portalBrowser.CoreWebView2.CookieManager;
            var cookies = await manager.GetCookiesAsync(portalUri.AbsoluteUri);
            Require(requestedPages.SequenceEqual([portalUri]) && portal.IsVisible && !portal.Completion.IsCompleted &&
                    cookies.Any(cookie => cookie.Name == "__Host-Ancimen.Session" && cookie.Value == "synthetic-popup-session"),
                "真实 WebView2 个人中心直接导航到账号页并沿用已关闭登录窗口的浏览器会话");

            pageLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            portalBrowser.CoreWebView2.Navigate(redirectedUri.AbsoluteUri);
            await pageLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Require(requestedPages.SequenceEqual([portalUri, redirectedUri]) && portal.IsVisible,
                "真实 WebView2 个人中心可在新同源路径持续浏览");

            manager.AddOrUpdateCookie(manager.CreateCookie("ancimen.lang", "en", portalUri.Host, "/"));
            Require(await provider.ReadCurrentCookieHeaderAsync() == loginCookie,
                "隐藏控制器能读取可见 WebView2 的会话 Cookie");
            await portalBrowser.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.deleteCookies",
                """{"name":"__Host-Ancimen.Session","url":"https://ancimen.top/"}""");
            Require(await session.RefreshAsync() is null && provider.ReadCookieHeader() is null &&
                    await session.RefreshAsync() is null && portal.IsVisible,
                "网站退出后的真实浏览器读取清除旧 DPAPI 票据并保持个人中心打开");

            var cookie = manager.CreateCookie("__Host-Ancimen.Session", "synthetic-popup-session", portalUri.Host, "/");
            cookie.IsSecure = true;
            cookie.IsHttpOnly = true;
            manager.AddOrUpdateCookie(cookie);
            await session.SignOutAsync();
            Require(await provider.ReadCurrentCookieHeaderAsync() is null, "原生退出清除共享资料中的身份 Cookie");
            cookies = await manager.GetCookiesAsync(portalUri.AbsoluteUri);
            Require(cookies.All(cookie => cookie.Name != "__Host-Ancimen.Session") && cookies.Any(cookie => cookie.Name == "ancimen.lang"),
                "可见 WebView2 的身份 Cookie 已同步清除并保留语言偏好");
        }
        finally
        {
            portal.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"通过：{message}");
    }
}
