using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SkinManager.Claude;

internal static partial class BackgroundDevTools
{
    private delegate bool EnumProc(nint hwnd, nint data);
    [DllImport("user32")] private static extern bool EnumWindows(EnumProc callback, nint data);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint hwnd, EnumProc callback, nint data);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Rect bounds);
    [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    [DllImport("user32", EntryPoint = "GetWindowLongW")]
    private static extern uint GetStyle(nint hwnd, int index);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder value, int count);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }

    private sealed record Host(nint Main, uint Thread, nint Renderer, int[] DocumentId);

    private static string WindowClass(nint hwnd)
    {
        var name = new StringBuilder(80);
        return GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    private static bool Candidate(nint hwnd)
    {
        const uint child = 0x40000000, disabled = 0x08000000, visible = 0x10000000;
        const uint toolWindow = 0x80, noActivate = 0x08000000;
        var style = GetStyle(hwnd, -16);
        var exStyle = GetStyle(hwnd, -20);
        int minX = GetSystemMetrics(28), minY = GetSystemMetrics(29);
        return GetAncestor(hwnd, 2) == hwnd && GetWindow(hwnd, 4) == 0 && !IsWindowVisible(hwnd) &&
            style != 0 && (style & (child | disabled | visible)) == 0 && (exStyle & (toolWindow | noActivate)) == 0 &&
            Regex.IsMatch(WindowClass(hwnd), @"\AChrome_WidgetWin_[0-9]+\z") &&
            GetClientRect(hwnd, out var rect) && minX > 0 && minY > 0 &&
            rect.Right - rect.Left >= minX && rect.Bottom - rect.Top >= minY;
    }

    // No input hooks. Latch any visible window or native activation of this launch even
    // while the worker is waiting on a provider. Other applications may freely change focus.
    private sealed class Guard : IDisposable
    {
        private readonly Process process;
        private readonly CancellationToken token;
        private readonly Timer monitor;
        private string? stopped;
        private volatile Host? bound;
        internal int Pid { get; }
        internal Host? Bound => bound;

        internal Guard(Process process, CancellationToken token)
        {
            this.process = process;
            this.token = token;
            Pid = process.Id;
            using var self = Process.GetCurrentProcess();
            // Keep the process handle for the full operation, including final verification.
            if (process.SafeHandle.IsInvalid || process.HasExited || process.SessionId != self.SessionId ||
                !ClaudeAutoLaunch.IsDesktopPath(process.MainModule?.FileName))
                throw new Stop("process");
            Check();
            monitor = new Timer(_ => Observe(), null, 35, 35);
        }

        private bool Owns(nint hwnd) => hwnd != 0 && GetWindowThreadProcessId(hwnd, out int owner) != 0 && owner == Pid;

        private void Observe()
        {
            if (Volatile.Read(ref stopped) != null || token.IsCancellationRequested) return;
            try
            {
                bool visible = false;
                bool scanned = EnumWindows((hwnd, _) =>
                {
                    if (Owns(hwnd) && IsWindowVisible(hwnd)) visible = true;
                    return true;
                }, 0);
                if (!scanned) StopNow("guard");
                if (visible || Owns(GetForegroundWindow())) StopNow("interference");
                if (bound is not { } target) return;
                if (GetWindowThreadProcessId(target.Main, out int owner) != target.Thread || owner != Pid)
                    StopNow("changed");
                var gui = new GuiInfo { Size = Marshal.SizeOf<GuiInfo>() };
                if (!GetGUIThreadInfo(target.Thread, ref gui)) StopNow("guard");
                if (IsWindowVisible(target.Main) || Owns(gui.Active) || Owns(gui.Focus) || Owns(gui.Capture) ||
                    Owns(gui.MenuOwner) || Owns(gui.MoveSize)) StopNow("interference");
            }
            catch { StopNow("guard"); }
        }

        private void StopNow(string code) => Interlocked.CompareExchange(ref stopped, code, null);

        internal void Check()
        {
            token.ThrowIfCancellationRequested();
            Observe();
            if (Volatile.Read(ref stopped) is { } code) throw new Stop(code);
            if (process.HasExited) throw new Stop("process");
            token.ThrowIfCancellationRequested();
        }

        internal void Pause(int ms)
        {
            if (token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested();
            Check();
        }

        internal List<(nint Main, uint Thread)> Candidates()
        {
            Check();
            var result = new List<(nint Main, uint Thread)>();
            if (!EnumWindows((hwnd, _) =>
            {
                var thread = GetWindowThreadProcessId(hwnd, out int owner);
                if (owner == Pid && thread != 0 && Candidate(hwnd)) result.Add((hwnd, thread));
                return true;
            }, 0)) throw new Stop("guard");
            if (bound is { } target && !result.Contains((target.Main, target.Thread))) throw new Stop("changed");
            Check();
            return result;
        }

        internal List<nint> Renderers(nint main, uint thread)
        {
            var result = new List<nint>();
            EnumChildWindows(main, (child, _) =>
            {
                if (GetWindowThreadProcessId(child, out int pid) == thread && pid == Pid &&
                    GetAncestor(child, 2) == main && WindowClass(child) == "Chrome_RenderWidgetHostHWND")
                    result.Add(child);
                return true;
            }, 0);
            Check();
            return result;
        }

        internal void Bind(Host identity)
        {
            if (bound is { } prior && (prior.Main != identity.Main || prior.Thread != identity.Thread ||
                prior.Renderer != identity.Renderer || !prior.DocumentId.SequenceEqual(identity.DocumentId)))
                throw new Stop("changed");
            bound = identity;
            Verify();
        }

        internal void Verify()
        {
            Check();
            var target = bound ?? throw new Stop("changed");
            if (!Candidate(target.Main) || GetWindowThreadProcessId(target.Renderer, out int owner) != target.Thread ||
                owner != Pid || GetAncestor(target.Renderer, 2) != target.Main ||
                WindowClass(target.Renderer) != "Chrome_RenderWidgetHostHWND") throw new Stop("changed");
            Check();
        }

        public void Dispose() => monitor.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
