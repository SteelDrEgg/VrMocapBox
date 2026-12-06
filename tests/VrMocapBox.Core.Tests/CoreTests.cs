using System.Diagnostics;
using System.Numerics;
using VrMocapBox.Core;

namespace VrMocapBox.Core.Tests;

public class ChannelStoreTests
{
    private static readonly ChannelDescriptor Pose = new(new("Device/A"), ChannelType.TrackedPose);
    private static readonly ChannelDescriptor Bone = new(ChannelPath.Body("Hips"), ChannelType.BoneLocal);
    private static readonly ChannelDescriptor Scalar = new(ChannelPath.Face("JawOpen"), ChannelType.Scalar);

    [Fact]
    public void WriteThenRead_ReturnsValueAndTimestamp()
    {
        var s = new ChannelStore();
        long before = Stopwatch.GetTimestamp();
        s.WritePose(Pose, new TrackedPose(new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(4, 5, 6)));
        s.WriteBone(Bone, new BoneLocal(Vector3.One, Quaternion.Identity));
        s.WriteScalar(Scalar, 0.5f);
        long after = Stopwatch.GetTimestamp();

        Assert.True(s.TryReadPose(Pose.Path, out var p, out var t1));
        Assert.Equal(new Vector3(1, 2, 3), p.Position);
        Assert.Equal(new Vector3(4, 5, 6), p.Velocity);
        Assert.InRange(t1, before, after);
        Assert.True(s.TryReadBone(Bone.Path, out var b, out _));
        Assert.Equal(Vector3.One, b.Position);
        Assert.True(s.TryReadScalar(Scalar.Path, out var f, out _));
        Assert.Equal(0.5f, f);
    }

    [Fact]
    public void Read_UnknownOrWrongType_ReturnsFalse()
    {
        var s = new ChannelStore();
        s.WriteScalar(Scalar, 1f);
        Assert.False(s.TryReadPose(Scalar.Path, out _, out _));
        Assert.False(s.TryReadScalar(new ChannelPath("Face/Nope"), out _, out _));
    }

    [Fact]
    public void Overwrite_UpdatesValueAndTimestamp()
    {
        var s = new ChannelStore();
        s.WriteScalar(Scalar, 1f);
        s.TryReadScalar(Scalar.Path, out _, out var t1);
        Thread.Sleep(5);
        s.WriteScalar(Scalar, 2f);
        s.TryReadScalar(Scalar.Path, out var v, out var t2);
        Assert.Equal(2f, v);
        Assert.True(t2 > t1);
    }

    [Fact]
    public void ChannelsChanged_FiresOnlyForNewChannels()
    {
        var s = new ChannelStore();
        int n = 0;
        s.ChannelsChanged += () => n++;
        s.WriteScalar(Scalar, 1f);
        s.WriteScalar(Scalar, 2f);
        Assert.Equal(1, n);
        s.WritePose(Pose, TrackedPose.Identity);
        Assert.Equal(2, n);
        Assert.Equal(2, s.Channels.Count);
    }

    [Fact]
    public void ChannelsChanged_IsRaisedOutsideLocks()
    {
        var s = new ChannelStore();
        // Re-entrant access from the handler from another thread must not deadlock.
        s.ChannelsChanged += () => Task.Run(() => s.Channels.Count).Wait(2000);
        s.WriteScalar(Scalar, 1f);
        Assert.Single(s.Channels);
    }

    [Fact]
    public void ConflictingTypeForPath_Throws()
    {
        var s = new ChannelStore();
        s.WriteScalar(Scalar, 1f);
        Assert.Throws<InvalidOperationException>(() => s.WriteBone(new ChannelDescriptor(Scalar.Path, ChannelType.BoneLocal), BoneLocal.Identity));
    }

    [Fact]
    public void Clear_RemovesEverything()
    {
        var s = new ChannelStore();
        s.WriteScalar(Scalar, 1f);
        s.Clear();
        Assert.Empty(s.Channels);
        Assert.False(s.TryReadScalar(Scalar.Path, out _, out _));
    }

