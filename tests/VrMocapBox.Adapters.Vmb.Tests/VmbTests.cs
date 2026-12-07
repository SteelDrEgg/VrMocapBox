using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using VrMocapBox.Adapters.Vmb;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb.Tests;

internal static class T
{
    public static readonly JsonElement NoSettings = JsonDocument.Parse("{}").RootElement.Clone();

    public static VmbTrackerSource TrackerIn() { var s = new VmbTrackerSource("t-in", "t", NoSettings); s.Start(); return s; }
    public static VmbPoseSource PoseIn() { var s = new VmbPoseSource("p-in", "p", NoSettings); s.Start(); return s; }
    public static VmbTrackerOutput TrackerOut() => new("t-out", "t", NoSettings);
    public static VmbPoseOutput PoseOut() => new("p-out", "p", NoSettings);
    public static VmbFaceSource FaceIn() { var s = new VmbFaceSource("f-in", "f", NoSettings); s.Start(); return s; }
    public static VmbFaceOutput FaceOut() => new("f-out", "f", NoSettings);

    /// <summary>Feeds messages to the input as one packet.</summary>
    public static void Packet(IOscInput input, IEnumerable<OscMessage> messages, long now = 100)
    {
        foreach (var m in messages) input.HandleMessage(m, now);
        input.EndPacket(now);
    }

    public static TrackerFrame Snapshot(VmbTrackerSource s) { var f = new TrackerFrame(); s.Frames.Snapshot(f); return f; }
    public static PoseFrame Snapshot(VmbPoseSource s) { var f = new PoseFrame(); s.Frames.Snapshot(f); return f; }
    public static FaceFrame Snapshot(VmbFaceSource s) { var f = new FaceFrame(); s.Frames.Snapshot(f); return f; }

    public static List<OscMessage> Encode(IOscOutput o, Frame f, long now = 0)
    {
        var sink = new CollectingOscSink(now);
        o.Encode(f, sink);
        return sink.Messages.ToList();
    }

    public static OscMessage Pos(string serial, int state = 0, int extra = 0)
    {
        var args = new List<object> { serial, 1f, 2f, 3f, 0f, 0f, 0f, 1f, state };
        for (int i = 0; i < extra; i++) args.Add(0f);
        return new OscMessage(VmbAddresses.TrackerPos, args.ToArray());
    }

    public static OscMessage End(string address, int n = 0) => new(address, n);

    public static RigidTransform Rt(float x, float y, float z, float qy = 0.5f)
        => new(new Vector3(x, y, z), Quaternion.Normalize(new Quaternion(0, qy, 0, 1)));
}

