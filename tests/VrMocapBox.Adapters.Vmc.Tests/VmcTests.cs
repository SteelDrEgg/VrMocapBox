using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text.Json;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmc.Tests;

internal static class T
{
    public static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    public static VmcSource Src(string json = "{\"port\":0}") => new("s", "s", Json(json));

    public static OscMessage Pose(string addr, string name, Vector3 p, Quaternion q)
        => new(addr, name, p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W);

    public static bool Wait(Func<bool> cond, int ms = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Thread.Sleep(5); }
        return cond();
    }

    public static int FreeUdpPort()
    {
        using var s = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.Client.LocalEndPoint!).Port;
    }

    public static List<OscMessage> ParseAll(IEnumerable<byte[]> datagrams)
    {
        var l = new List<OscMessage>();
        foreach (var d in datagrams) Assert.True(OscParser.Parse(d, l.Add));
        return l;
    }
}

public class VmcSourceDecodeTests
{
    [Fact]
    public void Decodes_all_message_types()
    {
        using var s = T.Src();
        var q = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);
        s.Decode(T.Pose(VmcAddresses.RootPos, "root", new(1, 2, 3), q));
        s.Decode(T.Pose(VmcAddresses.BonePos, "LeftHand", new(4, 5, 6), q));
        s.Decode(new OscMessage(VmcAddresses.BlendVal, "Joy", 0.5f));
        s.Decode(T.Pose(VmcAddresses.HmdPos, "HMD", new(0, 1.6f, 0), q));
        s.Decode(T.Pose(VmcAddresses.ConPos, "CTRL-L", new(1, 1, 1), q));
        s.Decode(T.Pose(VmcAddresses.TraPos, "TRK-1", new(2, 2, 2), q));
        s.Decode(new OscMessage(VmcAddresses.Ok, 1));
        s.Decode(new OscMessage(VmcAddresses.Time, 1.5f));
        s.Decode(new OscMessage(VmcAddresses.BlendApply));

        Assert.Equal(6, s.Store.Channels.Count);
        Assert.True(s.Store.TryReadPose(ChannelPath.Root, out var root, out _));
        Assert.Equal(new Vector3(1, 2, 3), root.Position);
        Assert.Equal(q, root.Rotation);
        Assert.True(s.Store.TryReadBone(ChannelPath.Body("LeftHand"), out var bone, out _));
        Assert.Equal(new Vector3(4, 5, 6), bone.Position);
        Assert.True(s.Store.TryReadScalar(ChannelPath.Face("Joy"), out var f, out _));
        Assert.Equal(0.5f, f);

