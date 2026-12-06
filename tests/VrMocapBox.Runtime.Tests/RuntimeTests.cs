using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public class RuntimeTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static int FreeUdpPort()
    {
        using var c = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)c.Client.LocalEndPoint!).Port;
    }

    private sealed class CountingObserver : IRouteObserver
    {
        public List<int> RouteCounts { get; } = new();
        public void OnRoutesChanged(Engine engine) => RouteCounts.Add(engine.Routes.GetAllRoutes().Count);
    }

    /// <summary>Host with the built-in adapters and a counting observer (no driver service is created: no VMT output is used).</summary>
    private static (EngineHost Host, CountingObserver Observer) NewHost()
    {
        var services = new RuntimeServices();
        var obs = new CountingObserver();
        services.Registry.AddRouteObserver(obs);
        return (new EngineHost(services, ownsServices: true), obs);
    }

    private static (EngineHost Host, CountingObserver Observer, string SrcId, string OutId) HostWithRoutes()
    {
        var (host, obs) = NewHost();
        var src = host.AddSource("vmc", "in", J("""{"port":0}"""));
        var o = host.AddOutput("vmc", "out", J("""{"host":"127.0.0.1","port":39539}"""));
        host.Engine.Routes.Apply(o.Id, src.Id, [ChannelPath.Body("Hips"), ChannelPath.Body("Spine")], ConflictResolution.ReplaceAll);
        return (host, obs, src.Id, o.Id);
    }

    // ---- registry / services ----

    [Fact]
    public void RegistryHasAllAdaptersAndTheVmtObserver()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        Assert.NotNull(reg.Find("vmc", true));
        Assert.NotNull(reg.Find("vmc", false));
        Assert.NotNull(reg.Find("steamvr", true));
        Assert.NotNull(reg.Find("vmt", false));
        Assert.Contains(reg.RouteObservers, o => o is VmtRouteObserver);
    }

    [Fact]
    public void DriverServiceIsCreatedOnDemandOnly()
    {
        using var services = new RuntimeServices();
        Assert.False(services.IsDriverCreated);
        using var host = new EngineHost(services);
        host.AddSource("vmc", "in", J("""{"port":0}"""));
        Assert.False(services.IsDriverCreated);
    }

    // ---- host: replace / observers ----

    [Fact]
    public void ReplaceSourceRestoresRoutes()
    {
        var (host, _, srcId, outId) = HostWithRoutes();
        using var _h = host;
        var fresh = host.ReplaceSource(srcId, "in2", J("""{"port":0}"""));
        Assert.Equal("in2", fresh.Name);
        Assert.Same(fresh, host.Engine.FindSource(srcId));
        var routes = host.Engine.Routes.GetRoutesForOutput(outId);
        Assert.Equal(2, routes.Count);
        Assert.All(routes, r => Assert.Equal(srcId, r.SourceId));
    }

    [Fact]
    public void ReplaceOutputRestoresRoutesAndClearsFault()
    {
        var (host, _, srcId, outId) = HostWithRoutes();
        using var _h = host;
        host.Faults[outId] = "boom";
        var fresh = host.ReplaceOutput(outId, "out2", J("""{"host":"127.0.0.1","port":39540}"""));
        Assert.Equal("out2", fresh.Name);
        Assert.False(host.Faults.ContainsKey(outId));
        Assert.Equal(2, host.Engine.Routes.GetRoutesForSource(srcId).Count);
    }

    [Fact]
    public void ObserversRunOnceAfterACompoundOperationNotDuringIt()
    {
        var (host, obs, srcId, _) = HostWithRoutes();
        using var _h = host;
        obs.RouteCounts.Clear();
        host.ReplaceSource(srcId, "in2", J("""{"port":0}"""));
        // The routes are removed and re-applied piecewise inside; the observer only sees the final state, once.
        Assert.Equal([2], obs.RouteCounts);
    }

    [Fact]
    public void ObserversRunForPlainRouteChanges()
    {
        var (host, obs, srcId, outId) = HostWithRoutes();
        using var _h = host;
        obs.RouteCounts.Clear();
        host.Engine.Routes.Remove(outId, ChannelPath.Body("Spine"));
        Assert.Equal([1], obs.RouteCounts);
        host.SyncRoutes();
        Assert.Equal([1, 1], obs.RouteCounts);
    }

    [Fact]
    public void LoadNotifiesObserversOnceAtTheEnd()
    {
        var (host, obs, _, _) = HostWithRoutes();
        using var _h = host;
        var cfg = host.Capture();
        obs.RouteCounts.Clear();
        host.Load(cfg);
        Assert.Equal([2], obs.RouteCounts);
        Assert.False(host.IsDirty);
    }

    [Fact]
    public void NextIdSkipsUsedIds()
    {
        var (host, _) = NewHost();
        using var _h = host;
        var a = host.AddSource("vmc", "a", J("""{"port":0}"""));
        var b = host.AddSource("vmc", "b", J("""{"port":0}"""));
        Assert.NotEqual(a.Id, b.Id);
    }

    // ---- port conflicts ----

    [Fact]
    public void PortConflictWithAnotherSourceIsReported()
    {
        var (host, _) = NewHost();
        using var _h = host;
        int port = FreeUdpPort();
        host.AddSource("vmc", "第一个", J($$"""{"port":{{port}}}"""));
        var msg = EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "vmc", J($$"""{"port":{{port}}}"""));
        Assert.Equal($"端口 {port} 已被本程序中的源「第一个」使用。请换一个端口。", msg);
    }

    [Fact]
    public void EditingASourceMayKeepItsOwnPort()
    {
        var (host, _) = NewHost();
        using var _h = host;
        int port = FreeUdpPort();
        var s = host.AddSource("vmc", "s", J($$"""{"port":{{port}}}"""));
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, s.Id, "vmc", J($$"""{"port":{{port}}}""")));
    }

    [Fact]
    public void PortUsedByAnotherProcessIsReported()
    {
        var (host, _) = NewHost();
        using var _h = host;
        using var blocker = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        int port = ((IPEndPoint)blocker.Client.LocalEndPoint!).Port;
        var msg = EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "vmc", J($$"""{"port":{{port}}}"""));
        Assert.Equal($"UDP 端口 {port} 已被其他程序占用（或没有权限绑定）。请关闭占用该端口的程序，或换一个端口。", msg);
    }

    [Fact]
    public void KindsWithoutPortClaimAreNotChecked()
    {
        var (host, _) = NewHost();
        using var _h = host;
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "steamvr", J("""{"port":80}""")));
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "vmc", J("""{"port":0}""")));
    }

    [Fact]
    public void VmcOutputsAndSourcesClaimPortsCorrectly()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        var src = Assert.IsAssignableFrom<IUdpPortClaim>(reg.Find("vmc", true));
        var outp = Assert.IsAssignableFrom<IUdpPortClaim>(reg.Find("vmc", false));
        Assert.Equal(1234, src.ListenPort(J("""{"port":1234}""")));
        Assert.True(src.IsLoopbackOnly(J("""{"port":1234,"loopbackOnly":true}""")));
        Assert.Null(outp.ListenPort(J("""{"port":1234}""")));
        Assert.Null(reg.Find("vmt", false) as IUdpPortClaim);
    }

    // ---- validation ----

    private static IReadOnlyList<EndpointField> VmcOut => RuntimeAdapters.CreateRegistry().Find("vmc", false)!.Fields;

    private static Dictionary<string, string> Defaults(IReadOnlyList<EndpointField> f) => EndpointSettingsCodec.ReadValues(f, default);

    [Fact]
    public void DefaultsValidate()
    {
        foreach (var fac in RuntimeAdapters.CreateRegistry().Factories)
            Assert.Null(EndpointValidator.ValidateFields(fac.Fields, fac.DefaultName, Defaults(fac.Fields)));
    }

    [Fact]
    public void ValidationMessagesComeFromDescriptors()
    {
        var f = VmcOut;
        var v = Defaults(f);
        Assert.Equal("名称不能为空。", EndpointValidator.ValidateFields(f, "  ", v));

        v["port"] = "abc";
        Assert.Equal("“目标端口”必须是整数。", EndpointValidator.ValidateFields(f, "n", v));
        v["port"] = "70000";
        Assert.Equal("“目标端口”必须在 1–65535 之间。", EndpointValidator.ValidateFields(f, "n", v));
        v["port"] = "0";
        Assert.Equal("“目标端口”必须在 1–65535 之间。", EndpointValidator.ValidateFields(f, "n", v));
        v["port"] = "39539";

        v["rateHz"] = "0";
        Assert.Equal("“发送频率 (Hz)”必须是 0–1000 之间的正数。", EndpointValidator.ValidateFields(f, "n", v));
        v["rateHz"] = "1000.5";
        Assert.Equal("“发送频率 (Hz)”必须是 0–1000 之间的正数。", EndpointValidator.ValidateFields(f, "n", v));
        v["rateHz"] = "NaN";
        Assert.NotNull(EndpointValidator.ValidateFields(f, "n", v));
        v["rateHz"] = "60";

        v["host"] = " ";
        Assert.Equal("“目标主机”不能为空。", EndpointValidator.ValidateFields(f, "n", v));
    }

    [Fact]
    public void OnlyPortFieldsGetThePortRange()
    {
        // The VMT device type is an Int-like choice but not a port: no range message for it.
        var reg = RuntimeAdapters.CreateRegistry();
        var vmt = reg.Find("vmt", false)!;
        Assert.DoesNotContain(vmt.Fields, f => f.IsPort);
        Assert.All(reg.Find("vmc", true)!.Fields.Where(f => f.Key == "port"), f => Assert.True(f.IsPort));
    }

    [Fact]
    public void FullValidationIncludesPortConflict()
    {
        var (host, _) = NewHost();
        using var _h = host;
        int port = FreeUdpPort();
        host.AddSource("vmc", "dup", J($$"""{"port":{{port}}}"""));
        var v = new Dictionary<string, string> { ["port"] = port.ToString(), ["loopbackOnly"] = "false" };
        Assert.Contains("已被本程序中的源", EndpointValidator.Validate(host.Registry, host.Engine, true, null, "vmc", "x", v));
        v["port"] = "abc";
        Assert.Equal("“监听端口”必须是整数。", EndpointValidator.Validate(host.Registry, host.Engine, true, null, "vmc", "x", v));
    }

    // ---- descriptors / codec ----

    [Fact]
    public void DescriptorsDescribeEachKind()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        var vmcIn = reg.Find("vmc", true)!;
        Assert.Equal("VMC 接收 (源)", vmcIn.KindLabel);
        Assert.Equal("VMC 输入", vmcIn.DefaultName);
        Assert.Equal(["port", "loopbackOnly"], vmcIn.Fields.Select(f => f.Key));
        var vmcOut = reg.Find("vmc", false)!;
        Assert.Equal("VMC 发送 (输出)", vmcOut.KindLabel);
        Assert.Equal(["host", "port", "rateHz", "sendVelocity"], vmcOut.Fields.Select(f => f.Key));
        var svr = reg.Find("steamvr", true)!;
        Assert.Equal(["rateHz", "excludeVirtual"], svr.Fields.Select(f => f.Key));
        var vmt = reg.Find("vmt", false)!;
        Assert.Equal("SteamVR 输出", vmt.ShortLabel);
        Assert.Equal("VMC 接收", vmcIn.ShortLabel);
        Assert.Equal("VMC 发送", vmcOut.ShortLabel);
        Assert.Equal("SteamVR 输入", svr.ShortLabel);
        Assert.Equal(["rateHz", "space", "deviceType"], vmt.Fields.Select(f => f.Key));
        Assert.Equal(EndpointFieldKind.IntChoice, vmt.Fields.Single(f => f.Key == "deviceType").Kind);
        Assert.Equal(VmtUiLogic.TypeOptions().Count, vmt.Fields.Single(f => f.Key == "deviceType").Choices!.Count);
    }

    [Fact]
    public void SettingsRoundTripPreservesUnknownKeysAndNumberTypes()
    {
        var vmt = RuntimeAdapters.CreateRegistry().Find("vmt", false)!;
        var original = J("""{"rateHz":72,"space":"raw","deviceType":3,"trackers":[{"index":0,"path":"Device/A"}],"extra":{"x":1}}""");
        var values = EndpointSettingsCodec.ReadValues(vmt.Fields, original);
        Assert.Equal("72", values["rateHz"]);
        Assert.Equal("raw", values["space"]);
        Assert.Equal("3", values["deviceType"]);

        values["rateHz"] = " 80 ";
        var result = EndpointSettingsCodec.BuildSettings(vmt.Fields, values, original);
        Assert.Equal(80, result.GetProperty("rateHz").GetDouble());
        Assert.Equal("raw", result.GetProperty("space").GetString());
        Assert.Equal(JsonValueKind.Number, result.GetProperty("deviceType").ValueKind);
        Assert.Equal(3, result.GetProperty("deviceType").GetInt32());
        Assert.Equal(JsonValueKind.Array, result.GetProperty("trackers").ValueKind);
        Assert.Equal("Device/A", result.GetProperty("trackers")[0].GetProperty("path").GetString());
        Assert.Equal(1, result.GetProperty("extra").GetProperty("x").GetInt32());
    }

    [Fact]
    public void CodecUsesDefaultsAndStoresBoolsAndIntsWithTheirJsonTypes()
    {
        var f = VmcOut;
        var values = Defaults(f);
        Assert.Equal("true", values["sendVelocity"]);
        Assert.Equal("39539", values["port"]);
        var s = EndpointSettingsCodec.BuildSettings(f, values);
        Assert.Equal(JsonValueKind.Number, s.GetProperty("port").ValueKind);
        Assert.Equal(JsonValueKind.True, s.GetProperty("sendVelocity").ValueKind);
        Assert.Equal("127.0.0.1", s.GetProperty("host").GetString());
        values["sendVelocity"] = "false";
        Assert.Equal(JsonValueKind.False, EndpointSettingsCodec.BuildSettings(f, values).GetProperty("sendVelocity").ValueKind);
    }
}
