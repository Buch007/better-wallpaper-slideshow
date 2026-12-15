using System.Security.Cryptography;

namespace SmartWallpaper.Core;

public sealed class WallpaperIndexer(WallpaperDatabase database)
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff"
    };

    public static bool IsSupportedImage(string filePath) => SupportedExtensions.Contains(Path.GetExtension(filePath));

    public bool IndexFile(int folderId, string filePath) => IndexFile(folderId, filePath, calculateFileHash: true);

    public bool IndexFile(int folderId, string filePath, bool calculateFileHash)
    {
        if (!IsSupportedImage(filePath) || !ImageHeaderReader.TryReadDimensions(filePath, out var width, out var height))
        {
            return false;
        }

        string? hash = null;
        if (calculateFileHash)
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            hash = Convert.ToHexString(SHA256.HashData(stream));
        }

        database.IndexWallpaper(folderId, filePath, width, height, hash);
        return true;
    }

    public ScanResult ScanAllWatchedFolders(
        CancellationToken cancellationToken = default,
        Action<ScanProgress>? reportProgress = null)
    {
        var filesExamined = 0;
        var imagesIndexed = 0;
        var errors = 0;
        var lastReportedFileCount = 0;

        void ReportProgress(bool force = false)
        {
            if (force || filesExamined - lastReportedFileCount >= 16)
            {
                reportProgress?.Invoke(new ScanProgress(filesExamined, imagesIndexed, errors));
                lastReportedFileCount = filesExamined;
            }
        }

        foreach (var folder in database.GetWatchedFolders().Where(folder => folder.Enabled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder.FolderPath))
            {
                continue;
            }

            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(folder.FolderPath);
            while (pendingDirectories.TryPop(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(directory);
                    foreach (var filePath in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsSupportedImage(filePath))
                        {
                            continue;
                        }

                        filesExamined++;
                        try
                        {
                            if (IndexFile(folder.Id, filePath))
                            {
                                imagesIndexed++;
                            }
                            else
                            {
                                errors++;
                            }
                        }
                        catch (IOException)
                        {
                            errors++;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            errors++;
                        }
                        catch (InvalidDataException)
                        {
                            errors++;
                        }

                        ReportProgress();
                    }
                }
                catch (IOException)
                {
                    errors++;
                }
                catch (UnauthorizedAccessException)
                {
                    errors++;
                }

                if (!folder.IncludeSubfolders)
                {
                    continue;
                }

                try
                {
                    foreach (var subdirectory in Directory.EnumerateDirectories(directory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        pendingDirectories.Push(subdirectory);
                    }
                }
                catch (IOException)
                {
                    errors++;
                }
                catch (UnauthorizedAccessException)
                {
                    errors++;
                }
            }
        }

        GC.Collect();
        ReportProgress(force: true);
        return new ScanResult(filesExamined, imagesIndexed, errors);
    }
}