        s.Store.TryGetDescriptor(ChannelPath.Device("HMD"), out var hmd);
        Assert.Equal(DeviceClass.Hmd, hmd.Metadata.DeviceClass);
        Assert.Equal("HMD", hmd.Metadata.Serial);
        Assert.Equal("HMD", hmd.Metadata.DisplayName);
        s.Store.TryGetDescriptor(ChannelPath.Device("CTRL-L"), out var con);
        Assert.Equal(DeviceClass.Controller, con.Metadata.DeviceClass);
        s.Store.TryGetDescriptor(ChannelPath.Device("TRK-1"), out var tra);
        Assert.Equal(DeviceClass.Tracker, tra.Metadata.DeviceClass);
        Assert.Equal(0, s.Status.UnknownAddressCount);
    }

    [Fact]
    public void Unknown_addresses_counted_local_ignored()
    {
        using var s = T.Src();
        s.Decode(new OscMessage("/foo/bar", 1));
        s.Decode(new OscMessage("/foo/bar", 2));
        s.Decode(new OscMessage("/other"));
        s.Decode(T.Pose("/VMC/Ext/Hmd/Pos/Local", "HMD", default, Quaternion.Identity));
        s.Decode(T.Pose("/VMC/Ext/Bone/Pos/Local", "Hips", default, Quaternion.Identity));
        Assert.Equal(3, s.Status.UnknownAddressCount);
        Assert.Equal(new[] { "/foo/bar", "/other" }, s.UnknownAddresses.OrderBy(x => x).ToArray());
        Assert.Empty(s.Store.Channels);
    }

    [Fact]
    public void Unknown_address_set_is_capped()
    {
        using var s = T.Src();
        for (int i = 0; i < 500; i++) s.Decode(new OscMessage("/x/" + i));
        Assert.Equal(500, s.Status.UnknownAddressCount);
        Assert.True(s.UnknownAddresses.Count <= 32);
    }

    [Fact]
    public void Velocity_patch_does_not_refresh_pose_timestamp()
    {
        using var s = T.Src();
        s.Decode(T.Pose(VmcAddresses.TraPos, "T1", new(1, 0, 0), Quaternion.Identity));
        s.Store.TryReadPose(ChannelPath.Device("T1"), out _, out var ts0);
        Thread.Sleep(20);
        s.Decode(new OscMessage(VmcAddresses.TraVel, "T1", 1f, 2f, 3f, 4f, 5f, 6f));
        s.Store.TryReadPose(ChannelPath.Device("T1"), out var p, out var ts1);
        Assert.Equal(ts0, ts1);
        Assert.Equal(new Vector3(1, 2, 3), p.Velocity);
    }

    [Fact]
    public void Distinct_channels_are_capped()
    {
        using var s = T.Src();
        for (int i = 0; i < VmcSource.MaxChannels + 50; i++)
            s.Decode(T.Pose(VmcAddresses.BonePos, "B" + i, Vector3.Zero, Quaternion.Identity));
        Assert.Equal(VmcSource.MaxChannels, s.Store.Channels.Count);
        Assert.Equal(50, s.DroppedChannelCount);
    }

    [Fact]
    public void Velocity_after_pose_updates_pose()
    {
        using var s = T.Src();
        s.Decode(T.Pose(VmcAddresses.TraPos, "T1", new(1, 0, 0), Quaternion.Identity));
        s.Store.TryReadPose(ChannelPath.Device("T1"), out var p0, out _);
        Assert.Null(p0.Velocity);
        s.Decode(new OscMessage(VmcAddresses.TraVel, "T1", 1f, 2f, 3f, 4f, 5f, 6f));
        s.Store.TryReadPose(ChannelPath.Device("T1"), out var p, out _);
        Assert.Equal(new Vector3(1, 2, 3), p.Velocity);
        Assert.Equal(new Vector3(4, 5, 6), p.AngularVelocity);
        Assert.Equal(new Vector3(1, 0, 0), p.Position);
    }

    [Fact]
    public void Velocity_before_pose_is_merged()
    {
        using var s = T.Src();
        s.Decode(new OscMessage(VmcAddresses.TraVel, "T1", 1f, 2f, 3f, 4f, 5f, 6f));
        Assert.Empty(s.Store.Channels); // velocity alone creates no channel
        s.Decode(T.Pose(VmcAddresses.TraPos, "T1", new(1, 0, 0), Quaternion.Identity));
        s.Store.TryReadPose(ChannelPath.Device("T1"), out var p, out _);
        Assert.Equal(new Vector3(1, 2, 3), p.Velocity);
        Assert.Equal(new Vector3(4, 5, 6), p.AngularVelocity);
    }

    [Fact]
    public void Stale_velocity_not_used()
    {
        using var s = T.Src();
        s.Decode(new OscMessage(VmcAddresses.TraVel, "T1", 1f, 2f, 3f, 4f, 5f, 6f));
        Thread.Sleep(200);
        s.Decode(T.Pose(VmcAddresses.TraPos, "T1", new(1, 0, 0), Quaternion.Identity));
        s.Store.TryReadPose(ChannelPath.Device("T1"), out var p, out _);
        Assert.Null(p.Velocity);
    }

    [Fact]
    public void Malformed_messages_do_not_throw()
    {
        using var s = T.Src();
        s.Decode(new OscMessage(VmcAddresses.BonePos, "Hips", 1f));
        s.Decode(new OscMessage(VmcAddresses.BlendVal, 5));
        Assert.Empty(s.Store.Channels);
    }

    [Fact]
    public void Settings_roundtrip_and_defaults()
    {
        using var s = new VmcSource("a", "a", T.Json("{\"port\":1234,\"loopbackOnly\":true}"));
        var j = s.GetSettings();
        Assert.Equal(1234, j.GetProperty("port").GetInt32());
        Assert.True(j.GetProperty("loopbackOnly").GetBoolean());
        using var d = new VmcSource("b", "b", default);
        Assert.Equal(39540, d.GetSettings().GetProperty("port").GetInt32());
    }
}

