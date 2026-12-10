using System.Diagnostics;
using System.Numerics;
using VrMocapBox.Core;

namespace VrMocapBox.Core.Tests;

public class FrameTests
{
    private static readonly RigidTransform T1 = new(new Vector3(1, 2, 3), Quaternion.Identity);

    [Fact]
    public void Pose_keys_resolve_names_and_indices()
    {
        Assert.True(PoseType.Instance.TryGetKey("LeftHand", out var k));
        Assert.Equal((int)HumanBone.LeftHand, k.Index);
        Assert.True(PoseType.Instance.TryGetKey("Root", out var r));
        Assert.Equal(PoseType.RootIndex, r.Index);
        Assert.False(PoseType.Instance.TryGetKey("lefthand", out _));
        Assert.Equal(56, PoseType.EntryCount);
        Assert.Equal("Root", PoseType.DisplayOrder[0]);
        Assert.Equal(["LeftArm", "Fingers", "Index"], PoseType.Instance.GroupPath(PoseType.Key(HumanBone.LeftIndexDistal)));
        Assert.Empty(PoseType.Instance.GroupPath(PoseType.Key(HumanBone.Hips)));
    }

    [Fact]
    public void Face_has_88_unified_expressions_plus_eye_values_and_head()
    {
        Assert.Equal(88, FaceType.UnifiedExpressionCount);
        Assert.Equal(98, FaceType.ScalarCount);
        Assert.Equal("EyeSquintRight", ((FaceKey)0).ToString());
        Assert.Equal("NeckFlexLeft", ((FaceKey)87).ToString());
        Assert.True(FaceType.Instance.TryGetKey("Head", out var h));
        Assert.Equal(FaceType.HeadIndex, h.Index);
        Assert.Equal(["Mouth"], FaceType.Instance.GroupPath(FaceType.Key(FaceKey.MouthCornerPullLeft)));
        Assert.Equal(["Eyes"], FaceType.Instance.GroupPath(FaceType.Key(FaceKey.PupilDiameterLeft)));
    }

    [Fact]
    public void Absent_entries_are_not_zero()
    {
        var f = new FaceFrame();
        Assert.Equal(0, f.Count);
        Assert.False(f.TryGet(FaceKey.JawOpen, out _));
        f.Set(FaceKey.JawOpen, 0f, 5);
        Assert.True(f.TryGet(FaceKey.JawOpen, out var v));
        Assert.Equal(0f, v);
        Assert.Equal(1, f.Count);
        Assert.Equal([FaceType.Key(FaceKey.JawOpen)], f.Entries);
    }

    [Fact]
    public void CopyEntry_skips_absent_and_stale()
    {
        var a = new PoseFrame();
        a.SetBone(HumanBone.Hips, T1, 100);
        a.SetRoot(T1, 50);
        var m = new PoseFrame();
        Assert.True(m.CopyEntry(a, PoseType.Key(HumanBone.Hips), 80));
        Assert.False(m.CopyEntry(a, PoseType.RootKey, 80));          // stale
        Assert.False(m.CopyEntry(a, PoseType.Key(HumanBone.Head), 0)); // absent
        Assert.Equal(1, m.Count);
        Assert.True(m.TryGetBone(HumanBone.Hips, out var t));
        Assert.Equal(T1, t);
    }

    [Fact]
    public void CopyEntry_resolves_unindexed_keys()
    {
        var a = new FaceFrame();
        a.Set(FaceKey.TongueOut, 0.5f, 10);
        var m = new FaceFrame();
        Assert.True(m.CopyEntry(a, new EntryKey("TongueOut"), 0));
        Assert.True(m.TryGet(FaceKey.TongueOut, out var v));
        Assert.Equal(0.5f, v);
    }

    [Fact]
    public void Structure_version_changes_on_new_entries_and_info_only()
    {
        var f = new TrackerFrame();
        long v0 = f.StructureVersion;
        f.SetPose("A", TrackedPose.Identity, 1);
        long v1 = f.StructureVersion;
        Assert.NotEqual(v0, v1);
        f.SetPose("A", TrackedPose.Identity, 2);
        Assert.Equal(v1, f.StructureVersion);
        f.SetInfo("A", DeviceClass.Tracker, "Vive");
        Assert.NotEqual(v1, f.StructureVersion);
        long v2 = f.StructureVersion;
        f.SetInfo("A", DeviceClass.Tracker, "Vive");
        Assert.Equal(v2, f.StructureVersion);
        Assert.Equal("A - Vive [Tracker]", f.Describe(new EntryKey("A")).Label);
    }

