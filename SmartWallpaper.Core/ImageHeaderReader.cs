using System.Buffers.Binary;

namespace SmartWallpaper.Core;

public static class ImageHeaderReader
{
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static bool TryReadDimensions(string filePath, out int width, out int height)
    {
        width = 0;
        height = 0;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 8)
            {
                return false;
            }

            Span<byte> signature = stackalloc byte[12];
            var bytesRead = stream.Read(signature);
            stream.Position = 0;

            if (bytesRead >= 8 && signature[..8].SequenceEqual(PngSignature))
            {
                return TryReadPng(stream, out width, out height);
            }

            if (bytesRead >= 2 && signature[0] == (byte)'B' && signature[1] == (byte)'M')
            {
                return TryReadBmp(stream, out width, out height);
            }

            if (bytesRead >= 10 &&
                (signature[..6].SequenceEqual("GIF87a"u8) || signature[..6].SequenceEqual("GIF89a"u8)))
            {
                return SetDimensions(
                    BinaryPrimitives.ReadUInt16LittleEndian(signature[6..8]),
                    BinaryPrimitives.ReadUInt16LittleEndian(signature[8..10]),
                    out width,
                    out height);
            }

            if (bytesRead >= 2 && signature[0] == 0xff && signature[1] == 0xd8)
            {
                return TryReadJpeg(stream, out width, out height);
            }

            if (bytesRead >= 12 && signature[..4].SequenceEqual("RIFF"u8) && signature[8..12].SequenceEqual("WEBP"u8))
            {
                return TryReadWebP(stream, out width, out height);
            }

            if (bytesRead >= 4 &&
                ((signature[0] == (byte)'I' && signature[1] == (byte)'I' && signature[2] == 42 && signature[3] == 0) ||
                 (signature[0] == (byte)'M' && signature[1] == (byte)'M' && signature[2] == 0 && signature[3] == 42)))
            {
                return TryReadTiff(stream, out width, out height);
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }

