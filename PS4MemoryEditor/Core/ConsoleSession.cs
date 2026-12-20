using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using libdebug;

namespace PS4_Elf_Loader.Core
{
    public enum ConnectOutcome { AlreadyRunning, PayloadSent }

    // One connection to the PS4 shared by the simple screen and the advanced editor:
    // connect (sending ps4debug only when needed), find the game, snapshot/backup, inject, restore.
    // Blocking calls: run them off the UI thread. EditorService serialises everything on the socket.
    public sealed class ConsoleSession
    {
        public const int DefaultBinLoaderPort = 9090; // GoldHEN BinLoader
        public int DebugPort { get; set; } = 744;
        public int BinLoaderPort { get; set; } = DefaultBinLoaderPort;
        public int ConnectTimeoutMs { get; set; } = 3000;
        public int PayloadWaitMs { get; set; } = 15000;
        public int RetryIntervalMs { get; set; } = 1000;

        public PS4DBG Dbg { get; private set; }
        public EditorService Editor { get; private set; }
        public ProcessList LastProcessList { get; private set; }
        public Process Game { get; private set; }
        public ulong? ImageBase { get; private set; }
        public bool IsConnected => Dbg != null && Dbg.IsConnected;

        // ---------------- connect ----------------

        public ConnectOutcome Connect(string ip, Func<byte[]> loadPayload, IProgress<string> status = null)
        {
            IPAddress addr;
            try { addr = PS4DBG.ParseIPv4(ip); }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentNullException)
            {
                throw new ArgumentException($"'{ip}' is not a PS4 IP address like 192.168.1.50.", nameof(ip), ex);
            }
            Disconnect();

            status?.Report("Connecting to ps4debug...");
            var dbg = TryConnect(addr);
            if (dbg != null) { Adopt(dbg); return ConnectOutcome.AlreadyRunning; }

            byte[] payload = loadPayload(); // missing file surfaces here, before anything is sent
            status?.Report("Sending ps4debug to GoldHEN BinLoader...");
            try { SendPayload(addr, BinLoaderPort, payload, ConnectTimeoutMs); }
            catch (SocketException ex)
            {
                throw new InvalidOperationException(
                    $"Could not reach GoldHEN's BinLoader at {addr}:{BinLoaderPort}. Load GoldHEN with BinLoader enabled, " +
                    "and check the PS4 and this PC are on the same network.", ex);
            }

            var deadline = DateTime.UtcNow.AddMilliseconds(PayloadWaitMs);
            while (DateTime.UtcNow < deadline)
            {
                int left = (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds);
                status?.Report($"Waiting for ps4debug to start ({left}s)...");
                dbg = TryConnect(addr);
                if (dbg != null) { Adopt(dbg); return ConnectOutcome.PayloadSent; }
                Thread.Sleep(RetryIntervalMs);
            }
            throw new TimeoutException(
                $"ps4debug did not start within {PayloadWaitMs / 1000} seconds. Check the payload matches firmware 9.00 and try again.");
        }

        private PS4DBG TryConnect(IPAddress addr)
        {
            var dbg = new PS4DBG(addr, DebugPort) { ConnectTimeout = ConnectTimeoutMs };
            try { dbg.Connect(); return dbg; }
            catch (SocketException) { return null; }
        }

        // Used by the advanced editor's own Connect button too, so both screens share one connection.
        public void Adopt(PS4DBG dbg)
        {
            Dbg = dbg;
            Editor = new EditorService(dbg);
            LastProcessList = null;
            Game = null;
            ImageBase = null;
        }

        public static void SendPayload(string ip, int port, byte[] bytes, int timeoutMs) =>
            SendPayload(PS4DBG.ParseIPv4(ip), port, bytes, timeoutMs);

