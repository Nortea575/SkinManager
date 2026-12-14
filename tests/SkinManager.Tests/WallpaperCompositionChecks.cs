using System.Text;
using System.Text.Json.Nodes;
using SkinManager.Core;

internal static class WallpaperCompositionChecks
{
    public static int Run(string testRoot, byte[] png)
    {
        var checks = 0;
        void Check(bool test, string message)
        {
            if (!test) throw new InvalidOperationException("WE1 composition: " + message);
            checks++;
        }

        void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new InvalidOperationException($"WE1 composition: expected {typeof(T).Name}.");
        }

        var work = Directory.CreateDirectory(Path.Combine(testRoot, "Composition")).FullName;
        var root = Directory.CreateDirectory(Path.Combine(work, "Web")).FullName;
        var app = Directory.CreateDirectory(Path.Combine(root, "网页")).FullName;
        Directory.CreateDirectory(Path.Combine(app, "empty"));
        var manifest = Path.Combine(root, "project.json");
        var dependency = Path.Combine(app, "runtime.js");
        File.WriteAllText(manifest, """
            {"type":"web","file":"网页/home.html","title":"Clock","author":"A test artist",
             "general":{"properties":{"schemecolor":{"value":"0.2 0.4 1"}}}}
            """);
        File.WriteAllText(Path.Combine(app, "home.html"), """<script src="runtime.js"></script>""");
        File.WriteAllText(dependency, "throw 1;");
        var web = WallpaperScanner.LoadProject(manifest);
        var hash = WallpaperConverter.CompositionHash(web);
        var copy = Path.Combine(work, "Web copy");
        var staged = WallpaperConverter.PrepareWeb(web, copy);
        Check(WallpaperConverter.CompositionHash(WallpaperScanner.LoadProject(staged)) == hash &&
              Directory.Exists(Path.Combine(copy, "网页", "empty")), "Web copy lost a dependency or empty subdirectory.");
        var cancelled = new CancellationToken(true);
        Reject<OperationCanceledException>(() => WallpaperConverter.CompositionHash(web, cancelled));
        Reject<OperationCanceledException>(() => WallpaperConverter.PrepareWeb(web, Path.Combine(work, "aborted"), cancelled));
        Reject<IOException>(() => WallpaperConverter.PrepareWeb(web, copy));
        Reject<IOException>(() => WallpaperConverter.PrepareWeb(web, Path.Combine(root, "subdir")));

        var image = new WallpaperComposition(WallpaperRenderEngine.WebWallGL, WallpaperSceneSource.Auto, false,
            new WallpaperVideoOptions(2, 0), EngineVersion: "3.2.0", ContentHash: hash, Diagnostics: "clock");
        var (draft, source) = WallpaperConverter.CreateComposition(web, image, png, SkinAppearance.Light);
        var package = draft.BuildPackage();
        Check(SkinResolver.Resolve(package, SkinAppearance.Light, SkinScene.Home).Background?.Fit == "cover",
            "Composed stills must fill a larger target window.");
        Check(source is { ConversionMode: "compose-image", ConversionVersion: 2, AssetPath: null } &&
              source.SkinId == package.Id && !WallpaperConverter.HasChanged(source) &&
              package.Definition.FormatVersion == 2 && package.ImagePath!.EndsWith(".png") &&
              package.Definition.Author == web.Author && package.Colors["color.accent"] == "#3366FF",
              "Rendered PNG source, attribution or accent.");
        var json = Encoding.UTF8.GetString(package.Files["skin.json"]);
        Check(package.Files.Count == 2 && !json.Contains("project.json") && !json.Contains(image.EngineVersion!) &&
              !json.Contains(hash), "A portable image package leaked project metadata.");

