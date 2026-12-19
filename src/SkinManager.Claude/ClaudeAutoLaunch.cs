using System.IO;
using System.Text;
using System.Windows.Automation;
using SkinManager.Core;

namespace SkinManager.Claude;

internal static partial class ClaudeAutoLaunch
{
    internal const string DevToolsEnvironmentVariable = "CLAUDE_DEV_TOOLS";
    private const string ChooseId = "sm-claude-loader-choose";
    private const string ChangeId = "sm-claude-loader-change";
    private const string RestoreId = "sm-claude-loader-restore";

    internal static string FindProfileDirectory()
    {
        var baseDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
        if (Directory.Exists(baseDirectory))
        {
            var directory = Directory.GetDirectories(baseDirectory, "claude_*")
                .Where(path => File.Exists(Path.Combine(path, "Preferences")) || File.Exists(Path.Combine(path, "developer_settings.json")))
                .OrderByDescending(path => File.GetLastWriteTimeUtc(Path.Combine(path, "Preferences")))
                .FirstOrDefault();
            if (directory is not null) return directory;
        }
        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");
        if (File.Exists(Path.Combine(legacy, "developer_settings.json")) || File.Exists(Path.Combine(legacy, "Preferences")))
            return legacy;
        throw new InvalidOperationException(T(
            "未找到 Claude Desktop 配置。请先启动一次 Claude Desktop，再重试。",
            "Claude Desktop configuration was not found. Open Claude Desktop once, then try again."));
    }

    internal static bool IsDeveloperModeEnabled(string profileDirectory)
    {
        var settings = Path.Combine(profileDirectory, "developer_settings.json");
        return File.Exists(settings) && ClaudePreferences.IsDeveloperModeEnabled(File.ReadAllText(settings));
    }

