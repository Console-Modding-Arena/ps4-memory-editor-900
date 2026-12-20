using System;
using System.Linq;

namespace PS4_Elf_Loader.Core
{
    // A WWE table viewed as equal-sized superstar slots.
    public sealed class SlotTableSpec
    {
        public GameRegion Region { get; }
        public int SlotSize { get; }
        public int SlotCount => Region.Length / SlotSize;

        public SlotTableSpec(GameRegion region, int slotSize)
        {
            if (slotSize <= 0) throw new ArgumentOutOfRangeException(nameof(slotSize));
            if (region.Length % slotSize != 0) throw new ArgumentException($"{region.Name} length is not a multiple of {slotSize}.", nameof(slotSize));
            Region = region; SlotSize = slotSize;
        }

        internal void CheckSlot(int slot)
        {
            if (slot < 0 || slot >= SlotCount)
                throw new ArgumentOutOfRangeException(nameof(slot), $"Slot must be 0..{SlotCount - 1} on PS4.");
        }

        internal void CheckSlotBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length != SlotSize)
                throw new ArgumentException($"{Region.Name} slot must be {SlotSize} bytes, got {bytes?.Length ?? 0}.", nameof(bytes));
        }
    }

    public sealed class SlotTable
    {
        public SlotTableSpec Spec { get; }
        private readonly byte[] data;

        public SlotTable(SlotTableSpec spec, byte[] table)
        {
            Spec = spec;
            if (table == null || table.Length != spec.Region.Length)
                throw new ArgumentException($"{spec.Region.Name} file must be exactly 0x{spec.Region.Length:X} bytes, got 0x{table?.Length ?? 0:X}.", nameof(table));
            data = (byte[])table.Clone();
        }

        public byte[] GetSlot(int slot)
        {
            Spec.CheckSlot(slot);
            var b = new byte[Spec.SlotSize];
            Buffer.BlockCopy(data, slot * Spec.SlotSize, b, 0, Spec.SlotSize);
            return b;
        }

        public void SetSlot(int slot, byte[] bytes)
        {
            Spec.CheckSlot(slot);
            Spec.CheckSlotBytes(bytes);
            Buffer.BlockCopy(bytes, 0, data, slot * Spec.SlotSize, Spec.SlotSize);
        }

        public byte[] ToArray() => (byte[])data.Clone();

        // Which table a file belongs to, from its size alone (single slot or full dump).
        public static bool TryDetect(int length, out SlotTableSpec spec, out bool isFullDump)
        {
            foreach (var s in new[] { Wwe2k19.PofoSlots, Wwe2k19.MovesetSlots })
            {
                if (length == s.SlotSize) { spec = s; isFullDump = false; return true; }
                if (length == s.Region.Length) { spec = s; isFullDump = true; return true; }
            }
            spec = null; isFullDump = false;
            return false;
        }

        public static string AcceptedSizesText() =>
            "484 bytes (one wrestler info slot), 3464 bytes (one moveset slot), " +
            "0x30544 bytes (full wrestler info dump) or 0x159E48 bytes (full movesets dump)";

        // An import file is either one exported slot, or a full dump plus the slot number to take from it.
        public static byte[] ExtractSlot(SlotTableSpec spec, byte[] file, int? sourceSlot)
        {
            if (file == null) throw new ArgumentException("No file data.", nameof(file));
            if (file.Length == spec.SlotSize)
            {
                if (sourceSlot.HasValue) throw new ArgumentException("A single-slot file has no slot number to pick.", nameof(sourceSlot));
                return (byte[])file.Clone();
            }
            if (file.Length == spec.Region.Length)
            {
                if (!sourceSlot.HasValue) throw new ArgumentException("Pick which slot to take from this full dump.", nameof(sourceSlot));
                return new SlotTable(spec, file).GetSlot(sourceSlot.Value);
            }
            throw new ArgumentException($"{spec.Region.Name} import must be a {spec.SlotSize}-byte slot file or a full 0x{spec.Region.Length:X}-byte dump, got {file.Length} bytes.", nameof(file));
        }
    }
}
