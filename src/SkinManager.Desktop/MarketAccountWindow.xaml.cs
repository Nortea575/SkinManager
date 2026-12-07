using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal partial class MarketAccountWindow : Window
{
    private readonly CoreWebView2Environment _environment;
    private readonly Uri _startUri;
    private readonly Uri _siteOrigin;
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _returnedToMarket;
    private bool _isInitializing;
    private bool _isClosed;
    private bool _isFinishing;

    internal MarketAccountWindow(CoreWebView2Environment environment, Uri startUri)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _startUri = startUri ?? throw new ArgumentNullException(nameof(startUri));
        _siteOrigin = SkinMarketClient.SiteOrigin;
        if (!MarketAccountNavigationPolicy.IsAllowed(_startUri, _siteOrigin))
        {
            throw new InvalidOperationException(AppLocalization.Get("账号窗口只允许打开本站登录、注册与账号返回页。"));
        }

        InitializeComponent();
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateWindow: false, animateClose: false);
        Loaded += MarketAccountWindow_Loaded;
        Closing += (_, _) => _completion.TrySetResult(_returnedToMarket);
        Closed += MarketAccountWindow_Closed;
    }

    internal Task<bool> Completion => _completion.Task;
    internal string? CookieHeader { get; private set; }

    private async void MarketAccountWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        _isInitializing = true;
        try
        {
            await AccountBrowser.EnsureCoreWebView2Async(_environment);
            if (_isClosed || !IsVisible)
            {
                return;
            }

            var core = AccountBrowser.CoreWebView2
                ?? throw new InvalidOperationException(AppLocalization.Get("账号页面没有完成初始化。"));
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.CookieManager.DeleteAllCookies();
            core.NavigationStarting += AccountBrowser_NavigationStarting;
            core.NewWindowRequested += AccountBrowser_NewWindowRequested;
            core.ProcessFailed += AccountBrowser_ProcessFailed;
            LocalizedUiText.SetText(AccountStatusText, "请在本站完成登录或注册；登录后会自动返回皮肤市场。");
            core.Navigate(_startUri.AbsoluteUri);
        }
        catch (Exception exception)
        {
            if (!_isClosed)
            {
                LocalizedUiText.SetText(AccountStatusText, "账号页面无法打开：{0}", exception.Message);
                AccountStatusText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorText");
            }
        }
    }

    private void AccountBrowser_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            e.Cancel = true;
            SetStatus("本站账号链接无效，已阻止导航。", isError: true);
            return;
        }

        if (MarketAccountNavigationPolicy.IsReturnToMarket(uri, _siteOrigin))
        {
            e.Cancel = true;
            _ = CaptureSessionAndCloseAsync();
            return;
        }

        if (!MarketAccountNavigationPolicy.IsAllowed(uri, _siteOrigin))
        {
            e.Cancel = true;
            SetStatus("为保护账号信息，只能在本站登录或注册。", isError: true);
        }
    }

    private void AccountBrowser_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            SetStatus("本站账号链接无效，已阻止打开。", isError: true);
            return;
        }

        if (MarketAccountNavigationPolicy.IsReturnToMarket(uri, _siteOrigin))
        {
            _ = CaptureSessionAndCloseAsync();
            return;
        }

        if (MarketAccountNavigationPolicy.IsAllowed(uri, _siteOrigin))
        {
            AccountBrowser.CoreWebView2?.Navigate(uri.AbsoluteUri);
            return;
        }

        SetStatus("只允许本站登录与注册页面，已阻止外部窗口。", isError: true);
    }

    private void AccountBrowser_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) =>
        SetStatus("账号页面意外关闭，请返回市场后重试。", isError: true);

    private async Task CaptureSessionAndCloseAsync()
    {
        if (_isFinishing || _isClosed) return;
        _isFinishing = true;
        try
        {
            LocalizedUiText.SetText(AccountStatusText, "已返回皮肤市场，正在验证账号…");
            var cookies = await AccountBrowser.CoreWebView2.CookieManager.GetCookiesAsync(_siteOrigin.AbsoluteUri);
            if (_isClosed) return;
            CookieHeader = WebView2MarketAccountAuthProvider.BuildCookieHeader(cookies.Select(cookie => (cookie.Name, cookie.Value)));
            _returnedToMarket = CookieHeader is not null;
            Close();
        }
        catch (Exception exception)
        {
            if (!_isClosed) LocalizedUiText.SetText(AccountStatusText, "账号验证失败：{0}", exception.Message);
        }
        finally
        {
            _isFinishing = false;
        }
    }

    private void ReturnButton_Click(object sender, RoutedEventArgs e) => Close();

    private void MarketAccountWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _completion.TrySetResult(_returnedToMarket);
        if (AccountBrowser.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= AccountBrowser_NavigationStarting;
            core.NewWindowRequested -= AccountBrowser_NewWindowRequested;
            core.ProcessFailed -= AccountBrowser_ProcessFailed;
            core.CookieManager.DeleteAllCookies();
        }

        AccountBrowser.Dispose();
    }

    private void SetStatus(string message, bool isError)
    {
        if (_isClosed)
        {
            return;
        }

        LocalizedUiText.SetText(AccountStatusText, message);
        AccountStatusText.SetResourceReference(TextBlock.ForegroundProperty,
            isError ? "ErrorText" : "SecondaryText");
    }
}

internal static class MarketAccountNavigationPolicy
{
    internal static bool IsAllowed(Uri target, Uri siteOrigin)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(siteOrigin);
        if (!IsSameOrigin(target, siteOrigin))
        {
            return false;
        }

        if (IsAccountPage(target) || IsReturnToMarket(target, siteOrigin)) return true;
        if (target.AbsolutePath is not ("/language/en" or "/language/zh") ||
            !target.Query.StartsWith("?returnUrl=", StringComparison.Ordinal) || target.Query.Contains('&')) return false;
        var path = Uri.UnescapeDataString(target.Query["?returnUrl=".Length..]);
        return Uri.TryCreate(siteOrigin, path, out var destination) && IsSameOrigin(destination, siteOrigin) &&
            (IsAccountPage(destination) || IsReturnToMarket(destination, siteOrigin));
    }

    internal static bool IsReturnToMarket(Uri target, Uri siteOrigin)
    {
        return IsSameOrigin(target, siteOrigin) && target.Fragment.Length == 0 &&
            (target.PathAndQuery == SkinMarketClient.AccountReturnPath || target.PathAndQuery == "/account");
    }

    private static bool IsAccountPage(Uri target) => target.AbsolutePath is
        "/account/login" or "/account/register" or "/account/forgot-password" or "/account/verify" or "/account/reset";

    private static bool IsSameOrigin(Uri target, Uri siteOrigin) =>
        target.IsAbsoluteUri && target.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        siteOrigin.IsAbsoluteUri && siteOrigin.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        target.IdnHost.Equals(siteOrigin.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        target.Port == siteOrigin.Port && string.IsNullOrEmpty(target.UserInfo);
}
