using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace SkinManager.Desktop;

internal static class WallpaperNativeRenderer
{
    private static readonly string Component = Path.Combine(AppContext.BaseDirectory, "SkinManager.Capture.exe");

    private static bool HasCapture => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
        Environment.Is64BitOperatingSystem && File.Exists(Component);

    internal static bool IsAvailable => HasCapture && WallpaperNativeSession.HasEngine;

    // projectJson belongs to the caller's authorized, prepared project copy.
    internal static async Task<string> RenderAsync(string projectJson, int width, int height, int warmupMs,
        double startSeconds, double durationSeconds, int fps,
        Func<double, ReadOnlyMemory<byte>, CancellationToken, Task> onFrame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!HasCapture) throw new InvalidOperationException(AppLocalization.Get("原生合成需要 Windows 10 2004 或更高版本及 SkinManager.Capture.exe。"));
        if (durationSeconds == 0) fps = 1;
        if (width is < 2 or > 16000 || height is < 2 or > 16000 || (long)width * height > 50_000_000 ||
            warmupMs < 0 || !double.IsFinite(startSeconds) || startSeconds is < 0 or > 86400 ||
            !double.IsFinite(durationSeconds) || durationSeconds is < 0 or > 86400 || fps is < 1 or > 120)
            throw new InvalidDataException(AppLocalization.Get("请检查原生合成的尺寸、时间范围和帧率。"));

        await using var session = await WallpaperNativeSession.OpenAsync(projectJson, width, height, token).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(warmupMs) + TimeSpan.FromSeconds(startSeconds), session.Token).ConfigureAwait(false);
        session.Check();

        var duration = TimeSpan.FromSeconds(durationSeconds);
        var start = new ProcessStartInfo(Component)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new object[] { session.Handle, session.ProcessId, session.Name, session.RendererClass,
                     width, height, duration.Ticks, fps })
            start.ArgumentList.Add(Convert.ToString(argument, CultureInfo.InvariantCulture)!);

        using var capture = Process.Start(start)!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        limit.CancelAfter(duration + TimeSpan.FromSeconds(12));
        try
        {
            using var stop = limit.Token.Register(() =>
            {
                // Only the private pixel producer is interruptible. WE follows the session's shutdown gate.
                if (!capture.HasExited) capture.Kill();
            });
            var detail = capture.StandardError.ReadToEndAsync();
            var count = await ReadFramesAsync(capture.StandardOutput.BaseStream, width, height,
                duration.Ticks, onFrame, limit.Token).ConfigureAwait(false);
            await capture.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            var reason = (await detail.ConfigureAwait(false)).Trim();
            limit.Token.ThrowIfCancellationRequested();
            if (capture.ExitCode != 0 || count == 0)
                throw new InvalidDataException(capture.ExitCode switch
                {
                    3 => AppLocalization.Get("原生合成窗口、渲染子窗口或画面尺寸已改变。"),
                    4 => AppLocalization.Get("系统不支持不含鼠标的独立窗口采集。"),
                    5 => AppLocalization.Get("等待 Wallpaper Engine 首帧超时。"),
                    _ => AppLocalization.Format("原生采集失败。退出码 {0}。{1}", capture.ExitCode, reason)
                });
            session.Check();
            return session.Version;
        }
        catch (Exception error) when (limit.IsCancellationRequested && error is IOException or OperationCanceledException)
        {
            session.Check();
            throw new TimeoutException(AppLocalization.Get("原生采集超时，已停止本次输出。"), error);
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException(AppLocalization.Get("原生采集返回的画面数据不完整。"), error);
        }
        finally
        {
            if (!capture.HasExited) capture.Kill();
            await capture.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    // One bounded buffer. The callback must finish reading it before returning.
    internal static async Task<int> ReadFramesAsync(Stream pipe, int width, int height, long durationTicks,
        Func<double, ReadOnlyMemory<byte>, CancellationToken, Task> onFrame, CancellationToken token)
    {
        var time = new byte[sizeof(long)];
        var pixels = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
        var count = 0;
        long previous = -1;
        while (true)
        {
            var read = await pipe.ReadAsync(time, token).ConfigureAwait(false);
            if (read == 0) return count;
            await pipe.ReadExactlyAsync(time.AsMemory(read), token).ConfigureAwait(false);
            var ticks = BinaryPrimitives.ReadInt64LittleEndian(time);
            if (count == 0 ? ticks != 0 : ticks <= previous || ticks >= durationTicks)
                throw new InvalidDataException(AppLocalization.Get("原生采集返回了无效的帧时间戳。"));
            await pipe.ReadExactlyAsync(pixels, token).ConfigureAwait(false);
            await onFrame(ticks / (double)TimeSpan.TicksPerSecond, pixels, token).WaitAsync(token).ConfigureAwait(false);
            previous = ticks;
            ++count;
        }
    }
}