public class VmcOutputTests
{
    private static ChannelDescriptor Dev(string serial, DeviceClass c, string? metaSerial = null)
        => new(ChannelPath.Device(serial), ChannelType.TrackedPose, new ChannelMetadata(serial, metaSerial, c));

    private static OutputFrame BigFrame(bool velocity = true)
    {
        var f = new OutputFrame();
        f.Poses.Add((new(ChannelPath.Root, ChannelType.TrackedPose), new TrackedPose(new(1, 2, 3), Quaternion.Identity)));
        foreach (var b in HumanBones.All)
            f.Bones.Add((new(ChannelPath.Body(b), ChannelType.BoneLocal), new BoneLocal(new(1, 1, 1), Quaternion.Identity)));
        for (int i = 0; i < 10; i++)
        {
            var cls = i == 0 ? DeviceClass.Hmd : i < 3 ? DeviceClass.Controller : i < 8 ? DeviceClass.Tracker : DeviceClass.TrackingReference;
            f.Poses.Add((Dev("SERIAL-LONG-" + i, cls), new TrackedPose(new(i, 0, 0), Quaternion.Identity, velocity ? new Vector3(1, 2, 3) : null, velocity ? new Vector3(4, 5, 6) : null)));
        }
        for (int i = 0; i < 52; i++)
            f.Scalars.Add((new(ChannelPath.Face("BlendShapeName" + i), ChannelType.Scalar), i / 52f));
        return f;
    }

    [Fact]
    public void Encodes_frame_in_order_within_datagram_limit()
    {
        using var o = new VmcOutput("o", "o", T.Json("{\"maxDatagramSize\":512}"));
        var dg = o.EncodeToDatagrams(BigFrame());
        Assert.True(dg.Count > 1);
        Assert.All(dg, d => Assert.True(d.Length <= 512));
        var msgs = T.ParseAll(dg);

        var addrs = msgs.Select(m => m.Address).ToList();
        int root = addrs.IndexOf(VmcAddresses.RootPos);
        int firstBone = addrs.IndexOf(VmcAddresses.BonePos);
        int lastBone = addrs.LastIndexOf(VmcAddresses.BonePos);
        int firstDev = addrs.FindIndex(a => a is VmcAddresses.HmdPos or VmcAddresses.ConPos or VmcAddresses.TraPos);
        int lastDev = addrs.FindLastIndex(a => a is VmcAddresses.HmdPos or VmcAddresses.ConPos or VmcAddresses.TraPos);
        int firstVel = addrs.IndexOf(VmcAddresses.TraVel);
        int lastVel = addrs.LastIndexOf(VmcAddresses.TraVel);
        int firstVal = addrs.IndexOf(VmcAddresses.BlendVal);
        int lastVal = addrs.LastIndexOf(VmcAddresses.BlendVal);
        int apply = addrs.IndexOf(VmcAddresses.BlendApply);
        int time = addrs.IndexOf(VmcAddresses.Time);
        int ok = addrs.IndexOf(VmcAddresses.Ok);

        Assert.Equal(0, root);
        Assert.True(firstBone == 1 && lastBone - firstBone + 1 == 55);
        Assert.True(firstDev == lastBone + 1 && lastDev - firstDev + 1 == 10);
        Assert.True(firstVel == lastDev + 1 && lastVel - firstVel + 1 == 10);
        int firstInfo = addrs.IndexOf(VmcAddresses.DevInfo);
        int lastInfo = addrs.LastIndexOf(VmcAddresses.DevInfo);
        Assert.True(firstInfo == lastVel + 1 && lastInfo - firstInfo + 1 == 10);
        Assert.True(firstVal == lastInfo + 1 && lastVal - firstVal + 1 == 52);
        Assert.Equal(lastVal + 1, apply);
        Assert.Equal(apply + 1, time);
        Assert.Equal(time + 1, ok);
        Assert.Equal(msgs.Count - 1, ok);
        Assert.Equal(1, addrs.Count(a => a == VmcAddresses.BlendApply));
        Assert.Equal(1, msgs[ok].GetInt(0));

        Assert.Equal(1, addrs.Count(a => a == VmcAddresses.HmdPos));
        Assert.Equal(2, addrs.Count(a => a == VmcAddresses.ConPos));
        Assert.Equal(7, addrs.Count(a => a == VmcAddresses.TraPos)); // 5 trackers + 2 reference -> Tra
        Assert.Equal("root", msgs[0].GetString(0));
        Assert.Equal("Hips", msgs[firstBone].GetString(0));
        Assert.Equal(3f, msgs[0].GetFloat(3));
    }

