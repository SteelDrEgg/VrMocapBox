using System.Numerics;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Decoding helpers shared by the VMC inputs.</summary>
internal static class VmcCodec
{
    /// <summary>Reads <c>s:name fff:position ffff:rotation</c> (further arguments are ignored). Rejects non-finite numbers.</summary>
    public static bool TryPose(OscMessage m, out string name, out RigidTransform t)
    {
        t = RigidTransform.Identity;
        name = "";
        if (!m.TryGetString(0, out var s) || string.IsNullOrEmpty(s)) return false;
        name = s;
        Span<float> v = stackalloc float[7];
        for (int i = 0; i < 7; i++)
            if (!m.TryGetFloat(i + 1, out v[i]) || !float.IsFinite(v[i])) return false;
        var rot = new Quaternion(v[3], v[4], v[5], v[6]);
        if (rot.LengthSquared() < 1e-12f) rot = Quaternion.Identity;
        t = new RigidTransform(new Vector3(v[0], v[1], v[2]), rot);
        return true;
    }

    public static JsonElement EmptySettings()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}

/// <summary>
/// Base of the VMC inputs: an <see cref="ISource"/> fed by the "vmc" receiver through <see cref="IOscInput"/>. Subclasses decode messages
/// into <see cref="Store"/>'s working frame; the base publishes once per packet when something changed.
/// </summary>
public abstract class VmcInput<TFrame> : ISource, IOscInput where TFrame : Frame
{
    private readonly RateMeter _meter = new();
    private readonly object _gate = new();

    /// <summary>Time source for the packet rate (tests replace it).</summary>
    internal Func<long> Clock { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp;
    private volatile bool _running;
    private bool _dirty;
    private bool _handledInPacket;
    private long _malformed;

    protected VmcInput(string id, string name, string kind, DataType type)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Store = new FrameStore<TFrame>(type);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public string? ProtocolId => "vmc";
    public FrameStore Frames => Store;
    protected FrameStore<TFrame> Store { get; }

    /// <summary>Messages of recognised addresses with wrong arguments.</summary>
    public long MalformedCount => Interlocked.Read(ref _malformed);

    public SourceStatus Status
    {
        get
        {
            if (!_running) return SourceStatus.Stopped;
            return new SourceStatus(EndpointState.Running, BuildMessage(), _meter.Read(Clock()), SourceRateUnit.Packets);
        }
    }

    public void Start()
    {
        Interlocked.Exchange(ref _malformed, 0);
        ResetCounters();
        _meter.Reset();
        _running = true;
    }

    public void Stop() => _running = false;

    public JsonElement GetSettings() => VmcCodec.EmptySettings();

    public bool HandleMessage(OscMessage message, long nowTicks)
    {
        bool recognised = Handle(message, nowTicks, out bool changed);
        if (!recognised) return false;
        _handledInPacket = true;
        if (changed) _dirty = true;
        return true;
    }

    public void EndPacket(long nowTicks)
    {
        if (_dirty) { BeforePublish(nowTicks); Store.Publish(); _dirty = false; }
        if (_handledInPacket) { _meter.Add(Clock()); _handledInPacket = false; }
    }

    /// <summary>
    /// Decodes one message into the working frame. Returns true when the address is known to this input (also when the message was
    /// malformed or ignored); <paramref name="changed"/> is true when the working frame was modified.
    /// </summary>
    protected abstract bool Handle(OscMessage m, long now, out bool changed);

    /// <summary>Called once per packet that changed something, right before the working frame is published.</summary>
    protected virtual void BeforePublish(long now) { }

    /// <summary>Notes of the subclass for the status message (e.g. dropped bone names).</summary>
    protected virtual IEnumerable<string> StatusNotes() => [];

    protected virtual void ResetCounters() { }

    protected void CountMalformed() => Interlocked.Increment(ref _malformed);

    private string? BuildMessage()
    {
        var notes = new List<string>();
        long bad = MalformedCount;
        if (bad > 0) notes.Add(L.F("vmc.status.malformed", bad));
        notes.AddRange(StatusNotes());
        return notes.Count == 0 ? null : string.Join("; ", notes);
    }

    public void Dispose() => Stop();
}

/// <summary>Kind <c>vmc-pose</c>: humanoid pose from <c>/VMC/Ext/Root/Pos</c> and <c>/VMC/Ext/Bone/Pos</c>.</summary>
public sealed class VmcPoseInput : VmcInput<PoseFrame>
{
    public const string KindName = "vmc-pose";
    private long _unknownBones;

    public VmcPoseInput(string id, string name) : base(id, name, KindName, PoseType.Instance) { }

    /// <summary>Bone messages dropped because the bone name is not a Unity HumanBodyBones name.</summary>
    public long UnknownBoneCount => Interlocked.Read(ref _unknownBones);