    [Fact]
    public void ConcurrentWriters_DoNotTearValues()
    {
        var s = new ChannelStore();
        var d = new ChannelDescriptor(new("Device/T"), ChannelType.TrackedPose);
        bool torn = false;
        using var cts = new CancellationTokenSource(200);
        var w = Task.Run(() => { float i = 0; while (!cts.IsCancellationRequested) { i++; s.WritePose(d, new TrackedPose(new Vector3(i, i, i), Quaternion.Identity)); } });
        var r = Task.Run(() => { while (!cts.IsCancellationRequested) if (s.TryReadPose(d.Path, out var p, out _) && (p.Position.X != p.Position.Y || p.Position.Y != p.Position.Z)) torn = true; });
        Task.WaitAll(w, r);
        Assert.False(torn);
    }
}

public class RoutingTableTests
{
    private static ChannelPath[] P(params string[] s) => s.Select(x => new ChannelPath(x)).ToArray();

    [Fact]
    public void Apply_NoConflict_AddsRoutes()
    {
        var t = new RoutingTable();
        int changed = 0; t.Changed += () => changed++;
        t.Apply("o", "s1", P("Body/Hips", "Body/Head"), ConflictResolution.SkipAll);
        Assert.Equal("s1", t.GetSource("o", new("Body/Hips")));
        Assert.Equal(2, t.GetRoutesForOutput("o").Count);
        Assert.Equal(2, t.GetRoutesForSource("s1").Count);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void FindConflicts_ReportsOnlyOtherSources()
    {
        var t = new RoutingTable();
        t.Apply("o", "s1", P("a", "b"), ConflictResolution.ReplaceAll);
        var c = t.FindConflicts("o", "s2", P("a", "b", "c"));
        Assert.Equal(2, c.Count);
        Assert.All(c, x => Assert.Equal("s1", x.ExistingSourceId));
        Assert.Empty(t.FindConflicts("o", "s1", P("a", "b")));
    }

    [Fact]
    public void ReplaceAll_TakesOverConflicts()
    {
        var t = new RoutingTable();
        t.Apply("o", "s1", P("a", "b"), ConflictResolution.ReplaceAll);
        t.Apply("o", "s2", P("a", "c"), ConflictResolution.ReplaceAll);
        Assert.Equal("s2", t.GetSource("o", new("a")));
        Assert.Equal("s1", t.GetSource("o", new("b")));
        Assert.Equal("s2", t.GetSource("o", new("c")));
    }

    [Fact]
    public void SkipAll_KeepsExistingButAddsFree()
    {
        var t = new RoutingTable();
        t.Apply("o", "s1", P("a"), ConflictResolution.ReplaceAll);
        t.Apply("o", "s2", P("a", "c"), ConflictResolution.SkipAll);
        Assert.Equal("s1", t.GetSource("o", new("a")));
        Assert.Equal("s2", t.GetSource("o", new("c")));
    }

    [Fact]
    public void Manual_ReplacesOnlyReplaceSet()
    {
        var t = new RoutingTable();
        t.Apply("o", "s1", P("a", "b"), ConflictResolution.ReplaceAll);
        t.Apply("o", "s2", P("a", "b"), ConflictResolution.Manual, new HashSet<ChannelPath> { new("b") });
        Assert.Equal("s1", t.GetSource("o", new("a")));
        Assert.Equal("s2", t.GetSource("o", new("b")));
        t.Apply("o", "s3", P("a"), ConflictResolution.Manual); // null set -> none replaced
        Assert.Equal("s1", t.GetSource("o", new("a")));
    }

    [Fact]
    public void Remove_Output_Source()
    {
        var t = new RoutingTable();
        t.Apply("o1", "s1", P("a", "b"), ConflictResolution.ReplaceAll);
        t.Apply("o2", "s1", P("a"), ConflictResolution.ReplaceAll);
        t.Apply("o2", "s2", P("b"), ConflictResolution.ReplaceAll);
        t.Remove("o1", new("a"));
        Assert.Null(t.GetSource("o1", new("a")));
        t.RemoveSource("s1");
        Assert.Empty(t.GetRoutesForOutput("o1"));
        Assert.Equal("s2", t.GetSource("o2", new("b")));
        t.RemoveOutput("o2");
        Assert.Empty(t.GetRoutesForOutput("o2"));
        Assert.Empty(t.GetRoutesForSource("s2"));
    }

    [Fact]
    public void Validate_WarnsWhenRootAndHipsDiffer()
    {
        var t = new RoutingTable();
        t.Apply("o", "s1", P("Root"), ConflictResolution.ReplaceAll);
        t.Apply("o", "s2", P("Body/Hips"), ConflictResolution.ReplaceAll);
        Assert.Single(t.Validate("o"));
        t.Apply("o", "s1", P("Body/Hips"), ConflictResolution.ReplaceAll);
        Assert.Empty(t.Validate("o"));
        Assert.Empty(t.Validate("other"));
    }

    [Fact]
    public void ConcurrentReadersAndWriters_Work()
    {
        var t = new RoutingTable();
        using var cts = new CancellationTokenSource(150);
        var w = Task.Run(() => { int i = 0; while (!cts.IsCancellationRequested) t.Apply("o", "s" + (i++ % 3), P("a", "b", "c"), ConflictResolution.ReplaceAll); });
        var r = Task.Run(() => { while (!cts.IsCancellationRequested) { foreach (var x in t.GetRoutesForOutput("o")) _ = x.SourceId; } });
        Task.WaitAll(w, r);
    }
}

public class ConverterRegistryTests
{
    [Fact]
    public void SameTypeConnects_DifferentDoesNotByDefault()
    {
        var r = new ConverterRegistry();
        foreach (var t in Enum.GetValues<ChannelType>()) Assert.True(r.CanConnect(t, t));
        Assert.False(r.CanConnect(ChannelType.Scalar, ChannelType.TrackedPose));
        Assert.False(r.CanConnect(ChannelType.BoneLocal, ChannelType.TrackedPose));
    }