    [Fact]
    public void Tracker_info_given_before_pose_is_kept()
    {
        var f = new TrackerFrame();
        f.SetInfo("A", DeviceClass.Hmd, "Quest");
        Assert.Equal(0, f.Count);
        f.SetPose("A", TrackedPose.Identity, 1);
        Assert.True(f.TryGet("A", out var e));
        Assert.Equal(DeviceClass.Hmd, e.Class);
        var m = new TrackerFrame();
        Assert.True(m.CopyEntry(f, new EntryKey("A"), 0));
        Assert.True(m.TryGet("A", out var c));
        Assert.Equal("Quest", c.DisplayName);
    }

    [Fact]
    public void Tracker_frame_caps_devices()
    {
        var f = new TrackerFrame();
        for (int i = 0; i < TrackerFrame.MaxDevices; i++) Assert.True(f.SetPose("D" + i, TrackedPose.Identity, 1));
        Assert.False(f.SetPose("extra", TrackedPose.Identity, 1));
    }

    [Fact]
    public void CopyAllFrom_rejects_other_types()
        => Assert.Throws<ArgumentException>(() => new PoseFrame().CopyAllFrom(new FaceFrame()));
}

public class FrameStoreTests
{
    [Fact]
    public void Publish_makes_working_data_visible_and_lists_entries()
    {
        var s = new FrameStore<FaceFrame>(FaceType.Instance);
        int changed = 0;
        s.EntriesChanged += () => changed++;
        s.Working.Set(FaceKey.JawOpen, 0.3f, 10);
        s.Working.Set(FaceKey.EyeSquintRight, 0.1f, 10);
        var snap = new FaceFrame();
        s.Snapshot(snap);
        Assert.Equal(0, snap.Count); // not published yet
        s.Publish();
        s.Snapshot(snap);
        Assert.Equal(2, snap.Count);
        Assert.Equal(1, changed);
        Assert.Equal(["EyeSquintRight", "JawOpen"], s.Entries.Select(e => e.Key.Name)); // UE order
        s.Working.Set(FaceKey.JawOpen, 0.4f, 20);
        s.Publish();
        Assert.Equal(1, changed); // values only: no entry change
        Assert.True(s.TryGetEntry("JawOpen", out var info));
        Assert.Equal(["Jaw"], info.GroupPath);
    }

    [Fact]
    public void CopyTo_copies_selected_entries_with_timeout()
    {
        var s = new FrameStore<PoseFrame>(PoseType.Instance);
        s.Working.SetBone(HumanBone.Hips, RigidTransform.Identity, 100);
        s.Working.SetBone(HumanBone.Head, RigidTransform.Identity, 10);
        s.Publish();
        var m = new PoseFrame();
        int n = s.CopyTo(m, [PoseType.Key(HumanBone.Hips), PoseType.Key(HumanBone.Head), PoseType.RootKey], 50);
        Assert.Equal(1, n);
        Assert.True(m.TryGetBone(HumanBone.Hips, out _));
    }

    [Fact]
    public void Reset_clears_everything()
    {
        var s = new FrameStore<TrackerFrame>(TrackerType.Instance);
        s.Working.SetPose("A", TrackedPose.Identity, 1);
        s.Publish();
        Assert.Single(s.Entries);
        s.Reset();
        Assert.Empty(s.Entries);
        var snap = new TrackerFrame();
        s.Snapshot(snap);
        Assert.Equal(0, snap.Count);
    }

    [Fact]
    public void Throwing_handlers_are_counted()
    {
        var s = new FrameStore<TrackerFrame>(TrackerType.Instance);
        s.EntriesChanged += () => throw new InvalidOperationException();
        s.Working.SetPose("A", TrackedPose.Identity, 1);
        s.Publish();
        Assert.Equal(1, s.HandlerErrorCount);
    }

    [Fact]
    public void Wrong_frame_type_is_rejected()
        => Assert.Throws<ArgumentException>(() => new FrameStore<PoseFrame>(FaceType.Instance));
}

public class RoutingTableTests
{
    private static EntryKey K(string n) => new(n);

