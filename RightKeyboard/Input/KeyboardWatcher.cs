using System;
using System.Collections.Generic;
using System.Diagnostics;
using RightKeyboard.Config;
using RightKeyboard.Devices;
using RightKeyboard.Win32;

namespace RightKeyboard.Input
{
    /// <summary>
    /// Ties raw input, the stored mappings and layout switching together.
    ///
    /// The awkward part is that the two sources of truth disagree on timing. Raw input says which
    /// keyboard produced a keystroke but is delivered to our message queue afterwards; the low level
    /// hook runs before the key reaches the application but does not know the device. Measurement on
    /// real hardware shows the raw input is not merely late, it is not available at all while the
    /// hook is running, so waiting for it inside the hook can never work.
    ///
    /// Instead the first keystroke after a pause is swallowed and replayed once the message loop has
    /// delivered the raw input and the layout has been switched. Continuous typing is passed straight
    /// through: hands that never left the keyboard cannot have moved to another one.
    /// </summary>
    public sealed class KeyboardWatcher
    {
        /// <summary>How long a swallowed keystroke may be held before it is replayed regardless.</summary>
        public const int MaxArbitrationMs = 80;

        private readonly DeviceRegistry registry;
        private readonly Dictionary<string, KeyboardLayout> layoutCache = new Dictionary<string, KeyboardLayout>(StringComparer.OrdinalIgnoreCase);
        private readonly List<PendingKey> pendingKeys = new List<PendingKey>();
        private readonly Stopwatch arbitrationClock = new Stopwatch();

        private AppConfig config;
        private IntPtr ownerWindow;

        private IntPtr currentDeviceHandle;
        private KeyboardDevice currentDevice;
        private long rawInputSequence;
        private bool deviceChangePending;

        private bool arbitrating;
        private uint lastKeyTimeMs;

        private uint cachedInjectablePid;
        private bool cachedInjectable;

        private struct PendingKey
        {
            public API.KBDLLHOOKSTRUCT Key;
            public bool IsKeyDown;
        }

        /// <summary>
        /// Raised when an unmapped keyboard is used. Can fire from inside the hook callback, so
        /// handlers must defer any UI to the message loop rather than showing it synchronously.
        /// </summary>
        public event Action<KeyboardDevice> UnknownDeviceUsed;

        /// <summary>Raised when the watcher wants the slow, system wide switch done off the keystroke path.</summary>
        public event Action<uint> SystemLayoutChangeRequested;

        /// <summary>Raised when a keystroke is held back, so the owner can arm the timeout backstop.</summary>
        public event Action ArbitrationStarted;

        /// <summary>Raised when the held keystrokes have been replayed.</summary>
        public event Action ArbitrationFinished;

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
        /// Reads one WM_INPUT message. Returns true when it came from a different keyboard than the
        /// previous one.
        /// </summary>
        public bool ProcessRawInput(IntPtr rawInputHandle)
        {
            if (!API.TryGetRawInputHeader(rawInputHandle, out RAWINPUTHEADER header) || header.dwType != API.RIM_TYPEKEYBOARD)
            {
                return false;
            }

            // Input we synthesized ourselves is reported with a null device and identifies nothing.
            if (header.hDevice == IntPtr.Zero)
            {
                return false;
            }

            rawInputSequence++;

            if (config.VerboseLogging)
            {
                Log.Write("    raw input #" + rawInputSequence + " device=0x" + header.hDevice.ToInt64().ToString("X")
                          + (arbitrating ? "  <-- while holding a key" : string.Empty));
            }

            bool deviceChanged = header.hDevice != currentDeviceHandle;
            if (deviceChanged)
            {
                currentDeviceHandle = header.hDevice;
                currentDevice = registry.Resolve(header.hDevice);
                deviceChangePending = true;
                Log.Write("Active keyboard: " + (currentDevice?.Description ?? "unknown") + " [" + (currentDevice?.StableId ?? "?") + "]");
            }

            // Any raw input identifies the keystroke being held, whether or not it named a different
            // keyboard. Releasing only on a change left every arbitration to run to the full timeout.
            if (arbitrating)
            {
                CompleteArbitration(false);
            }
            return deviceChanged;
        }

        /// <summary>Forgets the active device so the next keystroke is re-evaluated.</summary>
        public void InvalidateCurrentDevice()
        {
            currentDeviceHandle = IntPtr.Zero;
            currentDevice = null;
            deviceChangePending = true;
        }

