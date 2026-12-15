using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SkinManager.Core;

namespace SkinManager.Extensions;

public sealed record HarnessState(bool Connected, string? AppliedRevision, string? Revision,
    string? SkinId, double? Transparency, SkinAppearance Appearance, double Volume);

public sealed class HarnessBridge
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<SkinAppearance>(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _directory;
    private readonly string _manifest;
    private readonly string _media;
    private readonly SemaphoreSlim _writer = new(1, 1);

    public static string HomeDirectory
    {
        get
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var path = Environment.GetEnvironmentVariable("DSH_HOME")?.Trim();
            if (string.IsNullOrEmpty(path)) return Path.Combine(profile, ".dsh");
            if (path == "~") return profile;
            return path.StartsWith("~/") || path.StartsWith("~\\")
                ? Path.GetFullPath(path[2..], profile)
                : Path.GetFullPath(path);
        }
    }

    public HarnessBridge(string? homeDirectory = null)
    {
        _directory = Path.Combine(homeDirectory ?? HomeDirectory, "skinmanager");
        _manifest = Path.Combine(_directory, "current.json");
        _media = Path.Combine(_directory, "media");
    }

    private sealed record Selection(string? Revision, string? SkinId, double? Transparency, SkinAppearance Appearance, double Volume);
    private sealed record Receipt(string? Revision, long Timestamp);

    public HarnessState Inspect()
    {
        var selection = Read<Selection>(_manifest);
        var receipt = Read<Receipt>(Path.Combine(_directory, "status.json"));
        var connected = receipt is not null &&
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - receipt.Timestamp is >= 0 and <= 30_000;
        return new HarnessState(connected, connected ? receipt!.Revision : null, selection?.Revision,
            selection?.SkinId, selection?.Transparency, selection?.Appearance ?? SkinAppearance.System, selection?.Volume ?? 0);
    }

    private static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(stream, Json);
    }

    public Task<string> ApplyAsync(SkinPackage package, SkinAppearance appearance, double? transparency, double volume,
        CancellationToken token) => WriteAsync(() =>
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string Asset(string path)
        {
            if (names.TryGetValue(path, out var name)) return name;
            var bytes = package.Files[path];
            name = Convert.ToHexStringLower(SHA256.HashData(bytes)) + Path.GetExtension(path).ToLowerInvariant();
            names.Add(path, name);
            assets[name] = bytes;
            return name;
        }

        var styles = new Dictionary<string, Dictionary<string, object>>();
        foreach (var mode in new[] { SkinAppearance.Light, SkinAppearance.Dark })
        {
            var scenes = new Dictionary<string, object>();
            foreach (var scene in new[] { SkinScene.Home, SkinScene.Conversation })
            {
                token.ThrowIfCancellationRequested();
                var skin = SkinResolver.Resolve(package, mode, scene, (100 - transparency) / 100);
                var image = skin.Background?.ImagePath;
                var music = image + SkinDraft.VideoAudioSuffix;
                scenes[scene == SkinScene.Home ? "home" : "conversation"] = SceneStyle(skin,
                    image is null ? null : Asset(image),
                    SkinPackageReader.IsSupportedVideoPath(image) && package.Files.ContainsKey(music) ? Asset(music) : null);
            }
            styles.Add(mode == SkinAppearance.Light ? "light" : "dark", scenes);
        }

        var revision = Guid.NewGuid().ToString("N");
        var state = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, revision, skinId = package.Id, appearance = package.ResolveAppearance(appearance),
            transparency, volume, styles
        }, Json);
        if (assets.Count != 0) Directory.CreateDirectory(_media);
        foreach (var (name, bytes) in assets)
        {
            var path = Path.Combine(_media, name);
            if (!File.Exists(path)) Replace(path, bytes, token);
        }
        Replace(_manifest, state, token);
        PruneMedia(assets.Keys);
        return revision;
    }, token);

    // The offline preview owns its media layer and never writes to the desktop profile.
    public static string SerializePreviewStyle(ResolvedSkin skin) =>
        JsonSerializer.Serialize(SceneStyle(skin, null, null), Json);

    private static object SceneStyle(ResolvedSkin skin, string? image, string? audio) => new
    {
        tokens = Values(skin.Tokens),
        components = skin.Components.ToDictionary(pair => pair.Key, pair => new
        {
            properties = Values(pair.Value.Properties),
            states = pair.Value.States.ToDictionary(s => s.Key, s => Values(s.Value))
        }),
        panelOpacity = skin.PanelOpacityOverride,
        background = skin.Background is not { } bg ? null : new
        {
            bg.Color, bg.Fit, bg.FocusX, bg.FocusY, bg.Opacity, bg.OverlayColor, bg.OverlayOpacity, image, audio
        }
    };

    private static Dictionary<string, object> Values(IReadOnlyDictionary<string, SkinValue> values) =>
        values.ToDictionary(pair => pair.Key, pair =>
            (object?)pair.Value.Number ?? (object?)pair.Value.Shadow ?? pair.Value.Text!);

    public Task<string> SetVolumeAsync(double volume, CancellationToken token) => WriteAsync(() =>
    {
        var current = Read<JsonObject>(_manifest);
        if (current?["skinId"] is null) return string.Empty;
        var revision = Guid.NewGuid().ToString("N");
        current["volume"] = volume;
        current["revision"] = revision;
        Replace(_manifest, JsonSerializer.SerializeToUtf8Bytes(current, Json), token);
        return revision;
    }, token);

    public Task<string> RestoreAsync(CancellationToken token) => WriteAsync(() =>
    {
        var revision = Guid.NewGuid().ToString("N");
        Replace(_manifest, JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, revision, skinId = (string?)null }), token);
        PruneMedia([]);
        return revision;
    }, token);

    public Task ClearAsync(CancellationToken token) => WriteAsync(() =>
    {
        File.Delete(_manifest);
        File.Delete(Path.Combine(_directory, "status.json"));
        PruneMedia([]);
        DeleteIfEmpty(_media);
        DeleteIfEmpty(_directory);
        return string.Empty;
    }, token);

    internal static void DeleteIfEmpty(string directory)
    {
        if (!Directory.Exists(directory)) return;
        // Only delete empty directories. File replacement on Windows can briefly leave a .tmp entry.
        const int directoryNotEmpty = unchecked((int)0x80070091);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(directory);
                return;
            }
            catch (IOException error) when (error.HResult == directoryNotEmpty)
            {
                if (attempt == 3 || Directory.EnumerateFileSystemEntries(directory)
                    .Any(path => !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))) return;
                Thread.Sleep(20);
            }
        }
    }

    private async Task<string> WriteAsync(Func<string> write, CancellationToken token)
    {
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            return await Task.Run(write, token).ConfigureAwait(false);
        }
        finally
        {
            _writer.Release();
        }
    }

    private static void Replace(string path, byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void PruneMedia(ICollection<string> keep)
    {
        if (!Directory.Exists(_media)) return;
        foreach (var path in Directory.EnumerateFiles(_media))
        {
            var name = Path.GetFileName(path);
            if (keep.Contains(name)) continue;
            var hash = Path.GetFileNameWithoutExtension(name);
            if (hash.Length == 64 && hash.All(char.IsAsciiHexDigit) &&
                (SkinPackageReader.IsSupportedBackgroundPath(name) || name.EndsWith(".m4a", StringComparison.Ordinal)))
                File.Delete(path);
        }
    }
}
