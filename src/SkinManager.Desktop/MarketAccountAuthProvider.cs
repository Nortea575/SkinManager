using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

public interface IMarketAccountAuthProvider : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<string?> ReadCookieHeaderAsync(CancellationToken cancellationToken = default);
    Task OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default);
    Task ClearCookiesAsync(CancellationToken cancellationToken = default);
}

internal sealed class WebView2MarketAccountAuthProvider : IMarketAccountAuthProvider
{
    private readonly string _userDataFolder;
    private MarketAccountWindow? _activeWindow;
    private string? _cookieHeader;
    private bool _disposed;

    internal WebView2MarketAccountAuthProvider(string? userDataFolder = null)
    {
        _userDataFolder = Path.GetFullPath(userDataFolder ?? GetDefaultUserDataFolder());
    }

    internal static string GetDefaultUserDataFolder() => Path.Combine(SkinManagerPaths.UserDataDirectory, "MarketAccount");

    internal static string? BuildCookieHeader(IEnumerable<(string Name, string Value)> cookies)
    {
        const string sessionName = "__Host-Ancimen.Session";
        var values = cookies.Where(cookie =>
                (cookie.Name == sessionName || cookie.Name.StartsWith(sessionName + "C", StringComparison.Ordinal) &&
                    cookie.Name.Length > sessionName.Length + 1 &&
                    cookie.Name.AsSpan(sessionName.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0) &&
                !string.IsNullOrEmpty(cookie.Value) && !cookie.Value.Any(character => char.IsControl(character) || character == ';'))
            .Select(cookie => $"{cookie.Name}={cookie.Value}")
            .ToArray();
        return values.Length == 0 ? null : string.Join("; ", values);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<string?> ReadCookieHeaderAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_cookieHeader);
    }

    public async Task OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(startUri);
        await InitializeAsync(cancellationToken);
        if (!MarketAccountNavigationPolicy.IsAllowed(startUri, SkinMarketClient.SiteOrigin))
            throw new InvalidOperationException(AppLocalization.Get("账号窗口只允许打开本站登录或注册页面。"));
        owner.Dispatcher.VerifyAccess();

        Directory.CreateDirectory(_userDataFolder);
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _userDataFolder);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        var window = new MarketAccountWindow(environment, startUri) { Owner = owner };
        _activeWindow = window;
        window.Show();
        using var cancellation = cancellationToken.Register(() =>
            _ = window.Dispatcher.BeginInvoke(new Action(() => { if (window.IsVisible) window.Close(); })));
        try
        {
            await window.Completion.WaitAsync(cancellationToken);
            if (window.CookieHeader is { } session) _cookieHeader = session;
        }
        finally
        {
            if (ReferenceEquals(_activeWindow, window)) _activeWindow = null;
        }
    }

    public Task ClearCookiesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        _cookieHeader = null;
        if (_activeWindow is { IsVisible: true } window) window.Close();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _cookieHeader = null;
        if (_activeWindow is { IsVisible: true } window) window.Close();
        return ValueTask.CompletedTask;
    }
}
