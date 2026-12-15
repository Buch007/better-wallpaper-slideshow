# Better Wallpaper Slideshow

Better Wallpaper Slideshow is a lightweight Windows desktop wallpaper manager for large image collections. Windows' built-in slideshow can be unreliable when asked to cycle through a very large library; this app indexes your folders locally and selects wallpapers with its own persistent, no-repeat cycle before applying them through the native Windows wallpaper API. The application and executable names remain `SmartWallpaper` for compatibility.

## Install (Windows 10/11, 64-bit)

1. Open [the latest GitHub release](https://github.com/Buch007/better-wallpaper-slideshow/releases/latest) and download `SmartWallpaperSetup.exe`.
2. Run the downloaded installer. Choose an installation location if you want to change the default `%LocalAppData%\Programs\SmartWallpaper`; installation is per-user and does not require administrator access.
3. When setup finishes, the background engine starts and the settings window opens. The engine runs in the notification area rather than showing a separate desktop window. Click its tray icon for Next Wallpaper, Pause/Resume, Open Settings, and Exit.
4. In the settings window, open **Folders** → **Add folder**, choose a folder containing images, and select whether to include subfolders. Indexing begins automatically; wait for the progress indicator and completion summary.
5. Open **Overview** to see the current wallpaper and browse indexed previews. Use **Next wallpaper** to change it now, or open **Settings** to choose the rotation interval, order, fit mode, monitor behavior, and filters.

The installer and apps are self-contained `win-x64` executables, so a separate .NET runtime is not required. The background engine is configured to start at sign-in; if Windows denies scheduled-task creation, setup uses the current user's startup entry instead.

## What it does

- Maintains a local index of supported image files and selects the next wallpaper without repeating eligible images until the current cycle is complete.
- Lets you favorite images in the wallpaper gallery; an eligible favorite can repeat after three regular wallpaper changes without resetting cycle progress.
- Uses native Windows wallpaper controls for Fill, Fit, Stretch, Tile, Center, and Span modes, with same or different wallpapers across monitors.
- Watches enabled folders for new, changed, renamed, and deleted images, so routine library changes do not require a full rescan.
- Provides a tray engine and a settings window for playback controls, scan status, previews, and display options.
- Stores its database and any corrected EXIF-orientation cache locally under `%LocalAppData%\SmartWallpaper`; images are not uploaded.

## First use

1. In the settings window, open **Folders**, choose **Add folder**, and select one or more folders containing wallpapers.
2. Adding a folder starts indexing automatically. Choose whether it includes subfolders, then use **Rescan now** if you change the folder contents. The app shows progress and a completion summary while image dimensions and file hashes are indexed; large collections can take a little while.
3. Return to **Overview**. The app selects a wallpaper from the indexed library; use **Next wallpaper** to change it immediately or adjust the timer and display options under **Settings**.

SmartWallpaper indexes `.jpg`, `.jpeg`, `.jpe`, `.jfif`, `.png`, `.webp`, `.bmp`, `.gif`, `.tif`, and `.tiff` files. Files that cannot be read or that disappear are skipped and marked missing when detected. Keep source images in place and make sure the selected folders are accessible to your Windows account.

## What to expect

- **Automatic rotation:** The default interval is five minutes. Choose seconds, minutes, hours, or days in the settings window. The countdown resumes after a normal restart when the saved wallpaper is still active.
- **No-repeat shuffle:** Smart Shuffle randomizes the order for a cycle and does not repeat regular images until the current cycle is complete. Favorites can repeat after three regular changes. Sequential mode follows alphabetical file-path order. Reshuffle Cycle changes the remaining shuffle order.
- **Cycle progress:** The dashboard shows how many eligible images have been shown in the current cycle. Disabled folders, missing files, and images excluded by the orientation filter do not count toward that progress.
- **Pause controls:** Pause/Resume stops timer-driven changes. The optional fullscreen pause uses Windows notification-state detection to pause while Windows reports a fullscreen game, busy app, or presentation.
- **Displays and fit:** Choose one wallpaper for all monitors or different wallpapers per monitor, and select Fill, Fit, Stretch, Tile, Center, or Span. Windows controls how each fit mode is rendered.
- **Image orientation:** EXIF-rotated images are corrected into a cache copy under `%LocalAppData%\SmartWallpaper\cache`; ordinary images are used directly.
- **Live changes:** The engine watches enabled folders for additions, changes, renames, and deletions. Use **Rescan now** if watcher updates were missed or a folder was unavailable.
- **Engine status:** The settings window checks the background engine connection and confirms when it responds. If the engine is stopped, select **Start engine**; wallpaper changes and tray controls require it.

## Settings and data

The app's shared SQLite database is `%LocalAppData%\SmartWallpaper\state.db`. It stores watched folder paths, indexed image metadata, playback progress, and preferences. Removing a folder removes its indexed records, not the image files themselves.

The installer offers a custom app folder and creates a Start Menu shortcut. Upgrades remember the previous folder; the selected folder does not contain your library settings. The database and image cache stay under `%LocalAppData%\SmartWallpaper` and are preserved across upgrades, reinstallations, and uninstall, so your settings and watched folders remain available when you install again. Automatic startup can be switched on or off in **System Integration**. SmartWallpaper uses a scheduled task when the account can create one and falls back to the current user's Windows Run entry when it cannot. To uninstall, use **Settings > Apps > Installed apps** (or the Start Menu uninstall entry); the uninstaller stops the engine and removes both startup registrations.

## Build from source

Install the .NET 8 SDK, open a PowerShell prompt in the source directory, then run:

```powershell
dotnet build SmartWallpaper.sln
```

Run the Core integration tests with:

```powershell
dotnet test SmartWallpaper.sln
```

To publish the self-contained apps and compile the installer, run:

```powershell
.\build-release.ps1
```

The script generates both app icons, then writes `dist\apps\SmartWallpaper.Daemon.exe`, `dist\apps\SmartWallpaper.UI.exe`, and `dist\SmartWallpaperSetup.exe`. If Inno Setup 6 is not installed, the script attempts to install it using `winget`.

## Troubleshooting

- **No wallpaper changes:** Confirm the engine is online, that a folder is enabled, and that the scan found readable images. Check that the selected images still exist.
- **A folder or image is unavailable:** Verify that the path is local or connected and readable, then use **Rescan now**.
- **The tray icon is missing:** Start the engine from the settings window. If it is not installed, run the installer or launch `SmartWallpaper.Daemon.exe` from the installation folder.
- **Startup behavior:** In **System Integration**, check the automatic-start toggle. The scheduled task or per-user startup entry starts the background engine at your next sign-in; it does not open the settings window automatically.