public class VmbTrackerTests
{
    [Fact]
    public void RoundTripWithAndWithoutVelocity()
    {
        var f = new TrackerFrame();
        f.SetInfo("HMD-1", DeviceClass.Hmd, "Headset");
        f.SetPose("HMD-1", new TrackedPose(new Vector3(1, 2, 3), Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)),
            new Vector3(0.1f, 0.2f, 0.3f), new Vector3(4, 5, 6)), 10);
        f.SetInfo("TRK-2", DeviceClass.Tracker, null);
        f.SetPose("TRK-2", new TrackedPose(new Vector3(-1, 0, 5), Quaternion.Identity, state: TrackingState.Lost), 10);

        var msgs = T.Encode(T.TrackerOut(), f);
        Assert.Contains(msgs, m => m.Address == VmbAddresses.TrackerPos && m.Count == 15);
        Assert.Contains(msgs, m => m.Address == VmbAddresses.TrackerPos && m.Count == 9);

        var src = T.TrackerIn();
        T.Packet(src, msgs);
        var got = T.Snapshot(src);

        Assert.Equal(0, src.MalformedCount);
        Assert.True(got.TryGet("HMD-1", out var hmd));
        Assert.Equal(new Vector3(1, 2, 3), hmd.Pose.Position);
        Assert.Equal(f.Serials.Count, got.Serials.Count);
        f.TryGet("HMD-1", out var expHmd);
        Assert.Equal(expHmd.Pose.Rotation, hmd.Pose.Rotation);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), hmd.Pose.Velocity);
        Assert.Equal(new Vector3(4, 5, 6), hmd.Pose.AngularVelocity);
        Assert.Equal(TrackingState.Ok, hmd.Pose.State);
        Assert.Equal(DeviceClass.Hmd, hmd.Class);
        Assert.Equal("Headset", hmd.DisplayName);

        Assert.True(got.TryGet("TRK-2", out var trk));
        Assert.Equal(new Vector3(-1, 0, 5), trk.Pose.Position);
        Assert.Null(trk.Pose.Velocity);
        Assert.Null(trk.Pose.AngularVelocity);
        Assert.Equal(TrackingState.Lost, trk.Pose.State);
        Assert.Equal(DeviceClass.Tracker, trk.Class);
        Assert.Null(trk.DisplayName);
    }

    [Fact]
    public void VelocityWithoutAngularVelocityIsSentAsZero()
    {
        var f = new TrackerFrame();
        f.SetPose("A", new TrackedPose(Vector3.Zero, Quaternion.Identity, new Vector3(1, 1, 1)), 5);
        var msgs = T.Encode(T.TrackerOut(), f);
        var pos = msgs.Single(m => m.Address == VmbAddresses.TrackerPos);
        Assert.Equal(15, pos.Count);
        Assert.Equal(0f, pos.GetFloat(12));
        Assert.Equal(0f, pos.GetFloat(14));
    }

    [Fact]
    public void InfoIsSentFirstImmediatelyThenAtMostOncePerSecond()
    {
        var f = new TrackerFrame();
        f.SetInfo("A", DeviceClass.Controller, "Left");
        f.SetPose("A", TrackedPose.Identity, 5);
        var o = T.TrackerOut();
        long s = Stopwatch.Frequency;

        int InfoCount(long now) => T.Encode(o, f, now).Count(m => m.Address == VmbAddresses.TrackerInfo);

        Assert.Equal(1, InfoCount(1000));
        Assert.Equal(0, InfoCount(1000 + s / 10));
        Assert.Equal(0, InfoCount(1000 + s - 1));
        Assert.Equal(1, InfoCount(1000 + s));
        Assert.Equal(0, InfoCount(1000 + s + s / 2));
        Assert.Equal(1, InfoCount(1000 + 2 * s));

        // a serial that appears later gets its own immediate Info
        f.SetPose("B", TrackedPose.Identity, 6);
        var msgs = T.Encode(o, f, 1000 + 2 * s + 10);
        var info = msgs.Single(m => m.Address == VmbAddresses.TrackerInfo);
        Assert.Equal("B", info.GetString(0));
        Assert.Equal("", info.GetString(2));
    }

    [Fact]
    public void InfoMessageLayout()
    {
        var f = new TrackerFrame();
        f.SetInfo("A", DeviceClass.Controller, "Left");
        f.SetPose("A", TrackedPose.Identity, 5);
        var info = T.Encode(T.TrackerOut(), f).Single(m => m.Address == VmbAddresses.TrackerInfo);
        Assert.Equal("sis", info.TypeTags);
        Assert.Equal((int)DeviceClass.Controller, info.GetInt(1));
        Assert.Equal("Left", info.GetString(2));
    }

    [Fact]
    public void DevicesWithoutPoseAreNotSent()
    {
        var f = new TrackerFrame();
        f.SetInfo("ghost", DeviceClass.Tracker, null);
        Assert.Empty(T.Encode(T.TrackerOut(), f));
    }

    [Fact]
    public void FrameNumberIncrementsAndEndIsOnlySentWithEntries()
    {
        var f = new TrackerFrame();
        var o = T.TrackerOut();
        o.Start();
        Assert.Empty(T.Encode(o, f)); // nothing to send: no End either

        f.SetPose("A", TrackedPose.Identity, 5);
        var seq = new List<int>();
        for (int i = 0; i < 3; i++)
        {
            var msgs = T.Encode(o, f);
            Assert.Equal(VmbAddresses.TrackerEnd, msgs[^1].Address);
            seq.Add(msgs[^1].GetInt(0));
        }
        Assert.Equal(new[] { seq[0], seq[0] + 1, seq[0] + 2 }, seq);
    }

    [Fact]
    public void OutputRejectsWrongFrameType()
    {
        Assert.Throws<ArgumentException>(() => T.Encode(T.TrackerOut(), new PoseFrame()));
    }

    [Fact]
    public void PublishesOnlyOnEnd()
    {
        var src = T.TrackerIn();
        var v0 = src.Frames.EntriesVersion;
        T.Packet(src, [T.Pos("A")]);
        Assert.Empty(src.Frames.Entries);
        Assert.Equal(0, T.Snapshot(src).Count);

        T.Packet(src, [T.Pos("B"), T.End(VmbAddresses.TrackerEnd)]);
        var snap = T.Snapshot(src);
        Assert.Equal(2, snap.Count); // A (received earlier) and B appear together
        Assert.NotEqual(v0, src.Frames.EntriesVersion);
        Assert.Equal(2, src.Frames.Entries.Count);
    }

    [Fact]
    public void FrameSplitOverPacketsTakesEffectTogether()
    {
        var src = T.TrackerIn();
        T.Packet(src, [T.Pos("A")]);
        T.Packet(src, [T.Pos("B")]);
        Assert.Equal(0, T.Snapshot(src).Count);
        T.Packet(src, [T.End(VmbAddresses.TrackerEnd, 7)]);
        Assert.Equal(2, T.Snapshot(src).Count);
    }

    [Fact]
    public void EntryTimestampIsTheReceiveTime()
    {
        var src = T.TrackerIn();
        T.Packet(src, [T.Pos("A"), T.End(VmbAddresses.TrackerEnd)], now: 12345);
        Assert.Equal(12345, T.Snapshot(src).TimestampOf(new EntryKey("A")));
    }

    [Fact]
    public void InfoBeforePosIsKept()
    {
        var src = T.TrackerIn();
        T.Packet(src, [new OscMessage(VmbAddresses.TrackerInfo, "A", (int)DeviceClass.Hmd, "Head"), T.Pos("A"), T.End(VmbAddresses.TrackerEnd)]);
        Assert.True(T.Snapshot(src).TryGet("A", out var e));
        Assert.Equal(DeviceClass.Hmd, e.Class);
        Assert.Equal("Head", e.DisplayName);
        Assert.Contains("Head", src.Frames.Entries.Single().Label);
    }

    [Fact]
    public void MalformedMessagesAreCounted()
    {
        var src = T.TrackerIn();
        var bad = new[]
        {
            T.Pos("A", extra: 1),                                   // 10 args
            new OscMessage(VmbAddresses.TrackerPos, "A", 1f, 2f),   // too short
            new OscMessage(VmbAddresses.TrackerPos, 5, 1f, 2f, 3f, 0f, 0f, 0f, 1f, 0), // serial not a string
            T.Pos("A", state: 9),                                   // unknown state
            new OscMessage(VmbAddresses.TrackerPos, "A", float.NaN, 2f, 3f, 0f, 0f, 0f, 1f, 0),
            new OscMessage(VmbAddresses.TrackerInfo, "A", 1),       // too short
            new OscMessage(VmbAddresses.TrackerInfo, "A", 99, "x"), // unknown device class
            new OscMessage(VmbAddresses.TrackerEnd),                // no frame number
            new OscMessage(VmbAddresses.Hello),                     // no version
        };
        foreach (var m in bad) Assert.True(src.HandleMessage(m, 1)); // recognised, so never "unknown"
        Assert.Equal(bad.Length, src.MalformedCount);
        src.EndPacket(1);
        Assert.Equal(0, T.Snapshot(src).Count);

        var st = src.Status;
        Assert.Equal(EndpointState.Running, st.State);
        Assert.NotNull(st.Message);
        Assert.Contains(bad.Length.ToString(), st.Message);
    }

    [Fact]
    public void UnrecognisedAddressesAreNotHandled()
    {
        var src = T.TrackerIn();
        Assert.False(src.HandleMessage(new OscMessage("/VMB/Pose/Root", 0f), 1)); // other type
        Assert.False(src.HandleMessage(new OscMessage(VmbAddresses.FaceVal, "JawOpen", 0.5f), 1)); // reserved
        Assert.False(src.HandleMessage(new OscMessage("/VMC/Ext/OK", 1), 1));
        Assert.True(src.HandleMessage(new OscMessage(VmbAddresses.Hello, "1"), 1));
    }

    [Fact]
    public void DeviceLimitIsCounted()
    {
        var src = T.TrackerIn();
        for (int i = 0; i < TrackerFrame.MaxDevices + 3; i++) src.HandleMessage(T.Pos("D" + i), 1);
        Assert.Equal(3, src.DroppedCount);
        Assert.Contains("3", src.Status.Message);
    }

    [Fact]
    public void StoppedSourceIgnoresDataButStillRecognisesAddresses()
    {
        var src = new VmbTrackerSource("s", "s", T.NoSettings);
        Assert.Equal(EndpointState.Stopped, src.Status.State);
        Assert.True(src.HandleMessage(T.Pos("A"), 1));
        src.HandleMessage(T.End(VmbAddresses.TrackerEnd), 1);
        Assert.Equal(0, T.Snapshot(src).Count);
        src.Start();
        Assert.Equal(EndpointState.Running, src.Status.State);
        src.Stop();
        Assert.Equal(EndpointState.Stopped, src.Status.State);
    }
}

