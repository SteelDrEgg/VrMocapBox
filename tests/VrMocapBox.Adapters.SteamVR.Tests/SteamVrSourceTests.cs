using System.Numerics;
using System.Text.Json;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.SteamVR.Tests;

internal sealed class FakeRuntime : IOpenVrRuntime
{
    public sealed class Dev
    {
        public VrDeviceClass Class = VrDeviceClass.Hmd;
        public string Serial = "", System = "lighthouse", Model = "", Manufacturer = "";
        public RawDevicePose Pose;
    }

    private readonly object _l = new();
    public Dev?[] Devices = new Dev?[64];
    public Queue<RuntimeEvent> Events = new();
    public bool Installed = true;
    public int InitFailuresRemaining;
    public int InitAttempts, ShutdownCount, AckCount;
    public bool Initialized;

    public int MaxDevices => 64;
    public bool IsInitialized { get { lock (_l) return Initialized; } }
    public bool IsRuntimeInstalled() => Installed;

    public bool TryInit(out string error)
    {
        lock (_l)
        {
            InitAttempts++;
            if (InitFailuresRemaining > 0) { InitFailuresRemaining--; error = "no server"; return false; }
            Initialized = true; error = ""; return true;
        }
    }

    public void Shutdown() { lock (_l) { Initialized = false; ShutdownCount++; } }

    public int GetPoses(Span<RawDevicePose> poses)
    {
        lock (_l)
        {
            for (int i = 0; i < poses.Length; i++) poses[i] = Devices[i]?.Pose ?? default;
            return poses.Length;
        }
    }

    public VrDeviceClass GetDeviceClass(int index) { lock (_l) return Devices[index]?.Class ?? VrDeviceClass.Invalid; }

    public string GetDeviceString(int index, DeviceStringProperty p)
    {
        lock (_l)
        {
            var d = Devices[index];
            if (d == null) return "";
            return p switch
            {
                DeviceStringProperty.SerialNumber => d.Serial,
                DeviceStringProperty.TrackingSystemName => d.System,
                DeviceStringProperty.ModelNumber => d.Model,
                _ => d.Manufacturer,
            };
        }
    }

    public bool PollEvent(out RuntimeEvent ev)
    {
        lock (_l)
        {
            if (Events.Count > 0) { ev = Events.Dequeue(); return true; }
            ev = default; return false;
        }
    }

    public void AcknowledgeQuit() { lock (_l) AckCount++; }
    public bool TryGetStandingToRawMatrix(out Matrix34 standingToRaw) { standingToRaw = Matrix34.Identity; return Initialized; }
    public bool TryGetWorkingStandingToRawMatrix(out Matrix34 standingToRaw) { standingToRaw = Matrix34.Identity; return Initialized; }
    public void Enqueue(RuntimeEvent e) { lock (_l) Events.Enqueue(e); }
    public void Edit(Action a) { lock (_l) a(); }
}

public class SteamVrSourceTests
{
    private static JsonElement Settings(string json = "{\"rateHz\":500,\"retryIntervalSeconds\":0.02}") => JsonDocument.Parse(json).RootElement.Clone();

    private static RawDevicePose PoseAt(float x, float y, float z, bool valid = true, bool ok = true) => new()
    {
        Matrix = Matrix34.Identity with { M03 = x, M13 = y, M23 = z },
        Velocity = new Vector3(1, 2, 3),
        AngularVelocity = new Vector3(4, 5, 6),
        PoseIsValid = valid,
        DeviceIsConnected = true,
        TrackingRunningOk = ok,
    };

