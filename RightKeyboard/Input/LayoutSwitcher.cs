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
        /// Tells the rest of the system about the change: every other top level window, plus the
        /// default layout for windows created from now on. Too slow for the keystroke path.
        /// </summary>
        public static void ApplyToSystem(uint hkl)
        {
            if (hkl == 0)
            {
                return;
            }

            var handle = new IntPtr(unchecked((int)hkl));

            uint recipients = API.BSM_APPLICATIONS;
            API.BroadcastSystemMessage(API.BSF_POSTMESSAGE, ref recipients, API.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, handle);
            API.SystemParametersInfo(API.SPI_SETDEFAULTINPUTLANG, 0, new[] { handle }, API.SPIF_SENDCHANGE);
        }
    }
}
