// Better Wallpaper file handling: safe saving, folder scanning and identical copies.
// Never changes or deletes an image file.
// Target: .NET Framework 4.x (C# 5.0)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BetterWallpaper
{
    public enum LoadResult { Ok, Missing, FromBackup, Damaged }

    public static class SafeFile
    {
        // Replaces the file in one step. The version before it is kept as .bak.
        public static void Save(string path, string text)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                Retry(delegate
                {
                    if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
                    else File.Move(tmp, path);
                });
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        // The parser must throw or return null when the text is not usable.
        public static T Load<T>(string path, Func<string, T> parse, out LoadResult result) where T : class
        {
            string backup = path + ".bak";
            bool hadMain = File.Exists(path);
            if (hadMain)
            {
                T value = TryParse(path, parse);
                if (value != null) { result = LoadResult.Ok; return value; }
                try { File.Move(path, path + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")); } catch { }
            }
            if (File.Exists(backup))
            {
                T value = TryParse(backup, parse);
                if (value != null)
                {
                    try { File.Copy(backup, path, true); } catch { }
                    result = LoadResult.FromBackup;
                    return value;
                }
                hadMain = true;
            }
            result = hadMain ? LoadResult.Damaged : LoadResult.Missing;
            return null;
        }

        private static T TryParse<T>(string path, Func<string, T> parse) where T : class
        {
            try
            {
                string text = null;
                Retry(delegate { text = File.ReadAllText(path, Encoding.UTF8); });
                return parse(text);
            }
            catch { return null; }
        }

        // Another program can hold the file for a moment, such as a virus scanner.
        // Waits up to a second, so a busy file is not mistaken for a damaged one.
        private static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (IOException) { if (i >= 25) throw; }
                catch (UnauthorizedAccessException) { if (i >= 25) throw; }
                Thread.Sleep(40);
            }
        }
    }

    public class ScanRoot
    {
        public string Path;
        public bool Recursive;
    }

    public class ScanResult
    {
        public List<string> Files = new List<string>();
        public List<string> Unavailable = new List<string>();
        public List<string> Problems = new List<string>();

        // Folders the user switched off, and folders whose subfolders are switched off.
        public List<string> SwitchedOff = new List<string>();
        public List<string> SubfoldersOff = new List<string>();

        // Images here cannot be shown right now, but their progress is kept.
        public bool IsUnavailable(string path)
        {
            return Unavailable.Any(delegate(string dir) { return Inside(path, dir); }) || IsSwitchedOff(path);
        }

        public bool IsSwitchedOff(string path)
        {
            return SwitchedOff.Any(delegate(string dir) { return Inside(path, dir); })
                || SubfoldersOff.Any(delegate(string dir) { return Inside(path, dir) && path.IndexOf('\\', dir.TrimEnd('\\').Length + 1) >= 0; });
        }

        private static bool Inside(string path, string dir)
        {
            return path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static class LibraryScanner
    {
        private const int MaxDepth = 32; // stops at folder links that loop back
        private static readonly HashSet<string> Extensions =
            new HashSet<string>(new[] { ".jpg", ".jpeg", ".png", ".bmp" }, StringComparer.OrdinalIgnoreCase);

        public static ScanResult Scan(IEnumerable<ScanRoot> roots)
        {
            var result = new ScanResult();
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                string path = (root.Path ?? "").Trim();
                if (path.Length == 0) continue;
                if (path.Length > 3) path = path.TrimEnd('\\', '/');
                if (!Directory.Exists(path))
                {
                    result.Unavailable.Add(path);
                    result.Problems.Add("Folder not available: " + path);
                    continue;
                }
                ScanFolder(path, root.Recursive, 0, found, result);
            }
            result.Files = found.OrderBy(delegate(string p) { return p; }, StringComparer.OrdinalIgnoreCase).ToList();
            return result;
        }

        private static void ScanFolder(string dir, bool recursive, int depth, HashSet<string> found, ScanResult result)
        {
            string[] files, subs;
            try
            {
                files = Directory.GetFiles(dir);
                subs = recursive && depth < MaxDepth ? Directory.GetDirectories(dir) : new string[0];
            }
            catch (Exception)
            {
                result.Unavailable.Add(dir);
                result.Problems.Add("Folder could not be read: " + dir);
                return;
            }
            foreach (string f in files)
            {
                int dot = f.LastIndexOf('.');
                if (dot >= 0 && Extensions.Contains(f.Substring(dot))) found.Add(f);
            }
            foreach (string sub in subs) ScanFolder(sub, true, depth + 1, found, result);
        }
    }

    public class HashEntry
    {
        public string path { get; set; }
        public long size { get; set; }
        public long ticks { get; set; }
        public string hash { get; set; }
    }

    // Treats files with exactly the same contents as one image.
    public class DuplicateIndex
    {
        private readonly Dictionary<string, string> _imageOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _members = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _imageOfMissing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public List<HashEntry> Entries = new List<HashEntry>();
        public List<string> Images = new List<string>();

        public void Build(List<string> files)
        {
            var known = new Dictionary<string, HashEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Entries) if (e != null && e.path != null && e.hash != null) known[e.path] = e;

            var info = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
            var sizes = new Dictionary<long, int>();
            foreach (string f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    int n;
                    sizes[fi.Length] = (sizes.TryGetValue(fi.Length, out n) ? n : 0) + 1;
                    info[f] = fi;
                }
                catch { }
            }

            var entries = new List<HashEntry>();
            var firstWithHash = new Dictionary<string, string>();
            _imageOf.Clear(); _members.Clear(); _imageOfMissing.Clear();
            Images = new List<string>();
            foreach (string f in files)
            {
                string hash = null;
                FileInfo fi;
                if (info.TryGetValue(f, out fi))
                {
                    HashEntry e;
                    if (known.TryGetValue(f, out e) && e.size == fi.Length && e.ticks == fi.LastWriteTimeUtc.Ticks) hash = e.hash;
                    else if (sizes[fi.Length] > 1) hash = HashOf(f);
                    if (hash != null) entries.Add(new HashEntry { path = f, size = fi.Length, ticks = fi.LastWriteTimeUtc.Ticks, hash = hash });
                }
                string image;
                if (hash == null || !firstWithHash.TryGetValue(hash, out image))
                {
                    image = f;
                    Images.Add(f);
                    _members[f] = new List<string>();
                    if (hash != null) firstWithHash[hash] = f;
                }
                _imageOf[f] = image;
                _members[image].Add(f);
            }

            // Remember copies that are gone, so their progress moves to the one that is left.
            foreach (var e in known.Values)
            {
                string image;
                if (_imageOf.ContainsKey(e.path) || !firstWithHash.TryGetValue(e.hash, out image)) continue;
                _imageOfMissing[e.path] = image;
                entries.Add(e);
            }
            Entries = entries;
        }

        public string Resolve(string path)
        {
            string image;
            if (path == null) return null;
            if (_imageOf.TryGetValue(path, out image)) return image;
            return _imageOfMissing.TryGetValue(path, out image) ? image : null;
        }

        public List<string> Members(string image)
        {
            List<string> m;
            return image != null && _members.TryGetValue(image, out m) ? m : new List<string>();
        }

        private static string HashOf(string path)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return Convert.ToBase64String(sha.ComputeHash(fs));
            }
            catch { return null; }
        }
    }
}
