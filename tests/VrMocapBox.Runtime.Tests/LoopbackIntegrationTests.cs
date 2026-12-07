using System.Diagnostics;
using System.Numerics;
using VrMocapBox.Core;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

/// <summary>
/// End to end with the real protocols over loopback UDP: output → transmitter → UDP → receiver → input, all built through the
/// runtime (EngineHost / TransceiverService) and driven by a running engine.
/// </summary>
public sealed class LoopbackIntegrationTests : IDisposable
{
    private readonly EngineHost _host = new(new RuntimeServices(), ownsServices: true);

    public void Dispose() => _host.Dispose();

    /// <summary>Starts the engine, waits for the receiver to bind and points a new transmitter of the protocol at it.</summary>
    private (string RxId, string TxId) Wire(string protocol)
    {
        var rx = _host.AddReceiver(protocol, new ReceiverSettings("rx", 0, LoopbackOnly: true));
        _host.Start();
        var oscRx = Assert.IsType<OscReceiver>(rx);
        Assert.True(SpinWait.SpinUntil(() => oscRx.LocalPort > 0, 5000), oscRx.Status.Message);
        var tx = _host.AddTransmitter(protocol, new TransmitterSettings("tx", "127.0.0.1", oscRx.LocalPort, 100));
        return (rx.Id, tx.Id);
    }

    /// <summary>Calls <paramref name="feed"/> every 20 ms (entries expire after a second) until <paramref name="done"/> holds or the time is up.</summary>
    private static bool Pump(Action feed, Func<bool> done, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            feed();
            if (done()) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    [Fact]
    public void VmcPoseTravelsFromOutputThroughTransmitterAndReceiverToInput()
    {
        var (rx, tx) = Wire("vmc");
        var source = Fakes.Pose("fake-pose", "Mocap", "Root", "Hips");
        _host.Engine.AddSource(source);
        var output = _host.AddOutput("vmc-pose", "To Warudo", Fakes.J("{}"), tx);
        var input = _host.AddSource("vmc-pose", "From Mocap", Fakes.J("{}"), rx);
        _host.Engine.Routes.Apply(output.Id, source.Id, Fakes.Poses("Root", "Hips"), ConflictResolution.ReplaceAll);

        var rot = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f));
        var frame = new PoseFrame();
        bool ok = Pump(() =>
        {
            long now = Stopwatch.GetTimestamp();
            source.Store.Working.SetBone(HumanBone.Hips, new RigidTransform(new Vector3(0.5f, 1f, -0.25f), rot), now);
            source.Store.Working.SetRoot(new RigidTransform(new Vector3(1, 2, 3), Quaternion.Identity), now);
            source.Store.Publish();
        }, () =>
        {
            input.Frames.Snapshot(frame);
            return frame.TryGetBone(HumanBone.Hips, out _) && frame.TryGetRoot(out _);
        });
        Assert.True(ok, "no data arrived: receiver " + _host.Engine.FindReceiver(rx)!.Status.Message + " / input " + input.Status.Message);

        Assert.True(frame.TryGetBone(HumanBone.Hips, out var hips));
        Assert.Equal(0.5f, hips.Position.X, 1e-4f);
        Assert.Equal(-0.25f, hips.Position.Z, 1e-4f);
        Assert.Equal(rot.X, hips.Rotation.X, 1e-4f);
        Assert.Equal(rot.W, hips.Rotation.W, 1e-4f);
        Assert.True(frame.TryGetRoot(out var root));
        Assert.Equal(new Vector3(1, 2, 3), root.Position);
        Assert.Equal(["Root", "Hips"], input.Frames.Entries.Select(e => e.Key.Name).OrderByDescending(n => n == "Root").ToArray());

