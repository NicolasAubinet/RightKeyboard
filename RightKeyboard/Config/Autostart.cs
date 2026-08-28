using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RightKeyboard.Config
{
    /// <summary>
    /// Registers the application to start with Windows, per user, so mappings are in force from the
    /// first keystroke after logon.
    /// </summary>
    public static class Autostart
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "RightKeyboard";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                    return key?.GetValue(ValueName) != null;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public static bool SetEnabled(bool enabled)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (key == null)
                {
                    return false;
                }

                if (enabled)
                {
                    key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\"");
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
                return true;
            }
            catch (Exception error)
            {
                Log.Write("Could not update the autostart entry: " + error.Message);
                return false;
            }
        }
    }
}
