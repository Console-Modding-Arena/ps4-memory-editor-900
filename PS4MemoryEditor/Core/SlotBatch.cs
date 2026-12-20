using System;
using System.Collections.Generic;
using System.Linq;

namespace PS4_Elf_Loader.Core
{
    public enum AssignResult { Added, Replaced, NoChange }

    // Pending per-slot changes on top of fresh base dumps; Build() yields full tables in the same
    // format as the existing *_dump.save files, so injection reuses the normal Load + Poke path.
    public sealed class SlotBatch
    {
        public sealed class Entry
        {
            public SlotTableSpec Spec { get; }
            public int Slot { get; }
            public string Source { get; }
            internal byte[] Bytes { get; }
            internal Entry(SlotTableSpec spec, int slot, byte[] bytes, string source) { Spec = spec; Slot = slot; Bytes = bytes; Source = source; }
        }

        private readonly Dictionary<SlotTableSpec, SlotTable> bases = new Dictionary<SlotTableSpec, SlotTable>();
        private readonly Dictionary<(SlotTableSpec, int), Entry> pending = new Dictionary<(SlotTableSpec, int), Entry>();

        public SlotBatch(SlotTable pofoBase, SlotTable movesetBase)
        {
            if (pofoBase == null && movesetBase == null) throw new ArgumentException("Load at least one base dump.");
            if (pofoBase != null && pofoBase.Spec != Wwe2k19.PofoSlots) throw new ArgumentException("Pofo base is not a WrestlerInfo table.", nameof(pofoBase));
            if (movesetBase != null && movesetBase.Spec != Wwe2k19.MovesetSlots) throw new ArgumentException("Moveset base is not a Movesets table.", nameof(movesetBase));
            if (pofoBase != null) bases[pofoBase.Spec] = pofoBase;
            if (movesetBase != null) bases[movesetBase.Spec] = movesetBase;
        }

        public bool HasBase(SlotTableSpec spec) => bases.ContainsKey(spec);

        private SlotTable Base(SlotTableSpec spec) =>
            bases.TryGetValue(spec, out var t) ? t : throw new InvalidOperationException($"No {spec.Region.Name} base dump loaded.");

        public AssignResult Assign(SlotTableSpec spec, int slot, byte[] bytes, string source)
        {
            var baseTable = Base(spec);
            spec.CheckSlot(slot);
            spec.CheckSlotBytes(bytes);
            var key = (spec, slot);
            if (baseTable.GetSlot(slot).SequenceEqual(bytes))
            {
                pending.Remove(key);
                return AssignResult.NoChange;
            }
            bool existed = pending.ContainsKey(key);
            pending[key] = new Entry(spec, slot, (byte[])bytes.Clone(), source);
            return existed ? AssignResult.Replaced : AssignResult.Added;
        }

        public bool Remove(SlotTableSpec spec, int slot) => pending.Remove((spec, slot));

        public IReadOnlyList<Entry> Entries =>
            pending.Values.OrderBy(e => e.Spec == Wwe2k19.PofoSlots ? 0 : 1).ThenBy(e => e.Slot).ToList();

        public bool HasChanges(SlotTableSpec spec) => pending.Keys.Any(k => k.Item1 == spec);

        public byte[] CurrentSlot(SlotTableSpec spec, int slot)
        {
            var baseTable = Base(spec);
            return pending.TryGetValue((spec, slot), out var e) ? (byte[])e.Bytes.Clone() : baseTable.GetSlot(slot);
        }

        public byte[] BaseSlot(SlotTableSpec spec, int slot) => Base(spec).GetSlot(slot);

        // Copies the source slot's current content (pending edits included) into another slot.
        public AssignResult Copy(SlotTableSpec spec, int fromSlot, int toSlot)
        {
            var bytes = CurrentSlot(spec, fromSlot); // checks base + range
            spec.CheckSlot(toSlot);
            if (fromSlot == toSlot) return AssignResult.NoChange;
            return Assign(spec, toSlot, bytes, "copy of slot " + fromSlot);
        }

        public string Summary()
        {
            int p = pending.Keys.Count(k => k.Item1 == Wwe2k19.PofoSlots);
            int m = pending.Keys.Count(k => k.Item1 == Wwe2k19.MovesetSlots);
            if (p == 0 && m == 0) return "No changes yet";
            var parts = new List<string>();
            if (p > 0) parts.Add($"{p} wrestler info slot{(p == 1 ? "" : "s")}");
            if (m > 0) parts.Add($"{m} moveset slot{(m == 1 ? "" : "s")}");
            return string.Join(", ", parts) + " changed";
        }

        public byte[] Build(SlotTableSpec spec)
        {
            var table = new SlotTable(spec, Base(spec).ToArray());
            foreach (var e in pending.Values.Where(e => e.Spec == spec)) table.SetSlot(e.Slot, e.Bytes);
            return table.ToArray();
        }
    }
}
