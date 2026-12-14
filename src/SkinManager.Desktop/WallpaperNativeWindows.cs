using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SkinManager.Desktop;

internal static class WallpaperNativeWindows
{
    internal const string Host = "WPEOverlappedWallpaper";
    internal sealed record Window(long Handle, long Parent, string Class, bool Visible,
        int X, int Y, int Width, int Height, int ClientWidth, int ClientHeight, bool Offscreen);

    internal sealed record DesktopState(string[] Displays, string Selection, Window[] Renderers)
    {
        internal bool SameAs(DesktopState other) =>
            Selection == other.Selection && Displays.SequenceEqual(other.Displays) && Renderers.SequenceEqual(other.Renderers);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool Visit(nint window, nint data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, Visit callback, nint data);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string cls, string? title);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] internal static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint window, uint message, nint wparam, nint lparam);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint window, uint message,
        nint wparam, nint lparam, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowLongW(nint window, int index, int style);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    private delegate void ForegroundEvent(nint hook, uint id, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockSetForegroundWindow(uint command);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWinEventHook(uint first, uint last, nint module,
        ForegroundEvent callback, int pid, int thread, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message msg, nint hwnd, uint min, uint max, uint flags);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message msg);

    internal sealed record FocusChange(long Qpc, long Handle);
    internal sealed class FocusTrace
    {
        public long Initial { get; set; }
        public long Locked { get; set; }
        public long Unlocked { get; set; }
        public int LockError { get; set; }
        public bool Released { get; set; }
        public int UnlockError { get; set; }
        public long End { get; set; }
        public int Samples { get; set; }
        public long MaxGap { get; set; }
        public List<FocusChange> Changes { get; } = [];
    }

    // The out-of-context hook delivers only WE foreground events to the window guard.
    internal sealed class ForegroundWatch : IDisposable
    {
        private readonly Dictionary<nint, uint> _activated = [];
        private readonly ForegroundEvent _callback;
        private readonly nint _hook;
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _sampler;
        private uint _lockedTick, _unlockedTick;
        internal FocusTrace Trace { get; } = new();
        internal bool Locked => _sampler != null;

        internal ForegroundWatch(int pid)
        {
            const uint foreground = 3;
            _callback = (_, _, window, _, _, _, tick) => _activated[window] = tick;
            _hook = SetWinEventHook(foreground, foreground, 0, _callback, pid, 0, 0);
            if (_hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        internal void Lock(int maxMs, bool highFrequency)
        {
            _sampler = Task.Factory.StartNew(() => Monitor(maxMs, highFrequency), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (Task.WaitAny(_started.Task, _sampler) == 1) _sampler.GetAwaiter().GetResult();
        }

        // SetWindowLong on the target can block. Keep the time limit and direct checks independent.
        private void Monitor(int maxMs, bool highFrequency)
        {
            Trace.Initial = GetForegroundWindow();
            if (!LockSetForegroundWindow(1))
            {
                Trace.LockError = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(AppLocalization.Get("无法保护前台窗口，请回到 SkinManager 后重新开始原生合成。"));
            }
            var last = Trace.Locked = Stopwatch.GetTimestamp();
            _lockedTick = (uint)Environment.TickCount64;
            try
            {
                _started.SetResult();
                var previous = Trace.Initial;
                while (Stopwatch.GetElapsedTime(Trace.Locked).TotalMilliseconds < 220)
                {
                    if (_release.IsSet && Trace.Unlocked == 0) Release();
                    var current = GetForegroundWindow();
                    var now = Stopwatch.GetTimestamp();
                    Trace.Samples++;
                    Trace.MaxGap = Math.Max(Trace.MaxGap, now - last);
                    if (current != previous)
                    {
                        lock (Trace.Changes) Trace.Changes.Add(new FocusChange(now, current));
                        previous = current;
                    }
                    last = now;
                    if (highFrequency) Thread.SpinWait(1024);
                    else if (_release.Wait(2)) break;
                }
                Trace.End = Stopwatch.GetTimestamp();
                if (Trace.Unlocked == 0)
                    _release.Wait(Math.Max(0, maxMs - 16 - (int)Stopwatch.GetElapsedTime(Trace.Locked).TotalMilliseconds));
            }
            finally { if (Trace.Unlocked == 0) Release(); }
        }

        private void Release()
        {
            Trace.Released = LockSetForegroundWindow(2);
            if (!Trace.Released) Trace.UnlockError = Marshal.GetLastWin32Error();
            _unlockedTick = (uint)Environment.TickCount64;
            Trace.Unlocked = Stopwatch.GetTimestamp();
            // Windows releases the lock itself on a user-initiated foreground switch.
            if (!Trace.Released && GetForegroundWindow() == Trace.Initial)
                throw new Win32Exception(Trace.UnlockError);
        }

        internal void Unlock()
        {
            if (_sampler == null) return;
            _release.Set();
            var task = _sampler;
            _sampler = null;
            task.GetAwaiter().GetResult();
        }

        internal (bool Direct, uint? Tick, bool Unprotected) Observe(nint handle)
        {
            while (PeekMessageW(out var msg, 0, 0, 0, 1)) DispatchMessageW(ref msg);
            var current = GetForegroundWindow();
            bool direct;
            lock (Trace.Changes) direct = current == handle || Trace.Changes.Any(point => point.Handle == handle);
            if (!_activated.Remove(handle, out var tick)) return (direct, null, false);
            var end = Trace.Unlocked == 0 ? (uint)Environment.TickCount64 : _unlockedTick;
            var guarded = current == Trace.Initial && Trace.Initial != 0 &&
                unchecked(tick - _lockedTick) <= unchecked(end - _lockedTick);
            return (direct, tick, !guarded);
        }

        public void Dispose()
        {
            try { Unlock(); }
            finally
            {
                _release.Dispose();
                if (!UnhookWinEvent(_hook)) throw new Win32Exception(Marshal.GetLastWin32Error());
                GC.KeepAlive(_callback);
            }
        }
    }

    internal static int OffscreenX => GetSystemMetrics(76) + GetSystemMetrics(78) + 2048;

    internal static bool Responds(nint handle)
    {
        const uint blockAbortHungErrorOnExit = 1 | 2 | 32;
        return !IsHungAppWindow(handle) &&
               SendMessageTimeoutW(handle, 0, 0, 0, blockAbortHungErrorOnExit, 450, out _) != 0;
    }

    internal static void CheckEngine(int pid)
    {
        Window? blocked = null;
        EnumWindows((handle, _) =>
        {
            var w = Inspect(handle, pid);
            if (w?.Class is "WPETrayWindow" or "WPEEventWindow" or Host)
            {
                if (w.Class == Host)
                {
                    var title = new StringBuilder(256);
                    GetWindowText(handle, title, title.Capacity);
                    if (title.ToString().StartsWith("SM300-", StringComparison.Ordinal)) blocked = w;
                }
                if (blocked == null && !Responds(handle)) blocked = w;
            }
            return blocked == null;
        }, 0);
        if (blocked != null) throw new InvalidOperationException(AppLocalization.Format(
            "Wallpaper Engine 未响应或仍有未关闭的合成窗口。已停止启动新任务。进程 {0}，窗口 {1}。", pid, blocked.Handle));
    }

    internal static Window? Named(string name, int pid, nint bound)
    {
        Window? Match(nint handle)
        {
            var w = Inspect(handle, pid);
            if (w?.Class != Host || w.Parent != 0) return null;
            var title = new StringBuilder(256);
            GetWindowText(handle, title, title.Capacity);
            return title.ToString() == name ? w : null;
        }
        if (bound != 0) return Match(bound);
        Window? found = null;
        EnumWindows((handle, _) =>
        {
            found = Match(handle);
            return found == null;
        }, 0);
        return found;
    }

    internal static Window? Renderer(nint handle, string cls, int pid) => Inspect(FindWindowEx(handle, 0, cls, null), pid);

    internal static Window? Inspect(nint window, int pid)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out var owner) == 0 || owner != pid ||
            !GetWindowRect(window, out var rect) || !GetClientRect(window, out var client)) return null;
        var cls = new StringBuilder(128);
        if (GetClassName(window, cls, cls.Capacity) == 0) return null;
        return new Window(window, GetParent(window), cls.ToString(), IsWindowVisible(window),
            rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, client.Right, client.Bottom,
            MonitorFromWindow(window, 0) == 0);
    }

    internal static void Resize(nint window, int x, int width, int height)
    {
        const uint noActivateAsync = 0x10 | 0x4000;
        if (!SetWindowPos(window, 1, x, 200, width, height, noActivateAsync))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static void PreventActivation(nint window)
    {
        const int extendedStyle = -20, noActivate = 0x08000000, toolWindow = 0x80, appWindow = 0x40000;
        int previous = GetWindowLongW(window, extendedStyle);
        if (previous == 0 && Marshal.GetLastWin32Error() != 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        int desired = (previous | noActivate | toolWindow) & ~appWindow;
        if (desired == previous) return;
        if (SetWindowLongW(window, extendedStyle, desired) == 0 && Marshal.GetLastWin32Error() != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if ((GetWindowLongW(window, extendedStyle) & (noActivate | toolWindow | appWindow)) != (noActivate | toolWindow))
            throw new InvalidOperationException(AppLocalization.Get("无法保护前台窗口，请回到 SkinManager 后重新开始原生合成。"));
    }

    internal static void Close(nint window)
    {
        if (!PostMessage(window, 0x10, 0, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static DesktopState Snapshot(int pid, string config, nint excluded = 0)
    {
        var renderers = new List<Window>();
        bool Add(nint handle, nint unused)
        {
            var w = Inspect(handle, pid);
            if (w != null && (w.Class.StartsWith("WPEDesktop", StringComparison.Ordinal) || w.Class == Host))
                renderers.Add(w);
            return true;
        }
        EnumWindows((handle, _) =>
        {
            if (handle != excluded)
            {
                Add(handle, 0);
                EnumChildWindows(handle, Add, 0);
            }
            return true;
        }, 0);

        using var document = JsonDocument.Parse(File.ReadAllText(config), new JsonDocumentOptions { MaxDepth = 200 });
        var selections = document.RootElement.EnumerateObject()
            .Where(account => account.Value.ValueKind == JsonValueKind.Object &&
                account.Value.TryGetProperty("general", out var general) && general.TryGetProperty("wallpaperconfig", out _))
            .Select(account => account.Name + '\0' + account.Value.GetProperty("general").GetProperty("wallpaperconfig").GetRawText())
            .Order(StringComparer.Ordinal).ToArray();
        if (selections.Length == 0) throw new InvalidDataException(AppLocalization.Get("无法核实 Wallpaper Engine 的桌面选择。"));
        return new DesktopState(GetDisplays(), Hash(string.Join('\0', selections)), renderers.OrderBy(w => w.Handle).ToArray());
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void Reserved();
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
    }

    private static string[] GetDisplays()
    {
        var desktop = (IDesktopWallpaper)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"))!)!;
        try
        {
            var displays = new string[desktop.GetMonitorDevicePathCount()];
            for (uint i = 0; i < displays.Length; i++)
            {
                var id = desktop.GetMonitorDevicePathAt(i);
                displays[i] = Hash(id + '\0' + desktop.GetWallpaper(id));
            }
            Array.Sort(displays, StringComparer.Ordinal);
            return displays;
        }
        finally { Marshal.ReleaseComObject(desktop); }
    }
}