    [Fact]
    public void Apply_and_query()
    {
        var t = new RoutingTable();
        t.Apply("o", "s", [K("A"), K("B")], ConflictResolution.ReplaceAll);
        Assert.Equal("s", t.GetSource("o", "A"));
        Assert.Equal(2, t.GetRoutesForOutput("o").Count);
        Assert.Equal(2, t.GetRoutesForSource("s").Count);
        var plan = Assert.Single(t.GetPlan("o"));
        Assert.Equal("s", plan.SourceId);
        Assert.Equal(2, plan.Entries.Length);
    }

    [Fact]
    public void Conflicts_and_resolutions()
    {
        var t = new RoutingTable();
        t.Apply("o", "a", [K("X"), K("Y")], ConflictResolution.ReplaceAll);
        var c = t.FindConflicts("o", "b", [K("X"), K("Z")]);
        Assert.Equal("a", Assert.Single(c).ExistingSourceId);
        t.Apply("o", "b", [K("X"), K("Z")], ConflictResolution.SkipAll);
        Assert.Equal("a", t.GetSource("o", "X"));
        Assert.Equal("b", t.GetSource("o", "Z"));
        t.Apply("o", "b", [K("X"), K("Y")], ConflictResolution.Manual, new HashSet<string> { "Y" });
        Assert.Equal("a", t.GetSource("o", "X"));
        Assert.Equal("b", t.GetSource("o", "Y"));
        Assert.Equal(2, t.GetPlan("o").Count);
    }

    [Fact]
    public void Remove_variants_and_changed_event()
    {
        var t = new RoutingTable();
        int changes = 0;
        t.Changed += () => changes++;
        t.Apply("o", "a", [K("X")], ConflictResolution.ReplaceAll);
        t.Apply("o", "a", [K("X")], ConflictResolution.ReplaceAll); // no-op
        Assert.Equal(1, changes);
        t.Apply("p", "a", [K("X")], ConflictResolution.ReplaceAll);
        t.Remove("o", "X");
        Assert.Null(t.GetSource("o", "X"));
        t.RemoveSource("a");
        Assert.Empty(t.GetAllRoutes());
        t.Apply("o", "a", [K("X")], ConflictResolution.ReplaceAll);
        t.RemoveOutput("o");
        Assert.Empty(t.GetPlan("o"));
        Assert.Equal(6, changes);
    }
}

public class EngineTests
{
    private static long Now => Stopwatch.GetTimestamp();

    [Fact]
    public void BuildFrame_merges_routed_entries_from_several_sources()
    {
        using var e = new Engine();
        var a = Fakes.PoseSource("a");
        var b = Fakes.PoseSource("b");
        e.AddSource(a); e.AddSource(b);
        e.AddOutput(new FakeOutput("o", PoseType.Instance));
        long now = Now;
        a.Store.Working.SetBone(HumanBone.Hips, new RigidTransform(Vector3.One, Quaternion.Identity), now);
        a.Store.Working.SetBone(HumanBone.Head, RigidTransform.Identity, now);
        a.Store.Publish();
        b.Store.Working.SetBone(HumanBone.Head, new RigidTransform(Vector3.UnitX, Quaternion.Identity), now);
        b.Store.Publish();
        e.Routes.Apply("o", "a", [PoseType.Key(HumanBone.Hips)], ConflictResolution.ReplaceAll);
        e.Routes.Apply("o", "b", [PoseType.Key(HumanBone.Head)], ConflictResolution.ReplaceAll);

        var f = (PoseFrame)e.BuildFrame("o", now);
        Assert.Equal(2, f.Count);
        Assert.True(f.TryGetBone(HumanBone.Head, out var head));
        Assert.Equal(Vector3.UnitX, head.Position);
    }

    [Fact]
    public void BuildFrame_drops_timed_out_entries()
    {
        using var e = new Engine { EntryTimeout = TimeSpan.FromSeconds(1) };
        var s = Fakes.FaceSource("s");
        e.AddSource(s);
        e.AddOutput(new FakeOutput("o", FaceType.Instance));
        long now = Now;
        s.Store.Working.Set(FaceKey.JawOpen, 1f, now);
        s.Store.Publish();
        e.Routes.Apply("o", "s", [FaceType.Key(FaceKey.JawOpen)], ConflictResolution.ReplaceAll);
        Assert.Equal(1, e.BuildFrame("o", now + Stopwatch.Frequency / 2).Count);
        Assert.Equal(0, e.BuildFrame("o", now + Stopwatch.Frequency * 2).Count);
    }

