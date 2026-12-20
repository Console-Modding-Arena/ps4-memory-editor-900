using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using libdebug;
using PS4_Elf_Loader.Core;
using Xunit;
using Proc = FakePs4Debug.Proc;
using Map = FakePs4Debug.Map;

// Drives the real libdebug client + EditorService against FakePs4Debug.
public class IntegrationTests : IDisposable
{
    const int Pid = 77;
    readonly FakePs4Debug fake = new FakePs4Debug();
    readonly ulong imageBase;
    PS4DBG dbg;

    public IntegrationTests()
    {
        // 9.00 keeps ASLR on: a different, page-aligned high base every run, never 0x400000
        imageBase = 0x8_0000_0000UL + (ulong)new Random().Next(1, 0xFFFF) * 0x4000;
    }

    public void Dispose() { try { if (dbg != null && dbg.IsConnected) dbg.Disconnect(); } catch { } fake.Dispose(); }

    ulong Abs(ulong noAslr) => MemoryMath.Rebase(noAslr, imageBase);

    // eboot text + two adjacent data maps; the split at rel 0x3900000 cuts through the movesets table
    Proc Game(string ebootName = "executable", params ulong[] leaveEmpty)
    {
        var p = new Proc("eboot.bin", Pid);
        p.Maps.Add(new Map("libkernel.sprx", imageBase - 0x10000000, imageBase - 0xF000000, 5)); // lib mapped below eboot
        p.Maps.Add(new Map(ebootName, imageBase, imageBase + 0x3000000, 5));
        p.Maps.Add(new Map(ebootName, imageBase + 0x3000000, imageBase + 0x3900000));
        p.Maps.Add(new Map(ebootName, imageBase + 0x3900000, imageBase + 0x4600000));
        p.Maps.Add(new Map("anon:heap", imageBase + 0x10000000, imageBase + 0x10100000));
        byte seed = 1;
        foreach (var r in Wwe2k19.All)
            foreach (var t in r.Targets(true))
                if (!leaveEmpty.Contains(t)) p.Fill(Abs(t), r.Length, seed++);
        fake.Processes.Add(new Proc("SceShellCore", 50));
        fake.Processes.Add(p);
        return p;
    }

    EditorService Connect(int timeoutMs = 3000)
    {
        dbg = new PS4DBG("127.0.0.1", fake.Port) { ReceiveTimeout = timeoutMs };
        dbg.Connect();
        return new EditorService(dbg);
    }

    static T NoHang<T>(Func<T> f, int ms = 15000)
    {
        var t = Task.Run(f);
        Assert.True(t.Wait(ms), "operation hung");
        return t.Result;
    }
    static void NoHang(Action f, int ms = 15000) => NoHang(() => { f(); return 0; }, ms);

    static byte[] Pattern(int n, byte seed) { var b = new byte[n]; for (int i = 0; i < n; i++) b[i] = (byte)(seed ^ (i * 13) ^ (i >> 8)); return b; }

    void NoViolations() => Assert.Empty(fake.Violations);

    // ---------- connection / process list ----------

    [Fact]
    public void ProcessListFindsGame()
    {
        Game();
        var svc = Connect();
        var list = dbg.GetProcessList();
        Assert.Equal(Pid, list.FindProcess("eboot.bin").pid);
        Assert.Null(list.FindProcess("nope"));
        NoViolations();
    }

    [Fact]
    public void EmptyProcessListThrowsAndDropsConnection()
    {
        var svc = Connect();
        Assert.ThrowsAny<Exception>(() => dbg.GetProcessList());
        Assert.False(dbg.IsConnected); // server hung up; client must not keep using the socket
    }

    [Fact]
    public void ConnectToClosedPortFails()
    {
        int port = fake.Port;
        fake.Dispose();
        var d = new PS4DBG("127.0.0.1", port);
        Assert.ThrowsAny<SocketException>(() => d.Connect());
        Assert.False(d.IsConnected);
    }

