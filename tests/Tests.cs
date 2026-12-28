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
        Run("30 days with steady and uneven use", ThirtyDays);
        Run("late finish keeps every image", LateFinishKeepsImages);
        Run("timing limits", TimingLimits);
        Run("average daily use", AverageUse);
        Run("saving and backup", SavingAndBackup);
        Run("scanning", Scanning);
        Run("identical copies", IdenticalCopies);
        Console.WriteLine(_passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
}
