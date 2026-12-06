using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Receives VMC protocol over UDP and decodes it into a <see cref="ChannelStore"/>.</summary>
public sealed class VmcSource : ISource
{
    public const string KindName = "vmc";
    private const int MaxUnknownAddresses = 32;
    /// <summary>Maximum distinct channels (bones + blendshapes + devices) one source will create; further new names are dropped.</summary>
    public const int MaxChannels = 2048;

    private sealed class VelocityEntry
    {
        public Vector3 Linear, Angular;
        public long Timestamp;
    }

    private readonly object _lifecycle = new();
    private readonly ConcurrentDictionary<string, ChannelDescriptor> _boneDescs = new();
    private readonly ConcurrentDictionary<string, ChannelDescriptor> _faceDescs = new();
    private readonly ConcurrentDictionary<string, ChannelDescriptor> _deviceDescs = new();
    private readonly ConcurrentDictionary<string, VelocityEntry> _velocities = new();
    private readonly ConcurrentDictionary<string, ChannelMetadata> _devInfo = new();
    private readonly ConcurrentDictionary<string, byte> _unknownAddresses = new();
    private readonly ChannelDescriptor _rootDesc = new(ChannelPath.Root, ChannelType.TrackedPose, new ChannelMetadata("Root"));
    private readonly long _velocityMaxAge = Stopwatch.Frequency / 10; // 100 ms
    private readonly VmcSourceSettings _settings;

    private UdpOscReceiver? _receiver;
    private Timer? _rateTimer;
    private long _lastPackets;
    private long _lastRateTicks;
    private long _unknownCount;
    private int _channelTotal;
    private long _droppedChannels;
    private volatile SourceStatus _status = SourceStatus.Stopped;
    private double _pps;
    private bool _disposed;

