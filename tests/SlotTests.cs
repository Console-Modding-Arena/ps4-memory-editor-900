using System;
using System.IO;
using System.Linq;
using PS4_Elf_Loader.Core;
using Xunit;

public class SlotSpecTests
{
    [Fact]
    public void SpecsDivideTablesExactly()
    {
        Assert.Equal(484, Wwe2k19.PofoSlots.SlotSize);
        Assert.Equal(3464, Wwe2k19.MovesetSlots.SlotSize);
        Assert.Equal(409, Wwe2k19.PofoSlots.SlotCount);
        Assert.Equal(409, Wwe2k19.MovesetSlots.SlotCount);
        Assert.Same(Wwe2k19.WrestlerInfo, Wwe2k19.PofoSlots.Region);
        Assert.Same(Wwe2k19.Movesets, Wwe2k19.MovesetSlots.Region);
    }

    [Fact]
    public void SpecRejectsSizeThatDoesNotDivide() =>
        Assert.Throws<ArgumentException>(() => new SlotTableSpec(Wwe2k19.Teams, 7));

    [Theory] [InlineData(0)] [InlineData(-4)]
    public void SpecRejectsNonPositiveSize(int size) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SlotTableSpec(Wwe2k19.WrestlerInfo, size));
}

public class SlotTableTests
{
    static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;

    internal static byte[] Table(SlotTableSpec s, byte seed)
    {
        var b = new byte[s.Region.Length];
        for (int i = 0; i < b.Length; i++) b[i] = (byte)(seed + i / s.SlotSize * 3 + i % 251);
        return b;
    }
    internal static byte[] Slot(SlotTableSpec s, byte fill) => Enumerable.Repeat(fill, s.SlotSize).ToArray();

    [Theory] [InlineData(-1)] [InlineData(1)] [InlineData(-484)]
    public void BaseOfWrongSizeRejected(int delta)
    {
        var ex = Assert.Throws<ArgumentException>(() => new SlotTable(P, new byte[P.Region.Length + delta]));
        Assert.Contains("0x30544", ex.Message);
    }

    [Fact] public void NullBaseRejected() => Assert.Throws<ArgumentException>(() => new SlotTable(P, null));
    [Fact] public void EmptyBaseRejected() => Assert.Throws<ArgumentException>(() => new SlotTable(P, new byte[0]));

