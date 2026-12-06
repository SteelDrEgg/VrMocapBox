using System.Collections.Concurrent;
using System.Diagnostics;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class VmbDriverServiceTests : IDisposable
{
    private sealed class FakeProvider : IRoomMatrixProvider
    {
        public RoomMatrixResult Result = RoomMatrixResult.Failure("no headset");
        public int Calls;
        public RoomMatrixResult Poll() { Calls++; return Result; }
    }

    private sealed class ManualClock
    {
        public long Ticks;
        public void Advance(double seconds) => Ticks += (long)(seconds * Stopwatch.Frequency);
        public long Now() => Ticks;
    }

    private readonly UdpOscReceiver _driverRx = new(0, loopbackOnly: true);
    private readonly ConcurrentQueue<OscMessage> _received = new();
    private readonly List<OscMessage> _matrices = new();
    private readonly FakeProvider _provider = new();
    private readonly ManualClock _clock = new() { Ticks = Stopwatch.Frequency }; // start at 1 s
    private readonly VmbDriverService _svc;
    private readonly UdpOscSender _feedback;
    private long _sentFeedback;

    public VmbDriverServiceTests()
    {
        _driverRx.MessageReceived += (m, _) => _received.Enqueue(m);
        _driverRx.Start();
        _svc = new VmbDriverService(new VmbDriverServiceOptions
        {
            FeedbackPort = 0,
            DriverPort = _driverRx.LocalPort,
            TickInterval = Timeout.InfiniteTimeSpan,
            MatrixProvider = _provider,
            Clock = _clock.Now,
        });
        _svc.Start();
        _feedback = new UdpOscSender("127.0.0.1", _svc.FeedbackLocalPort);
    }

    public void Dispose() { _svc.Dispose(); _feedback.Dispose(); _driverRx.Dispose(); }

    private void SendFeedback(OscMessage m)
    {
        _feedback.Send(OscWriter.ToBytes(m));
        _sentFeedback++;
        var sw = Stopwatch.StartNew();
        while (_svc.FeedbackMessagesReceived < _sentFeedback && sw.ElapsedMilliseconds < 2000) Thread.Sleep(2);
        Assert.True(_svc.FeedbackMessagesReceived >= _sentFeedback, "feedback not processed");
    }

    private void Alive(string version = "VMB_015") => SendFeedback(new OscMessage("/VMT/Out/Alive", version, @"C:\drv"));
    private void NotSet() => SendFeedback(new OscMessage("/VMT/Out/Unavailable", 1, "Room Matrix has not been set."));
    private void IsSet() => SendFeedback(new OscMessage("/VMT/Out/Unavailable", 0, "OK"));

    private int Collect()
    {
        // Give the loopback datagrams time to arrive (negative assertions rely on this too).
        Thread.Sleep(120);
        while (_received.TryDequeue(out var m)) if (m.Address == VmbDriverService.RoomMatrixAddress) _matrices.Add(m);
        return _matrices.Count;
    }

    private OscMessage WaitForMatrix(int count)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            while (_received.TryDequeue(out var m)) if (m.Address == VmbDriverService.RoomMatrixAddress) _matrices.Add(m);
            if (_matrices.Count >= count) return _matrices[count - 1];
            Thread.Sleep(5);
        }
        throw new Xunit.Sdk.XunitException($"expected {count} room matrix message(s), got {_matrices.Count}");
    }

    private static float[] Floats(OscMessage m) => Enumerable.Range(0, 12).Select(m.GetFloat).ToArray();

    private static Matrix34 Translated(float x) { var m = Matrix34.Identity; m.M03 = x; m.M13 = 1; m.M23 = 2; return m; }

    [Fact]
    public void IdentitySentWhenDriverHasNoMatrixAndProviderFails()
    {
        Alive(); NotSet();
        _svc.Tick();
        var m = WaitForMatrix(1);
        Assert.Equal(new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 }, Floats(m));
        Assert.Equal(RoomMatrixSource.Identity, _svc.Status.MatrixSource);
        Assert.Equal("no headset", _svc.Status.ProviderError);
        Assert.Equal(DriverRoomMatrixState.NotSet, _svc.Status.DriverRoomMatrix);
    }

    [Fact]
    public void IdentityNotRepeatedUntilDriverReportsNotSetAgain()
    {
        Alive(); NotSet();
        _svc.Tick();
        WaitForMatrix(1);
        _svc.Tick();
        Assert.Equal(1, Collect()); // the old NotSet report predates the send
        NotSet();
        _svc.Tick();
        WaitForMatrix(2);
    }

    [Fact]
    public void RealMatrixSentWhenValid()
    {
        _provider.Result = RoomMatrixResult.Success(Translated(3));
        Alive(); NotSet();
        _svc.Tick();
        var m = WaitForMatrix(1);
        Assert.Equal(new float[] { 1, 0, 0, 3, 0, 1, 0, 1, 0, 0, 1, 2 }, Floats(m));
        Assert.Equal(RoomMatrixSource.OpenVr, _svc.Status.MatrixSource);
        Assert.Null(_svc.Status.ProviderError);
    }

    [Fact]
    public void ResentOnChangeButNotOnTinyChangeOrWhenUnchanged()
    {
        _provider.Result = RoomMatrixResult.Success(Translated(3));
        Alive(); IsSet();
        _svc.Tick();
        WaitForMatrix(1); // first send: no matrix known yet
        _svc.Tick();
        Assert.Equal(1, Collect()); // unchanged, driver says set
        _provider.Result = RoomMatrixResult.Success(Translated(3.00005f));
        _svc.Tick();
        Assert.Equal(1, Collect()); // below 1e-4
        _provider.Result = RoomMatrixResult.Success(Translated(3.5f));
        _svc.Tick();
        var m = WaitForMatrix(2);
        Assert.Equal(3.5f, m.GetFloat(3));
        Assert.True(_provider.Calls >= 4);
    }

    [Fact]
    public void ResentAfterDriverRestart()
    {
        _provider.Result = RoomMatrixResult.Success(Translated(3));
        Alive(); IsSet();
        _svc.Tick();
        WaitForMatrix(1);
        _clock.Advance(1); Alive();
        _svc.Tick();
        Assert.Equal(1, Collect()); // continuous Alive: no resend
        _clock.Advance(10); // driver gone ...
        Assert.False(_svc.Status.DriverAlive);
        _svc.Tick();
        Assert.Equal(1, Collect()); // ... nothing sent while not alive
        Alive(); IsSet(); // ... and back (restarted)
        _svc.Tick();
        WaitForMatrix(2);
    }

    [Fact]
    public void IdentityNeverSentWhenDriverSaysSet()
    {
        Alive(); IsSet();
        _svc.Tick();
        _svc.Tick();
        Assert.Equal(0, Collect());
        Assert.Equal(RoomMatrixSource.None, _svc.Status.MatrixSource);
    }

    [Fact]
    public void IdentityNotSentBeforeDriverReportsState()
    {
        Alive();
        _svc.Tick();
        Assert.Equal(0, Collect());
    }

    [Fact]
    public void NothingSentWhenDriverNotAlive()
    {
        _provider.Result = RoomMatrixResult.Success(Translated(1));
        NotSet(); // no Alive ever
        _svc.Tick();
        Assert.Equal(0, Collect());
        string text = _svc.Status.Describe();
        Assert.Contains(Loc.T("vmt.driver_status.not_running"), text);
        // Alive expires
        Alive();
        _clock.Advance(4);
        _svc.Tick();
        Assert.Equal(0, Collect());
    }

    [Fact]
    public void AliveRecordsVersionAndInstallPath()
    {
        Alive("VMB_016");
        var st = _svc.Status;
        Assert.True(st.DriverAlive);
        Assert.Equal("VMB_016", st.DriverVersion);
        Assert.Equal(@"C:\drv", st.InstallPath);
        _clock.Advance(2);
        Assert.Equal(2.0, _svc.Status.SecondsSinceAlive!.Value, 3);
    }

    [Fact]
    public void StatusChangedIsRaised()
    {
        VmbDriverRuntimeStatus? last = null;
        _svc.StatusChanged += s => last = s;
        Alive();
        Assert.NotNull(last);
        Assert.True(last!.DriverAlive);
    }

    [Fact]
    public void ListenerPortInUseIsReportedWithoutThrowing()
    {
        using var blocker = new UdpOscReceiver(0, loopbackOnly: true);
        blocker.Start();
        using var svc = new VmbDriverService(new VmbDriverServiceOptions
        {
            FeedbackPort = blocker.LocalPort,
            DriverPort = _driverRx.LocalPort,
            TickInterval = Timeout.InfiniteTimeSpan,
            MatrixProvider = new FakeProvider(),
        });
        svc.Start();
        var st = svc.Status;
        Assert.False(st.ListenerOk);
        Assert.False(string.IsNullOrEmpty(st.ListenerError));
        string text = st.Describe();
        Assert.Contains(Loc.T("vmt.driver_status.feedback_unavailable").Split('{')[0], text);
        svc.Tick(); // must keep working
    }
}
