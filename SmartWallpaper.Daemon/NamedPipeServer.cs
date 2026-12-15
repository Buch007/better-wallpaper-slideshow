using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartWallpaper.Core;

namespace SmartWallpaper.Daemon;

internal sealed class NamedPipeServer(
    WallpaperController controller,
    WallpaperScanCoordinator scanCoordinator,
    ILogger<NamedPipeServer> logger) : BackgroundService
{
    private const string PipeName = "SmartWallpaperPipe";
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                PipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(stoppingToken).ConfigureAwait(false);
                var response = line is null
                    ? new PipeResponse(false, "The command was empty.")
                    : ProcessCommand(line, stoppingToken);
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (IOException exception)
            {
                logger.LogDebug(exception, "The named pipe client disconnected.");
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Named pipe command processing failed.");
            }
        }
    }

    private PipeResponse ProcessCommand(string json, CancellationToken stoppingToken)
    {
        PipeCommand? command;
        try
        {
            command = JsonSerializer.Deserialize<PipeCommand>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            return new PipeResponse(false, $"Invalid command JSON: {exception.Message}");
        }

        if (command?.Command is null)
        {
            return new PipeResponse(false, "A command name is required.");
        }

        try
        {
            switch (command.Command.ToUpperInvariant())
            {
                case "NEXT":
                    var next = controller.ApplyNext();
                    return next is null
                        ? new PipeResponse(false, "No indexed wallpapers are available.")
                        : new PipeResponse(true, $"Showing {next.FileName}.", controller.GetStatus());
                case "PREVIOUS":
                    var previous = controller.ApplyPrevious();
                    return previous is null
                        ? new PipeResponse(false, "No previous wallpaper is available.")
                        : new PipeResponse(true, $"Showing {previous.FileName}.", controller.GetStatus());
                case "RESHUFFLE_CYCLE":
                    controller.ReshuffleCycle();
                    return new PipeResponse(true, "The current cycle has been reshuffled.", controller.GetStatus());
                case "APPLY_SETTINGS":
                    if (command.Settings is null)
                    {
                        return new PipeResponse(false, "Settings are required for APPLY_SETTINGS.");
                    }

                    controller.ApplySettings(command.Settings);
                    return new PipeResponse(true, "Settings applied.", controller.GetStatus());
                case "RESCAN_FOLDERS":
                    var started = scanCoordinator.TryStart(stoppingToken);
                    return new PipeResponse(
                        true,
                        started ? "Folder scan started." : "A folder scan is running; another scan will follow.",
                        controller.GetStatus(),
                        scanCoordinator.GetStatus());
                case "TOGGLE_PAUSE":
                    var paused = controller.TogglePause();
                    return new PipeResponse(true, paused ? "Wallpaper changes paused." : "Wallpaper changes resumed.", controller.GetStatus());
                case "GET_STATUS":
                    return new PipeResponse(true, "SmartWallpaper status.", controller.GetStatus(), scanCoordinator.GetStatus());
                default:
                    return new PipeResponse(false, $"Unknown command: {command.Command}");
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Command {Command} failed.", command.Command);
            return new PipeResponse(false, exception.Message);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed record PipeCommand(string Command, WallpaperAppSettings? Settings = null);

    private sealed record PipeResponse(
        bool Success,
        string Message,
        WallpaperStatus? Status = null,
        WallpaperScanStatus? Scan = null);
}