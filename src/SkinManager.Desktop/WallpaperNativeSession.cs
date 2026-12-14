using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using static SkinManager.Desktop.WallpaperNativeWindows;

namespace SkinManager.Desktop;

internal sealed class WallpaperNativeSession : IAsyncDisposable
{
    private const int OpenTimeoutMs = 9000;
    private const int ForegroundLimitMs = 1200;
    private readonly CancellationTokenSource _stop;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action<WallpaperNativeSession, string>? _observe;
    private readonly bool _traceFocus;
    private Task _worker = null!;
    private volatile ExceptionDispatchInfo? _failure;
    private ExceptionDispatchInfo? _observerFailure;

    internal string Name { get; } = $"SM300-{Guid.NewGuid():N}";
    internal int ProcessId { get; private set; }
    internal nint Handle { get; private set; }
    internal string RendererClass { get; private set; } = "";
    internal string Version { get; private set; } = "";
    internal int Samples { get; private set; }
    internal int DesktopChecks { get; private set; }
    internal Window? Target { get; private set; }
    internal DesktopState? Baseline { get; private set; }
    internal bool Closed { get; private set; }
    internal int CloseRequests { get; private set; }
    internal bool TookFocus { get; private set; }
    internal bool FocusSampled { get; private set; }
    internal uint? FocusEventTick { get; private set; }
    internal bool Onscreen { get; private set; }
    internal FocusTrace? Focus { get; private set; }
    internal long ForegroundMs { get; private set; }
    internal CancellationToken Token { get; }

