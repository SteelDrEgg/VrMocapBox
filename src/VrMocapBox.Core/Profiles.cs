using System.Text.Json;
using System.Text.Json.Serialization;

namespace VrMocapBox.Core;

/// <summary>Creates sources or outputs of one adapter kind.</summary>
public interface IAdapterFactory
{
    /// <summary>Kind id, e.g. "vmc-pose". Unique per side (source / output).</summary>
    string Kind { get; }
    bool IsSource { get; }
    /// <summary>The type the created sources produce / outputs accept.</summary>
    DataType DataType { get; }
    /// <summary>Multi-type protocol whose receiver/transmitter the endpoints attach to (e.g. "vmc"), or null when they do their own I/O.</summary>
    string? ProtocolId => null;
    /// <summary>Label of the kind in the add menu. Localized: implementations call <c>L.T</c> on every read.</summary>
    string KindLabel { get; }
    /// <summary>Short badge-style label for cards and lists (e.g. "VMC 姿态"). Localized on every read.</summary>
    string ShortLabel { get; }
    /// <summary>One short line under the kind's card in the add window (what it talks to / needs). Localized on every read; empty when none.</summary>
    string Description => "";
    /// <summary>Default endpoint name proposed for a new endpoint of this kind. Localized on every read.</summary>
    string DefaultName { get; }
    /// <summary>The editable settings of this kind (see <see cref="EndpointField"/>). Receiver/transmitter choice is not a field.</summary>
    IReadOnlyList<EndpointField> Fields { get; }
    ISource CreateSource(string id, string name, JsonElement settings);
    IOutput CreateOutput(string id, string name, JsonElement settings);
}

/// <summary>Registry of adapter factories keyed by (kind, source/output), protocols keyed by id, and route observers.</summary>
public sealed class AdapterRegistry
{
    private readonly List<IAdapterFactory> _factories = new();
    private readonly List<IProtocol> _protocols = new();
    private readonly List<IRouteObserver> _routeObservers = new();

    public IReadOnlyList<IAdapterFactory> Factories { get { lock (_factories) return _factories.ToArray(); } }
    public IReadOnlyList<IProtocol> Protocols { get { lock (_protocols) return _protocols.ToArray(); } }
    public IReadOnlyList<IRouteObserver> RouteObservers { get { lock (_routeObservers) return _routeObservers.ToArray(); } }

    /// <summary>Registers an observer that the engine host calls after routing changes.</summary>
    public void AddRouteObserver(IRouteObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        lock (_routeObservers) _routeObservers.Add(observer);
    }

