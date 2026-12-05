// LAB visuals: colour palettes, CRT output, animated backgrounds, CD, cassette and oscilloscope.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace PixelPlayer
{
    static class Fx2
    {
        public static readonly string[] PaletteNames = { "авто (обложка)", "Game Boy", "NES", "синтвейв", "янтарь", "манга ч/б", "PICO-8" };
        public static readonly string[] BgNames = { "градиент", "звёзды", "дождь", "снег", "огонь", "картинка / GIF" };

        static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        static int[] P(params int[] rgb) { var a = new int[rgb.Length]; for (int i = 0; i < rgb.Length; i++) a[i] = rgb[i] | unchecked((int)0xFF000000); return a; }
        static readonly int[][] Pals = {
            null,
            P(0x0f380f, 0x306230, 0x8bac0f, 0x9bbc0f),
            P(0x000000, 0x7c7c7c, 0xbcbcbc, 0xf8f8f8, 0x0000fc, 0x0078f8, 0x3cbcfc, 0xa4e4fc, 0x940084, 0xd800cc, 0xf878f8, 0xa80020,
              0xf83800, 0xf87858, 0xe45c10, 0xfca044, 0x503000, 0xac7c00, 0xf8b800, 0x007800, 0x00b800, 0xb8f818, 0x005800, 0x008888, 0x00e8d8),
            P(0x0d0221, 0x1a0b3d, 0x2e1065, 0x541388, 0x8a1fa0, 0xd1148a, 0xff3864, 0xff8e3c, 0xffd319, 0x2de2e6, 0x0f7dd1, 0xf9f5ff),
            P(0x140c00, 0x5a3500, 0xa86400, 0xff9e00, 0xffd27a),
            P(0x111111, 0xf4f1ea),
            P(0x000000, 0x1D2B53, 0x7E2553, 0x008751, 0xAB5236, 0x5F574F, 0xC2C3C7, 0xFFF1E8, 0xFF004D, 0xFFA300, 0xFFEC27, 0x00E436, 0x29ADFF, 0x83769C, 0xFF77A8, 0xFFCCAA)
        };
        static readonly bool[] IsRamp = { false, true, false, false, true, true, false };
        static readonly byte[][] Luts = new byte[Pals.Length][];

        static byte[] Lut(int pal)
        {
            if (Luts[pal] != null) return Luts[pal];
            var p = Pals[pal];
            var lut = new byte[32768];
            for (int i = 0; i < 32768; i++)
            {
                int r = ((i >> 10) & 31) * 255 / 31, g = ((i >> 5) & 31) * 255 / 31, b = (i & 31) * 255 / 31;
                int best = 0; long bd = long.MaxValue;
                for (int j = 0; j < p.Length; j++)
                {
                    int dr = r - Col.R(p[j]), dg = g - Col.G(p[j]), db = b - Col.B(p[j]);
                    long d = 3L * dr * dr + 4L * dg * dg + 2L * db * db;
                    if (d < bd) { bd = d; best = j; }
                }
                lut[i] = (byte)best;
            }
            Luts[pal] = lut;
            return lut;
        }

        /// <summary>Recolours the whole frame into a fixed retro palette with ordered dithering.</summary>
        public static void ApplyPalette(int[] px, int w, int h, int pal)
        {
            if (pal <= 0 || pal >= Pals.Length) return;
            var p = Pals[pal];
            if (IsRamp[pal])
            {
                int n = p.Length - 1;
                for (int y = 0; y < h; y++)
                {
                    int o = y * w, by = (y & 3) * 4;
                    for (int x = 0; x < w; x++)
                    {
                        int c = px[o + x];
                        int lum = (((c >> 16) & 255) * 77 + ((c >> 8) & 255) * 150 + (c & 255) * 29) >> 8;
                        int v = lum * n * 16 + (Bayer[by + (x & 3)] - 8) * 200;
                        int idx = v <= 0 ? 0 : v / (255 * 16) + ((v % (255 * 16)) * 2 >= 255 * 16 ? 1 : 0);
                        px[o + x] = p[idx > n ? n : idx];
                    }
                }
                return;
            }
            var lut = Lut(pal);
            for (int y = 0; y < h; y++)
            {
                int o = y * w, by = (y & 3) * 4;
                for (int x = 0; x < w; x++)
                {
                    int c = px[o + x], d = (Bayer[by + (x & 3)] - 8) * 3;
                    int r = ((c >> 16) & 255) + d, g = ((c >> 8) & 255) + d, b = (c & 255) + d;
                    r = r < 0 ? 0 : r > 255 ? 255 : r; g = g < 0 ? 0 : g > 255 ? 255 : g; b = b < 0 ? 0 : b > 255 ? 255 : b;
                    px[o + x] = p[lut[((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3)]];
                }
            }
        }

        /// <summary>Solid palette colour for text: never the darkest entry unless the text itself is dark.</summary>
        public static int MapText(int c, int pal)
        {
            if (pal <= 0 || pal >= Pals.Length) return c;
            var p = Pals[pal];
            double l = Col.Lum(c);
            if (IsRamp[pal])
            {
                int n = p.Length - 1, idx = (int)Math.Round(l * n);
                if (l > 0.15 && idx < 1) idx = 1;
                if (n == 1 && l > 0.15) idx = 1;
                return p[Math.Min(n, idx)];
            }
            int r = Col.R(c), g = Col.G(c), b = Col.B(c);
            int best = p[Lut(pal)[((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3)]];
            if (l > 0.2 && Col.Lum(best) < 0.15)
            {
                double bl = -1;
                foreach (var q in p) { double ql = Col.Lum(q); if (ql > 0.3 && (bl < 0 || Math.Abs(ql - l) < Math.Abs(bl - l))) { bl = ql; best = q; } }
            }
            return best;
        }

        // ---------------- CRT ----------------
        static int[] crtBuf; static float[] vigX, vigY; static int vigW, vigH;

        /// <summary>Builds a frame S rows per canvas row: dark scanline on the last sub-row, vignette, slight phosphor boost.</summary>
        public static int[] CrtFrame(int[] src, int w, int h, int uiScale, double t)
        {
            int s = Math.Max(2, uiScale);
            if (crtBuf == null || crtBuf.Length != w * h * s) crtBuf = new int[w * h * s];
            if (vigW != w || vigH != h)
            {
                vigW = w; vigH = h; vigX = new float[w]; vigY = new float[h];
                for (int x = 0; x < w; x++) { double u = (x + 0.5) / w * 2 - 1; vigX[x] = (float)(1 - 0.28 * Math.Pow(Math.Abs(u), 3.5)); }
                for (int y = 0; y < h; y++) { double u = (y + 0.5) / h * 2 - 1; vigY[y] = (float)(1 - 0.34 * Math.Pow(Math.Abs(u), 3.0)); }
            }
            float flick = (float)(1.0 + 0.012 * Math.Sin(t * 47));
            for (int y = 0; y < h; y++)
            {
                for (int r = 0; r < s; r++)
                {
                    float line = r == s - 1 ? 0.52f : (r == 0 ? 1.10f : 1.02f);
                    float fy = vigY[y] * line * flick;
                    int so = y * w, d = (y * s + r) * w;
                    for (int x = 0; x < w; x++)
                    {
                        int c = src[so + x];
                        int f = (int)(fy * vigX[x] * 256);
                        int rr = (((c >> 16) & 255) * f) >> 8, gg = (((c >> 8) & 255) * f) >> 8, bb = ((c & 255) * f) >> 8;
                        if (rr > 255) rr = 255; if (gg > 255) gg = 255; if (bb > 255) bb = 255;
                        crtBuf[d + x] = (rr << 16) | (gg << 8) | bb;
                    }
                }
            }
            return crtBuf;
        }

        // ---------------- CD ----------------
        class CdCache { public float[] Rad; public int[] Rainbow, Sheen; public int[] Buf; }
        static readonly Dictionary<int, CdCache> cdCaches = new Dictionary<int, CdCache>();

        public static int[] Cd(Art art, int R, double angle)
        {
            CdCache cc;
            if (!cdCaches.TryGetValue(R, out cc))
            {
                if (cdCaches.Count > 3) cdCaches.Clear();
                cc = new CdCache { Rad = new float[R * R], Rainbow = new int[R * R], Sheen = new int[R * R], Buf = new int[R * R] };
                double half = R / 2.0;
                for (int y = 0; y < R; y++)
                    for (int x = 0; x < R; x++)
                    {
                        double dx = (x + 0.5 - half) / half, dy = (y + 0.5 - half) / half, r = Math.Sqrt(dx * dx + dy * dy);
                        double th = Math.Atan2(dy, dx);
                        double hue = ((th / Math.PI * 180 * 2) + r * 420 + 720) % 360;
                        int i = y * R + x;
                        cc.Rad[i] = (float)r;
                        cc.Rainbow[i] = Col.Lerp(Col.Rgb(205, 210, 220), Col.FromHsv(hue, 0.6, 1.0), 0.75);
                        cc.Sheen[i] = (int)(256 * (0.18 + 0.72 * Math.Pow(Math.Abs(Math.Cos(th - 0.7)), 7)));
                    }
                cdCaches[R] = cc;
            }
            int[] cov = art.Sized(R), o = cc.Buf;
            double ca = Math.Cos(angle), sa = Math.Sin(angle), hf = R / 2.0, step = 1.0 / hf;
            int rim = Col.Rgb(150, 155, 165), hub = Col.Rgb(196, 200, 210), hubEdge = Col.Rgb(150, 154, 162), clear = unchecked((int)0xB4C8D2DC);
            for (int y = 0; y < R; y++)
            {
                double dy = (y + 0.5 - hf) / hf, dx0 = (0.5 - hf) / hf;
                double ux = dx0 * ca - dy * sa, uy = dx0 * sa + dy * ca;
                for (int x = 0; x < R; x++, ux += ca * step, uy += sa * step)
                {
                    int i = y * R + x;
                    float r = cc.Rad[i];
                    if (r > 1 || r < 0.12) { o[i] = 0; continue; }
                    if (r > 0.975) { o[i] = rim; continue; }
                    if (r < 0.16) { o[i] = clear; continue; }
                    if (r < 0.32) { o[i] = r < 0.30 ? hub : hubEdge; continue; }
                    int sx = (int)((ux * 0.5 + 0.5) * R), sy = (int)((uy * 0.5 + 0.5) * R);
                    sx = sx < 0 ? 0 : sx >= R ? R - 1 : sx; sy = sy < 0 ? 0 : sy >= R ? R - 1 : sy;
                    int c = cov[sy * R + sx], rb = cc.Rainbow[i], w = cc.Sheen[i], iw = 256 - w;
                    int rr = (((c >> 16) & 255) * iw + ((rb >> 16) & 255) * w) >> 8;
                    int gg = (((c >> 8) & 255) * iw + ((rb >> 8) & 255) * w) >> 8;
                    int bb = ((c & 255) * iw + (rb & 255) * w) >> 8;
                    o[i] = unchecked((int)0xFF000000) | (rr << 16) | (gg << 8) | bb;
                }
            }
            return o;
        }
        // ---------------- cassette ----------------
        static readonly Canvas cas = new Canvas();

        /// <summary>Renders a pixel cassette (cw x ch art px) and returns where the label stripe is (in art px).</summary>
        public static int[] Cassette(Art art, int cw, int ch, double angle, double progress, int accent, out Rectangle stripe)
        {
            cas.Resize(cw, ch);
            cas.Clear(0);
            int body = Col.Rgb(26, 26, 32), edge = Col.Rgb(70, 70, 82);
            cas.Box(0, 0, cw, ch, body, edge);
            cas.Fill(2, 1, cw - 4, 1, Col.Rgb(56, 56, 66));
            // label with the cover
            int lx = cw * 6 / 100, ly = ch * 8 / 100, lw = cw - 2 * lx, lh = ch * 56 / 100;
            int[] cov = art.Sized(Math.Max(8, lw));
            int S = Math.Max(8, lw), off = (S - lh) / 2;
            for (int y = 0; y < lh; y++)
                for (int x = 0; x < lw; x++)
                {
                    int sy = Math.Max(0, Math.Min(S - 1, y + off));
                    cas.Set(lx + x, ly + y, Col.Mul(cov[sy * S + Math.Min(S - 1, x)], 0.92));
                }
            int sh = Math.Max(6, lh / 5);
            cas.Fill(lx, ly, lw, sh, Col.Mul(accent, 0.85));
            cas.Fill(lx, ly + sh, lw, 1, Col.Mul(accent, 0.5));
            stripe = new Rectangle(lx, ly, lw, sh);
            // tape window
            int wx = cw * 27 / 100, wy = ly + lh * 45 / 100, ww = cw - 2 * wx, wh = lh * 42 / 100;
            cas.Box(wx, wy, ww, wh, Col.Rgb(10, 10, 12), Col.Rgb(90, 90, 100));
            int cy = wy + wh / 2, r1x = wx + ww * 22 / 100, r2x = wx + ww * 78 / 100;
            int rMax = wh / 2 - 1, rMin = Math.Max(2, rMax * 45 / 100), rh = Math.Max(2, rMax * 38 / 100);
            int tl = rMin + (int)((rMax - rMin) * (1 - progress)), tr = rMin + (int)((rMax - rMin) * progress);
            cas.Circle(r1x, cy, tl, Col.Rgb(62, 40, 28));
            cas.Circle(r2x, cy, tr, Col.Rgb(62, 40, 28));
            Hub(r1x, cy, rh, angle);
            Hub(r2x, cy, rh, angle);
            // bottom trapezoid and screws
            int ty = ch * 74 / 100;
            for (int y = ty; y < ch - 1; y++)
            {
                int inset = cw * 16 / 100 - (y - ty) * cw / 100 / 3;
                cas.Fill(inset, y, cw - 2 * inset, 1, Col.Rgb(38, 38, 46));
            }
            cas.Fill(cw * 30 / 100, ch * 86 / 100, 2, 2, Col.Rgb(8, 8, 10));
            cas.Fill(cw * 70 / 100 - 2, ch * 86 / 100, 2, 2, Col.Rgb(8, 8, 10));
            foreach (var pt in new[] { new Point(3, 3), new Point(cw - 5, 3), new Point(3, ch - 5), new Point(cw - 5, ch - 5) })
            {
                cas.Fill(pt.X, pt.Y, 2, 2, Col.Rgb(140, 140, 150));
                cas.Set(pt.X, pt.Y, Col.Rgb(60, 60, 66));
            }
            return cas.P;
        }

        static void Hub(int cx, int cy, int r, double angle)
        {
            cas.Circle(cx, cy, r, Col.Rgb(225, 225, 232));
            cas.Circle(cx, cy, Math.Max(1, r / 3), Col.Rgb(20, 20, 24));
            for (int i = 0; i < 6; i++)
            {
                double a = angle + i * Math.PI / 3;
                cas.Set(cx + (int)Math.Round(Math.Cos(a) * r * 0.7), cy + (int)Math.Round(Math.Sin(a) * r * 0.7), Col.Rgb(40, 40, 46));
            }
        }

        // ---------------- oscilloscope ----------------
        public class Scope
        {
            float[] trail = new float[0]; int tw, th;
            readonly float[] smp = new float[1024];

            public void Draw(Canvas cv, AudioEngine eng, int x, int y, int w, int h, int k, int acc)
            {
                int gw = Math.Max(8, w / k), gh = Math.Max(8, h / k);
                if (tw != gw || th != gh) { tw = gw; th = gh; trail = new float[gw * gh]; }
                for (int i = 0; i < trail.Length; i++) trail[i] *= 0.70f;
                eng.GetRecent(smp);
                float mx = 0.02f; foreach (var s in smp) mx = Math.Max(mx, Math.Abs(s));
                float gain = Math.Min(6f, 0.9f / mx);
                int mid = gh / 2, py = -1;
                for (int gx = 0; gx < gw; gx++)
                {
                    float s = smp[gx * smp.Length / gw] * gain;
                    int gy = Math.Max(0, Math.Min(gh - 1, (int)(mid - s * gh * 0.42)));
                    if (py < 0) py = gy;
                    int a = Math.Min(py, gy), b = Math.Max(py, gy);
                    for (int yy = a; yy <= b; yy++) trail[yy * gw + gx] = 1f;
                    py = gy;
                }
                int grid = Col.Mul(acc, 0.22), white = Col.Rgb(255, 255, 255);
                for (int gy = 0; gy < gh; gy++)
                    for (int gx = 0; gx < gw; gx++)
                    {
                        float v = trail[gy * gw + gx];
                        if (v < 0.03f)
                        {
                            if ((gx % (gw / 8 + 1) == 0 && gy % 2 == 0) || (gy % (gh / 6 + 1) == 0 && gx % 2 == 0) || gy == mid)
                                cv.Fill(x + gx * k, y + gy * k, k, k, grid);
                            continue;
                        }
                        int c = v > 0.92f ? Col.Lerp(acc, white, 0.45) : Col.Lerp(Col.Mul(acc, 0.15), acc, v);
                        cv.Fill(x + gx * k, y + gy * k, k, k, c);
                    }
            }
        }

        // ---------------- backgrounds ----------------
        public class BgFx
        {
            readonly Random rnd = new Random(7);
            double lastT;
            float[] sx = new float[160], sy = new float[160], sz = new float[160];
            float[] dx = new float[110], dy = new float[110], dv = new float[110], dl = new float[110];
            byte[] fire = new byte[0]; int fw, fh;
            string imgPath; int imgW, imgH; List<int[]> frames; List<int> delays; int totalDelay;
            bool init;

            public void Draw(Canvas cv, int x, int y, int w, int h, int k, int mode, string image, int acc, int acc2, double bass, double t)
            {
                double dt = Math.Max(0, Math.Min(0.1, t - lastT)); lastT = t;
                int gw = Math.Max(4, w / k), gh = Math.Max(4, h / k);
                if (!init)
                {
                    init = true;
                    for (int i = 0; i < sx.Length; i++) { sx[i] = (float)(rnd.NextDouble() * 2 - 1); sy[i] = (float)(rnd.NextDouble() * 2 - 1); sz[i] = (float)rnd.NextDouble(); }
                    for (int i = 0; i < dx.Length; i++) { dx[i] = (float)rnd.NextDouble(); dy[i] = (float)rnd.NextDouble(); dv[i] = (float)(0.3 + rnd.NextDouble()); dl[i] = (float)rnd.NextDouble(); }
                }
                switch (mode)
                {
                    case 1: // warp starfield
                        for (int i = 0; i < sx.Length; i++)
                        {
                            sz[i] -= (float)(dt * (0.12 + bass * 0.9));
                            if (sz[i] <= 0.04f) { sx[i] = (float)(rnd.NextDouble() * 2 - 1); sy[i] = (float)(rnd.NextDouble() * 2 - 1); sz[i] = 1f; }
                            int px = (int)(gw / 2 + sx[i] / sz[i] * gw * 0.35), py = (int)(gh / 2 + sy[i] / sz[i] * gh * 0.35);
                            if (px < 0 || py < 0 || px >= gw || py >= gh) { sz[i] = 0; continue; }
                            double br = Math.Min(1, (1 - sz[i]) * 1.3);
                            int c = Col.Lerp(Col.Mul(acc2, 0.3), Col.Lerp(acc, Col.Rgb(255, 255, 255), 0.6), br);
                            int s = sz[i] < 0.25f ? 2 : 1;
                            cv.Fill(x + px * k, y + py * k, k * s, k * s, c);
                        }
                        break;
                    case 2: // rain
                        for (int i = 0; i < dx.Length; i++)
                        {
                            dy[i] += (float)(dt * dv[i] * (0.9 + bass * 1.2));
                            if (dy[i] > 1.05f) { dy[i] = -0.1f; dx[i] = (float)rnd.NextDouble(); }
                            int px = (int)(dx[i] * gw), py = (int)(dy[i] * gh), len = 2 + (int)(dv[i] * 4);
                            int c = Col.Lerp(Col.Mul(acc, 0.35), Col.Rgb(170, 190, 220), 0.35 * dv[i]);
                            for (int j = 0; j < len; j++) if (py - j >= 0 && py - j < gh) cv.Fill(x + px * k, y + (py - j) * k, k, k, c);
                            if (py >= gh - 1) cv.Fill(x + (px - 1) * k, y + (gh - 1) * k, 3 * k, k, c);
                        }
                        break;
                    case 3: // snow
                        for (int i = 0; i < dx.Length; i++)
                        {
                            dy[i] += (float)(dt * (0.05 + dv[i] * 0.08));
                            if (dy[i] > 1.02f) { dy[i] = -0.02f; dx[i] = (float)rnd.NextDouble(); }
                            double wob = Math.Sin(t * (0.8 + dl[i]) + i) * 0.012;
                            int px = (int)((dx[i] + wob) * gw), py = (int)(dy[i] * gh);
                            int s = dv[i] > 1.0f ? 2 : 1;
                            cv.FillBlend(x + px * k, y + py * k, k * s, k * s, Col.Rgb(235, 240, 255), 0.45 + 0.4 * dl[i]);
                        }
                        break;
                    case 4: // doom-style fire, fed by the bass
                        int fgh = Math.Max(8, gh / 2);
                        if (fw != gw || fh != fgh) { fw = gw; fh = fgh; fire = new byte[fw * fh]; }
                        int heat = (int)(20 + 16 * Math.Min(1, bass * 1.4));
                        for (int xx = 0; xx < fw; xx++) fire[(fh - 1) * fw + xx] = (byte)(rnd.Next(3) == 0 ? heat / 2 : heat);
                        for (int yy = 1; yy < fh; yy++)
                            for (int xx = 0; xx < fw; xx++)
                            {
                                int src = yy * fw + xx, r = rnd.Next(4);
                                int dst = src - fw - (r & 1) + 1;
                                if (dst < 0 || dst >= fire.Length) continue;
                                int v = fire[src] - (r >> 1);
                                fire[dst] = (byte)(v < 0 ? 0 : v);
                            }
                        int oy = gh - fh;
                        for (int yy = 0; yy < fh; yy++)
                            for (int xx = 0; xx < fw; xx++)
                            {
                                int v = fire[yy * fw + xx];
                                if (v < 3) continue;
                                double f = v / 36.0;
                                int c = f < 0.33 ? Col.Lerp(Col.Rgb(40, 6, 4), Col.Rgb(190, 30, 10), f * 3)
                                      : f < 0.66 ? Col.Lerp(Col.Rgb(190, 30, 10), Col.Rgb(250, 140, 20), (f - 0.33) * 3)
                                      : Col.Lerp(Col.Rgb(250, 140, 20), Col.Rgb(255, 245, 190), (f - 0.66) * 3);
                                cv.FillBlend(x + xx * k, y + (oy + yy) * k, k, k, Col.Lerp(c, acc, 0.12), Math.Min(0.8, f * 1.2));
                            }
                        break;
                    case 5: // picture / animated GIF, pixelated to the art grid
                        LoadImage(image, gw, gh);
                        if (frames == null || frames.Count == 0) return;
                        int fi = 0;
                        if (frames.Count > 1 && totalDelay > 0)
                        {
                            int ms = (int)(t * 1000) % totalDelay, acc0 = 0;
                            for (fi = 0; fi < frames.Count - 1; fi++) { acc0 += delays[fi]; if (ms < acc0) break; }
                        }
                        var fr = frames[fi];
                        for (int yy = 0; yy < gh; yy++)
                            for (int xx = 0; xx < gw; xx++)
                                cv.Fill(x + xx * k, y + yy * k, k, k, Col.Mul(fr[yy * gw + xx], 0.62));
                        break;
                }
            }

            void LoadImage(string path, int gw, int gh)
            {
                if (path == imgPath && gw == imgW && gh == imgH) return;
                imgPath = path; imgW = gw; imgH = gh; frames = null; delays = null; totalDelay = 0;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                try
                {
                    using (var img = Image.FromFile(path))
                    {
                        frames = new List<int[]>(); delays = new List<int>();
                        int n = 1;
                        var dim = img.FrameDimensionsList.Length > 0 ? new FrameDimension(img.FrameDimensionsList[0]) : null;
                        try { if (dim != null) n = Math.Min(120, img.GetFrameCount(dim)); } catch { n = 1; }
                        byte[] dl = null;
                        try { var pi = img.GetPropertyItem(0x5100); dl = pi.Value; } catch { }
                        for (int i = 0; i < n; i++)
                        {
                            if (n > 1) img.SelectActiveFrame(dim, i);
                            frames.Add(Cover(img, gw, gh));
                            int d = dl != null && dl.Length >= (i + 1) * 4 ? BitConverter.ToInt32(dl, i * 4) * 10 : 100;
                            if (d < 20) d = 100;
                            delays.Add(d); totalDelay += d;
                        }
                    }
                }
                catch { frames = null; }
            }

            static int[] Cover(Image img, int gw, int gh)
            {
                using (var b = new Bitmap(gw, gh, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        double s = Math.Max(gw / (double)img.Width, gh / (double)img.Height);
                        int dw = (int)Math.Ceiling(img.Width * s), dh = (int)Math.Ceiling(img.Height * s);
                        g.DrawImage(img, (gw - dw) / 2, (gh - dh) / 2, dw, dh);
                    }
                    return Img.Pixels(b);
                }
            }
        }
    }
}
