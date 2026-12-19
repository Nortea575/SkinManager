using System.Globalization;

namespace SkinManager.Claude;

internal sealed record AutoLaunchResult(PageReceipt Receipt, string PathTaken);

internal sealed record PageReceipt(IntPtr Window, string Session, long Sequence, string Phase, string? Digest)
{
    private const string Prefix = "sm-claude-receipt-v14-";

    internal static bool IsDigest(string? text) => text is { Length: 64 } && IsHex(text);

    private static bool IsHex(string text) =>
        text.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9');

    internal static PageReceipt? Parse(IntPtr window, string? id)
    {
        if (window == IntPtr.Zero || id is null || !id.StartsWith(Prefix, StringComparison.Ordinal) ||
            id.Length > Prefix.Length + 16 + 19 + 8 + 64 + 3) return null;
        var parts = id[Prefix.Length..].Split('-');
        if (parts.Length != 4 || parts[0].Length != 16 || !IsHex(parts[0]) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long sequence) ||
            parts[2] is not ("boot" or "busy" or "ready" or "failed" or "restored") ||
            parts[3] != "none" && (!IsDigest(parts[3]) || parts[2] == "restored")) return null;
        return new(window, parts[0], sequence, parts[2], parts[3] == "none" ? null : parts[3]);
    }

    internal bool IsActive => Phase is "ready" or "failed";

    internal bool Confirms(PageReceipt before, string? expectedDigest) =>
        Window == before.Window && Session == before.Session && Sequence == before.Sequence + 1 &&
        Phase == (expectedDigest is null ? "restored" : "ready") && Digest == expectedDigest;
}
