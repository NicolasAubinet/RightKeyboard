using System;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RightKeyboard.Devices
{
    /// <summary>
    /// A physical keyboard as seen by the raw input API, with an identity that survives
    /// reboots, unplugging and moving the device to another USB port.
    /// </summary>
    public sealed class KeyboardDevice
    {
        private static readonly Regex VidPidPattern = new Regex(
            @"(VID|VEN)_(?<vid>[0-9A-F]{4}).*?(PID|DEV)_(?<pid>[0-9A-F]{4})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Identity of the pseudo device below, stored in the configuration like any other.</summary>
        public const string InjectedStableId = "INJECTED";

        /// <summary>
        /// Stands in for keystrokes that no physical keyboard produced: raw input reports anything
        /// sent with SendInput under a null device handle. That is the only shape a steno keyboard
        /// has on the desktop - the chords leave it over its serial interface and the steno engine
        /// types out what they decoded to - so the stream needs an identity to hang a layout on.
        /// </summary>
        public static readonly KeyboardDevice Injected = new KeyboardDevice(
            IntPtr.Zero, null, InjectedStableId, null, "Injected keystrokes (steno, macros)");

        /// <summary>Raw input handle. Changes on every replug, never persist it.</summary>
        public IntPtr Handle { get; }

        /// <summary>Full device interface path reported by RIDI_DEVICENAME.</summary>
        public string DevicePath { get; }

        /// <summary>Enumerator plus hardware id, e.g. HID#VID_046D&amp;PID_C52B&amp;MI_00. Stable across replug.</summary>
        public string StableId { get; }

        /// <summary>Vendor and product only, e.g. VID_046D&amp;PID_C52B. Null when the path carries no VID/PID.</summary>
        public string HardwareId { get; }

        /// <summary>Name read from the device registry entry, or a synthesized fallback.</summary>
        public string Description { get; }

        private KeyboardDevice(IntPtr handle, string devicePath, string stableId, string hardwareId, string description)
        {
            Handle = handle;
            DevicePath = devicePath;
            StableId = stableId;
            HardwareId = hardwareId;
            Description = description;
        }

        /// <summary>
        /// Builds a device from a raw input handle. Returns null when the handle cannot be resolved,
        /// which happens for devices that were removed between the keystroke and this call.
        /// </summary>
        public static KeyboardDevice FromHandle(IntPtr handle)
        {
            string devicePath = Win32.API.GetRawInputDeviceName(handle);
            return string.IsNullOrEmpty(devicePath) ? null : FromPath(handle, devicePath);
        }

        public static KeyboardDevice FromPath(IntPtr handle, string devicePath)
        {
            string stableId = GetStableId(devicePath);
            string hardwareId = GetHardwareId(stableId);
            return new KeyboardDevice(handle, devicePath, stableId, hardwareId, GetDescription(devicePath, stableId, hardwareId));
        }

        /// <summary>
        /// Strips the volatile parts of a device interface path: the \\?\ prefix, the instance id
        /// (which encodes the USB port) and the device class GUID.
        /// </summary>
        public static string GetStableId(string devicePath)
        {
            string path = devicePath ?? string.Empty;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                path = path.Substring(4);
            }

            int guidStart = path.IndexOf('{');
            if (guidStart > 0)
            {
                path = path.Substring(0, guidStart).TrimEnd('#');
            }

            string[] parts = path.Split('#');
            string stableId = parts.Length >= 2 ? parts[0] + "#" + parts[1] : path;
            return stableId.ToUpperInvariant();
        }

        /// <summary>Extracts the vendor/product pair from a stable id, for importing stored mappings.</summary>
        public static string GetHardwareIdFromStableId(string stableId) => GetHardwareId(stableId);

        private static string GetHardwareId(string stableId)
        {
            Match match = VidPidPattern.Match(stableId);
            return match.Success
                ? string.Format("VID_{0}&PID_{1}", match.Groups["vid"].Value.ToUpperInvariant(), match.Groups["pid"].Value.ToUpperInvariant())
                : null;
        }

        private static string GetDescription(string devicePath, string stableId, string hardwareId)
        {
            // The device itself is the only source that distinguishes two keyboards of different
            // makes; the registry reports both as "HID Keyboard Device".
            string name = Win32.API.GetHidProductName(devicePath)
                          ?? GetUsbParentName(hardwareId)
                          ?? GetInterfaceName(devicePath);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
            return stableId.StartsWith("ACPI", StringComparison.OrdinalIgnoreCase) ? "Built-in keyboard" : stableId;
        }

        /// <summary>
        /// Reads DeviceDesc for the device instance behind an interface path. Yields generic names
        /// such as "HID Keyboard Device", so it is only used when the USB parent has nothing better.
        /// </summary>
        private static string GetInterfaceName(string devicePath)
        {
            string instancePath = devicePath ?? string.Empty;
            if (instancePath.StartsWith(@"\\?\", StringComparison.Ordinal) || instancePath.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                instancePath = instancePath.Substring(4);
            }

            int guidStart = instancePath.IndexOf('{');
            if (guidStart > 0)
            {
                instancePath = instancePath.Substring(0, guidStart).TrimEnd('#');
            }

            return ReadDeviceDesc(@"SYSTEM\CurrentControlSet\Enum\" + instancePath.Replace('#', '\\'));
        }

        /// <summary>
        /// Looks up the USB device that owns a HID interface, which is where the manufacturer
        /// puts a name a human recognizes.
        /// </summary>
        private static string GetUsbParentName(string hardwareId)
        {
            if (string.IsNullOrEmpty(hardwareId))
            {
                return null;
            }

            try
            {
                using RegistryKey deviceKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\" + hardwareId);
                if (deviceKey == null)
                {
                    return null;
                }

                foreach (string instanceName in deviceKey.GetSubKeyNames())
                {
                    using RegistryKey instanceKey = deviceKey.OpenSubKey(instanceName);
                    string name = CleanDeviceDesc(instanceKey?.GetValue("FriendlyName") as string)
                                  ?? CleanDeviceDesc(instanceKey?.GetValue("DeviceDesc") as string);
                    if (!string.IsNullOrWhiteSpace(name) && !name.Equals("USB Composite Device", StringComparison.OrdinalIgnoreCase))
                    {
                        return name;
                    }
                }
            }
            catch (Exception)
            {
                // Registry layout varies between Windows versions; a missing name is not fatal.
            }
            return null;
        }

        private static string ReadDeviceDesc(string keyPath)
        {
            try
            {
                using RegistryKey key = Registry.LocalMachine.OpenSubKey(keyPath);
                return CleanDeviceDesc(key?.GetValue("DeviceDesc") as string);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>DeviceDesc values look like "@input.inf,%hid_kbd%;HID Keyboard Device".</summary>
        private static string CleanDeviceDesc(string deviceDesc)
        {
            if (string.IsNullOrWhiteSpace(deviceDesc))
            {
                return null;
            }
            int separator = deviceDesc.LastIndexOf(';');
            return (separator >= 0 ? deviceDesc.Substring(separator + 1) : deviceDesc).Trim();
        }
    }
}
