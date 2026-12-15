using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SmartWallpaper.Daemon;

internal static class ExifOrientationCorrector
{
    private const int OrientationPropertyId = 0x0112;

    public static string GetDisplayPath(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        try
        {
            using var image = Image.FromFile(fullPath, useEmbeddedColorManagement: false);
            var orientation = ReadOrientation(image);
            var rotateFlip = GetRotateFlip(orientation);
            if (rotateFlip is null)
            {
                return fullPath;
            }

            var fileInfo = new FileInfo(fullPath);
            var cacheDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SmartWallpaper",
                "cache");
            var cacheName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{fullPath}\n{fileInfo.Length}\n{fileInfo.LastWriteTimeUtc.Ticks}")));
            var cachedPath = Path.Combine(cacheDirectory, $"{cacheName}.png");
            if (File.Exists(cachedPath))
            {
                return cachedPath;
            }

            Directory.CreateDirectory(cacheDirectory);
            var temporaryPath = Path.Combine(cacheDirectory, $"{cacheName}.{Guid.NewGuid():N}.tmp");
            try
            {
                image.RotateFlip(rotateFlip.Value);
                image.Save(temporaryPath, ImageFormat.Png);
                File.Move(temporaryPath, cachedPath, overwrite: true);
                return cachedPath;
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        catch (ArgumentException)
        {
            return fullPath;
        }
        catch (ExternalException)
        {
            return fullPath;
        }
        catch (OutOfMemoryException)
        {
            return fullPath;
        }
        catch (NotSupportedException)
        {
            return fullPath;
        }
        catch (IOException)
        {
            return fullPath;
        }
        catch (UnauthorizedAccessException)
        {
            return fullPath;
        }
    }

    private static ushort ReadOrientation(Image image)
    {
        try
        {
            var value = image.GetPropertyItem(OrientationPropertyId)?.Value;
            if (value is null || value.Length < sizeof(ushort))
            {
                return 1;
            }

            var orientation = BitConverter.ToUInt16(value, 0);
            if (orientation is < 1 or > 8)
            {
                orientation = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(orientation);
            }

            return orientation is >= 1 and <= 8 ? orientation : (ushort)1;
        }
        catch (ArgumentException)
        {
            return 1;
        }
        catch (ExternalException)
        {
            return 1;
        }
    }

    private static RotateFlipType? GetRotateFlip(ushort orientation) => orientation switch
    {
        2 => RotateFlipType.RotateNoneFlipX,
        3 => RotateFlipType.Rotate180FlipNone,
        4 => RotateFlipType.RotateNoneFlipY,
        5 => RotateFlipType.Rotate90FlipX,
        6 => RotateFlipType.Rotate90FlipNone,
        7 => RotateFlipType.Rotate270FlipX,
        8 => RotateFlipType.Rotate270FlipNone,
        _ => null
    };
}