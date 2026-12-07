using SkinManager.Core;

namespace SkinManager.Market;

public static class MarketLanguageUri
{
    public static Uri ForLogin(Uri uri) => ForMarketPage(uri);

    public static Uri ForMarketPage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Host != SkinMarketClient.SiteOrigin.Host ||
            uri.Port != SkinMarketClient.SiteOrigin.Port || uri.UserInfo.Length != 0 || uri.AbsolutePath.StartsWith("//", StringComparison.Ordinal))
        {
            return uri;
        }

        var language = AppLocalization.LanguageCode == "en" ? "en" : "zh";
        return new Uri(SkinMarketClient.SiteOrigin,
            $"/language/{language}?returnUrl={Uri.EscapeDataString(uri.PathAndQuery + uri.Fragment)}");
    }
}
