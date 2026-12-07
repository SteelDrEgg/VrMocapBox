using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.OscTransport.Tests;

internal static class Wait
{
    public static void For(Func<bool> cond, int ms = 3000)
    {
        var end = Environment.TickCount64 + ms;
        while (!cond() && Environment.TickCount64 < end) Thread.Sleep(5);
    }
}

/// <summary>A source on a receiver: recognises a fixed set of addresses and records everything it was given.</summary>
internal sealed class FakeInput : ISource, IOscInput
{
    private readonly HashSet<string> _known;
    private readonly object _lock = new();
    public List<OscMessage> Messages { get; } = new();
    public List<long> EndPacketTicks { get; } = new();
    public List<long> MessageTicks { get; } = new();
    public Func<OscMessage, bool>? Throw { get; set; }

    public FakeInput(string id, params string[] known)
    {
        Id = id;
        _known = new HashSet<string>(known);
    }

    public string Id { get; }
    public string Name => Id;
    public string Kind => "fake";
    public FrameStore Frames { get; } = new FrameStore<TrackerFrame>(TrackerType.Instance);
    public string? ProtocolId => "test";
    public SourceStatus Status => SourceStatus.Stopped;
    public void Start() { }
    public void Stop() { }
    public JsonElement GetSettings() => JsonDocument.Parse("{}").RootElement.Clone();
    public void Dispose() { }

    public int Received { get { lock (_lock) return Messages.Count; } }
    public int Ends { get { lock (_lock) return EndPacketTicks.Count; } }

    public bool HandleMessage(OscMessage message, long nowTicks)
    {
        if (Throw?.Invoke(message) == true) throw new InvalidOperationException("boom");
        if (!_known.Contains(message.Address)) return false;
        lock (_lock) { Messages.Add(message); MessageTicks.Add(nowTicks); }
        return true;
    }

    public void EndPacket(long nowTicks)
    {
        lock (_lock) EndPacketTicks.Add(nowTicks);
    }
}

/// <summary>A source that is not an <see cref="IOscInput"/>.</summary>
internal sealed class PlainSource : ISource
{
    public string Id => "plain";
    public string Name => "plain";
    public string Kind => "plain";
    public FrameStore Frames { get; } = new FrameStore<TrackerFrame>(TrackerType.Instance);
    public SourceStatus Status => SourceStatus.Stopped;
    public void Start() { }
    public void Stop() { }
    public JsonElement GetSettings() => JsonDocument.Parse("{}").RootElement.Clone();
    public void Dispose() { }
}

internal sealed class FakeOutput : IOutput, IOscOutput
{
    private readonly Action<Frame, IOscSink> _encode;

    public FakeOutput(string id, Action<Frame, IOscSink> encode)
    {
        Id = id;
        _encode = encode;
    }

    public string Id { get; }
    public string Name => Id;
    public string Kind => "fake";
    public DataType InputType => TrackerType.Instance;
    public string? ProtocolId => "test";
    public OutputStatus Status => OutputStatus.Stopped;
    public void Start() { }
    public void Stop() { }
    public JsonElement GetSettings() => JsonDocument.Parse("{}").RootElement.Clone();
    public void Dispose() { }
    public void Encode(Frame frame, IOscSink sink) => _encode(frame, sink);
}

/// <summary>An output that is not an <see cref="IOscOutput"/>.</summary>
internal sealed class PlainOutput : IOutput
{
    public string Id => "plain-out";
    public string Name => Id;
    public string Kind => "plain";
    public DataType InputType => TrackerType.Instance;
    public OutputStatus Status => OutputStatus.Stopped;
    public void Start() { }
    public void Stop() { }
    public JsonElement GetSettings() => JsonDocument.Parse("{}").RootElement.Clone();
    public void Dispose() { }
}

internal sealed class RecordingFramer : IOscFramer
{
    public int Calls;
    public int MessagesSeenAtCall = -1;
    public Action<IOscSink>? Body;

    public void EndFrame(IOscSink sink)
    {
        Calls++;
        Body?.Invoke(sink);
    }
}
