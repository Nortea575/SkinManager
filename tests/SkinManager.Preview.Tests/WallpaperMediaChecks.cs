using System.IO;
using System.Text.Json.Nodes;
using SkinManager.Core;
using SkinManager.Desktop;
using SkiaSharp;

internal static class WallpaperMediaChecks
{
    internal static async Task RunAsync(string testRoot)
    {
        var projectDirectory = Directory.CreateDirectory(Path.Combine(testRoot, "WE1 media & 视频")).FullName;
        var manifest = Path.Combine(projectDirectory, "project.json");
        var input = Path.Combine(projectDirectory, "source video.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4"), input);
        File.WriteAllText(manifest, """
            {"type":"video","file":"source video.mp4","title":"Clip","general":{"properties":{"schemecolor":{"value":"0.2 0.4 0.6"}}}}
            """);
        var project = WallpaperScanner.LoadProject(manifest);
        var asset = WallpaperConverter.Inspect(project).Single();
        var bytes = File.ReadAllBytes(input);
        var direct = await WallpaperMediaService.ConvertAsync(project, asset, null, null, null, default);
        var package = direct.Draft.BuildPackage();
        if (package.Appearance != SkinAppearance.Dark || package.Colors["color.accent"] != "#336699" ||
            !bytes.AsSpan().SequenceEqual(package.ImageBytes) || direct.Source.ConversionMode != "direct")
            throw new InvalidOperationException("WE1 direct media or palette mismatch.");
        CheckColors(package);
        using var swatch = new SKBitmap(100, 100);
        string? oldText = null;
        SkinPackage? still = null;
        foreach (var hue in new[] { SKColors.Crimson, SKColors.SteelBlue, SKColors.White, SKColors.Black })
        {
            swatch.Erase(hue);
            using var png = swatch.Encode(SKEncodedImageFormat.Png, 100);
            var picture = Path.Combine(projectDirectory, "swatch.png");
            File.WriteAllBytes(picture, png.ToArray());
            var tinted = await WallpaperMediaService.ConvertAsync(project, WallpaperConverter.SelectFile(project, picture),
                SkinAppearance.Light, null, null, default);
            still = tinted.Draft.BuildPackage();
            CheckColors(still);
            if (still.Files.Count != 2 || still.Colors["color.text.primary"] == oldText)
                throw new InvalidOperationException("The image did not supply the text color or was duplicated.");
            oldText = still.Colors["color.text.primary"];
        }

        if (!WallpaperMediaService.CanTranscode)
        {
            if (package.Files.Count != 2) throw new InvalidOperationException("Unexpected cover for an unprobed video.");
            Console.WriteLine("FFmpeg tools unavailable. Skipped media transcoding checks.");
            return;
        }
        var info = await WallpaperMediaService.ProbeAsync(input, default);
        if (info.Width != 160 || info.Height != 90 || Math.Abs(info.DurationSeconds - 1) > .1)
            throw new InvalidOperationException("WE1 input metadata mismatch.");

