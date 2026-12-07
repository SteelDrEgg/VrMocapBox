using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.OscTransport.Tests;

public class OscTransmitterTests
{
    private static OscTransmitter Create(IOscFramer? framer = null, string host = "127.0.0.1", int port = 9, int maxSize = 1400)
        => new("tx", "test", new TransmitterSettings("test", host, port), framer, maxSize);

    private static List<OscMessage> Decode(IEnumerable<byte[]> datagrams)
    {
        var list = new List<OscMessage>();
        foreach (var d in datagrams) Assert.True(OscParser.Parse(d, list.Add));
        return list;
    }

    private static OutputFrame[] Frames(params IOutput[] outputs)
    {
        var frame = new TrackerFrame();
        return outputs.Select(o => new OutputFrame(o, frame)).ToArray();
    }

    private static FakeOutput Out(string id, params (string Address, object[] Args)[] msgs) => new(id, (_, sink) =>
    {
        foreach (var (a, args) in msgs) sink.Add(new OscMessage(a, args));
    });

    [Fact]
    public void TwoOutputs_MergeIntoOneSend_FramerRunsOnceAtTheEnd()
    {
        var framer = new RecordingFramer { Body = s => s.Add("/frame/end", [OscArg.Int(1)]) };
        using var tx = Create(framer);
        var a = Out("a", ("/a", [1]), ("/a2", [2]));
        var b = Out("b", ("/b", [3]));

        var datagrams = tx.EncodeToDatagrams(Frames(a, b), 123);

        Assert.Equal(1, framer.Calls);
        Assert.Single(datagrams); // one bundle with everything
        var msgs = Decode(datagrams);
        Assert.Equal(["/a", "/a2", "/b", "/frame/end"], msgs.Select(m => m.Address));
    }

    [Fact]
    public void Framer_SeesHasSentOfAllOutputs_AndSinkTicks()
    {
        bool? sawA = null, sawB = null, sawC = null;
        long ticks = -1;
        var framer = new RecordingFramer
        {
            Body = s => { sawA = s.HasSent("/a"); sawB = s.HasSent("/b"); sawC = s.HasSent("/c"); ticks = s.NowTicks; },
        };
        using var tx = Create(framer);
        tx.EncodeToDatagrams(Frames(Out("a", ("/a", [])), Out("b", ("/b", []))), 777);

        Assert.True(sawA);
        Assert.True(sawB);
        Assert.False(sawC);
        Assert.Equal(777, ticks);
    }

    [Fact]
    public void HasSent_ResetsEveryTick()
    {
        bool saw = true;
        var framer = new RecordingFramer { Body = s => saw = s.HasSent("/a") };
        using var tx = Create(framer);
        var withMsg = Out("a", ("/a", []));
        tx.EncodeToDatagrams(Frames(withMsg), 1);
        Assert.True(saw);
        tx.EncodeToDatagrams(Frames(Out("b", ("/b", []))), 2);
        Assert.False(saw);
    }

    [Fact]
    public void HasSent_VisibleToOutputsEncodedLater()
    {
        bool? saw = null;
        var first = Out("a", ("/x", []));
        var second = new FakeOutput("b", (_, s) => saw = s.HasSent("/x"));
        using var tx = Create();
        tx.EncodeToDatagrams(Frames(first, second), 1);
        Assert.True(saw);
    }

    [Fact]
    public void NoOutputs_NothingIsSent()
    {
        var framer = new RecordingFramer { Body = s => s.Add("/x", []) };
        using var tx = Create(framer);
        using var rx = new UdpOscReceiver(0, loopbackOnly: true);
        int packets = 0;
        rx.MessageReceived += (_, _) => Interlocked.Increment(ref packets);
        rx.Start();
        var txReal = new OscTransmitter("tx2", "test", new TransmitterSettings("t", "127.0.0.1", rx.LocalPort), framer);
        txReal.Start();

        txReal.Transmit(ReadOnlySpan<OutputFrame>.Empty, 1);
        Thread.Sleep(150);

        Assert.Equal(0, framer.Calls);
        Assert.Equal(0, rx.PacketsReceived);
        Assert.Equal(0, txReal.Status.FramesPerSecond);
        txReal.Dispose();
    }

    [Fact]
    public void ThrowingOutput_DoesNotAffectOthers_AndCountsError()
    {
        var framer = new RecordingFramer();
        using var tx = Create(framer);
        var bad = new FakeOutput("bad", (_, _) => throw new InvalidOperationException("boom"));
        var good = Out("good", ("/g", [1]));

        var datagrams = tx.EncodeToDatagrams(Frames(bad, good), 1);

        Assert.Equal(["/g"], Decode(datagrams).Select(m => m.Address));
        Assert.Equal(1, framer.Calls);
        Assert.Equal(1, tx.Status.ErrorCount);
    }

    [Fact]
    public void NonOscOutput_CountsAsError()
    {
        using var tx = Create();
        var datagrams = tx.EncodeToDatagrams(Frames(new PlainOutput(), Out("good", ("/g", []))), 1);
        Assert.Equal(["/g"], Decode(datagrams).Select(m => m.Address));
        Assert.Equal(1, tx.Status.ErrorCount);
    }

