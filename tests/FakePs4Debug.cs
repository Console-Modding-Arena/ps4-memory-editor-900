using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Stand-in for ps4debug's userland server, mirroring debugger/source/server.c + proc.c (golden):
// - unknown magic or short header: packet ignored
// - PROC_LIST with no processes: CMD_DATA_NULL then disconnect
// - PROC_MAPS on unknown pid: CMD_ERROR then disconnect
// - PROC_READ/WRITE never fail: unmapped reads return zeros, unmapped writes are dropped, status is SUCCESS
public sealed class FakePs4Debug : IDisposable
{
    public const uint Magic = 0xFFAABBCC;
    public const uint Success = 0x80000000, Error = 0xF0000001, DataNull = 0xF0000003;
    const int NetMax = 8192;

    public sealed class Map
    {
        public string Name; public ulong Start, End; public ushort Prot = 3;
        public Map(string name, ulong start, ulong end, ushort prot = 3) { Name = name; Start = start; End = end; Prot = prot; }
    }

    public sealed class Proc
    {
        public string Name; public int Pid;
        public List<Map> Maps = new List<Map>();
        readonly Dictionary<ulong, byte[]> pages = new Dictionary<ulong, byte[]>();
        public Proc(string name, int pid) { Name = name; Pid = pid; }

        public bool IsMapped(ulong a) => Maps.Any(m => a >= m.Start && a < m.End);

        public byte Get(ulong a) => pages.TryGetValue(a >> 12, out var p) ? p[a & 0xFFF] : (byte)0;

        public void Set(ulong a, byte v)
        {
            if (!IsMapped(a)) return; // silently dropped, like proc_rw_mem failing
            if (!pages.TryGetValue(a >> 12, out var p)) pages[a >> 12] = p = new byte[4096];
            p[a & 0xFFF] = v;
        }

        public byte[] Read(ulong a, int n) { var b = new byte[n]; for (int i = 0; i < n; i++) b[i] = IsMapped(a + (ulong)i) ? Get(a + (ulong)i) : (byte)0; return b; }
        public void Write(ulong a, byte[] d) { for (int i = 0; i < d.Length; i++) Set(a + (ulong)i, d[i]); }
        public void Fill(ulong a, int n, byte seed) { for (int i = 0; i < n; i++) Set(a + (ulong)i, (byte)(seed + i * 7 + 1)); }
    }

    public List<Proc> Processes = new List<Proc>();
    public bool Fragment;                  // dribble replies so the client sees short reads
    public long DropAfterWriteBytes = -1;  // abort the socket once this many write-payload bytes arrived
    public bool GoSilent;                  // swallow commands and never answer
    public readonly ConcurrentQueue<string> Violations = new ConcurrentQueue<string>();
    public readonly ConcurrentQueue<uint> Commands = new ConcurrentQueue<uint>();
    public int WriteCommands => Commands.Count(c => c == 0xBDAA0003);

    readonly TcpListener listener;
    readonly CancellationTokenSource cts = new CancellationTokenSource();
    readonly Task loop;
    long writeBytes;
    public int Port { get; }

    // setup runs before the port opens, so a client can never see a half-built console
    public FakePs4Debug(int port = 0, Action<FakePs4Debug> setup = null)
    {
        setup?.Invoke(this);
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        loop = Task.Run(AcceptLoop);
    }