    [Fact]
    public void BaseIsCopiedNotAliased()
    {
        var src = Table(P, 1);
        var t = new SlotTable(P, src);
        src[0] ^= 0xFF;
        Assert.NotEqual(src[0], t.ToArray()[0]);
        var outp = t.ToArray(); outp[0] ^= 0xFF;
        Assert.NotEqual(outp[0], t.ToArray()[0]);
    }

    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(408)]
    public void GetSlotReturnsExactBytes(int slot)
    {
        var src = Table(M, 5);
        var t = new SlotTable(M, src);
        Assert.Equal(src.Skip(slot * 3464).Take(3464), t.GetSlot(slot));
    }

    [Theory] [InlineData(-1)] [InlineData(409)] [InlineData(508)] [InlineData(int.MaxValue)] [InlineData(int.MinValue)]
    public void SlotOutOfRangeRejected(int slot)
    {
        var t = new SlotTable(P, Table(P, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.GetSlot(slot));
        Assert.Throws<ArgumentOutOfRangeException>(() => t.SetSlot(slot, Slot(P, 1)));
    }

    [Theory] [InlineData(483)] [InlineData(485)] [InlineData(0)] [InlineData(3464)]
    public void SetSlotWrongSizeRejected(int n)
    {
        var t = new SlotTable(P, Table(P, 1));
        Assert.Throws<ArgumentException>(() => t.SetSlot(3, new byte[n]));
    }

    [Fact]
    public void SetSlotTouchesOnlyThatSlot()
    {
        var src = Table(P, 9);
        var t = new SlotTable(P, src);
        t.SetSlot(200, Slot(P, 0xAB));
        var outp = t.ToArray();
        for (int s = 0; s < 409; s++)
        {
            var expect = s == 200 ? Slot(P, 0xAB) : src.Skip(s * 484).Take(484).ToArray();
            Assert.Equal(expect, outp.Skip(s * 484).Take(484).ToArray());
        }
    }

    // ---- extracting a slot from an import file ----

    [Fact]
    public void ExtractFromSingleSlotFile()
    {
        var one = Slot(M, 0x42);
        Assert.Equal(one, SlotTable.ExtractSlot(M, one, null));
    }

    [Fact]
    public void ExtractSingleSlotFileWithSlotNumberRejected() =>
        Assert.Throws<ArgumentException>(() => SlotTable.ExtractSlot(M, Slot(M, 1), 5));

    [Theory] [InlineData(0)] [InlineData(77)] [InlineData(408)]
    public void ExtractFromFullDump(int slot)
    {
        var full = Table(P, 3);
        Assert.Equal(full.Skip(slot * 484).Take(484), SlotTable.ExtractSlot(P, full, slot));
    }

    [Fact]
    public void ExtractFullDumpWithoutSlotRejected() =>
        Assert.Throws<ArgumentException>(() => SlotTable.ExtractSlot(P, Table(P, 3), null));

    [Theory] [InlineData(-1)] [InlineData(409)]
    public void ExtractFullDumpSlotOutOfRange(int slot) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SlotTable.ExtractSlot(P, Table(P, 3), slot));

    [Theory] [InlineData(0)] [InlineData(483)] [InlineData(3464)] [InlineData(0x30543)] [InlineData(0x30545)]
    public void ExtractFromOddSizedFileRejected(int n)
    {
        var ex = Assert.Throws<ArgumentException>(() => SlotTable.ExtractSlot(P, new byte[n], 0));
        Assert.Contains("484", ex.Message);
    }

    [Fact] public void ExtractNullRejected() => Assert.Throws<ArgumentException>(() => SlotTable.ExtractSlot(P, null, null));

    [Fact]
    public void ExtractMovesetFileIntoPofoTableRejected() =>
        Assert.Throws<ArgumentException>(() => SlotTable.ExtractSlot(P, Table(M, 1), 0));
}

public class SlotBatchTests
{
    static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;
    static byte[] Table(SlotTableSpec s, byte seed) => SlotTableTests.Table(s, seed);
    static byte[] Slot(SlotTableSpec s, byte fill) => SlotTableTests.Slot(s, fill);
    static byte[] SlotOf(byte[] table, SlotTableSpec s, int i) => table.Skip(i * s.SlotSize).Take(s.SlotSize).ToArray();

    static SlotBatch Both(out byte[] pBase, out byte[] mBase)
    {
        pBase = Table(P, 1); mBase = Table(M, 2);
        return new SlotBatch(new SlotTable(P, pBase), new SlotTable(M, mBase));
    }

    [Fact] public void NeedsAtLeastOneBase() => Assert.Throws<ArgumentException>(() => new SlotBatch(null, null));

    [Fact]
    public void WrongSpecForBaseRejected() =>
        Assert.Throws<ArgumentException>(() => new SlotBatch(new SlotTable(M, Table(M, 1)), null));

    [Fact]
    public void EmptyBatchHasNoChanges()
    {
        var b = Both(out var pb, out var mb);
        Assert.False(b.HasChanges(P));
        Assert.False(b.HasChanges(M));
        Assert.Empty(b.Entries);
        Assert.Equal(pb, b.Build(P)); // building is allowed but yields the base unchanged
    }

    [Fact]
    public void AddThenReplaceLastWins()
    {
        var b = Both(out _, out _);
        Assert.Equal(AssignResult.Added, b.Assign(P, 10, Slot(P, 0x11), "a.save"));
        Assert.Equal(AssignResult.Replaced, b.Assign(P, 10, Slot(P, 0x22), "b.save"));
        var e = Assert.Single(b.Entries);
        Assert.Equal("b.save", e.Source);
        Assert.Equal(Slot(P, 0x22), SlotOf(b.Build(P), P, 10));
    }

