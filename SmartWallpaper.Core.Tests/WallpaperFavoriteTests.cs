using Microsoft.Data.Sqlite;
using SmartWallpaper.Core;
using Xunit;

namespace SmartWallpaper.Core.Tests;

public sealed class WallpaperFavoriteTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), $"SmartWallpaper.Tests.{Guid.NewGuid():N}");

    [Fact]
    public void FavoriteRepeatsBeforeCycleCompletesWithoutIncreasingCycleProgress()
    {
        var (database, wallpaperIds, _) = CreateLibrary("01-favorite.jpg", "02-regular.jpg", "03-regular.jpg", "04-regular.jpg");
        Assert.True(database.SetWallpaperFavorite(wallpaperIds["01-favorite.jpg"], true));

        Assert.Equal("01-favorite.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("02-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("03-regular.jpg", database.GetNextWallpaper()!.FileName);

        var repeatedFavorite = database.GetNextWallpaper();

        Assert.NotNull(repeatedFavorite);
        Assert.Equal("01-favorite.jpg", repeatedFavorite.FileName);
        Assert.True(repeatedFavorite.IsFavorite);
        Assert.Equal(new WallpaperCycleProgress(3, 4), database.GetCurrentCycleProgress());
        Assert.Equal("04-regular.jpg", database.GetNextWallpaper()!.FileName);
    }

    [Fact]
    public void AdditionalMonitorSelectionsDoNotAdvanceFavoriteRepeatSchedule()
    {
        var (database, wallpaperIds, _) = CreateLibrary("01-favorite.jpg", "02-regular.jpg", "03-regular.jpg", "04-regular.jpg", "05-regular.jpg");
        Assert.True(database.SetWallpaperFavorite(wallpaperIds["01-favorite.jpg"], true));

        Assert.Equal("01-favorite.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("02-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("03-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("04-regular.jpg", database.GetNextWallpaper(advanceFavoriteSchedule: false)!.FileName);

        Assert.Equal("01-favorite.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal(new WallpaperCycleProgress(4, 5), database.GetCurrentCycleProgress());
    }

    [Fact]
    public void PendingFavoriteRepeatsShortlyAfterCycleBoundaryInsteadOfWaitingAnotherCycle()
    {
        var (database, wallpaperIds, _) = CreateLibrary("01-regular.jpg", "02-regular.jpg", "03-regular.jpg", "04-favorite.jpg");
        Assert.True(database.SetWallpaperFavorite(wallpaperIds["04-favorite.jpg"], true));

        Assert.Equal("01-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("02-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("03-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("04-favorite.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal(new WallpaperCycleProgress(4, 4), database.GetCurrentCycleProgress());

        Assert.Equal("01-regular.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("04-favorite.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal(new WallpaperCycleProgress(1, 4), database.GetCurrentCycleProgress());
    }

    [Fact]
    public void FavoriteSettingPersistsAndAppearsInGallery()
    {
        var (database, wallpaperIds, databasePath) = CreateLibrary("favorite.jpg");
        var wallpaperId = wallpaperIds["favorite.jpg"];
        Assert.False(database.GetWallpaperGalleryPage(0, 10).Single().IsFavorite);

        Assert.True(database.SetWallpaperFavorite(wallpaperId, true));

        var reopenedDatabase = new WallpaperDatabase(databasePath);
        Assert.True(reopenedDatabase.GetWallpaperGalleryPage(0, 10).Single().IsFavorite);
        Assert.True(database.SetWallpaperFavorite(wallpaperId, false));
        Assert.False(reopenedDatabase.GetWallpaperGalleryPage(0, 10).Single().IsFavorite);
    }

    [Fact]
    public void ExistingDatabaseMigratesAndKeepsFavoritesOffByDefault()
    {
        Directory.CreateDirectory(_testDirectory);
        var imageDirectory = Path.Combine(_testDirectory, "images");
        Directory.CreateDirectory(imageDirectory);
        var imagePath = Path.Combine(imageDirectory, "existing.jpg");
        File.WriteAllBytes(imagePath, []);
        var databasePath = Path.Combine(_testDirectory, "legacy.db");

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE WatchedFolders (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FolderPath TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    IncludeSubfolders INTEGER NOT NULL DEFAULT 1,
                    Enabled INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE Wallpapers (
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
                    Missing INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO WatchedFolders (FolderPath, IncludeSubfolders, Enabled)
                VALUES ($folder, 1, 1);
                INSERT INTO Wallpapers (FolderId, FilePath, FileName, Width, Height, AspectRatio, CycleNumber, ShuffleOrder)
                VALUES (1, $path, 'existing.jpg', 1920, 1080, 1.7778, 1, 1);
                """;
            command.Parameters.AddWithValue("$folder", imageDirectory);
            command.Parameters.AddWithValue("$path", imagePath);
            command.ExecuteNonQuery();
        }

        var database = new WallpaperDatabase(databasePath);

        var wallpaper = Assert.Single(database.GetWallpaperGalleryPage(0, 10));
        Assert.Equal("existing.jpg", wallpaper.FileName);
        Assert.False(wallpaper.IsFavorite);
    }

    [Fact]
    public void NonFavoritesKeepTheExistingNoRepeatCycle()
    {
        var (database, _, _) = CreateLibrary("01.jpg", "02.jpg");

        Assert.Equal("01.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("02.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal("01.jpg", database.GetNextWallpaper()!.FileName);
        Assert.Equal(new WallpaperCycleProgress(1, 2), database.GetCurrentCycleProgress());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    private (WallpaperDatabase Database, Dictionary<string, int> WallpaperIds, string DatabasePath) CreateLibrary(params string[] fileNames)
    {
        Directory.CreateDirectory(_testDirectory);
        var imageDirectory = Path.Combine(_testDirectory, "images");
        Directory.CreateDirectory(imageDirectory);
        var databasePath = Path.Combine(_testDirectory, "state.db");
        var database = new WallpaperDatabase(databasePath);
        var folderId = database.AddWatchedFolder(imageDirectory);
        var wallpaperIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var fileName in fileNames)
        {
            var filePath = Path.Combine(imageDirectory, fileName);
            File.WriteAllBytes(filePath, []);
            database.IndexWallpaper(folderId, filePath, 1920, 1080, null);
            wallpaperIds[fileName] = database.GetWallpaperGalleryPage(0, 500).Single(item => item.FileName == fileName).Id;
        }

        database.SaveSettings(database.GetSettings() with { PlaybackMode = PlaybackMode.Sequential });
        return (database, wallpaperIds, databasePath);
    }
}