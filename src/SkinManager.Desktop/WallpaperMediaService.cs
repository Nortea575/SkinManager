using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using SkiaSharp;

namespace SkinManager.Desktop;

internal sealed record WallpaperVideoInfo(double DurationSeconds, int Width, int Height, bool HasAudio = false);

internal static partial class WallpaperMediaService
{
    private static readonly string? ToolsDirectory = LocateTools();
    private const string Formats = "mov,matroska,webm,mpeg,mpegvideo,mpegts,avi,asf,ogg";

    internal static bool CanTranscode => ToolsDirectory is not null;

    private static string? LocateTools()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Prepend(AppContext.BaseDirectory);
        return dirs.FirstOrDefault(dir => Path.IsPathFullyQualified(dir) && !dir.StartsWith(@"\\", StringComparison.Ordinal) &&
            File.Exists(Path.Combine(dir, "ffmpeg.exe")) && File.Exists(Path.Combine(dir, "ffprobe.exe")));
    }

    internal static async Task<WallpaperVideoInfo> ProbeAsync(string filePath, CancellationToken token)
    {
        var json = await RunAsync("ffprobe.exe", [
            "-v", "error", "-protocol_whitelist", "file", "-format_whitelist", Formats,
            "-show_entries", "stream=codec_type,width,height,duration:format=duration", "-of", "json", "-i", filePath
        ], null, token).ConfigureAwait(false);
        using var result = JsonDocument.Parse(json);
        var tracks = result.RootElement.GetProperty("streams");
        var track = tracks.EnumerateArray().FirstOrDefault(t => t.GetProperty("codec_type").ValueEquals("video"));
        if (track.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException(AppLocalization.Get("没有找到视频轨道。"));
        if ((!track.TryGetProperty("duration", out var duration) &&
            !result.RootElement.GetProperty("format").TryGetProperty("duration", out duration)) ||
            !double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds <= 0 ||
            !track.TryGetProperty("width", out var width) || !track.TryGetProperty("height", out var height))
            throw new InvalidDataException(AppLocalization.Get("无法获取视频时长或尺寸。"));
        return new WallpaperVideoInfo(seconds, width.GetInt32(), height.GetInt32(),
            tracks.EnumerateArray().Any(t => t.GetProperty("codec_type").ValueEquals("audio")));
    }

    private static async Task<string> RunAsync(string tool, string[] args, IProgress<double>? seconds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ToolsDirectory is null)
            throw new InvalidDataException(AppLocalization.Get("需要 FFmpeg 和 FFprobe。请将它们放在程序目录或加入 PATH 后重启。"));
        var start = new ProcessStartInfo(Path.Combine(ToolsDirectory, tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            throw new IOException(AppLocalization.Format("无法启动 {0}。", tool), error);
        }
        var errors = process.StandardError.ReadToEndAsync();
        string output = "";
        try
        {
            if (seconds is null)
            {
                output = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
            }
            else
            {
                while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                {
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), out var us))
                        seconds.Report(us / 1_000_000d);
                }
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        var detail = (await errors.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
            throw new InvalidDataException(AppLocalization.Format("视频处理失败。{0}", detail[..Math.Min(detail.Length, 450)]));
        return output;
    }

    // Reserve room for the encoder's VBV buffer and the MP4 container.
    internal static int MaxBitRate(double durationSeconds) =>
        (int)Math.Min(16_000_000, 28d * 1024 * 1024 * 8 / (durationSeconds + 1.5));

    private static int VideoBitRate(WallpaperVideoOptions options)
    {
        var rate = MaxBitRate(options.DurationSeconds) - (options.EmbedAudio ? AudioBitRate : 0);
        if (rate <= 0)
            throw new InvalidDataException(AppLocalization.Get("音频已超过视频体积预算，请缩短视频或关闭声音。"));
        return rate;
    }

    private static async Task<(byte[] Video, byte[]? Soundtrack)> TranscodeAsync(string input, WallpaperVideoOptions options,
        IProgress<double>? progress, CancellationToken token)
    {
        if (!double.IsFinite(options.StartSeconds) || options.StartSeconds < 0 ||
            !double.IsFinite(options.DurationSeconds) || options.DurationSeconds <= 0 ||
            options.MaxWidth is < 2 or > 3840 || options.MaxHeight is < 2 or > 2160 || options.FrameRate is < 1 or > 120 ||
            (!options.IncludeAudio && (options.AudioPath != null || options.SeparateAudio)))
            throw new InvalidDataException(AppLocalization.Get("请检查截取区间、分辨率和帧率。"));

        var output = Path.Combine(Path.GetTempPath(), $"SkinManager-{Guid.NewGuid():N}.mp4");
        var rate = VideoBitRate(options);
        var filter = $"fps=fps={options.FrameRate}:start_time=0,scale='min(iw,{options.MaxWidth})':'min(ih,{options.MaxHeight})'" +
            ":force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1";
        try
        {
            var audio = await PrepareAudioAsync(options, input, output, token).ConfigureAwait(false);
            await RunAsync("ffmpeg.exe", [
                "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-nostats", "-progress", "pipe:1",
                "-filter_threads", "2",
                "-protocol_whitelist", "file", "-format_whitelist", Formats,
                "-ss", options.StartSeconds.ToString("0.######", CultureInfo.InvariantCulture), "-i", input,
                .. audio,
                "-t", options.DurationSeconds.ToString("0.######", CultureInfo.InvariantCulture),
                "-sn", "-dn", "-map_metadata", "-1", "-map_chapters", "-1",
                "-vf", filter, "-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-threads:v", "4",
                "-crf", "21", "-maxrate", rate.ToString(CultureInfo.InvariantCulture),
                "-bufsize", rate.ToString(CultureInfo.InvariantCulture), "-movflags", "+faststart", "-n", output
            ], new Progress<double>(s => progress?.Report(Math.Clamp(s / options.DurationSeconds, 0, 0.99))), token)
                .ConfigureAwait(false);
            if (new FileInfo(output).Length > SkinPackageReader.MaxSingleFileBytes)
                throw new InvalidDataException(AppLocalization.Get("转码结果超过 32 MiB，请缩短视频或降低分辨率。"));
            if (options.IncludeAudio && (await ProbeAsync(output, token).ConfigureAwait(false)).HasAudio != options.EmbedAudio)
                throw new InvalidDataException(AppLocalization.Get("合成视频的音轨与所选声音设置不符。"));
            var song = options.SeparateAudio
                ? await File.ReadAllBytesAsync(output + SkinDraft.VideoAudioSuffix, token).ConfigureAwait(false) : null;
            return (await File.ReadAllBytesAsync(output, token).ConfigureAwait(false), song);
        }
        finally
        {
            File.Delete(output);
            if (options.SeparateAudio) File.Delete(output + SkinDraft.VideoAudioSuffix);
        }
    }

    internal static byte[] ReadImage(WallpaperAsset asset)
    {
        var data = WallpaperConverter.ReadBytes(asset);
        if (!Path.GetExtension(asset.Name).Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            SkinPackageReader.ValidateBackground(asset.Name, data, asset.Name);
            return data;
        }

        using var codec = SKCodec.Create(new MemoryStream(data, writable: false));
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Webp ||
            (long)codec.Info.Width * codec.Info.Height > 50_000_000 ||
            codec.Info.Width > 16_000 || codec.Info.Height > 16_000)
            throw new InvalidDataException(AppLocalization.Get("WebP 图片无效或尺寸过大。"));
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException(AppLocalization.Get("无法解码背景图片。"));
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static SkinAppearance Recommend(byte[]? image, string? scheme)
    {
        double light = 0.5;
        if (image is not null)
        {
            using var codec = SKCodec.Create(new MemoryStream(image, writable: false))
                ?? throw new InvalidDataException(AppLocalization.Get("无法解码背景图片。"));
            var size = codec.GetScaledDimensions(Math.Min(1f, 64f / Math.Max(codec.Info.Width, codec.Info.Height)));
            using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height))
                ?? throw new InvalidDataException(AppLocalization.Get("无法解码背景图片。"));
            double total = 0;
            var count = 0;
            for (var y = 0; y < size.Height; y += Math.Max(1, size.Height / 32))
            for (var x = 0; x < size.Width; x += Math.Max(1, size.Width / 32))
            {
                var pixel = bitmap.GetPixel(x, y);
                total += pixel.Red * 0.2126 + pixel.Green * 0.7152 + pixel.Blue * 0.0722;
                count++;
            }
            light = total / (255 * count);
        }
        else if (scheme is not null)
        {
            var rgb = Convert.FromHexString(scheme.AsSpan(1));
            light = (rgb[0] * 0.2126 + rgb[1] * 0.7152 + rgb[2] * 0.0722) / 255;
        }
        return light < 0.5 ? SkinAppearance.Dark : SkinAppearance.Light;
    }

    internal static Task<(SkinDraft Draft, SkinSource Source)> ConvertAsync(
        WallpaperProject project, WallpaperAsset asset, SkinAppearance? appearance, WallpaperVideoOptions? options,
        IProgress<double>? progress, CancellationToken token) => Task.Run(async () =>
    {
        var current = WallpaperScanner.LoadProject(project.ProjectPath);
        if (current.Type is not ("video" or "web" or "scene"))
            throw new InvalidDataException(AppLocalization.Get("该项目不支持转换。"));
        var path = WallpaperConverter.CheckedPath(current, asset.FilePath);
        var video = WallpaperConverter.IsVideo(asset.Name);
        byte[] bytes;
        byte[]? soundtrack = null;
        string name = asset.Name;
        if (options is not null)
        {
            (bytes, soundtrack) = await TranscodeAsync(path, options, progress, token).ConfigureAwait(false);
            name = "background.mp4";
        }
        else if (video)
        {
            bytes = WallpaperConverter.ReadBytes(asset);
        }
        else
        {
            bytes = ReadImage(asset);
            if (Path.GetExtension(name).Equals(".webp", StringComparison.OrdinalIgnoreCase)) name = "background.png";
        }
        token.ThrowIfCancellationRequested();
        var mode = appearance ?? Recommend(video ? null : bytes, current.SchemeColor);
        var result = WallpaperConverter.Create(current, asset, bytes, name, mode, options is not null, soundtrack);
        await DressWallpaperAsync(result.Draft, bytes, current.SchemeColor, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        progress?.Report(1);
        return (result.Draft, result.Source with { VideoOptions = options });
    }, token);
}
