using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace SkinManager.Core;

[JsonConverter(typeof(JsonStringEnumConverter<WallpaperRenderEngine>))]
public enum WallpaperRenderEngine { Auto, Native, WebWallGL }

public sealed record WallpaperComposition(
    WallpaperRenderEngine Engine,
    [property: JsonConverter(typeof(JsonStringEnumConverter<WallpaperSceneSource>))] WallpaperSceneSource SceneSource,
    bool Video,
    WallpaperVideoOptions Clip,
    int WarmupMs = 1800,
    string? EngineVersion = null,
    string? ContentHash = null,
    string? Diagnostics = null,
    string? HiddenLayers = null)
{
    internal string Mode => Video ? "compose-video" : "compose-image";

    internal bool IsValid(string type) =>
        (HiddenLayers is null || type == "scene" && HiddenLayers.Length > 0) &&
        Engine is WallpaperRenderEngine.Native or WallpaperRenderEngine.WebWallGL &&
        !string.IsNullOrWhiteSpace(EngineVersion) && ContentHash is { Length: 64 } && ContentHash.All(char.IsAsciiHexDigit) &&
        (type == "scene" ? SceneSource is WallpaperSceneSource.Loose or WallpaperSceneSource.Package :
            type == "web" && SceneSource == WallpaperSceneSource.Auto) &&
        WarmupMs is >= 400 and <= 30000 && Clip is { StartSeconds: >= 0 and <= 3600, FrameRate: >= 1 and <= 120,
            MaxWidth: >= 2 and <= 3840, MaxHeight: >= 2 and <= 2160 } && ((Clip.MaxWidth | Clip.MaxHeight) & 1) == 0 &&
        Clip.HasValidAudioSource &&
        (Video ? Clip.DurationSeconds is > 0 and <= 600 : Clip.DurationSeconds == 0 && !Clip.IncludeAudio);
}

public static partial class WallpaperConverter
{
    public static string CompositionHash(WallpaperProject project, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var current = CompositionProject(project, WallpaperSceneSource.Auto);
        return ProjectFingerprint(current, includeContent: true, token).Content!;
    }

    public static string PrepareWeb(WallpaperProject project, string outputDirectory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var current = CompositionProject(project, WallpaperSceneSource.Auto);
        if (current.Type != "web") throw new InvalidDataException(AppLocalization.Get("请选择本地网页壁纸项目。"));
        var root = Path.GetDirectoryName(current.ProjectPath)!;
        var scratch = WallpaperProjectFiles.CreateStagingDirectory(root, outputDirectory, out var target);
        try
        {
            var buffer = new byte[65536];
            foreach (var (name, item) in WallpaperProjectFiles.Enumerate(root, token))
            {
                var path = Path.Combine(scratch, name);
                if (item is DirectoryInfo)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }

                using var input = File.OpenRead(item.FullName);
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                WallpaperProjectFiles.Copy(input, output, buffer, token);
            }

            var staged = WallpaperScanner.LoadProject(Path.Combine(scratch, "project.json"));
            if (staged.Type != "web" || staged.EntryFile != current.EntryFile ||
                WallpaperScanner.GetSafeAssetPath(staged, staged.EntryFile) is null) throw SourceChanged();
            token.ThrowIfCancellationRequested();
            Directory.Move(scratch, target);
            return Path.Combine(target, "project.json");
        }
        catch
        {
            Directory.Delete(scratch, true);
            throw;
        }
    }

    public static (SkinDraft Draft, SkinSource Source) CreateComposition(WallpaperProject project,
        WallpaperComposition composition, byte[] bytes, SkinAppearance appearance, CancellationToken cancellationToken = default,
        byte[]? soundtrack = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!composition.IsValid(project.Type))
            throw new InvalidDataException(AppLocalization.Get("请核对合成引擎和版本、入口、内容指纹、画布与时长设置。"));
        var current = CompositionProject(project, composition.SceneSource);
        if (composition.Clip.SeparateAudio != (soundtrack is not null))
            throw new InvalidDataException(AppLocalization.Get("合成视频的音轨与所选声音设置不符。"));
        var (draft, id) = CreateDraft(current, bytes, composition.Video ? "background.mp4" : "background.png", appearance, soundtrack);
        var (width, height) = composition.Video
            ? SkinPackageReader.ReadCompositionVideo(bytes, composition.Clip)
            : (BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
        if (width > composition.Clip.MaxWidth || height > composition.Clip.MaxHeight)
            throw new InvalidDataException(AppLocalization.Get("合成媒体尺寸超出了所选画布。"));

        var fingerprint = ProjectFingerprint(current, includeContent: true, cancellationToken);
        if (!string.Equals(composition.ContentHash, fingerprint.Content, StringComparison.OrdinalIgnoreCase))
            throw SourceChanged();
        var source = new SkinSource(id, SkinSourceKind.WallpaperEngine, current, composition.Mode,
            fingerprint.Stamp, 2, Composition: composition);
        return (draft, source);
    }

    private static WallpaperProject CompositionProject(WallpaperProject project, WallpaperSceneSource source)
    {
        var current = WallpaperScanner.LoadProject(project.ProjectPath);
        if (current.Id != project.Id || current.Type != project.Type || current.EntryFile != project.EntryFile) throw SourceChanged();
        if (current.Type == "web" && Path.GetExtension(current.EntryFile)?.ToLowerInvariant() is ".htm" or ".html" &&
            WallpaperScanner.GetSafeAssetPath(current, current.EntryFile) is not null) return current;

        if (current.Type == "scene")
        {
            var (scene, package) = WallpaperSceneEntry.GetEntryNames(current);
            if (source != WallpaperSceneSource.Package && WallpaperScanner.GetSafeAssetPath(current, scene) is not null)
                return current;
            if (source != WallpaperSceneSource.Loose && WallpaperScanner.GetSafeAssetPath(current, package) is not null)
                return current;
        }
        throw new InvalidDataException(AppLocalization.Get("合成需要有效的本地 Scene 或 Web 入口。"));
    }

    // Listing uses directory metadata only. Rendering and acceptance use the same content hash as stage.ps1.
    private static (string Stamp, string? Content) ProjectFingerprint(WallpaperProject project, bool includeContent,
        CancellationToken token)
    {
        var root = Path.GetDirectoryName(project.ProjectPath)!;
        using var stamp = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var tree = includeContent ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        using var hash = includeContent ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        var buffer = includeContent ? new byte[65536] : [];
        Span<byte> metadata = stackalloc byte[16];
        foreach (var (name, item) in WallpaperProjectFiles.Enumerate(root, token).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (item is not FileInfo file) continue;
            var key = Encoding.UTF8.GetBytes(name + "\0");
            BinaryPrimitives.WriteInt64LittleEndian(metadata, file.Length);
            BinaryPrimitives.WriteInt64LittleEndian(metadata[8..], file.LastWriteTimeUtc.Ticks);
            stamp.AppendData(key);
            stamp.AppendData(metadata);
            if (!includeContent) continue;
            using var stream = file.OpenRead();
            int count;
            while ((count = stream.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                hash!.AppendData(buffer, 0, count);
            }
            tree!.AppendData(key);
            tree.AppendData(hash!.GetHashAndReset());
        }
        token.ThrowIfCancellationRequested();
        return (Convert.ToHexStringLower(stamp.GetHashAndReset()),
            tree is null ? null : Convert.ToHexStringLower(tree.GetHashAndReset()));
    }

    private static InvalidDataException SourceChanged() =>
        new(AppLocalization.Get("原项目或依赖资源已变更，请重新预览后再转换。"));
}
