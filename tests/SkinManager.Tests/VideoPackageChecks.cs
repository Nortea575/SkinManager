using System.Text.Json.Nodes;
using SkinManager.Core;

internal static class VideoPackageChecks
{
    public static int Run(string testRoot, byte[] png)
    {
        var passed = 0;
        var videos = Path.Combine(AppContext.BaseDirectory, "fixtures", "videos");
        var mp4 = File.ReadAllBytes(Path.Combine(videos, "loop.mp4"));
        var webm = File.ReadAllBytes(Path.Combine(videos, "loop.webm"));
        var store = new SkinStore(Path.Combine(testRoot, "video-store"));
        store.Initialize();
        foreach (var (extension, data) in new[] { ("mp4", mp4), ("webm", webm) })
        {
            var path = "assets/Loop." + extension.ToUpperInvariant();
            Check(SkinPackageReader.IsSupportedVideoPath(path) && SkinPackageReader.IsSupportedBackgroundPath(path) &&
                  !SkinPackageReader.IsSupportedImagePath(path) && SkinPackageReader.GetBackgroundMediaType(path) == "video/" + extension,
                "Video names are case-insensitive and distinct from image formats.");
            Check(SkinPackageReader.ReadVideoInfo(path, data) == (160, 90), "Video dimensions match the encoded frames.");
            var draft = SkinDraft.CreateNew("loop-" + extension, "Loop");
            draft.SetBackgroundImage(data, Path.GetFileName(path));
            var package = draft.BuildPackage();
            Check(package.Definition.FormatVersion == 1 && Path.GetExtension(package.ImagePath) == "." + extension &&
                  package.ImageBytes!.SequenceEqual(data), "v1 drafts preserve the video file.");
            store.Save(package, false);
            var entry = store.GetCatalog().Single(item => item.Id == package.Id);
            Check(entry.CanSubmitBackground && entry.BackgroundImagePath == package.ImagePath &&
                  store.ReadCatalogImage(entry)!.SequenceEqual(data) &&
                  store.LoadSkin(package.Id).ImageBytes!.SequenceEqual(data),
                "V1 videos can be submitted without a cover and preserve their original data.");
            var export = Path.Combine(testRoot, package.Id + ".zip");
            store.ExportZip(package.Id, export);
            Check(SkinPackageReader.ReadZipFile(export).ImageBytes!.SequenceEqual(data), "Export and ZIP import preserve every byte.");

            var saved = SkinDraft.FromPackage(package);
            var undo = (JsonObject)saved.Manifest.DeepClone();
            saved.SetBackgroundImage(png, "still.png");
            saved.PruneUnreferencedResources([undo]);
            Check(!saved.BuildPackage().Files.ContainsKey(package.ImagePath!), "Replaced video is omitted from the package.");
            saved.RestoreManifest(undo);
            Check(ReferenceEquals(saved.BuildPackage().ImageBytes, package.ImageBytes), "Undo still restores the video buffer.");
            try
            {
                saved.SetBackgroundImage(data[..^1], Path.GetFileName(path));
                throw new InvalidOperationException("Invalid video accepted by draft.");
            }
            catch (InvalidDataException)
            {
                Check(saved.BuildPackage().ImagePath == package.ImagePath, "Invalid replacement leaves the current draft untouched.");
            }

            Reject(path, data[..^1]);
            Reject(path, png);
            Reject(path, extension == "mp4" ? webm : mp4);
        }

        var mixed = SkinPackageReader.ReadFiles(new Dictionary<string, byte[]>
        {
            ["skin.json"] = """
                {
                  "formatVersion": 2, "id": "mixed", "name": "Mixed", "version": "1.0.0",
                  "background": { "image": "assets/light.png", "fit": "cover" },
                  "variants": { "light": {}, "dark": { "background": { "image": "assets/dark.MP4" } } },
                  "scenes": { "conversation": { "background": { "image": "assets/chat.webm", "focusX": 0.4 } } }
                }
                """u8.ToArray(),
            ["assets/light.png"] = png,
            ["assets/dark.mp4"] = mp4,
            ["assets/chat.webm"] = webm
        });
        var edited = SkinDraft.FromPackage(mixed);
        edited.PruneUnreferencedResources([]);
        var built = edited.BuildPackage();
        Check(built.BackgroundPaths.SetEquals(["assets/light.png", "assets/dark.mp4", "assets/chat.webm"]),
            "Background paths include all resolved variants and scenes with case-insensitive package names.");
        Check(ReferenceEquals(SkinResolver.Resolve(built, SkinAppearance.Dark, SkinScene.Home).Background!.ImageBytes, mp4) &&
              ReferenceEquals(SkinResolver.Resolve(built, SkinAppearance.Light, SkinScene.Home).Background!.ImageBytes, png),
            "v2 retains video and image variant references.");
        var scene = SkinResolver.Resolve(built, SkinAppearance.Dark, SkinScene.Conversation).Background!;
        Check(ReferenceEquals(scene.ImageBytes, webm) && scene.Fit == "cover" && scene.FocusX == 0.4,
            "v2 scene video overrides the variant without losing background style.");
        var onlyChat = SkinCreation.Create("conversation-video", "Conversation video");
        onlyChat.SetBackgroundImage(webm, "chat.webm");
        onlyChat.Manifest["scenes"] = new JsonObject
        {
            ["conversation"] = new JsonObject { ["background"] = onlyChat.Manifest["background"]!.DeepClone() }
        };
        onlyChat.Manifest["background"]!.AsObject().Remove("image");
        var chatPackage = onlyChat.BuildPackage();
        store.Save(chatPackage, false);
        var chatEntry = store.GetCatalog().Single(item => item.Id == chatPackage.Id);
        Check(chatPackage.ImagePath is null && chatEntry.CanSubmitBackground &&
              chatEntry.BackgroundImagePath == chatPackage.BackgroundPaths.Single(),
            "A conversation-only video remains selectable when the home scene has just a color.");
        var noVideo = mp4.ToArray();
        "soun"u8.CopyTo(noVideo.AsSpan(noVideo.AsSpan().IndexOf("vide"u8)));
        Reject("sound.mp4", noVideo);
        var noSamples = mp4.ToArray();
        noSamples.AsSpan(noSamples.AsSpan().IndexOf("stsz"u8) + 12, 4).Clear();
        Reject("empty.mp4", noSamples);
        var oversized = mp4.ToArray();
        var descriptions = oversized.AsSpan(oversized.AsSpan().IndexOf("stsd"u8));
        descriptions[descriptions.IndexOf("avc1"u8) + 28] = 0xff;
        Reject("oversized.mp4", oversized);
        var unsupported = webm.ToArray();
        "V_AV1"u8.CopyTo(unsupported.AsSpan(unsupported.AsSpan().IndexOf("V_VP9"u8)));
        Reject("unsupported.webm", unsupported);
        Reject("renamed.png", mp4);
        Reject("remote.html", webm);
        return passed;

        void Reject(string path, byte[] bytes)
        {
            try
            {
                _ = SkinPackageReader.ReadFiles(new Dictionary<string, byte[]>
                {
                    ["skin.json"] = """{"formatVersion":1,"id":"invalid","name":"Invalid","version":"1"}"""u8.ToArray(),
                    [path] = bytes
                });
            }
            catch (InvalidDataException exception) when (exception.Message.Contains("$.files." + path, StringComparison.Ordinal))
            {
                passed++;
                return;
            }

            throw new InvalidOperationException($"Invalid video accepted: {path}");
        }

        void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException($"FAIL video package checks: {message}");
            passed++;
        }
    }
}
