// All drawing: the whole UI is rendered into a low-resolution pixel canvas and scaled up with
// nearest-neighbour, so every line, glyph and visual is made of crisp square pixels.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Windows.Forms;

namespace PixelPlayer
{
    partial class MainForm
    {
        int uiScale = 2;
        readonly Canvas cv = new Canvas();
        Bitmap bmp, bigTmp;
        Font font;
        float charW = 6.6f;
        const int LH = 12;
        double pendingSeek = -1;
        int lastSpecCount = 40;

        struct TextCmd { public string S; public int X, Y, C, Scale; }
        readonly List<TextCmd> texts = new List<TextCmd>();
        readonly Dictionary<int, SolidBrush> brushes = new Dictionary<int, SolidBrush>();

        static readonly int BG = Col.Rgb(11, 11, 14), PANEL = Col.Rgb(17, 17, 22), LINE = Col.Rgb(36, 36, 44),
            TXT = Col.Rgb(208, 208, 214), DIM = Col.Rgb(116, 116, 128), FAINT = Col.Rgb(64, 64, 74), SELBG = Col.Rgb(30, 32, 44);
        int ACC, ACC2;

        void InitDraw()
        {
            font = new Font(FontNames[Math.Max(0, Math.Min(FontNames.Length - 1, cfg.FontIdx))], 11, GraphicsUnit.Pixel);
            glyphs.Clear();
            if (glyphBmp != null) { glyphBmp.Dispose(); glyphBmp = null; }
            using (var b = new Bitmap(8, 8))
            using (var g = Graphics.FromImage(b))
            {
                g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                // snap the advance to whole pixels so the monospace grid stays perfectly even
                charW = (float)Math.Max(5, Math.Round(g.MeasureString(new string('M', 40), font, PointF.Empty, StringFormat.GenericTypographic).Width / 40f));
            }
        }

        int SpectrumCount() { return lastSpecCount; }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern int StretchDIBits(IntPtr hdc, int xd, int yd, int wd, int hd, int xs, int ys, int ws, int hs, int[] bits, ref BITMAPINFOHEADER bmi, uint usage, uint rop);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);

