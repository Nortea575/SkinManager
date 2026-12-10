using System.Diagnostics;
using System.Net;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal sealed class MarketAccountSession : IAsyncDisposable
{
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly bool _ownsClient;
    private readonly bool _ownsAuthProvider;
    private bool _isBusy;
    private bool _disposed;

    internal MarketAccountSession(
        SkinMarketClient client,
        IMarketAccountAuthProvider? authProvider,
        bool ownsClient,
        bool ownsAuthProvider)
    {
        Client = client ?? throw new ArgumentNullException(nameof(client));
        AuthProvider = authProvider;
        _ownsClient = ownsClient;
        _ownsAuthProvider = ownsAuthProvider;
        Client.SessionInvalidated += Client_SessionInvalidated;
    }

    internal SkinMarketClient Client { get; }
    internal IMarketAccountAuthProvider? AuthProvider { get; }
    internal SkinMarketAccount? Account => Client.Account;
    internal bool IsBusy => _isBusy;

    internal event EventHandler? StateChanged;

    internal async Task RestoreAndCheckInAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (AuthProvider is not { } provider)
            return;

        SkinMarketAccount? account = null;
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            if (provider.ReadCookieHeader() is { } cookie)
                account = await VerifyCookieAsync(provider, cookie, cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }

        if (account is not null)
            await Client.AutomaticCheckInAsync(account.SessionId, cancellationToken);
    }

    internal async Task RegisterMarketBrowserAsync(WebView2MarketAccountAuthProvider provider, CoreWebView2 core,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            await provider.RegisterMarketBrowserAsync(core, cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal async Task<SkinMarketAccount?> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (AuthProvider is not { } provider)
        {
            return Client.Account;
        }

        await _operationGate.WaitAsync(cancellationToken);
        SetBusy(true);
        try
        {
            return await RefreshCurrentCookieAsync(provider, cancellationToken);
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    internal async Task<SkinMarketAccount?> SignInAsync(
        Window owner,
        Uri startUri,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(startUri);
        var provider = AuthProvider
            ?? throw new InvalidOperationException("当前窗口没有启用账号登录。");
        await _operationGate.WaitAsync(cancellationToken);
        SetBusy(true);
        try
        {
            var cookieHeader = await provider.OpenAsync(owner, startUri, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return cookieHeader is null
                ? Client.Account
                : await VerifyCookieAsync(provider, cookieHeader, cancellationToken);
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    internal async Task OpenPortalAsync(Window owner, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var provider = AuthProvider
            ?? throw new InvalidOperationException(AppLocalization.Get("当前窗口没有启用账号登录。"));
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            await provider.OpenPortalAsync(owner, SynchronizePortalAsync, cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken);
        SetBusy(true);
        try
        {
            if (AuthProvider is { } provider)
            {
                await provider.ClearBrowserCookiesAsync(cancellationToken);
                provider.ClearCookies();
            }
            Client.ClearAccount();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    internal async Task<SkinMarketFeedbackResult> SubmitFeedbackAsync(
        string title,
        string message,
        string appVersion,
        string? attachmentPath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken);
        SetBusy(true);
        try
        {
            if (AuthProvider is { } provider && await RefreshCurrentCookieAsync(provider, cancellationToken) is null)
                throw new SkinMarketReauthenticationException(HttpStatusCode.Unauthorized);
            return await Client.SubmitFeedbackAsync(title, message, appVersion, attachmentPath, cancellationToken);
        }
        catch (SkinMarketReauthenticationException)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            throw;
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    internal void NotifyAccountChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _operationGate.WaitAsync();
        try
        {
            Client.SessionInvalidated -= Client_SessionInvalidated;
            if (_ownsAuthProvider && AuthProvider is not null)
            {
                await AuthProvider.DisposeAsync();
            }

            if (_ownsClient)
            {
                Client.Dispose();
            }
        }
        finally
        {
            _operationGate.Release();
            _operationGate.Dispose();
        }
    }

    private void Client_SessionInvalidated(object? sender, EventArgs e) => AuthProvider?.ClearCookies();

    private async Task SynchronizePortalAsync()
    {
        if (_disposed || AuthProvider is not { } provider) return;
        await _operationGate.WaitAsync();
        try
        {
            if (!_disposed) await RefreshCurrentCookieAsync(provider, CancellationToken.None);
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<SkinMarketAccount?> RefreshCurrentCookieAsync(IMarketAccountAuthProvider provider,
        CancellationToken cancellationToken)
    {
        var cookieHeader = await provider.ReadCurrentCookieHeaderAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return await VerifyCookieAsync(provider, cookieHeader, cancellationToken);
    }

    private async Task<SkinMarketAccount?> VerifyCookieAsync(IMarketAccountAuthProvider provider, string? cookieHeader,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(cookieHeader))
        {
            provider.ClearCookies();
            Client.ClearAccount();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return null;
        }

        var account = await Client.RefreshAccountAsync(() => cookieHeader, (verifiedHeader, authenticated) =>
        {
            if (authenticated)
            {
                provider.SaveCookieHeader(verifiedHeader);
            }
            else
            {
                provider.ClearCookies();
                Client.ClearAccount();
            }
        }, cancellationToken);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return account;
    }

    private void SetBusy(bool value)
    {
        _isBusy = value;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(MarketAccountSession));
        }
    }
}
