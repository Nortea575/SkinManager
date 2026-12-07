using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkinManager.Core;

namespace SkinManager.Market;

public sealed partial class SkinMarketClient
{
    private const string FormToken = "__RequestVerificationToken";
    private const string FormCookie = "__Host-Ancimen.Form";
    private const int MaxFormBytes = 4 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string RequestLanguage => AppLocalization.LanguageCode == "en" ? "en" : "zh-CN";

    private static HttpRequestMessage NewRequest(HttpMethod method, Uri uri, string? session, bool html = false)
    {
        var request = new HttpRequestMessage(method, uri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(html ? "text/html" : "application/json"));
        request.Headers.AcceptLanguage.ParseAdd(RequestLanguage);
        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", session);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        }
        return request;
    }

    private Task<HttpResponseMessage> SendNativeAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    private async Task<NativeForm> ReadFormAsync(string page, string action, AccountSession session, CancellationToken cancellationToken)
    {
        var uri = new Uri(SiteOrigin, page);
        using var request = NewRequest(HttpMethod.Get, uri, session.CookieHeader, html: true);
        using var response = await SendNativeAsync(request, cancellationToken).ConfigureAwait(false);
        var fields = await ReadFormFieldsAsync(response, uri, action, session, cancellationToken).ConfigureAwait(false);
        if (fields.TryGetValue(FormToken, out var token) && !string.IsNullOrWhiteSpace(token) &&
            response.Headers.TryGetValues("Set-Cookie", out var responseCookies))
        {
            var cookies = new CookieContainer();
            foreach (var cookie in responseCookies) cookies.SetCookies(uri, cookie);
            if (cookies.GetCookies(uri)[FormCookie] is { Secure: true } formCookie)
                return new NativeForm(session.CookieHeader + "; " + formCookie.Name + "=" + formCookie.Value, token, fields);
        }

        throw new InvalidDataException(AppLocalization.Get("市场页面没有返回有效的表单验证信息。"));
    }

    private async Task<Dictionary<string, string>> ReadFormFieldsAsync(HttpResponseMessage response, Uri uri, string action,
        AccountSession session, CancellationToken cancellationToken)
    {
        await EnsureNativeSuccessAsync(response, session, cancellationToken).ConfigureAwait(false);
        var html = StrictUtf8.GetString(await ReadBoundedAsync(response, MaxFormBytes, cancellationToken).ConfigureAwait(false));

        foreach (Match match in FormMarkup().Matches(html))
        {
            var attributes = HtmlAttributes(match.Groups["attributes"].Value);
            if (!attributes.TryGetValue("method", out var method) || !method.Equals("post", StringComparison.OrdinalIgnoreCase) ||
                !attributes.TryGetValue("action", out var formAction) ||
                !Uri.TryCreate(uri, formAction, out var target) || target != new Uri(SiteOrigin, action))
                continue;

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match input in InputMarkup().Matches(match.Groups["body"].Value))
            {
                var attributesOfInput = HtmlAttributes(input.Groups["attributes"].Value);
                if (attributesOfInput.TryGetValue("type", out var type) && type.Equals("hidden", StringComparison.OrdinalIgnoreCase) &&
                    attributesOfInput.TryGetValue("name", out var name) && attributesOfInput.TryGetValue("value", out var value))
                    fields[name] = value;
            }

            return fields;
        }

