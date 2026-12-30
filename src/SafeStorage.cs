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

        private readonly Dictionary<string, long> _sizeOf = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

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
            _imageOf.Clear(); _members.Clear(); _sizeOf.Clear(); _imageOfMissing.Clear();
            Images = new List<string>();
            foreach (string f in files)
            {
                string hash = null;
                FileInfo fi;
                if (info.TryGetValue(f, out fi))
                {
                    _sizeOf[f] = fi.Length;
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

        public bool HasFile(string path)
        {
            return _imageOf.ContainsKey(path);
        }

        // The image with exactly these contents, or null.
        public string FindContent(long size, string hash)
        {
            if (hash == null) return null;
            string file = _sizeOf.Where(delegate(KeyValuePair<string, long> kv) { return kv.Value == size; })
                .Select(delegate(KeyValuePair<string, long> kv) { return kv.Key; })
                .FirstOrDefault(delegate(string f)
                {
                    var known = Entries.FirstOrDefault(delegate(HashEntry e) { return string.Equals(e.path, f, StringComparison.OrdinalIgnoreCase); });
                    return (known != null ? known.hash : HashOf(f)) == hash;
                });
            return Resolve(file);
        }

        public static string HashOf(string path)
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

    // A favorite. Before its image has been found, path is only a file name.
    public class FavoriteFile
    {
        public string path { get; set; }
        public long size { get; set; }
        public long ticks { get; set; }
        public string hash { get; set; }
    }

    // Remembers favorites by their contents, so they survive renaming and moving, and another
    // image with the same file name does not become a favorite.
    public class FavoriteStore
    {
        private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
        private readonly Dictionary<string, string> _moved = new Dictionary<string, string>(Cmp);

        public List<FavoriteFile> Files = new List<FavoriteFile>();
        // The favorites that can be shown right now.
        public HashSet<string> Images = new HashSet<string>(Cmp);

        public static List<FavoriteFile> FromNames(IEnumerable<string> names)
        {
            return names.Where(delegate(string n) { return !string.IsNullOrEmpty(n); })
                .Select(delegate(string n) { return new FavoriteFile { path = NameOf(n) }; }).ToList();
        }

        public static string NameOf(string path)
        {
            return path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }

        // Finds every favorite in the library again. True means there is something new to save.
        public bool Update(DuplicateIndex index)
        {
            bool changed = false;
            var kept = new List<FavoriteFile>();
            Images = new HashSet<string>(Cmp);
            _moved.Clear();
            foreach (var f in Files)
            {
                if (f == null || string.IsNullOrEmpty(f.path)) { changed = true; continue; }
                if (IsName(f))
                {
                    var found = index.Images.Where(delegate(string image) { return HasName(index, image, f.path); }).ToList();
                    if (found.Count == 0) { kept.Add(f); continue; }
                    changed = true;
                    foreach (string image in found) if (Images.Add(image)) kept.Add(Hashed(image));
                    continue;
                }

                var now = Find(f, index);
                if (now != f) changed = true;
                string shown = index.Resolve(now.path);
                if (shown == null || Images.Add(shown)) kept.Add(now);
                else changed = true;
            }
            Files = kept;
            return changed;
        }

        // Where a file that was renamed or moved is now, or null. Only for bringing saved progress
        // up to date after Update, because another image may use the old name from then on.
        public string MovedTo(string path)
        {
            string image;
            return path != null && _moved.TryGetValue(path, out image) ? image : null;
        }

        public void ForgetMoves()
        {
            _moved.Clear();
        }

        public void Add(string image)
        {
            if (Images.Add(image)) Files.Add(Hashed(image));
        }

        public void Remove(string image, DuplicateIndex index)
        {
            Images.Remove(image);
            Files.RemoveAll(delegate(FavoriteFile f)
            {
                return IsName(f) ? HasName(index, image, f.path) : Cmp.Equals(index.Resolve(f.path), image);
            });
        }

        // Replaces the favorites with the ones from a profile. An exact file is used when it is
        // here, then the same contents, then the same file name. Returns how many were not found.
        public int Import(IEnumerable<FavoriteFile> wanted, DuplicateIndex index, Func<string, bool> isUnavailable)
        {
            var all = wanted.Where(delegate(FavoriteFile f) { return f != null && !string.IsNullOrEmpty(f.path); }).ToList();
            var covered = new HashSet<string>(all.Where(delegate(FavoriteFile f) { return !IsName(f); })
                .Select(delegate(FavoriteFile f) { return NameOf(f.path); }), Cmp);
            Files = all.Where(delegate(FavoriteFile f) { return !IsName(f) || !covered.Contains(f.path); }).ToList();
            Update(index);
            Files = Files.Select(delegate(FavoriteFile f)
            {
                return IsName(f) || index.Resolve(f.path) != null || isUnavailable(f.path) ? f : new FavoriteFile { path = NameOf(f.path) };
            }).ToList();
            Update(index);
            return Files.RemoveAll(IsName) + Files.Count - Images.Count;
        }

        private FavoriteFile Find(FavoriteFile f, DuplicateIndex index)
        {
            string image;
            if (index.HasFile(f.path))
            {
                var now = Describe(f.path);
                if (f.hash != null && now.size == f.size && now.ticks == f.ticks) return f;
                now.hash = DuplicateIndex.HashOf(f.path);
                if (now.hash == null) return f;
                // Another image may have taken its name. If not, the favorite itself was edited.
                image = now.hash == f.hash ? null : index.FindContent(f.size, f.hash);
                if (image == null) return now;
                _moved[f.path] = image;
                return Hashed(image);
            }
            image = index.Resolve(f.path) ?? index.FindContent(f.size, f.hash);
            if (image == null) return f;
            _moved[f.path] = image;
            return Hashed(image);
        }

        private static bool IsName(FavoriteFile f)
        {
            return NameOf(f.path) == f.path;
        }

        private static bool HasName(DuplicateIndex index, string image, string name)
        {
            return index.Members(image).Any(delegate(string m) { return Cmp.Equals(NameOf(m), name); });
        }

        private static FavoriteFile Describe(string path)
        {
            var f = new FavoriteFile { path = path };
            try
            {
                var fi = new FileInfo(path);
                f.size = fi.Length;
                f.ticks = fi.LastWriteTimeUtc.Ticks;
            }
            catch { }
            return f;
        }

        private static FavoriteFile Hashed(string path)
        {
            var f = Describe(path);
            f.hash = DuplicateIndex.HashOf(path);
            return f;
        }
    }
}
