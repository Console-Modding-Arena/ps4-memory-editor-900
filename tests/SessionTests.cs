using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PS4_Elf_Loader.Core;
using Xunit;

// Stand-in for GoldHEN's BinLoader: accepts one payload per connection and records it.
public sealed class FakeBinLoader : IDisposable
{
    readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    readonly CancellationTokenSource cts = new CancellationTokenSource();
    public readonly ConcurrentQueue<byte[]> Received = new ConcurrentQueue<byte[]>();
    public Action OnPayload;
    public int Port { get; }

    public FakeBinLoader()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                Socket s;
                try { s = await listener.AcceptSocketAsync(cts.Token); } catch { return; }
                using (s)
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[8192]; int n;
                    try { while ((n = s.Receive(buf)) > 0) ms.Write(buf, 0, n); } catch { }
                    Received.Enqueue(ms.ToArray());
                }
                OnPayload?.Invoke();
            }
        });
    }

    public void Dispose() { cts.Cancel(); listener.Stop(); }
}

public class SessionTests : IDisposable
{
    readonly ulong imageBase = 0x8_0000_0000UL + (ulong)new Random().Next(1, 0xFFFF) * 0x4000;
    readonly string dir = Path.Combine(Path.GetTempPath(), "session-" + Guid.NewGuid().ToString("N"));
    FakePs4Debug fake;
    readonly FakeBinLoader bin = new FakeBinLoader();
    ConsoleSession session;
    static readonly byte[] Payload = Enumerable.Range(0, 20000).Select(i => (byte)(i * 7)).ToArray();

    public SessionTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { session?.Disconnect(); } catch { }
        fake?.Dispose(); bin.Dispose();
        try { Directory.Delete(dir, true); } catch { }
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    ConsoleSession NewSession(int debugPort) => session = new ConsoleSession
    {
        DebugPort = debugPort, BinLoaderPort = bin.Port,
        ConnectTimeoutMs = 1000, PayloadWaitMs = 4000, RetryIntervalMs = 100,
    };

    ConsoleSession Ready(params ulong[] leaveEmpty)
    {
        fake = new FakePs4Debug();
        TestGame.Add(fake, imageBase, "executable", leaveEmpty);
        var s = NewSession(fake.Port);
        s.Connect("127.0.0.1", () => Payload);
        s.SelectGame(s.GameCandidates().First());
        return s;
    }

    static byte[] Pattern(int n, byte seed) { var b = new byte[n]; for (int i = 0; i < n; i++) b[i] = (byte)(seed ^ (i * 13) ^ (i >> 8)); return b; }

    // ---------------- connect ----------------

    [Fact]
    public void ConnectsDirectlyWhenPs4debugAlreadyRuns()
    {
        fake = new FakePs4Debug();
        var s = NewSession(fake.Port);
        Assert.Equal(ConnectOutcome.AlreadyRunning, s.Connect("127.0.0.1", () => Payload));
        Assert.True(s.IsConnected);
        Assert.Empty(bin.Received); // never sends ps4debug twice
    }

    [Fact]
    public void SendsPayloadThenConnectsOnceDebuggerStarts()
    {
        int port = FreePort();
        bin.OnPayload = () => { Thread.Sleep(300); fake = new FakePs4Debug(port); }; // debugger comes up a moment later
        var s = NewSession(port);
        var log = new ConcurrentQueue<string>();
        Assert.Equal(ConnectOutcome.PayloadSent, s.Connect("127.0.0.1", () => Payload, new SyncProgress<string>(log.Enqueue)));
        Assert.True(s.IsConnected);
        Assert.Equal(Payload, Assert.Single(bin.Received));
        Assert.Contains(log, m => m.Contains("Sending ps4debug"));
    }

