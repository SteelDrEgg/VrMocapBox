using System.Collections.Concurrent;
using System.Text.Json;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>
/// Owns the current <see cref="Engine"/> and the profile file state. Engine events (raised on background threads)
/// only bump version counters / dirty flags here; the UI polls them from its timer.
/// Route changes are forwarded to the <see cref="IRouteObserver"/>s of the registry (once at the end of compound operations).
/// </summary>
public sealed class EngineHost : IDisposable
{
    private int _topologyVersion, _routesVersion, _channelsVersion;
    private readonly HashSet<ISource> _hooked = new();
    private long _dirtySinceTicks; // Environment.TickCount64 of the last change, 0 = clean

    private readonly bool _ownsServices;

    /// <param name="services">Registry and driver service used by this host.</param>
    /// <param name="ownsServices">Dispose <paramref name="services"/> together with the host.</param>
    public EngineHost(RuntimeServices services, bool ownsServices = false)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        _ownsServices = ownsServices;
        Engine = Attach(new Engine());
    }

    public RuntimeServices Services { get; }
    public AdapterRegistry Registry => Services.Registry;
    /// <summary>Process-wide VMB driver service (feedback listener + automatic room matrix); created on first access.</summary>
    public VmbDriverService Driver => Services.Driver;
    public Engine Engine { get; private set; }
    public IReadOnlyList<string> LoadWarnings { get; private set; } = [];
    public ConcurrentDictionary<string, string> Faults { get; } = new();

    public int TopologyVersion => Volatile.Read(ref _topologyVersion);
    public int RoutesVersion => Volatile.Read(ref _routesVersion);
    public int ChannelsVersion => Volatile.Read(ref _channelsVersion);

    /// <summary>True when the profile changed since the last save/autosave.</summary>
    public bool IsDirty => Interlocked.Read(ref _dirtySinceTicks) != 0;
    public long DirtySinceTicks => Interlocked.Read(ref _dirtySinceTicks);
    public void MarkClean() => Interlocked.Exchange(ref _dirtySinceTicks, 0);
    public void MarkDirty() => Interlocked.Exchange(ref _dirtySinceTicks, Math.Max(1, Environment.TickCount64));

    private Engine Attach(Engine e)
    {
        _hooked.Clear();
        e.TopologyChanged += OnTopology;
        e.Routes.Changed += OnRoutes;
        e.OutputFaulted += (id, ex) => Faults[id] = ex.Message;
        HookSources(e);
        return e;
    }

    private void HookSources(Engine e)
    {
        lock (_hooked)
            foreach (var s in e.Sources)
                if (_hooked.Add(s)) s.Store.ChannelsChanged += OnChannels;
    }

    private void OnTopology()
    {
        HookSources(Engine);
        Interlocked.Increment(ref _topologyVersion);
        Interlocked.Increment(ref _routesVersion);
        Interlocked.Increment(ref _channelsVersion);
        MarkDirty();
    }

    private void OnRoutes() { Interlocked.Increment(ref _routesVersion); MarkDirty(); SyncRoutes(); }

    // While endpoints are being recreated their routes are removed and re-applied piecewise: notifying then would
    // e.g. unassign tracker rows. Compound operations suspend the notification and run it once at the end.
    private int _syncSuspended;

    /// <summary>Tells all route observers of the registry that the routes changed (the single funnel for route changes; no-op while suspended).</summary>
    public void SyncRoutes()
    {
        if (Volatile.Read(ref _syncSuspended) != 0) return;
        var engine = Engine;
        foreach (var o in Registry.RouteObservers) o.OnRoutesChanged(engine);
    }

    private IDisposable SuspendSync()
    {
        Interlocked.Increment(ref _syncSuspended);
        return new Resume(this);
    }

    private sealed class Resume(EngineHost host) : IDisposable
    {
        public void Dispose()
        {
            if (Interlocked.Decrement(ref host._syncSuspended) == 0) host.SyncRoutes();
        }
    }
    private void OnChannels() => Interlocked.Increment(ref _channelsVersion);

    // ---- profile ----

    public ProfileConfig Capture() => ProfileSerializer.Capture(Engine);

    /// <summary>Replaces the engine with one built from <paramref name="config"/> (not started).</summary>
    public void Load(ProfileConfig config)
    {
        using var suspend = SuspendSync();
        bool wasRunning = Engine.IsRunning;
        Engine.Dispose();
        Faults.Clear();
        var engine = ProfileSerializer.Build(config, Registry, out var warnings);
        LoadWarnings = warnings;
        Engine = Attach(engine);
        Interlocked.Increment(ref _topologyVersion);
        Interlocked.Increment(ref _routesVersion);
        Interlocked.Increment(ref _channelsVersion);
        if (wasRunning) Engine.Start();
        MarkClean();
    }

    public void NewProfile() => Load(new ProfileConfig([], [], []));

    public void Start() => Engine.Start();
    public void Stop() => Engine.Stop();

    // ---- endpoints ----

    public string NextId(string prefix)
    {
        for (int i = 1; ; i++)
        {
            string id = $"{prefix}{i}";
            if (Engine.FindSource(id) is null && Engine.FindOutput(id) is null) return id;
        }
    }

    public ISource AddSource(string kind, string name, JsonElement settings)
    {
        var f = Registry.Find(kind, true) ?? throw new InvalidOperationException(L.F("runtime.engine.unknown_source_kind", kind));
        var s = f.CreateSource(NextId(kind + "-in-"), name, settings);
        Engine.AddSource(s);
        return s;
    }

    public IOutput AddOutput(string kind, string name, JsonElement settings)
    {
        var f = Registry.Find(kind, false) ?? throw new InvalidOperationException(L.F("runtime.engine.unknown_output_kind", kind));
        var o = f.CreateOutput(NextId(kind + "-out-"), name, settings);
        Engine.AddOutput(o);
        return o;
    }

    /// <summary>Recreates the source with the same id (Engine.RemoveSource drops its routes, so they are restored).</summary>
    public ISource ReplaceSource(string id, string name, JsonElement settings)
    {
        using var suspend = SuspendSync();
        var old = Engine.FindSource(id) ?? throw new InvalidOperationException(L.T("runtime.engine.source_missing"));
        var f = Registry.Find(old.Kind, true)!;
        var fresh = f.CreateSource(id, name, settings);
        var routes = Engine.Routes.GetRoutesForSource(id).ToArray();
        Engine.RemoveSource(id);
        Engine.AddSource(fresh);
        foreach (var g in routes.GroupBy(r => r.OutputId))
            Engine.Routes.Apply(g.Key, id, g.Select(r => r.Path), ConflictResolution.ReplaceAll);
        return fresh;
    }

    /// <summary>Recreates the output with the same id and restores its routes.</summary>
    public IOutput ReplaceOutput(string id, string name, JsonElement settings)
    {
        using var suspend = SuspendSync();
        var old = Engine.FindOutput(id) ?? throw new InvalidOperationException(L.T("runtime.engine.output_missing"));
        var f = Registry.Find(old.Kind, false)!;
        var fresh = f.CreateOutput(id, name, settings);
        var routes = Engine.Routes.GetRoutesForOutput(id).ToArray();
        Faults.TryRemove(id, out _);
        Engine.RemoveOutput(id);
        Engine.AddOutput(fresh);
        foreach (var g in routes.GroupBy(r => r.SourceId))
            Engine.Routes.Apply(id, g.Key, g.Select(r => r.Path), ConflictResolution.ReplaceAll);
        return fresh;
    }

    /// <summary>Removes the source; its routes go with it.</summary>
    public void RemoveSource(string id) => Engine.RemoveSource(id);

    /// <summary>Removes the output together with its routes and recorded fault.</summary>
    public void RemoveOutput(string id)
    {
        Faults.TryRemove(id, out _);
        Engine.RemoveOutput(id);
    }

    public int CountRoutesForSource(string id) => Engine.Routes.GetRoutesForSource(id).Count;
    public int CountRoutesForOutput(string id) => Engine.Routes.GetRoutesForOutput(id).Count;

    public void Dispose()
    {
        Engine.Dispose();
        if (_ownsServices) Services.Dispose();
    }
}
