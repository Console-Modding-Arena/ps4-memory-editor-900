using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using libdebug;
using Xunit;

public class ConnectTests : IDisposable
{
    // RFC 5737-style blackhole: a private address nobody answers, so SYNs go unanswered (or fail fast if unroutable)
    const string Blackhole = "10.255.255.1";
    readonly FakePs4Debug fake = new FakePs4Debug();
    public void Dispose() => fake.Dispose();

    static TimeSpan Time(Action a) { var sw = Stopwatch.StartNew(); a(); return sw.Elapsed; }

    [Fact]
    public void UnreachableHostGivesUpAtTimeoutNotOsDefault()
    {
        var d = new PS4DBG(Blackhole) { ConnectTimeout = 1000 };
        var t = Time(() => Assert.ThrowsAny<SocketException>(() => d.Connect()));
        Assert.True(t < TimeSpan.FromSeconds(4), $"took {t}");
        Assert.False(d.IsConnected);
    }

    [Fact]
    public void RefusedPortFailsImmediately()
    {
        int port = fake.Port;
        fake.Dispose();
        var d = new PS4DBG("127.0.0.1", port) { ConnectTimeout = 5000 };
        var t = Time(() => Assert.ThrowsAny<SocketException>(() => d.Connect()));
        Assert.True(t < TimeSpan.FromSeconds(2), $"took {t}");
        Assert.False(d.IsConnected);
    }

    [Fact]
    public void ReconnectSameObjectAfterDisconnectWorks()
    {
        fake.Processes.Add(new FakePs4Debug.Proc("eboot.bin", 1));
        var d = new PS4DBG("127.0.0.1", fake.Port);
        d.Connect();
        d.Disconnect();
        d.Connect();
        Assert.True(d.IsConnected);
        Assert.Equal(1, d.GetProcessList().processes.Length);
        d.Disconnect();
    }

    [Fact]
    public void ReconnectAfterFailedAttemptWorks()
    {
        fake.Processes.Add(new FakePs4Debug.Proc("eboot.bin", 1));
        var d = new PS4DBG("127.0.0.1", fake.Port);
        fake.GoSilent = true;
        d.ReceiveTimeout = 300;
        d.Connect();
        Assert.ThrowsAny<Exception>(() => d.GetProcessList()); // times out, session dropped
        Assert.False(d.IsConnected);
        fake.GoSilent = false;
        d.Connect();
        Assert.Equal(1, d.GetProcessList().processes.Length);
        d.Disconnect();
    }

    [Fact]
    public void ConnectTwiceIsNoOp()
    {
        var d = new PS4DBG("127.0.0.1", fake.Port);
        d.Connect();
        d.Connect();
        Assert.True(d.IsConnected);
        d.Disconnect();
    }

    [Theory]
    [InlineData("")] [InlineData("999.1.1.1")] [InlineData("playstation.local")] [InlineData("192.168.1")] [InlineData("1.2.3.4.5")]
    public void InvalidIpFailsInstantly(string ip)
    {
        var t = Time(() => Assert.ThrowsAny<FormatException>(() => new PS4DBG(ip)));
        Assert.True(t < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void NullIpRejected() => Assert.ThrowsAny<ArgumentException>(() => new PS4DBG((string)null));

    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(int.MinValue)]
    public void NonPositiveTimeoutRejectedBeforeConnecting(int ms)
    {
        var d = new PS4DBG("127.0.0.1", fake.Port) { ConnectTimeout = ms };
        Assert.Throws<ArgumentOutOfRangeException>(() => d.Connect());
        Assert.False(d.IsConnected);
    }

    // The payload sender uses the same helper, so it gets the same timeout behaviour.
    [Fact]
    public void HelperConnectsAndTimesOut()
    {
        using (var ok = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            PS4DBG.ConnectWithTimeout(ok, new IPEndPoint(IPAddress.Loopback, fake.Port), 2000);
            Assert.True(ok.Connected);
        }
        var bad = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var t = Time(() => Assert.ThrowsAny<SocketException>(() =>
            PS4DBG.ConnectWithTimeout(bad, new IPEndPoint(IPAddress.Parse(Blackhole), 9090), 1000)));
        Assert.True(t < TimeSpan.FromSeconds(4), $"took {t}");
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PS4DBG.ConnectWithTimeout(new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp), new IPEndPoint(IPAddress.Loopback, fake.Port), 0));
    }
}
