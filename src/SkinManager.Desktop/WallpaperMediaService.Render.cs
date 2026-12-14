using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SkiaSharp;

namespace SkinManager.Desktop;

internal sealed record WallpaperRender(string Path, WallpaperComposition Settings, string MediaHash, int Samples,
    int OutputFrames, string? SoundtrackHash = null);

internal static partial class WallpaperMediaService
{
    internal static WallpaperRenderEngine ResolveEngine(WallpaperRenderEngine choice) =>
        choice == WallpaperRenderEngine.Auto
            ? WallpaperNativeRenderer.IsAvailable ? WallpaperRenderEngine.Native : WallpaperRenderEngine.WebWallGL
            : choice;

    internal static string EngineName(WallpaperRenderEngine engine) =>
        engine == WallpaperRenderEngine.Native ? "Wallpaper Engine" : "WebWallGL";

    internal static string EngineVersion(WallpaperComposition settings) =>
        settings.EngineVersion!.StartsWith(EngineName(settings.Engine), StringComparison.OrdinalIgnoreCase)
            ? settings.EngineVersion : $"{EngineName(settings.Engine)} {settings.EngineVersion}";

    internal static Task<WallpaperRender> RenderAsync(WallpaperProject project, WallpaperComposition request,
        string cache, IProgress<double>? progress, CancellationToken token) => Task.Run(async () =>
    {
        var clip = request.Clip;
        if (clip.MaxWidth is < 2 or > 3840 || clip.MaxHeight is < 2 or > 2160 ||
            (clip.MaxWidth | clip.MaxHeight) % 2 != 0 || clip.FrameRate is < 1 or > 120 ||
            (!request.Video && clip.IncludeAudio) || (!clip.IncludeAudio && (clip.AudioPath != null || clip.SeparateAudio)) ||
            !double.IsFinite(clip.StartSeconds) || clip.StartSeconds is < 0 or > 3600 ||
            !double.IsFinite(clip.DurationSeconds) || (request.Video ? clip.DurationSeconds is <= 0 or > 600 : clip.DurationSeconds != 0) ||
            request.WarmupMs is < 400 or > 30000)
            throw new InvalidDataException(AppLocalization.Get("请检查截取区间、分辨率和帧率。"));
        if (request.Video && !CanTranscode)
            throw new InvalidDataException(AppLocalization.Get("需要 FFmpeg 和 FFprobe。请将它们放在程序目录或加入 PATH 后重启。"));

        var current = WallpaperScanner.LoadProject(project.ProjectPath);
        var engine = ResolveEngine(request.Engine);
        if (engine == WallpaperRenderEngine.Native && !WallpaperNativeRenderer.IsAvailable)
            throw new InvalidOperationException(AppLocalization.Get("请启动 Wallpaper Engine 并确认已安装原生捕获组件。"));
        if (engine == WallpaperRenderEngine.WebWallGL && WallpaperWebRenderer.UnavailableReason is { } reason)
            throw new InvalidOperationException(reason);

        var hash = WallpaperConverter.CompositionHash(current, token);
        var scratch = Directory.CreateTempSubdirectory("SkinManager-");
        var dir = System.IO.Path.Combine(scratch.FullName, "project");
        var output = System.IO.Path.Combine(scratch.FullName, request.Video ? "preview.mp4" : "preview.png");
        var source = WallpaperSceneSource.Auto;
        string? warning = null;
        var width = clip.MaxWidth;
        var height = clip.MaxHeight;
        var total = request.Video ? Math.Max(1, (int)Math.Round(clip.DurationSeconds * clip.FrameRate)) : 1;
        var sent = 0;
        var samples = 0;
        var lastTime = -1d;
        var previous = new byte[width * height * 4];
        var hasImage = false;
        Process? encoder = null;
        Task<string>? errors = null;
        try
        {
            string manifest;
            PreparedWallpaperScene? scene = null;
            if (current.Type == "scene")
            {
                scene = WallpaperSceneEntry.Prepare(current, dir, token, request.SceneSource,
                    includeAudio: clip.IncludeAudio && clip.AudioPath is null, hiddenLayers: request.HiddenLayers);
                if (scene.ObjectCount == 0)
                    throw new InvalidDataException(AppLocalization.Get("此场景没有对象，无法生成有效背景。"));
                source = scene.Source;
                manifest = scene.ProjectPath;
            }
            else if (current.Type == "web")
                manifest = WallpaperConverter.PrepareWeb(current, dir, token);
            else
                throw new InvalidDataException(AppLocalization.Get("暂不支持转换这类壁纸。"));

            if (WallpaperConverter.CompositionHash(current, token) != hash)
                throw new InvalidDataException(AppLocalization.Get("项目在准备期间发生变化，请重新预览。"));
            if (request.Video)
            {
                var rate = VideoBitRate(clip).ToString(CultureInfo.InvariantCulture);
                var audio = await PrepareAudioAsync(clip, manifest, output, token, request.WarmupMs, scene);
                var info = new ProcessStartInfo(Path.Combine(ToolsDirectory!, "ffmpeg.exe"))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
                };
                string[] args = [
                    "-hide_banner", "-loglevel", "error", "-xerror", "-nostdin", "-filter_threads", "2",
                    "-threads:v", "1", "-f", "rawvideo", "-pixel_format", "bgra",
                    "-video_size", $"{width}x{height}", "-framerate", clip.FrameRate.ToString(CultureInfo.InvariantCulture),
                    "-i", "pipe:0", .. audio, "-t", ((double)total / clip.FrameRate).ToString("0.########", CultureInfo.InvariantCulture),
                    "-sn", "-dn", "-map_metadata", "-1", "-map_chapters", "-1",
                    "-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-threads:v", "4", "-crf", "21",
                    "-maxrate", rate, "-bufsize", rate, "-movflags", "+faststart", "-n", output
                ];
                foreach (var arg in args) info.ArgumentList.Add(arg);
                encoder = Process.Start(info)!;
                errors = encoder.StandardError.ReadToEndAsync();
            }

            // Backpressure limits buffering to the previous sample and the pipe.
            async Task FlushUntil(int limit, CancellationToken ct)
            {
                while (sent < limit)
                {
                    try
                    {
                        await encoder!.StandardInput.BaseStream.WriteAsync(previous.AsMemory(), ct).ConfigureAwait(false);
                    }
                    catch (IOException error) when (encoder!.HasExited)
                    {
                        var detail = (await errors!).Trim();
                        throw new InvalidDataException(AppLocalization.Format("视频处理失败。{0}",
                            detail[..Math.Min(detail.Length, 450)]), error);
                    }
                    sent++;
                    if (sent % 3 == 0) progress?.Report(.05 + .88 * sent / total);
                }
            }

            async Task Frame(double seconds, ReadOnlyMemory<byte> bgra, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (!double.IsFinite(seconds) || seconds < 0 || seconds <= lastTime || bgra.Length != previous.Length)
                    throw new InvalidDataException(AppLocalization.Get("合成帧尺寸或时间戳无效。"));
                if (samples != 0 && request.Video)
                    await FlushUntil((int)Math.Clamp(Math.Ceiling(seconds * clip.FrameRate), 0, total), ct);
                bgra.CopyTo(previous);
                if (!hasImage) hasImage = HasVisibleDetail(previous);
                lastTime = seconds;
                samples++;
            }

            progress?.Report(.04);
            var version = engine switch
            {
                WallpaperRenderEngine.Native => await WallpaperNativeRenderer.RenderAsync(manifest, width, height,
                    request.WarmupMs, clip.StartSeconds, clip.DurationSeconds, clip.FrameRate, Frame, token),
                WallpaperRenderEngine.WebWallGL => await WallpaperWebRenderer.RenderAsync(manifest, width, height,
                    request.WarmupMs, clip.StartSeconds, clip.DurationSeconds, clip.FrameRate, Frame, token,
                    message => warning = message),
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            };
            token.ThrowIfCancellationRequested();
            if (samples == 0 || !hasImage)
                throw new InvalidDataException(AppLocalization.Get("画面接近纯色。请检查场景入口、预热时间或更换引擎。"));
            if (encoder is not null)
            {
                await FlushUntil(total, token);
                encoder.StandardInput.Close();
                await encoder.WaitForExitAsync(token);
                var detail = (await errors!).Trim();
                if (encoder.ExitCode != 0)
                    throw new InvalidDataException(AppLocalization.Format("视频处理失败。{0}", detail[..Math.Min(detail.Length, 450)]));
                var video = await ProbeAsync(output, token);
                if (video.HasAudio != clip.EmbedAudio)
                    throw new InvalidDataException(AppLocalization.Get("合成视频的音轨与所选声音设置不符。"));
                if (video.Width != width || video.Height != height ||
                    Math.Abs(video.DurationSeconds - (double)total / clip.FrameRate) > .05)
                    throw new InvalidDataException(AppLocalization.Get("合成视频的尺寸或时长与设置不符。"));
            }
            else
            {
                using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                Marshal.Copy(previous, 0, bitmap.GetPixels(), previous.Length);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(output);
                png.SaveTo(file);
                sent = 1;
            }

            if (new FileInfo(output).Length > SkinPackageReader.MaxSingleFileBytes)
                throw new InvalidDataException(AppLocalization.Get("合成结果超过 32 MiB，请缩短片段、降低分辨率或改用静帧。"));
            var media = await File.ReadAllBytesAsync(output, token);
            SkinPackageReader.ValidateBackground(Path.GetFileName(output), media, output);
            if (scene is { SkippedSounds: > 0 })
            {
                var skipped = AppLocalization.Format("已合成循环音轨，未加入 {0} 个随机或触发式音效。", scene.SkippedSounds);
                warning = warning is null ? skipped : $"{warning}{Environment.NewLine}{skipped}";
            }
            var settings = request with { Engine = engine, EngineVersion = version, ContentHash = hash,
                Diagnostics = warning, SceneSource = source };
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(cache);
            var fileName = Path.Combine(cache, $"{Guid.NewGuid():N}{Path.GetExtension(output)}");
            string? soundtrackHash = null;
            if (clip.SeparateAudio)
            {
                var song = output + SkinDraft.VideoAudioSuffix;
                using (var stream = File.OpenRead(song))
                    soundtrackHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
                File.Move(song, fileName + SkinDraft.VideoAudioSuffix);
            }
            File.Move(output, fileName);
            progress?.Report(1);
            return new WallpaperRender(fileName, settings, Convert.ToHexString(SHA256.HashData(media)), samples, sent, soundtrackHash);
        }
        finally
        {
            if (encoder is not null)
            {
                if (!encoder.HasExited)
                {
                    encoder.Kill();
                    await encoder.WaitForExitAsync();
                }
                encoder.Dispose();
            }
            scratch.Delete(true);
        }
    }, token);

    private static bool HasVisibleDetail(byte[] pixels)
    {
        // Reject a few isolated bright pixels on a nearly solid unloaded scene.
        var changed = 0;
        var limit = Math.Max(2, pixels.Length / 4000);
        var anchor = pixels.Length / 8 * 4;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (Math.Abs(pixels[i] - pixels[anchor]) > 3 || Math.Abs(pixels[i+1] - pixels[anchor+1]) > 3 ||
                Math.Abs(pixels[i+2] - pixels[anchor+2]) > 3)
            {
                if (++changed >= limit) return true;
            }
        }
        return false;
    }

    internal static Task<(SkinDraft Draft, SkinSource Source)> UseRenderAsync(
        WallpaperProject project, WallpaperRender rendered, SkinAppearance? appearance, CancellationToken token)
        => Task.Run(async () =>
        {
            var data = await File.ReadAllBytesAsync(rendered.Path, token);
            if (Convert.ToHexString(SHA256.HashData(data)) != rendered.MediaHash)
                throw new InvalidDataException(AppLocalization.Get("预览文件已变化，请重新合成。"));
            var mode = appearance ?? Recommend(rendered.Settings.Video ? null : data, project.SchemeColor);
            byte[]? song = null;
            if (rendered.SoundtrackHash is not null)
            {
                song = await File.ReadAllBytesAsync(rendered.Path + SkinDraft.VideoAudioSuffix, token);
                if (Convert.ToHexString(SHA256.HashData(song)) != rendered.SoundtrackHash)
                    throw new InvalidDataException(AppLocalization.Get("预览文件已变化，请重新合成。"));
            }
            var result = WallpaperConverter.CreateComposition(project, rendered.Settings, data, mode, token, song);
            await DressWallpaperAsync(result.Draft, data, project.SchemeColor, token).ConfigureAwait(false);
            return result;
        }, token);
}
