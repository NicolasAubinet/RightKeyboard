using System;
using System.IO;

namespace RightKeyboard.Config
{
    /// <summary>
    /// Opt-in diagnostic log, used to check which keyboard was detected for a keystroke and whether
    /// the layout switch happened before or after the character reached the application.
    /// </summary>
    public static class Log
    {
        private static readonly object WriteLock = new object();

        public static bool Enabled { get; set; }

        public static string FilePath => Path.Combine(ConfigStore.DirectoryPath, "log.txt");

        public static void Write(string message)
        {
            if (!Enabled)
            {
                return;
            }

            try
            {
                lock (WriteLock)
                {
                    Directory.CreateDirectory(ConfigStore.DirectoryPath);
                    File.AppendAllText(FilePath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine);
                }
            }
            catch (Exception)
            {
                // Logging must never take the application down.
            }
        }

        public static void Clear()
        {
            try
            {
                lock (WriteLock)
                {
                    if (File.Exists(FilePath))
                    {
                        File.Delete(FilePath);
                    }
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }
    }
}
