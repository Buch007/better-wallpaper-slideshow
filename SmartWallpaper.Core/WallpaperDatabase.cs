using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SmartWallpaper.Core;

public sealed class WallpaperDatabase
{
    private const int FavoriteRepeatInterval = 3;
    private readonly string _databasePath;

    public WallpaperDatabase(string? databasePath = null)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _databasePath = Path.GetFullPath(databasePath ?? Path.Combine(localAppData, "SmartWallpaper", "state.db"));
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        Initialize();
    }

    public string DatabasePath => _databasePath;

    public IReadOnlyList<WatchedFolder> GetWatchedFolders()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, FolderPath, IncludeSubfolders, Enabled FROM WatchedFolders ORDER BY Id;";
        using var reader = command.ExecuteReader();
        var folders = new List<WatchedFolder>();
        while (reader.Read())
        {
            folders.Add(new WatchedFolder(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetBoolean(3)));
        }

        return folders;
    }

    public IReadOnlyList<FolderImageCount> GetFolderImageCounts()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.Id, COUNT(w.Id)
            FROM WatchedFolders f
            LEFT JOIN Wallpapers w ON w.FolderId = f.Id AND w.Missing = 0
            GROUP BY f.Id;
            """;
        using var reader = command.ExecuteReader();
        var counts = new List<FolderImageCount>();
        while (reader.Read())
        {
            counts.Add(new FolderImageCount(reader.GetInt32(0), reader.GetInt32(1)));
        }

        return counts;
    }

    public void DeleteWatchedFolder(int folderId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM WatchedFolders WHERE Id = @id;";
        command.Parameters.AddWithValue("@id", folderId);
        command.ExecuteNonQuery();
    }

    public void SetWatchedFolderIncludeSubfolders(int folderId, bool includeSubfolders)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE WatchedFolders SET IncludeSubfolders = @includeSubfolders WHERE Id = @id;";
        command.Parameters.AddWithValue("@includeSubfolders", includeSubfolders);
        command.Parameters.AddWithValue("@id", folderId);
        command.ExecuteNonQuery();
    }

    public int AddWatchedFolder(string folderPath, bool includeSubfolders = true)
    {
        var fullPath = Path.GetFullPath(folderPath);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO WatchedFolders (FolderPath, IncludeSubfolders, Enabled)
            VALUES (@path, @includeSubfolders, 1)
            ON CONFLICT(FolderPath) DO UPDATE SET IncludeSubfolders = excluded.IncludeSubfolders, Enabled = 1
            RETURNING Id;
            """;
        command.Parameters.AddWithValue("@path", fullPath);
        command.Parameters.AddWithValue("@includeSubfolders", includeSubfolders);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void SetWatchedFolderEnabled(int folderId, bool enabled)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE WatchedFolders SET Enabled = @enabled WHERE Id = @id;";
        command.Parameters.AddWithValue("@enabled", enabled);
        command.Parameters.AddWithValue("@id", folderId);
        command.ExecuteNonQuery();
    }

    public WallpaperAppSettings GetSettings()
    {
        using var connection = OpenConnection();
        return ReadSettings(connection, null);
    }

    public WallpaperItem? GetCurrentWallpaper()
    {
        using var connection = OpenConnection();
        var settings = ReadSettings(connection, null);
        using var sourcePathCommand = connection.CreateCommand();
        sourcePathCommand.CommandText = "SELECT Value FROM AppState WHERE Key = 'CurrentWallpaperSourcePath';";
        var sourcePath = sourcePathCommand.ExecuteScalar() as string;
        var currentPath = string.IsNullOrWhiteSpace(sourcePath) ? settings.CurrentWallpaperPath : sourcePath;
        if (string.IsNullOrWhiteSpace(currentPath))
        {
            return null;
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, FolderId, FilePath, FileName, Width, Height, AspectRatio, FileHash,
                   CycleNumber, ShuffleOrder, Shown, Missing, IsFavorite
            FROM Wallpapers
            WHERE FilePath = @path COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("@path", currentPath);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWallpaper(reader) : null;
    }

    public WallpaperCycleProgress GetCurrentCycleProgress()
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var settings = ReadSettings(connection, transaction);
        var shown = CountWallpapers(connection, transaction, settings.CurrentCycleNumber, settings.OrientationFilter, shown: true);
        var total = CountWallpapers(connection, transaction, settings.CurrentCycleNumber, settings.OrientationFilter, shown: null);
        transaction.Commit();
        return new WallpaperCycleProgress(shown, total);
    }

    public void ReshuffleCurrentCycle()
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        var cycleNumber = ReadCurrentCycleNumber(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE Wallpapers SET ShuffleOrder = (random() & 2147483647) WHERE CycleNumber = @cycleNumber AND Missing = 0;";
        command.Parameters.AddWithValue("@cycleNumber", cycleNumber);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void SaveSettings(WallpaperAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.IntervalSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "The interval must be greater than zero.");
        }

        if (settings.CurrentCycleNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "The cycle number must be at least one.");
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CurrentWallpaperPath"] = settings.CurrentWallpaperPath ?? string.Empty,
            ["LastChangedUtc"] = settings.LastChangedUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            ["IntervalSeconds"] = settings.IntervalSeconds.ToString(CultureInfo.InvariantCulture),
            ["PlaybackMode"] = settings.PlaybackMode.ToString(),
            ["FitMode"] = settings.FitMode.ToString(),
            ["MultiMonitorMode"] = settings.MultiMonitorMode.ToString(),
            ["OrientationFilter"] = settings.OrientationFilter.ToString(),
            ["PauseOnFullscreen"] = settings.PauseOnFullscreen.ToString(CultureInfo.InvariantCulture),
            ["CurrentCycleNumber"] = settings.CurrentCycleNumber.ToString(CultureInfo.InvariantCulture)
        };

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var (key, value) in values)
        {
            SetAppState(connection, transaction, key, value);
        }

        transaction.Commit();
    }

    public IReadOnlyList<WallpaperItem> GetWallpapers()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, FolderId, FilePath, FileName, Width, Height, AspectRatio, FileHash,
                   CycleNumber, ShuffleOrder, Shown, Missing, IsFavorite
            FROM Wallpapers
            ORDER BY FilePath COLLATE NOCASE;
            """;
        using var reader = command.ExecuteReader();
        var wallpapers = new List<WallpaperItem>();
        while (reader.Read())
        {
            wallpapers.Add(ReadWallpaper(reader));
        }

        return wallpapers;
    }

    public int GetWallpaperGalleryCount()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Wallpapers WHERE Missing = 0;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<WallpaperGalleryItem> GetWallpaperGalleryPage(int offset, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (pageSize is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "The page size must be between 1 and 500.");
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, FilePath, FileName, Width, Height, IsFavorite
            FROM Wallpapers
            WHERE Missing = 0
            ORDER BY FilePath COLLATE NOCASE
            LIMIT @pageSize OFFSET @offset;
            """;
        command.Parameters.AddWithValue("@pageSize", pageSize);
        command.Parameters.AddWithValue("@offset", offset);
        using var reader = command.ExecuteReader();
        var wallpapers = new List<WallpaperGalleryItem>(pageSize);
        while (reader.Read())
        {
            wallpapers.Add(new WallpaperGalleryItem(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetBoolean(5)));
        }

        return wallpapers;
    }

    public bool DeleteWallpaper(int wallpaperId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Wallpapers WHERE Id = @id;";
        command.Parameters.AddWithValue("@id", wallpaperId);
        return command.ExecuteNonQuery() > 0;
    }

    public bool SetWallpaperFavorite(int wallpaperId, bool isFavorite)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Wallpapers SET IsFavorite = @isFavorite WHERE Id = @id AND Missing = 0;";
        command.Parameters.AddWithValue("@isFavorite", isFavorite);
        command.Parameters.AddWithValue("@id", wallpaperId);
        return command.ExecuteNonQuery() > 0;
    }

    public void IndexWallpaper(int folderId, string filePath, int width, int height, string? fileHash)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }

        var fullPath = Path.GetFullPath(filePath);
        using var connection = OpenConnection();
        var cycleNumber = ReadCurrentCycleNumber(connection, null);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Wallpapers (
                FolderId, FilePath, FileName, Width, Height, AspectRatio, FileHash,
                CycleNumber, ShuffleOrder, Shown, Missing)
            VALUES (
                @folderId, @filePath, @fileName, @width, @height, @aspectRatio, @fileHash,
                @cycleNumber, @shuffleOrder, 0, 0)
            ON CONFLICT(FilePath) DO UPDATE SET
                FolderId = excluded.FolderId,
                FileName = excluded.FileName,
                Width = excluded.Width,
                Height = excluded.Height,
                AspectRatio = excluded.AspectRatio,
                FileHash = excluded.FileHash,
                CycleNumber = CASE WHEN Wallpapers.Missing = 1 THEN excluded.CycleNumber ELSE Wallpapers.CycleNumber END,
                ShuffleOrder = CASE WHEN Wallpapers.Missing = 1 THEN excluded.ShuffleOrder ELSE Wallpapers.ShuffleOrder END,
                Shown = CASE WHEN Wallpapers.Missing = 1 THEN 0 ELSE Wallpapers.Shown END,
                Missing = 0;
            """;
        command.Parameters.AddWithValue("@folderId", folderId);
        command.Parameters.AddWithValue("@filePath", fullPath);
        command.Parameters.AddWithValue("@fileName", Path.GetFileName(fullPath));
        command.Parameters.AddWithValue("@width", width);
        command.Parameters.AddWithValue("@height", height);
        command.Parameters.AddWithValue("@aspectRatio", (double)width / height);
        command.Parameters.AddWithValue("@fileHash", (object?)fileHash ?? DBNull.Value);
        command.Parameters.AddWithValue("@cycleNumber", cycleNumber);
        command.Parameters.AddWithValue("@shuffleOrder", Random.Shared.Next(int.MaxValue));
        command.ExecuteNonQuery();
    }

    public WallpaperItem? GetNextWallpaper(bool advanceFavoriteSchedule = true)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        var settings = ReadSettings(connection, transaction);
        var cycleNumber = settings.CurrentCycleNumber;

        while (true)
        {
            var candidate = GetNextUnshownWallpaper(connection, transaction, cycleNumber, settings);
            if (candidate is not null)
            {
                if (!File.Exists(candidate.FilePath))
                {
                    MarkMissing(connection, transaction, candidate.Id);
                    continue;
                }
            }

            var selected = candidate;
            var isFavoriteRepeat = false;
            if (advanceFavoriteSchedule && candidate is not null && ReadFavoriteRepeatCount(connection, transaction) >= FavoriteRepeatInterval)
            {
                var currentPath = ReadCurrentWallpaperSourcePath(connection, transaction, settings);
                var favorite = GetFavoriteWallpaperForRepeat(connection, transaction, cycleNumber, settings, currentPath);
                if (favorite is not null && favorite.Id != candidate.Id)
                {
                    if (!File.Exists(favorite.FilePath))
                    {
                        MarkMissing(connection, transaction, favorite.Id);
                        continue;
                    }

                    selected = favorite;
                    isFavoriteRepeat = true;
                }
            }

            if (selected is not null)
            {
                if (!isFavoriteRepeat)
                {
                    using var markShown = connection.CreateCommand();
                    markShown.Transaction = transaction;
                    markShown.CommandText = "UPDATE Wallpapers SET Shown = 1 WHERE Id = @id AND Missing = 0;";
                    markShown.Parameters.AddWithValue("@id", selected.Id);
                    markShown.ExecuteNonQuery();
                }

                if (advanceFavoriteSchedule)
                {
                    var repeatCount = isFavoriteRepeat
                        ? 0
                        : Math.Min(ReadFavoriteRepeatCount(connection, transaction) + 1, FavoriteRepeatInterval);
                    SetAppState(connection, transaction, "WallpaperChangesSinceFavoriteRepeat", repeatCount.ToString(CultureInfo.InvariantCulture));
                }
                SetAppState(connection, transaction, "CurrentWallpaperPath", selected.FilePath);
                SetAppState(connection, transaction, "LastChangedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                transaction.Commit();
                return selected;
            }

            MarkMissingFilesInCycle(connection, transaction, cycleNumber);
            var validCount = CountWallpapers(connection, transaction, cycleNumber, settings.OrientationFilter, shown: null);
            if (validCount == 0)
            {
                transaction.Commit();
                return null;
            }

            var shownCount = CountWallpapers(connection, transaction, cycleNumber, settings.OrientationFilter, shown: true);
            if (shownCount < validCount)
            {
                transaction.Commit();
                return null;
            }

            cycleNumber++;
            using (var reset = connection.CreateCommand())
            {
                reset.Transaction = transaction;
                reset.CommandText = """
                    UPDATE Wallpapers
                    SET CycleNumber = @cycleNumber,
                        Shown = 0,
                        ShuffleOrder = (random() & 2147483647)
                    WHERE Missing = 0;
                    """;
                reset.Parameters.AddWithValue("@cycleNumber", cycleNumber);
                reset.ExecuteNonQuery();
            }

            SetAppState(connection, transaction, "CurrentCycleNumber", cycleNumber.ToString(CultureInfo.InvariantCulture));
        }
    }

    public WallpaperItem? GetPreviousWallpaper()
    {
        using var connection = OpenConnection();
        var settings = ReadSettings(connection, null);
        if (settings.CurrentWallpaperPath is null)
        {
            return null;
        }

        var currentFilePath = settings.CurrentWallpaperPath;
        using (var sourcePath = connection.CreateCommand())
        {
            sourcePath.CommandText = "SELECT Value FROM AppState WHERE Key = 'CurrentWallpaperSourcePath';";
            var sourceValue = sourcePath.ExecuteScalar() as string;
            if (!string.IsNullOrEmpty(sourceValue))
            {
                currentFilePath = sourceValue;
            }
        }

        WallpaperItem? current;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT Id, FolderId, FilePath, FileName, Width, Height, AspectRatio, FileHash,
                       CycleNumber, ShuffleOrder, Shown, Missing, IsFavorite
                FROM Wallpapers
                WHERE FilePath = @path COLLATE NOCASE;
                """;
            command.Parameters.AddWithValue("@path", currentFilePath);
            using var reader = command.ExecuteReader();
            current = reader.Read() ? ReadWallpaper(reader) : null;
        }

        if (current is null)
        {
            return null;
        }

        var orderBy = settings.PlaybackMode == PlaybackMode.Sequential
            ? "w.FilePath COLLATE NOCASE DESC, w.Id DESC"
            : "w.ShuffleOrder DESC, w.FilePath COLLATE NOCASE DESC, w.Id DESC";
        var beforeCurrent = settings.PlaybackMode == PlaybackMode.Sequential
            ? "w.FilePath COLLATE NOCASE < @currentPath"
            : "(w.ShuffleOrder < @shuffleOrder OR (w.ShuffleOrder = @shuffleOrder AND w.FilePath COLLATE NOCASE < @currentPath))";

        using var previous = connection.CreateCommand();
        previous.CommandText = $"""
            SELECT w.Id, w.FolderId, w.FilePath, w.FileName, w.Width, w.Height, w.AspectRatio, w.FileHash,
                   w.CycleNumber, w.ShuffleOrder, w.Shown, w.Missing, w.IsFavorite
            FROM Wallpapers w
            INNER JOIN WatchedFolders f ON f.Id = w.FolderId AND f.Enabled = 1
            WHERE w.CycleNumber = @cycleNumber AND w.Missing = 0
              AND (@orientation = 0 OR (@orientation = 1 AND w.Width >= w.Height) OR (@orientation = 2 AND w.Height > w.Width))
              AND {beforeCurrent}
            ORDER BY {orderBy}
            """;
        previous.Parameters.AddWithValue("@cycleNumber", current.CycleNumber);
        previous.Parameters.AddWithValue("@orientation", (int)settings.OrientationFilter);
        previous.Parameters.AddWithValue("@currentPath", current.FilePath);
        previous.Parameters.AddWithValue("@shuffleOrder", current.ShuffleOrder);
        var missingPaths = new List<string>();
        WallpaperItem? existingPrevious = null;
        using (var reader = previous.ExecuteReader())
        {
            while (reader.Read())
            {
                var candidate = ReadWallpaper(reader);
                if (File.Exists(candidate.FilePath))
                {
                    existingPrevious = candidate;
                    break;
                }

                missingPaths.Add(candidate.FilePath);
            }
        }

        foreach (var missingPath in missingPaths)
        {
            MarkWallpaperMissing(missingPath);
        }

        if (existingPrevious is not null)
        {
            return existingPrevious;
        }

        using var wrap = connection.CreateCommand();
        wrap.CommandText = $"""
            SELECT w.Id, w.FolderId, w.FilePath, w.FileName, w.Width, w.Height, w.AspectRatio, w.FileHash,
                   w.CycleNumber, w.ShuffleOrder, w.Shown, w.Missing, w.IsFavorite
            FROM Wallpapers w
            INNER JOIN WatchedFolders f ON f.Id = w.FolderId AND f.Enabled = 1
            WHERE w.CycleNumber = @cycleNumber AND w.Missing = 0
              AND w.FilePath COLLATE NOCASE <> @currentPath COLLATE NOCASE
              AND (@orientation = 0 OR (@orientation = 1 AND w.Width >= w.Height) OR (@orientation = 2 AND w.Height > w.Width))
            ORDER BY {orderBy}
            """;
        wrap.Parameters.AddWithValue("@cycleNumber", current.CycleNumber);
        wrap.Parameters.AddWithValue("@currentPath", current.FilePath);
        wrap.Parameters.AddWithValue("@orientation", (int)settings.OrientationFilter);
        using var wrapReader = wrap.ExecuteReader();
        missingPaths.Clear();
        WallpaperItem? wrappedPrevious = null;
        while (wrapReader.Read())
        {
            var candidate = ReadWallpaper(wrapReader);
            if (File.Exists(candidate.FilePath))
            {
                wrappedPrevious = candidate;
                break;
            }

            missingPaths.Add(candidate.FilePath);
        }

        wrapReader.Close();
        foreach (var missingPath in missingPaths)
        {
            MarkWallpaperMissing(missingPath);
        }

        return wrappedPrevious;
    }

    public void SetCurrentWallpaper(string? filePath, DateTimeOffset changedUtc, string? sourceFilePath = null)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        SetAppState(connection, transaction, "CurrentWallpaperPath", filePath ?? string.Empty);
        SetAppState(connection, transaction, "CurrentWallpaperSourcePath", sourceFilePath ?? filePath ?? string.Empty);
        SetAppState(connection, transaction, "LastChangedUtc", changedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        transaction.Commit();
    }

    public void MarkWallpaperMissing(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Wallpapers SET Missing = 1 WHERE FilePath = @path COLLATE NOCASE;";
        command.Parameters.AddWithValue("@path", fullPath);
        command.ExecuteNonQuery();
    }

    public void MarkWallpapersMissingUnderPath(string directoryPath)
    {
        var fullPath = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = fullPath + Path.DirectorySeparatorChar;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Wallpapers SET Missing = 1
            WHERE FilePath = @path COLLATE NOCASE
               OR substr(FilePath, 1, length(@prefix)) = @prefix COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("@path", fullPath);
        command.Parameters.AddWithValue("@prefix", prefix);
        command.ExecuteNonQuery();
    }

    private void Initialize()
    {
        using var connection = OpenConnection();
        using (var journalMode = connection.CreateCommand())
        {
            journalMode.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
            journalMode.ExecuteNonQuery();
        }

        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                CREATE TABLE IF NOT EXISTS WatchedFolders (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FolderPath TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    IncludeSubfolders INTEGER NOT NULL DEFAULT 1,
                    Enabled INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS Wallpapers (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FolderId INTEGER NOT NULL REFERENCES WatchedFolders(Id) ON DELETE CASCADE,
                    FilePath TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    FileName TEXT NOT NULL,
                    Width INTEGER NOT NULL,
                    Height INTEGER NOT NULL,
                    AspectRatio REAL NOT NULL,
                    FileHash TEXT,
                    CycleNumber INTEGER NOT NULL DEFAULT 1,
                    ShuffleOrder INTEGER NOT NULL,
                    Shown INTEGER NOT NULL DEFAULT 0,
                    Missing INTEGER NOT NULL DEFAULT 0,
                    IsFavorite INTEGER NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS IX_Wallpapers_CycleShownMissing
                    ON Wallpapers (CycleNumber, Shown, Missing);

                CREATE TABLE IF NOT EXISTS AppState (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );
                """;
            schema.ExecuteNonQuery();
        }

        MigrateSchema(connection);

        var defaults = WallpaperAppSettings.Default;
        var defaultValues = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CurrentWallpaperPath"] = string.Empty,
            ["LastChangedUtc"] = string.Empty,
            ["IntervalSeconds"] = defaults.IntervalSeconds.ToString(CultureInfo.InvariantCulture),
            ["PlaybackMode"] = defaults.PlaybackMode.ToString(),
            ["FitMode"] = defaults.FitMode.ToString(),
            ["MultiMonitorMode"] = defaults.MultiMonitorMode.ToString(),
            ["OrientationFilter"] = defaults.OrientationFilter.ToString(),
            ["PauseOnFullscreen"] = defaults.PauseOnFullscreen.ToString(CultureInfo.InvariantCulture),
            ["CurrentCycleNumber"] = defaults.CurrentCycleNumber.ToString(CultureInfo.InvariantCulture),
            ["WallpaperChangesSinceFavoriteRepeat"] = "0"
        };

        using var transaction = connection.BeginTransaction();
        foreach (var (key, value) in defaultValues)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO AppState (Key, Value) VALUES (@key, @value) ON CONFLICT(Key) DO NOTHING;";
            command.Parameters.AddWithValue("@key", key);
            command.Parameters.AddWithValue("@value", value);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static void MigrateSchema(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        var hasFileHash = false;
        var hasIsFavorite = false;
        using (var columns = connection.CreateCommand())
        {
            columns.Transaction = transaction;
            columns.CommandText = "PRAGMA table_info(Wallpapers);";
            using var reader = columns.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "FileHash", StringComparison.OrdinalIgnoreCase))
                {
                    hasFileHash = true;
                }

                if (string.Equals(reader.GetString(1), "IsFavorite", StringComparison.OrdinalIgnoreCase))
                {
                    hasIsFavorite = true;
                }
            }
        }

        if (!hasFileHash)
        {
            using var addFileHash = connection.CreateCommand();
            addFileHash.Transaction = transaction;
            addFileHash.CommandText = "ALTER TABLE Wallpapers ADD COLUMN FileHash TEXT;";
            addFileHash.ExecuteNonQuery();
        }

        if (!hasIsFavorite)
        {
            using var addFavorite = connection.CreateCommand();
            addFavorite.Transaction = transaction;
            addFavorite.CommandText = "ALTER TABLE Wallpapers ADD COLUMN IsFavorite INTEGER NOT NULL DEFAULT 0;";
            addFavorite.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static WallpaperAppSettings ReadSettings(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Key, Value FROM AppState;";
        using var reader = command.ExecuteReader();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        var defaults = WallpaperAppSettings.Default;
        var currentPath = ReadValue(values, "CurrentWallpaperPath");
        var changed = DateTimeOffset.TryParse(
            ReadValue(values, "LastChangedUtc"),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsedChanged)
            ? parsedChanged
            : (DateTimeOffset?)null;

        return new WallpaperAppSettings(
            string.IsNullOrEmpty(currentPath) ? null : currentPath,
            changed,
            int.TryParse(ReadValue(values, "IntervalSeconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var interval) && interval > 0
                ? interval
                : defaults.IntervalSeconds,
            ParseEnum(values, "PlaybackMode", defaults.PlaybackMode),
            ParseEnum(values, "FitMode", defaults.FitMode),
            ParseEnum(values, "MultiMonitorMode", defaults.MultiMonitorMode),
            ParseEnum(values, "OrientationFilter", defaults.OrientationFilter),
            bool.TryParse(ReadValue(values, "PauseOnFullscreen"), out var pauseOnFullscreen) ? pauseOnFullscreen : defaults.PauseOnFullscreen,
            long.TryParse(ReadValue(values, "CurrentCycleNumber"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cycleNumber) && cycleNumber > 0
                ? cycleNumber
                : defaults.CurrentCycleNumber);
    }

    private static string ReadValue(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static TEnum ParseEnum<TEnum>(IReadOnlyDictionary<string, string> values, string key, TEnum defaultValue)
        where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(ReadValue(values, key), ignoreCase: true, out var parsed) ? parsed : defaultValue;

    private static long ReadCurrentCycleNumber(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT CAST(Value AS INTEGER) FROM AppState WHERE Key = 'CurrentCycleNumber';";
        return Convert.ToInt64(command.ExecuteScalar() ?? 1L, CultureInfo.InvariantCulture);
    }

    private static int ReadFavoriteRepeatCount(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Value FROM AppState WHERE Key = 'WallpaperChangesSinceFavoriteRepeat';";
        var value = command.ExecuteScalar() as string;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
            ? Math.Clamp(count, 0, FavoriteRepeatInterval)
            : 0;
    }

    private static string? ReadCurrentWallpaperSourcePath(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WallpaperAppSettings settings)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Value FROM AppState WHERE Key = 'CurrentWallpaperSourcePath';";
        var sourcePath = command.ExecuteScalar() as string;
        return string.IsNullOrWhiteSpace(sourcePath) ? settings.CurrentWallpaperPath : sourcePath;
    }

    private static WallpaperItem? GetFavoriteWallpaperForRepeat(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long cycleNumber,
        WallpaperAppSettings settings,
        string? currentPath)
    {
        var orderBy = settings.PlaybackMode == PlaybackMode.Sequential
            ? "w.FilePath COLLATE NOCASE, w.Id"
            : "w.ShuffleOrder, w.FilePath COLLATE NOCASE, w.Id";
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT w.Id, w.FolderId, w.FilePath, w.FileName, w.Width, w.Height, w.AspectRatio, w.FileHash,
                   w.CycleNumber, w.ShuffleOrder, w.Shown, w.Missing, w.IsFavorite
            FROM Wallpapers w
            INNER JOIN WatchedFolders f ON f.Id = w.FolderId AND f.Enabled = 1
            WHERE w.CycleNumber = @cycleNumber AND w.IsFavorite = 1 AND w.Missing = 0
              AND (@currentPath IS NULL OR w.FilePath COLLATE NOCASE <> @currentPath)
              AND (@orientation = 0 OR (@orientation = 1 AND w.Width >= w.Height) OR (@orientation = 2 AND w.Height > w.Width))
            ORDER BY {orderBy}
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("@cycleNumber", cycleNumber);
        command.Parameters.AddWithValue("@currentPath", (object?)currentPath ?? DBNull.Value);
        command.Parameters.AddWithValue("@orientation", (int)settings.OrientationFilter);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWallpaper(reader) : null;
    }

    private static WallpaperItem? GetNextUnshownWallpaper(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long cycleNumber,
        WallpaperAppSettings settings)
    {
        var orderBy = settings.PlaybackMode == PlaybackMode.Sequential
            ? "w.FilePath COLLATE NOCASE, w.Id"
            : "w.ShuffleOrder, w.FilePath COLLATE NOCASE, w.Id";
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT w.Id, w.FolderId, w.FilePath, w.FileName, w.Width, w.Height, w.AspectRatio, w.FileHash,
                   w.CycleNumber, w.ShuffleOrder, w.Shown, w.Missing, w.IsFavorite
            FROM Wallpapers w
            INNER JOIN WatchedFolders f ON f.Id = w.FolderId AND f.Enabled = 1
            WHERE w.CycleNumber = @cycleNumber AND w.Shown = 0 AND w.Missing = 0
              AND (@orientation = 0 OR (@orientation = 1 AND w.Width >= w.Height) OR (@orientation = 2 AND w.Height > w.Width))
            ORDER BY {orderBy}
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("@cycleNumber", cycleNumber);
        command.Parameters.AddWithValue("@orientation", (int)settings.OrientationFilter);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWallpaper(reader) : null;
    }

    private static int CountWallpapers(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long cycleNumber,
        OrientationFilter orientation,
        bool? shown)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*)
            FROM Wallpapers w
            INNER JOIN WatchedFolders f ON f.Id = w.FolderId AND f.Enabled = 1
            WHERE w.CycleNumber = @cycleNumber AND w.Missing = 0
              AND (@shown IS NULL OR w.Shown = @shown)
              AND (@orientation = 0 OR (@orientation = 1 AND w.Width >= w.Height) OR (@orientation = 2 AND w.Height > w.Width));
            """;
        command.Parameters.AddWithValue("@cycleNumber", cycleNumber);
        command.Parameters.AddWithValue("@shown", shown.HasValue ? shown.Value : DBNull.Value);
        command.Parameters.AddWithValue("@orientation", (int)orientation);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void MarkMissingFilesInCycle(SqliteConnection connection, SqliteTransaction transaction, long cycleNumber)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT w.Id, w.FilePath
            FROM Wallpapers w
            INNER JOIN WatchedFolders f ON f.Id = w.FolderId AND f.Enabled = 1
            WHERE w.CycleNumber = @cycleNumber AND w.Missing = 0;
            """;
        command.Parameters.AddWithValue("@cycleNumber", cycleNumber);
        using var reader = command.ExecuteReader();
        var missingIds = new List<int>();
        while (reader.Read())
        {
            if (!File.Exists(reader.GetString(1)))
            {
                missingIds.Add(reader.GetInt32(0));
            }
        }

        foreach (var id in missingIds)
        {
            MarkMissing(connection, transaction, id);
        }
    }

    private static void MarkMissing(SqliteConnection connection, SqliteTransaction transaction, int wallpaperId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE Wallpapers SET Missing = 1 WHERE Id = @id;";
        command.Parameters.AddWithValue("@id", wallpaperId);
        command.ExecuteNonQuery();
    }

    private static void SetAppState(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO AppState (Key, Value) VALUES (@key, @value)
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
            """;
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@value", value);
        command.ExecuteNonQuery();
    }

    private static WallpaperItem ReadWallpaper(SqliteDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetInt32(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt32(4),
        reader.GetInt32(5),
        reader.GetDouble(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.GetInt64(8),
        reader.GetInt32(9),
        reader.GetBoolean(10),
        reader.GetBoolean(11),
        reader.GetBoolean(12));
}