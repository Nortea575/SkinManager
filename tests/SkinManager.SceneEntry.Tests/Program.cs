using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkinManager.Core;

var test = Directory.CreateTempSubdirectory("SkinManager.SceneEntry.");
try
{
    var root = test.CreateSubdirectory("input").FullName;
    var path = Path.Combine(root, "project.json");
    var scene = Path.Combine(root, "scene.json");
    var texture = Path.Combine(root, "贴图.tex");
    var pkg = Path.Combine(root, "scene.pkg");
    var output = Path.Combine(test.FullName, "render");
    var rejected = Path.Combine(test.FullName, "rejected");
    File.WriteAllText(path, """
        {"type":"scene","file":"scene.json","general":{"properties":{"volume":{"value":0}}}}
        """);
    File.WriteAllText(scene, """
        {"objects":[{"image":"models/util/solidlayer.json"},
          {"sound":["a.mp3"],"volume":1},
          {"sound":["b.mp3"],"startsilent":true,"volume":{"user":"volume","value":0}},
          {"sound":["c.mp3"],"startsilent":true,"volume":1}]}
        """, Encoding.UTF8);
    File.WriteAllBytes(texture, [1, 2, 3]);
    File.WriteAllBytes(Path.Combine(root, "cache.DXS"), [4]);
    var project = WallpaperScanner.LoadProject(path);
    var initial = Fingerprint(root);
    var prepared = WallpaperSceneEntry.Prepare(project, output);
    Check(Fingerprint(root) == initial, "Scene preparation changed the source.");
    Check(prepared is { Source: WallpaperSceneSource.Loose, FileCount: 2, ObjectCount: 4,
        SoundLayers: 3, AutoPlayLayers: 1, MutedLayers: 1 }, "Unexpected input or audio classification.");
    Check(Directory.EnumerateFiles(output).Count() == 2 && File.ReadAllBytes(prepared.ProjectPath)
        .SequenceEqual(File.ReadAllBytes(path)), "Expected just the original manifest and one PKG.");
    var outputPkg = Path.Combine(output, "scene.pkg");
    using (var reader = new BinaryReader(File.OpenRead(outputPkg)))
    {
        Check(reader.ReadInt32() == 8 && Encoding.ASCII.GetString(reader.ReadBytes(8)) == "PKGV0024" &&
            reader.ReadInt32() == 2, "Invalid header or cache included.");
        var entries = new[] { "scene.json", "贴图.tex" };
        var offset = 0;
        foreach (var name in entries)
        {
            var length = (int)new FileInfo(Path.Combine(root, name)).Length;
            Check(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())) == name &&
                reader.ReadInt32() == offset && reader.ReadInt32() == length, "Invalid UTF-8 path or index range.");
            offset += length;
        }
        foreach (var name in entries)
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, name));
            Check(reader.ReadBytes(bytes.Length).SequenceEqual(bytes), "Repacking changed source bytes.");
        }
    }

    Reject<OperationCanceledException>(() => WallpaperSceneEntry.Prepare(project, rejected, new CancellationToken(true)));
    Reject<IOException>(() => WallpaperSceneEntry.Prepare(project, output));
    Reject<IOException>(() => WallpaperSceneEntry.Prepare(project, Path.Combine(root, "output")));
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected, source: WallpaperSceneSource.Package));

    File.Copy(outputPkg, pkg);
    var matching = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "matching"));
    Check(matching.Source == WallpaperSceneSource.Package, "A complete matching package should be reusable.");
    File.WriteAllBytes(texture, [3, 2, 1]);
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    var packed = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "package"), source: WallpaperSceneSource.Package);
    var loose = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "loose"), source: WallpaperSceneSource.Loose);
    Check(Fingerprint(Path.GetDirectoryName(packed.ProjectPath)!) == Fingerprint(output) &&
          Fingerprint(Path.GetDirectoryName(loose.ProjectPath)!) != Fingerprint(output), "The selected source was ignored.");
    File.Delete(texture);
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.WriteAllBytes(texture, [1, 2, 3]);
    File.WriteAllText(Path.Combine(root, "new.frag"), "new shader");
    var added = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "added"));
    Check(added is { Source: WallpaperSceneSource.Loose, FileCount: 3 }, "An extra shader was hidden behind a stale PKG.");

    File.WriteAllText(path, """{"type":"scene","file":"../scene.json"}""");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.WriteAllText(path, """{"type":"application","file":"scene.json"}""");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.Delete(pkg);
    const string customManifest = """{"type":"scene","file":"custom.json","general":{"file":"custom.json"}}""";
    File.WriteAllText(path, customManifest, Encoding.UTF8);
    var custom = Path.Combine(root, "custom.json");
    File.Move(scene, custom);
    var original = Fingerprint(root);
    var namedFolder = Path.Combine(test.FullName, "named");
    var named = WallpaperSceneEntry.Prepare(project, namedFolder);
    Check(named.ObjectCount == 4 && File.ReadAllText(named.ProjectPath) ==
          """{"type":"scene","file":"scene.json","general":{"file":"custom.json"}}""" &&
          File.ReadAllBytes(named.ProjectPath).AsSpan().StartsWith(Encoding.UTF8.Preamble) &&
          Fingerprint(root) == original, "Custom input changed or another file property was rewritten.");
    using (var reader = new BinaryReader(File.OpenRead(Path.Combine(namedFolder, "scene.pkg"))))
    {
        reader.BaseStream.Position = 12;
        var count = reader.ReadInt32();
        var ranges = new Dictionary<string, (int Offset, int Size)>();
        for (var i = 0; i < count; i++)
            ranges.Add(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())), (reader.ReadInt32(), reader.ReadInt32()));
        var start = reader.BaseStream.Position;
        foreach (var name in new[] { "scene.json", "custom.json" })
        {
            var range = ranges[name];
            reader.BaseStream.Position = start + range.Offset;
            Check(reader.ReadBytes(range.Size).SequenceEqual(File.ReadAllBytes(custom)), "Scene alias lost source bytes.");
        }
    }
    File.WriteAllText(scene, """{"objects":[]}""");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.Delete(scene);
    File.Copy(Path.Combine(namedFolder, "scene.pkg"), pkg);
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected, source: WallpaperSceneSource.Package));
    File.Delete(pkg);
    File.WriteAllText(path, """{"type":"scene","file":"scene.json","File":"custom.json"}""");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.WriteAllText(path, """{"type":"scene","file":"sub/custom.json"}""");
    var nested = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "sub")).FullName, "custom.json");
    File.Copy(custom, nested);
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.Delete(nested);

    File.Copy(outputPkg, pkg);
    using (var source = File.OpenWrite(pkg))
    {
        source.Position = 20;
        source.Write("other.json"u8);
    }
    File.WriteAllText(path, """{"type":"scene","file":"other.json"}""");
    var alias = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "packed-alias"),
        source: WallpaperSceneSource.Package);
    Check(alias is { FileCount: 3, ObjectCount: 4 } && WallpaperScanner.LoadProject(alias.ProjectPath).EntryFile == "scene.json",
        "An existing package did not preserve its custom scene when adding the alias.");
    var other = Path.Combine(root, "other.json");
    File.Move(custom, other);
    File.Delete(Path.Combine(root, "new.frag"));
    var matchedAlias = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "matched-alias"));
    Check(matchedAlias.Source == WallpaperSceneSource.Package &&
          Fingerprint(Path.GetDirectoryName(matchedAlias.ProjectPath)!) == Fingerprint(Path.GetDirectoryName(alias.ProjectPath)!),
        "Comparing loose files changed the package alias offset.");
    File.Move(other, custom);
    File.Delete(pkg);
    File.WriteAllText(path, customManifest);
    var before = Directory.GetDirectories(test.FullName).Length;
    File.WriteAllText(custom, """{"objects":false}""");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    File.WriteAllText(custom, "{");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected));
    Check(!Directory.Exists(rejected) && before == Directory.GetDirectories(test.FullName).Length,
        "A rejected input left a partial job directory.");
    File.WriteAllText(path, """
        {"type":"scene","file":"scene.json","general":{"properties":{"music":{"value":0.75}}}}
        """);
    File.WriteAllText(scene, """
        {"objects":[{"sound":["a.mp3"],"volume":{"user":"music","value":0.4},"playbackmode":"loop"},
                    {"sound":["b.ogg"],"volume":0.5},{"sound":["c.wav"],"startsilent":true},
                    {"sound":["d.wav"],"volume":0},{"sound":["voice.wav"],"playbackmode":"random"}]}
        """);
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(project, rejected, includeAudio: true));
    File.WriteAllBytes(Path.Combine(root, "a.mp3"), [1, 2, 3]);
    File.WriteAllBytes(Path.Combine(root, "b.ogg"), [4, 5]);
    var layers = WallpaperSceneEntry.Prepare(project, Path.Combine(test.FullName, "layers"), includeAudio: true);
    var packedAudio = WallpaperSceneEntry.Prepare(WallpaperScanner.LoadProject(layers.ProjectPath),
        Path.Combine(test.FullName, "packed-mix"), includeAudio: true);
    Check(layers.SkippedSounds == 1 && layers.Soundtrack.Count == 2 &&
          layers.Soundtrack[0] is { Size: 3, Volume: .75 } && layers.Soundtrack[1] is { Size: 2, Volume: .5 } &&
          layers.Soundtrack.SequenceEqual(packedAudio.Soundtrack), "Looping audio differs between PKG and loose input.");
    var clockRoot = test.CreateSubdirectory("clock").FullName;
    var clockProject = Path.Combine(clockRoot, "project.json");
    File.WriteAllText(clockProject, """{"type":"scene","file":"day.json","contentrating":"Everyone"}""");
    File.WriteAllText(Path.Combine(clockRoot, "day.json"), """
        {"objects":[{"id":7,"name":"Background","image":"base.png"},
                    {"id":510,"name":"Time","text":{"script":"return new Date().getHours();"},"visible":{"value":true}},
                    {"name":"Ambient","sound":["a.mp3"]}]}
        """);
    File.WriteAllBytes(Path.Combine(clockRoot, "a.mp3"), [1, 2, 3]);
    var clock = WallpaperScanner.LoadProject(clockProject);
    var choices = WallpaperSceneEntry.ReadLayers(clock, WallpaperSceneSource.Auto);
    Check(choices.Count == 3 && choices.Single(item => item.Clock).Key == "510",
        "Clock detection should inspect text scripts and keep stable source IDs.");
    var clockBefore = Fingerprint(clockRoot);
    var first = WallpaperSceneEntry.Prepare(clock, Path.Combine(test.FullName, "filtered-loose"),
        includeAudio: true, hiddenLayers: "510," + choices[2].Key);
    var filtered = WallpaperSceneEntry.ReadLayers(WallpaperScanner.LoadProject(first.ProjectPath), WallpaperSceneSource.Package);
    Check(!filtered[1].Visible && filtered[0].Visible && !filtered[2].Visible &&
        first.Soundtrack.Count == 0 && Fingerprint(clockRoot) == clockBefore,
        "Exclusions should apply to the loose scene copy and soundtrack, with untouched sources.");
    var clean = WallpaperSceneEntry.Prepare(clock, Path.Combine(test.FullName, "clean-clock"));
    var cleanRoot = Path.GetDirectoryName(clean.ProjectPath)!;
    var packedProject = WallpaperScanner.LoadProject(clean.ProjectPath);
    var cleanBefore = Fingerprint(cleanRoot);
    var second = WallpaperSceneEntry.Prepare(packedProject, Path.Combine(test.FullName, "filtered-pkg"),
        includeAudio: true, hiddenLayers: "510");
    var checkLayers = WallpaperSceneEntry.ReadLayers(WallpaperScanner.LoadProject(second.ProjectPath), WallpaperSceneSource.Auto);
    Check(!checkLayers[1].Visible && checkLayers[0].Visible && checkLayers[2].Visible &&
        second.Soundtrack.Count == 1 && Fingerprint(cleanRoot) == cleanBefore,
        "PKG selection changed the source or hid an unrelated object.");
    Reject<InvalidDataException>(() => WallpaperSceneEntry.Prepare(clock, rejected, hiddenLayers: "obsolete"));
    Console.WriteLine("Scene entry checks passed.");
}
finally
{
    test.Delete(true);
}

