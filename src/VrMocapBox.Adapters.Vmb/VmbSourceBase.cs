using System.Numerics;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// Shared behaviour of the VMB inputs: Hello/version check, "publish on End", malformed-message and rate statistics.
/// The receiver calls <see cref="HandleMessage"/> / <see cref="EndPacket"/> on one thread; status is read from others.
/// </summary>
public abstract class VmbSourceBase<TFrame> : ISource, IOscInput where TFrame : Frame
{
    private static readonly JsonElement EmptySettings = JsonDocument.Parse("{}").RootElement.Clone();

    private readonly RateMeter _rate = new();
    private volatile bool _running;
    private volatile string? _remoteVersion; // version of the sender while it differs from ours
    private long _malformed;
    private long _dropped;
    private bool _handledInPacket;
    private bool _dirty;

    internal VmbSourceBase(string id, string name, DataType type)
    {
        Id = id;
        Name = name;
        Store = new FrameStore<TFrame>(type);
    }

    public string Id { get; }
    public string Name { get; }
    public abstract string Kind { get; }
    public string? ProtocolId => VmbAddresses.ProtocolId;
    public FrameStore Frames => Store;

    protected FrameStore<TFrame> Store { get; }

    /// <summary>Messages with a known address but wrong arguments.</summary>
    public long MalformedCount => Interlocked.Read(ref _malformed);

    /// <summary>Messages dropped because of a limit (unknown bone names, too many devices).</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>The sender's version while it differs from <see cref="VmbAddresses.Version"/>, else null.</summary>
    public string? VersionMismatch => _remoteVersion;

    /// <summary>Locale key of the "{0} dropped" status text.</summary>
    protected abstract string DroppedMessageKey { get; }

    public SourceStatus Status
    {
        get
        {
            if (!_running) return SourceStatus.Stopped;
            double rate = _rate.Rate;
            if (_remoteVersion is { } v)
                return new SourceStatus(EndpointState.Error, L.F("vmb.status.version_mismatch", v, VmbAddresses.Version), rate);
            var parts = new List<string>(2);
            long malformed = MalformedCount, dropped = DroppedCount;
            if (malformed > 0) parts.Add(L.F("vmb.status.malformed", malformed));
            if (dropped > 0) parts.Add(L.F(DroppedMessageKey, dropped));
            return new SourceStatus(EndpointState.Running, parts.Count == 0 ? null : string.Join("; ", parts), rate);
        }
    }

    public void Start()
    {
        _remoteVersion = null;
        _rate.Reset();
        _running = true;
    }

    public void Stop() => _running = false;

    public void Dispose() => Stop();

    public JsonElement GetSettings() => EmptySettings;

    public bool HandleMessage(OscMessage message, long nowTicks)
    {
        if (message.Address == VmbAddresses.Hello)
        {
            _handledInPacket = true;
            if (!_running) return true;
            if (message.TryGetString(0, out var version) && message.Count == 1)
                _remoteVersion = version == VmbAddresses.Version ? null : version;
            else Interlocked.Increment(ref _malformed);
            return true;
        }
        if (!Handles(message.Address)) return false;
        _handledInPacket = true;
        if (!_running || _remoteVersion != null) return true;
        if (!Decode(message, nowTicks)) Interlocked.Increment(ref _malformed);
        return true;
    }

    public void EndPacket(long nowTicks)
    {
        if (!_handledInPacket) return;
        _handledInPacket = false;
        _rate.Add();
    }

    /// <summary>True for the addresses of this input's type (not Hello).</summary>
    protected abstract bool Handles(string address);

    /// <summary>Decodes one message of this type. Returns false when the arguments are malformed.</summary>
    protected abstract bool Decode(OscMessage message, long nowTicks);

    /// <summary>Call after changing the working frame; the next <see cref="PublishIfDirty"/> publishes it.</summary>
    protected void MarkDirty() => _dirty = true;

    /// <summary>Called on the type's End message: makes the working frame visible when something changed.</summary>
    protected void PublishIfDirty()
    {
        if (!_dirty) return;
        _dirty = false;
        Store.Publish();
    }

    protected void CountDropped() => Interlocked.Increment(ref _dropped);

    protected static bool TryVector(OscMessage m, int index, out Vector3 v)
    {
        v = default;
        if (!m.TryGetFloat(index, out float x) || !m.TryGetFloat(index + 1, out float y) || !m.TryGetFloat(index + 2, out float z)) return false;
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return false;
        v = new Vector3(x, y, z);
        return true;
    }

    protected static bool TryQuaternion(OscMessage m, int index, out Quaternion q)
    {
        q = default;
        if (!m.TryGetFloat(index, out float x) || !m.TryGetFloat(index + 1, out float y)
            || !m.TryGetFloat(index + 2, out float z) || !m.TryGetFloat(index + 3, out float w)) return false;
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(w)) return false;
        q = new Quaternion(x, y, z, w);
        return true;
    }

    /// <summary>Reads position (3 floats) and rotation (4 floats) starting at <paramref name="index"/>.</summary>
    protected static bool TryTransform(OscMessage m, int index, out RigidTransform t)
    {
        t = default;
        if (!TryVector(m, index, out var p) || !TryQuaternion(m, index + 3, out var q)) return false;
        t = new RigidTransform(p, q);
        return true;
    }
}
