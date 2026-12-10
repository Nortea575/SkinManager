using System.ComponentModel;
using System.Diagnostics;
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
    private readonly bool _personalCenter;
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _returnedToMarket;
    private bool _isInitializing;
    private bool _isClosed;
    private bool _isFinishing;

    internal MarketAccountWindow(CoreWebView2Environment environment, Uri startUri, bool personalCenter = false)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _startUri = startUri ?? throw new ArgumentNullException(nameof(startUri));
        _siteOrigin = SkinMarketClient.SiteOrigin;
        _personalCenter = personalCenter;
        if (!IsAllowed(_startUri))
        {
            throw new InvalidOperationException(AppLocalization.Get("账号窗口只允许打开本站登录、注册与账号返回页。"));
        }

        InitializeComponent();
        if (_personalCenter)
        {
            Title = AppLocalization.Get("个人中心");
            AppLocalization.LanguageChanged += AccountWindow_LanguageChanged;
            AccountHeader.Visibility = Visibility.Collapsed;
        }
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateWindow: false, animateClose: false);
        Loaded += MarketAccountWindow_Loaded;
        Closing += (_, _) => _completion.TrySetResult(_returnedToMarket);
        Closed += MarketAccountWindow_Closed;
    }

    internal Task<bool> Completion => _completion.Task;
    internal string? CookieHeader { get; private set; }
    internal event EventHandler? PageLoaded;
    internal void Reload() => AccountBrowser.CoreWebView2?.Reload();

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
            core.NavigationStarting += AccountBrowser_NavigationStarting;
            core.NavigationCompleted += AccountBrowser_NavigationCompleted;
            core.NewWindowRequested += AccountBrowser_NewWindowRequested;
            core.ProcessFailed += AccountBrowser_ProcessFailed;
            if (!_personalCenter) SetStatus("请在本站完成登录或注册；登录后会自动返回皮肤市场。");
            core.Navigate(_startUri.AbsoluteUri);
        }
        catch (Exception exception)
        {
            if (!_isClosed)
            {
                SetStatus("账号页面无法打开：{0}", isError: true, exception.Message);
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

        if (!_personalCenter && MarketAccountNavigationPolicy.IsReturnToMarket(uri, _siteOrigin))
        {
            e.Cancel = true;
            _ = CaptureSessionAndCloseAsync();
            return;
        }

        if (!IsAllowed(uri))
        {
            e.Cancel = true;
            HandleExternalNavigation(uri, e.IsUserInitiated);
        }
    }

    private void AccountBrowser_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!_personalCenter || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        if (e.IsSuccess)
            AccountStatusText.Visibility = Visibility.Collapsed;
        else
            SetStatus("账号页面无法打开：{0}", isError: true, e.WebErrorStatus);
        PageLoaded?.Invoke(this, EventArgs.Empty);
    }

    private void AccountBrowser_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            SetStatus("本站账号链接无效，已阻止打开。", isError: true);
            return;
        }

        if (!_personalCenter && MarketAccountNavigationPolicy.IsReturnToMarket(uri, _siteOrigin))
        {
            _ = CaptureSessionAndCloseAsync();
            return;
        }

        if (IsAllowed(uri))
        {
            AccountBrowser.CoreWebView2?.Navigate(uri.AbsoluteUri);
            return;
        }

        var isAuthorization = Uri.TryCreate(AccountBrowser.CoreWebView2?.Source, UriKind.Absolute, out var page) &&
            MarketAccountNavigationPolicy.CanOpenExternalAuthorization(uri, page, _siteOrigin);
        HandleExternalNavigation(uri, e.IsUserInitiated, isAuthorization);
    }

    private void AccountBrowser_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) =>
        SetStatus("账号页面意外关闭，请重新打开后重试。", isError: true);

    private bool IsAllowed(Uri target) => _personalCenter
        ? MarketAccountNavigationPolicy.IsSameOrigin(target, _siteOrigin)
        : MarketAccountNavigationPolicy.IsAllowed(target, _siteOrigin);

    private void HandleExternalNavigation(Uri uri, bool isUserInitiated, bool isAuthorization = false)
    {
        if ((_personalCenter || isAuthorization) && isUserInitiated &&
            MarketAccountNavigationPolicy.IsExternalHttps(uri, _siteOrigin))
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Win32Exception)
            {
                SetStatus("无法在浏览器中打开链接。", isError: true);
            }
            return;
        }

        if (!_personalCenter) SetStatus("为保护账号信息，只能在本站登录或注册。", isError: true);
    }

    private async Task CaptureSessionAndCloseAsync()
    {
        if (_isFinishing || _isClosed) return;
        _isFinishing = true;
        try
        {
            SetStatus("已返回皮肤市场，正在验证账号…");
            var cookies = await AccountBrowser.CoreWebView2.CookieManager.GetCookiesAsync(_siteOrigin.AbsoluteUri);
            if (_isClosed) return;
            CookieHeader = WebView2MarketAccountAuthProvider.BuildCookieHeader(cookies.Select(cookie => (cookie.Name, cookie.Value)));
            _returnedToMarket = CookieHeader is not null;
            Close();
        }
        catch (Exception exception)
        {
            SetStatus("账号验证失败：{0}", isError: true, exception.Message);
        }
        finally
        {
            _isFinishing = false;
        }
    }

    private void ReturnButton_Click(object sender, RoutedEventArgs e) => Close();

    private void AccountWindow_LanguageChanged(object? sender, EventArgs e) =>
        _ = Dispatcher.InvokeAsync(() => Title = AppLocalization.Get("个人中心"));

    private void MarketAccountWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        if (_personalCenter) AppLocalization.LanguageChanged -= AccountWindow_LanguageChanged;
        _completion.TrySetResult(_returnedToMarket);
        if (AccountBrowser.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= AccountBrowser_NavigationStarting;
            core.NavigationCompleted -= AccountBrowser_NavigationCompleted;
            core.NewWindowRequested -= AccountBrowser_NewWindowRequested;
            core.ProcessFailed -= AccountBrowser_ProcessFailed;
        }

        AccountBrowser.Dispose();
    }

    private void SetStatus(string message, bool isError = false, params object?[] arguments)
    {
        if (_isClosed)
        {
            return;
        }

        LocalizedUiText.SetText(AccountStatusText, message, arguments);
        AccountStatusText.Visibility = Visibility.Visible;
        AccountStatusText.SetResourceReference(TextBlock.ForegroundProperty,
            isError ? "ErrorText" : "SecondaryText");
    }
}

