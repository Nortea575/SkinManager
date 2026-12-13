using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SkinManager.Core;

public sealed record WallpaperProject(
    string Id,
    string Title,
    string Type,
    string ProjectPath,
    string? EntryFile,
    string? PreviewPath,
    string? WorkshopId);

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

    public static WallpaperScanResult Scan(IEnumerable<string> roots, CancellationToken cancellationToken = default)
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
                foreach (var item in directory.EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (item is DirectoryInfo || PathComparer.Equals(item.Name, "project.json")) skipped++;
                        continue;
                    }

                    if (item is DirectoryInfo child)
                    {
                        pending.Push(child);
                    }
                    else if (PathComparer.Equals(item.Name, "project.json"))
                    {
                        try
                        {
                            if (ReadProject((FileInfo)item) is { } project) projects.Add(project);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                            or InvalidDataException or InvalidOperationException)
                        {
                            skipped++;
                        }
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        return new WallpaperScanResult(projects, skipped);
    }

    private static WallpaperProject? ReadProject(FileInfo file)
    {
        using var stream = file.OpenRead();
        if (stream.Length is 0 or > 4 * 1024 * 1024) throw new InvalidDataException();
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        var directory = file.Directory!;
        string? title = null, type = null, entry = null, preview = null, workshopId = null, category = null;
        var general = false;
        foreach (var field in document.RootElement.EnumerateObject())
        {
            switch (field.Name.ToLowerInvariant())
            {
                case "title": title = field.Value.GetString()?.Trim(); break;
                case "type": type = field.Value.GetString()?.Trim().ToLowerInvariant(); break;
                case "file": entry = field.Value.GetString(); break;
                case "preview": preview = field.Value.GetString(); break;
                case "category": category = field.Value.GetString()?.Trim().ToLowerInvariant(); break;
                case "general": general = field.Value.ValueKind == JsonValueKind.Object; break;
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

        var project = new WallpaperProject(ProjectId(file.FullName), title, type, file.FullName, entry, candidate, workshopId);
        return candidate is not null && GetSafePreviewPath(project) is null ? project with { PreviewPath = null } : project;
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
            Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp")) return null;

        var directory = Path.GetDirectoryName(Path.GetFullPath(project.ProjectPath))!;
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(directory, fullPath);
        if (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)) return null;
        if (!ExistsWithoutLinks(fullPath, directory: false)) return null;
        var manifest = new FileInfo(project.ProjectPath);
        return manifest.Exists && (manifest.Attributes & FileAttributes.ReparsePoint) == 0 ? fullPath : null;
    }

    private static bool ExistsWithoutLinks(string path, bool directory)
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
