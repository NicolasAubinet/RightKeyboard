using System;
using System.Runtime.InteropServices;
using RightKeyboard.Config;
using RightKeyboard.Win32;

namespace RightKeyboard.Input
{
    /// <summary>
    /// A WH_KEYBOARD_LL hook, which is the only place where a keystroke can still be intercepted
    /// before it is queued to the foreground application.
    ///
    /// WM_INPUT alone cannot fix the first keystroke: it is posted to our own message queue and
    /// processed after the application has already translated the key with the previous layout.
    /// </summary>
    public sealed class LowLevelKeyboardHook : IDisposable
    {
        /// <summary>Returns true to swallow the key, meaning the handler took responsibility for replaying it.</summary>
        public delegate bool KeyHandler(ref API.KBDLLHOOKSTRUCT key, bool isKeyDown);

        private readonly KeyHandler handler;
        private readonly API.HookProc callback;
        private IntPtr hookHandle;

        public bool IsInstalled => hookHandle != IntPtr.Zero;

        public LowLevelKeyboardHook(KeyHandler handler)
        {
            this.handler = handler;
            // Kept in a field: the delegate must outlive the native hook registration.
            callback = OnHookMessage;
        }

        public bool Install()
        {
            if (hookHandle != IntPtr.Zero)
            {
                return true;
            }

            hookHandle = API.SetWindowsHookEx(API.WH_KEYBOARD_LL, callback, API.GetModuleHandle(null), 0);
            if (hookHandle == IntPtr.Zero)
            {
                Log.Write("SetWindowsHookEx failed, error " + Marshal.GetLastWin32Error());
                return false;
            }

            Log.Write("Low level keyboard hook installed");
            return true;
        }

        public void Uninstall()
        {
            if (hookHandle == IntPtr.Zero)
            {
                return;
            }
            API.UnhookWindowsHookEx(hookHandle);
            hookHandle = IntPtr.Zero;
            Log.Write("Low level keyboard hook removed");
        }

        private IntPtr OnHookMessage(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode != API.HC_ACTION)
            {
                return API.CallNextHookEx(hookHandle, nCode, wParam, lParam);
            }

            try
            {
                int message = (int)(wParam.ToInt64() & 0xFFFFFFFF);
                bool isKeyDown = message == API.WM_KEYDOWN || message == API.WM_SYSKEYDOWN;
                bool isKeyUp = message == API.WM_KEYUP || message == API.WM_SYSKEYUP;

                if (isKeyDown || isKeyUp)
                {
                    var key = Marshal.PtrToStructure<API.KBDLLHOOKSTRUCT>(lParam);

                    // Keys we replayed ourselves come back through here; letting them through
                    // unexamined is what stops the replay from looping.
                    if ((key.flags & API.LLKHF_INJECTED) == 0 && handler(ref key, isKeyDown))
                    {
                        return new IntPtr(1);
                    }
                }
            }
            catch (Exception error)
            {
                // An exception escaping into the hook would take down the whole input stack.
                Log.Write("Hook callback failed: " + error);
            }

            return API.CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        /// <summary>
        /// Re-sends a swallowed key as a scan code so Windows translates it through whatever layout
        /// is active now, rather than the one that was active when it was pressed.
        /// Returns false when the injection was refused, which happens for windows running at a
        /// higher integrity level than this process.
        /// </summary>
        public static bool Replay(ref API.KBDLLHOOKSTRUCT key, bool isKeyDown)
        {
            var input = new API.INPUT { type = API.INPUT_KEYBOARD };
            input.u.ki.time = 0;
            input.u.ki.dwExtraInfo = IntPtr.Zero;

            uint flags = isKeyDown ? 0 : API.KEYEVENTF_KEYUP;
            if ((key.flags & API.LLKHF_EXTENDED) != 0)
            {
                flags |= API.KEYEVENTF_EXTENDEDKEY;
            }

            if (key.scanCode != 0)
            {
                input.u.ki.wVk = 0;
                input.u.ki.wScan = (ushort)key.scanCode;
                input.u.ki.dwFlags = flags | API.KEYEVENTF_SCANCODE;
            }
            else
            {
                input.u.ki.wVk = (ushort)key.vkCode;
                input.u.ki.wScan = 0;
                input.u.ki.dwFlags = flags;
            }

            if (API.SendInput(1, new[] { input }, Marshal.SizeOf<API.INPUT>()) == 1)
            {
                return true;
            }

            Log.Write("SendInput replay failed, error " + Marshal.GetLastWin32Error());
            return false;
        }

        public void Dispose()
        {
            Uninstall();
        }
    }
}
