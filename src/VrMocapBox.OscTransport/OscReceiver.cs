using VrMocapBox.Core;

namespace VrMocapBox.OscTransport;

/// <summary>
/// Generic OSC/UDP receiver: one socket, dispatches every packet to all attached <see cref="IOscInput"/>s.
/// STUB — implemented by the OscTransport task (see docs/type-model-impl.md, task A).
/// </summary>
public sealed class OscReceiver : IReceiver
{
    public OscReceiver(string id, string protocolId, ReceiverSettings settings, IReadOnlySet<string>? controlAddresses = null)
    {
        Id = id;
        ProtocolId = protocolId;
        Settings = settings;
    }

    public string Id { get; }
    public string ProtocolId { get; }
    public ReceiverSettings Settings { get; }
    public ReceiverStatus Status => ReceiverStatus.Stopped;

    /// <summary>Actual bound port after Start (differs from the setting when it is 0 = ephemeral); -1 when not running.</summary>
    public int LocalPort => -1;

    public void Start() => throw new NotImplementedException();
    public void Stop() { }
    public void Attach(ISource source) => throw new NotImplementedException();
    public void Detach(ISource source) { }
    public void Dispose() { }
}
