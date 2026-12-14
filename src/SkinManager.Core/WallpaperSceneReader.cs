using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

namespace SkinManager.Core;

public static class WallpaperSceneReader
{
    public static IReadOnlyList<WallpaperAsset> Find(WallpaperProject project, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = string.IsNullOrWhiteSpace(project.EntryFile) ? "scene.json" : project.EntryFile;
        if (!WallpaperPackageReader.IsRelative(file)) return [];
        var explicitPackage = file.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase);
        var sceneName = explicitPackage ? "scene.json" : file.Replace('\\', '/');
        var path = WallpaperScanner.GetSafeAssetPath(project, file);
        var package = explicitPackage ? path : path is null ? WallpaperScanner.GetSafeAssetPath(project, "scene.pkg") : null;
        if (explicitPackage && package is null) return [];

        using var archive = package is null ? null : File.OpenRead(package);
        var index = archive is null ? null : WallpaperPackageReader.ReadIndex(archive, cancellationToken);
        long jsonBudget = SkinPackageReader.MaxExpandedBytes;
        var scene = ReadJson(sceneName);
        var layers = Property(scene, "objects");
        if (layers.ValueKind != JsonValueKind.Array) return [];

        var projection = Property(Property(scene, "general"), "orthogonalprojection");
        var viewport = (Number(projection, "width"), Number(projection, "height"));
        var candidates = new List<(WallpaperAsset Asset, bool Visible, double Area)>();
        foreach (var layer in layers.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Text(Property(layer, "image")) is not { Length: > 0 } image || !WallpaperPackageReader.IsRelative(image)) continue;
            var model = ReadJson(image);
            var size = Pair(Property(layer, "size"), (Number(model, "width"), Number(model, "height")));
            var visible = Property(layer, "visible").ValueKind != JsonValueKind.False;
            if (IsPicture(image))
            {
                TryAdd(image);
                continue;
            }

