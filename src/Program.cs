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
            // never show the .NET crash dialog: log the error and keep playing
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { LogError(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { LogError(e.ExceptionObject as Exception); };
            Application.Run(new MainForm(args));
        }

        static DateTime lastLog;

        public static void LogError(Exception ex)
        {
            if (ex == null || (DateTime.Now - lastLog).TotalSeconds < 2) return;
            lastLog = DateTime.Now;
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Config.Dir, "error.log"), DateTime.Now.ToString("s") + "  " + ex + Environment.NewLine + Environment.NewLine); } catch { }
        }

        static int Arg(string[] a, int i, int def) { int v; return a.Length > i && int.TryParse(a[i], out v) ? v : def; }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    }
}
