# Better Wallpaper

A lightweight Windows wallpaper changer for large image collections. Every image is shown at least once before the cycle starts again, and your favorites come around more often.

![The Now view, with the current wallpaper and a moon showing cycle progress](docs/now.png)

## Install

1. Download [BetterWallpaper-Setup.exe](https://github.com/Buch007/better-wallpaper-slideshow/raw/main/BetterWallpaper-Setup.exe).
2. Run it and choose **Install Now**. It installs for your account only.
3. Open **Settings** and add a folder of wallpapers.

It runs on Windows 10 and 11 and uses the .NET Framework 4 that comes with them. The setup file is not signed, so Windows may show a warning before it opens.

## The window

- **Now** shows your wallpaper and a moon that fills as the cycle goes on. It is full when every image has been shown. Click an image under Next up to see it larger and play it next.
- **Library** is a color wall. Each cell is one image in its own color, and it lights up once the image has been shown.
- **Settings** has folders, timing, favorites, fit and profiles.

![The Library view, one colored cell per image](docs/library.png)

The tray icon is the same moon. Right-click it for the next image, next, previous, pause, scan, open and exit.

## How the cycle works

- Choose to show everything in 7, 14, 30, 60 or 90 days. The time per image adjusts to how much you use the PC, between 10 minutes and 2 hours. You can also set a fixed time.
- Identical copies of an image count as one.
- If a folder is disconnected, its progress is kept until it returns.
- Your image files are never changed, and the app does not send anything over the internet.

Settings and progress are stored in `%LOCALAPPDATA%\BetterWallpaper`.

## Build and test

`Install.bat` builds the setup file with the C# compiler included in Windows, then opens it. To build without opening it:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-BetterWallpaper.ps1 -NoLaunch
```

- `tests\run-tests.ps1` checks the queue, timing, saving and scanning rules.
- `tests\upgrade-test.ps1` checks the full app on a copy of your settings.
- `tests\window-test.ps1` presses the window's controls on a small made-up library.

Made by buch.
