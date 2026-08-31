using System;
using System.Collections.Generic;
using RightKeyboard.Config;
using RightKeyboard.Devices;
using RightKeyboard.Win32;

namespace RightKeyboard.Input
{
    /// <summary>
    /// Ties raw input, the stored mappings and layout switching together.
    ///
    /// Raw input is the only thing that says which keyboard produced a keystroke, and measurement on
    /// real hardware settled how it behaves: for a keystroke that is allowed through, the WM_INPUT
    /// naming the keyboard arrives in the same millisecond as the low level hook runs. For a
    /// keystroke the hook swallows, it does not arrive at all until the key is let go again.
    ///
    /// That kills the obvious idea of holding the first keystroke until the keyboard is known: the
    /// hold destroys the very information it is waiting for. What works instead is a race we are
    /// favoured to win. The keystroke is queued to the foreground application as an input message,
    /// and input messages are the lowest priority thing GetMessage returns - below posted messages.
    /// So posting WM_INPUTLANGCHANGEREQUEST the instant the raw input names a different keyboard
    /// normally has the application change layout before it ever translates the key.
    /// </summary>
    public sealed class KeyboardWatcher
    {
        private readonly DeviceRegistry registry;
        private readonly Dictionary<string, KeyboardLayout> layoutCache = new Dictionary<string, KeyboardLayout>(StringComparer.OrdinalIgnoreCase);

        private AppConfig config;
        private IntPtr ownerWindow;

        private string currentDeviceId;
        private KeyboardDevice currentDevice;
        private bool deviceChangePending;

        private int pendingSelfInjections;
        private int selfInjectionTicks;

        private uint cachedInjectablePid;
        private bool cachedInjectable;

        /// <summary>
        /// Raised when an unmapped keyboard is used. Can fire from inside the hook callback, so
        /// handlers must defer any UI to the message loop rather than showing it synchronously.
        /// </summary>
        public event Action<KeyboardDevice> UnknownDeviceUsed;

        /// <summary>
        /// Raised when the system wide half of the switch is due. Deliberately not done inline: it
        /// broadcasts to every top level window and would blow the timing budget of the race above.
        /// </summary>
        public event Action<uint> SystemLayoutChangeRequested;

        public KeyboardWatcher(DeviceRegistry registry, AppConfig config)
        {
            this.registry = registry;
            this.config = config;
        }

        public KeyboardDevice CurrentDevice => currentDevice;

        /// <summary>Set while a dialog is up, so the hook stops touching the layout under the user.</summary>
        public bool Paused { get; set; }

        public void Attach(IntPtr window)
        {
            ownerWindow = window;
        }

        public void UpdateConfig(AppConfig newConfig)
        {
            config = newConfig;
            lock (layoutCache)
            {
                layoutCache.Clear();
            }
        }

        #region Raw input

