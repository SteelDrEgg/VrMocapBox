namespace VrMocapBox.Core;

/// <summary>One routing entry: on <see cref="OutputId"/>, <see cref="Path"/> comes from <see cref="SourceId"/>.</summary>
public readonly record struct Route(string OutputId, ChannelPath Path, string SourceId);

/// <summary>A path on an output that is already routed from a different source.</summary>
public readonly record struct RouteConflict(string OutputId, ChannelPath Path, string ExistingSourceId, string NewSourceId);

public enum ConflictResolution
{
    /// <summary>New source takes over all conflicting channels.</summary>
    ReplaceAll,
    /// <summary>Conflicting channels keep their current source.</summary>
    SkipAll,
    /// <summary>Only conflicting channels in the replace set are taken over.</summary>
    Manual,
}

/// <summary>Thread-safe (outputId, path) -> sourceId table. Readers use an immutable snapshot.</summary>
public sealed class RoutingTable
{
    private sealed class Snapshot
    {
        public readonly Dictionary<string, Dictionary<ChannelPath, string>> ByOutput = new();
        public readonly Dictionary<string, Route[]> OutputRoutes = new();
        public readonly Dictionary<string, Route[]> SourceRoutes = new();
    }

    private static readonly Route[] NoRoutes = [];
    private readonly object _lock = new();
    private readonly Dictionary<string, Dictionary<ChannelPath, string>> _map = new();
    private volatile Snapshot _snapshot = new();

    public event Action? Changed;

    public string? GetSource(string outputId, ChannelPath path)
        => _snapshot.ByOutput.TryGetValue(outputId, out var m) && m.TryGetValue(path, out var s) ? s : null;

    public IReadOnlyList<Route> GetRoutesForOutput(string outputId)
        => _snapshot.OutputRoutes.TryGetValue(outputId, out var r) ? r : NoRoutes;

    public IReadOnlyList<Route> GetRoutesForSource(string sourceId)
        => _snapshot.SourceRoutes.TryGetValue(sourceId, out var r) ? r : NoRoutes;

    /// <summary>All routes of all outputs.</summary>
    public IReadOnlyList<Route> GetAllRoutes() => _snapshot.OutputRoutes.Values.SelectMany(r => r).ToArray();

    public IReadOnlyList<RouteConflict> FindConflicts(string outputId, string sourceId, IEnumerable<ChannelPath> paths)
    {
        var snap = _snapshot;
        var result = new List<RouteConflict>();
        if (!snap.ByOutput.TryGetValue(outputId, out var m)) return result;
        foreach (var p in paths)
            if (m.TryGetValue(p, out var existing) && existing != sourceId)
                result.Add(new RouteConflict(outputId, p, existing, sourceId));
        return result;
    }

    public void Apply(string outputId, string sourceId, IEnumerable<ChannelPath> paths, ConflictResolution resolution, IReadOnlySet<ChannelPath>? replaceSet = null)
    {
        bool changed = false;
        lock (_lock)
        {
            if (!_map.TryGetValue(outputId, out var m))
                m = null;
            foreach (var p in paths)
            {
                string? existing = null;
                if (m is not null) m.TryGetValue(p, out existing);
                if (existing is not null && existing != sourceId)
                {
                    bool replace = resolution switch
                    {
                        ConflictResolution.ReplaceAll => true,
                        ConflictResolution.SkipAll => false,
                        _ => replaceSet?.Contains(p) == true,
                    };
                    if (!replace) continue;
                }
                else if (existing == sourceId) continue;
                if (m is null) _map[outputId] = m = new Dictionary<ChannelPath, string>();
                m[p] = sourceId;
                changed = true;
            }
            if (changed) Publish();
        }
        if (changed) Changed?.Invoke();
    }

    public void Remove(string outputId, ChannelPath path)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_map.TryGetValue(outputId, out var m) && m.Remove(path))
            {
                if (m.Count == 0) _map.Remove(outputId);
                changed = true;
                Publish();
            }
        }
        if (changed) Changed?.Invoke();
    }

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
                foreach (var p in m.Where(kv => kv.Value == sourceId).Select(kv => kv.Key).ToArray())
                {
                    m.Remove(p);
                    changed = true;
                }
                if (m.Count == 0) _map.Remove(oid);
            }
            if (changed) Publish();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Warnings for an output, e.g. Root and Body/Hips coming from different sources.</summary>
    public IReadOnlyList<string> Validate(string outputId)
    {
        var warnings = new List<string>();
        var root = GetSource(outputId, ChannelPath.Root);
        var hips = GetSource(outputId, ChannelPath.Body("Hips"));
        if (root is not null && hips is not null && root != hips)
            warnings.Add($"Output '{outputId}': Root comes from '{root}' but Body/Hips comes from '{hips}'; the body may jump.");
        return warnings;
    }

    // Called with _lock held.
    private void Publish()
    {
        var s = new Snapshot();
        var bySource = new Dictionary<string, List<Route>>();
        foreach (var (oid, m) in _map)
        {
            s.ByOutput[oid] = new Dictionary<ChannelPath, string>(m);
            var arr = new Route[m.Count];
            int i = 0;
            foreach (var (p, src) in m)
            {
                var r = new Route(oid, p, src);
                arr[i++] = r;
                if (!bySource.TryGetValue(src, out var l)) bySource[src] = l = new List<Route>();
                l.Add(r);
            }
            s.OutputRoutes[oid] = arr;
        }
        foreach (var (src, l) in bySource) s.SourceRoutes[src] = l.ToArray();
        _snapshot = s;
    }
}
