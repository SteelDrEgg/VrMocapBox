using System.Globalization;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Runtime;

/// <summary>A multi-type protocol (VMC, VMB) that has receivers and transmitters.</summary>
public sealed record ProtocolInfo(string Id, string Label, int DefaultReceivePort, int DefaultTransmitPort);

/// <summary>A source (input) or output that is attached to a receiver / transmitter.</summary>
public sealed record TransceiverUser(string Id, string Name, string Kind, bool IsSource);

/// <summary>A receiver as the UI shows it. <see cref="InUse"/> = it has users (and cannot be removed); otherwise it is shown as "unused".</summary>
public sealed record ReceiverInfo(
    string Id, string ProtocolId, string ProtocolLabel, string Alias, int Port, bool LoopbackOnly,
    EndpointState State, string StateLabel, string? Message, double PacketsPerSecond,
    long UnknownMessageCount, IReadOnlyList<string> UnknownAddresses,
    IReadOnlyList<TransceiverUser> Users)
{
    public bool InUse => Users.Count > 0;
}

/// <summary>Two outputs of a transmitter wrote the same message key in one frame; <see cref="Text"/> is the display text.</summary>
public sealed record TransmitterConflictInfo(string Key, string FirstOutputId, string FirstOutputName, string SecondOutputId, string SecondOutputName, string Text);

/// <summary>A transmitter as the UI shows it. <see cref="Fault"/> = why it could not start (e.g. unresolvable host), else null.</summary>
public sealed record TransmitterInfo(
    string Id, string ProtocolId, string ProtocolLabel, string Alias, string Host, int Port, double RateHz,
    EndpointState State, string StateLabel, string? Message, double FramesPerSecond, long ErrorCount,
    IReadOnlyList<TransmitterConflictInfo> Conflicts, string? Fault,
    IReadOnlyList<TransceiverUser> Users)
{
    public bool InUse => Users.Count > 0;
}

/// <summary>
/// Result of a receiver/transmitter operation. <see cref="Id"/> is the id of the created/changed node. On failure <see cref="Error"/> is a
/// localized message; for a refused removal <see cref="Users"/> lists the users that block it.
/// </summary>
public sealed record TransceiverResult(bool Ok, string? Id, string? Error, IReadOnlyList<TransceiverUser> Users)
{
    public static TransceiverResult Success(string id) => new(true, id, null, []);
    public static TransceiverResult Failure(string error, IReadOnlyList<TransceiverUser>? users = null) => new(false, null, error, users ?? []);
}

/// <summary>
/// Management of receivers and transmitters for the UI: listing with users and status, creating with a free port and a default alias,
/// editing (validated), removing (refused while in use). No UI types. Receivers/transmitters nobody uses stay (shown as unused).
/// </summary>
public sealed class TransceiverService
{
    private readonly EngineHost _host;
    private readonly Func<int, bool, bool> _portProbe;

    /// <param name="portProbe">(port, loopbackOnly) → can the port be bound right now. Default: <see cref="UdpOscReceiver.IsPortAvailable(int,bool)"/> (tests inject fakes).</param>
    public TransceiverService(EngineHost host, Func<int, bool, bool>? portProbe = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _portProbe = portProbe ?? UdpOscReceiver.IsPortAvailable;
    }

    private Engine Engine => _host.Engine;

    // ---- protocols ----

    /// <summary>The registered multi-type protocols.</summary>
    public IReadOnlyList<ProtocolInfo> Protocols
        => _host.Registry.Protocols.Select(p => new ProtocolInfo(p.Id, p.Label, p.DefaultReceivePort, p.DefaultTransmitPort)).ToList();

    // ---- listing ----

    /// <summary>Receivers (of one protocol, or all), in creation order.</summary>
    public IReadOnlyList<ReceiverInfo> ListReceivers(string? protocolId = null)
        => Engine.Receivers.Where(r => protocolId is null || r.ProtocolId == protocolId).Select(Describe).ToList();

    /// <summary>Transmitters (of one protocol, or all), in creation order.</summary>
    public IReadOnlyList<TransmitterInfo> ListTransmitters(string? protocolId = null)
        => Engine.Transmitters.Where(t => protocolId is null || t.ProtocolId == protocolId).Select(Describe).ToList();

    public ReceiverInfo? GetReceiver(string id) => Engine.FindReceiver(id) is { } r ? Describe(r) : null;

    public TransmitterInfo? GetTransmitter(string id) => Engine.FindTransmitter(id) is { } t ? Describe(t) : null;

    /// <summary>The users (sources) of a receiver.</summary>
    public IReadOnlyList<TransceiverUser> UsersOfReceiver(string id)
        => Engine.SourcesOf(id).Select(s => new TransceiverUser(s.Id, s.Name, s.Kind, true)).ToList();