public class VmbVersionTests
{
    [Fact]
    public void MismatchedVersionIsAnErrorAndDataIsIgnoredUntilARightHello()
    {
        var src = T.TrackerIn();

        // no Hello yet: parsed as usual
        T.Packet(src, [T.Pos("A"), T.End(VmbAddresses.TrackerEnd)]);
        Assert.Equal(1, T.Snapshot(src).Count);
        Assert.Equal(EndpointState.Running, src.Status.State);

        T.Packet(src, [new OscMessage(VmbAddresses.Hello, "2")]);
        var st = src.Status;
        Assert.Equal(EndpointState.Error, st.State);
        Assert.Contains("2", st.Message);
        Assert.Contains(VmbAddresses.Version, st.Message);

        T.Packet(src, [T.Pos("B"), T.End(VmbAddresses.TrackerEnd)]);
        Assert.Equal(1, T.Snapshot(src).Count); // B not parsed
        Assert.Equal(0, src.MalformedCount);

        T.Packet(src, [new OscMessage(VmbAddresses.Hello, VmbAddresses.Version)]);
        Assert.Equal(EndpointState.Running, src.Status.State);
        T.Packet(src, [T.Pos("B"), T.End(VmbAddresses.TrackerEnd)]);
        Assert.Equal(2, T.Snapshot(src).Count);
    }

