using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using FlaUI.Core.AutomationElements;
using PS4_Elf_Loader.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // one app window at a time

// A fake PS4: GoldHEN BinLoader that "starts" ps4debug when it receives the payload, plus a fake WWE 2K19.
public sealed class FakeWorld : IDisposable
{
    public readonly FakeBinLoader BinLoader = new FakeBinLoader();
    public readonly int DebugPort = FreePort();
    public readonly ulong ImageBase = 0x8_0000_0000UL + (ulong)new Random().Next(1, 0xFFFF) * 0x4000;
    readonly bool withGame;
    volatile FakePs4Debug ps4;
    public FakePs4Debug Ps4 => ps4;
    public FakePs4Debug.Proc Game => ps4?.Processes.FirstOrDefault(p => p.Pid == TestGame.Pid);

    public FakeWorld(bool debuggerAlreadyRunning = false, bool withGame = true, params ulong[] leaveEmpty)
    {
        this.withGame = withGame;
        if (debuggerAlreadyRunning) Start(leaveEmpty);
        else BinLoader.OnPayload = () => { System.Threading.Thread.Sleep(500); if (ps4 == null) Start(leaveEmpty); };
    }

    void Start(ulong[] leaveEmpty)
    {
        ps4 = new FakePs4Debug(DebugPort, p =>
        {
            if (withGame) TestGame.Add(p, ImageBase, "executable", leaveEmpty);
            else p.Processes.Add(new FakePs4Debug.Proc("SceShellCore", 50));
        });
    }

    public byte[] Read(ulong noAslrAddress, int length) => Game.Read(MemoryMath.Rebase(noAslrAddress, ImageBase), length);

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    public void Dispose() { ps4?.Dispose(); BinLoader.Dispose(); }
}

public class EndToEndTests : IDisposable
{
    static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;
    readonly string files = Path.Combine(Path.GetTempPath(), "ps4me-mods-" + Guid.NewGuid().ToString("N"));

    public EndToEndTests() => Directory.CreateDirectory(files);
    public void Dispose() { try { Directory.Delete(files, true); } catch { } }

    string ModFile(string name, int size, byte seed)
    {
        var b = new byte[size];
        for (int i = 0; i < size; i++) b[i] = (byte)(seed + i * 31 + (i >> 7));
        if (size == P.SlotSize) // a believable pofo: 175.5 cm, female, 135 lbs, Cruiserweight
            b = TestGame.Pofo(b, characterId: 611, heightCm: 175.5, female: true, weightLbs: 135, weightClass: 1);
        string path = Path.Combine(files, name);
        File.WriteAllBytes(path, b);
        return path;
    }

    static ulong SlotAddress(SlotTableSpec spec, ulong tableAddress, int slot) => tableAddress + (ulong)(slot * spec.SlotSize);

    // Steps 1 + 2 of the simple screen.
    static void ConnectAndLoad(AppDriver ui, string expectConnect = "Connected")
    {
        ui.Type("ipBox", "127.0.0.1");
        ui.Screenshot("start");
        ui.Press("btnConnect");
        ui.WaitText("lblConnect", expectConnect);
        ui.WaitText("lblGame", "eboot.bin found");
        ui.Screenshot("connected");
        ui.Press("btnLoad");
        ui.WaitText("lblGame", "Loaded 409 superstars");
        ui.Screenshot("loaded");
    }

