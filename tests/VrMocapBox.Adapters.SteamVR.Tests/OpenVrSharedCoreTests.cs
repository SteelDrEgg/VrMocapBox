using System.Text;
using Valve.VR;
using VrMocapBox.Adapters.SteamVR;

namespace VrMocapBox.Adapters.SteamVR.Tests;

internal sealed class FakeBackend : IOpenVrBackend
{
    public readonly Queue<RuntimeEvent> Events = new();
    public int InitCalls, ShutdownCalls, AckCalls;
    public bool InitOk = true;
    public Matrix34 RawToStanding = Matrix34.Identity;
    public Matrix34? WorkingStandingToRaw;

    public int MaxDevices => 64;
    public bool IsRuntimeInstalled() => true;
    public bool Init(out string error) { InitCalls++; error = InitOk ? "" : "no server"; return InitOk; }
    public void Shutdown() => ShutdownCalls++;
    public bool PollNextEvent(out RuntimeEvent ev)
    {
        if (Events.Count > 0) { ev = Events.Dequeue(); return true; }
        ev = default; return false;
    }
    public void AcknowledgeQuit() => AckCalls++;
    public int GetPoses(Span<RawDevicePose> poses, TrackedDevicePose_t[] scratch) => 0;
    public VrDeviceClass GetDeviceClass(int index) => VrDeviceClass.Hmd;
    public string GetDeviceString(int index, DeviceStringProperty property, StringBuilder sb) => "x";
    public bool TryGetRawZeroToStanding(out Matrix34 m) { m = RawToStanding; return true; }
    public bool TryGetWorkingStandingToRaw(out Matrix34 m) { m = WorkingStandingToRaw ?? default; return WorkingStandingToRaw != null; }
}

public class OpenVrSharedCoreTests
{
    private static (FakeBackend be, OpenVrRuntime a, OpenVrRuntime b) Make()
    {
        var be = new FakeBackend();
        var core = new OpenVrSharedCore(be);
        return (be, new OpenVrRuntime(core), new OpenVrRuntime(core));
    }

    [Fact]
    public void RefCounting_InitOnceShutdownOnLastRelease()
    {
        var (be, a, b) = Make();
        Assert.True(a.TryInit(out _));
        Assert.True(b.TryInit(out _));
        Assert.Equal(1, be.InitCalls);
        a.Shutdown();
        Assert.Equal(0, be.ShutdownCalls);
        Assert.False(a.IsInitialized);
        Assert.True(b.IsInitialized);
        b.Shutdown();
        Assert.Equal(1, be.ShutdownCalls);
        Assert.True(a.TryInit(out _));
        Assert.Equal(2, be.InitCalls);
    }

    [Fact]
    public void DoubleInitAndShutdownOnOneInstance_DoNotUnbalance()
    {
        var (be, a, b) = Make();
        Assert.True(a.TryInit(out _));
        Assert.True(a.TryInit(out _));
        Assert.True(b.TryInit(out _));
        a.Shutdown();
        a.Shutdown();
        Assert.Equal(0, be.ShutdownCalls);
        Assert.True(b.IsInitialized);
        b.Shutdown();
        b.Shutdown();
        Assert.Equal(1, be.ShutdownCalls);
        Assert.Equal(1, be.InitCalls);
    }

    [Fact]
    public void FailedInit_HoldsNothing()
    {
        var (be, a, _) = Make();
        be.InitOk = false;
        Assert.False(a.TryInit(out var err));
        Assert.Equal("no server", err);
        Assert.False(a.IsInitialized);
        a.Shutdown();
        Assert.Equal(0, be.ShutdownCalls);
    }