    [Fact]
    public void PoseSourceChecksTheVersionToo()
    {
        var src = T.PoseIn();
        T.Packet(src, [new OscMessage(VmbAddresses.Hello, "0")]);
        Assert.Equal(EndpointState.Error, src.Status.State);
        T.Packet(src, [new OscMessage(VmbAddresses.PoseRoot, 0f, 0f, 0f, 0f, 0f, 0f, 1f), T.End(VmbAddresses.PoseEnd)]);
        Assert.Equal(0, T.Snapshot(src).Count);
    }

    [Fact]
    public void RestartForgetsAMismatch()
    {
        var src = T.TrackerIn();
        T.Packet(src, [new OscMessage(VmbAddresses.Hello, "9")]);
        Assert.Equal(EndpointState.Error, src.Status.State);
        src.Stop();
        src.Start();
        Assert.Equal(EndpointState.Running, src.Status.State);
    }

    [Fact]
    public void FramerSendsHelloFirstThenAtMostOncePerSecond()
    {
        var framer = new VmbFramer();
        long s = Stopwatch.Frequency;
        var sink = new CollectingOscSink(500);

        framer.EndFrame(sink);
        Assert.Single(sink.Messages);
        Assert.Equal(VmbAddresses.Hello, sink.Messages[0].Address);
        Assert.Equal(VmbAddresses.Version, sink.Messages[0].GetString(0));

        sink.NowTicks = 500 + s / 2;
        framer.EndFrame(sink);
        Assert.Single(sink.Messages);

        sink.NowTicks = 500 + s;
        framer.EndFrame(sink);
        Assert.Equal(2, sink.Messages.Count);

        sink.NowTicks = 500 + s + 1;
        framer.EndFrame(sink);
        Assert.Equal(2, sink.Messages.Count);

        sink.NowTicks = 500 + 2 * s + 5;
        framer.EndFrame(sink);
        Assert.Equal(3, sink.Messages.Count);
    }

