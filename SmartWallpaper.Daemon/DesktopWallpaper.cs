using System.Runtime.InteropServices;
using SmartWallpaper.Core;

namespace SmartWallpaper.Daemon;

internal static class DesktopWallpaper
{
    private static readonly Guid DesktopWallpaperClassId = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");

    public static string? GetCurrentWallpaper(bool sameOnAllMonitors)
    {
        return WithDesktopWallpaper(wallpaper =>
        {
            if (sameOnAllMonitors)
            {
                var sharedWallpaper = GetWallpaperPath(wallpaper, null);
                if (!string.IsNullOrEmpty(sharedWallpaper))
                {
                    return sharedWallpaper;
                }
            }

            var monitorCount = GetMonitorCount(wallpaper);
            if (monitorCount == 0)
            {
                return GetWallpaperPath(wallpaper, null);
            }

            var firstMonitor = GetMonitorId(wallpaper, 0);
            return GetWallpaperPath(wallpaper, firstMonitor);
        });
    }

    public static IReadOnlyDictionary<string, string> GetCurrentWallpapers()
    {
        return WithDesktopWallpaper(wallpaper =>
        {
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var monitorCount = GetMonitorCount(wallpaper);
            for (uint index = 0; index < monitorCount; index++)
            {
                var monitorId = GetMonitorId(wallpaper, index);
                var path = GetWallpaperPath(wallpaper, monitorId);
                if (!string.IsNullOrEmpty(path))
                {
                    paths[monitorId] = path;
                }
            }

            return paths;
        });
    }

    public static IReadOnlyList<string> GetMonitorIds()
    {
        return WithDesktopWallpaper(wallpaper =>
        {
            var monitorCount = GetMonitorCount(wallpaper);
            var monitorIds = new List<string>(checked((int)monitorCount));
            for (uint index = 0; index < monitorCount; index++)
            {
                monitorIds.Add(GetMonitorId(wallpaper, index));
            }

            return monitorIds;
        });
    }

    public static void Apply(IReadOnlyList<(string? MonitorId, string FilePath)> wallpapers, FitMode fitMode)
    {
        WithDesktopWallpaper(wallpaper =>
        {
            wallpaper.SetPosition(ToNativePosition(fitMode));
            foreach (var (monitorId, filePath) in wallpapers)
            {
                wallpaper.SetWallpaper(monitorId, filePath);
            }

            return true;
        });
    }

    public static bool IsFullscreenWindowActive()
    {
        return SHQueryUserNotificationState(out var state) >= 0 &&
               state is UserNotificationState.Busy or UserNotificationState.RunningD3dFullScreen or UserNotificationState.PresentationMode;
    }

    private static uint GetMonitorCount(IDesktopWallpaper wallpaper)
    {
        wallpaper.GetMonitorDevicePathCount(out var count);
        return count;
    }

    private static string GetMonitorId(IDesktopWallpaper wallpaper, uint index)
    {
        wallpaper.GetMonitorDevicePathAt(index, out var monitorIdPointer);
        return TakeString(monitorIdPointer) ?? throw new InvalidOperationException("Windows returned an empty monitor identifier.");
    }

    private static string? GetWallpaperPath(IDesktopWallpaper wallpaper, string? monitorId)
    {
        wallpaper.GetWallpaper(monitorId, out var pathPointer);
        return TakeString(pathPointer);
    }

    private static string? TakeString(IntPtr value)
    {
        if (value == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(value);
        }
        finally
        {
            Marshal.FreeCoTaskMem(value);
        }
    }

    private static T WithDesktopWallpaper<T>(Func<IDesktopWallpaper, T> operation)
    {
        var comType = Type.GetTypeFromCLSID(DesktopWallpaperClassId, throwOnError: true)!;
        var instance = (IDesktopWallpaper)(Activator.CreateInstance(comType)
            ?? throw new InvalidOperationException("Windows could not create the desktop wallpaper service."));
        try
        {
            return operation(instance);
        }
        finally
        {
            Marshal.FinalReleaseComObject(instance);
        }
    }

    private static DesktopWallpaperPosition ToNativePosition(FitMode fitMode) => fitMode switch
    {
        FitMode.Center => DesktopWallpaperPosition.Center,
        FitMode.Tile => DesktopWallpaperPosition.Tile,
        FitMode.Stretch => DesktopWallpaperPosition.Stretch,
        FitMode.Fit => DesktopWallpaperPosition.Fit,
        FitMode.Fill => DesktopWallpaperPosition.Fill,
        FitMode.Span => DesktopWallpaperPosition.Span,
        _ => throw new ArgumentOutOfRangeException(nameof(fitMode))
    };

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHQueryUserNotificationState(out UserNotificationState state);

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, out IntPtr wallpaper);
        void GetMonitorDevicePathAt(uint monitorIndex, out IntPtr monitorId);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out NativeRectangle displayRect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(DesktopWallpaperPosition position);
        void GetPosition(out DesktopWallpaperPosition position);
        void SetSlideshow(IntPtr objectArray);
        void GetSlideshow(out IntPtr objectArray);
        void SetSlideshowOptions(uint options, uint slideshowTick);
        void GetSlideshowOptions(out uint options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorId, uint direction);
        void GetStatus(out uint state);
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    private enum DesktopWallpaperPosition
    {
        Center,
        Tile,
        Stretch,
        Fit,
        Fill,
        Span
    }

    private enum UserNotificationState
    {
        NotPresent = 1,
        Busy = 2,
        RunningD3dFullScreen = 3,
        PresentationMode = 4,
        AcceptsNotifications = 5,
        QuietTime = 6,
        App = 7
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}