    [Fact]
    public void RegisteredConverter_Connects_OneDirection()
    {
        var r = new ConverterRegistry();
        r.Register(new TestConverter(ChannelType.Scalar, ChannelType.BoneLocal));
        Assert.True(r.CanConnect(ChannelType.Scalar, ChannelType.BoneLocal));
        Assert.False(r.CanConnect(ChannelType.BoneLocal, ChannelType.Scalar));
    }

    [Fact]
    public void BoneLocalToTrackedPose_IsForbidden()
    {
        var r = new ConverterRegistry();
        Assert.Throws<InvalidOperationException>(() => r.Register(new TestConverter(ChannelType.BoneLocal, ChannelType.TrackedPose)));
        Assert.False(r.CanConnect(ChannelType.BoneLocal, ChannelType.TrackedPose));
    }

    [Fact]
    public void SameTypeConverter_Rejected()
        => Assert.Throws<ArgumentException>(() => new ConverterRegistry().Register(new TestConverter(ChannelType.Scalar, ChannelType.Scalar)));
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

public class ChannelGroupingTests
{
    private static string J(string p) => string.Join("/", ChannelGrouping.GetGroupPath(new ChannelPath(p)));

    [Theory]
    [InlineData("Root", "Body")]
    [InlineData("Body/Hips", "Body")]
    [InlineData("Body/Head", "Body")]
    [InlineData("Body/LeftHand", "Body/LeftArm")]
    [InlineData("Body/RightShoulder", "Body/RightArm")]
    [InlineData("Body/LeftIndexProximal", "Body/LeftArm/Fingers/Index")]
    [InlineData("Body/RightThumbDistal", "Body/RightArm/Fingers/Thumb")]
    [InlineData("Body/RightLittleIntermediate", "Body/RightArm/Fingers/Little")]
    [InlineData("Body/LeftUpperLeg", "Body/LeftLeg")]
    [InlineData("Body/RightToes", "Body/RightLeg")]
    [InlineData("Device/LHR-1", "Devices")]
    [InlineData("Param/X", "Params")]
    [InlineData("Face/EyeBlinkLeft", "Face/Eyes")]
    [InlineData("Face/BrowDownLeft", "Face/Brows")]
    [InlineData("Face/MouthSmileLeft", "Face/Mouth")]
    [InlineData("Face/JawOpen", "Face/Mouth")]
    [InlineData("Face/CheekPuff", "Face/Mouth")]
    [InlineData("Face/TongueOut", "Face/Mouth")]
    [InlineData("Face/A", "Face/Other")]
    public void GroupPaths(string path, string expected) => Assert.Equal(expected, J(path));

