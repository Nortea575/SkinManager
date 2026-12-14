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

            request = request with { SeparateAudio = true };
            var separate = await WallpaperMediaService.ConvertAsync(project, asset, null, request, null, default);
            var store = new SkinStore(Path.Combine(root, "music-library"));
            store.Initialize();
            var saved = separate.Draft.BuildPackage();
            store.Save(saved, replaceExisting: false);
            sources.Set(separate.Source);
            var archive = Path.Combine(root, saved.Id + ".zip");
            store.ExportZip(saved.Id, archive);
            var reopened = SkinPackageReader.ReadZipFile(archive);
            var songPath = reopened.ImagePath + SkinDraft.VideoAudioSuffix;
            var songFile = Path.Combine(root, saved.Id + ".m4a");
            await File.WriteAllBytesAsync(songFile, reopened.Files[songPath]);
            await File.WriteAllBytesAsync(output, reopened.ImageBytes!);
            var video = await WallpaperMediaService.ProbeAsync(output, default);
            var length = await WallpaperMediaService.AudioDurationAsync(songFile, default);
            var original = await WallpaperMediaService.AudioDurationAsync(copy, default);
            if (video.HasAudio || length is null || original is null || Math.Abs(length.Value - original.Value) > .03 ||
                length <= 2 * video.DurationSeconds || Math.Abs(video.DurationSeconds - .4) > .01 ||
                new SkinSourceStore(root).Find(saved.Id)?.VideoOptions != request)
                throw new InvalidOperationException("The skin did not retain its full-length independent soundtrack.");
            var edit = SkinDraft.FromPackage(reopened);
            var prior = edit.Manifest.DeepClone().AsObject();
            edit.SetBackgroundImage(reopened.ImageBytes!, "same.mp4");
            if (edit.BuildPackage().Files.ContainsKey(songPath))
                throw new InvalidOperationException("Replacing a video with identical bytes retained its old song.");
            edit.RestoreManifest(prior);
            if (!edit.BuildPackage().Files[songPath].SequenceEqual(reopened.Files[songPath]))
                throw new InvalidOperationException("Undo lost the original song.");
            WallpaperConverter.ReplaceBackground(edit, package);
            if (edit.BuildPackage().Files.Keys.Any(p => p.EndsWith(SkinDraft.VideoAudioSuffix)))
                throw new InvalidOperationException("Reconversion retained an obsolete soundtrack.");
            WallpaperConverter.ReplaceBackground(edit, reopened);
            if (!edit.BuildPackage().Files.Values.Any(bytes => bytes.SequenceEqual(reopened.Files[songPath])))
                throw new InvalidOperationException("Reconversion did not restore the full song.");
            var invalid = new Dictionary<string, byte[]>(reopened.Files);
            invalid[songPath] = reopened.ImageBytes!;
            try
            {
                SkinPackageReader.ReadFiles(invalid);
                throw new InvalidOperationException("Video disguised as a soundtrack was accepted.");
            }
            catch (InvalidDataException) { }
            invalid.Remove(songPath);
            invalid["absent.mp4" + SkinDraft.VideoAudioSuffix] = reopened.Files[songPath];
            try
            {
                SkinPackageReader.ReadFiles(invalid);
                throw new InvalidOperationException("A soundtrack without a matching video was accepted.");
            }
            catch (InvalidDataException) { }
            Console.WriteLine($"Separate audio ({(path is null ? "source" : "music")}): {length}s, video: {video.DurationSeconds}s.");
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