        // The public detail page also returns 200 when the visitor's login has expired.
        if (await ReadSessionDisplayNameAsync(session.CookieHeader, cancellationToken).ConfigureAwait(false) is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InvalidateSession(session);
            throw new SkinMarketReauthenticationException(HttpStatusCode.Unauthorized);
        }
        throw new InvalidDataException(AppLocalization.Get("市场页面没有返回有效的表单验证信息。"));
    }

    private static Dictionary<string, string> HtmlAttributes(string source)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in HtmlAttribute().Matches(source))
            attributes[match.Groups["name"].Value] = WebUtility.HtmlDecode(match.Groups["value"].Value);
        return attributes;
    }

    private async Task<JsonDocument> SendCommunityMutationAsync(string slug, string operation, object payload,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        using var timeout = CreateOperationCancellation(cancellationToken);
        var page = $"/market/{slug}";
        var form = await ReadFormAsync(page, $"{page}/{operation}", session, timeout.Token).ConfigureAwait(false);
        using var request = NewRequest(HttpMethod.Post, new Uri(SiteOrigin, $"/api/v1/skins/{slug}/{operation}"), form.CookieHeader);
        request.Headers.Add("RequestVerificationToken", form.Token);
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await SendNativeAsync(request, timeout.Token).ConfigureAwait(false);
        return await ReadCommunityJsonAsync(response, session, timeout.Token).ConfigureAwait(false);
    }

    private static MultipartFormDataContent BuildNativePost(NativeForm form)
    {
        if (!form.Fields.TryGetValue("requestId", out var id) || !Guid.TryParse(id, out var parsed) || parsed == Guid.Empty)
            throw new InvalidDataException(AppLocalization.Get("市场页面没有返回有效的表单验证信息。"));

        var contents = new MultipartFormDataContent { HeaderEncodingSelector = static (_, _) => Encoding.UTF8 };
        contents.Add(new StringContent(form.Token, Encoding.UTF8), FormToken);
        contents.Add(new StringContent(id, Encoding.UTF8), "requestId");
        return contents;
    }

    private async Task<long> PostNativeFormAsync(string endpoint, string receiptPrefix, MultipartFormDataContent contents,
        NativeForm form, AccountSession session, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Post, new Uri(SiteOrigin, endpoint), form.CookieHeader, html: true);
        request.Content = contents;
        using var reply = await SendNativeAsync(request, cancellationToken).ConfigureAwait(false);
        if (RedirectTarget(reply) is { } target && target.AbsolutePath.StartsWith(receiptPrefix, StringComparison.Ordinal) &&
            long.TryParse(target.AbsolutePath.AsSpan(receiptPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            return id;

        await EnsureNativeSuccessAsync(reply, session, cancellationToken).ConfigureAwait(false);
        throw new InvalidDataException(AppLocalization.Get("市场没有返回有效的提交确认。"));
    }

    private async Task<JsonDocument> ReadCommunityJsonAsync(HttpResponseMessage response, AccountSession? session,
        CancellationToken cancellationToken)
    {
        await EnsureNativeSuccessAsync(response, session, cancellationToken).ConfigureAwait(false);
        var body = await ReadBoundedAsync(response, MaxCommunityResponseBytes, cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 24 });
    }

    private async Task EnsureNativeSuccessAsync(HttpResponseMessage response, AccountSession? session, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        if (session is not null && SessionRejected(response))
        {
            cancellationToken.ThrowIfCancellationRequested();
            InvalidateSession(session);
            throw new SkinMarketReauthenticationException(HttpStatusCode.Unauthorized);
        }

        var body = await ReadBoundedAsync(response, MaxCommunityResponseBytes, cancellationToken).ConfigureAwait(false);
        throw CreateHttpException(response.StatusCode, body);
    }

    private static bool SessionRejected(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Unauthorized || RedirectTarget(response)?.AbsolutePath == "/account/login";

    private static Uri? RedirectTarget(HttpResponseMessage response)
    {
        var location = response.Headers.Location;
        if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.SeeOther) || location is null)
            return null;
        return ValidateSameOrigin(location.OriginalString, "页面");
    }

    private static HttpRequestException CreateHttpException(HttpStatusCode status, byte[] body)
    {
        if (status == HttpStatusCode.Unauthorized)
            return new SkinMarketReauthenticationException(status);

        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 12 });
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                message = CommunityOptionalString(document.RootElement, "message", 500);
        }
        catch (JsonException)
        {
            // The native upload and feedback forms return their validation messages as HTML.
            var alert = AlertMarkup().Match(Encoding.UTF8.GetString(body));
            if (alert.Success)
            {
                var text = WebUtility.HtmlDecode(HtmlTag().Replace(alert.Groups["body"].Value, "")).Trim();
                if (text.Length is > 0 and <= 500) message = text;
            }
        }

        return new HttpRequestException(string.IsNullOrWhiteSpace(message)
            ? AppLocalization.Format("市场请求失败（HTTP {0}）。", (int)status)
            : AppLocalization.Format("市场请求失败（HTTP {0}）：{1}", (int)status, message), null, status);
    }

    private sealed record NativeForm(string CookieHeader, string Token, Dictionary<string, string> Fields);

    [GeneratedRegex("""<form\b(?<attributes>[^>]*)>(?<body>.*?)</form\s*>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex FormMarkup();

    [GeneratedRegex("""<input\b(?<attributes>[^>]*)>""", RegexOptions.IgnoreCase)]
    private static partial Regex InputMarkup();

    [GeneratedRegex("""(?<name>[\w-]+)\s*=\s*(?<quote>["'])(?<value>.*?)\k<quote>""", RegexOptions.Singleline)]
    private static partial Regex HtmlAttribute();

    [GeneratedRegex("""<(?<tag>p|div)\b[^>]*\brole\s*=\s*["']alert["'][^>]*>(?<body>.*?)</\k<tag>\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AlertMarkup();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();
}
