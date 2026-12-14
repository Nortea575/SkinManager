using System.Buffers.Binary;

namespace SkinManager.Core;

public static partial class SkinPackageReader
{
    internal static (int Width, int Height) ReadCompositionVideo(ReadOnlySpan<byte> data, WallpaperVideoOptions clip)
    {
        var size = ReadVideoInfo("background.mp4", data);
        var movie = FindMp4Box(data, "moov"u8);
        var header = FindMp4Box(movie, "mvhd"u8);
        if (header.Length < 20 || header[0] > 1 || (header[0] == 1 && header.Length < 32))
            throw new InvalidDataException(AppLocalization.Get("合成视频缺少有效的时长信息。"));
        var scale = BinaryPrimitives.ReadUInt32BigEndian(header[(header[0] == 0 ? 12 : 20)..]);
        var duration = header[0] == 0 ? BinaryPrimitives.ReadUInt32BigEndian(header[16..]) :
            BinaryPrimitives.ReadUInt64BigEndian(header[24..]);
        var expected = Math.Max(1, Math.Round(clip.DurationSeconds * clip.FrameRate)) / clip.FrameRate;
        if (scale == 0 || duration == 0 || duration > 600UL * scale ||
            Math.Abs((double)duration / scale - expected) > 1d / clip.FrameRate + .001)
            throw new InvalidDataException(AppLocalization.Get("合成视频时长与所选片段不符。"));
        if (HasAacTrack(movie, audioOnly: false) != clip.EmbedAudio)
            throw new InvalidDataException(AppLocalization.Get("合成视频的音轨与所选声音设置不符。"));
        return size;
    }

    internal static void ValidateSoundtrack(ReadOnlySpan<byte> data)
    {
        var fileType = ReadMp4Box(ref data, out var type);
        if (!type.SequenceEqual("ftyp"u8) || fileType.Length < 8 || !fileType[..4].SequenceEqual("M4A "u8) ||
            FindMp4Box(data, "mdat"u8).IsEmpty || !HasAacTrack(FindMp4Box(data, "moov"u8), audioOnly: true))
            throw new InvalidDataException(AppLocalization.Get("独立音轨需要有效的 M4A 文件和单条 AAC 音轨。"));
    }

    private static bool HasAacTrack(ReadOnlySpan<byte> movie, bool audioOnly)
    {
        var hasAudio = false;
        while (!movie.IsEmpty)
        {
            var track = ReadMp4Box(ref movie, out var type);
            if (!type.SequenceEqual("trak"u8)) continue;
            var media = FindMp4Box(track, "mdia"u8);
            var handler = FindMp4Box(media, "hdlr"u8);
            if (handler.Length < 12 || !handler[8..12].SequenceEqual("soun"u8))
            {
                if (audioOnly) return false;
                continue;
            }
            var table = FindMp4Box(FindMp4Box(media, "minf"u8), "stbl"u8);
            var descriptions = FindMp4Box(table, "stsd"u8);
            var sizes = FindMp4Box(table, "stsz"u8);
            if (hasAudio || descriptions.Length < 24 || BinaryPrimitives.ReadUInt32BigEndian(descriptions[4..]) != 1 ||
                !descriptions[12..16].SequenceEqual("mp4a"u8) ||
                sizes.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(sizes[8..]) == 0)
                throw new InvalidDataException(AppLocalization.Get("合成视频应包含一条有效的 AAC 音轨。"));
            hasAudio = true;
        }
        return hasAudio;
    }

    public static (int Width, int Height) ReadVideoInfo(string path, ReadOnlySpan<byte> bytes)
    {
        var (width, height) = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" => ReadMp4(bytes),
            ".webm" => ReadWebM(bytes),
            _ => throw new InvalidDataException(AppLocalization.Get("视频文件必须是 MP4 或 WebM。"))
        };
        if (width == 0 || height == 0 || width > MaxImageDimension || height > MaxImageDimension ||
            width * height > MaxImagePixels)
        {
            throw new InvalidDataException(AppLocalization.Get("视频尺寸无效或过大。"));
        }

