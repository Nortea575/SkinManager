using System.Text;
using System.Text.Json;
using SkinManager.Core;

internal static class WallpaperProjectChecks
{
    public static int Run(string testRoot, byte[] png)
    {
        var passed = 0;
        var root = Path.Combine(testRoot, "壁纸 目录");
        var workshop = Write("workshop/content/431960/8383", """{"title":"Sky","file":"landscape.json","general":{},"preview":"素材/sky.png"}""");
        var preview = Path.Combine(Directory.CreateDirectory(Path.Combine(workshop, "素材")).FullName, "sky.png");
        File.WriteAllBytes(preview, png);
        var local = Write("本地", """{"Title":"Local","Type":"Scene","file":"scene.json","workshopid":8383,"preview":"../outside.png"}""");
        File.WriteAllBytes(Path.Combine(root, "outside.png"), png);
        File.Move(Path.Combine(local, "project.json"), Path.Combine(local, "PROJECT.JSON"));
        var video = Write("2026", """{"title":"Loop","file":"video.MP4","preview":"https://example.org/preview.png"}""");
        using var media = new FileStream(Path.Combine(video, "video.MP4"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var scene = Write("Package", """{"title":"Package"}""");
        using var package = new FileStream(Path.Combine(scene, "scene.pkg"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Write("网页", """{"title":"Web","file":"index.html","preview":"preview.svg"}""");
        Write("应用", """{"title":"App","type":"Application","file":"launcher.exe"}""");
        Write("Other", """{"title":"Other","type":"custom","category":"Wallpaper","file":"effect.custom"}""");
        Write("素材", """{"title":"Asset","category":"Asset","type":"scene","file":"scene.json"}""");
        Write("unrelated", """{"title":"Other project","general":{}}""");
        Write("unrelated2", """{"title":"Other project","preview":"icon.png","file":"other.json"}""");
        Write("broken", "{");
        Write("bad-string", """{"type":"web","title":"\uD800","file":"index.html"}""");
        Write("bad-file", """{"type":"scene","title":"Bad file","file":{}}""");
        Write("bad-root", "[]");
        var result = WallpaperScanner.Scan([root, root, Path.Combine(workshop, "."), local]);
        Check(result.Projects.Count == 7 && result.SkippedCount == 4,
            "Scan counts unreadable manifests separately from unrelated projects and editor assets.");
        Check(result.Projects.Select(x => x.Type).Order().SequenceEqual(["application", "scene", "scene", "scene", "unknown", "video", "web"]),
            "Scan recognizes explicit types, legacy scenes, packages and inferred entry types.");
        var sky = result.Projects.Single(x => x.Title == "Sky");
        var copy = result.Projects.Single(x => x.Title == "Local");
        Check(sky.WorkshopId == "8383" && copy.WorkshopId == sky.WorkshopId && copy.Id != sky.Id &&
              result.Projects.Single(x => x.Title == "Loop").WorkshopId is null,
            "Only Workshop directories supply missing IDs. Local copies retain their own identity.");
        Check(sky.PreviewPath == preview && result.Projects.Count(x => x.PreviewPath is not null) == 1,
            "Only the local project cover is available for display.");
        Check(WallpaperScanner.GetSafePreviewPath(sky with { PreviewPath = Path.Combine(root, "outside.png") }) is null &&
              WallpaperScanner.GetSafePreviewPath(sky with { PreviewPath = @"\\host\share\preview.png" }) is null &&
              WallpaperScanner.GetSafePreviewPath(sky with { PreviewPath = preview + ":stream.jpg" }) is null,
            "Cached previews cannot point outside the project or use UNC paths or alternate streams.");
        Check(WallpaperScanner.Scan([Path.Combine(root, "missing"), video]).SkippedCount == 1,
            "Missing directories do not block valid siblings.");
        try
        {
            WallpaperScanner.Scan([root], new CancellationToken(true));
            throw new InvalidOperationException("Canceled scan ran to completion.");
        }
        catch (OperationCanceledException)
        {
            passed++;
        }

        var catalogPath = Path.Combine(testRoot, "catalog", "wallpapers.json");
        var store = new WallpaperCatalogStore(catalogPath);
        Check(store.Load().Count == 0, "First run has no recognized wallpapers.");
        store.Save(result.Projects);
        Check(new WallpaperCatalogStore(catalogPath).Load().SequenceEqual(result.Projects),
            "All metadata survives a restart without reading locked project files.");
        var foldersPath = Path.Combine(testRoot, "catalog", "wallpaper-folders.json");
        var folders = new SkinFolderStore(foldersPath);
        var favorites = folders.Create("收藏");
        folders.MoveSkin(sky.Id, favorites.Id);
        Write("workshop/content/431960/8383", """{"title":"Sky 2","file":"scene.json"}""");
        var refreshed = WallpaperScanner.Scan([workshop]).Projects.Single();
        Check(refreshed.Id == sky.Id && refreshed.Title == "Sky 2" &&
              new SkinFolderStore(foldersPath).FolderFor(refreshed.Id) == favorites.Id,
            "Changing the title and rescanning preserves the folder assignment.");

        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        File.WriteAllText(catalogPath, JsonSerializer.Serialize(new[] { sky with { PreviewPath = Path.Combine(root, "outside.png") } }, options));
        Check(store.Load().Single().PreviewPath is null, "The catalog revalidates preview locations.");
        store.Save([sky]);
        File.Delete(Path.Combine(workshop, "project.json"));
        Check(store.Load().Single() == (sky with { PreviewPath = null }),
            "A removed project keeps its last known metadata without opening a stale cover.");
        File.WriteAllText(catalogPath, JsonSerializer.Serialize(new[] { sky with { ProjectPath = @"\\host\share\project.json" } }, options));
        try
        {
            store.Load();
            throw new InvalidOperationException("Untrusted network manifest accepted.");
        }
        catch (InvalidDataException)
        {
            passed++;
        }

        return passed;

        string Write(string relative, string json)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, relative)).FullName;
            File.WriteAllText(Path.Combine(directory, "project.json"), json, Encoding.UTF8);
            return directory;
        }

        void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException($"FAIL wallpaper project checks: {message}");
            passed++;
        }
    }
}