    [Fact]
    public void FramerHelloAtTickZeroIsStillSentOnce()
    {
        var framer = new VmbFramer();
        var sink = new CollectingOscSink(0);
        framer.EndFrame(sink);
        framer.EndFrame(sink);
        Assert.Single(sink.Messages);
    }
}

public class VmbPoseTests
{
    [Fact]
    public void RoundTrip()
    {
        var f = new PoseFrame();
        f.SetRoot(T.Rt(1, 0, 2), 7);
        f.SetBone(HumanBone.Hips, T.Rt(0, 1, 0, 0.1f), 7);
        f.SetBone(HumanBone.LeftHand, T.Rt(0.3f, 0, 0, 0.7f), 7);
        f.SetBone(HumanBone.UpperChest, RigidTransform.Identity, 7);

        var msgs = T.Encode(T.PoseOut(), f);
        Assert.Equal(VmbAddresses.PoseRoot, msgs[0].Address);
        Assert.Equal("fffffff", msgs[0].TypeTags);
        Assert.Equal(3, msgs.Count(m => m.Address == VmbAddresses.PoseBone));
        Assert.Equal("sfffffff", msgs.First(m => m.Address == VmbAddresses.PoseBone).TypeTags);
        Assert.Equal(VmbAddresses.PoseEnd, msgs[^1].Address);

        var src = T.PoseIn();
        T.Packet(src, msgs);
        var got = T.Snapshot(src);
        Assert.Equal(4, got.Count);
        Assert.True(got.TryGetRoot(out var root));
        Assert.Equal(f.TryGetRoot(out var r0) ? r0 : default, root);
        foreach (var b in new[] { HumanBone.Hips, HumanBone.LeftHand, HumanBone.UpperChest })
        {
            Assert.True(got.TryGetBone(b, out var gb));
            f.TryGetBone(b, out var eb);
            Assert.Equal(eb, gb);
        }
        Assert.False(got.TryGetBone(HumanBone.Head, out _));
    }

    [Fact]
    public void BonesOfOtherSourcesAreNotSentWhenAbsent()
    {
        var f = new PoseFrame();
        f.SetBone(HumanBone.Head, RigidTransform.Identity, 3);
        var msgs = T.Encode(T.PoseOut(), f);
        Assert.Equal(2, msgs.Count); // Bone + End, no Root
        Assert.Equal("Head", msgs[0].GetString(0));
    }

    [Fact]
    public void PublishOnEndOnly()
    {
        var src = T.PoseIn();
        T.Packet(src, [new OscMessage(VmbAddresses.PoseRoot, 1f, 2f, 3f, 0f, 0f, 0f, 1f)]);
        Assert.Equal(0, T.Snapshot(src).Count);
        T.Packet(src, [T.End(VmbAddresses.PoseEnd)]);
        Assert.Equal(1, T.Snapshot(src).Count);
    }

    [Fact]
    public void UnknownBonesAreDroppedAndCountedNotMalformed()
    {
        var src = T.PoseIn();
        var args = new object[] { "Tail", 0f, 0f, 0f, 0f, 0f, 0f, 1f };
        Assert.True(src.HandleMessage(new OscMessage(VmbAddresses.PoseBone, args), 1));
        args[0] = "Root"; // "Root" is not a bone
        Assert.True(src.HandleMessage(new OscMessage(VmbAddresses.PoseBone, args), 1));
        Assert.Equal(2, src.DroppedCount);
        Assert.Equal(0, src.MalformedCount);
        Assert.Contains("2", src.Status.Message);
    }

