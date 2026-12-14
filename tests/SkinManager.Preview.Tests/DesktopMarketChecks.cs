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

        var store = new SkinStore(Path.Combine(testRoot, "desktop-market-skins"));
        store.Initialize();
        store.Save(package, replaceExisting: false);
        string? previewed = null;
        var previewCancelled = false;
        var window = new DesktopMarketWindow(session, provider, new Version(2, 2, 0), installed =>
        {
            Check(installed.Id == package.Id && installed.Version == package.Version, "Install passes the validated package to the library");
            store.Save(installed, replaceExisting: false);
            return Task.FromResult(true);
        }, store, async (_, slug, cancellationToken) =>
        {
            previewed = slug;
            if (slug == "cancel-preview")
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                finally
                {
                    previewCancelled = cancellationToken.IsCancellationRequested;
                }
            }
        });
        var view = (WebView2)window.FindName("MarketBrowser");
        var catalogLoads = 0;
        var formPosts = 0;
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
                if (uri.AbsolutePath == "/market/submit" && e.Request.Method == "POST") formPosts++;
                var page = uri.PathAndQuery switch
                {
                    "/market?desktop=1" => $"<main id='market'>Fixture Market</main><iframe src='/market/{package.Id}'></iframe>",
                    "/market/submit" => """
                        <form action="/market/submit" method="post">
                            <textarea id="description"></textarea><input name="minimumManagerVersion">
                            <input id="submission-zip" type="file" name="package">
                        </form>
                        <script>
                            window.zipChanges = 0;
                            document.querySelector('#submission-zip').addEventListener('change', async event => {
                                window.zipChanges++;
                                const bytes = await event.target.files[0].arrayBuffer();
                                const digest = await crypto.subtle.digest('SHA-256', bytes);
                                window.zipHash = Array.from(new Uint8Array(digest), b => b.toString(16).padStart(2, '0')).join('');
                            });
                        </script>
                        """,
                    "/market/feedback" => "<main>Fixture Feedback</main>",
                    "/support" => "<main>Fixture Support</main>",
                    _ => "<main>Skin detail</main>"
                };
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(page)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess && core.Source == "https://ancimen.top/market?desktop=1")
                {
                    catalogLoads++;
                    firstDocument.TrySetResult(core);
                }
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
                window.skinManagerDesktop.version === 1 && window.skinManagerDesktop.installedStatus === true &&
                Object.isFrozen(window.skinManagerDesktop) &&
                Object.getOwnPropertyDescriptor(window, 'skinManagerDesktop').writable === false &&
                document.querySelector('iframe').contentWindow.skinManagerDesktop === undefined
                """) == "true", "Bridge marker is immutable and only injected in the top-level page");

            handler.ReleaseCheckIn.SetResult();
            await checkIn;
            await core.ExecuteScriptAsync("""
                window.fixtureChanges = 0;
                window.chrome.webview.addEventListener('message', event => {
                    if (event.data.action === 'installed-status-changed') window.fixtureChanges++;
                });
                """);
            var requestedVersions = new[]
            {
                new { slug = package.Id.ToUpperInvariant(), version = package.Version },
                new { slug = package.Id, version = package.Version + "-other" },
                new { slug = "missing-skin", version = package.Version }
            };
            var nativeRequests = handler.Requests.Count;
            Check(await ReadInstalledStatusAsync(core, requestedVersions) == "[true,false,false]",
                "Before clicking, installed status matches IDs and exact versions in request order");
            var catalog = store.GetCatalog();
            var manifestPath = Path.Combine(store.SkinsDirectory, package.Id, "skin.json");
            var manifest = File.ReadAllBytes(manifestPath);
            File.Delete(manifestPath);
            try
            {
                Check(await ReadInstalledStatusAsync(core, requestedVersions) == "[true,false,false]" &&
                      ReferenceEquals(catalog, store.GetCatalog()) && handler.Requests.Count == nativeRequests,
                    "Repeated status queries reuse the catalog snapshot without reading skin files or calling the site API");
            }
            finally
            {
                File.WriteAllBytes(manifestPath, manifest);
            }

            store.Delete(package.Id);
            await WaitForScriptAsync(core, "window.fixtureChanges", "1");
            Check(await ReadInstalledStatusAsync(core, requestedVersions) == "[false,false,false]",
                "Deleting a local package invalidates installed status on the visible catalog");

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
            await WaitForScriptAsync(core, "window.fixtureChanges", "2");
            Check(handler.Downloads == 1 && await ReadInstalledStatusAsync(core, requestedVersions) == "[true,false,false]",
                "A duplicate install message downloads once and successful installation updates status");

            window.Close();
            await WaitUntilAsync(() => !window.IsVisible && core.IsSuspended);
            store.Delete(package.Id);
            await Task.Run(() => store.Save(package, replaceExisting: false));
            store.Delete(package.Id);
            Check(await provider.ReadCurrentCookieHeaderAsync() == MarketFixture.Cookie && core.IsSuspended &&
                  ReadHiddenController(provider) is null,
                "Hidden library changes and shared cookie reads leave the existing WebView suspended");

            var requestsBeforeReopen = handler.Requests.Count;
            window.Show();
            await WaitUntilAsync(() => !core.IsSuspended);
            await WaitForScriptAsync(core, "window.fixtureChanges", "3");
            Check(ReferenceEquals(core, view.CoreWebView2) && catalogLoads == 1 && handler.Requests.Count == requestsBeforeReopen &&
                  await ReadInstalledStatusAsync(core, requestedVersions) == "[false,false,false]",
                "Reopening the same document resumes it and delivers one notification for all hidden changes");

            window.Close();
            await WaitUntilAsync(() => core.IsSuspended);
            await session.SignOutAsync();
            Check(core.IsSuspended && ReadHiddenController(provider) is null,
                "Shared sign-out updates the profile without waking or creating a market WebView");
            window.Show();
            await WaitUntilAsync(() => catalogLoads == 2);
            Check(ReferenceEquals(core, view.CoreWebView2) && await core.ExecuteScriptAsync("window.fixtureChanges") == "null" &&
                  await provider.ReadCurrentCookieHeaderAsync() is null,
                "An account change reloads the page in the same WebView on reopen");

            var accountCookie = core.CookieManager.CreateCookie("__Host-Ancimen.Session", "desktop-market-fixture", "ancimen.top", "/");
            accountCookie.IsSecure = true;
            accountCookie.IsHttpOnly = true;
            core.CookieManager.AddOrUpdateCookie(accountCookie);
            await session.RefreshAsync();

            store.Save(package, replaceExisting: false);
            var pick = window.Dispatcher.InvokeAsync(async () =>
            {
                var gallery = window.OwnedWindows.OfType<SkinGalleryWindow>().Single();
                try
                {
                    await WaitUntilAsync(() => gallery.OpenButton.IsEnabled && gallery.GalleryList.SelectedItem != null);
                    await Task.Delay(300);
                    await Program.SaveWindowScreenshotAsync(gallery, Path.Combine(Program.FindTestOutputDirectory(), "market-local-skin.png"));
                    gallery.OpenButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (gallery.IsVisible) gallery.Close(); }
            }).Task.Unwrap();
            window.LocalSubmissionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pick;
            const string attached = "已为「{0}」打包。核对表单并点击提交后才会上传。";
            await WaitUntilAsync(() => status.Text == AppLocalization.Format(attached, package.Name));
            string SubmittedZip() => ((DirectoryInfo)typeof(DesktopMarketWindow)
                .GetField("_submissionFolder", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!)
                .GetFiles("*.zip").Single().FullName;
            var firstPath = SubmittedZip();
            var exported = SkinPackageReader.ReadZipFile(firstPath);
            Check(exported.Id == package.Id && exported.Files.Count == package.Files.Count &&
                  exported.Files.All(pair => package.Files[pair.Key].SequenceEqual(pair.Value)) &&
                  await core.ExecuteScriptAsync("document.querySelector('#submission-zip').files[0].name") == JsonSerializer.Serialize(package.Id + ".zip"),
                "The market picker attaches exactly the selected local skin without library metadata");
            await WaitForScriptAsync(core, "window.zipChanges", "1");
            await core.ExecuteScriptAsync("""
                document.getElementById('description').value = 'draft';
                document.querySelector('[name=minimumManagerVersion]').value = '4.2.1';
                """);
            var videos = Path.Combine(AppContext.BaseDirectory, "fixtures", "videos");
            var draft = SkinCreation.Create("music-skin", "Market video");
            draft.SetBackgroundImage(File.ReadAllBytes(Path.Combine(videos, "loop.silent.mp4")), "clip.mp4",
                File.ReadAllBytes(Path.Combine(videos, "loop.audio.m4a")));
            draft.SetVideoCover(File.ReadAllBytes(Path.Combine(videos, "loop.cover.jpg")));
            var media = draft.BuildPackage();
            store.Save(media, replaceExisting: false);
            await window.OpenSubmissionAsync(media.Id);
            submittedPath = SubmittedZip();
            var mediaZip = File.ReadAllBytes(submittedPath);
            var attachedMedia = SkinPackageReader.ReadZipBytes(mediaZip);
            await WaitForScriptAsync(core, "window.zipHash", JsonSerializer.Serialize(Convert.ToHexStringLower(SHA256.HashData(mediaZip))));
            Check(attachedMedia.Id == media.Id && attachedMedia.Files.Count == 4 &&
                  media.Files.All(pair => attachedMedia.Files[pair.Key].AsSpan().SequenceEqual(pair.Value)) &&
                  await core.ExecuteScriptAsync("document.querySelector('#submission-zip').files[0].name") == JsonSerializer.Serialize(media.Id + ".zip"),
                "The WebView reads the same ZIP including the original video, cover and separate soundtrack");
            Check(status.Text == AppLocalization.Format(attached, media.Name) && formPosts == 0 && !File.Exists(firstPath) &&
                  await core.ExecuteScriptAsync("""
                      window.zipChanges === 2 && document.getElementById('description').value === 'draft' &&
                      document.querySelector('[name=minimumManagerVersion]').value === '4.2.1'
                      """) == "true",
                "Replacing the ZIP fires one change and preserves the draft and higher minimum version without posting");
            store.Delete(media.Id);
            store.Delete(package.Id);

            await window.OpenFeedbackAsync();
            await WaitUntilAsync(() => core.Source == "https://ancimen.top/market/feedback");
            Check(core.Source == "https://ancimen.top/market/feedback", "Feedback stays in the shared market WebView");
            window.OpenSitePage(SupportAuthorWindow.SupportUri);
            await WaitUntilAsync(() => core.Source == SupportAuthorWindow.SupportUri.AbsoluteUri);
            window.OpenSitePage(new Uri(SkinMarketClient.SiteOrigin, "/support"));
            await WaitUntilAsync(() => core.Source == "https://ancimen.top/support");
            Check(core.Source == "https://ancimen.top/support", "The support page uses the existing account WebView");
            window.ReturnFromSupport();
            await WaitUntilAsync(() => core.Source == "https://ancimen.top/market?desktop=1");

            store.Save(package, replaceExisting: false);
            var detailUri = $"https://ancimen.top/market/{package.Id}";
            var detailLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess && core.Source == detailUri)
                    detailLoaded.TrySetResult();
            };
            core.Navigate(detailUri);
            await detailLoaded.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Check(await ReadInstalledStatusAsync(core, requestedVersions[..1]) == "[true]",
                "The real market detail WebView reports its own exact installed version before a click");

            core.Navigate("https://ancimen.top/market?desktop=1");
            await WaitUntilAsync(() => catalogLoads == 3);
            await core.ExecuteScriptAsync("""
                window.chrome.webview.postMessage({version:1, action:'preview', slug:'cancel-preview'});
                """);
            await WaitUntilAsync(() => previewed == "cancel-preview");
            window.Close();
            await WaitUntilAsync(() => previewCancelled);
        }
        finally
        {
            window.ClosePermanently();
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
            "Closing during an active preview cancels it and releases the WebView and ZIP while retaining account sign-in");
    }

    private static void VerifyMessageBoundary()
    {
        const string valid = """{"version":1,"action":"install","slug":"saya"}""";
        const string market = "https://ancimen.top/market?desktop=1";
        const string detail = "https://ancimen.top/market/saya";
        Check(DesktopMarketBridge.ReadMessage(market, market, valid) is DesktopMarketBridge.SkinRequest { Action: "install", Slug: "saya" } &&
              DesktopMarketBridge.ReadMessage(detail, detail, valid) is DesktopMarketBridge.SkinRequest,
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
            Check(DesktopMarketBridge.ReadMessage(source, current, json) is null, "Bridge ignored an invalid web message");

        const string status = """
            {"version":1,"action":"installed-status","requestId":"3a896c5d-622c-431a-b650-b2c910a523af","items":[{"slug":"saya","version":"1.0.0"}]}
            """;
        Check(DesktopMarketBridge.ReadMessage(market, market, status) is DesktopMarketBridge.InstalledStatusRequest { Items.Length: 1 } &&
              DesktopMarketBridge.ReadMessage(detail, detail, status) is DesktopMarketBridge.InstalledStatusRequest,
            "Installed status accepts only bounded requests on the current catalog or matching detail");
        var multiItemStatus = status.Replace("""{"slug":"saya","version":"1.0.0"}""",
            """{"slug":"saya","version":"1.0.0"},{"slug":"saya","version":"1.0.1"}""", StringComparison.Ordinal);
        Check(DesktopMarketBridge.ReadMessage(market, market, multiItemStatus) is DesktopMarketBridge.InstalledStatusRequest { Items.Length: 2 } &&
              DesktopMarketBridge.ReadMessage(detail, detail, multiItemStatus) is null &&
              DesktopMarketBridge.ReadMessage(detail, market, status) is null,
            "Only the current catalog may batch status queries and a previous document cannot query it");
        foreach (var path in new[] { "/market/submit", "/market/SUBMISSIONS", "/market/feedback", "/market/saya/preview", "/market/other", "/account" })
        {
            var source = $"https://ancimen.top{path}";
            Check(DesktopMarketBridge.ReadMessage(source, source, status) is null, $"Installed status rejected {path}");
        }

        foreach (var json in new[]
        {
            status.Replace("3a896c5d-622c-431a-b650-b2c910a523af", "bad", StringComparison.Ordinal),
            status.Replace("saya", "../saya", StringComparison.Ordinal),
            status.Replace("1.0.0", new string('0', 129), StringComparison.Ordinal),
            status.Replace("{\"slug\":\"saya\",\"version\":\"1.0.0\"}", string.Join(',', Enumerable.Repeat("""{"slug":"saya","version":"1.0.0"}""", 33)), StringComparison.Ordinal),
            status + new string(' ', 8192)
        })
            Check(DesktopMarketBridge.ReadMessage(market, market, json) is null, "Installed status rejected a malformed or oversized payload");
    }

    private static async Task<string> ReadInstalledStatusAsync(CoreWebView2 core, object items)
    {
        var requestId = Guid.NewGuid().ToString("D");
        var request = JsonSerializer.Serialize(new { version = 1, action = "installed-status", requestId, items });
        await core.ExecuteScriptAsync($$"""
            window.fixtureReply = null;
            window.chrome.webview.addEventListener('message', function readStatus(event) {
                if (event.data.version !== 1 || event.data.action !== 'installed-status' || event.data.requestId !== '{{requestId}}') return;
                window.chrome.webview.removeEventListener('message', readStatus);
                window.fixtureReply = event.data.installed;
            });
            window.chrome.webview.postMessage({{request}});
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        string reply;
        while ((reply = await core.ExecuteScriptAsync("window.fixtureReply")) == "null")
            await Task.Delay(25, timeout.Token);
        return reply;
    }

    private static async Task WaitForScriptAsync(CoreWebView2 core, string script, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (await core.ExecuteScriptAsync(script) != expected)
            await Task.Delay(25, timeout.Token);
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
