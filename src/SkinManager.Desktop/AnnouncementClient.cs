using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkinManager.Core;
using SkinManager.Market;

namespace SkinManager.Desktop;

internal sealed class AnnouncementClient(HttpClient httpClient)
{
    private static readonly Uri Endpoint = new(SkinMarketClient.SiteOrigin, "/api/v1/announcement");

    internal static AnnouncementClient Default { get; } = new(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        });

    internal async Task<SiteAnnouncement?> ReadAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.AcceptLanguage.ParseAdd(AppLocalization.LanguageCode == "en" ? "en" : "zh-CN");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<AnnouncementResponse>(cancellationToken);
        if (payload is null ||
            payload.Announcement is { } announcement &&
            (string.IsNullOrWhiteSpace(announcement.Title) || string.IsNullOrWhiteSpace(announcement.Body)))
        {
            throw new JsonException("Invalid announcement response.");
        }

        return payload.Announcement;
    }

    private sealed record AnnouncementResponse([property: JsonRequired] SiteAnnouncement? Announcement);
}

internal sealed record SiteAnnouncement(
    [property: JsonRequired] string Title,
    [property: JsonRequired] string Body,
    [property: JsonRequired] DateTimeOffset PublishedAt);
