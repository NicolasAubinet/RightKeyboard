using System.Runtime.InteropServices;

namespace RightKeyboard.Win32
{
    /// <summary>
    /// The keyboard payload of a raw input record: what the header says the device did.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RAWKEYBOARD
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;

        /// <summary>
        /// Whatever the sender put in dwExtraInfo, for a keystroke that came from SendInput. Zero
        /// for a real keypress, and the only thing that can tell two injecting programs apart.
        /// </summary>
        public uint ExtraInformation;
    }
}
