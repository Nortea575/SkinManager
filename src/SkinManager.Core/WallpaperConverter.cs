using System.Text.Json.Nodes;

namespace SkinManager.Core;

public static partial class WallpaperConverter
{
    public static IReadOnlyList<WallpaperAsset> Inspect(WallpaperProject project, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        project = WallpaperScanner.LoadProject(project.ProjectPath);
        var cover = WallpaperScanner.GetSafePreviewPath(project);
        var assets = new List<WallpaperAsset>();
        switch (project.Type)
        {
            case "video":
                var entry = WallpaperScanner.GetSafeAssetPath(project, project.EntryFile);
                if (entry is not null && IsVideo(entry))
                    assets.Add(new WallpaperAsset(Path.GetFileName(entry), entry));
                break;
            case "scene":
                assets.AddRange(WallpaperSceneReader.Find(project, cancellationToken));
                break;
            case "web":
                var directory = Path.GetDirectoryName(project.ProjectPath)!;
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false
                };
                foreach (var file in Directory.EnumerateFiles(directory, "*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!file.Equals(cover, StringComparison.OrdinalIgnoreCase) && IsMedia(file))
                        assets.Add(SelectFile(project, file));
                }
                assets.Sort((a,b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
                break;
            default:
                return [];
        }
        if (cover is not null)
            assets.Add(new WallpaperAsset(Path.GetFileName(cover), cover, IsCover: true));
        return assets;
    }

    public static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".mp4" or ".webm" or ".avi" or ".mkv" or ".mov" or ".wmv" or ".m4v" or ".mpg" or ".mpeg" or ".ogv";

    private static bool IsMedia(string path) => IsVideo(path) || SkinPackageReader.IsSupportedImagePath(path) ||
        Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase);

    public static WallpaperAsset SelectFile(WallpaperProject project, string filePath)
    {
        if (project.Type is not ("video" or "web" or "scene") || !IsMedia(filePath))
            throw new InvalidDataException(AppLocalization.Get("请选择支持的本地图片或视频。"));
        var safe = CheckedPath(project, filePath);
        return new WallpaperAsset(Path.GetFileName(safe), safe,
            IsCover: safe.Equals(project.PreviewPath, StringComparison.OrdinalIgnoreCase));
    }

    public static string CheckedPath(WallpaperProject project, string filePath)
    {
        if (WallpaperScanner.IsLocalPath(filePath))
        {
            var relative = Path.GetRelativePath(Path.GetDirectoryName(project.ProjectPath)!, filePath);
            var safe = WallpaperScanner.GetSafeAssetPath(project, relative);
            if (safe is not null) return safe;
        }
        throw new InvalidDataException(AppLocalization.Get("素材必须是壁纸项目目录内的本地文件，且不能是链接。"));
    }

    public static bool NeedsTranscode(WallpaperAsset asset)
    {
        if (!IsVideo(asset.Name)) return false;
        if (!SkinPackageReader.IsSupportedVideoPath(asset.Name) ||
            new FileInfo(asset.FilePath).Length > SkinPackageReader.MaxSingleFileBytes) return true;
        try
        {
            _ = SkinPackageReader.ReadVideoInfo(asset.Name, ReadBytes(asset));
            return false;
        }
        catch (InvalidDataException)
        {
            // Non-AVC MP4s and other unsupported tracks must be decoded by the media backend.
            return true;
        }
    }

    public static byte[] ReadBytes(WallpaperAsset asset)
    {
        if (asset.Entry is not null || Path.GetExtension(asset.FilePath).Equals(".tex", StringComparison.OrdinalIgnoreCase))
            return WallpaperSceneReader.ReadBytes(asset);

        using var input = File.OpenRead(asset.FilePath);
        if (input.Length is 0 or > SkinPackageReader.MaxSingleFileBytes)
            throw new InvalidDataException(AppLocalization.Get("背景素材为空或超过单文件大小上限（32 MB）。"));
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    // A fast change check for the catalog. Opening a project must not hash gigabytes of video.
    private static string Fingerprint(string manifest, string path)
    {
        var a = new FileInfo(manifest);
        var b = new FileInfo(path);
        return FormattableString.Invariant($"{a.Length}-{a.LastWriteTimeUtc.Ticks}-{b.Length}-{b.LastWriteTimeUtc.Ticks}");
    }

    public static bool HasChanged(SkinSource source, CancellationToken cancellationToken = default)
    {
        if (source.Project is not { } project) return false;
        if (source.Composition is not null)
            return WallpaperScanner.GetSafeAssetPath(project, "project.json") is null ||
                   ProjectFingerprint(project, includeContent: false, cancellationToken).Stamp != source.SourceFingerprint;
        var asset = WallpaperScanner.GetSafeAssetPath(project, source.AssetPath);
        return asset is null || Fingerprint(project.ProjectPath, asset) != source.SourceFingerprint;
    }

    public static (SkinDraft Draft, SkinSource Source) Create(
        WallpaperProject project, WallpaperAsset asset, byte[] bytes, string fileName, SkinAppearance appearance,
        bool transcoded, byte[]? soundtrack = null)
    {
        var path = CheckedPath(project, asset.FilePath);
        var (draft, id) = CreateDraft(project, bytes, fileName, appearance, soundtrack);
        var mode = asset.IsCover ? "cover" : transcoded ? "transcode" :
            project.Type == "scene" ? "static" : project.Type == "web" ? "web" : "direct";
        var source = new SkinSource(id, SkinSourceKind.WallpaperEngine, project, mode,
            Fingerprint(project.ProjectPath, path), 1, Path.GetRelativePath(Path.GetDirectoryName(project.ProjectPath)!, path), asset.Entry);
        return (draft, source);
    }

    private static (SkinDraft Draft, string Id) CreateDraft(
        WallpaperProject project, byte[] bytes, string fileName, SkinAppearance appearance, byte[]? soundtrack)
    {
        var title = string.Concat(project.Title.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (title.Length > 120) title = title[..(char.IsHighSurrogate(title[119]) ? 119 : 120)].TrimEnd();
        var id = $"we-{Guid.NewGuid():N}";
        var draft = SkinCreation.Create(id, title, appearance);
        if (project.Author is not null) draft.Manifest["author"] = project.Author;
        if (project.SchemeColor is not null) draft.Manifest["tokens"]!["color.accent"] = project.SchemeColor;
        draft.SetBackgroundImage(bytes, "background" + Path.GetExtension(fileName), soundtrack);
        draft.Manifest["background"]!["fit"] = "cover";
        _ = draft.BuildPackage();
        return (draft, id);
    }

    public static void ReplaceBackground(SkinDraft draft, SkinPackage replacement)
    {
        var original = draft.Manifest["background"]?["image"]?.GetValue<string>();
        replacement.Files.TryGetValue(replacement.ImagePath + SkinDraft.VideoAudioSuffix, out var soundtrack);
        draft.SetBackgroundImage(replacement.ImageBytes!, Path.GetFileName(replacement.ImagePath!), soundtrack);
        if (SkinPackageReader.IsSupportedVideoPath(replacement.ImagePath) &&
            replacement.Files.TryGetValue(replacement.ImagePath + SkinDraft.VideoCoverSuffix, out var cover))
            draft.SetVideoCover(cover);
        if (original is null) return;
        var current = draft.Manifest["background"]!["image"]!.GetValue<string>();
        if (current == original) return;
        draft.TrackReplacedImage(original);
        // Keep custom backgrounds. Only aliases of the shared image follow its replacement.
        foreach (var key in new[] { "variants", "scenes" })
        {
            if (draft.Manifest[key] is not JsonObject patches) continue;
            foreach (var (_, patch) in patches)
            {
                if (patch?["background"] is JsonObject bg &&
                    string.Equals(bg["image"]?.GetValue<string>(), original, StringComparison.OrdinalIgnoreCase))
                    bg["image"] = current;
            }
        }
    }
}
