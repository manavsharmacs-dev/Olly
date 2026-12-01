using System;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace OllyWin
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // Only one Olly at a time.
            using (var mutex = new Mutex(true, @"Local\OllyDesktopCompanion", out bool first))
            {
                if (!first) return;

                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Fatal error: " + e.ExceptionObject);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Log.Write("Olly starting (" + Environment.OSVersion + ", .NET " + Environment.Version + ")");
                using (var app = new AppController())
                {
                    Application.Run(app);
                }
                GC.KeepAlive(mutex);
            }
        }
    }
}
