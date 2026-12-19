using System.Diagnostics;
using System.IO;
using SkinManager.Core;

namespace SkinManager.Claude;

// This path has no fallback to the interactive launcher, file picker, or keyboard.
internal static class BackgroundStartup
{
    private static string T(string zh, string en) => AppLocalization.IsEnglish ? en : zh;

    internal static ProcessStartInfo StartInfo(string path)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        info.ArgumentList.Add("--startup");
        info.Environment[ClaudeAutoLaunch.DevToolsEnvironmentVariable] = "bottom";
        return info;
    }

    private static void RequireStopped()
    {
        if (ClaudeAutoLaunch.IsClaudeRunning())
            throw new InvalidOperationException(T("Claude 已在运行，本次跳过后台启动。", "Claude is running. Background start was skipped."));
    }

    private static Process? Configure(bool launch, Action<string>? log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var mutex = new Mutex(false, @"Local\SkinManager.Claude.Background.v1");
        try
        {
            if (!mutex.WaitOne(0))
                throw new InvalidOperationException(T("另一个窗口正在准备 Claude。", "Claude is being prepared by another window."));
        }
        catch (AbandonedMutexException) { }
        try
        {
            ClaudeAutoLaunch.CheckLauncher();
            RequireStopped();
            ClaudeAutoLaunch.EnsureLoader(Snippets.Loader, false, token, background: true);
            log?.Invoke("profile-ready");
            if (!launch) return null;

            var info = StartInfo(ClaudeAutoLaunch.Launcher);
            RequireStopped();
            token.ThrowIfCancellationRequested();
            log?.Invoke("launch-requested");
            return Process.Start(info) ?? throw new InvalidOperationException(T("Claude 启动失败。", "Claude could not start."));
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal static void Prepare(CancellationToken token) => Configure(false, null, token);

    internal static async Task<nint> RunAsync(Action<string>? log, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(55));
        var ct = deadline.Token;
        using var process = Configure(true, log, ct)!;
        using var self = Process.GetCurrentProcess();
        // Only attach to the launch result. Do not guess the target by title or newest PID.
        if (process.HasExited || process.SessionId != self.SessionId ||
            !ClaudeAutoLaunch.IsDesktopPath(process.MainModule?.FileName))
            throw new InvalidOperationException(T("无法确认本次启动的 Claude 进程。", "Could not identify the new Claude Desktop process."));
        log?.Invoke("process-verified");
        var window = await BackgroundDevTools.ExecuteAsync(process.Id, log, ct).ConfigureAwait(false);
        if (window == 0 || process.HasExited)
            throw new InvalidOperationException(T("Claude 已关闭，未验证加载结果。", "Claude closed before the result could be verified."));
        log?.Invoke("tools-closed");
        return window;
    }
}
