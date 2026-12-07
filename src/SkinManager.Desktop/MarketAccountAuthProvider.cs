using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

public interface IMarketAccountAuthProvider : IAsyncDisposable
{
    string? ReadCookieHeader();
    Task<string?> OpenAsync(Window owner, Uri startUri, CancellationToken cancellationToken = default);
    void SaveCookieHeader(string cookieHeader);
    void ClearCookies();
}

internal sealed class WebView2MarketAccountAuthProvider : IMarketAccountAuthProvider
{
    private readonly string _userDataFolder;
    private readonly string _sessionPath;
    private readonly byte[] _sessionEntropy;
    private MarketAccountWindow? _activeWindow;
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
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(cookieHeader), _sessionEntropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(_userDataFolder);
        var temporaryPath = _sessionPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporaryPath, encrypted);
            File.Move(temporaryPath, _sessionPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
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
            var returned = await window.Completion.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return returned ? window.CookieHeader : null;
        }
        finally
        {
            if (ReferenceEquals(_activeWindow, window)) _activeWindow = null;
        }
    }

    public void ClearCookies()
    {
        try
        {
            File.Delete(_sessionPath);
        }
        catch (DirectoryNotFoundException)
        {
            // A first-run profile does not have a session to remove.
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        if (_activeWindow is { IsVisible: true } window) window.Close();
        return ValueTask.CompletedTask;
    }
}