    [Fact]
    public void DisconnectSendsConsoleEnd()
    {
        Game();
        Connect();
        dbg.Disconnect();
        Assert.False(dbg.IsConnected);
        Assert.True(SpinUntil(() => fake.Commands.Contains(0xBDDD0002)));
    }

    [Fact]
    public void CommandsAfterDisconnectSayNotConnected()
    {
        Game();
        Connect();
        dbg.Disconnect();
        var ex = Assert.ThrowsAny<Exception>(() => dbg.ReadMemory(Pid, imageBase, 4));
        Assert.Contains("not connected", ex.Message);
    }

    static bool SpinUntil(Func<bool> f) => System.Threading.SpinWait.SpinUntil(f, 3000);

    // ---------- image base detection ----------

    [Theory]
    [InlineData("executable")]
    [InlineData("eboot.bin")]
    [InlineData("EBOOT.BIN")]
    public void DetectsRandomBaseNotLibBelowIt(string name)
    {
        Game(name);
        var svc = Connect();
        Assert.Equal(imageBase, svc.DetectImageBase(Pid, out _));
        NoViolations();
    }

    [Fact]
    public void NoEbootMappingReturnsNullWithNames()
    {
        var p = new Proc("eboot.bin", Pid);
        p.Maps.Add(new Map("libc.sprx", 0x1000, 0x2000));
        p.Maps.Add(new Map("anon:stack", 0x3000, 0x4000));
        fake.Processes.Add(p);
        var svc = Connect();
        Assert.Null(svc.DetectImageBase(Pid, out var names));
        Assert.Equal(new[] { "libc.sprx", "anon:stack" }, names);
    }

    [Fact]
    public void FullLength32CharMapNameIsNotPollutedByNextField()
    {
        var p = new Proc("eboot.bin", Pid);
        string longName = new string('x', 32);
        p.Maps.Add(new Map(longName, 0x1111_2222_3333_4444, 0x1111_2222_3333_5444));
        fake.Processes.Add(p);
        Connect();
        Assert.Equal(longName, dbg.GetProcessMaps(Pid).entries[0].name);
    }

    [Fact]
    public void FullLength32CharProcessNameIsNotPolluted()
    {
        fake.Processes.Add(new Proc(new string('p', 32), 0x41414141));
        Connect();
        Assert.Equal(new string('p', 32), dbg.GetProcessList().processes[0].name);
    }

    [Fact]
    public void MapsOfUnknownPidThrowsAndDropsConnection()
    {
        Game();
        var svc = Connect();
        Assert.ThrowsAny<Exception>(() => svc.GetMaps(999));
        Assert.False(dbg.IsConnected);
    }

    // ---------- fragmented TCP (short reads) ----------

    [Fact]
    public void EverythingWorksWhenRepliesArriveInPieces()
    {
        Game();
        fake.Fragment = true;
        var svc = Connect();
        Assert.Equal(Pid, NoHang(() => dbg.GetProcessList().FindProcess("eboot.bin").pid));
        Assert.Equal(imageBase, NoHang(() => svc.DetectImageBase(Pid, out _)));
        var r = Wwe2k19.Teams;
        var expected = fake.Processes[1].Read(Abs(r.Address), r.Length);
        Assert.Equal(expected, NoHang(() => svc.Read(Pid, Abs(r.Address), r.Length)));
        NoViolations();
    }

    // ---------- read ----------

    [Theory]
    [InlineData(1)] [InlineData(8191)] [InlineData(8192)] [InlineData(8193)]
    [InlineData(0x10000)] [InlineData(0x10001)] [InlineData(0x159E48)]
    public void ReadBoundarySizesMatchMemory(int n)
    {
        var p = Game();
        var svc = Connect();
        ulong a = Abs(Wwe2k19.Movesets.Address);
        Assert.Equal(p.Read(a, n), svc.Read(Pid, a, n));
        NoViolations();
    }

    [Fact]
    public void ReadAcrossAdjacentMapsWorks()
    {
        var p = Game();
        var svc = Connect();
        ulong a = imageBase + 0x3900000 - 0x100;
        Assert.Equal(p.Read(a, 0x200), svc.Read(Pid, a, 0x200));
    }