    /// <summary>The users (outputs) of a transmitter.</summary>
    public IReadOnlyList<TransceiverUser> UsersOfTransmitter(string id)
        => Engine.OutputsOf(id).Select(o => new TransceiverUser(o.Id, o.Name, o.Kind, false)).ToList();

    private ReceiverInfo Describe(IReceiver r)
    {
        var st = r.Status;
        return new(r.Id, r.ProtocolId, ProtocolLabel(r.ProtocolId), r.Settings.Alias, r.Settings.Port, r.Settings.LoopbackOnly,
            st.State, EndpointInfo.StateLabel(st.State), st.Message, st.PacketsPerSecond,
            st.UnknownMessageCount, (st.UnknownAddresses ?? []).OrderBy(a => a, StringComparer.Ordinal).ToList(), UsersOfReceiver(r.Id));
    }

    private TransmitterInfo Describe(ITransmitter t)
    {
        var st = t.Status;
        var conflicts = (st.Conflicts ?? []).Select(c =>
        {
            string a = Engine.FindOutput(c.FirstOutputId)?.Name ?? c.FirstOutputId, b = Engine.FindOutput(c.SecondOutputId)?.Name ?? c.SecondOutputId;
            return new TransmitterConflictInfo(c.Key, c.FirstOutputId, a, c.SecondOutputId, b, EndpointInfo.DescribeConflict(Engine, c));
        }).ToList();
        _host.Faults.TryGetValue(t.Id, out var fault);
        return new(t.Id, t.ProtocolId, ProtocolLabel(t.ProtocolId), t.Settings.Alias, t.Settings.Host, t.Settings.Port, t.Settings.RateHz,
            st.State, EndpointInfo.StateLabel(st.State), st.Message, st.FramesPerSecond, st.ErrorCount, conflicts, fault, UsersOfTransmitter(t.Id));
    }

    private string ProtocolLabel(string id) => _host.Registry.FindProtocol(id)?.Label ?? id;

    // ---- defaults ----

    /// <summary>Default alias of a receiver: "&lt;protocol&gt; :&lt;port&gt;" (e.g. "VMC :39540").</summary>
    public string DefaultReceiverAlias(string protocolId, int port)
        => L.F("runtime.transceiver.default_receiver_alias", ProtocolLabel(protocolId), port.ToString(CultureInfo.InvariantCulture));

