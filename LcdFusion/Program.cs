using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;

namespace LcdFusion
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs args)
            {
                AppLogger.Error("Fatal", "AppDomain UnhandledException (isTerminating=" + args.IsTerminating + ")", args.ExceptionObject as Exception);
            };

            string exe = "";
            try { exe = Process.GetCurrentProcess().MainModule.FileName; } catch { }
            string ver = "";
            try { ver = Assembly.GetExecutingAssembly().GetName().Version.ToString(); } catch { }
            AppLogger.Info("Startup", "========== LCD Fusion starting v=" + ver + " exe=\"" + exe + "\" " + AppLogger.DescribeSessionContext() + " ==========");

            var app = new Application();
            app.DispatcherUnhandledException += delegate (object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args)
            {
                AppLogger.Error("Fatal", "DispatcherUnhandledException", args.Exception);
            };
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.Run(new MainWindow());
            AppLogger.Info("Shutdown", "========== LCD Fusion exited cleanly ==========");
        }
    }
}
