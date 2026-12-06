using System.Diagnostics;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class OpenVrRoomMatrixProviderTests
{
    private sealed class FakeRuntime : IOpenVrRuntime
    {
        public bool Installed = true;
        public bool InitOk = true;
        public string InitError = "HmdNotFound";
        public bool MatrixValid = true;
        public bool ThrowOnInstalled;
        public int InitCalls, ShutdownCalls, AckCalls;
        public Queue<RuntimeEvent> Events = new();
        public bool IsInitialized { get; private set; }
        public int MaxDevices => 64;
        public bool IsRuntimeInstalled() => ThrowOnInstalled ? throw new DllNotFoundException("openvr_api.dll") : Installed;
        public bool TryInit(out string error)
        {
            InitCalls++;
            error = InitOk ? "" : InitError;
            if (InitOk) IsInitialized = true;
            return InitOk;
        }
        public void Shutdown() { ShutdownCalls++; IsInitialized = false; }
        public int GetPoses(Span<RawDevicePose> poses) => 0;
        public VrDeviceClass GetDeviceClass(int index) => VrDeviceClass.Invalid;
        public string GetDeviceString(int index, DeviceStringProperty property) => "";
        public bool PollEvent(out RuntimeEvent ev) { if (Events.Count > 0) { ev = Events.Dequeue(); return true; } ev = default; return false; }
        public void AcknowledgeQuit() => AckCalls++;
        public bool TryGetStandingToRawMatrix(out Matrix34 m) { m = Matrix34.Identity; m.M03 = 2; return MatrixValid; }
        public bool TryGetWorkingStandingToRawMatrix(out Matrix34 m) { m = Matrix34.Identity; return false; }
    }

    private long _now = Stopwatch.Frequency;
    private void Advance(double s) => _now += (long)(s * Stopwatch.Frequency);
    private OpenVrRoomMatrixProvider Make(FakeRuntime rt) => new(rt, () => _now);

    [Fact]
    public void ReturnsMatrixWhenInitialized()
    {
        var rt = new FakeRuntime();
        var r = Make(rt).Poll();
        Assert.True(r.Ok);
        Assert.Equal(2f, r.Matrix.M03);
        Assert.Equal(1, rt.InitCalls);
    }

    [Fact]
    public void InitFailureIsThrottledToEveryFiveSeconds()
    {
        var rt = new FakeRuntime { InitOk = false };
        var p = Make(rt);
        var r = p.Poll();
        Assert.False(r.Ok);
        Assert.Contains("HmdNotFound", r.Error);
        Advance(1); Assert.False(p.Poll().Ok);
        Advance(3); Assert.False(p.Poll().Ok);
        Assert.Equal(1, rt.InitCalls);
        Advance(1.5);
        p.Poll();
        Assert.Equal(2, rt.InitCalls);
        rt.InitOk = true;
        Advance(5);
        Assert.True(p.Poll().Ok);
        Assert.Equal(3, rt.InitCalls);
    }

    [Fact]
    public void RuntimeNotInstalledOrDllMissingIsReported()
    {
        var rt = new FakeRuntime { Installed = false };
        var r = Make(rt).Poll();
        Assert.False(r.Ok);
        Assert.Equal(0, rt.InitCalls);

        var rt2 = new FakeRuntime { ThrowOnInstalled = true };
        var r2 = Make(rt2).Poll();
        Assert.False(r2.Ok);
        Assert.Contains("openvr_api.dll", r2.Error);
    }

    [Fact]
    public void InvalidMatrixIsAFailure()
    {
        var rt = new FakeRuntime { MatrixValid = false };
        var r = Make(rt).Poll();
        Assert.False(r.Ok);
        Assert.Equal(Loc.T("vmt.room_matrix.no_room"), r.Error);
    }

    [Fact]
    public void QuitEventAcknowledgesShutsDownAndRetriesLater()
    {
        var rt = new FakeRuntime();
        var p = Make(rt);
        Assert.True(p.Poll().Ok);
        rt.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.DeviceActivated, 1));
        rt.Events.Enqueue(new RuntimeEvent(RuntimeEventKind.Quit, 0));
        var r = p.Poll();
        Assert.False(r.Ok);
        Assert.Equal(1, rt.AckCalls);
        Assert.Equal(1, rt.ShutdownCalls);
        Assert.False(rt.IsInitialized);
        Advance(1);
        Assert.False(p.Poll().Ok); // throttled
        Assert.Equal(1, rt.InitCalls);
        Advance(5);
        Assert.True(p.Poll().Ok);
        Assert.Equal(2, rt.InitCalls);
    }

    [Fact]
    public void DisposeShutsDownRuntime()
    {
        var rt = new FakeRuntime();
        var p = Make(rt);
        p.Poll();
        p.Dispose();
        Assert.Equal(1, rt.ShutdownCalls);
    }
}
