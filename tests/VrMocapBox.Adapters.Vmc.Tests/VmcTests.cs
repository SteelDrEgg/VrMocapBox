using System.Diagnostics;
using System.Numerics;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc.Tests;

public class VmcTests
{
    private static OscMessage PoseMsg(string address, string name, float px = 1, float py = 2, float pz = 3, float qx = 0, float qy = 0, float qz = 0, float qw = 1)
        => new(address, name, px, py, pz, qx, qy, qz, qw);

    private static void Packet(IOscInput input, long now, params OscMessage[] messages)
    {
        foreach (var m in messages) input.HandleMessage(m, now);
        input.EndPacket(now);
    }

    private static T Snap<T>(ISource s) where T : Frame
    {
        var f = (T)s.Frames.Type.CreateFrame();
        s.Frames.Snapshot(f);
        return f;
    }

    // ---- pose input ----

    [Fact]
    public void PoseInput_decodes_root_and_bones()
    {
        var src = new VmcPoseInput("p", "p");
        src.Start();
        Packet(src, 100,
            PoseMsg(VmcAddresses.RootPos, "root", 1, 2, 3),
            PoseMsg(VmcAddresses.BonePos, "Hips", 0, 0, 0, 0, 0.7071f, 0, 0.7071f));
        var f = Snap<PoseFrame>(src);
        Assert.True(f.TryGetRoot(out var root));
        Assert.Equal(new Vector3(1, 2, 3), root.Position);
        Assert.True(f.TryGetBone(HumanBone.Hips, out var hips));
        Assert.Equal(0.7071f, hips.Rotation.Y, 3);
        Assert.Equal(100, f.BoneTimestamp(HumanBone.Hips));
        Assert.Equal(2, src.Frames.Entries.Count);
    }

    [Fact]
    public void PoseInput_ignores_extra_root_arguments()
    {
        var src = new VmcPoseInput("p", "p");
        Packet(src, 5, new OscMessage(VmcAddresses.RootPos, "root", 1f, 2f, 3f, 0f, 0f, 0f, 1f, 1f, 1f, 1f, 0f, 0f, 0f));
        Assert.True(Snap<PoseFrame>(src).TryGetRoot(out var r));
        Assert.Equal(new Vector3(1, 2, 3), r.Position);
    }

    [Fact]
    public void PoseInput_unknown_bone_is_dropped_and_reported()
    {
        var src = new VmcPoseInput("p", "p");
        src.Start();
        Assert.True(src.HandleMessage(PoseMsg(VmcAddresses.BonePos, "Tail"), 1));
        Assert.True(src.HandleMessage(PoseMsg(VmcAddresses.BonePos, "Wing"), 1));
        src.EndPacket(1);
        Assert.Equal(0, Snap<PoseFrame>(src).Count);
        Assert.Equal(2, src.UnknownBoneCount);
        Assert.Contains("2", src.Status.Message);
    }

    [Fact]
    public void PoseInput_malformed_is_recognised_and_counted()
    {
        var src = new VmcPoseInput("p", "p");
        src.Start();
        Assert.True(src.HandleMessage(new OscMessage(VmcAddresses.BonePos, "Hips", 1f), 1));
        Assert.True(src.HandleMessage(new OscMessage(VmcAddresses.BonePos, 1f, 2f, 3f, 0f, 0f, 0f, 1f, 1f), 1));
        Assert.True(src.HandleMessage(PoseMsg(VmcAddresses.RootPos, "root", float.NaN), 1));
        src.EndPacket(1);
        Assert.Equal(3, src.MalformedCount);
        Assert.Equal(0, Snap<PoseFrame>(src).Count);
        Assert.NotNull(src.Status.Message);
    }

