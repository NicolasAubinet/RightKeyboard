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
    /// real hardware settled how it behaves. The low level hook is called about two milliseconds
    /// BEFORE the WM_INPUT naming the keyboard is delivered - consistently, every keystroke. And for
    /// a keystroke the hook swallows, that WM_INPUT does not arrive at all until the key is let go.
    ///
    /// Those two together bound what this class can do, so they are worth stating plainly. While the
    /// first key after a change of keyboard sits in the hook, which keyboard sent it is not yet
    /// knowable; and holding it there to find out is precisely what stops the answer ever arriving.
    /// The first keystroke after changing keyboards therefore cannot be fixed from here, by any
    /// arrangement of this code. Getting it right needs the device and the key in the same hand,
    /// which above the driver they never are.
    ///
    /// What is left is worth having: switch the instant raw input names a different keyboard, which
    /// is one or two milliseconds after that first key and puts every keystroke from the second one
    /// on into the right layout. The switch is posted as WM_INPUTLANGCHANGEREQUEST, which outranks
    /// the input messages carrying keystrokes, so it lands before any key still queued behind it.
    /// The hook remains a second chance for a key that arrives while our message loop is behind, and
    /// swallowing is safe there because the keyboard is by then already known.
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
            return ProcessRawInput(rawInputHandle, true);
        }

        /// <summary>
        /// When <paramref name="applyImmediately"/> is false the keyboard is identified but the
        /// layout is left alone, so a caller holding the keystroke can switch and replay it itself.
        /// </summary>
        private bool ProcessRawInput(IntPtr rawInputHandle, bool applyImmediately)
        {
            if (!API.TryGetRawKeyboardInput(rawInputHandle, out RAWINPUTHEADER header, out RAWKEYBOARD keyboard))
            {
                if (config.VerboseLogging)
                {
                    Log.Write("    raw input: could not be read");
                }
                return false;
            }

            // Logged before the filters below, so a keyboard that never shows up can be told apart
            // from one that is being filtered out here. The key itself is logged for injected input
            // in particular: every program that injects looks like one device here, and what it
            // sends is the only thing left to tell them apart by.
            if (config.VerboseLogging)
            {
                Log.Write(string.Format(
                    "    raw input type={0} device=0x{1} vk=0x{2} {3} flags=0x{4} msg=0x{5} extra=0x{6}",
                    header.dwType,
                    header.hDevice.ToInt64().ToString("X"),
                    keyboard.VKey.ToString("X2"),
                    (keyboard.Flags & API.RI_KEY_BREAK) == 0 ? "down" : "up  ",
                    keyboard.Flags.ToString("X"),
                    keyboard.Message.ToString("X"),
                    keyboard.ExtraInformation.ToString("X")));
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

                if (!IsInjectedDeviceSignal(keyboard))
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

            if (applyImmediately)
            {
                ApplyLayoutForCurrentDevice();
            }
            return true;
        }

        /// <summary>
        /// Decides whether an injected keystroke means a keyboard is being typed on, or is only a
        /// program prodding the input queue. Every injecting program shares the one identity, so
        /// without this any of them can pass for the steno keyboard: Greenshot taps a right Alt when
        /// its capture UI opens, and it is not alone - an Alt tap is the usual way to make a window
        /// take the foreground or to close a menu. OEM hotkey drivers are the same story from the
        /// other direction: a laptop's volume, media and PrintScreen keys are commonly synthesized
        /// with SendInput rather than delivered as raw input from the keyboard itself, and none of
        /// them are bare modifiers.
        ///
        /// Typing is the signal. Anything that produces text is honoured, because only something
        /// typing sends it. A key that produces no text - a bare modifier or one of the system keys
        /// above - is ignored, unless it is the key the user presses deliberately to announce the
        /// switch - which is what gets the layout right before the first steno word instead of after
        /// it.
        /// </summary>
        private bool IsInjectedDeviceSignal(RAWKEYBOARD keyboard)
        {
            // A release is not judged on its own: whether the stream counts was decided when the
            // key went down, and a modifier being let go is the shape of the prodding above.
            if ((keyboard.Flags & API.RI_KEY_BREAK) != 0)
            {
                return false;
            }

            return keyboard.VKey == config.InjectedTriggerVk || !IsNonTypingKey(keyboard.VKey);
        }

        private static bool IsNonTypingKey(ushort virtualKey)
        {
            switch (virtualKey)
            {
                case 0x10: // VK_SHIFT
                case 0x11: // VK_CONTROL
                case 0x12: // VK_MENU
                case 0x5B: // VK_LWIN
                case 0x5C: // VK_RWIN
                case 0xA0: // VK_LSHIFT
                case 0xA1: // VK_RSHIFT
                case 0xA2: // VK_LCONTROL
                case 0xA3: // VK_RCONTROL
                case 0xA4: // VK_LMENU
                case 0xA5: // VK_RMENU
                case 0x2C: // VK_SNAPSHOT (PrintScreen)
                case 0x5F: // VK_SLEEP
                case 0xA6: // VK_BROWSER_BACK
                case 0xA7: // VK_BROWSER_FORWARD
                case 0xA8: // VK_BROWSER_REFRESH
                case 0xA9: // VK_BROWSER_STOP
                case 0xAA: // VK_BROWSER_SEARCH
                case 0xAB: // VK_BROWSER_FAVORITES
                case 0xAC: // VK_BROWSER_HOME
                case 0xAD: // VK_VOLUME_MUTE
                case 0xAE: // VK_VOLUME_DOWN
                case 0xAF: // VK_VOLUME_UP
                case 0xB0: // VK_MEDIA_NEXT_TRACK
                case 0xB1: // VK_MEDIA_PREV_TRACK
                case 0xB2: // VK_MEDIA_STOP
                case 0xB3: // VK_MEDIA_PLAY_PAUSE
                case 0xB4: // VK_LAUNCH_MAIL
                case 0xB5: // VK_LAUNCH_MEDIA_SELECT
                case 0xB6: // VK_LAUNCH_APP1
                case 0xB7: // VK_LAUNCH_APP2
                    return true;
                default:
                    return false;
            }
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
        private void DrainRawInput(bool applyImmediately)
        {
            if (ownerWindow == IntPtr.Zero)
            {
                return;
            }

            while (API.PeekMessage(out API.MSG message, ownerWindow, API.WM_INPUT, API.WM_INPUT, API.PM_REMOVE))
            {
                ProcessRawInput(message.lParam, applyImmediately);
                // Raw input data is only released once the default window procedure has seen it.
                API.DefWindowProc(message.hwnd, message.message, message.wParam, message.lParam);
            }
        }

        #endregion

        #region Hook path

        /// <summary>
        /// Hook callback, a second chance rather than the main mechanism. Normally the raw input for
        /// this key has not been delivered yet and there is nothing here to know, which is the whole
        /// reason the first keystroke after a switch comes out in the old layout.
        ///
        /// It earns its place when our message loop is behind: raw input naming a new keyboard is
        /// then already sitting in the queue, and draining it identifies the keyboard while the key
        /// is still ours to hold. The drain deliberately does not switch the layout itself, which
        /// would leave nothing to act on and send the key off to be translated against whichever
        /// layout won the race. Returns true when the key was swallowed and replayed.
        /// </summary>
        public bool OnKey(ref API.KBDLLHOOKSTRUCT key, bool isKeyDown)
        {
            if (Paused || ownerWindow == IntPtr.Zero || !isKeyDown)
            {
                return false;
            }

            DrainRawInput(false);

            if (config.VerboseLogging)
            {
                Log.Write("    hook key vk=0x" + key.vkCode.ToString("X2") + " pending=" + deviceChangePending);
            }

            if (deviceChangePending && SwitchForCurrentDevice(ref key))
            {
                return true;
            }

            // Whatever the drain deferred still has to happen, even when the key goes through as it
            // was: the keyboard is identified now and the next keystroke should not wait for it.
            ApplyLayoutForCurrentDevice();
            return false;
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

            return ReplayAfterSwitch(ref key, "switched to " + target.Name);
        }

        /// <summary>
        /// Swallows a key and sends it again, so the application translates it against the layout
        /// just switched to rather than the one that was active when it was pressed. Returns false
        /// when it could not be re-sent, which leaves the key to go through untouched - this one
        /// keystroke keeps the old layout, but it is never lost.
        /// </summary>
        private bool ReplayAfterSwitch(ref API.KBDLLHOOKSTRUCT key, string reason)
        {
            if (!CanInjectIntoForeground())
            {
                // Cannot inject into a window running higher than us, so this key keeps the old layout.
                return false;
            }

            bool replayed = LowLevelKeyboardHook.Replay(ref key, true);
            if (replayed)
            {
                NoteSelfInjection();
            }
            Log.Write(string.Format("Held key sc={0} ({1}), replayed={2}", key.scanCode, reason, replayed));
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