    [Fact]
    public void Default_datagram_size_1400()
    {
        using var o = new VmcOutput("o", "o", default);
        var dg = o.EncodeToDatagrams(BigFrame());
        Assert.All(dg, d => Assert.True(d.Length <= 1400));
    }

    [Fact]
    public void Velocity_can_be_disabled_and_lost_poses_skipped()
    {
        using var o = new VmcOutput("o", "o", T.Json("{\"sendVelocity\":false}"));
        var f = BigFrame();
        f.Poses.Add((Dev("LOST", DeviceClass.Tracker), new TrackedPose(default, Quaternion.Identity, null, null, TrackingState.Lost)));
        var msgs = T.ParseAll(o.EncodeToDatagrams(f));
        Assert.DoesNotContain(msgs, m => m.Address == VmcAddresses.TraVel);
        Assert.DoesNotContain(msgs, m => m.Address == VmcAddresses.TraPos && m.GetString(0) == "LOST");
    }

    [Fact]
    public void Serial_falls_back_to_path_and_no_apply_without_blends()
    {
        using var o = new VmcOutput("o", "o", default);
        var f = new OutputFrame();
        f.Poses.Add((Dev("PATHSER", DeviceClass.Tracker), TrackedPose.Identity));
        f.Poses.Add((Dev("X", DeviceClass.Tracker, "META"), TrackedPose.Identity));
        var msgs = T.ParseAll(o.EncodeToDatagrams(f));
        Assert.Equal("PATHSER", msgs[0].GetString(0));
        Assert.Equal("META", msgs[1].GetString(0));
        Assert.DoesNotContain(msgs, m => m.Address == VmcAddresses.BlendApply);
        Assert.Equal(VmcAddresses.Time, msgs[^2].Address);
        Assert.Equal(VmcAddresses.Ok, msgs[^1].Address);
    }

    [Fact]
    public void Settings_defaults_and_accepted_types()
    {
        using var o = new VmcOutput("o", "o", default);
        var j = o.GetSettings();
        Assert.Equal(39539, j.GetProperty("port").GetInt32());
        Assert.Equal("127.0.0.1", j.GetProperty("host").GetString());
        Assert.Equal(60, o.RateHz);
        Assert.Equal(3, o.AcceptedTypes.Count);
    }
}

