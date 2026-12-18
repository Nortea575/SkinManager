using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using SkinManager.Core;

namespace SkinManager.Claude;

internal sealed record AutoLaunchResult(bool SnippetChanged, string SkinName);

internal static class ClaudeAutoLaunch
{
    internal const string DevToolsEnvironmentVariable = "CLAUDE_DEV_TOOLS";
    private const string LoaderName = ClaudePreferences.LoaderName;
    private const byte VkControl = 0x11;
    private const byte VkReturn = 0x0D;
    private const byte VkO = 0x4F;

    private delegate bool EnumWindowProc(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint sourceThread, uint targetThread, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    internal static string FindProfileDirectory()
    {
        var baseDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
        if (Directory.Exists(baseDirectory))
        {
            var candidates = Directory.GetDirectories(baseDirectory, "claude_*")
                .Where(directory => File.Exists(Path.Combine(directory, "Preferences")) || File.Exists(Path.Combine(directory, "developer_settings.json")))
                .OrderByDescending(directory => File.Exists(Path.Combine(directory, "Preferences")) ? File.GetLastWriteTimeUtc(Path.Combine(directory, "Preferences")) : DateTime.MinValue)
                .ToArray();
            if (candidates.Length > 0) return candidates[0];
        }
        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");
        if (File.Exists(Path.Combine(legacy, "developer_settings.json")) || File.Exists(Path.Combine(legacy, "Preferences")))
            return legacy;
        throw new InvalidOperationException(AppLocalization.IsEnglish
            ? "Claude Desktop configuration was not found. Open Claude Desktop once, then try again."
            : "未找到 Claude Desktop 配置。请先启动一次 Claude Desktop，再重试。");
    }

    internal static bool IsDeveloperModeEnabled(string profileDirectory)
    {
        var settings = Path.Combine(profileDirectory, "developer_settings.json");
        return File.Exists(settings) && ClaudePreferences.IsDeveloperModeEnabled(File.ReadAllText(settings));
    }

    internal static bool IsClaudeRunning()
    {
        foreach (var name in new[] { "claude", "claude-desktop" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Any(process => { try { return !process.HasExited; } catch { return false; } })) return true;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    private static bool InstallLoader(string profileDirectory, string loader, out string backupPath)
    {
        var preferencesPath = Path.Combine(profileDirectory, "Preferences");
        if (!File.Exists(preferencesPath)) throw new InvalidOperationException(AppLocalization.IsEnglish
            ? "Claude Desktop Preferences was not found. Open Claude Desktop once, then close it and try again."
            : "未找到 Claude Desktop 的 Preferences。请先启动并完全退出一次 Claude，再重试。");
        var original = File.ReadAllText(preferencesPath);
        var updated = ClaudePreferences.InsertLoader(original, loader, out var changed);
        backupPath = "";
        if (!changed) return false;

        backupPath = Path.Combine(Path.GetTempPath(), "skinmanager-claude-preferences-backup.json");
        File.WriteAllText(backupPath, original, new UTF8Encoding(false));
        var temporary = preferencesPath + ".sm-loader-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, updated, new UTF8Encoding(false));
            File.Move(temporary, preferencesPath, true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            try { File.WriteAllText(preferencesPath, original, new UTF8Encoding(false)); } catch { }
            throw;
        }
        return true;
    }

    private static void LaunchClaude()
    {
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "claude-desktop.exe");
        if (!File.Exists(executable)) throw new InvalidOperationException(AppLocalization.IsEnglish
            ? "The Claude Desktop launcher (claude-desktop.exe) was not found."
            : "未找到 Claude Desktop 启动入口 claude-desktop.exe。");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        info.Environment[DevToolsEnvironmentVariable] = "detach";
        if (Process.Start(info) is null) throw new InvalidOperationException(AppLocalization.IsEnglish
            ? "Claude Desktop could not be started."
            : "无法启动 Claude Desktop。");
    }

    internal static async Task<AutoLaunchResult> RunAsync(string loader, string packagePath, string expectedSkinName,
        IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var profile = FindProfileDirectory();
        if (!IsDeveloperModeEnabled(profile)) throw new InvalidOperationException(T(
            "请先在 Claude Desktop 中启用开发者模式并完全退出，再点击此按钮。",
            "Enable developer mode in Claude Desktop, quit it completely, then try this button again."));
        if (IsClaudeRunning()) throw new InvalidOperationException(T(
            "Claude Desktop 正在运行。请完全退出 Claude（包括托盘中的进程），再点击此按钮。",
            "Claude Desktop is running. Quit Claude completely (including its tray process), then try this button again."));

        progress?.Report(T("正在写入 SM-Load 加载器…", "Writing the SM-Load loader…"));
        var changed = InstallLoader(profile, loader, out _);
        token.ThrowIfCancellationRequested();

        progress?.Report(T("正在启动 Claude Desktop…", "Starting Claude Desktop…"));
        LaunchClaude();

        progress?.Report(T("等待 Claude Desktop 打开开发者工具…", "Waiting for Claude Desktop to open DevTools…"));
        var devTools = await WaitForTopWindowAsync(handle => IsClaudeWindow(handle) && WindowTitle(handle).StartsWith("Developer Tools - ", StringComparison.Ordinal),
            30000, T("Claude 没有自动打开开发者工具。", "Claude did not open DevTools automatically."), token).ConfigureAwait(false);
        var devRoot = AutomationElement.FromHandle(devTools);
        var mainWindow = await WaitForTopWindowAsync(handle => IsClaudeWindow(handle) && WindowTitle(handle) == "Claude",
            15000, T("找不到 Claude 主窗口。", "The Claude main window was not found."), token).ConfigureAwait(false);
        var initialMainRoot = AutomationElement.FromHandle(mainWindow);
        await WaitForElementAsync(initialMainRoot, new PropertyCondition(AutomationElement.AutomationIdProperty, "box"),
            30000, T("Claude 主页面没有加载完成。", "The Claude page did not finish loading."), token).ConfigureAwait(false);
        await Task.Delay(500, token).ConfigureAwait(false);

        var sourcesTab = await WaitForElementAsync(devRoot, new PropertyCondition(AutomationElement.AutomationIdProperty, "tab-sources"),
            20000, T("开发者工具没有加载完成。", "DevTools did not finish loading."), token).ConfigureAwait(false);
        Select(sourcesTab);
        var snippetsTab = await TryWaitForElementAsync(devRoot, new PropertyCondition(AutomationElement.AutomationIdProperty, "tab-navigator-snippets"),
            4000, token).ConfigureAwait(false);
        if (snippetsTab is not null) Select(snippetsTab);
        await Task.Delay(350, token).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        FocusWindow(devTools);
        SendChord(VkControl, VkO);
        var prompt = await WaitForElementAsync(devRoot, new PropertyCondition(AutomationElement.NameProperty, "Quick open prompt"),
            8000, T("开发者工具没有打开 Quick open。", "DevTools did not open Quick open."), token).ConfigureAwait(false);
        SetValue(prompt, "!SM-Load");
        await WaitUntilAsync(() => ReadValue(prompt) == "!SM-Load", 5000,
            T("Quick open 的筛选文字没有生效。", "The Quick open filter text did not take effect."), token).ConfigureAwait(false);
        await Task.Delay(200, token).ConfigureAwait(false);
        FocusWindow(devTools);
        SendKey(VkReturn);

        progress?.Report(T("正在运行 SM-Load…", "Running SM-Load…"));
        await Task.Delay(800, token).ConfigureAwait(false);
        FocusWindow(mainWindow);
        var choose = await FindLoaderChooseOrOpenPanelAsync(mainWindow, token).ConfigureAwait(false);
        Invoke(choose);

        progress?.Report(T("正在选择皮肤数据包…", "Choosing the skin package…"));
        var dialog = await WaitForOpenDialogAsync(30000, token).ConfigureAwait(false);
        var fileField = dialog.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"))
            ?? throw new InvalidOperationException(T("无法定位打开对话框的文件名输入框。", "The Open dialog filename field was not found."));
        SetValue(fileField, packagePath);
        await Task.Delay(250, token).ConfigureAwait(false);
        var openButton = FindOpenButton(dialog) ?? throw new InvalidOperationException(T("无法定位打开按钮。", "The Open button was not found."));
        Invoke(openButton);

        progress?.Report(T("正在校验并加载皮肤数据包…", "Verifying and loading the skin package…"));
        await WaitUntilAsync(() =>
        {
            try
            {
                return AutomationElement.FromHandle(mainWindow).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "sm-claude-loader-choose")) is null;
            }
            catch (ElementNotAvailableException) { return false; }
        }, 60000, T("皮肤数据包没有被 Claude 页面接受。", "The skin package was not accepted by the Claude page."), token).ConfigureAwait(false);

        var summary = TryFindById(AutomationElement.FromHandle(mainWindow), "sm-claude-loader-summary");
        if (summary is not null)
        {
            var text = summary.Current.Name;
            if (!string.IsNullOrWhiteSpace(text) && !text.Contains(expectedSkinName, StringComparison.Ordinal))
                throw new InvalidOperationException(T("Claude 页面显示的皮肤与所选数据包不一致。", "The Claude page shows a different skin than the selected package."));
        }

        TryCloseDevTools(devRoot);
        return new AutoLaunchResult(changed, expectedSkinName);
    }