        return ((int)width, (int)height);
    }

    // Only inspect the track table. The market validates codecs and produces preview clips.
    public static bool HasEmbeddedAudio(string path, ReadOnlySpan<byte> bytes)
    {
        if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            var movie = FindMp4Box(bytes, "moov"u8);
            while (!movie.IsEmpty)
            {
                var track = ReadMp4Box(ref movie, out var type);
                if (!type.SequenceEqual("trak"u8)) continue;
                var handler = FindMp4Box(FindMp4Box(track, "mdia"u8), "hdlr"u8);
                if (handler.Length >= 12 && handler[8..12].SequenceEqual("soun"u8)) return true;
            }
        }
        else if (path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
        {
            var tracks = FindEbmlElement(FindEbmlElement(bytes, 0x18538067), 0x1654AE6B);
            while (!tracks.IsEmpty)
            {
                var track = ReadEbmlElement(ref tracks, out var id);
                if (id == 0xAE && ReadEbmlUInt(FindEbmlElement(track, 0x83)) == 2) return true;
            }
        }
        return false;
    }

    private static (ulong Width, ulong Height) ReadMp4(ReadOnlySpan<byte> data)
    {
        var fileType = ReadMp4Box(ref data, out var type);
        if (!type.SequenceEqual("ftyp"u8) || fileType.Length < 8 || fileType.Length % 4 != 0)
        {
            throw new InvalidDataException(AppLocalization.Get("不是有效的 MP4 文件头。"));
        }

        ReadOnlySpan<byte> movie = default;
        var mediaBytes = 0;
        var fragmented = false;
        while (!data.IsEmpty)
        {
            var box = ReadMp4Box(ref data, out type);
            if (type.SequenceEqual("moov"u8)) movie = box;
            if (type.SequenceEqual("mdat"u8)) mediaBytes += box.Length;
            if (type.SequenceEqual("moof"u8) && !box.IsEmpty) fragmented = true;
        }

        if (mediaBytes == 0 || movie.IsEmpty)
        {
            throw new InvalidDataException(AppLocalization.Get("MP4 缺少影片信息或媒体数据。"));
        }

        while (!movie.IsEmpty)
        {
            var track = ReadMp4Box(ref movie, out type);
            if (!type.SequenceEqual("trak"u8)) continue;
            var media = FindMp4Box(track, "mdia"u8);
            var handler = FindMp4Box(media, "hdlr"u8);
            if (handler.Length < 12 || !handler[8..12].SequenceEqual("vide"u8)) continue;

            var table = FindMp4Box(FindMp4Box(media, "minf"u8), "stbl"u8);
            // Fragmented MP4 stores its sample counts in the movie fragments.
            if (!fragmented)
            {
                var sizes = FindMp4Box(table, "stsz"u8);
                if (sizes.IsEmpty) sizes = FindMp4Box(table, "stz2"u8);
                if (sizes.Length < 12) break;
                var count = BinaryPrimitives.ReadUInt32BigEndian(sizes[8..]);
                if (count == 0 || count > mediaBytes) break;
            }

            var descriptions = FindMp4Box(table, "stsd"u8);
            if (descriptions.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(descriptions[4..]) == 0) break;
            var entries = descriptions[8..];
            var sample = ReadMp4Box(ref entries, out var codec);
            if (!codec.SequenceEqual("avc1"u8) && !codec.SequenceEqual("avc3"u8)) break;
            // VisualSampleEntry has a 78-byte header followed by the codec configuration boxes.
            if (sample.Length < 78) break;
            var configuration = FindMp4Box(sample[78..], "avcC"u8);
            if (configuration.Length < 7 || configuration[0] != 1) break;
            return (BinaryPrimitives.ReadUInt16BigEndian(sample[24..]), BinaryPrimitives.ReadUInt16BigEndian(sample[26..]));
        }

        throw new InvalidDataException(AppLocalization.Get("MP4 需要有效的 H.264 视频轨道。"));
    }

    private static ReadOnlySpan<byte> FindMp4Box(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> name)
    {
        while (!boxes.IsEmpty)
        {
            var data = ReadMp4Box(ref boxes, out var type);
            if (type.SequenceEqual(name)) return data;
        }

        return default;
    }

    private static ReadOnlySpan<byte> ReadMp4Box(scoped ref ReadOnlySpan<byte> boxes, out ReadOnlySpan<byte> type)
    {
        if (boxes.Length < 8) throw new InvalidDataException(AppLocalization.Get("MP4 数据块不完整。"));
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(boxes);
        var header = size == 1 ? 16 : 8;
        if (size == 1 && boxes.Length >= 16) size = BinaryPrimitives.ReadUInt64BigEndian(boxes[8..]);
        else if (size == 0) size = (ulong)boxes.Length;
        if (size < (ulong)header || size > (ulong)boxes.Length)
        {
            throw new InvalidDataException(AppLocalization.Get("MP4 数据块不完整。"));
        }

        type = boxes[4..8];
        var payload = boxes[header..(int)size];
        boxes = boxes[(int)size..];
        return payload;
    }

    private static (ulong Width, ulong Height) ReadWebM(ReadOnlySpan<byte> data)
    {
        var header = ReadEbmlElement(ref data, out var id);
        if (id != 0x1A45DFA3 || !FindEbmlElement(header, 0x4282).SequenceEqual("webm"u8))
        {
            throw new InvalidDataException(AppLocalization.Get("不是有效的 WebM 文件头。"));
        }

        var segment = ReadEbmlElement(ref data, out id);
        if (id != 0x18538067 || !data.IsEmpty)
        {
            throw new InvalidDataException(AppLocalization.Get("WebM 缺少完整的媒体段。"));
        }

        var tracks = FindEbmlElement(segment, 0x1654AE6B);
        ulong videoTrack = 0;
        ReadOnlySpan<byte> video = default;
        while (!tracks.IsEmpty)
        {
            var track = ReadEbmlElement(ref tracks, out id);
            if (id != 0xAE || ReadEbmlUInt(FindEbmlElement(track, 0x83)) != 1) continue;
            var codec = FindEbmlElement(track, 0x86);
            if (!codec.SequenceEqual("V_VP8"u8) && !codec.SequenceEqual("V_VP9"u8)) break;
            videoTrack = ReadEbmlUInt(FindEbmlElement(track, 0xD7));
            video = FindEbmlElement(track, 0xE0);
            break;
        }

        if (videoTrack == 0 || video.IsEmpty)
        {
            throw new InvalidDataException(AppLocalization.Get("WebM 需要有效的 VP8 或 VP9 视频轨道。"));
        }

        var hasFrame = false;
        while (!segment.IsEmpty)
        {
            var cluster = ReadEbmlElement(ref segment, out id);
            if (id != 0x1F43B675) continue;
            while (!cluster.IsEmpty)
            {
                var block = ReadEbmlElement(ref cluster, out id);
                if (id == 0xA0) block = FindEbmlElement(block, 0xA1); // BlockGroup / Block
                else if (id != 0xA3) continue; // SimpleBlock
                var track = ReadEbmlVint(ref block, false, out _);
                if (track == videoTrack && block.Length > 3) hasFrame = true;
            }
        }

        if (!hasFrame) throw new InvalidDataException(AppLocalization.Get("WebM 缺少视频帧。"));
        return (ReadEbmlUInt(FindEbmlElement(video, 0xB0)), ReadEbmlUInt(FindEbmlElement(video, 0xBA)));
    }

    private static ReadOnlySpan<byte> FindEbmlElement(ReadOnlySpan<byte> elements, ulong id)
    {
        while (!elements.IsEmpty)
        {
            var data = ReadEbmlElement(ref elements, out var current);
            if (current == id) return data;
        }

        return default;
    }

    private static ReadOnlySpan<byte> ReadEbmlElement(scoped ref ReadOnlySpan<byte> elements, out ulong id)
    {
        id = ReadEbmlVint(ref elements, true, out _);
        var size = ReadEbmlVint(ref elements, false, out var unknownSize);
        // Streaming WebM may use unknown sizes for Segment and Cluster.
        if (unknownSize)
        {
            if (id is not (0x18538067 or 0x1F43B675)) throw new InvalidDataException(AppLocalization.Get("WebM 数据块不完整。"));
            size = (ulong)elements.Length;
        }
        if (size > (ulong)elements.Length) throw new InvalidDataException(AppLocalization.Get("WebM 数据块不完整。"));
        var payload = elements[..(int)size];
        elements = elements[(int)size..];
        return payload;
    }

    private static ulong ReadEbmlVint(ref ReadOnlySpan<byte> data, bool isId, out bool unknown)
    {
        if (data.IsEmpty || data[0] == 0) throw new InvalidDataException(AppLocalization.Get("WebM 数据块不完整。"));
        var length = 1 + byte.LeadingZeroCount(data[0]);
        if (length > data.Length || (isId && length > 4))
        {
            throw new InvalidDataException(AppLocalization.Get("WebM 数据块不完整。"));
        }

        var marker = 1UL << (length * 7);
        var value = ReadEbmlUInt(data[..length]);
        data = data[length..];
        unknown = value == marker * 2 - 1;
        return isId ? value : value ^ marker;
    }

    private static ulong ReadEbmlUInt(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > 8) throw new InvalidDataException(AppLocalization.Get("WebM 整数字段无效。"));
        ulong value = 0;
        foreach (var b in bytes) value = (value << 8) | b;
        return value;
    }
}
