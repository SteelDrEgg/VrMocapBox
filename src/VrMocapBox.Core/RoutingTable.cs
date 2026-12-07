namespace VrMocapBox.Core;

/// <summary>One routing entry: on <see cref="OutputId"/>, entry <see cref="Entry"/> comes from <see cref="SourceId"/>.</summary>
public readonly record struct Route(string OutputId, EntryKey Entry, string SourceId);

/// <summary>An entry of an output that is already routed from a different source.</summary>
public readonly record struct RouteConflict(string OutputId, EntryKey Entry, string ExistingSourceId, string NewSourceId);

/// <summary>The entries an output takes from one source (merge plan, see <see cref="RoutingTable.GetPlan"/>).</summary>
public sealed record SourcePlan(string SourceId, EntryKey[] Entries);

public enum ConflictResolution
{
    /// <summary>New source takes over all conflicting entries.</summary>
    ReplaceAll,
    /// <summary>Conflicting entries keep their current source.</summary>
    SkipAll,
    /// <summary>Only conflicting entries in the replace set are taken over.</summary>
    Manual,
}

/// <summary>
/// Thread-safe (outputId, entry name) → sourceId table. Routes are recorded per entry; there are no wildcards, so conflicts are
/// decided when routes are added. Readers use an immutable snapshot. The table does not know types: callers (the engine, the
/// routing service) only route between a source and an output of the same <see cref="DataType"/>.
/// </summary>
public sealed class RoutingTable
{
    private sealed class Snapshot
    {
        public readonly Dictionary<string, Dictionary<string, Route>> ByOutput = new();
        public readonly Dictionary<string, Route[]> OutputRoutes = new();
        public readonly Dictionary<string, Route[]> SourceRoutes = new();
        public readonly Dictionary<string, SourcePlan[]> Plans = new();
    }

    private static readonly Route[] NoRoutes = [];
    private static readonly SourcePlan[] NoPlan = [];
    private readonly object _lock = new();
    private readonly Dictionary<string, Dictionary<string, Route>> _map = new();
    private volatile Snapshot _snapshot = new();

    /// <summary>Raised (on the modifying thread, outside the lock) after any change.</summary>
    public event Action? Changed;

    public string? GetSource(string outputId, string entryName)
        => _snapshot.ByOutput.TryGetValue(outputId, out var m) && m.TryGetValue(entryName, out var r) ? r.SourceId : null;

    public string? GetSource(string outputId, EntryKey entry) => GetSource(outputId, entry.Name);

    public IReadOnlyList<Route> GetRoutesForOutput(string outputId)
        => _snapshot.OutputRoutes.TryGetValue(outputId, out var r) ? r : NoRoutes;

    public IReadOnlyList<Route> GetRoutesForSource(string sourceId)
        => _snapshot.SourceRoutes.TryGetValue(sourceId, out var r) ? r : NoRoutes;

    /// <summary>All routes of all outputs.</summary>
    public IReadOnlyList<Route> GetAllRoutes() => _snapshot.OutputRoutes.Values.SelectMany(r => r).ToArray();

    /// <summary>The output's routes grouped by source (cached per change; used by the engine on every tick).</summary>
    public IReadOnlyList<SourcePlan> GetPlan(string outputId)
        => _snapshot.Plans.TryGetValue(outputId, out var p) ? p : NoPlan;

    public IReadOnlyList<RouteConflict> FindConflicts(string outputId, string sourceId, IEnumerable<EntryKey> entries)
    {
        var snap = _snapshot;
        var result = new List<RouteConflict>();
        if (!snap.ByOutput.TryGetValue(outputId, out var m)) return result;
        foreach (var e in entries)
            if (m.TryGetValue(e.Name, out var existing) && existing.SourceId != sourceId)
                result.Add(new RouteConflict(outputId, e, existing.SourceId, sourceId));
        return result;
    }

    /// <param name="replaceSet">Entry names taken over with <see cref="ConflictResolution.Manual"/>.</param>
    public void Apply(string outputId, string sourceId, IEnumerable<EntryKey> entries, ConflictResolution resolution, IReadOnlySet<string>? replaceSet = null)
    {
        ArgumentNullException.ThrowIfNull(outputId);
        ArgumentNullException.ThrowIfNull(sourceId);
        bool changed = false;
        lock (_lock)
        {
            _map.TryGetValue(outputId, out var m);
            foreach (var e in entries)
            {
                Route existing = default;
                bool has = m is not null && m.TryGetValue(e.Name, out existing);
                if (has && existing.SourceId != sourceId)
                {
                    bool replace = resolution switch
                    {
                        ConflictResolution.ReplaceAll => true,
                        ConflictResolution.SkipAll => false,
                        _ => replaceSet?.Contains(e.Name) == true,
                    };
                    if (!replace) continue;
                }
                else if (has) continue;
                if (m is null) _map[outputId] = m = new Dictionary<string, Route>(StringComparer.Ordinal);
                m[e.Name] = new Route(outputId, e, sourceId);
                changed = true;
            }
            if (changed) Publish();
        }
        if (changed) Changed?.Invoke();
    }

    public void Remove(string outputId, string entryName)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_map.TryGetValue(outputId, out var m) && m.Remove(entryName))
            {
                if (m.Count == 0) _map.Remove(outputId);
                changed = true;
                Publish();
            }
        }
        if (changed) Changed?.Invoke();
    }

    public void Remove(string outputId, EntryKey entry) => Remove(outputId, entry.Name);

    public void RemoveOutput(string outputId)
    {
        bool changed;
        lock (_lock)
        {
            changed = _map.Remove(outputId);
            if (changed) Publish();
        }
        if (changed) Changed?.Invoke();
    }

    public void RemoveSource(string sourceId)
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var oid in _map.Keys.ToArray())
            {
                var m = _map[oid];
                foreach (var name in m.Where(kv => kv.Value.SourceId == sourceId).Select(kv => kv.Key).ToArray())
                {
                    m.Remove(name);
                    changed = true;
                }
                if (m.Count == 0) _map.Remove(oid);
            }
            if (changed) Publish();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Removes everything.</summary>
    public void Clear()
    {
        bool changed;
        lock (_lock)
        {
            changed = _map.Count > 0;
            _map.Clear();
            if (changed) Publish();
        }
        if (changed) Changed?.Invoke();
    }

    // Called with _lock held.
    private void Publish()
    {
        var s = new Snapshot();
        var bySource = new Dictionary<string, List<Route>>();
        foreach (var (oid, m) in _map)
        {
            s.ByOutput[oid] = new Dictionary<string, Route>(m, StringComparer.Ordinal);
            var arr = m.Values.ToArray();
            s.OutputRoutes[oid] = arr;
            s.Plans[oid] = arr.GroupBy(r => r.SourceId).Select(g => new SourcePlan(g.Key, g.Select(r => r.Entry).ToArray())).ToArray();
            foreach (var r in arr)
            {
                if (!bySource.TryGetValue(r.SourceId, out var l)) bySource[r.SourceId] = l = new List<Route>();
                l.Add(r);
            }
        }
        foreach (var (src, l) in bySource) s.SourceRoutes[src] = l.ToArray();
        _snapshot = s;
    }
}