    [Fact]
    public void DebuggerNeverStartsTimesOut()
    {
        var s = NewSession(FreePort());
        var sw = Stopwatch.StartNew();
        var ex = Assert.Throws<TimeoutException>(() => s.Connect("127.0.0.1", () => Payload));
        Assert.Contains("ps4debug did not start", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Single(bin.Received);
        Assert.False(s.IsConnected);
    }

    [Fact]
    public void BinLoaderUnreachableSaysSo()
    {
        var s = NewSession(FreePort());
        s.BinLoaderPort = FreePort();
        var ex = Assert.Throws<InvalidOperationException>(() => s.Connect("127.0.0.1", () => Payload));
        Assert.Contains("BinLoader", ex.Message);
        Assert.False(s.IsConnected);
    }

    [Fact]
    public void MissingPayloadFileStopsBeforeSending()
    {
        var s = NewSession(FreePort());
        Assert.Throws<FileNotFoundException>(() => s.Connect("127.0.0.1", () => throw new FileNotFoundException("ps4debug.bin missing")));
        Assert.Empty(bin.Received);
    }

    [Theory] [InlineData("")] [InlineData("192.168.1")] [InlineData("ps4.local")] [InlineData(null)]
    public void InvalidIpFailsInstantly(string ip)
    {
        var s = NewSession(FreePort());
        Assert.ThrowsAny<ArgumentException>(() => s.Connect(ip, () => Payload));
        Assert.Empty(bin.Received);
    }

    [Fact]
    public void ReconnectReplacesOldConnectionAndForgetsGame()
    {
        var s = Ready();
        var old = s.Editor;
        s.Connect("127.0.0.1", () => Payload);
        Assert.NotSame(old, s.Editor);
        Assert.Null(s.Game);
        Assert.Null(s.ImageBase);
    }

    // ---------------- game ----------------

    [Fact]
    public void EbootListedFirst()
    {
        fake = new FakePs4Debug();
        fake.Processes.Add(new FakePs4Debug.Proc("SceShellUI", 40));
        fake.Processes.Add(new FakePs4Debug.Proc("AppDaemon", 30)); // sorts before "eboot.bin" alphabetically
        TestGame.Add(fake, imageBase);
        var s = NewSession(fake.Port);
        s.Connect("127.0.0.1", () => Payload);
        var c = s.GameCandidates();
        Assert.Equal("eboot.bin", c[0].name);
        Assert.Equal(4, c.Count);
    }

    [Fact]
    public void NoProcessesGivesEmptyListNotCrash()
    {
        fake = new FakePs4Debug();
        var s = NewSession(fake.Port);
        s.Connect("127.0.0.1", () => Payload);
        Assert.Empty(s.GameCandidates()); // ps4debug answers DATA_NULL and hangs up on an empty list
    }

    [Fact]
    public void SelectGameFindsImageBase()
    {
        var s = Ready();
        Assert.Equal(imageBase, s.ImageBase);
        Assert.Equal("eboot.bin", s.Game.name);
    }

    [Fact]
    public void SelectGameWithoutEbootMappingExplains()
    {
        fake = new FakePs4Debug();
        var p = new FakePs4Debug.Proc("eboot.bin", 5);
        p.Maps.Add(new FakePs4Debug.Map("libc.sprx", 0x1000, 0x2000));
        fake.Processes.Add(p);
        var s = NewSession(fake.Port);
        s.Connect("127.0.0.1", () => Payload);
        var ex = Assert.Throws<InvalidOperationException>(() => s.SelectGame(s.GameCandidates()[0]));
        Assert.Contains("libc.sprx", ex.Message);
        Assert.Null(s.ImageBase);
    }

    [Fact]
    public void OperationsBeforeConnectOrGameAreRefused()
    {
        var s = NewSession(FreePort());
        Assert.Throws<InvalidOperationException>(() => s.GameCandidates());
        Assert.Throws<InvalidOperationException>(() => s.TakeSnapshot());
        fake = new FakePs4Debug();
        TestGame.Add(fake, imageBase);
        s.DebugPort = fake.Port;
        s.Connect("127.0.0.1", () => Payload);
        Assert.Throws<InvalidOperationException>(() => s.TakeSnapshot()); // no game selected yet
    }

    // ---------------- snapshot (fetch + backup) ----------------

    [Fact]
    public void SnapshotHasMainTablesAndExistingUniverses()
    {
        var s = Ready(Wwe2k19.WrestlerInfo.UniverseAddresses[2], Wwe2k19.Movesets.UniverseAddresses[2]); // universe 3 not created
        var snap = s.TakeSnapshot();
        Assert.Equal(Wwe2k19.WrestlerInfo.Length, snap.Main(Wwe2k19.WrestlerInfo).Length);
        Assert.Equal(Wwe2k19.Movesets.Length, snap.Main(Wwe2k19.Movesets).Length);
        Assert.Equal(Wwe2k19.Teams.Length, snap.Main(Wwe2k19.Teams).Length);
        Assert.Equal(3 + 2 + 2, snap.Entries.Count);
        Assert.DoesNotContain(snap.Entries, e => e.Target == Wwe2k19.WrestlerInfo.UniverseAddresses[2]);
        var p = fake.Processes.Single(x => x.Pid == TestGame.Pid);
        Assert.Equal(p.Read(MemoryMath.Rebase(Wwe2k19.Movesets.Address, imageBase), Wwe2k19.Movesets.Length), snap.Main(Wwe2k19.Movesets));
    }

    [Fact]
    public void SnapshotRefusesEmptyMainTable()
    {
        var s = Ready(Wwe2k19.Movesets.Address);
        var ex = Assert.Throws<InvalidOperationException>(() => s.TakeSnapshot());
        Assert.Contains("Movesets", ex.Message);
        Assert.Contains("title screen", ex.Message);
    }

    [Fact]
    public void SnapshotReportsProgressUpToTotal()
    {
        var s = Ready();
        var log = new ConcurrentQueue<long>();
        var snap = s.TakeSnapshot(new SyncProgress<long>(log.Enqueue));
        Assert.Equal(snap.Entries.Sum(e => (long)e.Data.Length), log.Last());
    }

    [Fact]
    public void SnapshotSavesAndLoadsWithTekkenFileNames()
    {
        var s = Ready();
        var snap = s.TakeSnapshot();
        string folder = snap.Save(dir, new DateTime(2026, 12, 20, 18, 30, 5));
        Assert.EndsWith("20261220-183005", folder);
        var names = Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Assert.Contains("wrestler_info_dump.save", names);
        Assert.Contains("wrestler_info_dump.save.uni1", names);
        Assert.Contains("movesets_dump.save.uni3", names);
        Assert.Contains("teams_dump.save", names);
        Assert.Equal(9, names.Length);
        var back = GameSnapshot.Load(folder);
        Assert.Equal(snap.Entries.Count, back.Entries.Count);
        foreach (var e in snap.Entries) Assert.Equal(e.Data, back.Entries.Single(x => x.Region == e.Region && x.Target == e.Target).Data);
    }

    [Fact]
    public void SaveTwiceInSameSecondDoesNotOverwrite()
    {
        var s = Ready();
        var snap = s.TakeSnapshot();
        var t = new DateTime(2026, 12, 20, 18, 30, 5);
        Assert.NotEqual(snap.Save(dir, t), snap.Save(dir, t));
    }

    [Fact]
    public void LoadSkipsWrongSizedAndUnknownFiles()
    {
        var s = Ready();
        string folder = s.TakeSnapshot().Save(dir, DateTime.Now);
        File.WriteAllBytes(Path.Combine(folder, "teams_dump.save"), new byte[10]);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "hi");
        var back = GameSnapshot.Load(folder);
        Assert.DoesNotContain(back.Entries, e => e.Region == Wwe2k19.Teams);
        Assert.Contains(back.Problems, p => p.Contains("teams_dump.save"));
    }

