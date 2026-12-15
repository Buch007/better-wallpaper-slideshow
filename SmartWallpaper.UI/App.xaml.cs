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
            ["WindowBackgroundBrush"] = (Color.FromRgb(241, 240, 232), Color.FromRgb(21, 27, 24)),
            ["SidebarBrush"] = (Color.FromRgb(29, 51, 45), Color.FromRgb(20, 37, 31)),
            ["SurfaceBrush"] = (Color.FromRgb(251, 250, 245), Color.FromRgb(34, 45, 40)),
            ["PopupBackgroundBrush"] = (Color.FromRgb(255, 253, 248), Color.FromRgb(39, 50, 44)),
            ["CardBrush"] = (Color.FromRgb(231, 234, 223), Color.FromRgb(48, 58, 51)),
            ["PrimaryTextBrush"] = (Color.FromRgb(32, 45, 39), Color.FromRgb(239, 241, 233)),
            ["SecondaryTextBrush"] = (Color.FromRgb(83, 97, 89), Color.FromRgb(196, 204, 194)),
            ["MutedTextBrush"] = (Color.FromRgb(119, 131, 122), Color.FromRgb(166, 177, 168)),
            ["BorderBrush"] = (Color.FromRgb(213, 217, 206), Color.FromRgb(74, 86, 78)),
            ["AccentBrush"] = (Color.FromRgb(54, 95, 76), Color.FromRgb(166, 203, 179)),
            ["AccentForegroundBrush"] = (Color.FromRgb(255, 253, 247), Color.FromRgb(27, 42, 33)),
            ["DiagramBackgroundBrush"] = (Color.FromRgb(221, 226, 214), Color.FromRgb(55, 66, 58)),
            ["SidebarMutedTextBrush"] = (Color.FromRgb(183, 199, 189), Color.FromRgb(170, 188, 176)),
            ["SidebarHoverBrush"] = (Color.FromRgb(44, 69, 59), Color.FromRgb(37, 59, 50)),
            ["SidebarSelectionBrush"] = (Color.FromRgb(213, 221, 184), Color.FromRgb(213, 221, 184)),
            ["SidebarForegroundBrush"] = (Color.FromRgb(32, 55, 47), Color.FromRgb(32, 55, 47)),
            ["LogoMarkBrush"] = (Color.FromRgb(213, 221, 184), Color.FromRgb(213, 221, 184)),
            ["LogoMarkForegroundBrush"] = (Color.FromRgb(32, 55, 47), Color.FromRgb(32, 55, 47)),
            ["HeroSurfaceBrush"] = (Color.FromRgb(36, 58, 50), Color.FromRgb(23, 41, 34)),
            ["HeroForegroundBrush"] = (Color.FromRgb(255, 253, 247), Color.FromRgb(255, 253, 247)),
            ["HeroMutedTextBrush"] = (Color.FromRgb(195, 208, 198), Color.FromRgb(186, 200, 190)),
            ["HeroTrackBrush"] = (Color.FromRgb(82, 100, 90), Color.FromRgb(61, 80, 68)),
            ["FavoriteBrush"] = (Color.FromRgb(168, 117, 46), Color.FromRgb(226, 185, 110)),
            ["OnlineStatusBrush"] = (Color.FromRgb(183, 207, 144), Color.FromRgb(183, 207, 144)),
            ["DangerBrush"] = (Color.FromRgb(163, 48, 61), Color.FromRgb(232, 155, 159))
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

