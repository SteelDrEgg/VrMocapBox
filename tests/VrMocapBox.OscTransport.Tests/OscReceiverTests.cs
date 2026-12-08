using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.OscTransport.Tests;

public class OscReceiverTests
{
    private static OscReceiver Create(bool loopback = true, IReadOnlySet<string>? control = null, int port = 0)
        => new("rx", "test", new ReceiverSettings("test", port, loopback), control);

    private static void Send(int port, params OscMessage[] messages) => Send("127.0.0.1", port, messages);

    private static void Send(string host, int port, params OscMessage[] messages)
    {
        using var tx = new UdpOscSender(host, port);
        var b = new OscBundleBuilder();
        foreach (var m in messages) b.Add(m);
        foreach (var d in b.Flush()) Assert.True(tx.Send(d.Span));
    }

    private static OscMessage Msg(string address, params object[] args) => new(address, args);

    [Fact]
    public void TwoInputs_EachHandlesOnlyOwnAddresses_OneEndPacketPerPacket()
    {
        using var rx = Create();
        var a = new FakeInput("a", "/a/x", "/a/y");
        var b = new FakeInput("b", "/b/x");
        rx.Attach(a);
        rx.Attach(b);
        rx.Start();

        Send(rx.LocalPort, Msg("/a/x", 1), Msg("/b/x", 2), Msg("/a/y", 3));
        Wait.For(() => a.Ends >= 1 && b.Ends >= 1);
        Thread.Sleep(50);

        Assert.Equal(["/a/x", "/a/y"], a.Messages.Select(m => m.Address));
        Assert.Equal(["/b/x"], b.Messages.Select(m => m.Address));
        Assert.Equal(1, a.Ends);
        Assert.Equal(1, b.Ends);
        // One timestamp per packet, shared by messages and EndPacket of every input.
        Assert.Equal(a.EndPacketTicks[0], a.MessageTicks[0]);
        Assert.Equal(a.EndPacketTicks[0], b.EndPacketTicks[0]);
        Assert.NotEqual(0, a.EndPacketTicks[0]);
    }

    [Fact]
    public void EndPacket_IsCalledPerPacket_EvenWhenInputRecognisedNothing()
    {
        using var rx = Create();
        var a = new FakeInput("a", "/a");
        rx.Attach(a);
        rx.Start();

        Send(rx.LocalPort, Msg("/other"));
        Send(rx.LocalPort, Msg("/a"));
        Wait.For(() => a.Ends >= 2);
        Assert.Equal(2, a.Ends);
    }

    [Fact]
    public void Unknown_OnlyWhenNoInputRecognised_ControlAddressesExcluded()
    {
        using var rx = Create(control: new HashSet<string> { "/ctl" });
        rx.Attach(new FakeInput("a", "/a"));
        rx.Attach(new FakeInput("b", "/b"));
        rx.Start();

        Send(rx.LocalPort, Msg("/a"), Msg("/b"), Msg("/ctl"), Msg("/zzz"), Msg("/yyy"), Msg("/zzz"));
        Wait.For(() => rx.Status.UnknownMessageCount >= 3);
        Thread.Sleep(50);

        var status = rx.Status;
        Assert.Equal(3, status.UnknownMessageCount);
        Assert.Equal(["/yyy", "/zzz"], status.UnknownAddresses);
    }

    [Fact]
    public void UnknownAddresses_AreCappedAt32_AndSorted()
    {
        using var rx = Create();
        rx.Start();

        var msgs = Enumerable.Range(0, 40).Select(i => Msg($"/u/{i:D2}")).ToArray();
        Send(rx.LocalPort, msgs);
        Wait.For(() => rx.Status.UnknownMessageCount >= 40);

        var status = rx.Status;
        Assert.Equal(40, status.UnknownMessageCount);
        Assert.Equal(32, status.UnknownAddresses!.Count);
        Assert.Equal(status.UnknownAddresses.OrderBy(a => a, StringComparer.Ordinal), status.UnknownAddresses);
    }

    [Fact]
    public void MalformedPacket_CountsAsUnknown_AndStillEndsPacket()
    {
        using var rx = Create();
        var a = new FakeInput("a", "/a");
        rx.Attach(a);
        rx.Start();

        using var tx = new UdpOscSender("127.0.0.1", rx.LocalPort);
        tx.Send(new byte[] { 1, 2, 3 });
        Wait.For(() => rx.Status.UnknownMessageCount >= 1);
        Assert.Equal(1, rx.Status.UnknownMessageCount);
        Assert.Equal(1, a.Ends);
    }

    [Fact]
    public void InputThatThrows_DoesNotAffectOthers()
    {
        using var rx = Create();
        var bad = new FakeInput("bad", "/a") { Throw = _ => true };
        var good = new FakeInput("good", "/a");
        rx.Attach(bad);
        rx.Attach(good);
        rx.Start();

        Send(rx.LocalPort, Msg("/a"));
        Wait.For(() => good.Ends >= 1);
        Assert.Equal(1, good.Received);
        Assert.Equal(1, rx.InputErrorCount);
        Assert.Equal(0, rx.Status.UnknownMessageCount);
    }