    public VmcSource(string id, string name, JsonElement settings)
    {
        Id = id;
        Name = name;
        _settings = VmcSourceSettings.Parse(settings);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => KindName;
    public ChannelStore Store { get; } = new();
    public int Port => _settings.Port;

    /// <summary>Actual UDP port after Start (differs from the setting when 0 = ephemeral); -1 when not running.</summary>
    public int LocalPort => _receiver?.LocalPort ?? -1;

    /// <summary>Distinct unknown addresses seen (capped), for diagnostics.</summary>
    public IReadOnlyCollection<string> UnknownAddresses => _unknownAddresses.Keys.ToArray();

    /// <summary>Messages dropped because the per-source channel cap (<see cref="MaxChannels"/>) was reached.</summary>
    public long DroppedChannelCount => Interlocked.Read(ref _droppedChannels);

    public SourceStatus Status => _status with { RatePerSecond = Volatile.Read(ref _pps), UnknownAddressCount = Interlocked.Read(ref _unknownCount) };

    public JsonElement GetSettings() => _settings.ToJson();

    public void Start()
    {
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_receiver is not null) return;
            _status = new SourceStatus(EndpointState.Starting);
            UdpOscReceiver rx;
            try
            {
                rx = new UdpOscReceiver(_settings.Port, _settings.LoopbackOnly);
                rx.MessageReceived += OnMessage;
                rx.Start();
            }
            catch (OscBindException ex)
            {
                _status = new SourceStatus(EndpointState.Error, L.F("vmc.status.cannot_listen", _settings.Port, ex.InnerException?.Message ?? ex.Message));
                return;
            }
            catch (Exception ex)
            {
                _status = new SourceStatus(EndpointState.Error, L.F("vmc.status.cannot_start", _settings.Port, ex.Message));
                return;
            }
            _receiver = rx;
            _lastPackets = 0;
            _lastRateTicks = Stopwatch.GetTimestamp();
            Volatile.Write(ref _pps, 0);
            _rateTimer = new Timer(_ => UpdateRate(), null, 500, 500);
            _status = new SourceStatus(EndpointState.Running, L.F("vmc.status.listening", rx.LocalPort));
        }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            _rateTimer?.Dispose();
            _rateTimer = null;
            var rx = _receiver;
            _receiver = null;
            if (rx is not null)
            {
                rx.MessageReceived -= OnMessage;
                try { rx.Dispose(); } catch (Exception) { }
            }
            Volatile.Write(ref _pps, 0);
            if (_status.State != EndpointState.Error || rx is not null)
                _status = SourceStatus.Stopped;
        }
    }

    public void Dispose()
    {
        lock (_lifecycle) { if (_disposed) return; }
        Stop();
        lock (_lifecycle) _disposed = true;
    }

    private void UpdateRate()
    {
        var rx = _receiver;
        if (rx is null) return;
        long now = Stopwatch.GetTimestamp();
        long packets = rx.PacketsReceived;
        double dt = (now - _lastRateTicks) / (double)Stopwatch.Frequency;
        if (dt <= 0) return;
        Volatile.Write(ref _pps, (packets - _lastPackets) / dt);
        _lastPackets = packets;
        _lastRateTicks = now;
    }

    private void OnMessage(OscMessage m, System.Net.IPEndPoint from) => Decode(m);

    /// <summary>Decodes one message into the store (called on the receive thread; public for testing).</summary>
    public void Decode(OscMessage m)
    {
        string a = m.Address;
        switch (a)
        {
            case VmcAddresses.BonePos:
                if (TryPose(m, 0, out var name, out var bp, out var br))
                {
                    var d = GetDesc(_boneDescs, name, static n => new ChannelDescriptor(ChannelPath.Body(n), ChannelType.BoneLocal, new ChannelMetadata(n)));
                    if (d is not null) Store.WriteBone(d, new BoneLocal(bp, br));
                }
                else CountBad();
                break;
            case VmcAddresses.RootPos:
                if (TryPose(m, 0, out _, out var rp, out var rr))
                    Store.WritePose(_rootDesc, new TrackedPose(rp, rr));
                else CountBad();
                break;
            case VmcAddresses.BlendVal:
                if (m.TryGetString(0, out var bn) && !string.IsNullOrEmpty(bn) && m.TryGetFloat(1, out var bv))
                {
                    var d = GetDesc(_faceDescs, bn, static n => new ChannelDescriptor(ChannelPath.Face(n), ChannelType.Scalar, new ChannelMetadata(n)));
                    if (d is not null) Store.WriteScalar(d, bv);
                }
                else CountBad();
                break;
            case VmcAddresses.HmdPos:
                DecodeDevice(m, DeviceClass.Hmd);
                break;
            case VmcAddresses.ConPos:
                DecodeDevice(m, DeviceClass.Controller);
                break;
            case VmcAddresses.TraPos:
                DecodeDevice(m, DeviceClass.Tracker);
                break;
            case VmcAddresses.TraVel:
                DecodeVelocity(m);
                break;
            case VmcAddresses.DevInfo:
                DecodeDevInfo(m);
                break;
            case VmcAddresses.Ok:
            case VmcAddresses.Time:
            case VmcAddresses.BlendApply:
                break;
            default:
                if (a.EndsWith("/Local", StringComparison.Ordinal) && a.StartsWith("/VMC/Ext/", StringComparison.Ordinal)) break;
                Interlocked.Increment(ref _unknownCount);
                if (_unknownAddresses.Count < MaxUnknownAddresses) _unknownAddresses.TryAdd(a, 0);
                break;
        }
    }

    private ChannelDescriptor? GetDesc(ConcurrentDictionary<string, ChannelDescriptor> dict, string key, Func<string, ChannelDescriptor> make)
    {
        if (dict.TryGetValue(key, out var d)) return d;
        if (Volatile.Read(ref _channelTotal) >= MaxChannels)
        {
            Interlocked.Increment(ref _droppedChannels);
            return null;
        }
        var created = make(key);
        if (dict.TryAdd(key, created))
        {
            Interlocked.Increment(ref _channelTotal);
            return created;
        }
        return dict[key];
    }

    private void CountBad() => Interlocked.Increment(ref _unknownCount);

    private static bool TryPose(OscMessage m, int first, out string name, out Vector3 pos, out Quaternion rot)
    {
        pos = default; rot = Quaternion.Identity; name = "";
        if (!m.TryGetString(first, out var s) || string.IsNullOrEmpty(s)) return false;
        name = s;
        if (!m.TryGetFloat(first + 1, out var px) || !m.TryGetFloat(first + 2, out var py) || !m.TryGetFloat(first + 3, out var pz)) return false;
        if (!m.TryGetFloat(first + 4, out var qx) || !m.TryGetFloat(first + 5, out var qy) || !m.TryGetFloat(first + 6, out var qz) || !m.TryGetFloat(first + 7, out var qw)) return false;
        pos = new Vector3(px, py, pz);
        rot = new Quaternion(qx, qy, qz, qw);
        if (rot.LengthSquared() < 1e-12f) rot = Quaternion.Identity;
        return true;
    }

    private void DecodeDevice(OscMessage m, DeviceClass cls)
    {
        if (!TryPose(m, 0, out var serial, out var pos, out var rot)) { CountBad(); return; }
        var d = GetDesc(_deviceDescs, serial, s => new ChannelDescriptor(ChannelPath.Device(s), ChannelType.TrackedPose,
            _devInfo.TryGetValue(s, out var info) ? info : new ChannelMetadata(s, s, cls)));
        if (d is null) return;
        var pose = new TrackedPose(pos, rot);
        if (_velocities.TryGetValue(serial, out var v) && Stopwatch.GetTimestamp() - v.Timestamp <= _velocityMaxAge)
        {
            pose.Velocity = v.Linear;
            pose.AngularVelocity = v.Angular;
        }
        Store.WritePose(d, pose);
    }

    private void DecodeDevInfo(OscMessage m)
    {
        if (!m.TryGetString(0, out var serial) || string.IsNullOrEmpty(serial)
            || !m.TryGetInt(1, out var clsInt) || !m.TryGetString(2, out var display))
        {
            CountBad();
            return;
        }
        var cls = Enum.IsDefined(typeof(DeviceClass), clsInt) ? (DeviceClass)clsInt : DeviceClass.Unknown;
        var meta = new ChannelMetadata(string.IsNullOrEmpty(display) ? serial : display, serial, cls);
        if (!_devInfo.TryGetValue(serial, out var known))
        {
            if (_devInfo.Count >= MaxChannels) return;
            _devInfo[serial] = meta;
        }
        else if (known == meta) { /* unchanged (periodic repeat): fast path, nothing to do */ }
        else _devInfo[serial] = meta;
        // Channel already exists with different metadata -> replace the descriptor (raises ChannelsChanged only on a real change).
        if (_deviceDescs.TryGetValue(serial, out var d) && d.Metadata != meta)
        {
            var u = Store.UpdateMetadata(d.Path, meta);
            if (u is not null) _deviceDescs[serial] = u;
        }
    }

    private void DecodeVelocity(OscMessage m)
    {
        if (!m.TryGetString(0, out var serial) || string.IsNullOrEmpty(serial)
            || !m.TryGetFloat(1, out var lx) || !m.TryGetFloat(2, out var ly) || !m.TryGetFloat(3, out var lz)
            || !m.TryGetFloat(4, out var ax) || !m.TryGetFloat(5, out var ay) || !m.TryGetFloat(6, out var az))
        {
            CountBad();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        if (!_velocities.TryGetValue(serial, out var e))
        {
            if (_velocities.Count >= MaxChannels) { Interlocked.Increment(ref _droppedChannels); return; }
            e = _velocities.GetOrAdd(serial, _ => new VelocityEntry());
        }
        e.Linear = new Vector3(lx, ly, lz);
        e.Angular = new Vector3(ax, ay, az);
        e.Timestamp = now;
        // Vel arrived after Pos: patch the latest pose if it is still fresh. The pose keeps its original timestamp, so a
        // stale pose is not kept alive by velocity messages alone.
        if (_deviceDescs.TryGetValue(serial, out var d))
            Store.TryPatchPoseVelocity(d.Path, e.Linear, e.Angular, now, _velocityMaxAge);
    }
}
