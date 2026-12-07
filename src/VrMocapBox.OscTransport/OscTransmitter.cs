using VrMocapBox.Core;

namespace VrMocapBox.OscTransport;

/// <summary>
/// Generic OSC/UDP transmitter: each tick lets every attached <see cref="IOscOutput"/> encode into one bundle builder, applies the
/// protocol framer once and sends the datagrams.
/// STUB — implemented by the OscTransport task (see docs/type-model-impl.md, task A).
/// </summary>
public sealed class OscTransmitter : ITransmitter
{
    public OscTransmitter(string id, string protocolId, TransmitterSettings settings, IOscFramer? framer = null, int maxDatagramSize = 1400)
    {
        Id = id;
        ProtocolId = protocolId;
        Settings = settings;
    }

    public string Id { get; }
    public string ProtocolId { get; }
    public TransmitterSettings Settings { get; }
    public TransmitterStatus Status => TransmitterStatus.Stopped;

    public void Start() => throw new NotImplementedException();
    public void Stop() { }
    public void Transmit(ReadOnlySpan<OutputFrame> frames, long nowTicks) => throw new NotImplementedException();
    public void Dispose() { }
}
