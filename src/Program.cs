using System;
using System.Runtime;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Pixel Player")]
[assembly: System.Reflection.AssemblyProduct("Pixel Player")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace PixelPlayer
{
    static class Program
    {
        public static bool SnapshotMode;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--write-icon") { MainForm.WriteIcon(args[1]); return; }
            try { SetProcessDPIAware(); } catch { }
            GCSettings.LatencyMode = GCLatencyMode.Batch;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MF.Start();

            if (args.Length >= 2 && args[0] == "--snapshot")
            {
                // --snapshot out.png [vis] [w] [h] [cover] [handStyle] [tab] [coverSpin]
                SnapshotMode = true;
                using (var f = new MainForm(new string[0]))
                    f.Snapshot(args[1], Arg(args, 2, 0), Arg(args, 3, 1280), Arg(args, 4, 760),
                               args.Length > 5 && args[5] != "-" ? args[5] : null, Arg(args, 6, 0), Arg(args, 7, 0), Arg(args, 8, 0), args.Length > 9 ? args[9] : null);
                return;
            }
            Application.Run(new MainForm(args));
        }

        static int Arg(string[] a, int i, int def) { int v; return a.Length > i && int.TryParse(a[i], out v) ? v : def; }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    }
}