    public void Register(IAdapterFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_factories)
        {
            if (_factories.Any(f => f.IsSource == factory.IsSource && string.Equals(f.Kind, factory.Kind, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Adapter '{factory.Kind}' ({(factory.IsSource ? "source" : "output")}) is already registered.");
            _factories.Add(factory);
        }
    }

    /// <summary>Registers a multi-type protocol. Registering the same id twice throws.</summary>
    public void RegisterProtocol(IProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        lock (_protocols)
        {
            if (_protocols.Any(p => string.Equals(p.Id, protocol.Id, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Protocol '{protocol.Id}' is already registered.");
            _protocols.Add(protocol);
        }
    }

    public IAdapterFactory? Find(string kind, bool isSource)
    {
        lock (_factories)
            return _factories.FirstOrDefault(f => f.IsSource == isSource && string.Equals(f.Kind, kind, StringComparison.OrdinalIgnoreCase));
    }

    public IProtocol? FindProtocol(string id)
    {
        lock (_protocols)
            return _protocols.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A source or output. <see cref="Transceiver"/> = id of the receiver/transmitter it is attached to (multi-type protocols only).</summary>
public sealed record EndpointConfig(string Id, string Kind, string Name, JsonElement Settings, string? Transceiver = null);

public sealed record ReceiverConfig(string Id, string Protocol, string Alias, int Port, bool LoopbackOnly = false);

public sealed record TransmitterConfig(string Id, string Protocol, string Alias, string Host, int Port, double RateHz = 60);

/// <summary>Entry <see cref="Entry"/> (by name, e.g. "LeftHand", "JawOpen", a tracker serial) of <see cref="OutputId"/> comes from <see cref="SourceId"/>.</summary>
public sealed record RouteConfig(string OutputId, string Entry, string SourceId);

/// <summary>A whole profile (JSON: camelCase, indented).</summary>
public sealed record ProfileConfig
{
    public List<ReceiverConfig> Receivers { get; init; } = [];
    public List<TransmitterConfig> Transmitters { get; init; } = [];
    public List<EndpointConfig> Sources { get; init; } = [];
    public List<EndpointConfig> Outputs { get; init; } = [];
    public List<RouteConfig> Routes { get; init; } = [];
    public double EntryTimeoutSeconds { get; init; } = 1.0;
}

/// <summary>JSON persistence of profiles and building engines from them.</summary>
public static class ProfileSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static JsonElement EmptySettings() => JsonDocument.Parse("{}").RootElement.Clone();

    private static JsonElement Normalize(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? EmptySettings() : e;

    private static ProfileConfig Fix(ProfileConfig c) => c with
    {
        Receivers = c.Receivers ?? [],
        Transmitters = c.Transmitters ?? [],
        Sources = (c.Sources ?? []).Select(e => e with { Settings = Normalize(e.Settings) }).ToList(),
        Outputs = (c.Outputs ?? []).Select(e => e with { Settings = Normalize(e.Settings) }).ToList(),
        Routes = c.Routes ?? [],
    };

    public static string Serialize(ProfileConfig config) => JsonSerializer.Serialize(Fix(config), Options);

    public static ProfileConfig Deserialize(string json)
        => Fix(JsonSerializer.Deserialize<ProfileConfig>(json, Options) ?? throw new JsonException("Empty profile."));

    public static Engine Build(ProfileConfig config, AdapterRegistry registry) => Build(config, registry, out _);

    /// <summary>
    /// Builds an engine (not started). Unknown kinds/protocols, failing factories, bad attachments, dangling routes, routes between
    /// different types and unknown entry names are skipped and reported in <paramref name="warnings"/>.
    /// </summary>
    public static Engine Build(ProfileConfig config, AdapterRegistry registry, out IReadOnlyList<string> warnings)
    {
        config = Fix(config);
        var warn = new List<string>();
        double timeout = double.IsFinite(config.EntryTimeoutSeconds) ? Math.Clamp(config.EntryTimeoutSeconds, 0.05, 3600) : 1.0;
        var engine = new Engine { EntryTimeout = TimeSpan.FromSeconds(timeout) };

        foreach (var r in config.Receivers)
        {
            var p = registry.FindProtocol(r.Protocol);
            if (p is null) { warn.Add(L.F("core.profile.unknown_protocol", r.Protocol, r.Id)); continue; }
            try { engine.AddReceiver(p.CreateReceiver(r.Id, new ReceiverSettings(r.Alias ?? r.Id, r.Port, r.LoopbackOnly))); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_transceiver_failed", r.Id, ex.Message)); }
        }
        foreach (var t in config.Transmitters)
        {
            var p = registry.FindProtocol(t.Protocol);
            if (p is null) { warn.Add(L.F("core.profile.unknown_protocol", t.Protocol, t.Id)); continue; }
            try { engine.AddTransmitter(p.CreateTransmitter(t.Id, new TransmitterSettings(t.Alias ?? t.Id, t.Host ?? "127.0.0.1", t.Port, t.RateHz))); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_transceiver_failed", t.Id, ex.Message)); }
        }
        foreach (var e in config.Sources)
        {
            var f = registry.Find(e.Kind, true);
            if (f is null) { warn.Add(L.F("core.profile.unknown_source_kind", e.Kind, e.Id)); continue; }
            ISource s;
            try { s = f.CreateSource(e.Id, e.Name, e.Settings); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_source_failed", e.Id, e.Kind, ex.Message)); continue; }
            string? rx = e.Transceiver;
            if (rx is not null && (engine.FindReceiver(rx) is not { } r || r.ProtocolId != s.ProtocolId))
            {
                warn.Add(L.F("core.profile.attachment_skipped", e.Id, rx));
                rx = null;
            }
            try { engine.AddSource(s, rx); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_source_failed", e.Id, e.Kind, ex.Message)); Quiet(s.Dispose); }
        }
        foreach (var e in config.Outputs)
        {
            var f = registry.Find(e.Kind, false);
            if (f is null) { warn.Add(L.F("core.profile.unknown_output_kind", e.Kind, e.Id)); continue; }
            IOutput o;
            try { o = f.CreateOutput(e.Id, e.Name, e.Settings); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_output_failed", e.Id, e.Kind, ex.Message)); continue; }
            string? tx = e.Transceiver;
            if (tx is not null && (engine.FindTransmitter(tx) is not { } t || t.ProtocolId != o.ProtocolId))
            {
                warn.Add(L.F("core.profile.attachment_skipped", e.Id, tx));
                tx = null;
            }
            try { engine.AddOutput(o, tx); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_output_failed", e.Id, e.Kind, ex.Message)); Quiet(o.Dispose); }
        }
        foreach (var g in config.Routes.GroupBy(r => (r.OutputId, r.SourceId)))
        {
            var (oid, sid) = g.Key;
            var o = engine.FindOutput(oid);
            if (o is null || engine.FindSource(sid) is null)
            {
                foreach (var r in g) warn.Add(L.F("core.profile.route_skipped", r.SourceId, r.OutputId, r.Entry));
                continue;
            }
            if (!engine.CanRoute(sid, oid))
            {
                warn.Add(L.F("core.profile.route_type_mismatch", sid, oid));
                continue;
            }
            var keys = new List<EntryKey>();
            foreach (var r in g)
            {
                if (r.Entry is not null && o.InputType.TryGetKey(r.Entry, out var k))
                {
                    if (o.AcceptsEntry(k)) keys.Add(k);
                    else warn.Add(L.F("core.profile.route_not_accepted", r.Entry, r.OutputId));
                }
                else warn.Add(L.F("core.profile.route_unknown_entry", r.Entry, r.OutputId));
            }
            engine.Routes.Apply(oid, sid, keys, ConflictResolution.ReplaceAll);
        }
        warnings = warn;
        return engine;
    }

    /// <summary>The engine's current state as a profile.</summary>
    public static ProfileConfig Capture(Engine engine) => new()
    {
        Receivers = engine.Receivers.Select(r => new ReceiverConfig(r.Id, r.ProtocolId, r.Settings.Alias, r.Settings.Port, r.Settings.LoopbackOnly)).ToList(),
        Transmitters = engine.Transmitters.Select(t => new TransmitterConfig(t.Id, t.ProtocolId, t.Settings.Alias, t.Settings.Host, t.Settings.Port, t.Settings.RateHz)).ToList(),
        Sources = engine.Sources.Select(s => new EndpointConfig(s.Id, s.Kind, s.Name, Normalize(s.GetSettings()), engine.ReceiverOf(s.Id))).ToList(),
        Outputs = engine.Outputs.Select(o => new EndpointConfig(o.Id, o.Kind, o.Name, Normalize(o.GetSettings()), engine.TransmitterOf(o.Id))).ToList(),
        Routes = engine.Outputs.SelectMany(o => engine.Routes.GetRoutesForOutput(o.Id))
            .Select(r => new RouteConfig(r.OutputId, r.Entry.Name, r.SourceId)).ToList(),
        EntryTimeoutSeconds = engine.EntryTimeout.TotalSeconds,
    };

    private static void Quiet(Action a)
    {
        try { a(); } catch (Exception) { }
    }
}
