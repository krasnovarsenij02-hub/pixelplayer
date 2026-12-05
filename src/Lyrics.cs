// Synced lyrics from lrclib.net (free public lyrics database), cached on disk.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace PixelPlayer
{
    class LrcLine { public double T; public string S; }

    static class LyricsSvc
    {
        static string CacheDir { get { string d = Path.Combine(Config.Dir, "lyrics"); Directory.CreateDirectory(d); return d; } }

        static string CleanTitle(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s, @"\((?:[^)]*(?:sefon|muzofond|prod|official|audio|video|lyrics|remaster)[^)]*)\)", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\[[^\]]*\]", "");
            return s.Trim(' ', '-', '–');
        }

        /// <summary>Returns synced lines, or an empty list when nothing was found. Never throws.</summary>
        public static List<LrcLine> Fetch(Track t)
        {
            string artist = (t.Artist ?? "").Trim(), title = CleanTitle(t.Title);
            if (title.Length == 0) return new List<LrcLine>();
            string key = Hash(artist.ToLowerInvariant() + "|" + title.ToLowerInvariant());
            string cache = Path.Combine(CacheDir, key + ".lrc");
            try { if (File.Exists(cache)) return Parse(File.ReadAllText(cache, Encoding.UTF8)); } catch { }

            string lrc = null;
            try
            {
                string url = "https://lrclib.net/api/get?artist_name=" + Uri.EscapeDataString(artist) + "&track_name=" + Uri.EscapeDataString(title)
                             + (t.Duration > 0 ? "&duration=" + ((int)Math.Round(t.Duration)).ToString(CultureInfo.InvariantCulture) : "");
                lrc = Synced(Get(url));
            }
            catch { }
            if (lrc == null)
            {
                try
                {
                    var arr = new JavaScriptSerializer().DeserializeObject(Get("https://lrclib.net/api/search?q=" + Uri.EscapeDataString((artist + " " + title).Trim()))) as object[];
                    if (arr != null) foreach (var o in arr) { lrc = SyncedObj(o); if (lrc != null) break; }
                }
                catch { }
            }
            try { File.WriteAllText(cache, lrc ?? "", Encoding.UTF8); } catch { }
            return Parse(lrc ?? "");
        }

        static string Get(string url)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "PixelPlayer/1.0";
            r.Timeout = 12000;
            using (var resp = r.GetResponse())
            using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return s.ReadToEnd();
        }

        static string Synced(string json) { return SyncedObj(new JavaScriptSerializer().DeserializeObject(json)); }

        static string SyncedObj(object o)
        {
            var d = o as Dictionary<string, object>; object v;
            if (d != null && d.TryGetValue("syncedLyrics", out v) && v is string && ((string)v).Length > 10) return (string)v;
            return null;
        }

        static readonly Regex Tag = new Regex(@"\[(\d+):(\d+(?:[.:]\d+)?)\]");

        public static List<LrcLine> Parse(string lrc)
        {
            var l = new List<LrcLine>();
            foreach (var raw in lrc.Split('\n'))
            {
                var ms = Tag.Matches(raw);
                if (ms.Count == 0) continue;
                string text = Tag.Replace(raw, "").Trim();
                foreach (Match m in ms)
                {
                    double sec = int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture);
                    l.Add(new LrcLine { T = sec, S = text });
                }
            }
            l.Sort(delegate(LrcLine a, LrcLine b) { return a.T.CompareTo(b.T); });
            return l;
        }

        static string Hash(string s)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                var b = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(b[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
