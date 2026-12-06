namespace VrMocapBox.Adapters.Vmt;

/// <summary>Selectable VMT device types (the <c>enable</c> argument of the OSC message; 0 = disabled and 4 = tracking reference are not selectable).</summary>
public static class VmtDeviceTypes
{
    public const int Generic = 1, LeftController = 2, RightController = 3, IndexLeft = 5, IndexRight = 6, CompatibleTracker = 7;

    /// <summary>Selectable types with English names, in display order.</summary>
    public static readonly IReadOnlyList<(int Type, string Name)> All =
    [
        (Generic, "Generic tracker"),
        (LeftController, "Left controller"),
        (RightController, "Right controller"),
        (IndexLeft, "Index controller (left)"),
        (IndexRight, "Index controller (right)"),
        (CompatibleTracker, "Compatible tracker (VIVE Tracker)"),
    ];

    public static bool IsValid(int type) => type is 1 or 2 or 3 or 5 or 6 or 7;

    public static string NameOf(int type)
    {
        foreach (var (t, n) in All) if (t == type) return n;
        return $"Type {type}";
    }
}

/// <summary>Who holds an index.</summary>
public sealed record VmtIndexOwner(string OutputId, string OutputName)
{
    public override string ToString() => OutputName;
}

/// <summary>Implemented by <see cref="VmtOutput"/>; lets the hub notify outputs (always called outside the hub lock).</summary>
internal interface IVmtRowHost
{
    /// <summary>The driver started a new session: nothing is registered any more.</summary>
    void OnSessionChanged();

    /// <summary>An index is registered with SteamVR but held by nobody: take it as an unassigned row. Returns true if adopted.</summary>
    bool AdoptOrphan(int index, int type);
}

/// <summary>
/// Coordinates the 58 VMT indices across all VMT outputs of a process (one hub per <see cref="VmbDriverService"/>) and
/// holds what the driver reported as registered with SteamVR in its current session. Thread-safe.
/// <para>SteamVR registers a virtual device once per index and driver session, with the type of the first enabled message;
/// it cannot be unregistered or retyped until SteamVR restarts. The driver reports the registered set
/// (<c>/VMT/Out/Registered</c>); that report is authoritative.</para>
/// <para>Claims are owned by an owner object (the output instance). A claim by another instance with the same output id
/// takes over the index, so recreating an output (same id) before disposing the old one works.</para>
/// </summary>
public sealed class VmtHub
{
    private sealed record Claim(object Owner, VmtIndexOwner Info);

    private readonly object _lock = new();
    private readonly Claim?[] _claims = new Claim?[VmtOutput.MaxIndex + 1];
    private readonly int[] _registered = new int[VmtOutput.MaxIndex + 1]; // 0 = not registered
    private readonly List<IVmtRowHost> _hosts = new();
    private string? _sessionId;
    private int _sessionCount;
    private bool _reportKnown;

    /// <summary>Raised (outside the hub lock, on an arbitrary thread) after <see cref="BeginSession"/>, a registered report and <see cref="RaiseChanged"/>.</summary>
    public event Action? Changed;

    /// <summary>Session id of the driver as last seen (null = none, or an old driver without session ids).</summary>
    public string? SessionId { get { lock (_lock) return _sessionId; } }

    /// <summary>Incremented each time a new session begins.</summary>
    public int SessionCount { get { lock (_lock) return _sessionCount; } }

    /// <summary>True once the registered report of the current session has been received.</summary>
    public bool RegistrationKnown { get { lock (_lock) return _reportKnown; } }