    async Task AcceptLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            Socket s;
            try { s = await listener.AcceptSocketAsync(cts.Token); } catch { return; }
            _ = Task.Run(() => { try { Serve(s); } catch (Exception) { } finally { try { s.Close(); } catch { } } });
        }
    }

    void Serve(Socket s)
    {
        s.NoDelay = true;
        while (!cts.IsCancellationRequested)
        {
            var hdr = RecvExact(s, 12);
            if (hdr == null) return;
            uint magic = BitConverter.ToUInt32(hdr, 0), cmd = BitConverter.ToUInt32(hdr, 4), len = BitConverter.ToUInt32(hdr, 8);
            if (magic != Magic) { Violations.Enqueue($"bad magic {magic:X}"); continue; }
            byte[] data = len > 0 ? RecvExact(s, (int)len) : null;
            if (len > 0 && data == null) return;
            Commands.Enqueue(cmd);
            if (GoSilent) continue;

            switch (cmd)
            {
                case 0xBDAA0001: // PROC_LIST
                    Expect(len, 0, "PROC_LIST");
                    if (Processes.Count == 0) { Send(s, U32(DataNull)); return; }
                    Send(s, U32(Success));
                    Send(s, U32((uint)Processes.Count));
                    Send(s, Processes.SelectMany(p => Name(p.Name).Concat(BitConverter.GetBytes(p.Pid))).ToArray());
                    break;

                case 0xBDAA0004: // PROC_MAPS
                {
                    Expect(len, 4, "PROC_MAPS");
                    var p = Find(BitConverter.ToInt32(data, 0));
                    if (p == null) { Send(s, U32(Error)); return; }
                    Send(s, U32(Success));
                    Send(s, U32((uint)p.Maps.Count));
                    Send(s, p.Maps.SelectMany(m => Name(m.Name).Concat(BitConverter.GetBytes(m.Start)).Concat(BitConverter.GetBytes(m.End))
                        .Concat(BitConverter.GetBytes(0UL)).Concat(BitConverter.GetBytes(m.Prot))).ToArray());
                    break;
                }

                case 0xBDAA0002: // PROC_READ
                {
                    Expect(len, 16, "PROC_READ");
                    var p = Find(BitConverter.ToInt32(data, 0));
                    ulong addr = BitConverter.ToUInt64(data, 4); int n = BitConverter.ToInt32(data, 12);
                    Send(s, U32(Success));
                    for (int off = 0; off < n; off += NetMax)
                    {
                        int c = Math.Min(NetMax, n - off);
                        Send(s, p != null ? p.Read(addr + (ulong)off, c) : new byte[c]);
                    }
                    break;
                }

                case 0xBDAA0003: // PROC_WRITE
                {
                    Expect(len, 16, "PROC_WRITE");
                    var p = Find(BitConverter.ToInt32(data, 0));
                    ulong addr = BitConverter.ToUInt64(data, 4); int n = BitConverter.ToInt32(data, 12);
                    Send(s, U32(Success));
                    for (int off = 0; off < n; off += NetMax)
                    {
                        int c = Math.Min(NetMax, n - off);
                        var chunk = RecvExact(s, c);
                        if (chunk == null) return;
                        if (DropAfterWriteBytes >= 0 && writeBytes + c > DropAfterWriteBytes) { s.LingerState = new LingerOption(true, 0); return; }
                        writeBytes += c;
                        p?.Write(addr + (ulong)off, chunk);
                    }
                    Send(s, U32(Success));
                    break;
                }

                case 0xBDDD0002: // CONSOLE_END
                    return;

                default:
                    Violations.Enqueue($"unexpected cmd {cmd:X}");
                    Send(s, U32(Error));
                    break;
            }
        }
    }

    Proc Find(int pid) => Processes.FirstOrDefault(p => p.Pid == pid);
    void Expect(uint got, uint want, string what) { if (got != want) Violations.Enqueue($"{what} datalen {got} != {want}"); }
    static byte[] U32(uint v) => BitConverter.GetBytes(v);

    static byte[] Name(string n)
    {
        var b = new byte[32];
        var src = Encoding.ASCII.GetBytes(n);
        Array.Copy(src, b, Math.Min(32, src.Length)); // a 32-char name has no terminator, like the kernel struct
        return b;
    }

    void Send(Socket s, byte[] b)
    {
        if (!Fragment) { s.Send(b); return; }
        // small replies byte by byte, large ones in odd slices, with pauses so they arrive split
        int step = b.Length <= 64 ? 1 : 1021;
        for (int i = 0; i < b.Length; i += step)
        {
            s.Send(b, i, Math.Min(step, b.Length - i), SocketFlags.None);
            if (b.Length <= 64 || (i / step) % 64 == 0) Thread.Sleep(2);
        }
    }

    static byte[] RecvExact(Socket s, int n)
    {
        var b = new byte[n]; int got = 0;
        while (got < n)
        {
            int r;
            try { r = s.Receive(b, got, n - got, SocketFlags.None); } catch { return null; }
            if (r == 0) return null;
            got += r;
        }
        return b;
    }

    public void Dispose()
    {
        cts.Cancel();
        listener.Stop();
        try { loop.Wait(2000); } catch { }
    }
}
