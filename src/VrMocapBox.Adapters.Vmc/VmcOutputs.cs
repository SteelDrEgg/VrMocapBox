using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>
/// Base of the VMC outputs: an <see cref="IOutput"/> driven by the "vmc" transmitter through <see cref="IOscOutput"/>.
/// Subclasses write the messages of one merged frame and return how many entries they sent.
/// </summary>
public abstract class VmcOutput : IOutput, IOscOutput
{
    private readonly RateMeter _meter = new();
    private volatile bool _running;

    /// <summary>Time source for the frame rate (tests replace it).</summary>
    internal Func<long> Clock { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp;
    private int _entryCount;
    private long _errors;

    protected VmcOutput(string id, string name, string kind, DataType inputType)
    {
        Id = id;
        Name = name;
        Kind = kind;
        InputType = inputType;
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public DataType InputType { get; }
    public string? ProtocolId => "vmc";

    public OutputStatus Status => _running
        ? new OutputStatus(EndpointState.Running, null, _meter.Read(Clock()), Volatile.Read(ref _entryCount), Interlocked.Read(ref _errors))
        : OutputStatus.Stopped;

    public void Start() => _running = true;
    public void Stop() => _running = false;
    public virtual JsonElement GetSettings() => VmcCodec.EmptySettings();
    public virtual bool AcceptsEntry(EntryKey entry) => true;
    public void Dispose() => Stop();

    public void Encode(Frame frame, IOscSink sink)
    {
        int n;
        try { n = EncodeEntries(frame, sink); }
        catch { Interlocked.Increment(ref _errors); throw; }
        Volatile.Write(ref _entryCount, n);
        _meter.Add(Clock());
    }

    /// <summary>Writes the messages of <paramref name="frame"/> and returns the number of entries sent.</summary>
    protected abstract int EncodeEntries(Frame frame, IOscSink sink);

    /// <summary>Sends <c>s:name fff:position ffff:rotation</c>. <paramref name="args"/> is a scratch array of 8 (one output = one thread).</summary>
    protected static void AddPose(IOscSink sink, string address, OscArg[] args, string name, in RigidTransform t)
    {
        args[0] = OscArg.String(name);
        args[1] = OscArg.Float(t.Position.X);
        args[2] = OscArg.Float(t.Position.Y);
        args[3] = OscArg.Float(t.Position.Z);
        args[4] = OscArg.Float(t.Rotation.X);
        args[5] = OscArg.Float(t.Rotation.Y);
        args[6] = OscArg.Float(t.Rotation.Z);
        args[7] = OscArg.Float(t.Rotation.W);
        sink.Add(address, args);
    }
}

/// <summary>Kind <c>vmc-pose</c>: <c>Root/Pos</c> (name "root") and one <c>Bone/Pos</c> per present bone.</summary>
public sealed class VmcPoseOutput : VmcOutput
{
    private readonly OscArg[] _args = new OscArg[8];

    public VmcPoseOutput(string id, string name) : base(id, name, VmcPoseInput.KindName, PoseType.Instance) { }

    protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        var pose = (PoseFrame)frame;
        int n = 0;
        if (pose.TryGetRoot(out var root)) { AddPose(sink, VmcAddresses.RootPos, _args, "root", root); n++; }
        for (int i = 0; i < PoseType.BoneCount; i++)
        {
            var bone = (HumanBone)i;
            if (!pose.TryGetBone(bone, out var t)) continue;
            AddPose(sink, VmcAddresses.BonePos, _args, PoseType.EntryNames[i], t);
            n++;
        }
        return n;
    }
}

/// <summary>Kind <c>vmc-tracker</c>: <c>Hmd/Pos</c>, <c>Con/Pos</c> or <c>Tra/Pos</c> per tracker with <see cref="TrackingState.Ok"/>.</summary>
public sealed class VmcTrackerOutput : VmcOutput
{
    private readonly OscArg[] _args = new OscArg[8];

    public VmcTrackerOutput(string id, string name) : base(id, name, VmcTrackerInput.KindName, TrackerType.Instance) { }

    protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        var trackers = (TrackerFrame)frame;
        int n = 0;
        foreach (var serial in trackers.Serials)
        {
            if (!trackers.TryGet(serial, out var e) || e.Pose.State != TrackingState.Ok) continue;
            string address = e.Class switch
            {
                DeviceClass.Hmd => VmcAddresses.HmdPos,
                DeviceClass.Controller => VmcAddresses.ConPos,
                _ => VmcAddresses.TraPos,
            };
            AddPose(sink, address, _args, serial, new RigidTransform(e.Pose.Position, e.Pose.Rotation));
            n++;
        }
        return n;
    }
}

/// <summary>Kind <c>vmc</c>: forwards every present raw message unchanged.</summary>
public sealed class VmcRawOutput : VmcOutput
{
    public VmcRawOutput(string id, string name) : base(id, name, VmcRawInput.KindName, VmcRawType.Instance) { }

    protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        var raw = (VmcRawFrame)frame;
        int n = 0;
        foreach (var key in raw.Entries)
        {
            if (!raw.TryGet(key.Name, out var m)) continue;
            sink.Add(m);
            n++;
        }
        return n;
    }
}

/// <summary>Settings of <see cref="VmcFaceOutput"/>: the spelling of the ARKit names.</summary>
public sealed record VmcFaceOutputSettings(PerfectSyncNaming Naming = PerfectSyncNaming.Unity)
{
    public const string NamingKey = "naming";

    public static VmcFaceOutputSettings FromJson(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(NamingKey, out var n) && n.ValueKind == JsonValueKind.String
            && Enum.TryParse<PerfectSyncNaming>(n.GetString(), ignoreCase: true, out var naming) && Enum.IsDefined(naming))
            return new VmcFaceOutputSettings(naming);
        return new VmcFaceOutputSettings();
    }

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(new Dictionary<string, object> { [NamingKey] = Naming.ToString().ToLowerInvariant() });
}

/// <summary>
/// Kind <c>vmc-face</c>: Perfect Sync. One <c>/VMC/Ext/Blend/Val</c> per ARKit blendshape derivable from the face (<see cref="PerfectSync"/>),
/// spelled as <see cref="VmcFaceOutputSettings.Naming"/>; the framer adds <c>Blend/Apply</c>. The head is not accepted (that is a pose bone):
/// <see cref="AcceptsEntry"/> keeps it from being routed here.
/// </summary>
public sealed class VmcFaceOutput : VmcOutput
{
    private readonly float[] _values = new float[PerfectSync.Count];
    private readonly bool[] _present = new bool[PerfectSync.Count];
    private readonly OscArg[] _args = new OscArg[2];

    public VmcFaceOutput(string id, string name, JsonElement settings) : base(id, name, VmcFaceInput.KindName, FaceType.Instance)
        => Settings = VmcFaceOutputSettings.FromJson(settings);

    public VmcFaceOutputSettings Settings { get; }
    public override JsonElement GetSettings() => Settings.ToJson();

    public override bool AcceptsEntry(EntryKey entry) => entry.Name != FaceType.HeadName;

    protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        int n = PerfectSync.FromFace((FaceFrame)frame, _values, _present);
        for (int i = 0; i < _values.Length; i++)
        {
            if (!_present[i]) continue;
            _args[0] = OscArg.String(PerfectSync.NameOf(i, Settings.Naming));
            _args[1] = OscArg.Float(_values[i]);
            sink.Add(VmcAddresses.BlendVal, _args);
        }
        return n;
    }
}