    [Fact]
    public void Events_AreFannedOutToAllHolders()
    {
        var (be, a, b) = Make();
        a.TryInit(out _); b.TryInit(out _);
        be.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.DeviceActivated, 3));
        be.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.DeviceDeactivated, 4));
        Assert.True(a.PollEvent(out var e1));
        Assert.Equal(new RuntimeEvent(RuntimeEventKind.DeviceActivated, 3), e1);
        Assert.True(b.PollEvent(out var e2));
        Assert.Equal(new RuntimeEvent(RuntimeEventKind.DeviceActivated, 3), e2);
        Assert.True(b.PollEvent(out var e3));
        Assert.Equal(4, e3.DeviceIndex);
        Assert.True(a.PollEvent(out var e4));
        Assert.Equal(4, e4.DeviceIndex);
        Assert.False(a.PollEvent(out _));
        Assert.False(b.PollEvent(out _));
    }

    [Fact]
    public void LateJoiner_DoesNotSeeEarlierEvents_AndUninitializedPollsNothing()
    {
        var (be, a, b) = Make();
        a.TryInit(out _);
        be.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.Other, 1));
        Assert.False(b.PollEvent(out _));
        Assert.True(a.PollEvent(out _));
        b.TryInit(out _);
        Assert.False(b.PollEvent(out _));
    }

    [Fact]
    public void Quit_DeliveredToAll_AckOnce_ReinitBlockedUntilAllReleased()
    {
        var (be, a, b) = Make();
        a.TryInit(out _); b.TryInit(out _);
        be.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.Quit, 0));
        Assert.True(a.PollEvent(out var ea));
        Assert.Equal(RuntimeEventKind.Quit, ea.Kind);
        a.AcknowledgeQuit();
        a.Shutdown();
        Assert.Equal(0, be.ShutdownCalls);

        Assert.True(b.PollEvent(out var eb));
        Assert.Equal(RuntimeEventKind.Quit, eb.Kind);
        b.AcknowledgeQuit();
        Assert.Equal(1, be.AckCalls);

        // Still quitting while b holds the connection.
        Assert.False(a.TryInit(out var err));
        Assert.Equal("SteamVR is quitting", err);
        Assert.Equal(1, be.InitCalls);

        b.Shutdown();
        Assert.Equal(1, be.ShutdownCalls);
        Assert.True(a.TryInit(out _));
        Assert.Equal(2, be.InitCalls);
        // A new connection may acknowledge again.
        be.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.Quit, 0));
        a.PollEvent(out _);
        a.AcknowledgeQuit();
        Assert.Equal(2, be.AckCalls);
    }

    [Fact]
    public void EventQueue_IsBounded_DropsOldest()
    {
        var (be, a, b) = Make();
        a.TryInit(out _); b.TryInit(out _);
        int total = OpenVrSharedCore.MaxQueuedEvents + 50;
        for (int i = 0; i < total; i++) be.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.Other, i));
        var seen = new List<int>();
        while (b.PollEvent(out var e)) seen.Add(e.DeviceIndex);
        Assert.Equal(OpenVrSharedCore.MaxQueuedEvents, seen.Count);
        Assert.Equal(50, seen[0]);
        Assert.Equal(total - 1, seen[^1]);
    }

    [Fact]
    public void RoomMatrix_InvertedAndValidated()
    {
        var (be, a, _) = Make();
        Assert.False(a.TryGetStandingToRawMatrix(out _)); // not initialized
        a.TryInit(out _);
        be.RawToStanding = Matrix34.FromRowMajor([1, 0, 0, 1, 0, 1, 0, 2, 0, 0, 1, 3]);
        Assert.True(a.TryGetStandingToRawMatrix(out var m));
        Assert.Equal(-1f, m.M03, 4);
        Assert.Equal(-2f, m.M13, 4);
        Assert.Equal(-3f, m.M23, 4);
        be.RawToStanding = default;
        Assert.False(a.TryGetStandingToRawMatrix(out _));
        be.RawToStanding = Matrix34.Identity with { M03 = float.NaN };
        Assert.False(a.TryGetStandingToRawMatrix(out _));
    }

    [Fact]
    public void WorkingMatrix_PassThroughAndValidated()
    {
        var (be, a, _) = Make();
        Assert.False(a.TryGetWorkingStandingToRawMatrix(out _));
        a.TryInit(out _);
        Assert.False(a.TryGetWorkingStandingToRawMatrix(out _)); // chaperone setup unavailable
        be.WorkingStandingToRaw = Matrix34.Identity with { M03 = 5 };
        Assert.True(a.TryGetWorkingStandingToRawMatrix(out var m));
        Assert.Equal(5f, m.M03);
        be.WorkingStandingToRaw = default;
        Assert.False(a.TryGetWorkingStandingToRawMatrix(out _));
    }

    [Fact]
    public async Task ConcurrentPollingAndInit_DoesNotCorruptState()
    {
        var (be, a, b) = Make();
        a.TryInit(out _);
        var t1 = Task.Run(() => { for (int i = 0; i < 2000; i++) a.PollEvent(out _); });
        var t2 = Task.Run(() => { for (int i = 0; i < 2000; i++) { b.TryInit(out _); b.PollEvent(out _); b.Shutdown(); } });
        await Task.WhenAll(t1, t2);
        a.Shutdown();
        Assert.Equal(be.InitCalls, be.ShutdownCalls);
    }
}
