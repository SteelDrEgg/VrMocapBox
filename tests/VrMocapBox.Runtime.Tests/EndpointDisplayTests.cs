using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class EndpointDisplayTests : IDisposable
{
    private readonly EngineHost _host = new(new RuntimeServices(), ownsServices: true);

    public void Dispose() => _host.Dispose();

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void SourceAddressUsesThePortClaim()
    {
        var all = _host.AddSource("vmc", "all", J("""{"port":39540,"loopbackOnly":false}"""));
        var lo = _host.AddSource("vmc", "lo", J("""{"port":39541,"loopbackOnly":true}"""));
        Assert.Equal("0.0.0.0:39540", EndpointInfo.SourceAddress(all, _host.Registry));
        Assert.Equal("127.0.0.1:39541", EndpointInfo.SourceAddress(lo, _host.Registry));
    }

    [Fact]
    public void SourceAddressIsEmptyWithoutAClaimOrPort()
    {
        var none = _host.AddSource("vmc", "none", J("""{"port":0}"""));
        var svr = _host.AddSource("steamvr", "svr", J("{}"));
        Assert.Equal("", EndpointInfo.SourceAddress(none, _host.Registry));
        Assert.Equal("", EndpointInfo.SourceAddress(svr, _host.Registry));
    }

    [Fact]
    public void CountOutputsFedByCountsDistinctOutputs()
    {
        var routing = new RoutingService(_host);
        var a = _host.AddSource("vmc", "a", J("""{"port":0}"""));
        var b = _host.AddSource("vmc", "b", J("""{"port":0}"""));
        var o1 = _host.AddOutput("vmc", "o1", J("""{"host":"127.0.0.1","port":39539}"""));
        var o2 = _host.AddOutput("vmc", "o2", J("""{"host":"127.0.0.1","port":39549}"""));
        Assert.Equal(0, routing.CountOutputsFedBy(a.Id));
        _host.Engine.Routes.Apply(o1.Id, a.Id, [ChannelPath.Body("Hips"), ChannelPath.Body("Spine")], ConflictResolution.ReplaceAll);
        Assert.Equal(1, routing.CountOutputsFedBy(a.Id));
        _host.Engine.Routes.Apply(o2.Id, a.Id, [ChannelPath.Body("Hips")], ConflictResolution.ReplaceAll);
        Assert.Equal(2, routing.CountOutputsFedBy(a.Id));
        Assert.Equal(0, routing.CountOutputsFedBy(b.Id));
    }
}
