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
        /// <summary>
        /// Size at which log.txt is moved aside to log.old.txt. Verbose logging writes a few lines per
        /// keystroke, so without a cap the file grows by hundreds of megabytes over a few months.
        /// </summary>
        private const long MaxFileBytes = 5 * 1024 * 1024;

        private static readonly object WriteLock = new object();

        public static bool Enabled { get; set; }

        public static string FilePath => Path.Combine(ConfigStore.DirectoryPath, "log.txt");

        public static string PreviousFilePath => Path.Combine(ConfigStore.DirectoryPath, "log.old.txt");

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
                    RotateIfFull();
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine);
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
                    File.Delete(FilePath);
                    File.Delete(PreviousFilePath);
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        /// <summary>Keeps one previous file, so the most recent history survives a rotation.</summary>
        private static void RotateIfFull()
        {
            var current = new FileInfo(FilePath);
            if (current.Exists && current.Length >= MaxFileBytes)
            {
                File.Move(FilePath, PreviousFilePath, overwrite: true);
            }
        }
    }
}
