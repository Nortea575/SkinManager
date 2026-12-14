using System.Text.Json;

namespace SkinManager.Core;

public sealed class WallpaperCatalogStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.GetFullPath(path);

    public IReadOnlyList<WallpaperProject> Load(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return [];

        WallpaperProject[] projects;
        try
        {
            using var stream = File.OpenRead(_path);
            projects = JsonSerializer.Deserialize<WallpaperProject[]>(stream, JsonOptions)
                ?? throw new InvalidDataException(AppLocalization.Get("无法读取 Wallpaper Engine 壁纸索引。"));
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(AppLocalization.Get("无法读取 Wallpaper Engine 壁纸索引。"), error);
        }

        // A 3.0 catalog contains no ratings. Do not use a cached title, rating or cover.
        var visible = WallpaperScanner.RefreshVisible(Validate(projects), default, cancellationToken);
        if (!projects.SequenceEqual(visible)) Save(visible);
        return visible;
    }

    public void Save(IReadOnlyList<WallpaperProject> projects)
    {
        var catalog = Validate(projects).Where(p => p.Rating == WallpaperRating.Everyone).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, catalog, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static IReadOnlyList<WallpaperProject> Validate(IReadOnlyList<WallpaperProject> projects)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<WallpaperProject>(projects.Count);
        foreach (var project in projects)
        {
            if (project is null || string.IsNullOrWhiteSpace(project.Title) ||
                project.Type is not ("scene" or "video" or "web" or "application" or "unknown") ||
                !WallpaperScanner.IsLocalPath(project.ProjectPath) ||
                !Path.GetFileName(project.ProjectPath).Equals("project.json", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFullPath(project.ProjectPath) != project.ProjectPath ||
                project.Id != WallpaperScanner.ProjectId(project.ProjectPath) || !ids.Add(project.Id))
            {
                throw new InvalidDataException(AppLocalization.Get("无法读取 Wallpaper Engine 壁纸索引。"));
            }

            result.Add(project);
        }

        return result;
    }
}
