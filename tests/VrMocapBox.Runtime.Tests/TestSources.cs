using System.Numerics;
using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime.Tests;

/// <summary>A source whose published frame the test fills directly (no protocol, no receiver).</summary>
internal class FakeSource<TFrame> : ISource where TFrame : Frame
{
    private readonly string? _protocolId;

    public FakeSource(string id, string name, DataType type, string kind = "fake", string? protocolId = null)
    {
        Id = id;
        Name = name;
        Kind = kind;
        _protocolId = protocolId;
        Store = new FrameStore<TFrame>(type);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public FrameStore<TFrame> Store { get; }
    public FrameStore Frames => Store;
    public string? ProtocolId => _protocolId;
    public SourceStatus Status => new(EndpointState.Running);
    public void Start() { }
    public void Stop() { }
    public virtual JsonElement GetSettings() => JsonDocument.Parse("{}").RootElement.Clone();
    public void Dispose() { }
}

/// <summary>A self-transport source that claims a UDP port in its settings (the factory is <see cref="ClaimingFactory"/>).</summary>
internal sealed class ClaimingSource : FakeSource<TrackerFrame>
{
    private readonly JsonElement _settings;

    public ClaimingSource(string id, string name, JsonElement settings) : base(id, name, TrackerType.Instance, "claim") => _settings = settings;

    public override JsonElement GetSettings() => _settings;
}

internal sealed class ClaimingFactory : IAdapterFactory, IUdpPortClaim
{
    public string Kind => "claim";
    public bool IsSource => true;
    public DataType DataType => TrackerType.Instance;
    public string KindLabel => "Claim";
    public string ShortLabel => "Claim";
    public string DefaultName => "Claim";
    public IReadOnlyList<EndpointField> Fields => [new EndpointField("port", "runtime.transceiver.port", EndpointFieldKind.Int, "39540", IsPort: true)];
    public ISource CreateSource(string id, string name, JsonElement settings) => new ClaimingSource(id, name, settings);
    public IOutput CreateOutput(string id, string name, JsonElement settings) => throw new NotSupportedException();

    public int? ListenPort(JsonElement settings)
        => settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("port", out var p) && p.TryGetInt32(out int n) ? n : null;

    public bool IsLoopbackOnly(JsonElement settings)
        => settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("loopbackOnly", out var l) && l.ValueKind == JsonValueKind.True;
}

internal static class Fakes
{
    public static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static FakeSource<TrackerFrame> Tracker(string id, string name, params string[] serials)
    {
        var s = new FakeSource<TrackerFrame>(id, name, TrackerType.Instance, "fake-tracker");
        foreach (var serial in serials) SetTracker(s, serial);
        return s;
    }

    public static FakeSource<PoseFrame> Pose(string id, string name, params string[] entries)
    {
        var s = new FakeSource<PoseFrame>(id, name, PoseType.Instance, "fake-pose");
        SetPose(s, entries);
        return s;
    }

    public static void SetTracker(FakeSource<TrackerFrame> s, string serial, DeviceClass cls = DeviceClass.Tracker, string? displayName = null)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        s.Store.Working.SetPose(serial, new TrackedPose(new Vector3(1, 2, 3), Quaternion.Identity), now);
        s.Store.Working.SetInfo(serial, cls, displayName);
        s.Store.Publish();
    }

    /// <summary>Makes the named entries ("Root" or bone names) of the pose present.</summary>
    public static void SetPose(FakeSource<PoseFrame> s, params string[] entries)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var e in entries)
        {
            if (e == PoseType.RootName) s.Store.Working.SetRoot(RigidTransform.Identity, now);
            else s.Store.Working.SetBone(Enum.Parse<HumanBone>(e), RigidTransform.Identity, now);
        }
        s.Store.Publish();
    }

    /// <summary>The key of a pose entry by name ("Root", "Hips", …).</summary>
    public static EntryKey Key(string entry)
    {
        Assert.True(PoseType.Instance.TryGetKey(entry, out var k));
        return k;
    }

    public static EntryKey[] Poses(params string[] entries) => entries.Select(Key).ToArray();
}
