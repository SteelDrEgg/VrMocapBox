using System.Diagnostics;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmt.Tests;

/// <summary>Session ids and registered-index reports from the driver (fake UDP packets).</summary>
public sealed class VmbDriverSessionTests : IDisposable
{
    private sealed class NoMatrix : IRoomMatrixProvider
    {
        public RoomMatrixResult Poll() => RoomMatrixResult.Failure("none");
    }

    private sealed class ManualClock
    {
        public long Ticks = Stopwatch.Frequency;
        public void Advance(double seconds) => Ticks += (long)(seconds * Stopwatch.Frequency);
    }

    private readonly ManualClock _clock = new();
    private readonly VmbDriverService _svc;
    private readonly UdpOscSender _feedback;
    private long _sent;

    public VmbDriverSessionTests()
    {
        _svc = new VmbDriverService(new VmbDriverServiceOptions
        {
            FeedbackPort = 0, DriverPort = 1, TickInterval = Timeout.InfiniteTimeSpan,
            MatrixProvider = new NoMatrix(), Clock = () => _clock.Ticks,
        });
        _svc.Start();
        _feedback = new UdpOscSender("127.0.0.1", _svc.FeedbackLocalPort);
    }

    public void Dispose() { _svc.Dispose(); _feedback.Dispose(); }

    private void Send(OscMessage m)
    {
        _feedback.Send(OscWriter.ToBytes(m));
        _sent++;
        var sw = Stopwatch.StartNew();
        while (_svc.FeedbackMessagesReceived < _sent && sw.ElapsedMilliseconds < 2000) Thread.Sleep(2);
        Assert.True(_svc.FeedbackMessagesReceived >= _sent, "feedback not processed");
    }

    private void Alive(string? session, string version = "VMB_016") =>
        Send(session == null ? new OscMessage("/VMT/Out/Alive", version, @"C:\drv") : new OscMessage("/VMT/Out/Alive", version, @"C:\drv", session));

    private void Registered(string session, params int[] pairs) =>
        Send(new OscMessage("/VMT/Out/Registered", new object[] { session }.Concat(pairs.Cast<object>()).ToArray()));

    [Fact]
    public void AliveWithSessionId_IsRecordedAndNotOutdated()
    {
        Alive("sess-1");
        var st = _svc.Status;
        Assert.Equal("sess-1", st.SessionId);
        Assert.False(st.DriverOutdated);
        Assert.Equal("sess-1", _svc.Hub.SessionId);
        Assert.Equal(1, _svc.Hub.SessionCount);
        Alive("sess-1");
        Assert.Equal(1, _svc.Hub.SessionCount); // same session: nothing
    }

    [Fact]
    public void RegisteredMessage_IsParsedIntoTheHub()
    {
        Alive("sess-1");
        Registered("sess-1", 0, 1, 3, 7, 12, 2);
        Assert.True(_svc.Hub.RegistrationKnown);
        Assert.Equal(1, _svc.Hub.RegisteredType(0));
        Assert.Equal(7, _svc.Hub.RegisteredType(3));
        Assert.Equal(2, _svc.Hub.RegisteredType(12));
        Assert.Null(_svc.Hub.RegisteredType(1));
        Registered("sess-1"); // nothing registered
        Assert.True(_svc.Hub.RegistrationKnown);
        Assert.Null(_svc.Hub.RegisteredType(0));
    }

    [Fact]
    public void RowIsLockedByRegisteredReport()
    {
        using var o = new VmtOutput("o", "o", System.Text.Json.JsonDocument.Parse("{}").RootElement, _svc, 1);
        Alive("sess-1");
        o.SyncRoutedPaths(["Device/A"]);
        Assert.False(o.Trackers.Single().Locked);
        Registered("sess-1", 0, 1);
        Assert.True(o.Trackers.Single().Locked);
    }

    [Fact]
    public void NewSessionId_BeginsNewSessionWithoutHeartbeatGap()
    {
        using var o = new VmtOutput("o", "o", System.Text.Json.JsonDocument.Parse("{}").RootElement, _svc, 1);
        Alive("s1");
        o.SyncRoutedPaths(["Device/A"]);
        Registered("s1", 0, 1, 4, 1);
        Assert.Equal(2, o.Trackers.Count); // row 0 + adopted orphan 4
        _clock.Advance(1); // no gap: the heartbeat is continuous, but the driver process was replaced
        Alive("s2");
        Assert.Equal(2, _svc.Hub.SessionCount);
        Assert.Equal("s2", _svc.Status.SessionId);
        Assert.False(o.Trackers.Single().Locked); // unassigned row dropped, the other unlocked
        // a Registered report for a different session starts that session as well
        Registered("s3", 0, 2);
        Assert.Equal("s3", _svc.Hub.SessionId);
        Assert.Equal(2, o.Trackers.Single(t => t.Index == 0).EffectiveType);
    }

    [Fact]
    public void OldDriverWithoutSessionId_UsesGapHeuristicAndIsReportedOutdated()
    {
        Alive(null, "VMB_015");
        var st = _svc.Status;
        Assert.True(st.DriverAlive);
        Assert.True(st.DriverOutdated);
        Assert.Null(st.SessionId);
        Assert.Contains(VmbDriverUiLogic.OutdatedDriverText, VmbDriverUiLogic.RuntimeText(st));
        Assert.Equal(1, _svc.Hub.SessionCount);
        _clock.Advance(1);
        Alive(null, "VMB_015");
        Assert.Equal(1, _svc.Hub.SessionCount); // continuous heartbeat: same session
        _clock.Advance(10); // gap beyond the alive timeout, then it is back: restarted
        Alive(null, "VMB_015");
        Assert.Equal(2, _svc.Hub.SessionCount);
        Assert.Null(_svc.Hub.SessionId);
        Assert.False(_svc.Hub.RegistrationKnown); // nothing locks with an old driver
    }
}
