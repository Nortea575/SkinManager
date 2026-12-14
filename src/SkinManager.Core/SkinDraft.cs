using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkinManager.Core;

public sealed record SkinCatalogEntry(
    string Id,
    string Name,
    string Version,
    SkinAppearance Appearance,
    string? BackgroundImagePath,
    double? FocusX,
    double? FocusY)
{
    public string? Author { get; init; }
    public bool CanSubmitBackground { get; init; } = BackgroundImagePath is not null &&
        !SkinPackageReader.IsSupportedVideoPath(BackgroundImagePath);
}

public sealed class SkinDraft
{
    public const string VideoCoverSuffix = ".cover.jpg";
    public const string VideoAudioSuffix = ".audio.m4a";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, byte[]> _files;
    private readonly HashSet<string> _prunableFilePaths;

    private SkinDraft(JsonObject manifest, Dictionary<string, byte[]> files)
    {
        Manifest = manifest;
        _files = files;
        _prunableFilePaths = files.Keys.Where(SkinPackageReader.IsSupportedVideoPath).ToHashSet(PathComparer);
        foreach (var suffix in new[] { VideoCoverSuffix, VideoAudioSuffix })
            _prunableFilePaths.UnionWith(files.Keys.Where(path =>
                path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                _prunableFilePaths.Contains(path[..^suffix.Length])));
    }

    public JsonObject Manifest { get; private set; }

    public void RestoreManifest(JsonObject manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Manifest = (JsonObject)manifest.DeepClone();
    }

    public static SkinDraft CreateNew(string id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new SkinDraft(new JsonObject
        {
            ["formatVersion"] = 1,
            ["id"] = id,
            ["name"] = name,
            ["version"] = "1.0.0",
            ["appearance"] = "system"
        }, new Dictionary<string, byte[]>(PathComparer));
    }

    public static SkinDraft FromPackage(SkinPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!package.Files.TryGetValue("skin.json", out var manifestBytes))
        {
            throw new InvalidDataException(AppLocalization.Get("皮肤包缺少 skin.json。"));
        }

        var manifest = JsonNode.Parse(manifestBytes)?.AsObject()
            ?? throw new InvalidDataException(AppLocalization.Get("skin.json 根值必须是 JSON 对象。"));
        var files = package.Files
            .Where(pair => !pair.Key.Equals("skin.json", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair => pair.Key, pair => pair.Value, PathComparer);
        return new SkinDraft(manifest, files);
    }

    public void SetBackgroundImage(byte[] bytes, string originalName, byte[]? soundtrack = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalName);
        if (bytes.Length == 0 || bytes.Length > SkinPackageReader.MaxSingleFileBytes)
        {
            throw new InvalidDataException(AppLocalization.Get("背景素材为空或超过单文件大小上限（32 MB）。"));
        }

        var fileName = Path.GetFileName(originalName.Trim());
        if (fileName.Length == 0 || fileName.Any(char.IsControl) ||
            fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(':'))
        {
            throw new InvalidDataException(AppLocalization.Get("背景素材名称必须是单个包内文件名。"));
        }

        SkinPackageReader.ValidateBackground(fileName, bytes, fileName);
        if (soundtrack is not null && !SkinPackageReader.IsSupportedVideoPath(fileName))
            throw new InvalidDataException(AppLocalization.Get("独立音轨必须与包内同名视频一起保存。"));
        var extension = Path.GetExtension(fileName).ToLowerInvariant();

        // Reusing a video with different music must not alter another variant or the undo history.
        bool SameMedia(string path, byte[] content) => content.AsSpan().SequenceEqual(bytes) &&
            (_files.TryGetValue(path + VideoAudioSuffix, out var audio)
                ? soundtrack is not null && audio.AsSpan().SequenceEqual(soundtrack) : soundtrack is null);

