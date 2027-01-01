# Better Wallpaper

A lightweight Windows wallpaper changer for large image collections. Every image is shown at least once before the cycle starts again, and your favorites come around more often.

![The Now view, with the current wallpaper and a moon showing cycle progress](docs/now.png)

## Install

1. Download [BetterWallpaper-Setup.exe](https://github.com/Buch007/better-wallpaper-slideshow/raw/main/BetterWallpaper-Setup.exe).
2. Run it and choose **Install**. It installs for your account only.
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
- The order is random, with images from your folders mixed together.
- Favorites go in rounds. Each round is in a new random order, and every favorite is shown before any comes up again.
- Identical copies of an image count as one.
- If a folder is disconnected, its progress is kept until it returns.
- Your image files are never changed, and the app stays offline unless you switch on the Bing photo of the day.

Settings and progress are stored in `%LOCALAPPDATA%\BetterWallpaper`.

## Bing photo of the day

Off unless you switch it on in Settings. The app then gets each day's photo from Bing in its largest size, usually 4K.

- **First each day** shows it for one turn, then your own images go on. **All day** keeps it up until the next one, while your own images wait.
- **Delete it** removes each photo when the next one arrives. **Keep it** also saves a copy in `Pictures\Bing Wallpapers`.
- It does not count toward your cycle.

The app asks Bing for the photo for your region and sends nothing else about you or your images. The photos belong to their photographers, so use them as wallpaper only. This is not an official Microsoft service and could stop working.

## Update or uninstall

To update, download and run the new setup file. Your folders, favorites and progress are kept.

To uninstall, open Windows **Settings > Apps > Installed apps** and choose Better Wallpaper. You can keep or delete your settings and progress. Your image files are not deleted.

## Build and test

`tools\build.ps1` builds the setup file with the C# compiler included in Windows:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\build.ps1
```

- `tests\run-tests.ps1` checks the queue, timing, saving and scanning rules.
- `tests\upgrade-test.ps1` checks the full app on a copy of your settings.
- `tests\window-test.ps1` presses the window's controls on a small made-up library.
- `tests\daily-test.ps1` checks the photo of the day with a stand-in for Bing.
- `tests\setup-test.ps1` installs, updates and uninstalls in a temporary folder.

Made by buch. If you enjoy the app, you can [buy me a coffee](https://buymeacoffee.com/buch).
