using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Core.Tests;

internal sealed class FakeSource : ISource
{
    public FakeSource(string id, string kind = "fake") { Id = id; Kind = kind; Name = id; }
    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public ChannelStore Store { get; } = new();
    public SourceStatus Status { get; private set; } = SourceStatus.Stopped;
    public bool Started;
    public void Start() { Started = true; Status = new SourceStatus(EndpointState.Running); }
    public void Stop() { Started = false; Status = SourceStatus.Stopped; }
    public JsonElement GetSettings() => JsonDocument.Parse("{\"port\":1}").RootElement.Clone();
    public void Dispose() { }
}

internal sealed class FakeOutput : IOutput
{
    public FakeOutput(string id, double rate = 100, params ChannelType[] accepted)
    {
        Id = id; Name = id; RateHz = rate;
        AcceptedTypes = new HashSet<ChannelType>(accepted.Length == 0 ? [ChannelType.TrackedPose, ChannelType.BoneLocal, ChannelType.Scalar] : accepted);
    }
    public string Id { get; }
    public string Name { get; }
    public string Kind => "fake";
    public double RateHz { get; set; }
    public IReadOnlySet<ChannelType> AcceptedTypes { get; }
    public OutputStatus Status => OutputStatus.Stopped;
    public int SendCount;
    public bool ThrowOnSend;
    public OutputFrame? Last;
    public bool Started;
    public void Start() => Started = true;
    public void Stop() => Started = false;
    public void Send(OutputFrame frame)
    {
        Interlocked.Increment(ref SendCount);
        Last = frame;
        if (ThrowOnSend) throw new InvalidOperationException("boom");
    }
    public JsonElement GetSettings() => JsonDocument.Parse("{\"host\":\"x\"}").RootElement.Clone();
    public void Dispose() { }
}

internal sealed class FakeFactory : IAdapterFactory
{
    public FakeFactory(bool isSource) { IsSource = isSource; }
    public string Kind => "fake";
    public string KindLabel => "Fake";
    public string ShortLabel => "Fake";
    public string DetailLabel => "Fake";
    public string DefaultName => "Fake";
    public IReadOnlyList<EndpointField> Fields => [];
    public bool IsSource { get; }
    public ISource CreateSource(string id, string name, JsonElement settings) => new FakeSource(id);
    public IOutput CreateOutput(string id, string name, JsonElement settings) => new FakeOutput(id);
}

internal sealed class TestConverter(ChannelType from, ChannelType to) : IChannelConverter
{
    public ChannelType From => from;
    public ChannelType To => to;
}
