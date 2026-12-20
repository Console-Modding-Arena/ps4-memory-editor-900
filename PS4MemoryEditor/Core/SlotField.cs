using System;
using System.Collections.Generic;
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
        // true: size confirmed against real pofo/moveset files; false: still a guess
        public bool SizeConfirmed { get; }
        public uint Max => Size == 4 ? uint.MaxValue : (1u << (8 * Size)) - 1;

        // Optional friendly form: named values (gender...), or a unit with a scale (height is stored as cm x 20).
        private readonly IReadOnlyDictionary<uint, string> labels;
        private readonly string unit;
        private readonly int scale;

        public SlotField(string name, int offset, int size, bool sizeConfirmed,
                         IReadOnlyDictionary<uint, string> labels = null, string unit = null, int scale = 1)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (size != 1 && size != 2 && size != 4) throw new ArgumentOutOfRangeException(nameof(size), "Size must be 1, 2 or 4.");
            if (scale < 1) throw new ArgumentOutOfRangeException(nameof(scale));
            Name = name; Offset = offset; Size = size; SizeConfirmed = sizeConfirmed;
            this.labels = labels; this.unit = unit; this.scale = scale;
        }

        public string Display(uint raw)
        {
            if (labels != null) return labels.TryGetValue(raw, out var l) ? l : $"{raw} (unknown)";
            if (unit == null) return raw.ToString(CultureInfo.InvariantCulture);
            return ((decimal)raw / scale).ToString("0.##", CultureInfo.InvariantCulture) + " " + unit;
        }

        // Accepts what Display shows (label, "183 cm", "482 lbs") as well as plain numbers.
        public bool TryParseInput(string text, out uint value, out string error)
        {
            value = 0;
            string t = text?.Trim() ?? "";
            if (labels != null)
            {
                var hit = labels.FirstOrDefault(kv => string.Equals(kv.Value, t, StringComparison.OrdinalIgnoreCase));
                if (hit.Value != null) { value = hit.Key; error = null; return true; }
                if (t.EndsWith("(unknown)", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - "(unknown)".Length).Trim();
                if (TryParse(t, out value, out error)) return true;
                error = $"Use one of: {string.Join(", ", labels.Values)} (or a number).";
                return false;
            }
            if (unit != null && t.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - unit.Length).Trim();
            if (scale == 1) return TryParse(t, out value, out error);

            string n = t.Replace(',', '.');
            if (n.Length == 0 || !decimal.TryParse(n, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d))
            {
                error = $"'{text}' is not a number of {unit} (for example 183 or 183.5).";
                return false;
            }
            decimal scaled = Math.Round(d * scale, MidpointRounding.AwayFromZero);
            if (scaled > Max) { error = $"{Name} can be at most {((decimal)Max / scale).ToString("0.##", CultureInfo.InvariantCulture)} {unit}."; return false; }
            value = (uint)scaled; error = null;
            return true;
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
        // Sizes confirmed against 135 real pofo files: height = cm x 20 (Big Daddy V 4304 = 215 cm), weight in lbs
        // (Big Daddy V 482, Becky Lynch 135), character ID matches known IDs (Becky 611), official name ID = 3000 + character ID.
        public static readonly SlotField[] Pofo =
        {
            new SlotField("Character ID", 0x00, 2, true),
            new SlotField("Height", 0x06, 2, true, unit: "cm", scale: 20),
            new SlotField("Name ID", 0x08, 2, true),
            new SlotField("Unlock", 0x20, 1, true, new Dictionary<uint, string> { [0] = "Locked", [1] = "Unlocked" }),
            new SlotField("Gender", 0x24, 1, true, new Dictionary<uint, string> { [0] = "Male", [1] = "Female" }),
            new SlotField("Weight (lbs)", 0x28, 2, true, unit: "lbs"),
            new SlotField("Weight Class", 0x2A, 1, true, new Dictionary<uint, string> {
                [1] = "Cruiserweight", [2] = "Light Heavyweight", [3] = "Heavyweight", [4] = "Super Heavyweight" }),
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