        /// <summary>
        /// Pulls raw input already sitting in our queue without running the message loop. Cheap, and
        /// occasionally it has already arrived.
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
        /// Hook callback. Returns true when the key was swallowed, in which case this class is
        /// responsible for replaying it.
        /// </summary>
        public bool OnKey(ref API.KBDLLHOOKSTRUCT key, bool isKeyDown)
        {
            if (Paused || ownerWindow == IntPtr.Zero)
            {
                return false;
            }

            // Once one key is held back, everything that follows must be held back too, or the
            // application would see them out of order.
            if (arbitrating)
            {
                pendingKeys.Add(new PendingKey { Key = key, IsKeyDown = isKeyDown });
                return true;
            }

            if (!isKeyDown)
            {
                return false;
            }

            DrainRawInput();

            uint gapMs = key.time - lastKeyTimeMs;
            lastKeyTimeMs = key.time;

            // The device is already known to have changed: switch and replay without a round trip.
            if (deviceChangePending)
            {
                return SwitchForCurrentDevice(ref key);
            }

            // Mid-burst typing. The user's hands have not left the keyboard, so it cannot have changed.
            if (gapMs < (uint)config.ArbitrationIdleMs)
            {
                if (config.VerboseLogging)
                {
                    Log.Write("Passing key sc=" + key.scanCode + " through, only " + gapMs + " ms since the last one");
                }
                return false;
            }

            if (!CanInjectIntoForeground())
            {
                // Swallowing here would drop the key instead of merely mistyping it.
                return false;
            }

            arbitrating = true;
            arbitrationClock.Restart();
            pendingKeys.Add(new PendingKey { Key = key, IsKeyDown = true });
            Log.Write("Holding key sc=" + key.scanCode + " after a " + gapMs + " ms gap, waiting to be told which keyboard");
            ArbitrationStarted?.Invoke();
            return true;
        }

        /// <summary>
        /// Finishes a held-back keystroke: either because the raw input identifying the keyboard has
        /// just been delivered to the message loop, or because the backstop timer gave up waiting.
        /// </summary>
        public void CompleteArbitration(bool timedOut)
        {
            if (!arbitrating)
            {
                return;
            }

            if (timedOut)
            {
                Log.Write("Raw input did not arrive within " + MaxArbitrationMs + " ms; replaying the key unchanged");
            }
            else if (deviceChangePending)
            {
                ApplyLayoutToForeground();
            }

            Log.Write("Arbitration finished after " + arbitrationClock.ElapsedMilliseconds + " ms, replaying "
                      + pendingKeys.Count + " key(s)");

            // Cleared before replaying so that a key pressed during the replay is passed straight
            // through rather than queued behind keys that are already on their way out.
            arbitrating = false;
            FlushPendingKeys();
            ArbitrationFinished?.Invoke();
        }

        /// <summary>Switches the layout for the keyboard already identified, and replays the key.</summary>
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

            if (!CanInjectIntoForeground())
            {
                // Cannot replay into this window, so switch anyway and accept that this one key
                // still carries the old layout.
                LayoutSwitcher.ApplyToForeground(foregroundWindow, target.Hkl);
                SystemLayoutChangeRequested?.Invoke(target.Hkl);
                return false;
            }

            LayoutSwitcher.ApplyToForeground(foregroundWindow, target.Hkl);
            SystemLayoutChangeRequested?.Invoke(target.Hkl);

            bool replayed = LowLevelKeyboardHook.Replay(ref key, true);
            Log.Write(string.Format("Switched to {0} before key sc={1}, replayed={2}", target.Name, key.scanCode, replayed));
            return replayed;
        }

        private void ApplyLayoutToForeground()
        {
            KeyboardDevice device = currentDevice;
            if (device == null)
            {
                return;
            }

            KeyboardLayout target = GetLayoutFor(device);
            if (target == null)
            {
                deviceChangePending = false;
                UnknownDeviceUsed?.Invoke(device);
                return;
            }

            deviceChangePending = false;

            IntPtr foregroundWindow = API.GetForegroundWindow();
            if (LayoutSwitcher.GetForegroundLayout(foregroundWindow) == target.Hkl)
            {
                return;
            }

            LayoutSwitcher.ApplyToForeground(foregroundWindow, target.Hkl);
            SystemLayoutChangeRequested?.Invoke(target.Hkl);
            Log.Write("Switched to " + target.Name + " for " + device.Description);
        }

        private void FlushPendingKeys()
        {
            for (int i = 0; i < pendingKeys.Count; i++)
            {
                PendingKey pending = pendingKeys[i];
                if (!LowLevelKeyboardHook.Replay(ref pending.Key, pending.IsKeyDown))
                {
                    Log.Write("Replay failed; " + (pendingKeys.Count - i) + " keystroke(s) lost");
                    break;
                }
            }
            pendingKeys.Clear();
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

        /// <summary>
        /// Applies the mapped layout without intercepting anything. Used when the hook is disabled,
        /// where the first keystroke is still typed with the previous layout.
        /// </summary>
        public void ApplyLayoutForCurrentDevice()
        {
            if (!deviceChangePending || currentDevice == null)
            {
                return;
            }

            KeyboardDevice device = currentDevice;
            KeyboardLayout target = GetLayoutFor(device);
            deviceChangePending = false;

            if (target == null)
            {
                UnknownDeviceUsed?.Invoke(device);
                return;
            }

            LayoutSwitcher.ApplyToForeground(API.GetForegroundWindow(), target.Hkl);
            LayoutSwitcher.ApplyToSystem(target.Hkl);
            Log.Write("Applied " + target.Name + " for " + device.Description);
        }

        /// <summary>
        /// Reports an unmapped keyboard from the raw input path. Raw input sees every keyboard, even
        /// one whose keystrokes another program swallows before the hook chain reaches us, so relying
        /// on the hook alone means a captured keyboard is never offered a layout.
        /// </summary>
        public void NotifyIfCurrentDeviceUnmapped()
        {
            KeyboardDevice device = currentDevice;
            if (device == null || !deviceChangePending || GetLayoutFor(device) != null)
            {
                return;
            }
            UnknownDeviceUsed?.Invoke(device);
        }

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
