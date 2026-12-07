using System.Net;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SkinManager.Core;

namespace SkinManager.Market;

public sealed partial class SkinMarketClient
{
    private const int MaxCommunityResponseBytes = 1024 * 1024;
    private const int CommentsPerPage = 20;
    public const string AccountReturnPath = "/market?desktop=1";

    private readonly object _sessionLock = new();
    private AccountSession? _session;
    private int _sessionGeneration;

    internal event EventHandler? SessionInvalidated;

    public SkinMarketAccount? Account
    {
        get { lock (_sessionLock) return _session?.Account; }
    }

    public Uri LoginUri => MarketLanguageUri.ForLogin(new Uri(SiteOrigin,
        "/account/login?returnUrl=" + Uri.EscapeDataString(AccountReturnPath)));

    public Uri RegistrationUri => MarketLanguageUri.ForLogin(new Uri(SiteOrigin, "/account/register"));

    public Task<SkinMarketAccount?> RefreshAccountAsync(string? cookieHeader, CancellationToken cancellationToken = default) =>
        RefreshAccountAsync(() => cookieHeader, onVerified: null, cancellationToken);

    internal async Task<SkinMarketAccount?> RefreshAccountAsync(Func<string?> readCookieHeader, Action<string, bool>? onVerified,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        string? cookieHeader;
        int generation;
        lock (_sessionLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cookieHeader = readCookieHeader()?.Trim();
            generation = ++_sessionGeneration;
            if (string.IsNullOrEmpty(cookieHeader))
            {
                _session = null;
                return null;
            }
            if (cookieHeader.Length > 16 * 1024 || cookieHeader.Any(char.IsControl))
                throw new ArgumentException(AppLocalization.Get("市场账号 Cookie 格式无效。"), nameof(cookieHeader));
        }

        using var timeout = CreateOperationCancellation(cancellationToken);
        var displayName = await ReadSessionDisplayNameAsync(cookieHeader, timeout.Token).ConfigureAwait(false);

        lock (_sessionLock)
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (_sessionGeneration != generation) return _session?.Account;
            // Apply credential storage with the same generation check as the in-memory session.
            if (displayName is null)
            {
                if (_session?.CookieHeader == cookieHeader)
                    _session = null;
                onVerified?.Invoke(cookieHeader, false);
                return _session?.Account;
            }

            onVerified?.Invoke(cookieHeader, true);
            var sessionId = _session?.CookieHeader == cookieHeader ? _session.Account.SessionId : generation;
            _session = new AccountSession(cookieHeader, new SkinMarketAccount(sessionId, displayName, CanSubmit: true));
            return _session?.Account;
        }
    }

    private async Task<string?> ReadSessionDisplayNameAsync(string cookieHeader, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, new Uri(SiteOrigin, "/api/v1/session"), cookieHeader);
        using var reply = await SendNativeAsync(request, cancellationToken).ConfigureAwait(false);
        if (SessionRejected(reply)) return null;
        using var document = await ReadCommunityJsonAsync(reply, session: null, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        return RequiredBoolean(root, "authenticated") ? CommunityRequiredString(root, "displayName", 250) : null;
    }

    public void ClearAccount()
    {
        lock (_sessionLock)
        {
            _sessionGeneration++;
            _session = null;
        }
    }

    public async Task<SkinMarketCommentsPage> GetCommentsAsync(string skinId, int page = 1,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateSkinId(skinId);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        var endpoint = $"/api/v1/skins/{skinId}/comments?page={page.ToString(CultureInfo.InvariantCulture)}&per_page={CommentsPerPage}";
        using var timeout = CreateOperationCancellation(cancellationToken);
        using var request = NewRequest(HttpMethod.Get, new Uri(SiteOrigin, endpoint), session: null);
        using var reply = await SendNativeAsync(request, timeout.Token).ConfigureAwait(false);
        using var document = await ReadCommunityJsonAsync(reply, session: null, timeout.Token).ConfigureAwait(false);
        var root = document.RootElement;
        var comments = RequiredArray(root, "items").EnumerateArray().Select(ReadComment).ToArray();
        return new SkinMarketCommentsPage(comments, ReadPagination(root, page, CommentsPerPage, comments.Length));
    }

    public async Task<bool> GetLikeStateAsync(string skinId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateSkinId(skinId);
        var session = RequireSession();
        using var timeout = CreateOperationCancellation(cancellationToken);
        var uri = new Uri(SiteOrigin, $"/market/{skinId}");
        using var request = NewRequest(HttpMethod.Get, uri, session.CookieHeader, html: true);
        using var reply = await SendNativeAsync(request, timeout.Token).ConfigureAwait(false);
        var fields = await ReadFormFieldsAsync(reply, uri, $"/market/{skinId}/like", session, timeout.Token)
            .ConfigureAwait(false);
        if (!fields.TryGetValue("Liked", out var value) || !bool.TryParse(value, out var nextValue))
            throw new InvalidDataException(AppLocalization.Get("市场没有返回有效的点赞状态。"));
        return !nextValue;
    }

    public async Task<SkinMarketLikeResult> SetLikeAsync(string skinId, bool liked,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateSkinId(skinId);
        using var document = await SendCommunityMutationAsync(skinId, "like", new { liked }, cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;
        return new SkinMarketLikeResult(RequiredBoolean(root, "liked"), RequiredNonNegativeInt32(root, "likeCount"));
    }

    public async Task<SkinMarketCommentResult> CreateCommentAsync(string skinId, string content,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateSkinId(skinId);
        ArgumentNullException.ThrowIfNull(content);
        var normalized = content.Trim();
        if (normalized.Length == 0)
            throw new ArgumentException(AppLocalization.Get("评论内容不能为空。"), nameof(content));
        if (CountUnicodeCharacters(normalized) > 2000)
            throw new ArgumentException(AppLocalization.Get("评论内容不能超过 2000 个字符。"), nameof(content));

        using var document = await SendCommunityMutationAsync(skinId, "comments",
            new { content = normalized, requestId = Guid.NewGuid() }, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        return new SkinMarketCommentResult(ReadComment(RequiredObject(root, "comment")), RequiredBoolean(root, "pending"),
            CommunityRequiredString(root, "message", 200));
    }

    public Task<SkinMarketFeedbackResult> SubmitFeedbackAsync(string title, string message, string appVersion,
        CancellationToken cancellationToken = default) => SubmitFeedbackAsync(title, message, appVersion, null, cancellationToken);

    public async Task<SkinMarketFeedbackResult> SubmitFeedbackAsync(string title, string message, string appVersion,
        string? attachmentPath, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ValidateFeedbackField(title, SkinMarketFeedbackRules.MaxTitleCharacters, "反馈标题", nameof(title));
        ValidateFeedbackField(message, SkinMarketFeedbackRules.MaxMessageCharacters, "反馈内容", nameof(message));
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);
        var session = RequireSession();

        using var timeout = CreateOperationCancellation(cancellationToken, attachmentPath is null ? RequestTimeout : DownloadTimeout);
        var form = await ReadFormAsync("/market/feedback", "/market/feedback", session, timeout.Token).ConfigureAwait(false);
        using var contents = BuildNativePost(form);
        contents.Add(new StringContent(title.Trim(), Encoding.UTF8), "title");
        contents.Add(new StringContent(message.Trim(), Encoding.UTF8), "message");
        if (attachmentPath is not null)
        {
            var path = Path.GetFullPath(attachmentPath);
            var fileName = Path.GetFileName(path);
            var mediaType = SkinMarketFeedbackRules.ValidateAttachment(fileName, new FileInfo(path).Length);
            var attachment = new StreamContent(File.OpenRead(path));
            attachment.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            contents.Add(attachment, "attachment", fileName);
        }

        await PostNativeFormAsync("/market/feedback", "/market/feedback/", contents, form, session, timeout.Token).ConfigureAwait(false);
        return new SkinMarketFeedbackResult(AppLocalization.Get("反馈发送成功。"));
    }

    public async Task<SkinMarketSubmissionResult> SubmitSkinAsync(SkinMarketSubmissionDraft draft,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(draft);
        var session = RequireSession();
        ValidateSubmissionFields(draft);

        var packagePath = Path.GetFullPath(draft.PackagePath);
        var info = new FileInfo(packagePath);
        if (!info.Exists || info.Length is <= 0 or > MaxDownloadBytes)
            throw new InvalidDataException(AppLocalization.Get("ZIP 文件必须存在且大小在 1 字节到 64 MB 之间。"));

        using var timeout = CreateOperationCancellation(cancellationToken, DownloadTimeout);
        var packageBytes = await File.ReadAllBytesAsync(packagePath, timeout.Token).ConfigureAwait(false);
        var package = SkinPackageReader.ReadZipBytes(packageBytes);
        var minimumVersion = MinimumManagerVersionForPackage(draft.MinimumManagerVersion,
            package.Files.Keys, package.Definition.FormatVersion);
        if (!HasSubmissionBackground(package))
            throw new InvalidDataException(AppLocalization.Get("市场投稿要求皮肤包含可用的背景图片。"));

        var form = await ReadFormAsync("/market/submit", "/market/submit", session, timeout.Token).ConfigureAwait(false);
        using var contents = BuildNativePost(form);
        var upload = new ByteArrayContent(packageBytes);
        upload.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        contents.Add(upload, "package", Path.GetFileName(packagePath));
        contents.Add(new StringContent(draft.Description, Encoding.UTF8), "description");
        contents.Add(new StringContent(draft.Author, Encoding.UTF8), "author");
        contents.Add(new StringContent(draft.LicenseNotes, Encoding.UTF8), "licenseNotes");
        contents.Add(new StringContent(minimumVersion, Encoding.UTF8), "minimumManagerVersion");
        contents.Add(new StringContent(string.Join(", ", draft.Tags), Encoding.UTF8), "tags");

        var id = await PostNativeFormAsync("/market/submit", "/market/submissions/", contents, form, session, timeout.Token)
            .ConfigureAwait(false);
        return new SkinMarketSubmissionResult(id, package.Id, package.Name, "pending",
            AppLocalization.Get("投稿已提交，等待管理员审核。"));
    }

    private AccountSession RequireSession()
    {
        lock (_sessionLock)
            return _session ?? throw new InvalidOperationException(AppLocalization.Get("请先登录市场账号后再操作。"));
    }

    private void InvalidateSession(AccountSession session)
    {
        lock (_sessionLock)
        {
            if (ReferenceEquals(_session, session))
            {
                _sessionGeneration++;
                _session = null;
                SessionInvalidated?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private sealed record AccountSession(string CookieHeader, SkinMarketAccount Account);

    private static SkinMarketComment ReadComment(JsonElement element)
    {
        return new SkinMarketComment(
            RequiredPositiveInt32(element, "id"),
            CommunityRequiredString(element, "author", 250),
            CommunityRequiredString(element, "content", 4000),
            CommunityOptionalString(element, "date", 64) ?? "");
    }

    private static SkinMarketPagination ReadPagination(JsonElement root, int requestedPage, int perPage, int itemCount)
    {
        var element = RequiredObject(root, "pagination");
        var pagination = new SkinMarketPagination(
            RequiredPositiveInt32(element, "page"),
            RequiredPositiveInt32(element, "perPage"),
            RequiredNonNegativeInt32(element, "total"),
            RequiredNonNegativeInt32(element, "totalPages"));
        if (pagination.Page != requestedPage || pagination.PerPage != perPage || itemCount > perPage)
        {
            throw new InvalidDataException(AppLocalization.Get("市场评论分页信息无效。"));
        }

        return pagination;
    }

    private static void ValidateSkinId(string skinId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skinId);
        if (skinId.Length > 64 || !SkinIdPattern().IsMatch(skinId))
        {
            throw new ArgumentException(AppLocalization.Get("皮肤 ID 格式无效。"), nameof(skinId));
        }
    }

    private static void ValidateSubmissionFields(SkinMarketSubmissionDraft draft)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.PackagePath);
        ValidateLength(draft.Description, 10000, "皮肤介绍", allowEmpty: true);
        ValidateLength(draft.Author, 250, "作者说明", allowEmpty: true);
        ValidateLength(draft.LicenseNotes, 5000, "版权与素材授权说明", allowEmpty: true);
        ValidateLength(draft.MinimumManagerVersion, 64, "最低管理器版本", allowEmpty: true);
        ArgumentNullException.ThrowIfNull(draft.Tags);
        if (draft.Tags.Count > 12)
        {
            throw new ArgumentException(AppLocalization.Get("标签最多填写 12 个。"), nameof(draft));
        }

        foreach (var tag in draft.Tags)
        {
            ValidateLength(tag, 40, "标签", allowEmpty: true);
        }
    }

    private static void ValidateLength(string value, int maxLength, string fieldName, bool allowEmpty)
    {
        ArgumentNullException.ThrowIfNull(value);
        if ((!allowEmpty && string.IsNullOrWhiteSpace(value)) || value.Length > maxLength)
        {
            throw new ArgumentException(AppLocalization.Format("{0}不能超过 {1} 个字符。", AppLocalization.Get(fieldName), maxLength), fieldName);
        }
    }

    private static int CountUnicodeCharacters(string value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static void ValidateFeedbackField(string value, int maximum, string fieldName, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var count = SkinMarketFeedbackRules.CountUnicodeCharacters(value);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(AppLocalization.Format("{0}不能为空。", AppLocalization.Get(fieldName)), parameterName);
        }

        if (count > maximum)
        {
            throw new ArgumentException(
                AppLocalization.Format("{0}不能超过 {1} 个字符。", AppLocalization.Get(fieldName), maximum),
                parameterName);
        }
    }

    private static JsonElement RequiredObject(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应缺少有效的 {0} 对象。", name));
        }

        return property;
    }

    private static JsonElement RequiredArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应缺少有效的 {0} 列表。", name));
        }

        return property;
    }

    private static string CommunityRequiredString(JsonElement element, string name, int maxLength)
    {
        var value = CommunityOptionalString(element, name, maxLength);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应缺少有效的 {0}。", name));
        }

        return value;
    }

    private static string? CommunityOptionalString(JsonElement element, string name, int maxLength)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应中的 {0} 格式无效。", name));
        }

        var value = property.GetString() ?? string.Empty;
        if (value.Length > maxLength)
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应中的 {0} 过长。", name));
        }

        return value;
    }

    private static int CommunityRequiredInt32(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt32(out var value))
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应缺少有效的 {0}。", name));
        }

        return value;
    }

    private static int RequiredPositiveInt32(JsonElement element, string name)
    {
        var value = CommunityRequiredInt32(element, name);
        if (value <= 0)
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应中的 {0} 必须是正整数。", name));
        }

        return value;
    }

    private static int RequiredNonNegativeInt32(JsonElement element, string name)
    {
        var value = CommunityRequiredInt32(element, name);
        if (value < 0)
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应中的 {0} 必须是非负整数。", name));
        }

        return value;
    }

    private static bool RequiredBoolean(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应缺少有效的 {0} 布尔值。", name));
        }

        return property.GetBoolean();
    }

    private static bool CommunityOptionalBoolean(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException(AppLocalization.Format("市场响应中的 {0} 必须是布尔值。", name));
        }

        return property.GetBoolean();
    }

}

