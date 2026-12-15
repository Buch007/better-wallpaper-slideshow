using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SmartWallpaper.UI;

public partial class WallpaperPreviewWindow : Window
{
    public WallpaperPreviewWindow(string filePath, string fileName, string dimensions)
    {
        InitializeComponent();
        Title = $"Preview · {fileName}";
        PreviewFileNameText.Text = fileName;
        PreviewDimensionsText.Text = dimensions;
        PreviewFilePathText.Text = filePath;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1600;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            PreviewImage.Source = image;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
            PreviewUnavailableText.Visibility = Visibility.Visible;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}