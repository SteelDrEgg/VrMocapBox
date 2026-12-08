using System.Diagnostics;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.OscTransport;

/// <summary>
/// Generic OSC/UDP receiver: one socket, dispatches every packet to all attached <see cref="IOscInput"/>s. Each message goes to every
/// input in attach order; once the whole packet is delivered every input gets exactly one <see cref="IOscInput.EndPacket"/>.
/// A message counts as unknown when no input recognised it and it is not one of the protocol's control addresses.
/// </summary>
public sealed class OscReceiver : IReceiver
{
    /// <summary>Maximum number of distinct unknown addresses remembered.</summary>
    public const int MaxUnknownAddresses = 32;

    private static readonly IReadOnlySet<string> NoAddresses = new HashSet<string>();

    private readonly object _gate = new();
    private readonly IReadOnlySet<string> _control;
    private readonly SortedSet<string> _unknownAddresses = new(StringComparer.Ordinal);
    private readonly object _unknownGate = new();
    private volatile IOscInput[] _inputs = [];
    private readonly Dictionary<ISource, IOscInput> _attached = new();
    private UdpOscReceiver? _udp;
    private EndpointState _state = EndpointState.Stopped;
    private string? _message;
    private long _packets, _unknown, _inputErrors;
    private long _packetStartTicks;
    private bool _disposed;

    // Rate measurement (sampled on Status reads, at most once per second).
    private long _rateTicks;

    /// <summary>Time source for the packet rate (tests replace it).</summary>
    internal Func<long> Clock { get; init; } = Stopwatch.GetTimestamp;
    private long _ratePackets;
    private double _rate;

    public OscReceiver(string id, string protocolId, ReceiverSettings settings, IReadOnlySet<string>? controlAddresses = null)
    {
        Id = id;
        ProtocolId = protocolId;
        Settings = settings;
        _control = controlAddresses ?? NoAddresses;
    }

    public string Id { get; }
    public string ProtocolId { get; }
    public ReceiverSettings Settings { get; }

    /// <summary>Actual bound port after Start (differs from the setting when it is 0 = ephemeral); -1 when not running.</summary>
    public int LocalPort { get { lock (_gate) return _udp?.LocalPort ?? -1; } }

    /// <summary>Exceptions thrown by inputs (swallowed and counted).</summary>
    public long InputErrorCount => Interlocked.Read(ref _inputErrors);

    public ReceiverStatus Status
    {
        get
        {
            EndpointState state;
            string? message;
            lock (_gate) { state = _state; message = _message; }
            string[] unknown;
            lock (_unknownGate) unknown = _unknownAddresses.ToArray();
            return new ReceiverStatus(state, message, SampleRate(state), Interlocked.Read(ref _unknown), unknown);
        }
    }

    private double SampleRate(EndpointState state)
    {
        lock (_gate)
        {
            if (state != EndpointState.Running) return 0;
            long now = Clock();
            long packets = Interlocked.Read(ref _packets);
            double elapsed = (now - _rateTicks) / (double)Stopwatch.Frequency;
            if (elapsed >= 1.0)
            {
                _rate = (packets - _ratePackets) / elapsed;
                _rateTicks = now;
                _ratePackets = packets;
            }
            return _rate;
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _udp != null) return;
            UdpOscReceiver udp;
            try
            {
                udp = new UdpOscReceiver(Settings.Port, Settings.LoopbackOnly);
                udp.PacketStarted += OnPacketStarted;
                udp.MessageReceived += OnMessage;
                udp.PacketCompleted += OnPacketCompleted;
                udp.Start();
            }
            catch (Exception ex)
            {
                string reason = ex.InnerException?.Message ?? ex.Message;
                _state = EndpointState.Error;
                _message = L.F("osctransport.receiver.bind_failed", Settings.Port, reason);
                return;
            }

            Interlocked.Exchange(ref _packets, 0);
            Interlocked.Exchange(ref _unknown, 0);
            lock (_unknownGate) _unknownAddresses.Clear();
            _ratePackets = 0;
            _rateTicks = Clock();
            _rate = 0;
            _udp = udp;
            _state = EndpointState.Running;
            _message = L.F(Settings.LoopbackOnly ? "osctransport.receiver.listening_local" : "osctransport.receiver.listening", udp.LocalPort);
        }
    }

    public void Stop()
    {
        UdpOscReceiver? udp;
        lock (_gate)
        {
            udp = _udp;
            _udp = null;
            _state = EndpointState.Stopped;
            _message = null;
        }
        // Outside the lock: Stop joins the receive thread, which may be waiting for nothing here but must never deadlock with Status.
        udp?.Dispose();
    }

    public void Attach(ISource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source is not IOscInput input)
            throw new ArgumentException($"Source '{source.Id}' ({source.GetType().Name}) does not implement {nameof(IOscInput)}.", nameof(source));
        lock (_gate)
        {
            if (_attached.ContainsKey(source)) return;
            _attached[source] = input;
            _inputs = [.. _inputs, input];
        }
    }

    public void Detach(ISource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (!_attached.Remove(source, out var input)) return;
            _inputs = _inputs.Where(i => !ReferenceEquals(i, input)).ToArray();
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        Stop();
    }

    private void OnPacketStarted()
    {
        _packetStartTicks = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _packets);
    }

    private void OnMessage(OscMessage message, System.Net.IPEndPoint from)
    {
        long now = _packetStartTicks;
        bool known = false;
        foreach (var input in _inputs)
        {
            try { known |= input.HandleMessage(message, now); }
            catch { Interlocked.Increment(ref _inputErrors); }
        }
        if (known || _control.Contains(message.Address)) return;
        CountUnknown(message.Address);
    }

    private void OnPacketCompleted(bool wellFormed)
    {
        long now = _packetStartTicks;
        if (!wellFormed) CountUnknown(null);
        foreach (var input in _inputs)
        {
            try { input.EndPacket(now); }
            catch { Interlocked.Increment(ref _inputErrors); }
        }
    }

    private void CountUnknown(string? address)
    {
        Interlocked.Increment(ref _unknown);
        if (address == null) return;
        lock (_unknownGate)
        {
            if (_unknownAddresses.Count < MaxUnknownAddresses) _unknownAddresses.Add(address);
        }
    }
}