        public static void SendPayload(IPAddress addr, int port, byte[] bytes, int timeoutMs)
        {
            if (bytes == null || bytes.Length == 0) throw new ArgumentException("Payload is empty.", nameof(bytes));
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                PS4DBG.ConnectWithTimeout(socket, new IPEndPoint(addr, port), timeoutMs);
                int sent = 0;
                while (sent < bytes.Length) sent += socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
                socket.Shutdown(SocketShutdown.Send);
            }
        }

        public void Disconnect()
        {
            try { Editor?.Disconnect(); } catch (Exception) { }
            Dbg = null; Editor = null; LastProcessList = null; Game = null; ImageBase = null;
        }

        // ---------------- game ----------------

        private void RequireConnection()
        {
            if (!IsConnected) throw new InvalidOperationException("Not connected to the PS4. Connect first.");
        }

        private void RequireGame()
        {
            RequireConnection();
            if (Game == null || !ImageBase.HasValue) throw new InvalidOperationException("Select the game (eboot.bin) first.");
        }

        // eboot.bin first, then the rest by name. Empty when the console lists nothing.
        public List<Process> GameCandidates()
        {
            RequireConnection();
            try { LastProcessList = Editor.GetProcessList(); }
            catch (Exception ex) when (ex.Message.Contains("F0000003")) // CMD_DATA_NULL: no processes
            {
                LastProcessList = null;
                return new List<Process>();
            }
            return LastProcessList.processes
                .OrderBy(p => p.name == "eboot.bin" ? 0 : 1).ThenBy(p => p.name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public void SelectGame(Process process)
        {
            RequireConnection();
            if (process == null) throw new ArgumentNullException(nameof(process));
            Game = null; ImageBase = null;
            ulong? b = Editor.DetectImageBase(process.pid, out string[] names);
            if (!b.HasValue)
                throw new InvalidOperationException("Could not find the eboot.bin mapping in this process. Is this WWE 2K19? " +
                    "Map names seen: " + string.Join(", ", names.Take(30)));
            SetGame(process, b.Value);
        }

        // For the advanced editor, which detects the base itself.
        public void SetGame(Process process, ulong imageBase) { Game = process; ImageBase = imageBase; }

        // ---------------- snapshot / inject / restore ----------------

        private static readonly GameRegion[] SnapshotRegions = { Wwe2k19.WrestlerInfo, Wwe2k19.Movesets, Wwe2k19.Teams };

        // Reads the three tables plus every universe copy that exists. Main tables must be present and non-empty.
        public GameSnapshot TakeSnapshot(IProgress<long> progress = null)
        {
            RequireGame();
            var maps = Editor.GetMaps(Game.pid);
            var entries = new List<GameSnapshot.Entry>();
            long done = 0;
            foreach (var region in SnapshotRegions)
            {
                foreach (ulong target in region.Targets(true))
                {
                    bool main = target == region.Address;
                    ulong addr = MemoryMath.Rebase(target, ImageBase.Value);
                    if (!MemoryMath.IsRangeMapped(addr, region.Length, maps))
                    {
                        if (main) throw EmptyTable(region);
                        continue;
                    }
                    long before = done;
                    var chunkProgress = progress == null ? null : new SyncProgress(n => progress.Report(before + n));
                    byte[] data = Editor.Read(Game.pid, addr, region.Length, chunkProgress);
                    done += data.Length;
                    if (MemoryMath.IsAllZero(data))
                    {
                        if (main) throw EmptyTable(region);
                        continue; // universe save not created
                    }
                    entries.Add(new GameSnapshot.Entry(region, target, data));
                }
            }
            return new GameSnapshot(entries, new List<string>());
        }

        private static InvalidOperationException EmptyTable(GameRegion region) => new InvalidOperationException(
            $"{region.Name} is empty or not in memory. Start WWE 2K19 and go to the title screen (the match type menu), then try again. " +
            "If it still fails, the game may not be update 1.04.");

        public List<string> Inject(GameRegion region, byte[] data, bool universe, IProgress<long> progress = null)
        {
            RequireGame();
            return Editor.PokeRegion(Game.pid, region, ImageBase.Value, data, universe && region.UniverseAddresses.Length > 0, progress);
        }

        // Writes every snapshot entry back to where it was read from. Stops if the connection drops.
        public List<string> Restore(GameSnapshot snapshot, IProgress<long> progress = null)
        {
            RequireGame();
            var report = new List<string>();
            long done = 0;
            foreach (var e in snapshot.Entries)
            {
                long before = done;
                var chunkProgress = progress == null ? null : new SyncProgress(n => progress.Report(before + n));
                try
                {
                    Editor.Write(Game.pid, MemoryMath.Rebase(e.Target, ImageBase.Value), e.Data, chunkProgress);
                    report.Add("OK " + e.FileName);
                }
                catch (Exception ex)
                {
                    report.Add($"FAILED {e.FileName}: {ex.Message}");
                    if (!IsConnected) break;
                }
                done += e.Data.Length;
            }
            return report;
        }

        private sealed class SyncProgress : IProgress<long>
        {
            private readonly Action<long> a;
            public SyncProgress(Action<long> a) { this.a = a; }
            public void Report(long v) => a(v);
        }
    }
}
