using System;
using System.Collections.Generic;
using System.Linq;
using RightKeyboard.Win32;

namespace RightKeyboard.Devices
{
    /// <summary>
    /// Tracks the keyboards currently attached to the machine and resolves raw input handles
    /// to devices. Handles are resolved lazily, so a keyboard plugged in after startup works
    /// without waiting for a device change notification.
    /// </summary>
    public sealed class DeviceRegistry
    {
        private readonly Dictionary<IntPtr, KeyboardDevice> devicesByHandle = new Dictionary<IntPtr, KeyboardDevice>();

        public DeviceRegistry()
        {
            Refresh();
        }

        /// <summary>Re-enumerates attached keyboards. Cheap enough to call on every device change.</summary>
        public void Refresh()
        {
            var current = new Dictionary<IntPtr, KeyboardDevice>();
            foreach (API.RAWINPUTDEVICELIST entry in API.GetRawInputDeviceList())
            {
                if (entry.dwType != API.RIM_TYPEKEYBOARD)
                {
                    continue;
                }

                KeyboardDevice device = KeyboardDevice.FromHandle(entry.hDevice);
                if (device != null)
                {
                    current[entry.hDevice] = device;
                }
            }

            lock (devicesByHandle)
            {
                devicesByHandle.Clear();
                foreach (KeyValuePair<IntPtr, KeyboardDevice> entry in current)
                {
                    devicesByHandle.Add(entry.Key, entry.Value);
                }
            }
        }

        /// <summary>
        /// Resolves a raw input handle, querying Windows for handles this registry has not seen yet.
        /// Returns null for handles Windows no longer knows about.
        /// </summary>
        public KeyboardDevice Resolve(IntPtr handle)
        {
            lock (devicesByHandle)
            {
                if (devicesByHandle.TryGetValue(handle, out KeyboardDevice known))
                {
                    return known;
                }
            }

            // A failure is cached too: resolving costs several registry reads, and this runs on the
            // keystroke path. The cache is dropped whenever a keyboard arrives or leaves, which is
            // the only thing that can turn an unresolvable handle into a real device.
            KeyboardDevice device = KeyboardDevice.FromHandle(handle);
            lock (devicesByHandle)
            {
                devicesByHandle[handle] = device;
            }
            return device;
        }

        /// <summary>Attached keyboards, one entry per stable id.</summary>
        public IReadOnlyList<KeyboardDevice> GetAttachedDevices()
        {
            lock (devicesByHandle)
            {
                return devicesByHandle.Values
                    .Where(device => device != null)
                    .GroupBy(device => device.StableId, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.First())
                    .OrderBy(device => device.Description, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }
}