        if (Manifest["background"] is JsonObject currentBackground &&
            currentBackground["image"] is JsonValue currentImage &&
            currentImage.TryGetValue<string>(out var currentPath) &&
            _files.TryGetValue(currentPath, out var currentBytes) && SameMedia(currentPath, currentBytes))
        {
            return;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var safeStem = new string(stem
            .Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-')
            .Take(64)
            .ToArray())
            .Trim('-', '_');
        if (safeStem.Length == 0)
        {
            safeStem = "background";
        }

        var resourcePath = _files
            .Where(pair => Path.GetExtension(pair.Key).Equals(extension, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(pair => SameMedia(pair.Key, pair.Value))
            .Key;
        if (resourcePath is null)
        {
            resourcePath = $"assets/{safeStem}-{Guid.NewGuid():N}{extension}";
            _files[resourcePath] = bytes.ToArray();
            _prunableFilePaths.Add(resourcePath);
            if (soundtrack is not null)
            {
                _files[resourcePath + VideoAudioSuffix] = soundtrack.ToArray();
                _prunableFilePaths.Add(resourcePath + VideoAudioSuffix);
            }
        }

        var background = Manifest["background"] as JsonObject;
        if (background is null)
        {
            background = new JsonObject();
            Manifest["background"] = background;
        }

        background["image"] = resourcePath;
    }

    public void SetVideoCover(byte[] jpeg)
    {
        var path = Manifest["background"]?["image"]?.GetValue<string>();
        if (!SkinPackageReader.IsSupportedVideoPath(path))
            throw new InvalidOperationException("A cover requires a video background.");
        var cover = path + VideoCoverSuffix;
        SkinPackageReader.ValidateBackground(cover, jpeg, cover);
        _files[cover] = jpeg.ToArray();
        _prunableFilePaths.Add(cover);
    }

    internal void TrackReplacedImage(string path) => _prunableFilePaths.Add(path);

    public void PruneUnreferencedResources(IEnumerable<JsonObject> retainedManifests)
    {
        ArgumentNullException.ThrowIfNull(retainedManifests);
        var referencedPaths = EnumerateReferencedImages(Manifest);
        foreach (var manifest in retainedManifests)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            referencedPaths.UnionWith(EnumerateReferencedImages(manifest));
        }

        foreach (var path in _prunableFilePaths.ToArray())
        {
            if (referencedPaths.Contains(path))
            {
                continue;
            }

            _prunableFilePaths.Remove(path);
            _files.Remove(path);
        }
    }

    public SkinPackage BuildPackage()
    {
        var referencedPaths = EnumerateReferencedImages(Manifest);
        var files = _files
            .Where(pair => !_prunableFilePaths.Contains(pair.Key) || referencedPaths.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, PathComparer);
        files["skin.json"] = JsonSerializer.SerializeToUtf8Bytes(Manifest);
        return SkinPackageReader.ReadFiles(files);
    }

    private static HashSet<string> EnumerateReferencedImages(JsonObject manifest)
    {
        var result = new HashSet<string>(PathComparer);
        AddImagePath(manifest["background"], result);
        foreach (var sectionName in new[] { "variants", "scenes" })
        {
            if (manifest[sectionName] is not JsonObject section)
            {
                continue;
            }

            foreach (var patch in section.Select(pair => pair.Value))
            {
                if (patch is JsonObject patchObject)
                {
                    AddImagePath(patchObject["background"], result);
                }
            }
        }

        return result;
    }

    private static void AddImagePath(JsonNode? backgroundNode, ISet<string> target)
    {
        if (backgroundNode is JsonObject background &&
            background["image"] is JsonValue imageValue &&
            imageValue.TryGetValue<string>(out var imagePath) &&
            !string.IsNullOrWhiteSpace(imagePath))
        {
            target.Add(imagePath);
            if (SkinPackageReader.IsSupportedVideoPath(imagePath))
            {
                target.Add(imagePath + VideoCoverSuffix);
                target.Add(imagePath + VideoAudioSuffix);
            }
        }
    }
}