        var writeTime = File.GetLastWriteTimeUtc(dependency);
        File.AppendAllText(dependency, "\n");
        Check(WallpaperConverter.HasChanged(source), "A nested asset change was missed.");
        File.WriteAllText(dependency, "throw 2;");
        File.SetLastWriteTimeUtc(dependency, writeTime);
        Check(WallpaperConverter.CompositionHash(web) != hash, "An equal-sized change with a restored timestamp was missed.");
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(web, image, png, SkinAppearance.Light));
        File.WriteAllText(dependency, "throw 1;");
        File.SetLastWriteTimeUtc(dependency, writeTime);
        Check(!WallpaperConverter.HasChanged(source) && WallpaperConverter.CompositionHash(web) == hash,
            "Restoring the dependency did not restore both fingerprints.");
        foreach (var invalid in new[]
        {
            image with { Engine = WallpaperRenderEngine.Auto }, image with { EngineVersion = null },
            image with { ContentHash = null }, image with { SceneSource = WallpaperSceneSource.Package },
            image with { Clip = image.Clip with { StartSeconds = double.NaN } }, image with { WarmupMs = 30001 },
            image with { Clip = image.Clip with { MaxWidth = 853 } }, image with { Clip = image.Clip with { FrameRate = 121 } },
            image with { Clip = image.Clip with { IncludeAudio = true } },
            image with { Clip = image.Clip with { DurationSeconds = 1 } }
        })
            Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(web, invalid, png, SkinAppearance.Light));
        Reject<OperationCanceledException>(() => WallpaperConverter.CreateComposition(web, image, png, SkinAppearance.Light, cancelled));
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(web, image, [1, 2], SkinAppearance.Light));
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(web, image,
            new byte[SkinPackageReader.MaxSingleFileBytes + 1], SkinAppearance.Light));

        var library = new SkinStore(Path.Combine(work, "Library"));
        library.Initialize();
        library.Save(package, false);
        var store = new SkinSourceStore(library.DataDirectory);
        store.Set(source);
        var folderFile = Path.Combine(work, "folders.json");
        var folders = new SkinFolderStore(folderFile);
        var folder = folders.Create("Wallpapers");
        folders.MoveSkin(package.Id, folder.Id);
        Check(new SkinSourceStore(library.DataDirectory).FindByProject(web.Id) == source, "Composition options did not reload.");

        var sceneDir = Directory.CreateDirectory(Path.Combine(work, "Scene")).FullName;
        var sceneFile = Path.Combine(sceneDir, "project.json");
        File.WriteAllText(sceneFile, """{"type":"scene","file":"scene.json","title":"Test"}""");
        File.WriteAllText(Path.Combine(sceneDir, "scene.json"), """{"objects":[{"image":"models/util/solidlayer.json"}]}""");
        var scene = WallpaperScanner.LoadProject(sceneFile);
        var stagedScene = WallpaperSceneEntry.Prepare(scene, Path.Combine(work, "Packed"));
        var packed = WallpaperScanner.LoadProject(stagedScene.ProjectPath);
        var previousImage = image with
        {
            SceneSource = WallpaperSceneSource.Package, ContentHash = WallpaperConverter.CompositionHash(packed)
        };
        var packedResult = WallpaperConverter.CreateComposition(packed, previousImage, png, SkinAppearance.Dark);
        Check(packedResult.Source.Composition == previousImage && !WallpaperConverter.HasChanged(packedResult.Source),
            "An existing PKG was linked to the wrong source.");
        File.Delete(Path.Combine(work, "Packed", "scene.pkg"));
        Check(WallpaperConverter.HasChanged(packedResult.Source), "A removed package was missed.");
        var clip = new WallpaperVideoOptions(0, 1.01, 960, 540, 15);
        var video = new WallpaperComposition(WallpaperRenderEngine.Native, WallpaperSceneSource.Loose, true, clip,
            EngineVersion: "2.9.0.23", ContentHash: WallpaperConverter.CompositionHash(scene));
        var mp4 = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4"));
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(scene, video, mp4, SkinAppearance.Dark));
        var audible = video with { Clip = new WallpaperVideoOptions(0, 1, 3840, 2160, 120, true) };
        var sound = WallpaperConverter.CreateComposition(scene, audible, mp4, SkinAppearance.Light);
        Check(sound.Source.Composition == audible && sound.Draft.BuildPackage().ImageBytes!.SequenceEqual(mp4),
            "The AAC track or the 4K/120 fps options were lost.");
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(scene, audible with
            { Clip = audible.Clip with { AudioPath = "https://invalid.example/track.mp3" } }, mp4, SkinAppearance.Light));
        // Simulate an MP4 with no audio track while retaining the fixture's original chunk offsets.
        var audio = mp4.AsSpan().IndexOf("soun"u8);
        var track = mp4.AsSpan(0, audio).LastIndexOf("trak"u8);
        "free"u8.CopyTo(mp4.AsSpan(track));
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(scene, audible, mp4, SkinAppearance.Light));
        var rendered = WallpaperConverter.CreateComposition(scene, video, mp4, SkinAppearance.Dark);
        Check(rendered.Source is { ConversionMode: "compose-video", Composition.Engine: WallpaperRenderEngine.Native } &&
              rendered.Draft.BuildPackage().ImageBytes!.SequenceEqual(mp4), "The video did not survive the v2 workflow.");
        foreach (var invalid in new[]
        {
            video with { SceneSource = WallpaperSceneSource.Auto }, video with { SceneSource = WallpaperSceneSource.Package },
            video with { Clip = clip with { DurationSeconds = 601 } }, video with { Clip = clip with { DurationSeconds = 2 } },
            video with { Clip = clip with { MaxWidth = 80 } }, video with { Clip = clip with { DurationSeconds = 0 } }
        })
            Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(scene, invalid, mp4, SkinAppearance.Light));
        Reject<InvalidDataException>(() => WallpaperConverter.CreateComposition(scene, video, png, SkinAppearance.Light));

        var edit = SkinDraft.FromPackage(library.LoadSkin(package.Id));
        SkinCreation.AddAppearance(edit, SkinAppearance.Dark);
        var gif = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "images", "transparent-animation.gif"));
        edit.SetBackgroundImage(gif, "dark.gif");
        edit.Manifest["variants"]!["dark"]!["background"]!["image"] = edit.Manifest["background"]!["image"]!.DeepClone();
        edit.SetBackgroundImage(png, "light.png");
        edit.Manifest["variants"]!["light"]!["background"] = new JsonObject { ["image"] = package.ImagePath };
        edit.Manifest["background"]!["focusX"] = .25;
        WallpaperConverter.ReplaceBackground(edit, rendered.Draft.BuildPackage());
        var result = edit.BuildPackage();
        library.Save(result, true);
        store.Set(rendered.Source with { SkinId = package.Id });
        var saved = library.LoadSkin(package.Id);
        Check(saved.Id == package.Id && saved.FocusX == .25 && saved.Files.Count == 3 &&
              SkinResolver.Resolve(saved, SkinAppearance.Dark, SkinScene.Conversation).Background!.ImageBytes!.SequenceEqual(gif) &&
              SkinResolver.Resolve(saved, SkinAppearance.Light, SkinScene.Conversation).Background!.ImageBytes!.SequenceEqual(mp4) &&
              new SkinFolderStore(folderFile).FolderFor(package.Id) == folder.Id &&
              new SkinSourceStore(library.DataDirectory).Find(package.Id)!.Composition == video,
              "Reconversion lost a custom appearance, alias, category or local source.");

        File.Delete(sceneFile);
        var archive = Path.Combine(work, "export.zip");
        library.ExportZip(package.Id, archive);
        Check(WallpaperConverter.HasChanged(rendered.Source) &&
              SkinPackageReader.ReadZipFile(archive).ImageBytes!.SequenceEqual(mp4), "Offline export lost the video.");
        File.WriteAllText(manifest, """{"type":"web","file":"../Web copy/网页/home.html"}""");
        var outside = WallpaperScanner.LoadProject(manifest);
        Reject<InvalidDataException>(() => WallpaperConverter.PrepareWeb(outside, Path.Combine(work, "bad-copy")));
        File.WriteAllText(manifest, """{"type":"application","file":"app.exe"}""");
        Reject<InvalidDataException>(() => WallpaperConverter.CompositionHash(WallpaperScanner.LoadProject(manifest)));
        return checks;
    }
}