    [Fact]
    public void Connect_SendsPayload_ThenLoadsGameAndSavesBackup()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(Connect_SendsPayload_ThenLoadsGameAndSavesBackup), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui);
            Assert.Single(world.BinLoader.Received); // payload sent exactly once
            var backup = Directory.GetDirectories(ui.BackupsDir).Single();
            var names = Directory.GetFiles(backup).Select(Path.GetFileName).ToArray();
            Assert.Equal(9, names.Length); // 3 tables + 3 universes each for wrestler info and movesets
            Assert.Contains("movesets_dump.save.uni3", names);
            Assert.Equal(world.Read(Wwe2k19.WrestlerInfo.Address, Wwe2k19.WrestlerInfo.Length),
                         File.ReadAllBytes(Path.Combine(backup, "wrestler_info_dump.save")));
            Assert.True(ui.Rows().Count >= 409);
        }
    }

    [Fact]
    public void Connect_WhenDebuggerAlreadyRuns_DoesNotSendPayload()
    {
        using (var world = new FakeWorld(debuggerAlreadyRunning: true))
        using (var ui = new AppDriver(nameof(Connect_WhenDebuggerAlreadyRuns_DoesNotSendPayload), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui, expectConnect: "already running");
            Assert.Empty(world.BinLoader.Received);
        }
    }

    [Fact]
    public void InvalidIp_ShowsErrorAndStaysDisconnected()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(InvalidIp_ShowsErrorAndStaysDisconnected), world.DebugPort, world.BinLoader.Port))
        {
            ui.Type("ipBox", "192.168.1");
            ui.Press("btnConnect");
            string text = ui.Answer("OK", "Something went wrong");
            Assert.Contains("not a PS4 IP address", text);
            ui.WaitText("lblConnect", "Not connected");
            Assert.False(ui.Find("btnLoad").IsEnabled);
            Assert.Empty(world.BinLoader.Received);
        }
    }

    [Fact]
    public void GameNotRunning_SaysNotFound()
    {
        using (var world = new FakeWorld(debuggerAlreadyRunning: true, withGame: false))
        using (var ui = new AppDriver(nameof(GameNotRunning_SaysNotFound), world.DebugPort, world.BinLoader.Port))
        {
            ui.Type("ipBox", "127.0.0.1");
            ui.Press("btnConnect");
            ui.WaitText("lblGame", "Game not found");
            ui.Screenshot("game-not-found");
        }
    }

    [Fact]
    public void ChoosePofoAndMoveset_Inject_WritesSlotAndUniverses()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(ChoosePofoAndMoveset_Inject_WritesSlotAndUniverses), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui);
            string pofo = ModFile("Test Star.pofo", P.SlotSize, 3);
            string moves = ModFile("Test Star.moveset", M.SlotSize, 7);
            int slot = 100;
            var otherBefore = world.Read(SlotAddress(P, Wwe2k19.WrestlerInfo.Address, 101), P.SlotSize);

            ui.SelectSlot(slot);
            ui.Screenshot("slot-selected");
            ui.Press("btnPofo");
            ui.OpenFile(pofo, "Choose wrestler info");
            ui.Screenshot("pofo-chosen");
            ui.WaitFor(() => ui.RowText(slot).Contains("Test Star.pofo"), "pofo cell to turn green");
            ui.Press("btnMoveset");
            ui.OpenFile(moves, "Choose moveset");
            ui.WaitFor(() => ui.RowText(slot).Contains("Test Star.moveset"), "moveset cell to turn green");
            ui.WaitText("lblSummary", "1 wrestler info slot, 1 moveset slot");
            ui.Screenshot("files-chosen");

            ui.Press("btnInject");
            string text = ui.Answer("OK", "Injected");
            Assert.Contains("Success", text);
            Assert.Contains("Heel to Boo", text);
            ui.WaitFor(() => ui.RowText(slot).Contains("injected"), "slot to show injected");
            ui.Screenshot("injected");

            byte[] pofoBytes = File.ReadAllBytes(pofo), moveBytes = File.ReadAllBytes(moves);
            foreach (var t in Wwe2k19.WrestlerInfo.Targets(true))
                Assert.Equal(pofoBytes, world.Read(SlotAddress(P, t, slot), P.SlotSize));
            foreach (var t in Wwe2k19.Movesets.Targets(true))
                Assert.Equal(moveBytes, world.Read(SlotAddress(M, t, slot), M.SlotSize));
            Assert.Equal(otherBefore, world.Read(SlotAddress(P, Wwe2k19.WrestlerInfo.Address, 101), P.SlotSize)); // neighbour untouched
        }
    }

    [Fact]
    public void WrongFileType_OffersToSwitch()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(WrongFileType_OffersToSwitch), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui);
            string moves = ModFile("actually a moveset.pofo", M.SlotSize, 9);
            ui.SelectSlot(5);
            ui.Press("btnPofo");
            ui.OpenFile(moves, "Choose wrestler info");
            string q = ui.Answer("Yes", "Different file type");
            Assert.Contains("moveset file", q);
            ui.WaitFor(() => ui.RowText(5).Contains("actually a moveset.pofo"), "file used as the moveset");
            string bad = ModFile("junk.bin", 1000, 1);
            ui.Press("btnPofo");
            ui.OpenFile(bad, "Choose wrestler info");
            Assert.Contains("Accepted", ui.Answer("OK", "Wrong file"));
        }
    }

    [Fact]
    public void RestoreBackup_PutsOriginalBack()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(RestoreBackup_PutsOriginalBack), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui);
            var original = world.Read(Wwe2k19.WrestlerInfo.Address, Wwe2k19.WrestlerInfo.Length);
            ui.SelectSlot(20);
            ui.Press("btnPofo");
            ui.OpenFile(ModFile("x.pofo", P.SlotSize, 5), "Choose wrestler info");
            ui.Press("btnInject");
            ui.Answer("OK", "Injected");
            Assert.NotEqual(original, world.Read(Wwe2k19.WrestlerInfo.Address, Wwe2k19.WrestlerInfo.Length));

            ui.PressLink("lnkRestore");
            ui.Answer("OK", "Browse For Folder"); // preselects this session's backup
            ui.Answer("Yes", "Restore backup");
            string result = ui.Answer("OK", "Restore result");
            Assert.DoesNotContain("FAILED", result);
            Assert.Equal(original, world.Read(Wwe2k19.WrestlerInfo.Address, Wwe2k19.WrestlerInfo.Length));
        }
    }

    [Fact]
    public void AdvancedTools_OpensConnectedWithGameSelected()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(AdvancedTools_OpensConnectedWithGameSelected), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui);
            ui.PressLink("lnkAdvanced");
            var adv = ui.WaitWindow("PS4 Editor by Matrix");
            ui.Screenshot("advanced");
            string baseText = ui.Find("textBoxBase", adv).AsTextBox().Text;
            Assert.Equal("0x" + world.ImageBase.ToString("X"), baseText);

            ulong addr = MemoryMath.Rebase(Wwe2k19.Teams.Address, world.ImageBase);
            ui.Find("textBox3", adv).AsTextBox().Text = "0x" + addr.ToString("X");
            ui.Find("textBox4", adv).AsTextBox().Text = "0x10";
            ui.Press(ui.Find("button7", adv)); // Peek
            ui.WaitFor(() => (ui.Find("label1", adv).Name ?? "").Contains("Peeked 0x10 bytes"), "peek to finish");
            ui.Screenshot("peeked");
        }
    }

    [Fact]
    public void BatchBuilder_DumpImportEditInject()
    {
        using (var world = new FakeWorld())
        using (var ui = new AppDriver(nameof(BatchBuilder_DumpImportEditInject), world.DebugPort, world.BinLoader.Port))
        {
            ConnectAndLoad(ui);
            ui.PressLink("lnkAdvanced");
            var adv = ui.WaitWindow("PS4 Editor by Matrix");
            ui.Press(ui.Find("btnBatch", adv));
            var batch = ui.WaitWindow("Slot Batch Builder");
            ui.Press(ui.FindByName("Dump both from PS4", batch));
            ui.WaitFor(() => batch.FindAllDescendants().Count(e => (e.Name ?? "").Contains("PS4 dump")) >= 2, "both tables loaded");
            ui.Screenshot("batch-dumped");

            // pick slot 30 in the batch list
            var search = batch.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit)).First();
            search.AsTextBox().Text = "100";
            ui.WaitFor(() => batch.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem))
                .Any(i => (i.Name ?? "").StartsWith("100")), "slot 100 listed");
            var item = batch.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem)).First(i => (i.Name ?? "").StartsWith("100"));
            ui.Press(item); // mouse click, like a user

            string pofo = ModFile("batch.pofo", P.SlotSize, 11);
            ui.Screenshot("batch-slot-selected");
            ui.Press(ui.FindByName("Import file... (or drop files here)", batch));
            ui.OpenFile(pofo, "Import into slot");
            ui.Answer("OK", "Import into slot 100");
            ui.Screenshot("batch-imported");

            ui.Press(ui.FindByName("Inject into PS4 now", batch));
            string report = ui.Answer("OK", "Inject result");
            Assert.Contains("OK WrestlerInfo", report);
            ui.Answer("No", "Refresh tables");
            Assert.Equal(File.ReadAllBytes(pofo), world.Read(SlotAddress(P, Wwe2k19.WrestlerInfo.Address, 100), P.SlotSize));
            ui.Screenshot("batch-injected");
        }
    }
}
