using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// Shared behaviour of the VMB outputs: per tick the entries are encoded, then (when at least one entry was sent) one End message with
/// a per-output frame number. Driven by a transmitter on its scheduler thread; <see cref="Status"/> may be read from any thread.
/// </summary>
public abstract class VmbOutputBase : IOutput, IOscOutput
{
    private static readonly JsonElement EmptySettings = JsonDocument.Parse("{}").RootElement.Clone();

    private readonly RateMeter _rate = new();
    private volatile bool _running;
    private int _lastCount;
    private int _frameNumber;

    /// <summary>Scratch argument buffer (the output is encoded by one thread at a time).</summary>
    private protected readonly OscArg[] Args = new OscArg[16];

    internal VmbOutputBase(string id, string name, DataType inputType)
    {
        Id = id;
        Name = name;
        InputType = inputType;
    }

    public string Id { get; }
    public string Name { get; }
    public abstract string Kind { get; }
    public DataType InputType { get; }
    public string? ProtocolId => VmbAddresses.ProtocolId;

    public OutputStatus Status => _running
        ? new OutputStatus(EndpointState.Running, null, _rate.Rate, Volatile.Read(ref _lastCount))
        : OutputStatus.Stopped;

    public void Start()
    {
        ResetState();
        _frameNumber = 0;
        _rate.Reset();
        _running = true;
    }

    public void Stop() => _running = false;

    public void Dispose() => Stop();

    public JsonElement GetSettings() => EmptySettings;

    public void Encode(Frame frame, IOscSink sink)
    {
        int count = EncodeEntries(frame, sink);
        if (count > 0)
        {
            Args[0] = OscArg.Int(_frameNumber);
            unchecked { _frameNumber++; }
            sink.Add(EndAddress, Args.AsSpan(0, 1));
        }
        Volatile.Write(ref _lastCount, count);
        _rate.Add();
    }

    /// <summary>Address of this type's End message.</summary>
    private protected abstract string EndAddress { get; }

    /// <summary>Encodes the entries of the frame; returns how many entries were sent.</summary>
    private protected abstract int EncodeEntries(Frame frame, IOscSink sink);

    /// <summary>Called by <see cref="Start"/>: forget per-run state.</summary>
    private protected virtual void ResetState() { }

    private protected void SetVector(int index, System.Numerics.Vector3 v)
    {
        Args[index] = OscArg.Float(v.X);
        Args[index + 1] = OscArg.Float(v.Y);
        Args[index + 2] = OscArg.Float(v.Z);
    }

    private protected void SetTransform(int index, in RigidTransform t)
    {
        SetVector(index, t.Position);
        Args[index + 3] = OscArg.Float(t.Rotation.X);
        Args[index + 4] = OscArg.Float(t.Rotation.Y);
        Args[index + 5] = OscArg.Float(t.Rotation.Z);
        Args[index + 6] = OscArg.Float(t.Rotation.W);
    }

    private protected static T Cast<T>(Frame frame) where T : Frame
        => frame as T ?? throw new ArgumentException($"Expected a {typeof(T).Name}, got {frame?.GetType().Name ?? "null"}.", nameof(frame));
}
