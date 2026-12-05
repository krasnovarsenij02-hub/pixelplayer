// Minimal tag + cover readers: ID3v2 (mp3), FLAC Vorbis comments/PICTURE, MP4 ilst (m4a/aac/alac),
// folder images. Everything here is best-effort and never throws.
using System;
using System.IO;
using System.Text;

namespace PixelPlayer
{
    static class Tags
    {
        static readonly Encoding Cp1251 = GetEnc(1251);
        static Encoding GetEnc(int cp) { try { return Encoding.GetEncoding(cp); } catch { return Encoding.Default; } }

        public static void Read(string path, out string title, out string artist, out string album)
        {
            title = artist = album = null;
            byte[] cover;
            try { ReadAll(path, false, out title, out artist, out album, out cover); } catch { }
            if (string.IsNullOrEmpty(title))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                int i = name.IndexOf(" - ", StringComparison.Ordinal);
                if (i < 0) i = name.IndexOf(" – ", StringComparison.Ordinal);
                if (i > 0 && string.IsNullOrEmpty(artist)) { artist = name.Substring(0, i).Trim(); title = name.Substring(i + 3).Trim(); }
                else title = name;
            }
        }

        public static byte[] ReadCover(string path)
        {
            string t, a, al; byte[] cover = null;
            try { ReadAll(path, true, out t, out a, out al, out cover); } catch { }
            if (cover != null) return cover;
            try
            {
                string dir = Path.GetDirectoryName(path);
                foreach (var n in new[] { "cover", "folder", "front", "album", "Cover", "Folder" })
                    foreach (var e in new[] { ".jpg", ".jpeg", ".png" })
                    {
                        string f = Path.Combine(dir, n + e);
                        if (File.Exists(f)) return File.ReadAllBytes(f);
                    }
                foreach (var f in Directory.GetFiles(dir, "*.jpg")) return File.ReadAllBytes(f);
                foreach (var f in Directory.GetFiles(dir, "*.png")) return File.ReadAllBytes(f);
            }
            catch { }
            return null;
        }

