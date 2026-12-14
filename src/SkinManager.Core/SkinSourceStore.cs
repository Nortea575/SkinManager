using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkinManager.Core;

[JsonConverter(typeof(JsonStringEnumConverter<SkinSourceKind>))]
public enum SkinSourceKind { Local, Created, Imported, Market, WallpaperEngine }

public sealed record SkinSource(
    string SkinId, SkinSourceKind Kind, WallpaperProject? Project = null, string? ConversionMode = null,
    string? SourceFingerprint = null, int ConversionVersion = 0, string? AssetPath = null, string? AssetEntry = null,
    WallpaperVideoOptions? VideoOptions = null, WallpaperComposition? Composition = null);

public sealed class SkinSourceStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly string _path;
    private Dictionary<string, SkinSource> _sources = new(StringComparer.OrdinalIgnoreCase);

    public SkinSourceStore(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, ".skin-sources.json");
        if (!File.Exists(_path)) return;

        using var stream = File.OpenRead(_path);
        try
        {
            var items = JsonSerializer.Deserialize<SkinSource[]>(stream, Options) ?? throw new JsonException();
            foreach (var source in items)
            {
                if (source is null || string.IsNullOrWhiteSpace(source.SkinId) ||
                    !Enum.IsDefined(source.Kind) || !_sources.TryAdd(source.SkinId, source)) throw new JsonException();
                if (source.Kind == SkinSourceKind.WallpaperEngine &&
                    (source.Project is not { } p || !WallpaperScanner.IsLocalPath(p.ProjectPath) ||
                     !Path.GetFileName(p.ProjectPath).Equals("project.json", StringComparison.OrdinalIgnoreCase) ||
                     p.Id != WallpaperScanner.ProjectId(p.ProjectPath))) throw new JsonException();
                if (source.Composition is { } composition &&
                    (source.Kind != SkinSourceKind.WallpaperEngine || source.ConversionMode != composition.Mode ||
                     !composition.IsValid(source.Project!.Type))) throw new JsonException();
            }
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(AppLocalization.Get("无法读取皮肤来源记录。"), error);
        }
    }

    public SkinSource? Find(string skinId) => _sources.GetValueOrDefault(skinId);

    public SkinSource? FindByProject(string projectId) =>
        _sources.Values.FirstOrDefault(source => source.Project?.Id == projectId);

    public void Set(SkinSource source)
    {
        var next = new Dictionary<string, SkinSource>(_sources, StringComparer.OrdinalIgnoreCase)
        {
            [source.SkinId] = source
        };
        Save(next);
    }

    public void Remove(string skinId)
    {
        if (!_sources.ContainsKey(skinId)) return;
        var next = new Dictionary<string, SkinSource>(_sources, StringComparer.OrdinalIgnoreCase);
        next.Remove(skinId);
        Save(next);
    }

    private void Save(Dictionary<string, SkinSource> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next.Values, Options));
            File.Move(temp, _path, true);
            _sources = next;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
