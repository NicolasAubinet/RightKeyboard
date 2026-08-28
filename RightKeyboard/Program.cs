using System;
using System.Threading;
using System.Windows.Forms;
using RightKeyboard.Config;

namespace RightKeyboard
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // Two instances would fight over the layout on every keystroke.
            using var singleInstance = new Mutex(true, @"Local\RightKeyboard.SingleInstance", out bool isFirstInstance);
            if (!isFirstInstance)
            {
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (sender, args) => ReportFatal(args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, args) => ReportFatal(args.ExceptionObject as Exception);

            Application.Run(new MainForm());

            GC.KeepAlive(singleInstance);
        }

        private static void ReportFatal(Exception error)
        {
            Log.Enabled = true;
            Log.Write("Unhandled exception: " + error);
            MessageBox.Show(
                "RightKeyboard hit an unexpected error:" + Environment.NewLine + Environment.NewLine + error?.Message,
                "RightKeyboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
