using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartWallpaper.Core;
using System.Windows.Forms;

namespace SmartWallpaper.Daemon;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: false, name: "Global\\SmartWallpaper.Daemon");
        var ownsMutex = false;
        try
        {
            ownsMutex = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        if (!ownsMutex)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        try
        {
            using var host = Host.CreateDefaultBuilder(args)
                .ConfigureServices(services =>
                {
                    services.AddSingleton<WallpaperDatabase>();
                    services.AddSingleton<WallpaperIndexer>();
                    services.AddSingleton<WallpaperController>();
                    services.AddSingleton<WallpaperScanCoordinator>();
                    services.AddHostedService<FolderWatcherService>();
                    services.AddHostedService<Worker>();
                    services.AddHostedService<NamedPipeServer>();
                })
                .Build();

            host.StartAsync().GetAwaiter().GetResult();
            try
            {
                Application.Run(new TrayApplicationContext(host.Services));
            }
            finally
            {
                host.StopAsync().GetAwaiter().GetResult();
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