    [Fact]
    public void MalformedMessagesAreCounted()
    {
        var src = T.PoseIn();
        var bad = new[]
        {
            new OscMessage(VmbAddresses.PoseRoot, 0f, 0f, 0f, 0f, 0f, 0f),             // 6 args
            new OscMessage(VmbAddresses.PoseRoot, 0f, 0f, 0f, 0f, 0f, 0f, 1f, 0f),     // 8 args
            new OscMessage(VmbAddresses.PoseBone, "Hips", 0f, 0f, 0f, 0f, 0f, 0f),     // 7 args
            new OscMessage(VmbAddresses.PoseBone, 3, 0f, 0f, 0f, 0f, 0f, 0f, 1f),      // name not a string
            new OscMessage(VmbAddresses.PoseBone, "Hips", 0f, 0f, 0f, 0f, 0f, 0f, float.PositiveInfinity),
            new OscMessage(VmbAddresses.PoseEnd, "x"),
        };
        foreach (var m in bad) Assert.True(src.HandleMessage(m, 1));
        Assert.Equal(bad.Length, src.MalformedCount);
        T.Packet(src, [T.End(VmbAddresses.PoseEnd)]);
        Assert.Equal(0, T.Snapshot(src).Count);
    }

    [Fact]
    public void DoesNotHandleTrackerAddresses()
    {
        var src = T.PoseIn();
        Assert.False(src.HandleMessage(T.Pos("A"), 1));
        Assert.False(src.HandleMessage(new OscMessage(VmbAddresses.FaceHead, 0f), 1));
    }

    [Fact]
    public void TwoInputsOnOnePortEachTakeTheirOwnMessages()
    {
        var tr = T.TrackerIn();
        var po = T.PoseIn();
        var packet = new List<OscMessage>
        {
            new(VmbAddresses.Hello, "1"),
            T.Pos("A"), T.End(VmbAddresses.TrackerEnd),
            new(VmbAddresses.PoseRoot, 0f, 0f, 0f, 0f, 0f, 0f, 1f), T.End(VmbAddresses.PoseEnd),
        };
        foreach (var input in new IOscInput[] { tr, po })
        {
            foreach (var m in packet) input.HandleMessage(m, 5);
            input.EndPacket(5);
        }
        Assert.Equal(1, T.Snapshot(tr).Count);
        Assert.Equal(1, T.Snapshot(po).Count);
    }
}

public class VmbFaceTests
{
    [Fact]
    public void RoundTripSendsOnlyPresentEntries()
    {
        var f = new FaceFrame();
        f.Set(FaceKey.JawOpen, 0.75f, 10);
        f.Set(FaceKey.MouthCornerPullLeft, 0.25f, 10);
        f.Set(FaceKey.EyeLeftX, -0.5f, 10);
        f.Set(FaceKey.PupilDiameterRight, 4.5f, 10);
        f.SetHead(T.Rt(0.1f, 0.2f, 0.3f), 10);

        var o = T.FaceOut();
        o.Start();
        var msgs = T.Encode(o, f);
        Assert.Equal(4, msgs.Count(m => m.Address == VmbAddresses.FaceVal));
        Assert.Single(msgs, m => m.Address == VmbAddresses.FaceHead);
        Assert.Equal(VmbAddresses.FaceEnd, msgs[^1].Address);
        Assert.Equal(5, o.Status.EntryCount);

        var src = T.FaceIn();
        T.Packet(src, msgs);
        var got = T.Snapshot(src);
        Assert.Equal(0, src.MalformedCount);
        Assert.Equal(5, got.Count);
        Assert.True(got.TryGet(FaceKey.JawOpen, out float jaw));
        Assert.Equal(0.75f, jaw);
        Assert.True(got.TryGet(FaceKey.MouthCornerPullLeft, out float pull));
        Assert.Equal(0.25f, pull);
        Assert.True(got.TryGet(FaceKey.EyeLeftX, out float gaze));
        Assert.Equal(-0.5f, gaze);
        Assert.True(got.TryGet(FaceKey.PupilDiameterRight, out float mm));
        Assert.Equal(4.5f, mm);
        Assert.False(got.TryGet(FaceKey.JawLeft, out _));
        Assert.True(got.TryGetHead(out var head));
        f.TryGetHead(out var expHead);
        Assert.Equal(expHead.Position, head.Position);
        Assert.Equal(expHead.Rotation, head.Rotation);
    }