public sealed record SkinMarketAccount(int SessionId, string DisplayName, bool CanSubmit);

public sealed record SkinMarketComment(int Id, string Author, string Content, string Date);

public sealed record SkinMarketCommentsPage(IReadOnlyList<SkinMarketComment> Items, SkinMarketPagination Pagination);

public sealed record SkinMarketLikeResult(bool Liked, int LikeCount);

public sealed record SkinMarketCommentResult(SkinMarketComment Comment, bool Pending, string Message);

public sealed record SkinMarketSubmissionDraft(
    string PackagePath,
    string Description,
    string Author,
    string LicenseNotes,
    string MinimumManagerVersion,
    IReadOnlyList<string> Tags);

public sealed record SkinMarketSubmissionResult(long PostId, string SkinId, string Name, string Status, string Message);

public sealed record SkinMarketFeedbackResult(string Message);

public static class SkinMarketFeedbackRules
{
    public const int MaxTitleCharacters = 120;
    public const int MaxMessageCharacters = 10000;
    public const long MaxAttachmentBytes = 5 * 1024 * 1024;

    public static string ValidateAttachment(string fileName, long length)
    {
        if (length <= 0)
        {
            throw new InvalidDataException(AppLocalization.Get("附件为空，请选择其他文件。"));
        }

        if (length > MaxAttachmentBytes)
        {
            throw new InvalidDataException(AppLocalization.Get("反馈附件不能超过 5 MiB。"));
        }

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".txt" or ".log" => "text/plain",
            _ => throw new InvalidDataException(AppLocalization.Get("附件格式不支持，请选择 PNG、JPG、JPEG、TXT 或 LOG 文件。"))
        };
    }

    public static int CountUnicodeCharacters(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }
}

public sealed class SkinMarketReauthenticationException(HttpStatusCode statusCode)
    : HttpRequestException(AppLocalization.Get("市场登录状态或安全验证已失效，请重新登录后重试。"), null, statusCode);


