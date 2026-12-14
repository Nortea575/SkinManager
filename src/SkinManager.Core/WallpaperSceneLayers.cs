using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkinManager.Core;

public sealed record WallpaperSceneLayer(string Key, string Name, string Kind, bool Clock, bool Visible);

public static partial class WallpaperSceneEntry
{
    public static IReadOnlyList<WallpaperSceneLayer> ReadLayers(WallpaperProject project,
        WallpaperSceneSource source, CancellationToken token = default)
    {
        var (entry, package) = GetEntryNames(project);
        var loose = source == WallpaperSceneSource.Package ? null : WallpaperScanner.GetSafeAssetPath(project, entry);
        var packed = source == WallpaperSceneSource.Loose ? null : WallpaperScanner.GetSafeAssetPath(project, package);
        if (loose is null && packed is null)
            throw new InvalidDataException(AppLocalization.Get("无法定位有效的 Scene 场景入口。"));
        using var stream = File.OpenRead(loose ?? packed!);
        (long Offset, long Size) scene = (0, stream.Length);
        if (loose is null && !WallpaperPackageReader.ReadIndex(stream, token).TryGetValue(entry, out scene))
            throw new InvalidDataException(AppLocalization.Get("无法定位有效的 Scene 场景入口。"));
        if (loose is not null && packed is not null)
        {
            using var archive = File.OpenRead(packed);
            if (!WallpaperPackageReader.ReadIndex(archive, token).TryGetValue(entry, out var range) ||
                !JsonElement.DeepEquals(ReadScene(archive, range), ReadScene(stream, scene)))
                throw Conflict(entry);
        }

        var result = new List<WallpaperSceneLayer>();
        var keys = new HashSet<string>();
        foreach (var layer in ReadScene(stream, scene).GetProperty("objects").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var key = LayerKey(layer, result.Count);
            if (!keys.Add(key)) throw new InvalidDataException(AppLocalization.Get("图层 ID 重复，请检查场景文件。"));
            var name = layer.TryGetProperty("name", out var title) && title.ValueKind == JsonValueKind.String
                ? title.GetString() : null;
            var text = layer.TryGetProperty("text", out var value);
            var kind = text ? "文字" : layer.TryGetProperty("image", out _) ? "图像" :
                layer.TryGetProperty("particle", out _) ? "粒子" : layer.TryGetProperty("sound", out _) ? "声音" :
                layer.TryGetProperty("light", out _) ? "光源" : "对象";
            var hint = name + (text ? value.GetRawText() : "");
            var clock = hint.Contains("clock", StringComparison.OrdinalIgnoreCase) ||
                hint.Contains("getHours", StringComparison.OrdinalIgnoreCase) ||
                hint.Contains("getMinutes", StringComparison.OrdinalIgnoreCase) ||
                hint.Contains("时钟") || hint.Contains("時間") || hint.Contains("时间");
            var visible = !layer.TryGetProperty("visible", out var shown) || shown.ValueKind != JsonValueKind.False;
            result.Add(new(key, string.IsNullOrWhiteSpace(name) ? $"#{result.Count + 1}" : name,
                AppLocalization.Get(kind), clock, visible));
        }
        return result;
    }

    private static string LayerKey(JsonElement layer, int position)
    {
        if (layer.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(AppLocalization.Get("无法解析场景或材质的 JSON 描述。"));
        if (layer.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number))
            return number.ToString(CultureInfo.InvariantCulture);
        // A reordered or edited anonymous object must never hide its replacement.
        return $"@{position}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(layer.GetRawText())))[..16]}";
    }

    private static void HideLayers(string packagePath, string originalEntry, string selection, CancellationToken token)
    {
        // Both renderers receive this private PKG. Keep objects and IDs for scripts and parent links.
        using var file = new FileStream(packagePath, FileMode.Open, FileAccess.ReadWrite);
        var index = WallpaperPackageReader.ReadIndex(file, token);
        var start = file.Position;
        var scene = ReadScene(file, index["scene.json"]);
        var document = JsonNode.Parse(scene.GetRawText())!;
        var layers = document["objects"]!.AsArray();
        var pending = selection.Split(',').ToHashSet(StringComparer.Ordinal);
        var position = 0;
        var ids = new HashSet<string>();
        foreach (var layer in scene.GetProperty("objects").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var key = LayerKey(layer, position);
            if (!ids.Add(key)) throw new InvalidDataException(AppLocalization.Get("图层 ID 重复，请检查场景文件。"));
            if (pending.Remove(key))
            {
                var target = layers[position]!;
                target["visible"] = false;
                if (layer.TryGetProperty("sound", out _))
                {
                    target["startsilent"] = true;
                    target["volume"] = 0;
                }
            }
            position++;
        }
        if (pending.Count > 0)
            throw new InvalidDataException(AppLocalization.Get("原场景图层已变更，请重新选择要隐藏的图层。"));

        // Append the edited JSON and redirect its index entries, including the custom entry alias.
        // Other resources keep their original byte ranges and offsets.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        var offset = file.Length - start;
        if (offset + bytes.Length > uint.MaxValue || bytes.Length > 8 * 1024 * 1024)
            throw new InvalidDataException(AppLocalization.Get("场景资源超出单个 PKG 可保存的范围。"));
        file.Position = file.Length;
        file.Write(bytes);
        file.Position = 16;
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        for (var i = 0; i < index.Count; i++)
        {
            var name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())).Replace('\\', '/');
            if (Names.Equals(name, originalEntry) || Names.Equals(name, "scene.json"))
            {
                writer.Write((uint)offset);
                writer.Write((uint)bytes.Length);
            }
            else file.Position += 8;
        }
    }
}
