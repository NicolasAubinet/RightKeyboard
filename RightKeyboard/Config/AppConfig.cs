using System;
using System.Collections.Generic;
using System.Linq;

namespace RightKeyboard.Config
{
    /// <summary>
    /// A keyboard remembered across sessions. Keyed by a device identity rather than by the raw
    /// input handle, which is what made the original version forget everything on replug.
    /// </summary>
    public sealed class DeviceMapping
    {
        /// <summary>Enumerator plus hardware id, e.g. HID#VID_046D&amp;PID_C52B&amp;MI_00.</summary>
        public string StableId { get; set; }

        /// <summary>Vendor and product only, used to match other interfaces of the same keyboard.</summary>
        public string HardwareId { get; set; }

        /// <summary>Label shown in the UI. Defaults to the name Windows reports, editable by the user.</summary>
        public string Name { get; set; }

        /// <summary>Input locale identifier as 8 hex digits. Stored as text to avoid the int overflow of v1.</summary>
        public string Hkl { get; set; }

        /// <summary>Layout name at the time it was assigned, for display when the layout is uninstalled.</summary>
        public string LayoutName { get; set; }

        /// <summary>Set when the user dismissed the prompt for this keyboard, to stop asking again.</summary>
        public bool Ignored { get; set; }
    }

    public sealed class AppConfig
    {
        public int Version { get; set; } = 2;

        /// <summary>Install the low level keyboard hook so the first keystroke uses the new layout.</summary>
        public bool FixFirstKeystroke { get; set; } = true;

        /// <summary>
        /// A keystroke this long after the previous one may come from a different keyboard, so it is
        /// held back until the device is known. Faster typing than this is passed straight through.
        /// </summary>
        public int ArbitrationIdleMs { get; set; } = 250;

        /// <summary>Ask which layout to use when an unmapped keyboard is typed on.</summary>
        public bool PromptForUnknownDevices { get; set; } = true;

        public bool LoggingEnabled { get; set; }

        /// <summary>Logs every keystroke and every raw input arrival. Noisy; for diagnosing timing only.</summary>
        public bool VerboseLogging { get; set; }

        public List<DeviceMapping> Devices { get; set; } = new List<DeviceMapping>();

        /// <summary>
        /// Finds the mapping for a device: an exact match on the interface first, then any interface
        /// of the same physical keyboard, so mapping one HID collection covers the whole device.
        /// </summary>
        public DeviceMapping Find(string stableId, string hardwareId)
        {
            DeviceMapping exact = Devices.FirstOrDefault(
                mapping => string.Equals(mapping.StableId, stableId, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }

            return string.IsNullOrEmpty(hardwareId)
                ? null
                : Devices.FirstOrDefault(mapping => string.Equals(mapping.HardwareId, hardwareId, StringComparison.OrdinalIgnoreCase));
        }
    }
}