    [Fact]
    public void HumanBones_All_HasUniqueBones_AndAllGroup()
    {
        Assert.Equal(55, HumanBones.All.Count);
        Assert.Equal(HumanBones.All.Count, HumanBones.All.Distinct().Count());
        Assert.Contains("LeftIndexIntermediate", HumanBones.All);
        Assert.Contains("UpperChest", HumanBones.All);
        foreach (var b in HumanBones.All) Assert.StartsWith("Body", J("Body/" + b));
    }
}

public class EngineTests
{
    private static ChannelDescriptor D(string p, ChannelType t) => new(new ChannelPath(p), t);

    private static (Engine e, FakeSource s, FakeOutput o) Setup(params ChannelType[] accepted)
    {
        var e = new Engine();
        var s = new FakeSource("s");
        var o = new FakeOutput("o", 100, accepted);
        e.AddSource(s); e.AddOutput(o);
        return (e, s, o);
    }

    [Fact]
    public void BuildFrame_ResolvesRoutedChannelsOnly()
    {
        var (e, s, _) = Setup();
        s.Store.WriteScalar(D("Face/JawOpen", ChannelType.Scalar), 0.7f);
        s.Store.WriteScalar(D("Face/Other", ChannelType.Scalar), 0.1f);
        s.Store.WriteBone(D("Body/Hips", ChannelType.BoneLocal), BoneLocal.Identity);
        s.Store.WritePose(D("Root", ChannelType.TrackedPose), TrackedPose.Identity);
        e.Routes.Apply("o", "s", [new("Face/JawOpen"), new("Body/Hips"), new("Root"), new("Body/Missing")], ConflictResolution.ReplaceAll);

        var f = e.BuildFrame("o", Stopwatch.GetTimestamp());
        Assert.Single(f.Scalars);
        Assert.Equal(0.7f, f.Scalars[0].Value);
        Assert.Single(f.Bones);
        Assert.Single(f.Poses);
    }

    [Fact]
    public void BuildFrame_UsesRoutedSource()
    {
        var e = new Engine();
        var a = new FakeSource("a"); var b = new FakeSource("b");
        e.AddSource(a); e.AddSource(b); e.AddOutput(new FakeOutput("o"));
        a.Store.WriteScalar(D("Face/X", ChannelType.Scalar), 1f);
        b.Store.WriteScalar(D("Face/X", ChannelType.Scalar), 2f);
        e.Routes.Apply("o", "b", [new("Face/X")], ConflictResolution.ReplaceAll);
        var f = e.BuildFrame("o", Stopwatch.GetTimestamp());
        Assert.Equal(2f, Assert.Single(f.Scalars).Value);
    }

    [Fact]
    public void BuildFrame_SkipsTimedOutChannels()
    {
        var (e, s, _) = Setup();
        e.ChannelTimeout = TimeSpan.FromSeconds(1);
        s.Store.WriteScalar(D("Face/X", ChannelType.Scalar), 1f);
        e.Routes.Apply("o", "s", [new("Face/X")], ConflictResolution.ReplaceAll);
        long now = Stopwatch.GetTimestamp();
        Assert.Single(e.BuildFrame("o", now + Stopwatch.Frequency / 2).Scalars);
        Assert.Empty(e.BuildFrame("o", now + Stopwatch.Frequency * 2).Scalars);
    }

    [Fact]
    public void BuildFrame_SkipsTypesOutputDoesNotAccept()
    {
        var (e, s, _) = Setup(ChannelType.Scalar);
        s.Store.WriteScalar(D("Face/X", ChannelType.Scalar), 1f);
        s.Store.WriteBone(D("Body/Hips", ChannelType.BoneLocal), BoneLocal.Identity);
        s.Store.WritePose(D("Root", ChannelType.TrackedPose), TrackedPose.Identity);
        e.Routes.Apply("o", "s", [new("Face/X"), new("Body/Hips"), new("Root")], ConflictResolution.ReplaceAll);
        var f = e.BuildFrame("o", Stopwatch.GetTimestamp());
        Assert.Single(f.Scalars);
        Assert.Empty(f.Bones);
        Assert.Empty(f.Poses);
    }