        return false;
    }

    private static bool TryReadPng(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        Span<byte> header = stackalloc byte[24];
        if (stream.Read(header) != header.Length || !header[..8].SequenceEqual(PngSignature) || !header[12..16].SequenceEqual("IHDR"u8))
        {
            return false;
        }

        var imageWidth = BinaryPrimitives.ReadUInt32BigEndian(header[16..20]);
        var imageHeight = BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
        return SetDimensions(imageWidth, imageHeight, out width, out height);
    }

    private static bool TryReadBmp(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        Span<byte> header = stackalloc byte[26];
        if (stream.Read(header) != header.Length)
        {
            return false;
        }

        var dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(header[14..18]);
        if (dibHeaderSize == 12)
        {
            return SetDimensions(
                BinaryPrimitives.ReadUInt16LittleEndian(header[18..20]),
                BinaryPrimitives.ReadUInt16LittleEndian(header[20..22]),
                out width,
                out height);
        }

        if (dibHeaderSize < 40 || stream.Length < 30)
        {
            return false;
        }

        var imageWidth = BinaryPrimitives.ReadInt32LittleEndian(header[18..22]);
        var signedHeight = BinaryPrimitives.ReadInt32LittleEndian(header[22..26]);
        var imageHeight = Math.Abs((long)signedHeight);
        return imageWidth > 0 && SetDimensions((uint)imageWidth, (ulong)imageHeight, out width, out height);
    }

    private static bool TryReadJpeg(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        stream.Position = 2;
        Span<byte> lengthBytes = stackalloc byte[2];

        while (stream.Position + 4 <= stream.Length)
        {
            int markerPrefix;
            do
            {
                markerPrefix = stream.ReadByte();
                if (markerPrefix < 0)
                {
                    return false;
                }
            } while (markerPrefix != 0xff);

            int marker;
            do
            {
                marker = stream.ReadByte();
                if (marker < 0)
                {
                    return false;
                }
            } while (marker == 0xff);

            if (marker == 0xd9 || marker == 0xda)
            {
                return false;
            }

            if (marker == 0x00 || marker == 0xd8 || marker is >= 0xd0 and <= 0xd7 || marker == 0x01)
            {
                continue;
            }

            if (stream.Read(lengthBytes) != lengthBytes.Length)
            {
                return false;
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);
            if (segmentLength < 2 || stream.Position + segmentLength - 2 > stream.Length)
            {
                return false;
            }

            if (IsStartOfFrame(marker))
            {
                Span<byte> frameHeader = stackalloc byte[5];
                if (segmentLength < 7 || stream.Read(frameHeader) != frameHeader.Length)
                {
                    return false;
                }

                var imageHeight = BinaryPrimitives.ReadUInt16BigEndian(frameHeader[1..3]);
                var imageWidth = BinaryPrimitives.ReadUInt16BigEndian(frameHeader[3..5]);
                return SetDimensions(imageWidth, imageHeight, out width, out height);
            }

            stream.Position += segmentLength - 2;
        }

        return false;
    }

    private static bool TryReadWebP(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        Span<byte> riffHeader = stackalloc byte[12];
        if (stream.Read(riffHeader) != riffHeader.Length || !riffHeader[..4].SequenceEqual("RIFF"u8) || !riffHeader[8..12].SequenceEqual("WEBP"u8))
        {
            return false;
        }

        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(riffHeader[4..8]);
        var riffEnd = Math.Min(stream.Length, (long)riffSize + 8);
        Span<byte> chunkHeader = stackalloc byte[8];
        while (stream.Position + 8 <= riffEnd)
        {
            if (stream.Read(chunkHeader) != chunkHeader.Length)
            {
                return false;
            }

            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..8]);
            var payloadStart = stream.Position;
            var payloadEnd = payloadStart + chunkSize + (chunkSize & 1);
            if (payloadEnd > riffEnd)
            {
                return false;
            }

            if (chunkHeader[..4].SequenceEqual("VP8X"u8))
            {
                Span<byte> data = stackalloc byte[10];
                if (chunkSize < data.Length || stream.Read(data) != data.Length)
                {
                    return false;
                }

                var imageWidth = 1u + ReadUInt24LittleEndian(data[4..7]);
                var imageHeight = 1u + ReadUInt24LittleEndian(data[7..10]);
                return SetDimensions((uint)imageWidth, (uint)imageHeight, out width, out height);
            }

            if (chunkHeader[..4].SequenceEqual("VP8 "u8))
            {
                Span<byte> data = stackalloc byte[10];
                if (chunkSize < data.Length || stream.Read(data) != data.Length ||
                    data[3] != 0x9d || data[4] != 0x01 || data[5] != 0x2a)
                {
                    return false;
                }

                var imageWidth = BinaryPrimitives.ReadUInt16LittleEndian(data[6..8]) & 0x3fff;
                var imageHeight = BinaryPrimitives.ReadUInt16LittleEndian(data[8..10]) & 0x3fff;
                return SetDimensions((uint)imageWidth, (uint)imageHeight, out width, out height);
            }

            if (chunkHeader[..4].SequenceEqual("VP8L"u8))
            {
                Span<byte> data = stackalloc byte[5];
                if (chunkSize < data.Length || stream.Read(data) != data.Length || data[0] != 0x2f)
                {
                    return false;
                }

                var imageWidth = 1u + (uint)(data[1] | ((data[2] & 0x3f) << 8));
                var imageHeight = 1u + (uint)((data[2] >> 6) | (data[3] << 2) | ((data[4] & 0x0f) << 10));
                return SetDimensions(imageWidth, imageHeight, out width, out height);
            }

            stream.Position = payloadEnd;
        }

        return false;
    }

    private static bool TryReadTiff(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        Span<byte> header = stackalloc byte[8];
        if (stream.Read(header) != header.Length)
        {
            return false;
        }

        var littleEndian = header[0] == (byte)'I';
        var ifdOffset = ReadUInt32(header[4..8], littleEndian);
        if (ifdOffset + 2 > stream.Length)
        {
            return false;
        }

        stream.Position = ifdOffset;
        Span<byte> countBytes = stackalloc byte[2];
        if (stream.Read(countBytes) != countBytes.Length)
        {
            return false;
        }

        var entryCount = ReadUInt16(countBytes, littleEndian);
        uint imageWidth = 0;
        uint imageHeight = 0;
        Span<byte> entry = stackalloc byte[12];
        Span<byte> valueBytes = stackalloc byte[4];
        for (var index = 0; index < entryCount; index++)
        {
            if (stream.Read(entry) != entry.Length)
            {
                return false;
            }

            var tag = ReadUInt16(entry[..2], littleEndian);
            if (tag is not (256 or 257))
            {
                continue;
            }

            var type = ReadUInt16(entry[2..4], littleEndian);
            var count = ReadUInt32(entry[4..8], littleEndian);
            if (count == 0 || type is not (3 or 4))
            {
                continue;
            }

            uint value;
            if (count == 1)
            {
                value = type == 3 ? ReadUInt16(entry[8..10], littleEndian) : ReadUInt32(entry[8..12], littleEndian);
            }
            else
            {
                var valueOffset = ReadUInt32(entry[8..12], littleEndian);
                var requiredBytes = type == 3 ? 2L : 4L;
                if ((long)valueOffset + requiredBytes > stream.Length)
                {
                    return false;
                }

                var originalPosition = stream.Position;
                stream.Position = valueOffset;
                if (stream.Read(valueBytes[..(int)requiredBytes]) != requiredBytes)
                {
                    return false;
                }

                value = type == 3 ? ReadUInt16(valueBytes[..2], littleEndian) : ReadUInt32(valueBytes, littleEndian);
                stream.Position = originalPosition;
            }

            if (tag == 256)
            {
                imageWidth = value;
            }
            else
            {
                imageHeight = value;
            }
        }

        return SetDimensions(imageWidth, imageHeight, out width, out height);
    }

    private static bool IsStartOfFrame(int marker) =>
        marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc);

    private static uint ReadUInt24LittleEndian(ReadOnlySpan<byte> value) =>
        (uint)(value[0] | (value[1] << 8) | (value[2] << 16));

    private static ushort ReadUInt16(ReadOnlySpan<byte> value, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(value) : BinaryPrimitives.ReadUInt16BigEndian(value);

    private static uint ReadUInt32(ReadOnlySpan<byte> value, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(value) : BinaryPrimitives.ReadUInt32BigEndian(value);

    private static bool SetDimensions(uint imageWidth, uint imageHeight, out int width, out int height) =>
        SetDimensions((ulong)imageWidth, imageHeight, out width, out height);

    private static bool SetDimensions(ulong imageWidth, ulong imageHeight, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (imageWidth == 0 || imageHeight == 0 || imageWidth > int.MaxValue || imageHeight > int.MaxValue)
        {
            return false;
        }

        width = (int)imageWidth;
        height = (int)imageHeight;
        return true;
    }
}