        // the status shows up on all three nodes
        var svc = new TransceiverService(_host);
        Assert.Equal(EndpointState.Running, svc.GetReceiver(rx)!.State);
        Assert.Equal(EndpointState.Running, svc.GetTransmitter(tx)!.State);
        Assert.Equal(["From Mocap"], svc.GetReceiver(rx)!.Users.Select(u => u.Name));
        Assert.Equal(0, svc.GetReceiver(rx)!.UnknownMessageCount); // OK / T control messages are not "unknown"
    }

    [Fact]
    public void VmbTrackersKeepVelocityClassAndNameAcrossTheWire()
    {
        var (rx, tx) = Wire("vmb");
        var source = Fakes.Tracker("fake-trk", "SteamVR");
        _host.Engine.AddSource(source);
        var output = _host.AddOutput("vmb-tracker", "To remote", Fakes.J("{}"), tx);
        var input = _host.AddSource("vmb-tracker", "From remote", Fakes.J("{}"), rx);
        _host.Engine.Routes.Apply(output.Id, source.Id, [new EntryKey("TRK-1")], ConflictResolution.ReplaceAll);

        var frame = new TrackerFrame();
        bool ok = Pump(() =>
        {
            long now = Stopwatch.GetTimestamp();
            source.Store.Working.SetPose("TRK-1", new TrackedPose(new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(0.1f, 0.2f, 0.3f), new Vector3(0, 1, 0)), now);
            source.Store.Working.SetInfo("TRK-1", DeviceClass.Controller, "Left hand");
            source.Store.Publish();
        }, () =>
        {
            input.Frames.Snapshot(frame);
            return frame.TryGet("TRK-1", out var e) && e.DisplayName == "Left hand";
        });
        Assert.True(ok, "no data arrived: receiver " + _host.Engine.FindReceiver(rx)!.Status.Message + " / input " + input.Status.Message);

        Assert.True(frame.TryGet("TRK-1", out var entry));
        Assert.Equal(DeviceClass.Controller, entry.Class);
        Assert.Equal("Left hand", entry.DisplayName);
        Assert.Equal(new Vector3(1, 2, 3), entry.Pose.Position);
        Assert.NotNull(entry.Pose.Velocity);
        Assert.Equal(0.2f, entry.Pose.Velocity!.Value.Y, 1e-4f);
        Assert.Equal(new Vector3(0, 1, 0), entry.Pose.AngularVelocity);
        Assert.Equal(TrackingState.Ok, entry.Pose.State);
        Assert.Equal("TRK-1 - Left hand [Controller]", input.Frames.Entries.Single().Label);
    }

    [Fact]
    public void VmbFaceFrameSplitOverSeveralDatagramsArrivesWhole()
    {
        var (rx, tx) = Wire("vmb");
        var source = new FakeSource<FaceFrame>("fake-face", "PaperTracker", FaceType.Instance, "fake-face");
        _host.Engine.AddSource(source);
        var output = _host.AddOutput("vmb-face", "To remote", Fakes.J("{}"), tx);
        var input = _host.AddSource("vmb-face", "From remote", Fakes.J("{}"), rx);
        // every scalar plus the head: about 4 KB per frame, so the transmitter splits it over several datagrams
        var keys = Enumerable.Range(0, FaceType.ScalarCount).Select(i => FaceType.Key((FaceKey)i)).Append(FaceType.HeadKey).ToArray();
        _host.Engine.Routes.Apply(output.Id, source.Id, keys, ConflictResolution.ReplaceAll);

        var frame = new FaceFrame();
        bool ok = Pump(() =>
        {
            long now = Stopwatch.GetTimestamp();
            for (int i = 0; i < FaceType.ScalarCount; i++) source.Store.Working.Set((FaceKey)i, i / 200f, now);
            source.Store.Working.SetHead(new RigidTransform(new Vector3(0, 0.1f, 0), Quaternion.Identity), now);
            source.Store.Publish();
        }, () =>
        {
            input.Frames.Snapshot(frame);
            return frame.Count == FaceType.EntryCount;
        });
        Assert.True(ok, "no full frame arrived: receiver " + _host.Engine.FindReceiver(rx)!.Status.Message + " / input " + input.Status.Message
            + " / entries " + frame.Count);

        for (int i = 0; i < FaceType.ScalarCount; i++)
        {
            Assert.True(frame.TryGet((FaceKey)i, out float v));
            Assert.Equal(i / 200f, v);
        }
        Assert.True(frame.TryGetHead(out var head));
        Assert.Equal(0.1f, head.Position.Y);
        Assert.Equal(0, ((VrMocapBox.Adapters.Vmb.VmbFaceSource)input).MalformedCount);
    }

    [Fact]
    public void ReceiverCountsUnknownAddressesAndTransmitterReportsEntryConflicts()
    {
        var (rx, tx) = Wire("vmc");
        // a pose output and a raw output on one transmitter both send Hips: the transmitter reports the conflict
        var pose = Fakes.Pose("fake-pose", "Mocap", "Hips");
        var raw = new FakeSource<VmcRawFrame>("fake-raw", "RawSource", VmcRawType.Instance);
        _host.Engine.AddSource(pose);
        _host.Engine.AddSource(raw);
        var poseOut = _host.AddOutput("vmc-pose", "Pose", Fakes.J("{}"), tx);
        var rawOut = _host.AddOutput("vmc", "Raw", Fakes.J("{}"), tx);
        const string key = "/VMC/Ext/Bone/Pos|Hips";
        _host.Engine.Routes.Apply(poseOut.Id, pose.Id, Fakes.Poses("Hips"), ConflictResolution.ReplaceAll);
        _host.Engine.Routes.Apply(rawOut.Id, raw.Id, [new EntryKey(key)], ConflictResolution.ReplaceAll);

        var svc = new TransceiverService(_host);
        bool ok = Pump(() =>
        {
            long now = Stopwatch.GetTimestamp();
            pose.Store.Working.SetBone(HumanBone.Hips, RigidTransform.Identity, now);
            pose.Store.Publish();
            raw.Store.Working.Set(key, new OscMessage("/VMC/Ext/Bone/Pos", "Hips", 0f, 0f, 0f, 0f, 0f, 0f, 1f), now);
            raw.Store.Publish();
        }, () => svc.GetTransmitter(tx)!.Conflicts.Count > 0 && svc.GetReceiver(rx)!.UnknownMessageCount > 0);
        Assert.True(ok);
        var conflict = svc.GetTransmitter(tx)!.Conflicts[0];
        Assert.Equal(key, conflict.Key);
        Assert.Equal(["Pose", "Raw"], new[] { conflict.FirstOutputName, conflict.SecondOutputName }.Order());
        Assert.Contains("Pose", conflict.Text);
        // no input is attached to the receiver, so every message of the frames is unknown there
        Assert.Contains("/VMC/Ext/Bone/Pos", svc.GetReceiver(rx)!.UnknownAddresses);
    }
}