public class VmcNetworkTests
{
    [Fact]
    public void Loopback_output_to_source_end_to_end()
    {
        int port = T.FreeUdpPort();
        using var src = new VmcSource("s", "s", T.Json($"{{\"port\":{port},\"loopbackOnly\":true}}"));
        src.Start();
        Assert.Equal(EndpointState.Running, src.Status.State);
        using var o = new VmcOutput("o", "o", T.Json($"{{\"host\":\"127.0.0.1\",\"port\":{port}}}"));
        o.Start();
        Assert.Equal(EndpointState.Running, o.Status.State);

        var q = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f));
        var f = new OutputFrame();
        f.Poses.Add((new(ChannelPath.Root, ChannelType.TrackedPose), new TrackedPose(new(1, 2, 3), q)));
        f.Poses.Add((new(ChannelPath.Device("TRK"), ChannelType.TrackedPose, new ChannelMetadata("TRK", "TRK", DeviceClass.Tracker)),
            new TrackedPose(new(7, 8, 9), q, new Vector3(1, 2, 3), new Vector3(4, 5, 6))));
        f.Bones.Add((new(ChannelPath.Body("Head"), ChannelType.BoneLocal), new BoneLocal(new(0, 1, 0), q)));
        f.Scalars.Add((new(ChannelPath.Face("Blink"), ChannelType.Scalar), 0.75f));

        Assert.True(T.Wait(() =>
        {
            o.Send(f);
            return src.Store.TryReadScalar(ChannelPath.Face("Blink"), out _, out _)
                && src.Store.TryReadPose(ChannelPath.Device("TRK"), out var d, out _) && d.Velocity.HasValue;
        }));

        Assert.True(src.Store.TryReadPose(ChannelPath.Root, out var root, out _));
        Assert.Equal(new Vector3(1, 2, 3), root.Position);
        Assert.Equal(q.W, root.Rotation.W, 5);
        src.Store.TryReadBone(ChannelPath.Body("Head"), out var head, out _);
        Assert.Equal(new Vector3(0, 1, 0), head.Position);
        src.Store.TryReadScalar(ChannelPath.Face("Blink"), out var blink, out _);
        Assert.Equal(0.75f, blink);
        src.Store.TryReadPose(ChannelPath.Device("TRK"), out var trk, out _);
        Assert.Equal(new Vector3(7, 8, 9), trk.Position);
        Assert.Equal(new Vector3(1, 2, 3), trk.Velocity);
        Assert.Equal(new Vector3(4, 5, 6), trk.AngularVelocity);
        Assert.Equal(0, src.Status.UnknownAddressCount);
        Assert.True(o.Status.ChannelCount == 4);
    }

    [Fact]
    public void Bind_conflict_sets_error_status_without_throwing()
    {
        using var first = T.Src("{\"port\":0}");
        first.Start();
        int port = first.LocalPort;
        Assert.True(port > 0);
        using var second = new VmcSource("b", "b", T.Json($"{{\"port\":{port}}}"));
        second.Start();
        Assert.Equal(EndpointState.Error, second.Status.State);
        Assert.False(string.IsNullOrWhiteSpace(second.Status.Message));
        Assert.Contains(port.ToString(), second.Status.Message);
        second.Stop();
        first.Stop();
        Assert.Equal(EndpointState.Stopped, first.Status.State);
        first.Start(); // restartable
        Assert.Equal(EndpointState.Running, first.Status.State);
    }

    [Fact]
    public void Packets_per_second_is_reported()
    {
        using var src = T.Src();
        src.Start();
        using var udp = new UdpClient();
        var ep = new IPEndPoint(IPAddress.Loopback, src.LocalPort);
        var pkt = OscWriter.ToBytes(new OscMessage(VmcAddresses.Ok, 1));
        Assert.True(T.Wait(() =>
        {
            for (int i = 0; i < 20; i++) udp.Send(pkt, pkt.Length, ep);
            return src.Status.RatePerSecond > 0 && src.Status.RateSuffix == "pps";
        }, 4000));
    }
}

public class VmcRegistryAndEngineTests
{
    [Fact]
    public void Registers_source_and_output()
    {
        var reg = new AdapterRegistry();
        VmcAdapters.Register(reg);
        Assert.IsType<VmcSource>(reg.Find("vmc", true)!.CreateSource("a", "a", default));
        Assert.IsType<VmcOutput>(reg.Find("VMC", false)!.CreateOutput("b", "b", default));
        Assert.Throws<ArgumentException>(() => VmcAdapters.Register(reg));
    }

    private sealed class CaptureOutput : IOutput
    {
        public string Id => "cap"; public string Name => "cap"; public string Kind => "capture";
        public double RateHz => 60;
        public IReadOnlySet<ChannelType> AcceptedTypes { get; } = new HashSet<ChannelType> { ChannelType.TrackedPose, ChannelType.BoneLocal, ChannelType.Scalar };
        public OutputStatus Status => OutputStatus.Stopped;
        public void Start() { } public void Stop() { } public void Send(OutputFrame frame) { } public void Dispose() { }
        public JsonElement GetSettings() => T.Json("{}");
    }