internal static class MarketAccountNavigationPolicy
{
    internal static Uri PersonalCenterUri { get; } = new(SkinMarketClient.SiteOrigin, "/account");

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
        "/account/login" or "/account/register" or "/account/forgot-password" or "/account/verify" or "/account/reset" ||
        IsExternalAuthorizationPage(target);

    private static bool IsExternalAuthorizationPage(Uri target) => target.AbsolutePath is
        "/account/external/begin/github" or "/account/external/begin/google" or "/account/external/redeem";

    internal static bool CanOpenExternalAuthorization(Uri target, Uri page, Uri siteOrigin) =>
        IsSameOrigin(page, siteOrigin) && IsExternalAuthorizationPage(page) &&
        IsExternalHttps(target, siteOrigin) && target.Port == 443 &&
        ((target.IdnHost, target.AbsolutePath) is ("github.com", "/login/oauth/authorize") or
            ("accounts.google.com", "/o/oauth2/v2/auth"));

    internal static bool IsExternalHttps(Uri target, Uri siteOrigin) =>
        target.IsAbsoluteUri && target.Scheme == Uri.UriSchemeHttps && target.UserInfo.Length == 0 &&
        !IsSameOrigin(target, siteOrigin);

    internal static bool IsSameOrigin(Uri target, Uri siteOrigin) =>
        target.IsAbsoluteUri && target.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        siteOrigin.IsAbsoluteUri && siteOrigin.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        target.IdnHost.Equals(siteOrigin.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        target.Port == siteOrigin.Port && string.IsNullOrEmpty(target.UserInfo);
}
