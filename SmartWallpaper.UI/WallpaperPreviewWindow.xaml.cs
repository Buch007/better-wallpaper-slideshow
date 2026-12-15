using System.Windows;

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
        PreviewImage.ImageReady += PreviewImage_ImageReady;
        PreviewImage.ImageUnavailable += PreviewImage_ImageUnavailable;
        PreviewImage.DecodePixelWidth = 1600;
        PreviewUnavailableText.Visibility = Visibility.Visible;
        PreviewImage.FilePath = filePath;
    }

    private void PreviewImage_ImageReady(object? sender, EventArgs e) =>
        PreviewUnavailableText.Visibility = Visibility.Collapsed;

    private void PreviewImage_ImageUnavailable(object? sender, EventArgs e) =>
        PreviewUnavailableText.Visibility = Visibility.Visible;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}