    /// <summary>Default alias of a transmitter: "&lt;protocol&gt; → &lt;host&gt;:&lt;port&gt;" (e.g. "VMC → 127.0.0.1:39539").</summary>
    public string DefaultTransmitterAlias(string protocolId, string host, int port)
        => L.F("runtime.transceiver.default_transmitter_alias", ProtocolLabel(protocolId), host, port.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// The first usable receive port at or above the protocol's default: not used by another receiver, not claimed by a
    /// self-transport source and bindable on this computer. Null when none is left.
    /// </summary>
    public int? FindFreeReceivePort(string protocolId, bool loopbackOnly = false)
    {
        var p = _host.Registry.FindProtocol(protocolId) ?? throw new ArgumentException(L.F("runtime.engine.unknown_protocol", protocolId), nameof(protocolId));
        for (int port = Math.Max(1, p.DefaultReceivePort); port <= 65535; port++)
            if (EndpointValidator.FindPortOwner(_host.Registry, Engine, port) is null && _portProbe(port, loopbackOnly)) return port;
        return null;
    }

    // ---- create ----

    /// <summary>Creates a receiver on a free port with the default alias (listening on all interfaces).</summary>
    public TransceiverResult CreateReceiver(string protocolId)
    {
        if (_host.Registry.FindProtocol(protocolId) is null) return TransceiverResult.Failure(L.F("runtime.engine.unknown_protocol", protocolId));
        if (FindFreeReceivePort(protocolId) is not int port) return TransceiverResult.Failure(L.T("runtime.transceiver.no_free_port"));
        try { return TransceiverResult.Success(_host.AddReceiver(protocolId, new ReceiverSettings(DefaultReceiverAlias(protocolId, port), port)).Id); }
        catch (Exception ex) { return TransceiverResult.Failure(ex.Message); }
    }

    /// <summary>Creates a transmitter to 127.0.0.1 and the protocol's default send port, 60 Hz, with the default alias.</summary>
    public TransceiverResult CreateTransmitter(string protocolId)
    {
        var p = _host.Registry.FindProtocol(protocolId);
        if (p is null) return TransceiverResult.Failure(L.F("runtime.engine.unknown_protocol", protocolId));
        const string host = "127.0.0.1";
        try { return TransceiverResult.Success(_host.AddTransmitter(protocolId, new TransmitterSettings(DefaultTransmitterAlias(protocolId, host, p.DefaultTransmitPort), host, p.DefaultTransmitPort)).Id); }
        catch (Exception ex) { return TransceiverResult.Failure(ex.Message); }
    }

    // ---- validate / update ----

    /// <summary>Error message for the given receiver settings, or null. <paramref name="editingId"/> = the receiver being edited (its own port is fine).</summary>
    public string? ValidateReceiver(string? editingId, string alias, int port, bool loopbackOnly)
    {
        if (string.IsNullOrWhiteSpace(alias)) return L.T("runtime.validator.alias_empty");
        if (port < 1 || port > 65535) return L.F("runtime.validator.port_range", L.T("runtime.transceiver.port"));
        if (EndpointValidator.FindPortOwner(_host.Registry, Engine, port, exceptReceiverId: editingId) is { } owner) return owner;
        // The receiver being edited may hold the port itself; only probe when the port changes.
        bool own = editingId is not null && Engine.FindReceiver(editingId) is { } cur && cur.Settings.Port == port;
        if (!own && !_portProbe(port, loopbackOnly)) return L.F("runtime.validator.port_used_by_process", port);
        return null;
    }

    /// <summary>Error message for the given transmitter settings, or null.</summary>
    public string? ValidateTransmitter(string alias, string host, int port, double rateHz)
    {
        if (string.IsNullOrWhiteSpace(alias)) return L.T("runtime.validator.alias_empty");
        if (string.IsNullOrWhiteSpace(host)) return L.T("runtime.validator.host_empty");
        if (port < 1 || port > 65535) return L.F("runtime.validator.port_range", L.T("runtime.transceiver.port"));
        if (!double.IsFinite(rateHz) || rateHz <= 0 || rateHz > 1000) return L.F("runtime.validator.rate_range", L.T("runtime.transceiver.rate"));
        return null;
    }

    /// <summary>Validates and applies new settings (the node is recreated with the same id; its users stay attached).</summary>
    public TransceiverResult UpdateReceiver(string id, string alias, int port, bool loopbackOnly)
    {
        if (Engine.FindReceiver(id) is null) return TransceiverResult.Failure(L.T("runtime.engine.receiver_missing"));
        if (ValidateReceiver(id, alias, port, loopbackOnly) is { } error) return TransceiverResult.Failure(error);
        try { _host.ReplaceReceiver(id, new ReceiverSettings(alias.Trim(), port, loopbackOnly)); return TransceiverResult.Success(id); }
        catch (Exception ex) { return TransceiverResult.Failure(ex.Message); }
    }

    /// <summary>Validates and applies new settings (the node is recreated with the same id; its users stay attached).</summary>
    public TransceiverResult UpdateTransmitter(string id, string alias, string host, int port, double rateHz)
    {
        if (Engine.FindTransmitter(id) is null) return TransceiverResult.Failure(L.T("runtime.engine.transmitter_missing"));
        if (ValidateTransmitter(alias, host, port, rateHz) is { } error) return TransceiverResult.Failure(error);
        try { _host.ReplaceTransmitter(id, new TransmitterSettings(alias.Trim(), host.Trim(), port, rateHz)); return TransceiverResult.Success(id); }
        catch (Exception ex) { return TransceiverResult.Failure(ex.Message); }
    }

    // ---- remove ----

    /// <summary>Removes the receiver unless it is in use (then nothing changes, the error and the users are returned).</summary>
    public TransceiverResult RemoveReceiver(string id)
    {
        if (Engine.FindReceiver(id) is null) return TransceiverResult.Failure(L.T("runtime.engine.receiver_missing"));
        var users = UsersOfReceiver(id);
        if (users.Count > 0) return TransceiverResult.Failure(L.F("runtime.transceiver.in_use", string.Join(", ", users.Select(u => u.Name))), users);
        _host.RemoveReceiver(id);
        return TransceiverResult.Success(id);
    }

    /// <summary>Removes the transmitter unless it is in use (then nothing changes, the error and the users are returned).</summary>
    public TransceiverResult RemoveTransmitter(string id)
    {
        if (Engine.FindTransmitter(id) is null) return TransceiverResult.Failure(L.T("runtime.engine.transmitter_missing"));
        var users = UsersOfTransmitter(id);
        if (users.Count > 0) return TransceiverResult.Failure(L.F("runtime.transceiver.in_use", string.Join(", ", users.Select(u => u.Name))), users);
        _host.RemoveTransmitter(id);
        return TransceiverResult.Success(id);
    }
}
