using System.Net.Http;
using SkinManager.Core;

namespace SkinManager.Market;

public sealed partial class SkinMarketClient
{
    private const string AutomaticCheckInPath = "/account/checkin/automatic";

    public async Task<SkinMarketItem> GetItemAsync(string skinId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateSkinId(skinId);

        using var timeout = CreateOperationCancellation(cancellationToken);
        using var request = NewRequest(HttpMethod.Get, new Uri(SiteOrigin, $"/api/v1/skins/{skinId}"), session: null);
        using var reply = await SendNativeAsync(request, timeout.Token).ConfigureAwait(false);
        using var document = await ReadCommunityJsonAsync(reply, session: null, timeout.Token).ConfigureAwait(false);
        var item = ReadItem(document.RootElement, requireDownloadAvailability: true);
        if (!item.Id.Equals(skinId, StringComparison.Ordinal))
            throw new InvalidDataException(AppLocalization.Get("市场详情返回了不同的皮肤。"));
        return item;
    }

    internal async Task AutomaticCheckInAsync(int accountSessionId, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        AccountSession? session;
        lock (_sessionLock)
            session = _session?.Account.SessionId == accountSessionId ? _session : null;
        if (session is null)
            return;

        using var timeout = CreateOperationCancellation(cancellationToken);
        var form = await ReadFormAsync(AutomaticCheckInPath, AutomaticCheckInPath, session, timeout.Token)
            .ConfigureAwait(false);
        using var request = NewRequest(HttpMethod.Post, new Uri(SiteOrigin, AutomaticCheckInPath), form.CookieHeader);
        request.Content = new FormUrlEncodedContent([new(FormToken, form.Token)]);
        using var reply = await SendNativeAsync(request, timeout.Token).ConfigureAwait(false);
        await EnsureNativeSuccessAsync(reply, session, timeout.Token).ConfigureAwait(false);
    }
}
