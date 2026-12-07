namespace VrMocapBox.Core;

/// <summary>Settings of a receiver. <see cref="Alias"/> is the user-visible name (e.g. "VMC :39540").</summary>
public sealed record ReceiverSettings(string Alias, int Port, bool LoopbackOnly = false);

/// <summary>Settings of a transmitter. <see cref="RateHz"/> drives every output attached to it.</summary>
public sealed record TransmitterSettings(string Alias, string Host, int Port, double RateHz = 60);

/// <summary>
/// Runtime status of a receiver. <see cref="UnknownMessageCount"/> counts messages no attached source recognised (malformed ones
/// included); <see cref="UnknownAddresses"/> lists distinct unrecognised addresses (capped).
/// </summary>
public sealed record ReceiverStatus(EndpointState State = EndpointState.Stopped, string? Message = null, double PacketsPerSecond = 0,
    long UnknownMessageCount = 0, IReadOnlyList<string>? UnknownAddresses = null)
{
    public static ReceiverStatus Stopped { get; } = new();
}

/// <summary>Two outputs on one transmitter wrote the same message key in one frame (e.g. both sent bone "Head").</summary>
public sealed record EntryConflict(string Key, string FirstOutputId, string SecondOutputId);

/// <summary>Runtime status of a transmitter. <see cref="Conflicts"/> are those seen recently (cleared when they stop happening).</summary>
public sealed record TransmitterStatus(EndpointState State = EndpointState.Stopped, string? Message = null, double FramesPerSecond = 0,
    long ErrorCount = 0, IReadOnlyList<EntryConflict>? Conflicts = null)
{
    public static TransmitterStatus Stopped { get; } = new();
}

/// <summary>
/// The network side of a multi-type protocol (VMC, VMB): one listening socket shared by the sources attached to it. Provided by the
/// program (generic per transport), created through <see cref="IProtocol.CreateReceiver"/>. Loopback filtering, port binding and
/// unknown-address statistics are its business, not the sources'.
/// </summary>
public interface IReceiver : IDisposable
{
    string Id { get; }
    string ProtocolId { get; }
    ReceiverSettings Settings { get; }
    ReceiverStatus Status { get; }
    /// <summary>Binds and starts receiving. Never throws: bind errors are reported through <see cref="Status"/>.</summary>
    void Start();
    void Stop();
    /// <summary>Starts dispatching to <paramref name="source"/> (thread-safe, any time). Throws <see cref="ArgumentException"/> when the
    /// source cannot handle this receiver's messages.</summary>
    void Attach(ISource source);
    void Detach(ISource source);
}

/// <summary>One output of a transmitter tick with its merged frame (valid only during <see cref="ITransmitter.Transmit"/>).</summary>
public readonly record struct OutputFrame(IOutput Output, Frame Frame);

/// <summary>
/// The network side of a multi-type protocol on the sending end: one target, one rate. Each tick the engine merges the frame of every
/// attached output and calls <see cref="Transmit"/>, which lets each output encode its messages, applies the protocol's per-frame
/// framing once and sends everything as one batch.
/// </summary>
public interface ITransmitter : IDisposable
{
    string Id { get; }
    string ProtocolId { get; }
    TransmitterSettings Settings { get; }
    TransmitterStatus Status { get; }
    /// <summary>Opens the socket. May throw (e.g. unresolvable host); the engine then reports <see cref="Engine.Faulted"/> and does not schedule it.</summary>
    void Start();
    void Stop();
    /// <summary>One tick, on the engine's scheduler thread for this transmitter. Must not keep <paramref name="frames"/>.</summary>
    void Transmit(ReadOnlySpan<OutputFrame> frames, long nowTicks);
}

/// <summary>
/// A multi-type protocol (registered with <see cref="AdapterRegistry.RegisterProtocol"/>): creates its receivers and transmitters.
/// Sources/outputs whose <see cref="ISource.ProtocolId"/>/<see cref="IOutput.ProtocolId"/> equals <see cref="Id"/> attach to them.
/// </summary>
public interface IProtocol
{
    /// <summary>Stable id, e.g. "vmc", "vmb".</summary>
    string Id { get; }
    /// <summary>Display name (localized on every read), e.g. "VMC".</summary>
    string Label { get; }
    int DefaultReceivePort { get; }
    int DefaultTransmitPort { get; }
    IReceiver CreateReceiver(string id, ReceiverSettings settings);
    ITransmitter CreateTransmitter(string id, TransmitterSettings settings);
}
