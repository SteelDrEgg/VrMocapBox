using System.Text.Json;

namespace VrMocapBox.Core;

public enum EndpointState { Stopped, Starting, Running, Error }

/// <summary>What a source's rate counts: received packets (network sources) or produced frames (polling sources such as SteamVR).</summary>
public enum SourceRateUnit { Packets, Frames }

/// <summary>Runtime status of a source. <see cref="RatePerSecond"/> is measured in <see cref="RateUnit"/>s (for sources on a
/// receiver: the packets this source handled at least one message of).</summary>
public sealed record SourceStatus(EndpointState State = EndpointState.Stopped, string? Message = null, double RatePerSecond = 0,
    SourceRateUnit RateUnit = SourceRateUnit.Packets)
{
    public static SourceStatus Stopped { get; } = new();

    /// <summary>Unit label shown after the rate: "pps" (packets per second) or "fps" (frames per second).</summary>
    public string RateSuffix => RateUnit == SourceRateUnit.Frames ? "fps" : "pps";
}

/// <summary>Runtime status of an output. <see cref="EntryCount"/> = entries sent in the last frame.</summary>
public sealed record OutputStatus(EndpointState State = EndpointState.Stopped, string? Message = null, double FramesPerSecond = 0, int EntryCount = 0, long ErrorCount = 0)
{
    public static OutputStatus Stopped { get; } = new();
}

/// <summary>
/// An input: converts data from somewhere (a protocol, an API) into exactly one <see cref="DataType"/> and publishes it through
/// <see cref="Frames"/>. Sources of a multi-type protocol (<see cref="ProtocolId"/> not null) get their data from the
/// <see cref="IReceiver"/> the engine attaches them to; all others do their own I/O.
/// </summary>
public interface ISource : IDisposable
{
    string Id { get; }
    string Name { get; }
    /// <summary>Adapter kind, e.g. "vmc-pose", "steamvr".</summary>
    string Kind { get; }
    /// <summary>Published data; <see cref="FrameStore.Type"/> is the type this source produces.</summary>
    FrameStore Frames { get; }
    /// <summary>Protocol whose receiver feeds this source (e.g. "vmc"), or null when the source does its own I/O.</summary>
    string? ProtocolId => null;
    SourceStatus Status { get; }
    /// <summary>Starts the source. Must not throw: failures are reported through <see cref="Status"/>.</summary>
    void Start();
    void Stop();
    /// <summary>Current settings as JSON (a cloned element), used to save profiles.</summary>
    JsonElement GetSettings();
}

/// <summary>
/// An output: converts merged frames of exactly one <see cref="DataType"/> into something (a protocol, an API).
/// Outputs of a multi-type protocol (<see cref="ProtocolId"/> not null) are driven by the <see cref="ITransmitter"/> the engine
/// attaches them to (protocol-specific encode interface, e.g. <c>IOscOutput</c>); all others implement <see cref="IScheduledOutput"/>.
/// </summary>
public interface IOutput : IDisposable
{
    string Id { get; }
    string Name { get; }
    string Kind { get; }
    /// <summary>The type this output accepts; only sources of the same type can be routed to it.</summary>
    DataType InputType { get; }
    /// <summary>Protocol whose transmitter drives this output (e.g. "vmc"), or null for an <see cref="IScheduledOutput"/>.</summary>
    string? ProtocolId => null;
    /// <summary>
    /// False for an entry of <see cref="InputType"/> this output cannot send (e.g. the head of a VMC face output). Such entries are never
    /// routed to it: the routing service, profile loading and auto-routing skip them. Default: every entry.
    /// </summary>
    bool AcceptsEntry(EntryKey entry) => true;
    OutputStatus Status { get; }
    /// <summary>Starts the output. May throw (the engine reports <see cref="Engine.Faulted"/>).</summary>
    void Start();
    void Stop();
    /// <summary>Current settings as JSON (a cloned element), used to save profiles.</summary>
    JsonElement GetSettings();
}

/// <summary>An output that does its own I/O. The engine calls <see cref="Send"/> at <see cref="RateHz"/> on a dedicated thread.</summary>
public interface IScheduledOutput : IOutput
{
    double RateHz { get; }

    /// <summary>
    /// One tick. <paramref name="frame"/> is the merged frame (entries routed to this output, expired ones dropped); it is reused for
    /// the next tick and must not be kept. <paramref name="nowTicks"/> is the Stopwatch timestamp of the tick.
    /// </summary>
    void Send(Frame frame, long nowTicks);
}