    [Fact]
    public void Engine_merges_body_from_one_source_and_fingers_from_another()
    {
        int p1 = T.FreeUdpPort();
        int p2 = T.FreeUdpPort();
        while (p2 == p1) p2 = T.FreeUdpPort();
        using var engine = new Engine();
        var s1 = new VmcSource("body", "body", T.Json($"{{\"port\":{p1},\"loopbackOnly\":true}}"));
        var s2 = new VmcSource("fingers", "fingers", T.Json($"{{\"port\":{p2},\"loopbackOnly\":true}}"));
        engine.AddSource(s1);
        engine.AddSource(s2);
        engine.AddOutput(new CaptureOutput());
        engine.Start();
        Assert.Equal(EndpointState.Running, s1.Status.State);
        Assert.Equal(EndpointState.Running, s2.Status.State);

        using var o1 = new VmcOutput("o1", "o1", T.Json($"{{\"port\":{p1}}}"));
        using var o2 = new VmcOutput("o2", "o2", T.Json($"{{\"port\":{p2}}}"));
        o1.Start(); o2.Start();

        var q = Quaternion.Identity;
        var f1 = new OutputFrame();
        f1.Poses.Add((new(ChannelPath.Root, ChannelType.TrackedPose), new TrackedPose(new(1, 0, 0), q)));
        f1.Bones.Add((new(ChannelPath.Body("Hips"), ChannelType.BoneLocal), new BoneLocal(new(0, 1, 0), q)));
        f1.Bones.Add((new(ChannelPath.Body("LeftHand"), ChannelType.BoneLocal), new BoneLocal(new(9, 9, 9), q))); // must be overridden away
        f1.Bones.Add((new(ChannelPath.Body("LeftIndexProximal"), ChannelType.BoneLocal), new BoneLocal(new(8, 8, 8), q)));
        f1.Scalars.Add((new(ChannelPath.Face("Joy"), ChannelType.Scalar), 0.25f));
        var f2 = new OutputFrame();
        f2.Bones.Add((new(ChannelPath.Body("LeftIndexProximal"), ChannelType.BoneLocal), new BoneLocal(new(0, 0, 2), q)));
        f2.Bones.Add((new(ChannelPath.Body("LeftIndexDistal"), ChannelType.BoneLocal), new BoneLocal(new(0, 0, 3), q)));

        Assert.True(T.Wait(() =>
        {
            o1.Send(f1); o2.Send(f2);
            return s1.Store.Channels.Count >= 5 && s2.Store.Channels.Count >= 2;
        }));

        engine.Routes.Apply("cap", "body", [ChannelPath.Root, ChannelPath.Body("Hips"), ChannelPath.Body("LeftHand"), ChannelPath.Face("Joy")], ConflictResolution.ReplaceAll);
        engine.Routes.Apply("cap", "fingers", [ChannelPath.Body("LeftIndexProximal"), ChannelPath.Body("LeftIndexDistal")], ConflictResolution.ReplaceAll);

        OutputFrame frame = null!;
        Assert.True(T.Wait(() =>
        {
            o1.Send(f1); o2.Send(f2);
            frame = engine.BuildFrame("cap", Stopwatch.GetTimestamp());
            return frame.Count == 6;
        }));

        Assert.Single(frame.Poses);
        Assert.Equal(new Vector3(1, 0, 0), frame.Poses[0].Value.Position);
        Assert.Equal(4, frame.Bones.Count);
        Assert.Equal(new Vector3(0, 1, 0), frame.Bones.First(b => b.Descriptor.Path.Value == "Body/Hips").Value.Position);
        Assert.Equal(new Vector3(9, 9, 9), frame.Bones.First(b => b.Descriptor.Path.Value == "Body/LeftHand").Value.Position);
        // Finger channel comes from the fingers source, not the body source's 8,8,8.
        Assert.Equal(new Vector3(0, 0, 2), frame.Bones.First(b => b.Descriptor.Path.Value == "Body/LeftIndexProximal").Value.Position);
        Assert.Equal(new Vector3(0, 0, 3), frame.Bones.First(b => b.Descriptor.Path.Value == "Body/LeftIndexDistal").Value.Position);
        Assert.Equal(0.25f, frame.Scalars.Single().Value);
    }
}

