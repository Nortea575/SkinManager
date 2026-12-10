using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;
using SkinManager.Market;

namespace SkinManager.Preview.Tests;

internal static class DesktopMarketChecks
{
    internal static async Task RunAsync(string testRoot, byte[] bytes)
    {
        VerifyMessageBoundary();
        VerifyExternalAccountNavigation();
        var package = SkinPackageReader.ReadZipBytes(bytes);
        var handler = new MarketFixture(package, bytes);
        var profile = Path.Combine(testRoot, "desktop-market-profile");
        var provider = new WebView2MarketAccountAuthProvider(profile);
        await using var session = new MarketAccountSession(new SkinMarketClient(handler), provider,
            ownsClient: true, ownsAuthProvider: true);

        await session.RestoreAndCheckInAsync();
        Check(handler.Requests.Count == 0 && !Directory.Exists(profile), "Anonymous startup leaves the browser and site idle");
        provider.SaveCookieHeader(MarketFixture.Cookie);
        var checkIn = session.RestoreAndCheckInAsync();
        await handler.CheckInStarted.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Check(!Directory.Exists(Path.Combine(profile, "EBWebView")) && session.Account?.DisplayName == "Fixture",
            "Saved account is verified and check-in starts without WebView2");

        string? installedVersion = null;
        string? previewed = null;
        var window = new DesktopMarketWindow(session, provider, new Version(2, 2, 0), installed =>
        {
            Check(installed.Id == package.Id && installed.Version == package.Version, "Install passes the validated package to the library");
            installedVersion = installed.Version;
            return Task.FromResult(true);
        }, _ => installedVersion, (_, slug, _) =>
        {
            previewed = slug;
            return Task.CompletedTask;
        });
        var view = (WebView2)window.FindName("MarketBrowser");
        var firstDocument = new TaskCompletionSource<CoreWebView2>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.CoreWebView2InitializationCompleted += (_, result) =>
        {
            if (!result.IsSuccess)
            {
                firstDocument.TrySetException(result.InitializationException);
                return;
            }

            var core = view.CoreWebView2;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                var uri = new Uri(e.Request.Uri);
                var page = uri.PathAndQuery switch
                {
                    "/market?desktop=1" => $"<main id='market'>Fixture Market</main><iframe src='/market/{package.Id}'></iframe>",
                    "/market/submit" => "<form action='/market/submit' method='post'><input id='submission-zip' type='file' name='package'></form>",
                    "/market/feedback" => "<main>Fixture Feedback</main>",
                    _ => "<main>Skin detail</main>"
                };
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(page)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess && core.Source == "https://ancimen.top/market?desktop=1")
                    firstDocument.TrySetResult(core);
            };
        };

        string? submittedPath = null;
        try
        {
            window.Show();
            var core = await firstDocument.Task.WaitAsync(TimeSpan.FromSeconds(12));
            Check(!checkIn.IsCompleted && ReadHiddenController(provider) is null,
                "Market creates only its visible WebView while check-in is still running");
            Check(await provider.ReadCurrentCookieHeaderAsync() == MarketFixture.Cookie,
                "Market WebView receives the restored shared profile cookie");
            Check(await core.ExecuteScriptAsync("""
                window.skinManagerDesktop.version === 1 && Object.isFrozen(window.skinManagerDesktop) &&
                Object.getOwnPropertyDescriptor(window, 'skinManagerDesktop').writable === false &&
                document.querySelector('iframe').contentWindow.skinManagerDesktop === undefined
                """) == "true", "Bridge marker is immutable and only injected in the top-level page");

            handler.ReleaseCheckIn.SetResult();
            await checkIn;
            await core.ExecuteScriptAsync($$"""
                document.querySelector('iframe').contentWindow.chrome.webview.postMessage({version:1, action:'preview', slug:'{{package.Id}}'});
                window.chrome.webview.postMessage({version:1, action:'preview', slug:'next-skin'});
                """);
            await WaitUntilAsync(() => previewed == "next-skin");
            Check(previewed == "next-skin", "Only the top-level page dispatches a native preview");

            handler.PauseDownloads = true;
            await core.ExecuteScriptAsync($$"""
                window.chrome.webview.postMessage({version:1, action:'install', slug:'{{package.Id}}'});
                """);
            var status = (TextBlock)window.FindName("MarketStatus");
            await WaitUntilAsync(() => status.Text == AppLocalization.Get("该皮肤已暂停下载。"));
            Check(handler.Downloads == 0, "Paused details never start a ZIP download");
            handler.PauseDownloads = false;

            await core.ExecuteScriptAsync($$"""
                window.chrome.webview.postMessage({version:1, action:'install', slug:'{{package.Id}}'});
                window.chrome.webview.postMessage({version:1, action:'install', slug:'{{package.Id}}'});
                """);
            await WaitUntilAsync(() => installedVersion == package.Version);
            Check(handler.Downloads == 1, "A duplicate install message shares one operation");

            await window.OpenSubmissionAsync(path =>
            {
                submittedPath = path;
                File.WriteAllBytes(path, bytes);
            });
            Check(await core.ExecuteScriptAsync("document.querySelector('#submission-zip').files[0].name") == "\"skin.zip\"" &&
                  status.Text == AppLocalization.Get("已选中本地皮肤 ZIP。请检查网站表单后提交。"),
                "Local submission selects the exported ZIP in the original website form without submitting");

            await window.OpenFeedbackAsync();
            await WaitUntilAsync(() => core.Source == "https://ancimen.top/market/feedback");
            Check(core.Source == "https://ancimen.top/market/feedback", "Feedback stays in the shared market WebView");
        }
        finally
        {
            window.Close();
            handler.ReleaseCheckIn.TrySetResult();
        }

        var browserDisposed = false;
        try
        {
            _ = view.CoreWebView2;
        }
        catch (ObjectDisposedException)
        {
            browserDisposed = true;
        }
        Check(submittedPath is not null && !File.Exists(submittedPath) && browserDisposed &&
              ReadHiddenController(provider) is null && await provider.ReadCurrentCookieHeaderAsync() == MarketFixture.Cookie,
            "Closing releases the market WebView and submission ZIP while retaining account sign-in");
    }

    private static void VerifyMessageBoundary()
    {
        const string valid = """{"version":1,"action":"install","slug":"saya"}""";
        const string market = "https://ancimen.top/market?desktop=1";
        const string detail = "https://ancimen.top/market/saya";
        Check(DesktopMarketBridge.TryReadMessage(market, market, valid, out var action, out var slug) &&
              action == "install" && slug == "saya" &&
              DesktopMarketBridge.TryReadMessage(detail, detail, valid, out _, out _),
            "Desktop bridge accepts the current catalog and matching market details");
        foreach (var (source, current, json) in new[]
        {
            (detail, market, valid), ("https://foreign.test/market", "https://foreign.test/market", valid),
            ("https://ancimen.top/account", "https://ancimen.top/account", valid),
            ("https://ancimen.top/market/another-skin", "https://ancimen.top/market/another-skin", valid),
            (market, market, valid.Replace("saya", "../saya", StringComparison.Ordinal)),
            (market, market, valid.Replace("install", "submit", StringComparison.Ordinal)),
            (market, market, valid.Replace("1", "2", StringComparison.Ordinal)), (market, market, "{")
        })
            Check(!DesktopMarketBridge.TryReadMessage(source, current, json, out _, out _), "Bridge ignored an invalid web message");
    }

    private static void VerifyExternalAccountNavigation()
    {
        var site = SkinMarketClient.SiteOrigin;
        var begin = new Uri(site, "/account/external/begin/github");
        var redeem = new Uri(site, "/account/external/redeem");
        var github = new Uri("https://github.com/login/oauth/authorize");
        var google = new Uri("https://accounts.google.com/o/oauth2/v2/auth");
        Check(MarketAccountNavigationPolicy.IsAllowed(begin, site) &&
              MarketAccountNavigationPolicy.IsAllowed(redeem, site) &&
              MarketAccountNavigationPolicy.CanOpenExternalAuthorization(github, begin, site) &&
              MarketAccountNavigationPolicy.CanOpenExternalAuthorization(google, redeem, site) &&
              !MarketAccountNavigationPolicy.CanOpenExternalAuthorization(github, new Uri(site, "/account/login"), site) &&
              !MarketAccountNavigationPolicy.CanOpenExternalAuthorization(new Uri("https://github.com/other"), begin, site),
            "Install sign-in supports the site's confirmation-code flow and opens only its provider authorization links");
    }

    private static object? ReadHiddenController(WebView2MarketAccountAuthProvider provider) =>
        typeof(WebView2MarketAccountAuthProvider).GetField("_browserSession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(provider);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {message}");
    }

    private sealed class MarketFixture(SkinPackage package, byte[] bytes) : HttpMessageHandler
    {
        internal const string Cookie = "__Host-Ancimen.Session=desktop-market-fixture";
        private const string FormCookie = "__Host-Ancimen.Form=desktop-checkin-fixture";
        internal List<string> Requests { get; } = [];
        internal TaskCompletionSource CheckInStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseCheckIn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool PauseDownloads { get; set; }
        internal int Downloads { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Check(uri.Host == "ancimen.top", "Native fixture requests use the market origin");
            var cookie = request.Headers.TryGetValues("Cookie", out var values) ? values.Single() : null;
            Requests.Add(uri.AbsolutePath);
            if (uri.AbsolutePath == "/api/v1/session")
            {
                Check(cookie == Cookie, "Saved browser session is passed to the existing verification endpoint");
                return Json(new { authenticated = true, displayName = "Fixture" });
            }
            if (uri.AbsolutePath == "/account/checkin/automatic")
            {
                if (request.Method == HttpMethod.Get)
                {
                    Check(cookie == Cookie, "Automatic check-in GET carries the verified account cookie only");
                    CheckInStarted.SetResult();
                    await ReleaseCheckIn.Task.WaitAsync(cancellationToken);
                    var form = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                            <form method="post" action="/account/checkin/automatic">
                            <input type="hidden" name="__RequestVerificationToken" value="fixture-token" />
                            </form>
                            """, Encoding.UTF8, "text/html")
                    };
                    form.Headers.Add("Set-Cookie", FormCookie + "; Path=/; Secure; HttpOnly");
                    return form;
                }

                Check(request.Method == HttpMethod.Post && cookie == $"{Cookie}; {FormCookie}" &&
                      await request.Content!.ReadAsStringAsync(cancellationToken) == "__RequestVerificationToken=fixture-token",
                    "Automatic check-in POST reuses the same account and anti-forgery token");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (uri.AbsolutePath == $"/api/v1/skins/{package.Id}")
            {
                Check(cookie is null, "Public detail lookup sends no authenticated cookie");
                return Json(new
                {
                    id = package.Id, name = package.Name, version = package.Version, appearance = "system",
                    downloadUrl = $"/api/v1/skins/{package.Id}/download", downloadAvailable = !PauseDownloads,
                    sha256 = Convert.ToHexString(SHA256.HashData(bytes)), size = bytes.LongLength,
                    skinFormatVersion = package.Definition.FormatVersion, minManagerVersion = "2.1.0",
                    availableAppearances = package.Definition.Variants.Keys.Select(appearance => appearance.ToString().ToLowerInvariant())
                });
            }
            Check(uri.AbsolutePath == $"/api/v1/skins/{package.Id}/download" && cookie == Cookie,
                "Installer requests the authenticated package endpoint");
            Downloads++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };
    }
}
