using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using RightKeyboard.Devices;

namespace RightKeyboard.Config
{
    /// <summary>
    /// Reads the mappings written by earlier versions so an upgrade does not start from nothing.
    ///
    /// Both old formats key mappings on the full device interface path, which embeds the USB port the
    /// keyboard happened to be in. Importing rewrites them to the port-independent identity.
    /// </summary>
    public static class LegacyConfigImporter
    {
        /// <summary>Returns an imported configuration, or null when there is nothing to import.</summary>
        public static AppConfig TryImport()
        {
            var mappings = new List<DeviceMapping>();
            mappings.AddRange(ReadConfigTxt());
            mappings.AddRange(ReadUserConfig());

            var unique = mappings
                .GroupBy(mapping => mapping.StableId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();

            if (unique.Count == 0)
            {
                return null;
            }

            Log.Write("Imported " + unique.Count + " mapping(s) from the previous version");
            return new AppConfig { Devices = unique };
        }

        /// <summary>Format of the 2020 builds: one "devicePath=HEXHKL" line per keyboard.</summary>
        private static IEnumerable<DeviceMapping> ReadConfigTxt()
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RightKeyboard", "config.txt");

            string[] lines;
            try
            {
                if (!File.Exists(path))
                {
                    yield break;
                }
                lines = File.ReadAllLines(path);
            }
            catch (Exception error)
            {
                Log.Write("Could not read " + path + ": " + error.Message);
                yield break;
            }

            foreach (string line in lines)
            {
                int separator = line.LastIndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                if (TryParseLegacyHkl(line.Substring(separator + 1).Trim(), NumberStyles.HexNumber, out uint hkl))
                {
                    yield return Build(line.Substring(0, separator), hkl);
                }
            }
        }

        /// <summary>
        /// Format of the later builds: a "path=decimalHkl;path=decimalHkl" string inside the .NET
        /// user.config, whose directory name embeds a hash of the executable location.
        /// </summary>
        private static IEnumerable<DeviceMapping> ReadUserConfig()
        {
            string value = null;
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                foreach (string file in Directory.EnumerateDirectories(localAppData, "RightKeyboard*")
                             .SelectMany(directory => Directory.EnumerateFiles(directory, "user.config", SearchOption.AllDirectories))
                             .OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    value = XDocument.Load(file)
                        .Descendants("setting")
                        .Where(setting => (string)setting.Attribute("name") == "Mappings")
                        .Select(setting => setting.Element("value")?.Value)
                        .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));

                    if (value != null)
                    {
                        break;
                    }
                }
            }
            catch (Exception error)
            {
                Log.Write("Could not read the previous user.config: " + error.Message);
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                yield break;
            }

            foreach (string entry in value.Split(';'))
            {
                int separator = entry.LastIndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                if (TryParseLegacyHkl(entry.Substring(separator + 1).Trim(), NumberStyles.Integer, out uint hkl))
                {
                    yield return Build(entry.Substring(0, separator), hkl);
                }
            }
        }

        private static bool TryParseLegacyHkl(string text, NumberStyles styles, out uint hkl)
        {
            hkl = 0;
            if (!long.TryParse(text, styles, CultureInfo.InvariantCulture, out long value))
            {
                return false;
            }

            hkl = unchecked((uint)value);

            // The oldest format stored only the 16 bit language id, e.g. "040C" for French.
            if (hkl <= 0xFFFF)
            {
                hkl = (hkl << 16) | hkl;
            }
            return hkl != 0;
        }

        private static DeviceMapping Build(string devicePath, uint hkl)
        {
            string stableId = KeyboardDevice.GetStableId(devicePath);
            return new DeviceMapping
            {
                StableId = stableId,
                HardwareId = KeyboardDevice.GetHardwareIdFromStableId(stableId),
                Hkl = hkl.ToString("X8"),
                LayoutName = Input.LayoutCatalog.GetLayoutName(hkl)
            };
        }
    }
}