    [Fact]
    public void AssigningBaseBytesIsNoChangeAndClearsPending()
    {
        var b = Both(out var pb, out _);
        Assert.Equal(AssignResult.NoChange, b.Assign(P, 4, SlotOf(pb, P, 4), "self"));
        Assert.Empty(b.Entries);
        b.Assign(P, 4, Slot(P, 9), "x");
        Assert.Equal(AssignResult.NoChange, b.Assign(P, 4, SlotOf(pb, P, 4), "back to base"));
        Assert.Empty(b.Entries);
    }

    [Fact]
    public void TablesAreIndependent()
    {
        var b = Both(out var pb, out var mb);
        b.Assign(P, 7, Slot(P, 0x77), "pofo only");
        Assert.True(b.HasChanges(P));
        Assert.False(b.HasChanges(M));
        Assert.Equal(mb, b.Build(M));
    }

    [Fact]
    public void UntouchedSlotsAreByteIdenticalToBase()
    {
        var b = Both(out var pb, out var mb);
        int[] changed = { 0, 1, 204, 408 };
        foreach (var s in changed) { b.Assign(P, s, Slot(P, (byte)(s + 1)), "p"); b.Assign(M, s, Slot(M, (byte)(s + 2)), "m"); }
        var po = b.Build(P); var mo = b.Build(M);
        Assert.Equal(pb.Length, po.Length);
        Assert.Equal(mb.Length, mo.Length);
        for (int s = 0; s < 409; s++)
        {
            Assert.Equal(changed.Contains(s) ? Slot(P, (byte)(s + 1)) : SlotOf(pb, P, s), SlotOf(po, P, s));
            Assert.Equal(changed.Contains(s) ? Slot(M, (byte)(s + 2)) : SlotOf(mb, M, s), SlotOf(mo, M, s));
        }
    }

    [Fact]
    public void BuildDoesNotMutateBaseOrPending()
    {
        var b = Both(out var pb, out _);
        b.Assign(P, 3, Slot(P, 1), "x");
        var first = b.Build(P);
        first[3 * 484] ^= 0xFF;
        Assert.Equal(b.Build(P), b.Build(P));
        Assert.Equal(Slot(P, 1), SlotOf(b.Build(P), P, 3));
    }

    [Fact]
    public void AssignedBytesAreCopied()
    {
        var b = Both(out _, out _);
        var s = Slot(P, 5);
        b.Assign(P, 1, s, "x");
        s[0] = 0xEE;
        Assert.Equal(5, b.Build(P)[484]);
    }

    [Fact]
    public void MissingBaseForTableRejected()
    {
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), null);
        Assert.Throws<InvalidOperationException>(() => b.Assign(M, 0, Slot(M, 1), "x"));
        Assert.Throws<InvalidOperationException>(() => b.Build(M));
        Assert.False(b.HasBase(M));
        Assert.True(b.HasBase(P));
    }

    [Theory] [InlineData(-1)] [InlineData(409)]
    public void AssignOutOfRange(int slot)
    {
        var b = Both(out _, out _);
        Assert.Throws<ArgumentOutOfRangeException>(() => b.Assign(P, slot, Slot(P, 1), "x"));
    }

    [Fact]
    public void AssignWrongSize()
    {
        var b = Both(out _, out _);
        Assert.Throws<ArgumentException>(() => b.Assign(P, 0, Slot(M, 1), "moveset bytes into pofo"));
        Assert.Throws<ArgumentException>(() => b.Assign(P, 0, null, "null"));
        Assert.Empty(b.Entries);
    }

    [Fact]
    public void RemoveRestoresBase()
    {
        var b = Both(out var pb, out _);
        b.Assign(P, 9, Slot(P, 1), "x");
        Assert.True(b.Remove(P, 9));
        Assert.False(b.Remove(P, 9));
        Assert.Equal(pb, b.Build(P));
    }

    [Fact]
    public void CurrentSlotShowsPendingElseBase()
    {
        var b = Both(out var pb, out _);
        Assert.Equal(SlotOf(pb, P, 2), b.CurrentSlot(P, 2));
        b.Assign(P, 2, Slot(P, 8), "x");
        Assert.Equal(Slot(P, 8), b.CurrentSlot(P, 2));
        var c = b.CurrentSlot(P, 2); c[0] = 0; // copy, not live
        Assert.Equal(Slot(P, 8), b.CurrentSlot(P, 2));
    }

    [Fact]
    public void EntriesOrderedByTableThenSlot()
    {
        var b = Both(out _, out _);
        b.Assign(M, 5, Slot(M, 1), "m5");
        b.Assign(P, 300, Slot(P, 1), "p300");
        b.Assign(P, 2, Slot(P, 1), "p2");
        Assert.Equal(new[] { "p2", "p300", "m5" }, b.Entries.Select(e => e.Source));
    }

    [Fact]
    public void BuiltFileGoesThroughExistingPokeSizeCheck()
    {
        var b = Both(out _, out _);
        b.Assign(M, 100, Slot(M, 3), "x");
        Assert.Equal(Wwe2k19.Movesets.Length, b.Build(M).Length);
        Assert.Equal(Wwe2k19.WrestlerInfo.Length, b.Build(P).Length);
    }
}

