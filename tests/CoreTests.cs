using System;
using System.Linq;
using PS4_Elf_Loader.Core;
using Xunit;

public class RebaseTests
{
    [Fact] public void NoAslrBaseIsIdentity() => Assert.Equal(0x3DCCCA0UL, MemoryMath.Rebase(0x3DCCCA0, 0x400000));
    [Fact] public void SlidBaseShiftsByDelta() => Assert.Equal(0x9_0000_0000UL + 0x39CCCA0, MemoryMath.Rebase(0x3DCCCA0, 0x9_0000_0000));
    [Fact] public void AddressBelowImageThrows() => Assert.Throws<ArgumentOutOfRangeException>(() => MemoryMath.Rebase(0x3FFFFF, 0x400000));
    [Fact] public void OverflowThrows() => Assert.Throws<OverflowException>(() => MemoryMath.Rebase(0x500000, ulong.MaxValue - 0x10));
}

public class ParseTests
{
    [Theory]
    [InlineData("0x3DCCCA0", 0x3DCCCA0UL)]
    [InlineData("3dccca0", 0x3DCCCA0UL)]
    [InlineData("  0X10  ", 0x10UL)]
    [InlineData("0xFFFFFFFFFFFFFFFF", ulong.MaxValue)]
    public void ValidHex(string text, ulong expected)
    {
        Assert.True(MemoryMath.TryParseHex(text, out var v));
        Assert.Equal(expected, v);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("   ")] [InlineData("0x")]
    [InlineData("-1")] [InlineData("0xG1")] [InlineData("12 34")] [InlineData("0x1FFFFFFFFFFFFFFFF")]
    public void InvalidHex(string text) => Assert.False(MemoryMath.TryParseHex(text, out _));

    [Theory]
    [InlineData("0x1", 1)] [InlineData("0x30544", 0x30544)] [InlineData("0x100", 0x100)]
    public void ValidLength(string text, int expected)
    {
        Assert.True(MemoryMath.TryParseLength(text, 0x1000000, out var len));
        Assert.Equal(expected, len);
    }

    [Theory]
    [InlineData("0x0")] [InlineData("0")] [InlineData("0x1000001")] [InlineData("zz")] [InlineData("0xFFFFFFFFFF")]
    public void InvalidLength(string text) => Assert.False(MemoryMath.TryParseLength(text, 0x1000000, out _));
}

public class ChunkTests
{
    [Fact]
    public void SplitsWithRemainder()
    {
        var c = MemoryMath.Chunks(0x1000, 0x25000, 0x10000).ToList();
        Assert.Equal(new[] { (0x1000UL, 0x10000), (0x11000UL, 0x10000), (0x21000UL, 0x5000) }, c);
    }

    [Fact] public void ExactMultiple() => Assert.Equal(2, MemoryMath.Chunks(0, 0x20000, 0x10000).Count());
    [Fact] public void ZeroTotalYieldsNothing() => Assert.Empty(MemoryMath.Chunks(0, 0, 0x10000));
}

public class RangeTests
{
    static readonly (ulong, ulong)[] Maps = { (0x1000, 0x2000), (0x2000, 0x3000), (0x5000, 0x6000) };

    [Fact] public void InsideOne() => Assert.True(MemoryMath.IsRangeMapped(0x1100, 0x100, Maps));
    [Fact] public void SpansAdjacent() => Assert.True(MemoryMath.IsRangeMapped(0x1F00, 0x200, Maps));
    [Fact] public void EndsExactlyAtEnd() => Assert.True(MemoryMath.IsRangeMapped(0x2F00, 0x100, Maps));
    [Fact] public void CrossesGap() => Assert.False(MemoryMath.IsRangeMapped(0x2F00, 0x200, Maps));
    [Fact] public void Unmapped() => Assert.False(MemoryMath.IsRangeMapped(0x4000, 0x10, Maps));
    [Fact] public void ZeroLength() => Assert.False(MemoryMath.IsRangeMapped(0x1100, 0, Maps));
    [Fact] public void NoMaps() => Assert.False(MemoryMath.IsRangeMapped(0x1100, 1, new (ulong, ulong)[0]));
    [Fact] public void UnsortedInput() => Assert.True(MemoryMath.IsRangeMapped(0x1F00, 0x200, Maps.Reverse()));
}

public class ImageBaseTests
{
    [Fact]
    public void PicksLowestEbootEntry()
    {
        var maps = new[] { ("libc.sprx", 0x8_0000_0000UL), ("executable", 0x9_0000_4000UL), ("eboot.bin", 0x9_0000_0000UL) };
        Assert.Equal(0x9_0000_0000UL, MemoryMath.FindImageBase(maps));
    }

    [Fact] public void CaseInsensitive() => Assert.Equal(0x400000UL, MemoryMath.FindImageBase(new[] { ("EBOOT.BIN", 0x400000UL) }));
    [Fact] public void NoneFound() => Assert.Null(MemoryMath.FindImageBase(new[] { ("libc.sprx", 1UL), ((string)null, 2UL) }));
    [Fact] public void Empty() => Assert.Null(MemoryMath.FindImageBase(new (string, ulong)[0]));
}

