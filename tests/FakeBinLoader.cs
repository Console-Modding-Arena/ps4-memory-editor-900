using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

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