        protected override void OnPaint(PaintEventArgs e)
        {
            try { Render(); } catch (Exception ex) { Program.LogError(ex); }
            // nearest-neighbour upscale straight from the pixel buffer (GDI, much cheaper than GDI+)
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = cv.W, biHeight = -cv.H, biPlanes = 1, biBitCount = 32 };
            IntPtr hdc = e.Graphics.GetHdc();
            try
            {
                SetStretchBltMode(hdc, 3); // COLORONCOLOR
                if (cfg.Crt && !mini)
                {
                    int[] buf = Fx2.CrtFrame(cv.P, cv.W, cv.H, uiScale, Now);
                    int rows = cv.H * Math.Max(2, uiScale);
                    bi.biHeight = -rows;
                    StretchDIBits(hdc, 0, 0, cv.W * uiScale, cv.H * uiScale, 0, 0, cv.W, rows, buf, ref bi, 0, 0x00CC0020);
                }
                else StretchDIBits(hdc, 0, 0, cv.W * uiScale, cv.H * uiScale, 0, 0, cv.W, cv.H, cv.P, ref bi, 0, 0x00CC0020);
                if (mini) PaintMiniHd(hdc); else PaintHd(hdc);
            }
            finally { e.Graphics.ReleaseHdc(hdc); }
        }

        /// <summary>Auto UI scale keeps text a comfortable size: about 2 screen px per UI pixel on a 1080p screen.</summary>
        int AutoScale(int cw, int ch)
        {
            // 760p window -> 2x, 1080p fullscreen -> 2x (960x540 UI), 1440p -> 3x, 4K -> 5x
            if (mini) return 2;
            int s = cfg.UiScale > 0 ? cfg.UiScale : (int)Math.Round(Math.Min(ch / 450.0, cw / 720.0));
            s = Math.Max(1, Math.Min(6, s));
            while (s > 1 && (cw / s < 600 || ch / s < 340)) s--;
            return s;
        }

        // ---------------- frame ----------------
        public void Render()
        {
            int cw = Math.Max(1, ClientSize.Width), ch = Math.Max(1, ClientSize.Height);
            uiScale = AutoScale(cw, ch);
            int W = (cw + uiScale - 1) / uiScale, H = (ch + uiScale - 1) / uiScale;
            cv.Resize(W, H);
            texts.Clear();
            hits.Clear();
            hdRings.Clear();
            hdSprites.Clear();
            if (art == null) art = Art.Placeholder("pixel player");
            ACC = art.Accent; ACC2 = art.Accent2;

            cv.Clear(BG);
            if (mini) DrawMini(W, H);
            else if (zen) DrawZen(W, H);
            else
            {
                DrawTitleBar(W);
                int top = 14, bottom = H - 12;
                if (cfg.ListSide == 2) DrawPlayer(0, top, W, bottom - top);
                else
                {
                    int LW = Math.Max(260, Math.Min(540, (int)(W * 0.46)));
                    int px = cfg.ListSide == 1 ? W - LW : 0, lx = cfg.ListSide == 1 ? 0 : LW + 1;
                    DrawPlayer(px, top, LW, bottom - top);
                    cv.Fill(cfg.ListSide == 1 ? W - LW - 1 : LW, top, 1, bottom - top, LINE);
                    DrawLibrary(lx, top, W - LW - 1, bottom - top);
                }
                DrawStatus(0, bottom, W, H - bottom);
            }
            if (settingsOpen) { FlushTexts(); DrawSettings(W, H); }

            // palette first, then text in solid (undithered) palette colours so it stays readable
            if (cfg.Palette != 0) Fx2.ApplyPalette(cv.P, cv.W, cv.H, cfg.Palette);
            FlushTexts();
        }

        void FlushTexts()
        {
            cv.NoClip();
            foreach (var t in texts)
            {
                if (cfg.Palette != 0) { var tt = t; tt.C = Fx2.MapText(t.C, cfg.Palette); DrawGlyphs(tt); }
                else DrawGlyphs(t);
            }
            texts.Clear();
        }

        // ---------------- glyph cache: each character rendered once as a 1-bit mask ----------------
        const int GPad = 3, GH = 13;
        int gw;
        readonly Dictionary<char, bool[]> glyphs = new Dictionary<char, bool[]>();
        Bitmap glyphBmp;

        bool[] Glyph(char c)
        {
            bool[] m;
            if (glyphs.TryGetValue(c, out m)) return m;
            if (glyphBmp == null) { gw = (int)Math.Ceiling(charW) + GPad * 2; glyphBmp = new Bitmap(gw, GH, PixelFormat.Format32bppArgb); }
            using (var g = Graphics.FromImage(glyphBmp))
            {
                g.Clear(Color.Transparent);
                g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                g.DrawString(c.ToString(), font, Brushes.White, GPad, 0, StringFormat.GenericTypographic);
            }
            var px = Img.Pixels(glyphBmp);
            m = new bool[gw * GH];
            bool any = false;
            for (int i = 0; i < m.Length; i++) if (((px[i] >> 24) & 255) > 128) { m[i] = true; any = true; }
            if (!any) m = null;
            glyphs[c] = m;
            return m;
        }

        void DrawGlyphs(TextCmd t)
        {
            int k = Math.Max(1, t.Scale);
            for (int i = 0; i < t.S.Length; i++)
            {
                var m = Glyph(t.S[i]);
                if (m == null) continue;
                int ox = t.X + (int)Math.Round(i * charW * k) - GPad * k;
                for (int y = 0; y < GH; y++)
                    for (int x = 0; x < gw; x++)
                        if (m[y * gw + x])
                        {
                            if (k == 1) cv.Set(ox + x, t.Y + y, t.C);
                            else cv.Fill(ox + x * k, t.Y + y * k, k, k, t.C);
                        }
            }
        }

        // ---------------- text ----------------
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool bad = char.IsSurrogate(c) || (c >= 0xFE00 && c <= 0xFE0F) || c == 0x200D || (c >= 0x2300 && c <= 0x2BFF) || char.IsControl(c);
                if (bad) { if (sb == null) sb = new StringBuilder(s.Substring(0, i)); }
                else if (sb != null) sb.Append(c);
            }
            return (sb == null ? s : sb.ToString()).Trim();
        }

        int TextW(string s) { return (int)Math.Ceiling(s.Length * charW); }

        /// <summary>Queues text. align: 0 left, 1 centre, 2 right. Returns the drawn width.</summary>
        int Txt(string s, int x, int y, int c, int maxW = 0, int align = 0, int scale = 1)
        {
            s = Clean(s);
            if (s.Length == 0) return 0;
            if (maxW > 0)
            {
                int n = (int)(maxW / (charW * scale));
                if (n <= 0) return 0;
                if (s.Length > n) s = s.Substring(0, Math.Max(0, n - 1)).TrimEnd() + "…";
            }
            int w = TextW(s) * scale;
            if (align == 1) x -= w / 2; else if (align == 2) x -= w;
            texts.Add(new TextCmd { S = s, X = x, Y = y, C = c, Scale = scale });
            return w;
        }

        static string Fmt(double s)
        {
            if (s <= 0 || double.IsNaN(s)) return "0:00";
            int t = (int)s;
            return t >= 3600 ? string.Format("{0}:{1:00}:{2:00}", t / 3600, t / 60 % 60, t % 60) : string.Format("{0}:{1:00}", t / 60, t % 60);
        }

        bool Hover(Rectangle r) { return r.Contains(mouse); }

        Hit AddHit(int x, int y, int w, int h, Action click)
        {
            var hh = new Hit { R = new Rectangle(x, y, w, h), Click = click };
            hits.Add(hh);
            return hh;
        }

        /// <summary>Small pixel text button. Returns its width.</summary>
        int TextButton(int x, int y, string label, Action click, bool active)
        {
            int w = TextW(label) + 8;
            var r = new Rectangle(x, y, w, 13);
            bool hv = Hover(r);
            cv.Box(x, y, w, 13, hv ? Col.Rgb(26, 27, 36) : PANEL, active ? ACC : (hv ? DIM : LINE));
            Txt(label, x + 4, y + 1, active ? ACC : (hv ? TXT : DIM));
            AddHit(x, y, w, 13, click);
            return w;
        }

        // ---------------- title bar ----------------
        void DrawTitleBar(int W)
        {
            titleBar = new Rectangle(0, 0, W, 13);
            cv.Fill(0, 0, W, 13, Col.Rgb(15, 15, 19));
            cv.Fill(0, 13, W, 1, LINE);
            cv.Icon(Icons.Logo, 3, 2, ACC, Col.Mul(ACC, 0.45));
            Txt("PIXEL PLAYER", 17, 1, TXT);
            if (cur != null)
            {
                string np = (eng.Playing ? "♪ " : "") + cur.Display;
                Txt(np, W / 2, 1, DIM, W / 2 - 60, 1);
            }
            int bx = W - 42;
            // LAB: settings / mini player / zen
            WinButton(bx - 50, LabIcons.Gear, delegate { settingsOpen = !settingsOpen; }, false);
            WinButton(bx - 36, LabIcons.Mini, ToggleMini, false);
            WinButton(bx - 22, LabIcons.Zen, ToggleZen, false);
            winButtons = new Rectangle(bx - 50, 0, 92, 13);
            WinButton(bx, Icons.Min, delegate { WindowState = FormWindowState.Minimized; }, false);
            WinButton(bx + 14, Icons.Max, ToggleMax, false);
            WinButton(bx + 28, Icons.Close, Close, true);
        }

        void WinButton(int x, string[] icon, Action a, bool danger)
        {
            var r = new Rectangle(x, 0, 14, 13);
            bool hv = Hover(r);
            if (hv) cv.Fill(x, 0, 14, 13, danger ? Col.Rgb(170, 40, 50) : Col.Rgb(34, 34, 44));
            cv.Icon(icon, x + 5, 4, hv ? TXT : DIM, DIM);
            AddHit(x, 0, 14, 13, a);
        }

        // ---------------- player (left) ----------------
        void DrawPlayer(int x0, int y0, int w, int h)
        {
            int pad = 6, below = 122;
            int vx = x0 + pad, vy = y0 + pad, vw = w - 2 * pad, vh = Math.Max(90, h - below - pad);
            DrawVisual(vx, vy, vw, vh);
            int y = vy + vh + 4;

            int sh = 20;
            if (cfg.Spectrum == 1 || (cfg.Spectrum == 2 && cfg.Vis == 2)) DrawBars(vx, y, vw, sh);
            else if (cfg.Spectrum == 0) lastSpecCount = 40;
            y += sh + 6;

            string title = cur != null ? cur.Title : "ничего не играет";
            string sub = cur != null ? (cur.Artist ?? "") : "выбери трек справа и нажми Enter";
            if (cur != null && !string.IsNullOrEmpty(cur.Album)) sub += (sub.Length > 0 ? " · " : "") + cur.Album;
            Txt(title, x0 + w / 2, y, TXT, w - 2 * pad, 1, 2);
            y += 26;
            Txt(sub, x0 + w / 2, y, DIM, w - 2 * pad, 1);
            y += LH + 6;

            // progress
            double dur = eng.Current != null && eng.Duration > 0 ? eng.Duration : (cur != null ? cur.Duration : 0);
            double pos = eng.Current != null ? eng.Position : (cur != null ? cfg.LastPos : 0);
            if (dragging != null && dragging.Id == "seek" && pendingSeek >= 0) pos = pendingSeek;
            pos = Math.Max(0, Math.Min(pos, dur > 0 ? dur : pos));
            int bx = vx + 34, bw = vw - 68;
            Txt(Fmt(pos), vx, y, DIM);
            Txt(Fmt(dur), vx + vw, y, DIM, 0, 2);
            if (loading)
            {
                int dots = (int)(Now * 3) % 4;
                Txt("загрузка" + new string('.', dots), x0 + w / 2, y, ACC, 0, 1);
                for (int i = 0; i < bw; i += 4) cv.Fill(bx + i, y + 10, 2, 1, ((i / 4 + (int)(Now * 12)) % 6 == 0) ? ACC : FAINT);
            }
            else
            {
                cv.Fill(bx, y + 5, bw, 2, FAINT);
                int fw = dur > 0 ? (int)(bw * pos / dur) : 0;
                cv.Fill(bx, y + 5, fw, 2, ACC);
                var pr = new Rectangle(bx - 2, y, bw + 4, 12);
                if (Hover(pr) || (dragging != null && dragging.Id == "seek")) cv.Fill(bx + fw - 1, y + 3, 3, 6, TXT);
                else cv.Fill(bx + fw, y + 4, 1, 4, TXT);
                var hseek = new Hit { R = pr, Id = "seek" };
                int bxx = bx, bww = bw; double durr = dur;
                hseek.Drag = delegate(int px, int py) { if (durr > 0) pendingSeek = Math.Max(0, Math.Min(1, (px - bxx) / (double)bww)) * durr; };
                hseek.Wheel = delegate(int d) { SeekBy(d * 5); };
                hits.Add(hseek);
            }
            y += LH + 6;

            // transport
            int cx = x0 + w / 2;
            IconButton(cx - 50, y + 1, Icons.Shuffle, delegate { cfg.Shuffle = !cfg.Shuffle; MarkDirty(); }, cfg.Shuffle);
            IconButton(cx - 29, y, Icons.Prev, Prev, false, "prev");
            var pr2 = new Rectangle(cx - 9, y - 3, 19, 13);
            bool hvp = Hover(pr2);
            cv.Box(pr2.X, pr2.Y, pr2.Width, pr2.Height, hvp ? Col.Mul(ACC, 0.35) : Col.Mul(ACC, 0.18), ACC);
            cv.Icon(eng.Playing ? Icons.PauseBig : Icons.PlayBig, eng.Playing ? cx - 2 : cx - 3, y, TXT, TXT);
            AddHit(pr2.X, pr2.Y, pr2.Width, pr2.Height, TogglePlay);
            IconButton(cx + 22, y, Icons.Next, delegate { Next(false); }, false, "next");
            IconButton(cx + 43, y + 1, cfg.Repeat == 2 ? Icons.RepeatOne : Icons.Repeat, delegate { cfg.Repeat = (cfg.Repeat + 1) % 3; MarkDirty(); }, cfg.Repeat > 0);

            // EQ (left) and volume (right)
            int eqw = TextW("звук: " + AudioEngine.EqNames[cfg.Eq]);
            var er = new Rectangle(vx, y - 1, eqw, 11);
            Txt("звук: " + AudioEngine.EqNames[cfg.Eq], vx, y - 1, Hover(er) ? TXT : DIM);
            AddHit(er.X, er.Y, er.Width, er.Height, CycleEq).Wheel = delegate(int d) { CycleEq(); };

            int volX = vx + vw - 44;
            cv.Icon(Icons.Vol, volX - 9, y, DIM, FAINT);
            cv.Fill(volX, y + 3, 44, 2, FAINT);
            cv.Fill(volX, y + 3, (int)(44 * eng.Volume), 2, Col.Lerp(ACC, TXT, 0.3));
            cv.Fill(volX + (int)(44 * eng.Volume) - 1, y + 1, 2, 6, TXT);
            var hv = new Hit { R = new Rectangle(volX - 2, y - 2, 48, 12), Id = "vol" };
            int vxx = volX;
            hv.Drag = delegate(int px, int py) { SetVolume((px - vxx) / 44f); };
            hv.Wheel = delegate(int d) { SetVolume(eng.Volume + d * 0.04f); };
            hits.Add(hv);
            y += 16;

            // mode chips
            int chx = vx;
            chx += TextButton(chx, y, "V " + VisName(), delegate { cfg.Vis = (cfg.Vis + 1) % 6; MarkDirty(); }, false) + 3;
            chx += TextButton(chx, y, "E " + SpecName(), delegate { cfg.Spectrum = (cfg.Spectrum + 1) % 3; MarkDirty(); }, false) + 3;
            if (cfg.Vis == 2) chx += TextButton(chx, y, "H " + HandNames[cfg.HandStyle], delegate { cfg.HandStyle = (cfg.HandStyle + 1) % HandNames.Length; MarkDirty(); }, false) + 3;
            if (cfg.Vis == 1) chx += TextButton(chx, y, "C " + (cfg.CoverSpin == 0 ? "3D" : "плоско"), delegate { cfg.CoverSpin = 1 - cfg.CoverSpin; MarkDirty(); }, false) + 3;
            string px2 = "пиксель " + cfg.ArtPx;
            if (chx + TextW(px2) + 30 < vx + vw)
            {
                int pw = TextButton(chx, y, "[ " + px2 + " ]", delegate { cfg.ArtPx = cfg.ArtPx % 4 + 1; MarkDirty(); }, false);
                hits[hits.Count - 1].Wheel = delegate(int d) { ChangePixel(d); };
                chx += pw;
            }
        }

        void IconButton(int x, int y, string[] icon, Action a, bool active, string id = null)
        {
            var r = new Rectangle(x - 3, y - 3, 13, 13);
            bool hv = Hover(r);
            cv.Icon(icon, x, y, active ? ACC : (hv ? TXT : DIM), active ? ACC : DIM);
            AddHit(r.X, r.Y, r.Width, r.Height, a).Id = id;
        }

        // ---------------- visuals ----------------
        static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
        int[] bgBuf; int bgW, bgH, bgC;

        void DrawVisual(int x, int y, int w, int h)
        {
            // dithered vertical gradient backdrop tinted by the cover (cached until size/colour change)
            int c0 = Col.Lerp(art.Dark, Col.Mul(ACC, 0.22), 0.35), c1 = BG;
            if (bgBuf == null || bgW != w || bgH != h || bgC != c0)
            {
                bgW = w; bgH = h; bgC = c0; bgBuf = new int[w * h];
                const int levels = 10;
                for (int yy = 0; yy < h; yy++)
                {
                    double t = Math.Pow(yy / (double)h, 0.8) * levels;
                    int lv = (int)t; double fr = t - lv;
                    int ca = Col.Lerp(c0, c1, lv / (double)levels), cb = Col.Lerp(c0, c1, Math.Min(1, (lv + 1) / (double)levels));
                    for (int xx = 0; xx < w; xx++)
                        bgBuf[yy * w + xx] = (Bayer4[(yy & 3) * 4 + (xx & 3)] / 16.0 < fr) ? cb : ca;
                }
            }
            // copy only the part that lies inside the canvas (the window can be tiny for a moment, e.g. leaving mini mode)
            int cx0 = Math.Max(0, x), cx1 = Math.Min(cv.W, x + w);
            for (int yy = 0; yy < h; yy++)
            {
                int ty = y + yy;
                if (ty < 0 || ty >= cv.H || cx1 <= cx0) continue;
                Array.Copy(bgBuf, yy * w + (cx0 - x), cv.P, ty * cv.W + cx0, cx1 - cx0);
            }
            cv.Frame(x, y, w, h, LINE);
            cv.Clip(x + 1, y + 1, w - 2, h - 2);
            int k = Math.Max(1, cfg.ArtPx);
            double bass = spec.Bass;
            if (cfg.Bg != 0) bgFx.Draw(cv, x + 1, y + 1, w - 2, h - 2, k, cfg.Bg, cfg.BgImage, ACC, ACC2, bass, Now);
            Fx.VinylStyle = cfg.VinylStyle; Fx.SkinTone = cfg.SkinTone; Fx.NeonColor = ACC;

            if (cfg.Vis == 0)
            {
                int D = (int)Math.Min(w * 0.78, h * 0.88);
                int R = Math.Max(16, D / k); R -= R % 2; D = R * k;
                int cx = x + w / 2 - (int)(w * 0.07), cy = y + h / 2;
                Ring(cx, cy, D / 2.0 - 1, D / 2.0 + 3 + bass * 10, ACC, 0.18 + bass * 0.45);
                if (cfg.Spectrum == 2) DrawRing(cx, cy, D / 2.0 + 4, Math.Min(w, h) * 0.10);
                cv.Blit(Fx.Disc(art, R, discAngle, bass), R, R, cx - D / 2, cy - D / 2, k);
                if (cfg.Tonearm) DrawArm(cx, cy, D, k, x + w - 4);
            }
            else if (cfg.Vis == 3) DrawCassette(x, y, w, h, k, bass);
            else if (cfg.Vis == 4) DrawCd(x, y, w, h, k, bass);
            else if (cfg.Vis == 5) DrawScope(x, y, w, h, k);
            else if (cfg.Vis == 1)
            {
                int cx = x + w / 2, cy = y + h / 2;
                if (cfg.CoverSpin == 0)
                {
                    int R = (int)(Math.Min(w * 0.70, h * 0.68) / k);
                    R = Math.Max(16, R);
                    int Ht = R + R / 3;
                    int bob = (int)Math.Round(bass * 3) * k;
                    int ox = cx - R * k / 2, oy = y + (h - Ht * k) / 2 + R * k / 12 - bob;
                    if (cfg.Spectrum == 2) DrawRing(cx, oy + R * k / 2, R * k * 0.5 + 6, Math.Min(w, h) * 0.08);
                    cv.Blit(Fx.Cover3D(art, R, coverAngle, true), R, Ht, ox, oy, k);
                }
                else
                {
                    int R = (int)(Math.Min(w, h) * 0.92 / k);
                    R = Math.Max(16, R);
                    double pulse = 1 + bass * 0.06;
                    int Rp = Math.Max(16, (int)(R * pulse));
                    Ring(cx, cy, Rp * k * 0.36, Rp * k * 0.36 + 6 + bass * 12, ACC, 0.15 + bass * 0.4);
                    if (cfg.Spectrum == 2) DrawRing(cx, cy, Rp * k * 0.5 + 2, Math.Min(w, h) * 0.07);
                    cv.Blit(Fx.CoverFlat(art, Rp, coverAngle * 0.7), Rp, Rp, cx - Rp * k / 2, cy - Rp * k / 2, k);
                }
            }
            else DrawHands(x, y, w, h, k, bass);
            if (cfg.Lyrics && !zen) DrawLyrics(x, y, w, h, false);
            cv.NoClip();
        }

        void DrawHands(int x, int y, int w, int h, int k, double bass)
        {
            double t = Now;
            // twinkling pixel stars only on the plain backdrop: rain, snow, fire, a picture or the warp starfield replace them
            for (int i = 0; i < (cfg.Bg == 0 ? 46 : 0); i++)
            {
                uint hsh = (uint)(i * 2654435761u);
                int sx = x + (int)(hsh % (uint)Math.Max(1, w)), sy = y + (int)((hsh >> 12) % (uint)Math.Max(1, h));
                double tw = 0.5 + 0.5 * Math.Sin(t * (1.2 + (hsh & 7) * 0.3) + i);
                cv.FillBlend(sx - sx % k, sy - sy % k, k, k, Col.Lerp(ACC, Col.Rgb(255, 255, 255), 0.5), 0.15 + 0.5 * tw * tw);
            }
            Fx.EnsureHands();
            int m = Math.Max(14, (int)(Math.Min(w * 0.22, h * 0.40) / k));
            int hw = Math.Max(24, (int)(w * 0.54 / k));
            int hhL, hhR;
            var L = Fx.Hand(true, hw, cfg.HandStyle, out hhL);
            var R = Fx.Hand(false, hw, cfg.HandStyle, out hhR);
            int cx = x + w / 2, cy = y + (int)(h * 0.47);
            int drift = (int)Math.Round(Math.Sin(t * 0.9) * 1.0 + bass * 3.0);
            int gap = m * k / 2 + Math.Max(3, (int)(w * 0.025));
            int lx = cx - gap + drift * k - hw * k, ly = cy - (int)(hhL * Fx.TipYL) * k + (int)Math.Round(Math.Sin(t * 1.1)) * k;
            int rx = cx + gap - drift * k, ry = cy - (int)(hhR * Fx.TipYR) * k + (int)Math.Round(Math.Sin(t * 1.1 + 2)) * k;

            int style = cfg.HandStyle;
            BlitHd(hw, hhL, lx - lx % k, ly - ly % k, k, delegate(int hdw) { int hh2; return Fx.Hand(true, hdw, style, out hh2); }, delegate(int hdw) { return Fx.HandHeight(true, hdw); });
            BlitHd(hw, hhR, rx - rx % k, ry - ry % k, k, delegate(int hdw) { int hh2; return Fx.Hand(false, hdw, style, out hh2); }, delegate(int hdw) { return Fx.HandHeight(false, hdw); });
            BlitHd(m, m, cx - m * k / 2, cy - m * k / 2, k, delegate(int hdw) { return Fx.Cover3D(art, hdw, coverAngle, false); }, Sq);
            if (cfg.Spark) DrawSpark(lx + hw * k, ly + (int)(hhL * Fx.TipYL) * k, cx - m * k / 2, cy, rx, ry + (int)(hhR * Fx.TipYR) * k, cx + m * k / 2, k, bass);
        }

        void DrawArm(int cx, int cy, int D, int k, int maxX)
        {
            double Rd = D / 2.0;
            int px = Math.Min((int)(cx + Rd * 0.98), maxX - 4 * k), py = (int)(cy - Rd * 0.86);
            double len = Rd * 1.06;
            double dur = eng.Duration > 0 ? eng.Duration : 0, pos = eng.Current != null ? eng.Position : 0;
            bool onRecord = eng.Current != null && (eng.Playing || pos > 0.5) && !loading;
            double target = onRecord ? 0.93 - 0.50 * (dur > 0 ? Math.Min(1, pos / dur) : 0) : 1.22;
            double best = 0, bestErr = 1e9;
            for (int i = 0; i <= 90; i++)
            {
                double phi = i * 1.4 / 90;
                double hx = px - len * Math.Sin(phi), hy = py + len * Math.Cos(phi);
                double d = Math.Sqrt((hx - cx) * (hx - cx) + (hy - cy) * (hy - cy)) / Rd;
                double err = Math.Abs(d - target);
                if (err < bestErr) { bestErr = err; best = phi; }
            }
            armPhi = armPhi < 0 ? best : armPhi + (best - armPhi) * 0.08;
            int hxi = (int)(px - len * Math.Sin(armPhi)), hyi = (int)(py + len * Math.Cos(armPhi));
            // snap to the art grid so the arm stays pixel-aligned with the disc
            int sx = px - (px - (cx - D / 2)) % k, sy = py - (py - (cy - D / 2)) % k;
            hxi -= (hxi - (cx - D / 2)) % k; hyi -= (hyi - (cy - D / 2)) % k;
            cv.Circle(sx, sy, 3 * k, Col.Rgb(46, 47, 54));
            cv.Circle(sx, sy, 2 * k, Col.Rgb(120, 122, 132));
            cv.Circle(sx, sy, k, Col.Rgb(200, 202, 210));
            cv.Line(sx, sy + k, hxi, hyi + k, Col.Rgb(16, 16, 20), k + 1);
            cv.Line(sx, sy, hxi, hyi, Col.Rgb(178, 181, 192), k);
            cv.Fill(hxi - 2 * k, hyi - k, 4 * k, 3 * k, Col.Rgb(38, 38, 44));
            cv.Fill(hxi - k, hyi, 2 * k, k, Col.Rgb(210, 210, 220));
            cv.Fill(hxi - 2 * k, hyi - k, 4 * k, k, Col.Rgb(90, 92, 100));
        }

        void DrawBars(int x, int y, int w, int h)
        {
            int n = Math.Max(8, w / 5);
            lastSpecCount = n;
            var bars = spec.Bars; var peaks = spec.Peaks;
            int bw = 3, step = 5, ox = x + (w - n * step + 2) / 2;
            for (int i = 0; i < n; i++)
            {
                double v = i < bars.Length ? bars[i] : 0, pk = i < peaks.Length ? peaks[i] : 0;
                int bh = (int)(v * h);
                int bxp = ox + i * step;
                cv.Fill(bxp, y + h - 1, bw, 1, FAINT);
                for (int j = 0; j < bh; j += 2)
                {
                    int c = Col.Lerp(ACC2, ACC, j / (double)h);
                    cv.Fill(bxp, y + h - 1 - j, bw, 1, c);
                }
                int ph = (int)(pk * h);
                if (ph > 1) cv.Fill(bxp, y + h - 1 - ph, bw, 1, Col.Lerp(ACC, Col.Rgb(255, 255, 255), 0.55));
            }
        }

        void DrawRing(int cx, int cy, double r0, double maxLen)
        {
            if (lastSpecCount != 36) lastSpecCount = 36;
            var bars = spec.Bars;
            int n = bars.Length;
            if (n == 0) return;
            int total = n * 2;
            for (int i = 0; i < total; i++)
            {
                double v = bars[i < n ? i : total - 1 - i];
                double a = i / (double)total * 2 * Math.PI - Math.PI / 2;
                double l = 1 + v * maxLen;
                int x0 = (int)(cx + Math.Cos(a) * r0), y0 = (int)(cy + Math.Sin(a) * r0);
                int x1 = (int)(cx + Math.Cos(a) * (r0 + l)), y1 = (int)(cy + Math.Sin(a) * (r0 + l));
                cv.Line(x0, y0, x1, y1, Col.Lerp(ACC2, ACC, v), 1);
            }
        }

        // ---------------- library (right) ----------------
        void DrawLibrary(int x0, int y0, int w, int h)
        {
            int pad = 6, x = x0 + pad, W2 = w - 2 * pad, y = y0 + 4;
            int tx = x;
            tx += Tab(tx, y, "1 локальные", tab == 0, delegate { SwitchTab(0); }) + 10;
            Tab(tx, y, "2 soundcloud", tab == 1, delegate { SwitchTab(1); });
            if (tab == 0)
            {
                string sl = "сорт: " + (sortMode == 0 ? "артист" : sortMode == 1 ? "название" : "папка");
                var r = new Rectangle(x + W2 - TextW(sl), y, TextW(sl), 12);
                Txt(sl, x + W2, y + 1, Hover(r) ? TXT : DIM, 0, 2);
                AddHit(r.X, r.Y, r.Width, r.Height, delegate { sortMode = (sortMode + 1) % 3; localViewKey = null; });
            }
            y += LH + 5;

            bool blink = ((int)(Now * 2) & 1) == 0;
            cv.Box(x, y, W2, 13, searchActive ? Col.Rgb(20, 22, 30) : PANEL, searchActive ? ACC : LINE);
            bool has = searchActive || search.Length > 0;
            Txt(has ? "/ " + search + (searchActive && blink ? "_" : "") : "/ поиск в списке…", x + 4, y + 1, has ? TXT : FAINT, W2 - 8);
            AddHit(x, y, W2, 13, delegate { searchActive = true; urlActive = false; });
            y += 17;

            if (tab == 0) DrawLocal(x, y, W2, y0 + h - y - 3);
            else DrawSc(x, y, W2, y0 + h - y - 3);
        }

        int Tab(int x, int y, string label, bool active, Action a)
        {
            int w = TextW(label);
            var r = new Rectangle(x - 2, y - 1, w + 4, 13);
            Txt(label, x, y + 1, active ? TXT : (Hover(r) ? TXT : DIM));
            if (active) cv.Fill(x, y + 12, w, 1, ACC);
            AddHit(r.X, r.Y, r.Width, r.Height, a);
            return w;
        }

        void DrawLocal(int x, int y, int w, int h)
        {
            var v = LocalView();
            TextButton(x, y, "+ папка", AddFolder, false);
            string info = lib.Scanning ? "сканирую… " + lib.All.Count
                : (search.Length > 0 ? v.Count + " из " + lib.All.Count : "треков: " + v.Count) + " · папок: " + cfg.Folders.Count;
            Txt(info, x + w, y + 1, DIM, w - 70, 2);
            y += 17; h -= 17;
            if (v.Count == 0)
            {
                int cy = y + h / 2 - 20;
                if (lib.Scanning) Txt("ищу музыку…", x + w / 2, cy, DIM, w, 1);
                else if (search.Length > 0) Txt("ничего не найдено", x + w / 2, cy, DIM, w, 1);
                else
                {
                    cv.Icon(Icons.Folder, x + w / 2 - 3, cy - 12, FAINT, FAINT);
                    Txt("перетащи сюда папку с музыкой", x + w / 2, cy, DIM, w, 1);
                    Txt("или нажми «+ папка»", x + w / 2, cy + LH, FAINT, w, 1);
                }
                return;
            }
            DrawTrackList(v, x, y, w, h, 0);
        }

        int GetSel(int which) { return which == 0 ? localSel : scSel; }
        void SetSel(int which, int v) { if (which == 0) localSel = v; else scSel = v; }
        int GetScroll(int which) { return which == 0 ? localScroll : scScroll; }
        void SetScroll(int which, int v) { if (which == 0) localScroll = v; else scScroll = v; }

        void DrawTrackList(List<Track> v, int x, int y, int w, int h, int which)
        {
            int rows = Math.Max(1, h / LH);
            listRowsVisible = rows;
            int count = v.Count;
            int scroll = Math.Max(0, Math.Min(GetScroll(which), Math.Max(0, count - rows)));
            SetScroll(which, scroll);
            int sel = GetSel(which);

            var area = new Hit { R = new Rectangle(x, y, w, rows * LH) };
            area.Wheel = delegate(int d) { SetScroll(which, Math.Max(0, Math.Min(Math.Max(0, count - rows), GetScroll(which) - d * 3))); };
            hits.Add(area);

            bool showExt = which == 0;
            int rightW = showExt ? 78 : 76;
            for (int i = 0; i < rows; i++)
            {
                int idx = scroll + i;
                if (idx >= count) break;
                var t = v[idx];
                int ry = y + i * LH;
                var rr = new Rectangle(x, ry, w - 4, LH);
                bool isSel = idx == sel, isCur = cur != null && t.Key == cur.Key, hv = Hover(rr);
                if (isSel) cv.Fill(x, ry, w - 4, LH, SELBG);
                else if (hv) cv.Fill(x, ry, w - 4, LH, Col.Rgb(20, 20, 26));
                if (isCur) cv.Icon(Icons.Play, x + 2, ry + 3, ACC, ACC);
                int c = isCur ? ACC : (isSel ? TXT : Col.Rgb(176, 176, 186));
                Txt(t.Duration > 0 ? Fmt(t.Duration) : "", x + w - 7, ry + 1, DIM, 0, 2);
                if (showExt) Txt(t.Ext, x + w - 46, ry + 1, FAINT, 0, 2);
                else if (t.Preview) Txt("30с", x + w - 46, ry + 1, Col.Rgb(200, 140, 60), 0, 2);
                Txt(t.Display, x + 10, ry + 1, c, w - 10 - rightW);
                int id2 = idx;
                // one click plays the track (a click on the track that is already playing does nothing)
                var hr = AddHit(rr.X, rr.Y, rr.Width, rr.Height, delegate
                {
                    SetSel(which, id2); searchActive = false;
                    if (cur == null || v[id2].Key != cur.Key || eng.Current == null) PlayList(v, id2);
                });
                hr.Dbl = delegate { };
                hr.Wheel = area.Wheel;
            }
            if (count > rows)
            {
                int th = Math.Max(6, rows * LH * rows / count);
                int ty = y + (int)((rows * LH - th) * (scroll / (double)Math.Max(1, count - rows)));
                cv.Fill(x + w - 2, y, 1, rows * LH, LINE);
                var sr = new Rectangle(x + w - 4, y, 4, rows * LH);
                cv.Fill(x + w - 3, ty, 3, th, Hover(sr) || (dragging != null && dragging.Id == "sb" + which) ? ACC : DIM);
                var sb = new Hit { R = sr, Id = "sb" + which };
                int yy = y, hh = rows * LH;
                sb.Drag = delegate(int px, int py) { SetScroll(which, Math.Max(0, Math.Min(count - rows, (int)((py - yy) / (double)hh * count - rows / 2.0)))); };
                sb.Wheel = area.Wheel;
                hits.Add(sb);
            }
        }

        void DrawSc(int x, int y, int w, int h)
        {
            if (urlActive || urlBusy)
            {
                bool blink = ((int)(Now * 2) & 1) == 0;
                cv.Box(x, y, w, 13, Col.Rgb(20, 22, 30), ACC);
                string s = urlBusy ? "загружаю…" : "ссылка: " + urlText + (blink ? "_" : "");
                Txt(s, x + 4, y + 1, TXT, w - 8);
                y += 15;
                Txt("Enter — добавить · Esc — отмена · Ctrl+V — вставить", x + 2, y, FAINT, w);
                y += LH + 3; h -= 15 + LH + 3;
            }
            int pw = cfg.ScPanelHidden ? 22 : Math.Max(110, Math.Min(200, (int)(w * 0.36)));
            if (cfg.ScPanelHidden)
            {
                TextButton(x, y, ">", delegate { cfg.ScPanelHidden = false; MarkDirty(); }, false);
                cv.Fill(x + pw - 3, y, 1, h, LINE);
            }
            else {
            TextButton(x + pw - 21, y, "<", delegate { cfg.ScPanelHidden = true; MarkDirty(); }, false);
            TextButton(x, y, "+ ссылка", delegate { urlActive = true; urlText = ""; searchActive = false; }, urlActive);
            int ly = y + 17, lh = h - 17;
            int prow = Math.Max(1, lh / LH);
            plScroll = Math.Max(0, Math.Min(plScroll, Math.Max(0, cfg.Playlists.Count - prow)));
            var parea = new Hit { R = new Rectangle(x, ly, pw - 4, prow * LH) };
            parea.Wheel = delegate(int d) { plScroll = Math.Max(0, plScroll - d * 2); };
            hits.Add(parea);
            for (int i = 0; i < prow; i++)
            {
                int idx = plScroll + i;
                if (idx >= cfg.Playlists.Count) break;
                var p = cfg.Playlists[idx];
                int ry = ly + i * LH;
                var rr = new Rectangle(x, ry, pw - 6, LH);
                bool sel = idx == plSel, hv = Hover(rr);
                if (sel) cv.Fill(x, ry, pw - 6, LH, SELBG); else if (hv) cv.Fill(x, ry, pw - 6, LH, Col.Rgb(20, 20, 26));
                if (sel) cv.Fill(x, ry, 1, LH, ACC);
                string cnt = p.Tracks.Count.ToString();
                Txt(cnt, x + pw - 9, ry + 1, FAINT, 0, 2);
                Txt(p.Name, x + 4, ry + 1, sel ? TXT : Col.Rgb(176, 176, 186), pw - 16 - TextW(cnt));
                int id2 = idx;
                AddHit(rr.X, rr.Y, rr.Width, rr.Height, delegate { SelectPlaylist(id2); }).Wheel = parea.Wheel;
            }
            if (cfg.Playlists.Count == 0) Txt("пусто", x + 4, ly + 1, FAINT);
            cv.Fill(x + pw - 3, y, 1, h, LINE);
            }

            int rx = x + pw + 3, rw = w - pw - 3;
            var pl = CurPlaylist();
            if (pl == null)
            {
                int cy = y + h / 2 - 34;
                cv.Icon(Icons.Cloud, rx + rw / 2 - 4, cy - 10, ACC, ACC);
                Txt("добавь плейлист SoundCloud:", rx + rw / 2, cy, TXT, rw, 1);
                Txt("1. скопируй ссылку на плейлист,", rx + rw / 2, cy + LH + 4, DIM, rw, 1);
                Txt("альбом, трек, профиль или /likes", rx + rw / 2, cy + LH * 2 + 4, DIM, rw, 1);
                Txt("2. нажми Ctrl+V в окне плеера", rx + rw / 2, cy + LH * 3 + 8, DIM, rw, 1);
                return;
            }
            int bxr = rx + rw;
            bxr -= TextButton(bxr - TextW("удалить") - 8, y, "удалить", RemovePlaylist, false) + 3;
            bxr -= TextButton(bxr - TextW("обновить") - 8, y, "обновить", RefreshPlaylist, false) + 3;
            Txt(pl.Name, rx + 2, y + 1, TXT, bxr - rx - 6);
            DrawTrackList(ScView(), rx, y + 17, rw, h - 17, 1);
        }

        // ---------------- status bar ----------------
        void DrawStatus(int x, int y, int w, int h)
        {
            cv.Fill(0, y, w, h, Col.Rgb(14, 14, 18));
            cv.Fill(0, y, w, 1, LINE);
            string info;
            int vol = (int)Math.Round(eng.Volume * 100);
            if (eng.Current != null && cur != null)
                info = (cur.IsSc ? "SoundCloud" : cur.Ext) + " · " + (eng.SampleRate / 1000.0).ToString("0.#") + " кГц · float32 · " + vol + "%";
            else info = "громкость " + vol + "%";
            int iw = Txt(info, w - 4, y + 1, DIM, 0, 2);
            if (toast != null && Now < toastUntil) Txt(toast, 4, y + 1, ACC, w - iw - 16);
            else Txt("space пауза · ←/→ ±10с · n/p трек · v вид · e спектр · h руки · q звук · [ ] пиксель · / поиск · ctrl+v ссылка SC", 4, y + 1, FAINT, w - iw - 16);
        }

        // ---------------- snapshot (for testing without a window) ----------------
        public void Snapshot(string outPng, int vis, int w, int h, string coverPath, int handStyle, int tabSel, int coverSpin, string extra = null)
        {
            cfg.Vis = vis; cfg.HandStyle = handStyle; cfg.CoverSpin = coverSpin; tab = tabSel;
            // extra: "Field=value,..." for Config fields or MainForm fields (LAB testing)
            if (!string.IsNullOrEmpty(extra))
                foreach (var kv in extra.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var p2 = kv.Split('=');
                    var cf = typeof(Config).GetField(p2[0]);
                    object target = cfg;
                    if (cf == null) { cf = typeof(MainForm).GetField(p2[0], System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); target = this; }
                    if (cf != null) cf.SetValue(target, Convert.ChangeType(p2[1], cf.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                }
            if (cfg.Lyrics)
            {
                lyrics = new List<LrcLine> { new LrcLine { T = 50, S = "я не пью, я не курю" }, new LrcLine { T = 56, S = "нон стоп, нон стоп, нон стоп" }, new LrcLine { T = 64, S = "мы танцуем до утра" }, new LrcLine { T = 70, S = "и никто не спит" } };
            }
            if (mini) { MinimumSize = new Size(100, 60); w = 560; h = 160; }
            ClientSize = new Size(w, h);
            var demo = new List<Track>();
            string[] names = { "Пошлая Молли – Адская колыбельная", "Пошлая Молли – Все хотят меня поцеловать", "Пошлая Молли – Контракт", "Пошлая Молли – Нон стоп", "Пошлая Молли – Ханнамонтана", "Cupsize – Под сердцем", "Lida – Вечеринка", "Монеточка – Каждый раз" };
            foreach (var n in names)
            {
                int i = n.IndexOf(" – ");
                demo.Add(new Track { Path = @"C:\Music\" + n + ".mp3", Artist = n.Substring(0, i), Title = n.Substring(i + 3), Duration = 150 + n.Length * 2 });
            }
            lib.All = demo; lib.Version++;
            cfg.Playlists.Clear();
            var pl = new ScPlaylist { Name = "мой плейлист SC", Url = "https://soundcloud.com/x/sets/y" };
            foreach (var t in demo) pl.Tracks.Add(new Track { ScId = t.GetHashCode(), Artist = t.Artist, Title = t.Title, Duration = t.Duration });
            pl.Tracks[2].Preview = true;
            cfg.Playlists.Add(pl);
            plSel = 0;
            cur = demo[3]; queue = demo; qi = 3; localSel = 3;
            cfg.LastPos = 61; ApplyAudioSettings(); bgFx.Draw(cv, 0, 0, 10, 10, 2, 0, null, 0, 0, 0, 0);
            byte[] data = coverPath != null && System.IO.File.Exists(coverPath) ? System.IO.File.ReadAllBytes(coverPath) : null;
            var px = Img.SquareFromBytes(data, Art.Full);
            art = px != null ? Art.FromPixels(px) : Art.Placeholder("demo");
            var r = new Random(3);
            spec.Bars = new double[64]; spec.Peaks = new double[64];
            for (int i = 0; i < 64; i++) { spec.Bars[i] = Math.Max(0.05, 0.85 - i * 0.011 + r.NextDouble() * 0.25 - 0.1); spec.Peaks[i] = Math.Min(1, spec.Bars[i] + 0.08); }
            spec.Bass = 0.6;
            discAngle = 0.6; coverAngle = 0.55; spinSpeed = 1;
            Toast("демо-кадр");
            for (int fi = 0; fi < 40; fi++) Render(); // let spectrum count and animated backgrounds settle
            using (var small = new Bitmap(cv.W, cv.H, PixelFormat.Format32bppRgb))
            using (var big = new Bitmap(cv.W * uiScale, cv.H * uiScale))
            {
                cv.CopyTo(small);
                using (var g = Graphics.FromImage(big))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    if (cfg.Crt)
                    {
                        int s = Math.Max(2, uiScale);
                        var buf = Fx2.CrtFrame(cv.P, cv.W, cv.H, uiScale, 0);
                        using (var cb = new Bitmap(cv.W, cv.H * s, PixelFormat.Format32bppRgb))
                        {
                            var d = cb.LockBits(new Rectangle(0, 0, cv.W, cv.H * s), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                            for (int yy = 0; yy < cv.H * s; yy++) System.Runtime.InteropServices.Marshal.Copy(buf, yy * cv.W, d.Scan0 + yy * d.Stride, cv.W);
                            cb.UnlockBits(d);
                            g.DrawImage(cb, new Rectangle(0, 0, big.Width, big.Height), 0, 0, cv.W, cv.H * s, GraphicsUnit.Pixel);
                        }
                    }
                    else g.DrawImage(small, new Rectangle(0, 0, big.Width, big.Height), 0, 0, cv.W, cv.H, GraphicsUnit.Pixel);
                }
                big.Save(outPng, ImageFormat.Png);
            }
        }
    }
}