        /// <summary>
        /// Reads one WM_INPUT message and, when it names a different keyboard, switches the layout
        /// straight away. Returns true when the keyboard changed.
        /// </summary>
        public bool ProcessRawInput(IntPtr rawInputHandle)
        {
            if (!API.TryGetRawInputHeader(rawInputHandle, out RAWINPUTHEADER header))
            {
                if (config.VerboseLogging)
                {
                    Log.Write("    raw input: header could not be read");
                }
                return false;
            }

            // Logged before the filters below, so a keyboard that never shows up can be told apart
            // from one that is being filtered out here.
            if (config.VerboseLogging)
            {
                Log.Write("    raw input type=" + header.dwType + " device=0x" + header.hDevice.ToInt64().ToString("X"));
            }

            if (header.dwType != API.RIM_TYPEKEYBOARD)
            {
                return false;
            }

            KeyboardDevice device;
            if (header.hDevice == IntPtr.Zero)
            {
                // A key we replayed ourselves looks exactly like any other injected keystroke here,
                // so it is counted out rather than recognized. What remains is a genuine injected
                // stream, which is how a steno keyboard reaches the desktop.
                if (ConsumeSelfInjection())
                {
                    return false;
                }
                device = KeyboardDevice.Injected;
            }
            else
            {
                device = registry.Resolve(header.hDevice);
            }

            // Compared by identity rather than by handle: the injected stream has no handle of its
            // own, and a replugged keyboard gets a new handle without becoming a different keyboard.
            if (device == null || string.Equals(device.StableId, currentDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            currentDeviceId = device.StableId;
            currentDevice = device;
            deviceChangePending = true;
            Log.Write("Active keyboard: " + (currentDevice?.Description ?? "unknown") + " [" + (currentDevice?.StableId ?? "?") + "]");

            ApplyLayoutForCurrentDevice();
            return true;
        }

        /// <summary>Forgets the active device so the next keystroke is re-evaluated.</summary>
        public void InvalidateCurrentDevice()
        {
            currentDeviceId = null;
            currentDevice = null;
            deviceChangePending = true;
        }

        /// <summary>
        /// Posts the layout change to the foreground window and hands the slow, system wide part to
        /// the message loop. Must stay cheap: the keystroke that triggered it is already sitting in
        /// the application's queue waiting to be translated.
        /// </summary>
        public void ApplyLayoutForCurrentDevice()
        {
            if (!deviceChangePending || Paused)
            {
                return;
            }

            KeyboardDevice device = currentDevice;
            if (device == null)
            {
                return;
            }

            deviceChangePending = false;

            KeyboardLayout target = GetLayoutFor(device);
            if (target == null)
            {
                UnknownDeviceUsed?.Invoke(device);
                return;
            }

            IntPtr foregroundWindow = API.GetForegroundWindow();
            if (LayoutSwitcher.GetForegroundLayout(foregroundWindow) == target.Hkl)
            {
                return;
            }

            LayoutSwitcher.ApplyToForeground(foregroundWindow, target.Hkl);
            SystemLayoutChangeRequested?.Invoke(target.Hkl);
            Log.Write("Switched to " + target.Name + " for " + device.Description);
        }

        /// <summary>
        /// Reports an unmapped keyboard. Raw input sees every keyboard, even one whose keystrokes
        /// another program swallows before the hook chain reaches us, so this must not depend on the
        /// hook having seen anything.
        /// </summary>
        public void NotifyIfCurrentDeviceUnmapped()
        {
            KeyboardDevice device = currentDevice;
            if (device == null || GetLayoutFor(device) != null)
            {
                return;
            }
            UnknownDeviceUsed?.Invoke(device);
        }

        /// <summary>
        /// Pulls raw input already sitting in our queue without running the message loop. For a key
        /// that was allowed through, its WM_INPUT is usually here by the time the hook runs.
        /// </summary>
        private void DrainRawInput()
        {
            if (ownerWindow == IntPtr.Zero)
            {
                return;
            }

            while (API.PeekMessage(out API.MSG message, ownerWindow, API.WM_INPUT, API.WM_INPUT, API.PM_REMOVE))
            {
                ProcessRawInput(message.lParam);
                // Raw input data is only released once the default window procedure has seen it.
                API.DefWindowProc(message.hwnd, message.message, message.wParam, message.lParam);
            }
        }

        #endregion

        #region Hook path

        /// <summary>
        /// Hook callback, a second chance rather than the main mechanism: it catches the case where
        /// raw input has already named a new keyboard but the layout change has not landed yet.
        /// Returns true when the key was swallowed and replayed.
        /// </summary>
        public bool OnKey(ref API.KBDLLHOOKSTRUCT key, bool isKeyDown)
        {
            if (Paused || ownerWindow == IntPtr.Zero || !isKeyDown)
            {
                return false;
            }

            DrainRawInput();
            return deviceChangePending && SwitchForCurrentDevice(ref key);
        }

        /// <summary>
        /// Switches the layout for a keyboard that is already identified, and replays the key so it
        /// is translated with the new layout. Swallowing is safe here precisely because nothing
        /// further needs to be learned about the key.
        /// </summary>
        private bool SwitchForCurrentDevice(ref API.KBDLLHOOKSTRUCT key)
        {
            KeyboardDevice device = currentDevice;
            if (device == null)
            {
                return false;
            }

            KeyboardLayout target = GetLayoutFor(device);
            if (target == null)
            {
                deviceChangePending = false;
                UnknownDeviceUsed?.Invoke(device);
                return false;
            }

            deviceChangePending = false;

            IntPtr foregroundWindow = API.GetForegroundWindow();
            if (LayoutSwitcher.GetForegroundLayout(foregroundWindow) == target.Hkl)
            {
                return false;
            }

            LayoutSwitcher.ApplyToForeground(foregroundWindow, target.Hkl);
            SystemLayoutChangeRequested?.Invoke(target.Hkl);

            if (!CanInjectIntoForeground())
            {
                // Cannot replay into this window, so this one key keeps the old layout.
                return false;
            }

            bool replayed = LowLevelKeyboardHook.Replay(ref key, true);
            if (replayed)
            {
                NoteSelfInjection();
            }
            Log.Write(string.Format("Switched to {0} before key sc={1}, replayed={2}", target.Name, key.scanCode, replayed));
            return replayed;
        }

        private bool CanInjectIntoForeground()
        {
            IntPtr foregroundWindow = API.GetForegroundWindow();
            if (foregroundWindow == IntPtr.Zero)
            {
                return false;
            }

            API.GetWindowThreadProcessId(foregroundWindow, out uint processId);
            if (processId == cachedInjectablePid)
            {
                return cachedInjectable;
            }

            cachedInjectablePid = processId;
            cachedInjectable = API.CanInjectInto(processId);
            return cachedInjectable;
        }

        #endregion

        #region Self injection

        /// <summary>How long a replay is given to come back round as raw input.</summary>
        private const int SelfInjectionWindowMs = 500;

        /// <summary>Records a key we replayed, so its own raw input is not read as injected input.</summary>
        private void NoteSelfInjection()
        {
            pendingSelfInjections++;
            selfInjectionTicks = Environment.TickCount;
        }

        /// <summary>
        /// Accounts for one replayed key. Expires, because a replay whose raw input never arrives
        /// must not go on shadowing real injected keystrokes for the rest of the session.
        /// </summary>
        private bool ConsumeSelfInjection()
        {
            if (pendingSelfInjections <= 0)
            {
                return false;
            }

            if (unchecked(Environment.TickCount - selfInjectionTicks) > SelfInjectionWindowMs)
            {
                pendingSelfInjections = 0;
                return false;
            }

            pendingSelfInjections--;
            return true;
        }

        #endregion

        /// <summary>Resolves the layout mapped to a keyboard, or null when it has none.</summary>
        public KeyboardLayout GetLayoutFor(KeyboardDevice device)
        {
            lock (layoutCache)
            {
                if (layoutCache.TryGetValue(device.StableId, out KeyboardLayout cached))
                {
                    return cached;
                }
            }

            DeviceMapping mapping = config.Find(device.StableId, device.HardwareId);
            KeyboardLayout layout = mapping == null || mapping.Ignored || !KeyboardLayout.TryParseHex(mapping.Hkl, out uint hkl)
                ? null
                : LayoutCatalog.Resolve(hkl, mapping.LayoutName);

            lock (layoutCache)
            {
                layoutCache[device.StableId] = layout;
            }
            return layout;
        }
    }
}
