// Pixel canvas (int ARGB framebuffer) with crisp primitives, colour helpers, pixel icons and image loading.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PixelPlayer
{
    static class Col
    {
        public static int Rgb(int r, int g, int b)
        {
            r = r < 0 ? 0 : r > 255 ? 255 : r; g = g < 0 ? 0 : g > 255 ? 255 : g; b = b < 0 ? 0 : b > 255 ? 255 : b;
            return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        }
        public static int R(int c) { return (c >> 16) & 255; }
        public static int G(int c) { return (c >> 8) & 255; }
        public static int B(int c) { return c & 255; }
        public static int A(int c) { return (c >> 24) & 255; }
        public static int Lerp(int a, int b, double t)
        {
            if (t <= 0) return a | unchecked((int)0xFF000000);
            if (t >= 1) return b | unchecked((int)0xFF000000);
            return Rgb((int)(R(a) + (R(b) - R(a)) * t), (int)(G(a) + (G(b) - G(a)) * t), (int)(B(a) + (B(b) - B(a)) * t));
        }
        public static int Mul(int c, double f) { return Rgb((int)(R(c) * f), (int)(G(c) * f), (int)(B(c) * f)); }
        public static int Add(int c, double v) { int d = (int)(v * 255); return Rgb(R(c) + d, G(c) + d, B(c) + d); }
        public static double Lum(int c) { return (0.299 * R(c) + 0.587 * G(c) + 0.114 * B(c)) / 255.0; }

        public static void ToHsv(int c, out double h, out double s, out double v)
        {
            double r = R(c) / 255.0, g = G(c) / 255.0, b = B(c) / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max; s = max == 0 ? 0 : d / max; h = 0;
            if (d > 0)
            {
                if (max == r) h = ((g - b) / d) % 6; else if (max == g) h = (b - r) / d + 2; else h = (r - g) / d + 4;
                h *= 60; if (h < 0) h += 360;
            }
        }
        public static int FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Rgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
        }
    }

    class Canvas
    {
        public int W, H;
        public int[] P = new int[0];
        int cx0, cy0, cx1, cy1; // clip

        public void Resize(int w, int h)
        {
            W = Math.Max(1, w); H = Math.Max(1, h);
            if (P.Length != W * H) P = new int[W * H];
            NoClip();
        }
        public void Clip(int x, int y, int w, int h) { cx0 = Math.Max(0, x); cy0 = Math.Max(0, y); cx1 = Math.Min(W, x + w); cy1 = Math.Min(H, y + h); }
        public void NoClip() { cx0 = 0; cy0 = 0; cx1 = W; cy1 = H; }
        public Rectangle ClipRect { get { return new Rectangle(cx0, cy0, Math.Max(0, cx1 - cx0), Math.Max(0, cy1 - cy0)); } }

        public void Clear(int c) { for (int i = 0; i < P.Length; i++) P[i] = c; }

        public void Fill(int x, int y, int w, int h, int c)
        {
            int x0 = Math.Max(x, cx0), y0 = Math.Max(y, cy0), x1 = Math.Min(x + w, cx1), y1 = Math.Min(y + h, cy1);
            for (int yy = y0; yy < y1; yy++) { int o = yy * W; for (int xx = x0; xx < x1; xx++) P[o + xx] = c; }
        }

        public void FillBlend(int x, int y, int w, int h, int c, double a)
        {
            int x0 = Math.Max(x, cx0), y0 = Math.Max(y, cy0), x1 = Math.Min(x + w, cx1), y1 = Math.Min(y + h, cy1);
            for (int yy = y0; yy < y1; yy++) { int o = yy * W; for (int xx = x0; xx < x1; xx++) P[o + xx] = Col.Lerp(P[o + xx], c, a); }
        }

        public void Set(int x, int y, int c) { if (x >= cx0 && y >= cy0 && x < cx1 && y < cy1) P[y * W + x] = c; }
        public void Blend(int x, int y, int c, double a) { if (x >= cx0 && y >= cy0 && x < cx1 && y < cy1) { int i = y * W + x; P[i] = Col.Lerp(P[i], c, a); } }

        public void Frame(int x, int y, int w, int h, int c)
        {
            Fill(x, y, w, 1, c); Fill(x, y + h - 1, w, 1, c); Fill(x, y, 1, h, c); Fill(x + w - 1, y, 1, h, c);
        }

        /// <summary>Pixel-art rounded box: 1px corners cut.</summary>
        public void Box(int x, int y, int w, int h, int fill, int border)
        {
            Fill(x + 1, y + 1, w - 2, h - 2, fill);
            Fill(x + 1, y, w - 2, 1, border); Fill(x + 1, y + h - 1, w - 2, 1, border);
            Fill(x, y + 1, 1, h - 2, border); Fill(x + w - 1, y + 1, 1, h - 2, border);
        }

        public void Line(int x0, int y0, int x1, int y1, int c, int thick)
        {
            int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx + dy;
            int h = thick / 2;
            while (true)
            {
                if (thick <= 1) Set(x0, y0, c); else Fill(x0 - h, y0 - h, thick, thick, c);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        public void Circle(int cx, int cy, int r, int c)
        {
            for (int y = -r; y <= r; y++)
            {
                int w = (int)Math.Sqrt(Math.Max(0, r * r - y * y + r * 0.8));
                Fill(cx - w, cy + y, 2 * w + 1, 1, c);
            }
        }

        public void RingBlend(int cx, int cy, double r0, double r1, int c, double a)
        {
            int R = (int)Math.Ceiling(r1);
            for (int y = -R; y <= R; y++)
                for (int x = -R; x <= R; x++)
                {
                    double d = Math.Sqrt(x * x + y * y);
                    if (d < r0 || d > r1) continue;
                    double t = 1 - (d - r0) / Math.Max(1e-6, r1 - r0);
                    Blend(cx + x, cy + y, c, a * t);
                }
        }

        /// <summary>Nearest-neighbour blit with an integer scale. Pixels with alpha 0 are skipped.</summary>
        public void Blit(int[] src, int sw, int sh, int dx, int dy, int k)
        {
            for (int y = 0; y < sh; y++)
            {
                int oy = dy + y * k;
                if (oy + k <= cy0 || oy >= cy1) continue;
                for (int x = 0; x < sw; x++)
                {
                    int c = src[y * sw + x];
                    int a = (c >> 24) & 255;
                    if (a == 0) continue;
                    int ox = dx + x * k;
                    if (a == 255) Fill(ox, oy, k, k, c);
                    else FillBlend(ox, oy, k, k, c | unchecked((int)0xFF000000), a / 255.0);
                }
            }
        }

        /// <summary>Draws a pixel icon from rows of '#' (main colour) and '+' (secondary).</summary>
        public void Icon(string[] rows, int x, int y, int c, int c2)
        {
            for (int j = 0; j < rows.Length; j++)
                for (int i = 0; i < rows[j].Length; i++)
                {
                    char ch = rows[j][i];
                    if (ch == '#') Set(x + i, y + j, c);
                    else if (ch == '+') Set(x + i, y + j, c2);
                }
        }

        public void CopyTo(Bitmap bmp)
        {
            var d = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            if (d.Stride == W * 4) Marshal.Copy(P, 0, d.Scan0, W * H);
            else for (int y = 0; y < H; y++) Marshal.Copy(P, y * W, d.Scan0 + y * d.Stride, W);
            bmp.UnlockBits(d);
        }
    }

    static class Icons
    {
        public static readonly string[] Play = { "#    ", "###  ", "#####", "###  ", "#    " };
        public static readonly string[] PlayBig = { "##     ", "####   ", "###### ", "#######", "###### ", "####   ", "##     " };
        public static readonly string[] PauseBig = { "## ##", "## ##", "## ##", "## ##", "## ##", "## ##", "## ##" };
        public static readonly string[] Next = { "#   # #", "##  # #", "### # #", "##### #", "### # #", "##  # #", "#   # #" };
        public static readonly string[] Prev = { "# #   #", "# #  ##", "# # ###", "# #####", "# # ###", "# #  ##", "# #   #" };
        public static readonly string[] Shuffle = { "##   ##", "  # #  ", "   #  ", "  # #  ", "##   ##" };
        public static readonly string[] Repeat = { " ##### ", "#     #", "#     #", "#  ## #", " ### ##" };
        public static readonly string[] RepeatOne = { " ##### ", "#  #  #", "# ##  #", "#  #  #", " ### ##" };
        public static readonly string[] Vol = { "   #  ", "  ##  ", "####+ ", "####  +", "####+ ", "  ##  ", "   #  " };
        public static readonly string[] Close = { "#   #", " # # ", "  #  ", " # # ", "#   #" };
        public static readonly string[] Max = { "#####", "#   #", "#   #", "#   #", "#####" };
        public static readonly string[] Min = { "     ", "     ", "     ", "     ", "#####" };
        public static readonly string[] Plus = { "  #  ", "  #  ", "#####", "  #  ", "  #  " };
        public static readonly string[] Refresh = { " ### ", "#   #", "#  ##", "#    ", " ### " };
        public static readonly string[] Note = { "  ####", "  #  #", "  #  #", "###  #", "### ###", "    ###" };
        public static readonly string[] Cloud = { "   ##    ", "  #  ##  ", " #     # ", "#       #", "#########" };
        public static readonly string[] Folder = { "###    ", "#  ####", "#     #", "#     #", "#######" };
        public static readonly string[] Logo = {
            "  ++++++  ",
            " +######+ ",
            "+##++++##+",
            "+#+####+#+",
            "+#+#++#+#+",
            "+#+#++#+#+",
            "+#+####+#+",
            "+##++++##+",
            " +######+ ",
            "  ++++++  " };
    }

    static class Img
    {
        /// <summary>Decodes image bytes and returns a centre-cropped square ARGB array of the given size (area averaged).</summary>
        public static int[] SquareFromBytes(byte[] data, int size)
        {
            if (data == null || data.Length < 16) return null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var img = Image.FromStream(ms, false, false))
                    return Square(img, size);
            }
            catch { return null; }
        }

        public static int[] Square(Image img, int size)
        {
            int s = Math.Min(img.Width, img.Height);
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                        g.DrawImage(img, new Rectangle(0, 0, size, size), (img.Width - s) / 2, (img.Height - s) / 2, s, s, GraphicsUnit.Pixel, ia);
                    }
                }
                return Pixels(bmp);
            }
        }

        public static int[] Pixels(Bitmap bmp)
        {
            var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new int[bmp.Width * bmp.Height];
            for (int y = 0; y < bmp.Height; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * bmp.Width, bmp.Width);
            bmp.UnlockBits(d);
            return px;
        }

        /// <summary>Area-average downscale of a square ARGB array (premultiplied-correct for alpha).</summary>
        public static int[] Down(int[] src, int sw, int sh, int dw, int dh)
        {
            var dst = new int[dw * dh];
            for (int y = 0; y < dh; y++)
            {
                int y0 = y * sh / dh, y1 = Math.Max(y0 + 1, (y + 1) * sh / dh);
                for (int x = 0; x < dw; x++)
                {
                    int x0 = x * sw / dw, x1 = Math.Max(x0 + 1, (x + 1) * sw / dw);
                    long r = 0, g = 0, b = 0, a = 0; int n = 0;
                    for (int yy = y0; yy < y1; yy++)
                        for (int xx = x0; xx < x1; xx++)
                        {
                            int c = src[yy * sw + xx], ca = (c >> 24) & 255;
                            r += ((c >> 16) & 255) * ca; g += ((c >> 8) & 255) * ca; b += (c & 255) * ca; a += ca; n++;
                        }
                    if (a == 0) { dst[y * dw + x] = 0; continue; }
                    dst[y * dw + x] = ((int)(a / n) << 24) | ((int)(r / a) << 16) | ((int)(g / a) << 8) | (int)(b / a);
                }
            }
            return dst;
        }
    }
}
