// Audio engine: Media Foundation Source Reader (decodes MP3/AAC/M4A/FLAC/ALAC/WAV that Windows supports)
// -> 32-bit float PCM -> EQ + volume -> waveOut (float). Runs on its own MTA thread.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace PixelPlayer
{
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public long hVal; }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaType
    {
        void a0(); void a1(); void a2(); void a3();
        [PreserveSig] int GetUINT32([In] ref Guid key, out int v);                 // 4
        void a5(); void a6(); void a7(); void a8(); void a9(); void a10(); void a11(); void a12(); void a13();
        void a14(); void a15(); void a16(); void a17();
        [PreserveSig] int SetUINT32([In] ref Guid key, int v);                      // 18
        void a19(); void a20();
        [PreserveSig] int SetGUID([In] ref Guid key, [In] ref Guid v);              // 21
        void a22(); void a23(); void a24(); void a25(); void a26(); void a27(); void a28(); void a29();
        void m0(); void m1(); void m2(); void m3(); void m4();
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr buf, out int maxLen, out int curLen);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out int len);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSample
    {
        void a0(); void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17(); void a18(); void a19();
        void a20(); void a21(); void a22(); void a23(); void a24(); void a25(); void a26(); void a27(); void a28(); void a29();
        void s0(); void s1();
        [PreserveSig] int GetSampleTime(out long t);
        void s3(); void s4(); void s5(); void s6(); void s7();
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer b);
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint idx, [MarshalAs(UnmanagedType.Bool)] out bool sel);
        [PreserveSig] int SetStreamSelection(uint idx, [MarshalAs(UnmanagedType.Bool)] bool sel);
        [PreserveSig] int GetNativeMediaType(uint idx, uint typeIdx, out IMFMediaType t);
        [PreserveSig] int GetCurrentMediaType(uint idx, out IMFMediaType t);
        [PreserveSig] int SetCurrentMediaType(uint idx, IntPtr reserved, IMFMediaType t);
        [PreserveSig] int SetCurrentPosition([In] ref Guid fmt, [In] ref PropVariant pos);
        [PreserveSig] int ReadSample(uint idx, uint flags, out uint actualIdx, out uint streamFlags, out long ts, out IMFSample sample);
        [PreserveSig] int Flush(uint idx);
        void GetServiceForStream();
        [PreserveSig] int GetPresentationAttribute(uint idx, [In] ref Guid key, out PropVariant v);
    }

    static class MF
    {
        [DllImport("mfplat.dll")] public static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IMFMediaType t);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        public static extern int MFCreateSourceReaderFromURL(string url, IntPtr attrs, out IMFSourceReader reader);

        public static Guid MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static Guid MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static Guid MediaType_Audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
        public static Guid AudioFormat_Float = new Guid("00000003-0000-0010-8000-00AA00389B71");
        public static Guid MT_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        public static Guid MT_RATE = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        public static Guid PD_DURATION = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
        public const uint FIRST_AUDIO = 0xFFFFFFFD, ALL_STREAMS = 0xFFFFFFFE, MEDIASOURCE = 0xFFFFFFFF;
        static bool started;

        public static void Start() { if (!started) { MFStartup(0x00020070, 0); started = true; } }

        /// <summary>Opens a file for float decoding. Returns null on failure.</summary>
        public static IMFSourceReader Open(string path, out int rate, out int ch, out double duration)
        {
            rate = 0; ch = 0; duration = 0;
            IMFSourceReader r;
            if (MFCreateSourceReaderFromURL(path, IntPtr.Zero, out r) < 0 || r == null) return null;
            r.SetStreamSelection(ALL_STREAMS, false);
            r.SetStreamSelection(FIRST_AUDIO, true);
            IMFMediaType t;
            MFCreateMediaType(out t);
            t.SetGUID(ref MT_MAJOR_TYPE, ref MediaType_Audio);
            t.SetGUID(ref MT_SUBTYPE, ref AudioFormat_Float);
            int hr = r.SetCurrentMediaType(FIRST_AUDIO, IntPtr.Zero, t);
            Marshal.ReleaseComObject(t);
            if (hr < 0) { Marshal.ReleaseComObject(r); return null; }
            IMFMediaType cur;
            r.GetCurrentMediaType(FIRST_AUDIO, out cur);
            cur.GetUINT32(ref MT_CHANNELS, out ch);
            cur.GetUINT32(ref MT_RATE, out rate);
            Marshal.ReleaseComObject(cur);
            PropVariant pv;
            if (r.GetPresentationAttribute(MEDIASOURCE, ref PD_DURATION, out pv) >= 0) duration = pv.hVal / 1e7;
            if (rate <= 0 || ch <= 0) { Marshal.ReleaseComObject(r); return null; }
            return r;
        }

        public static double ProbeDuration(string path)
        {
            IMFSourceReader r;
            if (MFCreateSourceReaderFromURL(path, IntPtr.Zero, out r) < 0 || r == null) return 0;
            PropVariant pv; double d = 0;
            if (r.GetPresentationAttribute(MEDIASOURCE, ref PD_DURATION, out pv) >= 0) d = pv.hVal / 1e7;
            Marshal.ReleaseComObject(r);
            return d;
        }
    }

    static class WinMM
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        public struct WAVEFORMATEX { public ushort tag, ch; public uint rate, avgBytes; public ushort align, bits, cb; }
        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR { public IntPtr data; public uint len, recorded; public IntPtr user; public uint flags, loops; public IntPtr next, reserved; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MMTIME { public uint type; public uint u; public uint pad; }

        [DllImport("winmm.dll")] public static extern int waveOutOpen(out IntPtr hwo, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] public static extern int waveOutClose(IntPtr hwo);
        [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutWrite(IntPtr hwo, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")] public static extern int waveOutPause(IntPtr hwo);
        [DllImport("winmm.dll")] public static extern int waveOutRestart(IntPtr hwo);
        [DllImport("winmm.dll")] public static extern int waveOutGetPosition(IntPtr hwo, ref MMTIME t, int size);
        public const int CALLBACK_EVENT = 0x00050000;
        public const uint WHDR_DONE = 1;
    }

    /// <summary>RBJ biquad, per-channel state for up to 2 channels.</summary>
    class Biquad
    {
        double b0, b1, b2, a1, a2;
        double[] z1 = new double[2], z2 = new double[2];
        public static Biquad Make(string kind, double fs, double f0, double gainDb, double q)
        {
            var b = new Biquad();
            double A = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * f0 / fs, cw = Math.Cos(w), sw = Math.Sin(w);
            double al = sw / (2 * q), a0;
            if (kind == "low")
            {
                double s = 2 * Math.Sqrt(A) * al;
                b.b0 = A * ((A + 1) - (A - 1) * cw + s); b.b1 = 2 * A * ((A - 1) - (A + 1) * cw); b.b2 = A * ((A + 1) - (A - 1) * cw - s);
                a0 = (A + 1) + (A - 1) * cw + s; b.a1 = -2 * ((A - 1) + (A + 1) * cw); b.a2 = (A + 1) + (A - 1) * cw - s;
            }
            else if (kind == "high")
            {
                double s = 2 * Math.Sqrt(A) * al;
                b.b0 = A * ((A + 1) + (A - 1) * cw + s); b.b1 = -2 * A * ((A - 1) + (A + 1) * cw); b.b2 = A * ((A + 1) + (A - 1) * cw - s);
                a0 = (A + 1) - (A - 1) * cw + s; b.a1 = 2 * ((A - 1) - (A + 1) * cw); b.a2 = (A + 1) - (A - 1) * cw - s;
            }
            else
            {
                b.b0 = 1 + al * A; b.b1 = -2 * cw; b.b2 = 1 - al * A;
                a0 = 1 + al / A; b.a1 = -2 * cw; b.a2 = 1 - al / A;
            }
            b.b0 /= a0; b.b1 /= a0; b.b2 /= a0; b.a1 /= a0; b.a2 /= a0;
            return b;
        }
        public void Process(float[] buf, int frames, int ch)
        {
            for (int c = 0; c < ch && c < 2; c++)
            {
                double s1 = z1[c], s2 = z2[c];
                for (int i = c; i < frames * ch; i += ch)
                {
                    double x = buf[i], y = b0 * x + s1;
                    s1 = b1 * x - a1 * y + s2; s2 = b2 * x - a2 * y;
                    buf[i] = (float)y;
                }
                z1[c] = s1; z2[c] = s2;
            }
        }
    }

}
