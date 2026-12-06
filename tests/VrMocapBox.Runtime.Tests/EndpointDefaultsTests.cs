using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class EndpointDefaultsTests : IDisposable
{
    private readonly EngineHost _host = new(new RuntimeServices(), ownsServices: true);

    public void Dispose() => _host.Dispose();

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void NameIsTheFactoryDefaultWhenFree()
    {
        var f = _host.Registry.Find("vmc", true)!;
        Assert.Equal(f.DefaultName, EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc", true));
    }

    [Fact]
    public void NameGetsANumberSuffixWhenTaken()
    {
        string baseName = _host.Registry.Find("vmc", true)!.DefaultName;
        _host.AddSource("vmc", baseName, J("""{"port":0}"""));
        Assert.Equal(baseName + " 2", EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc", true));
        _host.AddSource("vmc", baseName + " 2", J("""{"port":0}"""));
        Assert.Equal(baseName + " 3", EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc", true));
    }

    [Fact]
    public void NamesOfTheOtherSideDoNotCount()
    {
        string srcName = _host.Registry.Find("vmc", true)!.DefaultName;
        _host.AddOutput("vmc", srcName, J("""{"host":"127.0.0.1","port":39539}"""));
        Assert.Equal(srcName, EndpointDefaults.SuggestName(_host.Registry, _host.Engine, "vmc", true));
    }

    [Fact]
    public void SettingsComeFromTheFieldDefaults()
    {
        var s = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "vmc", false);
        Assert.Equal("127.0.0.1", s.GetProperty("host").GetString());
        Assert.Equal(39539, s.GetProperty("port").GetInt32());
        Assert.Equal(60, s.GetProperty("rateHz").GetDouble());
        Assert.True(s.GetProperty("sendVelocity").GetBoolean());
    }

    [Fact]
    public void SourcePortSkipsPortsUsedByOtherSources()
    {
        int first = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "vmc", true).GetProperty("port").GetInt32();
        _host.AddSource("vmc", "a", J($"{{\"port\":{first}}}"));
        int second = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "vmc", true).GetProperty("port").GetInt32();
        Assert.True(second > first);
        _host.AddSource("vmc", "b", J($"{{\"port\":{second}}}"));
        var s3 = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "vmc", true);
        Assert.True(s3.GetProperty("port").GetInt32() > second);
        Assert.Null(EndpointValidator.CheckSourcePort(_host.Registry, _host.Engine, null, "vmc", s3));
    }

    [Fact]
    public void SourceWithoutPortFieldsKeepsDefaults()
    {
        var s = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "steamvr", true);
        Assert.Equal(60, s.GetProperty("rateHz").GetDouble());
    }

    [Fact]
    public void UnknownKindThrows()
        => Assert.Throws<ArgumentException>(() => EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, "nope", true));
}
