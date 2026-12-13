using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace LcdFusion
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "Local\\LcdFusion_SingleInstance_v1";
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        internal static readonly uint ShowMainWindowMessage = RegisterWindowMessage("LcdFusion_ShowMainWindow_v1");

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        if (ShowMainWindowMessage != 0)
                            PostMessage(HWND_BROADCAST, ShowMainWindowMessage, IntPtr.Zero, IntPtr.Zero);
                    }
                    catch { }
                    return;
                }

                AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs args)
                {
                    AppLogger.Error("Fatal", "AppDomain UnhandledException (isTerminating=" + args.IsTerminating + ")", args.ExceptionObject as Exception);
                    AppLogger.Flush();
                };

                TaskScheduler.UnobservedTaskException += delegate (object sender, UnobservedTaskExceptionEventArgs args)
                {
                    AppLogger.Error("Async", "UnobservedTaskException", args.Exception);
                    args.SetObserved();
                };

                string exe = "";
                try
                {
                    exe = Environment.ProcessPath;
                    if (string.IsNullOrEmpty(exe))
                    {
                        using (Process p = Process.GetCurrentProcess())
                            exe = p.MainModule != null ? p.MainModule.FileName : "";
                    }
                }
                catch { }
                string ver = "";
                try
                {
                    Version v = Assembly.GetExecutingAssembly().GetName().Version;
                    ver = v != null ? v.ToString() : "";
                }
                catch { }
                AppLogger.Info("Startup", "========== LCD Fusion starting v=" + ver + " exe=\"" + exe + "\" ==========");
                Task.Run(delegate
                {
                    AppLogger.Info("Startup", "Session context: " + AppLogger.DescribeSessionContext());
                });

                try
                {
                    var app = new Application();
                    app.Resources.MergedDictionaries.Add(Theme.Shared);
                    app.DispatcherUnhandledException += delegate (object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args)
                    {
                        AppLogger.Error("Fatal", "DispatcherUnhandledException", args.Exception);
                        AppLogger.Flush();
                    };
                    app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                    app.Run(new MainWindow());
                    AppLogger.Info("Shutdown", "========== LCD Fusion exited cleanly ==========");
                }
                finally
                {
                    AppLogger.FlushAndStop();
                    try { singleInstanceMutex.ReleaseMutex(); } catch { }
                }
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
