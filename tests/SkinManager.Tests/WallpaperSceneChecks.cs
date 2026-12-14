using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SkinManager.Core;

internal static class WallpaperSceneChecks
{
    public static void Run(string root)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, "scene-checks")).FullName;
        var manifest = Path.Combine(path, "project.json");
        File.WriteAllText(manifest, """{"type":"scene","file":"scene.json","preview":"cover.png"}""");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/NhEAAAAASUVORK5CYII=");
        var materials = Directory.CreateDirectory(Path.Combine(path, "materials")).FullName;
        File.WriteAllBytes(Path.Combine(path, "cover.png"), png);
        File.WriteAllBytes(Path.Combine(root, "outside.png"), png);
        File.WriteAllBytes(Path.Combine(path, "sprite.png"), png);
        File.WriteAllBytes(Path.Combine(materials, "base.png"), png);
        File.WriteAllBytes(Path.Combine(materials, "mask.png"), png);
        File.WriteAllText(Path.Combine(path, "model.json"), """{"material":"materials/layer.json"}""");
        File.WriteAllText(Path.Combine(materials, "layer.json"), """{"passes":[{"textures":["base","mask"]}]}""");
        var scene = Path.Combine(path, "scene.json");
        File.WriteAllText(scene, """
            {"general":{"orthogonalprojection":{"width":1920,"height":1080}},"objects":[
              {"image":"sprite.png","size":"128 128"},
              {"image":"model.json","size":"1920 1080","origin":"960 540 0"},
              {"image":"model.json","size":"50 50"},
              {"image":"../outside.png"},{"image":"cover.png"},{"image":"https://example.org/invalid.png"}]}
            """, Encoding.UTF8);

        var project = WallpaperScanner.LoadProject(manifest);
        var layers = WallpaperSceneReader.Find(project);
        Check(layers.Select(layer => layer.Name).SequenceEqual(["base.png", "sprite.png"]),
            "Visible area determines ordering. Deduplicate layers, exclude masks, previews and unsafe references.");
        Check(WallpaperSceneReader.ReadBytes(layers[0]).SequenceEqual(png), "Use original bytes for loose PNGs.");
        File.WriteAllText(scene, """{"objects":[{"image":"\uD800"}]}""");
        Invalid(() => WallpaperSceneReader.Find(project));
        try
        {
            WallpaperSceneReader.Find(project, new CancellationToken(true));
            throw new InvalidOperationException("Canceled scene selection ran.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken.IsCancellationRequested) { }

        var pkg = Path.Combine(path, "scene.pkg");
        project = project with { EntryFile = "scene.pkg" };
        File.WriteAllBytes(pkg, Package(
            ("scene.json", """{"objects":[{"image":"models/background.json"}]}"""u8.ToArray()),
            ("models/background.json", """{"material":"materials/layer.json"}"""u8.ToArray()),
            ("materials/layer.json", """{"passes":[{"textures":["base"]}]}"""u8.ToArray()),
            ("materials/base.tex", Texture(4, 0, png, embedded: 13))));
        var packed = WallpaperSceneReader.Find(project).Single();
        Check(packed.Entry == "materials/base.tex" && packed.Name == "base.png" &&
              packed.FilePath == pkg && WallpaperSceneReader.ReadBytes(packed).SequenceEqual(png),
            "Resolve model and texture from PKG and preserve embedded PNGs without unpacking.");
        Check(!Directory.Exists(Path.Combine(path, "models")), "PKG discovery does not create model files.");

        File.WriteAllBytes(pkg, Package(("../image.png", png)));
        Invalid(() => WallpaperSceneReader.Find(project));
        var corrupt = Package(("scene.json", "{}"u8.ToArray()));
        File.WriteAllBytes(pkg, corrupt[..^1]);
        Invalid(() => WallpaperSceneReader.Find(project));

        File.Delete(scene);
        File.WriteAllBytes(pkg, Package(("scene.json", """{"objects":[{"image":"layer.tex"}]}"""u8.ToArray()),
            ("layer.tex", Texture(2, 0, [0x44, 255, 0, 0, 255, 4, 0, 0x40, 0, 0, 255, 255],
                storageWidth: 4, uncompressed: 16))));
        var legacy = WallpaperSceneReader.Find(project with { EntryFile = "scene.json" }).Single();
        Check(FirstPixel(WallpaperSceneReader.ReadBytes(legacy)).SequenceEqual(new byte[] { 255, 0, 0, 255 }),
            "Find packed scene.json, expand overlapping LZ4 runs and crop the padded mip.");

        var texPath = Path.Combine(materials, "sample.tex");
        var texture = new WallpaperAsset("sample.png", texPath);
        File.WriteAllBytes(texPath, Texture(3, 7, [0, 248, 224, 7, 2, 0, 0, 0]));
        Check(FirstPixel(WallpaperSceneReader.ReadBytes(texture)).SequenceEqual(new byte[] { 170, 85, 0, 255 }),
            "BC1 palette interpolation produces RGBA.");
        File.WriteAllBytes(texPath, Texture(4, 4, [120, 50, 2, 0, 0, 0, 0, 0, 31, 0, 0, 0, 0, 0, 0, 0]));
        Check(FirstPixel(WallpaperSceneReader.ReadBytes(texture)).SequenceEqual(new byte[] { 0, 0, 255, 110 }),
            "BC3 color and alpha indices have independent palettes.");
        File.WriteAllBytes(texPath, Texture(3, 0, [0, 0, 0], uncompressed: 4));
        Invalid(() => WallpaperSceneReader.ReadBytes(texture));
        File.WriteAllBytes(texPath, Texture(3, 0, [0, 0, 0, 0], flags: 4));
        Invalid(() => WallpaperSceneReader.ReadBytes(texture));
        File.WriteAllBytes(texPath, Texture(3, 0, [0, 0, 0, 0], storageWidth: int.MaxValue));
        Invalid(() => WallpaperSceneReader.ReadBytes(texture));
    }

    private static byte[] Texture(int version, int format, byte[] data, int embedded = -1,
        int storageWidth = 1, int uncompressed = 0, int flags = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("TEXV0005\0TEXI0001\0"u8);
        foreach (var n in new[] { format, flags, storageWidth, 1, 1, 1, 0 }) writer.Write(n);
        writer.Write(Encoding.ASCII.GetBytes($"TEXB000{version}\0"));
        writer.Write(1);
        if (version >= 3) writer.Write(embedded);
        if (version == 4) writer.Write(0);
        foreach (var n in new[] { 1, storageWidth, 1, uncompressed > 0 ? 1 : 0, uncompressed, data.Length }) writer.Write(n);
        writer.Write(data);
        return stream.ToArray();
    }

    private static byte[] Package(params (string Name, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(8);
        writer.Write("PKGV0024"u8);
        writer.Write(files.Length);
        var offset = 0;
        foreach (var (name, bytes) in files)
        {
            var encoded = Encoding.UTF8.GetBytes(name);
            writer.Write(encoded.Length);
            writer.Write(encoded);
            writer.Write(offset);
            writer.Write(bytes.Length);
            offset += bytes.Length;
        }
        foreach (var (_, bytes) in files) writer.Write(bytes);
        return stream.ToArray();
    }

    private static byte[] FirstPixel(byte[] png)
    {
        SkinPackageReader.ValidateBackground("image.png", png, "scene");
        var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var data = new MemoryStream(png, 41, length);
        using var raw = new ZLibStream(data, CompressionMode.Decompress);
        Check(raw.ReadByte() == 0, "Expected unfiltered PNG row.");
        var rgba = new byte[4];
        raw.ReadExactly(rgba);
        Check(raw.ReadByte() == -1, "Only the visible pixel should be present.");
        return rgba;
    }

    private static void Invalid(Action run)
    {
        try { run(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Malformed scene data accepted.");
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException($"FAIL scene checks: {message}");
    }
}
