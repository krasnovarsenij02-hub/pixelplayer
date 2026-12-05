// LAB features: settings overlay, remappable keys, mini player, zen mode, lyrics, cassette/CD/scope, spark.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PixelPlayer
{
    static class LabIcons
    {
        public static readonly string[] Gear = { " # # ", "#####", "## ##", "#####", " # # " };
        public static readonly string[] Mini = { "#####", "#   #", "# ###", "# ###", "#####" };
        public static readonly string[] Zen = { "## ##", "#   #", "     ", "#   #", "## ##" };
    }

    partial class MainForm
    {
        static readonly string[] FontNames = { "Lucida Console", "Consolas", "Courier New" };
        static readonly string[] VisNames = { "пластинка", "обложка", "руки", "кассета", "CD", "осциллограф" };
        static readonly string[] HandNames = { "кожа", "хром", "золото", "неон" };
        static readonly string[] ToneNames = { "светлая", "как на фреске", "смуглая", "тёмная" };
        static readonly string[] VinylNames = { "с картинкой", "чёрный", "цветной" };
        static readonly string[] SideNames = { "справа", "слева", "скрыт" };
        static readonly int[] XfadeSteps = { 0, 2, 4, 6, 8, 10 };

        bool settingsOpen, mini, zen, labAnim, zenMadeFull;
        int setPage, setRow, setScroll;
        string capturing;
        Rectangle normalBounds;
        FormWindowState normalState;
        readonly Fx2.BgFx bgFx = new Fx2.BgFx();
        readonly Fx2.Scope scope = new Fx2.Scope();
        List<string> devices;
        List<LrcLine> lyrics;
        string lyricsState = "";
        int lyricsToken;

        void LabTick(double dt)
        {
            labAnim = cfg.Bg != 0 || cfg.Vis == 5 || zen || settingsOpen || cfg.Crt || (cfg.Lyrics && eng.Playing);
        }

        // ---------------- actions & keys ----------------
        class ActDef { public string Id, Name; public Keys Def; public Action Run; }
        List<ActDef> acts;
        Dictionary<Keys, string> keyMap;
        int keysVer, keyMapVer = -1;

        List<ActDef> Acts()
        {
            if (acts != null) return acts;
            acts = new List<ActDef>();
            Action<string, string, Keys, Action> add = delegate(string id, string name, Keys k, Action a) { acts.Add(new ActDef { Id = id, Name = name, Def = k, Run = a }); };
            add("next", "следующий трек", Keys.N, delegate { Next(false); });
            add("prev", "предыдущий трек", Keys.P, Prev);
            add("vis", "сменить визуализацию", Keys.V, delegate { cfg.Vis = (cfg.Vis + 1) % VisNames.Length; MarkDirty(); Toast("вид: " + VisName()); });
            add("spec", "спектр", Keys.E, delegate { cfg.Spectrum = (cfg.Spectrum + 1) % 3; MarkDirty(); Toast("спектр: " + SpecName()); });
            add("hands", "стиль рук", Keys.H, delegate { cfg.HandStyle = (cfg.HandStyle + 1) % HandNames.Length; cfg.Vis = 2; MarkDirty(); Toast("руки: " + HandNames[cfg.HandStyle]); });
            add("cover", "вращение обложки", Keys.C, delegate { cfg.CoverSpin = 1 - cfg.CoverSpin; MarkDirty(); Toast("обложка: " + (cfg.CoverSpin == 0 ? "3D" : "плоско")); });
            add("eq", "пресет эквалайзера", Keys.Q, CycleEq);
            add("shuffle", "перемешивание", Keys.S, delegate { cfg.Shuffle = !cfg.Shuffle; MarkDirty(); Toast(cfg.Shuffle ? "перемешивание вкл" : "перемешивание выкл"); });
            add("repeat", "повтор", Keys.R, delegate { cfg.Repeat = (cfg.Repeat + 1) % 3; MarkDirty(); Toast("повтор: " + (cfg.Repeat == 0 ? "выкл" : cfg.Repeat == 1 ? "весь список" : "один трек")); });
            add("pixdown", "пиксель мельче", Keys.OemOpenBrackets, delegate { ChangePixel(-1); });
            add("pixup", "пиксель крупнее", Keys.OemCloseBrackets, delegate { ChangePixel(1); });
            add("volup", "громче", Keys.Oemplus, delegate { SetVolume(eng.Volume + 0.05f); });
            add("voldown", "тише", Keys.OemMinus, delegate { SetVolume(eng.Volume - 0.05f); });
            add("tab1", "вкладка «локальные»", Keys.D1, delegate { SwitchTab(0); });
            add("tab2", "вкладка «soundcloud»", Keys.D2, delegate { SwitchTab(1); });
            add("open", "добавить папку / ссылку", Keys.O, delegate { if (tab == 0) AddFolder(); else { urlActive = true; urlText = ""; } });
            add("max", "развернуть окно", Keys.F, ToggleMax);
            add("search", "поиск", Keys.OemQuestion, delegate { searchActive = true; search = ""; });
            add("settings", "настройки", Keys.F2, delegate { settingsOpen = !settingsOpen; });
            add("mini", "мини-плеер", Keys.M, ToggleMini);
            add("zen", "Zen-режим", Keys.Z, ToggleZen);
            add("lyrics", "тексты песен", Keys.L, ToggleLyrics);
            add("crt", "CRT-эффект", Keys.K, delegate { cfg.Crt = !cfg.Crt; MarkDirty(); Toast("CRT: " + (cfg.Crt ? "вкл" : "выкл")); });
            add("palette", "палитра", Keys.Y, delegate { cfg.Palette = (cfg.Palette + 1) % Fx2.PaletteNames.Length; MarkDirty(); Toast("палитра: " + Fx2.PaletteNames[cfg.Palette]); });
            add("bg", "фон", Keys.B, delegate { cfg.Bg = (cfg.Bg + 1) % Fx2.BgNames.Length; MarkDirty(); Toast("фон: " + Fx2.BgNames[cfg.Bg]); });
            add("font", "шрифт", Keys.None, CycleFont);
            return acts;
        }

        Keys KeyFor(ActDef a) { int v; return cfg.Keys.TryGetValue(a.Id, out v) ? (Keys)v : a.Def; }

        Dictionary<Keys, string> KeyMap()
        {
            if (keyMap != null && keyMapVer == keysVer) return keyMap;
            keyMap = new Dictionary<Keys, string>();
            foreach (var a in Acts()) { var k = KeyFor(a); if (k != Keys.None && !keyMap.ContainsKey(k)) keyMap[k] = a.Id; }
            keyMapVer = keysVer;
            return keyMap;
        }

        void RunAction(string id) { foreach (var a in Acts()) if (a.Id == id) { a.Run(); return; } }

        static string KeyName(Keys k)
        {
            switch (k)
            {
                case Keys.None: return "—";
                case Keys.OemOpenBrackets: return "[";
                case Keys.OemCloseBrackets: return "]";
                case Keys.Oemplus: return "+";
                case Keys.OemMinus: return "-";
                case Keys.OemQuestion: return "/";
                case Keys.OemPeriod: return ".";
                case Keys.Oemcomma: return ",";
                case Keys.OemSemicolon: return ";";
                case Keys.OemQuotes: return "'";
                case Keys.Oemtilde: return "`";
            }
            if (k >= Keys.D0 && k <= Keys.D9) return ((int)(k - Keys.D0)).ToString();
            return k.ToString();
        }

        /// <summary>Settings navigation and key capture get the first look at every key.</summary>
        bool LabKey(Keys k, bool ctrl, bool shift)
        {
            if (capturing != null)
            {
                if (k == Keys.Escape) { capturing = null; return true; }
                if (k == Keys.ShiftKey || k == Keys.ControlKey || k == Keys.Menu) return true;
                Keys nk = k == Keys.Back ? Keys.None : k;
                if (nk != Keys.None)
                    foreach (var a in Acts()) if (a.Id != capturing && KeyFor(a) == nk) cfg.Keys[a.Id] = (int)Keys.None;
                cfg.Keys[capturing] = (int)nk;
                capturing = null; keysVer++; MarkDirty();
                return true;
            }
            if (settingsOpen)
            {
                var opts = PageOpts(setPage);
                switch (k)
                {
                    case Keys.Escape: settingsOpen = false; return true;
                    case Keys.Tab: setPage = (setPage + (shift ? 3 : 1)) % 4; setRow = 0; setScroll = 0; return true;
                    case Keys.Up: setRow = Math.Max(0, setRow - 1); return true;
                    case Keys.Down: setRow = Math.Min(opts.Count - 1, setRow + 1); return true;
                    case Keys.Left: if (setRow < opts.Count && opts[setRow].Change != null) opts[setRow].Change(-1); return true;
                    case Keys.Right: if (setRow < opts.Count && opts[setRow].Change != null) opts[setRow].Change(1); return true;
                    case Keys.Enter: case Keys.Space: if (setRow < opts.Count && opts[setRow].Change != null) opts[setRow].Change(1); return true;
                }
                return false;
            }
            if (k == Keys.Escape && zen) { ToggleZen(); return true; }
            if (k == Keys.Escape && mini) { ToggleMini(); return true; }
            return false;
        }

        // ---------------- toggles ----------------
        void ToggleMini()
        {
            settingsOpen = false;
            if (!mini)
            {
                if (zen) ToggleZen();
                normalState = WindowState;
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                normalBounds = Bounds;
                mini = true;
                MinimumSize = new Size(320, 110);
                TopMost = true;
                ClientSize = new Size(560, 160);
            }
            else
            {
                // restore the big window first, then switch the layout (the full UI never draws into the tiny window)
                TopMost = false;
                MinimumSize = new Size(820, 520);
                Bounds = normalBounds;
                mini = false;
                if (normalState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
            }
        }

        void ToggleZen()
        {
            settingsOpen = false;
            if (mini) ToggleMini();
            zen = !zen;
            if (zen && !fullscreen) { zenMadeFull = true; ToggleFullscreen(); }
            else if (!zen && zenMadeFull) { zenMadeFull = false; if (fullscreen) ToggleFullscreen(); }
            Toast(zen ? "Zen-режим · Z или Esc — выйти" : "обычный режим");
        }

        void ToggleLyrics()
        {
            cfg.Lyrics = !cfg.Lyrics; MarkDirty();
            Toast("тексты песен: " + (cfg.Lyrics ? "вкл" : "выкл"));
            if (cfg.Lyrics && cur != null) LoadLyrics(cur);
        }

        void CycleFont()
        {
            cfg.FontIdx = (cfg.FontIdx + 1) % FontNames.Length; MarkDirty();
            InitDraw();
            Toast("шрифт: " + FontNames[cfg.FontIdx]);
        }

        void LoadLyrics(Track t)
        {
            int token = ++lyricsToken;
            lyrics = null;
            if (!cfg.Lyrics || t == null) { lyricsState = ""; return; }
            lyricsState = "ищу текст…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                var l = LyricsSvc.Fetch(t);
                SafeInvoke(delegate
                {
                    if (token != lyricsToken) return;
                    lyrics = l.Count > 0 ? l : null;
                    lyricsState = l.Count > 0 ? "" : "текст не найден";
                });
            });
        }

        // ---------------- settings model ----------------
        class Opt { public string Name; public Func<string> Val; public Action<int> Change; }

        static int Wrap(int v, int d, int n) { return ((v + d) % n + n) % n; }

        List<Opt> PageOpts(int page)
        {
            var l = new List<Opt>();
            Action<string, Func<string>, Action<int>> o = delegate(string n, Func<string> v, Action<int> c) { l.Add(new Opt { Name = n, Val = v, Change = c }); };
            Func<bool, string> on = delegate(bool b) { return b ? "вкл" : "выкл"; };
            if (page == 0)
            {
                o("палитра", delegate { return Fx2.PaletteNames[cfg.Palette]; }, delegate(int d) { cfg.Palette = Wrap(cfg.Palette, d, Fx2.PaletteNames.Length); MarkDirty(); });
                o("CRT-эффект", delegate { return on(cfg.Crt); }, delegate(int d) { cfg.Crt = !cfg.Crt; MarkDirty(); });
                o("шрифт", delegate { return FontNames[cfg.FontIdx]; }, delegate(int d) { cfg.FontIdx = Wrap(cfg.FontIdx, d, FontNames.Length); InitDraw(); MarkDirty(); });
                o("фон визуала", delegate { return Fx2.BgNames[cfg.Bg]; }, delegate(int d) { cfg.Bg = Wrap(cfg.Bg, d, Fx2.BgNames.Length); MarkDirty(); });
                o("картинка / GIF для фона", delegate { return string.IsNullOrEmpty(cfg.BgImage) ? "[ выбрать… ]" : "[ " + Path.GetFileName(cfg.BgImage) + " ]"; }, delegate(int d) { PickBgImage(); });
                o("список треков", delegate { return SideNames[cfg.ListSide]; }, delegate(int d) { cfg.ListSide = Wrap(cfg.ListSide, d, 3); MarkDirty(); });
                o("панель плейлистов SC", delegate { return cfg.ScPanelHidden ? "скрыта" : "показана"; }, delegate(int d) { cfg.ScPanelHidden = !cfg.ScPanelHidden; MarkDirty(); });
                o("масштаб интерфейса", delegate { return cfg.UiScale == 0 ? "авто" : cfg.UiScale + "x"; }, delegate(int d) { cfg.UiScale = Wrap(cfg.UiScale, d, 5); MarkDirty(); });
                o("размер пикселя", delegate { return cfg.ArtPx.ToString(); }, delegate(int d) { cfg.ArtPx = Math.Max(1, Math.Min(4, cfg.ArtPx + d)); MarkDirty(); });
                o("мини-плеер", delegate { return "[ открыть ]"; }, delegate(int d) { ToggleMini(); });
                o("Zen-режим", delegate { return "[ открыть ]"; }, delegate(int d) { ToggleZen(); });
            }
            else if (page == 1)
            {
                o("визуализация", VisName, delegate(int d) { cfg.Vis = Wrap(cfg.Vis, d, VisNames.Length); MarkDirty(); });
                o("спектр", SpecName, delegate(int d) { cfg.Spectrum = Wrap(cfg.Spectrum, d, 3); MarkDirty(); });
                o("винил", delegate { return VinylNames[cfg.VinylStyle]; }, delegate(int d) { cfg.VinylStyle = Wrap(cfg.VinylStyle, d, 3); MarkDirty(); });
                o("скорость пластинки", delegate { return cfg.Rpm45 ? "45 об/мин" : "33 об/мин"; }, delegate(int d) { cfg.Rpm45 = !cfg.Rpm45; MarkDirty(); });
                o("тонарм", delegate { return on(cfg.Tonearm); }, delegate(int d) { cfg.Tonearm = !cfg.Tonearm; MarkDirty(); });
                o("обложка", delegate { return cfg.CoverSpin == 0 ? "3D-вращение" : "плоское вращение"; }, delegate(int d) { cfg.CoverSpin = 1 - cfg.CoverSpin; MarkDirty(); });
                o("руки", delegate { return HandNames[cfg.HandStyle]; }, delegate(int d) { cfg.HandStyle = Wrap(cfg.HandStyle, d, HandNames.Length); MarkDirty(); });
                o("тон кожи", delegate { return ToneNames[cfg.SkinTone]; }, delegate(int d) { cfg.SkinTone = Wrap(cfg.SkinTone, d, ToneNames.Length); MarkDirty(); });
                o("искра между пальцами", delegate { return on(cfg.Spark); }, delegate(int d) { cfg.Spark = !cfg.Spark; MarkDirty(); });
                o("тексты песен", delegate { return on(cfg.Lyrics); }, delegate(int d) { ToggleLyrics(); });
            }
            else if (page == 2)
            {
                o("эквалайзер", delegate { return AudioEngine.EqNames[cfg.Eq]; }, delegate(int d) { cfg.Eq = Wrap(cfg.Eq, d, AudioEngine.EqNames.Length); ApplyAudioSettings(); MarkDirty(); });
                o("кроссфейд", delegate { return cfg.Crossfade == 0 ? "выкл" : cfg.Crossfade + " с"; }, delegate(int d)
                {
                    int i = Array.IndexOf(XfadeSteps, cfg.Crossfade); if (i < 0) i = 0;
                    cfg.Crossfade = XfadeSteps[Wrap(i, d, XfadeSteps.Length)]; MarkDirty();
                });
                o("выравнивание громкости", delegate { return on(cfg.Normalize); }, delegate(int d) { cfg.Normalize = !cfg.Normalize; ApplyAudioSettings(); MarkDirty(); });
                o("устройство вывода", delegate
                {
                    if (devices == null) devices = AudioEngine.Devices();
                    return cfg.Device < 0 || cfg.Device >= devices.Count ? "системное" : devices[cfg.Device];
                }, delegate(int d)
                {
                    if (devices == null) devices = AudioEngine.Devices();
                    cfg.Device = Wrap(cfg.Device + 1, d, devices.Count + 1) - 1; ApplyAudioSettings(); MarkDirty();
                });
                o("сбросить «мой» эквалайзер", delegate { return "[ сброс ]"; }, delegate(int d) { cfg.EqMine = new double[10]; if (cfg.Eq == 6) ApplyAudioSettings(); MarkDirty(); });
            }
            else
            {
                foreach (var a in Acts())
                {
                    var aa = a;
                    o(a.Name, delegate { return capturing == aa.Id ? "нажми клавишу…" : KeyName(KeyFor(aa)); }, delegate(int d) { capturing = aa.Id; });
                }
                o("вернуть клавиши по умолчанию", delegate { return "[ сброс ]"; }, delegate(int d) { cfg.Keys.Clear(); keysVer++; MarkDirty(); });
            }
            return l;
        }

        void PickBgImage()
        {
            using (var d = new OpenFileDialog())
            {
                d.Filter = "Картинки и GIF|*.png;*.jpg;*.jpeg;*.gif;*.bmp|Все файлы|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) { cfg.BgImage = d.FileName; cfg.Bg = 5; MarkDirty(); }
            }
        }

        // ---------------- settings overlay ----------------
        static readonly string[] PageNames = { "вид", "визуал", "звук", "клавиши" };

        void DrawSettings(int W, int H)
        {
            cv.FillBlend(0, 0, W, H, Col.Rgb(0, 0, 0), 0.6);
            var blocker = new Hit { R = new Rectangle(0, 0, W, H), Click = delegate { settingsOpen = false; capturing = null; } };
            hits.Add(blocker);
            int pw = Math.Min(W - 24, 470), ph = Math.Min(H - 24, setPage == 2 ? 330 : 300);
            int px = (W - pw) / 2, py = (H - ph) / 2;
            cv.Box(px, py, pw, ph, Col.Rgb(16, 16, 21), ACC);
            hits.Add(new Hit { R = new Rectangle(px, py, pw, ph), Click = delegate { }, Wheel = delegate(int d) { setScroll = Math.Max(0, setScroll - d * 2); } });
            Txt("НАСТРОЙКИ", px + 8, py + 4, TXT);
            var cr = new Rectangle(px + pw - 16, py + 2, 14, 12);
            cv.Icon(Icons.Close, cr.X + 5, cr.Y + 4, Hover(cr) ? TXT : DIM, DIM);
            AddHit(cr.X, cr.Y, cr.Width, cr.Height, delegate { settingsOpen = false; });

            int tx = px + 8, ty = py + 18;
            for (int i = 0; i < PageNames.Length; i++)
            {
                int pi = i;
                tx += Tab(tx, ty, PageNames[i], setPage == i, delegate { setPage = pi; setRow = 0; setScroll = 0; capturing = null; }) + 12;
            }
            cv.Fill(px + 1, ty + 14, pw - 2, 1, LINE);

            var opts = PageOpts(setPage);
            int rowsTop = ty + 19, eqH = setPage == 2 ? 92 : 0;
            int rows = Math.Max(1, (py + ph - 16 - eqH - rowsTop) / LH);
            setRow = Math.Max(0, Math.Min(setRow, opts.Count - 1));
            if (setRow < setScroll) setScroll = setRow;
            if (setRow >= setScroll + rows) setScroll = setRow - rows + 1;
            setScroll = Math.Max(0, Math.Min(setScroll, Math.Max(0, opts.Count - rows)));
            int vx = px + pw / 2 + 10, vw = pw / 2 - 22;
            for (int i = 0; i < rows && setScroll + i < opts.Count; i++)
            {
                int idx = setScroll + i;
                var op = opts[idx];
                int ry = rowsTop + i * LH;
                var rr = new Rectangle(px + 4, ry, pw - 8, LH);
                bool sel = idx == setRow, hv = Hover(rr);
                if (sel) cv.Fill(rr.X, rr.Y, rr.Width, rr.Height, SELBG); else if (hv) cv.Fill(rr.X, rr.Y, rr.Width, rr.Height, Col.Rgb(22, 22, 28));
                Txt(op.Name, px + 10, ry + 1, sel ? TXT : Col.Rgb(176, 176, 186), pw / 2 - 12);
                string val = op.Val();
                bool button = val.StartsWith("[");
                if (button) Txt(val, vx + vw / 2, ry + 1, sel || hv ? ACC : DIM, vw, 1);
                else
                {
                    Txt("<", vx, ry + 1, hv ? TXT : FAINT);
                    Txt(">", vx + vw - (int)charW, ry + 1, hv ? TXT : FAINT);
                    Txt(val, vx + vw / 2, ry + 1, capturing != null && val.EndsWith("…") ? ACC : TXT, vw - 2 * (int)charW - 4, 1);
                }
                int id2 = idx; var oo = op;
                var left = new Hit { R = new Rectangle(rr.X, rr.Y, vx + vw / 2 - rr.X, rr.Height), Click = delegate { setRow = id2; if (oo.Change != null) oo.Change(button ? 1 : -1); } };
                var right = new Hit { R = new Rectangle(vx + vw / 2, rr.Y, rr.Right - (vx + vw / 2), rr.Height), Click = delegate { setRow = id2; if (oo.Change != null) oo.Change(1); } };
                left.Wheel = right.Wheel = delegate(int d) { setRow = id2; if (oo.Change != null) oo.Change(d > 0 ? 1 : -1); };
                hits.Add(left); hits.Add(right);
            }
            if (opts.Count > rows)
            {
                int th = Math.Max(6, rows * LH * rows / opts.Count), tyy = rowsTop + (int)((rows * LH - th) * (setScroll / (double)Math.Max(1, opts.Count - rows)));
                cv.Fill(px + pw - 4, tyy, 2, th, DIM);
            }
            if (setPage == 2) DrawEqSliders(px + 12, py + ph - 16 - eqH + 4, pw - 24, eqH - 8);
            Txt("↑↓ выбрать · ←→ изменить · Tab раздел · Esc закрыть", px + pw / 2, py + ph - 13, FAINT, pw - 12, 1);
        }

        void DrawEqSliders(int x, int y, int w, int h)
        {
            var g = cfg.EqGains;
            int n = 10, colW = w / n, top = y + 10, hh = h - 22, mid = top + hh / 2;
            cv.Fill(x, mid, w, 1, LINE);
            string[] lbl = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
            for (int i = 0; i < n; i++)
            {
                int cx = x + i * colW + colW / 2;
                cv.Fill(cx, top, 1, hh, FAINT);
                int ky = mid - (int)(g[i] / 12.0 * (hh / 2));
                int fy = Math.Min(ky, mid), fh = Math.Abs(ky - mid);
                cv.Fill(cx - 1, fy, 3, fh, Col.Mul(ACC, 0.7));
                var r = new Rectangle(cx - colW / 2 + 1, top - 2, colW - 2, hh + 4);
                cv.Fill(cx - 3, ky - 1, 7, 3, Hover(r) ? TXT : ACC);
                Txt(lbl[i], cx, top + hh + 2, DIM, 0, 1);
                if (Hover(r)) Txt((g[i] > 0 ? "+" : "") + g[i].ToString("0") + " дБ", cx, y - 2, TXT, 0, 1);
                int band = i, t0 = top, h0 = hh, m0 = mid;
                var hit = new Hit { R = r, Id = "eq" + i };
                hit.Drag = delegate(int px, int py)
                {
                    double v = Math.Max(-12, Math.Min(12, Math.Round((m0 - py) / (h0 / 2.0) * 12)));
                    if (cfg.Eq != 6) { cfg.EqMine = (double[])cfg.EqGains.Clone(); cfg.Eq = 6; }
                    cfg.EqMine[band] = v; ApplyAudioSettings(); MarkDirty();
                };
                hit.Wheel = delegate(int d)
                {
                    if (cfg.Eq != 6) { cfg.EqMine = (double[])cfg.EqGains.Clone(); cfg.Eq = 6; }
                    cfg.EqMine[band] = Math.Max(-12, Math.Min(12, cfg.EqMine[band] + d)); ApplyAudioSettings(); MarkDirty();
                };
                hits.Add(hit);
            }
        }

        // ---------------- mini player ----------------
        void DrawMini(int W, int H)
        {
            titleBar = new Rectangle(0, 0, W, H); winButtons = Rectangle.Empty;
            cv.Box(0, 0, W, H, Col.Rgb(14, 14, 18), ACC);
            int s = H - 8, k = 1;
            int R = s - s % 2;
            // the picture itself is painted at full screen resolution in PaintMiniHd (no big pixels in the widget)
            hdR = R; hdMode = cfg.Vis == 1 || cfg.Vis == 2 ? 1 : cfg.Vis == 4 ? 2 : 0;
            if (Program.SnapshotMode)
            {
                if (hdMode == 1) cv.Blit(Fx.CoverFlat(art, R, coverAngle * 0.7), R, R, 4, 4, k);
                else if (hdMode == 2) cv.Blit(Fx2.Cd(art, R, discAngle), R, R, 4, 4, k);
                else cv.Blit(Fx.Disc(art, R, discAngle, spec.Bass), R, R, 4, 4, k);
            }
            int tx = s + 12, tw = W - tx - 20;
            Txt(cur != null ? cur.Title : "ничего не играет", tx, 5, TXT, tw);
            Txt(cur != null ? cur.Artist ?? "" : "", tx, 5 + LH, DIM, tw);
            double dur = eng.Duration > 0 ? eng.Duration : (cur != null ? cur.Duration : 0), pos = eng.Current != null ? eng.Position : 0;
            int by = 5 + LH * 2 + 4;
            cv.Fill(tx, by, tw, 1, FAINT);
            cv.Fill(tx, by, dur > 0 ? (int)(tw * Math.Min(1, pos / dur)) : 0, 1, ACC);
            var ph = new Hit { R = new Rectangle(tx, by - 3, tw, 7), Id = "seek" };
            int txx = tx, tww = tw; double durr = dur;
            ph.Drag = delegate(int px, int py) { if (durr > 0) pendingSeek = Math.Max(0, Math.Min(1, (px - txx) / (double)tww)) * durr; };
            hits.Add(ph);
            int iy = by + 7, cx = tx + tw / 2;
            IconButton(cx - 24, iy, Icons.Prev, Prev, false, "prev");
            cv.Icon(eng.Playing ? Icons.PauseBig : Icons.PlayBig, cx - 3, iy, TXT, TXT);
            AddHit(cx - 8, iy - 3, 17, 13, TogglePlay);
            IconButton(cx + 16, iy, Icons.Next, delegate { Next(false); }, false, "next");
            var er = new Rectangle(W - 16, 2, 14, 12);
            cv.Icon(LabIcons.Mini, er.X + 5, er.Y + 4, Hover(er) ? TXT : DIM, DIM);
            AddHit(er.X, er.Y, er.Width, er.Height, ToggleMini);
            var xr = new Rectangle(W - 16, H - 14, 14, 12);
            cv.Icon(Icons.Close, xr.X + 5, xr.Y + 4, Hover(xr) ? TXT : FAINT, FAINT);
            AddHit(xr.X, xr.Y, xr.Width, xr.Height, Close);
        }

        // ---------------- smooth glow rings ----------------
        class HdRing { public int Cx, Cy; public Rectangle Box; public double R0, R1, A; public int C; public int[] Snap, Ringed; }
        readonly List<HdRing> hdRings = new List<HdRing>();

        bool HdOk { get { return !Program.SnapshotMode && cfg.Palette == 0 && !cfg.Crt && !settingsOpen && !mini; } }

        /// <summary>Glow ring around a disc/cover. Painted later at full screen resolution (smooth edge); the canvas
        /// pixels under it are remembered so the ring only shows where nothing was drawn on top of it.</summary>
        void Ring(int cx, int cy, double r0, double r1, int c, double a)
        {
            if (!HdOk) { cv.RingBlend(cx, cy, r0, r1, c, a); return; }
            int R = (int)Math.Ceiling(r1) + 1;
            var box = Rectangle.Intersect(new Rectangle(cx - R, cy - R, 2 * R + 1, 2 * R + 1), cv.ClipRect);
            if (box.Width <= 0 || box.Height <= 0) return;
            var snap = new int[box.Width * box.Height];
            for (int y = 0; y < box.Height; y++) Array.Copy(cv.P, (box.Y + y) * cv.W + box.X, snap, y * box.Width, box.Width);
            // the pixel ring still goes on the canvas (so a frame never shows without glow), the smooth one replaces it
            cv.RingBlend(cx, cy, r0, r1, c, a);
            var ringed = new int[snap.Length];
            for (int y = 0; y < box.Height; y++) Array.Copy(cv.P, (box.Y + y) * cv.W + box.X, ringed, y * box.Width, box.Width);
            hdRings.Add(new HdRing { Cx = cx, Cy = cy, Box = box, R0 = r0, R1 = r1, A = a, C = c, Snap = snap, Ringed = ringed });
        }

        // ---------------- smooth (full-resolution) sprites ----------------
        class HdSprite { public int X, Y, LW, LH, K, HW, HH; public Rectangle Box; public int[] Hi, Under, Drawn; }
        readonly List<HdSprite> hdSprites = new List<HdSprite>();
        int[] lowScratch, hdBufAll;
        const int HdCap = 560;
        static int Sq(int w) { return w; }

        /// <summary>Draws a visual both ways: a pixel version on the canvas and, when possible, a full-resolution
        /// version that PaintHd puts on screen where nothing was drawn over it afterwards.</summary>
        void BlitHd(int lw, int lh, int x, int y, int k, Func<int, int[]> render, Func<int, int> heightOf)
        {
            if (!HdOk) { cv.Blit(render(lw), lw, lh, x, y, k); return; }
            int s = uiScale, bw = lw * k * s;
            int hw = Math.Max(lw, Math.Min(bw, HdCap)), hh = heightOf(hw);
            int[] hi = render(hw);
            if (lowScratch == null || lowScratch.Length < lw * lh) lowScratch = new int[lw * lh];
            for (int yy = 0; yy < lh; yy++)
            {
                int sy = Math.Min(hh - 1, (int)((yy + 0.5) * hh / lh));
                for (int xx = 0; xx < lw; xx++) lowScratch[yy * lw + xx] = hi[sy * hw + Math.Min(hw - 1, (int)((xx + 0.5) * hw / lw))];
            }
            var box = Rectangle.Intersect(new Rectangle(x, y, lw * k, lh * k), cv.ClipRect);
            if (box.Width <= 0 || box.Height <= 0) return;
            var under = Grab(box);
            cv.Blit(lowScratch, lw, lh, x, y, k);
            hdSprites.Add(new HdSprite { X = x, Y = y, LW = lw, LH = lh, K = k, HW = hw, HH = hh, Box = box, Hi = hi, Under = under, Drawn = Grab(box) });
        }

        int[] Grab(Rectangle box)
        {
            var a = new int[box.Width * box.Height];
            for (int y = 0; y < box.Height; y++) Array.Copy(cv.P, (box.Y + y) * cv.W + box.X, a, y * box.Width, box.Width);
            return a;
        }

        static int Mix(int a, int b, int w) // w 0..256 of b
        {
            int iw = 256 - w;
            return unchecked((int)0xFF000000) | (((((a >> 16) & 255) * iw + ((b >> 16) & 255) * w) >> 8) << 16)
                 | (((((a >> 8) & 255) * iw + ((b >> 8) & 255) * w) >> 8) << 8) | (((a & 255) * iw + (b & 255) * w) >> 8);
        }

        void PaintHd(IntPtr hdc)
        {
            if (hdRings.Count == 0 && hdSprites.Count == 0) return;
            int s = uiScale;
            Rectangle u = Rectangle.Empty;
            foreach (var r in hdRings) u = u.IsEmpty ? r.Box : Rectangle.Union(u, r.Box);
            foreach (var p in hdSprites) u = u.IsEmpty ? p.Box : Rectangle.Union(u, p.Box);
            int bw = u.Width * s, bh = u.Height * s;
            if (hdBufAll == null || hdBufAll.Length < bw * bh) hdBufAll = new int[bw * bh];
            for (int sy = 0; sy < bh; sy++)
            {
                int row = (u.Y + sy / s) * cv.W + u.X, o = sy * bw;
                for (int sx = 0; sx < bw; sx++) hdBufAll[o + sx] = cv.P[row + sx / s];
            }
            foreach (var r in hdRings)
            {
                double ccx = r.Cx + 0.5, ccy = r.Cy + 0.5, span = Math.Max(1e-6, r.R1 - r.R0);
                for (int sy = r.Box.Y * s; sy < r.Box.Bottom * s; sy++)
                {
                    int y = sy / s;
                    double py = (sy + 0.5) / s - ccy;
                    for (int sx = r.Box.X * s; sx < r.Box.Right * s; sx++)
                    {
                        int x = sx / s, li = (y - r.Box.Y) * r.Box.Width + (x - r.Box.X);
                        if (cv.P[y * cv.W + x] != r.Ringed[li]) continue;
                        double px = (sx + 0.5) / s - ccx, d = Math.Sqrt(px * px + py * py);
                        int val = r.Snap[li];
                        if (d >= r.R0 && d <= r.R1)
                        {
                            double t = 1 - (d - r.R0) / span, inner = Math.Min(1, (d - r.R0) * s * 0.5 + 0.35);
                            val = Mix(val, r.C, (int)(256 * r.A * t * t * inner));
                        }
                        hdBufAll[(sy - u.Y * s) * bw + (sx - u.X * s)] = val;
                    }
                }
            }
            foreach (var p in hdSprites)
            {
                double fx = p.HW / (double)(p.LW * p.K * s), fy = p.HH / (double)(p.LH * p.K * s);
                for (int sy = p.Box.Y * s; sy < p.Box.Bottom * s; sy++)
                {
                    int y = sy / s, v = Math.Min(p.HH - 1, (int)((sy - p.Y * s + 0.5) * fy));
                    for (int sx = p.Box.X * s; sx < p.Box.Right * s; sx++)
                    {
                        int x = sx / s, li = (y - p.Box.Y) * p.Box.Width + (x - p.Box.X);
                        if (cv.P[y * cv.W + x] != p.Drawn[li]) continue;
                        int hp = p.Hi[v * p.HW + Math.Min(p.HW - 1, (int)((sx - p.X * s + 0.5) * fx))];
                        int a = (hp >> 24) & 255, bi = (sy - u.Y * s) * bw + (sx - u.X * s);
                        int baseC = p.Under[li];
                        hdBufAll[bi] = a == 255 ? hp : a == 0 ? baseC : Mix(baseC, hp, a);
                    }
                }
            }
            var bih = new BITMAPINFOHEADER { biSize = 40, biWidth = bw, biHeight = -bh, biPlanes = 1, biBitCount = 32 };
            StretchDIBits(hdc, u.X * s, u.Y * s, bw, bh, 0, 0, bw, bh, hdBufAll, ref bih, 0, 0x00CC0020);
        }
        int hdR, hdMode;
        int[] hdBuf;

        /// <summary>Mini player: draws the disc / cover / CD at screen resolution on top of the scaled canvas.</summary>
        void PaintMiniHd(IntPtr hdc)
        {
            if (hdR <= 0 || art == null) return;
            int s = uiScale, R2 = hdR * s;
            int[] spr = hdMode == 1 ? Fx.CoverFlat(art, R2, coverAngle * 0.7) : hdMode == 2 ? Fx2.Cd(art, R2, discAngle) : Fx.Disc(art, R2, discAngle, spec.Bass);
            if (hdBuf == null || hdBuf.Length != R2 * R2) hdBuf = new int[R2 * R2];
            for (int y = 0; y < R2; y++)
            {
                int row = (4 + y / s) * cv.W + 4;
                for (int x = 0; x < R2; x++)
                {
                    int c = spr[y * R2 + x], a = (c >> 24) & 255, under = cv.P[row + x / s];
                    hdBuf[y * R2 + x] = a == 255 ? c : a == 0 ? under : Col.Lerp(under, c, a / 255.0);
                }
            }
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = R2, biHeight = -R2, biPlanes = 1, biBitCount = 32 };
            StretchDIBits(hdc, 4 * s, 4 * s, R2, R2, 0, 0, R2, R2, hdBuf, ref bi, 0, 0x00CC0020);
        }

        // ---------------- zen ----------------
        void DrawZen(int W, int H)
        {
            titleBar = Rectangle.Empty; winButtons = Rectangle.Empty;
            int bottom = 52;
            DrawVisual(0, 0, W, H - bottom);
            if (cfg.Lyrics) DrawLyrics(0, 0, W, H - bottom, true);
            int y = H - bottom + 2;
            if (cfg.Spectrum != 0) DrawBars(8, y, W - 16, 14);
            Txt(cur != null ? cur.Title : "", W / 2, y + 16, TXT, W - 20, 1, 2);
            Txt(cur != null ? cur.Artist ?? "" : "", W / 2, y + 40, DIM, W - 20, 1);
            double dur = eng.Duration > 0 ? eng.Duration : 0, pos = eng.Current != null ? eng.Position : 0;
            cv.Fill(0, H - 1, dur > 0 ? (int)(W * Math.Min(1, pos / dur)) : 0, 1, ACC);
            var zr = new Rectangle(W - 18, 2, 16, 12);
            cv.Icon(LabIcons.Zen, zr.X + 5, zr.Y + 4, Hover(zr) ? TXT : FAINT, FAINT);
            AddHit(zr.X, zr.Y, zr.Width, zr.Height, ToggleZen);
            AddHit(0, 16, W, H - bottom - 16, null).Dbl = TogglePlay;
        }

        // ---------------- lyrics ----------------
        void DrawLyrics(int x, int y, int w, int h, bool big)
        {
            int sc = big ? 2 : 1, lh = (LH + 2) * sc;
            if (lyrics == null)
            {
                if (lyricsState.Length > 0) Txt(lyricsState, x + w / 2, y + h - LH - 4, FAINT, w - 8, 1);
                return;
            }
            double pos = eng.Position + 0.15;
            int i = -1;
            for (int j = 0; j < lyrics.Count; j++) if (lyrics[j].T <= pos) i = j; else break;
            int bandH = lh * 4 + 8, by = y + h - bandH - 4;
            cv.FillBlend(x + 1, by, w - 2, bandH, Col.Rgb(0, 0, 0), 0.55);
            for (int d = -1; d <= 2; d++)
            {
                int j = i + d;
                if (j < 0 || j >= lyrics.Count) continue;
                string s = lyrics[j].S;
                if (s.Length == 0) s = "♪";
                int ly = by + 4 + (d + 1) * lh;
                if (d != 0) { Txt(s, x + w / 2, ly, d < 0 ? FAINT : DIM, w - 12, 1, sc); continue; }
                // karaoke sweep across the current line
                double t0 = lyrics[j].T, t1 = j + 1 < lyrics.Count ? lyrics[j + 1].T : t0 + 4;
                double p = Math.Max(0, Math.Min(1, (pos - t0) / Math.Max(0.3, t1 - t0)));
                int maxChars = (int)((w - 12) / (charW * sc));
                if (s.Length > maxChars) s = s.Substring(0, Math.Max(1, maxChars - 1)) + "…";
                int cut = (int)Math.Round(s.Length * p);
                int full = TextW(s) * sc, x0 = x + w / 2 - full / 2;
                if (cut > 0) Txt(s.Substring(0, cut), x0, ly, ACC, 0, 0, sc);
                if (cut < s.Length) Txt(s.Substring(cut), x0 + (int)Math.Round(cut * charW) * sc, ly, TXT, 0, 0, sc);
            }
        }

        // ---------------- new visual modes ----------------
        void DrawCassette(int x, int y, int w, int h, int k, double bass)
        {
            int cw = Math.Max(40, (int)(Math.Min(w * 0.86, h * 0.86 * 1.6) / k)), ch = (int)(cw / 1.6);
            double dur = eng.Duration > 0 ? eng.Duration : 0, pos = eng.Current != null ? eng.Position : 0;
            Rectangle stripe;
            var px = Fx2.Cassette(art, cw, ch, discAngle * 2.2, dur > 0 ? Math.Min(1, pos / dur) : 0, ACC, out stripe);
            int ox = x + (w - cw * k) / 2, oy = y + (h - ch * k) / 2 - (int)Math.Round(bass * 2) * k;
            cv.Blit(px, cw, ch, ox, oy, k);
            if (cur != null) Txt(cur.Title, ox + stripe.X * k + 3, oy + stripe.Y * k + Math.Max(0, (stripe.Height * k - 11) / 2), Col.Rgb(16, 16, 20), stripe.Width * k - 6);
        }

        void DrawCd(int x, int y, int w, int h, int k, double bass)
        {
            int D = (int)Math.Min(w * 0.80, h * 0.88);
            int R = Math.Max(16, D / k); R -= R % 2; D = R * k;
            int cx = x + w / 2, cy = y + h / 2;
            Ring(cx, cy, D / 2.0 - 1, D / 2.0 + 3 + bass * 10, ACC, 0.18 + bass * 0.45);
            if (cfg.Spectrum == 2) DrawRing(cx, cy, D / 2.0 + 4, Math.Min(w, h) * 0.10);
            cv.Blit(Fx2.Cd(art, R, discAngle * 1.6), R, R, cx - D / 2, cy - D / 2, k);
        }

        void DrawScope(int x, int y, int w, int h, int k)
        {
            scope.Draw(cv, eng, x + 2, y + 2, w - 4, h - 4, k, ACC);
        }

        readonly Random sparkRnd = new Random();

        void DrawSpark(int lx, int ly, int lcx, int lcy, int rx, int ry, int rcx, int k, double bass)
        {
            if (bass < 0.32) return;
            double a = Math.Min(1, (bass - 0.32) / 0.5);
            int hot = Col.Lerp(ACC, Col.Rgb(255, 255, 255), 0.65);
            Bolt(lx, ly, lcx, lcy, k, hot, a);
            Bolt(rx, ry, rcx, lcy, k, hot, a);
        }

        void Bolt(int x0, int y0, int x1, int y1, int k, int c, double a)
        {
            int segs = 6, px = x0, py = y0;
            for (int i = 1; i <= segs; i++)
            {
                int nx = x0 + (x1 - x0) * i / segs, ny = y0 + (y1 - y0) * i / segs;
                if (i < segs) ny += sparkRnd.Next(-3, 4) * k;
                if (a > 0.5) cv.Line(px, py, nx, ny, Col.Mul(c, 0.6), k + 1);
                cv.Line(px, py, nx, ny, c, Math.Max(1, k / 2));
                px = nx; py = ny;
            }
        }
    }
}