    private WallpaperNativeSession(CancellationToken token, Action<WallpaperNativeSession, string>? observe, bool traceFocus)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = _stop.Token;
        _observe = observe;
        _traceFocus = traceFocus;
    }

    internal static async Task<WallpaperNativeSession> OpenAsync(string projectJson, int width, int height,
        CancellationToken token, Action<WallpaperNativeSession, string>? observe = null, bool traceFocus = false)
    {
        token.ThrowIfCancellationRequested();
        if (width is < 2 or > 16000 || height is < 2 or > 16000)
            throw new ArgumentOutOfRangeException(nameof(width), AppLocalization.Get("请检查原生合成尺寸。"));

        var session = new WallpaperNativeSession(token, observe, traceFocus);
        session._worker = Task.Factory.StartNew(() => session.Run(projectJson, width, height),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await Task.WhenAny(session._ready.Task, session._worker).ConfigureAwait(false);
        try
        {
            if (session._worker.IsCompleted) await session._worker.ConfigureAwait(false);
            session.Check();
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal void Check()
    {
        _failure?.Throw();
        _observerFailure?.Throw();
        Token.ThrowIfCancellationRequested();
    }

    private void Report(string stage)
    {
        if (_observe == null || _observerFailure != null) return;
        try { _observe(this, stage); }
        catch (Exception error)
        {
            // A failed progress callback must not bypass initialization or window cleanup.
            _observerFailure = ExceptionDispatchInfo.Capture(error);
            _stop.Cancel();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _stop.Cancel();
            await _worker.ConfigureAwait(false);
        }
        finally { _stop.Dispose(); }
    }

    internal static bool HasEngine
    {
        get
        {
            using var engine = FindEngine();
            return engine is { HasExited: false };
        }
    }

    private static Process? FindEngine()
    {
        using var current = Process.GetCurrentProcess();
        var candidates = Process.GetProcessesByName("wallpaper64").Concat(Process.GetProcessesByName("wallpaper32")).ToArray();
        var local = candidates.Where(p => p.SessionId == current.SessionId).ToArray();
        foreach (var process in candidates)
            if (local.Length != 1 || process != local[0]) process.Dispose();
        return local.Length == 1 ? local[0] : null;
    }

    private void Run(string projectJson, int width, int height)
    {
        using var active = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\SkinManager.WallpaperNative", out var created);
        if (!created) throw new InvalidOperationException(AppLocalization.Get("另一个原生合成任务仍在运行。"));
        var project = WallpaperScanner.LoadProject(projectJson);
        if (project.Type == "scene")
        {
            var (scene, package) = WallpaperSceneEntry.GetEntryNames(project);
            if (WallpaperScanner.GetSafeAssetPath(project, package) != null ||
                WallpaperScanner.GetSafeAssetPath(project, scene) != null) RendererClass = "WPEDesktopDX11Window";
        }
        else if (project.Type == "web" && Path.GetExtension(project.EntryFile)?.ToLowerInvariant() is ".html" or ".htm" &&
                 WallpaperScanner.GetSafeAssetPath(project, project.EntryFile) != null) RendererClass = "WPEDesktopCEFWindow";
        if (RendererClass == "")
            throw new InvalidDataException(AppLocalization.Get("原生合成需要有效的 Scene 或本地 Web 项目入口。"));
        using var engine = FindEngine() ?? throw new InvalidOperationException(
            AppLocalization.Get("原生合成需要当前桌面有且仅有一个正在运行的 Wallpaper Engine 实例。"));
        var module = engine.MainModule!;
        if (module.FileVersionInfo.ProductName != "Wallpaper Engine")
            throw new InvalidDataException(AppLocalization.Get("无法核实 Wallpaper Engine 进程。"));
        ProcessId = engine.Id;
        Version = module.FileVersionInfo.FileVersion!;
        var directory = Path.GetDirectoryName(module.FileName)!;
        var config = Path.Combine(directory, "config.json");
        var previousDpi = SetThreadDpiAwarenessContext(-4);
        try
        {
            CheckEngine(ProcessId);
            Baseline = Snapshot(ProcessId, config);
            Report("baseline");
            var x = OffscreenX;
            var start = new ProcessStartInfo(module.FileName)
            {
                UseShellExecute = false,
                WorkingDirectory = directory,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[] { "-control", "openWallpaper", "-file", project.ProjectPath, "-playInWindow", Name,
                "-width", width.ToString(CultureInfo.InvariantCulture), "-height", height.ToString(CultureInfo.InvariantCulture),
                "-x", x.ToString(CultureInfo.InvariantCulture), "-y", "200", "-borderless" }) start.ArgumentList.Add(arg);
            Check();
            if (engine.HasExited) throw TargetLost();
            using var foreground = new ForegroundWatch(ProcessId);
            Focus = foreground.Trace;
            if (Named(Name, ProcessId, 0) != null) throw TargetLost();
            var gate = new ShutdownGate(width, height, RendererClass);
            foreground.Lock(ForegroundLimitMs, _traceFocus);
            var clock = Stopwatch.StartNew();
            Report("locked");
            Check();
            using var command = Process.Start(start)!;
            try
            {
                Report("issued");
                MonitorSession(engine, command, clock, foreground, config, x, width, height, gate);
            }
            catch (Exception error)
            {
                _failure = ExceptionDispatchInfo.Capture(error);
                _stop.Cancel();
                throw;
            }
            finally
            {
                CloseTarget(engine, command, clock, foreground, gate);
                VerifyDesktop(engine, config);
                Report("closed");
                if (TookFocus || Onscreen) throw TargetLost();
                _observerFailure?.Throw();
            }
        }
        finally { SetThreadDpiAwarenessContext(previousDpi); }
    }

    private void MonitorSession(Process engine, Process command, Stopwatch clock, ForegroundWatch foreground,
        string config, int x, int width, int height, ShutdownGate gate)
    {
        var resized = false;
        Task<string>? stderr = null;
        Task<string>? stdout = null;
        long renderer = 0;
        long nextCheck = 0;
        // The CLI request cannot be withdrawn. Finish opening the renderer even when cancelled.
        while (!_ready.Task.IsCompleted || !Token.IsCancellationRequested)
        {
            if (engine.HasExited) throw TargetLost();
            var host = ReadHost(foreground);
            if (stderr == null && (host != null || clock.ElapsedMilliseconds > 120))
            {
                stdout = command.StandardOutput.ReadToEndAsync();
                stderr = command.StandardError.ReadToEndAsync();
            }
            if (_ready.Task.IsCompleted)
            {
                var current = Inspect((nint)renderer, ProcessId);
                gate.Observe(clock.ElapsedMilliseconds, true, host, current);
                if (!Matches(host, width, height) || !Matches(current, width, height) ||
                    current!.Parent != Handle || current.Class != RendererClass)
                    throw TargetLost();
                if (clock.ElapsedMilliseconds >= nextCheck)
                {
                    VerifyDesktop(engine, config);
                    nextCheck = clock.ElapsedMilliseconds + 500;
                }
            }
            else if (clock.ElapsedMilliseconds > OpenTimeoutMs)
                throw new TimeoutException(AppLocalization.Get("等待 Wallpaper Engine 离屏渲染窗口超时。"));
            else if (command.HasExited && stderr is { IsCompleted: true } && stdout is { IsCompleted: true } &&
                     host is { Visible: true, Offscreen: true })
            {
                if (!resized)
                {
                    stdout.GetAwaiter().GetResult();
                    var error = stderr.GetAwaiter().GetResult().Trim();
                    if (command.ExitCode != 0 || error.Length != 0)
                        throw new IOException(AppLocalization.Format("Wallpaper Engine 未能打开合成窗口。{0}", error));
                    Report("commandExited");
                    Resize(Handle, x, width, height);
                    resized = true;
                }
                var child = Renderer(Handle, RendererClass, ProcessId);
                if (Matches(host, width, height) && Matches(child, width, height))
                {
                    renderer = child!.Handle;
                    Target = host;
                    ReleaseForeground(foreground);
                    RecordFocus(foreground);
                    if (TookFocus || Onscreen) throw TargetLost();
                    VerifyDesktop(engine, config);
                    nextCheck = clock.ElapsedMilliseconds + 500;
                    gate.Observe(clock.ElapsedMilliseconds, true, host, child);
                    Report("ready");
                    _ready.SetResult();
                }
            }
            if (foreground.Locked && clock.ElapsedMilliseconds >= ForegroundLimitMs)
                ReleaseForeground(foreground);
            if (!Token.IsCancellationRequested) Token.WaitHandle.WaitOne(Handle == 0 ? 1 : 8);
            else if (!_ready.Task.IsCompleted) Thread.Sleep(Handle == 0 ? 1 : 8);
        }
    }

    private static bool Matches(Window? window, int width, int height) =>
        window is { Visible: true, Offscreen: true } && MatchesSize(window, width, height);

    private static bool MatchesSize(Window window, int width, int height) =>
        window.Width == width && window.Height == height && window.ClientWidth == width && window.ClientHeight == height;

    private void ReleaseForeground(ForegroundWatch foreground)
    {
        if (!foreground.Locked) return;
        foreground.Unlock();
        ForegroundMs = (long)Stopwatch.GetElapsedTime(foreground.Trace.Locked, foreground.Trace.Unlocked).TotalMilliseconds;
        Report("unlocked");
    }

    private void RecordFocus(ForegroundWatch foreground)
    {
        if (Handle == 0) return;
        var observed = foreground.Observe(Handle);
        if (observed.Direct)
        {
            FocusSampled = true;
            Report("sampled");
        }
        FocusEventTick ??= observed.Tick;
        if (observed.Tick != null) Report("activated");
        TookFocus |= FocusSampled || observed.Unprotected;
    }

    private Window? ReadHost(ForegroundWatch foreground)
    {
        ++Samples;
        var host = Named(Name, ProcessId, Handle);
        if (host == null) return null;
        Handle = (nint)host.Handle;
        if (Target == null)
        {
            Target = host;
            Report("seen");
        }
        Onscreen |= host.Visible && !host.Offscreen;
        if (host.Offscreen)
        {
            PreventActivation(Handle);
            Report("protected");
        }
        RecordFocus(foreground);
        if (Onscreen || (_ready.Task.IsCompleted && TookFocus)) throw TargetLost();
        return host;
    }

    private void VerifyDesktop(Process engine, string config)
    {
        if (engine.HasExited || !Baseline!.SameAs(Snapshot(ProcessId, config, Closed ? 0 : Handle)))
            throw new InvalidOperationException(AppLocalization.Get("原桌面壁纸或渲染窗口发生变化，已中止本次合成。"));
        ++DesktopChecks;
    }

    // WM_CLOSE during WE initialization can deadlock the renderer and its owner.
    internal sealed class ShutdownGate(int width, int height, string rendererClass)
    {
        private long _boundHost, _boundChild;
        private Window? _host;
        private Window? _child;
        private long _since;
        internal bool Stable { get; private set; }

        internal void Observe(long elapsedMs, bool commandExited, Window? host, Window? child)
        {
            if (!commandExited || host == null || child == null || host.Parent != 0 || host.Class != Host ||
                child.Parent != host.Handle || child.Class != rendererClass || !ValidPair(host, child))
            {
                _host = _child = null;
                Stable = false;
                return;
            }

            if (_host != host || _child != child)
            {
                _host = host;
                _child = child;
                _since = elapsedMs;
            }
            Stable = elapsedMs - _since >= 1800;
        }

        private bool ValidPair(Window host, Window child)
        {
            // Bind only after normal initialization. A later move/resize stops capture, but the
            // same pair can still close after settling at its new location and size.
            if (_boundHost == 0)
            {
                if (!Matches(host, width, height) || !Matches(child, width, height)) return false;
                _boundHost = host.Handle;
                _boundChild = child.Handle;
            }
            return host.Handle == _boundHost && child.Handle == _boundChild &&
                   host.Visible && child.Visible && host.Offscreen == child.Offscreen &&
                   host.ClientWidth >= 2 && host.ClientHeight >= 2 &&
                   MatchesSize(host, host.ClientWidth, host.ClientHeight) &&
                   MatchesSize(child, host.ClientWidth, host.ClientHeight);
        }

        internal bool Responsive(Func<nint, bool> probe) =>
            Stable && probe((nint)_host!.Handle) && probe((nint)_child!.Handle);
    }

    private void CloseTarget(Process engine, Process command, Stopwatch clock, ForegroundWatch foreground, ShutdownGate gate)
    {
        var deadline = clock.ElapsedMilliseconds + 5000;
        Report("closing");
        while (!engine.HasExited)
        {
            var host = Named(Name, ProcessId, Handle);
            if (host != null)
            {
                Handle = (nint)host.Handle;
                Target ??= host;
                RecordFocus(foreground);
                Onscreen |= host.Visible && !host.Offscreen;
                if (CloseRequests == 0)
                {
                    var child = Renderer(Handle, RendererClass, ProcessId);
                    gate.Observe(clock.ElapsedMilliseconds, command.HasExited && command.ExitCode == 0, host, child);
                    if (gate.Stable)
                    {
                        if (!gate.Responsive(Responds)) throw UnconfirmedClose();
                        Report("responsive");
                        if (engine.HasExited || Named(Name, ProcessId, Handle) != host ||
                            Renderer(Handle, RendererClass, ProcessId) != child) throw UnconfirmedClose();
                        Close(Handle);
                        ++CloseRequests;
                        Report("posted");
                        deadline = clock.ElapsedMilliseconds + 4500;
                    }
                }
            }
            else if (Handle != 0 || (command.HasExited && clock.ElapsedMilliseconds >= OpenTimeoutMs))
            {
                gate.Observe(clock.ElapsedMilliseconds, false, null, null);
                ReleaseForeground(foreground);
                Thread.Sleep(200);
                if (Inspect(Handle, ProcessId) == null && Named(Name, ProcessId, 0) == null)
                {
                    RecordFocus(foreground);
                    Closed = true;
                    return;
                }
            }
            if (clock.ElapsedMilliseconds >= deadline) throw UnconfirmedClose();
            if (foreground.Locked && clock.ElapsedMilliseconds >= ForegroundLimitMs)
                ReleaseForeground(foreground);
            Thread.Sleep(25);
        }
        throw TargetLost();
    }

    private TimeoutException UnconfirmedClose() => new(CloseRequests == 0
        ? AppLocalization.Format("未能确认合成窗口和渲染线程已就绪，未发送关闭请求。进程 {0}，窗口 {1}，名称 {2}。", ProcessId, Handle, Name)
        : AppLocalization.Format("已发送一次关闭请求，合成窗口仍未退出。进程 {0}，窗口 {1}，名称 {2}。", ProcessId, Handle, Name));

    private static InvalidOperationException TargetLost() =>
        new(AppLocalization.Get("合成窗口失去隔离、尺寸改变或 Wallpaper Engine 已退出。"));
}