public class SlotFieldTests
{
    static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;

    [Fact]
    public void FieldsMatchPozzumSheetOffsets()
    {
        // sheet offsets (height, unlock, gender, weight class) plus ones confirmed from real pofo files (IDs, weight)
        Assert.Equal(new[] { 0x00, 0x06, 0x08, 0x20, 0x24, 0x28, 0x2A }, Wwe2k19Fields.Pofo.Select(f => f.Offset).OrderBy(o => o));
        var m = Wwe2k19Fields.Moveset.Select(f => f.Offset).ToArray();
        Assert.Equal(Enumerable.Range(0, 10).Select(i => 0x40 + 4 * i).Concat(new[] { 0x380, 0x382, 0x384, 0x386, 0x388 }), m);
    }

    [Fact]
    public void FieldsFitInsideSlotAndDoNotOverlap()
    {
        foreach (var (spec, fields) in new[] { (P, Wwe2k19Fields.Pofo), (M, Wwe2k19Fields.Moveset) })
        {
            Assert.All(fields, f => Assert.True(f.Offset >= 0 && f.Offset + f.Size <= spec.SlotSize, f.Name));
            var o = fields.OrderBy(f => f.Offset).ToArray();
            for (int i = 1; i < o.Length; i++) Assert.True(o[i - 1].Offset + o[i - 1].Size <= o[i].Offset, o[i].Name);
            Assert.All(fields, f => Assert.Contains(f.Size, new[] { 1, 2, 4 }));
            Assert.Equal(fields.Length, fields.Select(f => f.Name).Distinct().Count());
        }
    }

    [Fact]
    public void ConfirmedSizesAreFlagged()
    {
        // confirmed against 135 real pofo / 132 moveset files: every field except victory music
        Assert.All(Wwe2k19Fields.Pofo, f => Assert.True(f.SizeConfirmed, f.Name));
        Assert.All(Wwe2k19Fields.Moveset.Where(f => f.Offset != 0x388), f => Assert.True(f.SizeConfirmed, f.Name));
        Assert.False(Wwe2k19Fields.Moveset.Single(f => f.Offset == 0x388).SizeConfirmed);
    }

    [Fact]
    public void ConfirmedPofoSizes()
    {
        int Size(string n) => Wwe2k19Fields.Pofo.Single(f => f.Name == n).Size;
        Assert.Equal(2, Size("Height"));
        Assert.Equal(1, Size("Unlock"));
        Assert.Equal(1, Size("Gender"));
        Assert.Equal(1, Size("Weight Class"));
        Assert.Equal(2, Size("Weight (lbs)"));
        Assert.Equal(2, Size("Character ID"));
        Assert.Equal(2, Size("Name ID"));
    }

    [Fact]
    public void ReadIsLittleEndian()
    {
        var slot = new byte[3464];
        slot[0x40] = 0x0F; slot[0x41] = 0x0D; // sheet example: 3343 -> 0F 0D
        Assert.Equal(3343u, Wwe2k19Fields.Moveset[0].Read(slot));
    }

