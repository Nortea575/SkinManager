using System.Buffers.Binary;
using System.IO.Compression;

namespace SkinManager.Core;

// First mip of a static WE texture. Sprite atlases, video streams and effect masks are not backgrounds.
internal sealed record WallpaperTextureReader(
    string Extension, int Format, int Width, int Height, int StorageWidth, int PackedSize, int UnpackedSize)
{
    public static WallpaperTextureReader? ReadHeader(Stream stream, long length)
    {
        Span<byte> header = stackalloc byte[91];
        if (length < 83) return null;
        stream.ReadExactly(header[..55]);
        if (!header[..18].SequenceEqual("TEXV0005\0TEXI0001\0"u8) ||
            !header[46..53].SequenceEqual("TEXB000"u8) || header[54] != 0) return null;

        var version = header[53] - '0';
        if (version is < 2 or > 4) return null;
        var headerSize = 83 + (version - 2) * 4;
        if (length < headerSize) return null;
        stream.ReadExactly(header[55..headerSize]);
        var format = Integer(header[18..]);
        var flags = Integer(header[22..]);
        var width = Integer(header[34..]);
        var height = Integer(header[38..]);
        var embedded = version >= 3 ? Integer(header[59..]) : -1;
        if ((flags & (4 | 32)) != 0 || Integer(header[55..]) != 1 || (version == 4 && Integer(header[63..]) != 0))
            return null;

        var mip = header[(headerSize - 24)..];
        var w = Integer(mip[4..]);
        var h = Integer(mip[8..]);
        var compressed = Integer(mip[12..]);
        var unpacked = Integer(mip[16..]);
        var packed = Integer(mip[20..]);
        if (Integer(mip) < 1 || width <= 0 || height <= 0 || width > w || height > h ||
            w > 16_000 || h > 16_000 || (long)w * h > 50_000_000 ||
            compressed is not (0 or 1) || packed <= 0 || packed > length - headerSize) return null;

        var expected = compressed == 1 ? unpacked : packed;
        if (expected <= 0 || packed > expected + (long)expected / 255 + 16) return null;
        if (embedded is 13 or 2)
        {
            if (expected > SkinPackageReader.MaxSingleFileBytes) return null;
        }
        else
        {
            if (embedded != -1) return null;
            var blocks = ((w + 3) / 4) * ((h + 3) / 4);
            var bytes = format switch { 0 => w * h * 4, 4 => blocks * 16, 7 => blocks * 8, _ => 0 };
            if (expected != bytes) return null;
        }

        return new WallpaperTextureReader(embedded == 2 ? ".jpg" : ".png", embedded == -1 ? format : -1,
            width, height, w, packed, compressed == 1 ? unpacked : 0);
    }

    private static int Integer(ReadOnlySpan<byte> span) => BinaryPrimitives.ReadInt32LittleEndian(span);

    public byte[] ReadImage(Stream stream)
    {
        var data = new byte[PackedSize];
        stream.ReadExactly(data);
        if (UnpackedSize != 0) data = DecodeLz4Block(data, UnpackedSize);
        if (Format == -1) return data;
        var pixels = Format == 0 ? data : DecodeDxt(data);
        return EncodePng(pixels, Format == 0 ? StorageWidth : Width);
    }

    // TEX stores a raw LZ4 block without a frame header or a separate dictionary.
    private static byte[] DecodeLz4Block(ReadOnlySpan<byte> source, int size)
    {
        var output = new byte[size];
        var dest = 0;
        while (!source.IsEmpty)
        {
            var token = source[0];
            source = source[1..];
            var literals = ReadLength(ref source, token >> 4);
            if (literals > source.Length || literals > size - dest) throw InvalidTexture();
            source[..literals].CopyTo(output.AsSpan(dest));
            dest += literals;
            source = source[literals..];
            if (source.IsEmpty) break;

            if (source.Length < 2) throw InvalidTexture();
            var distance = BinaryPrimitives.ReadUInt16LittleEndian(source);
            source = source[2..];
            var match = 4 + ReadLength(ref source, token & 15);
            if (distance == 0 || distance > dest || match > size - dest) throw InvalidTexture();
            // An overlapping match repeats bytes already produced by this same match.
            for (var i = 0; i < match; i++) output[dest + i] = output[dest - distance + i];
            dest += match;
        }
        if (dest != size) throw InvalidTexture();
        return output;

        static int ReadLength(ref ReadOnlySpan<byte> source, int length)
        {
            if (length < 15) return length;
            byte extra;
            do
            {
                if (source.IsEmpty || length > 200_000_000) throw InvalidTexture();
                extra = source[0];
                source = source[1..];
                length += extra;
            } while (extra == byte.MaxValue);
            return length;
        }
    }

    private byte[] DecodeDxt(ReadOnlySpan<byte> data)
    {
        // BC1 and BC3 encode 4×4 blocks, including padding outside the visible rectangle.
        var pixels = new byte[Width * Height * 4];
        var bc3 = Format == 4;
        var blockSize = bc3 ? 16 : 8;
        var pitch = ((StorageWidth + 3) / 4) * blockSize;
        Span<byte> alpha = stackalloc byte[8];
        Span<byte> colors = stackalloc byte[12];
        for (var y = 0; y < Height; y += 4)
        for (var x = 0; x < Width; x += 4)
        {
            var block = data.Slice(y / 4 * pitch + x / 4 * blockSize, blockSize);
            ulong alphaIndices = 0;
            if (bc3)
            {
                alpha[0] = block[0];
                alpha[1] = block[1];
                var steps = alpha[0] > alpha[1] ? 7 : 5;
                for (var k = 1; k < steps; k++)
                    alpha[k + 1] = (byte)(((steps - k) * alpha[0] + k * alpha[1]) / steps);
                if (steps == 5)
                {
                    alpha[6] = 0;
                    alpha[7] = 255;
                }
                alphaIndices = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
                block = block[8..];
            }

            var a = BinaryPrimitives.ReadUInt16LittleEndian(block);
            var b = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
            var transparent = !bc3 && a <= b;
            Expand565(a, colors);
            Expand565(b, colors[3..]);
            for (var k = 0; k < 3; k++)
            {
                var c0 = colors[k];
                var c1 = colors[k + 3];
                colors[k + 6] = (byte)(transparent ? (c0 + c1) / 2 : (2 * c0 + c1) / 3);
                colors[k + 9] = (byte)(transparent ? 0 : (c0 + 2 * c1) / 3);
            }

            var indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            for (var row = 0; row < 4 && y + row < Height; row++)
            for (var col = 0; col < 4 && x + col < Width; col++)
            {
                var i = 4 * row + col;
                var color = (int)(indices >> (2 * i)) & 3;
                var dest = pixels.AsSpan(((y + row) * Width + x + col) * 4, 4);
                colors.Slice(3 * color, 3).CopyTo(dest);
                dest[3] = bc3 ? alpha[(int)(alphaIndices >> (3 * i)) & 7]
                    : transparent && color == 3 ? (byte)0 : (byte)255;
            }
        }
        return pixels;

        static void Expand565(int value, Span<byte> result)
        {
            var r = value >> 11;
            var g = (value >> 5) & 63;
            var b = value & 31;
            result[0] = (byte)((r << 3) | (r >> 2));
            result[1] = (byte)((g << 2) | (g >> 4));
            result[2] = (byte)((b << 3) | (b >> 2));
        }
    }

    private byte[] EncodePng(byte[] rgba, int stride)
    {
        // Keep Core independent of the desktop image runtime.
        using var png = new MemoryStream();
        png.WriteByte(0x89);
        png.Write("PNG\r\n\x1a\n"u8);
        Span<byte> dimensions = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(dimensions, Width);
        BinaryPrimitives.WriteInt32BigEndian(dimensions[4..], Height);
        new byte[] { 8, 6, 0, 0, 0 }.CopyTo(dimensions[8..]);
        Chunk("IHDR"u8, dimensions);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var row = 0; row < Height; row++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgba, row * stride * 4, Width * 4);
                if (compressed.Length > SkinPackageReader.MaxSingleFileBytes)
                    throw new InvalidDataException(AppLocalization.Get("场景纹理生成的 PNG 超过 32 MB。"));
            }
        }
        Chunk("IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        Chunk("IEND"u8, []);
        return png.ToArray();

        void Chunk(ReadOnlySpan<byte> name, ReadOnlySpan<byte> payload)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, payload.Length);
            png.Write(number);
            var start = (int)png.Position;
            png.Write(name);
            png.Write(payload);
            var crc = uint.MaxValue;
            foreach (var b in png.GetBuffer().AsSpan(start, name.Length + payload.Length))
                crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            png.Write(number);
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        var crc = (uint)value;
        for (var i = 0; i < 8; i++) crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        return crc;
    }).ToArray();

    internal static InvalidDataException InvalidTexture() =>
        new(AppLocalization.Get("场景纹理损坏或类型不受支持。"));
}
