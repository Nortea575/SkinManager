using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using SkinManager.Core;

namespace SkinManager.Claude;

internal static partial class BackgroundDevTools
{
    private sealed class Pending(string code) : Exception(code);
    private sealed class Stop(string code) : Exception(code);
    private static int busy;

    internal static Task<nint> ExecuteAsync(int processId, Action<string>? log, CancellationToken token) =>
        Task.Run(() =>
        {
            if (processId <= 0 || processId == Environment.ProcessId) throw Failure("process");
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw Failure("busy");
            try
            {
                token.ThrowIfCancellationRequested();
                using var process = Process.GetProcessById(processId);
                using var guard = new Guard(process, token);
                return Execute(guard, log);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                var code = error is Stop or Pending ? error.Message : "provider";
                log?.Invoke("background failed code=" + code);
                throw Failure(code);
            }
            finally { Volatile.Write(ref busy, 0); }
        }, token);

    // Only reads and native pattern lookup may retry. A failed action can already
    // have reached Chromium, so the dispatch itself must stay outside this loop.
    private static T Read<T>(Guard guard, Func<T> inspect, int milliseconds = 3600)
    {
        var timer = Stopwatch.StartNew();
        for (;;)
        {
            guard.Check();
            try
            {
                T result = inspect();
                guard.Check();
                return result;
            }
            catch (Exception error) when (error is Pending or ElementNotAvailableException ||
                error is COMException { HResult: unchecked((int)0x80040201) })
            {
                if (timer.ElapsedMilliseconds >= milliseconds)
                    throw new Stop(error is Pending ? error.Message : "stale");
                guard.Pause(150);
            }
        }
    }

    private static nint Execute(Guard guard, Action<string>? log)
    {
        int previous = -1;
        void Report(int count)
        {
            if (previous == count) return;
            previous = count;
            log?.Invoke($"background discovery candidates={count}");
        }
        Page Inspect() => ReadPage(guard, Report);
        void Act(string step, Func<Page, Item> select)
        {
            var command = Read(guard, () =>
            {
                var page = Inspect();
                var item = select(page);
                Verify(page, item);
                var legacy = Resolve(page.Host.Main, page.Document, item);
                // Reconfirm the selection, role, accessible name and target after the
                // native lookup. A tab change during lookup must invalidate Run.
                var fresh = page with { Items = Snapshot(page.Document) };
                var current = select(fresh);
                if (!Automation.Compare(current.Node, item.Node)) throw new Pending("stale");
                Verify(fresh, current);
                return legacy;
            });
            log?.Invoke("background " + step);
            guard.Verify();
            command.DoDefaultAction();
            guard.Check();
        }

        void EnsurePanel(string id, string step)
        {
            if (Read(guard, () => Selected(Panel(Inspect(), id)))) return;
            Act(step, page =>
            {
                var panel = Panel(page, id);
                if (Selected(panel)) throw new Stop("selection");
                return panel;
            });
            Read(guard, () => Selected(Panel(Inspect(), id)) ? true : throw new Pending("navigation"));
        }

        Read(guard, Inspect, 21000);
        log?.Invoke("background bound");
        try
        {
            EnsurePanel("tab-sources", "sources");
            EnsurePanel("tab-navigator-snippets", "snippets");
            // Chromium can restore the editor tabs before it rebuilds Run snippet.
            // Selecting the inert tab and returning rebuilds the snippet toolbar.
            if (Read(guard, () => EditorState(Inspect()).Selected) == ClaudePreferences.LoaderName)
                Act("pad", page => EditorState(page) is { Selected: ClaudePreferences.LoaderName } pair
                    ? pair.Pad : throw new Pending("selection"));
            Act("loader", page => EditorState(page) is { Selected: ClaudePreferences.PadName } pair
                ? pair.Loader : throw new Pending("selection"));
            Act("run", page => EditorState(page) is { Selected: ClaudePreferences.LoaderName, Run: { } run }
                ? run : throw new Pending("run"));
        }
        finally
        {
            // Cancellation, native activation or a changed host precludes even cleanup.
            // A missing editor, on the other hand, still permits closing our own tool.
            guard.Verify();
            Act("close", CloseButton);
            Read(guard, () =>
            {
                if (!Closed(guard)) throw new Pending("close");
                guard.Pause(120);
                return Closed(guard) ? true : throw new Pending("close");
            });
            log?.Invoke("background closed");
        }
        guard.Check();
        return guard.Bound!.Main;
    }

    private static InvalidOperationException Failure(string code)
    {
        static string T(string zh, string en) => AppLocalization.IsEnglish ? en : zh;
        string message = code switch
        {
            "busy" => T("Claude 后台启动正在进行。", "A Claude background launch is already in progress."),
            "process" or "changed" or "guard" => T("无法确认本次启动的 Claude 进程或隐藏窗口，已停止后台操作。",
                "Could not verify the newly launched Claude process or its hidden window. Background actions stopped."),
            "interference" => T("Claude 已显示窗口或取得焦点，已停止后台操作。",
                "Claude showed a window or gained focus. Background actions stopped."),
            "document" or "renderer" => T("未找到唯一停靠在 Claude 隐藏主窗口中的开发者工具。请检查开发者模式。",
                "Could not identify docked DevTools in the hidden Claude window. Check developer mode."),
            "pair" or "selection" or "navigation" or "offscreen" => T(
                "请在 Claude 开发者工具的 Sources（源代码）→ Snippets（代码片段）中依次打开 SM-Test-Pad 和 SM-Load，保留两个可见编辑器标签并选中其中一个，然后完全退出 Claude 再重试。",
                "In Claude DevTools → Sources → Snippets, open SM-Test-Pad and SM-Load. Keep both editor tabs visible with one selected, then quit Claude completely and retry."),
            "run" => T("未能确认 SM-Load 已选中且有唯一的“运行代码片段”按钮。未发送运行操作。",
                "Could not confirm the selected SM-Load tab and its Run snippet button. No run action was sent."),
            "toolbar" or "close" => T("无法确认 Claude 开发者工具的关闭按钮或关闭结果。请在 Claude 中检查工具栏。",
                "Could not verify the DevTools close button or confirm closure. Check the toolbar in Claude."),
            "ambiguous" or "unverified" => T("无法唯一确认 Claude 开发者工具或目标控件，已停止操作。",
                "Could not uniquely identify Claude DevTools or the requested control. Background actions stopped."),
            _ => T("无法确认 Claude 开发者工具的辅助功能状态，已停止操作。",
                "Could not confirm the accessibility state of Claude DevTools. Background actions stopped.")
        };
        var error = new InvalidOperationException(message);
        error.Data[nameof(BackgroundDevTools)] = code;
        return error;
    }
}
