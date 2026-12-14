using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SkinManager.Core;

public enum WallpaperRating { Unrated, Everyone, Restricted }

public readonly record struct WallpaperScanScope(bool Unrated = false, bool Restricted = false)
{
    public bool Allows(WallpaperRating rating) => rating switch
    {
        WallpaperRating.Everyone => true,
        WallpaperRating.Unrated => Unrated,
        _ => Restricted
    };
}

public sealed record WallpaperProject(
    string Id,
    string Title,
    string Type,
    string ProjectPath,
    string? EntryFile,
    string? PreviewPath,
    string? WorkshopId)
{
    public string? Author { get; init; }
    public string? SchemeColor { get; init; }
    public WallpaperRating Rating { get; init; }
}

public sealed record WallpaperScanResult(IReadOnlyList<WallpaperProject> Projects, int SkippedCount);

public static class WallpaperScanner
{
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<string> FindSteamRoots()
    {
        if (!OperatingSystem.IsWindows()) return [];

        var installs = new[]
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam")
        };
        var libraries = new HashSet<string>(PathComparer);
        foreach (var install in installs)
        {
            if (!IsLocalPath(install)) continue;
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install!));
            if (!libraries.Add(directory)) continue;
            var config = Path.Combine(directory, "steamapps", "libraryfolders.vdf");
            if (!ExistsWithoutLinks(config, directory: false)) continue;
            foreach (var line in File.ReadLines(config))
            {
                // Current VDF files use "path". Older libraries store the path under a numeric key.
                var match = Regex.Match(line, """^\s*"(?:path|\d+)"\s+"([A-Za-z]:[\\/][^"]*)"\s*$""", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    var library = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (IsLocalPath(library)) libraries.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(library)));
                }
            }
        }

        var roots = new List<string>();
        foreach (var library in libraries)
        {
            var apps = Path.Combine(library, "steamapps");
            var projects = Path.Combine(apps, "common", "wallpaper_engine", "projects");
            foreach (var path in new[]
            {
                Path.Combine(projects, "defaultprojects"),
                Path.Combine(projects, "myprojects"),
                Path.Combine(apps, "workshop", "content", "431960")
            })
            {
                if (ExistsWithoutLinks(path, directory: true)) roots.Add(path);
            }
        }

        return roots;
    }

    public static WallpaperScanResult Scan(IEnumerable<string> roots, CancellationToken cancellationToken = default,
        WallpaperScanScope scope = default)
    {
        var projects = new List<WallpaperProject>();
        var visited = new HashSet<string>(PathComparer);
        var pending = new Stack<DirectoryInfo>();
        var skipped = 0;
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsLocalPath(root))
            {
                skipped++;
                continue;
            }

            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (ExistsWithoutLinks(directory, directory: true)) pending.Push(new DirectoryInfo(directory));
            else skipped++;
        }

        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(directory.FullName)) continue;
            try
            {
                var manifest = new FileInfo(Path.Combine(directory.FullName, "project.json"));
                if (manifest.Exists)
                {
                    if ((manifest.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    try
                    {
                        if (ReadProject(manifest, scope) is { } project) projects.Add(project);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                        or InvalidDataException or InvalidOperationException)
                    {
                        skipped++;
                    }
                    // A project is a boundary. Never descend into a filtered project's assets.
                    continue;
                }
                foreach (var item in directory.EnumerateDirectories())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) skipped++;
                    else pending.Push(item);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        return new WallpaperScanResult(projects, skipped);
    }

    public static IReadOnlyList<WallpaperProject> RefreshVisible(IEnumerable<WallpaperProject> previous,
        WallpaperScanScope scope, CancellationToken token)
    {
        var visible = new List<WallpaperProject>();
        foreach (var project in previous)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (LoadVisibleProject(project.ProjectPath, scope) is { } current) visible.Add(current);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Without a readable manifest this entry cannot be classified or shown.
                System.Diagnostics.Trace.TraceWarning("Skipped an unverified wallpaper entry ({0}).", error.GetType().Name);
            }
        }
        return visible;
    }

    public static WallpaperProject LoadProject(string projectJsonPath) =>
        LoadVisibleProject(projectJsonPath, new(true, true))
        ?? throw new InvalidDataException(AppLocalization.Get("该文件不是可识别的壁纸项目。"));

    public static WallpaperProject? LoadVisibleProject(string projectJsonPath, WallpaperScanScope scope)
    {
        if (!IsLocalPath(projectJsonPath) || !PathComparer.Equals(Path.GetFileName(projectJsonPath), "project.json") ||
            !ExistsWithoutLinks(Path.GetFullPath(projectJsonPath), directory: false))
            throw new InvalidDataException(AppLocalization.Get("无法定位原始壁纸项目，请重新扫描。"));
        try
        {
            return ReadProject(new FileInfo(projectJsonPath), scope);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException(AppLocalization.Get("壁纸项目清单格式有误。"), error);
        }
    }

    public static string? GetSafeAssetPath(WallpaperProject project, string? relativePath)
    {
        if (!IsLocalPath(project.ProjectPath) || !PathComparer.Equals(Path.GetFileName(project.ProjectPath), "project.json") ||
            string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) ||
            relativePath.Contains(':') || relativePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            relativePath.Split('/', '\\').Any(part => part.TrimEnd(' ') == "..")) return null;

        var root = Path.GetDirectoryName(project.ProjectPath)!;
        var path = Path.GetFullPath(relativePath.Replace('\\', '/'), root);
        return ExistsWithoutLinks(project.ProjectPath, directory: false) &&
               ExistsWithoutLinks(path, directory: false) ? path : null;
    }

    private static WallpaperProject? ReadProject(FileInfo file, WallpaperScanScope scope)
    {
        using var stream = file.OpenRead();
        if (stream.Length is 0 or > 4 * 1024 * 1024) throw new InvalidDataException();
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        // Check the rating before resolving even a cover path, including on cache reload.
        var rating = WallpaperRating.Unrated;
        var hasRating = false;
        foreach (var field in document.RootElement.EnumerateObject())
        {
            if (!PathComparer.Equals(field.Name, "contentrating")) continue;
            var value = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString()?.Trim() : null;
            rating = hasRating ? WallpaperRating.Restricted :
                PathComparer.Equals(value, "Everyone") ? WallpaperRating.Everyone :
                string.IsNullOrEmpty(value) || PathComparer.Equals(value, "Unrated") ? WallpaperRating.Unrated :
                WallpaperRating.Restricted;
            hasRating = true;
        }
        if (!scope.Allows(rating)) return null;
        var directory = file.Directory!;
        string? title = null, type = null, entry = null, preview = null, workshopId = null, category = null;
        var general = false;
        string? author = null, schemeColor = null;
        foreach (var field in document.RootElement.EnumerateObject())
        {
            switch (field.Name.ToLowerInvariant())
            {
                case "title": title = field.Value.GetString()?.Trim(); break;
                case "type": type = field.Value.GetString()?.Trim().ToLowerInvariant(); break;
                case "file": entry = field.Value.GetString(); break;
                case "preview": preview = field.Value.GetString(); break;
                case "category": category = field.Value.GetString()?.Trim().ToLowerInvariant(); break;
                case "author" when field.Value.ValueKind == JsonValueKind.String:
                    author = field.Value.GetString()?.Trim();
                    break;
                case "general":
                    general = field.Value.ValueKind == JsonValueKind.Object;
                    if (general && field.Value.TryGetProperty("properties", out var properties) &&
                        properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("schemecolor", out var color) &&
                        color.ValueKind == JsonValueKind.Object && color.TryGetProperty("value", out var value) &&
                        value.ValueKind == JsonValueKind.String)
                        schemeColor = ReadSchemeColor(value.GetString()!);
                    break;
                case "workshopid":
                    workshopId = ParseWorkshopId(field.Value.ValueKind == JsonValueKind.Number
                        ? field.Value.GetRawText() : field.Value.GetString());
                    break;
            }
        }

        if (category is not (null or "" or "wallpaper")) return null;
        if (directory.Parent?.Name == "431960" && PathComparer.Equals(directory.Parent.Parent?.Name, "content") &&
            PathComparer.Equals(directory.Parent.Parent.Parent?.Name, "workshop"))
        {
            workshopId ??= ParseWorkshopId(directory.Name);
        }

        if (type is not ("scene" or "video" or "web" or "application"))
        {
            var hasWallpaperMetadata = workshopId is not null || category == "wallpaper";
            if (string.IsNullOrEmpty(type))
            {
                type = Path.GetExtension(entry)?.ToLowerInvariant() switch
                {
                    ".mp4" or ".webm" or ".avi" or ".mkv" or ".mov" or ".wmv" or ".m4v" or ".mpg" or ".mpeg" or ".ogv" => "video",
                    ".html" or ".htm" => "web",
                    ".exe" => "application",
                    ".pkg" => "scene",
                    ".json" when general || hasWallpaperMetadata || PathComparer.Equals(entry, "scene.json") => "scene",
                    _ when ExistsWithoutLinks(Path.Combine(directory.FullName, "scene.pkg"), directory: false) => "scene",
                    _ => "unknown"
                };
            }
            else type = "unknown";

            if (type == "unknown" && !hasWallpaperMetadata &&
                (string.IsNullOrWhiteSpace(entry) || !general || string.IsNullOrWhiteSpace(preview))) return null;
            if (!hasWallpaperMetadata && !general && string.IsNullOrEmpty(title)) return null;
        }

        if (string.IsNullOrEmpty(title)) title = directory.Name;
        string? candidate = null;
        if (!string.IsNullOrWhiteSpace(preview) && !Path.IsPathRooted(preview) && !preview.Contains(':') &&
            preview.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !preview.Split('/', '\\').Contains(".."))
        {
            candidate = Path.GetFullPath(preview.Replace('\\', '/'), directory.FullName);
        }

        var project = new WallpaperProject(ProjectId(file.FullName), title, type, file.FullName, entry, candidate, workshopId)
        {
            Author = author is { Length: > 0 and <= 120 } && !author.Any(char.IsControl) ? author : null,
            SchemeColor = schemeColor,
            Rating = rating
        };
        return candidate is not null && GetSafePreviewPath(project) is null ? project with { PreviewPath = null } : project;
    }

    private static string? ReadSchemeColor(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return null;
        Span<byte> rgb = stackalloc byte[3];
        for (var i = 0; i < 3; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var channel) ||
                !(channel >= 0 && channel <= 1)) return null;
            rgb[i] = (byte)Math.Round(channel * 255, MidpointRounding.AwayFromZero);
        }
        return "#" + Convert.ToHexString(rgb);
    }

    private static string? ParseWorkshopId(string? value) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0
            ? id.ToString(CultureInfo.InvariantCulture)
            : null;

    internal static string ProjectId(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    internal static bool IsLocalPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathFullyQualified(path) &&
        (!OperatingSystem.IsWindows() || (char.IsAsciiLetter(path[0]) && path[1] == ':' && !path.AsSpan(2).Contains(':')));

    public static string? GetSafePreviewPath(WallpaperProject project)
    {
        var path = project.PreviewPath;
        if (path is null || !IsLocalPath(path) || !IsLocalPath(project.ProjectPath) ||
            !PathComparer.Equals(Path.GetFileName(project.ProjectPath), "project.json") ||
            Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".mp4" or ".webm")) return null;

        var directory = Path.GetDirectoryName(Path.GetFullPath(project.ProjectPath))!;
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(directory, fullPath);
        if (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)) return null;
        if (!ExistsWithoutLinks(fullPath, directory: false)) return null;
        var manifest = new FileInfo(project.ProjectPath);
        return manifest.Exists && (manifest.Attributes & FileAttributes.ReparsePoint) == 0 ? fullPath : null;
    }

    internal static bool ExistsWithoutLinks(string path, bool directory)
    {
        var current = Path.GetPathRoot(path)!;
        foreach (var segment in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = !directory && current == path ? new FileInfo(current) : new DirectoryInfo(current);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        }

        return true;
    }
}
