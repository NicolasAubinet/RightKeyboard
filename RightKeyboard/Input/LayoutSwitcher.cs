using System;
using RightKeyboard.Win32;

namespace RightKeyboard.Input
{
    /// <summary>
    /// Applies a keyboard layout. Layouts are per thread on Windows, so the only change that matters
    /// for the key about to be typed is the one applied to the foreground window.
    /// </summary>
    public static class LayoutSwitcher
    {
        /// <summary>Input locale identifier currently active in the foreground window, 0 if unknown.</summary>
        public static uint GetForegroundLayout(IntPtr foregroundWindow)
        {
            if (foregroundWindow == IntPtr.Zero)
            {
                return 0;
            }

            uint threadId = API.GetWindowThreadProcessId(foregroundWindow, out _);
            return threadId == 0 ? 0 : KeyboardLayout.FromHandle(API.GetKeyboardLayout(threadId));
        }

        /// <summary>
        /// Posts the layout change to the foreground window. Posted messages are retrieved before
        /// hardware input messages, so a keystroke replayed straight after this call is translated
        /// with the new layout.
        /// </summary>
        public static void ApplyToForeground(IntPtr foregroundWindow, uint hkl)
        {
            if (foregroundWindow == IntPtr.Zero || hkl == 0)
            {
                return;
            }
            API.PostMessage(foregroundWindow, API.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, new IntPtr(unchecked((int)hkl)));
        }

        /// <summary>
        /// Makes the layout the system default, so other windows pick it up when they next take the
        /// focus - what the Windows layout hotkey does. Nothing is sent to them: a request posted to
        /// every top level window also reaches the hidden text services windows inside other
        /// applications, and handling it there froze Fork's UI thread for good. SPIF_SENDCHANGE is
        /// left out for the same reason, as it broadcasts WM_SETTINGCHANGE to every window.
        /// </summary>
        public static void ApplyToSystem(uint hkl)
        {
            if (hkl == 0)
            {
                return;
            }

            var handle = new IntPtr(unchecked((int)hkl));
            API.SystemParametersInfo(API.SPI_SETDEFAULTINPUTLANG, 0, new[] { handle }, 0);
        }
    }
}
