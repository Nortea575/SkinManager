using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

public interface IMarketAccountAuthProvider : IAsyncDisposable
{
    string? ReadCookieHeader();
    Task<string?> ReadCurrentCookieHeaderAsync() => Task.FromResult(ReadCookieHeader());
    Task<string?> OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default);
    Task OpenPortalAsync(Window owner, Func<Task> synchronize, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    void SaveCookieHeader(string cookieHeader);
    void ClearCookies();
    Task ClearBrowserCookiesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class WebView2MarketAccountAuthProvider : IMarketAccountAuthProvider
{
    private const string SessionCookieName = "__Host-Ancimen.Session";
    private static readonly IntPtr MessageOnlyWindow = new(-3);
    private readonly string _userDataFolder;
    private readonly string _sessionPath;
    private readonly byte[] _sessionEntropy;
    private Task<CoreWebView2Environment>? _environment;
    private Task<BrowserSession>? _browserSession;
    private CoreWebView2? _marketBrowser;
    private volatile string? _verifiedCookieHeader;
    private MarketAccountWindow? _loginWindow;
    private MarketAccountWindow? _portalWindow;
    private bool _disposed;

    internal WebView2MarketAccountAuthProvider(string? userDataFolder = null)
    {
        _userDataFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder ?? GetDefaultUserDataFolder()));
        _sessionPath = Path.Combine(_userDataFolder, "session.dat");
        _sessionEntropy = Encoding.UTF8.GetBytes("SkinManager.MarketAccount:" + _userDataFolder.ToUpperInvariant());
    }

    internal static string GetDefaultUserDataFolder() => Path.Combine(SkinManagerPaths.UserDataDirectory, "MarketAccount");

    internal static string? BuildCookieHeader(IEnumerable<(string Name, string Value)> cookies)
    {
        var values = cookies.Where(cookie =>
                IsSessionCookie(cookie.Name) &&
                !string.IsNullOrEmpty(cookie.Value) && !cookie.Value.Any(character => char.IsControl(character) || character == ';'))
            .OrderBy(cookie => cookie.Name, StringComparer.Ordinal)
            .Select(cookie => $"{cookie.Name}={cookie.Value}")
            .ToArray();
        return values.Length == 0 ? null : string.Join("; ", values);
    }

    public string? ReadCookieHeader()
    {
        try
        {
            var encrypted = File.ReadAllBytes(_sessionPath);
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, _sessionEntropy, DataProtectionScope.CurrentUser));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (CryptographicException)
        {
            // A copied profile or a damaged credential cannot be read in this profile.
            return null;
        }
    }

    public void SaveCookieHeader(string cookieHeader)
    {
        if (ReadCookieHeader() == cookieHeader)
        {
            _verifiedCookieHeader = cookieHeader;
            return;
        }

        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(cookieHeader), _sessionEntropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(_userDataFolder);
        var temporaryPath = _sessionPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporaryPath, encrypted);
            File.Move(temporaryPath, _sessionPath, overwrite: true);
            _verifiedCookieHeader = cookieHeader;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public async Task<string?> ReadCurrentCookieHeaderAsync()
    {
        if (_marketBrowser is { } market)
            return await ReadBrowserCookieHeaderAsync(market.CookieManager);
        return _browserSession is { } session ? await ReadBrowserCookieHeaderAsync(await session) : ReadCookieHeader();
    }

    public async Task<string?> OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(startUri);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!MarketAccountNavigationPolicy.IsAllowed(startUri, SkinMarketClient.SiteOrigin))
            throw new InvalidOperationException(AppLocalization.Get("账号窗口只允许打开本站登录或注册页面。"));
        owner.Dispatcher.VerifyAccess();

        var environment = _marketBrowser is null
            ? (await GetBrowserSessionAsync()).Environment
            : await GetEnvironmentAsync();
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        var window = new MarketAccountWindow(environment, startUri) { Owner = owner };
        _loginWindow = window;
        window.Show();
        using var cancellation = cancellationToken.Register(() =>
            _ = window.Dispatcher.BeginInvoke(new Action(() => { if (window.IsVisible) window.Close(); })));
        try
        {
            var returned = await window.Completion.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return returned ? window.CookieHeader : null;
        }
        finally
        {
            _loginWindow = null;
        }
    }

    public async Task OpenPortalAsync(Window owner, Func<Task> synchronize, CancellationToken cancellationToken = default)
    {
        owner.Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_portalWindow is { } current)
        {
            current.Activate();
            return;
        }

        var browser = await GetBrowserSessionAsync();
        var observedCookie = await ReadBrowserCookieHeaderAsync(browser);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        var window = new MarketAccountWindow(browser.Environment, MarketAccountNavigationPolicy.PersonalCenterUri,
            personalCenter: true) { Owner = owner };
        _portalWindow = window;
        var checking = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += async (_, _) =>
        {
            if (checking) return;
            checking = true;
            try
            {
                var cookie = await ReadBrowserCookieHeaderAsync(browser);
                if (cookie != observedCookie && window.IsVisible)
                {
                    await synchronize();
                    observedCookie = cookie;
                }
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(exception);
            }
            finally
            {
                checking = false;
            }
        };
        window.PageLoaded += async (_, _) =>
        {
            if (!_disposed) await synchronize();
        };
        window.Closed += async (_, _) =>
        {
            timer.Stop();
            _portalWindow = null;
            if (!_disposed) await synchronize();
        };
        window.Show();
        timer.Start();
    }

    public void ClearCookies()
    {
        _verifiedCookieHeader = null;
        try
        {
            File.Delete(_sessionPath);
        }
        catch (DirectoryNotFoundException)
        {
            // A first-run profile does not have a session to remove.
        }
    }

    public async Task ClearBrowserCookiesAsync(CancellationToken cancellationToken = default)
    {
        if (_marketBrowser is null && _browserSession is null && !Directory.Exists(Path.Combine(_userDataFolder, "EBWebView"))) return;
        var core = _marketBrowser ?? (await GetBrowserSessionAsync()).Controller.CoreWebView2;
        var url = SkinMarketClient.SiteOrigin.AbsoluteUri;
        var cookies = await core.CookieManager.GetCookiesAsync(url);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var cookie in cookies.Where(cookie => IsSessionCookie(cookie.Name)))
        {
            // CookieManager deletes asynchronously without a completion token. Wait for deletion before reloading the portal.
            var parameters = JsonSerializer.Serialize(new { name = cookie.Name, url });
            await core.CallDevToolsProtocolMethodAsync("Network.deleteCookies", parameters);
        }
        _portalWindow?.Reload();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _loginWindow?.Close();
        _portalWindow?.Close();
        if (_browserSession is { } session && session.IsCompletedSuccessfully)
            (await session).Controller.Close();
    }

    internal async Task<BrowserSession> GetBrowserSessionAsync()
    {
        var session = _browserSession ??= CreateBrowserSessionAsync();
        try
        {
            return await session;
        }
        catch
        {
            if (ReferenceEquals(_browserSession, session)) _browserSession = null;
            throw;
        }
    }

    internal async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var environment = _environment ??= CoreWebView2Environment.CreateAsync(userDataFolder: _userDataFolder);
        try
        {
            return await environment;
        }
        catch
        {
            if (ReferenceEquals(_environment, environment)) _environment = null;
            throw;
        }
    }

    internal async Task RegisterMarketBrowserAsync(CoreWebView2 core, CancellationToken cancellationToken)
    {
        await SeedVerifiedCookieAsync(core.CookieManager);
        cancellationToken.ThrowIfCancellationRequested();
        _marketBrowser = core;
    }

    internal void UnregisterMarketBrowser(CoreWebView2 core)
    {
        if (ReferenceEquals(_marketBrowser, core)) _marketBrowser = null;
    }

    private async Task<BrowserSession> CreateBrowserSessionAsync()
    {
        var environment = await GetEnvironmentAsync();
        var controller = await environment.CreateCoreWebView2ControllerAsync(MessageOnlyWindow);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var browser = new BrowserSession(environment, controller);
            await SeedVerifiedCookieAsync(controller.CoreWebView2.CookieManager);
            return browser;
        }
        catch
        {
            controller.Close();
            throw;
        }
    }

    private async Task SeedVerifiedCookieAsync(CoreWebView2CookieManager manager)
    {
        if (await ReadBrowserCookieHeaderAsync(manager) is not null || _verifiedCookieHeader is not { } restored)
            return;

        foreach (var part in restored.Split("; "))
        {
            var separator = part.IndexOf('=');
            var name = part[..separator];
            if (!IsSessionCookie(name)) continue;
            var cookie = manager.CreateCookie(name, part[(separator + 1)..], SkinMarketClient.SiteOrigin.Host, "/");
            cookie.IsSecure = true;
            cookie.IsHttpOnly = true;
            manager.AddOrUpdateCookie(cookie);
        }
    }

    private static Task<string?> ReadBrowserCookieHeaderAsync(BrowserSession browser) =>
        ReadBrowserCookieHeaderAsync(browser.Controller.CoreWebView2.CookieManager);

    private static async Task<string?> ReadBrowserCookieHeaderAsync(CoreWebView2CookieManager manager)
    {
        var cookies = await manager.GetCookiesAsync(SkinMarketClient.SiteOrigin.AbsoluteUri);
        return BuildCookieHeader(cookies.Select(cookie => (cookie.Name, cookie.Value)));
    }

    private static bool IsSessionCookie(string name) => name == SessionCookieName ||
        name.StartsWith(SessionCookieName + "C", StringComparison.Ordinal) && name.Length > SessionCookieName.Length + 1 &&
        name.AsSpan(SessionCookieName.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0;

    internal sealed record BrowserSession(CoreWebView2Environment Environment, CoreWebView2Controller Controller);
}
