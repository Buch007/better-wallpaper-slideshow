using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using SmartWallpaper.Core;

namespace SmartWallpaper.UI;

internal static class DaemonClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static DaemonResponse Send(string command, WallpaperAppSettings? settings = null)
    {
        using var pipe = new NamedPipeClientStream(".", "SmartWallpaperPipe", PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(3000);

        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        writer.WriteLine(JsonSerializer.Serialize(new PipeCommand(command, settings), JsonOptions));
        var responseJson = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()
            ?? throw new IOException("The daemon closed the pipe without responding.");
        return JsonSerializer.Deserialize<DaemonResponse>(responseJson, JsonOptions)
            ?? throw new IOException("The daemon returned an invalid response.");
    }

    private sealed record PipeCommand(string Command, WallpaperAppSettings? Settings);
}

internal sealed record DaemonResponse(
    bool Success,
    string Message,
    DaemonStatus? Status,
    WallpaperScanStatus? Scan);

internal sealed record DaemonStatus(
    bool Paused,
    string? CurrentWallpaperPath,
    DateTimeOffset? LastChangedUtc,
    int IntervalSeconds,
    string PlaybackMode,
    string FitMode,
    string MultiMonitorMode);