        var options = new WallpaperVideoOptions(.2, .5, 128, 72, 24);
        var result = await WallpaperMediaService.ConvertAsync(project, asset, SkinAppearance.Light, options, null, default);
        var converted = result.Draft.BuildPackage();
        var output = Path.Combine(projectDirectory, "result.mp4");
        File.WriteAllBytes(output, converted.ImageBytes!);
        var clip = await WallpaperMediaService.ProbeAsync(output, default);
        if (clip.HasAudio || !info.HasAudio) throw new InvalidOperationException("Unexpected audio track handling.");
        await WallpaperAudioChecks.RunAsync(testRoot, project, asset, output);
        if (result.Source.VideoOptions != options || clip.Width != 128 || clip.Height != 72 || Math.Abs(clip.DurationSeconds - .5) > .06 ||
            converted.Appearance != SkinAppearance.Light || result.Source.ConversionMode != "transcode" ||
            !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(input)))
            throw new InvalidOperationException("WE1 transcode timing, resolution or original content mismatch.");
        CheckColors(converted);
        var library = new SkinStore(Path.Combine(testRoot, "Cover library"));
        library.Initialize();
        library.Save(package, false);
        var entry = library.GetCatalog().Single();
        var cover = library.ReadCatalogImage(entry with { BackgroundImagePath = entry.BackgroundImagePath + SkinDraft.VideoCoverSuffix });
        using var thumbnail = SKBitmap.Decode(cover!);
        if (thumbnail is not { Width: 160, Height: 90 })
            throw new InvalidOperationException("Missing catalog video cover.");
        var edit = SkinDraft.FromPackage(library.LoadSkin(package.Id));
        var priorManifest = (JsonObject)edit.Manifest.DeepClone();
        WallpaperConverter.ReplaceBackground(edit, converted);
        library.Save(edit.BuildPackage(), true);
        var archive = Path.Combine(testRoot, "with-cover.zip");
        library.ExportZip(package.Id, archive);
        var replaced = SkinPackageReader.ReadZipFile(archive);
        using var updated = SKBitmap.Decode(replaced.Files[replaced.ImagePath + SkinDraft.VideoCoverSuffix]);
        if (replaced.Files.Count != 3 || updated is not { Width: 128, Height: 72 } ||
            replaced.Files.ContainsKey(package.ImagePath + SkinDraft.VideoCoverSuffix))
            throw new InvalidOperationException("Reconversion did not replace and export the video cover.");
        WallpaperConverter.ReplaceBackground(edit, still!);
        if (edit.BuildPackage().Files.Count != 2)
            throw new InvalidOperationException("Video cover retained after switching to an image.");
        edit.RestoreManifest(priorManifest);
        if (!edit.BuildPackage().Files[package.ImagePath + SkinDraft.VideoCoverSuffix].AsSpan().SequenceEqual(cover))
            throw new InvalidOperationException("Undo did not restore the video cover.");

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            await WallpaperMediaService.ConvertAsync(project, asset, null, options, null, cancel.Token);
            throw new InvalidOperationException("Canceled WE1 transcode was accepted.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Console.WriteLine("WE1 direct bytes, dual colors, contrast, covers, probe, trim, resize, transcode and cancellation passed.");
    }

    private static void CheckColors(SkinPackage package)
    {
        static double Luminance(string hex)
        {
            var rgb = Convert.FromHexString(hex.AsSpan(1)).Select(c => c / 255d)
                .Select(c => c > .04045 ? Math.Pow((c + .055) / 1.055, 2.4) : c / 12.92).ToArray();
            return .2126 * rgb[0] + .7152 * rgb[1] + .0722 * rgb[2];
        }
        if (!package.IsDualAppearance) throw new InvalidOperationException("Expected two appearances.");
        foreach (var appearance in new[] { SkinAppearance.Light, SkinAppearance.Dark })
        {
            var skin = SkinResolver.Resolve(package, appearance, SkinScene.Conversation);
            if (skin.Background!.ImagePath != package.ImagePath || skin.Colors.Count != 15)
                throw new InvalidOperationException("Incomplete wallpaper palette or a changed background.");
            var accent = Luminance(skin.Colors["color.accent"]) + .05;
            var window = Luminance(skin.Colors["color.surface.window"]) + .05;
            if (Math.Max(accent / window, window / accent) < 2)
                throw new InvalidOperationException("The wallpaper accent disappears into the window.");
            foreach (var (key, hex) in skin.Colors.Where(p => p.Key.StartsWith("color.text.")))
            foreach (var (_, surface) in skin.Colors.Where(p => p.Key.StartsWith("color.surface.")))
            {
                var a = Luminance(surface);
                var b = Luminance(hex);
                var ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                if (ratio < (key == "color.text.disabled" ? 3 : 4.5) || (appearance == SkinAppearance.Light) != (a > b))
                    throw new InvalidOperationException($"{key} on {surface} has insufficient contrast for {appearance}.");
            }
        }
    }
}
