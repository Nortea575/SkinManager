using System.IO;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Extensions;
using SkinManager.Rendering;

namespace SkinManager.Desktop;

public sealed class ThemePreviewRenderer : IDisposable
{
    private const string PreviewDialogBootstrapScript = """
        (() => {
          const root = document.documentElement;
          const installKey = "__SKIN_MANAGER_PREVIEW_DIALOGS__";
          if (window[installKey]) return;

          const actionToDialog = new Map([
            ["dialog:model", "model"],
            ["dialog:attach", "attach"],
            ["dialog:workspace", "workspace"],
            ["dialog:thread-menu", "thread-menu"],
          ]);
          const dialogNames = new Set(actionToDialog.values());
          const setDialog = (name) => root.setAttribute("data-fixture-dialog", name);
          const closeDialog = () => {
            if (dialogNames.has(root.getAttribute("data-fixture-dialog"))) setDialog("none");
          };

          document.addEventListener("click", (event) => {
            const target = event.target instanceof Element ? event.target : null;
            if (!target) return;

            const action = target.closest("[data-fixture-action]")?.getAttribute("data-fixture-action");
            if (actionToDialog.has(action)) {
              event.preventDefault();
              setDialog(actionToDialog.get(action));
              return;
            }
            if (action === "dialog:none") {
              event.preventDefault();
              setDialog("none");
              return;
            }

            const overlay = target.closest("[data-fixture-dialog-overlay]");
            if (overlay && overlay === target) closeDialog();
          }, true);

          document.addEventListener("keydown", (event) => {
            if (event.key === "Escape" && dialogNames.has(root.getAttribute("data-fixture-dialog"))) {
              event.preventDefault();
              setDialog("none");
            }
          }, true);

          window[installKey] = true;
        })()
        """;
    private const string FixturePageRoutingBootstrapTemplate = """
        (() => {
          if (location.protocol !== "https:" ||
              location.hostname !== "codex-preview.invalid" ||
              !/^\/[0-9a-f]{32}\/base\//i.test(location.pathname)) return;

          const root = document.documentElement;
          const activePage = __FIXTURE_PAGE_JSON__;
          const sidebarOpen = root.getAttribute("data-fixture-sidebar") === "open";
          document.querySelector(__CODEX_APP_FRAME_SELECTOR__)?.setAttribute("data-app-shell-sidebar-open", sidebarOpen ? "true" : "false");
          for (const panel of document.querySelectorAll("[data-fixture-page-panel]")) {
            if (panel.getAttribute("data-fixture-page-panel") !== activePage) panel.remove();
          }
          const activeComposerPlacement = activePage === "home" ? "home" : "thread";
          for (const composer of document.querySelectorAll(
            '[data-codex-composer-root][data-composer-placement="home"], [data-codex-composer-root][data-composer-placement="thread"]',
          )) {
            if (composer.getAttribute("data-composer-placement") !== activeComposerPlacement) composer.remove();
          }
        })()
        """;

    private readonly WebView2 _webView;
    private readonly BasePackage _basePackage;
    private readonly string _userDataFolder;
    private readonly SemaphoreSlim _displayGate = new(1, 1);
    private static readonly HashSet<string> SelectableParts = SkinDefinitionCatalog.Components
        .Where(item => item.EditorVisible)
        .Select(item => item.Id)
        .ToHashSet(StringComparer.Ordinal);
    private Task<CoreWebView2>? _initializationTask;
    private PreviewDocument? _currentDocument;
    private TaskCompletionSource<bool>? _navigationCompletion;
    private CoreWebView2Frame? _previewFrame;
    private ulong? _hostNavigationId;
    private ulong? _frameNavigationId;
    private bool _disposed;
    private bool _isSuspended;
    private bool _currentDocumentReady;
    private bool _componentSelectionMode;
    private string? _selectedComponent;
    private bool _backgroundPositionMode;
    private long _displayRequestSequence;
    private ResolvedSkin? _currentResolvedSkin;
    private bool _isShowingOriginalImage;
    private string? _currentVideoUri;
    private MarketImage? _marketImage;
    private MarketImage? _pendingMarketImage;
    private TaskCompletionSource<bool>? _marketImageDecoded;

