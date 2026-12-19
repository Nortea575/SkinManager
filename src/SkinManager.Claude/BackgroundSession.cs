using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkinManager.Core;

namespace SkinManager.Claude;

internal sealed record BackgroundSkin(string Digest, string Id, double? Transparency, SkinAppearance Mode, double Volume);

internal sealed class BackgroundSession
{
    private readonly object _gate = new();
    private readonly string _approval;
    private readonly string _lastSkin;
    private readonly CancellationToken _lifetime;
    private readonly ConfirmedPage _page;
    private readonly Func<Action<string>?, CancellationToken, Task<nint>> _launch;
    private readonly Func<nint, PageReceipt?> _read;
    private readonly Func<nint, bool> _visible;
    private readonly Action<CancellationToken> _prepare;
    private bool _busy;
    private bool _probing;
    private bool _enabled;
    private string? _status;
    private nint _pending;
    private long _nextCheck;
    private int _generation;
    private int _visibleMisses;

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);

    private static string T(string zh, string en) => AppLocalization.IsEnglish ? en : zh;

    internal BackgroundSession(string directory, ConfirmedPage page, CancellationToken lifetime,
        Func<Action<string>?, CancellationToken, Task<nint>>? launch = null,
        Func<nint, PageReceipt?>? read = null, Func<nint, bool>? visible = null, Action<CancellationToken>? prepare = null)
    {
        _approval = Path.Combine(directory, "preload-v1.enabled");
        _lastSkin = Path.Combine(directory, "preload-skin.json");
        _page = page;
        _lifetime = lifetime;
        _launch = launch ?? BackgroundStartup.RunAsync;
        _read = read ?? ClaudeAutoLaunch.Probe;
        _visible = visible ?? IsWindowVisible;
        _prepare = prepare ?? BackgroundStartup.Prepare;
        try { _enabled = File.Exists(_approval) && File.ReadAllText(_approval).Trim() == "1"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _enabled = false; }
    }

    internal bool Enabled { get { lock (_gate) return _enabled; } }
    internal bool Busy { get { lock (_gate) return _busy; } }
    internal string? Status { get { lock (_gate) return _status; } }

    internal async Task EnableAsync(CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, token);
        await Task.Run(() => _prepare(request.Token), request.Token).ConfigureAwait(false);
        lock (_gate)
        {
            request.Token.ThrowIfCancellationRequested();
            File.WriteAllText(_approval, "1");
            _enabled = true;
            _status = null;
        }
    }

    internal void Disable()
    {
        lock (_gate)
        {
            File.Delete(_approval);
            _enabled = false;
            _status = null;
            ClearPending();
            File.Delete(_lastSkin);
        }
    }

    private void ClearPending()
    {
        _pending = 0;
        _visibleMisses = 0;
        _nextCheck = 0;
        _generation++;
    }

    internal void ManualOperation()
    {
        lock (_gate) { ClearPending(); _status = null; }
    }

    internal void Remember(Delivery delivery, string skinId, double? transparency)
    {
        lock (_gate)
        {
            if (!_enabled || _lifetime.IsCancellationRequested) return;
            var saved = new BackgroundSkin(delivery.Digest, skinId, transparency, delivery.Mode, delivery.Volume);
            try { File.WriteAllText(_lastSkin, JsonSerializer.Serialize(saved)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _status = T("皮肤已应用，但未能保存状态记录。", "The skin was applied but its status could not be saved.");
            }
        }
    }

    private BackgroundSkin? ReadSaved(string digest)
    {
        try
        {
            if (!File.Exists(_lastSkin) || new FileInfo(_lastSkin).Length > 4096) return null;
            var saved = JsonSerializer.Deserialize<BackgroundSkin>(File.ReadAllText(_lastSkin));
            return saved?.Digest == digest && !string.IsNullOrWhiteSpace(saved.Id) && Enum.IsDefined(saved.Mode) &&
                saved.Transparency is null or >= 0 and <= 100 && saved.Volume is >= 0 and <= 1 ? saved : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // Starting an enabled session is never awaited on the host's dispatcher.
    internal Task StartAsync()
    {
        lock (_gate)
        {
            if (!_enabled || _busy || _lifetime.IsCancellationRequested) return Task.CompletedTask;
            ClearPending();
            _busy = true;
            _status = T("正在后台启动 Claude…", "Starting Claude in the background…");
        }
        return Task.Run(async () =>
        {
            try
            {
                _lifetime.ThrowIfCancellationRequested();
                var window = await _launch(null, _lifetime).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!_enabled || _lifetime.IsCancellationRequested) return;
                    _pending = window;
                    _status = T("已运行 SM-Load，等待你打开 Claude 后核验。", "SM-Load ran. Open Claude to verify the skin.");
                }
            }
            catch (Exception error)
            {
                lock (_gate)
                    if (_enabled && !_lifetime.IsCancellationRequested)
                        _status = error is OperationCanceledException ? T("后台启动已停止。", "Background start stopped.") : error.Message;
            }
            finally { lock (_gate) _busy = false; }
        });
    }

    // The hidden web view may not publish accessibility nodes. Only poll on host
    // status requests, after the user has opened the window themselves.
    internal void Observe()
    {
        lock (_gate)
        {
            if (_pending == 0 || _probing || _lifetime.IsCancellationRequested ||
                Environment.TickCount64 < _nextCheck) return;
            _nextCheck = Environment.TickCount64 + 900;
            if (!_visible(_pending)) return;
            _probing = true;
            var window = _pending;
            var generation = _generation;
            _ = Task.Run(() => Verify(window, generation));
        }
    }

    private void Verify(nint window, int generation)
    {
        PageReceipt? receipt;
        try { receipt = _read(window); }
        catch { receipt = null; }
        lock (_gate)
        {
            _probing = false;
            if (_lifetime.IsCancellationRequested || generation != _generation || window != _pending) return;
            if (receipt?.Window != window || receipt.Phase is "boot" or "busy")
            {
                if (++_visibleMisses < 15) return;
                _status = T("没有读到加载回执，请检查 Claude 聊天页。", "No receipt was found. Check the Claude chat page.");
            }
            else if (receipt is { Phase: "ready", Digest: { } digest } && PageReceipt.IsDigest(digest))
            {
                var saved = ReadSaved(digest);
                _page.Observe(receipt, saved);
                _status = saved is null
                    ? T("Claude 已返回皮肤回执，未匹配到本地记录。", "Claude reported a loaded skin without a matching local record.")
                    : T("已验证 Claude 皮肤加载成功。", "Claude confirmed the loaded skin.");
            }
            else
                _status = T("未确认皮肤。请在 Claude 选择最近使用的皮肤或重新应用。",
                    "No skin was confirmed. Choose a recent skin in Claude or apply one again.");
            ClearPending();
        }
    }
}
