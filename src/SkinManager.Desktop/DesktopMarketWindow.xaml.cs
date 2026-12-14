using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal partial class DesktopMarketWindow : Window
{
    private const string SubmissionPath = "/market/submit";
    private const string FeedbackPath = "/market/feedback";
    private static readonly Uri CatalogUri = new(SkinMarketClient.SiteOrigin, SkinMarketClient.AccountReturnPath);
    private Uri _initialPage = CatalogUri;
    private readonly MarketAccountSession _accountSession;
    private readonly WebView2MarketAccountAuthProvider _authProvider;
    private readonly Version _managerVersion;
    private readonly Func<SkinPackage, Task<bool>> _installPackage;
    private readonly SkinStore _store;
    private readonly Func<Window, string, CancellationToken, Task> _openPreview;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource<CoreWebView2> _browserReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2? _browser;
    private IReadOnlyList<SkinCatalogEntry>? _installedCatalog;
    private readonly Dictionary<string, string> _installedVersions = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _installCancellation;
    private DirectoryInfo? _submissionFolder;
    private string? _observedCookie;
    private ulong? _navigationId;
    private bool _synchronizingAccount;
    private bool _checkReopenedAccount;
    private int _installedStatusDirty;
    private bool _hasLoadedPage;
    private bool _browserDisposed;
    private bool _browserFailed;
    private bool _closePermanently;
    private bool _working;
    private bool _closing;
    private bool _savingPackage;

    internal DesktopMarketWindow(MarketAccountSession accountSession, WebView2MarketAccountAuthProvider authProvider,
        Version managerVersion, Func<SkinPackage, Task<bool>> installPackage, SkinStore store,
        Func<Window, string, CancellationToken, Task> openPreview)
    {
        _accountSession = accountSession;
        _authProvider = authProvider;
        _managerVersion = managerVersion;
        _installPackage = installPackage;
        _store = store;
        _openPreview = openPreview;

        InitializeComponent();
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateWindow: false, animateClose: false);
        Loaded += InitializeBrowser;
        Closing += WindowClosing;
        Closed += DisposeBrowser;
        IsVisibleChanged += WindowVisibilityChanged;
        _store.CatalogChanged += CatalogChanged;
    }

    private SkinMarketClient Client => _accountSession.Client;

    private async void InitializeBrowser(object sender, RoutedEventArgs e)
    {
        Loaded -= InitializeBrowser;
        var cancellationToken = _lifetime.Token;
        SetStatus("正在打开皮肤市场…");
        try
        {
            var environment = await _authProvider.GetEnvironmentAsync().WaitAsync(cancellationToken);
            await MarketBrowser.EnsureCoreWebView2Async(environment);
            cancellationToken.ThrowIfCancellationRequested();

            var core = MarketBrowser.CoreWebView2;
            _browser = core;
            await _accountSession.RegisterMarketBrowserAsync(_authProvider, core, cancellationToken);
            _observedCookie = _authProvider.ReadCookieHeader();
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NavigationStarting += NavigationStarting;
            core.NavigationCompleted += NavigationCompleted;
            core.HistoryChanged += HistoryChanged;
            core.NewWindowRequested += NewWindowRequested;
            core.WebMessageReceived += WebMessageReceived;
            core.ProcessFailed += ProcessFailed;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(DesktopMarketBridge.DocumentScript);
            cancellationToken.ThrowIfCancellationRequested();

            NavigationBar.IsEnabled = true;
            core.Navigate(_initialPage.AbsoluteUri);
            _browserReady.TrySetResult(core);
        }
        catch (Exception exception)
        {
            _browserReady.TrySetCanceled();
            if (!_closing)
            {
                _browserFailed = true;
                ReleaseBrowser();
                SetStatus("皮肤市场无法打开：{0}", isError: true, exception.Message);
            }
        }
    }

    private void NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
            MarketAccountNavigationPolicy.IsSameOrigin(uri, SkinMarketClient.SiteOrigin))
        {
            _navigationId = e.NavigationId;
            return;
        }

        e.Cancel = true;
        if (uri is not null && e.IsUserInitiated && !e.IsRedirected)
            OpenExternalLink(uri);
    }

    private async void NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_navigationId == e.NavigationId)
            _navigationId = null;

        if (!_working && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            if (e.IsSuccess)
                StatusBar.Visibility = Visibility.Collapsed;
            else
                SetStatus("皮肤市场无法打开：{0}", isError: true, e.WebErrorStatus);
        }

        if (!e.IsSuccess)
            return;

        _hasLoadedPage = true;
        SendInstalledStatusChanged();
        await SynchronizeAccountAsync();
    }

    private async Task SynchronizeAccountAsync()
    {
        if (!IsVisible || _synchronizingAccount || _closing || _browserFailed || !_hasLoadedPage)
            return;

        _synchronizingAccount = true;
        var cancellationToken = _lifetime.Token;
        try
        {
            do
            {
                var reloadIfChanged = _checkReopenedAccount;
                _checkReopenedAccount = false;
                var cookie = await _authProvider.ReadCurrentCookieHeaderAsync();
                cancellationToken.ThrowIfCancellationRequested();
                if (cookie != _observedCookie)
                {
                    await _accountSession.RefreshAsync(cancellationToken);
                    _observedCookie = cookie;
                    if (reloadIfChanged && IsVisible && _navigationId is null)
                        _browser?.Reload();
                }
            } while (_checkReopenedAccount && IsVisible);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
        }
        finally
        {
            _synchronizingAccount = false;
        }
    }

    private void HistoryChanged(object? sender, object e) => BackButton.IsEnabled = MarketBrowser.CanGoBack;

    private void NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
            return;

        if (MarketAccountNavigationPolicy.IsSameOrigin(uri, SkinMarketClient.SiteOrigin))
            MarketBrowser.CoreWebView2.Navigate(uri.AbsoluteUri);
        else if (e.IsUserInitiated)
            OpenExternalLink(uri);
    }

    private void OpenExternalLink(Uri uri)
    {
        if (!MarketAccountNavigationPolicy.IsExternalHttps(uri, SkinMarketClient.SiteOrigin))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            SetStatus("无法在浏览器中打开链接。", isError: true);
        }
    }

    private void ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited))
            return;

        _browserFailed = true;
        _lifetime.Cancel();
        NavigationBar.IsEnabled = false;
        SetStatus("皮肤市场页面意外关闭，请重新打开后重试。", isError: true);
        if (!IsVisible)
            _ = Dispatcher.BeginInvoke(ClosePermanently);
    }

    private async void WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closing || _browserFailed || _browser is not { } core)
            return;

        var request = DesktopMarketBridge.ReadMessage(e.Source, core.Source, e.WebMessageAsJson);
        if (request is DesktopMarketBridge.InstalledStatusRequest installedStatus)
        {
            if (!IsVisible)
            {
                Interlocked.Exchange(ref _installedStatusDirty, 1);
                return;
            }

            try
            {
                var versions = GetInstalledVersions();
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                {
                    version = 1,
                    action = DesktopMarketBridge.InstalledStatusAction,
                    requestId = installedStatus.RequestId,
                    installed = installedStatus.Items.Select(item => versions.GetValueOrDefault(item.Slug) == item.Version).ToArray()
                }));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(exception);
            }
            return;
        }

        if (!IsVisible || _working || request is not DesktopMarketBridge.SkinRequest skin)
            return;

        if (skin.Action == "install")
            await InstallAsync(skin.Slug);
        else
        {
            _working = true;
            try
            {
                await _openPreview(this, skin.Slug, _lifetime.Token);
            }
            catch (OperationCanceledException) when (_closing || _browserFailed)
            {
            }
            catch (Exception exception)
            {
                if (!_closing)
                    SetStatus("无法打开皮肤预览：{0}", isError: true, exception.Message);
            }
            finally
            {
                _working = false;
            }
        }
    }

    private async Task InstallAsync(string slug)
    {
        _working = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _installCancellation = cancellation;
        var cancellationToken = cancellation.Token;
        CancelInstallButton.Visibility = Visibility.Visible;
        CancelInstallButton.IsEnabled = true;

        try
        {
            SetStatus("正在读取市场皮肤信息…");
            var item = await Client.GetItemAsync(slug, cancellationToken);
            if (!CanInstall(item))
                return;

            SetStatus("正在验证下载所需的市场账号…");
            await _accountSession.RefreshAsync(cancellationToken);
            var progress = new Progress<SkinMarketDownloadProgress>(value =>
            {
                if (_closing || _savingPackage || cancellationToken.IsCancellationRequested || _installCancellation != cancellation)
                    return;
                InstallProgress.Value = value.BytesReceived * 100d / value.TotalBytes;
                SetStatus("正在下载“{0}” · {1}%", false, item.Name, (int)InstallProgress.Value);
            });

            SkinPackage package;
            var prompted = false;
            while (true)
            {
                if (_accountSession.Account is null)
                {
                    SetStatus("请登录市场账号以继续下载。");
                    if (await _accountSession.SignInAsync(this, Client.LoginUri, cancellationToken) is null)
                    {
                        SetStatus("请登录市场账号后重试下载。");
                        return;
                    }

                    prompted = true;
                    item = await Client.GetItemAsync(slug, cancellationToken);
                    if (!CanInstall(item))
                        return;
                }

                InstallProgress.Value = 0;
                InstallProgress.Visibility = Visibility.Visible;
                SetStatus("正在下载“{0}”…", false, item.Name);
                try
                {
                    package = await Client.DownloadPackageAsync(item, _managerVersion, progress, cancellationToken);
                    break;
                }
                catch (SkinMarketReauthenticationException) when (!prompted)
                {
                    InstallProgress.Visibility = Visibility.Collapsed;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            _savingPackage = true;
            InstallProgress.Visibility = Visibility.Collapsed;
            CancelInstallButton.Visibility = Visibility.Collapsed;
            SetStatus("文件已通过校验，正在保存到本地皮肤库…");
            if (await _installPackage(package))
                SetStatus("已将“{0}” v{1}加入本地皮肤库。需要时可手动连接并应用。", false, item.Name, item.Version);
            else
                SetStatus("已取消替换，现有皮肤未更改。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus("下载已取消。");
        }
        catch (SkinMarketReauthenticationException)
        {
            SetStatus("请重新登录市场账号后重试下载。", isError: true);
        }
        catch (Exception exception)
        {
            SetStatus("下载或安装失败：{0}", isError: true, exception.Message);
        }
        finally
        {
            _savingPackage = false;
            _working = false;
            _installCancellation = null;
            if (!_closing)
            {
                InstallProgress.Visibility = Visibility.Collapsed;
                CancelInstallButton.Visibility = Visibility.Collapsed;
            }
        }
    }

    private bool CanInstall(SkinMarketItem item)
    {
        if (!item.DownloadAvailable)
            SetStatus("该皮肤已暂停下载。", isError: true);
        else if (!SkinMarketClient.IsManagerCompatible(item, _managerVersion, out var reason))
            SetStatus("{0}", isError: true, reason);
        else if (GetInstalledVersions().GetValueOrDefault(item.Id) == item.Version)
            SetStatus("此版本已安装。");
        else
            return true;

        return false;
    }

    private Dictionary<string, string> GetInstalledVersions()
    {
        var catalog = _store.GetCatalog();
        if (!ReferenceEquals(_installedCatalog, catalog))
        {
            _installedVersions.Clear();
            foreach (var entry in catalog)
                _installedVersions.TryAdd(entry.Id, entry.Version);
            _installedCatalog = catalog;
        }

        return _installedVersions;
    }

    private void CatalogChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _installedStatusDirty, 1) == 0)
            _ = Dispatcher.InvokeAsync(SendInstalledStatusChanged, DispatcherPriority.Background);
    }

    private void SendInstalledStatusChanged()
    {
        if (Volatile.Read(ref _installedStatusDirty) == 0 || !IsVisible || _closing || _browserFailed ||
            _navigationId is not null || _browser is not { } core)
            return;

        try
        {
            if (DesktopMarketBridge.IsMarketPage(core.Source) && Interlocked.Exchange(ref _installedStatusDirty, 0) != 0)
                core.PostWebMessageAsJson(DesktopMarketBridge.InstalledStatusChangedMessage);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            Interlocked.Exchange(ref _installedStatusDirty, 1);
            Debug.WriteLine(exception);
        }
    }

    internal void OpenSitePage(Uri uri)
    {
        if (_browserReady.Task.IsCompletedSuccessfully)
            _browser!.Navigate(uri.AbsoluteUri);
        else
            _initialPage = uri;
    }

    internal void ReturnFromSupport()
    {
        if (_browser?.Source is { Length: > 0 } source && new Uri(source).AbsolutePath.StartsWith("/support", StringComparison.Ordinal))
            OpenSitePage(CatalogUri);
    }

    internal async Task OpenFeedbackAsync()
    {
        if (_browserFailed)
            return;

        try
        {
            var core = await _browserReady.Task.WaitAsync(_lifetime.Token);
            core.Navigate(new Uri(SkinMarketClient.SiteOrigin, FeedbackPath).AbsoluteUri);
        }
        catch (OperationCanceledException)
        {
            // Closing the market or failing browser initialization cancels the queued navigation.
        }
    }

    private async void LocalSubmissionButton_Click(object sender, RoutedEventArgs e) => await OpenSubmissionAsync();

    internal async Task OpenSubmissionAsync(string? skinId = null)
    {
        if (_browserFailed)
            return;

        if (_working)
        {
            SetStatus("请在当前市场操作完成后再打开投稿。", isError: true);
            return;
        }

        _working = true;
        var cancellationToken = _lifetime.Token;
        DirectoryInfo? temporaryFolder = null;
        try
        {
            skinId ??= SkinGalleryWindow.PickForSubmission(this, _store);
            if (skinId is null) return;

            var package = await Task.Run(() => _store.LoadSkin(skinId), cancellationToken);
            if (SkinMarketClient.SubmissionBackgroundIssue(package) is { } issue)
            {
                SetStatus(issue, isError: true);
                return;
            }
            var core = await _browserReady.Task.WaitAsync(cancellationToken);
            var account = await _accountSession.RefreshAsync(cancellationToken);
            if (account is null)
            {
                SetStatus("请登录市场账号后投稿。");
                if (await _accountSession.SignInAsync(this, Client.LoginUri, cancellationToken) is null)
                    return;
            }

            SetStatus("正在准备本地皮肤 ZIP…");
            temporaryFolder = Directory.CreateTempSubdirectory("SkinManager-submission-");
            var zipPath = Path.Combine(temporaryFolder.FullName, package.Id + ".zip");
            await Task.Run(() => SkinStore.ExportZip(package, zipPath), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(zipPath).Length > SkinMarketClient.MaxDownloadBytes)
                throw new InvalidDataException(AppLocalization.Get("市场皮肤包大小无效或超过 64 MB 上限。"));

            await SelectSubmissionArchiveAsync(core, zipPath, cancellationToken);
            _submissionFolder?.Delete(recursive: true);
            _submissionFolder = temporaryFolder;
            temporaryFolder = null;
            SetStatus("已为「{0}」打包。核对表单并点击提交后才会上传。", false, package.Name);
        }
        catch (OperationCanceledException) when (_closing || _browserFailed || _browserReady.Task.IsCanceled)
        {
        }
        catch (Exception exception)
        {
            SetStatus("无法准备皮肤投稿：{0}", isError: true, exception.Message);
        }
        finally
        {
            _working = false;
            temporaryFolder?.Delete(recursive: true);
        }
    }

    private static async Task SelectSubmissionArchiveAsync(CoreWebView2 core, string zipPath, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigationId = null;
        var submissionUri = new Uri(SkinMarketClient.SiteOrigin, SubmissionPath);

        void Starting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (e.Uri == submissionUri.AbsoluteUri)
                navigationId = e.NavigationId;
        }

        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.NavigationId == navigationId)
                completion.TrySetResult(e);
        }

        core.NavigationStarting += Starting;
        core.NavigationCompleted += Completed;
        try
        {
            if (core.Source != submissionUri.AbsoluteUri)
            {
                core.Navigate(submissionUri.AbsoluteUri);
                var navigation = await completion.Task.WaitAsync(cancellationToken);
                if (!navigation.IsSuccess || core.Source != submissionUri.AbsoluteUri)
                    throw new InvalidOperationException(AppLocalization.Get("网站没有打开投稿表单。"));
            }

            const string findFileInput = """
                location.origin === 'https://ancimen.top' && location.pathname === '/market/submit'
                    ? document.querySelector('input#submission-zip[type=file][name=package]') : null
                """;
            var script = JsonSerializer.Serialize(new { expression = findFileInput });
            using var result = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", script));
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.RootElement.GetProperty("result").TryGetProperty("objectId", out var objectId))
                throw new InvalidOperationException(AppLocalization.Get("网站投稿表单没有皮肤 ZIP 选取框。"));

            var fileInput = JsonSerializer.Serialize(new { objectId = objectId.GetString(), files = new[] { zipPath } });
            await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", fileInput);
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            core.NavigationStarting -= Starting;
            core.NavigationCompleted -= Completed;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => MarketBrowser.GoBack();

    private void CatalogButton_Click(object sender, RoutedEventArgs e) => MarketBrowser.CoreWebView2.Navigate(CatalogUri.AbsoluteUri);

    private void AccountButton_Click(object sender, RoutedEventArgs e) =>
        MarketBrowser.CoreWebView2.Navigate(MarketAccountNavigationPolicy.PersonalCenterUri.AbsoluteUri);

    private async void FeedbackButton_Click(object sender, RoutedEventArgs e) => await OpenFeedbackAsync();

    private void CancelInstallButton_Click(object sender, RoutedEventArgs e)
    {
        CancelInstallButton.IsEnabled = false;
        _installCancellation?.Cancel();
    }

    private void SetStatus(string text, bool isError = false, params object?[] arguments)
    {
        if (_closing)
            return;

        LocalizedUiText.SetText(MarketStatus, text, arguments);
        MarketStatus.SetResourceReference(TextBlock.ForegroundProperty, isError ? "ErrorText" : "SecondaryText");
        StatusBar.Visibility = Visibility.Visible;
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_closePermanently)
            return;

        if (_savingPackage)
        {
            e.Cancel = true;
            return;
        }

        if (_working || !_hasLoadedPage || _browserFailed || _navigationId is not null || !IsVisible || _browser is not { } core)
            return;

        e.Cancel = true;
        Hide();
        _ = SuspendBrowserAsync(core);
    }

    private async Task SuspendBrowserAsync(CoreWebView2 core)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (IsVisible || _closing || _browserFailed)
            return;

        try
        {
            await core.TrySuspendAsync();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            Debug.WriteLine(exception);
        }
    }

    private async void WindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && _hasLoadedPage)
        {
            _checkReopenedAccount = true;
            SendInstalledStatusChanged();
            await SynchronizeAccountAsync();
        }
    }

    internal void ClosePermanently()
    {
        if (_closing)
            return;

        _closePermanently = true;
        Close();
    }

    private void DisposeBrowser(object? sender, EventArgs e)
    {
        _closing = true;
        _lifetime.Cancel();
        _browserReady.TrySetCanceled();
        _store.CatalogChanged -= CatalogChanged;
        ReleaseBrowser();
        _submissionFolder?.Delete(recursive: true);
        _lifetime.Dispose();
    }

    private void ReleaseBrowser()
    {
        if (_browserDisposed)
            return;

        _browserDisposed = true;
        if (_browser is { } core)
        {
            _authProvider.UnregisterMarketBrowser(core);
            core.NavigationStarting -= NavigationStarting;
            core.NavigationCompleted -= NavigationCompleted;
            core.HistoryChanged -= HistoryChanged;
            core.NewWindowRequested -= NewWindowRequested;
            core.WebMessageReceived -= WebMessageReceived;
            core.ProcessFailed -= ProcessFailed;
            _browser = null;
        }

        MarketBrowser.Dispose();
    }
}