    [Fact]
    public void Conflict_SameAddressAndFirstStringArg_FromDifferentOutputs()
    {
        using var tx = Create();
        var a = Out("a", ("/bone", ["Head", 1f]), ("/bone", ["Hips", 1f]));
        var b = Out("b", ("/bone", ["Head", 2f]), ("/bone", ["Chest", 2f]));

        tx.EncodeToDatagrams(Frames(a, b), 1);

        var conflicts = tx.Status.Conflicts!;
        var c = Assert.Single(conflicts);
        Assert.Equal("/bone|Head", c.Key);
        Assert.Equal("a", c.FirstOutputId);
        Assert.Equal("b", c.SecondOutputId);

        // Repeated ticks do not duplicate the report.
        tx.EncodeToDatagrams(Frames(a, b), 2);
        Assert.Single(tx.Status.Conflicts!);
    }

    [Fact]
    public void Conflict_IgnoresNonStringFirstArg_SameOutput_AndFramer()
    {
        var framer = new RecordingFramer { Body = s => s.Add("/bone", [OscArg.String("Head")]) };
        using var tx = Create(framer);
        // Same output sends the same key twice: no conflict. Non-string first args are never conflicts.
        var a = Out("a", ("/bone", ["Head"]), ("/bone", ["Head"]), ("/num", [1]));
        var b = Out("b", ("/num", [1]), ("/other", ["Head"]), ("/noargs", []));

        tx.EncodeToDatagrams(Frames(a, b), 1);
        Assert.Empty(tx.Status.Conflicts!);

        // A single output never conflicts either.
        tx.EncodeToDatagrams(Frames(a), 2);
        Assert.Empty(tx.Status.Conflicts!);
    }

    [Fact]
    public void Conflict_WorksOnTheFastAddPath_AndExpiresAfterTwoSeconds()
    {
        using var tx = Create();
        var a = new FakeOutput("a", (_, s) => s.Add("/k", [OscArg.String("X"), OscArg.Float(1)]));
        var b = new FakeOutput("b", (_, s) => s.Add("/k", [OscArg.String("X"), OscArg.Float(2)]));
        tx.EncodeToDatagrams(Frames(a, b), 1);
        Assert.Single(tx.Status.Conflicts!);

        Thread.Sleep(2200);
        Assert.Empty(tx.Status.Conflicts!);
    }

    [Fact]
    public void LargeFrame_IsSplitIntoSeveralDatagramsWithinTheLimit()
    {
        using var tx = Create(maxSize: 400);
        var big = new FakeOutput("big", (_, s) =>
        {
            for (int i = 0; i < 100; i++) s.Add("/m", [OscArg.String("key" + i), OscArg.Float(i), OscArg.Float(i), OscArg.Float(i)]);
        });
        var datagrams = tx.EncodeToDatagrams(Frames(big), 1);
        Assert.True(datagrams.Count > 1);
        Assert.All(datagrams, d => Assert.True(d.Length <= 400));
        Assert.Equal(100, Decode(datagrams).Count);
    }

    [Fact]
    public void Start_UnresolvableHost_Throws()
    {
        using var tx = Create(host: "no-such-host.invalid");
        Assert.ThrowsAny<Exception>(() => tx.Start());
    }

    [Fact]
    public void Start_Stop_ReportStatus()
    {
        using var tx = Create();
        Assert.Equal(EndpointState.Stopped, tx.Status.State);
        tx.Start();
        Assert.Equal(EndpointState.Running, tx.Status.State);
        Assert.False(string.IsNullOrEmpty(tx.Status.Message));
        tx.Stop();
        Assert.Equal(EndpointState.Stopped, tx.Status.State);
    }

    [Fact]
    public void EndToEnd_TransmitterToReceiverToInput_AllDataArrives_IncludingSplitFrames()
    {
        var control = new HashSet<string> { "/frame/end" };
        using var rx = new OscReceiver("rx", "test", new ReceiverSettings("rx", 0, LoopbackOnly: true), control);
        var input = new FakeInput("in", "/bone", "/big");
        rx.Attach(input);
        rx.Start();

        var framer = new RecordingFramer { Body = s => s.Add("/frame/end", [OscArg.Int(1)]) };
        using var tx = new OscTransmitter("tx", "test", new TransmitterSettings("tx", "127.0.0.1", rx.LocalPort), framer, maxDatagramSize: 300);
        tx.Start();

        var small = Out("small", ("/bone", ["Head", 1f, 2f, 3f]));
        var big = new FakeOutput("big", (_, s) =>
        {
            for (int i = 0; i < 60; i++) s.Add("/big", [OscArg.Int(i), OscArg.String("payload-" + i)]);
        });
        tx.Transmit(Frames(small, big), Environment.TickCount64);

        Wait.For(() => input.Received >= 61);
        Assert.Equal(61, input.Received);
        Assert.Equal(60, input.Messages.Count(m => m.Address == "/big"));
        Assert.Equal(Enumerable.Range(0, 60), input.Messages.Where(m => m.Address == "/big").Select(m => m.GetInt(0)).OrderBy(x => x));
        var head = input.Messages.Single(m => m.Address == "/bone");
        Assert.Equal("Head", head.GetString(0));
        Assert.Equal(3f, head.GetFloat(3));
        Assert.True(input.Ends > 1, "split frame arrives as several packets");
        // The framer message is a control address: never unknown.
        Assert.Equal(0, rx.Status.UnknownMessageCount);
        Assert.Equal(0, tx.Status.ErrorCount);
    }
}
