// Better Wallpaper main window: Now, Library (the color wall) and Settings.
// Author: buch
// Target: .NET Framework 4.x (C# 5.0)

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using BetterWallpaper;

namespace BetterWallpaperGUI
{
    internal static class Native
    {
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr hwnd, string app, string ids);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, string l);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct NativeSize { public int Width, Height; }

    // Thumbnails made by Windows. Much lighter than opening hundreds of 4K files, but it adds about
    // 12 MB to this program once used, so only the first color scan of an image uses it.
    internal static class WindowsThumbs
    {
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        public static Bitmap Load(string path)
        {
            IShellItemImageFactory item = null;
            IntPtr handle = IntPtr.Zero;
            try
            {
                var id = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out item) != 0) return null;
                return item.GetImage(new NativeSize { Width = 96, Height = 96 }, 0x9, out handle) == 0 && handle != IntPtr.Zero ? Image.FromHbitmap(handle) : null;
            }
            catch { return null; }
            finally
            {
                if (handle != IntPtr.Zero) DeleteObject(handle);
                if (item != null) Marshal.ReleaseComObject(item);
            }
        }
    }

    // Small versions of images. The full image is let go as soon as the small one is drawn.
    internal static class Thumbs
    {
        public static Bitmap Load(string path, Size size)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var img = Image.FromStream(fs, false, false))
                return Ink.Cover(img, size);
        }

        // The strongest color in the image, not the average, which is usually a muddy gray.
        public static int MainColor(Bitmap b)
        {
            var weight = new double[64];
            var sum = new double[64, 4];
            int stepX = Math.Max(1, b.Width / 24), stepY = Math.Max(1, b.Height / 24);
            for (int y = 0; y < b.Height; y += stepY)
                for (int x = 0; x < b.Width; x += stepX)
                {
                    Color c = b.GetPixel(x, y);
                    int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
                    int i = (c.R >> 6) * 16 + (c.G >> 6) * 4 + (c.B >> 6);
                    weight[i] += 0.05 + (max - min) / 255.0;
                    sum[i, 0] += c.R; sum[i, 1] += c.G; sum[i, 2] += c.B; sum[i, 3]++;
                }
            int best = 0;
            for (int i = 1; i < 64; i++) if (weight[i] > weight[best]) best = i;
            double n = Math.Max(1, sum[best, 3]), r = sum[best, 0] / n, g = sum[best, 1] / n, bl = sum[best, 2] / n;
            // A little more color than the image has, so neighboring cells stay distinct.
            double mean = (r + g + bl) / 3;
            r = Math.Max(0, mean + (r - mean) * 1.3); g = Math.Max(0, mean + (g - mean) * 1.3); bl = Math.Max(0, mean + (bl - mean) * 1.3);
            // Very dark images still need a color that can be seen when lit.
            double top = Math.Max(r, Math.Max(g, bl)), lift = top < 110 ? 110 / Math.Max(1, top) : 1;
            return ((int)Math.Min(255, r * lift) << 16) | ((int)Math.Min(255, g * lift) << 8) | (int)Math.Min(255, bl * lift);
        }
    }

    // Loads pictures on one background thread. A newer request for the same place replaces an older one.
    internal sealed class PictureLoader
    {
        private sealed class Job { public object Slot; public string Path; public Size Size; public Action<Bitmap> Done; }
        private readonly List<Job> _jobs = new List<Job>();
        private readonly Control _owner;
        private bool _stop;

        public PictureLoader(Control owner)
        {
            _owner = owner;
            new Thread(Work) { IsBackground = true }.Start();
        }

        public void Load(object slot, string path, Size size, Action<Bitmap> done)
        {
            lock (_jobs)
            {
                _jobs.RemoveAll(delegate(Job j) { return j.Slot == slot; });
                _jobs.Add(new Job { Slot = slot, Path = path, Size = size, Done = done });
                Monitor.Pulse(_jobs);
            }
        }

        public void Stop()
        {
            lock (_jobs) { _stop = true; _jobs.Clear(); Monitor.Pulse(_jobs); }
        }

        private void Work()
        {
            while (true)
            {
                Job job;
                lock (_jobs)
                {
                    while (_jobs.Count == 0 && !_stop) Monitor.Wait(_jobs);
                    if (_stop) return;
                    job = _jobs[0];
                    _jobs.RemoveAt(0);
                }
                Bitmap ready = null;
                try { ready = Thumbs.Load(job.Path, job.Size); } catch { }
                try { _owner.BeginInvoke((Action)delegate { job.Done(ready); }); }
                catch { if (ready != null) ready.Dispose(); }
            }
        }
    }

    // Talks to the background app on its own thread, so the window never freezes.
    internal sealed class ServiceLink
    {
        private readonly Queue<Action> _work = new Queue<Action>();
        private readonly Control _owner;
        private readonly int _port;
        private readonly string _keyPath;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private bool _stop;

        public ServiceLink(Control owner, int port, string dataDir)
        {
            _owner = owner;
            _port = port;
            _keyPath = Path.Combine(dataDir, "ipc-key.txt");
            new Thread(Work) { IsBackground = true }.Start();
        }

        public bool Busy { get { lock (_work) return _work.Count > 0; } }

        // done gets null when the background app cannot be reached.
        public void Send(string command, Action<Dictionary<string, object>> done)
        {
            Post(command, null, done);
        }

        public void Post(string command, string body, Action<Dictionary<string, object>> done)
        {
            Run(delegate
            {
                Dictionary<string, object> data = null;
                try
                {
                    string raw = Fetch(command, body);
                    data = _json.Deserialize<Dictionary<string, object>>(raw);
                }
                catch { }
                Back(delegate { if (done != null) done(data); });
            });
        }

        public void Raw(string command, Action<string> done)
        {
            Run(delegate
            {
                string raw = null;
                try { raw = Fetch(command, null); } catch { }
                Back(delegate { done(raw); });
            });
        }

        public void Stop()
        {
            lock (_work) { _stop = true; _work.Clear(); Monitor.Pulse(_work); }
        }

        // A plain local connection. The usual web classes would add several MB of memory for this.
        private string Fetch(string command, string body)
        {
            byte[] content = Encoding.UTF8.GetBytes(body ?? "");
            string head = (body == null ? "GET " : "POST ") + command + " HTTP/1.1\r\nHost: 127.0.0.1:" + _port
                + "\r\nX-BW-Key: " + File.ReadAllText(_keyPath).Trim() + "\r\nConnection: close\r\n"
                + (body == null ? "" : "Content-Type: application/json; charset=utf-8\r\nContent-Length: " + content.Length + "\r\n") + "\r\n";
            using (var client = new TcpClient { ReceiveTimeout = 60000, SendTimeout = 10000 })
            {
                client.Connect("127.0.0.1", _port);
                var stream = client.GetStream();
                byte[] first = Encoding.ASCII.GetBytes(head);
                stream.Write(first, 0, first.Length);
                stream.Write(content, 0, content.Length);
                using (var all = new MemoryStream())
                {
                    stream.CopyTo(all);
                    string reply = Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
                    int start = reply.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (start < 0 || !reply.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) throw new IOException("The background app refused the command.");
                    return reply.Substring(start + 4);
                }
            }
        }

        private void Run(Action a) { lock (_work) { _work.Enqueue(a); Monitor.Pulse(_work); } }

        private void Back(Action a) { try { _owner.BeginInvoke(a); } catch { } }

        private void Work()
        {
            while (true)
            {
                Action a;
                lock (_work)
                {
                    while (_work.Count == 0 && !_stop) Monitor.Wait(_work);
                    if (_stop) return;
                    a = _work.Peek();
                }
                a();
                lock (_work) if (_work.Count > 0) _work.Dequeue();
            }
        }
    }

    // ---- controls ----

    internal class Canvas : Control
    {
        public Canvas()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Ink.Night;
            ForeColor = Ink.Text;
        }

        protected static void Write(Graphics g, string text, Font font, Rectangle r, Color c, TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, text, font, r, c, flags | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    // A word or an icon that can be pressed. It is lit up while it is chosen or on.
    internal class InkButton : Canvas
    {
        private bool _over, _down, _active;
        private string _glyph;
        // Boxed ones do something. Choice ones belong to a group where one is chosen.
        public bool Boxed, Choice;

        public InkButton(string text, string glyph)
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Text = text;
            _glyph = glyph;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = text;
            Cursor = Cursors.Hand;
        }

        public bool Active { get { return _active; } set { if (_active != value) { _active = value; AccessibleDescription = value ? "Selected" : ""; Invalidate(); } } }

        public void Say(string text)
        {
            if (Text == text) return;
            Text = text;
            AccessibleName = text;
            Invalidate();
        }

        public void SetGlyph(string glyph, string name)
        {
            if (_glyph == glyph && AccessibleName == name) return;
            _glyph = glyph;
            AccessibleName = name;
            Invalidate();
        }

        public InkButton Fit()
        {
            Size = new Size(TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width + Ink.U(Boxed ? 28 : 16), Ink.U(Boxed ? 36 : 32));
            return this;
        }

        protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color c = _active ? Ink.Night : !Enabled ? Ink.Shade : _down ? Ink.Moonlight : _over || _glyph != null || Boxed ? Ink.Text : Ink.Quiet;
            Color under = _active ? Ink.Moonlight : !Enabled ? (Boxed ? Ink.Raised : Ink.Night) : _down ? Ink.Shade : _over ? Ink.Line : Boxed || Choice ? Ink.Raised : Ink.Night;
            var g = e.Graphics;
            if (_glyph != null)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(under)) g.FillEllipse(b, Ink.U(2), Ink.U(2), Width - Ink.U(4) - 1, Height - Ink.U(4) - 1);
                float s = Ink.U(22);
                Ink.Glyph(g, _glyph, new RectangleF((Width - s) / 2, (Height - s) / 2, s, s), c);
            }
            else
            {
                using (var b = new SolidBrush(under)) g.FillRectangle(b, ClientRectangle);
                Write(g, Text, Font, ClientRectangle, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            if (Focused && ShowFocusCues)
                using (var p = new Pen(Ink.Quiet) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    // On is a lit track with the moon at the right. Off is an empty track with it at the left.
    internal sealed class MoonSwitch : Canvas
    {
        private bool _on, _over;
        public event EventHandler Switched;

        public MoonSwitch(string text)
        {
            SetStyle(ControlStyles.Selectable, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            Text = text;
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
            AccessibleName = text;
            Cursor = Cursors.Hand;
        }

        public bool On
        {
            get { return _on; }
            set { _on = value; AccessibleDescription = value ? "On" : "Off"; Invalidate(); }
        }

        protected override void OnClick(EventArgs e)
        {
            On = !On;
            if (Switched != null) Switched(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float h = Ink.U(18), w = Ink.U(34), gap = Ink.U(3), d = h - 2 * gap, y = (Height - h) / 2f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var track = new GraphicsPath())
            {
                track.AddArc(1, y, h, h, 90, 180);
                track.AddArc(1 + w - h, y, h, h, 270, 180);
                track.CloseFigure();
                if (_on || _over)
                    using (var b = new SolidBrush(_on ? Ink.Moonlight : Ink.Line)) g.FillPath(b, track);
                using (var p = new Pen(_on ? Ink.Moonlight : Ink.Quiet, 1.4f * Ink.Scale)) g.DrawPath(p, track);
            }
            using (var b = new SolidBrush(_on ? Ink.Night : Ink.Quiet)) g.FillEllipse(b, 1 + (_on ? w - gap - d : gap), y + gap, d, d);
            g.SmoothingMode = SmoothingMode.None;
            Write(g, Text, Font, new Rectangle(Ink.U(46), 0, Width - Ink.U(46), Height), _on || _over ? Ink.Text : Ink.Quiet, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues)
                using (var p = new Pen(Ink.Quiet) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    internal sealed class Words : Canvas
    {
        private Color _color;
        private readonly TextFormatFlags _flags;

        public Words(string text, Font font, Color color, TextFormatFlags flags)
        {
            Text = text; Font = font; _color = color; _flags = flags;
            AccessibleRole = AccessibleRole.StaticText;
            TabStop = false;
        }

        public void Set(string text)
        {
            if (Text == text) return;
            Text = text;
            AccessibleName = text;
            Invalidate();
        }

        public Color Color { set { if (_color != value) { _color = value; Invalidate(); } } }

        protected override void OnPaint(PaintEventArgs e) { Write(e.Graphics, Text, Font, ClientRectangle, _color, _flags); }
    }

    internal class PictureView : Canvas
    {
        private readonly PictureLoader _loader;
        private Bitmap _picture;
        private string _path = "", _loadedPath = "";
        private Size _loadedSize;
        public string Title = "", Subtitle = "", Empty = "";
        public Font TitleFont;

        public PictureView(PictureLoader loader)
        {
            _loader = loader;
            AccessibleRole = AccessibleRole.Graphic;
        }

        public string PicturePath { get { return _path; } }

        public void ShowPicture(string path, string title, string subtitle)
        {
            path = path ?? "";
            if (path == _path && title == Title && subtitle == Subtitle) return;
            _path = path; Title = title; Subtitle = subtitle;
            AccessibleName = title;
            Request();
            Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Request(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Request(); }

        private void Request()
        {
            if (!Visible || Width < 8 || Height < 8 || (_path == _loadedPath && Size == _loadedSize)) return;
            _loadedPath = _path; _loadedSize = Size;
            if (_path == "") { Replace(null); return; }
            string wanted = _path;
            _loader.Load(this, _path, Size, delegate(Bitmap b)
            {
                if (IsDisposed || wanted != _path) { if (b != null) b.Dispose(); return; }
                Replace(b);
            });
        }

        private void Replace(Bitmap b)
        {
            if (_picture != null) _picture.Dispose();
            _picture = b;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (_picture != null) g.DrawImage(_picture, 0, 0, Width, Height);
            else
            {
                g.Clear(Ink.Raised);
                if (Empty != "" && _path == "") Write(g, Empty, Font, Rectangle.Inflate(ClientRectangle, -Ink.U(40), 0), Ink.Quiet, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
            if (TitleFont != null && Title != "")
            {
                int h = Ink.U(64), pad = Ink.U(20);
                using (var b = new SolidBrush(Color.FromArgb(190, Ink.Night))) g.FillRectangle(b, 0, Height - h, Width, h);
                Write(g, Title, TitleFont, new Rectangle(pad, Height - h + Ink.U(11), Width - 2 * pad, Ink.U(22)), Ink.Text, TextFormatFlags.SingleLine);
                Write(g, Subtitle, Font, new Rectangle(pad, Height - h + Ink.U(35), Width - 2 * pad, Ink.U(20)), Ink.Quiet, TextFormatFlags.SingleLine);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _picture != null) { _picture.Dispose(); _picture = null; }
            base.Dispose(disposing);
        }
    }

    // One of the next images. Pressing it plays it next.
    internal sealed class NextView : PictureView
    {
        private bool _over;
        public NextView(PictureLoader loader) : base(loader)
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
        }
        protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_over || (Focused && ShowFocusCues))
                using (var p = new Pen(Ink.Moonlight, Ink.U(2)) { Alignment = PenAlignment.Inset }) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    internal sealed class MoonView : Canvas
    {
        private double _fraction;
        private bool _paused;

        public void Set(double fraction, bool paused, string description)
        {
            if (_fraction == fraction && _paused == paused) return;
            _fraction = fraction; _paused = paused;
            AccessibleName = description;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float size = Math.Min(Width, Height), c = size / 2, x = (Width - size) / 2f;
            float ring = c - Ink.U(2), disc = c - Ink.U(17);
            Color light = _paused ? Ink.Quiet : Ink.Moonlight;
            Ink.Moon(g, new RectangleF(x + c - disc, c - disc, disc * 2, disc * 2), _fraction, true, light, Color.FromArgb(29, 35, 43));
            int lit = (int)Math.Ceiling(_fraction * 30 - 0.0001);
            using (var on = new Pen(light, 1.6f * Ink.Scale))
            using (var off = new Pen(Ink.Shade, 1.6f * Ink.Scale))
                for (int i = 0; i < 30; i++)
                {
                    double a = (i * 12 - 90) * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
                    float inner = ring - Ink.U(6);
                    g.DrawLine(i < lit ? on : off, x + c + (float)(inner * cos), c + (float)(inner * sin), x + c + (float)(ring * cos), c + (float)(ring * sin));
                }
        }
    }

    internal sealed class Cell
    {
        public string Path, Name, Folder;
        public bool Favorite, Shown, Current, Match = true;
        public int Color = -1;
    }

    // The whole library as one picture: one cell per image, in its own color.
    internal sealed class WallView : Canvas
    {
        private List<Cell> _cells = new List<Cell>();
        private int _cols = 1, _rows, _top, _over = -1, _selected = -1;
        private float _w = 20, _h = 20;
        public string Empty = "";
        public event Action Pointed;
        public event Action Activated;

        public WallView()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.List;
        }

        public List<Cell> Cells { get { return _cells; } }
        public Cell Selected { get { return At(_selected); } }
        public Cell Pointing { get { return At(_over) ?? At(_selected); } }
        private Cell At(int i) { return i >= 0 && i < _cells.Count ? _cells[i] : null; }

        public void SetCells(List<Cell> cells)
        {
            string keep = Selected != null ? Selected.Path : null;
            _cells = cells;
            _over = -1;
            _selected = cells.FindIndex(delegate(Cell c) { return c.Path == keep; });
            if (_selected < 0) _selected = cells.FindIndex(delegate(Cell c) { return c.Current; });
            AccessibleName = "Color wall, " + cells.Count + " images. Use the arrow keys to move.";
            Arrange();
            Invalidate();
            if (Pointed != null) Pointed();
        }

        // Finds the largest cell that fits every image. Very large libraries scroll instead.
        private void Arrange()
        {
            int n = _cells.Count, w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
            int least = Ink.U(10);
            for (int s = Ink.U(64); ; s--)
            {
                _cols = Math.Max(1, w / s);
                _rows = (n + _cols - 1) / _cols;
                if ((long)_rows * s <= h || s <= least)
                {
                    _w = w / (float)_cols;
                    _h = _rows > 0 && (long)_rows * s <= h ? Math.Min(_w * 1.15f, h / (float)_rows) : s;
                    break;
                }
            }
            ScrollTo(_top);
        }

        private void ScrollTo(int top)
        {
            top = Math.Max(0, Math.Min(top, (int)Math.Ceiling(_rows * _h) - Height));
            if (top == _top) return;
            _top = top;
            Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        protected override void OnMouseWheel(MouseEventArgs e) { ScrollTo(_top - Math.Sign(e.Delta) * Ink.U(60)); base.OnMouseWheel(e); }

        private RectangleF CellRect(int i)
        {
            float gap = Math.Max(1, _w / 11);
            return new RectangleF(i % _cols * _w, i / _cols * _h - _top, _w - gap, _h - gap);
        }

        private int Hit(Point p)
        {
            int col = (int)(p.X / _w), row = (int)((p.Y + _top) / _h), i = row * _cols + col;
            return p.X < 0 || p.Y < 0 || col >= _cols || i >= _cells.Count ? -1 : i;
        }

        private void Redraw(int i)
        {
            if (i < 0) return;
            var r = Rectangle.Ceiling(CellRect(i));
            r.Inflate(Ink.U(4), Ink.U(4));
            Invalidate(r);
        }

        public void SetColor(Cell cell, int index)
        {
            if (index < _cells.Count && _cells[index] == cell) Redraw(index);
        }

        private void Point(int over, int selected)
        {
            if (over == _over && selected == _selected) return;
            Redraw(_over); Redraw(_selected);
            _over = over; _selected = selected;
            Redraw(_over); Redraw(_selected);
            Cursor = _over >= 0 ? Cursors.Hand : Cursors.Default;
            if (Pointed != null) Pointed();
        }

        protected override void OnMouseMove(MouseEventArgs e) { Point(Hit(e.Location), _selected); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { Point(-1, _selected); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = Hit(e.Location);
            if (i >= 0) Point(i, i);
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int step = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up ? -_cols : e.KeyCode == Keys.Down ? _cols : 0;
            if (step != 0 && _cells.Count > 0)
            {
                int i = _selected < 0 ? 0 : _selected + step;
                if (i >= 0 && i < _cells.Count)
                {
                    Point(-1, i);
                    var r = CellRect(i);
                    if (r.Top < 0) ScrollTo(_top + (int)r.Top);
                    else if (r.Bottom > Height) ScrollTo(_top + (int)Math.Ceiling(r.Bottom) - Height);
                }
                e.Handled = true;
            }
            if (e.KeyCode == Keys.Enter && Selected != null && Activated != null) Activated();
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (_cells.Count == 0)
            {
                Write(g, Empty, Font, ClientRectangle, Ink.Quiet, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            int first = Math.Max(0, (int)((e.ClipRectangle.Top + _top) / _h)) * _cols;
            int last = Math.Min(_cells.Count - 1, ((int)((e.ClipRectangle.Bottom + _top) / _h) + 1) * _cols - 1);
            using (var b = new SolidBrush(Ink.Night))
                for (int i = first; i <= last; i++)
                {
                    var c = _cells[i];
                    Color own = c.Color < 0 ? Ink.Shade : Color.FromArgb(c.Color >> 16 & 255, c.Color >> 8 & 255, c.Color & 255);
                    b.Color = Ink.Mix(own, Ink.Night, !c.Match ? 0.07 : c.Shown ? 1 : 0.36);
                    var r = CellRect(i);
                    g.FillRectangle(b, r);
                    if (c.Favorite && c.Match)
                    {
                        float d = Math.Max(2, r.Width / 4);
                        b.Color = Ink.Moonlight;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.FillEllipse(b, r.Right - d * 1.6f, r.Top + d * 0.6f, d, d);
                        g.SmoothingMode = SmoothingMode.None;
                    }
                }
            for (int i = 0; i < _cells.Count; i++) if (_cells[i].Current && i != _selected && i != _over) Outline(g, i, Ink.Quiet, 1);
            Outline(g, _over, Ink.Text, 2);
            Outline(g, _selected, Ink.Moonlight, 2);
        }

        private void Outline(Graphics g, int i, Color c, int width)
        {
            if (i < 0) return;
            var r = Rectangle.Round(CellRect(i));
            r.Inflate(Ink.U(1), Ink.U(1));
            using (var p = new Pen(c, Ink.U(width))) g.DrawRectangle(p, r);
        }
    }

    // Works out each image's color once and remembers it.
    internal sealed class ColorBook
    {
        private readonly string _file;
        private readonly Dictionary<string, string> _known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private volatile int _run;

        public ColorBook(string dataDir)
        {
            _file = Path.Combine(dataDir, "wall-colors.txt");
            try
            {
                // Each line is color|file time|path.
                foreach (string line in File.ReadAllLines(_file))
                {
                    int cut = line.IndexOf('|', 7);
                    if (cut > 0) _known[line.Substring(cut + 1)] = line.Substring(0, cut);
                }
            }
            catch { }
        }

        public void Stop() { _run++; }

        public void Fill(List<Cell> cells, Control owner, Action<Cell, int> found)
        {
            int run = ++_run;
            var t = new Thread((ThreadStart)delegate
            {
                int added = 0;
                for (int i = 0; i < cells.Count && run == _run; i++)
                {
                    var cell = cells[i];
                    if (cell.Color >= 0) continue;
                    int index = i, color = 0x3A424B;
                    try
                    {
                        string time = File.GetLastWriteTimeUtc(cell.Path).Ticks.ToString(CultureInfo.InvariantCulture), saved;
                        lock (_known) _known.TryGetValue(cell.Path, out saved);
                        if (saved != null && saved.Substring(7) == time) color = int.Parse(saved.Substring(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        else
                        {
                            using (var b = WindowsThumbs.Load(cell.Path) ?? Thumbs.Load(cell.Path, new Size(32, 18))) color = Thumbs.MainColor(b);
                            lock (_known) _known[cell.Path] = color.ToString("X6") + "|" + time;
                            if (++added % 50 == 0) Save();
                        }
                    }
                    catch { }
                    try { owner.BeginInvoke((Action)delegate { cell.Color = color; found(cell, index); }); }
                    catch { break; }
                }
                if (added % 50 != 0) Save();
            }) { IsBackground = true, Priority = ThreadPriority.Lowest };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private void Save()
        {
            try { lock (_known) SafeFile.Save(_file, string.Join("\n", _known.Select(delegate(KeyValuePair<string, string> k) { return k.Value + "|" + k.Key; }).ToArray())); }
            catch { }
        }
    }

    internal sealed class DarkPanel : Panel
    {
        public DarkPanel() { DoubleBuffered = true; BackColor = Ink.Night; }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Native.SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }
        }
    }

    // ---- the window ----

    public class MainForm : Form
    {
        private const int SideWidth = 300;
        private const string CoffeeUrl = "https://buymeacoffee.com/buch";
        private static readonly int[] DayChoices = { 7, 14, 30, 60, 90 };
        private static readonly int[] FixedChoices = { 5, 15, 30, 60 };
        private static readonly string[] Fits = { "fill", "fit", "stretch", "center", "span" };

        private readonly bool _testMode;
        private readonly string _dataDir, _configPath;
        private readonly ServiceLink _link;
        private readonly PictureLoader _loader;
        private readonly ColorBook _colors;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly ToolTip _tips = new ToolTip { InitialDelay = 500 };
        private readonly System.Windows.Forms.Timer _poll = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly System.Windows.Forms.Timer _searchWait = new System.Windows.Forms.Timer { Interval = 250 };
        private readonly Font _small = Ink.Type(13), _normal = Ink.Type(14.5f), _title = Ink.Type(17), _big = Ink.Type(34), _head = Ink.Type(20);

        private string _view = "";
        private Dictionary<string, object> _status;
        private string _libraryStamp = "", _filter = "all";
        private bool _loading;

        private InkButton[] _nav;
        private DarkPanel _nowSide, _librarySide, _settingsSide, _settings;
        // Now
        private PictureView _picture;
        private MoonView _moon;
        private Words _count, _full, _countdown, _nextWords;
        private InkButton _previous, _pause, _next, _heart, _save, _start;
        private NextView[] _nextViews;
        private ToolStripDropDown _large;
        // Library
        private WallView _wall;
        private PictureView _preview;
        private Words _cellName, _cellInfo, _wallCount;
        private TextBox _search;
        private Panel _searchLine;
        private InkButton[] _filters;
        private InkButton _showNow, _playNext, _cellHeart;
        // Settings
        private DarkPanel _folders;
        private InkButton[] _days, _fixed, _boosts, _fits;
        private TextBox _minutes;
        private Panel _minutesLine;
        private Words _minutesWord;
        private Words _pace, _note, _problems, _author;
        private InkButton _coffee;
        private MoonSwitch _boot, _auto, _repeat, _battery;
        private List<Control> _optionControls;
        private DarkPanel _daily;
        private MoonSwitch _dailyOn;
        private InkButton[] _dailyModes, _dailyKeeps;
        private InkButton _dailyShow, _dailySave;
        private Words _dailyHead, _dailyMore, _dailyText;

        // testDataDir connects to a background app started with --test-data.
        public MainForm(string testDataDir)
        {
            _testMode = testDataDir != null;
            _dataDir = testDataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterWallpaper");
            _configPath = Path.Combine(_dataDir, "config.json");
            Directory.CreateDirectory(_dataDir);

            Text = "Better Wallpaper";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Ink.Night;
            ForeColor = Ink.Text;
            Font = _normal;
            var screen = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Ink.U(1120), screen.Width - 40), Math.Min(Ink.U(640), screen.Height - 80));
            MinimumSize = new Size(Math.Min(Ink.U(860), screen.Width), Math.Min(Ink.U(640), screen.Height));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = new Icon(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app-icon.ico")); } catch { }

            CreateHandle();
            _link = new ServiceLink(this, _testMode ? 47822 : 47821, _dataDir);
            _loader = new PictureLoader(this);
            _colors = new ColorBook(_dataDir);

            SuspendLayout();
            BuildNav();
            BuildNow();
            BuildLibrary();
            BuildSettings();
            ResumeLayout();
            Arrange();
            StartBackgroundApp();
            ShowView("now");

            _poll.Tick += delegate { if (WindowState != FormWindowState.Minimized && !_link.Busy) Refresh("/status"); };
            _poll.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Dark title bar. Windows 11 can also match its exact color.
            try
            {
                int on = 1, color = ColorTranslator.ToWin32(Ink.Night);
                Native.DwmSetWindowAttribute(Handle, 20, ref on, 4);
                Native.DwmSetWindowAttribute(Handle, 35, ref color, 4);
            }
            catch { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _poll.Stop();
            _colors.Stop(); _loader.Stop(); _link.Stop();
            base.OnFormClosed(e);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (_settings != null) Arrange(); }

        // ---- building ----

        private T Put<T>(Control parent, T c) where T : Control { parent.Controls.Add(c); return c; }

        private Words Label(Control parent, string text, Font font, Color color, TextFormatFlags flags)
        {
            return Put(parent, new Words(text, font, color, flags));
        }

        private InkButton Word(Control parent, string text, Action press)
        {
            var b = new InkButton(text, null) { Font = _normal }.Fit();
            b.Click += delegate { press(); };
            return Put(parent, b);
        }

        private InkButton Box(Control parent, string text, Action press)
        {
            var b = new InkButton(text, null) { Font = _normal, Boxed = true }.Fit();
            b.Click += delegate { press(); };
            return Put(parent, b);
        }

        private InkButton GlyphButton(Control parent, string glyph, string name, Action press)
        {
            var b = new InkButton("", glyph) { AccessibleName = name, Size = new Size(Ink.U(44), Ink.U(44)) };
            b.Click += delegate { press(); };
            _tips.SetToolTip(b, name);
            return Put(parent, b);
        }

        private TextBox Field(Control parent, string hint)
        {
            var t = new TextBox { BorderStyle = BorderStyle.None, BackColor = Ink.Night, ForeColor = Ink.Text, Font = _normal, AccessibleName = hint };
            t.HandleCreated += delegate { Native.SendMessage(t.Handle, 0x1501, (IntPtr)1, hint); };
            return Put(parent, t);
        }

        private void BuildNav()
        {
            string[] names = { "Now", "Library", "Settings" };
            _nav = new InkButton[3];
            for (int i = 0; i < 3; i++)
            {
                string view = names[i].ToLowerInvariant();
                _nav[i] = Word(this, names[i], delegate { ShowView(view); });
            }
            _nowSide = Put(this, new DarkPanel());
            _librarySide = Put(this, new DarkPanel());
            _settingsSide = Put(this, new DarkPanel());
        }

        private void BuildNow()
        {
            _picture = Put(this, new PictureView(_loader) { Font = _small, TitleFont = _title, Empty = "No wallpapers yet. Add a folder in Settings." });
            var mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            _moon = Put(_nowSide, new MoonView());
            _count = Label(_nowSide, "", _big, Ink.Text, mid);
            _full = Label(_nowSide, "", _normal, Ink.Quiet, mid | TextFormatFlags.WordBreak);
            _countdown = Label(_nowSide, "", _normal, Ink.Text, mid);
            _previous = GlyphButton(_nowSide, "previous", "Previous wallpaper", delegate { Refresh("/prev"); });
            _pause = GlyphButton(_nowSide, "pause", "Pause", delegate { Refresh("/pause"); });
            _next = GlyphButton(_nowSide, "next", "Next wallpaper", delegate { Refresh("/next"); });
            _heart = GlyphButton(_nowSide, "heart", "Add to favorites", delegate { Refresh("/favorite"); });
            _save = GlyphButton(_nowSide, "save", "Keep this photo", delegate { Refresh("/daily-save"); });
            _save.Visible = false;
            _nextWords = Label(_nowSide, "Next up", _small, Ink.Quiet, TextFormatFlags.SingleLine);
            _nextViews = new NextView[3];
            for (int i = 0; i < 3; i++)
            {
                var v = Put(_nowSide, new NextView(_loader));
                v.Click += delegate
                {
                    if (v.PicturePath == "") return;
                    ShowLarge(v);
                    Refresh("/pin-next?path=" + Uri.EscapeDataString(v.PicturePath));
                };
                _nextViews[i] = v;
            }
            _start = Box(_nowSide, "Start the background app", delegate { StartBackgroundApp(); });
            _start.Visible = false;
        }

        // A larger, uncropped look at one of the next images. Any click or Esc closes it.
        private void ShowLarge(NextView from)
        {
            string path = from.PicturePath;
            Size size = LargeSize(path, new Size(Ink.U(560), Ink.U(400)));
            int caption = Ink.U(52), pad = Ink.U(14);
            var card = new Panel { BackColor = Ink.Night, Size = new Size(size.Width, size.Height + caption) };
            var picture = Put(card, new PictureView(_loader) { Size = size });
            Label(card, NameOf(path), _normal, Ink.Text, TextFormatFlags.SingleLine).SetBounds(pad, size.Height + Ink.U(8), size.Width - 2 * pad, Ink.U(20));
            Label(card, "Plays next", _small, Ink.Moonlight, TextFormatFlags.SingleLine).SetBounds(pad, size.Height + Ink.U(28), size.Width - 2 * pad, Ink.U(18));

            var popup = new ToolStripDropDown { Padding = new Padding(Ink.U(1)), BackColor = Ink.Shade, DropShadowEnabled = true, AccessibleName = "Plays next: " + NameOf(path) };
            popup.Items.Add(new ToolStripControlHost(card) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = card.Size });
            foreach (Control c in card.Controls) c.Click += delegate { popup.Close(); };
            popup.Closed += delegate
            {
                if (_large == popup) _large = null;
                // Freed after the closing click is finished, so the picture does not stay in memory.
                BeginInvoke((Action)popup.Dispose);
            };
            _large = popup;
            picture.ShowPicture(path, NameOf(path), "");
            popup.Show(LargePlace(from.RectangleToScreen(from.ClientRectangle), popup.GetPreferredSize(Size.Empty), Screen.FromControl(this).WorkingArea));
        }

        private static Size LargeSize(string path, Size most)
        {
            double w = 16, h = 9;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var img = Image.FromStream(fs, false, false)) { w = img.Width; h = img.Height; }
            }
            catch { }
            double k = Math.Min(most.Width / w, most.Height / h);
            return new Size(Math.Max(Ink.U(160), (int)Math.Round(w * k)), Math.Max(Ink.U(90), (int)Math.Round(h * k)));
        }

        // To the right of the image and just above the strip, moved left if the screen ends there.
        private static Point LargePlace(Rectangle image, Size size, Rectangle screen)
        {
            int gap = Ink.U(8);
            int x = Math.Max(screen.Left, Math.Min(image.Right + gap, screen.Right - gap - size.Width));
            return new Point(x, Math.Max(screen.Top, image.Top - gap - size.Height));
        }

        private void BuildLibrary()
        {
            _wall = Put(this, new WallView { Font = _normal, Empty = "Loading your library" });
            _wall.Pointed += PointedChanged;
            _wall.Activated += delegate { CellCommand("/set-active"); };
            _preview = Put(_librarySide, new PictureView(_loader));
            _cellName = Label(_librarySide, "", _title, Ink.Text, TextFormatFlags.SingleLine);
            _cellInfo = Label(_librarySide, "", _small, Ink.Quiet, TextFormatFlags.SingleLine);
            _showNow = Box(_librarySide, "Show now", delegate { CellCommand("/set-active"); });
            _playNext = Box(_librarySide, "Play next", delegate { CellCommand("/pin-next"); });
            _cellHeart = GlyphButton(_librarySide, "heart", "Add to favorites", delegate { CellCommand("/favorite"); });
            _search = Field(_librarySide, "Search by name or folder");
            _searchLine = Put(_librarySide, new Panel { BackColor = Ink.Shade });
            _search.TextChanged += delegate { _searchWait.Stop(); _searchWait.Start(); };
            _searchWait.Tick += delegate { _searchWait.Stop(); FindMatches(); };
            string[] keys = { "all", "favorites", "shown", "remaining" }, names = { "All", "Favorites", "Shown", "Unseen" };
            _filters = new InkButton[4];
            for (int i = 0; i < 4; i++)
            {
                string key = keys[i];
                _filters[i] = Word(_librarySide, names[i], delegate
                {
                    _filter = key;
                    for (int k = 0; k < 4; k++) _filters[k].Active = keys[k] == key;
                    FindMatches();
                });
                _filters[i].Choice = true;
            }
            _filters[0].Active = true;
            _wallCount = Label(_librarySide, "", _small, Ink.Quiet, TextFormatFlags.WordBreak);
        }

        private InkButton[] Choices(string[] names, Action<int> choose) { return Choices(_settings, names, choose); }

        private InkButton[] Choices(Control parent, string[] names, Action<int> choose)
        {
            var list = new InkButton[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                list[i] = Word(parent, names[i], delegate { choose(index); });
                list[i].Choice = true;
            }
            return list;
        }

        private MoonSwitch Switch(string text, string key)
        {
            var s = Put(_settings, new MoonSwitch(text) { Font = _normal, Size = new Size(Ink.U(360), Ink.U(30)) });
            s.Switched += delegate { SaveSettings(delegate(Dictionary<string, object> c) { c[key] = s.On; }); };
            return s;
        }

        private void BuildSettings()
        {
            _settings = Put(this, new DarkPanel { AutoScroll = true });
            _folders = Put(_settings, new DarkPanel());
            _optionControls = new List<Control>();
            BuildDaily();

            _optionControls.Add(Label(_settings, "Show everything in", _head, Ink.Text, TextFormatFlags.SingleLine));
            _days = Choices(DayChoices.Select(delegate(int d) { return d.ToString(); }).ToArray(), delegate(int i) { SaveTiming("days", "targetDays", DayChoices[i]); });
            _pace = Label(_settings, "", _small, Ink.Quiet, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            _fixed = Choices(new[] { "5 min", "15 min", "30 min", "1 hour" }, delegate(int i) { SaveTiming("fixed", "intervalSeconds", FixedChoices[i] * 60); });
            _minutes = Field(_settings, "other");
            _minutes.AccessibleName = "Other time in minutes";
            _minutesLine = Put(_settings, new Panel { BackColor = Ink.Shade });
            _minutesWord = Label(_settings, "min", _normal, Ink.Quiet, TextFormatFlags.SingleLine);
            _minutes.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; UseMinutes(); } };
            _minutes.Leave += delegate { if (!_loading) UseMinutes(); };
            _boosts = Choices(new[] { "2 times", "3 times", "4 times" }, delegate(int i) { SaveSettings(delegate(Dictionary<string, object> c) { c["favoriteBoostMultiplier"] = i + 2; }); });
            _fits = Choices(new[] { "Fill", "Fit", "Stretch", "Center", "Span" }, delegate(int i) { SaveSettings(delegate(Dictionary<string, object> c) { c["fitMode"] = Fits[i]; }); });
            _boot = Switch("Start with Windows", "startOnBoot");
            _auto = Switch("Add new images automatically", "autoScanNewFiles");
            _repeat = Switch("Never show the same image twice in a row", "avoidConsecutiveDuplicates");
            _battery = Switch("Pause on battery", "pauseOnBattery");

            Box(_settingsSide, "Scan folders now", delegate { Note("Scanning", false); _link.Send("/scan", delegate(Dictionary<string, object> d) { Apply(d); Note(d == null ? "Could not scan. The background app is not running." : "Scan finished. " + _status["totalCount"] + " images found.", d == null); }); });
            Box(_settingsSide, "Export profile", ExportProfile);
            Box(_settingsSide, "Import profile", ImportProfile);
            Box(_settingsSide, "Start a fresh cycle", FreshCycle);
            _note = Label(_settingsSide, "", _small, Ink.Quiet, TextFormatFlags.WordBreak);
            _problems = Label(_settingsSide, "", _small, Ink.Warning, TextFormatFlags.WordBreak);
            _author = Label(_settingsSide, "author: buch", _small, Ink.Quiet, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            _coffee = Word(_settingsSide, "Buy me a coffee", OpenCoffee);
            _coffee.Font = _small;
            _coffee.Fit();
            _tips.SetToolTip(_coffee, "Opens buymeacoffee.com/buch in your browser");
        }

        private void BuildDaily()
        {
            _daily = Put(_settings, new DarkPanel());
            _dailyHead = Label(_daily, "Bing photo of the day", _head, Ink.Text, TextFormatFlags.SingleLine);
            _dailyOn = Put(_daily, new MoonSwitch("Show a new photo every day") { Font = _normal });
            _dailyOn.Switched += delegate { SaveSettings(delegate(Dictionary<string, object> c) { c["dailyPhoto"] = _dailyOn.On; }); };
            _dailyModes = Choices(_daily, new[] { "First each day", "All day" }, delegate(int i) { SaveSettings(delegate(Dictionary<string, object> c) { c["dailyPhotoMode"] = i == 1 ? "day" : "first"; }); });
            _tips.SetToolTip(_dailyModes[0], "Shows it for one turn, then your own images go on");
            _tips.SetToolTip(_dailyModes[1], "Keeps it up until the next photo. Your own images wait.");
            _dailyMore = Label(_daily, "when the day ends", _small, Ink.Quiet, TextFormatFlags.SingleLine);
            _dailyKeeps = Choices(_daily, new[] { "Delete it", "Keep it" }, delegate(int i) { SaveSettings(delegate(Dictionary<string, object> c) { c["dailyPhotoKeep"] = i == 1; }); });
            _dailyText = Label(_daily, "", _small, Ink.Quiet, TextFormatFlags.WordBreak);
            _dailyShow = Box(_daily, "Show now", delegate { Refresh("/daily-show"); });
            _dailySave = Box(_daily, "Keep this one", delegate { Refresh("/daily-save"); });
            _dailyShow.Width = _dailySave.Width = Math.Max(_dailyShow.Width, _dailySave.Width);
        }

        private void ArrangeDaily(int x, int y, int width)
        {
            bool on = _dailyOn.On;
            foreach (var c in _dailyModes.Concat(_dailyKeeps).Concat(new[] { _dailyShow, _dailySave }).Cast<Control>().Concat(new Control[] { _dailyMore, _dailyText })) c.Visible = on;
            _dailyHead.SetBounds(0, 0, width, Ink.U(28));
            _dailyOn.SetBounds(0, Ink.U(36), width, Ink.U(28));
            RowOf(_dailyModes, 2, 0, Ink.U(74), width);
            _dailyMore.SetBounds(0, Ink.U(114), width, Ink.U(18));
            RowOf(_dailyKeeps, 2, 0, Ink.U(136), width);
            _dailyText.SetBounds(0, Ink.U(178), width, Ink.U(38));
            _dailyShow.Location = new Point(0, Ink.U(222));
            _dailySave.Location = new Point(_dailyShow.Right + Ink.U(8), _dailyShow.Top);
            _daily.SetBounds(x, y, width, Ink.U(on ? 262 : 68));
        }

        private object Daily(string key)
        {
            var d = _status == null || !_status.ContainsKey("daily") ? null : _status["daily"] as Dictionary<string, object>;
            return d == null ? null : Get(d, key, null);
        }

        private bool DailyIs(string key) { return Convert.ToBoolean(Daily(key) ?? false); }

        private void ShowDaily()
        {
            bool up = DailyIs("showing"), ready = DailyIs("ready"), saved = DailyIs("saved");
            string credit = Convert.ToString(Daily("credit")), problem = Convert.ToString(Daily("problem"));
            _dailyText.Color = problem != "" ? Ink.Warning : Ink.Quiet;
            _dailyText.Set(problem != "" ? problem : !ready ? "Getting today's photo"
                : Daily("title") + ". " + Daily("place") + (credit == "" ? "" : ", \u00a9 " + credit));
            _dailyShow.Enabled = !up; _dailyShow.Active = up;
            _dailyShow.Say(up ? "On now" : "Show now");
            _dailySave.Enabled = ready && !saved; _dailySave.Active = saved;
            _dailySave.Say(saved ? "Kept" : "Keep this one");
            _tips.SetToolTip(_dailySave, "Saves it in " + Daily("folder"));
            _save.Active = saved;
            _save.Enabled = !saved;
            SetGlyph(_save, "save", saved ? "Kept in " + Daily("folder") : "Keep this photo");
        }

        // ---- arranging ----

        private void Arrange()
        {
            int side = Ink.U(SideWidth), w = ClientSize.Width, h = ClientSize.Height, stage = w - side, navH = Ink.U(60);
            if (h < 50) return;

            int total = _nav.Sum(delegate(InkButton b) { return b.Width; }) + 2 * Ink.U(8), x = stage + (side - total) / 2;
            foreach (var b in _nav) { b.Location = new Point(x, Ink.U(18)); x += b.Width + Ink.U(8); }
            foreach (var p in new[] { _nowSide, _librarySide, _settingsSide }) p.SetBounds(stage, navH, side, h - navH);
            _picture.SetBounds(0, 0, stage, h);
            int pad = Ink.U(24);
            _wall.SetBounds(pad, pad, stage - pad, h - 2 * pad);
            _settings.SetBounds(0, 0, stage, h);
            ArrangeNow(side, h - navH);
            ArrangeLibrary(side, h - navH);
            ArrangeSettings(stage);
            int sy = Ink.U(12), inner = side - 2 * pad;
            foreach (Control c in _settingsSide.Controls)
            {
                if (c is InkButton && c != _coffee) { c.SetBounds(pad, sy, inner, Ink.U(38)); sy += Ink.U(46); }
            }
            _note.SetBounds(pad, sy + Ink.U(8), inner, Ink.U(74));
            int last = h - navH - Ink.U(42);
            _coffee.Location = new Point(side - pad + Ink.U(8) - _coffee.Width, last);
            _author.SetBounds(pad, last, _coffee.Left - pad, _coffee.Height);
            _problems.SetBounds(pad, _note.Bottom + Ink.U(8), inner, Math.Max(0, _author.Top - _note.Bottom - Ink.U(20)));
        }

        private void ArrangeNow(int side, int h)
        {
            int pad = Ink.U(24), stripH = Ink.U(50), strip = h - pad - stripH;
            _nextWords.SetBounds(pad, strip - Ink.U(24), side - 2 * pad, Ink.U(20));
            int gap = Ink.U(8), each = (side - 2 * pad - 2 * gap) / 3;
            for (int i = 0; i < 3; i++) _nextViews[i].SetBounds(pad + i * (each + gap), strip, each, stripH);

            // The moon takes whatever height is left, up to 220.
            int rest = Ink.U(16 + 44 + 24 + 22 + 26 + 50), free = strip - Ink.U(24) - rest;
            int moon = Math.Max(Ink.U(90), Math.Min(Ink.U(220), free - Ink.U(12)));
            int y = Math.Max(0, (free - moon) / 2);
            _moon.SetBounds((side - moon) / 2, y, moon, moon); y += moon + Ink.U(16);
            _count.SetBounds(0, y, side, Ink.U(44)); y += Ink.U(44);
            _full.SetBounds(pad, y, side - 2 * pad, Ink.U(24)); y += Ink.U(24 + 22);
            _countdown.SetBounds(0, y, side, Ink.U(26)); y += Ink.U(26);
            var row = new[] { _previous, _pause, _next, _heart };
            int bx = (side - row.Length * _pause.Width - 3 * Ink.U(8)) / 2;
            foreach (var b in row) { b.Location = new Point(bx, y); bx += b.Width + Ink.U(8); }
            _save.Location = _heart.Location;
            _start.Location = new Point((side - _start.Width) / 2, y);
        }

        private void ArrangeLibrary(int side, int h)
        {
            int pad = Ink.U(24), inner = side - 2 * pad, y = Ink.U(8);
            _preview.SetBounds(pad, y, inner, inner * 9 / 16); y = _preview.Bottom + Ink.U(14);
            _cellName.SetBounds(pad, y, inner, Ink.U(24)); y += Ink.U(26);
            _cellInfo.SetBounds(pad, y, inner, Ink.U(20)); y += Ink.U(32);
            int half = (inner - _cellHeart.Width - Ink.U(14)) / 2;
            _showNow.SetBounds(pad, y, half, _showNow.Height);
            _playNext.SetBounds(_showNow.Right + Ink.U(8), y, half, _playNext.Height);
            _cellHeart.Location = new Point(side - pad - _cellHeart.Width + Ink.U(2), y - Ink.U(4)); y += Ink.U(64);
            _search.SetBounds(pad, y, inner, _search.PreferredHeight); y = _search.Bottom + Ink.U(5);
            _searchLine.SetBounds(pad, y, inner, Math.Max(1, Ink.U(1))); y += Ink.U(12);
            // The filters share the full width, each with the same room around its word.
            int x = pad, gap = Ink.U(4);
            var words = _filters.Select(delegate(InkButton b) { return TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding).Width; }).ToArray();
            int room = (inner - 3 * gap - words.Sum()) / 4;
            for (int i = 0; i < 4; i++) { _filters[i].SetBounds(x, y, words[i] + room, _filters[i].Height); x = _filters[i].Right + gap; }
            _wallCount.SetBounds(pad, y + Ink.U(44), inner, Ink.U(60));
        }

        private void ArrangeSettings(int stage)
        {
            _settings.AutoScrollPosition = Point.Empty;
            int pad = Ink.U(32), bar = SystemInformation.VerticalScrollBarWidth;
            bool twoColumns = stage >= Ink.U(780);
            int col = twoColumns ? (stage - bar - 3 * pad) / 2 : stage - bar - 2 * pad;
            _folders.SetBounds(pad, pad, col, _folders.Height);
            ArrangeFolders();
            int left = twoColumns ? 2 * pad + col : pad, y = pad;
            ArrangeDaily(pad, _folders.Bottom + Ink.U(twoColumns ? 12 : 20), col);
            if (!twoColumns) y = _daily.Bottom + pad;

            _optionControls[0].SetBounds(left, y, col, Ink.U(28)); y += Ink.U(34);
            RowOf(_days, 5, left, y, col);
            var lastDay = _days[4];
            _pace.SetBounds(lastDay.Right + Ink.U(6), y, Math.Max(0, left + col - lastDay.Right - Ink.U(6)), lastDay.Height); y += Ink.U(40);
            y = Section(1, "or keep each one for", _small, left, y, col);
            RowOf(_fixed, 4, left, y, col);
            _minutes.SetBounds(_fixed[3].Right + Ink.U(8), y + Ink.U(6), Ink.U(40), _minutes.PreferredHeight);
            _minutesLine.SetBounds(_minutes.Left, _minutes.Bottom + Ink.U(2), _minutes.Width, Math.Max(1, Ink.U(1)));
            _minutesWord.SetBounds(_minutes.Right + Ink.U(6), y + Ink.U(7), Ink.U(30), Ink.U(20)); y += Ink.U(52);
            y = Section(2, "Show favorites", _head, left, y, col);
            RowOf(_boosts, 3, left, y, col); y += Ink.U(52);
            y = Section(3, "Fit to screen", _head, left, y, col);
            RowOf(_fits, 5, left, y, col); y += Ink.U(52);
            foreach (var s in new[] { _boot, _auto, _repeat, _battery }) { s.SetBounds(left, y, col, Ink.U(30)); y += Ink.U(32); }
        }

        private int Section(int index, string text, Font font, int x, int y, int width)
        {
            if (_optionControls.Count <= index)
                _optionControls.Add(Label(_settings, text, font, font == _head ? Ink.Text : Ink.Quiet, TextFormatFlags.SingleLine));
            int h = font == _head ? 34 : 22;
            _optionControls[index].SetBounds(x, y, width, Ink.U(h - 4));
            return y + Ink.U(h);
        }

        private static void RowOf(InkButton[] row, int count, int x, int y, int width)
        {
            for (int i = 0; i < count; i++) { row[i].Location = new Point(x, y); x += row[i].Width + Ink.U(4); }
        }

        private void ArrangeFolders()
        {
            int y = 0, w = _folders.Width;
            foreach (Control c in _folders.Controls)
            {
                string kind = c.Tag as string;
                if (kind == "head") { c.SetBounds(0, 0, w, Ink.U(28)); y = Ink.U(42); }
                else if (kind == "name") { c.SetBounds(0, y, w - Ink.U(80), Ink.U(24)); }
                else if (kind == "remove") { c.Location = new Point(w - c.Width + Ink.U(8), y - Ink.U(5)); y += Ink.U(24); }
                else if (kind == "path") { c.SetBounds(0, y, w, Ink.U(20)); y += Ink.U(26); }
                else if (kind == "switch") { c.SetBounds(0, y, w, Ink.U(28)); y += Ink.U(28); }
                else if (kind == "gap") { c.SetBounds(0, y + Ink.U(12), w, Math.Max(1, Ink.U(1))); y += Ink.U(28); }
                else if (kind == "add") { c.Location = new Point(0, y); y += Ink.U(48); }
            }
            _folders.Height = y;
        }

        private void ShowView(string view)
        {
            if (_view == view) return;
            _view = view;
            foreach (var b in _nav) b.Active = b.Text.ToLowerInvariant() == view;
            _picture.Visible = _nowSide.Visible = view == "now";
            _wall.Visible = _librarySide.Visible = view == "library";
            _settings.Visible = _settingsSide.Visible = view == "settings";
            if (view == "settings") LoadSettings();
            if (view == "library") LoadLibrary();
            else _colors.Stop();
            Refresh("/status");
        }

        // ---- status ----

        private void Refresh(string command)
        {
            _link.Send(command, Apply);
        }

        private int Int(string key) { return Convert.ToInt32(_status[key]); }

        private void Apply(Dictionary<string, object> data)
        {
            if (IsDisposed) return;
            bool here = data != null && data.ContainsKey("totalCount");
            _start.Visible = !here;
            bool daily = here && Convert.ToBoolean(Get((Dictionary<string, object>)data["daily"], "showing", false));
            foreach (var b in new[] { _previous, _pause, _next }) b.Visible = here;
            _heart.Visible = here && !daily;
            _save.Visible = daily;
            if (!here)
            {
                _countdown.Set("The background app is not running");
                return;
            }
            _status = data;
            int shown = Int("shownCount"), total = Int("totalCount"), days = Int("daysLeft");
            bool paused = Convert.ToBoolean(data["isPaused"]), favorite = Convert.ToBoolean(data["isFavorite"]);
            string current = data["currentWallpaper"] as string;

            ShowDaily();
            string credit = Convert.ToString(Daily("credit"));
            if (daily) _picture.ShowPicture(current, Convert.ToString(Daily("title")), "Bing, " + Daily("place") + (credit == "" ? "" : ", \u00a9 " + credit));
            else _picture.ShowPicture(current, NameOf(current), FolderOf(current));
            _moon.Set(total > 0 ? shown / (double)total : 0, paused, shown + " of " + total + " shown");
            _count.Set(shown + " of " + total);
            bool waits = daily && DailyIs("allDay");
            _full.Set(waits ? "your own images are waiting" : total == 0 ? "" : shown >= total ? "full moon" : days <= 1 ? "full moon within a day" : "full moon in about " + days + " days");
            _countdown.Set(total == 0 ? "" : paused ? "Paused" : waits ? "Bing photo, all day" : "Next in " + Clock(Int("remainingSeconds")));
            _previous.Enabled = Int("historyCount") > 0 || daily;
            _pause.Active = paused;
            _heart.Active = favorite;
            SetGlyph(_pause, paused ? "play" : "pause", paused ? "Resume" : "Pause");
            SetGlyph(_heart, favorite ? "heart-full" : "heart", favorite ? "Remove from favorites" : "Add to favorites");

            var next = new List<string>();
            if (data["nextWallpaper"] is string) next.Add((string)data["nextWallpaper"]);
            var upcoming = data["upcoming"] as ArrayList;
            if (upcoming != null) next.AddRange(upcoming.Cast<object>().Select(Convert.ToString));
            _nextWords.Visible = next.Count > 0;
            for (int i = 0; i < 3; i++)
            {
                string path = i < next.Count ? next[i] : "";
                _nextViews[i].Visible = path != "" && _view == "now";
                if (path == _nextViews[i].PicturePath) continue;
                _nextViews[i].ShowPicture(path, NameOf(path), "");
                _tips.SetToolTip(_nextViews[i], i == 0 ? NameOf(path) + "\nClick to see it" : NameOf(path) + "\nClick to see it and play it next");
            }

            var problems = (data["problems"] as ArrayList ?? new ArrayList()).Cast<object>().Select(Convert.ToString).ToList();
            _problems.Set(string.Join("\n", problems.Take(4).ToArray()) + (problems.Count > 4 ? "\nand " + (problems.Count - 4) + " more" : ""));
            if (_view == "settings") _pace.Set(Convert.ToString(data["timingMode"]) == "days" ? "days, one every " + Pace(Int("intervalSeconds")) : "days");
            if (_view == "library") PointedChanged();
            if (_view == "library" && LibraryStamp() != _libraryStamp) LoadLibrary();
        }

        private void SetGlyph(InkButton b, string glyph, string name)
        {
            if (b.AccessibleName != name) _tips.SetToolTip(b, name);
            b.SetGlyph(glyph, name);
        }

        private static string NameOf(string path) { return string.IsNullOrEmpty(path) ? "" : Path.GetFileNameWithoutExtension(path); }
        private static string FolderOf(string path) { return string.IsNullOrEmpty(path) ? "" : Path.GetFileName(Path.GetDirectoryName(path) ?? ""); }

        private static string Clock(int s)
        {
            s = Math.Max(0, s);
            return s >= 3600 ? string.Format("{0}:{1:D2}:{2:D2}", s / 3600, s % 3600 / 60, s % 60) : string.Format("{0}:{1:D2}", s / 60, s % 60);
        }

        private static string Pace(int seconds)
        {
            return seconds >= 5400 ? Math.Round(seconds / 3600.0, 1) + " hours" : Math.Round(seconds / 60.0) + " min";
        }

        private void StartBackgroundApp()
        {
            if (_testMode) return;
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BetterWallpaperService.exe");
            try { if (Process.GetProcessesByName("BetterWallpaperService").Length == 0 && File.Exists(exe)) Process.Start(exe); }
            catch { }
        }

        // ---- library ----

        private string LibraryStamp()
        {
            return _status == null ? "" : string.Join("|", new[] { "cycleNumber", "shownCount", "totalCount", "favoritesCount", "currentWallpaper" }
                .Select(delegate(string k) { return Convert.ToString(_status[k]); }).ToArray());
        }

        private void LoadLibrary()
        {
            _libraryStamp = LibraryStamp();
            _link.Send("/library?filter=all&limit=1000000", delegate(Dictionary<string, object> data)
            {
                if (data == null || !data.ContainsKey("items")) { _wall.Empty = "The background app is not running."; _wall.Invalidate(); return; }
                var old = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in _wall.Cells) old[c.Path] = c;
                var cells = new List<Cell>();
                foreach (Dictionary<string, object> item in (ArrayList)data["items"])
                {
                    var c = new Cell
                    {
                        Path = (string)item["path"], Name = (string)item["name"], Folder = (string)item["folder"],
                        Favorite = (bool)item["isFavorite"], Shown = (bool)item["shown"], Current = (bool)item["isCurrent"]
                    };
                    Cell before;
                    if (old.TryGetValue(c.Path, out before)) { c.Color = before.Color; c.Match = before.Match; }
                    cells.Add(c);
                }
                _wall.Empty = "No wallpapers yet. Add a folder in Settings.";
                _wall.SetCells(cells);
                FindMatches();
                if (_view == "library") _colors.Fill(cells, this, _wall.SetColor);
            });
        }

        private void FindMatches()
        {
            string words = _search.Text.Trim(), filter = _filter;
            if (words == "" && filter == "all") { ShowMatches(null); return; }
            _link.Send("/library?filter=" + filter + "&q=" + Uri.EscapeDataString(words) + "&limit=1000000", delegate(Dictionary<string, object> data)
            {
                if (data == null || words != _search.Text.Trim() || filter != _filter) return;
                ShowMatches(new HashSet<string>(((ArrayList)data["items"]).Cast<Dictionary<string, object>>()
                    .Select(delegate(Dictionary<string, object> d) { return (string)d["path"]; }), StringComparer.OrdinalIgnoreCase));
            });
        }

        private void ShowMatches(HashSet<string> paths)
        {
            foreach (var c in _wall.Cells) c.Match = paths == null || paths.Contains(c.Path);
            _wall.Invalidate();
            _wallCount.Set(_wall.Cells.Count == 0 ? "" : paths != null ? paths.Count + (paths.Count == 1 ? " match" : " matches")
                : "Each cell is one image in its own color. It lights up once it has been shown.");
        }

        private void PointedChanged()
        {
            var c = _wall.Pointing;
            _preview.ShowPicture(c == null ? "" : c.Path, "", "");
            _cellName.Set(c == null ? "" : c.Name);
            _cellInfo.Set(c == null ? "" : c.Folder + ", " + (c.Current ? "on your desktop" : c.Shown ? "shown this cycle" : "not shown yet"));
            // The buttons always act on the selected cell, so they step back while another is pointed at.
            bool same = c != null && c == _wall.Selected;
            bool current = c != null && c.Current;
            bool next = c != null && !current && _status != null && string.Equals(_status["nextWallpaper"] as string, c.Path, StringComparison.OrdinalIgnoreCase);
            _showNow.Enabled = same && !current;
            _playNext.Enabled = same && !current && !next;
            _showNow.Active = current;
            _playNext.Active = next;
            _showNow.Say(current ? "On now" : "Show now");
            _playNext.Say(next ? "Plays next" : "Play next");
            _cellHeart.Enabled = same;
            bool fav = c != null && c.Favorite;
            _cellHeart.Active = fav;
            SetGlyph(_cellHeart, fav ? "heart-full" : "heart", fav ? "Remove from favorites" : "Add to favorites");
        }

        private void CellCommand(string command)
        {
            var c = _wall.Selected;
            if (c != null) Refresh(command + "?path=" + Uri.EscapeDataString(c.Path));
        }

        // ---- settings ----

        private Dictionary<string, object> ReadConfig()
        {
            LoadResult result;
            return SafeFile.Load<Dictionary<string, object>>(_configPath,
                delegate(string s) { return _json.Deserialize<Dictionary<string, object>>(s); }, out result) ?? new Dictionary<string, object>();
        }

        private void SaveSettings(Action<Dictionary<string, object>> change)
        {
            if (_loading) return;
            try
            {
                var cfg = ReadConfig();
                // Never replace real settings with an empty set after a failed read.
                if (!cfg.ContainsKey("folders")) { Note("Settings could not be read. Try again.", true); return; }
                change(cfg);
                SafeFile.Save(_configPath, _json.Serialize(cfg));
                Note("", false);
            }
            catch (Exception ex) { Note("Settings were not saved: " + ex.Message, true); }
            LoadSettings();
            Refresh("/reload");
        }

        private void SaveTiming(string mode, string key, int value)
        {
            SaveSettings(delegate(Dictionary<string, object> c) { c["timingMode"] = mode; c[key] = value; });
        }

        private void UseMinutes()
        {
            string typed = _minutes.Text.Trim();
            double minutes;
            if (typed == "" || typed == (string)_minutes.Tag) return;
            if (!double.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out minutes) || minutes < 0.1 || minutes > 1440)
            {
                Note("Enter a time from 0.1 to 1440 minutes.", true);
                return;
            }
            SaveTiming("fixed", "intervalSeconds", Math.Max(5, (int)Math.Round(minutes * 60)));
        }

        private static object Get(Dictionary<string, object> d, string key, object fallback)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v : fallback;
        }

        private void LoadSettings()
        {
            _loading = true;
            try
            {
                var cfg = ReadConfig();
                bool isFixed = Convert.ToString(Get(cfg, "timingMode", "days")) == "fixed";
                int days = Convert.ToInt32(Get(cfg, "targetDays", 30)), seconds = Convert.ToInt32(Get(cfg, "intervalSeconds", 1800));
                for (int i = 0; i < DayChoices.Length; i++) _days[i].Active = !isFixed && days == DayChoices[i];
                bool preset = false;
                for (int i = 0; i < FixedChoices.Length; i++) preset |= _fixed[i].Active = isFixed && seconds == FixedChoices[i] * 60;
                _minutes.Text = isFixed && !preset ? Math.Round(seconds / 60.0, 1).ToString(CultureInfo.CurrentCulture) : "";
                _minutes.Tag = _minutes.Text;
                _minutes.ForeColor = Ink.Moonlight;
                _minutesLine.BackColor = _minutes.Text != "" ? Ink.Moonlight : Ink.Shade;
                _minutesWord.Color = _minutes.Text != "" ? Ink.Moonlight : Ink.Quiet;
                int boost = Convert.ToInt32(Get(cfg, "favoriteBoostMultiplier", 3));
                for (int i = 0; i < 3; i++) _boosts[i].Active = boost == i + 2;
                string fit = Convert.ToString(Get(cfg, "fitMode", "fill")).ToLowerInvariant();
                for (int i = 0; i < Fits.Length; i++) _fits[i].Active = fit == Fits[i];
                _boot.On = Convert.ToBoolean(Get(cfg, "startOnBoot", true));
                _auto.On = Convert.ToBoolean(Get(cfg, "autoScanNewFiles", true));
                _repeat.On = Convert.ToBoolean(Get(cfg, "avoidConsecutiveDuplicates", true));
                _battery.On = Convert.ToBoolean(Get(cfg, "pauseOnBattery", false));
                _dailyOn.On = Convert.ToBoolean(Get(cfg, "dailyPhoto", false));
                bool allDay = Convert.ToString(Get(cfg, "dailyPhotoMode", "first")) == "day", keep = Convert.ToBoolean(Get(cfg, "dailyPhotoKeep", false));
                _dailyModes[0].Active = !allDay; _dailyModes[1].Active = allDay;
                _dailyKeeps[0].Active = !keep; _dailyKeeps[1].Active = keep;
                if (_dailyModes[0].Visible != _dailyOn.On) ArrangeSettings(ClientSize.Width - Ink.U(SideWidth));
                ShowFolders(Get(cfg, "folders", new ArrayList()) as ArrayList ?? new ArrayList());
            }
            finally { _loading = false; }
        }

        private void ShowFolders(ArrayList folders)
        {
            // Rebuild only when something changed, so keyboard focus stays where it was.
            string stamp = _json.Serialize(folders);
            if ((string)_folders.Tag == stamp) return;
            _folders.Tag = stamp;
            foreach (Control c in _folders.Controls.Cast<Control>().ToList()) c.Dispose();

            Label(_folders, "Your folders", _head, Ink.Text, TextFormatFlags.SingleLine).Tag = "head";
            int index = 0;
            foreach (Dictionary<string, object> f in folders)
            {
                int i = index++;
                string path = Convert.ToString(Get(f, "path", ""));
                string name = Path.GetFileName(path.TrimEnd('\\'));
                Label(_folders, name == "" ? path : name, _title, Ink.Text, TextFormatFlags.SingleLine).Tag = "name";
                var remove = Word(_folders, "Remove", delegate { RemoveFolder(i, path); });
                remove.Tag = "remove";
                remove.AccessibleName = "Remove " + path;
                Label(_folders, path, _small, Ink.Quiet, TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis).Tag = "path";
                FolderSwitch(f, i, "Use these images", "enabled");
                FolderSwitch(f, i, "Watch for new images", "watchForChanges");
                FolderSwitch(f, i, "Include subfolders", "includeSubfolders");
                Put(_folders, new Panel { BackColor = Ink.Line, Tag = "gap" });
            }
            Box(_folders, "Add a folder", AddFolder).Tag = "add";
            ArrangeSettings(ClientSize.Width - Ink.U(SideWidth));
        }

        private void FolderSwitch(Dictionary<string, object> folder, int index, string text, string key)
        {
            var s = Put(_folders, new MoonSwitch(text) { Font = _normal, Tag = "switch", On = Convert.ToBoolean(Get(folder, key, true)) });
            s.Switched += delegate
            {
                bool on = s.On;
                // Wait until this click is finished, because saving can rebuild the list.
                BeginInvoke((Action)delegate
                {
                    SaveSettings(delegate(Dictionary<string, object> c) { ((Dictionary<string, object>)((ArrayList)c["folders"])[index])[key] = on; });
                });
            };
        }

        private void AddFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Choose a folder of wallpapers" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string path = dlg.SelectedPath;
                SaveSettings(delegate(Dictionary<string, object> c)
                {
                    var list = (ArrayList)c["folders"];
                    if (list.Cast<Dictionary<string, object>>().Any(delegate(Dictionary<string, object> f) { return string.Equals(Convert.ToString(f["path"]), path, StringComparison.OrdinalIgnoreCase); })) return;
                    list.Add(new Dictionary<string, object>
                    {
                        { "name", Path.GetFileName(path) }, { "path", path }, { "enabled", true }, { "watchForChanges", true }, { "includeSubfolders", true }
                    });
                });
            }
        }

        private void RemoveFolder(int index, string path)
        {
            if (((ArrayList)Get(ReadConfig(), "folders", new ArrayList())).Count <= 1) { Note("Keep at least one folder. Add another before removing this one.", true); return; }
            if (MessageBox.Show(this, "Stop using this folder?\n\n" + path + "\n\nYour image files are not deleted.", "Better Wallpaper", MessageBoxButtons.OKCancel, MessageBoxIcon.None) != DialogResult.OK) return;
            BeginInvoke((Action)delegate { SaveSettings(delegate(Dictionary<string, object> c) { ((ArrayList)c["folders"]).RemoveAt(index); }); });
        }

        private void OpenCoffee()
        {
            try { Process.Start(CoffeeUrl); }
            catch { Note("Could not open your browser. The page is " + CoffeeUrl.Replace("https://", "") + ".", true); }
        }

        private void FreshCycle()
        {
            if (MessageBox.Show(this, "Start a fresh cycle?\n\nEvery image will count as not shown yet, and the moon starts again.", "Better Wallpaper", MessageBoxButtons.OKCancel, MessageBoxIcon.None) != DialogResult.OK) return;
            Refresh("/reset-cycle");
            Note("A fresh cycle has started.", false);
        }

        private void Note(string text, bool problem)
        {
            _note.Color = problem ? Ink.Warning : Ink.Quiet;
            _note.Set(text);
        }

        private void ExportProfile()
        {
            using (var dlg = new SaveFileDialog { Title = "Export profile", Filter = "Better Wallpaper profile (*.json)|*.json", FileName = "better-wallpaper-profile.json" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string file = dlg.FileName;
                _link.Raw("/export-profile", delegate(string text)
                {
                    try
                    {
                        if (text == null) throw new Exception("the background app is not running.");
                        File.WriteAllText(file, text, Encoding.UTF8);
                        Note("Profile saved to " + Path.GetFileName(file) + ".", false);
                    }
                    catch (Exception ex) { Note("Profile was not saved: " + ex.Message, true); }
                });
            }
        }

        private void ImportProfile()
        {
            using (var dlg = new OpenFileDialog { Title = "Import profile", Filter = "Better Wallpaper profile (*.json)|*.json|All files (*.*)|*.*" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string text;
                try { text = File.ReadAllText(dlg.FileName, Encoding.UTF8); }
                catch (Exception ex) { Note("Profile could not be read: " + ex.Message, true); return; }
                _link.Post("/import-profile", text, delegate(Dictionary<string, object> r)
                {
                    if (r == null || !Convert.ToBoolean(Get(r, "ok", false)))
                    {
                        Note(r == null ? "Profile was not imported. The background app is not running." : "Profile was not imported: " + Get(r, "error", "not a profile file."), true);
                        return;
                    }
                    Note("Profile imported. Found " + r["favoritesMatched"] + " of " + r["totalCandidates"] + " favorites.", false);
                    LoadSettings();
                    Refresh("/status");
                });
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            Ink.UseRealPixels();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args.Length == 2 && args[0] == "--test-data" ? args[1] : null));
        }
    }
}