    [Fact]
    public void EmptyFrameSendsNothing()
    {
        Assert.Empty(T.Encode(T.FaceOut(), new FaceFrame()));
    }

    [Fact]
    public void FrameNumbersIncrementAndResetOnStart()
    {
        var f = new FaceFrame();
        f.Set(FaceKey.JawOpen, 1, 1);
        var o = T.FaceOut();
        o.Start();
        int End() => T.Encode(o, f).Single(m => m.Address == VmbAddresses.FaceEnd).GetInt(0);
        Assert.Equal(0, End());
        Assert.Equal(1, End());
        o.Start();
        Assert.Equal(0, End());
    }

    [Fact]
    public void PublishesOnlyOnEnd()
    {
        var src = T.FaceIn();
        T.Packet(src, [new OscMessage(VmbAddresses.FaceVal, "JawOpen", 0.5f)]);
        Assert.Equal(0, T.Snapshot(src).Count);
        T.Packet(src, [T.End(VmbAddresses.FaceEnd)]);
        Assert.True(T.Snapshot(src).TryGet(FaceKey.JawOpen, out float v));
        Assert.Equal(0.5f, v);
    }

    [Fact]
    public void UnknownNamesAreDroppedAndBadArgumentsAreMalformed()
    {
        var src = T.FaceIn();
        T.Packet(src,
        [
            new OscMessage(VmbAddresses.FaceVal, "NotAFaceKey", 0.5f),
            new OscMessage(VmbAddresses.FaceVal, "Head", 0.5f),
            new OscMessage(VmbAddresses.FaceVal, "JawOpen"),
            new OscMessage(VmbAddresses.FaceVal, "JawOpen", float.NaN),
            new OscMessage(VmbAddresses.FaceVal, 1f, 0.5f),
            new OscMessage(VmbAddresses.FaceHead, 0f, 0f, 0f),
            new OscMessage(VmbAddresses.FaceEnd, "x"),
            T.End(VmbAddresses.FaceEnd),
        ]);
        Assert.Equal(2, src.DroppedCount);
        Assert.Equal(5, src.MalformedCount);
        Assert.Equal(0, T.Snapshot(src).Count);
        Assert.Contains("2", src.Status.Message);
    }

    [Fact]
    public void FaceInputIgnoresOtherTypesAndOtherInputsIgnoreFace()
    {
        var face = T.FaceIn();
        Assert.False(face.HandleMessage(T.End(VmbAddresses.PoseEnd), 1));
        Assert.False(face.HandleMessage(T.Pos("A"), 1));
        Assert.True(face.HandleMessage(T.End(VmbAddresses.FaceEnd), 1));
        Assert.False(T.PoseIn().HandleMessage(new OscMessage(VmbAddresses.FaceVal, "JawOpen", 0.5f), 1));
        Assert.False(T.TrackerIn().HandleMessage(T.End(VmbAddresses.FaceEnd), 1));
    }

    [Fact]
    public void AFullFrameRoundTripsEveryScalar()
    {
        var f = new FaceFrame();
        for (int i = 0; i < FaceType.ScalarCount; i++) f.Set((FaceKey)i, i / 100f, 1);
        var src = T.FaceIn();
        T.Packet(src, T.Encode(T.FaceOut(), f));
        var got = T.Snapshot(src);
        Assert.Equal(FaceType.ScalarCount, got.Count);
        for (int i = 0; i < FaceType.ScalarCount; i++)
        {
            Assert.True(got.TryGet((FaceKey)i, out float v));
            Assert.Equal(i / 100f, v);
        }
    }
}