    [Fact]
    public void BuildFrame_ignores_sources_of_another_type()
    {
        using var e = new Engine();
        var s = Fakes.FaceSource("s");
        e.AddSource(s);
        e.AddOutput(new FakeOutput("o", PoseType.Instance));
        Assert.False(e.CanRoute("s", "o"));
        e.Routes.Apply("o", "s", [new EntryKey("JawOpen")], ConflictResolution.ReplaceAll); // bypassing the check
        Assert.Equal(0, e.BuildFrame("o", Now).Count);
        Assert.Throws<ArgumentException>(() => e.BuildFrame("o", Now, new FaceFrame()));
    }

    [Fact]
    public void Ids_are_unique_across_node_kinds()
    {
        using var e = new Engine();
        e.AddReceiver(new FakeReceiver("x"));
        Assert.Throws<ArgumentException>(() => e.AddSource(Fakes.PoseSource("x")));
        Assert.Throws<ArgumentException>(() => e.AddTransmitter(new FakeTransmitter("x")));
    }

    [Fact]
    public void Scheduled_output_is_called_at_its_rate()
    {
        using var e = new Engine();
        var o = new FakeOutput("o", PoseType.Instance, 200);
        e.AddOutput(o);
        e.Start();
        Assert.True(SpinWait.SpinUntil(() => o.SendCount >= 10, 5000), $"sent {o.SendCount}");
        e.Stop();
        int afterStop = o.SendCount;
        Thread.Sleep(30);
        Assert.Equal(afterStop, o.SendCount); // the send thread is gone
        Assert.False(o.Started);
    }

    [Fact]
    public void Failing_output_start_raises_faulted_and_is_not_scheduled()
    {
        using var e = new Engine();
        var o = new FakeOutput("o", PoseType.Instance) { ThrowOnStart = true };
        string? faulted = null;
        e.Faulted += (id, _) => faulted = id;
        e.AddOutput(o);
        e.Start();
        Thread.Sleep(50);
        Assert.Equal("o", faulted);
        Assert.Equal(0, o.SendCount);
        Assert.Null(e.GetRunStats("o"));
    }

    [Fact]
    public void Send_exceptions_are_counted_and_do_not_stop_the_thread()
    {
        using var e = new Engine();
        var o = new FakeOutput("o", PoseType.Instance, 200) { ThrowOnSend = true };
        e.AddOutput(o);
        e.Start();
        Assert.True(SpinWait.SpinUntil(() => e.GetRunStats("o")?.SendErrors > 2, 5000));
        var st = e.GetRunStats("o");
        Assert.NotNull(st);
        Assert.Equal("boom", st.Value.LastError);
    }