    [Fact]
    public void ReadUnmappedIsRefusedBeforeAskingConsole()
    {
        Game();
        var svc = Connect();
        int before = fake.Commands.Count(c => c == 0xBDAA0002);
        Assert.Throws<InvalidOperationException>(() => svc.Read(Pid, imageBase + 0x5000000, 0x10));
        Assert.Throws<InvalidOperationException>(() => svc.Read(Pid, imageBase + 0x4600000 - 8, 16)); // runs off the end
        Assert.Equal(before, fake.Commands.Count(c => c == 0xBDAA0002));
    }

    [Theory]
    [InlineData(0)] [InlineData(-1)]
    public void ReadNonPositiveLengthRejected(int n)
    {
        Game();
        var svc = Connect();
        Assert.Throws<ArgumentOutOfRangeException>(() => svc.Read(Pid, imageBase, n));
    }

    [Fact]
    public void ReadSilentConsoleTimesOutInsteadOfHanging()
    {
        Game();
        var svc = Connect(timeoutMs: 500);
        fake.GoSilent = true;
        NoHang(() => Assert.ThrowsAny<Exception>(() => dbg.ReadMemory(Pid, imageBase, 4)), 5000);
        Assert.False(dbg.IsConnected);
    }

    // ---------- generic write ----------

    [Fact]
    public void WriteLandsExactlyAndNeighboursUntouched()
    {
        var p = Game();
        var svc = Connect();
        ulong a = imageBase + 0x3100000;
        var before = p.Read(a - 16, 0x20020);
        var data = Pattern(0x20000, 0x5A);
        svc.Write(Pid, a, data);
        Assert.Equal(data, p.Read(a, data.Length));
        Assert.Equal(before.Take(16), p.Read(a - 16, 16));
        Assert.Equal(before.Skip(16 + 0x20000), p.Read(a + 0x20000, 16));
        NoViolations();
    }