    [Fact]
    public void LoadMissingFolderThrows() => Assert.ThrowsAny<IOException>(() => GameSnapshot.Load(Path.Combine(dir, "nope")));

    // ---------------- restore + inject ----------------

    [Fact]
    public void RestorePutsBackExactBytesIncludingUniverses()
    {
        var s = Ready();
        var snap = s.TakeSnapshot();
        var p = fake.Processes.Single(x => x.Pid == TestGame.Pid);
        var r = Wwe2k19.Movesets;
        s.Inject(r, Pattern(r.Length, 9), true);
        Assert.NotEqual(snap.Main(r), p.Read(MemoryMath.Rebase(r.Address, imageBase), r.Length));
        var report = s.Restore(snap);
        Assert.All(report, l => Assert.StartsWith("OK", l));
        foreach (var e in snap.Entries) Assert.Equal(e.Data, p.Read(MemoryMath.Rebase(e.Target, imageBase), e.Data.Length));
    }

    [Fact]
    public void InjectUsesCheckedPokePath()
    {
        var s = Ready(Wwe2k19.WrestlerInfo.UniverseAddresses[1]);
        var r = Wwe2k19.WrestlerInfo;
        var report = s.Inject(r, Pattern(r.Length, 4), true);
        Assert.StartsWith("SKIPPED", report[2]); // empty universe 2 untouched, like Poke
        Assert.Throws<ArgumentException>(() => s.Inject(r, new byte[5], true));
    }

    [Fact]
    public void DisconnectIsSafeTwice()
    {
        var s = Ready();
        s.Disconnect();
        s.Disconnect();
        Assert.False(s.IsConnected);
        Assert.Null(s.Game);
    }
}

public sealed class SyncProgress<T> : IProgress<T>
{
    readonly Action<T> a;
    public SyncProgress(Action<T> a) { this.a = a; }
    public void Report(T v) => a(v);
}