    [Fact]
    public void Transmitter_ticks_with_the_merged_frames_of_its_outputs()
    {
        using var e = new Engine();
        var src = Fakes.TrackerSource("s");
        e.AddSource(src);
        var tx = new FakeTransmitter("tx");
        e.AddTransmitter(tx);
        e.AddOutput(new FakeAttachedOutput("o1", TrackerType.Instance), "tx");
        e.AddOutput(new FakeAttachedOutput("o2", TrackerType.Instance), "tx");
        e.AddOutput(new FakeAttachedOutput("idle", TrackerType.Instance)); // not attached
        e.Routes.Apply("o1", "s", [new EntryKey("A"), new EntryKey("B")], ConflictResolution.ReplaceAll);
        e.Routes.Apply("o2", "s", [new EntryKey("A")], ConflictResolution.ReplaceAll);
        e.Start();
        var until = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < until)
        {
            src.Store.Working.SetPose("A", TrackedPose.Identity, Now);
            src.Store.Working.SetPose("B", TrackedPose.Identity, Now);
            src.Store.Publish();
            if (tx.Last.Length == 2 && tx.Last[0].Item2 == 2) break;
            Thread.Sleep(5);
        }
        Assert.Equal([("o1", 2), ("o2", 1)], tx.Last);
        Assert.True(tx.Started);
        Assert.NotNull(e.GetRunStats("tx"));
        Assert.Equal(["o1", "o2"], e.OutputsOf("tx").Select(o => o.Id));
    }

    [Fact]
    public void Attachments_are_checked_and_follow_replacements()
    {
        using var e = new Engine();
        var rx = new FakeReceiver("rx");
        e.AddReceiver(rx);
        e.AddReceiver(new FakeReceiver("other", "q"));
        var s = Fakes.PoseSource("s", "p");
        e.AddSource(s, "rx");
        Assert.Same(s, Assert.Single(rx.Attached));
        Assert.Equal("rx", e.ReceiverOf("s"));
        Assert.Throws<ArgumentException>(() => e.SetReceiver("s", "other")); // protocol mismatch
        Assert.Throws<ArgumentException>(() => e.AddSource(Fakes.PoseSource("plain"), "rx")); // no protocol

        // replacing the receiver moves the source
        var rx2 = new FakeReceiver("rx");
        e.ReplaceReceiver(rx2);
        Assert.True(rx.Disposed);
        Assert.Empty(rx.Attached);
        Assert.Same(s, Assert.Single(rx2.Attached));

        // replacing the source keeps attachment and routes
        e.AddOutput(new FakeOutput("o", PoseType.Instance));
        e.Routes.Apply("o", "s", [PoseType.RootKey], ConflictResolution.ReplaceAll);
        var s2 = Fakes.PoseSource("s", "p");
        e.ReplaceSource(s2);
        Assert.Same(s2, Assert.Single(rx2.Attached));
        Assert.Equal("s", e.Routes.GetSource("o", "Root"));

        // removing the receiver detaches but keeps the source
        e.RemoveReceiver("rx");
        Assert.Null(e.ReceiverOf("s"));
        Assert.NotNull(e.FindSource("s"));
        Assert.Empty(rx2.Attached);
    }

    [Fact]
    public void Removing_a_transmitter_detaches_its_outputs()
    {
        using var e = new Engine();
        e.AddTransmitter(new FakeTransmitter("tx"));
        e.AddOutput(new FakeAttachedOutput("o", PoseType.Instance), "tx");
        Assert.Equal("tx", e.TransmitterOf("o"));
        e.RemoveTransmitter("tx");
        Assert.Null(e.TransmitterOf("o"));
        Assert.Throws<ArgumentException>(() => e.SetTransmitter("o", "tx"));
    }

    [Fact]
    public void Removing_an_output_while_transmitting_is_safe()
    {
        using var e = new Engine();
        e.AddTransmitter(new FakeTransmitter("tx", rate: 1000));
        e.Start();
        for (int i = 0; i < 30; i++)
        {
            var o = new FakeAttachedOutput("o" + i, PoseType.Instance);
            e.AddOutput(o, "tx");
            Thread.Sleep(2);
            e.RemoveOutput(o.Id);
            Assert.True(o.Disposed);
        }
    }

    [Fact]
    public void Removing_a_source_removes_its_routes()
    {
        using var e = new Engine();
        e.AddSource(Fakes.PoseSource("s"));
        e.AddOutput(new FakeOutput("o", PoseType.Instance));
        e.Routes.Apply("o", "s", [PoseType.RootKey], ConflictResolution.ReplaceAll);
        e.RemoveSource("s");
        Assert.Empty(e.Routes.GetAllRoutes());
    }

    [Fact]
    public void Start_order_and_stop()
    {
        using var e = new Engine();
        var rx = new FakeReceiver("rx");
        var s = Fakes.PoseSource("s", "p");
        var tx = new FakeTransmitter("tx");
        e.AddReceiver(rx);
        e.AddSource(s, "rx");
        e.AddTransmitter(tx);
        e.Start();
        Assert.True(rx.Started && s.Started && tx.Started);
        e.Stop();
        Assert.False(rx.Started || s.Started || tx.Started);
    }
}

public class ProfileTests
{
    private static AdapterRegistry Registry()
    {
        var r = new AdapterRegistry();
        r.Register(new FakeFactory("fake", true, PoseType.Instance));
        r.Register(new FakeFactory("fake", false, PoseType.Instance));
        r.Register(new FakeFactory("fake-face", true, FaceType.Instance));
        r.Register(new FakeFactory("fake-face", false, FaceType.Instance, null, FaceType.HeadName));
        r.Register(new FakeFactory("fake-attached", true, PoseType.Instance, "p"));
        r.Register(new FakeFactory("fake-attached", false, PoseType.Instance, "p"));
        r.RegisterProtocol(new FakeProtocol());
        return r;
    }

