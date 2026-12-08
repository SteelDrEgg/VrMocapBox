using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class EndpointDisplayTests : IDisposable
{
    private readonly AdapterRegistry _registry;
    private readonly EngineHost _host;

    public EndpointDisplayTests()
    {
        _registry = RuntimeAdapters.CreateRegistry();
        _registry.Register(new ClaimingFactory());
        _host = new EngineHost(new RuntimeServices(_registry));
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public void SourceAddressOfAProtocolSourceIsTheReceiverAlias()
    {
        var rx = _host.AddReceiver("vmc", new ReceiverSettings("Warudo in", 39540));
        var s = _host.AddSource("vmc-pose", "s", Fakes.J("{}"), rx.Id);
        var free = _host.AddSource("vmc-pose", "free", Fakes.J("{}"));
        Assert.Equal("Warudo in", EndpointInfo.SourceAddress(_host.Engine, s, _registry));
        Assert.Equal(Loc.T("runtime.endpoint.no_receiver"), EndpointInfo.SourceAddress(_host.Engine, free, _registry));
    }

    [Fact]
    public void SourceAddressUsesThePortClaimOfSelfTransportSources()
    {
        var all = _host.AddSource("claim", "all", Fakes.J("""{"port":39540,"loopbackOnly":false}"""));
        var lo = _host.AddSource("claim", "lo", Fakes.J("""{"port":39541,"loopbackOnly":true}"""));
        var svr = _host.AddSource("steamvr", "svr", Fakes.J("{}"));
        Assert.Equal("0.0.0.0:39540", EndpointInfo.SourceAddress(_host.Engine, all, _registry));
        Assert.Equal("127.0.0.1:39541", EndpointInfo.SourceAddress(_host.Engine, lo, _registry));
        Assert.Equal("", EndpointInfo.SourceAddress(_host.Engine, svr, _registry));
    }

    [Fact]
    public void OutputTargetIsTheTransmitterAliasOrHostAndPort()
    {
        var tx = _host.AddTransmitter("vmc", new TransmitterSettings("Warudo", "127.0.0.1", 39539));
        var on = _host.AddOutput("vmc-pose", "on", Fakes.J("{}"), tx.Id);
        var off = _host.AddOutput("vmc-pose", "off", Fakes.J("{}"));
        Assert.Equal("Warudo", EndpointInfo.OutputTarget(_host.Engine, on));
        Assert.Equal(Loc.T("runtime.endpoint.no_transmitter"), EndpointInfo.OutputTarget(_host.Engine, off));
        Assert.Equal("127.0.0.1:39539", EndpointInfo.TransmitterAddress(tx));
    }

    [Fact]
    public void SettingsTargetReadsHostAndPort()
    {
        var o = new TargetOutput("""{"host":"10.0.0.2","port":1234}""");
        Assert.Equal("10.0.0.2:1234", EndpointInfo.SettingsTarget(o));
        Assert.Equal("", EndpointInfo.SettingsTarget(new TargetOutput("{}")));
    }

    private sealed class TargetOutput(string settings) : IOutput
    {
        public string Id => "t";
        public string Name => "t";
        public string Kind => "t";
        public DataType InputType => TrackerType.Instance;
        public OutputStatus Status => OutputStatus.Stopped;
        public void Start() { }
        public void Stop() { }
        public System.Text.Json.JsonElement GetSettings() => Fakes.J(settings);
        public void Dispose() { }
    }

    [Fact]
    public void NetworkListenPortsAreReceiverPortsPlusClaimedPortsWithoutLoopback()
    {
        _host.AddReceiver("vmc", new ReceiverSettings("a", 39541));
        _host.AddReceiver("vmc", new ReceiverSettings("lo", 39542, LoopbackOnly: true));
        _host.AddReceiver("vmb", new ReceiverSettings("b", 39590));
        _host.AddSource("claim", "claimed", Fakes.J("""{"port":39540}"""));
        _host.AddSource("claim", "claimed-lo", Fakes.J("""{"port":39543,"loopbackOnly":true}"""));
        _host.AddSource("claim", "ephemeral", Fakes.J("""{"port":0}"""));
        _host.AddSource("steamvr", "svr", Fakes.J("{}"));
        Assert.Equal(new[] { 39540, 39541, 39590 }, EndpointInfo.NetworkListenPorts(_host.Engine, _registry));
        Assert.Equal(new[] { 39541 }, EndpointInfo.NetworkListenPorts(_host.Engine.Receivers[0]));
        Assert.Empty(EndpointInfo.NetworkListenPorts(_host.Engine.Receivers[1]));
    }

    [Fact]
    public void ReceiverDiagnosticsListUnknownAddressesSorted()
    {
        var rx = new FakeReceiver(new ReceiverStatus(EndpointState.Running, "ok", 12, 5, ["/b", "/a"]));
        var d = EndpointInfo.DescribeReceiver(rx);
        Assert.Equal(["/a", "/b"], d.UnknownAddresses);
        Assert.Equal(5, d.UnknownMessageCount);
        Assert.Contains("12", d.Text);
        Assert.Contains("5", d.Text);
    }

    [Fact]
    public void TransmitterDiagnosticsDescribeConflictsWithOutputNames()
    {
        var tx = _host.AddTransmitter("vmc", new TransmitterSettings("T", "127.0.0.1", 39539));
        var o1 = _host.AddOutput("vmc-pose", "Pose", Fakes.J("{}"), tx.Id);
        var o2 = _host.AddOutput("vmc", "Raw", Fakes.J("{}"), tx.Id);
        var c = new EntryConflict("/VMC/Ext/Bone/Pos|Head", o1.Id, o2.Id);
        Assert.Equal(Loc.F("runtime.transmitter_diag.conflict", "Pose", "Raw", "/VMC/Ext/Bone/Pos|Head"), EndpointInfo.DescribeConflict(_host.Engine, c));
        Assert.Equal(Loc.F("runtime.transmitter_diag.conflict", "gone", "Raw", "k"), EndpointInfo.DescribeConflict(_host.Engine, new EntryConflict("k", "gone", o2.Id)));
    }

    private sealed class FakeReceiver(ReceiverStatus status) : IReceiver
    {
        public string Id => "r";
        public string ProtocolId => "vmc";
        public ReceiverSettings Settings => new("r", 1);
        public ReceiverStatus Status => status;
        public void Start() { }
        public void Stop() { }
        public void Attach(ISource source) { }
        public void Detach(ISource source) { }
        public void Dispose() { }
    }
}
