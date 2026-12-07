using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.OscTransport;

/// <summary>
/// A source that can be attached to an <see cref="OscReceiver"/> (sources of OSC-based multi-type protocols: VMC, VMB).
/// Both members are called on the receiver's thread, one packet at a time.
/// </summary>
public interface IOscInput
{
    /// <summary>
    /// One message of a packet (bundles flattened, in order). Returns true when this input recognised the address (even if it then
    /// ignored or rejected the message); a message no attached input recognises counts as unknown on the receiver.
    /// <paramref name="nowTicks"/> is the Stopwatch timestamp at which the packet was received.
    /// </summary>
    bool HandleMessage(OscMessage message, long nowTicks);

    /// <summary>After all messages of one packet. Inputs that publish per packet call <c>FrameStore.Publish()</c> here when they changed something.</summary>
    void EndPacket(long nowTicks);
}

/// <summary>Where OSC outputs (and the framer) put their messages during one transmitter tick.</summary>
public interface IOscSink
{
    /// <summary>Stopwatch timestamp of the tick.</summary>
    long NowTicks { get; }

    /// <summary>Adds a message (allocation-free path). The conflict key is the address plus the first argument when that is a string.</summary>
    void Add(string address, ReadOnlySpan<OscArg> args);

    /// <summary>Adds a message (e.g. a raw message passed through unchanged).</summary>
    void Add(OscMessage message);

    /// <summary>True when a message with this address was added in the current tick (by any output).</summary>
    bool HasSent(string address);
}

/// <summary>An output that can be attached to an <see cref="OscTransmitter"/>. Called on the transmitter's scheduler thread.</summary>
public interface IOscOutput
{
    /// <summary>Encodes the merged frame (valid only during the call) into <paramref name="sink"/>.</summary>
    void Encode(Frame frame, IOscSink sink);
}

/// <summary>
/// Per-frame framing of a protocol, applied once per tick after all outputs encoded (e.g. VMC's <c>/VMC/Ext/Blend/Apply</c>,
/// <c>/VMC/Ext/T</c> and <c>/VMC/Ext/OK</c>; VMB's periodic <c>/VMB/Hello</c>). One instance per transmitter (it may keep state).
/// </summary>
public interface IOscFramer
{
    void EndFrame(IOscSink sink);
}

/// <summary>
/// An OSC-over-UDP multi-type protocol. Adapters register one per protocol, e.g.
/// <c>registry.RegisterProtocol(new OscProtocol("vmc", () =&gt; L.T("vmc.protocol"), 39540, 39539, () =&gt; new VmcFramer(), VmcAddresses.Control))</c>.
/// </summary>
public sealed class OscProtocol : IProtocol
{
    private readonly Func<string> _label;
    private readonly Func<IOscFramer>? _framerFactory;

    /// <param name="controlAddresses">Protocol control messages that are never "unknown" on a receiver even when no input handles them
    /// (e.g. VMC's OK / T / Blend/Apply).</param>
    public OscProtocol(string id, Func<string> label, int defaultReceivePort, int defaultTransmitPort,
        Func<IOscFramer>? framerFactory = null, IEnumerable<string>? controlAddresses = null, int maxDatagramSize = OscBundleBuilder.DefaultMaxDatagramSize)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        Id = id;
        _label = label ?? throw new ArgumentNullException(nameof(label));
        DefaultReceivePort = defaultReceivePort;
        DefaultTransmitPort = defaultTransmitPort;
        _framerFactory = framerFactory;
        ControlAddresses = new HashSet<string>(controlAddresses ?? [], StringComparer.Ordinal);
        MaxDatagramSize = maxDatagramSize;
    }

    public string Id { get; }
    public string Label => _label();
    public int DefaultReceivePort { get; }
    public int DefaultTransmitPort { get; }
    public IReadOnlySet<string> ControlAddresses { get; }
    public int MaxDatagramSize { get; }

    public IReceiver CreateReceiver(string id, ReceiverSettings settings) => new OscReceiver(id, Id, settings, ControlAddresses);

    public ITransmitter CreateTransmitter(string id, TransmitterSettings settings)
        => new OscTransmitter(id, Id, settings, _framerFactory?.Invoke(), MaxDatagramSize);
}
