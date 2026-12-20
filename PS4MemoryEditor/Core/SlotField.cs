using System;
using System.Globalization;
using System.Linq;

namespace PS4_Elf_Loader.Core
{
    // A little-endian unsigned field inside one slot.
    public sealed class SlotField
    {
        public string Name { get; }
        public int Offset { get; }
        public int Size { get; }
        // true: size follows from the sheet's spacing between fields; false: a guess until a PS4 dump confirms it
        public bool SizeFromSpacing { get; }
        public uint Max => Size == 4 ? uint.MaxValue : (1u << (8 * Size)) - 1;

        public SlotField(string name, int offset, int size, bool sizeFromSpacing)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (size != 1 && size != 2 && size != 4) throw new ArgumentOutOfRangeException(nameof(size), "Size must be 1, 2 or 4.");
            Name = name; Offset = offset; Size = size; SizeFromSpacing = sizeFromSpacing;
        }

        public uint Read(byte[] slot)
        {
            CheckSlot(slot);
            uint v = 0;
            for (int i = Size - 1; i >= 0; i--) v = (v << 8) | slot[Offset + i];
            return v;
        }

        public byte[] Write(byte[] slot, uint value)
        {
            CheckSlot(slot);
            if (!TryCheck(value, out string error)) throw new ArgumentOutOfRangeException(nameof(value), error);
            var outp = (byte[])slot.Clone();
            for (int i = 0; i < Size; i++) outp[Offset + i] = (byte)(value >> (8 * i));
            return outp;
        }

        public bool TryCheck(uint value, out string error)
        {
            error = value <= Max ? null : $"{Name} holds {Size} byte(s), max {Max}.";
            return error == null;
        }

        // Accepts decimal ("190") or hex ("0xBE").
        public bool TryParse(string text, out uint value, out string error)
        {
            value = 0;
            string t = text?.Trim() ?? "";
            ulong v = 0;
            bool ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? MemoryMath.TryParseHex(t, out v)
                : t.Length > 0 && t.All(char.IsDigit) && ulong.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out v);
            if (!ok) { error = $"'{text}' is not a number (use 190 or 0xBE)."; return false; }
            if (v > Max) { error = $"{Name} holds {Size} byte(s), max {Max}."; return false; }
            value = (uint)v; error = null;
            return true;
        }

        private void CheckSlot(byte[] slot)
        {
            if (slot == null || slot.Length < Offset + Size)
                throw new ArgumentException($"Slot data too short for {Name}.", nameof(slot));
        }
    }

    // Offsets from Pozzum's 1.04 sheet (consistent across all 409 slots). Values are game IDs, e.g. 3343 = 0F 0D.
    public static class Wwe2k19Fields
    {
        public static readonly SlotField[] Pofo =
        {
            new SlotField("Height", 0x06, 2, false),
            new SlotField("Unlock", 0x20, 1, false),
            new SlotField("Gender", 0x24, 1, false),
            new SlotField("Weight Class", 0x2A, 1, false),
        };

        public static readonly SlotField[] Moveset =
        {
            new SlotField("Entrance Animation", 0x40, 4, true),
            new SlotField("Entrance Animation (Champion)", 0x44, 4, true),
            new SlotField("Entrance Animation (MitB)", 0x48, 4, true),
            new SlotField("Entrance Music", 0x4C, 4, true),
            new SlotField("Titantron", 0x50, 4, true),
            new SlotField("Minitron", 0x54, 4, true),
            new SlotField("Walltron / Banner", 0x58, 4, true),
            new SlotField("Walltron / Banner 2", 0x5C, 4, true),
            new SlotField("Ramp", 0x60, 4, true),
            new SlotField("Apron / Post", 0x64, 4, true),
            new SlotField("Victory Animation (Face)", 0x380, 2, true),
            new SlotField("Victory Animation (Heel)", 0x382, 2, true),
            new SlotField("Victory Animation (Champ Face)", 0x384, 2, true),
            new SlotField("Victory Animation (Champ Heel)", 0x386, 2, true),
            new SlotField("Victory Music", 0x388, 2, false),
        };

        public static SlotField[] For(SlotTableSpec spec) => spec == Wwe2k19.PofoSlots ? Pofo : Moveset;
    }
}