    private static bool WaitFor(Func<bool> cond, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Thread.Sleep(5); }
        return cond();
    }

    [Fact]
    public void DevicesAppearWithConvertedPoseAndMetadata()
    {
        var rt = new FakeRuntime();
        rt.Devices[0] = new FakeRuntime.Dev { Class = VrDeviceClass.Hmd, Serial = "HMD-1", Model = "VRLINKHMDQUEST3", Pose = PoseAt(1, 2, 3) };
        rt.Devices[1] = new FakeRuntime.Dev { Class = VrDeviceClass.GenericTracker, Serial = "LHR-AA", Model = "", Pose = PoseAt(0, 1, -2, valid: true, ok: false) };
        rt.Devices[2] = new FakeRuntime.Dev { Class = VrDeviceClass.TrackingReference, Serial = "BASE-1", Pose = PoseAt(0, 0, 0) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("LHR-AA"), out _, out _)
                                  && src.Store.TryReadPose(ChannelPath.Device("HMD-1"), out _, out _)));

        Assert.True(src.Store.TryReadPose(ChannelPath.Device("HMD-1"), out var hmd, out _));
        Assert.Equal(new Vector3(1, 2, -3), hmd.Position);
        Assert.Equal(new Vector3(1, 2, -3), hmd.Velocity);
        Assert.Equal(new Vector3(-4, -5, 6), hmd.AngularVelocity);
        Assert.Equal(TrackingState.Ok, hmd.State);
        Assert.InRange(MathF.Abs(hmd.Rotation.W), 0.9999f, 1.0001f);

        Assert.True(src.Store.TryGetDescriptor(ChannelPath.Device("HMD-1"), out var d));
        Assert.Equal(ChannelType.TrackedPose, d.Type);
        Assert.Equal("VRLINKHMDQUEST3", d.Metadata.DisplayName);
        Assert.Equal("HMD-1", d.Metadata.Serial);
        Assert.Equal(DeviceClass.Hmd, d.Metadata.DeviceClass);

        Assert.True(src.Store.TryReadPose(ChannelPath.Device("LHR-AA"), out var tr, out _));
        Assert.Equal(TrackingState.Lost, tr.State);
        Assert.True(src.Store.TryGetDescriptor(ChannelPath.Device("LHR-AA"), out var dt));
        Assert.Equal("LHR-AA", dt.Metadata.DisplayName); // falls back to serial
        Assert.Equal(DeviceClass.Tracker, dt.Metadata.DeviceClass);

        Assert.False(src.Store.TryGetDescriptor(ChannelPath.Device("BASE-1"), out _)); // base station excluded
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Running));
        Assert.Equal(Loc.N("steamvr.status.connected", 2), src.Status.Message);
        Assert.True(WaitFor(() => src.Status.RatePerSecond > 0, 3000));
        Assert.Equal("fps", src.Status.RateSuffix);
    }

    [Fact]
    public void TrackingReferencesIncludedWhenEnabled()
    {
        var rt = new FakeRuntime();
        rt.Devices[3] = new FakeRuntime.Dev { Class = VrDeviceClass.TrackingReference, Serial = "BASE-1", Pose = PoseAt(0, 0, 0) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings("{\"rateHz\":500,\"includeTrackingReferences\":true}"), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Store.TryGetDescriptor(ChannelPath.Device("BASE-1"), out var d) && d.Metadata.DeviceClass == DeviceClass.TrackingReference));
    }

    [Fact]
    public void InvalidPoseKeepsLastPoseAsLost()
    {
        var rt = new FakeRuntime();
        rt.Devices[0] = new FakeRuntime.Dev { Serial = "H", Pose = PoseAt(1, 1, 1) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("H"), out _, out _)));
        rt.Edit(() => rt.Devices[0]!.Pose = new RawDevicePose { DeviceIsConnected = true, PoseIsValid = false });
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("H"), out var p, out _) && p.State == TrackingState.Lost));
        src.Store.TryReadPose(ChannelPath.Device("H"), out var q, out _);
        Assert.Equal(new Vector3(1, 1, -1), q.Position);
    }

    [Fact]
    public void VirtualDevicesFiltered()
    {
        var rt = new FakeRuntime();
        rt.Devices[0] = new FakeRuntime.Dev { Class = VrDeviceClass.GenericTracker, Serial = "VMT_0", System = "VirtualMotionTracker", Pose = PoseAt(0, 0, 0) };
        rt.Devices[1] = new FakeRuntime.Dev { Class = VrDeviceClass.GenericTracker, Serial = "VMT_9", System = "other", Pose = PoseAt(0, 0, 0) };
        rt.Devices[2] = new FakeRuntime.Dev { Class = VrDeviceClass.GenericTracker, Serial = "REAL", Pose = PoseAt(0, 0, 0) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("REAL"), out _, out _)));
        Thread.Sleep(50);
        Assert.Single(src.Store.Channels);

        // With excludeVirtual=false they appear.
        var rt2 = new FakeRuntime();
        rt2.Devices[0] = rt.Devices[0];
        using var src2 = new SteamVrSource("sv2", "SteamVR", Settings("{\"rateHz\":500,\"excludeVirtual\":false}"), rt2);
        src2.Start();
        Assert.True(WaitFor(() => src2.Store.TryReadPose(ChannelPath.Device("VMT_0"), out _, out _)));
    }

    [Fact]
    public void InitFailureRetriesAndReportsStarting()
    {
        var rt = new FakeRuntime { InitFailuresRemaining = 3 };
        rt.Devices[0] = new FakeRuntime.Dev { Serial = "H", Pose = PoseAt(0, 0, 0) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Starting && src.Status.Message == Loc.T("steamvr.status.waiting")));
        Assert.True(WaitFor(() => rt.InitAttempts >= 4));
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("H"), out _, out _)));
        Assert.Equal(EndpointState.Running, WaitFor(() => src.Status.State == EndpointState.Running) ? EndpointState.Running : src.Status.State);
    }

    [Fact]
    public void SecondRealRuntimeSourceIsRefused()
    {
        using var a = new SteamVrSource("a", "A", Settings("{\"retryIntervalSeconds\":0.5}"));
        using var b = new SteamVrSource("b", "B", Settings("{\"retryIntervalSeconds\":0.5}"));
        a.Start();
        b.Start();
        Assert.Equal(EndpointState.Error, b.Status.State);
        Assert.Contains("只能有一个 SteamVR 源", b.Status.Message);
        a.Stop();
        b.Stop();
        Assert.Equal(EndpointState.Stopped, b.Status.State);
        b.Start(); // allowed again once the first one stopped
        Assert.DoesNotContain("只能有一个", b.Status.Message ?? "");
        b.Stop();
    }

    [Fact]
    public void MissingRuntimeReportsErrorAndKeepsRetrying()
    {
        var rt = new FakeRuntime { Installed = false };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Error));
        rt.Edit(() => rt.Installed = true);
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Running));
    }

    [Fact]
    public void QuitEventShutsDownThenReconnects()
    {
        var rt = new FakeRuntime();
        rt.Devices[0] = new FakeRuntime.Dev { Serial = "H", Pose = PoseAt(0, 0, 0) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Running));
        rt.Enqueue(new RuntimeEvent(RuntimeEventKind.Quit, 0));
        Assert.True(WaitFor(() => rt.AckCount == 1 && rt.ShutdownCount >= 1));
        Assert.True(WaitFor(() => rt.InitAttempts >= 2 && rt.IsInitialized));
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Running));
    }

    [Fact]
    public void DeviceActivationRefreshesInfo()
    {
        var rt = new FakeRuntime();
        rt.Devices[0] = new FakeRuntime.Dev { Class = VrDeviceClass.Controller, Serial = "OLD", Pose = PoseAt(0, 0, 0) };
        using var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("OLD"), out _, out _)));
        rt.Edit(() => rt.Devices[0]!.Serial = "NEW");
        rt.Enqueue(new RuntimeEvent(RuntimeEventKind.DeviceActivated, 0));
        Assert.True(WaitFor(() => src.Store.TryReadPose(ChannelPath.Device("NEW"), out _, out _)));
    }

    [Fact]
    public void StopSetsStoppedAndShutsDown()
    {
        var rt = new FakeRuntime();
        var src = new SteamVrSource("sv", "SteamVR", Settings(), rt);
        src.Start();
        Assert.True(WaitFor(() => src.Status.State == EndpointState.Running));
        src.Stop();
        Assert.Equal(EndpointState.Stopped, src.Status.State);
        Assert.False(rt.IsInitialized);
        src.Dispose();
    }

    [Fact]
    public void SettingsRoundTripAndFactory()
    {
        var reg = new AdapterRegistry();
        SteamVrAdapters.Register(reg);
        var f = reg.Find("steamvr", true);
        Assert.NotNull(f);
        Assert.True(f!.IsSource);
        using var src = (SteamVrSource)f.CreateSource("a", "A", default);
        Assert.Equal("steamvr", src.Kind);
        var s = src.GetSettings();
        Assert.Equal(60, s.GetProperty("rateHz").GetDouble());
        Assert.True(s.GetProperty("excludeVirtual").GetBoolean());
        Assert.False(s.GetProperty("includeTrackingReferences").GetBoolean());
        Assert.Equal(3, s.GetProperty("retryIntervalSeconds").GetDouble());

        using var custom = new SteamVrSource("b", "B", JsonDocument.Parse("{\"rateHz\":60,\"excludeVirtual\":false}").RootElement, new FakeRuntime());
        Assert.Equal(60, custom.GetSettings().GetProperty("rateHz").GetDouble());
        Assert.False(custom.GetSettings().GetProperty("excludeVirtual").GetBoolean());
    }
}
