// Local music library: background folder scan + tag/duration reading with an on-disk cache.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PixelPlayer
{
    class TagEntry { public string P, T, A, L; public double D; public long M; }

    class Library
    {
        public static readonly HashSet<string> Exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp3", ".flac", ".m4a", ".aac", ".wav", ".wma", ".ogg", ".opus", ".alac", ".mp4" };

        public volatile List<Track> All = new List<Track>();
        public volatile bool Scanning;
        public volatile int Version;
        readonly object lk = new object();
        Dictionary<string, TagEntry> cache;
        bool cacheDirty;
        int scanGen;

        string CacheFile { get { return Path.Combine(Config.Dir, "tags.json"); } }

        void LoadCache()
        {
            if (cache != null) return;
            cache = new Dictionary<string, TagEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(CacheFile))
                {
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var list = js.Deserialize<List<TagEntry>>(File.ReadAllText(CacheFile, Encoding.UTF8));
                    if (list != null) foreach (var e in list) if (e.P != null) cache[e.P] = e;
                }
            }
            catch { }
        }

        public void SaveCache()
        {
            lock (lk)
            {
                if (cache == null || !cacheDirty) return;
                try
                {
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    File.WriteAllText(CacheFile, js.Serialize(new List<TagEntry>(cache.Values)), Encoding.UTF8);
                    cacheDirty = false;
                }
                catch { }
            }
        }

        public static List<Track> FromFiles(IEnumerable<string> files)
        {
            var l = new List<Track>();
            foreach (var f in files) if (Exts.Contains(Path.GetExtension(f))) l.Add(new Track { Path = f });
            return l;
        }

        public void Scan(List<string> folders)
        {
            int gen = Interlocked.Increment(ref scanGen);
            var dirs = new List<string>(folders);
            Scanning = true;
            var th = new Thread(delegate()
            {
                try
                {
                    lock (lk) LoadCache();
                    var files = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var d in dirs) Walk(d, files, seen, 0);
                    if (gen != scanGen) return;
                    var list = new List<Track>(files.Count);
                    foreach (var f in files)
                    {
                        var t = new Track { Path = f };
                        TagEntry e;
                        long m = 0;
                        try { m = File.GetLastWriteTimeUtc(f).Ticks; } catch { }
                        lock (lk)
                            if (cache.TryGetValue(f, out e) && e.M == m)
                            { t.Title = e.T; t.Artist = e.A; t.Album = e.L; t.Duration = e.D; t.Tagged = true; }
                        if (!t.Tagged)
                        {
                            string name = Path.GetFileNameWithoutExtension(f);
                            int i = name.IndexOf(" - ", StringComparison.Ordinal);
                            if (i < 0) i = name.IndexOf(" – ", StringComparison.Ordinal);
                            if (i > 0) { t.Artist = name.Substring(0, i).Trim(); t.Title = name.Substring(i + 3).Trim(); }
                            else t.Title = name;
                        }
                        list.Add(t);
                    }
                    if (gen != scanGen) return;
                    All = list;
                    Version++;
                    // second pass: real tags + durations for anything not cached
                    MF.Start();
                    int n = 0;
                    foreach (var t in list)
                    {
                        if (gen != scanGen) return;
                        if (t.Tagged) continue;
                        string ti, ar, al; Tags.Read(t.Path, out ti, out ar, out al);
                        t.Title = ti; t.Artist = ar; t.Album = al;
                        t.Duration = MF.ProbeDuration(t.Path);
                        t.Tagged = true;
                        long m = 0;
                        try { m = File.GetLastWriteTimeUtc(t.Path).Ticks; } catch { }
                        lock (lk) { cache[t.Path] = new TagEntry { P = t.Path, T = t.Title, A = t.Artist, L = t.Album, D = t.Duration, M = m }; cacheDirty = true; }
                        if (++n % 50 == 0) Version++;
                    }
                    Version++;
                    SaveCache();
                }
                catch { }
                finally { if (gen == scanGen) Scanning = false; }
            });
            th.IsBackground = true;
            th.Priority = ThreadPriority.BelowNormal;
            th.Start();
        }

        static void Walk(string dir, List<string> files, HashSet<string> seen, int depth)
        {
            if (depth > 12 || !seen.Add(dir)) return;
            try
            {
                foreach (var f in Directory.GetFiles(dir))
                    if (Exts.Contains(Path.GetExtension(f))) files.Add(f);
                foreach (var d in Directory.GetDirectories(dir))
                {
                    var attr = File.GetAttributes(d);
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                    Walk(d, files, seen, depth + 1);
                }
            }
            catch { }
        }
    }
}
