using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal static partial class DesktopMarketBridge
{
    internal const string DocumentScript = """
        if (window === window.top && location.origin === 'https://ancimen.top') {
            Object.defineProperty(window, 'skinManagerDesktop', { value: Object.freeze({ version: 1, installedStatus: true }) });
        }
        """;
    internal const string InstalledStatusAction = "installed-status";
    internal const string InstalledStatusChangedMessage = """{"version":1,"action":"installed-status-changed"}""";

    internal abstract record Request;
    internal sealed record SkinRequest(string Action, string Slug) : Request;
    internal sealed record InstalledStatusRequest(string RequestId, SkinVersion[] Items) : Request;
    internal sealed record SkinVersion(string Slug, string Version);

    internal static Request? ReadMessage(string source, string currentPage, string json)
    {
        if (json.Length > 8192 || !Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            !Uri.TryCreate(currentPage, UriKind.Absolute, out var currentUri) || uri != currentUri ||
            !TryReadMarketPage(uri, out var detailSlug))
            return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var value = document.RootElement;
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var versionNumber) || versionNumber != 1 ||
                ReadString(value, "action") is not { } action)
                return null;

            if (action == InstalledStatusAction && Encoding.UTF8.GetByteCount(json) <= 8192)
                return ReadInstalledStatus(value, detailSlug);

            if (json.Length <= 512 && action is ("install" or "preview") &&
                ReadString(value, "slug") is { } slug && SlugPattern().IsMatch(slug) &&
                (detailSlug is null || detailSlug == slug))
                return new SkinRequest(action, slug);

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool IsMarketPage(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && TryReadMarketPage(uri, out _);

    private static bool TryReadMarketPage(Uri uri, out string? detailSlug)
    {
        detailSlug = null;
        if (!MarketAccountNavigationPolicy.IsSameOrigin(uri, SkinMarketClient.SiteOrigin))
            return false;

        var path = uri.AbsolutePath;
        if (path == "/market")
            return true;

        const string detailPrefix = "/market/";
        if (!path.StartsWith(detailPrefix, StringComparison.Ordinal))
            return false;

        var slug = path[detailPrefix.Length..];
        if (!SlugPattern().IsMatch(slug) || slug.ToLowerInvariant() is "submit" or "submissions" or "feedback")
            return false;

        detailSlug = slug;
        return true;
    }

    private static InstalledStatusRequest? ReadInstalledStatus(JsonElement value, string? detailSlug)
    {
        if (ReadString(value, "requestId") is not { Length: 36 } requestId || !Guid.TryParseExact(requestId, "D", out _) ||
            !value.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array ||
            items.GetArrayLength() is < 1 or > 32 || (detailSlug is not null && items.GetArrayLength() != 1))
            return null;

        var versions = new SkinVersion[items.GetArrayLength()];
        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                ReadString(item, "slug") is not { } slug || !SlugPattern().IsMatch(slug) ||
                (detailSlug is not null && !detailSlug.Equals(slug, StringComparison.OrdinalIgnoreCase)) ||
                ReadString(item, "version") is not { Length: > 0 and <= 128 } version)
                return null;

            versions[index++] = new SkinVersion(slug, version);
        }

        return new InstalledStatusRequest(requestId, versions);
    }

    private static string? ReadString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();
}
