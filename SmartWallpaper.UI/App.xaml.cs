using System.Configuration;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace SmartWallpaper.UI;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static readonly IReadOnlyDictionary<string, (Color Light, Color Dark)> ThemeColors =
        new Dictionary<string, (Color Light, Color Dark)>
        {
            ["WindowBackgroundBrush"] = (Color.FromRgb(211, 217, 213), Color.FromRgb(21, 27, 25)),
            ["SidebarBrush"] = (Color.FromRgb(200, 209, 203), Color.FromRgb(27, 35, 32)),
            ["SurfaceBrush"] = (Color.FromRgb(231, 236, 232), Color.FromRgb(34, 43, 39)),
            ["PopupBackgroundBrush"] = (Color.FromRgb(239, 242, 239), Color.FromRgb(37, 45, 41)),
            ["CardBrush"] = (Color.FromRgb(216, 224, 218), Color.FromRgb(41, 52, 46)),
            ["PrimaryTextBrush"] = (Color.FromRgb(21, 27, 23), Color.FromRgb(241, 244, 239)),
            ["SecondaryTextBrush"] = (Color.FromRgb(53, 66, 58), Color.FromRgb(209, 216, 210)),
            ["MutedTextBrush"] = (Color.FromRgb(67, 80, 72), Color.FromRgb(180, 191, 183)),
            ["BorderBrush"] = (Color.FromRgb(151, 164, 155), Color.FromRgb(83, 96, 87)),
            ["AccentBrush"] = (Color.FromRgb(31, 86, 72), Color.FromRgb(166, 203, 179)),
            ["AccentForegroundBrush"] = (Colors.White, Color.FromRgb(21, 33, 26)),
            ["DiagramBackgroundBrush"] = (Color.FromRgb(182, 197, 187), Color.FromRgb(55, 66, 59)),
            ["DangerBrush"] = (Color.FromRgb(151, 45, 58), Color.FromRgb(232, 155, 159)),
            ["SceneSkyBrush"] = (Color.FromRgb(199, 213, 212), Color.FromRgb(30, 42, 40)),
            ["SceneSunBrush"] = (Color.FromRgb(217, 203, 174), Color.FromRgb(184, 170, 132)),
            ["SceneFarBrush"] = (Color.FromRgb(157, 175, 164), Color.FromRgb(43, 59, 53)),
            ["SceneMiddleBrush"] = (Color.FromRgb(132, 153, 137), Color.FromRgb(52, 72, 59)),
            ["SceneNearBrush"] = (Color.FromRgb(112, 134, 117), Color.FromRgb(42, 61, 49))
        };

    protected override void OnStartup(StartupEventArgs e)
    {
        ApplySystemTheme();
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        Exit += (_, _) => SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        base.OnStartup(e);
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(ApplySystemTheme);

    private void ApplySystemTheme()
    {
        var useDarkTheme = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            useDarkTheme = key?.GetValue("AppsUseLightTheme") is int lightTheme && lightTheme == 0;
        }
        catch (UnauthorizedAccessException)
        {
        }

        foreach (var (resourceKey, colors) in ThemeColors)
        {
            var brush = new SolidColorBrush(useDarkTheme ? colors.Dark : colors.Light);
            brush.Freeze();
            Resources[resourceKey] = brush;
        }
    }
}

