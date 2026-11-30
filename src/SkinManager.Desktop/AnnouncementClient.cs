using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkinManager.Desktop;

internal sealed class AnnouncementClient(HttpClient httpClient)
{
    private static readonly Uri Endpoint = new("https://blog.ancimen.top/?rest_route=%2Fskin-manager%2Fv1%2Fannouncement");

    internal static AnnouncementClient Default { get; } = new(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        });

    internal async Task<SiteAnnouncement?> ReadAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(Endpoint, cancellationToken);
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
