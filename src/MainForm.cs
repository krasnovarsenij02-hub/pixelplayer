// Window, input, playback queue and SoundCloud/library glue. Drawing lives in MainForm.Draw.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PixelPlayer
{
    class Hit
    {
        public Rectangle R;
        public Action Click, Dbl;
        public Action<int> Wheel;
        public Action<int, int> Drag;
        public string Id;
    }

    partial class MainForm : Form
    {
        readonly Config cfg;
        readonly AudioEngine eng = new AudioEngine();
        readonly Library lib = new Library();
        readonly Fx.Spectrum spec = new Fx.Spectrum();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Stopwatch clock = Stopwatch.StartNew();
        double lastT, saveAt;
        bool dirty;

        // playback
        List<Track> queue = new List<Track>();
        int qi = -1;
        Track cur;
        Art art;
        int loadToken, artToken, failStreak;
        bool loading;
        string loadingWhat;
        readonly Random rnd = new Random();
        readonly List<int> history = new List<int>();

        // ui state
        int tab;                       // 0 local, 1 soundcloud
        string search = "";
        bool searchActive, urlActive;
        string urlText = "";
        bool urlBusy;
        int sortMode;                  // 0 artist, 1 title, 2 folder
        List<Track> localView = new List<Track>();
        int localViewVer = -1; string localViewKey;
        int localSel, localScroll;
        int plSel, scSel, scScroll, plScroll;
        List<Track> scView = new List<Track>(); string scViewKey;
        string toast; double toastUntil;
        Point mouse = new Point(-1, -1);
        Hit dragging;
        List<Hit> hits = new List<Hit>();
        Rectangle titleBar, winButtons;
        int listRowsVisible = 10;

        // animation
        double discAngle, coverAngle, armPhi = -1, spinSpeed;

        public MainForm(string[] args)
        {
            cfg = Config.Load();
            SoundCloud.ClientId = cfg.ClientId;
            eng.Volume = cfg.Volume;
            ApplyAudioSettings();
            tab = cfg.Tab;
            plSel = cfg.PlaylistSel;

            Text = "Pixel Player";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Math.Max(860, cfg.W), Math.Max(540, cfg.H));
            MinimumSize = new Size(820, 520);
            BackColor = Color.FromArgb(12, 12, 15);
            KeyPreview = false;
            AllowDrop = true;
            // one StretchDIBits per frame covers the whole window, so no back buffer is needed (saves ~8 MB at 1080p)
            DoubleBuffered = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
            try { Icon = MakeIcon(); } catch { }

            eng.TrackEnded += delegate { SafeInvoke(delegate { if (!loading) Next(true); }); };
            eng.Failed += delegate(string m) { SafeInvoke(delegate { Toast("ошибка звука: " + m); }); };

            timer.Interval = 25;
            timer.Tick += delegate { Tick(); };

            if (!Program.SnapshotMode) lib.Scan(cfg.Folders);
            InitDraw();

            var files = new List<string>();
            foreach (var a in args) if (File.Exists(a) || Directory.Exists(a)) files.Add(a);
            Shown += delegate
            {
                // 1 ms timer resolution: without it Windows ticks every ~15.6 ms and frames alternate 31/47 ms (visible judder)
                try { timeBeginPeriod(1); } catch { }
                timer.Start();
                RegisterMediaKeys();
                if (files.Count > 0) OpenPaths(files.ToArray());
                else RestoreLast();
            };
        }

        void SafeInvoke(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                cp.Style |= 0x00020000;     // WS_MINIMIZEBOX (taskbar minimise/restore)
                return cp;
            }
        }

        // ---------------- timing ----------------
        void Tick()
        {
            double t = clock.Elapsed.TotalSeconds, dt = Math.Min(0.1, t - lastT);
            lastT = t;
            if (WindowState == FormWindowState.Minimized) return;

            bool playing = eng.Playing;
            double target = playing ? 1 : 0;
            spinSpeed += (target - spinSpeed) * Math.Min(1, dt * (playing ? 2.5 : 1.6));
            discAngle += dt * spinSpeed * 2 * Math.PI * 0.26 * (cfg.Rpm45 ? 1.35 : 1.0);
            coverAngle += dt * (0.15 + 0.85 * spinSpeed) * 2 * Math.PI * 0.11;
            spec.Update(eng, SpectrumCount(), dt, playing);
            LabTick(dt);
            if (cfg.Crossfade > 0 && playing && !loading && !eng.Crossfading && cur != null && cur != xfadeFor)
            {
                double d = eng.Duration, p = eng.Position;
                if (d > cfg.Crossfade * 2 + 2 && p >= d - cfg.Crossfade - 0.25) { xfadeFor = cur; Next(true, true); }
            }

            if (dirty && t > saveAt) { cfg.Save(); dirty = false; }
            bool animating = labAnim || playing || loading || urlBusy || spinSpeed > 0.01 || spec.Level > 0.01 || dragging != null;
            int iv = animating ? 25 : 250;
            if (timer.Interval != iv) timer.Interval = iv;
            Invalidate();
            Update(); // paint now, in step with the clock, instead of whenever WM_PAINT gets around to it
        }

        double Now { get { return clock.Elapsed.TotalSeconds; } }

        void MarkDirty() { dirty = true; saveAt = Now + 3; }

        void Toast(string s) { toast = s; toastUntil = Now + 4; }

        // ---------------- playback ----------------
        void PlayList(List<Track> list, int idx)
        {
            if (list == null || idx < 0 || idx >= list.Count) return;
            queue = new List<Track>(list);
            qi = idx;
            history.Clear();
            failStreak = 0;
            StartTrack(queue[qi], 0, true);
        }

        void StartTrack(Track t, double startAt, bool autoplay, double xfade = 0)
        {
            cur = t;
            LoadLyrics(t);
            int token = ++loadToken;
            LoadArt(t);
            cfg.LastKey = t.Key; cfg.LastPos = 0; MarkDirty();
            armPhi = -1;
            if (!t.IsSc)
            {
                loading = false;
                eng.Open(t.Path, startAt, t.Duration, xfade);
                if (!autoplay) eng.Pause();
                return;
            }
            loading = true;
            loadingWhat = t.Title;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string path = null, err = null;
                try { path = SoundCloud.Download(t); }
                catch (Exception ex) { err = ex.Message; }
                SafeInvoke(delegate
                {
                    if (token != loadToken) return;
                    loading = false;
                    if (SoundCloud.ClientId != cfg.ClientId) { cfg.ClientId = SoundCloud.ClientId; MarkDirty(); }
                    if (path == null)
                    {
                        Toast("не играет: " + err);
                        if (++failStreak < 4 && queue.Count > 1) Next(true);
                        return;
                    }
                    failStreak = 0;
                    if (t.Preview) Toast("это 30-секундный отрывок: полный трек закрыт правообладателем");
                    eng.Open(path, startAt, t.Duration, eng.Playing ? xfade : 0);
                    if (!autoplay) eng.Pause();
                    Prefetch();
                });
            });
        }

        void Prefetch()
        {
            if (queue.Count < 2 || cfg.Shuffle) return;
            int n = qi + 1 < queue.Count ? qi + 1 : (cfg.Repeat == 1 ? 0 : -1);
            if (n < 0) return;
            var t = queue[n];
            if (!t.IsSc || SoundCloud.CachedPath(t.ScId) != null) return;
            ThreadPool.QueueUserWorkItem(delegate { try { SoundCloud.Download(t); } catch { } });
        }

        /// <summary>If the queue is empty or holds only the current track (restored after restart, a single dropped file),
        /// use the list that is open on screen so next/prev always have somewhere to go.</summary>
        bool EnsureQueue()
        {
            if (queue.Count > 1 && qi >= 0 && qi < queue.Count) return true;
            var v = CurrentList();
            if (v.Count == 0) return queue.Count > 0 && qi >= 0;
            queue = new List<Track>(v);
            qi = -1;
            if (cur != null) for (int i = 0; i < queue.Count; i++) if (queue[i].Key == cur.Key) { qi = i; break; }
            if (qi < 0)
            {
                // current track is not in this list: start the list from the selected row
                int sel = tab == 0 ? localSel : scSel;
                qi = Math.Max(0, Math.Min(sel, queue.Count - 1)) - 1;
                if (qi < 0) qi = queue.Count - 1;
            }
            history.Clear();
            return true;
        }

        void Next(bool auto, bool xf = false)
        {
            double xfade = xf ? cfg.Crossfade : 0;
            if (!EnsureQueue()) return;
            if (queue.Count == 0 || qi < 0) return;
            if (auto && cfg.Repeat == 2) { StartTrack(queue[qi], 0, true, xfade); return; }
            history.Add(qi);
            if (cfg.Shuffle && queue.Count > 1)
            {
                int n; do n = rnd.Next(queue.Count); while (n == qi);
                qi = n;
            }
            else if (qi + 1 < queue.Count) qi++;
            else if (cfg.Repeat == 1 || !auto) qi = 0;
            else { if (!xf) eng.Pause(); return; }
            StartTrack(queue[qi], 0, true, xfade);
        }

        void Prev()
        {
            if (!EnsureQueue()) return;
            if (queue.Count == 0 || qi < 0) return;
            if (eng.Position > 3 && !loading) { eng.Seek(0); return; }
            if (cfg.Shuffle && history.Count > 0) { qi = history[history.Count - 1]; history.RemoveAt(history.Count - 1); }
            else qi = qi > 0 ? qi - 1 : queue.Count - 1;
            StartTrack(queue[qi], 0, true);
        }

        void TogglePlay()
        {
            if (cur == null)
            {
                var v = CurrentList();
                int sel = tab == 0 ? localSel : scSel;
                if (v.Count > 0) PlayList(v, Math.Max(0, Math.Min(sel, v.Count - 1)));
                return;
            }
            if (eng.Current == null && !loading) { StartTrack(cur, cfg.LastPos, true); return; }
            if (eng.Playing) eng.Pause(); else eng.Play();
        }

        void SeekBy(double s)
        {
            if (eng.Current == null) return;
            eng.Seek(Math.Max(0, eng.Position + s));
        }

        void SetVolume(float v)
        {
            v = Math.Max(0, Math.Min(1, v));
            eng.Volume = v; cfg.Volume = v; MarkDirty();
        }

        void RestoreLast()
        {
            if (string.IsNullOrEmpty(cfg.LastKey)) return;
            Track found = null; List<Track> list = null;
            if (cfg.LastKey.StartsWith("sc:"))
            {
                foreach (var p in cfg.Playlists)
                    foreach (var t in p.Tracks)
                        if (t.Key == cfg.LastKey) { found = t; list = p.Tracks; break; }
            }
            else if (File.Exists(cfg.LastKey))
            {
                found = new Track { Path = cfg.LastKey };
                string ti, ar, al; Tags.Read(found.Path, out ti, out ar, out al);
                found.Title = ti; found.Artist = ar; found.Album = al;
                list = new List<Track> { found };
            }
            if (found == null) return;
            queue = list; qi = list.IndexOf(found);
            cur = found;
            LoadArt(found);
        }

        void LoadArt(Track t)
        {
            int token = ++artToken;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int[] px = null;
                try
                {
                    byte[] data = null;
                    if (t.IsSc)
                    {
                        string url = SoundCloud.BigArt(t.ArtUrl);
                        if (url != null)
                        {
                            string dir = Path.Combine(Path.GetTempPath(), "PixelPlayer", "art");
                            Directory.CreateDirectory(dir);
                            string f = Path.Combine(dir, t.ScId + ".img");
                            if (File.Exists(f)) data = File.ReadAllBytes(f);
                            else { data = SoundCloud.GetBytes(url); File.WriteAllBytes(f, data); }
                        }
                    }
                    else data = Tags.ReadCover(t.Path);
                    px = Img.SquareFromBytes(data, Art.Full);
                }
                catch { }
                var a = px != null ? Art.FromPixels(px) : Art.Placeholder(t.Display);
                SafeInvoke(delegate { if (token == artToken) art = a; });
            });
        }

        // ---------------- lists ----------------
        List<Track> CurrentList() { return tab == 0 ? LocalView() : ScView(); }

        List<Track> LocalView()
        {
            string key = search + "|" + sortMode;
            if (lib.Version == localViewVer && key == localViewKey) return localView;
            localViewVer = lib.Version; localViewKey = key;
            var src = lib.All;
            var res = Filter(src);
            Comparison<Track> cmp;
            if (sortMode == 1) cmp = delegate(Track a, Track b) { return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase); };
            else if (sortMode == 2) cmp = delegate(Track a, Track b) { return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase); };
            else cmp = delegate(Track a, Track b)
            {
                int c = string.Compare(a.Artist ?? "￿", b.Artist ?? "￿", StringComparison.CurrentCultureIgnoreCase);
                return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
            };
            res.Sort(cmp);
            localView = res;
            if (localSel >= res.Count) localSel = Math.Max(0, res.Count - 1);
            return res;
        }

        ScPlaylist CurPlaylist() { return plSel >= 0 && plSel < cfg.Playlists.Count ? cfg.Playlists[plSel] : null; }

        List<Track> ScView()
        {
            var pl = CurPlaylist();
            if (pl == null) { scView = new List<Track>(); return scView; }
            string key = plSel + "|" + pl.Tracks.Count + "|" + search + "|" + pl.GetHashCode();
            if (key == scViewKey) return scView;
            scViewKey = key;
            scView = Filter(pl.Tracks);
            if (scSel >= scView.Count) scSel = Math.Max(0, scView.Count - 1);
            return scView;
        }

        List<Track> Filter(List<Track> src)
        {
            if (string.IsNullOrEmpty(search)) return new List<Track>(src);
            var words = search.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var res = new List<Track>();
            foreach (var t in src)
            {
                string hay = ((t.Artist ?? "") + " " + (t.Title ?? "") + " " + (t.Album ?? "")).ToLowerInvariant();
                bool ok = true;
                foreach (var w in words) if (!hay.Contains(w)) { ok = false; break; }
                if (ok) res.Add(t);
            }
            return res;
        }

        void MoveSel(int d)
        {
            var v = CurrentList();
            if (v.Count == 0) return;
            if (tab == 0) { localSel = Math.Max(0, Math.Min(v.Count - 1, localSel + d)); EnsureVisible(ref localScroll, localSel); }
            else { scSel = Math.Max(0, Math.Min(v.Count - 1, scSel + d)); EnsureVisible(ref scScroll, scSel); }
        }

        void EnsureVisible(ref int scroll, int sel)
        {
            if (sel < scroll) scroll = sel;
            if (sel >= scroll + listRowsVisible) scroll = sel - listRowsVisible + 1;
            if (scroll < 0) scroll = 0;
        }

        void PlaySelected()
        {
            var v = CurrentList();
            int sel = tab == 0 ? localSel : scSel;
            if (sel >= 0 && sel < v.Count) PlayList(v, sel);
        }

        void SwitchTab(int t)
        {
            tab = t; cfg.Tab = t; MarkDirty();
            search = ""; searchActive = false;
        }

        // ---------------- SoundCloud ----------------
        void AddScUrl(string url)
        {
            url = (url ?? "").Trim();
            if (!url.Contains("soundcloud.com")) { Toast("это не ссылка SoundCloud"); return; }
            if (urlBusy) return;
            urlBusy = true;
            SwitchTab(1);
            Toast("загружаю плейлист…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                ScPlaylist pl = null; string err = null;
                try { pl = SoundCloud.Resolve(url); } catch (Exception ex) { err = ex.Message; }
                SafeInvoke(delegate
                {
                    urlBusy = false;
                    if (pl == null) { Toast("не получилось: " + err); return; }
                    if (SoundCloud.ClientId != cfg.ClientId) cfg.ClientId = SoundCloud.ClientId;
                    int existing = cfg.Playlists.FindIndex(delegate(ScPlaylist p) { return p.Url == pl.Url; });
                    if (existing >= 0) { cfg.Playlists[existing] = pl; plSel = existing; }
                    else { cfg.Playlists.Add(pl); plSel = cfg.Playlists.Count - 1; }
                    cfg.PlaylistSel = plSel; scSel = 0; scScroll = 0; scViewKey = null;
                    urlActive = false; urlText = "";
                    MarkDirty();
                    Toast("добавлено: " + pl.Name + " · " + pl.Tracks.Count + " тр.");
                });
            });
        }

        void RefreshPlaylist()
        {
            var pl = CurPlaylist();
            if (pl != null) AddScUrl(pl.Url);
        }

        void RemovePlaylist()
        {
            var pl = CurPlaylist();
            if (pl == null) return;
            cfg.Playlists.RemoveAt(plSel);
            plSel = Math.Max(0, plSel - 1); cfg.PlaylistSel = plSel; scViewKey = null;
            MarkDirty();
            Toast("плейлист убран: " + pl.Name);
        }

        // ---------------- folders / files ----------------
        void AddFolder()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "Папка с музыкой";
                if (d.ShowDialog(this) == DialogResult.OK) AddFolderPath(d.SelectedPath);
            }
        }

        void AddFolderPath(string p)
        {
            foreach (var f in cfg.Folders) if (string.Equals(f, p, StringComparison.OrdinalIgnoreCase)) { Toast("эта папка уже в библиотеке"); return; }
            cfg.Folders.Add(p); MarkDirty();
            lib.Scan(cfg.Folders);
            SwitchTab(0);
            Toast("папка добавлена: " + p);
        }

        void OpenPaths(string[] paths)
        {
            var files = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p)) { AddFolderPath(p); continue; }
                files.Add(p);
            }
            var tracks = Library.FromFiles(files);
            foreach (var t in tracks) { string ti, ar, al; Tags.Read(t.Path, out ti, out ar, out al); t.Title = ti; t.Artist = ar; t.Album = al; }
            if (tracks.Count > 0) PlayList(tracks, 0);
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText)) e.Effect = DragDropEffects.Copy;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) { OpenPaths(files); return; }
            var text = e.Data.GetData(DataFormats.UnicodeText) as string;
            if (text != null && text.Contains("soundcloud.com")) AddScUrl(text);
        }

        // ---------------- keyboard ----------------
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Invalidate();
            Keys k = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) != 0, shift = (keyData & Keys.Shift) != 0;
            if (LabKey(k, ctrl, shift)) return true;

            if (ctrl && k == Keys.V)
            {
                string clip = "";
                try { clip = Clipboard.GetText(); } catch { }
                if (urlActive) urlText += clip.Trim();
                else if (searchActive) search += clip.Trim();
                else if (clip.Contains("soundcloud.com")) AddScUrl(clip);
                else Toast("в буфере нет ссылки SoundCloud");
                return true;
            }

            if (urlActive)
            {
                if (k == Keys.Escape) { urlActive = false; urlText = ""; return true; }
                if (k == Keys.Enter) { AddScUrl(urlText); return true; }
                if (k == Keys.Back) { if (urlText.Length > 0) urlText = urlText.Substring(0, urlText.Length - 1); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (searchActive)
            {
                if (k == Keys.Escape) { searchActive = false; search = ""; return true; }
                if (k == Keys.Enter) { searchActive = false; PlaySelected(); return true; }
                if (k == Keys.Back) { if (search.Length > 0) search = search.Substring(0, search.Length - 1); if (tab == 0) localSel = 0; else scSel = 0; return true; }
                if (k == Keys.Up) { MoveSel(-1); return true; }
                if (k == Keys.Down) { MoveSel(1); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            switch (k)
            {
                case Keys.Space: TogglePlay(); return true;
                case Keys.Left: SeekBy(shift ? -30 : -10); return true;
                case Keys.Right: SeekBy(shift ? 30 : 10); return true;
                case Keys.Up:
                    if (ctrl) { SetVolume(eng.Volume + 0.05f); return true; }
                    if (tab == 1 && shift) { SelectPlaylist(plSel - 1); return true; }
                    MoveSel(-1); return true;
                case Keys.Down:
                    if (ctrl) { SetVolume(eng.Volume - 0.05f); return true; }
                    if (tab == 1 && shift) { SelectPlaylist(plSel + 1); return true; }
                    MoveSel(1); return true;
                case Keys.PageUp: MoveSel(-listRowsVisible); return true;
                case Keys.PageDown: MoveSel(listRowsVisible); return true;
                case Keys.Home: MoveSel(-100000); return true;
                case Keys.End: MoveSel(100000); return true;
                case Keys.Enter: PlaySelected(); return true;
                case Keys.Tab: SwitchTab(1 - tab); return true;
                case Keys.F5: if (tab == 0) { lib.Scan(cfg.Folders); Toast("пересканирую папки…"); } else RefreshPlaylist(); return true;
                case Keys.Delete: if (tab == 1) RemovePlaylist(); return true;
                case Keys.Escape: if (fullscreen) ToggleFullscreen(); return true;
                case Keys.F11: ToggleFullscreen(); return true;
                case Keys.Oemplus: case Keys.Add: if (ctrl) { ChangeUiScale(1); return true; } break;
                case Keys.OemMinus: case Keys.Subtract: if (ctrl) { ChangeUiScale(-1); return true; } break;
                case Keys.D0: case Keys.NumPad0: if (ctrl) { cfg.UiScale = 0; MarkDirty(); Toast("масштаб интерфейса: авто"); return true; } break;
                case Keys.MediaPlayPause: TogglePlay(); return true;
                case Keys.MediaNextTrack: Next(false); return true;
                case Keys.MediaPreviousTrack: Prev(); return true;
            }
            // Single-key shortcuts by physical key, user-remappable (LAB).
            if (!ctrl && (keyData & Keys.Alt) == 0)
            {
                string act;
                if (KeyMap().TryGetValue(k, out act)) { RunAction(act); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Only used for typing into the search box and the SoundCloud link box.</summary>
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            char c = e.KeyChar;
            if (c < 32) return;
            Invalidate();
            if (urlActive) { urlText += c; e.Handled = true; return; }
            if (searchActive) { search += c; if (tab == 0) { localSel = 0; localScroll = 0; } else { scSel = 0; scScroll = 0; } e.Handled = true; return; }
            e.Handled = true;
        }

        void CycleEq() { cfg.Eq = (cfg.Eq + 1) % AudioEngine.EqNames.Length; ApplyAudioSettings(); MarkDirty(); Toast("звук: " + AudioEngine.EqNames[cfg.Eq]); }

        Track xfadeFor;

        void ApplyAudioSettings()
        {
            if (cfg.Eq != 6) cfg.EqGains = AudioEngine.EqPresetGains(cfg.Eq, cfg.EqMine);
            eng.SetEq(cfg.EqGains);
            eng.Normalize = cfg.Normalize;
            eng.SetDevice(cfg.Device);
        }
        void ChangePixel(int d) { cfg.ArtPx = Math.Max(1, Math.Min(4, cfg.ArtPx + d)); MarkDirty(); Toast("размер пикселя: " + cfg.ArtPx); }
        void SelectPlaylist(int i)
        {
            if (cfg.Playlists.Count == 0) return;
            plSel = Math.Max(0, Math.Min(cfg.Playlists.Count - 1, i)); cfg.PlaylistSel = plSel; scSel = 0; scScroll = 0; scViewKey = null; MarkDirty();
        }
        string VisName() { return VisNames[Math.Max(0, Math.Min(VisNames.Length - 1, cfg.Vis))]; }
        string SpecName() { return cfg.Spectrum == 0 ? "выкл" : cfg.Spectrum == 1 ? "столбики" : "вокруг"; }
        bool fullscreen;

        void ToggleMax()
        {
            if (fullscreen) { fullscreen = false; WindowState = FormWindowState.Normal; return; }
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        void ToggleFullscreen()
        {
            fullscreen = !fullscreen;
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            if (fullscreen) WindowState = FormWindowState.Maximized;
            Toast(fullscreen ? "полный экран · F11 или Esc — выйти" : "оконный режим");
        }

        void ChangeUiScale(int d)
        {
            int s = Math.Max(1, Math.Min(6, uiScale + d));
            cfg.UiScale = s; MarkDirty();
            Toast("масштаб интерфейса: " + s + "x · Ctrl+0 — авто");
        }

        // ---------------- mouse ----------------
        Point ToCanvas(Point p) { return new Point(p.X / uiScale, p.Y / uiScale); }

        Hit HitAt(Point c)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(c)) return hits[i];
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Invalidate();
            var c = ToCanvas(e.Location);
            var h = HitAt(c);
            if (h == null) { searchActive = false; return; }
            if (h.Drag != null) { dragging = h; h.Drag(c.X, c.Y); Capture = true; return; }
            if (e.Clicks >= 2 && h.Dbl != null) h.Dbl();
            else if (h.Click != null) h.Click();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var nm = ToCanvas(e.Location);
            if (nm == mouse && dragging == null) return;
            mouse = nm;
            Invalidate();
            if (dragging != null) dragging.Drag(mouse.X, mouse.Y);
            var h = HitAt(mouse);
            Cursor = h != null && (h.Click != null || h.Drag != null || h.Dbl != null) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e) { mouse = new Point(-1, -1); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging != null && dragging.Id == "seek" && pendingSeek >= 0) { eng.Seek(pendingSeek); pendingSeek = -1; }
            dragging = null; Capture = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var h = HitAt(ToCanvas(e.Location));
            int d = e.Delta > 0 ? 1 : -1;
            Invalidate();
            if ((ModifierKeys & Keys.Control) != 0) { ChangeUiScale(d); return; }
            if (h != null && h.Wheel != null) h.Wheel(d);
            else SetVolume(eng.Volume + d * 0.04f);
        }

        // ---------------- window chrome ----------------
        const int WM_NCHITTEST = 0x84, WM_HOTKEY = 0x0312;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                var sp = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
                var p = PointToClient(sp);
                int g = 6;
                if (WindowState == FormWindowState.Normal)
                {
                    bool l = p.X < g, r = p.X >= ClientSize.Width - g, t = p.Y < g, b = p.Y >= ClientSize.Height - g;
                    if (t && l) { m.Result = (IntPtr)13; return; }
                    if (t && r) { m.Result = (IntPtr)14; return; }
                    if (b && l) { m.Result = (IntPtr)16; return; }
                    if (b && r) { m.Result = (IntPtr)17; return; }
                    if (l) { m.Result = (IntPtr)10; return; }
                    if (r) { m.Result = (IntPtr)11; return; }
                    if (t) { m.Result = (IntPtr)12; return; }
                    if (b) { m.Result = (IntPtr)15; return; }
                }
                var c = ToCanvas(p);
                if (titleBar.Contains(c) && !winButtons.Contains(c))
                {
                    var h = HitAt(c);
                    if (h == null) { m.Result = (IntPtr)2; return; } // HTCAPTION
                }
                return;
            }
            if (m.Msg == 0x24) // WM_GETMINMAXINFO: maximise to the monitor's work area (keeps the taskbar), or the whole monitor in fullscreen
            {
                base.WndProc(ref m);
                try
                {
                    var scr = Screen.FromHandle(Handle);
                    var area = fullscreen ? scr.Bounds : scr.WorkingArea;
                    var mmi = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                    mmi.maxPosX = area.X - scr.Bounds.X; mmi.maxPosY = area.Y - scr.Bounds.Y;
                    mmi.maxSizeX = area.Width; mmi.maxSizeY = area.Height;
                    mmi.maxTrackX = Math.Max(mmi.maxTrackX, area.Width); mmi.maxTrackY = Math.Max(mmi.maxTrackY, area.Height);
                    Marshal.StructureToPtr(mmi, m.LParam, false);
                }
                catch { }
                return;
            }
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == 1) TogglePlay(); else if (id == 2) Next(false); else if (id == 3) Prev();
                return;
            }
            base.WndProc(ref m);
        }

        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

        [StructLayout(LayoutKind.Sequential)]
        struct MINMAXINFO { public int resX, resY, maxSizeX, maxSizeY, maxPosX, maxPosY, minTrackX, minTrackY, maxTrackX, maxTrackY; }

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, int mod, int vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        void RegisterMediaKeys()
        {
            try { RegisterHotKey(Handle, 1, 0x4000, 0xB3); RegisterHotKey(Handle, 2, 0x4000, 0xB0); RegisterHotKey(Handle, 3, 0x4000, 0xB1); } catch { }
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (WindowState == FormWindowState.Normal) { cfg.W = ClientSize.Width; cfg.H = ClientSize.Height; MarkDirty(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try
            {
                for (int i = 1; i <= 3; i++) UnregisterHotKey(Handle, i);
                if (cur != null) { cfg.LastKey = cur.Key; cfg.LastPos = eng.Position; }
                cfg.Save();
                lib.SaveCache();
                eng.Shutdown();
                try { timeEndPeriod(1); } catch { }
            }
            catch { }
            base.OnFormClosing(e);
        }

        // ---------------- icon ----------------
        static Bitmap IconBitmap(int size)
        {
            var b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int px = size / 16;
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Color.Transparent);
                // pixel vinyl: 16x16 grid
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double dx = x - 7.5, dy = y - 7.5, r = Math.Sqrt(dx * dx + dy * dy);
                        Color c;
                        if (r > 7.9) continue;
                        else if (r > 7.0) c = Color.FromArgb(10, 10, 14);
                        else if (r > 3.3) c = ((int)(r * 1.4) % 2 == 0) ? Color.FromArgb(28, 28, 36) : Color.FromArgb(18, 18, 24);
                        else if (r > 1.2) c = (dx + dy < 0) ? Color.FromArgb(255, 120, 80) : Color.FromArgb(230, 70, 120);
                        else c = Color.FromArgb(235, 235, 240);
                        if (r > 3.3 && r < 7 && Math.Abs(dx + dy + 2) < 1.2 && dx < 0) c = Color.FromArgb(120, 120, 140);
                        using (var br = new SolidBrush(c)) g.FillRectangle(br, x * px, y * px, px, px);
                    }
            }
            return b;
        }

        static Icon MakeIcon()
        {
            using (var b = IconBitmap(32)) return Icon.FromHandle(b.GetHicon());
        }

        public static void WriteIcon(string path)
        {
            int[] sizes = { 16, 32, 48, 64, 128, 256 };
            var pngs = new List<byte[]>();
            foreach (var s in sizes)
                using (var b = IconBitmap(s))
                using (var ms = new MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); pngs.Add(ms.ToArray()); }
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int off = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(off); off += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }
}
