using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal sealed record MarketPreviewSkin(string Name, string Appearance, IReadOnlyList<string>? AvailableAppearances);

internal sealed record MarketPreviewManifest(
    int FormatVersion,
    string BaseVersion,
    string RendererVersion,
    MarketPreviewSkin Skin,
    PreviewRuntimePackage Runtime)
{
    internal IReadOnlyList<string> Appearances => Skin.AvailableAppearances ?? ["light", "dark"];

    internal string? GetBackgroundPath(NativeSkinStylePayload style) =>
        style.Background?.ImageUrl is { } key ? Runtime.Images[key] : null;
}

internal sealed record MarketPreviewResource(string MediaType, byte[] Bytes);

internal sealed partial class MarketPreviewClient(HttpClient httpClient)
{
    private const int MaxManifestBytes = 1024 * 1024;
    private const int MaxImageBytes = 32 * 1024 * 1024;
    private const int MaxCacheBytes = 64 * 1024 * 1024;
    private const int MaxCacheEntries = 64;
    private static readonly TimeSpan ManifestLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ImageLifetime = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<Uri, CachedResource> _cache = [];
    private int _cacheBytes;

    internal static MarketPreviewClient Shared { get; } = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    }));

    internal async Task<MarketPreviewManifest?> ReadManifestAsync(string slug, CancellationToken cancellationToken)
    {
        var uri = PreviewUri(slug, $"preview.json?base={App.PreviewBaseVersion}");
        var resource = await ReadAsync(uri, MaxManifestBytes, ManifestLifetime, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return null;
        }

        if (resource.MediaType != "application/json")
        {
            throw new InvalidDataException("Invalid market preview manifest media type.");
        }

        var manifest = JsonSerializer.Deserialize<MarketPreviewManifest>(resource.Bytes, JsonOptions);
        if (manifest is not { FormatVersion: 1, Skin: { } skin, Runtime: { } runtime } ||
            (manifest.BaseVersion, manifest.RendererVersion) is not
                ((App.PreviewBaseVersion, "1.3.0") or (App.LegacyPreviewBaseVersion, "1.0.0" or "1.2.0")) ||
            string.IsNullOrWhiteSpace(skin.Name) ||
            skin.Appearance is not ("light" or "dark" or "system") ||
            runtime.Styles is null || runtime.Images is null)
        {
            throw new InvalidDataException("Unsupported market preview manifest.");
        }

        var modes = manifest.Appearances;
        if (modes.Count is < 1 or > 2 || modes.Distinct().Count() != modes.Count ||
            (skin.AvailableAppearances is not null && skin.Appearance != (modes.Count == 1 ? modes[0] : "system")))
        {
            throw new InvalidDataException("Invalid market preview appearances.");
        }

        foreach (var mode in modes)
        {
            if (mode is not ("light" or "dark") ||
                !runtime.Styles.TryGetValue(mode, out var styles) || styles is null)
            {
                throw new InvalidDataException("Missing market preview appearance.");
            }

            foreach (var scene in new[] { "home", "conversation" })
            {
                if (!styles.TryGetValue(scene, out var style) || style is not { Css: not null, FillOpacity: not null } ||
                    (style.Background?.ImageUrl is { } key &&
                     (!runtime.Images.TryGetValue(key, out var path) || path is null || !ImagePathPattern().IsMatch(path))))
                {
                    throw new InvalidDataException("Invalid market preview scene.");
                }
            }
        }

        return manifest;
    }

    internal async Task<MarketPreviewResource?> ReadImageAsync(
        string slug, string path, bool poster, CancellationToken cancellationToken, bool refresh = false)
    {
        if (!ImagePathPattern().IsMatch(path))
        {
            throw new ArgumentException("Invalid market preview image path.", nameof(path));
        }

        var uri = PreviewUri(slug, path + (poster ? "?display=poster" : "?display=1"));
        var resource = await ReadAsync(uri, MaxImageBytes, ImageLifetime, cancellationToken, refresh).ConfigureAwait(false);
        if (resource is null && !poster)
        {
            resource = await ReadAsync(PreviewUri(slug, path), MaxImageBytes, ImageLifetime, cancellationToken, refresh).ConfigureAwait(false);
        }

        if (resource is not null && resource.MediaType is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/avif"))
        {
            throw new InvalidDataException("Invalid market preview image media type.");
        }

        return resource;
    }

    private async Task<MarketPreviewResource?> ReadAsync(
        Uri uri, int maxBytes, TimeSpan cacheLifetime, CancellationToken cancellationToken, bool refresh = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_cache)
        {
            if (!refresh && _cache.TryGetValue(uri, out var cached))
            {
                if (cached.ExpiresAt > DateTimeOffset.UtcNow)
                {
                    return cached.Resource;
                }

                _cacheBytes -= cached.Resource?.Bytes.Length ?? 0;
                _cache.Remove(uri);
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Cache absent display variants briefly so revisiting a scene can reuse its original image.
            if (cacheLifetime == ImageLifetime)
            {
                Cache(uri, null, ManifestLifetime);
            }

            return null;
        }

        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        if (length > maxBytes)
        {
            throw new InvalidDataException("Market preview resource exceeds its size limit.");
        }

        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        byte[] bytes;
        if (length is long knownLength)
        {
            bytes = new byte[(int)knownLength];
            await stream.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
        }
        else
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + count > maxBytes)
                {
                    throw new InvalidDataException("Market preview resource exceeds its size limit.");
                }

                buffer.Write(chunk, 0, count);
            }

            bytes = buffer.ToArray();
        }

        if (bytes.Length == 0)
        {
            throw new InvalidDataException("Empty market preview resource.");
        }

        var resource = new MarketPreviewResource(response.Content.Headers.ContentType?.MediaType ?? "", bytes);
        Cache(uri, resource, cacheLifetime);
        return resource;
    }

    private void Cache(Uri uri, MarketPreviewResource? resource, TimeSpan lifetime)
    {
        lock (_cache)
        {
            if (_cache.Remove(uri, out var previous))
            {
                _cacheBytes -= previous.Resource?.Bytes.Length ?? 0;
            }

            var size = resource?.Bytes.Length ?? 0;
            while (_cacheBytes + size > MaxCacheBytes || _cache.Count >= MaxCacheEntries)
            {
                var earliest = _cache.MinBy(pair => pair.Value.ExpiresAt);
                _cacheBytes -= earliest.Value.Resource?.Bytes.Length ?? 0;
                _cache.Remove(earliest.Key);
            }

            _cache.Add(uri, new CachedResource(resource, DateTimeOffset.UtcNow + lifetime));
            _cacheBytes += size;
        }
    }

    private static Uri PreviewUri(string slug, string path)
    {
        if (!SlugPattern().IsMatch(slug))
        {
            throw new ArgumentException("Invalid market preview slug.", nameof(slug));
        }

        return new Uri(SkinMarketClient.SiteOrigin, $"market/{slug}/preview/{path}");
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"\Aimages/sha256-[0-9a-f]{64}\.(?:png|jpe?g|gif)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImagePathPattern();

    private sealed record CachedResource(MarketPreviewResource? Resource, DateTimeOffset ExpiresAt);
}
