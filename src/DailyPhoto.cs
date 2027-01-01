// The Bing photo of the day: reading Bing's list, downloading, and keeping copies.
// The background app decides when it is shown. Nothing here runs unless it is switched on.
// Target: .NET Framework 4.x (C# 5.0)

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BetterWallpaper
{
    // Saved as daily-photo.json. Without an id there is no photo yet.
    public class DailyPhoto
    {
        // Also the start of its address on Bing.
        public string id { get; set; }
        public string title { get; set; }
        public string place { get; set; }
        public string credit { get; set; }
        public string startUtc { get; set; }
        public string file { get; set; }
        // The copy the user kept, if any.
        public string savedAs { get; set; }
        // On the desktop now, in front of the slideshow.
        public bool showing { get; set; }
        // Since when the slideshow has been waiting for it in all-day mode.
        public string waitingSinceUtc { get; set; }
    }

    public static class DailyPhotos
    {
        public const string Bing = "https://www.bing.com";
        private const int MaxListBytes = 1 << 20, MaxPhotoBytes = 60 << 20;

        public static DailyPhoto Parse(string json)
        {
            var root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var first = (Dictionary<string, object>)((ArrayList)root["images"])[0];
            var p = new DailyPhoto { id = (string)first["urlbase"], title = Text(first, "title"), place = "", credit = "" };
            // Only a plain Bing image address is accepted.
            if (!Regex.IsMatch(p.id, @"^/th\?id=[A-Za-z0-9_\-]+(\.[A-Za-z0-9_\-]+)*$")) throw new FormatException("Bing sent an address that is not an image.");
            p.startUtc = DateTime.ParseExact((string)first["fullstartdate"], "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).ToString("o", CultureInfo.InvariantCulture);

            // For example: Lions resting in a tree, Tanzania (© Photographer/Agency)
            string words = Text(first, "copyright");
            int at = words.LastIndexOf("(\u00a9", StringComparison.Ordinal);
            p.place = (at < 0 ? words : words.Substring(0, at)).Trim();
            if (at >= 0) p.credit = words.Substring(at + 2).Trim().TrimEnd(')').Trim();
            if (p.title == "") p.title = p.place;
            return p;
        }

        private static string Text(Dictionary<string, object> from, string key)
        {
            object value;
            return from.TryGetValue(key, out value) ? Convert.ToString(value).Trim() : "";
        }

        public static DateTime Start(DailyPhoto p)
        {
            return DateTime.Parse(p.startUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        }

        // Just after the next photo is due. When that time has passed, every half hour.
        public static DateTime NextCheck(DailyPhoto p, DateTime nowUtc)
        {
            DateTime due = Start(p).AddHours(24).AddMinutes(2), soon = nowUtc.AddMinutes(30);
            return due > nowUtc && due < nowUtc.AddHours(48) ? due : soon;
        }

        // Quick at first, because the network is often not ready just after the PC starts.
        public static TimeSpan RetryDelay(int failures)
        {
            return TimeSpan.FromMinutes(Math.Min(15, Math.Pow(3, Math.Min(failures, 5) - 1)));
        }

        public static string NameFor(DailyPhoto p)
        {
            var banned = Path.GetInvalidFileNameChars();
            string title = new string(p.title.Where(delegate(char c) { return !banned.Contains(c); }).ToArray()).Trim(' ', '.');
            if (title.Length > 80) title = title.Substring(0, 80).Trim();
            return Start(p).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (title == "" ? " Bing" : " " + title) + ".jpg";
        }

        // Never replaces a different file that has the same name.
        public static string SaveCopy(string file, string folder, string name)
        {
            Directory.CreateDirectory(folder);
            for (int i = 1; ; i++)
            {
                string to = Path.Combine(folder, i == 1 ? name : Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
                if (File.Exists(to))
                {
                    if (new FileInfo(to).Length == new FileInfo(file).Length && DuplicateIndex.HashOf(to) == DuplicateIndex.HashOf(file)) return to;
                    continue;
                }
                File.Copy(file, to);
                return to;
            }
        }

        // ---- network ----

        public static DailyPhoto Latest(string server)
        {
            string market = CultureInfo.CurrentCulture.Name;
            using (var m = new MemoryStream())
            {
                Get(server + "/HPImageArchive.aspx?format=js&idx=0&n=1&mkt=" + (market == "" ? "en-US" : market), m, MaxListBytes);
                return Parse(Encoding.UTF8.GetString(m.ToArray()));
            }
        }

        // Bing's largest size, which is usually 4K, or full HD when that is missing.
        public static void Download(string server, DailyPhoto p, string path, Func<string, bool> opens)
        {
            string part = path + ".part";
            try
            {
                foreach (string size in new[] { "_UHD.jpg", "_1920x1080.jpg" })
                {
                    try
                    {
                        using (var f = new FileStream(part, FileMode.Create, FileAccess.Write)) Get(server + p.id + size, f, MaxPhotoBytes);
                        if (!opens(part)) throw new IOException("The photo did not arrive complete.");
                        File.Delete(path);
                        File.Move(part, path);
                        return;
                    }
                    catch { if (size != "_UHD.jpg") throw; }
                }
            }
            finally { try { File.Delete(part); } catch { } }
        }

        private static void Get(string url, Stream to, long most)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Timeout = request.ReadWriteTimeout = 30000;
            request.KeepAlive = false;
            using (var response = request.GetResponse())
            using (var from = response.GetResponseStream())
            {
                var buffer = new byte[32768];
                long total = 0;
                int n;
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > most) throw new IOException("Bing sent a file that is too large.");
                    to.Write(buffer, 0, n);
                }
                if (response.ContentLength >= 0 && total != response.ContentLength) throw new IOException("The download stopped early.");
            }
        }
    }
}