    [Fact]
    public void BuildFrame_UnknownOutput_IsEmpty()
        => Assert.Equal(0, new Engine().BuildFrame("nope", 0).Count);

    [Fact]
    public void RemoveSource_RemovesRoutes()
    {
        var (e, _, _) = Setup();
        e.Routes.Apply("o", "s", [new("Root")], ConflictResolution.ReplaceAll);
        e.RemoveSource("s");
        Assert.Empty(e.Routes.GetRoutesForOutput("o"));
        Assert.Empty(e.Sources);
    }

    [Fact]
    public void DuplicateIds_Rejected()
    {
        var (e, _, _) = Setup();
        Assert.Throws<ArgumentException>(() => e.AddSource(new FakeSource("s")));
        Assert.Throws<ArgumentException>(() => e.AddOutput(new FakeOutput("o")));
    }

    [Fact]
    public void StartStop_SendsAtRoughlyConfiguredRate()
    {
        var (e, s, o) = Setup();
        s.Store.WriteScalar(D("Face/X", ChannelType.Scalar), 1f);
        e.Routes.Apply("o", "s", [new("Face/X")], ConflictResolution.ReplaceAll);
        e.Start();
        Assert.True(s.Started);
        Assert.True(o.Started);
        Thread.Sleep(300);
        e.Stop();
        int n = o.SendCount;
        Assert.InRange(n, 15, 45); // nominal ~30
        Assert.False(o.Started);
        Assert.NotNull(o.Last);
        Thread.Sleep(100);
        Assert.Equal(n, o.SendCount); // really stopped
        e.Dispose();
    }

    [Fact]
    public void SendExceptions_AreReported_AndThreadSurvives()
    {
        var (e, _, o) = Setup();
        o.ThrowOnSend = true;
        int faults = 0;
        e.OutputFaulted += (_, _) => Interlocked.Increment(ref faults);
        e.Start();
        Thread.Sleep(200);
        o.ThrowOnSend = false;
        int before = o.SendCount;
        Thread.Sleep(150);
        e.Stop();
        Assert.True(faults > 3);
        Assert.True(e.GetRunStats("o") is null); // runners cleared after Stop
        Assert.True(o.SendCount > before + 3);
        e.Dispose();
    }

    [Fact]
    public void AddAndRemoveOutput_WhileRunning()
    {
        var (e, _, o1) = Setup();
        e.Start();
        var o2 = new FakeOutput("o2", 100);
        e.AddOutput(o2);
        Thread.Sleep(200);
        Assert.True(o2.Started);
        Assert.True(o2.SendCount > 5);
        Assert.NotNull(e.GetRunStats("o2"));
        e.RemoveOutput("o2");
        int n = o2.SendCount;
        Thread.Sleep(100);
        Assert.Equal(n, o2.SendCount);
        Assert.False(o2.Started);
        Assert.True(o1.SendCount > 5);
        e.Dispose();
    }

    [Fact]
    public void AddSource_WhileRunning_StartsIt()
    {
        var e = new Engine();
        e.Start();
        var s = new FakeSource("late");
        e.AddSource(s);
        Assert.True(s.Started);
        e.Dispose();
    }

    [Fact]
    public void HighResolutionTimer_WaitsUntilTarget()
    {
        using var t = new HighResolutionTimer();
        long target = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 50; // 20 ms
        t.WaitUntil(target);
        long late = Stopwatch.GetTimestamp() - target;
        Assert.True(late >= 0);
        Assert.True(late < Stopwatch.Frequency / 20); // < 50 ms late
    }