            var material = ReadJson(Text(Property(model, "material")));
            var passes = Property(material, "passes");
            if (passes.ValueKind != JsonValueKind.Array) continue;
            foreach (var pass in passes.EnumerateArray())
            {
                // Texture 0 is the layer image. Subsequent slots hold masks, normals and effect inputs.
                var textures = Property(pass, "textures");
                if (textures.ValueKind != JsonValueKind.Array || textures.GetArrayLength() == 0 ||
                    Text(textures[0]) is not { Length: > 0 } texture || !WallpaperPackageReader.IsRelative(texture)) continue;

                texture = texture.Replace('\\', '/');
                if (!texture.StartsWith("materials/", StringComparison.OrdinalIgnoreCase)) texture = "materials/" + texture;
                if (IsPicture(texture)) texture = Path.ChangeExtension(texture, null)!;
                foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".gif", ".tex" })
                    if (TryAdd(texture + extension)) break;
            }

            bool TryAdd(string name)
            {
                if (Locate(name) is not { } resource) return false;
                var (asset, offset, length) = resource;
                if (length == 0 || string.Equals(asset.FilePath, project.PreviewPath, StringComparison.OrdinalIgnoreCase)) return false;
                var dimensions = size;
                using var local = archive is null ? File.OpenRead(asset.FilePath) : null;
                var source = archive ?? local!;
                source.Position = offset;
                if (name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
                {
                    var texture = WallpaperTextureReader.ReadHeader(source, length);
                    if (texture is null) return false;
                    asset = asset with { Name = Path.ChangeExtension(asset.Name, texture.Extension) };
                    if (dimensions.X <= 0 || dimensions.Y <= 0) dimensions = (texture.Width, texture.Height);
                }
                else
                {
                    // Some projects contain editor descriptors with .png names alongside real TEX files.
                    if (length is < 24 or > SkinPackageReader.MaxSingleFileBytes) return false;
                    Span<byte> header = stackalloc byte[24];
                    source.ReadExactly(header);
                    if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return false;
                        if (dimensions.X <= 0 || dimensions.Y <= 0)
                            dimensions = (BinaryPrimitives.ReadUInt32BigEndian(header[16..]), BinaryPrimitives.ReadUInt32BigEndian(header[20..]));
                    }
                    else if (name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!header.StartsWith("GIF8"u8)) return false;
                    }
                    else if (!header.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return false;
                }
                candidates.Add((asset, visible, Coverage(layer, dimensions, viewport)));
                return true;
            }
        }

        return candidates.OrderByDescending(item => item.Visible).ThenByDescending(item => item.Area)
            .Select(item => item.Asset).DistinctBy(asset => asset.Entry ?? asset.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();

        (WallpaperAsset Asset, long Offset, long Length)? Locate(string name)
        {
            name = name.Replace('\\', '/');
            var output = Path.GetFileName(name);
            if (index is not null)
                return index.TryGetValue(name, out var entry)
                    ? (new WallpaperAsset(output, package!, name), entry.Offset, entry.Size) : null;

            var fullPath = WallpaperScanner.GetSafeAssetPath(project, name);
            return fullPath is null ? null : (new WallpaperAsset(output, fullPath), 0, new FileInfo(fullPath).Length);
        }

        JsonElement ReadJson(string? name)
        {
            if (name is null || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                !WallpaperPackageReader.IsRelative(name) || Locate(name) is not { } resource) return default;

            var (asset, offset, length) = resource;
            if (length > 8 * 1024 * 1024 || (jsonBudget -= length) < 0)
                throw new InvalidDataException(AppLocalization.Get("场景描述文件过大。"));
            using var local = archive is null ? File.OpenRead(asset.FilePath) : null;
            var source = archive ?? local!;
            source.Position = offset;
            var bytes = new byte[(int)length];
            source.ReadExactly(bytes);
            var data = bytes.AsSpan().TrimEnd((byte)0);
            if (data.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) data = data[3..];
            try
            {
                return JsonSerializer.Deserialize<JsonElement>(data);
            }
            catch (JsonException cause)
            {
                throw new InvalidDataException(AppLocalization.Get("无法解析场景或材质的 JSON 描述。"), cause);
            }
        }
    }

    public static byte[] ReadBytes(WallpaperAsset asset)
    {
        using var stream = File.OpenRead(asset.FilePath);
        var sourceName = asset.Entry ?? asset.FilePath;
        var length = stream.Length;
        if (asset.Entry is not null)
        {
            var index = WallpaperPackageReader.ReadIndex(stream, CancellationToken.None);
            if (!index.TryGetValue(asset.Entry, out var entry))
                throw new InvalidDataException(AppLocalization.Get("场景包中的素材已变更，请重新扫描。"));
            stream.Position = entry.Offset;
            length = entry.Size;
        }

        if (sourceName.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
        {
            var texture = WallpaperTextureReader.ReadHeader(stream, length) ?? throw WallpaperTextureReader.InvalidTexture();
            return texture.ReadImage(stream);
        }
        if (!SkinPackageReader.IsSupportedImagePath(sourceName) || length is <= 0 or > SkinPackageReader.MaxSingleFileBytes)
            throw new InvalidDataException(AppLocalization.Get("场景图片类型无效或大小超过 32 MB。"));
        var result = new byte[(int)length];
        stream.ReadExactly(result);
        return result;
    }

    private static bool IsPicture(string path) =>
        SkinPackageReader.IsSupportedImagePath(path) || path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase);

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static double Number(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var n) && double.IsFinite(n) ? n : 0;

    private static string? Text(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object) element = Property(element, "value");
        if (element.ValueKind != JsonValueKind.String) return null;
        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException cause)
        {
            throw new InvalidDataException(AppLocalization.Get("无法解析场景或材质的 JSON 描述。"), cause);
        }
    }

    private static (double X, double Y) Pair(JsonElement value, (double X, double Y) fallback)
    {
        var parts = Text(value)?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: >= 2 } &&
               double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.IsFinite(x) &&
               double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && double.IsFinite(y)
            ? (x, y) : fallback;
    }

    private static double Coverage(JsonElement layer, (double X, double Y) size, (double Width, double Height) viewport)
    {
        var scale = Pair(Property(layer, "scale"), (1, 1));
        var origin = Pair(Property(layer, "origin"), (viewport.Width / 2, viewport.Height / 2));
        return Span(origin.X, Math.Abs(size.X * scale.X), viewport.Width) *
               Span(origin.Y, Math.Abs(size.Y * scale.Y), viewport.Height);

        static double Span(double center, double side, double limit) =>
            limit <= 0 ? side : Math.Max(0, Math.Min(limit, center + side / 2) - Math.Max(0, center - side / 2));
    }
}
