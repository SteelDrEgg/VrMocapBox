using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Sends frames as VMC protocol OSC bundles over UDP.</summary>
public sealed class VmcOutput : IOutput
{
    public const string KindName = "vmc";

    private static readonly IReadOnlySet<ChannelType> Accepted =
        new HashSet<ChannelType> { ChannelType.TrackedPose, ChannelType.BoneLocal, ChannelType.Scalar };

    private readonly object _lock = new();
    private readonly VmcOutputSettings _settings;
    private readonly OscBundleBuilder _builder;
    private readonly OscArg[] _args = new OscArg[8];
    private readonly Dictionary<ChannelPath, string> _leafCache = new(); // guarded by _lock; avoids a Substring per channel per frame
    private readonly Dictionary<ChannelPath, long> _devInfoSent = new(); // guarded by _lock; last DevInfo send time per device
    private readonly long _devInfoInterval = Stopwatch.Frequency; // ~1 s
    private UdpOscSender? _sender;
    private long _startTicks;
    private volatile OutputStatus _status = OutputStatus.Stopped;
    private long _windowStart, _windowFrames;
    private double _fps;
    private int _channelCount;
    private long _sendErrors;
    private bool _disposed;

    public VmcOutput(string id, string name, JsonElement settings)
    {
        Id = id;
        Name = name;
        _settings = VmcOutputSettings.Parse(settings);
        _builder = new OscBundleBuilder(_settings.MaxDatagramSize);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => KindName;
    public double RateHz => _settings.RateHz;
    public IReadOnlySet<ChannelType> AcceptedTypes => Accepted;

    public OutputStatus Status => _status with
    {
        FramesPerSecond = Volatile.Read(ref _fps),
        ChannelCount = Volatile.Read(ref _channelCount),
        ErrorCount = Interlocked.Read(ref _sendErrors) + (_sender?.SendErrors ?? 0),
    };

    public JsonElement GetSettings() => _settings.ToJson();

    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sender is not null) return;
            try
            {
                _sender = new UdpOscSender(_settings.Host, _settings.Port);
            }
            catch (Exception ex)
            {
                _status = new OutputStatus(EndpointState.Error, L.F("vmc.status.cannot_send", _settings.Host, _settings.Port, ex.Message));
                throw;
            }
            _startTicks = Stopwatch.GetTimestamp();
            _devInfoSent.Clear();
            _windowStart = _startTicks;
            _windowFrames = 0;
            Volatile.Write(ref _fps, 0);
            _status = new OutputStatus(EndpointState.Running, L.F("vmc.status.sending", _settings.Host, _settings.Port));
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            var s = _sender;
            _sender = null;
            if (s is not null)
            {
                Interlocked.Add(ref _sendErrors, s.SendErrors);
                s.Dispose();
            }
            Volatile.Write(ref _fps, 0);
            if (s is not null || _status.State != EndpointState.Error) _status = OutputStatus.Stopped;
        }
    }

    public void Dispose()
    {
        Stop();
        lock (_lock) _disposed = true;
    }

    public void Send(OutputFrame frame)
    {
        lock (_lock)
        {
            var sender = _sender;
            if (sender is null) return;
            Encode(frame);
            foreach (var d in _builder.Flush())
                sender.Send(d.Span);

            Volatile.Write(ref _channelCount, frame.Count);
            long now = Stopwatch.GetTimestamp();
            _windowFrames++;
            if (now - _windowStart >= Stopwatch.Frequency)
            {
                Volatile.Write(ref _fps, _windowFrames * (double)Stopwatch.Frequency / (now - _windowStart));
                _windowStart = now;
                _windowFrames = 0;
            }
        }
    }

    /// <summary>Builds the datagrams of <paramref name="frame"/> into the builder (also used by tests via <see cref="EncodeToDatagrams"/>).</summary>
    private void Encode(OutputFrame frame)
    {
        var b = _builder;
        b.Reset();
        var a = _args;

        foreach (var (d, p) in frame.Poses)
        {
            if (d.Path.IsRoot && p.State == TrackingState.Ok)
            {
                a[0] = "root";
                FillPose(a, 1, p.Position, p.Rotation);
                b.AddMessage(VmcAddresses.RootPos, a.AsSpan(0, 8));
            }
        }
        foreach (var (d, v) in frame.Bones)
        {
            a[0] = LeafOf(d.Path);
            FillPose(a, 1, v.Position, v.Rotation);
            b.AddMessage(VmcAddresses.BonePos, a.AsSpan(0, 8));
        }
        long nowTicks = Stopwatch.GetTimestamp();
        foreach (var (d, p) in frame.Poses)
        {
            if (d.Path.IsRoot || p.State != TrackingState.Ok) continue;
            a[0] = SerialOf(d);
            FillPose(a, 1, p.Position, p.Rotation);
            string addr = d.Metadata.DeviceClass switch
            {
                DeviceClass.Hmd => VmcAddresses.HmdPos,
                DeviceClass.Controller => VmcAddresses.ConPos,
                _ => VmcAddresses.TraPos,
            };
            b.AddMessage(addr, a.AsSpan(0, 8));
        }
        if (_settings.SendVelocity)
        {
            foreach (var (d, p) in frame.Poses)
            {
                if (d.Path.IsRoot || p.State != TrackingState.Ok || p.Velocity is not Vector3 lin) continue;
                var ang = p.AngularVelocity ?? Vector3.Zero;
                a[0] = SerialOf(d);
                a[1] = lin.X; a[2] = lin.Y; a[3] = lin.Z;
                a[4] = ang.X; a[5] = ang.Y; a[6] = ang.Z;
                b.AddMessage(VmcAddresses.TraVel, a.AsSpan(0, 7));
            }
        }
        // Device info (class + display name): immediately the first time a device is seen, then about once per second.
        foreach (var (d, p) in frame.Poses)
        {
            if (!d.Path.IsDevice || p.State != TrackingState.Ok) continue;
            if (_devInfoSent.TryGetValue(d.Path, out long last) && nowTicks - last < _devInfoInterval) continue;
            _devInfoSent[d.Path] = nowTicks;
            string serial = SerialOf(d);
            a[0] = serial;
            a[1] = (int)d.Metadata.DeviceClass;
            a[2] = d.Metadata.DisplayName ?? serial;
            b.AddMessage(VmcAddresses.DevInfo, a.AsSpan(0, 3));
        }
        foreach (var (d, v) in frame.Scalars)
        {
            a[0] = LeafOf(d.Path);
            a[1] = v;
            b.AddMessage(VmcAddresses.BlendVal, a.AsSpan(0, 2));
        }
        if (frame.Scalars.Count > 0)
            b.AddMessage(VmcAddresses.BlendApply, ReadOnlySpan<OscArg>.Empty);

        a[0] = (float)Stopwatch.GetElapsedTime(_startTicks).TotalSeconds;
        b.AddMessage(VmcAddresses.Time, a.AsSpan(0, 1));
        a[0] = 1;
        b.AddMessage(VmcAddresses.Ok, a.AsSpan(0, 1));
    }

    /// <summary>Encodes a frame without sending it (testing helper). Output need not be started.</summary>
    public IReadOnlyList<byte[]> EncodeToDatagrams(OutputFrame frame)
    {
        lock (_lock)
        {
            if (_startTicks == 0) _startTicks = Stopwatch.GetTimestamp();
            Encode(frame);
            return _builder.Flush().Select(m => m.ToArray()).ToList();
        }
    }

    private string LeafOf(ChannelPath p)
    {
        if (!_leafCache.TryGetValue(p, out var leaf)) _leafCache[p] = leaf = p.Leaf;
        return leaf;
    }

    private string SerialOf(ChannelDescriptor d)
    {
        if (!string.IsNullOrEmpty(d.Metadata.Serial)) return d.Metadata.Serial!;
        return d.Path.IsDevice ? LeafOf(d.Path) : d.Path.Value;
    }

    private static void FillPose(OscArg[] a, int i, Vector3 p, Quaternion q)
    {
        a[i] = p.X; a[i + 1] = p.Y; a[i + 2] = p.Z;
        a[i + 3] = q.X; a[i + 4] = q.Y; a[i + 5] = q.Z; a[i + 6] = q.W;
    }
}
