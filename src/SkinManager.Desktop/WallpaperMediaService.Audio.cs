using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkinManager.Desktop;

internal static partial class WallpaperMediaService
{
    private const string AudioFormats = Formats + ",mp3,wav,aac,flac";
    private const int AudioBitRate = 128_000;

    private static async Task<double?> AudioDurationAsync(string file, CancellationToken token)
    {
        var json = await RunAsync("ffprobe.exe", [
            "-v", "error", "-protocol_whitelist", "file", "-format_whitelist", AudioFormats,
            "-select_streams", "a:0", "-show_entries", "stream=duration:format=duration", "-of", "json", "-i", file
        ], null, token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var streams = doc.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() == 0) return null;
        if ((streams[0].TryGetProperty("duration", out var length) ||
             doc.RootElement.GetProperty("format").TryGetProperty("duration", out length)) &&
            double.TryParse(length.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
            double.IsFinite(seconds) && seconds > 0) return seconds;
        throw new InvalidDataException(AppLocalization.Get("无法读取音频时长，请选择其他本地配乐。"));
    }

    private static async Task<(string Path, double Length)> WebSoundtrackAsync(string manifest, CancellationToken token)
    {
        var web = WallpaperScanner.LoadProject(manifest);
        var html = WallpaperScanner.GetSafeAssetPath(web, web.EntryFile)!;
        var content = await File.ReadAllTextAsync(html, token).ConfigureAwait(false);
        var root = Path.GetDirectoryName(manifest)!;
        var matches = Regex.Matches(content, """<(?:audio|video|source)\b[^>]*?\s+src\s*=\s*(?:"([^"]+)"|'([^']+)'|([^\s"'>]+))""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in matches)
        {
            var reference = Uri.UnescapeDataString(match.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value.Split('?', '#')[0]);
            if (reference.Contains(':') || reference.StartsWith("//", StringComparison.Ordinal) || reference.Contains('\\'))
                continue;
            var path = Path.GetFullPath(reference.TrimStart('/'), reference.StartsWith('/') ? root : Path.GetDirectoryName(html)!);
            if (WallpaperScanner.GetSafeAssetPath(web, Path.GetRelativePath(root, path)) is { } local) files.Add(local);
        }
        // A script may set src at runtime. Never guess between multiple tracks.
        IEnumerable<string> candidates = matches.Count > 0 ? files :
            Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories);
        (string, double)? selected = null;
        foreach (var file in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (!WallpaperConverter.IsVideo(file) && Path.GetExtension(file).ToLowerInvariant() is not
                (".wav" or ".mp3" or ".aac" or ".m4a" or ".flac" or ".ogg" or ".opus")) continue;
            if (await AudioDurationAsync(file, token).ConfigureAwait(false) is not { } length) continue;
            if (selected != null)
                throw new InvalidDataException(AppLocalization.Get("网页项目中包含多条音轨，请手动选择配乐。"));
            selected = (file, length);
        }
        return selected ?? throw new InvalidDataException(AppLocalization.Get("网页项目没有本地音轨，请选择配乐或关闭声音。"));
    }

    // The first input is always the video. Extra inputs are local media files only.
    private static async Task<string[]> AudioArgumentsAsync(WallpaperVideoOptions clip, string input, CancellationToken token,
        int? warmupMs = null, PreparedWallpaperScene? scene = null)
    {
        if (!clip.IncludeAudio) return ["-map", "0:v:0", "-an"];
        var args = new List<string>();
        var tracks = new List<(string Path, double Level, double? Length)>();
        var offset = clip.StartSeconds + warmupMs.GetValueOrDefault() / 1000d;
        if (clip.AudioPath is { } music)
        {
            if (!clip.IsSoundtrackAvailable())
                throw new InvalidDataException(AppLocalization.Get("所选配乐不可用，请重新选择本地文件。"));
            tracks.Add((Path.GetFullPath(music), 1, null));
            offset = 0;
        }
        else if (warmupMs == null)
        {
            // Transcoding an existing file already seeks both streams through its input -ss.
            if (await AudioDurationAsync(input, token).ConfigureAwait(false) is null)
                throw new InvalidDataException(AppLocalization.Get("原视频没有音轨，请选择配乐或关闭声音。"));
        }
        else if (scene == null)
        {
            var track = await WebSoundtrackAsync(input, token).ConfigureAwait(false);
            tracks.Add((track.Path, 1, track.Length));
        }
        else
        {
            if (scene.Soundtrack.Count == 0)
                throw new InvalidDataException(AppLocalization.Get("场景没有启用的循环音轨，请选择配乐或关闭声音。"));
            if (scene.Soundtrack.Count > 16 || scene.Soundtrack.Sum(s => s.Size) > 512L * 1024 * 1024)
                throw new InvalidDataException(AppLocalization.Get("场景音频超出 16 条或 512 MiB 的混音上限，请手动选择配乐。"));
            var (_, package) = WallpaperSceneEntry.GetEntryNames(WallpaperScanner.LoadProject(input));
            var dir = Path.GetDirectoryName(input)!;
            using var file = File.OpenRead(Path.Combine(dir, package));
            var buffer = new byte[65536];
            foreach (var track in scene.Soundtrack)
            {
                // Never turn an entry name from an archive into an output path.
                var path = Path.Combine(Directory.GetParent(dir)!.FullName, $"audio-{tracks.Count}.bin");
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                file.Position = track.Offset;
                var remaining = track.Size;
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(remaining, buffer.Length);
                    file.ReadExactly(buffer, 0, count);
                    output.Write(buffer, 0, count);
                    remaining -= count;
                }
                tracks.Add((path, track.Volume, null));
            }
        }
        var filters = new List<string>();
        for (var i = 0; i < tracks.Count; i++)
        {
            var (path, volume, probed) = tracks[i];
            var length = probed ?? await AudioDurationAsync(path, token).ConfigureAwait(false)
                ?? throw new InvalidDataException(AppLocalization.Get("所选文件没有音轨，请更换配乐。"));
            args.AddRange(["-protocol_whitelist", "file", "-format_whitelist", AudioFormats, "-vn",
                "-stream_loop", "-1", "-ss", (offset % length).ToString("0.######", CultureInfo.InvariantCulture), "-i", path]);
            // Reset discontinuous demuxer timestamps when a seeked soundtrack wraps.
            filters.Add(FormattableString.Invariant($"[{i + 1}:a:0]asetpts=N/SR/TB,volume={volume:0.########}[a{i}]"));
        }
        args.AddRange(["-map", "0:v:0"]);
        if (tracks.Count == 0) args.AddRange(["-map", "0:a:0"]);
        else
        {
            if (tracks.Count > 1)
            {
                var labels = string.Concat(Enumerable.Range(0, tracks.Count).Select(i => $"[a{i}]"));
                filters.Add($"{labels}amix=inputs={tracks.Count}:normalize=0,alimiter=level=0:latency=1[mix]");
            }
            args.AddRange(["-filter_complex", string.Join(';', filters), "-map", tracks.Count == 1 ? "[a0]" : "[mix]"]);
        }
        args.AddRange(["-c:a", "aac", "-ac", "2", "-ar", "48000", "-b:a", AudioBitRate.ToString(CultureInfo.InvariantCulture),
            "-map_metadata:s:a", "-1"]);
        return args.ToArray();
    }
}