    [Theory]
    [InlineData(1, 0x123u)] [InlineData(2, 0x1_0000u)] [InlineData(4, 0u)]
    public void WriteOnlyTouchesFieldBytes(int size, uint value)
    {
        var f = new SlotField("t", 10, size, true);
        var slot = Enumerable.Range(0, 32).Select(i => (byte)(0xA0 + i)).ToArray();
        if (!f.TryCheck(value, out _)) { Assert.Throws<ArgumentOutOfRangeException>(() => f.Write(slot, value)); return; }
        var outp = f.Write(slot, value);
        for (int i = 0; i < 32; i++) if (i < 10 || i >= 10 + size) Assert.Equal(slot[i], outp[i]);
        Assert.Equal(value, f.Read(outp));
        Assert.Equal(0xA0 + 10, slot[10]); // input untouched
    }

    [Fact]
    public void WriteRoundTripsEveryRealField()
    {
        foreach (var (spec, fields) in new[] { (P, Wwe2k19Fields.Pofo), (M, Wwe2k19Fields.Moveset) })
            foreach (var f in fields)
            {
                var slot = Enumerable.Range(0, spec.SlotSize).Select(i => (byte)i).ToArray();
                uint max = f.Size == 4 ? uint.MaxValue : (1u << (8 * f.Size)) - 1;
                var outp = f.Write(slot, max);
                Assert.Equal(max, f.Read(outp));
                Assert.Equal(spec.SlotSize - f.Size, slot.Zip(outp, (a, b) => a == b).Count(x => x));
            }
    }

    [Theory]
    [InlineData(1, "255", true, 255u)] [InlineData(1, "256", false, 0u)] [InlineData(1, "0xFF", true, 255u)]
    [InlineData(2, "65535", true, 65535u)] [InlineData(2, "70000", false, 0u)] [InlineData(2, "0x1_0000", false, 0u)]
    [InlineData(4, "4294967295", true, uint.MaxValue)] [InlineData(4, "4294967296", false, 0u)] [InlineData(4, "0xFFFFFFFF", true, uint.MaxValue)]
    [InlineData(2, "-1", false, 0u)] [InlineData(2, "", false, 0u)] [InlineData(2, null, false, 0u)] [InlineData(2, "abc", false, 0u)]
    [InlineData(2, " 12 ", true, 12u)] [InlineData(2, "1.5", false, 0u)] [InlineData(2, "0x", false, 0u)] [InlineData(2, "1e3", false, 0u)]
    public void ParseRespectsFieldSize(int size, string text, bool ok, uint expected)
    {
        var f = new SlotField("t", 0, size, true);
        Assert.Equal(ok, f.TryParse(text, out uint v, out string error));
        if (ok) Assert.Equal(expected, v); else Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void WriteRejectsOversizedValueAndWrongSlotSize()
    {
        var f = new SlotField("t", 0, 2, true);
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Write(new byte[4], 70000));
        Assert.Throws<ArgumentException>(() => f.Write(new byte[1], 1));
        Assert.Throws<ArgumentException>(() => f.Write(null, 1));
    }

    [Fact]
    public void BadFieldDefinitionsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SlotField("x", -1, 2, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SlotField("x", 0, 3, true));
    }

    [Fact]
    public void FieldEditThroughBatchChangesOnlyThoseBytesInWholeTable()
    {
        var pb = SlotTableTests.Table(P, 4);
        var b = new SlotBatch(new SlotTable(P, pb), null);
        var height = Wwe2k19Fields.Pofo.Single(f => f.Name == "Height");
        b.Assign(P, 123, height.Write(b.CurrentSlot(P, 123), 190), "field edit");
        var outp = b.Build(P);
        int at = 123 * 484 + height.Offset;
        for (int i = 0; i < pb.Length; i++)
            if (i < at || i >= at + height.Size) Assert.Equal(pb[i], outp[i]);
        Assert.Equal(190u, height.Read(outp.Skip(123 * 484).Take(484).ToArray()));
    }
}

