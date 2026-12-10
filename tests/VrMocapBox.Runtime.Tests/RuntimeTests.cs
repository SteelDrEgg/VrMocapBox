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
    private static (EngineHost Host, CountingObserver Observer) NewHost(Action<AdapterRegistry>? configure = null)
    {
        var registry = RuntimeAdapters.CreateRegistry();
        configure?.Invoke(registry);
        var services = new RuntimeServices(registry);
        var obs = new CountingObserver();
        registry.AddRouteObserver(obs);
        return (new EngineHost(services), obs);
    }

    private static EntryKey Key(string name) => Fakes.Key(name);

    /// <summary>A VMC pose input on a receiver, a VMC pose output on a transmitter, two routes (Hips, Spine).</summary>
    private static (EngineHost Host, CountingObserver Observer, string SrcId, string OutId, string RxId, string TxId) HostWithRoutes()
    {
        var (host, obs) = NewHost();
        var rx = host.AddReceiver("vmc", new ReceiverSettings("rx", 0));
        var tx = host.AddTransmitter("vmc", new TransmitterSettings("tx", "127.0.0.1", 39539));
        var src = host.AddSource("vmc-pose", "in", J("{}"), rx.Id);
        var o = host.AddOutput("vmc-pose", "out", J("{}"), tx.Id);
        host.Engine.Routes.Apply(o.Id, src.Id, Fakes.Poses("Hips", "Spine"), ConflictResolution.ReplaceAll);
        return (host, obs, src.Id, o.Id, rx.Id, tx.Id);
    }

    // ---- registry / services ----

    [Fact]
    public void RegistryHasAllAdaptersProtocolsAndTheVmtObserver()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        foreach (var kind in new[] { "vmc", "vmc-tracker", "vmc-pose", "vmb-tracker", "vmb-pose", "vmb-face", "ifacialmocap" })
        {
            Assert.NotNull(reg.Find(kind, true));
            Assert.NotNull(reg.Find(kind, false));
        }
        Assert.NotNull(reg.Find("steamvr", true));
        Assert.NotNull(reg.Find("papertracker", true));
        Assert.Null(reg.Find("papertracker", false));
        Assert.NotNull(reg.Find("vrcft", true));
        Assert.Null(reg.Find("vrcft", false));
        Assert.NotNull(reg.Find("vmt", false));
        Assert.Null(reg.Find("vmt", true));
        Assert.NotNull(reg.FindProtocol("vmc"));
        Assert.NotNull(reg.FindProtocol("vmb"));
        Assert.Contains(reg.RouteObservers, o => o is VmtRouteObserver);
        Assert.Equal(39540, reg.FindProtocol("vmc")!.DefaultReceivePort);
        Assert.Equal(39539, reg.FindProtocol("vmc")!.DefaultTransmitPort);
        Assert.Equal(39590, reg.FindProtocol("vmb")!.DefaultReceivePort);
        Assert.Equal(39590, reg.FindProtocol("vmb")!.DefaultTransmitPort);
    }

    [Fact]
    public void FactoriesDeclareTypeAndProtocolConsistently()
    {
        // One check for every adapter's factories (replaces the per-adapter registration tests).
        var reg = RuntimeAdapters.CreateRegistry();
        foreach (var f in reg.Factories)
        {
            if (f.ProtocolId is not null) Assert.NotNull(reg.FindProtocol(f.ProtocolId));
            foreach (var label in new[] { f.KindLabel, f.ShortLabel, f.DefaultName })
                Assert.DoesNotMatch(@"^[a-z0-9_-]+\.[a-z0-9_.-]+$", label); // a locale key left unresolved
            if (f.IsSource)
            {
                Assert.Throws<NotSupportedException>(() => f.CreateOutput("x", "x", J("{}")));
                if (f.Kind == "steamvr") continue; // would open the real OpenVR runtime
                using var s = f.CreateSource("x", "x", J("{}"));
                Assert.Equal(f.Kind, s.Kind);
                Assert.Same(f.DataType, s.Frames.Type);
                Assert.Equal(f.ProtocolId, s.ProtocolId);
                if (f.ProtocolId is not null) Assert.IsAssignableFrom<VrMocapBox.OscTransport.IOscInput>(s);
            }
            else
            {
                Assert.Throws<NotSupportedException>(() => f.CreateSource("x", "x", J("{}")));
                if (f.Kind == "vmt") continue; // a VMT output needs the driver service
                using var o = f.CreateOutput("x", "x", J("{}"));
                Assert.Equal(f.Kind, o.Kind);
                Assert.Same(f.DataType, o.InputType);
                Assert.Equal(f.ProtocolId, o.ProtocolId);
                if (f.ProtocolId is not null) Assert.IsAssignableFrom<VrMocapBox.OscTransport.IOscOutput>(o);
            }
        }
    }

    [Fact]
    public void DriverServiceIsCreatedOnDemandOnly()
    {
        using var services = new RuntimeServices();
        Assert.False(services.IsDriverCreated);
        using var host = new EngineHost(services);
        host.AddSource("vmc-pose", "in", J("{}"));
        Assert.False(services.IsDriverCreated);
    }

    // ---- host: replace / observers ----

    [Fact]
    public void ReplaceSourceKeepsRoutesAndTheReceiver()
    {
        var (host, _, srcId, outId, rxId, _) = HostWithRoutes();
        using var _h = host;
        var fresh = host.ReplaceSource(srcId, "in2", J("{}"));
        Assert.Equal("in2", fresh.Name);
        Assert.Same(fresh, host.Engine.FindSource(srcId));
        Assert.Equal(rxId, host.Engine.ReceiverOf(srcId));
        var routes = host.Engine.Routes.GetRoutesForOutput(outId);
        Assert.Equal(2, routes.Count);
        Assert.All(routes, r => Assert.Equal(srcId, r.SourceId));
    }

    [Fact]
    public void ReplaceOutputKeepsRoutesAndTheTransmitterAndClearsFault()
    {
        var (host, _, srcId, outId, _, txId) = HostWithRoutes();
        using var _h = host;
        host.Faults[outId] = "boom";
        var fresh = host.ReplaceOutput(outId, "out2", J("{}"));
        Assert.Equal("out2", fresh.Name);
        Assert.False(host.Faults.ContainsKey(outId));
        Assert.Equal(txId, host.Engine.TransmitterOf(outId));
        Assert.Equal(2, host.Engine.Routes.GetRoutesForSource(srcId).Count);
    }

    [Fact]
    public void ReplaceReceiverAndTransmitterKeepTheirUsers()
    {
        var (host, _, srcId, outId, rxId, txId) = HostWithRoutes();
        using var _h = host;
        host.Faults[txId] = "boom";
        host.ReplaceReceiver(rxId, new ReceiverSettings("rx2", 0, true));
        host.ReplaceTransmitter(txId, new TransmitterSettings("tx2", "127.0.0.1", 39600, 30));
        Assert.Equal("rx2", host.Engine.FindReceiver(rxId)!.Settings.Alias);
        Assert.Equal(30, host.Engine.FindTransmitter(txId)!.Settings.RateHz);
        Assert.Equal(rxId, host.Engine.ReceiverOf(srcId));
        Assert.Equal(txId, host.Engine.TransmitterOf(outId));
        Assert.False(host.Faults.ContainsKey(txId));
    }

    [Fact]
    public void SetReceiverAndTransmitterChangeTheAttachmentAndMarkDirty()
    {
        var (host, _, srcId, outId, rxId, txId) = HostWithRoutes();
        using var _h = host;
        host.MarkClean();
        int version = host.TopologyVersion;
        host.SetReceiver(srcId, null);
        host.SetTransmitter(outId, null);
        Assert.Null(host.Engine.ReceiverOf(srcId));
        Assert.Null(host.Engine.TransmitterOf(outId));
        Assert.True(host.IsDirty);
        Assert.True(host.TopologyVersion > version);
        host.SetReceiver(srcId, rxId);
        Assert.Equal(rxId, host.Engine.ReceiverOf(srcId));
        // a source cannot use a receiver of another protocol
        var vmbRx = host.AddReceiver("vmb", new ReceiverSettings("vmb", 0));
        Assert.Throws<ArgumentException>(() => host.SetReceiver(srcId, vmbRx.Id));
        host.SetTransmitter(outId, txId);
    }

    [Fact]
    public void RemovingAReceiverDetachesItsSources()
    {
        var (host, _, srcId, _, rxId, _) = HostWithRoutes();
        using var _h = host;
        host.RemoveReceiver(rxId);
        Assert.Null(host.Engine.FindReceiver(rxId));
        Assert.Null(host.Engine.ReceiverOf(srcId));
        Assert.NotNull(host.Engine.FindSource(srcId));
    }

    [Fact]
    public void EntriesVersionFollowsTheEntryLists()
    {
        var (host, _) = NewHost();
        using var _h = host;
        var src = new FakeSource<PoseFrame>("fake-in-1", "fake", PoseType.Instance);
        host.Engine.AddSource(src);
        int v = host.EntriesVersion;
        Fakes.SetPose(src, "Hips");
        Assert.True(host.EntriesVersion > v);
    }

    [Fact]
    public void ObserversRunOnceAfterACompoundOperationNotDuringIt()
    {
        var (host, obs, srcId, _, _, _) = HostWithRoutes();
        using var _h = host;
        obs.RouteCounts.Clear();
        host.ReplaceSource(srcId, "in2", J("{}"));
        Assert.Equal([2], obs.RouteCounts); // the routes are kept by the engine; the observer sees the final state once
    }

    [Fact]
    public void ObserversRunForPlainRouteChanges()
    {
        var (host, obs, _, outId, _, _) = HostWithRoutes();
        using var _h = host;
        obs.RouteCounts.Clear();
        host.Engine.Routes.Remove(outId, Key("Spine"));
        Assert.Equal([1], obs.RouteCounts);
        host.SyncRoutes();
        Assert.Equal([1, 1], obs.RouteCounts);
    }

    [Fact]
    public void LoadNotifiesObserversOnceAtTheEnd()
    {
        var (host, obs, _, _, _, _) = HostWithRoutes();
        using var _h = host;
        var cfg = host.Capture();
        obs.RouteCounts.Clear();
        host.Load(cfg);
        Assert.Equal([2], obs.RouteCounts);
        Assert.False(host.IsDirty);
        Assert.Single(host.Engine.Receivers);
        Assert.Single(host.Engine.Transmitters);
    }

    [Fact]
    public void NextIdIsUniqueAcrossAllNodeKinds()
    {
        var (host, _) = NewHost();
        using var _h = host;
        var a = host.AddSource("vmc-pose", "a", J("{}"));
        var b = host.AddSource("vmc-pose", "b", J("{}"));
        Assert.NotEqual(a.Id, b.Id);
        var rx1 = host.AddReceiver("vmc", new ReceiverSettings("a", 0));
        var rx2 = host.AddReceiver("vmc", new ReceiverSettings("b", 0));
        var tx1 = host.AddTransmitter("vmc", new TransmitterSettings("a", "127.0.0.1", 39539));
        Assert.Equal("vmc-rx-1", rx1.Id);
        Assert.Equal("vmc-rx-2", rx2.Id);
        Assert.Equal("vmc-tx-1", tx1.Id);
        Assert.Equal("vmc-pose-in-1", a.Id);
        // an id taken by any node kind is skipped
        Assert.Equal("vmc-rx-3", host.NextId("vmc-rx-"));
    }

    [Fact]
    public void UnknownKindsAndProtocolsAreRejected()
    {
        var (host, _) = NewHost();
        using var _h = host;
        Assert.Throws<InvalidOperationException>(() => host.AddSource("nope", "x", J("{}")));
        Assert.Throws<InvalidOperationException>(() => host.AddOutput("nope", "x", J("{}")));
        Assert.Throws<InvalidOperationException>(() => host.AddReceiver("nope", new ReceiverSettings("x", 1)));
        Assert.Throws<InvalidOperationException>(() => host.AddTransmitter("nope", new TransmitterSettings("x", "h", 1)));
        Assert.Throws<ArgumentException>(() => host.AddSource("vmc-pose", "x", J("{}"), "missing-rx"));
        Assert.Empty(host.Engine.Sources);
    }

    // ---- port conflicts (sources that claim a port themselves, and receivers) ----

    private static (EngineHost Host, CountingObserver Observer) ClaimHost() => NewHost(r => r.Register(new ClaimingFactory()));

    [Fact]
    public void PortConflictWithAnotherClaimingSourceIsReported()
    {
        var (host, _) = ClaimHost();
        using var _h = host;
        int port = FreeUdpPort();
        host.AddSource("claim", "第一个", J($$"""{"port":{{port}}}"""));
        var msg = EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "claim", J($$"""{"port":{{port}}}"""));
        Assert.Equal(Loc.F("runtime.validator.port_used_by_source", port, "第一个"), msg);
    }

    [Fact]
    public void PortConflictWithAReceiverIsReported()
    {
        var (host, _) = ClaimHost();
        using var _h = host;
        int port = FreeUdpPort();
        host.AddReceiver("vmc", new ReceiverSettings("VMC :x", port));
        var msg = EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "claim", J($$"""{"port":{{port}}}"""));
        Assert.Equal(Loc.F("runtime.validator.port_used_by_receiver", port, "VMC :x"), msg);
    }

    [Fact]
    public void EditingASourceMayKeepItsOwnPort()
    {
        var (host, _) = ClaimHost();
        using var _h = host;
        int port = FreeUdpPort();
        var s = host.AddSource("claim", "s", J($$"""{"port":{{port}}}"""));
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, s.Id, "claim", J($$"""{"port":{{port}}}""")));
    }

    [Fact]
    public void PortUsedByAnotherProcessIsReported()
    {
        var (host, _) = ClaimHost();
        using var _h = host;
        using var blocker = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        int port = ((IPEndPoint)blocker.Client.LocalEndPoint!).Port;
        var msg = EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "claim", J($$"""{"port":{{port}}}"""));
        Assert.Equal(Loc.F("runtime.validator.port_used_by_process", port), msg);
    }

    [Fact]
    public void KindsWithoutPortClaimAreNotChecked()
    {
        var (host, _) = ClaimHost();
        using var _h = host;
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "steamvr", J("""{"port":80}""")));
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "vmc-pose", J("""{"port":80}""")));
        Assert.Null(EndpointValidator.CheckSourcePort(host.Registry, host.Engine, null, "claim", J("""{"port":0}""")));
    }

    [Fact]
    public void OnlySelfTransportNetworkSourcesClaimPorts()
    {
        // Multi-type protocols (VMC, VMB) leave ports to the receivers; only the iFacialMocap, PaperTracker and VRCFT inputs listen themselves.
        var reg = RuntimeAdapters.CreateRegistry();
        foreach (var f in reg.Factories)
        {
            bool claims = f is IUdpPortClaim c && c.ListenPort(default) is not null;
            Assert.Equal(f.Kind is "ifacialmocap" or "papertracker" or "vrcft" && f.IsSource, claims);
        }
    }

    // ---- validation ----

    private static IReadOnlyList<EndpointField> ClaimFields => new ClaimingFactory().Fields;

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
        var f = RuntimeAdapters.CreateRegistry().Find("vmt", false)!.Fields;
        var v = Defaults(f);
        Assert.Equal(Loc.T("runtime.validator.name_empty"), EndpointValidator.ValidateFields(f, "  ", v));

        string rateError = Loc.F("runtime.validator.rate_range", Loc.T(f.Single(x => x.Key == "rateHz").LabelKey));
        v["rateHz"] = "0";
        Assert.Equal(rateError, EndpointValidator.ValidateFields(f, "n", v));
        v["rateHz"] = "1000.5";
        Assert.Equal(rateError, EndpointValidator.ValidateFields(f, "n", v));
        v["rateHz"] = "NaN";
        Assert.NotNull(EndpointValidator.ValidateFields(f, "n", v));
        v["rateHz"] = "60";
        Assert.Null(EndpointValidator.ValidateFields(f, "n", v));

        var pf = ClaimFields;
        var pv = Defaults(pf);
        pv["port"] = "abc";
        Assert.Equal(Loc.F("runtime.validator.must_be_int", Loc.T(pf.Single(x => x.Key == "port").LabelKey)), EndpointValidator.ValidateFields(pf, "n", pv));
        pv["port"] = "70000";
        Assert.Contains("1–65535", EndpointValidator.ValidateFields(pf, "n", pv));
        pv["port"] = "0";
        Assert.Contains("1–65535", EndpointValidator.ValidateFields(pf, "n", pv));
    }

    [Fact]
    public void OnlyPortFieldsGetThePortRange()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        Assert.DoesNotContain(reg.Find("vmt", false)!.Fields, f => f.IsPort);
        Assert.All(reg.Factories.Where(f => f.ProtocolId is not null), f => Assert.DoesNotContain(f.Fields, x => x.IsPort));
        Assert.Contains(reg.Find("ifacialmocap", true)!.Fields, f => f.IsPort);
    }

    [Fact]
    public void TextFieldsMayAllowEmpty()
    {
        IReadOnlyList<EndpointField> fields = [new("a", "x", EndpointFieldKind.Text, ""), new("b", "x", EndpointFieldKind.Text, "", AllowEmpty: true)];
        var v = new Dictionary<string, string> { ["a"] = "set", ["b"] = "" };
        Assert.Null(EndpointValidator.ValidateFields(fields, "n", v));
        v["a"] = " ";
        Assert.NotNull(EndpointValidator.ValidateFields(fields, "n", v));
    }

    [Fact]
    public void FullValidationIncludesPortConflict()
    {
        var (host, _) = ClaimHost();
        using var _h = host;
        int port = FreeUdpPort();
        host.AddSource("claim", "dup", J($$"""{"port":{{port}}}"""));
        var v = new Dictionary<string, string> { ["port"] = port.ToString() };
        Assert.Equal(Loc.F("runtime.validator.port_used_by_source", port, "dup"), EndpointValidator.Validate(host.Registry, host.Engine, true, null, "claim", "x", v));
        v["port"] = "abc";
        Assert.NotNull(EndpointValidator.Validate(host.Registry, host.Engine, true, null, "claim", "x", v)); // field errors: see above
        Assert.Contains("nope", EndpointValidator.Validate(host.Registry, host.Engine, true, null, "nope", "x", v));
    }

    // ---- descriptors / codec ----

    [Fact]
    public void DescriptorsDescribeEachKind()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        var vmcPoseIn = reg.Find("vmc-pose", true)!;
        Assert.Empty(vmcPoseIn.Fields);
        Assert.Equal("vmc-raw", reg.Find("vmc", true)!.DataType.Id);
        var svr = reg.Find("steamvr", true)!;
        Assert.Null(svr.ProtocolId);
        Assert.Equal(["rateHz", "excludeVirtual"], svr.Fields.Select(f => f.Key));
        var vmt = reg.Find("vmt", false)!;
        Assert.Null(vmt.ProtocolId);
        Assert.Equal(["rateHz", "space", "deviceType"], vmt.Fields.Select(f => f.Key));
        Assert.Equal(EndpointFieldKind.IntChoice, vmt.Fields.Single(f => f.Key == "deviceType").Kind);
        Assert.Equal(VmtUiLogic.TypeOptions().Count, vmt.Fields.Single(f => f.Key == "deviceType").Choices!.Count);
    }

    [Fact]
    public void SettingsRoundTripPreservesUnknownKeysAndNumberTypes()
    {
        var vmt = RuntimeAdapters.CreateRegistry().Find("vmt", false)!;
        var original = J("""{"rateHz":72,"space":"raw","deviceType":3,"trackers":[{"index":0,"serial":"A"}],"extra":{"x":1}}""");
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
        Assert.Equal("A", result.GetProperty("trackers")[0].GetProperty("serial").GetString());
        Assert.Equal(1, result.GetProperty("extra").GetProperty("x").GetInt32());
    }

    [Fact]
    public void CodecUsesDefaultsAndStoresBoolsAndNumbersWithTheirJsonTypes()
    {
        var f = RuntimeAdapters.CreateRegistry().Find("steamvr", true)!.Fields;
        var values = Defaults(f);
        Assert.Equal("true", values["excludeVirtual"]);
        Assert.Equal("60", values["rateHz"]);
        var s = EndpointSettingsCodec.BuildSettings(f, values);
        Assert.Equal(JsonValueKind.Number, s.GetProperty("rateHz").ValueKind);
        Assert.Equal(JsonValueKind.True, s.GetProperty("excludeVirtual").ValueKind);
        values["excludeVirtual"] = "false";
        Assert.Equal(JsonValueKind.False, EndpointSettingsCodec.BuildSettings(f, values).GetProperty("excludeVirtual").ValueKind);
    }
}
