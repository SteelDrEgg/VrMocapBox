using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class VmtOutputTests : IDisposable
{
    private readonly UdpOscReceiver _rx = new(0, loopbackOnly: true);
    private readonly ConcurrentQueue<OscMessage> _msgs = new();
    private readonly List<IDisposable> _dispose = new();

    public VmtOutputTests()
    {
        _rx.MessageReceived += (m, _) => _msgs.Enqueue(m);
        _rx.Start();
    }

    public void Dispose() { foreach (var d in _dispose) d.Dispose(); _rx.Dispose(); }

    /// <summary>Creates a started output. <paramref name="paths"/> are routed (and put into sending rows) like a user pressing 发送.</summary>
    private VmtOutput Make(string extra = "", VmbDriverService? driver = null, params string[] paths)
    {
        var json = $"{{\"rateHz\":90{extra}}}";
        var o = new VmtOutput("o", "vmt", JsonDocument.Parse(json).RootElement.Clone(), driver, _rx.LocalPort);
        _dispose.Add(o);
        o.Start();
        if (paths.Length > 0)
        {
            o.SyncRoutedPaths(paths);
            foreach (var t in o.Trackers) o.SetSending(t.Index, true);
        }
        return o;
    }

    private static OutputFrame Frame(long ticks, params (string path, TrackingState st)[] devs)
    {
        var f = new OutputFrame { TimestampTicks = ticks };
        foreach (var (p, st) in devs)
            f.Poses.Add((new ChannelDescriptor(new ChannelPath(p), ChannelType.TrackedPose, new ChannelMetadata()),
                new TrackedPose(new Vector3(1, 2, 3), new Quaternion(0.1f, 0.2f, 0.3f, 0.9f), state: st)));
        return f;
    }

    private static int Idx(VmtOutput o, string path) => o.Trackers.Single(x => x.Path == path).Index;

    private static long Sec(double s) => (long)(s * Stopwatch.Frequency);

    private List<OscMessage> Drain(int expected)
    {
        var list = new List<OscMessage>();
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            while (_msgs.TryDequeue(out var m)) list.Add(m);
            if (list.Count >= expected) { Thread.Sleep(30); while (_msgs.TryDequeue(out var m)) list.Add(m); break; }
            Thread.Sleep(5);
        }
        return list;
    }

    [Fact]
    public void FramesPerSecondIsWindowedCountNotInverseDtAverage()
    {
        var o = Make(paths: "Device/A");
        // 90 Hz on average, with alternating 2ms / 20.11ms gaps (1/dt would average ~275 fps).
        long t = Sec(10);
        o.Send(Frame(t, ("Device/A", TrackingState.Ok)));
        double elapsed = 0;
        for (int i = 0; i < 90; i++)
        {
            double gap = (i % 2 == 0) ? 0.002 : 2.0 / 90 - 0.002;
            elapsed += gap;
            o.Send(Frame(t + Sec(elapsed), ("Device/A", TrackingState.Ok)));
        }
        o.Send(Frame(t + Sec(1.0), ("Device/A", TrackingState.Ok)));
        Assert.InRange(o.Status.FramesPerSecond, 85, 95);
    }

    [Fact]
    public void MessageEncoding()
    {
        var o = Make(paths: "Device/A");
        o.Send(Frame(0, ("Device/A", TrackingState.Ok)));
        var m = Assert.Single(Drain(1));
        Assert.Equal("/VMT/Room/Unity", m.Address);
        Assert.Equal("iifffffff" + "f", m.TypeTags);
        Assert.Equal(0, m.GetInt(0));
        Assert.Equal(1, m.GetInt(1));
        Assert.Equal(0f, m.GetFloat(2));
        Assert.Equal(new[] { 1f, 2f, 3f, 0.1f, 0.2f, 0.3f, 0.9f }, Enumerable.Range(3, 7).Select(m.GetFloat).ToArray());
    }

    [Fact]
    public void RawSpaceAddressAndDeviceType()
    {
        var o = Make(",\"space\":\"raw\",\"deviceType\":7", paths: "Device/A");
        o.Send(Frame(0, ("Device/A", TrackingState.Ok)));
        var m = Assert.Single(Drain(1));
        Assert.Equal("/VMT/Raw/Unity", m.Address);
        Assert.Equal(7, m.GetInt(1));
    }

    [Fact]
    public void NonOkNonDeviceAndUnroutedChannelsAreSkipped()
    {
        var o = Make(paths: ["Device/A", "Device/B"]);
        var f = Frame(0, ("Device/A", TrackingState.Lost), ("Body/Hips", TrackingState.Ok), ("Device/B", TrackingState.Ok), ("Device/Unrouted", TrackingState.Ok));
        o.Send(f);
        var m = Assert.Single(Drain(1));
        Assert.Equal(Idx(o, "Device/B"), m.GetInt(0));
        Assert.Equal(2, o.Trackers.Count); // data never creates rows
    }

    [Fact]
    public void NotSendingRowsSendNothing()
    {
        var o = Make();
        o.SyncRoutedPaths(["Device/A"]);
        o.Send(Frame(0, ("Device/A", TrackingState.Ok)));
        Thread.Sleep(100);
        Assert.Empty(_msgs);
        Assert.Equal(VmtRowState.Draft, o.Trackers.Single().State);
    }

    [Fact]
    public void OverflowBeyond58IsSkippedAndReported()
    {
        var o = Make();
        o.SyncRoutedPaths(Enumerable.Range(0, 60).Select(i => $"Device/D{i:00}").ToArray());
        Assert.Equal(58, o.Trackers.Count);
        Assert.Equal(58, o.Trackers.Select(x => x.Index).Distinct().Count());
        Assert.Equal(57, o.Trackers.Max(x => x.Index));
        Assert.Equal(Loc.N("vmt.status.skipped", 2), o.Status.Message);
        o.SyncRoutedPaths(Enumerable.Range(0, 58).Select(i => $"Device/D{i:00}").ToArray()); // routes of the skipped two removed
        Assert.DoesNotContain(Loc.N("vmt.status.skipped", 2), o.Status.Message ?? "");
    }

    [Fact]
    public void DisableOnTimeoutThenReenable()
    {
        var o = Make(paths: ["Device/A", "Device/B"]);
        o.Send(Frame(0, ("Device/A", TrackingState.Ok), ("Device/B", TrackingState.Ok)));
        Drain(2);
        o.Send(Frame(Sec(0.5), ("Device/A", TrackingState.Ok)));
        Assert.Single(Drain(1));
        o.Send(Frame(Sec(1.2), ("Device/A", TrackingState.Ok))); // B silent for 1.2 s -> disabled
        var l = Drain(2);
        Assert.Equal(2, l.Count);
        var dis = Assert.Single(l, m => m.GetInt(1) == 0);
        Assert.Equal(Idx(o, "Device/B"), dis.GetInt(0));
        Assert.Equal(VmtRowState.NoData, o.Trackers.Single(t => t.Path == "Device/B").State);
        Assert.True(o.Trackers.Single(t => t.Path == "Device/B").Sending); // the intent stays, the index too
        // disabled only once
        o.Send(Frame(Sec(2.0), ("Device/A", TrackingState.Ok)));
        Assert.Single(Drain(1));
        // returns
        o.Send(Frame(Sec(2.5), ("Device/A", TrackingState.Ok), ("Device/B", TrackingState.Ok)));
        var back = Drain(2);
        Assert.Contains(back, m => m.GetInt(0) == Idx(o, "Device/B") && m.GetInt(1) == 1);
        Assert.Equal(2, o.Status.ChannelCount);
    }

    [Fact]
    public void StopDisablesAllActive()
    {
        var o = Make(paths: ["Device/A", "Device/B"]);
        o.Send(Frame(0, ("Device/A", TrackingState.Ok), ("Device/B", TrackingState.Ok)));
        Drain(2);
        o.Stop();
        var l = Drain(2);
        Assert.Equal(2, l.Count);
        Assert.All(l, m => Assert.Equal(0, m.GetInt(1)));
        Assert.Equal(new[] { 0, 1 }, l.Select(m => m.GetInt(0)).OrderBy(x => x).ToArray());
        Assert.Equal(EndpointState.Stopped, o.Status.State);
        Assert.All(o.Trackers, t => Assert.True(t.Sending)); // intent survives a stop
    }

    [Fact]
    public void LegacyNetworkSettingsAreIgnoredAndNotWritten()
    {
        var json = "{\"host\":\"10.1.2.3\",\"port\":1234,\"listenFeedback\":true,\"feedbackPort\":40000,\"timeoutSeconds\":2.5}";
        var o = new VmtOutput("o", "n", JsonDocument.Parse(json).RootElement);
        var s = o.GetSettings();
        Assert.Equal(2.5, s.GetProperty("timeoutSeconds").GetDouble());
        foreach (var key in new[] { "host", "port", "listenFeedback", "feedbackPort" })
            Assert.False(s.TryGetProperty(key, out _), key);
    }

    [Fact]
    public void StatusIncludesDriverDescription()
    {
        using var driver = new VmbDriverService(new VmbDriverServiceOptions { FeedbackPort = 0, TickInterval = Timeout.InfiniteTimeSpan, MatrixProvider = new NullProvider() });
        var o = Make(driver: driver);
        Assert.Contains(Loc.T("vmt.driver_status.not_running"), o.Status.Message);
    }

    private sealed class NullProvider : IRoomMatrixProvider
    {
        public RoomMatrixResult Poll() => RoomMatrixResult.Failure("none");
    }

    [Fact]
    public void FactoryAndRegistry()
    {
        var reg = new AdapterRegistry();
        VmtAdapters.Register(reg);
        var f = reg.Find("vmt", false);
        Assert.NotNull(f);
        Assert.Null(reg.Find("vmt", true));
        using var o = f!.CreateOutput("a", "b", JsonDocument.Parse("{}").RootElement);
        Assert.Equal(60, o.RateHz);
        Assert.False(o.GetSettings().TryGetProperty("port", out _));
        Assert.True(o.GetSettings().TryGetProperty("trackers", out _));
        Assert.False(o.GetSettings().TryGetProperty("assignments", out _));
        Assert.Throws<NotSupportedException>(() => f.CreateSource("a", "b", default));
    }
}