    protected override bool Handle(OscMessage m, long now, out bool changed)
    {
        changed = false;
        switch (m.Address)
        {
            case VmcAddresses.RootPos:
                if (!VmcCodec.TryPose(m, out _, out var root)) { CountMalformed(); return true; }
                Store.Working.SetRoot(root, now);
                changed = true;
                return true;
            case VmcAddresses.BonePos:
                if (!VmcCodec.TryPose(m, out var boneName, out var t)) { CountMalformed(); return true; }
                if (!PoseType.TryParseBone(boneName, out var bone)) { Interlocked.Increment(ref _unknownBones); return true; }
                Store.Working.SetBone(bone, t, now);
                changed = true;
                return true;
            default:
                return false;
        }
    }

    protected override IEnumerable<string> StatusNotes()
    {
        long n = UnknownBoneCount;
        if (n > 0) yield return L.F("vmc.status.unknown_bones", n);
    }

    protected override void ResetCounters() => Interlocked.Exchange(ref _unknownBones, 0);
}

/// <summary>Kind <c>vmc-tracker</c>: trackers from <c>/VMC/Ext/Hmd|Con|Tra/Pos</c> (the <c>/Local</c> variants are recognised and ignored).</summary>
public sealed class VmcTrackerInput : VmcInput<TrackerFrame>
{
    public const string KindName = "vmc-tracker";
    private long _dropped;

    public VmcTrackerInput(string id, string name) : base(id, name, KindName, TrackerType.Instance) { }

    /// <summary>Trackers dropped because of the device limit (<see cref="TrackerFrame.MaxDevices"/>).</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    protected override bool Handle(OscMessage m, long now, out bool changed)
    {
        changed = false;
        DeviceClass cls;
        switch (m.Address)
        {
            case VmcAddresses.HmdPos: cls = DeviceClass.Hmd; break;
            case VmcAddresses.ConPos: cls = DeviceClass.Controller; break;
            case VmcAddresses.TraPos: cls = DeviceClass.Tracker; break;
            case VmcAddresses.HmdPosLocal or VmcAddresses.ConPosLocal or VmcAddresses.TraPosLocal: return true;
            default: return false;
        }
        if (!VmcCodec.TryPose(m, out var serial, out var t)) { CountMalformed(); return true; }
        var w = Store.Working;
        if (!w.SetInfo(serial, cls, null) || !w.SetPose(serial, new TrackedPose(t.Position, t.Rotation), now))
        {
            Interlocked.Increment(ref _dropped);
            return true;
        }
        changed = true;
        return true;
    }

    protected override IEnumerable<string> StatusNotes()
    {
        long n = DroppedCount;
        if (n > 0) yield return L.F("vmc.status.dropped_devices", n, TrackerFrame.MaxDevices);
    }

    protected override void ResetCounters() => Interlocked.Exchange(ref _dropped, 0);
}

/// <summary>Kind <c>vmc</c>: every non-control message kept as-is (<see cref="VmcRawType"/>).</summary>
public sealed class VmcRawInput : VmcInput<VmcRawFrame>
{
    public const string KindName = "vmc";
    private long _dropped;

    public VmcRawInput(string id, string name) : base(id, name, KindName, VmcRawType.Instance) { }

    /// <summary>Messages dropped because <see cref="VmcRawFrame.MaxKeys"/> keys were already in use.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    protected override bool Handle(OscMessage m, long now, out bool changed)
    {
        changed = false;
        if (VmcAddresses.IsControl(m.Address)) return false;
        if (!Store.Working.Set(VmcRawType.KeyOf(m), m, now))
        {
            Interlocked.Increment(ref _dropped);
            return true;
        }
        changed = true;
        return true;
    }

    protected override IEnumerable<string> StatusNotes()
    {
        long n = DroppedCount;
        if (n > 0) yield return L.F("vmc.status.dropped_keys", n, VmcRawFrame.MaxKeys);
    }

    protected override void ResetCounters() => Interlocked.Exchange(ref _dropped, 0);
}

/// <summary>
/// Kind <c>vmc-face</c>: Perfect Sync. <c>/VMC/Ext/Blend/Val</c> messages named after the 52 ARKit blendshapes (case ignored, so Unity
/// and Apple spellings both match) → face (<see cref="PerfectSync"/>). Other names (VRM presets, custom clips) are ignored.
/// The latest value of every received shape is kept; the face is rebuilt from them once per packet.
/// </summary>
public sealed class VmcFaceInput : VmcInput<FaceFrame>
{
    public const string KindName = "vmc-face";
    private readonly float[] _values = new float[PerfectSync.Count];
    private readonly bool[] _present = new bool[PerfectSync.Count];

    public VmcFaceInput(string id, string name) : base(id, name, KindName, FaceType.Instance) { }

    protected override bool Handle(OscMessage m, long now, out bool changed)
    {
        changed = false;
        if (m.Address != VmcAddresses.BlendVal) return false;
        if (!m.TryGetString(0, out var shape) || !m.TryGetFloat(1, out float v) || !float.IsFinite(v)) { CountMalformed(); return true; }
        if (!PerfectSync.TryIndex(shape, out int i)) return true;
        _values[i] = v;
        _present[i] = true;
        changed = true;
        return true;
    }

    protected override void BeforePublish(long now) => PerfectSync.ToFace(_values, _present, Store.Working, now);
}
