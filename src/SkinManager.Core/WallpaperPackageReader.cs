using System.Text;

namespace SkinManager.Core;

internal static class WallpaperPackageReader
{
    internal static Dictionary<string, (long Offset, long Size)> ReadIndex(FileStream stream, CancellationToken cancellationToken)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 8 || !reader.ReadBytes(4).AsSpan().SequenceEqual("PKGV"u8) ||
            !reader.ReadBytes(4).All(value => value is >= (byte)'0' and <= (byte)'9'))
            throw InvalidPackage();

        var count = reader.ReadUInt32();
        if (count is 0 or > 65_536) throw InvalidPackage();
        var entries = new Dictionary<string, (long Offset, long Size)>(StringComparer.OrdinalIgnoreCase);
        var utf8 = new UTF8Encoding(false, true);
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = reader.ReadInt32();
            if (length is <= 0 or > 4096 || stream.Position + length > 16 * 1024 * 1024)
                throw InvalidPackage();

            var name = utf8.GetString(reader.ReadBytes(length)).Replace('\\', '/');
            if (!IsRelative(name) || !entries.TryAdd(name, (reader.ReadUInt32(), reader.ReadUInt32())))
                throw InvalidPackage();
        }

        // PKG offsets are relative to the end of the directory. Never unpack entries to disk.
        var start = stream.Position;
        var end = stream.Length;
        foreach (var (name, (offset, size)) in entries)
        {
            if (start + offset + size > end) throw InvalidPackage();
            entries[name] = (start + offset, size);
        }

        return entries;
    }

    internal static bool IsRelative(string path) =>
        path.Length is > 0 and <= 4096 && !path.Contains(':') && !path.Contains('\0') &&
        !path.Split('/', '\\').Any(part => part is "" or "." or "..");

    private static InvalidDataException InvalidPackage() =>
        new(AppLocalization.Get("场景包目录或文件范围无效。"));
}
