using System.Diagnostics;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.OscTransport;

/// <summary>
/// Generic OSC/UDP transmitter: each tick lets every attached <see cref="IOscOutput"/> encode into one bundle builder, applies the
/// protocol framer once (after all outputs) and sends the resulting datagrams. Messages whose first argument is a string are tracked
/// per (address, argument) to detect two outputs writing the same entry (reported through <see cref="TransmitterStatus.Conflicts"/>).
/// </summary>
public sealed class OscTransmitter : ITransmitter
{
    private static readonly long ConflictWindowTicks = 2 * Stopwatch.Frequency;

    /// <summary>Time source for the rate and the conflict window (tests replace it).</summary>
    internal Func<long> Clock { get; init; } = Stopwatch.GetTimestamp;

    private readonly IOscFramer? _framer;
    private readonly TickSink _sink;
    private readonly object _encodeGate = new();
    private readonly object _gate = new();
    private readonly Dictionary<(string Key, string First, string Second), (EntryConflict Conflict, long LastSeen)> _conflicts = new();
    private UdpOscSender? _sender;
    private EndpointState _state = EndpointState.Stopped;
    private string? _lastError;
    private long _frames, _errors;
    private long _rateTicks, _rateFrames;
    private double _rate;

    public OscTransmitter(string id, string protocolId, TransmitterSettings settings, IOscFramer? framer = null, int maxDatagramSize = 1400)
    {
        Id = id;
        ProtocolId = protocolId;
        Settings = settings;
        _framer = framer;
        _sink = new TickSink(new OscBundleBuilder(maxDatagramSize));
    }

    public string Id { get; }
    public string ProtocolId { get; }
    public TransmitterSettings Settings { get; }

    public TransmitterStatus Status
    {
        get
        {
            lock (_gate)
            {
                long now = Clock();
                double rate = 0;
                if (_state == EndpointState.Running)
                {
                    double elapsed = (now - _rateTicks) / (double)Stopwatch.Frequency;
                    if (elapsed >= 1.0)
                    {
                        _rate = (Interlocked.Read(ref _frames) - _rateFrames) / elapsed;
                        _rateTicks = now;
                        _rateFrames = Interlocked.Read(ref _frames);
                    }
                    rate = _rate;
                }

                string? message = _state switch
                {
                    EndpointState.Running => _lastError is null
                        ? L.F("osctransport.transmitter.sending", Settings.Host, Settings.Port)
                        : L.F("osctransport.transmitter.sending_error", Settings.Host, Settings.Port, _lastError),
                    _ => null,
                };

                var conflicts = new List<EntryConflict>();
                foreach (var (k, (c, seen)) in _conflicts.ToArray())
                {
                    if (now - seen <= ConflictWindowTicks) conflicts.Add(c);
                    else _conflicts.Remove(k);
                }
                return new TransmitterStatus(_state, message, rate, Interlocked.Read(ref _errors), conflicts);
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_sender != null) return;
            _sender = new UdpOscSender(Settings.Host, Settings.Port); // throws on bad host/port: the engine reports Faulted
            _state = EndpointState.Running;
            _lastError = null;
            _rateTicks = Clock();
            _rateFrames = Interlocked.Read(ref _frames);
            _rate = 0;
        }
    }

    public void Stop()
    {
        UdpOscSender? sender;
        lock (_gate)
        {
            sender = _sender;
            _sender = null;
            _state = EndpointState.Stopped;
        }
        sender?.Dispose();
    }

    public void Dispose() => Stop();

    public void Transmit(ReadOnlySpan<OutputFrame> frames, long nowTicks)
    {
        if (frames.IsEmpty) return;
        UdpOscSender? sender;
        lock (_gate) sender = _sender;
        if (sender == null) return;

        lock (_encodeGate)
        {
            var datagrams = Encode(frames, nowTicks);
            foreach (var d in datagrams)
            {
                if (!sender.Send(d.Span))
                {
                    Interlocked.Increment(ref _errors);
                    lock (_gate) _lastError = sender.LastError.ToString();
                }
            }
        }
        Interlocked.Increment(ref _frames);
    }

    /// <summary>
    /// Test seam: runs the same encoding path as <see cref="Transmit"/> (every output, then the framer) without sending, and returns
    /// copies of the datagrams. Does not need <see cref="Start"/>.
    /// </summary>
    public IReadOnlyList<byte[]> EncodeToDatagrams(ReadOnlySpan<OutputFrame> frames, long nowTicks)
    {
        lock (_encodeGate)
            return Encode(frames, nowTicks).Select(d => d.ToArray()).ToList();
    }

    // Caller holds _encodeGate; the returned memory is valid until the next Encode.
    private IReadOnlyList<ReadOnlyMemory<byte>> Encode(ReadOnlySpan<OutputFrame> frames, long nowTicks)
    {
        var sink = _sink;
        sink.Begin(nowTicks, detectConflicts: frames.Length >= 2);
        foreach (var of in frames)
        {
            if (of.Output is not IOscOutput osc)
            {
                RecordError($"{of.Output.Id}: not an OSC output");
                continue;
            }
            sink.CurrentOutputId = of.Output.Id;
            try { osc.Encode(of.Frame, sink); }
            catch (Exception ex) { RecordError($"{of.Output.Id}: {ex.Message}"); }
        }

        sink.CurrentOutputId = null;
        if (_framer != null)
        {
            try { _framer.EndFrame(sink); }
            catch (Exception ex) { RecordError(ex.Message); }
        }

        if (sink.Conflicts.Count > 0)
        {
            lock (_gate)
                foreach (var c in sink.Conflicts)
                    _conflicts[(c.Key, c.FirstOutputId, c.SecondOutputId)] = (c, Clock());
        }
        return sink.Builder.Flush();
    }

    private void RecordError(string message)
    {
        Interlocked.Increment(ref _errors);
        lock (_gate) _lastError = message;
    }

    private sealed class TickSink : IOscSink
    {
        private readonly HashSet<string> _sent = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Address, string Arg), string> _owners = new();
        private bool _detect;

        public TickSink(OscBundleBuilder builder) => Builder = builder;

        public OscBundleBuilder Builder { get; }
        public long NowTicks { get; private set; }
        public string? CurrentOutputId { get; set; }
        public List<EntryConflict> Conflicts { get; } = new();

        public void Begin(long nowTicks, bool detectConflicts)
        {
            Builder.Reset();
            _sent.Clear();
            _owners.Clear();
            Conflicts.Clear();
            NowTicks = nowTicks;
            _detect = detectConflicts;
            CurrentOutputId = null;
        }

        public void Add(string address, ReadOnlySpan<OscArg> args)
        {
            Builder.AddMessage(address, args);
            _sent.Add(address);
            if (_detect && CurrentOutputId != null && args.Length > 0 && args[0].TryGetString(out var first))
                Track(address, first);
        }

        public void Add(OscMessage message)
        {
            Builder.Add(message);
            _sent.Add(message.Address);
            if (_detect && CurrentOutputId != null && message.Arguments.Count > 0 && message.Arguments[0] is string first)
                Track(message.Address, first);
        }

        public bool HasSent(string address) => _sent.Contains(address);

        private void Track(string address, string first)
        {
            var key = (address, first);
            if (!_owners.TryGetValue(key, out var owner)) { _owners[key] = CurrentOutputId!; return; }
            if (owner == CurrentOutputId) return;
            var conflict = new EntryConflict($"{address}|{first}", owner, CurrentOutputId!);
            if (!Conflicts.Contains(conflict)) Conflicts.Add(conflict);
        }
    }
}