    private static async Task<AutomationElement> FindLoaderChooseOrOpenPanelAsync(IntPtr window, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + 60000;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var root = AutomationElement.FromHandle(window);
                var choose = FindById(root, "sm-claude-loader-choose");
                if (choose is not null) return choose;
                var change = FindById(root, "sm-claude-loader-change");
                if (change is not null)
                {
                    Invoke(change);
                    await Task.Delay(350, token).ConfigureAwait(false);
                    choose = FindById(root, "sm-claude-loader-choose");
                    if (choose is not null) return choose;
                }
            }
            catch (ElementNotAvailableException) { }
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException(T("Claude 页面中没有出现 SM-Load 控件。", "The SM-Load control did not appear in Claude."));
            await Task.Delay(200, token).ConfigureAwait(false);
        }
    }

    private static async Task<AutomationElement> WaitForOpenDialogAsync(int timeoutMs, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            foreach (var handle in TopLevelWindows())
            {
                if (!IsClaudeWindow(handle)) continue;
                try
                {
                    var root = AutomationElement.FromHandle(handle);
                    if (root.Current.ControlType != ControlType.Window) continue;
                    if (root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "1148")) is not null
                        && FindOpenButton(root) is not null) return root;
                }
                catch (ElementNotAvailableException) { }
            }
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException(T("没有出现选择皮肤数据包的打开对话框。", "The Open dialog for the skin package did not appear."));
            await Task.Delay(200, token).ConfigureAwait(false);
        }
    }

    private static AutomationElement? FindOpenButton(AutomationElement dialog)
    {
        var buttons = dialog.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        foreach (AutomationElement button in buttons)
        {
            try
            {
                var name = button.Current.Name;
                if (name.StartsWith("打开", StringComparison.Ordinal) || name.StartsWith("Open", StringComparison.Ordinal)) return button;
            }
            catch (ElementNotAvailableException) { }
        }
        return null;
    }

    private static async Task<AutomationElement> WaitForElementAsync(AutomationElement root, Condition condition, int timeoutMs,
        string failure, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var element = root.FindFirst(TreeScope.Descendants, condition);
                if (element is not null) return element;
            }
            catch (ElementNotAvailableException) { }
            if (Environment.TickCount64 > deadline) throw new TimeoutException(failure);
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    private static async Task<AutomationElement?> TryWaitForElementAsync(AutomationElement root, Condition condition,
        int timeoutMs, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var element = root.FindFirst(TreeScope.Descendants, condition);
                if (element is not null) return element;
            }
            catch (ElementNotAvailableException) { }
            if (Environment.TickCount64 > deadline) return null;
            await Task.Delay(150, token).ConfigureAwait(false);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string failure, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (condition()) return;
            if (Environment.TickCount64 > deadline) throw new TimeoutException(failure);
            await Task.Delay(200, token).ConfigureAwait(false);
        }
    }

    private static async Task<IntPtr> WaitForTopWindowAsync(Func<IntPtr, bool> match, int timeoutMs, string failure, CancellationToken token)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            foreach (var handle in TopLevelWindows())
            {
                try { if (match(handle)) return handle; }
                catch (InvalidOperationException) { }
            }
            if (Environment.TickCount64 > deadline) throw new TimeoutException(failure);
            await Task.Delay(200, token).ConfigureAwait(false);
        }
    }

    private static AutomationElement? FindById(AutomationElement root, string id) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static AutomationElement? TryFindById(AutomationElement root, string id)
    {
        try { return FindById(root, id); } catch (ElementNotAvailableException) { return null; }
    }

    private static bool Select(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)) return false;
        var selection = (SelectionItemPattern)pattern;
        if (!selection.Current.IsSelected) selection.Select();
        return true;
    }

    private static void Invoke(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
            throw new InvalidOperationException(T("控件当前不能执行。", "The control cannot be invoked right now."));
        ((InvokePattern)pattern).Invoke();
    }

    private static void SetValue(AutomationElement element, string value)
    {
        if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
            throw new InvalidOperationException(T("目标输入框不支持写入。", "The target field does not accept a value."));
        ((ValuePattern)pattern).SetValue(value);
    }

    private static string ReadValue(AutomationElement element)
    {
        try
        {
            return element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
                ? ((ValuePattern)pattern).Current.Value ?? "" : "";
        }
        catch (ElementNotAvailableException) { return ""; }
    }

    private static void SendChord(byte modifier, byte key)
    {
        keybd_event(modifier, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 2, UIntPtr.Zero);
        keybd_event(modifier, 0, 2, UIntPtr.Zero);
    }

    private static void SendKey(byte key)
    {
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 2, UIntPtr.Zero);
    }

    private static void FocusWindow(IntPtr target)
    {
        if (target == IntPtr.Zero || GetForegroundWindow() == target) return;
        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint currentThread = GetCurrentThreadId();
        AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            if (IsIconic(target)) ShowWindow(target, 9);
            BringWindowToTop(target);
            SetForegroundWindow(target);
        }
        finally { AttachThreadInput(currentThread, foregroundThread, false); }
        Thread.Sleep(150);
    }

    private static IEnumerable<IntPtr> TopLevelWindows()
    {
        var windows = new List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            if (IsWindowVisible(handle)) windows.Add(handle);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static string WindowTitle(IntPtr handle)
    {
        var text = new StringBuilder(512);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }

    private static bool IsClaudeWindow(IntPtr handle)
    {
        GetWindowThreadProcessId(handle, out var processId);
        if (processId == 0) return false;
        try { return string.Equals(Process.GetProcessById((int)processId).ProcessName, "claude", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static void TryCloseDevTools(AutomationElement devRoot)
    {
        try
        {
            if (devRoot.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern))
                ((WindowPattern)pattern).Close();
        }
        catch (ElementNotAvailableException) { }
        catch (InvalidOperationException) { }
    }

    private static string T(string chinese, string english) => AppLocalization.IsEnglish ? english : chinese;
}