public class ZeroTests
{
    [Fact] public void AllZero() => Assert.True(MemoryMath.IsAllZero(new byte[16]));
    [Fact] public void NotAllZero() => Assert.False(MemoryMath.IsAllZero(new byte[] { 0, 0, 1 }));
    [Fact] public void EmptyCountsAsZero() => Assert.True(MemoryMath.IsAllZero(new byte[0]));
}

public class Wwe2k19Tests
{
    [Fact]
    public void TableMatchesTekken57Values()
    {
        Assert.Equal(0x3DCCCA0UL, Wwe2k19.WrestlerInfo.Address);
        Assert.Equal(0x30544, Wwe2k19.WrestlerInfo.Length);
        Assert.Equal(new ulong[] { 0x431F298, 0x4509C60, 0x46F4628 }, Wwe2k19.WrestlerInfo.UniverseAddresses);
        Assert.Equal(0x3C46328UL, Wwe2k19.Movesets.Address);
        Assert.Equal(0x159E48, Wwe2k19.Movesets.Length);
        Assert.Equal(new ulong[] { 0x43A4100, 0x458EAC8, 0x4779490 }, Wwe2k19.Movesets.UniverseAddresses);
        Assert.Equal(0x3DFDB88UL, Wwe2k19.Teams.Address);
        Assert.Equal(0xABE0, Wwe2k19.Teams.Length);
        Assert.Empty(Wwe2k19.Teams.UniverseAddresses);
        Assert.Equal(0x42D7720UL, Wwe2k19.Money.Address);
        Assert.Equal(999_999_999, BitConverter.ToInt32(Wwe2k19.MoneyValue, 0));
    }

    [Fact]
    public void TargetsIncludeUniverseOnlyWhenAsked()
    {
        Assert.Single(Wwe2k19.WrestlerInfo.Targets(false));
        Assert.Equal(4, Wwe2k19.WrestlerInfo.Targets(true).Count());
        Assert.Single(Wwe2k19.Teams.Targets(true));
    }

    [Fact]
    public void UniverseCopiesDoNotOverlapEachOther()
    {
        foreach (var r in new[] { Wwe2k19.WrestlerInfo, Wwe2k19.Movesets })
        {
            var t = r.Targets(true).OrderBy(a => a).ToList();
            for (int i = 1; i < t.Count; i++) Assert.True(t[i] - t[i - 1] >= (ulong)r.Length, $"{r.Name} overlap at {t[i]:X}");
        }
    }
}

public class EnvOverrideTests
{
    static System.Func<string, string> Env(params (string, string)[] kv) => k => kv.FirstOrDefault(p => p.Item1 == k).Item2;

    [Theory]
    [InlineData("744", true, 744)] [InlineData(" 50000 ", true, 50000)] [InlineData("1", true, 1)] [InlineData("65535", true, 65535)]
    [InlineData("0", false, 0)] [InlineData("65536", false, 0)] [InlineData("-1", false, 0)] [InlineData("abc", false, 0)]
    [InlineData("", false, 0)] [InlineData(null, false, 0)] [InlineData("80.5", false, 0)]
    public void PortParsing(string text, bool ok, int port)
    {
        Assert.Equal(ok, EnvOverrides.TryPort(text, out int p));
        if (ok) Assert.Equal(port, p);
    }

    [Fact]
    public void NoVariablesKeepsRealPorts()
    {
        var s = new ConsoleSession();
        EnvOverrides.Apply(s, Env());
        Assert.Equal(744, s.DebugPort);
        Assert.Equal(9090, s.BinLoaderPort);
    }

    [Fact]
    public void VariablesOverridePorts()
    {
        var s = new ConsoleSession();
        EnvOverrides.Apply(s, Env((EnvOverrides.DebugPortVar, "50001"), (EnvOverrides.BinLoaderPortVar, "50002")));
        Assert.Equal(50001, s.DebugPort);
        Assert.Equal(50002, s.BinLoaderPort);
    }

    [Fact]
    public void BadValuesAreIgnored()
    {
        var s = new ConsoleSession();
        EnvOverrides.Apply(s, Env((EnvOverrides.DebugPortVar, "zero"), (EnvOverrides.BinLoaderPortVar, "99999")));
        Assert.Equal(744, s.DebugPort);
        Assert.Equal(9090, s.BinLoaderPort);
    }

    [Fact]
    public void BackupsRootOverride()
    {
        Assert.Equal("default", EnvOverrides.BackupsRoot("default", Env()));
        Assert.Equal("default", EnvOverrides.BackupsRoot("default", Env((EnvOverrides.BackupsDirVar, "  "))));
        Assert.Equal("/tmp/x", EnvOverrides.BackupsRoot("default", Env((EnvOverrides.BackupsDirVar, "/tmp/x"))));
    }
}
