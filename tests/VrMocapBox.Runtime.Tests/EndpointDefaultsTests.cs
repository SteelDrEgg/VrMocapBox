using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class EndpointDefaultsTests : IDisposable
{
    private readonly EngineHost _host;

    public EndpointDefaultsTests()
    {
        var registry = RuntimeAdapters.CreateRegistry();
        registry.Register(new ClaimingFactory());
        _host = new EngineHost(new RuntimeServices(registry));
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public void NameIsTheFactoryDefaultWhenFree()
    {
        var f = _host.Registry.Find("vmc-pose", true)!;
        Assert.Equal(f.DefaultName, EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc-pose", true));
    }

    [Fact]
    public void NameGetsANumberSuffixWhenTaken()
    {
        string baseName = _host.Registry.Find("vmc-pose", true)!.DefaultName;
        _host.AddSource("vmc-pose", baseName, Fakes.J("{}"));
        Assert.Equal(baseName + " 2", EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc-pose", true));
        _host.AddSource("vmc-pose", baseName + " 2", Fakes.J("{}"));
        Assert.Equal(baseName + " 3", EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc-pose", true));
    }

    [Fact]
    public void NamesOfTheOtherSideDoNotCount()
    {
        string srcName = _host.Registry.Find("vmc-pose", true)!.DefaultName;
        _host.AddOutput("vmc-pose", srcName, Fakes.J("{}"));
        Assert.Equal(srcName, EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc-pose", true));
    }

    [Fact]
    public void SettingsComeFromTheFieldDefaults()
    {
        var s = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "steamvr", true);
        Assert.Equal(60, s.GetProperty("rateHz").GetDouble());
        Assert.True(s.GetProperty("excludeVirtual").GetBoolean());
        Assert.Equal(0, EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "vmc-pose", true).EnumerateObject().Count());
    }

    [Fact]
    public void ClaimedPortSkipsPortsUsedByOtherSourcesAndReceivers()
    {
        int first = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "claim", true).GetProperty("port").GetInt32();
        _host.AddSource("claim", "a", Fakes.J($"{{\"port\":{first}}}"));
        int second = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "claim", true).GetProperty("port").GetInt32();
        Assert.True(second > first);
        _host.AddReceiver("vmc", new ReceiverSettings("rx", second));
        var s3 = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "claim", true);
        Assert.True(s3.GetProperty("port").GetInt32() > second);
        Assert.Null(EndpointValidator.CheckSourcePort(_host.Registry, _host.Engine, null, "claim", s3));
    }

    [Fact]
    public void UnknownKindThrows()
        => Assert.Throws<ArgumentException>(() => EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "nope", true));
}
