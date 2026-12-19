using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;

namespace SkinManager.Claude;

internal static partial class ClaudeAutoLaunch
{
    private delegate bool EnumWindowProc(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr handle, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, uint command);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint sourceThread, uint targetThread, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    private sealed record MainHandle(IntPtr Value);

    internal static string Launcher => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "WindowsApps", "claude-desktop.exe");

    internal static void CheckLauncher()
    {
        if (!File.Exists(Launcher))
            throw new InvalidOperationException(T("未找到 Claude Desktop 启动入口 claude-desktop.exe。",
                "The Claude Desktop launcher (claude-desktop.exe) was not found."));
    }

    private static void LaunchClaude()
    {
        if (IsClaudeRunning()) throw PageChanged();
        var info = new ProcessStartInfo(Launcher) { UseShellExecute = false };
        info.Environment[DevToolsEnvironmentVariable] = "detach";
        using var process = Process.Start(info) ?? throw new InvalidOperationException(
            T("无法启动 Claude Desktop。", "Claude Desktop could not be started."));
    }

    internal static bool IsClaudeRunning()
    {
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        foreach (var name in new[] { "claude", "claude-desktop" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.SessionId == session && !process.HasExited && IsDesktop(process)) return true;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { return true; } // Never edit a profile if process identity is unclear.
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    internal static bool IsDesktopPath(string? path)
    {
        if (path is null) return false;
        var folder = Path.GetDirectoryName(path);
        if (folder is null) return false;
        var file = Path.GetFileName(path);
        if (!file.Equals("claude.exe", StringComparison.OrdinalIgnoreCase) &&
            !file.Equals("claude-desktop.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var parent = Path.GetFileName(Path.GetDirectoryName(folder));
        return parent is not null && ((parent.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(folder).Equals("app", StringComparison.OrdinalIgnoreCase))
            || (parent.Equals("AnthropicClaude", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(folder).StartsWith("app-", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsDesktop(Process process) => IsDesktopPath(process.MainModule?.FileName);

    private static bool IsClaudeWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero || !IsWindowVisible(handle)) return false;
        var pid = Pid(handle);
        if (pid == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase) && IsDesktop(process);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or Win32Exception) { return false; }
    }

    private static uint Pid(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return pid;
    }

    private static List<IntPtr> TopLevelWindows()
    {
        var windows = new List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            if (IsWindowVisible(handle)) windows.Add(handle);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static string Title(IntPtr window)
    {
        var text = new StringBuilder(512);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    private static IntPtr FindMainWindow()
    {
        var windows = TopLevelWindows().Where(w => Title(w) == "Claude" && IsClaudeWindow(w)).ToArray();
        if (windows.Length > 1)
            throw new InvalidOperationException(T("发现多个 Claude 窗口，请只保留要换肤的聊天窗口。",
                "More than one Claude window is open. Keep only the intended chat window open."));
        return windows.FirstOrDefault();
    }

    private static bool IsDevTools(IntPtr window, uint pid)
    {
        if (Pid(window) != pid) return false;
        var title = Title(window);
        return title.StartsWith("Developer Tools - ", StringComparison.Ordinal) ||
            title.StartsWith("DevTools - ", StringComparison.Ordinal);
    }

    private static async Task<PageReceipt> StartLoaderAsync(IntPtr main, bool running, IntPtr foreground,
        IProgress<string>? progress, CancellationToken token)
    {
        var pid = Pid(main);
        progress?.Report(T("正在等待 Claude 聊天页…", "Waiting for the Claude chat page…"));
        await WaitAsync(() => FindById(AutomationElement.FromHandle(main), "box"), 30000,
            T("请在 Claude 中打开新对话或聊天页面并关闭弹窗。", "Open a chat or new chat in Claude and dismiss dialogs."), token);
        await Task.Delay(500, token);
        if (Probe(main) is { Phase: not "restored" } current) return current;
        var previous = TopLevelWindows().Where(w => IsDevTools(w, pid)).ToArray();
        if (running)
        {
            if (previous.Length != 0)
                throw new InvalidOperationException(T("请关闭已打开的 Claude 开发者工具并重试。",
                    "Close the existing Claude DevTools window and try again."));
            Focus(main, foreground, main, InputStage.DevTools, token);
            SendKeysTo(main, InputStage.DevTools, token, 0x11, 0x12, 0x49); // Ctrl+Alt+I
        }

        progress?.Report(T("正在打开 Claude 开发者工具…", "Opening Claude DevTools…"));
        var dev = (await WaitAsync(() =>
        {
            var tools = TopLevelWindows().Where(w => IsDevTools(w, pid)).ToArray();
            if (tools.Length > 1) throw PageChanged();
            return tools.Length == 1 ? new MainHandle(tools[0]) : null;
        }, running ? 8000 : 30000, T("Claude 未打开独立开发者工具，请完全退出后重试。",
            "Claude did not open detached DevTools. Quit Claude completely and try again."), token)).Value;
        var root = AutomationElement.FromHandle(dev);
        try
        {
            var tab = await WaitAsync(() => FindById(root, "tab-sources"), 20000,
                T("开发者工具没有加载完成。", "DevTools did not finish loading."), token);
            Select(tab);
            var snippets = await TryWaitAsync(() => FindById(root, "tab-navigator-snippets"), 4000, token);
            if (snippets is not null) Select(snippets);
            await Task.Delay(350, token);
            Focus(dev, foreground, main, InputStage.QuickOpen, token);
            SendKeysTo(dev, InputStage.QuickOpen, token, 0x11, 0x4F); // Ctrl+O
            var prompt = await WaitAsync(() => root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, "Quick open prompt")), 8000,
                T("无法打开开发者工具 Quick open。", "Could not open Quick open in DevTools."), token);
            const string command = "!" + ClaudePreferences.LoaderName;
            SetValue(prompt, command);
            await WaitValueAsync(prompt, command, token);
            await Task.Delay(250, token);
            if (!IsDevTools(dev, pid) || !IsClaudeWindow(main)) throw InputError(InputStage.Loader, InputFailure.InvalidTarget);
            if (ReadValue(prompt) != command) throw PageChanged();
            SendKeysTo(dev, InputStage.Loader, token, 0x0D); // Enter
            progress?.Report(T("正在运行 SM-Load…", "Running SM-Load…"));
            await Task.Delay(800, token);
            return await WaitAsync(() => Probe(main) is { Phase: not "restored" } receipt ? receipt : null, 30000,
                T("未找到 SM-Load 回执，请确认已打开 Claude 的聊天页面。", "No SM-Load receipt. Open a Claude chat and try again."), token);
        }
        finally
        {
            // Only the newly opened, same-process developer window belongs to this action.
            try
            {
                if (IsDevTools(dev, pid) && root.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern))
                    ((WindowPattern)pattern).Close();
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { }
        }
    }

    private static async Task SubmitFileAsync(PageReceipt before, string path, CancellationToken token)
    {
        var main = before.Window;
        var pid = Pid(main);
        var image = ProcessImage(pid);
        if (!IsClaudeWindow(main) || !IsDesktopPath(image)) throw PageChanged();

        // Chromium can host the picker in a separate Claude UtilWin process.
        // A matching executable alone never authorizes a window.
        bool SameDesktop(uint other) => other == pid || SameDesktopImage(image, ProcessImage(other));
        bool HasOtherDialog(IntPtr except = default) => TopLevelWindows().Any(w =>
            w != except && IsSystemDialog(w) && (OwnedBy(w, main) || SameDesktop(Pid(w))));
        bool OwnedDialog(IntPtr handle, uint dialogPid) =>
            Pid(main) == pid && !IsWindowEnabled(main) && IsWindowVisible(handle) &&
            Pid(handle) == dialogPid && IsSystemDialog(handle) && SameDesktop(dialogPid) &&
            (OwnedBy(handle, main) || HasAutomationParent(handle, main)) && !HasOtherDialog(handle);
        bool Confirm(FilePrompt prompt) => OwnedDialog(prompt.Handle, prompt.ProcessId) &&
            Automation.Compare(prompt.Root, AutomationElement.FromHandle(prompt.Handle)) &&
            HasPackageFilter(prompt.Root) && Writable(prompt.Field) && prompt.Field.Current.IsEnabled;

        if (!IsWindowEnabled(main) || HasOtherDialog())
            throw new InvalidOperationException(T("Claude 已有打开的系统对话框，请先关闭它再重试。",
                "Dismiss the existing Claude system dialog and retry."));
        // A live loader only needs UI Automation. Do not activate Claude or send keystrokes.
        var choose = Invoker(await WaitButtonAsync(main, ChooseId, token), token);
        EnsureUnchanged(before);
        var initial = TopLevelWindows().ToHashSet();
        var requested = false;
        var deadline = Environment.TickCount64 + 10000;
        void ShowPicker()
        {
            if (Pid(main) != pid || !IsWindowEnabled(main) || HasOtherDialog())
                throw PageChanged();
            token.ThrowIfCancellationRequested();
            if (Environment.TickCount64 >= deadline) throw PageChanged();
            Volatile.Write(ref requested, true);
            choose.Invoke();
        }
        FilePrompt? owned = null;
        bool newWindow = false, opened = false, sameImage = false, related = false;
        bool foundField = false, foundButton = false, foundFilter = false;
        FilePrompt? Detect()
        {
            if (!Volatile.Read(ref requested)) return null;
            foreach (var handle in TopLevelWindows())
            {
                if (initial.Contains(handle)) continue;
                newWindow = true;
                if (!IsSystemDialog(handle)) continue;
                opened = true;
                var dialogPid = Pid(handle);
                if (!SameDesktop(dialogPid)) continue;
                sameImage = true;
                if (!OwnedDialog(handle, dialogPid)) continue;
                related = true;
                var root = AutomationElement.FromHandle(handle);
                var (field, open) = FindFileControls(root);
                foundButton |= open is not null;
                foundField |= field is not null;
                if (field is null || open is null) continue;
                if (owned is not null && (owned.Handle != handle || owned.ProcessId != dialogPid)) throw PageChanged();
                if (!HasPackageFilter(root)) continue;
                foundFilter = true;
                owned = new FilePrompt(handle, dialogPid, root, field, open);
                if (Writable(field) && field.Current.IsEnabled) return owned;
            }
            return null;
        }

        try
        {
            var prompt = await InvokeAndFindPickerAsync(ShowPicker, Detect, token);
            if (prompt is null)
                throw new TimeoutException(!newWindow ? T("Claude 没有弹出文件选择窗口，请切到聊天页面并关闭其他弹窗后重试。",
                    "Claude did not open a file picker. Return to the chat and dismiss any dialogs.")
                    : !opened ? T("Claude 弹出的窗口不是标准系统文件对话框（#32770）。",
                        "Claude did not open a standard Windows dialog (#32770).")
                    : !sameImage ? T("文件窗口的程序路径与 Claude Desktop 不匹配，已停止导入。",
                        "The file picker executable does not match Claude Desktop. Import stopped.")
                    : !related ? T("无法确认文件选择窗口属于当前 Claude 聊天页，请关闭它后重试。",
                        "Could not verify that the file picker belongs to this Claude window. Close it and retry.")
                    : !foundField ? T("无法识别 Claude 文件选择窗口中的文件名输入框。",
                        "The Claude picker has no recognized file name field.")
                    : !foundButton ? T("无法识别 Claude 文件选择窗口中的打开按钮。",
                        "The Open button in Claude’s file picker was not recognized.")
                    : !foundFilter ? T("未确认文件类型为 *.smjson，已停止导入。请关闭文件选择窗口再重试。",
                        "The *.smjson file filter was not confirmed. Close the picker and retry.")
                    : T("Claude 文件选择窗口的输入框不可用。", "The file name field in Claude is unavailable."));
            token.ThrowIfCancellationRequested();
            if (!Confirm(prompt) || ReadValue(prompt.Field) != "") throw PageChanged();
            token.ThrowIfCancellationRequested();
            SetValue(prompt.Field, path);
            await WaitValueAsync(prompt.Field, path, token);
            await Task.Delay(200, token);
            if (!Confirm(prompt) || ReadValue(prompt.Field) != path) throw PageChanged();
            Invoke(prompt.Open, token);
            await WaitAsync(() => !IsWindowVisible(prompt.Handle) || Pid(prompt.Handle) != prompt.ProcessId ? prompt : null, 4000,
                T("Claude 未能打开皮肤数据包。", "Claude could not open the skin package."), token);
        }
        finally
        {
            try
            {
                // A cancellation may race the first publication of the picker controls.
                if (owned is null && token.IsCancellationRequested && Volatile.Read(ref requested))
                    await TryWaitAsync(Detect, 750, CancellationToken.None);
                if (owned is not null && Confirm(owned) &&
                    ReadValue(owned.Field) is { } value && (value.Length == 0 || value == path) &&
                    owned.Root.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern))
                    ((WindowPattern)pattern).Close();
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { }
        }
    }

    internal static Task<T?> InvokeAndFindPickerAsync<T>(Action invoke, Func<T?> detect,
        CancellationToken token) where T : class
    {
        // Some UIA providers keep Invoke on the stack until the modal closes.
        // Observe its failure even when the dialog was already handled.
        token.ThrowIfCancellationRequested();
        var invocation = Task.Run(invoke, token);
        _ = invocation.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return TryWaitAsync(() =>
        {
            if (detect() is { } prompt) return prompt;
            if (invocation.IsCompleted) invocation.GetAwaiter().GetResult();
            return null;
        }, 10000, token);
    }

    private static bool Writable(AutomationElement? field) =>
        field is not null && field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
        !((ValuePattern)value).Current.IsReadOnly;

    // The filename control and the Open button also exist in attachment dialogs.
    // Require the selected filter, never an unselected option from the list.
    internal static bool HasPackageFilter(AutomationElement dialog)
    {
        var filter = DialogControl(dialog, "1136", ControlType.ComboBox);
        if (filter is null) return false;
        if (filter.TryGetCurrentPattern(SelectionPattern.Pattern, out var selection))
        {
            var selected = ((SelectionPattern)selection).Current.GetSelection();
            if (selected.Length > 1) return false;
            if (selected.Length == 1 && selected[0].Current.Name is { Length: > 0 } name && name.Contains('*'))
                return CompatibleFileFilter(name);
        }
        var item = filter.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(SelectionItemPattern.IsSelectedProperty, true)));
        return CompatibleFileFilter(item?.Current.Name ?? ReadValue(filter) ?? filter.Current.Name);
    }

    internal static bool CompatibleFileFilter(string label) =>
        label.Split([' ', '(', ')', ',', ';', '（', '）', '，', '；'],
            StringSplitOptions.TrimEntries).Contains("*.smjson", StringComparer.OrdinalIgnoreCase);

    internal static (AutomationElement? Field, AutomationElement? Open) FindFileControls(AutomationElement dialog)
    {
        // The file list can have item 1 and the filename combo a DropDown named
        // "Open". Only the actual dialog button has both the right type and ID.
        var open = DialogControl(dialog, "1", ControlType.Button);
        var field = DialogControl(dialog, "1148", ControlType.Edit);
        if (!Writable(field)) field = DialogControl(dialog, "1148", ControlType.ComboBox);
        return (field, open);
    }

    private static AutomationElement? DialogControl(AutomationElement dialog, string id, ControlType type) =>
        dialog.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, id),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)));

    private sealed record FilePrompt(IntPtr Handle, uint ProcessId, AutomationElement Root,
        AutomationElement Field, AutomationElement Open);

    private static string? ProcessImage(uint pid)
    {
        if (pid == 0) return null;
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid) return null;
        var path = new StringBuilder(1024);
        var length = path.Capacity;
        return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
    }

    internal static bool SameDesktopImage(string? main, string? dialog) =>
        main is not null && Path.IsPathFullyQualified(main) && IsDesktopPath(main) &&
        string.Equals(main, dialog, StringComparison.OrdinalIgnoreCase);

    private static bool IsSystemDialog(IntPtr handle)
    {
        var cls = new StringBuilder(64);
        GetClassName(handle, cls, cls.Capacity);
        return cls.ToString() == "#32770";
    }

    private static bool OwnedBy(IntPtr handle, IntPtr main)
    {
        var owner = GetWindow(handle, 4); // GW_OWNER
        for (int i = 0; i < 5 && owner != IntPtr.Zero; i++, owner = GetWindow(owner, 4))
            if (owner == main) return true;
        return false;
    }

    private static bool HasAutomationParent(IntPtr handle, IntPtr main)
    {
        var walker = TreeWalker.ControlViewWalker;
        var element = AutomationElement.FromHandle(handle);
        for (int i = 0; i < 6; i++)
        {
            element = walker.GetParent(element);
            if (element is null) break;
            if ((IntPtr)element.Current.NativeWindowHandle == main) return true;
        }
        return false;
    }

    private static void Select(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)) return;
        var selection = (SelectionItemPattern)pattern;
        if (!selection.Current.IsSelected) selection.Select();
    }

    private static void SetValue(AutomationElement element, string value)
    {
        if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
            throw new InvalidOperationException(T("目标输入框不支持写入。", "The target field does not accept a value."));
        ((ValuePattern)pattern).SetValue(value);
    }

    private static string? ReadValue(AutomationElement element) =>
        element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ? ((ValuePattern)pattern).Current.Value : null;

    private static Task<AutomationElement> WaitValueAsync(AutomationElement element, string value, CancellationToken token) =>
        WaitAsync(() => ReadValue(element) == value ? element : null, 4000,
            T("目标输入框的内容不匹配。", "The requested value was not applied."), token);

    internal enum InputStage { DevTools, QuickOpen, Loader }
    internal enum InputFailure { Switched, NotFocused, LostFocus, Modifier, InvalidTarget, Unsupported, Rejected }

    internal static InvalidOperationException InputError(InputStage stage, InputFailure failure)
    {
        var action = stage switch
        {
            InputStage.DevTools => T("打开 Claude 开发者工具", "opening Claude DevTools"),
            InputStage.QuickOpen => T("打开快速查找", "opening Quick open"),
            _ => T("运行 SM-Load", "running SM-Load")
        };
        return new(failure switch
        {
            InputFailure.Switched => T($"准备{action}前，前台窗口已切换。请重试并暂时不要切换窗口。",
                $"The foreground window changed before {action}. Retry without switching windows."),
            InputFailure.NotFocused => T($"{action}时，目标窗口未能切到前台。请关闭弹窗并重试。",
                $"Could not bring the target window to the foreground while {action}. Close dialogs and retry."),
            InputFailure.LostFocus => T($"{action}时，目标窗口失去了焦点。请重试并暂时不要切换窗口。",
                $"The target lost focus while {action}. Retry without switching windows."),
            InputFailure.Modifier => T($"{action}时，有修饰键按下。请松开按键后重试。",
                $"A modifier key is held while {action}. Release the keys and retry."),
            InputFailure.InvalidTarget => T($"{action}时，目标窗口不可用。请返回 Claude 聊天页并关闭弹窗后重试。",
                $"The target window is unavailable while {action}. Return to Claude chat, close dialogs and retry."),
            InputFailure.Unsupported => T($"{action}需要 64 位 SkinManager。",
                $"Use 64-bit SkinManager for {action}."),
            _ => T($"{action}时，Windows 未完整接收模拟按键。请使用相同权限运行两个程序后重试。",
                $"Windows did not accept all input while {action}. Run both apps at the same privilege level and retry.")
        });
    }

    private static void Focus(IntPtr target, IntPtr original, IntPtr main, InputStage stage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsClaudeWindow(target) || !IsWindowEnabled(target)) throw InputError(stage, InputFailure.InvalidTarget);
        var foreground = GetForegroundWindow();
        if (foreground == target) return;
        if (foreground != IntPtr.Zero && foreground != original && foreground != main && Pid(foreground) != Environment.ProcessId)
            throw InputError(stage, InputFailure.Switched);
        var foregroundThread = GetWindowThreadProcessId(foreground, out _);
        var currentThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && AttachThreadInput(currentThread, foregroundThread, true);
        bool acquired;
        try
        {
            if (IsIconic(target)) ShowWindow(target, 9);
            BringWindowToTop(target);
            SetForegroundWindow(target);
            acquired = GetForegroundWindow() == target;
        }
        finally { if (attached) AttachThreadInput(currentThread, foregroundThread, false); }
        Thread.Sleep(150);
        if (GetForegroundWindow() != target)
            throw InputError(stage, acquired ? InputFailure.LostFocus : InputFailure.NotFocused);
    }

    private static void SendKeysTo(IntPtr target, InputStage stage, CancellationToken token, params ushort[] keys)
    {
        token.ThrowIfCancellationRequested();
        var events = keys.Select(k => new Input { Type = 1, Key = k })
            .Concat(keys.Reverse().Select(k => new Input { Type = 1, Key = k, Flags = 2 })).ToArray();
        if (!Environment.Is64BitProcess) throw InputError(stage, InputFailure.Unsupported);
        if (!IsClaudeWindow(target) || !IsWindowEnabled(target)) throw InputError(stage, InputFailure.InvalidTarget);
        if (new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c }.Any(k => GetAsyncKeyState(k) < 0))
            throw InputError(stage, InputFailure.Modifier);
        if (GetForegroundWindow() != target) throw InputError(stage, InputFailure.LostFocus);
        if (SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) != events.Length)
            throw InputError(stage, InputFailure.Rejected);
    }
}