    [Fact]
    public void HighResolutionTimer_Cancellation_ReturnsPromptly()
    {
        // Measured from the moment the token is actually cancelled: the CancellationTokenSource timer runs on the thread pool
        // and can fire late on a busy CI runner, which says nothing about how quickly WaitUntil notices the cancellation.
        using var t = new HighResolutionTimer();
        using var cts = new CancellationTokenSource(30);
        long cancelledAt = 0;
        using var reg = cts.Token.Register(() => Interlocked.Exchange(ref cancelledAt, Stopwatch.GetTimestamp()));
        var sw = Stopwatch.StartNew();
        t.WaitUntil(Stopwatch.GetTimestamp() + Stopwatch.Frequency * 10, cts.Token);
        long returnedAt = Stopwatch.GetTimestamp();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "WaitUntil ignored the cancellation");
        Assert.True(cts.IsCancellationRequested, "WaitUntil returned before the token was cancelled");
        // the callback runs right after the token flips, possibly just after WaitUntil already returned
        Assert.True(SpinWait.SpinUntil(() => Interlocked.Read(ref cancelledAt) != 0, TimeSpan.FromSeconds(5)));
        long cancelled = Interlocked.Read(ref cancelledAt);
        Assert.True(Stopwatch.GetElapsedTime(cancelled, returnedAt) < TimeSpan.FromMilliseconds(500)); // checks at least every 50 ms
    }
}

public class ProfileTests
{
    private static AdapterRegistry Registry()
    {
        var r = new AdapterRegistry();
        r.Register(new FakeFactory(true));
        r.Register(new FakeFactory(false));
        return r;
    }

    [Fact]
    public void Registry_FindsBySide_AndRejectsDuplicates()
    {
        var r = Registry();
        Assert.True(r.Find("fake", true)!.IsSource);
        Assert.False(r.Find("FAKE", false)!.IsSource);
        Assert.Null(r.Find("other", true));
        Assert.Throws<ArgumentException>(() => r.Register(new FakeFactory(true)));
    }

    [Fact]
    public void Serialize_Deserialize_RoundTrip()
    {
        var settings = System.Text.Json.JsonDocument.Parse("{\"port\":39540}").RootElement.Clone();
        var cfg = new ProfileConfig(
            [new("s1", "vmc", "Gloves", settings)],
            [new("o1", "vmc", "Warudo", settings)],
            [new("o1", "Body/Hips", "s1")], 2.5);
        string json = ProfileSerializer.Serialize(cfg);
        Assert.Contains("\"channelTimeoutSeconds\": 2.5", json);
        Assert.Contains("\"outputId\"", json);
        var back = ProfileSerializer.Deserialize(json);
        Assert.Equal(2.5, back.ChannelTimeoutSeconds);
        Assert.Equal("s1", back.Sources[0].Id);
        Assert.Equal(39540, back.Sources[0].Settings.GetProperty("port").GetInt32());
        Assert.Equal(new RouteConfig("o1", "Body/Hips", "s1"), back.Routes[0]);
    }

    [Fact]
    public void Serialize_UndefinedSettings_BecomesEmptyObject()
    {
        var cfg = new ProfileConfig([new("s", "fake", "S", default)], [], []);
        var back = ProfileSerializer.Deserialize(ProfileSerializer.Serialize(cfg));
        Assert.Equal(System.Text.Json.JsonValueKind.Object, back.Sources[0].Settings.ValueKind);
    }

    [Fact]
    public void Build_CreatesEndpointsAndRoutes_AndCaptureRoundTrips()
    {
        var cfg = new ProfileConfig(
            [new("s", "fake", "S", default)], [new("o", "fake", "O", default)],
            [new("o", "Root", "s"), new("o", "Body/Hips", "s")], 3);
        using var e = ProfileSerializer.Build(cfg, Registry(), out var warnings);
        Assert.Empty(warnings);
        Assert.Single(e.Sources);
        Assert.Single(e.Outputs);
        Assert.Equal(TimeSpan.FromSeconds(3), e.ChannelTimeout);
        Assert.Equal("s", e.Routes.GetSource("o", new("Root")));

        var cap = ProfileSerializer.Capture(e);
        Assert.Equal(3, cap.ChannelTimeoutSeconds);
        Assert.Equal(2, cap.Routes.Count);
        Assert.Equal(1, cap.Sources[0].Settings.GetProperty("port").GetInt32());
        Assert.Equal("x", cap.Outputs[0].Settings.GetProperty("host").GetString());
        Assert.Equal("fake", cap.Sources[0].Kind);
    }

