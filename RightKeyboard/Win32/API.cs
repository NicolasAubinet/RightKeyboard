using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RightKeyboard.Win32
{
    /// <summary>
    /// Exposes the Win32 API functions used by RightKeyboard.
    /// </summary>
    public static class API
    {
        #region Raw input

        public const uint RIDEV_REMOVE = 0x00000001;
        public const uint RIDEV_INPUTSINK = 0x00000100;
        public const uint RIDEV_DEVNOTIFY = 0x00002000;

        public const int WM_INPUT_DEVICE_CHANGE = 0x00FE;
        public const int WM_INPUT = 0x00FF;

        public const int GIDC_ARRIVAL = 1;
        public const int GIDC_REMOVAL = 2;

        public const int RID_INPUT = 0x10000003;
        public const int RID_HEADER = 0x10000005;

        public const int RIM_TYPEKEYBOARD = 1;

        /// <summary>RAWKEYBOARD.Flags: the key went down when clear, came up when set.</summary>
        public const ushort RI_KEY_BREAK = 0x01;

        public const uint RIDI_DEVICENAME = 0x20000007;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RAWINPUTDEVICE[] pRawInputDevices,
            int uiNumDevices,
            int cbSize);

        public static bool RegisterRawInputDevices(params RAWINPUTDEVICE[] rawInputDevices)
        {
            return RegisterRawInputDevices(rawInputDevices, rawInputDevices.Length, Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICELIST
        {
            public IntPtr hDevice;
            public int dwType;
        }

        [DllImport("user32.dll")]
        private static extern int GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] pRawInputDeviceList, ref uint puiNumDevices, int cbSize);

        public static RAWINPUTDEVICELIST[] GetRawInputDeviceList()
        {
            int entrySize = Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
            uint count = 0;
            if (GetRawInputDeviceList(null, ref count, entrySize) != 0 || count == 0)
            {
                return Array.Empty<RAWINPUTDEVICELIST>();
            }

            var deviceList = new RAWINPUTDEVICELIST[count];
            int written = GetRawInputDeviceList(deviceList, ref count, entrySize);
            if (written < 0)
            {
                return Array.Empty<RAWINPUTDEVICELIST>();
            }
            if (written < deviceList.Length)
            {
                Array.Resize(ref deviceList, written);
            }
            return deviceList;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetRawInputDeviceInfo(IntPtr deviceHandle, uint command, [Out] StringBuilder data, ref uint dataSize);

        /// <summary>
        /// Returns the device interface path of a raw input device, or null if it cannot be read.
        /// </summary>
        public static string GetRawInputDeviceName(IntPtr deviceHandle)
        {
            uint dataSize = 0;
            if (GetRawInputDeviceInfo(deviceHandle, RIDI_DEVICENAME, null, ref dataSize) != 0 || dataSize == 0)
            {
                return null;
            }

            var buffer = new StringBuilder((int)dataSize + 1);
            return GetRawInputDeviceInfo(deviceHandle, RIDI_DEVICENAME, buffer, ref dataSize) > 0 ? buffer.ToString() : null;
        }

        [DllImport("user32.dll", SetLastError = false)]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref int pcbSize, int cbSizeHeader);

        /// <summary>
        /// Reads a raw input message, header and keyboard payload together. Returns false if the
        /// data is no longer available. <paramref name="keyboard"/> is left zeroed for a record of
        /// any other type, which the caller's check on dwType is expected to discard anyway.
        /// </summary>
        public static bool TryGetRawKeyboardInput(IntPtr hRawInput, out RAWINPUTHEADER header, out RAWKEYBOARD keyboard)
        {
            header = default;
            keyboard = default;

            int headerSize = Marshal.SizeOf<RAWINPUTHEADER>();
            // Sized for the largest record rather than for a keyboard one: GetRawInputData refuses
            // a buffer too small for whatever arrived, and refusing it would lose the header too.
            int size = headerSize + 64;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint result = GetRawInputData(hRawInput, RID_INPUT, buffer, ref size, headerSize);
                if (result == uint.MaxValue || result == 0)
                {
                    return false;
                }

                header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                if (header.dwType == RIM_TYPEKEYBOARD && result >= headerSize + Marshal.SizeOf<RAWKEYBOARD>())
                {
                    keyboard = Marshal.PtrToStructure<RAWKEYBOARD>(buffer + headerSize);
                }
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        #endregion

        #region HID device strings

        private const uint GENERIC_NONE = 0;
        private const uint FILE_SHARE_READ_WRITE = 0x00000003;
        private const uint OPEN_EXISTING = 3;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
            uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetProductString(SafeFileHandle device, [Out] StringBuilder buffer, int bufferLength);

        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetManufacturerString(SafeFileHandle device, [Out] StringBuilder buffer, int bufferLength);

        /// <summary>
        /// Reads the USB product and manufacturer strings straight from the device. The registry only
        /// has the generic class name ("HID Keyboard Device"), which cannot tell two keyboards apart.
        /// Opened with no access rights, which is the documented way to query HID metadata without
        /// interfering with the device.
        /// </summary>
        public static string GetHidProductName(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath))
            {
                return null;
            }

            try
            {
                using SafeFileHandle device = CreateFile(
                    devicePath, GENERIC_NONE, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (device.IsInvalid)
                {
                    return null;
                }

                var buffer = new StringBuilder(256);
                string product = HidD_GetProductString(device, buffer, buffer.Capacity * 2) ? buffer.ToString().Trim() : null;

                buffer.Clear();
                string manufacturer = HidD_GetManufacturerString(device, buffer, buffer.Capacity * 2) ? buffer.ToString().Trim() : null;

                if (string.IsNullOrWhiteSpace(product))
                {
                    return null;
                }
                return string.IsNullOrWhiteSpace(manufacturer) || product.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase)
                    ? product
                    : manufacturer + " " + product;
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion

        #region Keyboard layouts

        public const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;

        public const int SPI_SETDEFAULTINPUTLANG = 90;
        public const int SPIF_SENDCHANGE = 2;

        public const uint KLF_ACTIVATE = 0x00000001;

        [DllImport("user32.dll")]
        private static extern uint GetKeyboardLayoutList(int nBuff, [Out] IntPtr[] lpList);

        public static IntPtr[] GetKeyboardLayoutList()
        {
            int count = (int)GetKeyboardLayoutList(0, null);
            if (count <= 0)
            {
                return Array.Empty<IntPtr>();
            }

            var handles = new IntPtr[count];
            int written = (int)GetKeyboardLayoutList(count, handles);
            if (written < count)
            {
                Array.Resize(ref handles, Math.Max(written, 0));
            }
            return handles;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint flags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr[] pvParam, uint fWinIni);

        public const uint BSM_APPLICATIONS = 0x00000008;
        public const uint BSF_POSTMESSAGE = 0x00000010;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int BroadcastSystemMessage(uint dwFlags, ref uint lpdwRecipients, uint uiMessage, IntPtr wParam, IntPtr lParam);

        #endregion

        #region Windows and messages

        public const uint PM_REMOVE = 0x0001;

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>
        /// Whether synthesized input stands a chance of reaching this window. SendInput is silently
        /// dropped by UIPI when the target runs at a higher integrity level, and a process we cannot
        /// even open for a limited query is exactly that case.
        /// </summary>
        public static bool CanInjectInto(uint processId)
        {
            if (processId == 0)
            {
                return false;
            }

            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero)
            {
                return false;
            }
            CloseHandle(process);
            return true;
        }

        #endregion

        #region Low level keyboard hook

        public const int WH_KEYBOARD_LL = 13;
        public const int HC_ACTION = 0;

        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;

        public const uint LLKHF_EXTENDED = 0x01;
        public const uint LLKHF_INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        #endregion

        #region Synthesized input

        public const uint INPUT_KEYBOARD = 1;

        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_SCANCODE = 0x0008;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray)] INPUT[] pInputs, int cbSize);

        #endregion
    }
}
