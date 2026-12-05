// SoundCloud via the public web API (api-v2) with the client_id the website itself uses.
// Resolves track / playlist / album / profile / likes links and downloads a playable copy of a track.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PixelPlayer
{
    static class SoundCloud
    {
        public static string ClientId;
        const string Api = "https://api-v2.soundcloud.com";
        const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static SoundCloud()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            ServicePointManager.DefaultConnectionLimit = 16;
        }

        public static string CacheDir
        {
            get
            {
                string d = Path.Combine(Path.GetTempPath(), "PixelPlayer", "sc");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        // ---------------- HTTP ----------------
        static HttpWebRequest Req(string url)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = UA;
            r.Timeout = 20000; r.ReadWriteTimeout = 30000;
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            r.Headers["Accept-Language"] = "en-US,en;q=0.9";
            return r;
        }

        public static string GetString(string url)
        {
            using (var resp = Req(url).GetResponse())
            using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return s.ReadToEnd();
        }

        public static byte[] GetBytes(string url)
        {
            using (var resp = Req(url).GetResponse())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        // ---------------- client id ----------------
        public static string EnsureClientId(bool refresh)
        {
            if (!refresh && !string.IsNullOrEmpty(ClientId)) return ClientId;
            string html = GetString("https://soundcloud.com/");
            var scripts = new List<string>();
            foreach (Match m in Regex.Matches(html, "<script[^>]+src=\"(https://a-v2\\.sndcdn\\.com/assets/[^\"]+\\.js)\""))
                scripts.Add(m.Groups[1].Value);
            for (int i = scripts.Count - 1; i >= 0; i--)
            {
                string js;
                try { js = GetString(scripts[i]); } catch { continue; }
                var m = Regex.Match(js, "client_id\\s*[:=]\\s*\"([0-9a-zA-Z]{32})\"");
                if (!m.Success) m = Regex.Match(js, "client_id=([0-9a-zA-Z]{32})");
                if (m.Success) { ClientId = m.Groups[1].Value; return ClientId; }
            }
            throw new Exception("не удалось получить ключ SoundCloud");
        }

        static string WithId(string url) { return url + (url.Contains("?") ? "&" : "?") + "client_id=" + EnsureClientId(false); }

        static object ApiGet(string url)
        {
            if (url.StartsWith("/")) url = Api + url;
            for (int attempt = 0; ; attempt++)
            {
                try { return Js.DeserializeObject(GetString(WithId(url))); }
                catch (WebException ex)
                {
                    var hr = ex.Response as HttpWebResponse;
                    int code = hr != null ? (int)hr.StatusCode : 0;
                    if (attempt == 0 && (code == 401 || code == 403)) { EnsureClientId(true); continue; }
                    if (code == 404) throw new Exception("ничего не найдено по ссылке (приватный плейлист?)");
                    if (attempt < 2 && code != 400 && code != 404) { Thread.Sleep(600); continue; }
                    throw new Exception("SoundCloud: " + (code > 0 ? "ошибка " + code : ex.Message));
                }
            }
        }

        // ---------------- JSON helpers ----------------
        static Dictionary<string, object> D(object o, string k)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
        }
        static string S(object o, string k)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        static long L(object o, string k)
        {
            string s = S(o, k); long r;
            return s != null && long.TryParse(s, out r) ? r : 0;
        }
        static object[] A(object o, string k)
        {
            var d = o as Dictionary<string, object>; object v;
            if (d == null || !d.TryGetValue(k, out v)) return new object[0];
            var arr = v as object[];
            if (arr != null) return arr;
            var al = v as System.Collections.ArrayList;
            return al != null ? al.ToArray() : new object[0];
        }

        static Track ToTrack(object j)
        {
            var t = new Track();
            t.ScId = L(j, "id");
            t.Title = S(j, "title");
            var user = D(j, "user");
            t.Artist = user != null ? S(user, "username") : null;
            var pm = D(j, "publisher_metadata");
            if (pm != null && !string.IsNullOrEmpty(S(pm, "artist"))) t.Artist = S(pm, "artist");
            t.Duration = L(j, "full_duration") > 0 ? L(j, "full_duration") / 1000.0 : L(j, "duration") / 1000.0;
            t.ArtUrl = S(j, "artwork_url");
            if (string.IsNullOrEmpty(t.ArtUrl) && user != null) t.ArtUrl = S(user, "avatar_url");
            t.Url = S(j, "permalink_url");
            t.Preview = S(j, "policy") == "SNIP";
            return t;
        }

        // ---------------- resolve ----------------
        public static ScPlaylist Resolve(string url)
        {
            url = url.Trim();
            int q = url.IndexOf('?');
            if (q > 0) url = url.Substring(0, q);
            url = url.Replace("://m.soundcloud.com", "://soundcloud.com").TrimEnd('/');
            if (!url.StartsWith("http")) url = "https://" + url;

            bool likes = url.EndsWith("/likes");
            bool tracksTab = url.EndsWith("/tracks") || url.EndsWith("/popular-tracks");
            string baseUrl = likes ? url.Substring(0, url.Length - 6)
                          : tracksTab ? url.Substring(0, url.LastIndexOf('/')) : url;

            object j = ApiGet("/resolve?url=" + Uri.EscapeDataString(baseUrl));
            string kind = S(j, "kind");
            var pl = new ScPlaylist { Url = url };

            if (kind == "track")
            {
                pl.Name = S(j, "title");
                pl.Tracks.Add(ToTrack(j));
            }
            else if (kind == "playlist" || kind == "system-playlist")
            {
                pl.Name = S(j, "title");
                var ids = new List<long>();
                var full = new Dictionary<long, Track>();
                foreach (var t in A(j, "tracks"))
                {
                    long id = L(t, "id");
                    ids.Add(id);
                    if (S(t, "title") != null) full[id] = ToTrack(t);
                }
                var missing = new List<long>();
                foreach (var id in ids) if (!full.ContainsKey(id)) missing.Add(id);
                for (int i = 0; i < missing.Count; i += 50)
                {
                    var chunk = missing.GetRange(i, Math.Min(50, missing.Count - i));
                    var arr = ApiGet("/tracks?ids=" + string.Join("%2C", chunk)) as object[];
                    if (arr != null) foreach (var t in arr) { var tr = ToTrack(t); full[tr.ScId] = tr; }
                }
                foreach (var id in ids) { Track tr; if (full.TryGetValue(id, out tr)) pl.Tracks.Add(tr); }
            }
            else if (kind == "user")
            {
                string name = S(j, "username");
                long uid = L(j, "id");
                pl.Name = likes ? name + " · лайки" : name;
                string next = likes ? "/users/" + uid + "/likes?limit=200&linked_partitioning=1"
                                    : "/users/" + uid + "/tracks?limit=200&linked_partitioning=1";
                for (int page = 0; page < 10 && !string.IsNullOrEmpty(next); page++)
                {
                    object res = ApiGet(next);
                    foreach (var it in A(res, "collection"))
                    {
                        var tr = likes ? D(it, "track") : (S(it, "kind") == "track" ? it as Dictionary<string, object> : null);
                        if (tr != null) pl.Tracks.Add(ToTrack(tr));
                    }
                    next = S(res, "next_href");
                    if (next != null) next = Regex.Replace(next, "([?&])client_id=[^&]*&?", "$1").TrimEnd('&', '?');
                }
            }
            else throw new Exception("эта ссылка не похожа на трек, плейлист или профиль");

            if (string.IsNullOrEmpty(pl.Name)) pl.Name = "SoundCloud";
            if (pl.Tracks.Count == 0) throw new Exception("в плейлисте нет доступных треков");
            return pl;
        }

        public static string BigArt(string art)
        {
            if (string.IsNullOrEmpty(art)) return null;
            return art.Replace("-large.", "-t500x500.").Replace("-badge.", "-t500x500.").Replace("-small.", "-t500x500.");
        }

        // ---------------- download ----------------
        public static string CachedPath(long id)
        {
            foreach (var ext in new[] { ".m4a", ".mp3", ".ts", ".aac", ".ogg" })
            {
                string f = Path.Combine(CacheDir, id + ext);
                if (File.Exists(f) && new FileInfo(f).Length > 10000) return f;
            }
            return null;
        }

        /// <summary>Downloads a playable copy of the track into the cache and returns its path.</summary>
        public static string Download(Track t)
        {
            string cached = CachedPath(t.ScId);
            if (cached != null) { try { File.SetLastWriteTime(cached, DateTime.Now); } catch { } return cached; }

            object j = ApiGet("/tracks/" + t.ScId);
            string auth = S(j, "track_authorization");
            t.Preview = S(j, "policy") == "SNIP";
            var trans = A(D(j, "media"), "transcodings");
            object pick = null; int best = -1;
            foreach (var tc in trans)
            {
                var fmt = D(tc, "format");
                string proto = S(fmt, "protocol"), mime = S(fmt, "mime_type") ?? "";
                if (proto == "encrypted-hls" || proto == "ctr-encrypted-hls" || proto == "cbc-encrypted-hls") continue;
                int score = -1;
                if (proto == "progressive" && mime.Contains("mpeg")) score = 40;
                else if (proto == "hls" && mime.Contains("mp4")) score = 50;      // AAC 160 kbps
                else if (proto == "hls" && mime.Contains("mpeg")) score = 30;     // MP3 128 kbps
                else if (proto == "hls" && mime.Contains("ogg")) score = 10;      // Opus, needs codec pack
                else if (proto == "progressive") score = 20;
                if (S(tc, "snipped") == "True" && !t.Preview) score -= 25;
                if (score > best) { best = score; pick = tc; }
            }
            if (pick == null) throw new Exception("трек недоступен для прослушивания");

            string streamApi = S(pick, "url");
            if (!string.IsNullOrEmpty(auth)) streamApi += (streamApi.Contains("?") ? "&" : "?") + "track_authorization=" + Uri.EscapeDataString(auth);
            string streamUrl = S(ApiGet(streamApi), "url");
            if (string.IsNullOrEmpty(streamUrl)) throw new Exception("не удалось получить поток");

            var pfmt = D(pick, "format");
            string mime2 = S(pfmt, "mime_type") ?? "";
            string tmp = Path.Combine(CacheDir, t.ScId + ".part");
            string ext;
            if (S(pfmt, "protocol") == "progressive")
            {
                File.WriteAllBytes(tmp, GetBytes(streamUrl));
                ext = mime2.Contains("mpeg") ? ".mp3" : ".m4a";
            }
            else ext = DownloadHls(streamUrl, tmp, mime2);

            string final = Path.Combine(CacheDir, t.ScId + ext);
            if (File.Exists(final)) File.Delete(final);
            File.Move(tmp, final);
            Prune();
            return final;
        }

        static string DownloadHls(string m3u8Url, string outPath, string mime)
        {
            string text = GetString(m3u8Url);
            var baseUri = new Uri(m3u8Url);
            string init = null;
            var segs = new List<string>();
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#EXT-X-MAP"))
                {
                    var m = Regex.Match(line, "URI=\"([^\"]+)\"");
                    if (m.Success) init = new Uri(baseUri, m.Groups[1].Value).ToString();
                }
                else if (line.StartsWith("#EXT-X-KEY") && !line.Contains("METHOD=NONE")) throw new Exception("поток зашифрован");
                else if (!line.StartsWith("#")) segs.Add(new Uri(baseUri, line).ToString());
            }
            if (segs.Count == 0) throw new Exception("пустой поток");

            // parallel download, written in order
            var parts = new byte[segs.Count][];
            Exception err = null;
            int nextIdx = -1, done = 0;
            int workers = Math.Min(6, segs.Count);
            using (var finished = new CountdownEvent(workers))
            {
                for (int w = 0; w < workers; w++)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            while (err == null)
                            {
                                int i = Interlocked.Increment(ref nextIdx);
                                if (i >= segs.Count) break;
                                byte[] b = null;
                                for (int a = 0; a < 3 && b == null; a++) { try { b = GetBytes(segs[i]); } catch { if (a == 2) throw; Thread.Sleep(300); } }
                                parts[i] = b;
                                Interlocked.Increment(ref done);
                            }
                        }
                        catch (Exception ex) { err = ex; }
                        finally { finished.Signal(); }
                    });
                }
                finished.Wait();
            }
            if (err != null) throw new Exception("загрузка прервалась: " + err.Message);

            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
            {
                if (init != null) { var ib = GetBytes(init); fs.Write(ib, 0, ib.Length); }
                foreach (var p in parts) fs.Write(p, 0, p.Length);
            }
            byte[] first = parts[0];
            if (init != null || mime.Contains("mp4")) return init != null ? ".m4a" : (first.Length > 0 && first[0] == 0x47 ? ".ts" : ".aac");
            if (mime.Contains("ogg")) return ".ogg";
            return ".mp3";
        }

        static void Prune()
        {
            try
            {
                var files = new DirectoryInfo(CacheDir).GetFiles();
                Array.Sort(files, delegate(FileInfo a, FileInfo b) { return b.LastWriteTime.CompareTo(a.LastWriteTime); });
                long total = 0;
                for (int i = 0; i < files.Length; i++)
                {
                    total += files[i].Length;
                    if (i >= 40 || total > 400L * 1024 * 1024) files[i].Delete();
                }
            }
            catch { }
        }
    }
}