public class DevInfoTests
{
    private static OutputFrame Frame(string serial, DeviceClass cls, string display)
    {
        var f = new OutputFrame();
        f.Poses.Add((new ChannelDescriptor(ChannelPath.Device(serial), ChannelType.TrackedPose, new ChannelMetadata(display, serial, cls)),
            new TrackedPose(new(1, 2, 3), Quaternion.Identity)));
        return f;
    }

    [Fact]
    public void Output_sends_DevInfo_first_time_then_rate_limited()
    {
        using var o = new VmcOutput("o", "o", T.Json("{}"));
        var frame = Frame("LHR-1", DeviceClass.Hmd, "VRLINKHMDQUEST3");
        var first = T.ParseAll(o.EncodeToDatagrams(frame)).Where(m => m.Address == VmcAddresses.DevInfo).ToList();
        Assert.Single(first);
        Assert.Equal("LHR-1", first[0].GetString(0));
        Assert.Equal((int)DeviceClass.Hmd, first[0].GetInt(1));
        Assert.Equal("VRLINKHMDQUEST3", first[0].GetString(2));

        var second = T.ParseAll(o.EncodeToDatagrams(frame)).Where(m => m.Address == VmcAddresses.DevInfo);
        Assert.Empty(second);
    }

    [Fact]
    public void Source_applies_DevInfo_and_velocity_to_devices()
    {
        using var s = T.Src();
        var q = Quaternion.Identity;
        s.Decode(T.Pose(VmcAddresses.HmdPos, "SER-1", new(0, 1.6f, 0), q));
        var path = ChannelPath.Device("SER-1");
        Assert.True(s.Store.TryGetDescriptor(path, out var d0));
        Assert.Equal("SER-1", d0.Metadata.DisplayName); // fallback until DevInfo arrives
        Assert.Equal(DeviceClass.Hmd, d0.Metadata.DeviceClass);

        int changes = 0;
        s.Store.ChannelsChanged += () => changes++;
        var info = new OscMessage(VmcAddresses.DevInfo, "SER-1", (int)DeviceClass.Controller, "VRLINKHMDQUEST3");
        s.Decode(info);
        s.Decode(info); // repeat: no further change
        Assert.Equal(1, changes);
        Assert.True(s.Store.TryGetDescriptor(path, out var d1));
        Assert.Equal("VRLINKHMDQUEST3", d1.Metadata.DisplayName);
        Assert.Equal(DeviceClass.Controller, d1.Metadata.DeviceClass);
        Assert.Single(s.Store.Channels);
        Assert.Equal("VRLINKHMDQUEST3", s.Store.Channels[0].Metadata.DisplayName);

        s.Decode(new OscMessage(VmcAddresses.TraVel, "SER-1", 1f, 2f, 3f, 4f, 5f, 6f));
        s.Decode(T.Pose(VmcAddresses.HmdPos, "SER-1", new(0, 1.7f, 0), q));
        Assert.True(s.Store.TryReadPose(path, out var pose, out _));
        Assert.Equal(new Vector3(1, 2, 3), pose.Velocity);
        Assert.Equal(new Vector3(4, 5, 6), pose.AngularVelocity);
    }

    [Fact]
    public void Generic_source_applies_DevInfo_arriving_before_pose()
    {
        using var s = T.Src();
        s.Decode(new OscMessage(VmcAddresses.DevInfo, "SER-2", (int)DeviceClass.Tracker, "Waist Tracker"));
        s.Decode(T.Pose(VmcAddresses.ConPos, "SER-2", new(0, 0, 0), Quaternion.Identity));
        Assert.True(s.Store.TryGetDescriptor(ChannelPath.Device("SER-2"), out var d));
        Assert.Equal("Waist Tracker", d.Metadata.DisplayName);
        Assert.Equal(DeviceClass.Tracker, d.Metadata.DeviceClass);
        Assert.Equal("vmc", s.Kind);
    }
}
