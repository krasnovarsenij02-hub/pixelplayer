// Visual modes: picture-disc vinyl made from the cover, spinning pixel cover (3D / flat),
// "creation" hands (skin / chrome) and the FFT spectrum.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace PixelPlayer
{
    /// <summary>Current cover art plus palette and cached pixelated versions.</summary>
    class Art
    {
        public const int Full = 256;
        public int[] Px;              // Full x Full
        public int Accent, Accent2, Dark;
        readonly Dictionary<int, int[]> cache = new Dictionary<int, int[]>();

        public static Art FromPixels(int[] px)
        {
            var a = new Art { Px = px };
            a.Analyse();
            return a;
        }

        /// <summary>Generated pixel placeholder when a track has no cover.</summary>
        public static Art Placeholder(string seed)
        {
            int h = (seed ?? "").GetHashCode();
            double hue = ((h & 0x7FFFFFFF) % 360);
            int c1 = Col.FromHsv(hue, 0.65, 0.85), c2 = Col.FromHsv((hue + 140) % 360, 0.7, 0.55), bg = Col.FromHsv((hue + 200) % 360, 0.5, 0.16);
            var px = new int[Full * Full];
            for (int y = 0; y < Full; y++)
                for (int x = 0; x < Full; x++)
                {
                    double dx = x - Full / 2.0, dy = y - Full / 2.0, r = Math.Sqrt(dx * dx + dy * dy) / (Full / 2.0);
                    int c = Col.Lerp(Col.Lerp(c2, bg, Math.Min(1, r * 0.9)), bg, y / (double)Full * 0.5);
                    int band = (int)(r * 9) % 2;
                    if (band == 0 && r < 0.95) c = Col.Lerp(c, c1, 0.35);
                    px[y * Full + x] = c;
                }
            // big pixel note in the middle
            string[] note = { "....####", "....####", "....#..#", "....#..#", "....#..#", "....#..#", "....#..#", "#####..#", "#####..#", "#####...", "#####..." };
            int s = 12, ox = Full / 2 - 4 * s, oy = Full / 2 - 6 * s;
            for (int j = 0; j < note.Length; j++)
                for (int i = 0; i < note[j].Length; i++)
                    if (note[j][i] == '#')
                        for (int yy = 0; yy < s; yy++) for (int xx = 0; xx < s; xx++) px[(oy + j * s + yy) * Full + ox + i * s + xx] = Col.Rgb(245, 240, 230);
            return FromPixels(px);
        }

        void Analyse()
        {
            // pick the most "vivid" colours by hue bucket, weighted by saturation * value
            var w = new double[12]; var rs = new double[12]; var gs = new double[12]; var bs = new double[12];
            double lr = 0, lg = 0, lb = 0; int n = 0;
            for (int i = 0; i < Px.Length; i += 7)
            {
                int c = Px[i]; double h, s, v;
                Col.ToHsv(c, out h, out s, out v);
                lr += Col.R(c); lg += Col.G(c); lb += Col.B(c); n++;
                double wt = s * s * v * v;
                int k = (int)(h / 30) % 12;
                w[k] += wt; rs[k] += Col.R(c) * wt; gs[k] += Col.G(c) * wt; bs[k] += Col.B(c) * wt;
            }
            int b1 = 0, b2 = -1;
            for (int k = 1; k < 12; k++) if (w[k] > w[b1]) b1 = k;
            for (int k = 0; k < 12; k++) if (k != b1 && Math.Abs(k - b1) > 1 && Math.Abs(k - b1) < 11 && (b2 < 0 || w[k] > w[b2])) b2 = k;
            int avg = Col.Rgb((int)(lr / n), (int)(lg / n), (int)(lb / n));
            Accent = w[b1] > 0.5 ? Vivid(Col.Rgb((int)(rs[b1] / w[b1]), (int)(gs[b1] / w[b1]), (int)(bs[b1] / w[b1]))) : Vivid(avg);
            Accent2 = b2 >= 0 && w[b2] > w[b1] * 0.08 ? Vivid(Col.Rgb((int)(rs[b2] / w[b2]), (int)(gs[b2] / w[b2]), (int)(bs[b2] / w[b2])))
                                                       : Col.FromHsv(Hue(Accent) + 40 > 360 ? Hue(Accent) - 320 : Hue(Accent) + 40, 0.6, 0.75);
            double hh, ss, vv;
            Col.ToHsv(avg, out hh, out ss, out vv);
            Dark = Col.FromHsv(hh, Math.Min(0.5, ss), 0.09);
        }

        static double Hue(int c) { double h, s, v; Col.ToHsv(c, out h, out s, out v); return h; }

        static int Vivid(int c)
        {
            double h, s, v; Col.ToHsv(c, out h, out s, out v);
            if (s < 0.08) return Col.FromHsv(h, s, Math.Max(0.75, v));
            return Col.FromHsv(h, Math.Max(0.55, Math.Min(0.9, s * 1.2)), Math.Max(0.78, v));
        }

        public int[] Sized(int r)
        {
            int[] a;
            if (cache.TryGetValue(r, out a)) return a;
            if (cache.Count > 8) cache.Clear();
            a = r == Full ? Px : Img.Down(Px, Full, Full, r, r);
            cache[r] = a;
            return a;
        }
    }

    static class Fx
    {
        // ---------------- vinyl / picture disc ----------------
        /// <summary>style: 0 picture disc, 1 classic black vinyl (cover only on the label), 2 coloured translucent vinyl.</summary>
        public static int VinylStyle;

        static int[] discBuf, coverBuf, miniBuf, flatBuf;

        /// <summary>Per-size precomputed disc geometry: zone, groove/gap darkening and fixed light sheen.</summary>
        class DiscCache { public byte[] Z; public int[] Mul; public int[] Sh; public int[] Fixed; }
        static readonly Dictionary<int, DiscCache> discCaches = new Dictionary<int, DiscCache>();

        static DiscCache DiscPre(int R)
        {
            DiscCache dc;
            if (discCaches.TryGetValue(R, out dc)) return dc;
            if (discCaches.Count > 3) discCaches.Clear();
            dc = new DiscCache { Z = new byte[R * R], Mul = new int[R * R], Sh = new int[R * R], Fixed = new int[R * R] };
            double half = R / 2.0;
            for (int y = 0; y < R; y++)
                for (int x = 0; x < R; x++)
                {
                    int i = y * R + x;
                    double dx = (x + 0.5 - half) / half, dy = (y + 0.5 - half) / half, r = Math.Sqrt(dx * dx + dy * dy);
                    if (r > 1.0) { dc.Z[i] = 0; continue; }
                    if (r > 0.965) { dc.Z[i] = 1; dc.Fixed[i] = Col.Lerp(Col.Rgb(8, 8, 10), Col.Rgb(40, 40, 48), dy < 0 ? 0.6 : 0.15); continue; }
                    if (r > 0.385)
                    {
                        dc.Z[i] = 2;
                        double m = (((int)(r * R * 0.5)) & 1) == 0 ? 0.84 : 1.0;
                        for (int gi = 0; gi < Gaps.Length; gi++) if (Math.Abs(r - Gaps[gi]) < 0.75 / half) m *= 0.55;
                        double cth = Math.Abs(Math.Cos(Math.Atan2(dy, dx) + 0.75));
                        double sh = Math.Max(0, (Math.Pow(cth, 14) * 0.30 + Math.Pow(cth, 60) * 0.25) * (1 - Math.Abs(r - 0.68) * 1.6));
                        dc.Mul[i] = (int)(m * 256); dc.Sh[i] = (int)(sh * 256);
                        continue;
                    }
                    if (r > 0.36) { dc.Z[i] = 1; dc.Fixed[i] = Col.Rgb(20, 20, 24); continue; }
                    if (r < 0.035) { dc.Z[i] = 1; dc.Fixed[i] = Col.Rgb(6, 6, 8); continue; }
                    if (r < 0.06) { dc.Z[i] = 1; dc.Fixed[i] = Col.Rgb(190, 192, 200); continue; }
                    dc.Z[i] = 3;
                }
            discCaches[R] = dc;
            return dc;
        }

        public static int[] Disc(Art art, int R, double angle, double bass)
        {
            var o = Scratch(ref discBuf, R * R);
            var dc = DiscPre(R);
            int[] cov = art.Sized(R);
            double ca = Math.Cos(angle), sa = Math.Sin(angle), half = R / 2.0;
            // vinyl tint: result = base*wb + cover*wc (weights out of 256)
            int baseC, wc;
            if (VinylStyle == 1) { baseC = Col.Lerp(Col.Rgb(14, 14, 18), Col.Rgb(40, 40, 48), 0.3); wc = 0; }
            else if (VinylStyle == 2) { baseC = Col.Mul(art.Accent, 0.55); wc = 46; }
            else { baseC = Col.Rgb(14, 14, 18); wc = 97; }
            int wb = 256 - wc, br = Col.R(baseC) * wb, bg = Col.G(baseC) * wb, bb = Col.B(baseC) * wb;
            double step = 1.0 / half;
            for (int y = 0; y < R; y++)
            {
                double dy = (y + 0.5 - half) / half, dx0 = (0.5 - half) / half;
                double ux = dx0 * ca - dy * sa, uy = dx0 * sa + dy * ca;
                int row = y * R;
                for (int x = 0; x < R; x++, ux += ca * step, uy += sa * step)
                {
                    int i = row + x;
                    byte z = dc.Z[i];
                    if (z == 0) continue;
                    if (z == 1) { o[i] = dc.Fixed[i]; continue; }
                    if (z == 3)
                    {
                        int lx = (int)((ux / 0.36 * 0.5 + 0.5) * R), ly = (int)((uy / 0.36 * 0.5 + 0.5) * R);
                        o[i] = cov[Clamp(ly, R) * R + Clamp(lx, R)];
                        continue;
                    }
                    int c = cov[Clamp((int)((uy * 0.5 + 0.5) * R), R) * R + Clamp((int)((ux * 0.5 + 0.5) * R), R)];
                    int m = dc.Mul[i], s = dc.Sh[i];
                    int r = ((br + ((c >> 16) & 255) * wc) >> 8) * m >> 8;
                    int g = ((bg + ((c >> 8) & 255) * wc) >> 8) * m >> 8;
                    int b = ((bb + (c & 255) * wc) >> 8) * m >> 8;
                    r += (255 - r) * s >> 8; g += (255 - g) * s >> 8; b += (255 - b) * s >> 8;
                    o[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
                }
            }
            return o;
        }
        static int[] Scratch(ref int[] b, int n) { if (b == null || b.Length != n) b = new int[n]; else Array.Clear(b, 0, n); return b; }
        static readonly double[] Gaps = { 0.52, 0.66, 0.80 };
        static int Clamp(int v, int n) { return v < 0 ? 0 : v >= n ? n - 1 : v; }

        // ---------------- spinning cover ----------------
        /// <summary>Cover spinning around the vertical axis with perspective and a floor reflection.
        /// Output is R wide and H = R + R/3 tall.</summary>
        public static int[] Cover3D(Art art, int R, double angle, bool reflection)
        {
            int H = reflection ? R + R / 3 : R;
            int[] o;
            if (reflection) o = Scratch(ref coverBuf, R * H); else o = Scratch(ref miniBuf, R * H);
            int[] cov = art.Sized(R);
            double ca = Math.Cos(angle), sa = Math.Sin(angle), p = 0.38, half = R / 2.0;
            double inner = 0.86; // cover uses 86% of the box so the perspective fits
            bool back = ca < 0;
            double shade = 0.5 + 0.5 * Math.Abs(ca);
            for (int x = 0; x < R; x++)
            {
                double sx = (x + 0.5 - half) / half / inner;
                double den = ca - sx * sa * p;
                if (Math.Abs(den) < 1e-4) continue;
                double u = sx / den;
                if (u < -1 || u > 1) continue;
                double scale = 1.0 / (1 + u * sa * p);
                double su = back ? -u : u;
                int cx = Clamp((int)((su * 0.5 + 0.5) * R), R);
                double edge = 1 - Math.Abs(u);
                for (int y = 0; y < R; y++)
                {
                    double sy = (y + 0.5 - half) / half / inner;
                    double v = sy / scale;
                    if (v < -1 || v > 1) continue;
                    int cy = Clamp((int)((v * 0.5 + 0.5) * R), R);
                    int c = cov[cy * R + cx];
                    double f = back ? shade * 0.55 : shade;
                    if (edge < 0.025 || Math.Abs(v) > 0.985) f *= 0.6;
                    o[y * R + x] = Col.Mul(c, f);
                    if (reflection)
                    {
                        // mirror under the bottom edge of this column
                        double bottom = half + scale * half * inner;
                        int ry = (int)(2 * bottom - y - 1);
                        if (ry >= R && ry < H)
                        {
                            double fade = 1 - (ry - bottom) / (H - bottom + 1);
                            if (fade > 0)
                                o[ry * R + x] = ((int)(fade * fade * 90) << 24) | (Col.Mul(c, f * 0.8) & 0xFFFFFF);
                        }
                    }
                }
            }
            return o;
        }

        /// <summary>Square cover rotating in the screen plane, rounded corners.</summary>
        public static int[] CoverFlat(Art art, int R, double angle)
        {
            var o = Scratch(ref flatBuf, R * R);
            int S = (int)(R * 0.70);
            int[] cov = art.Sized(S);
            double ca = Math.Cos(-angle), sa = Math.Sin(-angle), half = R / 2.0, sh = S / 2.0, rr = S * 0.08;
            for (int y = 0; y < R; y++)
                for (int x = 0; x < R; x++)
                {
                    double dx = x + 0.5 - half, dy = y + 0.5 - half;
                    double u = dx * ca - dy * sa + sh, v = dx * sa + dy * ca + sh;
                    if (u < 0 || v < 0 || u >= S || v >= S) continue;
                    double cxd = Math.Max(0, Math.Max(rr - u, u - (S - rr))), cyd = Math.Max(0, Math.Max(rr - v, v - (S - rr)));
                    if (cxd * cxd + cyd * cyd > rr * rr) continue;
                    int c = cov[(int)v * S + (int)u];
                    if (u < 1.2 || v < 1.2) c = Col.Add(c, 0.12);
                    else if (u > S - 1.2 || v > S - 1.2) c = Col.Mul(c, 0.7);
                    o[y * R + x] = c;
                }
            return o;
        }

        // ---------------- hands ----------------
        static int[] handL, handR; static int hlw, hlh, hrw, hrh;
        static readonly Dictionary<string, int[]> handCache = new Dictionary<string, int[]>();

        static void LoadHands()
        {
            if (handL != null) return;
            var asm = Assembly.GetExecutingAssembly();
            handL = LoadRes(asm, "hand_left.png", out hlw, out hlh);
            handR = LoadRes(asm, "hand_right.png", out hrw, out hrh);
            TipYL = Tip(handL, hlw, hlh, true);
            TipYR = Tip(handR, hrw, hrh, false);
        }

        /// <summary>Vertical position (0..1) of the fingertip: the outermost opaque column toward the centre.</summary>
        public static double TipYL = 0.5, TipYR = 0.5;
        public static void EnsureHands() { LoadHands(); }

        static double Tip(int[] px, int w, int h, bool left)
        {
            for (int k = 0; k < w; k++)
            {
                int x = left ? w - 1 - k : k;
                double sum = 0; int n = 0;
                for (int y = 0; y < h; y++) if (((px[y * w + x] >> 24) & 255) > 120) { sum += y; n++; }
                if (n > 0) return sum / n / h;
            }
            return 0.5;
        }

        static int[] LoadRes(Assembly asm, string name, out int w, out int h)
        {
            w = h = 1;
            using (var s = asm.GetManifestResourceStream(name))
            {
                if (s == null) return new int[1];
                using (var bmp = new Bitmap(s))
                using (var b2 = new Bitmap(bmp.Width, bmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(b2)) g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
                    var px = Img.Pixels(b2);
                    // crop to opaque bounds
                    int x0 = b2.Width, y0 = b2.Height, x1 = 0, y1 = 0;
                    for (int y = 0; y < b2.Height; y++)
                        for (int x = 0; x < b2.Width; x++)
                            if (((px[y * b2.Width + x] >> 24) & 255) > 40) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
                    if (x1 < x0) { w = b2.Width; h = b2.Height; return px; }
                    w = x1 - x0 + 1; h = y1 - y0 + 1;
                    var c = new int[w * h];
                    for (int y = 0; y < h; y++) Array.Copy(px, (y0 + y) * b2.Width + x0, c, y * w, w);
                    return c;
                }
            }
        }

        public static int HandHeight(bool left, int width)
        {
            LoadHands();
            int sw = left ? hlw : hrw, sh = left ? hlh : hrh;
            return Math.Max(1, (int)Math.Round(width * (double)sh / sw));
        }

        /// <summary>Returns a pixelated hand of the requested width; style 0 skin, 1 chrome.</summary>
        public static int[] Hand(bool left, int width, int style, out int height)
        {
            LoadHands();
            int sw = left ? hlw : hrw, sh = left ? hlh : hrh;
            height = Math.Max(1, (int)Math.Round(width * (double)sh / sw));
            string key = (left ? "L" : "R") + width + "_" + style + "_" + SkinTone + "_" + NeonColor;
            int[] o;
            if (handCache.TryGetValue(key, out o)) return o;
            if (handCache.Count > 12) handCache.Clear();
            o = Img.Down(left ? handL : handR, sw, sh, width, height);
            for (int i = 0; i < o.Length; i++)
            {
                int c = o[i], a = (c >> 24) & 255;
                if (a < 110) { o[i] = 0; continue; }
                o[i] = style == 1 ? Chrome(c) : style == 2 ? Gold(c) : style == 3 ? Neon(c) : Skin(c);
            }
            // 1px outline for a crisp sprite look (glowing accent outline for neon)
            var outl = (int[])o.Clone();
            int edge = style == 1 ? Col.Rgb(30, 32, 38) : style == 2 ? Col.Rgb(70, 45, 10) : style == 3 ? NeonColor : Col.Rgb(70, 40, 28);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (o[y * width + x] != 0) continue;
                    bool near = (x > 0 && o[y * width + x - 1] != 0) || (x < width - 1 && o[y * width + x + 1] != 0) ||
                                (y > 0 && o[(y - 1) * width + x] != 0) || (y < height - 1 && o[(y + 1) * width + x] != 0);
                    if (near) outl[y * width + x] = edge;
                }
            handCache[key] = outl;
            return outl;
        }

        /// <summary>0 light, 1 original fresco, 2 tan, 3 dark.</summary>
        public static int SkinTone = 1;
        public static int NeonColor = Col.Rgb(80, 200, 255);
        static readonly int[][] Tones = {
            new[] { Col.Rgb(95, 58, 45), Col.Rgb(228, 176, 145), Col.Rgb(255, 228, 205) },
            null,
            new[] { Col.Rgb(70, 40, 24), Col.Rgb(172, 112, 72), Col.Rgb(232, 182, 140) },
            new[] { Col.Rgb(34, 20, 14), Col.Rgb(108, 68, 44), Col.Rgb(186, 140, 108) } };

        static int Ramp(int[] t, double l)
        {
            return l < 0.5 ? Col.Lerp(t[0], t[1], l / 0.5) : Col.Lerp(t[1], t[2], (l - 0.5) / 0.5);
        }

        static int Gold(int c)
        {
            double l = Col.Lum(c);
            double v = 0.5 + 0.5 * Math.Sin(l * 10.0 - 1.8);
            double k = Math.Max(0, Math.Min(1, 0.55 * v + 0.45 * l));
            return Ramp(new[] { Col.Rgb(60, 34, 6), Col.Rgb(205, 145, 35), Col.Rgb(255, 236, 150) }, k);
        }

        static int Neon(int c)
        {
            double l = Col.Lum(c);
            return Col.Lerp(Col.Rgb(8, 8, 14), NeonColor, Math.Pow(l, 3) * 0.45);
        }

        static int Skin(int c)
        {
            if (SkinTone != 1 && SkinTone >= 0 && SkinTone < Tones.Length) return Ramp(Tones[SkinTone], Math.Min(1, Col.Lum(c) * 1.15));
            // warm the fresco tones a little and posterize lightly
            double l = Col.Lum(c);
            int r = Col.R(c), g = Col.G(c), b = Col.B(c);
            int warm = Col.Rgb((int)(r * 1.06 + 6), (int)(g * 0.98), (int)(b * 0.88));
            int q = 24;
            int rr = Col.R(warm) / q * q + q / 2, gg = Col.G(warm) / q * q + q / 2, bb = Col.B(warm) / q * q + q / 2;
            return Col.Lerp(Col.Rgb(rr, gg, bb), warm, l > 0.75 ? 0.6 : 0.3);
        }

        static int Chrome(int c)
        {
            double l = Col.Lum(c);
            // banded "liquid metal" response: dark folds, hot highlights
            double v = 0.5 + 0.5 * Math.Sin(l * 12.0 - 2.0);
            double k = 0.04 + 0.96 * (0.6 * v + 0.4 * Math.Pow(l, 1.2));
            k = k * k * (3 - 2 * k);                       // S-curve: deep blacks, hot whites
            if (l > 0.80) k = Math.Min(1, k + 0.3);
            int q = (int)(k * 255);
            q = q / 20 * 20 + 10;
            return Col.Rgb((int)(q * 0.96), (int)(q * 0.98), Math.Min(255, q + 8));
        }

        // ---------------- spectrum ----------------
        public class Spectrum
        {
            const int N = 2048;
            readonly float[] buf = new float[N];
            readonly double[] re = new double[N], im = new double[N], win = new double[N];
            public double[] Bars = new double[48], Peaks = new double[48];
            public double Bass, Level;

            public Spectrum()
            {
                for (int i = 0; i < N; i++) win[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1));
            }

            public void Update(AudioEngine eng, int count, double dt, bool active)
            {
                if (Bars.Length != count) { Bars = new double[count]; Peaks = new double[count]; }
                if (!active)
                {
                    for (int i = 0; i < count; i++) { Bars[i] *= Math.Pow(0.02, dt); Peaks[i] = Math.Max(0, Peaks[i] - dt * 0.6); }
                    Bass *= Math.Pow(0.05, dt); Level *= Math.Pow(0.05, dt);
                    return;
                }
                eng.GetRecent(buf);
                double rms = 0;
                for (int i = 0; i < N; i++) { re[i] = buf[i] * win[i]; im[i] = 0; rms += buf[i] * buf[i]; }
                Level = Level * 0.7 + 0.3 * Math.Min(1, Math.Sqrt(rms / N) * 3.5);
                FFT(re, im);
                int rate = Math.Max(8000, eng.SampleRate);
                double fLo = 35, fHi = Math.Min(16000, rate / 2.0 - 500);
                for (int b = 0; b < count; b++)
                {
                    double f0 = fLo * Math.Pow(fHi / fLo, b / (double)count), f1 = fLo * Math.Pow(fHi / fLo, (b + 1) / (double)count);
                    int i0 = Math.Max(1, (int)(f0 * N / rate)), i1 = Math.Max(i0 + 1, (int)(f1 * N / rate));
                    double m = 0;
                    for (int i = i0; i < i1 && i < N / 2; i++) m = Math.Max(m, Math.Sqrt(re[i] * re[i] + im[i] * im[i]));
                    m /= N / 4.0;
                    double db = 20 * Math.Log10(m + 1e-9);
                    double tilt = 2.2 * Math.Log(f0 / fLo + 1, 2) * 0.55;      // lift highs a bit, like most analysers
                    double v = Math.Max(0, Math.Min(1, (db + tilt + 62) / 56));
                    double old = Bars[b];
                    Bars[b] = v > old ? old + (v - old) * 0.65 : Math.Max(v, old - dt * 1.6);
                    if (Bars[b] >= Peaks[b]) Peaks[b] = Bars[b]; else Peaks[b] = Math.Max(0, Peaks[b] - dt * 0.45);
                }
                int nb = Math.Max(1, count / 10);
                double bs = 0; for (int i = 0; i < nb; i++) bs += Bars[i];
                bs /= nb;
                Bass = bs > Bass ? Bass + (bs - Bass) * 0.6 : Bass + (bs - Bass) * 0.15;
            }

            static void FFT(double[] re, double[] im)
            {
                int n = re.Length;
                for (int i = 1, j = 0; i < n; i++)
                {
                    int bit = n >> 1;
                    for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                    j ^= bit;
                    if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
                }
                for (int len = 2; len <= n; len <<= 1)
                {
                    double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
                    for (int i = 0; i < n; i += len)
                    {
                        double cr = 1, ci = 0;
                        for (int k = 0; k < len / 2; k++)
                        {
                            int a = i + k, b = a + len / 2;
                            double xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                            re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
                            double t = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = t;
                        }
                    }
                }
            }
        }
    }
}
