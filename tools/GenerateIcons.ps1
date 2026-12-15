$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
$drawingAssembly = [System.Drawing.Bitmap].Assembly.Location
Add-Type -ReferencedAssemblies $drawingAssembly -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class SmartWallpaperIconGenerator
{
    public static void Generate(string projectRoot)
    {
        GenerateIcon(Path.Combine(projectRoot, "SmartWallpaper.UI", "Assets", "SmartWallpaper.UI.ico"), false);
        GenerateIcon(Path.Combine(projectRoot, "SmartWallpaper.Daemon", "Assets", "SmartWallpaper.Daemon.ico"), true);
    }

    private static void GenerateIcon(string path, bool daemon)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        int[] sizes = new int[] { 16, 24, 32, 48, 64, 256 };
        List<byte[]> images = new List<byte[]>();
        foreach (int size in sizes)
        {
            using (Bitmap bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (MemoryStream imageStream = new MemoryStream())
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);
                DrawIcon(graphics, size, daemon);
                bitmap.Save(imageStream, ImageFormat.Png);
                images.Add(imageStream.ToArray());
            }
        }

        using (FileStream file = File.Create(path))
        using (BinaryWriter writer = new BinaryWriter(file))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int index = 0; index < sizes.Length; index++)
            {
                int size = sizes[index];
                writer.Write((byte)(size == 256 ? 0 : size));
                writer.Write((byte)(size == 256 ? 0 : size));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[index].Length);
                writer.Write(offset);
                offset += images[index].Length;
            }

            foreach (byte[] image in images)
            {
                writer.Write(image);
            }
        }
    }

    private static void DrawIcon(Graphics graphics, int size, bool daemon)
    {
        float margin = size * 0.06f;
        float radius = size * 0.18f;
        Color background = Color.FromArgb(255, 24, 37, 35);
        Color accent = Color.FromArgb(255, 163, 215, 202);
        Color light = Color.FromArgb(255, 241, 245, 241);
        using (GraphicsPath tile = new GraphicsPath())
        using (SolidBrush backgroundBrush = new SolidBrush(background))
        using (Pen outline = new Pen(light, Math.Max(1.2f, size * 0.045f)))
        using (SolidBrush accentBrush = new SolidBrush(accent))
        using (SolidBrush lightBrush = new SolidBrush(light))
        {
            AddRoundedRectangle(tile, margin, margin, size - margin * 2, size - margin * 2, radius);
            graphics.FillPath(backgroundBrush, tile);

            if (daemon)
            {
                RectangleF screen = new RectangleF(size * 0.24f, size * 0.22f, size * 0.52f, size * 0.48f);
                graphics.DrawRoundedRectangle(outline, screen, size * 0.045f);
                graphics.DrawLine(outline, size * 0.40f, size * 0.78f, size * 0.60f, size * 0.78f);
                graphics.DrawLine(outline, size * 0.50f, size * 0.70f, size * 0.50f, size * 0.78f);
                graphics.FillEllipse(accentBrush, size * 0.67f, size * 0.29f, size * 0.075f, size * 0.075f);
                using (GraphicsPath landscape = new GraphicsPath())
                {
                    landscape.AddPolygon(new PointF[] {
                        new PointF(size * 0.30f, size * 0.61f),
                        new PointF(size * 0.43f, size * 0.46f),
                        new PointF(size * 0.53f, size * 0.56f),
                        new PointF(size * 0.62f, size * 0.48f),
                        new PointF(size * 0.70f, size * 0.61f)
                    });
                    graphics.FillPath(accentBrush, landscape);
                }
            }
            else
            {
                RectangleF window = new RectangleF(size * 0.21f, size * 0.23f, size * 0.58f, size * 0.54f);
                graphics.DrawRoundedRectangle(outline, window, size * 0.045f);
                graphics.DrawLine(outline, size * 0.22f, size * 0.36f, size * 0.78f, size * 0.36f);
                graphics.FillEllipse(accentBrush, size * 0.28f, size * 0.28f, size * 0.035f, size * 0.035f);
                graphics.FillEllipse(accentBrush, size * 0.35f, size * 0.28f, size * 0.035f, size * 0.035f);
                using (GraphicsPath landscape = new GraphicsPath())
                {
                    landscape.AddPolygon(new PointF[] {
                        new PointF(size * 0.29f, size * 0.68f),
                        new PointF(size * 0.42f, size * 0.49f),
                        new PointF(size * 0.53f, size * 0.60f),
                        new PointF(size * 0.62f, size * 0.47f),
                        new PointF(size * 0.72f, size * 0.68f)
                    });
                    graphics.FillPath(accentBrush, landscape);
                }
                graphics.FillEllipse(lightBrush, size * 0.62f, size * 0.41f, size * 0.07f, size * 0.07f);
            }
        }
    }

    private static void AddRoundedRectangle(GraphicsPath path, float x, float y, float width, float height, float radius)
    {
        float diameter = radius * 2;
        path.AddArc(x, y, diameter, diameter, 180, 90);
        path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
        path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
    }
}

public static class SmartWallpaperGraphicsExtensions
{
    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, RectangleF rectangle, float radius)
    {
        using (GraphicsPath path = new GraphicsPath())
        {
            float diameter = radius * 2;
            path.AddArc(rectangle.X, rectangle.Y, diameter, diameter, 180, 90);
            path.AddArc(rectangle.Right - diameter, rectangle.Y, diameter, diameter, 270, 90);
            path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rectangle.X, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            graphics.DrawPath(pen, path);
        }
    }
}
'@

[SmartWallpaperIconGenerator]::Generate((Split-Path -Parent $PSScriptRoot))