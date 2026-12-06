using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;

namespace VrMocapBox.Core;

/// <summary>
/// Latest-value snapshot table of one source. Each slot has its own lock; values are small structs.
/// Timestamps are <see cref="Stopwatch.GetTimestamp"/> ticks.
/// </summary>
public sealed class ChannelStore
{
    private sealed class Slot<T> where T : struct
    {
        public readonly object Lock = new();
        public T Value;
        public long Timestamp;
        public bool HasValue;
    }

    private readonly ConcurrentDictionary<ChannelPath, Slot<TrackedPose>> _poses = new();
    private readonly ConcurrentDictionary<ChannelPath, Slot<BoneLocal>> _bones = new();
    private readonly ConcurrentDictionary<ChannelPath, Slot<float>> _scalars = new();
    private readonly ConcurrentDictionary<ChannelPath, ChannelDescriptor> _descriptors = new();
    private readonly object _declLock = new();
    private volatile ChannelDescriptor[] _channels = [];

    /// <summary>Raised (outside any lock) when new channels were declared or the store was cleared.</summary>
    public event Action? ChannelsChanged;

    private long _handlerErrors;

    /// <summary>Number of exceptions thrown by <see cref="ChannelsChanged"/> handlers (swallowed).</summary>
    public long HandlerErrorCount => Interlocked.Read(ref _handlerErrors);

    private void RaiseChannelsChanged()
    {
        var h = ChannelsChanged;
        if (h is null) return;
        foreach (var d in h.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception) { Interlocked.Increment(ref _handlerErrors); }
        }
    }

    /// <summary>Snapshot of all declared channels, in declaration order.</summary>
    public IReadOnlyList<ChannelDescriptor> Channels => _channels;

    public bool TryGetDescriptor(ChannelPath path, out ChannelDescriptor descriptor)
        => _descriptors.TryGetValue(path, out descriptor!);

    /// <summary>Declares a channel without writing a value.</summary>
    public void Declare(ChannelDescriptor d)
    {
        switch (d.Type)
        {
            case ChannelType.TrackedPose: GetSlot(_poses, d); break;
            case ChannelType.BoneLocal: GetSlot(_bones, d); break;
            case ChannelType.Scalar: GetSlot(_scalars, d); break;
            default: throw new ArgumentOutOfRangeException(nameof(d));
        }
    }

    /// <summary>
    /// Replaces the descriptor of an already declared channel with <paramref name="metadata"/> (same path and type, same list position).
    /// Raises <see cref="ChannelsChanged"/> only when the metadata actually differs. Returns the new descriptor, or null if the channel is unknown.
    /// </summary>
    public ChannelDescriptor? UpdateMetadata(ChannelPath path, ChannelMetadata metadata)
    {
        ChannelDescriptor updated;
        lock (_declLock)
        {
            if (!_descriptors.TryGetValue(path, out var old)) return null;
            if (old.Metadata == metadata) return old;
            updated = old with { Metadata = metadata };
            _descriptors[path] = updated;
            var arr = (ChannelDescriptor[])_channels.Clone();
            int i = Array.FindIndex(arr, c => c.Path == path);
            if (i >= 0) arr[i] = updated;
            _channels = arr;
        }
        RaiseChannelsChanged();
        return updated;
    }

    public void WritePose(ChannelDescriptor d, in TrackedPose v) => Write(_poses, d, ChannelType.TrackedPose, v);
    public void WriteBone(ChannelDescriptor d, in BoneLocal v) => Write(_bones, d, ChannelType.BoneLocal, v);
    public void WriteScalar(ChannelDescriptor d, float v) => Write(_scalars, d, ChannelType.Scalar, v);

    /// <summary>
    /// Atomically patches the velocity of an existing pose without refreshing its timestamp. Only applies if a pose exists
    /// and is not older than <paramref name="maxAgeTicks"/> relative to <paramref name="nowTicks"/>.
    /// </summary>
    public bool TryPatchPoseVelocity(ChannelPath p, Vector3 linear, Vector3 angular, long nowTicks, long maxAgeTicks)
    {
        if (!_poses.TryGetValue(p, out var slot)) return false;
        lock (slot.Lock)
        {
            if (!slot.HasValue || nowTicks - slot.Timestamp > maxAgeTicks) return false;
            slot.Value.Velocity = linear;
            slot.Value.AngularVelocity = angular;
            return true;
        }
    }

    public bool TryReadPose(ChannelPath p, out TrackedPose v, out long timestampTicks) => TryRead(_poses, p, out v, out timestampTicks);
    public bool TryReadBone(ChannelPath p, out BoneLocal v, out long timestampTicks) => TryRead(_bones, p, out v, out timestampTicks);
    public bool TryReadScalar(ChannelPath p, out float v, out long timestampTicks) => TryRead(_scalars, p, out v, out timestampTicks);

    /// <summary>Removes all channels and values.</summary>
    public void Clear()
    {
        bool had;
        lock (_declLock)
        {
            had = _channels.Length > 0;
            _poses.Clear();
            _bones.Clear();
            _scalars.Clear();
            _descriptors.Clear();
            _channels = [];
        }
        if (had) RaiseChannelsChanged();
    }

    private void Write<T>(ConcurrentDictionary<ChannelPath, Slot<T>> dict, ChannelDescriptor d, ChannelType type, in T v) where T : struct
    {
        if (d.Type != type) throw new ArgumentException($"Descriptor type {d.Type} does not match {type}.", nameof(d));
        var slot = GetSlot(dict, d);
        long now = Stopwatch.GetTimestamp();
        lock (slot.Lock)
        {
            slot.Value = v;
            slot.Timestamp = now;
            slot.HasValue = true;
        }
    }

    private static bool TryRead<T>(ConcurrentDictionary<ChannelPath, Slot<T>> dict, ChannelPath p, out T v, out long ts) where T : struct
    {
        if (dict.TryGetValue(p, out var slot))
        {
            lock (slot.Lock)
            {
                if (slot.HasValue)
                {
                    v = slot.Value;
                    ts = slot.Timestamp;
                    return true;
                }
            }
        }
        v = default;
        ts = 0;
        return false;
    }

    private Slot<T> GetSlot<T>(ConcurrentDictionary<ChannelPath, Slot<T>> dict, ChannelDescriptor d) where T : struct
    {
        if (dict.TryGetValue(d.Path, out var existing)) return existing;
        Slot<T> slot;
        bool added = false;
        lock (_declLock)
        {
            if (_descriptors.TryGetValue(d.Path, out var other) && other.Type != d.Type)
                throw new InvalidOperationException($"Channel '{d.Path}' is already declared as {other.Type}.");
            slot = dict.GetOrAdd(d.Path, _ => new Slot<T>());
            if (_descriptors.TryAdd(d.Path, d))
            {
                var old = _channels;
                var next = new ChannelDescriptor[old.Length + 1];
                old.CopyTo(next, 0);
                next[^1] = d;
                _channels = next;
                added = true;
            }
        }
        if (added) RaiseChannelsChanged();
        return slot;
    }
}
