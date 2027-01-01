// Better Wallpaper look: colors, fonts, the moon and the hand-drawn icon set.
// Shared by the main window and the background app.
// Target: .NET Framework 4.x (C# 5.0)

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BetterWallpaper
{
    public static class Ink
    {
        public static readonly Color Night = Color.FromArgb(14, 17, 22);
        public static readonly Color Raised = Color.FromArgb(23, 28, 35);
        public static readonly Color Line = Color.FromArgb(42, 49, 58);
        public static readonly Color Shade = Color.FromArgb(58, 66, 75);
        public static readonly Color Moonlight = Color.FromArgb(239, 227, 194);
        public static readonly Color Text = Color.FromArgb(233, 228, 216);
        public static readonly Color Quiet = Color.FromArgb(169, 180, 189);
        public static readonly Color Warning = Color.FromArgb(232, 154, 123);

        // Display scale: 1 at 100%, 1.5 at 150%.
        public static float Scale = 1f;

        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

        // Call before any window is made, so Windows does not stretch and blur the app.
        public static void UseRealPixels()
        {
            try { SetProcessDPIAware(); } catch { }
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
        }

        public static int U(double units)
        {
            return (int)Math.Round(units * Scale);
        }

        public static Font Type(float size)
        {
            // Windows swaps in a default font by itself when a name is missing, so check for it.
            var f = new Font("Bahnschrift", size * Scale, FontStyle.Regular, GraphicsUnit.Pixel);
            if (f.Name == "Bahnschrift") return f;
            f.Dispose();
            return new Font("Segoe UI", size * Scale, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public static Color Mix(Color top, Color under, double amount)
        {
            return Color.FromArgb(
                (int)(under.R + (top.R - under.R) * amount),
                (int)(under.G + (top.G - under.G) * amount),
                (int)(under.B + (top.B - under.B) * amount));
        }

        // The seas of the moon, as x, y and radius on a disc of radius 1.
        private static readonly float[][] Seas =
        {
            new[] { -0.30f, -0.34f, 0.27f }, new[] { 0.22f, -0.40f, 0.17f }, new[] { 0.42f, -0.10f, 0.20f },
            new[] { -0.48f, 0.12f, 0.22f }, new[] { 0.10f, 0.34f, 0.13f }, new[] { -0.14f, 0.62f, 0.09f },
            new[] { 0.52f, 0.36f, 0.08f }
        };

        // fraction 0 is a new moon and 1 is a full moon. It fills from the right, as seen from the north.
        public static void Moon(Graphics g, RectangleF r, double fraction, bool detail, Color light, Color dark)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(dark)) g.FillEllipse(b, r);
            if (detail) PaintSeas(g, r, Mix(Color.Black, dark, 0.22));
            if (fraction <= 0) return;
            using (var lit = LitPart(r, Math.Min(1, fraction)))
            using (var b = new SolidBrush(light))
            {
                g.FillPath(b, lit);
                if (!detail) return;
                var state = g.Save();
                g.SetClip(lit, CombineMode.Intersect);
                PaintSeas(g, r, Mix(dark, light, 0.16));
                g.Restore(state);
            }
        }

        private static GraphicsPath LitPart(RectangleF r, double f)
        {
            var p = new GraphicsPath();
            if (f >= 0.995) { p.AddEllipse(r); return p; }
            float half = (float)Math.Max(0.05, Math.Abs(1 - 2 * f) * r.Width / 2);
            var edge = new RectangleF(r.X + r.Width / 2 - half, r.Y, half * 2, r.Height);
            p.AddArc(r, -90, 180);
            p.AddArc(edge, 90, f < 0.5 ? -180 : 180);
            p.CloseFigure();
            return p;
        }

        private static void PaintSeas(Graphics g, RectangleF r, Color c)
        {
            float rad = r.Width / 2, cx = r.X + rad, cy = r.Y + rad;
            using (var b = new SolidBrush(c))
                foreach (var s in Seas)
                    g.FillEllipse(b, cx + (s[0] - s[2]) * rad, cy + (s[1] - s[2]) * rad, s[2] * 2 * rad, s[2] * 2 * rad);
        }

        public static Icon TrayMoon(double fraction, bool paused, int size)
        {
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    // A thinner crescent than this disappears at tray size.
                    double shown = fraction <= 0 ? 0 : Math.Max(0.14, fraction);
                    Moon(g, new RectangleF(0.5f, 0.5f, size - 1f, size - 1f), shown, size >= 40,
                        paused ? Color.FromArgb(150, 156, 162) : Moonlight, Color.FromArgb(74, 85, 98));
                }
                IntPtr h = bmp.GetHicon();
                try { using (var temp = Icon.FromHandle(h)) return (Icon)temp.Clone(); }
                finally { DestroyIcon(h); }
            }
        }

        // ---- icon set, drawn on a 24 by 24 grid ----

        public static void Glyph(Graphics g, string kind, RectangleF box, Color color)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / 24f, box.Height / 24f);
            using (var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(color))
            {
                switch (kind)
                {
                    case "next":
                        Solid(g, pen, fill, 6, 5.5f, 15, 12, 6, 18.5f);
                        g.DrawLine(pen, 18.5f, 5.5f, 18.5f, 18.5f);
                        break;
                    case "previous":
                        Solid(g, pen, fill, 18, 5.5f, 9, 12, 18, 18.5f);
                        g.DrawLine(pen, 5.5f, 5.5f, 5.5f, 18.5f);
                        break;
                    case "play":
                        Solid(g, pen, fill, 8, 5, 18.5f, 12, 8, 19);
                        break;
                    case "pause":
                        using (var bar = new Pen(color, 3.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawLine(bar, 8.5f, 6.5f, 8.5f, 17.5f);
                            g.DrawLine(bar, 15.5f, 6.5f, 15.5f, 17.5f);
                        }
                        break;
                    case "heart":
                    case "heart-full":
                        using (var p = new GraphicsPath())
                        {
                            p.AddBezier(12, 19.5f, 3, 13.5f, 2.6f, 5.2f, 7.8f, 5);
                            p.AddBezier(7.8f, 5, 10, 5, 11.4f, 6.4f, 12, 8);
                            p.AddBezier(12, 8, 12.6f, 6.4f, 14, 5, 16.2f, 5);
                            p.AddBezier(16.2f, 5, 21.4f, 5.2f, 21, 13.5f, 12, 19.5f);
                            p.CloseFigure();
                            if (kind == "heart-full") g.FillPath(fill, p);
                            g.DrawPath(pen, p);
                        }
                        break;
                    case "save":
                        g.DrawLine(pen, 12, 4.5f, 12, 14.5f);
                        g.DrawLines(pen, new[] { new PointF(7.8f, 10.5f), new PointF(12, 14.7f), new PointF(16.2f, 10.5f) });
                        g.DrawLine(pen, 5.5f, 19, 18.5f, 19);
                        break;
                    case "scan":
                        g.DrawArc(pen, 5, 5, 14, 14, -40, 265);
                        g.DrawLines(pen, new[] { new PointF(3.4f, 6.6f), new PointF(7.1f, 7f), new PointF(6.7f, 10.7f) });
                        break;
                    case "open":
                        g.DrawRectangle(pen, 4, 5.5f, 16, 13);
                        g.DrawLine(pen, 14.5f, 5.5f, 14.5f, 18.5f);
                        break;
                    case "exit":
                        g.DrawLine(pen, 6.5f, 6.5f, 17.5f, 17.5f);
                        g.DrawLine(pen, 17.5f, 6.5f, 6.5f, 17.5f);
                        break;
                }
            }
            g.Restore(state);
        }

        private static void Solid(Graphics g, Pen pen, Brush fill, float x1, float y1, float x2, float y2, float x3, float y3)
        {
            var points = new[] { new PointF(x1, y1), new PointF(x2, y2), new PointF(x3, y3) };
            g.FillPolygon(fill, points);
            g.DrawPolygon(pen, points);
        }

        public static Bitmap GlyphImage(string kind, int size, Color color)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp)) Glyph(g, kind, new RectangleF(0, 0, size, size), color);
            return bmp;
        }

        // Fills the area with the middle of the picture, without stretching it.
        public static Bitmap Cover(Image source, Size size)
        {
            var bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            double scale = Math.Max(bmp.Width / (double)source.Width, bmp.Height / (double)source.Height);
            float w = (float)(bmp.Width / scale), h = (float)(bmp.Height / scale);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Raised);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new RectangleF(0, 0, bmp.Width, bmp.Height),
                    new RectangleF((source.Width - w) / 2, (source.Height - h) / 2, w, h), GraphicsUnit.Pixel);
            }
            return bmp;
        }
    }
}
