using System.Text.Json;

namespace VrMocapBox.Core;

/// <summary>Creates sources or outputs of one adapter kind.</summary>
public interface IAdapterFactory
{
    string Kind { get; }
    bool IsSource { get; }
    /// <summary>Label of the kind in the add menu, e.g. the VMC receiver label. Localized: implementations call <c>L.T</c> on every read.</summary>
    string KindLabel { get; }
    /// <summary>Short badge-style type label for cards and lists (e.g. "VMC 接收"). Localized on every read.</summary>
    string ShortLabel { get; }
    /// <summary>Default endpoint name proposed for a new endpoint of this kind. Localized on every read.</summary>
    string DefaultName { get; }
    /// <summary>The editable settings of this kind (see <see cref="EndpointField"/>).</summary>
    IReadOnlyList<EndpointField> Fields { get; }
    ISource CreateSource(string id, string name, JsonElement settings);
    IOutput CreateOutput(string id, string name, JsonElement settings);
}

/// <summary>Registry of adapter factories keyed by (kind, source/output).</summary>
public sealed class AdapterRegistry
{
    private readonly List<IAdapterFactory> _factories = new();
    private readonly List<IRouteObserver> _routeObservers = new();

    public IReadOnlyList<IAdapterFactory> Factories { get { lock (_factories) return _factories.ToArray(); } }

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

    public IAdapterFactory? Find(string kind, bool isSource)
    {
        lock (_factories)
            return _factories.FirstOrDefault(f => f.IsSource == isSource && string.Equals(f.Kind, kind, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record EndpointConfig(string Id, string Kind, string Name, JsonElement Settings);
public sealed record RouteConfig(string OutputId, string Path, string SourceId);
public sealed record ProfileConfig(List<EndpointConfig> Sources, List<EndpointConfig> Outputs, List<RouteConfig> Routes, double ChannelTimeoutSeconds = 1.0);

/// <summary>JSON persistence of profiles and building engines from them.</summary>
public static class ProfileSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static JsonElement EmptySettings() => JsonDocument.Parse("{}").RootElement.Clone();

    private static JsonElement Normalize(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? EmptySettings() : e;

    public static string Serialize(ProfileConfig config)
    {
        var fixedConfig = config with
        {
            Sources = config.Sources.Select(e => e with { Settings = Normalize(e.Settings) }).ToList(),
            Outputs = config.Outputs.Select(e => e with { Settings = Normalize(e.Settings) }).ToList(),
        };
        return JsonSerializer.Serialize(fixedConfig, Options);
    }

    public static ProfileConfig Deserialize(string json)
    {
        var cfg = JsonSerializer.Deserialize<ProfileConfig>(json, Options) ?? throw new JsonException("Empty profile.");
        return cfg with
        {
            Sources = (cfg.Sources ?? new()).Select(e => e with { Settings = Normalize(e.Settings) }).ToList(),
            Outputs = (cfg.Outputs ?? new()).Select(e => e with { Settings = Normalize(e.Settings) }).ToList(),
            Routes = cfg.Routes ?? new(),
        };
    }

    public static Engine Build(ProfileConfig config, AdapterRegistry registry) => Build(config, registry, out _);

    /// <summary>Builds an engine; unknown kinds, failing factories and dangling routes are skipped and reported in <paramref name="warnings"/>.</summary>
    public static Engine Build(ProfileConfig config, AdapterRegistry registry, out IReadOnlyList<string> warnings)
    {
        var warn = new List<string>();
        double timeout = double.IsFinite(config.ChannelTimeoutSeconds) ? Math.Clamp(config.ChannelTimeoutSeconds, 0.05, 3600) : 1.0;
        var engine = new Engine { ChannelTimeout = TimeSpan.FromSeconds(timeout) };
        foreach (var e in config.Sources ?? new())
        {
            var f = registry.Find(e.Kind, true);
            if (f is null) { warn.Add(L.F("core.profile.unknown_source_kind", e.Kind, e.Id)); continue; }
            try { engine.AddSource(f.CreateSource(e.Id, e.Name, Normalize(e.Settings))); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_source_failed", e.Id, e.Kind, ex.Message)); }
        }
        foreach (var e in config.Outputs ?? new())
        {
            var f = registry.Find(e.Kind, false);
            if (f is null) { warn.Add(L.F("core.profile.unknown_output_kind", e.Kind, e.Id)); continue; }
            try { engine.AddOutput(f.CreateOutput(e.Id, e.Name, Normalize(e.Settings))); }
            catch (Exception ex) { warn.Add(L.F("core.profile.create_output_failed", e.Id, e.Kind, ex.Message)); }
        }
        foreach (var r in config.Routes ?? new())
        {
            if (engine.FindOutput(r.OutputId) is null || engine.FindSource(r.SourceId) is null)
            {
                warn.Add(L.F("core.profile.route_skipped", r.SourceId, r.OutputId, r.Path));
                continue;
            }
            engine.Routes.Apply(r.OutputId, r.SourceId, [new ChannelPath(r.Path)], ConflictResolution.ReplaceAll);
        }
        warnings = warn;
        return engine;
    }

    public static ProfileConfig Capture(Engine engine)
    {
        var sources = engine.Sources.Select(s => new EndpointConfig(s.Id, s.Kind, s.Name, Normalize(s.GetSettings()))).ToList();
        var outputs = engine.Outputs.Select(o => new EndpointConfig(o.Id, o.Kind, o.Name, Normalize(o.GetSettings()))).ToList();
        var routes = new List<RouteConfig>();
        foreach (var o in engine.Outputs)
            foreach (var r in engine.Routes.GetRoutesForOutput(o.Id))
                routes.Add(new RouteConfig(r.OutputId, r.Path.Value, r.SourceId));
        return new ProfileConfig(sources, outputs, routes, engine.ChannelTimeout.TotalSeconds);
    }
}
