using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Extensions;

namespace SkinManager.Claude;

public sealed class ClaudeExtension : ISkinExtension, IDisposable
{
    private readonly ConfirmedPage _page = new(ClaudeAutoLaunch.Probe);
    private readonly CancellationTokenSource _lifetime = new();
    private string? _approval;
    private BackgroundSession? _background;
    private bool _automatic;
    private bool _working;
    public string Id => "claude";
    public string Version => "1.5.1";
    public bool BackgroundLoadingEnabled => _background?.Enabled == true;
    internal string? LastPathTaken { get; private set; }

    public void Initialize(string dataDirectory)
    {
        _approval = Path.Combine(dataDirectory, "automatic-v1.enabled");
        try { _automatic = File.Exists(_approval) && File.ReadAllText(_approval).Trim() == "1"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _automatic = false; }
        _background = new BackgroundSession(dataDirectory, _page, _lifetime.Token);
        _ = _background.StartAsync();
    }

    internal void EnableAutomatic()
    {
        if (_approval is not null) File.WriteAllText(_approval, "1");
        _automatic = true;
    }

    public ExtensionStatus Inspect() => new(true, _background?.Status ?? (AppLocalization.IsEnglish
        ? "Hold Shift while clicking Apply to open advanced options."
        : "按住 Shift 点击「应用皮肤」可打开高级选项。"));

    public ExtensionState ReadState()
    {
        _background?.Observe();
        return _page.Read();
    }
    public ExtensionPreview LoadPreview() => new(Version, Snippets.Preview);

    public Task<string> ApplyAsync(SkinPackage package, SkinAppearance appearance, double? transparency,
        double volume, CancellationToken token) => DispatchAsync(package, appearance, transparency, volume, token);

    public Task<string> RestoreAsync(CancellationToken token) =>
        DispatchAsync(null, SkinAppearance.System, null, 0, token);

    public Task<string> SetVolumeAsync(double volume, CancellationToken token)
    {
        // Volume is embedded in the next package. No command was sent to the current page.
        token.ThrowIfCancellationRequested();
        return Task.FromResult(string.Empty);
    }

    public async Task UninstallAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var app = Desktop();
        var accepted = await app.Dispatcher.InvokeAsync(() =>
        {
            if (_working || _background?.Busy == true) throw Busy();
            return new DeliveryWindow(null, uninstall: true).Ask(Owner(app), token);
        });
        if (!accepted)
            throw new OperationCanceledException(AppLocalization.IsEnglish ? "Removal cancelled." : "已取消卸载。", token);
        _background?.Disable();
        if (_approval is not null) File.Delete(_approval);
        _automatic = false;
        _page.Invalidate();
    }

    private static Application Desktop() => Application.Current ?? throw new InvalidOperationException(AppLocalization.IsEnglish
        ? "Open SkinManager Desktop to manage Claude." : "请在 SkinManager 桌面端管理 Claude。");

    private static Window? Owner(Application app) =>
        app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ??
        (app.MainWindow is { IsVisible: true } main ? main : null);

    private static InvalidOperationException Busy() => new(AppLocalization.IsEnglish
        ? "Another Claude operation is in progress." : "另一项 Claude 操作正在进行。");

    private Task<string> DispatchAsync(SkinPackage? package, SkinAppearance appearance, double? transparency,
        double volume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var app = Desktop();
        // Read the modifier at the original click, before encoding media or awaiting the dispatcher.
        var advanced = app.Dispatcher.CheckAccess() && (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        return app.Dispatcher.InvokeAsync(async () =>
        {
            if (_working || _background?.Busy == true) throw Busy();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            _working = true;
            LastPathTaken = null;
            try
            {
                return await PerformAsync(Owner(app), package, appearance, transparency, volume, advanced, request.Token);
            }
            finally { _working = false; }
        }).Task.Unwrap();
    }

    private async Task<string> PerformAsync(Window? owner, SkinPackage? package, SkinAppearance appearance,
        double? transparency, double volume, bool advanced, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var original = package is null ? null : await Task.Run(() =>
            Snippets.Create(package, appearance, transparency, token, volume), token);
        var selected = original;
        string? error = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!_automatic || advanced || error is not null)
            {
                var dialog = new DeliveryWindow(original, selected, _automatic, advanced, error,
                    package is null ? null : (path, ct) => Task.Run(() =>
                        Snippets.FromWebFile(package, appearance, transparency, path, ct), ct), background: _background);
                if (!dialog.Ask(owner, token)) return string.Empty;
                if (dialog.RequestBackground && _background is { } session)
                {
                    token.ThrowIfCancellationRequested();
                    _ = session.StartAsync();
                    return string.Empty;
                }
                if (!dialog.Requested) return string.Empty;
                selected = dialog.Selected;
                advanced = false;
            }
            try
            {
                if (selected is not null && !_automatic) EnableAutomatic();
                _background?.ManualOperation();
                _page.Invalidate();
                var result = await RunWithProgressAsync(owner, selected, token);
                if (result is null) return string.Empty;
                token.ThrowIfCancellationRequested();
                var revision = _page.Confirm(result.Receipt, selected, package?.Id, transparency);
                if (selected is not null && package is not null)
                    _background?.Remember(selected, package.Id, transparency);
                else _background?.Disable();
                LastPathTaken = result.PathTaken;
                return revision;
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                error = e.Message;
            }
        }
    }

    private static async Task<AutoLaunchResult?> RunWithProgressAsync(Window? owner, Delivery? delivery, CancellationToken token)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        DeliveryWindow? progressWindow = null;
        var latest = AppLocalization.IsEnglish ? "Checking Claude Desktop…" : "正在检查 Claude Desktop…";
        var progress = new Progress<string>(message =>
        {
            latest = message;
            progressWindow?.ShowProgress(message);
        });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (attempt.IsCancellationRequested) return;
            progressWindow = new DeliveryWindow(delivery, progress: true) { Owner = owner };
            progressWindow.Closed += Cancel;
            progressWindow.ShowProgress(latest);
            progressWindow.Show();
        };
        void Cancel(object? sender, EventArgs args) => attempt.Cancel();

        timer.Start();
        try
        {
            var result = await Task.Run(() => ExecuteAsync(delivery, progress, attempt.Token), attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            timer.Stop();
            if (progressWindow is not null)
            {
                progressWindow.Closed -= Cancel;
                if (progressWindow.IsVisible) progressWindow.Close();
                progressWindow = null;
            }
        }
    }

    private static async Task<AutoLaunchResult> ExecuteAsync(Delivery? delivery, IProgress<string> progress, CancellationToken token)
    {
        if (delivery is null) return await ClaudeAutoLaunch.RestoreAsync(progress, token);
        string? staged = null;
        async Task<string> Stage(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (staged is not null) return staged;
            var path = Path.Combine(Path.GetTempPath(), $"SM-{delivery.Digest[..12]}-{Guid.NewGuid():N}.smjson");
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous);
            staged = path;
            await file.WriteAsync(delivery.PackageFile, ct);
            return path;
        }

        try
        {
            return await ClaudeAutoLaunch.RunAsync(delivery.Script, delivery.Digest, Stage, progress, token);
        }
        finally
        {
            // Chromium may still have the file open for a moment after cancellation.
            if (staged is not null)
            {
                for (int retry = 0; retry < 5; retry++)
                {
                    try { File.Delete(staged); break; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
                }
            }
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        _page.Invalidate();
    }
}