public class SlotNameTests
{
    [Fact]
    public void HasOneNamePerPs4Slot() => Assert.Equal(409, Wwe2k19SlotNames.Names.Length);

    [Fact]
    public void KnownNames()
    {
        Assert.Equal("The Rock", Wwe2k19SlotNames.Get(100));
        Assert.Equal("Montez Ford", Wwe2k19SlotNames.Get(408));
    }

    [Theory] [InlineData(-1)] [InlineData(409)] [InlineData(508)]
    public void OutOfRangeFallsBack(int s) => Assert.Equal("Slot " + s, Wwe2k19SlotNames.Get(s));

    [Fact] public void NoBlankNames() => Assert.All(Enumerable.Range(0, 409), s => Assert.False(string.IsNullOrWhiteSpace(Wwe2k19SlotNames.Get(s))));
}

public class AtomicFileTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "slotbatch-" + Guid.NewGuid().ToString("N"));
    public AtomicFileTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    [Fact]
    public void WritesNewFile()
    {
        var p = Path.Combine(dir, "a.save");
        FileUtil.WriteAtomic(p, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(p));
        Assert.Single(Directory.GetFiles(dir)); // no temp left behind
    }

    [Fact]
    public void OverwritesExisting()
    {
        var p = Path.Combine(dir, "a.save");
        File.WriteAllBytes(p, new byte[100]);
        FileUtil.WriteAtomic(p, new byte[] { 9 });
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(p));
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public void MissingDirectoryFailsWithoutLeavingTemp()
    {
        var p = Path.Combine(dir, "nope", "a.save");
        Assert.ThrowsAny<IOException>(() => FileUtil.WriteAtomic(p, new byte[] { 1 }));
        Assert.Empty(Directory.GetFiles(dir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void FailedReplaceLeavesOriginalIntact()
    {
        var p = Path.Combine(dir, "a.save");
        File.WriteAllBytes(p, new byte[] { 7, 7 });
        var tmpBlocker = p + ".tmp";
        Directory.CreateDirectory(tmpBlocker); // temp path unusable -> write must fail before touching the original
        Assert.ThrowsAny<Exception>(() => FileUtil.WriteAtomic(p, new byte[] { 1 }));
        Assert.Equal(new byte[] { 7, 7 }, File.ReadAllBytes(p));
    }

    [Fact]
    public void NullArgsRejected()
    {
        Assert.Throws<ArgumentException>(() => FileUtil.WriteAtomic(null, new byte[1]));
        Assert.Throws<ArgumentException>(() => FileUtil.WriteAtomic(Path.Combine(dir, "x"), null));
    }
}

public class BatchUiCoreTests
{
    static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;
    static byte[] Table(SlotTableSpec s, byte seed) => SlotTableTests.Table(s, seed);
    static byte[] Slot(SlotTableSpec s, byte fill) => SlotTableTests.Slot(s, fill);

    [Theory]
    [InlineData(484, "WrestlerInfo", false)]
    [InlineData(3464, "Movesets", false)]
    [InlineData(0x30544, "WrestlerInfo", true)]
    [InlineData(0x159E48, "Movesets", true)]
    public void DetectsTableFromFileSize(int length, string region, bool fullDump)
    {
        Assert.True(SlotTable.TryDetect(length, out var spec, out bool full));
        Assert.Equal(region, spec.Region.Name);
        Assert.Equal(fullDump, full);
    }

    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(483)] [InlineData(485)] [InlineData(3465)]
    [InlineData(0xABE0)] [InlineData(4)] [InlineData(0x30543)] [InlineData(0x159E49)] [InlineData(int.MaxValue)]
    public void UnknownSizesAreNotDetected(int length)
    {
        Assert.False(SlotTable.TryDetect(length, out var spec, out _));
        Assert.Null(spec);
    }

    [Fact]
    public void AcceptedSizesTextListsAllFour()
    {
        var t = SlotTable.AcceptedSizesText();
        foreach (var s in new[] { "484", "3464", "0x30544", "0x159E48" }) Assert.Contains(s, t);
    }

    [Fact]
    public void BaseSlotIgnoresPending()
    {
        var pb = Table(P, 1);
        var b = new SlotBatch(new SlotTable(P, pb), null);
        b.Assign(P, 5, Slot(P, 9), "x");
        Assert.Equal(pb.Skip(5 * 484).Take(484), b.BaseSlot(P, 5));
        Assert.Equal(Slot(P, 9), b.CurrentSlot(P, 5));
    }

    [Fact]
    public void CopyTakesCurrentContentIncludingPending()
    {
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), new SlotTable(M, Table(M, 2)));
        b.Assign(M, 10, Slot(M, 0x55), "mod");
        Assert.Equal(AssignResult.Added, b.Copy(M, 10, 20));
        Assert.Equal(Slot(M, 0x55), b.CurrentSlot(M, 20));
        Assert.Contains(b.Entries, e => e.Slot == 20 && e.Source == "copy of slot 10");
        Assert.Equal(Slot(M, 0x55), b.CurrentSlot(M, 10)); // source untouched
    }

    [Fact]
    public void CopyOntoItselfChangesNothing()
    {
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), null);
        b.Assign(P, 3, Slot(P, 7), "mod");
        Assert.Equal(AssignResult.NoChange, b.Copy(P, 3, 3));
        Assert.Equal("mod", Assert.Single(b.Entries).Source); // pending entry kept as is
    }

    [Fact]
    public void CopyIdenticalSlotsIsNoChange()
    {
        var pb = Table(P, 1);
        // make slot 7 identical to slot 8 in the base
        Array.Copy(pb, 8 * 484, pb, 7 * 484, 484);
        var b = new SlotBatch(new SlotTable(P, pb), null);
        Assert.Equal(AssignResult.NoChange, b.Copy(P, 8, 7));
        Assert.Empty(b.Entries);
    }

    [Theory] [InlineData(-1, 0)] [InlineData(0, 409)] [InlineData(409, 0)]
    public void CopyOutOfRange(int from, int to)
    {
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), null);
        Assert.Throws<ArgumentOutOfRangeException>(() => b.Copy(P, from, to));
        Assert.Empty(b.Entries);
    }

    [Fact]
    public void CopyWithoutBaseRejected()
    {
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), null);
        Assert.Throws<InvalidOperationException>(() => b.Copy(M, 0, 1));
    }

    [Fact]
    public void ReplacingBaseWithInjectedTableClearsMatchingPending()
    {
        // after an inject, re-dumping returns exactly what was built: every pending change drops out
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), null);
        b.Assign(P, 1, Slot(P, 3), "a");
        b.Assign(P, 2, Slot(P, 4), "b");
        var injected = b.Build(P);
        var fresh = new SlotBatch(new SlotTable(P, injected), null);
        foreach (var e in b.Entries) Assert.Equal(AssignResult.NoChange, fresh.Assign(e.Spec, e.Slot, b.CurrentSlot(e.Spec, e.Slot), e.Source));
        Assert.Empty(fresh.Entries);
    }

    [Fact]
    public void ChangedSummaryCountsPerTable()
    {
        var b = new SlotBatch(new SlotTable(P, Table(P, 1)), new SlotTable(M, Table(M, 2)));
        Assert.Equal("No changes yet", b.Summary());
        b.Assign(P, 1, Slot(P, 3), "a");
        b.Assign(P, 2, Slot(P, 4), "b");
        b.Assign(M, 9, Slot(M, 4), "c");
        Assert.Equal("2 wrestler info slots, 1 moveset slot changed", b.Summary());
        b.Remove(P, 1);
        Assert.Equal("1 wrestler info slot, 1 moveset slot changed", b.Summary());
        b.Remove(P, 2);
        Assert.Equal("1 moveset slot changed", b.Summary());
    }
}


