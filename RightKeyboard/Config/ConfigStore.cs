using System;
using System.IO;
using System.Text.Json;

namespace RightKeyboard.Config
{
    /// <summary>
    /// Loads and saves the configuration as JSON under %APPDATA%\RightKeyboard.
    ///
    /// v1 kept it in user.config, whose path depends on the executable location and assembly
    /// version, so moving or updating the executable silently lost every mapping.
    /// </summary>
    public static class ConfigStore
    {
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions { WriteIndented = true };

        public static string DirectoryPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RightKeyboard");

        public static string FilePath => Path.Combine(DirectoryPath, "config.json");

        /// <summary>Previous generation, kept so a mistaken reset or edit is recoverable.</summary>
        public static string BackupFilePath => Path.Combine(DirectoryPath, "config.backup.json");

        public static AppConfig Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    AppConfig imported = LegacyConfigImporter.TryImport();
                    if (imported == null)
                    {
                        return new AppConfig();
                    }
                    Save(imported);
                    return imported;
                }
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new AppConfig();
            }
            catch (Exception error)
            {
                Log.Write("Could not read " + FilePath + ": " + error.Message);
                BackUpUnreadableFile();
                return new AppConfig();
            }
        }

        /// <summary>
        /// Writes the configuration through a temporary file so a crash mid-write cannot leave a
        /// truncated config behind. Called on every change, not only on exit.
        /// </summary>
        public static bool Save(AppConfig config)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                string tempPath = FilePath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(config, SerializerOptions));

                if (File.Exists(FilePath))
                {
                    File.Replace(tempPath, FilePath, BackupFilePath);
                }
                else
                {
                    File.Move(tempPath, FilePath);
                }
                return true;
            }
            catch (Exception error)
            {
                Log.Write("Could not save " + FilePath + ": " + error.Message);
                return false;
            }
        }

        private static void BackUpUnreadableFile()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    File.Copy(FilePath, FilePath + ".bad", true);
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }
    }
}
