using System.Text.Json;
using System.Text.RegularExpressions;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal static partial class DesktopMarketBridge
{
    internal const string DocumentScript = """
        if (window === window.top && location.origin === 'https://ancimen.top') {
            Object.defineProperty(window, 'skinManagerDesktop', { value: Object.freeze({ version: 1 }) });
        }
        """;

    internal static bool TryReadMessage(string source, string currentPage, string json, out string action, out string slug)
    {
        action = slug = string.Empty;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            !Uri.TryCreate(currentPage, UriKind.Absolute, out var currentUri) || uri != currentUri ||
            !MarketAccountNavigationPolicy.IsSameOrigin(uri, SkinMarketClient.SiteOrigin) ||
            json.Length > 512)
            return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            var value = document.RootElement;
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var versionNumber) || versionNumber != 1 ||
                !value.TryGetProperty("action", out var actionValue) || actionValue.ValueKind != JsonValueKind.String ||
                actionValue.GetString() is not ("install" or "preview") ||
                !value.TryGetProperty("slug", out var slugValue) || slugValue.ValueKind != JsonValueKind.String ||
                slugValue.GetString() is not { } candidate || !SlugPattern().IsMatch(candidate))
                return false;

            if (uri.AbsolutePath != "/market" &&
                (uri.AbsolutePath != $"/market/{candidate}" || candidate is "submit" or "submissions" or "feedback"))
                return false;

            action = actionValue.GetString()!;
            slug = candidate;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();
}
