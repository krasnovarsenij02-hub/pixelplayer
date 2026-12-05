// LAB audio engine: two decoders (for crossfades), 10-band EQ, loudness levelling, output device choice.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace PixelPlayer
{
    /// <summary>One decoding source: an MF reader plus its pending float samples.</summary>
    class Src
    {
        public IMFSourceReader R;
        public int Rate, SrcCh, OutCh;
        public double Duration;
        public float[] Pend = new float[0];
        public int Pos, Len;
        public bool Eos;
        public double SkipTo = -1;
        public bool NeedBase = true;
        public double Base = -1;     // set when the first sample after open/seek is decoded

        public static Src Open(string path, double hint)
        {
            int r, c; double d;
            var reader = MF.Open(path, out r, out c, out d);
            if (reader == null) return null;
            return new Src { R = reader, Rate = r, SrcCh = c, OutCh = Math.Min(c, 2), Duration = d > 0 ? d : hint };
        }

        public void Close() { if (R != null) { Marshal.ReleaseComObject(R); R = null; } }

        public void Seek(double sec)
        {
            if (R == null) return;
            var pv = new PropVariant { vt = 20, hVal = (long)(sec * 1e7) };
            Guid g = Guid.Empty;
            R.SetCurrentPosition(ref g, ref pv);
            Pos = Len = 0; Eos = false; SkipTo = sec; NeedBase = true; Base = -1;
        }

        bool ReadMore()
        {
            uint idx, flags; long ts; IMFSample s;
            int hr = R.ReadSample(MF.FIRST_AUDIO, 0, out idx, out flags, out ts, out s);
            if (hr < 0) { Eos = true; return false; }
            if ((flags & 2) != 0) Eos = true;
            if (s == null) return !Eos;
            IMFMediaBuffer b;
            s.ConvertToContiguousBuffer(out b);
            IntPtr p; int max, cur;
            b.Lock(out p, out max, out cur);
            int nFloat = cur / 4, frames = nFloat / SrcCh;
            double t0 = ts / 1e7;
            int drop = 0;
            if (SkipTo >= 0)
            {
                if (t0 + frames / (double)Rate <= SkipTo)
                {
                    b.Unlock(); Marshal.ReleaseComObject(b); Marshal.ReleaseComObject(s);
                    Pos = Len = 0;
                    return true;
                }
                drop = Math.Max(0, Math.Min(frames, (int)((SkipTo - t0) * Rate)));
                Base = t0 + drop / (double)Rate;
                SkipTo = -1; NeedBase = false;
            }
            if (NeedBase) { Base = t0; NeedBase = false; }
            if (Pend.Length < frames * OutCh) Pend = new float[frames * OutCh + 1024];
            if (SrcCh == OutCh) Marshal.Copy(p, Pend, 0, frames * OutCh);
            else
            {
                var tmp = new float[nFloat];
                Marshal.Copy(p, tmp, 0, nFloat);
                for (int f = 0; f < frames; f++)
                {
                    int o = f * SrcCh;
                    float l = tmp[o], r = SrcCh > 1 ? tmp[o + 1] : tmp[o], rest = 0;
                    for (int c = 2; c < SrcCh; c++) rest += tmp[o + c];
                    rest *= 0.5f / Math.Max(1, SrcCh - 2);
                    Pend[f * 2] = (l + rest) * 0.8f; Pend[f * 2 + 1] = (r + rest) * 0.8f;
                }
            }
            b.Unlock();
            Marshal.ReleaseComObject(b);
            Marshal.ReleaseComObject(s);
            Pos = drop * OutCh; Len = frames * OutCh;
            return true;
        }

        /// <summary>Copies up to n floats into dst[off..]; returns how many were produced.</summary>
        public int Pull(float[] dst, int off, int n)
        {
            int have = 0;
            while (have < n)
            {
                if (Pos >= Len) { if (Eos || !ReadMore()) break; continue; }
                int c = Math.Min(n - have, Len - Pos);
                Array.Copy(Pend, Pos, dst, off + have, c);
                have += c; Pos += c;
            }
            return have;
        }
    }

    class AudioEngine
    {
        public static readonly string[] EqNames = { "ровно", "бас", "бас+", "вокал", "ярко", "ночь", "мой" };
        public static readonly int[] EqFreqs = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
        public static double[] EqPresetGains(int p, double[] mine)
        {
            switch (p)
            {
                case 1: return new double[] { 5, 4.5, 3, 1, 0, 0, 0, 0, 0, 0 };
                case 2: return new double[] { 8, 7, 5, 2, -1, -1, 0, 0, 0, 0 };
                case 3: return new double[] { -2, -2, -1, 0, 1, 2.5, 3.5, 3, 1, 0 };
                case 4: return new double[] { 0, 0, 0, 0, 0, 0, 1, 2.5, 4, 5 };
                case 5: return new double[] { 2, 2, 1, 0, 0, 0, -1, -3, -5, -6 };
                case 6: return (double[])mine.Clone();
                default: return new double[10];
            }
        }

        public event Action TrackEnded;
        public event Action<string> Failed;

        readonly object lk = new object();
        readonly Queue<Action> cmds = new Queue<Action>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly AutoResetEvent devEvt = new AutoResetEvent(false);
        volatile bool quit;

        Src main, fade;
        int fadeDone, fadeTotal;
        IntPtr hwo = IntPtr.Zero;
        int devRate, devCh, devId = -1;
        const int NBUF = 6, BUF_FRAMES = 2048;
        readonly IntPtr[] hdrs = new IntPtr[NBUF], datas = new IntPtr[NBUF];
        readonly bool[] queued = new bool[NBUF];
        readonly int hdrSize = Marshal.SizeOf(typeof(WinMM.WAVEHDR));
        readonly float[] work = new float[BUF_FRAMES * 2], work2 = new float[BUF_FRAMES * 2];
        bool endFired;
        double basePos;
        long frameOrigin;
        volatile bool playing;
        volatile string current;
        float curVol = -1;

        Biquad[] eq = new Biquad[0];
        double[] eqGains = new double[10];
        int eqVer, eqBuiltVer = -1, eqRate;
        public bool Normalize;
        double agcEnv = 0.03, agcGain = 1;

        readonly float[] ring = new float[16384];
        long devFrames;

        public float Volume = 0.7f;
        public bool Playing { get { return playing; } }
        public string Current { get { return current; } }
        public double Duration { get { var m = main; return m != null ? m.Duration : 0; } }
        public int SampleRate { get { var m = main; return m != null ? m.Rate : 0; } }
        public int Channels { get { var m = main; return m != null ? m.SrcCh : 0; } }
        public bool Crossfading { get { return fade != null; } }
        public double AgcGain { get { return agcGain; } }

        public AudioEngine()
        {
            for (int i = 0; i < NBUF; i++) { hdrs[i] = Marshal.AllocHGlobal(hdrSize); datas[i] = Marshal.AllocHGlobal(BUF_FRAMES * 2 * 4); }
            var th = new Thread(Loop) { IsBackground = true, Name = "audio", Priority = ThreadPriority.AboveNormal };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
        }

        void Post(Action a) { lock (cmds) cmds.Enqueue(a); wake.Set(); }

        public void Open(string path, double startAt, double durationHint = 0, double crossfade = 0)
        { Post(delegate { DoOpen(path, startAt, durationHint, crossfade); }); }
        public void Play() { Post(delegate { if (main != null && !playing) { playing = true; if (hwo != IntPtr.Zero) lock (lk) WinMM.waveOutRestart(hwo); } }); }
        public void Pause() { Post(delegate { if (playing) { playing = false; if (hwo != IntPtr.Zero) lock (lk) WinMM.waveOutPause(hwo); } }); }
        public void Seek(double sec) { Post(delegate { DoSeek(sec); }); }
        public void Shutdown() { quit = true; wake.Set(); }
        public void SetEq(double[] gains) { var g = (double[])gains.Clone(); Post(delegate { eqGains = g; eqVer++; }); }
        public void SetDevice(int id)
        {
            Post(delegate
            {
                if (id == devId) return;
                double pos = Position;
                devId = id;
                if (hwo == IntPtr.Zero || main == null) return;
                ResetDevice();
                lock (lk) { WinMM.waveOutClose(hwo); hwo = IntPtr.Zero; }
                EnsureDevice(main.Rate, main.OutCh);
                DoSeek(pos);
                if (playing) lock (lk) WinMM.waveOutRestart(hwo); else lock (lk) WinMM.waveOutPause(hwo);
            });
        }

        public double Position
        {
            get
            {
                lock (lk)
                {
                    if (hwo == IntPtr.Zero || devRate == 0) return Math.Max(0, basePos);
                    return basePos + Math.Max(0, PlayedFrames() - frameOrigin) / (double)devRate;
                }
            }
        }

        long PlayedFrames()
        {
            var t = new WinMM.MMTIME { type = 2 };
            WinMM.waveOutGetPosition(hwo, ref t, Marshal.SizeOf(typeof(WinMM.MMTIME)));
            long v = t.u;
            if (t.type == 4) v /= (devCh * 4);
            return v;
        }

        public void GetRecent(float[] dst)
        {
            lock (lk)
            {
                long p = (hwo == IntPtr.Zero) ? 0 : PlayedFrames();
                if (p > devFrames) p = devFrames;
                int n = dst.Length;
                for (int i = 0; i < n; i++)
                {
                    long idx = p - n + i;
                    dst[i] = (idx < 0 || idx < devFrames - ring.Length) ? 0f : ring[(int)(idx % ring.Length)];
                }
            }
        }

        // ---------------- output devices ----------------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WAVEOUTCAPS { public ushort mid, pid; public uint ver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; public uint formats; public ushort ch, res; public uint support; }
        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(IntPtr id, ref WAVEOUTCAPS caps, int size);

        public static List<string> Devices()
        {
            var l = new List<string>();
            int n = waveOutGetNumDevs();
            for (int i = 0; i < n; i++)
            {
                var c = new WAVEOUTCAPS();
                l.Add(waveOutGetDevCapsW((IntPtr)i, ref c, Marshal.SizeOf(typeof(WAVEOUTCAPS))) == 0 ? c.name : "устройство " + (i + 1));
            }
            return l;
        }

        // ---------------- thread ----------------
        void Loop()
        {
            MF.Start();
            var handles = new WaitHandle[] { wake, devEvt };
            while (!quit)
            {
                while (true)
                {
                    Action a = null;
                    lock (cmds) if (cmds.Count > 0) a = cmds.Dequeue();
                    if (a == null) break;
                    try { a(); } catch (Exception ex) { Fail(ex.Message); }
                }
                try
                {
                    if (main != null && playing && hwo != IntPtr.Zero)
                    {
                        Reclaim();
                        int free;
                        while (!(main.Eos && main.Pos >= main.Len && fade == null) && (free = FreeBuffer()) >= 0)
                            if (!FillAndWrite(free)) break;
                        if (main.Eos && main.Pos >= main.Len && fade == null && !endFired && QueuedCount() == 0)
                        {
                            endFired = true; playing = false;
                            var h = TrackEnded; if (h != null) h();
                        }
                    }
                }
                catch (Exception ex) { Fail(ex.Message); playing = false; }
                WaitHandle.WaitAny(handles, 25);
            }
            if (main != null) main.Close();
            if (fade != null) fade.Close();
            ResetDevice();
            if (hwo != IntPtr.Zero) WinMM.waveOutClose(hwo);
        }

        void Fail(string msg) { var h = Failed; if (h != null) h(msg); }

        void DoOpen(string path, double startAt, double hint, double crossfade)
        {
            var src = Src.Open(path, hint);
            if (src == null) { Fail("не удалось открыть файл"); return; }
            bool xf = crossfade > 0.2 && main != null && playing && hwo != IntPtr.Zero && !main.Eos
                      && src.Rate == devRate && src.OutCh == devCh;
            if (xf)
            {
                if (fade != null) fade.Close();
                fade = main;
                fadeDone = 0; fadeTotal = (int)(crossfade * src.Rate);
                main = src;
                lock (lk) { frameOrigin = devFrames; basePos = 0; }
                if (startAt > 0.5) { main.Seek(startAt); lock (lk) basePos = startAt; }
            }
            else
            {
                if (fade != null) { fade.Close(); fade = null; }
                if (main != null) main.Close();
                ResetDevice();
                main = src;
                EnsureDevice(src.Rate, src.OutCh);
                lock (lk) { basePos = 0; frameOrigin = 0; }
                if (startAt > 0.5) DoSeek(startAt);
            }
            endFired = false;
            agcEnv = 0.03; agcGain = 1;
            current = path;
            playing = true;
            lock (lk) WinMM.waveOutRestart(hwo);
        }

        void DoSeek(double sec)
        {
            if (main == null) return;
            if (main.Duration > 0) sec = Math.Max(0, Math.Min(sec, main.Duration - 0.25));
            if (fade != null) { fade.Close(); fade = null; }
            ResetDevice();
            main.Seek(sec);
            endFired = false;
            lock (lk) { basePos = sec; frameOrigin = 0; }
            if (!playing && hwo != IntPtr.Zero) lock (lk) WinMM.waveOutPause(hwo);
        }

        void EnsureDevice(int r, int ch)
        {
            if (hwo != IntPtr.Zero && devRate == r && devCh == ch) return;
            if (hwo != IntPtr.Zero) { ResetDevice(); lock (lk) { WinMM.waveOutClose(hwo); hwo = IntPtr.Zero; } }
            var f = new WinMM.WAVEFORMATEX { tag = 3, ch = (ushort)ch, rate = (uint)r, bits = 32, align = (ushort)(ch * 4), avgBytes = (uint)(r * ch * 4) };
            IntPtr h;
            int res = WinMM.waveOutOpen(out h, devId, ref f, devEvt.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, WinMM.CALLBACK_EVENT);
            if (res != 0 && devId != -1) res = WinMM.waveOutOpen(out h, -1, ref f, devEvt.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, WinMM.CALLBACK_EVENT);
            if (res != 0) throw new Exception("аудиоустройство недоступно (код " + res + ")");
            lock (lk) { hwo = h; devRate = r; devCh = ch; }
            for (int i = 0; i < NBUF; i++) queued[i] = false;
        }

        void ResetDevice()
        {
            if (hwo == IntPtr.Zero) return;
            lock (lk)
            {
                WinMM.waveOutReset(hwo);
                for (int i = 0; i < NBUF; i++)
                    if (queued[i]) { WinMM.waveOutUnprepareHeader(hwo, hdrs[i], hdrSize); queued[i] = false; }
                devFrames = 0; frameOrigin = 0;
                Array.Clear(ring, 0, ring.Length);
            }
        }

        static readonly int flagsOff = (int)Marshal.OffsetOf(typeof(WinMM.WAVEHDR), "flags");

        void Reclaim()
        {
            for (int i = 0; i < NBUF; i++)
                if (queued[i] && (Marshal.ReadInt32(hdrs[i], flagsOff) & WinMM.WHDR_DONE) != 0)
                { WinMM.waveOutUnprepareHeader(hwo, hdrs[i], hdrSize); queued[i] = false; }
        }

        int FreeBuffer() { for (int i = 0; i < NBUF; i++) if (!queued[i]) return i; return -1; }
        int QueuedCount() { Reclaim(); int n = 0; for (int i = 0; i < NBUF; i++) if (queued[i]) n++; return n; }

        void BuildEq(int rate)
        {
            if (eqBuiltVer == eqVer && eqRate == rate) return;
            eqBuiltVer = eqVer; eqRate = rate;
            var l = new List<Biquad>();
            for (int i = 0; i < 10; i++)
            {
                double g = eqGains[i];
                if (Math.Abs(g) < 0.05 || EqFreqs[i] >= rate / 2 - 500) continue;
                string kind = i == 0 ? "low" : i == 9 ? "high" : "peak";
                l.Add(Biquad.Make(kind, rate, EqFreqs[i], g, kind == "peak" ? 1.2 : 0.8));
            }
            eq = l.ToArray();
        }

        bool FillAndWrite(int bi)
        {
            int ch = devCh, need = BUF_FRAMES * ch;
            int have = main.Base >= 0 || main.Pos < main.Len || !main.Eos ? main.Pull(work, 0, need) : 0;
            if (main.Base >= 0)
            {
                // first audio after an open/seek: anchor the clock to the exact decoded timestamp
                lock (lk) { if (frameOrigin == 0 && fade == null) basePos = main.Base; else if (fade != null) basePos = main.Base; }
                main.Base = -1;
            }
            if (fade != null)
            {
                if (have < need) { Array.Clear(work, have, need - have); have = need; }
                int fh = fade.Pull(work2, 0, have);
                int frames0 = have / ch;
                for (int f = 0; f < frames0; f++)
                {
                    double t = Math.Min(1.0, (fadeDone + f) / (double)Math.Max(1, fadeTotal));
                    float gin = (float)Math.Sin(t * Math.PI / 2), gout = (float)Math.Cos(t * Math.PI / 2);
                    for (int c = 0; c < ch; c++)
                    {
                        int i = f * ch + c;
                        work[i] = work[i] * gin + (i < fh ? work2[i] : 0f) * gout;
                    }
                }
                fadeDone += frames0;
                if (fadeDone >= fadeTotal || (fade.Eos && fh == 0)) { fade.Close(); fade = null; }
            }
            if (have == 0) return false;
            int frames = have / ch;

            BuildEq(devRate);
            for (int i = 0; i < eq.Length; i++) eq[i].Process(work, frames, ch);

            if (Normalize)
            {
                double ms = 0;
                for (int i = 0; i < have; i++) ms += work[i] * work[i];
                ms /= have;
                double a = Math.Exp(-frames / (devRate * 2.5));
                agcEnv = agcEnv * a + ms * (1 - a);
                double target = Math.Max(0.35, Math.Min(3.0, 0.20 / Math.Sqrt(agcEnv + 1e-9)));
                agcGain += (target - agcGain) * Math.Min(1, frames / (devRate * 1.5));
            }
            else agcGain = 1;

            float tv = Volume * Volume * (float)agcGain;
            if (curVol < 0) curVol = tv;
            float step = (tv - curVol) / frames, v = curVol;
            bool clip = eq.Length > 0 || agcGain > 1.01;
            long baseFrame;
            lock (lk) baseFrame = devFrames;
            for (int f = 0; f < frames; f++)
            {
                v += step;
                float mono = 0;
                for (int c = 0; c < ch; c++)
                {
                    int i = f * ch + c;
                    float x = work[i];
                    mono += x;
                    x *= v;
                    if (clip) { float ax = Math.Abs(x); if (ax > 0.9f) x = Math.Sign(x) * (0.9f + (ax - 0.9f) / (1f + (ax - 0.9f) * 10f)); }
                    work[i] = x;
                }
                ring[(int)((baseFrame + f) % ring.Length)] = mono / ch;
            }
            curVol = tv;

            Marshal.Copy(work, 0, datas[bi], have);
            var h = new WinMM.WAVEHDR { data = datas[bi], len = (uint)(have * 4) };
            Marshal.StructureToPtr(h, hdrs[bi], false);
            lock (lk)
            {
                WinMM.waveOutPrepareHeader(hwo, hdrs[bi], hdrSize);
                WinMM.waveOutWrite(hwo, hdrs[bi], hdrSize);
                devFrames += frames;
            }
            queued[bi] = true;
            return true;
        }
    }
}
