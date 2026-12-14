using System.Text;
using System.Text.Json.Nodes;
using SkinManager.Core;

internal static class WallpaperConversionChecks
{
    public static int Run(string testRoot, byte[] png)
    {
        int count = 0;
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException("WE1: " + description);
            count++;
        }

        var sourceRoot = Directory.CreateDirectory(Path.Combine(testRoot, "Source Media")).FullName;
        var file = Path.Combine(sourceRoot, "project.json");
        var clip = Path.Combine(sourceRoot, "clip.mp4");
        var preview = Path.Combine(sourceRoot, "preview.png");
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4"));
        File.WriteAllBytes(clip, bytes);
        File.WriteAllBytes(preview, png);
        File.WriteAllText(file, """
            {"title":"Evening","type":"video","workshopid":731,"author":"Sample Artist","file":"clip.mp4","preview":"preview.png",
             "general":{"properties":{"schemecolor":{"value":"0.2 0.4 1"}}}}
            """);
        var project = WallpaperScanner.LoadProject(file);
        var media = WallpaperConverter.Inspect(project);
        var asset = media.Single(a => !a.IsCover);
        Check(!WallpaperConverter.NeedsTranscode(asset) && media.Single(a => a.IsCover).FilePath == preview,
            "A cover must not be selected as a video.");
        Check(WallpaperScanner.GetSafeAssetPath(project, @"..\other.png") is null &&
              WallpaperScanner.GetSafeAssetPath(project, clip) is null &&
              WallpaperScanner.GetSafeAssetPath(project, "clip.mp4:stream") is null,
            "Unsafe media paths were accepted.");
        var outside = Path.Combine(testRoot, "outside.png");
        File.WriteAllBytes(outside, png);
        try
        {
            WallpaperConverter.SelectFile(project, outside);
            throw new InvalidOperationException("Media outside the source project accepted.");
        }
        catch (InvalidDataException) { count++; }

        var (draft, source) = WallpaperConverter.Create(project, asset, WallpaperConverter.ReadBytes(asset), asset.Name,
            SkinAppearance.Light, false);
        var package = draft.BuildPackage();
        Check(package.Definition.FormatVersion == 2 && package.Definition.Author == "Sample Artist" &&
              package.Colors["color.accent"] == "#3366FF" && bytes.SequenceEqual(package.ImageBytes!),
            "Original bytes, attribution, accent and standard schema.");
        Check(source.Kind == SkinSourceKind.WallpaperEngine && source.ConversionVersion == 1 &&
              source.Project!.WorkshopId == "731" && source.SkinId == package.Id && !WallpaperConverter.HasChanged(source),
            "The local link must match the project and skin.");
        Check(!Encoding.UTF8.GetString(package.Files["skin.json"]).Contains("project.json", StringComparison.Ordinal) &&
              package.Files.Count == 2, "Private metadata in a portable package.");

        var library = new SkinStore(Path.Combine(testRoot, "WE1 library"));
        library.Initialize();
        library.Save(package, false);
        var sources = new SkinSourceStore(library.DataDirectory);
        sources.Set(source);
        sources.Set(new SkinSource("other", SkinSourceKind.Market));
        sources = new SkinSourceStore(library.DataDirectory);
        Check(sources.Find(package.Id) == source && sources.FindByProject(project.Id) == source &&
              sources.Find("other")!.Kind == SkinSourceKind.Market &&
              library.GetCatalog().Single().Author == "Sample Artist", "Restart, attribution or source index.");
        var recolored = SkinDraft.FromPackage(library.LoadSkin(package.Id));
        SkinCreation.AddAppearance(recolored, SkinAppearance.Dark);
        recolored.Manifest["tokens"]!["color.accent"] = "#714308";
        recolored.Manifest["background"]!["focusX"] = .33;
        recolored.Manifest["variants"]!["dark"]!["background"]!["image"] = package.ImagePath;
        var snapshot = (JsonObject)recolored.Manifest.DeepClone();
        var cover = media.Single(a => a.IsCover);
        var other = WallpaperConverter.Create(project, cover, png, cover.Name, SkinAppearance.Dark, false);
        WallpaperConverter.ReplaceBackground(recolored, other.Draft.BuildPackage());
        var replaced = recolored.BuildPackage();
        Check(replaced.Id == package.Id && replaced.IsDualAppearance && replaced.FocusX == .33 &&
              replaced.Colors["color.accent"] == "#714308" && replaced.Files.Count == 2 &&
              SkinResolver.Resolve(replaced, SkinAppearance.Dark, SkinScene.Conversation).Background!.ImageBytes!.SequenceEqual(png) &&
              other.Source.ConversionMode == "cover", "Reconversion changed styles or left an unused video.");
        recolored.RestoreManifest(snapshot);
        Check(recolored.BuildPackage().ImageBytes!.SequenceEqual(bytes), "Undo must recover the original bytes.");

        File.AppendAllText(file, " ");
        Check(WallpaperConverter.HasChanged(source), "Manifest modification should be detected.");
        File.Delete(clip);
        Check(WallpaperConverter.Inspect(project).All(a => a.IsCover), "Missing media must not silently use a cover.");
        var archive = Path.Combine(testRoot, "WE1 portable.zip");
        library.ExportZip(package.Id, archive);
        Check(SkinPackageReader.ReadZipFile(archive).ImageBytes!.SequenceEqual(bytes),
            "Export after removal of the original media.");
        sources.Remove(package.Id);
        Check(new SkinSourceStore(library.DataDirectory).FindByProject(project.Id) is null &&
              File.Exists(file) && File.Exists(preview), "Removing an association touched the source.");

        File.WriteAllText(file, """{"type":"web","file":"index.html","preview":"preview.png"}""");
        File.WriteAllText(Path.Combine(sourceRoot, "index.html"), "<script>throw new Error('not executed')</script>");
        File.WriteAllBytes(Path.Combine(sourceRoot, "picture.png"), png);
        var web = WallpaperConverter.Inspect(WallpaperScanner.LoadProject(file));
        Check(web.Count == 2 && web.Single(a => !a.IsCover).Name == "picture.png", "Web media enumeration.");
        File.WriteAllText(file, """{"type":"application","file":"app.exe","preview":"preview.png"}""");
        Check(WallpaperConverter.Inspect(WallpaperScanner.LoadProject(file)).Count == 0, "Executable project not excluded.");
        return count;
    }
}
