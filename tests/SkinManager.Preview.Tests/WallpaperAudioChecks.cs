using System.IO;
using System.Text;
using SkinManager.Core;
using SkinManager.Desktop;

internal static class WallpaperAudioChecks
{
    internal static async Task RunAsync(string root, WallpaperProject project, WallpaperAsset asset, string silentFile)
    {
        var options = new WallpaperVideoOptions(.1, .4, 3840, 2160, 120, IncludeAudio: true);
        var copy = Path.Combine(root, "local music 测试.mp4");
        File.Copy(asset.FilePath, copy);
        var sources = new SkinSourceStore(root);
        foreach (var path in new[] { null, copy })
        {
            var request = options with { AudioPath = path };
            var (draft, source) = await WallpaperMediaService.ConvertAsync(project, asset, null, request, null, default);
            var package = draft.BuildPackage();
            var output = Path.Combine(root, $"{source.SkinId}.mp4");
            await File.WriteAllBytesAsync(output, package.ImageBytes!);
            sources.Set(source);
            var track = await WallpaperMediaService.ProbeAsync(output, default);
            if (!track.HasAudio || Math.Abs(track.DurationSeconds - options.DurationSeconds) > .01 ||
                new SkinSourceStore(root).Find(source.SkinId)?.VideoOptions != request ||
                Encoding.UTF8.GetString(package.Files["skin.json"]).Contains("local music"))
                throw new InvalidOperationException("Audio timing, stored settings or local metadata mismatch.");
        }

        foreach (var missing in new[] { Path.Combine(root, "missing.mp3"), silentFile })
        {
            try
            {
                await WallpaperMediaService.ConvertAsync(project, asset, null, options with { AudioPath = missing },
                    null, default);
                throw new InvalidOperationException("A missing or silent media file was accepted as a soundtrack.");
            }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("WE1 120 fps transcode, original audio, soundtrack, source reload and missing tracks passed.");
    }
}