public class VmbRegistrationTests
{
    [Fact]
    public void RegistersProtocolAndSixFactories()
    {
        var reg = new AdapterRegistry();
        VmbAdapters.Register(reg);

        var p = Assert.Single(reg.Protocols);
        Assert.Equal("vmb", p.Id);
        Assert.Equal(39590, p.DefaultReceivePort);
        Assert.Equal(39590, p.DefaultTransmitPort);
        Assert.False(string.IsNullOrEmpty(p.Label));

        Assert.Equal(6, reg.Factories.Count);
        foreach (var (kind, type) in new (string, DataType)[] { ("vmb-tracker", TrackerType.Instance), ("vmb-pose", PoseType.Instance), ("vmb-face", FaceType.Instance) })
        {
            foreach (bool isSource in new[] { true, false })
            {
                var f = reg.Find(kind, isSource);
                Assert.NotNull(f);
                Assert.Same(type, f!.DataType);
                Assert.Equal("vmb", f.ProtocolId);
                Assert.Empty(f.Fields);
                Assert.False(string.IsNullOrEmpty(f.KindLabel));
                Assert.False(string.IsNullOrEmpty(f.ShortLabel));
                Assert.False(string.IsNullOrEmpty(f.DefaultName));
                Assert.DoesNotContain("vmb.", f.KindLabel + f.ShortLabel + f.DefaultName); // locale keys resolved
            }
        }
    }

    [Fact]
    public void FactoriesCreateEndpointsOfTheRightKindAndType()
    {
        var reg = new AdapterRegistry();
        VmbAdapters.Register(reg);
        foreach (var kind in new[] { "vmb-tracker", "vmb-pose", "vmb-face" })
        {
            var src = reg.Find(kind, true)!.CreateSource("s1", "S", T.NoSettings);
            Assert.Equal(kind, src.Kind);
            Assert.Equal("vmb", src.ProtocolId);
            Assert.IsAssignableFrom<IOscInput>(src);
            Assert.Equal(reg.Find(kind, true)!.DataType, src.Frames.Type);
            Assert.Equal("{}", src.GetSettings().GetRawText());

            var o = reg.Find(kind, false)!.CreateOutput("o1", "O", T.NoSettings);
            Assert.Equal(kind, o.Kind);
            Assert.Equal("vmb", o.ProtocolId);
            Assert.IsAssignableFrom<IOscOutput>(o);
            Assert.Same(reg.Find(kind, false)!.DataType, o.InputType);
            Assert.Equal("{}", o.GetSettings().GetRawText());
            src.Dispose();
            o.Dispose();
        }
    }

    [Fact]
    public void WrongSideCreateThrows()
    {
        var reg = new AdapterRegistry();
        VmbAdapters.Register(reg);
        Assert.Throws<NotSupportedException>(() => reg.Find("vmb-pose", true)!.CreateOutput("o", "o", T.NoSettings));
        Assert.Throws<NotSupportedException>(() => reg.Find("vmb-pose", false)!.CreateSource("s", "s", T.NoSettings));
    }

    [Fact]
    public void ProtocolCreatesTransceiversWithAFramer()
    {
        var reg = new AdapterRegistry();
        VmbAdapters.Register(reg);
        var p = reg.FindProtocol("vmb")!;
        using var tx = p.CreateTransmitter("vmb-tx-1", new TransmitterSettings("x", "127.0.0.1", 39590, 60));
        Assert.Equal("vmb", tx.ProtocolId);
        using var rx = p.CreateReceiver("vmb-rx-1", new ReceiverSettings("y", 0, true));
        Assert.Equal("vmb", rx.ProtocolId);
    }

    [Fact]
    public void OutputStatusReportsEntriesAndRate()
    {
        var o = T.TrackerOut();
        Assert.Equal(EndpointState.Stopped, o.Status.State);
        o.Start();
        var f = new TrackerFrame();
        f.SetPose("A", TrackedPose.Identity, 1);
        f.SetPose("B", TrackedPose.Identity, 1);
        T.Encode(o, f);
        var st = o.Status;
        Assert.Equal(EndpointState.Running, st.State);
        Assert.Equal(2, st.EntryCount);
        o.Stop();
        Assert.Equal(EndpointState.Stopped, o.Status.State);
    }

    [Fact]
    public void ThroughTheTransmitterFramerHelloComesAfterTheData()
    {
        // The framer is applied after the outputs (here emulated): Hello must be the last message.
        var f = new PoseFrame();
        f.SetRoot(RigidTransform.Identity, 1);
        var sink = new CollectingOscSink(1);
        T.PoseOut().Encode(f, sink);
        new VmbFramer().EndFrame(sink);
        Assert.Equal(VmbAddresses.Hello, sink.Messages[^1].Address);
    }
}