    [Fact]
    public void WriteEndingExactlyAtMapEndWorks()
    {
        var p = Game();
        var svc = Connect();
        ulong a = imageBase + 0x4600000 - 4;
        svc.Write(Pid, a, new byte[] { 1, 2, 3, 4 });
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, p.Read(a, 4));
    }

    [Fact]
    public void WriteUnmappedOrCrossingGapIsRefusedAndNothingSent()
    {
        Game();
        var svc = Connect();
        Assert.Throws<InvalidOperationException>(() => svc.Write(Pid, imageBase + 0x5000000, new byte[4]));
        Assert.Throws<InvalidOperationException>(() => svc.Write(Pid, imageBase + 0x4600000 - 2, new byte[4]));
        Assert.Equal(0, fake.WriteCommands);
    }

    [Fact]
    public void WriteEmptyOrNullRejected()
    {
        Game();
        var svc = Connect();
        Assert.Throws<ArgumentException>(() => svc.Write(Pid, imageBase, new byte[0]));
        Assert.Throws<ArgumentException>(() => svc.Write(Pid, imageBase, null));
        Assert.Equal(0, fake.WriteCommands);
    }

    [Fact]
    public void ConnectionDropMidWriteReportsProgressAndDoesNotHang()
    {
        var p = Game();
        var svc = Connect();
        ulong a = imageBase + 0x3100000;
        fake.DropAfterWriteBytes = 0x10000 * 2; // first two 64 KB chunks land, third dies
        var data = Pattern(0x50000, 0x33);
        var ex = NoHang(() => Assert.Throws<IOException>(() => svc.Write(Pid, a, data)));
        Assert.Contains("after 0x20000 of 0x50000", ex.Message);
        Assert.Equal(data.Take(0x20000), p.Read(a, 0x20000));
        Assert.False(dbg.IsConnected);
        var nx = Assert.ThrowsAny<Exception>(() => svc.Read(Pid, a, 4)); // no reading stale bytes afterwards
        Assert.Contains("not connected", nx.Message);
    }

    // ---------- WWE region pokes ----------

    [Fact]
    public void MovesetsPokeSpansMapSplitAndAllUniverses()
    {
        var p = Game();
        var svc = Connect();
        var r = Wwe2k19.Movesets;
        var data = Pattern(r.Length, 0x77);
        var report = svc.PokeRegion(Pid, r, imageBase, data, includeUniverse: true);
        Assert.Equal(4, report.Count);
        Assert.All(report, line => Assert.StartsWith("OK", line));
        foreach (var t in r.Targets(true)) Assert.Equal(data, p.Read(Abs(t), r.Length));
        NoViolations();
    }

    [Fact]
    public void UniverseOffOnlyWritesMain()
    {
        var p = Game();
        var svc = Connect();
        var r = Wwe2k19.WrestlerInfo;
        var uni1Before = p.Read(Abs(r.UniverseAddresses[0]), r.Length);
        var data = Pattern(r.Length, 0x11);
        var report = svc.PokeRegion(Pid, r, imageBase, data, includeUniverse: false);
        Assert.Single(report);
        Assert.Equal(data, p.Read(Abs(r.Address), r.Length));
        Assert.Equal(uni1Before, p.Read(Abs(r.UniverseAddresses[0]), r.Length));
    }

    [Fact]
    public void EmptyUniverseSlotSkippedOthersWritten()
    {
        var r = Wwe2k19.WrestlerInfo;
        var p = Game("executable", r.UniverseAddresses[1]);
        var svc = Connect();
        var data = Pattern(r.Length, 0x22);
        var report = svc.PokeRegion(Pid, r, imageBase, data, includeUniverse: true);
        Assert.StartsWith("OK", report[0]);
        Assert.StartsWith("OK", report[1]);
        Assert.StartsWith("SKIPPED", report[2]);
        Assert.Contains("empty", report[2]);
        Assert.StartsWith("OK", report[3]);
        Assert.True(MemoryMath.IsAllZero(p.Read(Abs(r.UniverseAddresses[1]), r.Length)));
        Assert.Equal(data, p.Read(Abs(r.UniverseAddresses[2]), r.Length));
    }

    [Fact]
    public void UnmappedUniverseSlotSkipped()
    {
        var r = Wwe2k19.Movesets;
        var p = Game();
        p.Maps[3].End = imageBase + 0x4300000; // universe 3 movesets now falls off the mapping
        var svc = Connect();
        var report = svc.PokeRegion(Pid, r, imageBase, Pattern(r.Length, 1), includeUniverse: true);
        Assert.StartsWith("SKIPPED", report[3]);
        Assert.Contains("not mapped", report[3]);
        Assert.All(report.Take(3), l => Assert.StartsWith("OK", l));
    }

    [Fact]
    public void TeamsHasNoUniverseCopies()
    {
        var p = Game();
        var svc = Connect();
        var r = Wwe2k19.Teams;
        var report = svc.PokeRegion(Pid, r, imageBase, Pattern(r.Length, 9), includeUniverse: true);
        Assert.Single(report);
        Assert.Equal(1, fake.WriteCommands);
    }

    [Theory]
    [InlineData(-1)] [InlineData(1)] [InlineData(int.MinValue)]
    public void WrongSizeWritesNothing(int delta)
    {
        Game();
        var svc = Connect();
        var r = Wwe2k19.WrestlerInfo;
        int n = delta == int.MinValue ? 0 : r.Length + delta;
        Assert.Throws<ArgumentException>(() => svc.PokeRegion(Pid, r, imageBase, new byte[n], true));
        Assert.Throws<ArgumentException>(() => svc.PokeRegion(Pid, r, imageBase, null, true));
        Assert.Equal(0, fake.WriteCommands);
    }

    [Fact]
    public void MoneyWrittenEvenWhenCurrentlyZero()
    {
        var p = Game("executable", Wwe2k19.Money.Address);
        var svc = Connect();
        var report = svc.PokeRegion(Pid, Wwe2k19.Money, imageBase, Wwe2k19.MoneyValue, true);
        Assert.StartsWith("OK", report.Single());
        Assert.Equal(999_999_999, BitConverter.ToInt32(p.Read(Abs(Wwe2k19.Money.Address), 4), 0));
    }

    [Fact]
    public void WrongBaseNeverWritesIntoRandomMemory()
    {
        // e.g. old 5.05 assumption of 0x400000 while the game is really slid: everything must be skipped
        Game();
        var svc = Connect();
        var report = svc.PokeRegion(Pid, Wwe2k19.WrestlerInfo, MemoryMath.NoAslrBase, Pattern(Wwe2k19.WrestlerInfo.Length, 3), true);
        Assert.All(report, l => Assert.StartsWith("SKIPPED", l));
        Assert.Equal(0, fake.WriteCommands);
    }

    [Fact]
    public void BaseOffByAPageLandsInZerosAndIsSkipped()
    {
        Game();
        var svc = Connect();
        var r = Wwe2k19.Teams;
        // mapped but not the table: the fake leaves it zero, so the empty-memory guard must catch it
        var report = svc.PokeRegion(Pid, r, imageBase + 0x100000, Pattern(r.Length, 3), true);
        Assert.StartsWith("SKIPPED", report.Single());
        Assert.Equal(0, fake.WriteCommands);
    }

    [Fact]
    public void DropDuringUniverseWritesStopsAndReportsFailure()
    {
        var p = Game();
        var svc = Connect();
        var r = Wwe2k19.WrestlerInfo;
        fake.DropAfterWriteBytes = r.Length + 0x10000; // main lands, universe 1 dies after one chunk
        var report = NoHang(() => svc.PokeRegion(Pid, r, imageBase, Pattern(r.Length, 4), true));
        Assert.StartsWith("OK", report[0]);
        Assert.StartsWith("FAILED", report[1]);
        Assert.Equal(2, report.Count); // stops instead of hammering a dead socket
        Assert.False(dbg.IsConnected);
    }

    [Fact]
    public void ReadBackAfterPokeMatchesWhatWasSent()
    {
        Game();
        var svc = Connect();
        var r = Wwe2k19.Teams;
        var data = Pattern(r.Length, 0x44);
        svc.PokeRegion(Pid, r, imageBase, data, false);
        Assert.Equal(data, svc.Read(Pid, Abs(r.Address), r.Length));
    }

    // ---------- region lookup ----------

    [Fact]
    public void RegionAtFindsEachRegionAtRebasedAddress()
    {
        foreach (var r in Wwe2k19.All) Assert.Same(r, EditorService.RegionAt(Abs(r.Address), imageBase));
        Assert.Null(EditorService.RegionAt(Abs(Wwe2k19.Teams.Address) + 1, imageBase));
        Assert.Null(EditorService.RegionAt(Abs(Wwe2k19.Teams.Address), ulong.MaxValue - 5)); // overflow -> null, no throw
    }

    [Fact]
    public void NoProtocolViolationsAcrossAFullSession()
    {
        var p = Game();
        var svc = Connect();
        dbg.GetProcessList();
        svc.DetectImageBase(Pid, out _);
        foreach (var r in Wwe2k19.All)
        {
            var d = svc.Read(Pid, Abs(r.Address), r.Length);
            svc.PokeRegion(Pid, r, imageBase, d, true);
        }
        dbg.Disconnect();
        Assert.True(SpinUntil(() => fake.Commands.Contains(0xBDDD0002)));
        NoViolations();
    }

    // ---------- background use: one console operation at a time ----------

    sealed class SyncProgress : IProgress<long>
    {
        public readonly System.Collections.Generic.List<long> Values = new System.Collections.Generic.List<long>();
        public void Report(long v) { lock (Values) Values.Add(v); }
    }

    [Fact]
    public void ConcurrentCallsFromManyThreadsStayInSync()
    {
        var p = Game();
        var svc = Connect();
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (int i = 0; i < 15; i++)
            {
                try
                {
                    ulong a = imageBase + 0x3100000 + (ulong)(t * 0x40000) + (ulong)(i * 0x1000);
                    var data = Pattern(0x1800 + t * 0x100, (byte)(t * 16 + i));
                    svc.Write(Pid, a, data);
                    var back = svc.Read(Pid, a, data.Length);
                    if (!back.SequenceEqual(data)) errors.Enqueue($"t{t} i{i}: read-back mismatch");
                    if (svc.DetectImageBase(Pid, out _) != imageBase) errors.Enqueue($"t{t} i{i}: base wrong");
                    if (svc.GetProcessList().FindProcess("eboot.bin")?.pid != Pid) errors.Enqueue($"t{t} i{i}: proc list wrong");
                }
                catch (Exception ex) { errors.Enqueue($"t{t} i{i}: {ex.GetType().Name} {ex.Message}"); }
            }
        })).ToArray();
        Assert.True(Task.WaitAll(tasks, 60000), "threads hung");
        Assert.Empty(errors);
        NoViolations();
        Assert.True(dbg.IsConnected);
    }

    [Fact]
    public void ConcurrentRegionPokesDoNotInterleave()
    {
        var p = Game();
        var svc = Connect();
        var r = Wwe2k19.Movesets;
        var a = Pattern(r.Length, 0x10); var b = Pattern(r.Length, 0x20);
        var t1 = Task.Run(() => svc.PokeRegion(Pid, r, imageBase, a, true));
        var t2 = Task.Run(() => svc.PokeRegion(Pid, r, imageBase, b, true));
        Assert.True(Task.WaitAll(new Task[] { t1, t2 }, 60000));
        Assert.All(t1.Result.Concat(t2.Result), l => Assert.StartsWith("OK", l));
        // whichever ran last wins wholesale: every slot holds one complete pattern, never a mix
        foreach (var t in r.Targets(true))
        {
            var got = p.Read(Abs(t), r.Length);
            Assert.True(got.SequenceEqual(a) || got.SequenceEqual(b), $"mixed bytes at {t:X}");
        }
        NoViolations();
    }

    [Fact]
    public void ReadReportsProgressPerChunk()
    {
        Game();
        var svc = Connect();
        var prog = new SyncProgress();
        svc.Read(Pid, imageBase + 0x3100000, 0x25000, prog);
        Assert.Equal(new long[] { 0x10000, 0x20000, 0x25000 }, prog.Values);
    }

    [Fact]
    public void WriteReportsProgressAndStopsAtDrop()
    {
        Game();
        var svc = Connect();
        var prog = new SyncProgress();
        fake.DropAfterWriteBytes = 0x20000;
        Assert.Throws<IOException>(() => svc.Write(Pid, imageBase + 0x3100000, Pattern(0x50000, 1), prog));
        Assert.Equal(new long[] { 0x10000, 0x20000 }, prog.Values);
    }

    [Fact]
    public void PokeRegionReportsCumulativeProgressAcrossTargets()
    {
        Game();
        var svc = Connect();
        var r = Wwe2k19.WrestlerInfo;
        var prog = new SyncProgress();
        svc.PokeRegion(Pid, r, imageBase, Pattern(r.Length, 2), true, prog);
        Assert.Equal(4L * r.Length, prog.Values.Last());
        Assert.True(prog.Values.Zip(prog.Values.Skip(1), (x, y) => y > x).All(x => x), "progress must only go up");
    }

    [Fact]
    public void ServiceWrapsProcessListAndElf()
    {
        Game();
        var svc = Connect();
        Assert.Equal(Pid, svc.GetProcessList().FindProcess("eboot.bin").pid);
        Assert.Throws<ArgumentException>(() => svc.LoadElf(Pid, null));
        Assert.Throws<ArgumentException>(() => svc.LoadElf(Pid, new byte[0]));
    }

    [Fact]
    public void ServiceDisconnectIsSafeTwiceAndAfterDrop()
    {
        Game();
        var svc = Connect();
        svc.Disconnect();
        svc.Disconnect();
        Assert.False(dbg.IsConnected);
    }
}