    [Fact]
    public void Registry_rejects_duplicates()
    {
        var r = Registry();
        Assert.Throws<ArgumentException>(() => r.Register(new FakeFactory("FAKE", true, PoseType.Instance)));
        Assert.Throws<ArgumentException>(() => r.RegisterProtocol(new FakeProtocol("P")));
        Assert.NotNull(r.FindProtocol("P"));
    }

    [Fact]
    public void Round_trip_through_json_and_engine()
    {
        var cfg = new ProfileConfig
        {
            Receivers = [new("rx1", "p", "P :1000", 1000, true)],
            Transmitters = [new("tx1", "p", "Out", "10.0.0.2", 2000, 30)],
            Sources = [new("s1", "fake-attached", "In", default, "rx1"), new("s2", "fake", "Plain", default)],
            Outputs = [new("o1", "fake-attached", "Out", default, "tx1"), new("o2", "fake", "Sched", default)],
            Routes = [new("o1", "Root", "s1"), new("o1", "Hips", "s2"), new("o2", "Head", "s1")],
            EntryTimeoutSeconds = 2,
        };
        var json = ProfileSerializer.Serialize(cfg);
        Assert.Contains("\"transceiver\": \"rx1\"", json);
        Assert.Contains("\"entry\": \"Root\"", json);
        using var e = ProfileSerializer.Build(ProfileSerializer.Deserialize(json), Registry(), out var warnings);
        Assert.Empty(warnings);
        Assert.Equal("rx1", e.ReceiverOf("s1"));
        Assert.Equal("tx1", e.TransmitterOf("o1"));
        Assert.Equal(TimeSpan.FromSeconds(2), e.EntryTimeout);
        Assert.Equal(PoseType.RootIndex, e.Routes.GetRoutesForOutput("o1").Single(r => r.Entry.Name == "Root").Entry.Index);

        var back = ProfileSerializer.Capture(e);
        Assert.Equal(cfg.Receivers, back.Receivers);
        Assert.Equal(cfg.Transmitters, back.Transmitters);
        Assert.Equal(3, back.Routes.Count);
        Assert.Equal("rx1", back.Sources.Single(s => s.Id == "s1").Transceiver);
        Assert.Null(back.Sources.Single(s => s.Id == "s2").Transceiver);
    }

    [Fact]
    public void Build_skips_bad_parts_with_warnings()
    {
        var cfg = new ProfileConfig
        {
            Receivers = [new("rx1", "nope", "?", 1)],
            Sources = [new("s1", "fake-attached", "In", default, "rx1"), new("f", "fake-face", "Face", default), new("u", "unknown", "U", default)],
            Outputs = [new("o", "fake", "O", default)],
            Routes = [new("o", "Root", "s1"), new("o", "NotABone", "s1"), new("o", "JawOpen", "f"), new("o", "Root", "gone")],
        };
        using var e = ProfileSerializer.Build(cfg, Registry(), out var warnings);
        Assert.Equal(6, warnings.Count); // protocol, attachment, unknown kind, unknown entry, type mismatch, dangling
        Assert.NotNull(e.FindSource("s1"));
        Assert.Null(e.ReceiverOf("s1"));
        Assert.Equal("s1", e.Routes.GetSource("o", "Root"));
    }

    [Fact]
    public void Build_skips_routes_of_entries_the_output_does_not_accept()
    {
        var cfg = new ProfileConfig
        {
            Sources = [new("f", "fake-face", "Face", default)],
            Outputs = [new("o", "fake-face", "NoHead", default)],
            Routes = [new("o", "JawOpen", "f"), new("o", FaceType.HeadName, "f")],
        };
        using var e = ProfileSerializer.Build(cfg, Registry(), out var warnings);
        Assert.Single(warnings);
        Assert.Equal("f", e.Routes.GetSource("o", "JawOpen"));
        Assert.Null(e.Routes.GetSource("o", FaceType.HeadName));
    }

    [Fact]
    public void Missing_lists_deserialize_as_empty()
    {
        var c = ProfileSerializer.Deserialize("{}");
        Assert.Empty(c.Sources);
        Assert.Empty(c.Receivers);
        Assert.Equal(1.0, c.EntryTimeoutSeconds);
    }
}