public class FieldDisplayTests
{
    static SlotField F(string name) => Wwe2k19Fields.Pofo.Single(f => f.Name == name);

    [Theory]
    [InlineData(4304u, "215.2 cm")] [InlineData(3510u, "175.5 cm")] [InlineData(0u, "0 cm")] [InlineData(3661u, "183.05 cm")]
    public void HeightShowsCentimetres(uint raw, string shown) => Assert.Equal(shown, F("Height").Display(raw));

    [Theory]
    [InlineData("215.2", 4304u)] [InlineData("183", 3660u)] [InlineData(" 183 cm ", 3660u)] [InlineData("183,5", 3670u)]
    [InlineData("175.5 CM", 3510u)] [InlineData("183.04", 3661u)] [InlineData("0", 0u)]
    public void HeightTypedInCentimetres(string text, uint raw)
    {
        Assert.True(F("Height").TryParseInput(text, out uint v, out string err), err);
        Assert.Equal(raw, v);
    }

    [Theory]
    [InlineData("-1")] [InlineData("abc")] [InlineData("")] [InlineData(null)] [InlineData("3277")] [InlineData("1e3")] [InlineData("NaN")]
    public void HeightRejectsBadInput(string text) =>
        Assert.False(F("Height").TryParseInput(text, out _, out string err) || string.IsNullOrEmpty(err));

