using System.Text;
using System.Text.Json;
using static SkinManager.Core.WallpaperProjectFiles;

namespace SkinManager.Core;

public enum WallpaperSceneSource { Auto, Loose, Package }

public sealed record PreparedWallpaperScene(
    string ProjectPath,
    WallpaperSceneSource Source,
    int FileCount,
    int ObjectCount,
    int SoundLayers,
    int AutoPlayLayers,
    int MutedLayers)
{
    public IReadOnlyList<(long Offset, long Size, double Volume)> Soundtrack { get; init; } = [];
    public int SkippedSounds { get; init; }
}

public static partial class WallpaperSceneEntry
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static (string SceneName, string PackageName) GetEntryNames(WallpaperProject project)
    {
        var entry = string.IsNullOrWhiteSpace(project.EntryFile) ? "scene.json" : project.EntryFile.Replace('\\', '/');
        var packageEntry = entry.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase);
        if (project.Type != "scene" || !WallpaperPackageReader.IsRelative(entry) ||
            (packageEntry ? entry.Contains('/') : !entry.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) ||
            Names.Equals(entry, "project.json"))
            throw new InvalidDataException(AppLocalization.Get("无法定位有效的 Scene 场景入口。"));

        return packageEntry ? ("scene.json", entry) : (entry, "scene.pkg");
    }

    // Write a single input in a new job directory. Its owner keeps it alive through rendering.
    public static PreparedWallpaperScene Prepare(WallpaperProject project, string outputDirectory,
        CancellationToken cancellationToken = default, WallpaperSceneSource source = WallpaperSceneSource.Auto,
        bool includeAudio = false, string? hiddenLayers = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var manifestSource = WallpaperScanner.GetSafeAssetPath(project, Path.GetFileName(project.ProjectPath))
            ?? throw new InvalidDataException(AppLocalization.Get("无法定位原始壁纸项目，请重新扫描。"));
        using var manifest = File.OpenRead(manifestSource);
        project = WallpaperScanner.LoadProject(manifest.Name);
        var (sceneName, packageName) = GetEntryNames(project);
        var root = Path.GetDirectoryName(project.ProjectPath)!;

        var files = ListFiles(root, packageName, project.PreviewPath, cancellationToken);
        var pkgPath = WallpaperScanner.GetSafeAssetPath(project, packageName);
        var buffer = new byte[65536];
        using var archive = pkgPath is null || source == WallpaperSceneSource.Loose ? null : File.OpenRead(pkgPath);
        var index = archive is null ? null : WallpaperPackageReader.ReadIndex(archive, cancellationToken);
        var packageStart = archive?.Position;
        if (source == WallpaperSceneSource.Auto)
        {
            if (index is null) source = WallpaperSceneSource.Loose;
            else if (files.Count == 0) source = WallpaperSceneSource.Package;
            else
            {
                // A matching scene.json alone does not establish that its materials or scripts match.
                var other = new byte[buffer.Length];
                foreach (var (name, range) in index)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!files.TryGetValue(name, out var file)) throw Conflict(name);
                    using var input = file.OpenRead();
                    if (input.Length != range.Size) throw Conflict(name);
                    archive!.Position = range.Offset;
                    int count;
                    while ((count = input.Read(buffer)) != 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        archive.ReadExactly(other, 0, count);
                        if (!buffer.AsSpan(0, count).SequenceEqual(other.AsSpan(0, count))) throw Conflict(name);
                    }
                }

                // Keep additional resources, even editor descriptors that happen to look disposable.
                source = files.Count == index.Count ? WallpaperSceneSource.Package : WallpaperSceneSource.Loose;
            }
        }

        var packed = source == WallpaperSceneSource.Package;
        if (packed ? index is null || !index.ContainsKey(sceneName) : !files.ContainsKey(sceneName))
            throw new InvalidDataException(AppLocalization.Get("无法定位有效的 Scene 场景入口。"));

        // WE resolves a packaged scene through scene.json. Keep the original root name
        // available to project scripts and materials that may refer to it.
        var alias = !Names.Equals(sceneName, "scene.json");
        if (alias)
        {
            if (sceneName.Contains('/'))
                throw new InvalidDataException(AppLocalization.Get("子目录中的场景入口无法无损映射到单包根目录。"));
            if (packed ? index!.ContainsKey("scene.json") : !files.TryAdd("scene.json", files[sceneName]))
                throw new InvalidDataException(AppLocalization.Format("场景入口“{0}”与已有的 scene.json 冲突。", sceneName));
        }

        var scratch = CreateStagingDirectory(root, outputDirectory, out var target);
        try
        {
            var manifestPath = Path.Combine(scratch, "project.json");
            using (var output = new FileStream(manifestPath, FileMode.CreateNew, FileAccess.Write))
            {
                if (alias) WriteSceneManifest(manifest, output);
                else Copy(manifest, output, buffer, cancellationToken);
            }
            var packagePath = Path.Combine(scratch, packageName);
            using (var output = new FileStream(packagePath, FileMode.CreateNew, FileAccess.Write))
            {
                if (packed)
                {
                    if (alias)
                    {
                        // PKG offsets are relative to the end of the index. Adding one
                        // name for the same byte range preserves all other entries.
                        var (offset, size) = index![sceneName];
                        archive!.Position = 0;
                        archive.ReadExactly(buffer, 0, 12);
                        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
                        writer.Write(buffer, 0, 12);
                        writer.Write(index.Count + 1);
                        writer.Write("scene.json"u8.Length);
                        writer.Write("scene.json"u8);
                        writer.Write((uint)(offset - packageStart!.Value));
                        writer.Write((uint)size);
                        archive.Position = 16;
                    }
                    else archive!.Position = 0;
                    Copy(archive, output, buffer, cancellationToken);
                }
                else
                {
                    Pack(files, "scene.json", output, buffer, cancellationToken);
                }
            }

            if (!string.IsNullOrEmpty(hiddenLayers))
                HideLayers(packagePath, sceneName, hiddenLayers, cancellationToken);
            var result = Inspect(packagePath, "scene.json", manifestPath, source, cancellationToken, includeAudio);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(scratch, target);
            return result with { ProjectPath = Path.Combine(target, "project.json") };
        }
        catch
        {
            Directory.Delete(scratch, true);
            throw;
        }
    }

    private static void WriteSceneManifest(FileStream manifest, FileStream output)
    {
        var bytes = new byte[(int)manifest.Length];
        manifest.ReadExactly(bytes);
        var preamble = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var reader = new Utf8JsonReader(bytes.AsSpan(preamble));
        int start = -1, end = -1;
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                !Names.Equals(reader.GetString(), "file")) continue;
            if (start >= 0) throw new InvalidDataException(AppLocalization.Get("项目清单包含多个场景入口声明。"));
            reader.Read();
            start = preamble + (int)reader.TokenStartIndex;
            end = preamble + (int)reader.BytesConsumed;
        }
        output.Write(bytes.AsSpan(0, start));
        output.Write("\"scene.json\""u8);
        output.Write(bytes.AsSpan(end));
    }

    private static Dictionary<string, FileInfo> ListFiles(string root, string packageName, string? preview,
        CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, FileInfo>(Names);
        foreach (var (name, item) in Enumerate(root, cancellationToken))
        {
            if (item is not FileInfo file || Names.Equals(name, "project.json") || Names.Equals(name, packageName) ||
                Names.Equals(item.FullName, preview) || Names.Equals(item.Extension, ".dxs")) continue;
            if (Names.Equals(item.Name, "project.json") || !files.TryAdd(name, file))
                throw new InvalidDataException(AppLocalization.Format("场景资源路径不唯一或存在嵌套项目：{0}", name));
        }
        return files;
    }

    private static void Pack(Dictionary<string, FileInfo> files, string sceneName, FileStream output,
        byte[] buffer, CancellationToken cancellationToken)
    {
        var sorted = files.OrderBy(x => !Names.Equals(x.Key, sceneName)).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(8);
        writer.Write("PKGV0024"u8);
        writer.Write(sorted.Length);
        long offset = 0;
        foreach (var (name, file) in sorted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Encoding.UTF8.GetBytes(name);
            if (sorted.Length > 65536 || path.Length > 4096 || output.Position + path.Length + 12 > 16 * 1024 * 1024 ||
                file.Length > uint.MaxValue - offset)
                throw new InvalidDataException(AppLocalization.Get("场景资源超出单个 PKG 可保存的范围。"));
            writer.Write(path.Length);
            writer.Write(path);
            writer.Write((uint)offset);
            writer.Write((uint)file.Length);
            offset += file.Length;
        }

        foreach (var (_, file) in sorted)
        {
            using var input = file.OpenRead();
            if (input.Length != file.Length) throw new IOException(AppLocalization.Get("场景资源已变更，请重新扫描。"));
            Copy(input, output, buffer, cancellationToken);
        }
    }

    private static JsonElement ReadScene(FileStream package, (long Offset, long Size) scene)
    {
        if (scene.Size > 8 * 1024 * 1024) throw new InvalidDataException(AppLocalization.Get("场景描述文件过大。"));
        package.Position = scene.Offset;
        var bytes = new byte[(int)scene.Size];
        package.ReadExactly(bytes);
        var data = bytes.AsSpan().TrimEnd((byte)0);
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[Encoding.UTF8.Preamble.Length..];
        JsonElement root;
        try
        {
            root = JsonSerializer.Deserialize<JsonElement>(data);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(AppLocalization.Get("无法解析场景或材质的 JSON 描述。"), error);
        }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("objects", out var objects) ||
            objects.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(AppLocalization.Get("无法解析场景或材质的 JSON 描述。"));

        return root;
    }

    private static PreparedWallpaperScene Inspect(string packagePath, string sceneName, string projectPath,
        WallpaperSceneSource source, CancellationToken cancellationToken, bool includeAudio)
    {
        using var package = File.OpenRead(packagePath);
        var index = WallpaperPackageReader.ReadIndex(package, cancellationToken);
        var objects = ReadScene(package, index[sceneName]).GetProperty("objects");
        var sounds = 0;
        var autoPlay = 0;
        var muted = 0;
        var soundtrack = new List<(long, long, double)>();
        var skipped = 0;
        using var manifest = File.OpenRead(projectPath);
        using var project = JsonDocument.Parse(manifest);
        foreach (var layer in objects.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (layer.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(AppLocalization.Get("无法解析场景或材质的 JSON 描述。"));
            if (!layer.TryGetProperty("sound", out var sound)) continue;
            sounds++;
            if (!layer.TryGetProperty("startsilent", out var silent) || silent.ValueKind != JsonValueKind.True)
            {
                autoPlay++;
                if (includeAudio) AddSound(layer, sound);
                continue;
            }
            if (!layer.TryGetProperty("volume", out var volume)) continue;
            if (volume.ValueKind == JsonValueKind.Object)
            {
                if (!volume.TryGetProperty("value", out var fallback) || !IsZero(fallback) ||
                    !volume.TryGetProperty("user", out var user) || user.ValueKind != JsonValueKind.String ||
                    !project.RootElement.TryGetProperty("general", out var general) ||
                    !general.TryGetProperty("properties", out var properties) ||
                    !properties.TryGetProperty(user.GetString()!, out var property) ||
                    !property.TryGetProperty("value", out volume)) continue;
            }
            if (IsZero(volume)) muted++;
        }
        return new PreparedWallpaperScene(projectPath, source, index.Count, objects.GetArrayLength(), sounds, autoPlay, muted)
            { Soundtrack = soundtrack, SkippedSounds = skipped };

        void AddSound(JsonElement layer, JsonElement sound)
        {
            // Only deterministic looping layers can be reconstructed from their source files.
            if (Setting(layer, "visible").ValueKind == JsonValueKind.False ||
                Setting(layer, "startsilent").ValueKind == JsonValueKind.True) return;
            var level = Setting(layer, "volume");
            var gain = level.ValueKind == JsonValueKind.Number ? level.GetDouble() : 1;
            if (gain <= 0) return;
            var mode = Setting(layer, "playbackmode");
            if (sound.ValueKind == JsonValueKind.Array && sound.GetArrayLength() == 1) sound = sound[0];
            if (sound.ValueKind != JsonValueKind.String ||
                mode.ValueKind != JsonValueKind.Undefined && (mode.ValueKind != JsonValueKind.String || !mode.ValueEquals("loop")))
            {
                skipped++;
                return;
            }
            var path = sound.GetString()!.Replace('\\', '/');
            if (!index.TryGetValue(path, out var range) || range.Size == 0)
                throw new InvalidDataException(AppLocalization.Format("场景音频“{0}”缺失或为空，请选择本地配乐。", path));
            soundtrack.Add((range.Offset, range.Size, Math.Min(gain, 1)));
        }

        JsonElement Setting(JsonElement layer, string name)
        {
            if (!layer.TryGetProperty(name, out var setting) || setting.ValueKind != JsonValueKind.Object) return setting;
            if (setting.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.String &&
                project.RootElement.TryGetProperty("general", out var general) && general.ValueKind == JsonValueKind.Object &&
                general.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object &&
                props.TryGetProperty(user.GetString()!, out var property) && property.ValueKind == JsonValueKind.Object &&
                property.TryGetProperty("value", out var resolved)) return resolved;
            return setting.TryGetProperty("value", out var fallback) ? fallback : default;
        }

        static bool IsZero(JsonElement volume) => volume.ValueKind == JsonValueKind.Number && volume.GetDouble() == 0;
    }

    private static InvalidDataException Conflict(string path) =>
        new(AppLocalization.Format("散装资源与 PKG 中的“{0}”不一致，请明确选择使用散装目录或 PKG。", path));
}