public class CoordinateConversionTests
{
    private static readonly Random Rng = new(42);
    private static Vector3 RandV() => new((float)Rng.NextDouble() * 4 - 2, (float)Rng.NextDouble() * 4 - 2, (float)Rng.NextDouble() * 4 - 2);
    private static Quaternion RandQ() => Quaternion.Normalize(new Quaternion(RandV().X, RandV().Y, RandV().Z, (float)Rng.NextDouble() + 0.1f));

    private static void Near(Vector3 a, Vector3 b) => Assert.True((a - b).Length() < 1e-5f, $"{a} vs {b}");

    [Fact]
    public void Position_FlipsZ_AndRoundTrips()
    {
        var v = new Vector3(1, 2, 3);
        Assert.Equal(new Vector3(1, 2, -3), CoordinateConversion.OpenVrToUnityPosition(v));
        Assert.Equal(v, CoordinateConversion.UnityToOpenVrPosition(CoordinateConversion.OpenVrToUnityPosition(v)));
    }

    [Fact]
    public void Rotation_Component_Mapping()
    {
        var q = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);
        Assert.Equal(new Quaternion(-0.1f, -0.2f, 0.3f, 0.9f), CoordinateConversion.OpenVrToUnityRotation(q));
        Assert.Equal(q, CoordinateConversion.UnityToOpenVrRotation(CoordinateConversion.OpenVrToUnityRotation(q)));
    }

    [Fact]
    public void AngularVelocity_Mapping()
    {
        Assert.Equal(new Vector3(-1, -2, 3), CoordinateConversion.OpenVrToUnityAngularVelocity(new(1, 2, 3)));
        Assert.Equal(new Vector3(1, 2, 3), CoordinateConversion.UnityToOpenVrAngularVelocity(new(-1, -2, 3)));
    }

    [Fact]
    public void Yaw90_InOpenVr_MapsToExpectedUnityRotation()
    {
        // OpenVR: +90 deg about +Y (right-handed) turns forward (0,0,-1) to (-1,0,0).
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var fwd = new Vector3(0, 0, -1);
        var rotated = Vector3.Transform(fwd, q);
        Near(new Vector3(-1, 0, 0), rotated);

        var qu = CoordinateConversion.OpenVrToUnityRotation(q);
        var fu = CoordinateConversion.OpenVrToUnityPosition(fwd);
        Near(new Vector3(0, 0, 1), fu);
        // In Unity the same physical turn is -90 deg about +Y (turn left): forward (0,0,1) -> (-1,0,0).
        var ru = Vector3.Transform(fu, qu);
        Near(new Vector3(-1, 0, 0), ru);
        Near(CoordinateConversion.OpenVrToUnityPosition(rotated), ru);
    }

    [Fact]
    public void Rotation_IsConsistentWithPositionConversion()
    {
        for (int i = 0; i < 50; i++)
        {
            var q = RandQ(); var v = RandV();
            var a = CoordinateConversion.OpenVrToUnityPosition(Vector3.Transform(v, q));
            var b = Vector3.Transform(CoordinateConversion.OpenVrToUnityPosition(v), CoordinateConversion.OpenVrToUnityRotation(q));
            Near(a, b);
        }
    }

    [Fact]
    public void TrackedPose_RoundTrip_PreservesEverything()
    {
        var p = new TrackedPose(new(1, 2, 3), RandQ(), new(4, 5, 6), new(7, 8, 9), TrackingState.Lost);
        var u = CoordinateConversion.OpenVrToUnity(p);
        Assert.Equal(new Vector3(4, 5, -6), u.Velocity);
        Assert.Equal(new Vector3(-7, -8, 9), u.AngularVelocity);
        Assert.Equal(TrackingState.Lost, u.State);
        var back = CoordinateConversion.UnityToOpenVr(u);
        Assert.Equal(p.Position, back.Position);
        Assert.Equal(p.Rotation, back.Rotation);
        Assert.Equal(p.Velocity, back.Velocity);
        Assert.Equal(p.AngularVelocity, back.AngularVelocity);
    }

    [Fact]
    public void TrackedPose_NullVelocities_StayNull()
    {
        var u = CoordinateConversion.OpenVrToUnity(TrackedPose.Identity);
        Assert.Null(u.Velocity);
        Assert.Null(u.AngularVelocity);
    }
}

