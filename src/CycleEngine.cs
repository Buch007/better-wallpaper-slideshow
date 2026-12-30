// Better Wallpaper queue and timing rules.
// No Windows, disk or clock access here, so every rule can be tested directly.
// Target: .NET Framework 4.x (C# 5.0)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterWallpaper
{
    public class PersistedCycleState
    {
        public int schemaVersion { get; set; }
        public int cycleNumber { get; set; }
        public string currentWallpaperPath { get; set; }
        public List<string> queue { get; set; }
        public List<string> shownPaths { get; set; }
        public List<string> history { get; set; }
        public int remainingSeconds { get; set; }
        public bool isPaused { get; set; }
        public string lastUpdatedUtc { get; set; }

        // Chosen by the user to play before the queue.
        public List<string> pinned { get; set; }
        // Not shown yet, and in a folder that is unavailable right now.
        public List<string> aside { get; set; }
        // Missed a whole cycle because their folder was unavailable.
        public List<string> carried { get; set; }
        // Would not open this cycle.
        public List<string> failed { get; set; }
        // The latest images shown, used to keep them out of the start of the next cycle.
        public List<string> recent { get; set; }
        public Dictionary<string, int> turnsShown { get; set; }
        // Boost and favorites the queue was last spaced for.
        public string spacingKey { get; set; }

        public Dictionary<string, int> usageSeconds { get; set; }
        public string usageStartDate { get; set; }
        public string targetStartUtc { get; set; }
        public int intervalInUse { get; set; }

        public PersistedCycleState()
        {
            cycleNumber = 1;
            remainingSeconds = 30;
            FillMissing();
        }

        // Older or hand-edited files can leave any of these empty.
        public void FillMissing()
        {
            if (queue == null) queue = new List<string>();
            if (shownPaths == null) shownPaths = new List<string>();
            if (history == null) history = new List<string>();
            if (pinned == null) pinned = new List<string>();
            if (aside == null) aside = new List<string>();
            if (carried == null) carried = new List<string>();
            if (failed == null) failed = new List<string>();
            if (recent == null) recent = new List<string>();
            if (turnsShown == null) turnsShown = new Dictionary<string, int>();
            if (usageSeconds == null) usageSeconds = new Dictionary<string, int>();
        }
    }

    public class LibraryView
    {
        // One path per different image that can be shown right now.
        public List<string> Images = new List<string>();
        // Any known path to its entry in Images, or null when there is none.
        public Func<string, string> Resolve = delegate { return null; };
        // True when the path is in a folder that cannot be read right now.
        public Func<string, bool> IsUnavailable = delegate { return false; };
    }

    public enum OpenResult { Ok, Bad, Missing }

    public class CycleEngine
    {
        private const int MaxHistory = 100;
        // Change this when the order rules change, so saved queues are mixed again once.
        private const string OrderRules = "rounds";
        private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
        private readonly PersistedCycleState _s;
        private readonly Random _rng;

        public LibraryView Library = new LibraryView();
        public Func<string, bool> IsFavorite = delegate { return false; };
        public int Boost = 1;
        public bool AvoidRepeats = true;

        public CycleEngine(PersistedCycleState state, Random rng)
        {
            _s = state;
            _rng = rng;
        }

        public int TurnsLeft { get { return _s.pinned.Count + _s.queue.Count; } }

        public int TotalCount
        {
            get
            {
                var failed = new HashSet<string>(_s.failed, Cmp);
                return Library.Images.Count(delegate(string p) { return !failed.Contains(p); });
            }
        }

        public int ShownCount
        {
            get
            {
                var shown = new HashSet<string>(_s.shownPaths, Cmp);
                return Library.Images.Count(delegate(string p) { return shown.Contains(p); });
            }
        }

        // Brings saved progress in line with the library, favorites and boost.
        public void Reconcile()
        {
            // Turns already used, moved to the path that now stands for each image.
            var used = new Dictionary<string, int>(Cmp);
            foreach (var kv in _s.turnsShown)
            {
                string p = Library.Resolve(kv.Key) ?? (Library.IsUnavailable(kv.Key) ? kv.Key : null);
                if (p == null) continue;
                int n;
                used[p] = used.TryGetValue(p, out n) ? Math.Max(n, kv.Value) : kv.Value;
            }
            _s.turnsShown = used;

            if (!string.IsNullOrEmpty(_s.currentWallpaperPath))
                _s.currentWallpaperPath = Keep(_s.currentWallpaperPath);
            if (!string.IsNullOrEmpty(_s.currentWallpaperPath) && !_s.shownPaths.Contains(_s.currentWallpaperPath, Cmp))
                _s.shownPaths.Add(_s.currentWallpaperPath);

            _s.shownPaths = KeepAll(_s.shownPaths);
            _s.failed = KeepAll(_s.failed);
            _s.carried = KeepAll(_s.carried);
            var shown = new HashSet<string>(_s.shownPaths, Cmp);
            var failed = new HashSet<string>(_s.failed, Cmp);

            // Progress saved by older versions has no turn counts, so work them out.
            var queued = CountBy(_s.queue.Select(Library.Resolve));
            foreach (string p in _s.shownPaths)
                if (!used.ContainsKey(p)) used[p] = Math.Max(1, Wanted(p) - Get(queued, p));

            JoinCurrentRound(queued, failed);

            // Set aside what is in an unavailable folder and still unseen.
            var waiting = new List<string>();
            foreach (string p in _s.aside.Concat(_s.pinned).Concat(_s.queue))
                if (Library.Resolve(p) == null && Library.IsUnavailable(p) && !shown.Contains(p)) waiting.Add(p);
            _s.aside = waiting.Distinct(Cmp).ToList();

            _s.pinned = _s.pinned.Select(Library.Resolve)
                .Where(delegate(string p) { return p != null && !failed.Contains(p); }).Distinct(Cmp).ToList();
            var pinned = CountBy(_s.pinned);

            var kept = new Dictionary<string, int>(Cmp);
            var queue = new List<string>();
            foreach (string raw in _s.queue)
            {
                string p = Library.Resolve(raw);
                if (p == null || failed.Contains(p)) continue;
                int have = Get(kept, p);
                if (have >= Allowed(p, shown, pinned)) continue;
                kept[p] = have + 1;
                queue.Add(p);
            }
            _s.queue = queue;

            // Add new images, returning images and any missing favorite turns.
            var carried = new HashSet<string>(_s.carried, Cmp);
            var fresh = new List<string>();
            bool respace = false;
            foreach (string p in Library.Images)
            {
                if (failed.Contains(p)) continue;
                int missing = Allowed(p, shown, pinned) - Get(kept, p);
                if (missing <= 0) continue;
                if (IsFavorite(p)) respace = true;
                if (carried.Contains(p))
                {
                    _s.queue.Insert(_rng.Next(0, _s.queue.Count / 10 + 1), p);
                    missing--;
                }
                for (int i = 0; i < missing; i++) fresh.Add(p);
            }
            if (fresh.Count > 0)
            {
                Shuffle(fresh);
                _s.queue = InOrder(Evenly(_s.queue).Concat(MixFolders(fresh)));
            }
            _s.carried = _s.carried.Where(delegate(string p) { return Library.Resolve(p) == null; }).ToList();

            string key = SpacingKey();
            bool oldRules = _s.spacingKey == null || !_s.spacingKey.StartsWith(OrderRules + "|", StringComparison.Ordinal);
            if (_s.spacingKey != key || respace)
            {
                Respace(oldRules);
                _s.spacingKey = key;
            }
            else if (fresh.Count > 0)
            {
                SeparateRepeats(null);
            }
        }

        // A new or returning favorite starts in the round the others are in. Without this it
        // would have turns left over and come up again and again with no other favorite between.
        private void JoinCurrentRound(Dictionary<string, int> queued, HashSet<string> failed)
        {
            if (_s.spacingKey == null) return;
            var before = new HashSet<string>(_s.spacingKey.Split('|')
                .Select(delegate(string p) { return Library.Resolve(p) ?? p; }), Cmp);
            var pinned = CountBy(_s.pinned.Select(Library.Resolve));
            var joining = new List<string>();
            int round = int.MaxValue;
            foreach (string p in Library.Images)
            {
                if (!IsFavorite(p) || failed.Contains(p)) continue;
                int used = Get(_s.turnsShown, p);
                bool lostTurns = used < Wanted(p) && Get(queued, p) + Get(pinned, p) == 0;
                if (!before.Contains(p) || lostTurns) joining.Add(p);
                else round = Math.Min(round, used);
            }
            if (round == int.MaxValue) return;
            foreach (string p in joining)
                if (Get(_s.turnsShown, p) < round) _s.turnsShown[p] = round;
        }

        // Places the remaining favorite turns again. Other images keep their order unless mix is set.
        private void Respace(bool mix)
        {
            var others = _s.queue.Where(delegate(string p) { return !IsFavorite(p); }).ToList();
            if (mix) others = InOrder(MixFolders(others));
            var turns = CountBy(_s.queue.Where(delegate(string p) { return IsFavorite(p); }));
            _s.queue = Merge(others, turns);
            SeparateRepeats(null);
        }

        // Moves to the next image. False means nothing could be shown and the current image stays.
        // After OpenResult.Missing the caller should rescan and try again.
        public bool Next(Func<string, OpenResult> open, DateTime nowUtc)
        {
            if (Library.Images.Count == 0) return false;
            bool started = false;
            while (true)
            {
                string pick;
                if (_s.pinned.Count > 0)
                {
                    pick = _s.pinned[0];
                    _s.pinned.RemoveAt(0);
                }
                else
                {
                    if (_s.queue.Count == 0)
                    {
                        if (started) return false;
                        StartCycle(nowUtc);
                        started = true;
                    }
                    int index = 0;
                    if (AvoidRepeats && Cmp.Equals(_s.queue[0], _s.currentWallpaperPath))
                    {
                        index = _s.queue.FindIndex(delegate(string p) { return !Cmp.Equals(p, _s.currentWallpaperPath); });
                        if (index < 0)
                        {
                            // Only extra turns of the image on screen are left, so this cycle is done.
                            if (!started && Library.Images.Count > 1) { _s.queue.Clear(); continue; }
                            index = 0;
                        }
                    }
                    pick = _s.queue[index];
                    _s.queue.RemoveAt(index);
                }

                OpenResult result = open(pick);
                if (result == OpenResult.Missing)
                {
                    _s.queue.Insert(0, pick);
                    return false;
                }
                if (result == OpenResult.Bad)
                {
                    if (!_s.failed.Contains(pick, Cmp)) _s.failed.Add(pick);
                    _s.queue.RemoveAll(delegate(string p) { return Cmp.Equals(p, pick); });
                    continue;
                }
                Show(pick);
                return true;
            }
        }

        public bool Previous()
        {
            while (_s.history.Count > 0)
            {
                string prev = Library.Resolve(_s.history[_s.history.Count - 1]);
                _s.history.RemoveAt(_s.history.Count - 1);
                if (prev == null || Cmp.Equals(prev, _s.currentWallpaperPath)) continue;

                string current = Library.Resolve(_s.currentWallpaperPath ?? "");
                if (current != null)
                {
                    // It gets its turn back and plays next.
                    _s.pinned.RemoveAll(delegate(string p) { return Cmp.Equals(p, current); });
                    _s.pinned.Insert(0, current);
                    _s.turnsShown[current] = Math.Max(0, Get(_s.turnsShown, current) - 1);
                }
                _s.currentWallpaperPath = prev;
                return true;
            }
            return false;
        }

        public bool SetActive(string path)
        {
            string p = Library.Resolve(path ?? "");
            if (p == null) return false;
            if (Cmp.Equals(p, _s.currentWallpaperPath)) return true;
            TakeTurn(p);
            Show(p);
            return true;
        }

        public bool Pin(string path)
        {
            string p = Library.Resolve(path ?? "");
            if (p == null || Cmp.Equals(p, _s.currentWallpaperPath)) return false;
            TakeTurn(p);
            _s.pinned.Insert(0, p);
            return true;
        }

        public void Reset(DateTime nowUtc)
        {
            _s.pinned.Clear();
            StartCycle(nowUtc);
        }

        private void StartCycle(DateTime nowUtc)
        {
            _s.cycleNumber++;
            _s.targetStartUtc = nowUtc.ToString("o", CultureInfo.InvariantCulture);
            _s.carried = _s.carried.Concat(_s.aside).Distinct(Cmp).ToList();
            _s.aside = new List<string>(_s.carried);
            _s.shownPaths.Clear();
            _s.turnsShown.Clear();
            _s.failed.Clear();

            var others = Library.Images.Where(delegate(string p) { return !IsFavorite(p); }).ToList();
            Shuffle(others);
            var turns = new Dictionary<string, int>(Cmp);
            foreach (string p in Library.Images) if (IsFavorite(p)) turns[p] = Wanted(p);
            _s.queue = Merge(InOrder(MixFolders(others)), turns);

            var recent = new HashSet<string>(_s.recent, Cmp);
            KeepRecentOutOfStart(recent);
            SeparateRepeats(recent);
            _s.spacingKey = SpacingKey();
        }

        // Favorites are left alone here. Their rounds already keep recent ones back.
        private void KeepRecentOutOfStart(HashSet<string> recent)
        {
            var q = _s.queue;
            int head = q.Count / 10;
            for (int i = 0; i < head; i++)
            {
                if (!recent.Contains(q[i]) || IsFavorite(q[i])) continue;
                int start = _rng.Next(q.Count - head);
                string folder = FolderOf(q[i]);
                // Trading places within a folder keeps the folders mixed.
                int j = FindSwap(start, head, delegate(string p) { return !recent.Contains(p) && !IsFavorite(p) && Cmp.Equals(FolderOf(p), folder); });
                if (j < 0) j = FindSwap(start, head, delegate(string p) { return !recent.Contains(p) && !IsFavorite(p); });
                if (j < 0) continue;
                string t = q[i]; q[i] = q[j]; q[j] = t;
            }
        }

        private int FindSwap(int start, int head, Predicate<string> fits)
        {
            int count = _s.queue.Count - head;
            for (int step = 0; step < count; step++)
            {
                int j = head + (start + step) % count;
                if (fits(_s.queue[j])) return j;
            }
            return -1;
        }

        private void SeparateRepeats(HashSet<string> recent)
        {
            if (!AvoidRepeats) return;
            var q = _s.queue;
            int head = q.Count / 10;
            for (int i = 0; i < q.Count; i++)
            {
                string before = i > 0 ? q[i - 1] : _s.pinned.Count > 0 ? _s.pinned[_s.pinned.Count - 1] : _s.currentWallpaperPath;
                if (!Cmp.Equals(q[i], before)) continue;

                int from = -1;
                if (recent != null && i < head)
                    from = q.FindIndex(i, delegate(string p) { return !Cmp.Equals(p, before) && !recent.Contains(p); });
                if (from < 0)
                    from = q.FindIndex(i, delegate(string p) { return !Cmp.Equals(p, before); });
                if (from >= 0)
                {
                    string other = q[from];
                    q.RemoveAt(from);
                    q.Insert(i, other);
                    continue;
                }
                // Nothing different after this point, so look for a gap earlier on.
                string repeat = q[i];
                for (int k = i - 1; k > 0; k--)
                {
                    if (Cmp.Equals(q[k], repeat) || Cmp.Equals(q[k - 1], repeat)) continue;
                    q.RemoveAt(i);
                    q.Insert(k, repeat);
                    break;
                }
            }
        }

        // Favorite turns are spread evenly through the other images.
        private List<string> Merge(List<string> others, Dictionary<string, int> favoriteTurns)
        {
            var turns = FavoriteRounds(favoriteTurns);
            var placed = Evenly(others).ToList();
            // Staying off the edges of each part keeps neighbors from bunching up.
            for (int i = 0; i < turns.Count; i++)
                placed.Add(new KeyValuePair<double, string>((i + 0.2 + 0.6 * _rng.NextDouble()) / turns.Count, turns[i]));
            return InOrder(placed);
        }

        // Every favorite has a turn before any has another. Each round is shuffled again, and
        // the favorites seen last wait for the second half of the next round.
        private List<string> FavoriteRounds(Dictionary<string, int> turns)
        {
            var result = new List<string>();
            if (turns.Count == 0) return result;
            int half = Library.Images.Count(delegate(string p) { return IsFavorite(p); }) / 2;
            var seen = _s.history.Concat(new[] { _s.currentWallpaperPath }).Concat(_s.pinned)
                .Where(delegate(string p) { return p != null && IsFavorite(p); }).ToList();
            for (int left = turns.Values.Max(); left > 0; left--)
            {
                var round = turns.Where(delegate(KeyValuePair<string, int> kv) { return kv.Value >= left; })
                    .Select(delegate(KeyValuePair<string, int> kv) { return kv.Key; }).ToList();
                Shuffle(round);
                var late = new HashSet<string>(seen.AsEnumerable().Reverse().Distinct(Cmp).Take(half), Cmp);
                var order = round.Where(delegate(string p) { return !late.Contains(p); }).Take(half).ToList();
                var rest = round.Except(order, Cmp).ToList();
                Shuffle(rest);
                order.AddRange(rest);
                result.AddRange(order);
                seen.AddRange(order);
            }
            return result;
        }

        // Gives each folder's images evenly spaced places, with some chance in each. Folders then
        // take turns in proportion to their size. The order within a folder is kept.
        private List<KeyValuePair<double, string>> MixFolders(List<string> images)
        {
            var placed = new List<KeyValuePair<double, string>>();
            foreach (var folder in images.GroupBy(FolderOf, Cmp))
            {
                int i = 0, count = folder.Count();
                foreach (string p in folder)
                    placed.Add(new KeyValuePair<double, string>((i++ + _rng.NextDouble()) / count, p));
            }
            return placed;
        }

        private static IEnumerable<KeyValuePair<double, string>> Evenly(List<string> images)
        {
            return images.Select(delegate(string p, int i) { return new KeyValuePair<double, string>((i + 0.5) / images.Count, p); });
        }

        private static List<string> InOrder(IEnumerable<KeyValuePair<double, string>> placed)
        {
            return placed.OrderBy(delegate(KeyValuePair<double, string> x) { return x.Key; })
                .Select(delegate(KeyValuePair<double, string> x) { return x.Value; }).ToList();
        }

        private static string FolderOf(string path)
        {
            return path.Substring(0, path.LastIndexOf('\\') + 1);
        }

        private void Show(string path)
        {
            if (!string.IsNullOrEmpty(_s.currentWallpaperPath))
            {
                _s.history.Add(_s.currentWallpaperPath);
                if (_s.history.Count > MaxHistory) _s.history.RemoveAt(0);
            }
            _s.currentWallpaperPath = path;
            _s.turnsShown[path] = Get(_s.turnsShown, path) + 1;
            if (!_s.shownPaths.Contains(path, Cmp)) _s.shownPaths.Add(path);

            _s.recent.Add(path);
            int turns = Library.Images.Sum(delegate(string p) { return Wanted(p); });
            while (_s.recent.Count > Math.Max(1, (turns + 9) / 10)) _s.recent.RemoveAt(0);
        }

        // Playing an image by hand uses the turn it already has in line.
        private void TakeTurn(string path)
        {
            if (_s.pinned.RemoveAll(delegate(string p) { return Cmp.Equals(p, path); }) > 0) return;
            int i = _s.queue.FindIndex(delegate(string p) { return Cmp.Equals(p, path); });
            if (i >= 0) _s.queue.RemoveAt(i);
        }

        private int Wanted(string path)
        {
            return IsFavorite(path) ? Math.Max(1, Boost) : 1;
        }

        private int Allowed(string path, HashSet<string> shown, Dictionary<string, int> pinned)
        {
            int left = Math.Max(Wanted(path) - Get(_s.turnsShown, path), shown.Contains(path) ? 0 : 1);
            return Math.Max(0, left - Get(pinned, path));
        }

        private string SpacingKey()
        {
            return OrderRules + "|" + Boost + "|" + string.Join("|", Library.Images.Where(delegate(string p) { return IsFavorite(p); }).ToArray());
        }

        private string Keep(string path)
        {
            return Library.Resolve(path) ?? (Library.IsUnavailable(path) ? path : null);
        }

        private List<string> KeepAll(List<string> paths)
        {
            return paths.Select(Keep).Where(delegate(string p) { return p != null; }).Distinct(Cmp).ToList();
        }

        private static Dictionary<string, int> CountBy(IEnumerable<string> paths)
        {
            var counts = new Dictionary<string, int>(Cmp);
            foreach (string p in paths) if (p != null) counts[p] = Get(counts, p) + 1;
            return counts;
        }

        private static int Get(Dictionary<string, int> counts, string key)
        {
            int n;
            return counts.TryGetValue(key, out n) ? n : 0;
        }

        private void Shuffle(List<string> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                string t = list[i]; list[i] = list[j]; list[j] = t;
            }
        }
    }

    // Works out how long each image stays so the cycle ends on time.
    public static class CycleTiming
    {
        public const int MinInterval = 600;
        public const int MaxInterval = 7200;
        // Used until 3 full days have been measured. Gives about 25 minutes for 740 images in 30 days.
        public const double DefaultDailySeconds = 10.2 * 3600;
        private const string DateFormat = "yyyy-MM-dd";

        public static int IntervalSeconds(PersistedCycleState s, int turnsLeft, int targetDays, DateTime nowUtc, DateTime today)
        {
            DateTime start;
            if (!DateTime.TryParse(s.targetStartUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out start)) start = nowUtc;
            double daysLeft = Math.Min(targetDays, (start.AddDays(targetDays) - nowUtc).TotalDays);
            // The image going up now needs its time too.
            double seconds = AverageDailySeconds(s, today) * daysLeft / (turnsLeft + 1);
            return (int)Math.Max(MinInterval, Math.Min(MaxInterval, seconds));
        }

        public static double AverageDailySeconds(PersistedCycleState s, DateTime today)
        {
            DateTime start;
            if (!TryDate(s.usageStartDate, out start)) return DefaultDailySeconds;
            // The first day is partial, so it is left out.
            int fullDays = Math.Min(14, (today.Date - start).Days - 1);
            if (fullDays < 3) return DefaultDailySeconds;
            double total = 0;
            for (int i = 1; i <= fullDays; i++)
            {
                int n;
                if (s.usageSeconds.TryGetValue(Key(today.AddDays(-i)), out n)) total += n;
            }
            return Math.Max(1800, total / fullDays);
        }

        public static void AddUsage(PersistedCycleState s, int seconds, DateTime today)
        {
            DateTime start;
            if (!TryDate(s.usageStartDate, out start) || start > today.Date) s.usageStartDate = Key(today);
            string key = Key(today);
            int n;
            s.usageSeconds[key] = (s.usageSeconds.TryGetValue(key, out n) ? n : 0) + seconds;
            if (s.usageSeconds.Count > 20)
            {
                foreach (string old in s.usageSeconds.Keys.OrderBy(delegate(string k) { return k; }, StringComparer.Ordinal).Take(s.usageSeconds.Count - 20).ToList())
                    s.usageSeconds.Remove(old);
            }
        }

        public static int DaysLeft(PersistedCycleState s, int turnsLeft, int intervalSeconds, DateTime today)
        {
            return (int)Math.Ceiling(turnsLeft * (double)intervalSeconds / AverageDailySeconds(s, today));
        }

        private static string Key(DateTime d)
        {
            return d.ToString(DateFormat, CultureInfo.InvariantCulture);
        }

        private static bool TryDate(string s, out DateTime d)
        {
            return DateTime.TryParseExact(s, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }
    }
}