        static void ReadAll(string path, bool wantCover, out string title, out string artist, out string album, out byte[] cover)
        {
            title = artist = album = null; cover = null;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096))
            {
                var head = new byte[12];
                if (fs.Read(head, 0, 12) < 12) return;
                if (head[0] == 'I' && head[1] == 'D' && head[2] == '3') { Id3(fs, head, wantCover, ref title, ref artist, ref album, ref cover); return; }
                if (head[0] == 'f' && head[1] == 'L' && head[2] == 'a' && head[3] == 'C') { Flac(fs, wantCover, ref title, ref artist, ref album, ref cover); return; }
                if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p') { Mp4(fs, wantCover, ref title, ref artist, ref album, ref cover); return; }
            }
        }

        // ---------------- ID3v2 ----------------
        static void Id3(FileStream fs, byte[] h, bool wantCover, ref string title, ref string artist, ref string album, ref byte[] cover)
        {
            int ver = h[3];
            int size = (h[6] << 21) | (h[7] << 14) | (h[8] << 7) | h[9];
            if (size <= 0 || size > 64 * 1024 * 1024) return;
            if (ver < 3) return;
            fs.Position = 10;
            var tag = new byte[size];
            int got = fs.Read(tag, 0, size);
            int p = 0;
            if ((h[5] & 0x40) != 0 && got > 4) // extended header
            {
                int ext = ver == 4 ? ((tag[0] << 21) | (tag[1] << 14) | (tag[2] << 7) | tag[3]) : ((tag[0] << 24) | (tag[1] << 16) | (tag[2] << 8) | tag[3]) + 4;
                p = Math.Max(0, ext);
            }
            while (p + 10 <= got)
            {
                if (tag[p] == 0) break;
                string id = Encoding.ASCII.GetString(tag, p, 4);
                int fsz = ver == 4 ? ((tag[p + 4] << 21) | (tag[p + 5] << 14) | (tag[p + 6] << 7) | tag[p + 7])
                                   : ((tag[p + 4] << 24) | (tag[p + 5] << 16) | (tag[p + 6] << 8) | tag[p + 7]);
                int d = p + 10;
                if (fsz <= 0 || d + fsz > got) break;
                if (id == "TIT2") title = Id3Text(tag, d, fsz);
                else if (id == "TPE1") artist = Id3Text(tag, d, fsz);
                else if (id == "TALB") album = Id3Text(tag, d, fsz);
                else if (id == "APIC" && wantCover && cover == null)
                {
                    int enc = tag[d], q = d + 1, end = d + fsz;
                    while (q < end && tag[q] != 0) q++;          // mime
                    q++;
                    q++;                                          // picture type
                    if (enc == 1 || enc == 2) { while (q + 1 < end && !(tag[q] == 0 && tag[q + 1] == 0)) q += 2; q += 2; }
                    else { while (q < end && tag[q] != 0) q++; q++; }
                    if (q < end) { cover = new byte[end - q]; Buffer.BlockCopy(tag, q, cover, 0, end - q); }
                }
                p = d + fsz;
            }
        }

        static string Id3Text(byte[] b, int off, int len)
        {
            if (len < 2) return null;
            int enc = b[off];
            string s;
            switch (enc)
            {
                case 1: s = Encoding.Unicode.GetString(b, off + 1, len - 1); if (s.Length > 0 && (s[0] == '﻿' || s[0] == '￾')) { if (s[0] == '￾') s = Encoding.BigEndianUnicode.GetString(b, off + 3, len - 3); else s = s.Substring(1); } break;
                case 2: s = Encoding.BigEndianUnicode.GetString(b, off + 1, len - 1); break;
                case 3: s = Encoding.UTF8.GetString(b, off + 1, len - 1); break;
                default:
                    bool hi = false;
                    for (int i = off + 1; i < off + len; i++) if (b[i] >= 0x80) { hi = true; break; }
                    s = (hi ? Cp1251 : Encoding.GetEncoding(28591)).GetString(b, off + 1, len - 1);
                    break;
            }
            int z = s.IndexOf('\0');
            if (z >= 0) s = s.Substring(0, z);
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        // ---------------- FLAC ----------------
        static void Flac(FileStream fs, bool wantCover, ref string title, ref string artist, ref string album, ref byte[] cover)
        {
            fs.Position = 4;
            var hb = new byte[4];
            for (int guard = 0; guard < 64; guard++)
            {
                if (fs.Read(hb, 0, 4) < 4) return;
                bool last = (hb[0] & 0x80) != 0;
                int type = hb[0] & 0x7F, len = (hb[1] << 16) | (hb[2] << 8) | hb[3];
                if (type == 4 || (type == 6 && wantCover && cover == null))
                {
                    var blk = new byte[len];
                    fs.Read(blk, 0, len);
                    if (type == 4) VorbisComments(blk, 0, ref title, ref artist, ref album);
                    else
                    {
                        int q = 4;
                        int ml = BE(blk, q); q += 4 + ml;
                        int dl = BE(blk, q); q += 4 + dl;
                        q += 16;
                        int pl = BE(blk, q); q += 4;
                        if (pl > 0 && q + pl <= blk.Length) { cover = new byte[pl]; Buffer.BlockCopy(blk, q, cover, 0, pl); }
                    }
                }
                else fs.Position += len;
                if (last) return;
            }
        }

        static int BE(byte[] b, int o) { return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]; }
        static int LE(byte[] b, int o) { return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24); }

        static void VorbisComments(byte[] b, int q, ref string title, ref string artist, ref string album)
        {
            int vl = LE(b, q); q += 4 + vl;
            int n = LE(b, q); q += 4;
            for (int i = 0; i < n && q + 4 <= b.Length; i++)
            {
                int l = LE(b, q); q += 4;
                if (l < 0 || q + l > b.Length) return;
                string kv = Encoding.UTF8.GetString(b, q, l); q += l;
                int e = kv.IndexOf('=');
                if (e <= 0) continue;
                string k = kv.Substring(0, e).ToUpperInvariant(), v = kv.Substring(e + 1).Trim();
                if (k == "TITLE" && title == null) title = v;
                else if (k == "ARTIST" && artist == null) artist = v;
                else if (k == "ALBUM" && album == null) album = v;
            }
        }

        // ---------------- MP4 ----------------
        static void Mp4(FileStream fs, bool wantCover, ref string title, ref string artist, ref string album, ref byte[] cover)
        {
            long moov, moovLen;
            if (!FindAtom(fs, 0, fs.Length, "moov", out moov, out moovLen)) return;
            if (moovLen > 48 * 1024 * 1024) return;
            fs.Position = moov;
            var m = new byte[moovLen];
            fs.Read(m, 0, (int)moovLen);
            int udta, ul, meta, ml, ilst, il;
            if (!Find(m, 0, m.Length, "udta", out udta, out ul)) return;
            if (!Find(m, udta, udta + ul, "meta", out meta, out ml)) return;
            if (!Find(m, meta + 4, meta + ml, "ilst", out ilst, out il)) return;
            int p = ilst, end = ilst + il;
            while (p + 8 <= end)
            {
                int sz = BE(m, p);
                if (sz < 8 || p + sz > end) break;
                string name = Encoding.GetEncoding(28591).GetString(m, p + 4, 4);
                int d, dl;
                if (Find(m, p + 8, p + sz, "data", out d, out dl) && dl > 8)
                {
                    int vo = d + 8, vl = dl - 8;
                    if (name == "©nam") title = Encoding.UTF8.GetString(m, vo, vl);
                    else if (name == "©ART") artist = Encoding.UTF8.GetString(m, vo, vl);
                    else if (name == "©alb") album = Encoding.UTF8.GetString(m, vo, vl);
                    else if (name == "covr" && wantCover && cover == null) { cover = new byte[vl]; Buffer.BlockCopy(m, vo, cover, 0, vl); }
                }
                p += sz;
            }
        }

        static bool FindAtom(FileStream fs, long start, long end, string name, out long dataPos, out long dataLen)
        {
            dataPos = dataLen = 0;
            var h = new byte[16];
            long p = start;
            while (p + 8 <= end)
            {
                fs.Position = p;
                if (fs.Read(h, 0, 16) < 8) return false;
                long sz = (uint)BE(h, 0); int hdr = 8;
                if (sz == 1) { sz = ((long)(uint)BE(h, 8) << 32) | (uint)BE(h, 12); hdr = 16; }
                else if (sz == 0) sz = end - p;
                if (sz < 8) return false;
                if (Encoding.ASCII.GetString(h, 4, 4) == name) { dataPos = p + hdr; dataLen = sz - hdr; return true; }
                p += sz;
            }
            return false;
        }

        static bool Find(byte[] m, int start, int end, string name, out int dataPos, out int dataLen)
        {
            dataPos = dataLen = 0;
            int p = start;
            while (p + 8 <= end)
            {
                int sz = BE(m, p);
                if (sz < 8 || p + sz > end) return false;
                if (Encoding.GetEncoding(28591).GetString(m, p + 4, 4) == name) { dataPos = p + 8; dataLen = sz - 8; return true; }
                p += sz;
            }
            return false;
        }
    }
}
