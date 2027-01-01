// Console tests for CycleEngine.cs and SafeStorage.cs. Run with run-tests.ps1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterWallpaper;

internal static class Tests
{
    private static int _failed;
    private static int _passed;
    private static readonly DateTime Start = new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Func<string, OpenResult> AllOpen = delegate { return OpenResult.Ok; };

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    private static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception(what + ": expected " + expected + ", got " + actual);
    }

    private static void Run(string name, Action test)
    {
        try { test(); _passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL " + name + " - " + ex.Message); }
    }

    // ---- helpers ----
    private sealed class World
    {
        public List<string> Files = new List<string>();
        public HashSet<string> Favorites = new HashSet<string>();
        public string DownRoot;
        public PersistedCycleState State = new PersistedCycleState();
        public CycleEngine Engine;

        public World(int count, int favorites, int boost, int seed)
        {
            for (int i = 0; i < count; i++) Files.Add((i % 2 == 0 ? @"A:\" : @"B:\") + "img" + i.ToString("D4") + ".jpg");
            for (int i = 0; i < favorites; i++) Favorites.Add(Files[i * Math.Max(1, count / Math.Max(1, favorites))]);
            Engine = new CycleEngine(State, new Random(seed));
            Engine.IsFavorite = delegate(string p) { return Favorites.Contains(p); };
            Engine.Boost = boost;
            Engine.AvoidRepeats = true;
            Refresh();
        }

        public void Refresh()
        {
            var up = Files.Where(delegate(string f) { return DownRoot == null || !f.StartsWith(DownRoot); }).ToList();
            var set = new HashSet<string>(up);
            Engine.Library = new LibraryView
            {
                Images = up,
                Resolve = delegate(string p) { return set.Contains(p) ? p : null; },
                IsUnavailable = delegate(string p) { return DownRoot != null && p.StartsWith(DownRoot); }
            };
            Engine.Reconcile();
        }

        public string Step()
        {
            Check(Engine.Next(AllOpen, Start), "Next returned false");
            return State.currentWallpaperPath;
        }

        public List<string> PlayCycle()
        {
            var played = new List<string>();
            while (Engine.TurnsLeft > 0) played.Add(Step());
            return played;
        }
    }

    private static void NoRepeats(List<string> played, string what)
    {
        for (int i = 1; i < played.Count; i++) Check(played[i] != played[i - 1], what + ": repeat at " + i);
    }

    // ---- queue ----
    private static void FullCoverageAndTurns()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = new World(740, 9, 4, seed);
            for (int cycle = 1; cycle <= 3; cycle++)
            {
                if (cycle > 1) w.Engine.Reset(Start);
                Equal(767, w.Engine.TurnsLeft, "turns");
                var played = w.PlayCycle();
                Equal(740, played.Distinct().Count(), "images shown");
                Equal(740, w.Engine.ShownCount, "shown count");
                foreach (var g in played.GroupBy(delegate(string p) { return p; }))
                    Equal(w.Favorites.Contains(g.Key) ? 4 : 1, g.Count(), "turns of " + g.Key);
                NoRepeats(played, "seed " + seed);
                foreach (string f in w.Favorites)
                {
                    int last = -1000;
                    for (int i = 0; i < played.Count; i++)
                    {
                        if (played[i] != f) continue;
                        Check(i - last > 50, "favorite turns too close: " + (i - last));
                        last = i;
                    }
                }
            }
        }
    }

    private static void NaturalRollover()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = new World(200, 5, 4, seed);
            var first = w.PlayCycle();
            var tail = new HashSet<string>(first.Skip(first.Count - first.Count / 10));
            var second = new List<string>();
            second.Add(w.Step());
            Equal(2, w.State.cycleNumber, "cycle number");
            second.AddRange(w.PlayCycle());
            Check(second[0] != first[first.Count - 1], "repeat across cycles");
            foreach (string p in second.Take(second.Count / 10)) Check(!tail.Contains(p), "recent image at start: " + p);
            Equal(200, second.Distinct().Count(), "second cycle coverage");
        }
    }

    private static void BoostChangeRespaces()
    {
        var w = new World(300, 5, 2, 3);
        for (int i = 0; i < 40; i++) w.Step();
        var order = w.State.queue.Where(delegate(string p) { return !w.Favorites.Contains(p); }).ToList();
        w.Engine.Boost = 4;
        w.Engine.Reconcile();
        var after = w.State.queue.Where(delegate(string p) { return !w.Favorites.Contains(p); }).ToList();
        Check(order.SequenceEqual(after), "other images changed order");
        foreach (string f in w.Favorites)
            Equal(4, w.State.queue.Count(delegate(string p) { return p == f; }) + Used(w, f), "favorite turns");
    }

    private static int Used(World w, string p)
    {
        int n;
        return w.State.turnsShown.TryGetValue(p, out n) ? n : 0;
    }

    private static void FavoriteAndUnfavorite()
    {
        var w = new World(100, 0, 3, 5);
        string shown = w.Step();
        string unseen = w.State.queue[50];
        w.Favorites.Add(shown); w.Favorites.Add(unseen);
        w.Engine.Reconcile();
        Equal(2, w.State.queue.Count(delegate(string p) { return p == shown; }), "shown favorite");
        Equal(3, w.State.queue.Count(delegate(string p) { return p == unseen; }), "unseen favorite");
        w.Favorites.Clear();
        w.Engine.Reconcile();
        Equal(0, w.State.queue.Count(delegate(string p) { return p == shown; }), "shown, unfavorited");
        Equal(1, w.State.queue.Count(delegate(string p) { return p == unseen; }), "unseen, unfavorited");
    }

    private static void TinyLibraries()
    {
        for (int n = 0; n <= 4; n++)
            for (int fav = 0; fav <= n; fav++)
                for (int seed = 0; seed < 20; seed++)
                {
                    var w = new World(n, fav, 4, seed);
                    if (n == 0) { Check(!w.Engine.Next(AllOpen, Start), "empty library advanced"); continue; }
                    var played = new List<string>();
                    for (int i = 0; i < 60; i++) played.Add(w.Step());
                    if (n > 1) NoRepeats(played, "library of " + n + " with " + fav + " favorites");
                    Equal(n, played.Distinct().Count(), "tiny coverage");
                }
    }

    private static void DisconnectedFolder()
    {
        var w = new World(100, 4, 3, 7);
        var seen = new List<string>();
        for (int i = 0; i < 30; i++) seen.Add(w.Step());
        w.DownRoot = @"B:\"; w.Refresh();
        Check(w.State.queue.All(delegate(string p) { return p.StartsWith("A"); }), "unavailable image queued");
        for (int i = 0; i < 10; i++) seen.Add(w.Step());
        w.DownRoot = null; w.Refresh();
        seen.AddRange(w.PlayCycle());
        Equal(1, w.State.cycleNumber, "still first cycle");
        Equal(100, seen.Distinct().Count(), "coverage after return");
        foreach (var g in seen.GroupBy(delegate(string p) { return p; }))
            Equal(w.Favorites.Contains(g.Key) ? 3 : 1, g.Count(), "turns after return " + g.Key);
    }

    private static void EverythingDisconnected()
    {
        var w = new World(100, 0, 3, 8);
        for (int i = 0; i < 30; i++) w.Step();
        var shown = new HashSet<string>(w.State.shownPaths);
        w.Files.ToString();
        var library = w.Engine.Library;
        w.Engine.Library = new LibraryView
        {
            Images = new List<string>(),
            Resolve = delegate { return null; },
            IsUnavailable = delegate { return true; }
        };
        w.Engine.Reconcile();
        Check(!w.Engine.Next(AllOpen, Start), "advanced with nothing available");
        Equal(1, w.State.cycleNumber, "cycle restarted");
        w.Engine.Library = library;
        w.Engine.Reconcile();
        Check(shown.SetEquals(w.State.shownPaths), "progress lost");
        Equal(70, w.State.queue.Count, "queue restored");
    }

    private static void CarriedOverImagesComeFirst()
    {
        var w = new World(200, 0, 3, 9);
        w.DownRoot = @"B:\"; w.Refresh();
        w.PlayCycle();
        w.Step();
        Equal(2, w.State.cycleNumber, "cycle ends without missing images");
        w.DownRoot = null; w.Refresh();
        int worst = 0;
        for (int i = 0; i < w.State.queue.Count; i++) if (w.State.queue[i].StartsWith("B")) worst = i;
        Check(worst <= 125, "carried images too late: " + worst);
        Equal(199, w.State.queue.Count, "queue after return");
    }

    private static void DeletedAndNewImages()
    {
        var w = new World(50, 0, 3, 10);
        for (int i = 0; i < 10; i++) w.Step();
        string gone = w.State.queue[3];
        w.Files.Remove(gone);
        w.Files.Add(@"A:\new.jpg");
        w.Refresh();
        Check(!w.State.queue.Contains(gone) && !w.State.aside.Contains(gone), "deleted image kept");
        Check(w.State.queue.Contains(@"A:\new.jpg"), "new image missing");
        Equal(40, w.State.queue.Count, "queue size");
    }

    private static void ImagesThatFail()
    {
        var w = new World(20, 2, 3, 11);
        string bad = w.Favorites.First();
        Func<string, OpenResult> open = delegate(string p) { return p == bad ? OpenResult.Bad : OpenResult.Ok; };
        var played = new List<string>();
        while (w.Engine.TurnsLeft > 0 && w.State.cycleNumber == 1)
        {
            Check(w.Engine.Next(open, Start), "stopped");
            if (w.State.cycleNumber == 1) played.Add(w.State.currentWallpaperPath);
        }
        Check(!played.Contains(bad), "bad image shown");
        w = new World(20, 2, 3, 11);
        string before = w.Step();
        Check(!w.Engine.Next(delegate { return OpenResult.Bad; }, Start), "all bad should stop");
        Equal(before, w.State.currentWallpaperPath, "current kept");
    }

    private static void MissingFileStopsForRescan()
    {
        var w = new World(20, 0, 3, 12);
        w.Step();
        int cycle = w.State.cycleNumber, left = w.Engine.TurnsLeft;
        Check(!w.Engine.Next(delegate { return OpenResult.Missing; }, Start), "missing file should stop");
        Equal(cycle, w.State.cycleNumber, "cycle");
        w.Engine.Reconcile();
        Equal(left, w.Engine.TurnsLeft, "turn returned after rescan");
    }

    private static void PreviousPinAndSetActive()
    {
        var w = new World(60, 3, 4, 13);
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < 5; i++) w.Step();
        int left = w.Engine.TurnsLeft;
        string cur = w.State.currentWallpaperPath;
        Check(w.Engine.Previous(), "previous");
        Equal(left + 1, w.Engine.TurnsLeft, "current goes back in line");
        w.Engine.Reconcile();
        Equal(left + 1, w.Engine.TurnsLeft, "reconcile is stable");
        Equal(cur, w.Step(), "next returns to it");
        string plain = w.State.queue.First(delegate(string p) { return !w.Favorites.Contains(p); });
        Check(w.Engine.SetActive(plain), "set active");
        Equal(left - 1, w.Engine.TurnsLeft, "set active uses its turn");
        string pin = w.State.queue.Last(delegate(string p) { return !w.Favorites.Contains(p); });
        Check(w.Engine.Pin(pin), "pin");
        w.Engine.Reconcile();
        Equal(left - 1, w.Engine.TurnsLeft, "pin moves its turn");
        Equal(pin, w.Step(), "pinned is next");
        Check(!w.Engine.Pin(@"\\server\share\x.jpg"), "outside image pinned");
        Check(!w.Engine.SetActive(@"C:\other.jpg"), "outside image set");
        w.PlayCycle();
        Equal(60, w.Engine.ShownCount, "full coverage");
    }

    private static void OldSavedProgress()
    {
        var w = new World(100, 4, 4, 14);
        var old = new PersistedCycleState();
        old.currentWallpaperPath = w.Files[1];
        for (int i = 0; i < 100; i++) if (i % 10 == 1) old.shownPaths.Add(w.Files[i]); else old.queue.Add(w.Files[i]);
        foreach (string f in w.Favorites) { old.queue.Insert(5, f); old.queue.Insert(5, f); old.queue.Insert(5, f); }
        var e = new CycleEngine(old, new Random(1));
        e.IsFavorite = w.Engine.IsFavorite; e.Boost = 4; e.AvoidRepeats = true; e.Library = w.Engine.Library;
        e.Reconcile();
        Equal(10, e.ShownCount, "shown images kept");
        Equal(90 + 12, e.TurnsLeft, "turns kept");
        for (int i = 1; i < old.queue.Count; i++) Check(old.queue[i] != old.queue[i - 1], "old clumps remain");
    }

    private static void CopyReplacesDeletedFile()
    {
        var state = new PersistedCycleState();
        state.shownPaths.Add("a"); state.currentWallpaperPath = "a"; state.queue.Add("b"); state.queue.Add("c");
        var e = new CycleEngine(state, new Random(1));
        e.IsFavorite = delegate { return false; };
        e.Library = new LibraryView
        {
            Images = new List<string> { "b", "c" },
            Resolve = delegate(string p) { return p == "a" ? "b" : p; },
            IsUnavailable = delegate { return false; }
        };
        e.Reconcile();
        Equal("b", state.currentWallpaperPath, "current");
        Check(state.queue.SequenceEqual(new[] { "c" }), "copy still queued");
    }

    // ---- order ----
    private static void FavoritesGoInRounds()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = new World(740, 11, 4, seed);
            var played = new List<string>();
            for (int i = 0; i < 773 * 3; i++) played.Add(w.Step());
            Equal(3, w.State.cycleNumber, "cycles played");
            var favs = played.Where(w.Favorites.Contains).ToList();
            var orders = new HashSet<string>();
            for (int i = 0; i < favs.Count; i += 11)
            {
                Equal(11, favs.Skip(i).Take(11).Distinct().Count(), "favorites in round " + (i / 11 + 1) + ", seed " + seed);
                orders.Add(string.Join("|", favs.Skip(i).Take(11).ToArray()));
            }
            Equal(12, orders.Count, "different favorite orders");
            CheckRests(favs, 5, "seed " + seed);
        }
    }

    // At least this many other favorites come between two turns of the same one.
    private static void CheckRests(List<string> favs, int others, string what)
    {
        for (int i = 0; i < favs.Count; i++)
            for (int j = i + 1; j < favs.Count && j <= i + others; j++)
                Check(favs[i] != favs[j], what + ": favorite back after " + (j - i - 1) + " others");
    }

    private static void FavoritesComeUpRegularly()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = new World(740, 11, 4, seed);
            int since = 0;
            for (int i = 0; i < 773 * 2; i++)
            {
                since++;
                if (!w.Favorites.Contains(w.Step())) { Check(since <= 32, "no favorite for " + since + " images"); continue; }
                Check(i < 20 || since >= 5, "favorites only " + since + " apart, seed " + seed);
                since = 0;
            }
        }
    }

    private static void NewFavoriteJoinsTheRound()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = new World(740, 11, 4, seed);
            for (int i = 0; i < 600; i++) w.Step();
            string late = w.State.queue.Last(delegate(string p) { return !w.Favorites.Contains(p); });
            w.Favorites.Add(late);
            w.Engine.Reconcile();
            var favs = w.PlayCycle().Where(w.Favorites.Contains).ToList();
            Check(favs.Contains(late), "new favorite not shown");
            CheckRests(favs, 3, "seed " + seed);
            Equal(740, w.Engine.ShownCount, "coverage");
        }
    }

    private static void PlayingFavoritesByHandKeepsRounds()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = new World(740, 11, 4, seed);
            for (int i = 0; i < 100; i++) w.Step();
            string mine = w.Favorites.First(delegate(string p) { return p != w.State.currentWallpaperPath; });
            w.Engine.Pin(mine); w.Step();
            w.Engine.Reconcile();
            var counts = w.Favorites.ToDictionary(delegate(string p) { return p; }, delegate(string p) { return Used(w, p); });
            while (w.Engine.TurnsLeft > 0)
            {
                string p = w.Step();
                if (!counts.ContainsKey(p)) continue;
                int least = counts.Values.Min();
                Check(counts[p] == least, "a favorite came back before the round was over, seed " + seed);
                counts[p]++;
            }
            Check(counts.Values.All(delegate(int n) { return n == 4; }), "4 turns each");
        }
    }

    private static int LongestFolderRun(IEnumerable<string> played)
    {
        int run = 0, longest = 0; string last = null;
        foreach (string p in played)
        {
            string folder = p.Substring(0, p.LastIndexOf('\\'));
            run = folder == last ? run + 1 : 1;
            last = folder;
            longest = Math.Max(longest, run);
        }
        return longest;
    }

    private static World TwoFolders(int first, int second, int seed)
    {
        var w = new World(0, 0, 4, seed);
        for (int i = 0; i < first; i++) w.Files.Add(@"A:\one\" + i + ".jpg");
        for (int i = 0; i < second; i++) w.Files.Add(@"A:\two\" + i + ".jpg");
        w.Refresh();
        return w;
    }

    private static void FoldersAreMixed()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = TwoFolders(400, 340, seed);
            var first = w.PlayCycle();
            Check(LongestFolderRun(first) <= 5, "first cycle, " + LongestFolderRun(first) + " in a row from one folder");
            var second = new List<string> { w.Step() };
            second.AddRange(w.PlayCycle());
            Check(LongestFolderRun(second) <= 6, "second cycle, " + LongestFolderRun(second) + " in a row from one folder");
            Equal(740, second.Distinct().Count(), "coverage");
            Check(!first.SequenceEqual(second), "same order twice");

            // A small folder is spread over the whole cycle instead of coming all at once.
            w = TwoFolders(700, 40, seed);
            var played = w.PlayCycle();
            for (int part = 0; part < 4; part++)
            {
                int n = played.Skip(part * 185).Take(185).Count(delegate(string p) { return p.StartsWith(@"A:\two"); });
                Check(n >= 8 && n <= 12, "small folder: " + n + " in part " + part);
            }
        }
    }

    private static void NewFolderIsMixedIn()
    {
        for (int seed = 1; seed <= 25; seed++)
        {
            var w = TwoFolders(300, 0, seed);
            for (int i = 0; i < 50; i++) w.Step();
            for (int i = 0; i < 250; i++) w.Files.Add(@"A:\new\" + i + ".jpg");
            w.Refresh();
            Check(LongestFolderRun(w.State.queue) <= 5, LongestFolderRun(w.State.queue) + " in a row");
            w.PlayCycle();
            Equal(550, w.Engine.ShownCount, "coverage");
        }
    }

    private static void OldOrderIsMixedOnce()
    {
        var w = TwoFolders(200, 200, 4);
        for (int i = 0; i < 40; i++) w.Step();
        var left = w.State.queue.OrderBy(delegate(string p) { return p; }).ToList();
        w.State.queue = new List<string>(left);
        w.State.spacingKey = "4|";
        w.Engine.Reconcile();
        Check(LongestFolderRun(w.State.queue) <= 5, "old order kept its clumps");
        Check(left.SequenceEqual(w.State.queue.OrderBy(delegate(string p) { return p; })), "turns changed");
        Equal(40, w.Engine.ShownCount, "progress");
        var order = w.State.queue.ToList();
        w.Engine.Reconcile();
        Check(order.SequenceEqual(w.State.queue), "mixed again");
    }

    // ---- timing ----
    private static double Simulate(int images, int favs, Func<int, double> hoursOnDay, out int shown, out int firstInterval, out bool inLimits)
    {
        var w = new World(images, favs, 4, 21);
        DateTime day0 = Start.Date;
        w.State.targetStartUtc = Start.ToString("o");
        firstInterval = 0; inLimits = true;
        w.Step();
        for (int day = 0; day < 400; day++)
        {
            DateTime now = day0.AddDays(day).AddHours(8);
            double left = hoursOnDay(day) * 3600;
            while (left > 0)
            {
                if (w.Engine.TurnsLeft == 0) { shown = w.Engine.ShownCount; return (now - Start).TotalDays; }
                int iv = CycleTiming.IntervalSeconds(w.State, w.Engine.TurnsLeft, 30, now, now.Date);
                if (firstInterval == 0) firstInterval = iv;
                if (iv < 600 || iv > 7200) inLimits = false;
                double use = Math.Min(left, iv);
                CycleTiming.AddUsage(w.State, (int)use, now.Date);
                left -= iv; now = now.AddSeconds(use);
                w.Step();
            }
        }
        shown = w.Engine.ShownCount;
        return 999;
    }

    private static void ThirtyDays()
    {
        int shown, first; bool ok;
        double days = Simulate(740, 9, delegate { return 10; }, out shown, out first, out ok);
        Check(first >= 1380 && first <= 1620, "first interval " + first);
        Check(days > 27 && days < 31.5 && shown == 740 && ok, "steady 10h: " + days);
        days = Simulate(740, 9, delegate { return 6; }, out shown, out first, out ok);
        Check(days > 27 && days < 31.5 && shown == 740 && ok, "steady 6h: " + days);
        days = Simulate(740, 9, delegate(int d) { return d % 7 < 5 ? 6 : 14; }, out shown, out first, out ok);
        Check(days > 27 && days < 31.5 && shown == 740 && ok, "uneven: " + days);
        days = Simulate(740, 9, delegate(int d) { return d % 7 == 3 ? 0 : 9; }, out shown, out first, out ok);
        Check(days > 27 && days < 31.5 && shown == 740 && ok, "day off: " + days);
    }

    private static void LateFinishKeepsImages()
    {
        int shown, first; bool ok;
        double days = Simulate(740, 9, delegate { return 2; }, out shown, out first, out ok);
        Check(days > 31.5 && days < 200 && shown == 740 && ok, "low use: " + days + " shown " + shown);
    }

    private static void TimingLimits()
    {
        var s = new PersistedCycleState();
        s.targetStartUtc = Start.ToString("o");
        Equal(600, CycleTiming.IntervalSeconds(s, 500, 30, Start.AddDays(90), Start.Date.AddDays(90)), "past deadline");
        int normal = CycleTiming.IntervalSeconds(s, 700, 30, Start, Start.Date);
        Equal(normal, CycleTiming.IntervalSeconds(s, 700, 30, Start.AddDays(-400), Start.Date.AddDays(-400)), "clock moved back");
        Equal(7200, CycleTiming.IntervalSeconds(s, 3, 30, Start, Start.Date), "small library");
        s.targetStartUtc = "nonsense";
        Equal(normal, CycleTiming.IntervalSeconds(s, 700, 30, Start, Start.Date), "bad start date");
        Check(CycleTiming.DaysLeft(s, 728, 1500, Start.Date) >= 28 && CycleTiming.DaysLeft(s, 728, 1500, Start.Date) <= 31, "days left");
    }

    private static void AverageUse()
    {
        var s = new PersistedCycleState();
        DateTime d = Start.Date;
        CycleTiming.AddUsage(s, 3600, d);
        for (int i = 1; i <= 2; i++) CycleTiming.AddUsage(s, 18000, d.AddDays(i));
        double before = CycleTiming.AverageDailySeconds(s, d.AddDays(3));
        CycleTiming.AddUsage(s, 18000, d.AddDays(3));
        Check(before > 30000, "used measurements before 3 full days");
        Equal(18000.0, CycleTiming.AverageDailySeconds(s, d.AddDays(4)), "3 full days");
        Equal(9000.0, CycleTiming.AverageDailySeconds(s, d.AddDays(7)), "days without use count");
    }

    // ---- saving and scanning ----
    private static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "bw-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string Parse(string s)
    {
        if (!s.StartsWith("{")) throw new FormatException("bad");
        return s;
    }

    private static void SavingAndBackup()
    {
        string d = TempDir();
        try
        {
            string p = Path.Combine(d, "x.json");
            LoadResult r;
            Equal(null, SafeFile.Load<string>(p, Parse, out r), "missing"); Equal(LoadResult.Missing, r, "missing result");
            SafeFile.Save(p, "{1}"); SafeFile.Save(p, "{2}");
            Equal("{2}", SafeFile.Load<string>(p, Parse, out r), "normal"); Equal(LoadResult.Ok, r, "normal result");
            File.WriteAllText(p, "\0\0\0");
            Equal("{1}", SafeFile.Load<string>(p, Parse, out r), "backup"); Equal(LoadResult.FromBackup, r, "backup result");
            Equal("{1}", SafeFile.Load<string>(p, Parse, out r), "restored"); Equal(LoadResult.Ok, r, "restored result");
            Check(Directory.GetFiles(d, "*.damaged*").Length == 1, "damaged copy kept");
            File.WriteAllText(p, ""); File.WriteAllText(p + ".bak", "zzz");
            Equal(null, SafeFile.Load<string>(p, Parse, out r), "both"); Equal(LoadResult.Damaged, r, "both result");
            SafeFile.Save(p, "{3}");
            Equal("{3}", SafeFile.Load<string>(p, Parse, out r), "saves again");
        }
        finally { Directory.Delete(d, true); }
    }

    private static void Scanning()
    {
        string d = TempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(d, "sub"));
            foreach (string f in new[] { "a.jpg", "b.PNG", "note.txt", @"sub\c.bmp" }) File.WriteAllText(Path.Combine(d, f), f);
            string missing = Path.Combine(d, "unplugged");
            var r = LibraryScanner.Scan(new[]
            {
                new ScanRoot { Path = d + "\\", Recursive = true },
                new ScanRoot { Path = d, Recursive = false },
                new ScanRoot { Path = missing, Recursive = true }
            });
            Equal(3, r.Files.Count, "files");
            Equal(1, r.Problems.Count, "problems");
            Check(r.IsUnavailable(Path.Combine(missing, @"x\y.jpg")), "inside missing folder");
            Check(!r.IsUnavailable(missing + "2\\y.jpg"), "similar name");
            Check(!r.IsUnavailable(Path.Combine(d, "gone.jpg")), "available folder");
            r.SwitchedOff.Add(Path.Combine(d, "off") + "\\");
            r.SubfoldersOff.Add(d);
            Check(r.IsUnavailable(Path.Combine(d, @"off\a.jpg")) && r.IsSwitchedOff(Path.Combine(d, @"off\a.jpg")), "switched off folder");
            Check(r.IsUnavailable(Path.Combine(d, @"sub\c.bmp")), "subfolders switched off");
            Check(!r.IsUnavailable(Path.Combine(d, "gone.jpg")), "folder itself still used");
        }
        finally { Directory.Delete(d, true); }
    }

    private static void IdenticalCopies()
    {
        string d = TempDir();
        try
        {
            string a = Path.Combine(d, "a.jpg"), b = Path.Combine(d, "b.jpg"), c = Path.Combine(d, "c.jpg"), e = Path.Combine(d, "e.jpg");
            File.WriteAllText(a, "same"); File.WriteAllText(b, "same"); File.WriteAllText(c, "diff"); File.WriteAllText(e, "longer");
            var ix = new DuplicateIndex();
            ix.Build(new List<string> { a, b, c, e });
            Equal(3, ix.Images.Count, "images");
            Equal(a, ix.Resolve(b), "copy maps to first");
            Equal(2, ix.Members(a).Count, "members");
            Equal(null, ix.Resolve(Path.Combine(d, "zz.jpg")), "unknown");
            File.Delete(a);
            var next = new DuplicateIndex { Entries = ix.Entries };
            next.Build(new List<string> { b, c, e });
            Equal(b, next.Resolve(a), "deleted copy maps to survivor");
            Equal(3, next.Images.Count, "images after delete");
        }
        finally { Directory.Delete(d, true); }
    }

    // ---- favorites ----
    private sealed class FavoriteWorld : IDisposable
    {
        public string Dir = TempDir();
        public DuplicateIndex Index = new DuplicateIndex();
        public FavoriteStore Store = new FavoriteStore();
        public string Unplugged;

        public FavoriteWorld()
        {
            Directory.CreateDirectory(At("one")); Directory.CreateDirectory(At("two"));
            Write(@"one\a.jpg", "sun"); Write(@"one\b.jpg", "sea"); Write(@"two\a.jpg", "oak"); Write(@"two\c.jpg", "a longer one");
            Scan();
        }

        public string At(string name) { return Path.Combine(Dir, name); }
        public void Write(string name, string text) { File.WriteAllText(At(name), text); }
        public void Move(string from, string to) { File.Move(At(from), At(to)); }

        public bool Scan()
        {
            Index.Build(Directory.GetFiles(Dir, "*.jpg", SearchOption.AllDirectories)
                .Where(delegate(string f) { return Unplugged == null || !f.StartsWith(At(Unplugged)); }).OrderBy(delegate(string f) { return f; }).ToList());
            return Store.Update(Index);
        }

        public void Expect(string what, params string[] names)
        {
            string found = string.Join(", ", Store.Images.Select(delegate(string p) { return p.Substring(Dir.Length + 1); }).OrderBy(delegate(string p) { return p; }).ToArray());
            Equal(string.Join(", ", names), found, what);
        }

        public void Dispose() { Directory.Delete(Dir, true); }
    }

    private static void FavoriteIsOneExactImage()
    {
        using (var w = new FavoriteWorld())
        {
            w.Store.Add(w.At(@"one\a.jpg"));
            w.Expect("same name elsewhere", @"one\a.jpg");
            w.Scan(); w.Expect("after a scan", @"one\a.jpg");
            w.Store.Add(w.At(@"two\a.jpg"));
            w.Store.Remove(w.At(@"one\a.jpg"), w.Index);
            w.Expect("removing one keeps the other", @"two\a.jpg");
            Equal(1, w.Store.Files.Count, "saved favorites");
        }
    }

    private static void FavoriteFollowsItsImage()
    {
        using (var w = new FavoriteWorld())
        {
            w.Store.Add(w.At(@"one\a.jpg"));
            Check(!w.Scan(), "nothing changed, nothing to save");
            w.Move(@"one\a.jpg", @"two\renamed.jpg");
            w.Write(@"one\a.jpg", "fog");
            Check(w.Scan(), "change should be saved");
            w.Expect("renamed, moved, and its name taken", @"two\renamed.jpg");
            Equal(w.At(@"two\renamed.jpg"), w.Store.MovedTo(w.At(@"one\a.jpg")), "progress follows when the name was taken");
            w.Move(@"two\renamed.jpg", @"one\again.jpg");
            w.Scan(); w.Expect("moved again", @"one\again.jpg");
            Equal(w.At(@"one\again.jpg"), w.Store.MovedTo(w.At(@"two\renamed.jpg")), "progress follows");
            w.Write(@"one\again.jpg", "edited picture");
            w.Scan(); w.Expect("edited in place", @"one\again.jpg");
        }
    }

    private static void FavoriteWaitsWhileMissing()
    {
        using (var w = new FavoriteWorld())
        {
            w.Store.Add(w.At(@"two\c.jpg"));
            w.Unplugged = "two";
            w.Scan(); w.Expect("folder away"); Equal(1, w.Store.Files.Count, "still remembered");
            w.Unplugged = null;
            w.Scan(); w.Expect("folder back", @"two\c.jpg");
            File.Delete(w.At(@"two\c.jpg"));
            w.Scan(); w.Expect("deleted");
            w.Write(@"one\restored.jpg", "a longer one");
            w.Scan(); w.Expect("restored elsewhere", @"one\restored.jpg");
        }
    }

    private static void FavoriteCopies()
    {
        using (var w = new FavoriteWorld())
        {
            w.Write(@"two\copy.jpg", "sun"); w.Scan();
            w.Store.Add(w.At(@"one\a.jpg"));
            File.Delete(w.At(@"one\a.jpg"));
            w.Scan(); w.Expect("copy that is left", @"two\copy.jpg");
            Equal(1, w.Store.Files.Count, "one favorite");
            w.Store.Remove(w.At(@"two\copy.jpg"), w.Index);
            w.Scan(); w.Expect("removed");
        }
    }

    private static void OldFavoriteNames()
    {
        using (var w = new FavoriteWorld())
        {
            w.Store.Files = FavoriteStore.FromNames(new[] { "A.jpg", "later.jpg" });
            Check(w.Scan(), "change should be saved");
            w.Expect("every image that was a favorite", @"one\a.jpg", @"two\a.jpg");
            w.Write(@"two\later.jpg", "new");
            w.Scan(); w.Expect("name found later", @"one\a.jpg", @"two\a.jpg", @"two\later.jpg");
            Directory.CreateDirectory(w.At("three")); w.Write(@"three\a.jpg", "elm");
            w.Scan(); w.Expect("name is used once", @"one\a.jpg", @"two\a.jpg", @"two\later.jpg");
        }
    }

    private static void ImportedFavorites()
    {
        using (var w = new FavoriteWorld())
        {
            w.Store.Add(w.At(@"one\b.jpg"));
            string sun = DuplicateIndex.HashOf(w.At(@"one\a.jpg"));
            int missing = w.Store.Import(new[]
            {
                new FavoriteFile { path = w.At(@"one\a.jpg") },
                new FavoriteFile { path = "a.jpg" },
                new FavoriteFile { path = @"Q:\other pc\c.jpg" },
                new FavoriteFile { path = "nowhere.jpg" }
            }, w.Index, delegate { return false; });
            Equal(1, missing, "not found");
            w.Expect("exact path wins over its name", @"one\a.jpg", @"two\c.jpg");
            w.Store.Import(new[] { new FavoriteFile { path = @"Q:\other pc\x.jpg", size = 3, hash = sun } }, w.Index, delegate { return false; });
            w.Expect("found by content", @"one\a.jpg");
        }
    }

    // ---- photo of the day ----
    private const string Feed = "{\"images\":[{\"startdate\":\"20270101\",\"fullstartdate\":\"202701010800\",\"urlbase\":\"/th?id=OHR.TreeLions_EN-US3182095366\",\"title\":\"New Year naps\",\"copyright\":\"Lions (resting) in a tree, Tanzania (\u00a9 Photoservice/Getty Images Plus)\"}]}";

    private static void DailyPhotoDetails()
    {
        var p = DailyPhotos.Parse(Feed);
        Equal("/th?id=OHR.TreeLions_EN-US3182095366", p.id, "id");
        Equal("New Year naps", p.title, "title");
        Equal("Lions (resting) in a tree, Tanzania", p.place, "place");
        Equal("Photoservice/Getty Images Plus", p.credit, "credit");
        Equal(new DateTime(2027, 1, 1, 8, 0, 0), DailyPhotos.Start(p), "start");
        Equal("2027-01-01 New Year naps.jpg", DailyPhotos.NameFor(p), "file name");
        p.title = "A/B: \"what?\"  ";
        Equal("2027-01-01 AB what.jpg", DailyPhotos.NameFor(p), "file name without forbidden characters");
        p = DailyPhotos.Parse(Feed.Replace("New Year naps", "").Replace(" (\u00a9 Photoservice/Getty Images Plus)", ""));
        Equal("Lions (resting) in a tree, Tanzania", p.title, "place stands in for a missing title");
        Equal("", p.credit, "no credit");
        foreach (string bad in new[] { "", "{}", "<html>", "{\"images\":[]}", Feed.Replace("/th?id=", "//evil.example/"), Feed.Replace("TreeLions", "../x&y") })
        {
            bool refused = false;
            try { DailyPhotos.Parse(bad); } catch { refused = true; }
            Check(refused, "accepted: " + bad);
        }
    }

    private static void DailyPhotoTiming()
    {
        var p = DailyPhotos.Parse(Feed);
        DateTime start = new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        DateTime next = DailyPhotos.NextCheck(p, start.AddHours(3));
        Check(next >= start.AddHours(24) && next <= start.AddHours(24.2), "once the next photo is due: " + next);
        next = DailyPhotos.NextCheck(p, start.AddHours(25));
        Equal(start.AddHours(25.5), next, "late photo is looked for every half hour");
        Equal(1.0, DailyPhotos.RetryDelay(1).TotalMinutes, "first retry");
        Equal(15.0, DailyPhotos.RetryDelay(50).TotalMinutes, "longest wait");
    }

    private static void DailyPhotoCopies()
    {
        string d = TempDir();
        try
        {
            string a = Path.Combine(d, "a.jpg"), folder = Path.Combine(d, "kept");
            File.WriteAllText(a, "one");
            string first = DailyPhotos.SaveCopy(a, folder, "x.jpg");
            Equal(Path.Combine(folder, "x.jpg"), first, "saved");
            Equal(first, DailyPhotos.SaveCopy(a, folder, "x.jpg"), "saving again changes nothing");
            File.WriteAllText(first, "your own edit");
            string second = DailyPhotos.SaveCopy(a, folder, "x.jpg");
            Check(second != first && File.ReadAllText(first) == "your own edit" && File.ReadAllText(second) == "one", "another file was replaced");
            Equal(2, Directory.GetFiles(folder).Length, "files");
        }
        finally { Directory.Delete(d, true); }
    }

    // The connection closes halfway through both sizes.
    private static void DailyPhotoCutShort()
    {
        string d = TempDir();
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        try
        {
            var thread = new System.Threading.Thread(delegate()
            {
                for (int i = 0; i < 2; i++)
                    using (var c = server.AcceptTcpClient())
                    {
                        c.GetStream().Read(new byte[4096], 0, 4096);
                        byte[] reply = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\nConnection: close\r\n\r\nhalf");
                        c.GetStream().Write(reply, 0, reply.Length);
                    }
            });
            thread.IsBackground = true;
            thread.Start();
            bool refused = false;
            string file = Path.Combine(d, "x.jpg");
            try { DailyPhotos.Download("http://127.0.0.1:" + ((System.Net.IPEndPoint)server.LocalEndpoint).Port, DailyPhotos.Parse(Feed), file, delegate { return true; }); }
            catch { refused = true; }
            Check(refused && Directory.GetFiles(d).Length == 0, "half a photo was accepted");
        }
        finally { server.Stop(); Directory.Delete(d, true); }
    }

    private static int Main()
    {
        Run("every image shown, favorites spread, no repeats", FullCoverageAndTurns);
        Run("next cycle avoids recent images", NaturalRollover);
        Run("boost change re-spaces favorites", BoostChangeRespaces);
        Run("favorite and unfavorite mid-cycle", FavoriteAndUnfavorite);
        Run("tiny libraries", TinyLibraries);
        Run("disconnected folder keeps progress", DisconnectedFolder);
        Run("all folders disconnected", EverythingDisconnected);
        Run("unseen missing images come first next cycle", CarriedOverImagesComeFirst);
        Run("deleted and new images", DeletedAndNewImages);
        Run("images that fail to open", ImagesThatFail);
        Run("missing file waits for rescan", MissingFileStopsForRescan);
        Run("previous, play next, set active", PreviousPinAndSetActive);
        Run("old saved progress carries over", OldSavedProgress);
        Run("copy replaces deleted file", CopyReplacesDeletedFile);
        Run("favorites go in shuffled rounds", FavoritesGoInRounds);
        Run("favorites come up regularly", FavoritesComeUpRegularly);
        Run("new favorite joins the round", NewFavoriteJoinsTheRound);
        Run("playing a favorite by hand keeps rounds", PlayingFavoritesByHandKeepsRounds);
        Run("folders are mixed", FoldersAreMixed);
        Run("new folder is mixed in", NewFolderIsMixedIn);
        Run("old order is mixed once", OldOrderIsMixedOnce);
        Run("30 days with steady and uneven use", ThirtyDays);
        Run("late finish keeps every image", LateFinishKeepsImages);
        Run("timing limits", TimingLimits);
        Run("average daily use", AverageUse);
        Run("saving and backup", SavingAndBackup);
        Run("scanning", Scanning);
        Run("identical copies", IdenticalCopies);
        Run("favorite is one exact image", FavoriteIsOneExactImage);
        Run("favorite follows its image", FavoriteFollowsItsImage);
        Run("favorite waits while missing", FavoriteWaitsWhileMissing);
        Run("favorite with copies", FavoriteCopies);
        Run("old favorite names", OldFavoriteNames);
        Run("imported favorites", ImportedFavorites);
        Run("photo of the day details", DailyPhotoDetails);
        Run("photo of the day timing", DailyPhotoTiming);
        Run("photo of the day copies", DailyPhotoCopies);
        Run("photo of the day cut short", DailyPhotoCutShort);
        Console.WriteLine(_passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
}
