using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;
using RightKeyboard.Win32;

namespace RightKeyboard.Input
{
    /// <summary>
    /// Enumerates the keyboard layouts installed for the current user and gives them readable names.
    /// </summary>
    public static class LayoutCatalog
    {
        private const string LayoutsKeyPath = @"SYSTEM\CurrentControlSet\Control\Keyboard Layouts";

        public static IReadOnlyList<KeyboardLayout> GetInstalledLayouts()
        {
            return API.GetKeyboardLayoutList()
                .Select(KeyboardLayout.FromHandle)
                .Distinct()
                .Select(hkl => new KeyboardLayout(hkl, GetLayoutName(hkl)))
                .OrderBy(layout => layout.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Finds the installed layout matching a stored HKL. Falls back to any installed layout for
        /// the same language, so a mapping survives the user swapping one variant for another.
        /// </summary>
        public static KeyboardLayout Resolve(uint hkl, string storedName)
        {
            IReadOnlyList<KeyboardLayout> installed = GetInstalledLayouts();

            KeyboardLayout exact = installed.FirstOrDefault(layout => layout.Hkl == hkl);
            if (exact != null)
            {
                return exact;
            }

            ushort languageId = (ushort)(hkl & 0xFFFF);
            KeyboardLayout sameLanguage = installed.FirstOrDefault(layout => layout.LanguageId == languageId);
            if (sameLanguage != null)
            {
                return sameLanguage;
            }

            // Not installed right now. Keep the mapping alive with the stored name so the user can
            // still see it in the UI, and let Windows load it on demand if it knows the KLID.
            IntPtr loaded = API.LoadKeyboardLayout(hkl.ToString("X8"), 0);
            return loaded != IntPtr.Zero
                ? new KeyboardLayout(KeyboardLayout.FromHandle(loaded), storedName ?? GetLayoutName(hkl))
                : new KeyboardLayout(hkl, storedName ?? GetLayoutName(hkl));
        }

        /// <summary>
        /// Resolves the display name of a layout id through the registry. Layout ids starting with F
        /// are "secondary" layouts whose registry key name is not derivable from the HKL, so they are
        /// found by scanning for a matching "Layout Id" value.
        /// </summary>
        public static string GetLayoutName(uint hkl)
        {
            string layoutId = ((ushort)(hkl >> 16)).ToString("X4", CultureInfo.InvariantCulture);
            string languageId = ((ushort)(hkl & 0xFFFF)).ToString("X4", CultureInfo.InvariantCulture);

            try
            {
                using RegistryKey layoutsKey = Registry.LocalMachine.OpenSubKey(LayoutsKeyPath);
                if (layoutsKey != null)
                {
                    string name = layoutId.StartsWith("F", StringComparison.OrdinalIgnoreCase)
                        ? FindNameBySecondaryLayoutId(layoutsKey, "0" + layoutId.Substring(1))
                        : ReadLayoutText(layoutsKey, "0000" + layoutId);

                    // A zero layout id means "the default layout for this language".
                    name ??= ReadLayoutText(layoutsKey, "0000" + languageId);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to the culture based name.
            }

            try
            {
                return new CultureInfo((ushort)(hkl & 0xFFFF)).DisplayName;
            }
            catch (Exception)
            {
                return "Unknown layout " + hkl.ToString("X8");
            }
        }

        private static string FindNameBySecondaryLayoutId(RegistryKey layoutsKey, string wantedLayoutId)
        {
            foreach (string subKeyName in layoutsKey.GetSubKeyNames())
            {
                using RegistryKey subKey = layoutsKey.OpenSubKey(subKeyName);
                if (subKey?.GetValue("Layout Id") is string layoutId
                    && layoutId.Equals(wantedLayoutId, StringComparison.OrdinalIgnoreCase))
                {
                    return subKey.GetValue("Layout Text") as string;
                }
            }
            return null;
        }

        private static string ReadLayoutText(RegistryKey layoutsKey, string subKeyName)
        {
            using RegistryKey subKey = layoutsKey.OpenSubKey(subKeyName);
            return subKey?.GetValue("Layout Text") as string;
        }
    }
}
