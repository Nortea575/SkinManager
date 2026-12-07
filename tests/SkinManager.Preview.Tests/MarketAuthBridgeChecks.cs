using System.IO;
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
        await provider.InitializeAsync();
        Require(await provider.ReadCookieHeaderAsync() is null && !Directory.Exists(unusedPath),
            "匿名会话不创建浏览器配置目录");
        await VerifyAccountWindowAsync(unusedPath, login);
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
