using System.Text.Json;

namespace VrMocapBox.Core;

public enum EndpointState { Stopped, Starting, Running, Error }

/// <summary>What a source's rate counts: received packets (network sources) or produced frames (polling sources such as SteamVR).</summary>
public enum SourceRateUnit { Packets, Frames }

/// <summary>Runtime status of a source. <see cref="RatePerSecond"/> is measured in <see cref="RateUnit"/>s.</summary>
public sealed record SourceStatus(EndpointState State = EndpointState.Stopped, string? Message = null, double RatePerSecond = 0, long UnknownAddressCount = 0,
    SourceRateUnit RateUnit = SourceRateUnit.Packets)
{
    public static SourceStatus Stopped { get; } = new();

    /// <summary>Unit label shown after the rate: "pps" (packets per second) or "fps" (frames per second).</summary>
    public string RateSuffix => RateUnit == SourceRateUnit.Frames ? "fps" : "pps";
}

/// <summary>Runtime status of an output.</summary>
public sealed record OutputStatus(EndpointState State = EndpointState.Stopped, string? Message = null, double FramesPerSecond = 0, int ChannelCount = 0, long ErrorCount = 0)
{
    public static OutputStatus Stopped { get; } = new();
}

/// <summary>Produces channel data into its <see cref="ChannelStore"/>.</summary>
public interface ISource : IDisposable
{
    string Id { get; }
    string Name { get; }
    /// <summary>Adapter kind, e.g. "vmc", "steamvr".</summary>
    string Kind { get; }
    ChannelStore Store { get; }
    SourceStatus Status { get; }
    void Start();
    void Stop();
    /// <summary>Current settings as JSON (should be a cloned element), used to save profiles.</summary>
    JsonElement GetSettings();
}

/// <summary>Consumes frames at a fixed rate.</summary>
public interface IOutput : IDisposable
{
    string Id { get; }
    string Name { get; }
    string Kind { get; }
    double RateHz { get; }
    IReadOnlySet<ChannelType> AcceptedTypes { get; }
    OutputStatus Status { get; }
    void Start();
    void Stop();
    /// <summary>
    /// Called by the scheduler thread at <see cref="RateHz"/>. The frame (and its lists) is reused by the scheduler for the
    /// next tick: it is only valid for the duration of the call and must not be retained or stored.
    /// </summary>
    void Send(OutputFrame frame);
    /// <summary>Current settings as JSON (should be a cloned element), used to save profiles.</summary>
    JsonElement GetSettings();
}

/// <summary>Resolved channel values of one output tick.</summary>
public sealed class OutputFrame
{
    public List<(ChannelDescriptor Descriptor, TrackedPose Value)> Poses { get; } = new();
    public List<(ChannelDescriptor Descriptor, BoneLocal Value)> Bones { get; } = new();
    public List<(ChannelDescriptor Descriptor, float Value)> Scalars { get; } = new();
    /// <summary>Stopwatch ticks at which the frame was built.</summary>
    public long TimestampTicks { get; set; }

    public int Count => Poses.Count + Bones.Count + Scalars.Count;

    public void Clear()
    {
        Poses.Clear();
        Bones.Clear();
        Scalars.Clear();
    }
}
