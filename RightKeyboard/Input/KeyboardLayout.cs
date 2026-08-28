using System;

namespace RightKeyboard.Input
{
    /// <summary>
    /// An installed keyboard layout. The HKL is kept as a 32 bit unsigned value because layout
    /// handles of secondary layouts (US-International, Dvorak, ...) look like 0xF0C10C0C and
    /// overflow a signed int.
    /// </summary>
    public sealed class KeyboardLayout
    {
        /// <summary>Low 32 bits of the input locale identifier.</summary>
        public uint Hkl { get; }

        /// <summary>Human readable layout name, e.g. "French" or "United States-International".</summary>
        public string Name { get; }

        /// <summary>High word of the HKL: the layout id.</summary>
        public ushort LayoutId => (ushort)(Hkl >> 16);

        /// <summary>Low word of the HKL: the language id.</summary>
        public ushort LanguageId => (ushort)(Hkl & 0xFFFF);

        public KeyboardLayout(uint hkl, string name)
        {
            Hkl = hkl;
            Name = name;
        }

        public IntPtr ToHandle() => new IntPtr(unchecked((int)Hkl));

        /// <summary>Reads an HKL out of an IntPtr without the overflow that IntPtr.ToInt32 throws.</summary>
        public static uint FromHandle(IntPtr handle) => unchecked((uint)handle.ToInt64());

        public string ToHexString() => Hkl.ToString("X8");

        public static bool TryParseHex(string text, out uint hkl)
        {
            return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out hkl);
        }

        public override string ToString() => Name + " (" + ToHexString() + ")";
    }
}
