using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class TransceiverServiceTests : IDisposable
{
    private readonly EngineHost _host;
    private readonly HashSet<int> _busy = new(); // ports the fake probe reports as occupied by "another process"
    private readonly TransceiverService _svc;

    public TransceiverServiceTests()
    {
        var registry = RuntimeAdapters.CreateRegistry();
        registry.Register(new ClaimingFactory());
        _host = new EngineHost(new RuntimeServices(registry));
        _svc = new TransceiverService(_host, (port, _) => !_busy.Contains(port));
    }

    public void Dispose() => _host.Dispose();

    // ---- protocols / defaults ----

    [Fact]
    public void ProtocolsListTheRegisteredMultiTypeProtocols()
    {
        var p = _svc.Protocols;
        Assert.Equal(["vmc", "vmb"], p.Select(x => x.Id));
        var vmc = p.Single(x => x.Id == "vmc");
        Assert.Equal("VMC", vmc.Label);
        Assert.Equal(39540, vmc.DefaultReceivePort);
        Assert.Equal(39539, vmc.DefaultTransmitPort);
    }

    [Fact]
    public void CreateReceiverStartsAtTheProtocolDefaultPortWithTheDefaultAlias()
    {
        var r = _svc.CreateReceiver("vmc");
        Assert.True(r.Ok);
        var info = _svc.GetReceiver(r.Id!)!;
        Assert.Equal("vmc-rx-1", info.Id);
        Assert.Equal(39540, info.Port);
        Assert.False(info.LoopbackOnly);
        Assert.Equal("VMC :39540", info.Alias);
        Assert.False(info.InUse);
        Assert.Equal("vmc", info.ProtocolId);
        var vmb = _svc.GetReceiver(_svc.CreateReceiver("vmb").Id!)!;
        Assert.Equal(39590, vmb.Port);
        Assert.Equal("VMB :39590", vmb.Alias);
    }

    [Fact]
    public void CreateReceiverSkipsPortsOfReceiversClaimsAndOtherProcesses()
    {
        Assert.Equal(39540, _svc.GetReceiver(_svc.CreateReceiver("vmc").Id!)!.Port);
        Assert.Equal(39541, _svc.GetReceiver(_svc.CreateReceiver("vmc").Id!)!.Port); // another receiver holds 39540
        _host.AddSource("claim", "claimed", Fakes.J("""{"port":39542}"""));
        _busy.Add(39543);
        var r = _svc.GetReceiver(_svc.CreateReceiver("vmc").Id!)!;
        Assert.Equal(39544, r.Port); // 39542 claimed by a source, 39543 busy
        Assert.Equal("VMC :39544", r.Alias);
        Assert.Equal(39545, _svc.FindFreeReceivePort("vmc"));
    }

    [Fact]
    public void CreateReceiverWithTheRealProbeFindsABindablePort()
    {
        var svc = new TransceiverService(_host);
        var r = svc.CreateReceiver("vmc");
        Assert.True(r.Ok);
        Assert.True(svc.GetReceiver(r.Id!)!.Port >= 39540);
    }

    [Fact]
    public void CreateTransmitterDefaultsToLoopbackAndTheDefaultSendPort()
    {
        var r = _svc.CreateTransmitter("vmc");
        Assert.True(r.Ok);
        var t = _svc.GetTransmitter(r.Id!)!;
        Assert.Equal("vmc-tx-1", t.Id);
        Assert.Equal("127.0.0.1", t.Host);
        Assert.Equal(39539, t.Port);
        Assert.Equal(60, t.RateHz);
        Assert.Equal("VMC → 127.0.0.1:39539", t.Alias);
        // two transmitters to the same target are allowed
        Assert.True(_svc.CreateTransmitter("vmc").Ok);
        Assert.Equal(2, _svc.ListTransmitters("vmc").Count);
    }

    [Fact]
    public void CreateWithAnUnknownProtocolFails()
    {
        Assert.False(_svc.CreateReceiver("nope").Ok);
        Assert.False(_svc.CreateTransmitter("nope").Ok);
        Assert.Empty(_host.Engine.Receivers);
    }

    // ---- listing / users ----

    [Fact]
    public void ListingShowsUsersAndFiltersByProtocol()
    {
        var rx = _svc.CreateReceiver("vmc").Id!;
        var tx = _svc.CreateTransmitter("vmc").Id!;
        _svc.CreateReceiver("vmb");
        var src = _host.AddSource("vmc-pose", "Body", Fakes.J("{}"), rx);
        var o = _host.AddOutput("vmc-pose", "Out", Fakes.J("{}"), tx);

        Assert.Equal(2, _svc.ListReceivers().Count);
        Assert.Equal([rx], _svc.ListReceivers("vmc").Select(r => r.Id));
        var r0 = _svc.GetReceiver(rx)!;
        Assert.True(r0.InUse);
        Assert.Equal([new TransceiverUser(src.Id, "Body", "vmc-pose", true)], r0.Users);
        var t0 = _svc.GetTransmitter(tx)!;
        Assert.Equal([new TransceiverUser(o.Id, "Out", "vmc-pose", false)], t0.Users);
        Assert.Null(_svc.GetReceiver("missing"));
    }

    [Fact]
    public void UsersFollowTheAttachment()
    {
        var a = _svc.CreateReceiver("vmc").Id!;
        var b = _svc.CreateReceiver("vmc").Id!;
        var src = _host.AddSource("vmc-pose", "Body", Fakes.J("{}"), a);
        Assert.True(_svc.GetReceiver(a)!.InUse);
        Assert.False(_svc.GetReceiver(b)!.InUse);
        _host.SetReceiver(src.Id, b);
        Assert.False(_svc.GetReceiver(a)!.InUse);
        Assert.Equal(["Body"], _svc.GetReceiver(b)!.Users.Select(u => u.Name));
    }

    // ---- update ----

    [Fact]
    public void UpdateReceiverAppliesSettingsAndKeepsTheUsers()
    {
        var rx = _svc.CreateReceiver("vmc").Id!;
        var src = _host.AddSource("vmc-pose", "Body", Fakes.J("{}"), rx);
        var r = _svc.UpdateReceiver(rx, "  Quest  ", 39600, true);
        Assert.True(r.Ok);
        var info = _svc.GetReceiver(rx)!;
        Assert.Equal("Quest", info.Alias);
        Assert.Equal(39600, info.Port);
        Assert.True(info.LoopbackOnly);
        Assert.Equal(rx, _host.Engine.ReceiverOf(src.Id)); // "usage follows the change"
        Assert.Equal([src.Id], info.Users.Select(u => u.Id));
    }

    [Fact]
    public void UpdateTransmitterAppliesSettingsAndKeepsTheUsers()
    {
        var tx = _svc.CreateTransmitter("vmc").Id!;
        var o = _host.AddOutput("vmc-pose", "Out", Fakes.J("{}"), tx);
        Assert.True(_svc.UpdateTransmitter(tx, "Warudo", " 192.168.1.5 ", 40000, 90).Ok);
        var info = _svc.GetTransmitter(tx)!;
        Assert.Equal(("Warudo", "192.168.1.5", 40000, 90), (info.Alias, info.Host, info.Port, info.RateHz));
        Assert.Equal(tx, _host.Engine.TransmitterOf(o.Id));
        Assert.Equal([o.Id], info.Users.Select(u => u.Id));
    }

    [Fact]
    public void ReceiverValidation()
    {
        var a = _svc.CreateReceiver("vmc").Id!; // 39540
        var b = _svc.CreateReceiver("vmc").Id!; // 39541
        Assert.Equal(Loc.T("runtime.validator.alias_empty"), _svc.ValidateReceiver(a, "  ", 39540, false));
        Assert.Contains("1–65535", _svc.ValidateReceiver(a, "x", 0, false));
        Assert.Contains("1–65535", _svc.ValidateReceiver(a, "x", 70000, false));
        Assert.Contains("39541", _svc.ValidateReceiver(a, "x", 39541, false)); // held by another receiver
        Assert.Null(_svc.ValidateReceiver(a, "x", 39540, false)); // its own port
        Assert.Null(_svc.ValidateReceiver(null, "x", 39550, false));
        _busy.Add(39551);
        Assert.Contains("39551", _svc.ValidateReceiver(a, "x", 39551, false)); // another process
        _host.AddSource("claim", "c", Fakes.J("""{"port":39552}"""));
        Assert.Contains("c", _svc.ValidateReceiver(a, "x", 39552, false));

        var before = _svc.GetReceiver(a)!;
        var r = _svc.UpdateReceiver(a, "x", 39541, false);
        Assert.False(r.Ok);
        Assert.NotNull(r.Error);
        Assert.Equal(before.Port, _svc.GetReceiver(a)!.Port); // nothing changed
        Assert.NotNull(b);
        Assert.False(_svc.UpdateReceiver("missing", "x", 39550, false).Ok);
    }

    [Fact]
    public void TransmitterValidation()
    {
        Assert.Equal(Loc.T("runtime.validator.alias_empty"), _svc.ValidateTransmitter(" ", "h", 1, 60));
        Assert.Equal(Loc.T("runtime.validator.host_empty"), _svc.ValidateTransmitter("a", " ", 1, 60));
        Assert.Contains("1–65535", _svc.ValidateTransmitter("a", "h", 0, 60));
        Assert.Contains("1–65535", _svc.ValidateTransmitter("a", "h", 65536, 60));
        Assert.NotNull(_svc.ValidateTransmitter("a", "h", 1, 0));
        Assert.NotNull(_svc.ValidateTransmitter("a", "h", 1, 1000.5));
        Assert.NotNull(_svc.ValidateTransmitter("a", "h", 1, double.NaN));
        Assert.Null(_svc.ValidateTransmitter("a", "h", 65535, 1000));
        var tx = _svc.CreateTransmitter("vmc").Id!;
        Assert.False(_svc.UpdateTransmitter(tx, "a", "", 1, 60).Ok);
        Assert.Equal("127.0.0.1", _svc.GetTransmitter(tx)!.Host);
        Assert.False(_svc.UpdateTransmitter("missing", "a", "h", 1, 60).Ok);
    }

    // ---- remove ----

    [Fact]
    public void ReceiversInUseCannotBeRemoved()
    {
        var rx = _svc.CreateReceiver("vmc").Id!;
        var src = _host.AddSource("vmc-pose", "Body", Fakes.J("{}"), rx);
        var r = _svc.RemoveReceiver(rx);
        Assert.False(r.Ok);
        Assert.Equal([src.Id], r.Users.Select(u => u.Id));
        Assert.Contains("Body", r.Error);
        Assert.NotNull(_svc.GetReceiver(rx));
        Assert.Equal(rx, _host.Engine.ReceiverOf(src.Id));

        _host.SetReceiver(src.Id, null);
        Assert.True(_svc.RemoveReceiver(rx).Ok);
        Assert.Null(_svc.GetReceiver(rx));
        Assert.False(_svc.RemoveReceiver(rx).Ok);
    }

    [Fact]
    public void TransmittersInUseCannotBeRemoved()
    {
        var tx = _svc.CreateTransmitter("vmc").Id!;
        var o = _host.AddOutput("vmc-pose", "Out", Fakes.J("{}"), tx);
        var r = _svc.RemoveTransmitter(tx);
        Assert.False(r.Ok);
        Assert.Equal([o.Id], r.Users.Select(u => u.Id));
        _host.RemoveOutput(o.Id);
        Assert.True(_svc.RemoveTransmitter(tx).Ok);
        Assert.Empty(_svc.ListTransmitters());
    }

    [Fact]
    public void UnusedReceiversStayUntilRemoved()
    {
        var rx = _svc.CreateReceiver("vmc").Id!;
        var src = _host.AddSource("vmc-pose", "Body", Fakes.J("{}"), rx);
        _host.RemoveSource(src.Id);
        var info = _svc.GetReceiver(rx);
        Assert.NotNull(info);
        Assert.False(info!.InUse); // shown as "unused" in the UI
    }

    // ---- status ----

    [Fact]
    public void StatusOfARunningReceiverAndTransmitterIsReported()
    {
        var rx = _host.AddReceiver("vmc", new ReceiverSettings("rx", 0)).Id;
        var tx = _host.AddTransmitter("vmc", new TransmitterSettings("tx", "127.0.0.1", 39539)).Id;
        Assert.Equal(EndpointState.Stopped, _svc.GetReceiver(rx)!.State);
        _host.Start();
        var r = _svc.GetReceiver(rx)!;
        Assert.Equal(EndpointState.Running, r.State);
        Assert.Equal(Loc.T("runtime.state.running"), r.StateLabel);
        Assert.Equal(EndpointState.Running, _svc.GetTransmitter(tx)!.State);
        Assert.Null(_svc.GetTransmitter(tx)!.Fault);
        Assert.Empty(_svc.GetReceiver(rx)!.UnknownAddresses);
    }
}