if (args is ["--stage", var input, var silent, var destination])
{
    var all = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllBytes(Path.Combine(input, "manifest.json")))!;
    var muted = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllBytes(Path.Combine(silent, "manifest.json")))!
        .ToDictionary(x => x.GetProperty("id").GetString()!);
    if (Path.Exists(destination)) throw new IOException("Choose a new staging directory.");
    foreach (var batch in new[] { "normalized", "controls" })
    {
        var rows = new List<object>();
        foreach (var record in all.Where(x => x.GetProperty("type").GetString() == "scene"))
        {
            var id = record.GetProperty("id").GetString()!;
            Check(id.Length == 3 && id[0] == 'S' && id[1..].All(char.IsAsciiDigit), "Unexpected fixture id.");
            if (batch == "controls" && id is not ("S12" or "S13" or "S15" or "S16")) continue;
            var sourceTreeSha256 = record.GetProperty("treeSha256").GetString();
            var src = Path.Combine(input, id);
            Check(Fingerprint(src) == sourceTreeSha256, $"Changed fixture {id}.");
            if (muted.TryGetValue(id, out var copy))
            {
                src = Path.Combine(silent, id);
                Check(copy.GetProperty("sourceTreeSha256").GetString() == sourceTreeSha256 &&
                    copy.GetProperty("treeSha256").GetString() == Fingerprint(src), $"Changed silent fixture {id}.");
            }
            var folder = Path.Combine(destination, batch, id);
            var original = WallpaperScanner.LoadProject(Path.Combine(src, "project.json"));
            var mode = batch == "controls" && id != "S13" ? WallpaperSceneSource.Package : WallpaperSceneSource.Auto;
            var result = WallpaperSceneEntry.Prepare(original, folder, source: mode);
            Check(result.ObjectCount == record.GetProperty("objects").GetInt32(), $"Lost objects in {id}.");
            Check(result.AutoPlayLayers == 0 && (!muted.ContainsKey(id) || result.MutedLayers == result.SoundLayers),
                $"Review the sound layers of {id}.");
            rows.Add(new
            {
                id, sourceTreeSha256, treeSha256 = Fingerprint(folder),
                sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(result.ProjectPath))),
                source = result.Source.ToString(), entries = result.FileCount, sounds = result.SoundLayers,
                autoPlays = result.AutoPlayLayers, muted = result.MutedLayers, objects = result.ObjectCount
            });
        }
        File.WriteAllText(Path.Combine(destination, batch, "manifest.json"),
            JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{batch} prepared {rows.Count} scene inputs.");
    }
}
else if (args.Length != 0) throw new ArgumentException("Expected --stage <input> <silent> <new-directory>.");

static void Check(bool value, string reason)
{
    if (!value) throw new InvalidOperationException(reason);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

static string Fingerprint(string root)
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var name in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).Order(StringComparer.Ordinal))
    {
        hash.AppendData(Encoding.UTF8.GetBytes(name + "\0"));
        using var file = File.OpenRead(Path.Combine(root, name));
        hash.AppendData(SHA256.HashData(file));
    }
    return Convert.ToHexStringLower(hash.GetHashAndReset());
}