    internal static void EnsureLoader(string loader, bool running, CancellationToken token, bool background = false)
    {
        var directory = FindProfileDirectory();
        if (!IsDeveloperModeEnabled(directory))
            throw new InvalidOperationException(T("请先在 Claude 的帮助 → 故障排除中启用开发者模式并完全退出一次。",
                "Enable developer mode under Help → Troubleshooting in Claude, then quit Claude completely once."));
        var path = Path.Combine(directory, "Preferences");
        if (!File.Exists(path))
            throw new InvalidOperationException(T("未找到 Claude 的 Preferences。请先启动并完全退出一次 Claude。",
                "Claude Desktop Preferences was not found. Open Claude, then quit it completely once."));
        var original = File.ReadAllText(path);
        token.ThrowIfCancellationRequested();
        bool changed;
        var updated = background
            ? ClaudePreferences.PrepareBackground(original, loader, out changed)
            : ClaudePreferences.InsertLoader(original, loader, out changed);
        if (!changed) return;
        if (running || IsClaudeRunning())
            throw new InvalidOperationException(T("安装或更新 SM-Load 需要先完全退出 Claude（包括托盘），再重新应用。不会关闭你的窗口。",
                "Quit Claude completely, including its tray process, then apply again to install or update SM-Load. No windows were closed."));

        var temporary = path + ".sm-loader-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, updated, new UTF8Encoding(false));
            token.ThrowIfCancellationRequested();
            if (File.ReadAllText(path) != original || IsClaudeRunning())
                throw new InvalidOperationException(T("Claude 配置已变化，请完全退出 Claude 后重试。",
                    "The Claude profile changed. Quit Claude completely and try again."));
            File.Replace(temporary, path, null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static async Task<AutoLaunchResult> RunAsync(string loader, string digest,
        Func<CancellationToken, Task<string>> stagePackage, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!PageReceipt.IsDigest(digest)) throw new ArgumentException("Invalid package digest.", nameof(digest));
        var foreground = GetForegroundWindow();
        var main = FindMainWindow();
        PageReceipt? before = null;
        if (main != IntPtr.Zero)
        {
            // Chromium can take a moment to publish its accessibility tree on first contact.
            before = await TryWaitAsync(() => Probe(main), 1200, token);
        }
        if (before is null || before.Phase == "restored")
        {
            var running = main != IntPtr.Zero || IsClaudeRunning();
            if (!running) CheckLauncher();
            EnsureLoader(loader, running, token);
            token.ThrowIfCancellationRequested();
            if (!running)
            {
                progress?.Report(T("正在启动 Claude Desktop…", "Starting Claude Desktop…"));
                LaunchClaude();
            }
            if (main == IntPtr.Zero)
                main = (await WaitAsync(() => FindMainWindow() is var window && window != IntPtr.Zero ? new MainHandle(window) : null,
                    running ? 4000 : 30000, T("请打开 Claude 主窗口并进入聊天页后重试。", "Open the main Claude chat window and try again."), token)).Value;
            before = await StartLoaderAsync(main, running, foreground, progress, token);
        }
        if (!before.IsActive)
            before = await WaitActiveAsync(main, before.Session, token);

        if (before.Phase == "ready" && before.Digest == digest)
        {
            progress?.Report(T("当前皮肤已生效。", "The selected skin is already active."));
            return new(before, "current");
        }

        var choose = FindEnabled(main, ChooseId);
        if (choose is null)
        {
            var change = await WaitButtonAsync(main, ChangeId, token);
            EnsureUnchanged(before);
            Invoke(change, token);
            choose = await WaitButtonAsync(main, ChooseId, token);
        }
        if (FindEnabled(main, "sm-recent-" + digest) is { } cached)
        {
            progress?.Report(T("正在切换到已缓存的皮肤…", "Switching to the cached skin…"));
            EnsureUnchanged(before);
            Invoke(cached, token);
            var response = await WaitResponseAsync(before, digest, token);
            if (response.Phase != "failed") return new(response, "cache");
            // Metadata may outlive a missing or corrupt IndexedDB record.
            before = response;
        }

        progress?.Report(T("正在导入皮肤数据包…", "Importing the skin package…"));
        var path = await stagePackage(token);
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".smjson", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidDataException(T("找不到本次皮肤数据包。", "The skin package could not be found."));
        await SubmitFileAsync(before, path, token);
        progress?.Report(T("正在校验皮肤并等待页面确认…", "Verifying the skin and waiting for confirmation…"));
        var receipt = await WaitResponseAsync(before, digest, token);
        if (receipt.Phase == "failed")
            throw new InvalidOperationException(T("Claude 加载皮肤失败，请查看页面内的 SkinManager 提示。",
                "Claude could not load this skin. See the SkinManager panel in Claude for details."));
        return new(receipt, "file");
    }

    internal static async Task<AutoLaunchResult> RestoreAsync(IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var main = FindMainWindow();
        var before = main == IntPtr.Zero ? null : await TryWaitAsync(() => Probe(main), 1800, token);
        if (before is null)
            throw new InvalidOperationException(T("请在有 SkinManager 控件的 Claude 聊天页恢复原生外观。",
                "Open the Claude chat page with SkinManager controls to restore the original appearance."));
        if (before.Phase == "restored") return new(before, "restore");
        if (!before.IsActive) before = await WaitActiveAsync(main, before.Session, token);
        progress?.Report(T("正在恢复 Claude 原生外观…", "Restoring Claude’s original appearance…"));
        var restore = await WaitButtonAsync(main, RestoreId, token);
        EnsureUnchanged(before);
        Invoke(restore, token);
        return new(await WaitResponseAsync(before, null, token), "restore");
    }

    internal static PageReceipt? Probe(IntPtr window)
    {
        try
        {
            if (!IsClaudeWindow(window)) return null;
            var root = AutomationElement.FromHandle(window);
            var targets = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
                new PropertyCondition(AutomationElement.NameProperty, "SkinManager")));
            PageReceipt? found = null;
            foreach (AutomationElement target in targets)
            {
                if (PageReceipt.Parse(window, target.Current.AutomationId) is not { } receipt) continue;
                if (found is not null) return null;
                found = receipt;
            }
            return found;
        }
        catch (Exception) { return null; }
    }

    private static void EnsureUnchanged(PageReceipt before)
    {
        if (Probe(before.Window) != before) throw PageChanged();
    }

    private static InvalidOperationException PageChanged() => new(T(
        "Claude 页面或皮肤已变化，请返回原聊天页后重新操作。", "The Claude page or skin changed. Return to the chat and try again."));

    private static Task<PageReceipt> WaitActiveAsync(IntPtr main, string session, CancellationToken token) =>
        WaitAsync(() =>
        {
            var current = Probe(main);
            if (current is not null && current.Session != session) throw PageChanged();
            return current is { IsActive: true } ? current : null;
        }, 60000, T("SM-Load 仍在准备，请稍后重试。", "SM-Load is still busy. Please try again later."), token);

    private static Task<PageReceipt> WaitResponseAsync(PageReceipt before, string? digest, CancellationToken token) =>
        WaitAsync(() =>
        {
            var next = Probe(before.Window);
            if (next is null) return null;
            if (next.Session != before.Session || next.Sequence < before.Sequence || next.Sequence > before.Sequence + 1)
                throw PageChanged();
            if (next.Sequence == before.Sequence || next.Phase is "busy" or "boot") return null;
            if (next.Confirms(before, digest) || digest is not null && next.Phase == "failed") return next;
            throw PageChanged();
        }, digest is null ? 8000 : 60000, T("未收到 Claude 页面的完成确认，请检查页面并重试。",
            "No completion receipt from the Claude page. Check the page and try again."), token);

    private static AutomationElement? FindEnabled(IntPtr window, string id)
    {
        var element = FindById(AutomationElement.FromHandle(window), id);
        return element is not null && element.Current.IsEnabled ? element : null;
    }

    private static Task<AutomationElement> WaitButtonAsync(IntPtr main, string id, CancellationToken token) =>
        WaitAsync(() => FindEnabled(main, id), 5000,
            T("Claude 中的 SkinManager 按钮未就绪。", "The SkinManager controls in Claude are not ready."), token);

    private static AutomationElement? FindById(AutomationElement root, string id) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static async Task<TElement> WaitAsync<TElement>(Func<TElement?> read, int timeoutMs,
        string failure, CancellationToken token) where TElement : class =>
        await TryWaitAsync(read, timeoutMs, token) ?? throw new TimeoutException(failure);

    private static async Task<TElement?> TryWaitAsync<TElement>(Func<TElement?> read, int timeoutMs,
        CancellationToken token) where TElement : class
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { if (read() is { } found) return found; }
            catch (ElementNotAvailableException) { }
            if (Environment.TickCount64 >= deadline) return null;
            await Task.Delay(150, token);
        }
    }

    private static InvokePattern Invoker(AutomationElement element, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!element.Current.IsEnabled || !element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
            throw new InvalidOperationException(T("控件当前不能执行。", "The control cannot be invoked right now."));
        return (InvokePattern)pattern;
    }

    private static void Invoke(AutomationElement element, CancellationToken token) => Invoker(element, token).Invoke();

    private static string T(string chinese, string english) => AppLocalization.IsEnglish ? english : chinese;
}
