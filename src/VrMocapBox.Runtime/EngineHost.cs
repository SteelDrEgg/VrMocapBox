using System.Collections.Concurrent;
using System.Text.Json;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>
/// Owns the current <see cref="Engine"/> and the profile file state (sources, outputs, receivers, transmitters). Engine events (raised on background threads)
/// only bump version counters / dirty flags here; the UI polls them from its timer.
/// Route changes are forwarded to the <see cref="IRouteObserver"/>s of the registry (once at the end of compound operations).
/// </summary>
public sealed class EngineHost : IDisposable
{
    private int _topologyVersion, _routesVersion, _entriesVersion;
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
    /// <summary>Last start/run failure message per endpoint id (outputs and transmitters; cleared when the node is replaced or removed).</summary>
    public ConcurrentDictionary<string, string> Faults { get; } = new();

    public int TopologyVersion => Volatile.Read(ref _topologyVersion);
    public int RoutesVersion => Volatile.Read(ref _routesVersion);
    public int EntriesVersion => Volatile.Read(ref _entriesVersion);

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
        e.Faulted += (id, ex) => Faults[id] = ex.Message;
        HookSources(e);
        return e;
    }

    private void HookSources(Engine e)
    {
        lock (_hooked)
            foreach (var s in e.Sources)
                if (_hooked.Add(s)) s.Frames.EntriesChanged += OnEntries;
    }

    private void OnTopology()
    {
        HookSources(Engine);
        Interlocked.Increment(ref _topologyVersion);
        Interlocked.Increment(ref _routesVersion);
        Interlocked.Increment(ref _entriesVersion);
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
    private void OnEntries() => Interlocked.Increment(ref _entriesVersion);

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
        Interlocked.Increment(ref _entriesVersion);
        if (wasRunning) Engine.Start();
        MarkClean();
    }

    public void NewProfile() => Load(new ProfileConfig());

    public void Start() => Engine.Start();
    public void Stop() => Engine.Stop();

    // ---- endpoints ----

    /// <summary>The first free id <c>prefix + N</c> (N = 1, 2, …); ids are unique across sources, outputs, receivers and transmitters.</summary>
    public string NextId(string prefix)
    {
        for (int i = 1; ; i++)
        {
            string id = $"{prefix}{i}";
            if (IdFree(id)) return id;
        }
    }

    private bool IdFree(string id)
        => Engine.FindSource(id) is null && Engine.FindOutput(id) is null && Engine.FindReceiver(id) is null && Engine.FindTransmitter(id) is null;

    /// <param name="receiverId">Receiver to attach to (multi-type protocols only), null = none.</param>
    public ISource AddSource(string kind, string name, JsonElement settings, string? receiverId = null)
    {
        var f = Registry.Find(kind, true) ?? throw new InvalidOperationException(L.F("runtime.engine.unknown_source_kind", kind));
        var s = f.CreateSource(NextId(kind + "-in-"), name, settings);
        try { Engine.AddSource(s, receiverId); }
        catch { try { s.Dispose(); } catch (Exception) { } throw; }
        return s;
    }

    /// <param name="transmitterId">Transmitter to attach to (multi-type protocols only), null = none.</param>
    public IOutput AddOutput(string kind, string name, JsonElement settings, string? transmitterId = null)
    {
        var f = Registry.Find(kind, false) ?? throw new InvalidOperationException(L.F("runtime.engine.unknown_output_kind", kind));
        var o = f.CreateOutput(NextId(kind + "-out-"), name, settings);
        try { Engine.AddOutput(o, transmitterId); }
        catch { try { o.Dispose(); } catch (Exception) { } throw; }
        return o;
    }

    /// <summary>Recreates the source with the same id; routes and the receiver attachment are kept by <see cref="Core.Engine.ReplaceSource"/>.</summary>
    public ISource ReplaceSource(string id, string name, JsonElement settings)
    {
        using var suspend = SuspendSync();
        var old = Engine.FindSource(id) ?? throw new InvalidOperationException(L.T("runtime.engine.source_missing"));
        var fresh = Registry.Find(old.Kind, true)!.CreateSource(id, name, settings);
        Engine.ReplaceSource(fresh);
        return fresh;
    }

    /// <summary>Recreates the output with the same id; routes and the transmitter attachment are kept.</summary>
    public IOutput ReplaceOutput(string id, string name, JsonElement settings)
    {
        using var suspend = SuspendSync();
        var old = Engine.FindOutput(id) ?? throw new InvalidOperationException(L.T("runtime.engine.output_missing"));
        var fresh = Registry.Find(old.Kind, false)!.CreateOutput(id, name, settings);
        Faults.TryRemove(id, out _);
        Engine.ReplaceOutput(fresh);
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

    /// <summary>Attaches the source to a receiver of its protocol (null = detach). Takes effect immediately.</summary>
    public void SetReceiver(string sourceId, string? receiverId) => Engine.SetReceiver(sourceId, receiverId);

    /// <summary>Attaches the output to a transmitter of its protocol (null = detach). Takes effect immediately.</summary>
    public void SetTransmitter(string outputId, string? transmitterId) => Engine.SetTransmitter(outputId, transmitterId);

    // ---- receivers / transmitters (see TransceiverService for the validated, UI-facing operations) ----

    /// <summary>Creates a receiver of the protocol with a fresh id (<c>&lt;protocol&gt;-rx-N</c>) and adds it. No validation.</summary>
    public IReceiver AddReceiver(string protocolId, ReceiverSettings settings)
    {
        var p = Registry.FindProtocol(protocolId) ?? throw new InvalidOperationException(L.F("runtime.engine.unknown_protocol", protocolId));
        var r = p.CreateReceiver(NextId(p.Id + "-rx-"), settings);
        try { Engine.AddReceiver(r); }
        catch { try { r.Dispose(); } catch (Exception) { } throw; }
        return r;
    }

    /// <summary>Creates a transmitter of the protocol with a fresh id (<c>&lt;protocol&gt;-tx-N</c>) and adds it. No validation.</summary>
    public ITransmitter AddTransmitter(string protocolId, TransmitterSettings settings)
    {
        var p = Registry.FindProtocol(protocolId) ?? throw new InvalidOperationException(L.F("runtime.engine.unknown_protocol", protocolId));
        var t = p.CreateTransmitter(NextId(p.Id + "-tx-"), settings);
        try { Engine.AddTransmitter(t); }
        catch { try { t.Dispose(); } catch (Exception) { } throw; }
        return t;
    }

    /// <summary>Recreates the receiver with new settings (same id); its sources stay attached. No validation.</summary>
    public IReceiver ReplaceReceiver(string id, ReceiverSettings settings)
    {
        var old = Engine.FindReceiver(id) ?? throw new InvalidOperationException(L.T("runtime.engine.receiver_missing"));
        var fresh = Registry.FindProtocol(old.ProtocolId)!.CreateReceiver(id, settings);
        Engine.ReplaceReceiver(fresh);
        return fresh;
    }

    /// <summary>Recreates the transmitter with new settings (same id); its outputs stay attached. No validation.</summary>
    public ITransmitter ReplaceTransmitter(string id, TransmitterSettings settings)
    {
        var old = Engine.FindTransmitter(id) ?? throw new InvalidOperationException(L.T("runtime.engine.transmitter_missing"));
        var fresh = Registry.FindProtocol(old.ProtocolId)!.CreateTransmitter(id, settings);
        Faults.TryRemove(id, out _);
        Engine.ReplaceTransmitter(fresh);
        return fresh;
    }

    /// <summary>Removes the receiver; its sources stay but are detached. (TransceiverService refuses to remove a receiver in use.)</summary>
    public void RemoveReceiver(string id) => Engine.RemoveReceiver(id);

    /// <summary>Removes the transmitter and its recorded fault; its outputs stay but are detached.</summary>
    public void RemoveTransmitter(string id)
    {
        Faults.TryRemove(id, out _);
        Engine.RemoveTransmitter(id);
    }

    public int CountRoutesForSource(string id) => Engine.Routes.GetRoutesForSource(id).Count;
    public int CountRoutesForOutput(string id) => Engine.Routes.GetRoutesForOutput(id).Count;

    public void Dispose()
    {
        Engine.Dispose();
        if (_ownsServices) Services.Dispose();
    }
}