    public void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { }
    }

    internal void Attach(IVmtRowHost host)
    {
        lock (_lock) if (!_hosts.Contains(host)) _hosts.Add(host);
    }

    internal void Detach(IVmtRowHost host)
    {
        lock (_lock) _hosts.Remove(host);
    }

    /// <summary>
    /// Starts a new driver session: clears the registered set and tells the outputs. A call with the session id that is
    /// already current does nothing. <paramref name="sessionId"/> null = an old driver without session ids (restart detected by heartbeat gap).
    /// </summary>
    public void BeginSession(string? sessionId)
    {
        IVmtRowHost[] hosts;
        lock (_lock)
        {
            if (sessionId != null && sessionId == _sessionId) return;
            _sessionId = sessionId;
            _sessionCount++;
            _reportKnown = false;
            Array.Clear(_registered);
            hosts = _hosts.ToArray();
        }
        foreach (var h in hosts) { try { h.OnSessionChanged(); } catch { } }
        RaiseChanged();
    }

    /// <summary>
    /// Replaces the registered set with the driver's report (index, type pairs). A report for another session id first begins
    /// that session. Registered indices held by nobody are handed to the first output as unassigned rows.
    /// </summary>
    public void SetRegistered(string sessionId, IEnumerable<(int Index, int Type)> items)
    {
        BeginSession(sessionId);
        lock (_lock)
        {
            if (_sessionId != sessionId) return; // a newer session started meanwhile
            Array.Clear(_registered);
            foreach (var (i, t) in items)
                if (i >= 0 && i <= VmtOutput.MaxIndex && t > 0) _registered[i] = t;
            _reportKnown = true;
        }
        RaiseChanged();
        ReconcileOrphans();
    }

    /// <summary>Gives every registered index nobody holds to the first output (in creation order) as an unassigned row.</summary>
    public void ReconcileOrphans()
    {
        IVmtRowHost? first;
        List<(int, int)> orphans = new();
        lock (_lock)
        {
            first = _hosts.Count > 0 ? _hosts[0] : null;
            if (first == null) return;
            for (int i = 0; i < _registered.Length; i++)
                if (_registered[i] != 0 && _claims[i] == null) orphans.Add((i, _registered[i]));
        }
        if (orphans.Count == 0) return;
        foreach (var (i, t) in orphans) { try { first.AdoptOrphan(i, t); } catch { } }
    }

    /// <summary>Type the driver registered for the index in its current session, or null.</summary>
    public int? RegisteredType(int index)
    {
        if (index < 0 || index > VmtOutput.MaxIndex) return null;
        lock (_lock) return _registered[index] != 0 ? _registered[index] : null;
    }

    /// <summary>Claims an index. Fails if another owner holds it; <paramref name="conflict"/> then names the holder.</summary>
    public bool TryClaim(object owner, string outputId, string outputName, int index, out VmtIndexOwner? conflict)
    {
        conflict = null;
        if (index < 0 || index > VmtOutput.MaxIndex) return false;
        lock (_lock)
        {
            var c = _claims[index];
            if (c != null)
            {
                bool sameOwner = ReferenceEquals(c.Owner, owner);
                bool takeOver = !sameOwner && c.Info.OutputId == outputId;
                if (!sameOwner && !takeOver) { conflict = c.Info; return false; }
            }
            _claims[index] = new Claim(owner, new VmtIndexOwner(outputId, outputName));
            return true;
        }
    }

    /// <summary>Claims the lowest index that is neither held nor registered with SteamVR.</summary>
    public bool TryClaimFirstFree(object owner, string outputId, string outputName, out int index)
    {
        lock (_lock)
        {
            for (int i = 0; i < _claims.Length; i++)
            {
                if (_claims[i] != null || _registered[i] != 0) continue;
                _claims[i] = new Claim(owner, new VmtIndexOwner(outputId, outputName));
                index = i;
                return true;
            }
        }
        index = -1;
        return false;
    }

    /// <summary>Releases the claim of <paramref name="owner"/> on <paramref name="index"/> (no effect if someone else holds it).</summary>
    public void Release(object owner, int index)
    {
        if (index < 0 || index > VmtOutput.MaxIndex) return;
        lock (_lock)
            if (_claims[index] is { } c && ReferenceEquals(c.Owner, owner)) _claims[index] = null;
    }

    /// <summary>Releases all claims of <paramref name="owner"/>.</summary>
    public void ReleaseAll(object owner)
    {
        lock (_lock)
            for (int i = 0; i < _claims.Length; i++)
                if (_claims[i] is { } c && ReferenceEquals(c.Owner, owner)) _claims[i] = null;
    }

    public VmtIndexOwner? GetOwner(int index)
    {
        if (index < 0 || index > VmtOutput.MaxIndex) return null;
        lock (_lock) return _claims[index]?.Info;
    }

    /// <summary>Indices that are neither held by any row nor registered with SteamVR.</summary>
    public IReadOnlyList<int> FreeIndices()
    {
        lock (_lock) return Enumerable.Range(0, _claims.Length).Where(i => _claims[i] == null && _registered[i] == 0).ToArray();
    }
}
