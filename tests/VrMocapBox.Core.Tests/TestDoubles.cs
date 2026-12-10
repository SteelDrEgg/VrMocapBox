using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Core.Tests;

/// <summary>A source of any frame type; tests write into <see cref="Store"/>.Working and call Publish.</summary>
internal sealed class FakeSource<TFrame> : ISource where TFrame : Frame
{
    public FakeSource(string id, DataType type, string? protocol = null, string kind = "fake")
    {
        Id = id; Name = id; Kind = kind; ProtocolId = protocol;
        Store = new FrameStore<TFrame>(type);
    }
    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public string? ProtocolId { get; }
    public FrameStore<TFrame> Store { get; }
    public FrameStore Frames => Store;
    public SourceStatus Status { get; private set; } = SourceStatus.Stopped;
    public bool Started;
    public void Start() { Started = true; Status = new SourceStatus(EndpointState.Running); }
    public void Stop() { Started = false; Status = SourceStatus.Stopped; }
    public JsonElement GetSettings() => JsonDocument.Parse("{\"x\":1}").RootElement.Clone();
    public void Dispose() { }
}

internal static class Fakes
{
    public static FakeSource<PoseFrame> PoseSource(string id, string? protocol = null) => new(id, PoseType.Instance, protocol);
    public static FakeSource<FaceFrame> FaceSource(string id) => new(id, FaceType.Instance);
    public static FakeSource<TrackerFrame> TrackerSource(string id) => new(id, TrackerType.Instance);
}

/// <summary>A self-scheduled output that records the frames it was sent.</summary>
internal sealed class FakeOutput : IScheduledOutput
{
    public FakeOutput(string id, DataType type, double rate = 100) { Id = id; Name = id; InputType = type; RateHz = rate; }
    /// <summary>Entry names <see cref="AcceptsEntry"/> refuses.</summary>
    public HashSet<string> Rejected { get; } = [];
    public bool AcceptsEntry(EntryKey entry) => !Rejected.Contains(entry.Name);
    public string Id { get; }
    public string Name { get; }
    public string Kind => "fake";
    public DataType InputType { get; }
    public double RateHz { get; set; }
    public OutputStatus Status => OutputStatus.Stopped;
    public int SendCount;
    public bool ThrowOnSend;
    public bool ThrowOnStart;
    public int LastCount;
    public bool Started;
    public void Start() { if (ThrowOnStart) throw new InvalidOperationException("start failed"); Started = true; }
    public void Stop() => Started = false;
    public void Send(Frame frame, long nowTicks)
    {
        Interlocked.Increment(ref SendCount);
        LastCount = frame.Count;
        if (ThrowOnSend) throw new InvalidOperationException("boom");
    }
    public JsonElement GetSettings() => JsonDocument.Parse("{\"y\":2}").RootElement.Clone();
    public void Dispose() { }
}

/// <summary>An output driven by a transmitter (protocol "p").</summary>
internal sealed class FakeAttachedOutput(string id, DataType type, string protocol = "p") : IOutput
{
    public string Id { get; } = id;
    public string Name => Id;
    public string Kind => "fake-attached";
    public DataType InputType { get; } = type;
    public string? ProtocolId { get; } = protocol;
    public OutputStatus Status => OutputStatus.Stopped;
    public bool Disposed;
    public void Start() { }
    public void Stop() { }
    public JsonElement GetSettings() => JsonDocument.Parse("{}").RootElement.Clone();
    public void Dispose() => Disposed = true;
}

internal sealed class FakeReceiver(string id, string protocol = "p", ReceiverSettings? settings = null) : IReceiver
{
    public string Id { get; } = id;
    public string ProtocolId { get; } = protocol;
    public ReceiverSettings Settings { get; } = settings ?? new ReceiverSettings("rx", 1234);
    public ReceiverStatus Status => ReceiverStatus.Stopped;
    public readonly List<ISource> Attached = new();
    public bool Started, Disposed;
    public void Start() => Started = true;
    public void Stop() => Started = false;
    public void Attach(ISource source) { lock (Attached) Attached.Add(source); }
    public void Detach(ISource source) { lock (Attached) Attached.Remove(source); }
    public void Dispose() => Disposed = true;
}

internal sealed class FakeTransmitter(string id, string protocol = "p", double rate = 200, TransmitterSettings? settings = null) : ITransmitter
{
    public string Id { get; } = id;
    public string ProtocolId { get; } = protocol;
    public TransmitterSettings Settings { get; } = settings ?? new("tx", "127.0.0.1", 9000, rate);
    public TransmitterStatus Status => TransmitterStatus.Stopped;
    public int Ticks;
    /// <summary>(output id, entry count) of the last tick.</summary>
    public volatile (string, int)[] Last = [];
    public bool Started, Disposed;
    public void Start() => Started = true;
    public void Stop() => Started = false;
    public void Transmit(ReadOnlySpan<OutputFrame> frames, long nowTicks)
    {
        var l = new (string, int)[frames.Length];
        for (int i = 0; i < frames.Length; i++) l[i] = (frames[i].Output.Id, frames[i].Frame.Count);
        Last = l;
        Interlocked.Increment(ref Ticks);
    }
    public void Dispose() => Disposed = true;
}

internal sealed class FakeProtocol(string id = "p") : IProtocol
{
    public string Id { get; } = id;
    public string Label => "P";
    public int DefaultReceivePort => 1000;
    public int DefaultTransmitPort => 2000;
    public IReceiver CreateReceiver(string id, ReceiverSettings settings) => new FakeReceiver(id, Id, settings);
    public ITransmitter CreateTransmitter(string id, TransmitterSettings settings) => new FakeTransmitter(id, Id, settings: settings);
}

internal sealed class FakeFactory(string kind, bool isSource, DataType type, string? protocol = null, params string[] rejected) : IAdapterFactory
{
    public string Kind { get; } = kind;
    public bool IsSource { get; } = isSource;
    public DataType DataType { get; } = type;
    public string? ProtocolId { get; } = protocol;
    public string KindLabel => Kind;
    public string ShortLabel => Kind;
    public string DefaultName => Kind;
    public IReadOnlyList<EndpointField> Fields => [];
    public ISource CreateSource(string id, string name, JsonElement settings)
        => DataType == PoseType.Instance ? new FakeSource<PoseFrame>(id, PoseType.Instance, ProtocolId, Kind)
         : DataType == FaceType.Instance ? new FakeSource<FaceFrame>(id, FaceType.Instance, ProtocolId, Kind)
         : new FakeSource<TrackerFrame>(id, TrackerType.Instance, ProtocolId, Kind);
    public IOutput CreateOutput(string id, string name, JsonElement settings)
        => ProtocolId is null ? WithRejected(new FakeOutput(id, DataType)) : new FakeAttachedOutput(id, DataType, ProtocolId);

    private FakeOutput WithRejected(FakeOutput o)
    {
        o.Rejected.UnionWith(rejected);
        return o;
    }
}