    public ThemePreviewRenderer(WebView2 webView, string userDataFolder, BasePackage basePackage)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
        _userDataFolder = Path.GetFullPath(userDataFolder ?? throw new ArgumentNullException(nameof(userDataFolder)));
        _basePackage = basePackage ?? throw new ArgumentNullException(nameof(basePackage));
    }

    public int ServedStylesheetRequests { get; private set; }
    public int ServedPackageResourceRequests { get; private set; }
    public int ServedBaseResourceRequests { get; private set; }
    public int BlockedExternalRequests { get; private set; }
    public int BlockedExternalNavigationRequests { get; private set; }
    public ResolvedSkin? CurrentResolvedSkin => _currentResolvedSkin;
    public bool IsShowingOriginalImage => _isShowingOriginalImage;
    internal bool HasVideoPlaybackError { get; private set; }
    public bool IsCurrentPackageReady(SkinPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return _currentDocumentReady && ReferenceEquals(_currentDocument?.Package, package);
    }

    internal bool IsCurrentPackageReady(SkinPackage package, ExtensionPreview? extension) =>
        IsCurrentPackageReady(package) && ReferenceEquals(_currentDocument!.Options.Extension, extension);

    public event EventHandler? CurrentResolvedSkinChanged;
    public event EventHandler? VideoPlaybackFailed;
    public event EventHandler<PreviewComponentSelectedEventArgs>? ComponentSelected;
    public event EventHandler<PreviewBackgroundFocusEventArgs>? BackgroundFocusChanged;
    public List<string> ServedResourcePaths { get; } = [];
    public List<string> ServedBaseResourcePaths { get; } = [];
    public List<string> ServedSkinResourcePaths { get; } = [];

    public async Task InitializeAsync()
    {
        ThrowIfDisposed();
        _ = await EnsureInitializedAsync();
    }

    public async Task SetSuspendedAsync(bool suspended)
    {
        ThrowIfDisposed();
        var initialization = _initializationTask;
        if (initialization is null || !initialization.IsCompletedSuccessfully)
        {
            return;
        }

        await _displayGate.WaitAsync();
        try
        {
            if (_disposed || _webView.CoreWebView2 is not { } core)
            {
                return;
            }

            if (suspended)
            {
                if (!_isSuspended)
                {
                    _isSuspended = await core.TrySuspendAsync();
                }
            }
            else if (_isSuspended)
            {
                core.Resume();
                _isSuspended = false;
            }
        }
        finally
        {
            _displayGate.Release();
        }
    }

    public Task<bool> DisplayBaseAsync(string appearance) =>
        DisplayAsync(null, new PreviewOptions(Appearance: appearance));

    public Task<bool> DisplayBaseAsync(PreviewOptions options) => DisplayAsync(null, options);

    public Task<bool> DisplayPackageAsync(SkinPackage package, string? appearance = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        var resolvedPreference = appearance ?? package.Appearance.ToString().ToLowerInvariant();
        return DisplayAsync(package, new PreviewOptions(Appearance: resolvedPreference));
    }

    public Task<bool> DisplayPackageAsync(SkinPackage package, PreviewOptions options)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(options);
        return DisplayAsync(package, options);
    }

    internal Task<bool> DisplayMarketAsync(NativeSkinStylePayload style, PreviewOptions options, CancellationToken cancellationToken) =>
        DisplayAsync(null, options, style, cancellationToken);

    internal async Task<bool> SetMarketImageAsync(MarketPreviewResource resource, CancellationToken cancellationToken)
    {
        var observedRequest = Volatile.Read(ref _displayRequestSequence);
        await _displayGate.WaitAsync(cancellationToken);
        try
        {
            if (!IsLatestDisplayRequest(observedRequest) || !_currentDocumentReady ||
                _currentDocument is not { MarketStyle: { Background: { } background } style } document)
            {
                return false;
            }

            var frame = _previewFrame!;
            var image = new MarketImage(Guid.NewGuid().ToString("N"), resource);
            var url = $"https://{PreviewDocumentBuilder.PreviewHost}/{document.Generation}/market/{image.Id}";
            var message = $"skin-manager-market-image|{document.Generation}|{image.Id}|";
            var decoded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingMarketImage = image;
            _marketImageDecoded = decoded;
            await frame.ExecuteScriptAsync($$"""
                (() => {
                  const image = new Image();
                  image.src = {{JsonSerializer.Serialize(url)}};
                  const report = (decoded) => window.chrome.webview.postMessage({{JsonSerializer.Serialize(message)}} + decoded);
                  image.decode().then(() => report(true), () => report(false));
                })()
                """);
            if (!await decoded.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken) ||
                !IsLatestDisplayRequest(observedRequest))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await frame.ExecuteScriptAsync(NativeSkinStyleBuilder.BuildApplyScript(
                style with { Background = background with { ImageUrl = url } }));
            if (!IsLatestDisplayRequest(observedRequest))
            {
                return false;
            }

            _marketImage = image;
            return true;
        }
        finally
        {
            _marketImageDecoded = null;
            _pendingMarketImage = null;
            _displayGate.Release();
        }
    }

    public async Task<bool> DisplayOriginalImageAsync(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ThrowIfDisposed();

        if (!SkinPackageReader.IsSupportedBackgroundPath(imagePath) || !IsSafePackagePath(imagePath))
        {
            return false;
        }

        var observedDisplaySequence = Volatile.Read(ref _displayRequestSequence);
        await _displayGate.WaitAsync();
        try
        {
            if (observedDisplaySequence != Volatile.Read(ref _displayRequestSequence) ||
                !_currentDocumentReady ||
                _currentDocument is not { Package: { } package } document ||
                !package.Files.ContainsKey(imagePath))
            {
                return false;
            }

            var requestSequence = Interlocked.Increment(ref _displayRequestSequence);
            _navigationCompletion?.TrySetResult(false);
            var core = await EnsureInitializedAsync();
            if (!IsLatestDisplayRequest(requestSequence))
            {
                return false;
            }

            ResumeIfSuspended(core);
            var imageUri = $"https://{PreviewDocumentBuilder.PreviewHost}/{document.Generation}/skin/{PreviewDocumentBuilder.EncodeRelativePath(imagePath)}";
            var isVideo = SkinPackageReader.IsSupportedVideoPath(imagePath);
            SetVideoSource(isVideo ? imageUri : null);
            var script = $$"""
                (() => {
                  const imageUri = {{JsonSerializer.Serialize(imageUri)}};
                  const root = document.documentElement;
                  const body = document.body;
                  root.style.cssText = "width:100%;height:100%;overflow:hidden;background:transparent;";
                  body.style.cssText = "margin:0;width:100vw;height:100vh;overflow:hidden;display:grid;place-items:center;background:transparent;";
                  const background = window.__SKIN_MANAGER_NATIVE_FILL__.background;
                  if ({{JsonSerializer.Serialize(isVideo)}}) {
                    for (const child of [...body.children]) {
                      if (child.id !== "skin-manager-background") child.remove();
                    }
                    background.sync({ isVideo: true, imageUrl: imageUri, fit: "contain", color: "transparent" });
                    document.querySelector("#skin-manager-background video").id = "skin-manager-original-image";
                    return;
                  }
                  background.remove();
                  body.replaceChildren();
                  const image = document.createElement("img");
                  image.id = "skin-manager-original-image";
                  image.alt = {{JsonSerializer.Serialize(AppLocalization.Get("皮肤背景原图"))}};
                  image.src = imageUri;
                  image.style.cssText = "display:block;width:100%;height:100%;max-width:100%;max-height:100%;object-fit:contain;";
                  body.appendChild(image);
                })();
                """;
            await _previewFrame!.ExecuteScriptAsync(script);
            if (!IsLatestDisplayRequest(requestSequence))
            {
                return false;
            }

            _isShowingOriginalImage = true;
            _currentDocumentReady = false;
            SetCurrentResolvedSkin(null);
            return true;
        }
        finally
        {
            _displayGate.Release();
        }
    }

    public async Task<bool> UpdatePackageStylesAsync(SkinPackage package, PreviewOptions options)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(options);
        ThrowIfDisposed();

        var scene = PreviewDocumentBuilder.NormalizeScene(options.Scene);
        var appearance = PreviewDocumentBuilder.ResolveAppearance(package, options);
        var current = _currentDocument;
        if (!_currentDocumentReady || current?.Package is not { } currentPackage ||
            !string.Equals(currentPackage.Id, package.Id, StringComparison.OrdinalIgnoreCase) ||
            !ReferenceEquals(current.Options.Extension, options.Extension) ||
            current.Options.ShowOriginalBase ||
            options.ShowOriginalBase ||
            !string.Equals(current.Options.Scene, scene, StringComparison.Ordinal) ||
            !string.Equals(current.AppearancePreference, appearance, StringComparison.Ordinal) ||
            current.Options.SidebarVisible != options.SidebarVisible)
        {
            return await DisplayAsync(package, options);
        }

        var requestSequence = Interlocked.Increment(ref _displayRequestSequence);
        _navigationCompletion?.TrySetResult(false);
        await _displayGate.WaitAsync();
        var fallback = false;
        try
        {
            if (!IsLatestDisplayRequest(requestSequence))
            {
                return false;
            }

            if (!_currentDocumentReady || _currentDocument is not { Package: { } latestPackage } latest ||
                !string.Equals(latestPackage.Id, package.Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(latest.Generation, current.Generation, StringComparison.Ordinal))
            {
                fallback = true;
            }
            else
            {
                var core = await EnsureInitializedAsync();
                if (!IsLatestDisplayRequest(requestSequence))
                {
                    return false;
                }

                ResumeIfSuspended(core);
                var updated = latest with
                {
                    Package = package,
                    Options = options with { Scene = scene, Appearance = appearance },
                    AppearancePreference = appearance
                };
                _currentDocument = updated;
                var frame = _previewFrame!;
                var currentAppearance = await GetActualAppearanceAsync(frame, updated);
                if (!IsLatestDisplayRequest(requestSequence))
                {
                    return false;
                }

                await ApplyAppearanceAsync(frame, updated, currentAppearance,
                    () => IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, updated));
                return IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, updated);
            }
        }
        finally
        {
            _displayGate.Release();
        }

        return fallback && await DisplayAsync(package, options);
    }

    public async Task SetComponentSelectionModeAsync(bool enabled, string? selectedComponent = null)
    {
        ThrowIfDisposed();
        _componentSelectionMode = enabled;
        _selectedComponent = enabled ? selectedComponent : null;
        if (_initializationTask is not { IsCompletedSuccessfully: true })
        {
            return;
        }

        await _displayGate.WaitAsync();
        try
        {
            if (!_currentDocumentReady || _currentDocument is not { } document || _disposed)
            {
                return;
            }

            await _previewFrame!.ExecuteScriptAsync(BuildComponentSelectionScript(
                _componentSelectionMode && !_backgroundPositionMode,
                document.Generation));
        }
        finally
        {
            _displayGate.Release();
        }
    }

    public async Task SetBackgroundPositionModeAsync(bool enabled)
    {
        ThrowIfDisposed();
        _backgroundPositionMode = enabled;
        if (_initializationTask is not { IsCompletedSuccessfully: true })
        {
            return;
        }

        await _displayGate.WaitAsync();
        try
        {
            if (!_currentDocumentReady || _currentDocument is not { } document || _disposed)
            {
                return;
            }

            var frame = _previewFrame!;
            if (_backgroundPositionMode)
            {
                await frame.ExecuteScriptAsync(BuildComponentSelectionScript(false, document.Generation));
                await frame.ExecuteScriptAsync(BuildBackgroundPositionScript(true, document.Generation));
            }
            else
            {
                await frame.ExecuteScriptAsync(BuildBackgroundPositionScript(false, document.Generation));
                await frame.ExecuteScriptAsync(BuildComponentSelectionScript(_componentSelectionMode, document.Generation));
            }
        }
        finally
        {
            _displayGate.Release();
        }
    }

    public async Task<string> ExecuteScriptAsync(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        await EnsureInitializedAsync();
        return _previewFrame is { } frame ? await frame.ExecuteScriptAsync(script) : "null";
    }

    internal async Task<CanvasSurfaceStyle?> ReadCanvasSurfaceStyleAsync(string componentId)
    {
        var component = JsonSerializer.Serialize(componentId);
        var json = await ExecuteScriptAsync($$"""
            (() => {
              const part = {{component}};
              const owner = [...document.querySelectorAll(`[data-skin-part="${CSS.escape(part)}"]`)]
                .find(item => item.getClientRects().length > 0 && !item.closest('[aria-hidden="true"]'));
              const fill = window.__SKIN_MANAGER_NATIVE_FILL__;
              const surface = owner ? fill?.surfaceFor(owner, part) : null;
              if (!surface) return null;
              const style = getComputedStyle(surface);
              let background = style.backgroundColor;
              let alpha = Number(background.match(/^rgba\(.*?,\s*([\d.]+)\)$/)?.[1] ?? 1);
              if (!/^rgba?\(/.test(background)) {
                const canvas = document.createElement('canvas');
                canvas.width = canvas.height = 1;
                const context = canvas.getContext('2d', { willReadFrequently: true });
                if (context) {
                  context.fillStyle = background;
                  context.fillRect(0, 0, 1, 1);
                  const [red, green, blue, opacity] = context.getImageData(0, 0, 1, 1).data;
                  alpha = opacity / 255;
                  background = `rgba(${red}, ${green}, ${blue}, ${alpha})`;
                }
              }
              return { Background: background, Radius: parseFloat(style.borderTopLeftRadius),
                FillOpacity: fill.payload?.fillOpacity?.[part]?.default ?? alpha };
            })()
            """);
        return JsonSerializer.Deserialize<CanvasSurfaceStyle>(json);
    }

    public async Task CapturePreviewAsync(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var core = await EnsureInitializedAsync();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, destination);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isSuspended = false;
        _currentDocumentReady = false;
        _componentSelectionMode = false;
        _backgroundPositionMode = false;
        Interlocked.Increment(ref _displayRequestSequence);
        _navigationCompletion?.TrySetCanceled();
        _marketImageDecoded?.TrySetCanceled();
        if (_webView.CoreWebView2 is { } core)
        {
            core.WebResourceRequested -= Core_WebResourceRequested;
            core.NavigationStarting -= Host_NavigationStarting;
            core.NavigationCompleted -= Host_NavigationCompleted;
            core.FrameCreated -= Core_FrameCreated;
            core.NewWindowRequested -= Core_NewWindowRequested;
            core.DownloadStarting -= Core_DownloadStarting;
        }

        DetachPreviewFrame();
        _webView.Dispose();
        _initializationTask = null;
        _currentDocument = null;
        _marketImage = null;
        _pendingMarketImage = null;
        _navigationCompletion = null;
        _hostNavigationId = null;
        SetCurrentResolvedSkin(null);
    }

    private async Task<bool> DisplayAsync(SkinPackage? package, PreviewOptions options,
        NativeSkinStylePayload? marketStyle = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var requestedDocument = PreviewDocumentBuilder.Build(_basePackage, package, options, marketStyle);
        var requestSequence = Interlocked.Increment(ref _displayRequestSequence);
        _navigationCompletion?.TrySetResult(false);
        await _displayGate.WaitAsync(cancellationToken);
        try
        {
            if (!IsLatestDisplayRequest(requestSequence))
            {
                return false;
            }

            var core = await EnsureInitializedAsync().WaitAsync(cancellationToken);
            if (!IsLatestDisplayRequest(requestSequence))
            {
                return false;
            }

            _isShowingOriginalImage = false;
            ResumeIfSuspended(core);

            if (_currentDocument is { } currentDocument && _currentDocumentReady &&
                CanUpdateTransparencyInPlace(currentDocument, requestedDocument))
            {
                var updatedDocument = currentDocument with { Options = requestedDocument.Options };
                _currentDocument = updatedDocument;
                var frame = _previewFrame!;
                var currentAppearance = await GetActualAppearanceAsync(frame, updatedDocument);
                if (!IsLatestDisplayRequest(requestSequence))
                {
                    return false;
                }

                await ApplyAppearanceAsync(frame, updatedDocument, currentAppearance,
                    () => IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, updatedDocument));
                return IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, updatedDocument);
            }

            var previousDocument = _currentDocument;
            var clearPreviousBackgroundPositionMode = _currentDocumentReady && previousDocument is not null && _backgroundPositionMode;
            _currentDocument = requestedDocument;
            SetVideoSource(null);
            _marketImage = null;
            _currentDocumentReady = false;
            SetCurrentResolvedSkin(null);

            if (clearPreviousBackgroundPositionMode && previousDocument is not null)
            {
                await _previewFrame!.ExecuteScriptAsync(BuildBackgroundPositionScript(false, previousDocument.Generation));
                if (!IsLatestDisplayRequest(requestSequence))
                {
                    return false;
                }
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _navigationCompletion = completion;
            _hostNavigationId = null;
            DetachPreviewFrame();
            core.Navigate(requestedDocument.HostUri);

            var success = await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            if (!success || !ReferenceEquals(_currentDocument, requestedDocument))
            {
                return false;
            }

            await ApplyPreviewAsync(_previewFrame!, requestedDocument,
                () => IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, requestedDocument) && !cancellationToken.IsCancellationRequested);
            var completed = IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, requestedDocument) && !cancellationToken.IsCancellationRequested;
            if (completed)
            {
                _currentDocumentReady = true;
            }

            return completed;
        }
        finally
        {
            _displayGate.Release();
        }
    }

    private bool IsLatestDisplayRequest(long requestSequence) =>
        !_disposed && Volatile.Read(ref _displayRequestSequence) == requestSequence;

    private void ResumeIfSuspended(CoreWebView2 core)
    {
        if (_isSuspended)
        {
            core.Resume();
            _isSuspended = false;
        }
    }

    private static bool CanUpdateTransparencyInPlace(PreviewDocument current, PreviewDocument requested) =>
        current.Package is not null && ReferenceEquals(current.Package, requested.Package) &&
        ReferenceEquals(current.Options.Extension, requested.Options.Extension) &&
        !current.Options.ShowOriginalBase && !requested.Options.ShowOriginalBase &&
        string.Equals(current.Options.Scene, requested.Options.Scene, StringComparison.Ordinal) &&
        string.Equals(current.Options.Appearance, requested.Options.Appearance, StringComparison.Ordinal) &&
        current.Options.SidebarVisible == requested.Options.SidebarVisible &&
        current.Options.UserTransparency != requested.Options.UserTransparency;

    private async Task ApplyPreviewAsync(CoreWebView2Frame frame, PreviewDocument document, Func<bool> isCurrent)
    {
        if (!isCurrent()) return;
        if (document.Options.Extension is { } extension)
        {
            // Only the verified extension runs in this frame. The document CSP still blocks page scripts and network access.
            var loaded = await frame.ExecuteScriptAsync(
                "window.__SKIN_MANAGER_PREVIEW__ = { api: 1 };\n" + extension.Script +
                "\n;typeof window.__SKIN_MANAGER_PREVIEW__.render === 'function';");
            if (loaded != "true" && isCurrent())
                throw new InvalidDataException(AppLocalization.Get("拓展预览加载失败，请在拓展市场更新或重装拓展。"));
        }
        else
        {
            await frame.ExecuteScriptAsync(BuildFixturePageRoutingBootstrap(document.FixturePage));
            if (!isCurrent()) return;
            await frame.ExecuteScriptAsync(PreviewDialogBootstrapScript);
        }
        if (!isCurrent()) return;
        if (document.MarketStyle is { } style)
        {
            await frame.ExecuteScriptAsync(NativeSkinStyleBuilder.BuildApplyScript(
                style.Background is { } background ? style with { Background = background with { ImageUrl = null } } : style));
            return;
        }

        var appearance = await GetActualAppearanceAsync(frame, document);
        if (!isCurrent()) return;
        await ApplyAppearanceAsync(frame, document, appearance, isCurrent);
        if (!isCurrent()) return;
        await frame.ExecuteScriptAsync(BuildSystemAppearanceListener(document));
        if (!isCurrent()) return;
        await frame.ExecuteScriptAsync(BuildComponentSelectionScript(_componentSelectionMode && !_backgroundPositionMode, document.Generation));
    }

    private Task<CoreWebView2> EnsureInitializedAsync()
    {
        ThrowIfDisposed();
        return _initializationTask ??= InitializeCoreAsync();
    }

    private static string BuildFixturePageRoutingBootstrap(string fixturePage)
    {
        var script = FixturePageRoutingBootstrapTemplate.Replace(
            "__FIXTURE_PAGE_JSON__",
            JsonSerializer.Serialize(fixturePage),
            StringComparison.Ordinal)
            .Replace(
                "__CODEX_APP_FRAME_SELECTOR__",
                JsonSerializer.Serialize(CodexAdapter.AppFrameSelector),
                StringComparison.Ordinal);
        return script;
    }

    private static async Task<string> GetActualAppearanceAsync(CoreWebView2Frame frame, PreviewDocument document)
    {
        if (document.AppearancePreference is "light" or "dark")
        {
            return document.AppearancePreference;
        }

        const string script = "window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';";
        var result = await frame.ExecuteScriptAsync(script);
        return JsonSerializer.Deserialize<string>(result) is "dark" ? "dark" : "light";
    }

    private async Task ApplyAppearanceAsync(CoreWebView2Frame frame, PreviewDocument document, string appearance, Func<bool> isCurrent)
    {
        if (!isCurrent()) return;
        var actualAppearance = appearance == "dark" ? SkinAppearance.Dark : SkinAppearance.Light;
        ResolvedSkin? resolvedSkin = null;
        if (document.Package is { } package && !document.Options.ShowOriginalBase)
        {
            var scene = document.Options.Scene == "conversation" ? SkinScene.Conversation : SkinScene.Home;
            resolvedSkin = SkinResolver.Resolve(package, actualAppearance, scene, ConvertUserTransparency(document.Options.UserTransparency));
        }

        await frame.ExecuteScriptAsync($"document.documentElement.setAttribute('data-theme', {JsonSerializer.Serialize(appearance)});");
        if (!isCurrent()) return;

        string? imageUrl = null;
        if (resolvedSkin?.Background is { ImagePath: { } imagePath } background)
        {
            if (background.ImageBytes is null || !document.Package!.Files.ContainsKey(imagePath))
            {
                throw new InvalidDataException(AppLocalization.Format("皮肤背景资源“{0}”不存在于当前皮肤包中。", imagePath));
            }

            imageUrl = $"https://{PreviewDocumentBuilder.PreviewHost}/{document.Generation}/skin/{PreviewDocumentBuilder.EncodeRelativePath(imagePath)}";
        }

        NativeSkinStylePayload payload;
        if (document.Options.Extension is not null)
        {
            var style = resolvedSkin is null ? "null" : SkinStyle.SerializePreviewStyle(resolvedSkin);
            var result = await frame.ExecuteScriptAsync($$"""
                (() => {
                  window.__SKIN_MANAGER_PREVIEW__.render({
                    scene: {{JsonSerializer.Serialize(document.Options.Scene)}},
                    appearance: {{JsonSerializer.Serialize(appearance)}},
                    sidebarVisible: {{JsonSerializer.Serialize(document.Options.SidebarVisible)}},
                    language: {{JsonSerializer.Serialize(AppLocalization.LanguageCode)}},
                    style: {{style}}
                  });
                  return true;
                })()
                """);
            if (!isCurrent()) return;
            if (result != "true")
                throw new InvalidDataException(AppLocalization.Get("拓展预览加载失败，请在拓展市场更新或重装拓展。"));

            // Keep the common media layer for GIF, video, original view and focus editing.
            payload = new NativeSkinStylePayload(string.Empty, new Dictionary<string, NativeFillOpacity>(),
                NativeSkinStyleBuilder.BuildBackgroundStyle(resolvedSkin?.Background, imageUrl), null);
        }
        else
        {
            payload = NativeSkinStyleBuilder.Build(resolvedSkin, imageUrl);
        }
        if (!isCurrent()) return;
        SetVideoSource(payload.Background?.IsVideo == true ? imageUrl : null);
        await frame.ExecuteScriptAsync(NativeSkinStyleBuilder.BuildApplyScript(payload));
        if (!isCurrent()) return;
        await frame.ExecuteScriptAsync(BuildBackgroundPositionScript(_backgroundPositionMode, document.Generation));
        if (isCurrent())
        {
            SetCurrentResolvedSkin(resolvedSkin);
        }
    }

    private static double? ConvertUserTransparency(double? transparency)
    {
        if (!transparency.HasValue)
        {
            return null;
        }

        if (!double.IsFinite(transparency.Value) || transparency.Value is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(transparency), AppLocalization.Get("预览面板透明度必须介于 0 到 100 之间。"));
        }

        return (100 - transparency.Value) / 100;
    }

    private static string BuildSystemAppearanceListener(PreviewDocument document)
    {
        var preferenceJson = JsonSerializer.Serialize(document.AppearancePreference);
        var generationJson = JsonSerializer.Serialize(document.Generation);
        return $$"""
            (() => {
              const key = "__SKIN_MANAGER_APPEARANCE_LISTENER__";
              const previous = window[key];
              if (previous) previous.media.removeEventListener("change", previous.handler);
              const preference = {{preferenceJson}};
              if (preference !== "system") {
                window[key] = null;
                return;
              }
              const media = window.matchMedia("(prefers-color-scheme: dark)");
              const generation = {{generationJson}};
              const handler = () => {
                const appearance = media.matches ? "dark" : "light";
                document.documentElement.setAttribute("data-theme", appearance);
                window.chrome?.webview?.postMessage(`skin-manager-appearance|${generation}|${appearance}`);
              };
              media.addEventListener("change", handler);
              window[key] = { media, handler };
            })()
            """;
    }

    private string BuildComponentSelectionScript(bool enabled, string generation)
    {
        var enabledJson = JsonSerializer.Serialize(enabled);
        var generationJson = JsonSerializer.Serialize(generation);
        var selectedJson = JsonSerializer.Serialize(_selectedComponent);
        return $$"""
            (() => {
              if (location.protocol !== "https:" || location.hostname !== "{{PreviewDocumentBuilder.PreviewHost}}" ||
                  !/^\/[0-9a-f]{32}\/base\//i.test(location.pathname)) return;
              const generation = {{generationJson}};
              if (!location.pathname.toLowerCase().startsWith(`/${generation}/base/`)) return;
              const key = "__SKIN_MANAGER_COMPONENT_PICKER__";
              let picker = window[key];
              if (!picker) {
                const mark = (owner) => {
                  document.querySelectorAll("[data-skin-editor-picked]").forEach(item => item.removeAttribute("data-skin-editor-picked"));
                  const part = owner?.getAttribute('data-skin-part');
                  const surface = owner ? window.__SKIN_MANAGER_NATIVE_FILL__?.surfaceFor(owner, part) ?? owner : null;
                  surface?.setAttribute("data-skin-editor-picked", "true");
                };
                const findPart = (event) => event.target instanceof Element ? event.target.closest("[data-skin-part]") : null;
                const handler = (event) => {
                  if (!picker.enabled || event.button !== 0) return;
                  let target = findPart(event);
                  if (!target) return;
                  event.preventDefault();
                  // 禁用的发送按钮不触发 click，点选时直接在按下阶段命中，保留原生禁用状态。
                  if (event.type === "pointerdown" && !target.matches(":disabled")) return;
                  let part = target.getAttribute("data-skin-part");
                  if (part === "composer.editor" || part === "composer.toolbar") {
                    target = target.closest('[data-skin-part="composer"]');
                    part = "composer";
                  }
                  if (!target || !part) return;
                  event.stopImmediatePropagation();
                  mark(target);
                  window.chrome?.webview?.postMessage(`skin-manager-component|${picker.generation}|${part}`);
                };
                document.addEventListener("pointerdown", handler, true);
                document.addEventListener("click", handler, true);
                picker = window[key] = { enabled: false, generation: "", mark };
              }
              picker.enabled = {{enabledJson}};
              picker.generation = generation;
              const styleId = "skin-manager-component-picker-style";
              let style = document.getElementById(styleId);
              if (!style) {
                style = document.createElement("style");
                style.id = styleId;
                document.head.appendChild(style);
              }
              style.textContent = picker.enabled
                ? `[data-skin-part] { cursor: crosshair !important; }
                   [data-skin-editor-picked="true"] { outline: 2px solid #D9FB06 !important; outline-offset: -2px !important; }
                   html[data-theme="light"] [data-skin-editor-picked="true"] { outline-color: #526700 !important; }`
                : "";
              const selected = {{selectedJson}};
              const owner = picker.enabled && selected
                ? [...document.querySelectorAll(`[data-skin-part="${CSS.escape(selected)}"]`)].find(item => item.getClientRects().length > 0)
                : null;
              picker.mark(owner);
            })()
            """;
    }

    private static string BuildBackgroundPositionScript(bool enabled, string generation)
    {
        var enabledJson = JsonSerializer.Serialize(enabled);
        var generationJson = JsonSerializer.Serialize(generation);
        return $$"""
            (() => {
              if (location.protocol !== "https:" || location.hostname !== "{{PreviewDocumentBuilder.PreviewHost}}" ||
                  !/^\/([0-9a-f]{32})\/base\//i.test(location.pathname)) return;
              const generation = {{generationJson}};
              if (!location.pathname.toLowerCase().startsWith(`/${generation.toLowerCase()}/base/`)) return;

              const key = "__SKIN_MANAGER_BACKGROUND_POSITION__";
              const layerId = "skin-manager-background-position-layer";
              const styleId = "skin-manager-background-position-style";
              let mode = window[key];
              if (!{{enabledJson}}) {
                if (mode) {
                  mode.enabled = false;
                  mode.finish("end", true);
                  mode.uninstall();
                }
                document.getElementById(layerId)?.remove();
                document.getElementById(styleId)?.remove();
                delete window[key];
                return;
              }
              if (!mode) {
                mode = window[key] = { enabled: false, generation: "", active: null, installed: false };
                mode.backgroundUrl = (image) => {
                  if (image instanceof HTMLVideoElement) return image.src;
                  const value = getComputedStyle(image).backgroundImage.trim();
                  const match = /^url\((?:"([^"]+)"|'([^']+)'|([^)]*))\)$/.exec(value);
                  return (match?.[1] || match?.[2] || match?.[3] || "").trim();
                };
                mode.readFocus = (image) => {
                  const style = getComputedStyle(image);
                  const value = image instanceof HTMLVideoElement ? style.objectPosition : style.backgroundPosition;
                  const axes = value.trim().split(/\s+/);
                  const readAxis = (part, axis) => {
                    if (/^-?(?:\d+\.?\d*|\.\d+)%$/.test(part)) return Number.parseFloat(part) / 100;
                    const word = part.toLowerCase();
                    if (word === "center") return 0.5;
                    return axis === 0
                      ? (word === "right" ? 1 : 0)
                      : (word === "bottom" ? 1 : 0);
                  };
                  return {
                    x: Math.min(1, Math.max(0, readAxis(axes[0] || "0%", 0))),
                    y: Math.min(1, Math.max(0, readAxis(axes[1] || "0%", 1))),
                  };
                };
                mode.measure = async (image, expectedUrl) => {
                  const url = mode.backgroundUrl(image);
                  if (!url || url !== expectedUrl) return null;
                  const isVideo = image instanceof HTMLVideoElement;
                  let naturalWidth = image.videoWidth;
                  let naturalHeight = image.videoHeight;
                  if (!isVideo) {
                    const probe = new Image();
                    probe.src = url;
                    try {
                      if (!(probe.complete && probe.naturalWidth > 0)) await probe.decode();
                    } catch {
                      return null;
                    }
                    naturalWidth = probe.naturalWidth;
                    naturalHeight = probe.naturalHeight;
                  }
                  if (naturalWidth <= 0 || naturalHeight <= 0 || mode.backgroundUrl(image) !== expectedUrl) return null;

                  const bounds = image.getBoundingClientRect();
                  const viewportWidth = bounds.width;
                  const viewportHeight = bounds.height;
                  if (viewportWidth <= 0 || viewportHeight <= 0) return null;
                  const style = getComputedStyle(image);
                  const size = isVideo ? style.objectFit : style.backgroundSize.trim().toLowerCase().split(",")[0].trim();
                  let renderedWidth = naturalWidth;
                  let renderedHeight = naturalHeight;
                  if (size === "cover" || size === "contain") {
                    const scaleX = viewportWidth / naturalWidth;
                    const scaleY = viewportHeight / naturalHeight;
                    const scale = size === "cover" ? Math.max(scaleX, scaleY) : Math.min(scaleX, scaleY);
                    renderedWidth *= scale;
                    renderedHeight *= scale;
                  } else if (size && size !== "auto" && size !== "auto auto") {
                    const values = size.split(/\s+/);
                    const resolveSize = (value, viewport) => {
                      if (!value || value === "auto") return null;
                      if (value.endsWith("%")) return viewport * Number.parseFloat(value) / 100;
                      const parsed = Number.parseFloat(value);
                      return Number.isFinite(parsed) ? parsed : null;
                    };
                    const width = resolveSize(values[0], viewportWidth);
                    const height = resolveSize(values[1], viewportHeight);
                    if (width !== null && height !== null) {
                      renderedWidth = width;
                      renderedHeight = height;
                    } else if (width !== null) {
                      const scale = width / naturalWidth;
                      renderedWidth = width;
                      renderedHeight *= scale;
                    } else if (height !== null) {
                      const scale = height / naturalHeight;
                      renderedWidth *= scale;
                      renderedHeight = height;
                    }
                  }
                  return {
                    spanX: viewportWidth - renderedWidth,
                    spanY: viewportHeight - renderedHeight,
                  };
                };
                mode.post = (phase, active) => {
                  const focusX = Math.min(1, Math.max(0, active.focusX));
                  const focusY = Math.min(1, Math.max(0, active.focusY));
                  window.chrome?.webview?.postMessage(
                    `skin-manager-background-focus|${mode.generation}|${phase}|${focusX.toFixed(6)}|${focusY.toFixed(6)}`,
                  );
                };
                mode.apply = (active) => {
                  const property = active.image instanceof HTMLVideoElement ? "objectPosition" : "backgroundPosition";
                  active.image.style[property] = `${(active.focusX * 100).toFixed(4)}% ${(active.focusY * 100).toFixed(4)}%`;
                };
                mode.finish = (phase, force = false) => {
                  const active = mode.active;
                  if (!active) return;
                  if (!active.geometry && !force) {
                    active.pendingFinish = phase;
                    return;
                  }
                  mode.active = null;
                  try { active.layer.releasePointerCapture(active.pointerId); } catch { }
                  mode.post(phase, active);
                };
                mode.onPointerDown = (event) => {
                  if (!mode.enabled || !event.isPrimary || event.button !== 0) return;
                  const layer = mode.layer;
                  if (!layer || event.target !== layer || document.elementFromPoint(event.clientX, event.clientY) !== layer) return;
                  const image = document.querySelector("#skin-manager-background .skin-manager-image");
                  if (!image) return;
                  const imageUrl = mode.backgroundUrl(image);
                  if (!imageUrl) return;
                  const focus = mode.readFocus(image);
                  const active = {
                    image,
                    layer,
                    imageUrl,
                    pointerId: event.pointerId,
                    startX: event.clientX,
                    startY: event.clientY,
                    lastX: event.clientX,
                    lastY: event.clientY,
                    focusX: focus.x,
                    focusY: focus.y,
                    startFocusX: focus.x,
                    startFocusY: focus.y,
                    geometry: null,
                    pendingFinish: null,
                  };
                  mode.active = active;
                  try { layer.setPointerCapture(event.pointerId); } catch { }
                  event.preventDefault();
                  event.stopImmediatePropagation();
                  mode.post("begin", active);
                  mode.measure(image, imageUrl).then((geometry) => {
                    if (mode.active !== active) return;
                    if (!geometry) {
                      mode.finish("end", true);
                      return;
                    }
                    active.geometry = geometry;
                    const movedX = active.lastX - active.startX;
                    const movedY = active.lastY - active.startY;
                    if (Math.abs(geometry.spanX) > 0.5) active.focusX = Math.min(1, Math.max(0, active.startFocusX + movedX / geometry.spanX));
                    if (Math.abs(geometry.spanY) > 0.5) active.focusY = Math.min(1, Math.max(0, active.startFocusY + movedY / geometry.spanY));
                    if (movedX !== 0 || movedY !== 0) {
                      mode.apply(active);
                      mode.post("move", active);
                    }
                    if (active.pendingFinish) mode.finish(active.pendingFinish);
                  }).catch(() => {
                    if (mode.active === active) mode.finish("end", true);
                  });
                };
                mode.onPointerMove = (event) => {
                  const active = mode.active;
                  if (!active || active.pointerId !== event.pointerId || active.pendingFinish) return;
                  event.preventDefault();
                  event.stopImmediatePropagation();
                  if (active.geometry) {
                    const deltaX = event.clientX - active.lastX;
                    const deltaY = event.clientY - active.lastY;
                    if (Math.abs(active.geometry.spanX) > 0.5) active.focusX = Math.min(1, Math.max(0, active.focusX + deltaX / active.geometry.spanX));
                    if (Math.abs(active.geometry.spanY) > 0.5) active.focusY = Math.min(1, Math.max(0, active.focusY + deltaY / active.geometry.spanY));
                    mode.apply(active);
                    mode.post("move", active);
                  }
                  active.lastX = event.clientX;
                  active.lastY = event.clientY;
                };
                mode.onPointerUp = (event) => {
                  const active = mode.active;
                  if (active?.pointerId === event.pointerId) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                    const deltaX = event.clientX - active.lastX;
                    const deltaY = event.clientY - active.lastY;
                    if (active.geometry) {
                      if (Math.abs(active.geometry.spanX) > 0.5) active.focusX = Math.min(1, Math.max(0, active.focusX + deltaX / active.geometry.spanX));
                      if (Math.abs(active.geometry.spanY) > 0.5) active.focusY = Math.min(1, Math.max(0, active.focusY + deltaY / active.geometry.spanY));
                      if (deltaX !== 0 || deltaY !== 0) {
                        mode.apply(active);
                        mode.post("move", active);
                      }
                    }
                    active.lastX = event.clientX;
                    active.lastY = event.clientY;
                    mode.finish("end");
                  }
                };
                mode.onPointerCancel = (event) => {
                  const active = mode.active;
                  if (active?.pointerId === event.pointerId) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                    active.lastX = event.clientX;
                    active.lastY = event.clientY;
                    mode.finish("end");
                  }
                };
                mode.onLostPointerCapture = (event) => {
                  if (mode.active?.pointerId === event.pointerId) mode.finish("end");
                };
                mode.install = () => {
                  if (mode.installed) return;
                  document.addEventListener("pointerdown", mode.onPointerDown, true);
                  document.addEventListener("pointermove", mode.onPointerMove, true);
                  document.addEventListener("pointerup", mode.onPointerUp, true);
                  document.addEventListener("pointercancel", mode.onPointerCancel, true);
                  document.addEventListener("lostpointercapture", mode.onLostPointerCapture, true);
                  mode.installed = true;
                };
                mode.uninstall = () => {
                  if (!mode.installed) return;
                  document.removeEventListener("pointerdown", mode.onPointerDown, true);
                  document.removeEventListener("pointermove", mode.onPointerMove, true);
                  document.removeEventListener("pointerup", mode.onPointerUp, true);
                  document.removeEventListener("pointercancel", mode.onPointerCancel, true);
                  document.removeEventListener("lostpointercapture", mode.onLostPointerCapture, true);
                  mode.installed = false;
                };
              }

              const background = document.getElementById("skin-manager-background");
              const image = background?.querySelector(".skin-manager-image") || null;
              const imageUrl = image ? mode.backgroundUrl(image) : "";
              if (mode.active && (mode.active.image !== image || mode.active.imageUrl !== imageUrl)) {
                mode.finish("end", true);
              }
              mode.enabled = true;
              mode.generation = generation;
              let layer = document.getElementById(layerId);
              if (!layer) {
                layer = document.createElement("div");
                layer.id = layerId;
                layer.setAttribute("aria-hidden", "true");
                Object.assign(layer.style, {
                  position: "fixed",
                  inset: "0",
                  zIndex: "2147483647",
                  background: "transparent",
                  pointerEvents: "auto",
                  cursor: "grab",
                  touchAction: "none",
                  userSelect: "none",
                });
                (document.body || document.documentElement).appendChild(layer);
              }
              mode.layer = layer;
              mode.install();
              if (mode.active && mode.active.image === image) mode.apply(mode.active);
            })()
            """;
    }

    private void SetVideoSource(string? uri)
    {
        if (_currentVideoUri != uri)
        {
            _currentVideoUri = uri;
            HasVideoPlaybackError = false;
        }
    }

    private void SetCurrentResolvedSkin(ResolvedSkin? resolvedSkin)
    {
        if (ReferenceEquals(_currentResolvedSkin, resolvedSkin))
        {
            return;
        }

        _currentResolvedSkin = resolvedSkin;
        CurrentResolvedSkinChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task ApplySystemAppearanceChangeAsync(CoreWebView2Frame frame, PreviewDocument document)
    {
        var requestSequence = Volatile.Read(ref _displayRequestSequence);
        await _displayGate.WaitAsync();
        try
        {
            if (_isShowingOriginalImage || !IsLatestDisplayRequest(requestSequence) || !ReferenceEquals(_currentDocument, document) ||
                document.AppearancePreference != "system")
            {
                return;
            }

            var currentAppearance = await GetActualAppearanceAsync(frame, document);
            await ApplyAppearanceAsync(frame, document, currentAppearance,
                () => IsLatestDisplayRequest(requestSequence) && ReferenceEquals(_currentDocument, document));
        }
        finally
        {
            _displayGate.Release();
        }
    }

    private async Task<CoreWebView2> InitializeCoreAsync()
    {
        Directory.CreateDirectory(_userDataFolder);
        _webView.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _userDataFolder);
        ThrowIfDisposed();
        await _webView.EnsureCoreWebView2Async(environment);
        ThrowIfDisposed();
        var core = _webView.CoreWebView2 ?? throw new InvalidOperationException(AppLocalization.Get("WebView2 初始化后没有可用的浏览器控制器。 "));
        var settings = core.Settings;
        settings.IsScriptEnabled = true;
        settings.IsWebMessageEnabled = true;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += Core_WebResourceRequested;
        core.NavigationStarting += Host_NavigationStarting;
        core.NavigationCompleted += Host_NavigationCompleted;
        core.FrameCreated += Core_FrameCreated;
        core.NewWindowRequested += Core_NewWindowRequested;
        core.DownloadStarting += Core_DownloadStarting;
        return core;
    }

    private void Core_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (!TryGetLocalPath(args.Request.Uri, out var resourceNamespace, out var generation, out var relativePath))
        {
            BlockedExternalRequests++;
            args.Response = MakeResponse(Array.Empty<byte>(), 403, "Forbidden", "text/plain; charset=utf-8");
            return;
        }

        if (_currentDocument is not { } document || !string.Equals(generation, document.Generation, StringComparison.Ordinal))
        {
            args.Response = MakeResponse(Array.Empty<byte>(), 404, "Not Found", "text/plain; charset=utf-8");
            return;
        }

        if (resourceNamespace == "viewport" && relativePath == "index.html")
        {
            args.Response = MakeResponse(PreviewDocumentBuilder.BuildHostHtml(document), 200, "OK", "text/html; charset=utf-8");
            return;
        }

        if (resourceNamespace.Equals("base", StringComparison.OrdinalIgnoreCase))
        {
            ServeBaseResource(args, document, relativePath);
            return;
        }

        if (resourceNamespace.Equals("skin", StringComparison.OrdinalIgnoreCase))
        {
            ServeSkinResource(args, document, relativePath);
            return;
        }

        if (resourceNamespace == "market")
        {
            var image = _pendingMarketImage?.Id == relativePath ? _pendingMarketImage : _marketImage;
            args.Response = image?.Id == relativePath
                ? MakeResponse(image.Resource.Bytes, 200, "OK", image.Resource.MediaType)
                : MakeResponse(Array.Empty<byte>(), 404, "Not Found", "text/plain; charset=utf-8");
            return;
        }

        BlockedExternalRequests++;
        args.Response = MakeResponse(Array.Empty<byte>(), 403, "Forbidden", "text/plain; charset=utf-8");
    }

    private void ServeBaseResource(CoreWebView2WebResourceRequestedEventArgs args, PreviewDocument document, string relativePath)
    {
        if (!IsSafePackagePath(relativePath))
        {
            args.Response = MakeResponse(Array.Empty<byte>(), 404, "Not Found", "text/plain; charset=utf-8");
            return;
        }

        byte[] bytes;
        if (relativePath.Equals(document.BasePackage.Entry, StringComparison.OrdinalIgnoreCase))
        {
            bytes = document.HtmlBytes;
            args.Response = MakeResponse(bytes, 200, "OK", "text/html; charset=utf-8");
        }
        else if (document.Options.Extension is null && document.BasePackage.Files.TryGetValue(relativePath, out bytes!))
        {
            args.Response = MakeResponse(bytes, 200, "OK", ContentTypeFor(relativePath));
        }
        else
        {
            args.Response = MakeResponse(Array.Empty<byte>(), 404, "Not Found", "text/plain; charset=utf-8");
            return;
        }

        ServedBaseResourceRequests++;
        ServedResourcePaths.Add(relativePath);
        ServedBaseResourcePaths.Add(relativePath);
        if (Path.GetExtension(relativePath).Equals(".css", StringComparison.OrdinalIgnoreCase))
        {
            ServedStylesheetRequests++;
        }
    }

    private void ServeSkinResource(CoreWebView2WebResourceRequestedEventArgs args, PreviewDocument document, string relativePath)
    {
        if (document.Package is null || !IsSafePackagePath(relativePath))
        {
            args.Response = MakeResponse(Array.Empty<byte>(), 404, "Not Found", "text/plain; charset=utf-8");
            return;
        }

        if (!document.Package.Files.TryGetValue(relativePath, out var bytes))
        {
            args.Response = MakeResponse(Array.Empty<byte>(), 404, "Not Found", "text/plain; charset=utf-8");
            return;
        }

        var mediaHeaders = SkinPackageReader.IsSupportedVideoPath(relativePath) ? args.Request.Headers : null;
        args.Response = MakeResponse(bytes, 200, "OK", ContentTypeFor(relativePath), mediaHeaders);
        ServedResourcePaths.Add(relativePath);
        ServedSkinResourcePaths.Add(relativePath);
        if (Path.GetExtension(relativePath).Equals(".css", StringComparison.OrdinalIgnoreCase))
        {
            ServedStylesheetRequests++;
        }
        else
        {
            ServedPackageResourceRequests++;
        }
    }

    private CoreWebView2WebResourceResponse MakeResponse(byte[] bytes, int statusCode, string reasonPhrase, string contentType,
        CoreWebView2HttpRequestHeaders? mediaHeaders = null)
    {
        var headers = $"Content-Type: {contentType}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
        var offset = 0;
        var count = bytes.Length;
        if (mediaHeaders is not null)
        {
            headers += "\r\nAccept-Ranges: bytes";
            if (mediaHeaders.Contains("Range") && RangeHeaderValue.TryParse(mediaHeaders.GetHeader("Range"), out var ranges)
                && ranges.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) && ranges.Ranges.Count == 1)
            {
                var range = ranges.Ranges.Single();
                var start = range.From ?? Math.Max(0, bytes.Length - range.To!.Value);
                var end = range.From.HasValue && range.To.HasValue
                    ? Math.Min(bytes.Length - 1, range.To.Value) : bytes.Length - 1;
                if (start > end)
                {
                    (statusCode, reasonPhrase, count) = (416, "Range Not Satisfiable", 0);
                    headers += $"\r\nContent-Range: bytes */{bytes.Length}";
                }
                else
                {
                    (statusCode, reasonPhrase) = (206, "Partial Content");
                    offset = (int)start;
                    count = (int)(end - start + 1);
                    headers += $"\r\nContent-Range: bytes {start}-{end}/{bytes.Length}";
                }
            }
            headers += $"\r\nContent-Length: {count}";
        }

        var content = new MemoryStream(bytes, offset, count, writable: false);
        return _webView.CoreWebView2!.Environment.CreateWebResourceResponse(content, statusCode, reasonPhrase, headers);
    }

    private void Host_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_currentDocument is not { } document || !string.Equals(args.Uri, document.HostUri, StringComparison.Ordinal))
        {
            BlockedExternalNavigationRequests++;
            args.Cancel = true;
            return;
        }

        _hostNavigationId = args.NavigationId;
    }

    private void Host_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_hostNavigationId == args.NavigationId && !args.IsSuccess)
        {
            ReportNavigationFailure(args);
        }
    }

    private void Core_FrameCreated(object? sender, CoreWebView2FrameCreatedEventArgs args)
    {
        var frame = args.Frame;
        if (frame.Name != PreviewDocumentBuilder.FrameName)
        {
            return;
        }

        _previewFrame = frame;
        frame.NavigationStarting += Frame_NavigationStarting;
        frame.NavigationCompleted += Frame_NavigationCompleted;
        frame.WebMessageReceived += Frame_WebMessageReceived;
    }

    private void DetachPreviewFrame()
    {
        if (_previewFrame is { } frame)
        {
            frame.NavigationStarting -= Frame_NavigationStarting;
            frame.NavigationCompleted -= Frame_NavigationCompleted;
            frame.WebMessageReceived -= Frame_WebMessageReceived;
            _previewFrame = null;
        }

        _frameNavigationId = null;
    }

    private void Frame_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_currentDocument is not { } document ||
            !TryGetLocalPath(args.Uri, out var resourceNamespace, out var generation, out var relativePath) ||
            !resourceNamespace.Equals("base", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(generation, document.Generation, StringComparison.Ordinal) ||
            !relativePath.Equals(document.BasePackage.Entry, StringComparison.OrdinalIgnoreCase))
        {
            BlockedExternalNavigationRequests++;
            args.Cancel = true;
            return;
        }

        _frameNavigationId = args.NavigationId;
    }

    private void Frame_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (sender is not CoreWebView2Frame frame || _currentDocument is not { } document)
        {
            return;
        }

        if (!TryGetLocalPath(args.Source, out var resourceNamespace, out var generation, out var relativePath) ||
            !resourceNamespace.Equals("base", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(generation, document.Generation, StringComparison.Ordinal) ||
            !relativePath.Equals(document.BasePackage.Entry, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string message;
        try
        {
            message = args.TryGetWebMessageAsString();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var parts = message.Split('|');
        if (parts.Length == 2 && parts[0] == "skin-manager-video-error" && parts[1] == _currentVideoUri)
        {
            HasVideoPlaybackError = true;
            VideoPlaybackFailed?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (parts.Length == 4 && parts[0] == "skin-manager-market-image" &&
            parts[1] == document.Generation && parts[2] == _pendingMarketImage?.Id)
        {
            _marketImageDecoded?.TrySetResult(parts[3] == "true");
            return;
        }

        if (parts.Length == 3 &&
            parts[0].Equals("skin-manager-component", StringComparison.Ordinal) &&
            parts[1].Equals(document.Generation, StringComparison.Ordinal) &&
            _componentSelectionMode && !_backgroundPositionMode && SelectableParts.Contains(parts[2]))
        {
            _selectedComponent = parts[2];
            ComponentSelected?.Invoke(this, new PreviewComponentSelectedEventArgs(parts[2]));
            return;
        }

        if (parts.Length == 5 &&
            parts[0].Equals("skin-manager-background-focus", StringComparison.Ordinal) &&
            parts[1].Equals(document.Generation, StringComparison.Ordinal) &&
            (parts[2] is "begin" or "move" or "end") &&
            (_backgroundPositionMode || parts[2] == "end") &&
            document.Package is not null &&
            _currentResolvedSkin?.Background?.ImagePath is not null &&
            double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var focusX) &&
            double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var focusY) &&
            double.IsFinite(focusX) && double.IsFinite(focusY) &&
            focusX is >= 0 and <= 1 && focusY is >= 0 and <= 1)
        {
            BackgroundFocusChanged?.Invoke(this, new PreviewBackgroundFocusEventArgs(parts[2], focusX, focusY));
            return;
        }

        if (document.AppearancePreference != "system" ||
            parts.Length != 3 ||
            !parts[0].Equals("skin-manager-appearance", StringComparison.Ordinal) ||
            !parts[1].Equals(document.Generation, StringComparison.Ordinal) ||
            parts[2] is not ("light" or "dark"))
        {
            return;
        }

        _ = ApplySystemAppearanceChangeAsync(frame, document);
    }

    private void Frame_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_frameNavigationId != args.NavigationId)
        {
            return;
        }

        if (args.IsSuccess)
        {
            _navigationCompletion?.TrySetResult(true);
        }
        else
        {
            ReportNavigationFailure(args);
        }
    }

    private void ReportNavigationFailure(CoreWebView2NavigationCompletedEventArgs args) =>
        _navigationCompletion?.TrySetException(new InvalidOperationException(
            AppLocalization.Format("原生基础预览文档加载失败（{0}，HTTP {1}）。 ", args.WebErrorStatus, args.HttpStatusCode)));

    private static void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args) => args.Handled = true;

    private static void Core_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args) => args.Cancel = true;

    private static bool TryGetLocalPath(string address, out string resourceNamespace, out string generation, out string relativePath)
    {
        resourceNamespace = string.Empty;
        generation = string.Empty;
        relativePath = string.Empty;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals(PreviewDocumentBuilder.PreviewHost, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        }
        catch (UriFormatException)
        {
            return false;
        }

        var firstSlash = decoded.IndexOf('/');
        var secondSlash = firstSlash < 0 ? -1 : decoded.IndexOf('/', firstSlash + 1);
        if (firstSlash <= 0 || secondSlash <= firstSlash + 1 || secondSlash == decoded.Length - 1)
        {
            return false;
        }

        generation = decoded[..firstSlash];
        resourceNamespace = decoded[(firstSlash + 1)..secondSlash];
        relativePath = decoded[(secondSlash + 1)..];
        return generation.Length == 32 && generation.All(Uri.IsHexDigit) &&
                (resourceNamespace.Equals("base", StringComparison.OrdinalIgnoreCase) ||
                 resourceNamespace.Equals("skin", StringComparison.OrdinalIgnoreCase) ||
                 resourceNamespace is "viewport" or "market") &&
               IsSafePackagePath(relativePath);
    }

    private static bool IsSafePackagePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains(':') || path.StartsWith('/'))
        {
            return false;
        }

        var segments = path.Split('/');
        return segments.All(segment => segment.Length > 0 && segment is not "." and not ".." && !segment.Any(char.IsControl));
    }

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".css" => "text/css; charset=utf-8",
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        _ => "application/octet-stream"
    };

    private sealed record MarketImage(string Id, MarketPreviewResource Resource);

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}

internal sealed record CanvasSurfaceStyle(string Background, double? Radius, double FillOpacity);

public sealed class PreviewComponentSelectedEventArgs(string componentId) : EventArgs
{
    public string ComponentId { get; } = componentId;
}

public sealed class PreviewBackgroundFocusEventArgs(string phase, double focusX, double focusY) : EventArgs
{
    public string Phase { get; } = phase;
    public double FocusX { get; } = focusX;
    public double FocusY { get; } = focusY;
}
