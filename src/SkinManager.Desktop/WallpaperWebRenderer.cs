using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SkinManager.Desktop;

internal static class WallpaperWebRenderer
{
    internal const string Version = "WebWallGL 3.2.0";
    private static readonly string Runtime = Path.Combine(AppContext.BaseDirectory, "WebWallGL");
    private static readonly string? Node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Prepend(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
        .Where(p => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\", StringComparison.Ordinal))
        .Select(p => Path.Combine(p, "node.exe"))
        .FirstOrDefault(p => File.Exists(p) && FileVersionInfo.GetVersionInfo(p).FileMajorPart >= 26);
    private static readonly string? Chrome = new[] { Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
        .Select(folder => Path.Combine(Environment.GetFolderPath(folder), @"Google\Chrome\Application\chrome.exe"))
        .FirstOrDefault(File.Exists);

    internal static string? UnavailableReason =>
        Node is null ? AppLocalization.Get("WebWallGL 需要 Node.js 26 或更高版本，请安装后重启 SkinManager。") :
        Chrome is null ? AppLocalization.Get("WebWallGL 需要本机已安装的 Google Chrome。") :
        !File.Exists(Path.Combine(Runtime, "render.mjs")) || !File.Exists(Path.Combine(Runtime, @"node_modules\webwallgl\webwallgl.mjs"))
            ? AppLocalization.Get("缺少 WebWallGL 运行文件，请重新安装 SkinManager。") : null;
    internal static bool IsAvailable => UnavailableReason is null;

    internal static async Task<string> RenderAsync(string projectJson, int width, int height, int warmupMs,
        double startSeconds, double durationSeconds, int fps,
        Func<double, ReadOnlyMemory<byte>, CancellationToken, Task> onFrame, CancellationToken token,
        Action<string>? diagnostic = null)
    {
        token.ThrowIfCancellationRequested();
        if (UnavailableReason is { } reason) throw new InvalidOperationException(reason);
        var file = new FileInfo(projectJson);
        if (!file.Name.Equals("project.json", StringComparison.OrdinalIgnoreCase) ||
            file.FullName.StartsWith(@"\\", StringComparison.Ordinal) || !file.Exists)
            throw new InvalidDataException(AppLocalization.Get("WebWallGL 仅接受本地项目副本的 project.json。"));
        var input = file.Directory!;
        for (var dir = input; dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException(AppLocalization.Get("WebWallGL 不支持链接目录。"));

        var temp = Directory.CreateTempSubdirectory("SkinManager.WebWallGL-");
        try
        {
            var start = new ProcessStartInfo(Node!)
            {
                WorkingDirectory = Runtime, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true,
                RedirectStandardOutput = true, StandardErrorEncoding = Encoding.UTF8
            };
            start.Environment.Clear();
            foreach (var key in new[] { "SystemRoot", "USERPROFILE", "ProgramFiles", "LOCALAPPDATA", "APPDATA", "PATH" })
                start.Environment[key] = Environment.GetEnvironmentVariable(key);
            start.Environment["TEMP"] = start.Environment["TMP"] = temp.FullName;
            foreach (var arg in new[] { "--permission", "--allow-child-process", $"--allow-fs-read={Runtime}",
                $"--allow-fs-read={input.FullName}", $"--allow-fs-read={Chrome}", $"--allow-fs-read={temp.FullName}",
                $"--allow-fs-write={temp.FullName}", Path.Combine(Runtime, "render.mjs"), input.FullName, Chrome!,
                JsonSerializer.Serialize(new { width, height, warmupMs, startSeconds, durationSeconds, fps }) })
                start.ArgumentList.Add(arg);

            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                var output = process.StandardOutput.BaseStream;
                var header = new byte[sizeof(double)];
                var pixels = new byte[checked(width * height * 4)];
                var last = -1d;
                var timeout = TimeSpan.FromSeconds(90 + warmupMs / 1000d + startSeconds);
                while (true)
                {
                    var read = await output.ReadAsync(header, token).AsTask().WaitAsync(timeout, token).ConfigureAwait(false);
                    if (read == 0) break;
                    timeout = TimeSpan.FromSeconds(30);
                    await output.ReadExactlyAsync(header.AsMemory(read), token).AsTask().WaitAsync(timeout, token).ConfigureAwait(false);
                    var time = BinaryPrimitives.ReadDoubleLittleEndian(header);
                    if (!double.IsFinite(time) || (last < 0 ? time != 0 : time <= last || time >= durationSeconds))
                        throw new InvalidDataException(AppLocalization.Get("WebWallGL 未返回有效的画面或时间戳。"));
                    await output.ReadExactlyAsync(pixels, token).AsTask().WaitAsync(timeout, token).ConfigureAwait(false);
                    await onFrame(time, pixels, token).ConfigureAwait(false);
                    last = time;
                }
                await process.WaitForExitAsync(token).WaitAsync(timeout, token).ConfigureAwait(false);
                var lines = (await errors.ConfigureAwait(false)).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (process.ExitCode != 0)
                {
                    if (lines.Any(l => l.Contains("WebWallGL input exceeds 512 MiB", StringComparison.Ordinal)))
                        throw new InvalidDataException(AppLocalization.Get("独立合成项目超过 512 MiB 内存快照限制。"));
                    var detail = string.Join(" ", lines.Where(l => !l.StartsWith('(')).Take(4));
                    throw new InvalidDataException(AppLocalization.Format("WebWallGL 合成失败。{0}", detail[..Math.Min(detail.Length, 600)]));
                }
                if (last < 0) throw new InvalidDataException(AppLocalization.Get("WebWallGL 未返回有效的画面或时间戳。"));
                if (diagnostic != null) Report(lines.Single(l => l.StartsWith("SM-WEB ", StringComparison.Ordinal))[7..], diagnostic);
                return Version;
            }
            finally
            {
                if (!process.HasExited)
                {
                    // Let Playwright close the browser and release profile locks before removing the job directory.
                    process.StandardInput.Close();
                    using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (grace.IsCancellationRequested)
                    {
                        if (!process.HasExited) process.Kill(entireProcessTree: true);
                    }
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
            }
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(AppLocalization.Get("WebWallGL 渲染超时。"), ex);
        }
        finally
        {
            for (var attempt = 0; ; attempt++)
            {
                try { temp.Delete(recursive: true); break; }
                catch (IOException) when (attempt < 6) { await Task.Delay(100).ConfigureAwait(false); }
            }
        }
    }

    private static void Report(string json, Action<string> diagnostic)
    {
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement;
        var messages = new List<string>();
        var scripts = data.GetProperty("scripts").GetInt32();
        var skipped = data.GetProperty("skipped").GetInt32();
        if (scripts + skipped > 0) messages.Add(AppLocalization.Format("脚本异常 {0} 项，跳过 {1} 项。", scripts, skipped));
        var blocked = data.GetProperty("blocked").GetInt32();
        if (blocked > 0) messages.Add(AppLocalization.Format("已阻止 {0} 个项目外请求。", blocked));
        foreach (var (key, text) in new[]
        {
            ("effects", AppLocalization.Get("效果链缺失（图层序号从 0 开始） {0}")),
            ("missing", AppLocalization.Get("网页缺少资源 {0}")),
            ("errors", AppLocalization.Get("网页运行错误 {0}")),
            ("warnings", AppLocalization.Get("WebWallGL 提示 {0}"))
        })
            if (data.TryGetProperty(key, out var details) && details.GetArrayLength() > 0)
            {
                var description = string.Join(" · ", details.EnumerateArray().Select(d => d.GetString())).ReplaceLineEndings(" ");
                messages.Add(string.Format(text, description.Length > 220 ? description[..220] + "…" : description));
            }
        if (messages.Count > 0) diagnostic(string.Join(Environment.NewLine, messages));
    }
}