    [Fact]
    public void PoseInput_does_not_recognise_other_addresses()
    {
        var src = new VmcPoseInput("p", "p");
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.BlendVal, "Joy", 1f), 1));
        Assert.False(src.HandleMessage(PoseMsg(VmcAddresses.HmdPos, "hmd"), 1));
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.Ok, 1), 1));
    }

    [Fact]
    public void Zero_quaternion_becomes_identity()
    {
        var src = new VmcPoseInput("p", "p");
        Packet(src, 1, PoseMsg(VmcAddresses.BonePos, "Head", 0, 0, 0, 0, 0, 0, 0));
        Assert.True(Snap<PoseFrame>(src).TryGetBone(HumanBone.Head, out var t));
        Assert.Equal(Quaternion.Identity, t.Rotation);
    }

    [Fact]
    public void Input_publishes_once_per_packet_and_only_when_changed()
    {
        var src = new VmcPoseInput("p", "p");
        int changes = 0;
        src.Frames.EntriesChanged += () => changes++;
        src.HandleMessage(PoseMsg(VmcAddresses.BonePos, "Hips"), 1);
        Assert.Equal(0, Snap<PoseFrame>(src).Count); // not published yet
        src.HandleMessage(PoseMsg(VmcAddresses.BonePos, "Spine"), 1);
        src.EndPacket(1);
        Assert.Equal(2, Snap<PoseFrame>(src).Count);
        Assert.Equal(1, changes);
        src.HandleMessage(new OscMessage(VmcAddresses.BlendVal, "Joy", 1f), 2);
        src.EndPacket(2); // nothing changed: no publish needed
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Input_status_follows_start_stop_and_reports_packet_rate()
    {
        var src = new VmcPoseInput("p", "p");
        Assert.Equal(EndpointState.Stopped, src.Status.State);
        src.Start();
        Assert.Equal(EndpointState.Running, src.Status.State);
        Assert.Equal(SourceRateUnit.Packets, src.Status.RateUnit);
        var sw = Stopwatch.StartNew();
        int packets = 0;
        while (sw.ElapsedMilliseconds < 1100)
        {
            Packet(src, Stopwatch.GetTimestamp(), PoseMsg(VmcAddresses.BonePos, "Hips"));
            packets++;
            Thread.Sleep(10);
        }
        Assert.InRange(src.Status.RatePerSecond, 20, 110);
        src.Stop();
        Assert.Equal(EndpointState.Stopped, src.Status.State);
        Assert.Equal("{}", src.GetSettings().GetRawText());
    }

    [Fact]
    public void Packets_without_a_handled_message_do_not_count_for_the_rate()
    {
        var src = new VmcPoseInput("p", "p");
        src.Start();
        var end = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 11 / 10;
        while (Stopwatch.GetTimestamp() < end)
        {
            Packet(src, Stopwatch.GetTimestamp(), new OscMessage(VmcAddresses.BlendVal, "Joy", 1f));
            Thread.Sleep(5);
        }
        Assert.Equal(0, src.Status.RatePerSecond);
    }

    // ---- tracker input ----

    [Fact]
    public void TrackerInput_decodes_classes()
    {
        var src = new VmcTrackerInput("t", "t");
        Packet(src, 7,
            PoseMsg(VmcAddresses.HmdPos, "HMD", 0, 1.6f, 0),
            PoseMsg(VmcAddresses.ConPos, "LeftCon"),
            PoseMsg(VmcAddresses.TraPos, "Waist"));
        var f = Snap<TrackerFrame>(src);
        Assert.Equal(DeviceClass.Hmd, f.TryGet("HMD", out var h) ? h.Class : default);
        Assert.Equal(1.6f, h.Pose.Position.Y);
        Assert.True(f.TryGet("LeftCon", out var c)); Assert.Equal(DeviceClass.Controller, c.Class);
        Assert.True(f.TryGet("Waist", out var w)); Assert.Equal(DeviceClass.Tracker, w.Class);
        Assert.Equal(7, w.Timestamp);
        Assert.Null(w.Pose.Velocity);
        Assert.Equal(3, src.Frames.Entries.Count);
        Assert.Contains(src.Frames.Entries, e => e.Label.Contains("Waist") && e.Label.Contains("Tracker"));
    }

    [Fact]
    public void TrackerInput_local_variants_are_recognised_but_ignored()
    {
        var src = new VmcTrackerInput("t", "t");
        Assert.True(src.HandleMessage(PoseMsg(VmcAddresses.HmdPosLocal, "HMD"), 1));
        Assert.True(src.HandleMessage(PoseMsg(VmcAddresses.ConPosLocal, "C"), 1));
        Assert.True(src.HandleMessage(PoseMsg(VmcAddresses.TraPosLocal, "T"), 1));
        src.EndPacket(1);
        Assert.Equal(0, Snap<TrackerFrame>(src).Count);
        Assert.Equal(0, src.MalformedCount);
    }

    [Fact]
    public void TrackerInput_malformed_and_foreign_addresses()
    {
        var src = new VmcTrackerInput("t", "t");
        Assert.True(src.HandleMessage(new OscMessage(VmcAddresses.TraPos, "x", 1f), 1));
        Assert.Equal(1, src.MalformedCount);
        Assert.False(src.HandleMessage(PoseMsg(VmcAddresses.BonePos, "Hips"), 1));
        Assert.False(src.HandleMessage(PoseMsg("/VMB/Tra/Vel", "x"), 1));
    }

    [Fact]
    public void TrackerInput_device_limit_is_counted()
    {
        var src = new VmcTrackerInput("t", "t");
        src.Start();
        for (int i = 0; i < TrackerFrame.MaxDevices + 5; i++) src.HandleMessage(PoseMsg(VmcAddresses.TraPos, "d" + i), 1);
        src.EndPacket(1);
        Assert.Equal(TrackerFrame.MaxDevices, Snap<TrackerFrame>(src).Count);
        Assert.Equal(5, src.DroppedCount);
        Assert.NotNull(src.Status.Message);
    }

    // ---- raw input ----

    [Fact]
    public void RawInput_stores_messages_by_address_and_first_string()
    {
        var src = new VmcRawInput("r", "r");
        Packet(src, 9,
            new OscMessage(VmcAddresses.BlendVal, "Joy", 0.5f),
            new OscMessage(VmcAddresses.BlendVal, "Fun", 0.25f),
            new OscMessage("/some/where", 1, 2),
            PoseMsg(VmcAddresses.BonePos, "Hips"));
        var f = Snap<VmcRawFrame>(src);
        Assert.Equal(4, f.Count);
        Assert.True(f.TryGet("/VMC/Ext/Blend/Val|Joy", out var joy));
        Assert.Equal(0.5f, joy.Arguments[1]);
        Assert.True(f.TryGet("/some/where", out _));
        Assert.True(f.TryGet("/VMC/Ext/Bone/Pos|Hips", out _));
        Assert.Equal(9, f.TimestampOf(new EntryKey("/VMC/Ext/Blend/Val|Fun")));
    }

    [Fact]
    public void RawInput_keeps_the_latest_message_per_key()
    {
        var src = new VmcRawInput("r", "r");
        Packet(src, 1, new OscMessage(VmcAddresses.BlendVal, "Joy", 0.1f));
        Packet(src, 2, new OscMessage(VmcAddresses.BlendVal, "Joy", 0.9f));
        var f = Snap<VmcRawFrame>(src);
        Assert.Equal(1, f.Count);
        Assert.True(f.TryGet("/VMC/Ext/Blend/Val|Joy", out var m));
        Assert.Equal(0.9f, m.Arguments[1]);
        Assert.Equal(2, f.TimestampOf(new EntryKey("/VMC/Ext/Blend/Val|Joy")));
    }

    [Fact]
    public void RawInput_skips_control_messages()
    {
        var src = new VmcRawInput("r", "r");
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.Ok, 1), 1));
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.Time, 1f), 1));
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.BlendApply), 1));
        src.EndPacket(1);
        Assert.Equal(0, Snap<VmcRawFrame>(src).Count);
    }

    [Fact]
    public void RawInput_key_limit_drops_and_counts()
    {
        var src = new VmcRawInput("r", "r");
        src.Start();
        for (int i = 0; i < VmcRawFrame.MaxKeys + 3; i++) src.HandleMessage(new OscMessage("/a", "k" + i, 1f), 1);
        src.EndPacket(1);
        Assert.Equal(VmcRawFrame.MaxKeys, Snap<VmcRawFrame>(src).Count);
        Assert.Equal(3, src.DroppedCount);
        Assert.NotNull(src.Status.Message);
        // an existing key can still be updated
        Assert.True(src.HandleMessage(new OscMessage("/a", "k0", 2f), 2));
        Assert.Equal(3, src.DroppedCount);
    }

    [Fact]
    public void RawType_groups_and_labels()
    {
        var src = new VmcRawInput("r", "r");
        Packet(src, 1, new OscMessage(VmcAddresses.BlendVal, "Joy", 1f), new OscMessage("/x/y", 1));
        var e = src.Frames.Entries;
        var joy = e.Single(i => i.Key.Name == "/VMC/Ext/Blend/Val|Joy");
        Assert.Equal("Joy", joy.Label);
        Assert.Equal(["Blend/Val"], joy.GroupPath);
        var other = e.Single(i => i.Key.Name == "/x/y");
        Assert.Equal("/x/y", other.Label);
        Assert.Equal(["/x/y"], other.GroupPath);
        Assert.Equal("vmc-raw", VmcRawType.Instance.Id);
        Assert.False(VmcRawType.Instance.TryGetKey("", out _));
    }

    [Fact]
    public void RawFrame_copy_semantics()
    {
        var a = new VmcRawFrame();
        a.Set("/k|a", new OscMessage("/k", "a", 1f), 10);
        a.Set("/k|b", new OscMessage("/k", "b", 1f), 20);
        var b = new VmcRawFrame();
        Assert.False(b.CopyEntry(a, new EntryKey("/k|a"), 11)); // too old
        Assert.True(b.CopyEntry(a, new EntryKey("/k|b"), 11));
        Assert.Equal(1, b.Count);
        var c = new VmcRawFrame();
        c.CopyAllFrom(a);
        Assert.Equal(2, c.Count);
        Assert.Equal(a.StructureVersion, c.StructureVersion);
    }

    // ---- outputs ----

    [Fact]
    public void PoseOutput_encodes_root_and_bones()
    {
        var o = new VmcPoseOutput("o", "o");
        o.Start();
        var f = new PoseFrame();
        f.SetRoot(new RigidTransform(new Vector3(1, 2, 3), Quaternion.Identity), 1);
        f.SetBone(HumanBone.Head, new RigidTransform(new Vector3(0, 0.1f, 0), new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)), 1);
        var sink = new CollectingOscSink();
        o.Encode(f, sink);
        Assert.Equal(2, sink.Messages.Count);
        var root = sink.Messages[0];
        Assert.Equal(VmcAddresses.RootPos, root.Address);
        Assert.Equal("root", root.Arguments[0]);
        Assert.Equal(8, root.Count);
        Assert.Equal(3f, root.Arguments[3]);
        var head = sink.Messages[1];
        Assert.Equal(VmcAddresses.BonePos, head.Address);
        Assert.Equal("Head", head.Arguments[0]);
        Assert.Equal(0.9f, head.Arguments[7]);
        Assert.Equal(2, o.Status.EntryCount);
        Assert.Equal(EndpointState.Running, o.Status.State);
    }

    [Fact]
    public void PoseOutput_empty_frame_sends_nothing()
    {
        var o = new VmcPoseOutput("o", "o");
        o.Start();
        var sink = new CollectingOscSink();
        o.Encode(new PoseFrame(), sink);
        Assert.Empty(sink.Messages);
        Assert.Equal(0, o.Status.EntryCount);
    }

    [Fact]
    public void TrackerOutput_sends_only_ok_trackers_with_class_addresses()
    {
        var o = new VmcTrackerOutput("o", "o");
        o.Start();
        var f = new TrackerFrame();
        f.SetInfo("h", DeviceClass.Hmd, null); f.SetPose("h", new TrackedPose(new Vector3(0, 1.7f, 0), Quaternion.Identity), 1);
        f.SetInfo("c", DeviceClass.Controller, null); f.SetPose("c", TrackedPose.Identity, 1);
        f.SetInfo("t", DeviceClass.Tracker, null); f.SetPose("t", new TrackedPose(Vector3.One, Quaternion.Identity, new Vector3(1, 1, 1)), 1);
        f.SetInfo("r", DeviceClass.TrackingReference, null); f.SetPose("r", TrackedPose.Identity, 1);
        f.SetInfo("lost", DeviceClass.Tracker, null); f.SetPose("lost", new TrackedPose(Vector3.Zero, Quaternion.Identity, state: TrackingState.Lost), 1);
        var sink = new CollectingOscSink();
        o.Encode(f, sink);
        Assert.Equal([VmcAddresses.HmdPos, VmcAddresses.ConPos, VmcAddresses.TraPos, VmcAddresses.TraPos], sink.Messages.Select(m => m.Address));
        Assert.Equal(["h", "c", "t", "r"], sink.Messages.Select(m => (string)m.Arguments[0]));
        Assert.Equal(8, sink.Messages[0].Count);
        Assert.Equal(1.7f, sink.Messages[0].Arguments[2]);
        Assert.Equal(4, o.Status.EntryCount);
        Assert.DoesNotContain(sink.Messages, m => m.Address.StartsWith("/VMB"));
    }

    [Fact]
    public void RawOutput_forwards_messages_unchanged()
    {
        var o = new VmcRawOutput("o", "o");
        o.Start();
        var f = new VmcRawFrame();
        var m1 = new OscMessage(VmcAddresses.BlendVal, "Joy", 0.5f);
        var m2 = new OscMessage("/odd", 1, "x", 2.5f);
        f.Set(VmcRawType.KeyOf(m1), m1, 1);
        f.Set(VmcRawType.KeyOf(m2), m2, 1);
        var sink = new CollectingOscSink();
        o.Encode(f, sink);
        Assert.Same(m1, sink.Messages[0]);
        Assert.Same(m2, sink.Messages[1]);
        Assert.Equal(2, o.Status.EntryCount);
    }

    [Fact]
    public void Output_rate_is_measured_per_second_and_start_stop_change_state()
    {
        var o = new VmcPoseOutput("o", "o");
        Assert.Equal(EndpointState.Stopped, o.Status.State);
        o.Start();
        var f = new PoseFrame();
        var sink = new CollectingOscSink();
        var end = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 11 / 10;
        while (Stopwatch.GetTimestamp() < end) { o.Encode(f, sink); Thread.Sleep(10); }
        Assert.InRange(o.Status.FramesPerSecond, 20, 110);
        o.Stop();
        Assert.Equal(EndpointState.Stopped, o.Status.State);
        Assert.Equal("{}", o.GetSettings().GetRawText());
        Assert.Equal("vmc", ((IOutput)o).ProtocolId);
    }

    // ---- round trips ----

    [Fact]
    public void Raw_input_to_raw_output_round_trip_keeps_messages()
    {
        var src = new VmcRawInput("r", "r");
        var msgs = new[]
        {
            new OscMessage(VmcAddresses.BlendVal, "Joy", 0.5f),
            PoseMsg(VmcAddresses.BonePos, "Hips", 1, 2, 3, 0.1f, 0.2f, 0.3f, 0.9f),
            new OscMessage("/custom", 7, "s", 1.5f),
        };
        Packet(src, 1, msgs);
        var merged = new VmcRawFrame();
        src.Frames.Snapshot(merged);
        var sink = new CollectingOscSink();
        new VmcRawOutput("o", "o").Encode(merged, sink);
        Assert.Equal(msgs.Length, sink.Messages.Count);
        foreach (var m in msgs)
        {
            var got = sink.Messages.Single(x => x.Address == m.Address);
            Assert.Equal(m.Arguments, got.Arguments);
        }
    }

    [Fact]
    public void Pose_output_and_raw_input_use_the_same_keys()
    {
        var f = new PoseFrame();
        f.SetRoot(RigidTransform.Identity, 1);
        f.SetBone(HumanBone.Hips, RigidTransform.Identity, 1);
        var sink = new CollectingOscSink();
        new VmcPoseOutput("o", "o").Encode(f, sink);
        var keys = sink.Messages.Select(VmcRawType.KeyOf).ToArray();
        Assert.Equal(["/VMC/Ext/Root/Pos|root", "/VMC/Ext/Bone/Pos|Hips"], keys);

        var raw = new VmcRawInput("r", "r");
        Packet(raw, 1, sink.Messages.ToArray());
        Assert.Equal(keys.OrderBy(k => k), raw.Frames.Entries.Select(e => e.Key.Name).OrderBy(k => k));
    }

    [Fact]
    public void Pose_round_trip()
    {
        var f = new PoseFrame();
        var q = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f));
        f.SetBone(HumanBone.LeftHand, new RigidTransform(new Vector3(0.1f, 0.2f, 0.3f), q), 1);
        f.SetRoot(new RigidTransform(new Vector3(4, 5, 6), Quaternion.Identity), 1);
        var sink = new CollectingOscSink();
        new VmcPoseOutput("o", "o").Encode(f, sink);
        var src = new VmcPoseInput("p", "p");
        Packet(src, 2, sink.Messages.ToArray());
        var g = Snap<PoseFrame>(src);
        Assert.True(g.TryGetBone(HumanBone.LeftHand, out var t));
        Assert.Equal(q, t.Rotation);
        Assert.True(g.TryGetRoot(out var r));
        Assert.Equal(new Vector3(4, 5, 6), r.Position);
    }

    [Fact]
    public void Tracker_round_trip()
    {
        var f = new TrackerFrame();
        f.SetInfo("LeftCon", DeviceClass.Controller, null);
        f.SetPose("LeftCon", new TrackedPose(new Vector3(1, 2, 3), Quaternion.Identity), 1);
        var sink = new CollectingOscSink();
        new VmcTrackerOutput("o", "o").Encode(f, sink);
        var src = new VmcTrackerInput("t", "t");
        Packet(src, 2, sink.Messages.ToArray());
        Assert.True(Snap<TrackerFrame>(src).TryGet("LeftCon", out var e));
        Assert.Equal(DeviceClass.Controller, e.Class);
        Assert.Equal(new Vector3(1, 2, 3), e.Pose.Position);
    }

    // ---- framer ----

    [Fact]
    public void Framer_without_blend_sends_T_then_OK()
    {
        var framer = new VmcFramer(1000);
        var sink = new CollectingOscSink(1000 + Stopwatch.Frequency * 2);
        sink.Add("/x", ReadOnlySpan<OscArg>.Empty);
        framer.EndFrame(sink);
        Assert.Equal(["/x", VmcAddresses.Time, VmcAddresses.Ok], sink.Messages.Select(m => m.Address));
        Assert.Equal(2f, (float)sink.Messages[1].Arguments[0], 3);
        Assert.Equal(1, sink.Messages[2].Arguments[0]);
    }

    [Fact]
    public void Framer_with_blend_adds_apply_before_T_and_OK()
    {
        var framer = new VmcFramer();
        var sink = new CollectingOscSink(Stopwatch.GetTimestamp());
        sink.Add(new OscMessage(VmcAddresses.BlendVal, "Joy", 1f));
        framer.EndFrame(sink);
        Assert.Equal([VmcAddresses.BlendVal, VmcAddresses.BlendApply, VmcAddresses.Time, VmcAddresses.Ok], sink.Messages.Select(m => m.Address));
        Assert.Empty(sink.Messages[1].Arguments);
    }

    [Fact]
    public void Framer_time_never_negative()
    {
        var sink = new CollectingOscSink(0);
        new VmcFramer(500).EndFrame(sink);
        Assert.Equal(0f, (float)sink.Messages[0].Arguments[0]);
    }

    [Fact]
    public void Control_addresses()
    {
        Assert.Equal(new[] { VmcAddresses.Ok, VmcAddresses.Time, VmcAddresses.BlendApply }.Order(), VmcAddresses.Control.Order());
        Assert.DoesNotContain(VmcAddresses.BlendVal, VmcAddresses.Control);
    }

    // ---- registration ----

    [Fact]
    public void Register_adds_protocol_and_six_factories()
    {
        var reg = new AdapterRegistry();
        VmcAdapters.Register(reg);
        var proto = Assert.IsType<OscProtocol>(reg.FindProtocol("vmc"));
        Assert.Equal(39540, proto.DefaultReceivePort);
        Assert.Equal(39539, proto.DefaultTransmitPort);
        Assert.Equal(VmcAddresses.Control.Order(), proto.ControlAddresses.Order());
        Assert.Equal(6, reg.Factories.Count);

        (string Kind, DataType Type)[] kinds = [("vmc", VmcRawType.Instance), ("vmc-tracker", TrackerType.Instance), ("vmc-pose", PoseType.Instance)];
        foreach (var (kind, type) in kinds)
        {
            foreach (bool isSource in new[] { true, false })
            {
                var fac = reg.Find(kind, isSource);
                Assert.NotNull(fac);
                Assert.Same(type, fac!.DataType);
                Assert.Equal("vmc", fac.ProtocolId);
                Assert.Empty(fac.Fields);
                Assert.False(string.IsNullOrWhiteSpace(fac.KindLabel));
                Assert.False(string.IsNullOrWhiteSpace(fac.ShortLabel));
                Assert.False(string.IsNullOrWhiteSpace(fac.DefaultName));
                Assert.DoesNotContain("vmc.", fac.KindLabel + fac.ShortLabel + fac.DefaultName);
                if (isSource)
                {
                    var s = fac.CreateSource("id", "n", default);
                    Assert.Equal(kind, s.Kind);
                    Assert.Equal("vmc", s.ProtocolId);
                    Assert.Same(type, s.Frames.Type);
                    Assert.IsAssignableFrom<IOscInput>(s);
                    Assert.Throws<NotSupportedException>(() => fac.CreateOutput("id", "n", default));
                }
                else
                {
                    var o = fac.CreateOutput("id", "n", default);
                    Assert.Equal(kind, o.Kind);
                    Assert.Equal("vmc", o.ProtocolId);
                    Assert.Same(type, o.InputType);
                    Assert.IsAssignableFrom<IOscOutput>(o);
                    Assert.Throws<NotSupportedException>(() => fac.CreateSource("id", "n", default));
                }
            }
        }
    }

    [Fact]
    public void Protocol_has_a_label()
    {
        var reg = new AdapterRegistry();
        VmcAdapters.Register(reg);
        var proto = reg.FindProtocol("vmc")!;
        Assert.False(string.IsNullOrWhiteSpace(proto.Label));
    }

    [Fact]
    public void Locales_have_identical_keys()
    {
        static HashSet<string> Keys(string name)
        {
            using var s = typeof(VmcAdapters).Assembly.GetManifestResourceStream("Locales/" + name)!;
            using var doc = System.Text.Json.JsonDocument.Parse(s);
            return doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
        }
        Assert.Equal(Keys("zh-CN.json").Order(), Keys("en-US.json").Order());
    }
}
