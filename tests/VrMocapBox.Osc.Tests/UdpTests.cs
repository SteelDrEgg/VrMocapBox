using System.Net;
using System.Net.Sockets;
using VrMocapBox.Osc;

namespace VrMocapBox.Osc.Tests;

public class UdpTests
{
    private static void WaitFor(Func<bool> cond, int ms = 3000)
    {
        var end = Environment.TickCount64 + ms;
        while (!cond() && Environment.TickCount64 < end) Thread.Sleep(5);
    }

    [Fact]
    public void Loopback_BundleDelivered_WithCounters()
    {
        using var rx = new UdpOscReceiver(0, loopbackOnly: true);
        var got = new List<OscMessage>();
        IPEndPoint? src = null;
        rx.MessageReceived += (m, ep) => { lock (got) { got.Add(m); src = ep; } };
        rx.Start();
        Assert.True(rx.LocalPort > 0);

        using var tx = new UdpOscSender("127.0.0.1", rx.LocalPort);
        var b = new OscBundleBuilder();
        for (int i = 0; i < 60; i++)
            b.AddMessage("/VMC/Ext/Bone/Pos", new OscArg[] { "Hips", 0f, 1f, 2f, 0f, 0f, 0f, 1f });
        foreach (var d in b.Flush()) Assert.True(tx.Send(d.Span));
        tx.Send(new byte[] { 1, 2, 3 }); // malformed

        WaitFor(() => rx.MalformedPackets >= 1 && rx.MessagesReceived >= 60);
        Assert.Equal(60, rx.MessagesReceived);
        Assert.Equal(1, rx.MalformedPackets);
        Assert.True(rx.PacketsReceived >= 4);
        lock (got) { Assert.Equal(60, got.Count); Assert.Equal("Hips", got[0].GetString(0)); }
        Assert.NotNull(src);
        Assert.Equal(IPAddress.Loopback, src!.Address);
        Assert.True(tx.PacketsSent >= 4);
    }

    [Fact]
    public void BindConflict_ThrowsOscBindException()
    {
        using var a = new UdpOscReceiver(0);
        a.Start();
        Assert.False(UdpOscReceiver.IsPortAvailable(a.LocalPort));
        using var b = new UdpOscReceiver(a.LocalPort);
        var ex = Assert.Throws<OscBindException>(() => b.Start());
        Assert.Equal(a.LocalPort, ex.Port);
        Assert.IsType<SocketException>(ex.InnerException);
        Assert.Contains("in use", ex.Message);
    }

    [Fact]
    public void StopReleasesPort_AndHandlerExceptionsCounted()
    {
        var rx = new UdpOscReceiver(0, true);
        rx.MessageReceived += (_, _) => throw new InvalidOperationException();
        rx.Start();
        int port = rx.LocalPort;
        using (var tx = new UdpOscSender("127.0.0.1", port))
            tx.Send(OscWriter.ToBytes(new OscMessage("/x")));
        WaitFor(() => rx.HandlerErrors == 1);
        Assert.Equal(1, rx.HandlerErrors);
        rx.Dispose();
        Assert.True(UdpOscReceiver.IsPortAvailable(port, true));
    }

    [Fact]
    public void PacketEvents_BracketTheMessagesOfEachPacket_AndReportMalformed()
    {
        using var rx = new UdpOscReceiver(0, true);
        var log = new List<string>();
        rx.PacketStarted += () => { lock (log) log.Add("start"); };
        rx.MessageReceived += (m, _) => { lock (log) log.Add(m.Address); };
        rx.PacketCompleted += ok => { lock (log) log.Add(ok ? "end" : "bad"); };
        rx.Start();

        using var tx = new UdpOscSender("127.0.0.1", rx.LocalPort);
        var b = new OscBundleBuilder();
        b.Add(new OscMessage("/a"));
        b.Add(new OscMessage("/b"));
        foreach (var d in b.Flush()) tx.Send(d.Span);
        WaitFor(() => { lock (log) return log.Contains("end"); });
        tx.Send(new byte[] { 1, 2, 3 });
        WaitFor(() => { lock (log) return log.Contains("bad"); });

        lock (log) Assert.Equal(new[] { "start", "/a", "/b", "end", "start", "bad" }, log);
    }

    [Fact]
    public void OscArg_TryGetString()
    {
        Assert.True(OscArg.String("x").TryGetString(out var s));
        Assert.Equal("x", s);
        Assert.False(OscArg.Int(1).TryGetString(out _));
    }

    [Fact]
    public void Sender_ToClosedPort_DoesNotThrow()
    {
        int port;
        using (var rx = new UdpOscReceiver(0, true)) { rx.Start(); port = rx.LocalPort; }
        using var tx = new UdpOscSender("127.0.0.1", port);
        var data = OscWriter.ToBytes(new OscMessage("/x"));
        for (int i = 0; i < 20; i++) { tx.Send(data); Thread.Sleep(2); }
        tx.SetTarget("localhost", port);
        tx.Send(data);
    }
}