    [Fact]
    public void Build_UnknownKindsAndDanglingRoutes_ProduceWarnings()
    {
        var cfg = new ProfileConfig(
            [new("s", "fake", "S", default), new("x", "mystery", "X", default)],
            [new("o", "fake", "O", default)],
            [new("o", "Root", "x"), new("o", "Body/Hips", "s")]);
        using var e = ProfileSerializer.Build(cfg, Registry(), out var warnings);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("mystery"));
        Assert.Single(e.Sources);
        Assert.Single(e.Routes.GetRoutesForOutput("o"));
    }
}

public class ReviewFixTests
{
    [Fact]
    public void ChannelsChanged_throwing_handler_is_swallowed_and_others_still_run()
    {
        var s = new ChannelStore();
        int ok = 0;
        s.ChannelsChanged += () => throw new InvalidOperationException("bad handler");
        s.ChannelsChanged += () => ok++;
        s.Declare(new ChannelDescriptor(new("Device/A"), ChannelType.TrackedPose));
        s.Clear();
        Assert.Equal(2, ok);
        Assert.Equal(2, s.HandlerErrorCount);
    }

    [Fact]
    public void TryPatchPoseVelocity_keeps_timestamp()
    {
        var s = new ChannelStore();
        var d = new ChannelDescriptor(new("Device/A"), ChannelType.TrackedPose);
        Assert.False(s.TryPatchPoseVelocity(d.Path, Vector3.One, Vector3.One, 0, 100));
        s.WritePose(d, TrackedPose.Identity);
        s.TryReadPose(d.Path, out _, out var ts0);
        Assert.True(s.TryPatchPoseVelocity(d.Path, Vector3.One, Vector3.UnitX, ts0 + 10, 100));
        Assert.False(s.TryPatchPoseVelocity(d.Path, Vector3.One, Vector3.UnitX, ts0 + 1000, 100)); // too old
        s.TryReadPose(d.Path, out var p, out var ts1);
        Assert.Equal(ts0, ts1);
        Assert.Equal(Vector3.One, p.Velocity);
    }

    [Fact]
    public void BuildFrame_reuse_clears_and_refills()
    {
        using var e = new Engine();
        var src = new FakeSource("s");
        var o = new FakeOutput("o");
        e.AddSource(src); e.AddOutput(o);
        var d = new ChannelDescriptor(new("Device/A"), ChannelType.TrackedPose);
        src.Store.WritePose(d, TrackedPose.Identity);
        e.Routes.Apply("o", "s", [d.Path], ConflictResolution.ReplaceAll);
        var frame = new OutputFrame();
        long now = Stopwatch.GetTimestamp();
        Assert.Same(frame, e.BuildFrame("o", now, frame));
        Assert.Single(frame.Poses);
        e.BuildFrame("o", now, frame);
        Assert.Single(frame.Poses);
        e.BuildFrame("o", now + Stopwatch.Frequency * 10, frame); // stale -> empty
        Assert.Empty(frame.Poses);
    }

    [Fact]
    public void Profile_timeout_is_clamped()
    {
        var cfg = new ProfileConfig([], [], [], 0);
        using var e1 = ProfileSerializer.Build(cfg, new AdapterRegistry());
        Assert.Equal(0.05, e1.ChannelTimeout.TotalSeconds, 6);
        using var e2 = ProfileSerializer.Build(cfg with { ChannelTimeoutSeconds = 1e9 }, new AdapterRegistry());
        Assert.Equal(3600, e2.ChannelTimeout.TotalSeconds, 6);
    }

    [Fact]
    public void Engine_start_stop_concurrent_does_not_throw_or_leak_runners()
    {
        using var e = new Engine();
        var o = new FakeOutput("o", 200);
        e.AddOutput(o);
        var tasks = Enumerable.Range(0, 4).Select(i => Task.Run(() =>
        {
            for (int k = 0; k < 20; k++) { e.Start(); e.Stop(); }
        })).ToArray();
        Task.WaitAll(tasks);
        e.Stop();
        Assert.False(e.IsRunning);
        Assert.Null(e.GetRunStats("o"));
    }

    [Fact]
    public void HighResolutionTimer_subms_wait_is_accurate_and_does_not_hang()
    {
        using var t = new HighResolutionTimer();
        for (int i = 0; i < 20; i++)
        {
            long target = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2000; // +0.5 ms
            t.WaitUntil(target);
            Assert.True(Stopwatch.GetTimestamp() >= target);
        }
    }
}
