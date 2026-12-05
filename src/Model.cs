using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace PixelPlayer
{
    class Track
    {
        public string Path;       // local file
        public long ScId;         // SoundCloud id, 0 for local files
        public string Title, Artist, Album, ArtUrl, Url;
        public double Duration;
        public bool Preview;      // SoundCloud 30-second snippet (Go+ / region locked)
        [ScriptIgnore] public bool Tagged;
        [ScriptIgnore] public bool IsSc { get { return ScId != 0; } }
        [ScriptIgnore] public string Key { get { return ScId != 0 ? "sc:" + ScId : Path; } }
        [ScriptIgnore] public string Ext { get { return ScId != 0 ? "SC" : System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant(); } }
        [ScriptIgnore] public string Display { get { return string.IsNullOrEmpty(Artist) ? (Title ?? "") : Artist + " – " + Title; } }
    }

    class ScPlaylist
    {
        public string Name, Url;
        public List<Track> Tracks = new List<Track>();
    }

    class Config
    {
        public List<string> Folders = new List<string>();
        public List<ScPlaylist> Playlists = new List<ScPlaylist>();
        public float Volume = 0.7f;
        public int Vis;           // 0 disc, 1 cover, 2 hands, 3 cassette, 4 CD, 5 oscilloscope
        public int CoverSpin;     // 0 3D, 1 flat
        public int HandStyle;     // 0 skin, 1 chrome, 2 gold, 3 neon

        // ---- LAB options ----
        public int Palette;       // 0 auto (cover colours) .. see Fx2.PaletteNames
        public bool Crt;
        public int FontIdx;       // 0 Lucida Console, 1 Consolas, 2 Courier New
        public int Bg;            // 0 gradient, 1 stars, 2 rain, 3 snow, 4 fire, 5 picture
        public string BgImage;
        public int VinylStyle;    // 0 picture disc, 1 black, 2 coloured
        public bool Rpm45;
        public bool Tonearm = true;
        public int SkinTone = 1;  // 0 light, 1 fresco, 2 tan, 3 dark
        public bool Spark = true;
        public int ListSide;      // 0 right, 1 left, 2 hidden
        public bool ScPanelHidden;
        public double[] EqGains = new double[10];
        public double[] EqMine = new double[10];
        public int Device = -1;   // waveOut device, -1 = system default
        public int Crossfade;     // seconds, 0 = off
        public bool Normalize;
        public bool Lyrics;
        public Dictionary<string, int> Keys = new Dictionary<string, int>();
        public int ArtPx = 2;     // art pixel size in UI pixels (1..4)
        public int Eq;
        public int Spectrum = 1;  // 0 off, 1 bars, 2 ring
        public bool Shuffle;
        public int Repeat;        // 0 off, 1 all, 2 one
        public int W = 1280, H = 760;
        public int UiScale;       // 0 auto, otherwise screen pixels per UI pixel
        public string ClientId;
        public int Tab;
        public int PlaylistSel;
        public string LastKey;
        public double LastPos;

        public static string Dir
        {
            get
            {
                string d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PixelPlayer");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        static JavaScriptSerializer Js() { var j = new JavaScriptSerializer(); j.MaxJsonLength = int.MaxValue; return j; }

        public static Config Load()
        {
            try
            {
                string f = System.IO.Path.Combine(Dir, "config.json");
                if (File.Exists(f))
                {
                    var c = Js().Deserialize<Config>(File.ReadAllText(f, Encoding.UTF8));
                    if (c != null)
                    {
                        if (c.Folders == null) c.Folders = new List<string>();
                        if (c.Playlists == null) c.Playlists = new List<ScPlaylist>();
                        if (c.EqGains == null || c.EqGains.Length != 10) c.EqGains = new double[10];
                        if (c.EqMine == null || c.EqMine.Length != 10) c.EqMine = new double[10];
                        if (c.Keys == null) c.Keys = new Dictionary<string, int>();
                        return c;
                    }
                }
            }
            catch { }
            var def = new Config();
            string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (Directory.Exists(music)) def.Folders.Add(music);
            return def;
        }

        public void Save()
        {
            if (Program.SnapshotMode) return; // tests and snapshots never touch the real settings
            try
            {
                string f = System.IO.Path.Combine(Dir, "config.json");
                File.WriteAllText(f + ".tmp", Js().Serialize(this), Encoding.UTF8);
                if (File.Exists(f)) File.Delete(f);
                File.Move(f + ".tmp", f);
            }
            catch { }
        }
    }
}