    [Theory]
    [InlineData("Gender", 0u, "Male")] [InlineData("Gender", 1u, "Female")] [InlineData("Gender", 2u, "2 (unknown)")]
    [InlineData("Unlock", 0u, "Locked")] [InlineData("Unlock", 1u, "Unlocked")]
    [InlineData("Weight Class", 1u, "Cruiserweight")] [InlineData("Weight Class", 4u, "Super Heavyweight")] [InlineData("Weight Class", 5u, "5 (unknown)")]
    [InlineData("Weight (lbs)", 482u, "482 lbs")] [InlineData("Character ID", 611u, "611")]
    public void LabelsAndUnits(string field, uint raw, string shown) => Assert.Equal(shown, F(field).Display(raw));

    [Theory]
    [InlineData("Gender", "female", 1u)] [InlineData("Gender", " Male ", 0u)] [InlineData("Gender", "1", 1u)] [InlineData("Gender", "2", 2u)]
    [InlineData("Weight Class", "heavyweight", 3u)] [InlineData("Weight Class", "Light Heavyweight", 2u)] [InlineData("Weight Class", "4", 4u)]
    [InlineData("Unlock", "unlocked", 1u)] [InlineData("Weight (lbs)", "482", 482u)] [InlineData("Weight (lbs)", "482 lbs", 482u)]
    [InlineData("Name ID", "0xE1B", 0xE1Bu)]
    public void LabelsAndUnitsCanBeTyped(string field, string text, uint raw)
    {
        Assert.True(F(field).TryParseInput(text, out uint v, out string err), err);
        Assert.Equal(raw, v);
    }

    [Theory]
    [InlineData("Gender", "robot")] [InlineData("Gender", "256")] [InlineData("Weight Class", "giant")] [InlineData("Weight (lbs)", "70000")]
    [InlineData("Weight (lbs)", "-5")]
    public void BadLabelsOrRangesRejected(string field, string text) =>
        Assert.False(F(field).TryParseInput(text, out _, out _));

    [Fact]
    public void EveryDisplayedValueParsesBackToTheSameRaw()
    {
        foreach (var f in Wwe2k19Fields.Pofo.Concat(Wwe2k19Fields.Moveset))
            foreach (uint raw in new uint[] { 0, 1, 2, 3, 4, 5, 135, 482, 3510, 4304, 0xFFFF })
            {
                if (raw > f.Max) continue;
                string shown = f.Display(raw);
                Assert.True(f.TryParseInput(shown, out uint back, out string err), $"{f.Name} '{shown}': {err}");
                Assert.Equal(raw, back);
            }
    }

    [Fact]
    public void PlainFieldsDisplayTheNumber()
    {
        var m = Wwe2k19Fields.Moveset[0];
        Assert.Equal("3343", m.Display(3343));
        Assert.True(m.TryParseInput("0xD0F", out uint v, out _));
        Assert.Equal(0xD0Fu, v);
    }
}