    [Fact]
    public void Start_BindsPortAndReportsRunning_StopReleasesIt()
    {
        using var rx = Create();
        Assert.Equal(EndpointState.Stopped, rx.Status.State);
        Assert.Equal(-1, rx.LocalPort);
        rx.Start();
        Assert.Equal(EndpointState.Running, rx.Status.State);
        Assert.True(rx.LocalPort > 0);
        Assert.False(string.IsNullOrEmpty(rx.Status.Message));
        rx.Start(); // second Start is a no-op
        Assert.Equal(EndpointState.Running, rx.Status.State);

        rx.Stop();
        Assert.Equal(EndpointState.Stopped, rx.Status.State);
        Assert.Equal(-1, rx.LocalPort);
        rx.Start(); // restartable
        Assert.Equal(EndpointState.Running, rx.Status.State);
    }

    [Fact]
    public void PortInUse_StatusIsError_StartDoesNotThrow()
    {
        using var blocker = new UdpOscReceiver(0);
        blocker.Start();
        using var rx = Create(loopback: false, port: blocker.LocalPort);

        var ex = Record.Exception(() => rx.Start());
        Assert.Null(ex);
        var status = rx.Status;
        Assert.Equal(EndpointState.Error, status.State);
        Assert.Contains(blocker.LocalPort.ToString(), status.Message);
        Assert.Equal(-1, rx.LocalPort);
    }

    [Fact]
    public void LoopbackOnly_BindsLoopback_NotOtherInterfaces()
    {
        var other = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

        using var local = Create(loopback: true);
        var la = new FakeInput("l", "/p");
        local.Attach(la);
        local.Start();
        Send(local.LocalPort, Msg("/p"));
        Wait.For(() => la.Received >= 1);
        Assert.Equal(1, la.Received);

        if (other == null) return; // no second interface to test against

        // Control: a receiver on all interfaces does get packets sent to the non-loopback address.
        using var open = Create(loopback: false);
        var oa = new FakeInput("o", "/p");
        open.Attach(oa);
        open.Start();
        Send(other.ToString(), open.LocalPort, Msg("/p"));
        Wait.For(() => oa.Received >= 1);
        Assert.Equal(1, oa.Received);

        // The loopback-only receiver does not.
        Send(other.ToString(), local.LocalPort, Msg("/p"));
        Thread.Sleep(200);
        Assert.Equal(1, la.Received);
    }

    [Fact]
    public void Detach_StopsDelivery_AndAttachRejectsNonOscInput()
    {
        using var rx = Create();
        var a = new FakeInput("a", "/a");
        var b = new FakeInput("b", "/a");
        rx.Attach(a);
        rx.Attach(b);
        rx.Start();

        Send(rx.LocalPort, Msg("/a"));
        Wait.For(() => a.Ends >= 1 && b.Ends >= 1);
        rx.Detach(a);
        Send(rx.LocalPort, Msg("/a"));
        Wait.For(() => b.Ends >= 2);
        Thread.Sleep(50);

        Assert.Equal(1, a.Received);
        Assert.Equal(1, a.Ends);
        Assert.Equal(2, b.Received);

        Assert.Throws<ArgumentException>(() => rx.Attach(new PlainSource()));
        rx.Detach(new PlainSource()); // unknown source: no-op
    }

    [Fact]
    public async Task AttachAndDetach_WhileReceiving_AreThreadSafe()
    {
        using var rx = Create();
        rx.Start();
        using var cts = new CancellationTokenSource();
        var sender = Task.Run(() =>
        {
            using var tx = new UdpOscSender("127.0.0.1", rx.LocalPort);
            var m = OscWriter.ToBytes(Msg("/a", 1));
            while (!cts.IsCancellationRequested) { tx.Send(m); Thread.Sleep(1); }
        });
        for (int i = 0; i < 200; i++)
        {
            var s = new FakeInput("s" + i, "/a");
            rx.Attach(s);
            rx.Detach(s);
        }
        cts.Cancel();
        await sender;
        Assert.Equal(EndpointState.Running, rx.Status.State);
    }

    [Fact]
    public void Status_ReportsPacketsPerSecond()
    {
        long now = 1_000_000;
        using var rx = new OscReceiver("rx", "test", new ReceiverSettings("test", 0, true)) { Clock = () => now };
        var input = new FakeInput("a", "/a");
        rx.Attach(input);
        rx.Start();
        for (int i = 0; i < 20; i++) Send(rx.LocalPort, Msg("/a"));
        Wait.For(() => input.Ends >= 20);
        Assert.Equal(20, input.Ends);
        now += System.Diagnostics.Stopwatch.Frequency * 2; // two seconds of fake time
        Assert.Equal(10, rx.Status.PacketsPerSecond, 3);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndPreventsRestart()
    {
        var rx = Create();
        rx.Start();
        rx.Dispose();
        rx.Dispose();
        rx.Start();
        Assert.Equal(EndpointState.Stopped, rx.Status.State);
    }
}
