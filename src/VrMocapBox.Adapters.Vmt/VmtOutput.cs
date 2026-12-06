using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmt;

/// <summary>
/// Drives virtual SteamVR trackers of the VMB driver over OSC. The output holds an ordered list of rows; each row is one
/// virtual tracker (index 0..57, device type, the <c>Device/*</c> channel feeding it, and the user's sending intent).
/// Rows are created from routes (<see cref="SyncRoutedPaths"/>), never from incoming data. Velocities are ignored.
/// </summary>
public sealed class VmtOutput : IOutput, IVmtRowHost
{
    public const int MaxIndex = 57;
    public const string RoomAddress = "/VMT/Room/Unity";
    public const string RawAddress = "/VMT/Raw/Unity";

    private static readonly IReadOnlySet<ChannelType> Accepted = new HashSet<ChannelType> { ChannelType.TrackedPose };

    private sealed class Row
    {
        public int Index;
        public int Type;
        public string? Path;
        public bool Sending;
        /// <summary>The last message sent for this row was an enabled one (data flowing).</summary>
        public bool Enabled;
        public long LastSeenTicks;
    }

    private readonly object _lock = new();
    private readonly List<Row> _rows = new();
    private readonly Dictionary<string, Row> _byPath = new(StringComparer.Ordinal);
    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
    private readonly OscBundleBuilder _builder = new();
    private readonly List<string> _warnings = new();
    private readonly double _timeoutSeconds;
    private readonly VmbDriverService? _driver;
    private readonly VmtHub _hub;
    private readonly int _driverPort;
    private UdpOscSender? _sender;
    private OutputStatus _status = OutputStatus.Stopped; // used when not running
    private bool _running;
    private long _frames;
    private long _windowStart, _windowFrames;
    private double _fps;
    private long _errors;

    public string Id { get; }
    public string Name { get; }
    public string Kind => "vmt";
    public double RateHz { get; }
    public bool RawSpace { get; }
    /// <summary>Default device type of this output (type of newly created rows).</summary>
    public int DeviceType { get; }
    public IReadOnlySet<ChannelType> AcceptedTypes => Accepted;

    public OutputStatus Status { get { lock (_lock) return _running ? BuildStatus(EndpointState.Running) : _status; } }

    /// <summary>Index coordination shared with the other VMT outputs of the same driver service (or private when none was given).</summary>
    public VmtHub Hub => _hub;

    /// <summary>
    /// Raised (outside all locks, on an arbitrary thread) when rows, index ownership or the driver's registered set changed,
    /// including changes made by other outputs sharing the hub. May fire more than once per change.
    /// </summary>
    public event Action? TrackersChanged;

    /// <summary>Snapshot of all rows, ordered by index.</summary>
    public IReadOnlyList<VmtTrackerInfo> Trackers
    {
        get
        {
            lock (_lock) return _rows.OrderBy(r => r.Index).Select(ToInfo).ToArray();
        }
    }

    /// <summary>Indices a draft row may switch to: the row's own index plus every index free in the hub (not held, not registered).</summary>
    public IReadOnlyList<int> AvailableIndices(int rowIndex)
    {
        var free = _hub.FreeIndices();
        return free.Append(rowIndex).Distinct().Order().ToArray();
    }

    /// <param name="driver">Optional driver service whose state is shown in the output status and whose hub is shared.</param>
    /// <param name="driverPort">Test seam: UDP port on 127.0.0.1 to send to (defaults to the driver port).</param>
    /// <param name="hub">Test seam: explicit hub (defaults to the driver's hub, or a private one).</param>
    public VmtOutput(string id, string name, JsonElement settings, VmbDriverService? driver = null, int driverPort = VmbDriverConstants.ReceivePort, VmtHub? hub = null)
    {
        Id = id; Name = name; _driver = driver; _driverPort = driverPort;
        _hub = hub ?? driver?.Hub ?? new VmtHub();
        RateHz = 60; DeviceType = 1; _timeoutSeconds = 1.0;
        var saved = new List<(int Index, int Type, string Path, bool Sending)>();
        if (settings.ValueKind == JsonValueKind.Object)
        {
            if (settings.TryGetProperty("rateHz", out var r) && r.TryGetDouble(out var rd) && rd > 0) RateHz = rd;
            if (settings.TryGetProperty("space", out var s) && s.ValueKind == JsonValueKind.String)
                RawSpace = string.Equals(s.GetString(), "raw", StringComparison.OrdinalIgnoreCase);
            if (settings.TryGetProperty("deviceType", out var d) && d.TryGetInt32(out var di))
            {
                if (VmtDeviceTypes.IsValid(di)) DeviceType = di;
                else _warnings.Add(L.F("vmt.warning.device_type_ignored", di));
            }
            if (settings.TryGetProperty("timeoutSeconds", out var t) && t.TryGetDouble(out var td) && td > 0) _timeoutSeconds = td;
            if (settings.TryGetProperty("trackers", out var tr) && tr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in tr.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) { _warnings.Add(L.T("vmt.warning.entry_not_object")); continue; }
                    string? path = e.TryGetProperty("path", out var pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() : null;
                    if (path == null || !path.StartsWith("Device/", StringComparison.Ordinal))
                    { _warnings.Add(L.F("vmt.warning.entry_invalid_path", path)); continue; }
                    if (!e.TryGetProperty("type", out var ty) || !ty.TryGetInt32(out var tv) || !VmtDeviceTypes.IsValid(tv))
                    { _warnings.Add(L.F("vmt.warning.tracker_invalid_type", path)); continue; }
                    int idx = e.TryGetProperty("index", out var ix) && ix.TryGetInt32(out var iv) ? iv : -1;
                    bool sending = e.TryGetProperty("sending", out var sd) && sd.ValueKind == JsonValueKind.True;
                    if (saved.Any(x => x.Path == path)) { _warnings.Add(L.F("vmt.warning.tracker_duplicate", path)); continue; }
                    saved.Add((idx, tv, path, sending));
                }
            }
        }
        // Claim in saved order; the later claimant of an index gets a fresh one.
        foreach (var (idx, type, path, sending) in saved)
        {
            int use = idx;
            bool ok = idx >= 0 && idx <= MaxIndex && _hub.TryClaim(this, Id, Name, idx, out var other) && !_rows.Any(x => x.Index == idx);
            if (!ok)
            {
                if (idx >= 0 && idx <= MaxIndex) _warnings.Add(L.F("vmt.warning.index_used", path, idx));
                else _warnings.Add(L.F("vmt.warning.index_invalid", path));
                if (!_hub.TryClaimFirstFree(this, Id, Name, out use)) { _warnings.Add(L.F("vmt.warning.no_free_index", path)); continue; }
            }
            _rows.Add(new Row { Index = use, Type = type, Path = path, Sending = sending });
        }
        RebuildByPath();
        _hub.Attach(this);
        _hub.Changed += OnHubChanged;
    }

    // Raised by the hub (also for changes made by other outputs sharing it).
    private void OnHubChanged()
    {
        try { TrackersChanged?.Invoke(); } catch { }
    }

    private void RaiseChanged() => _hub.RaiseChanged();

    private void RebuildByPath()
    {
        _byPath.Clear();
        foreach (var r in _rows) if (r.Path != null) _byPath[r.Path] = r;
    }

    private VmtTrackerInfo ToInfo(Row r)
    {
        int? reg = _hub.RegisteredType(r.Index);
        bool locked = reg != null;
        var state = r.Path == null ? VmtRowState.Unassigned
            : r.Sending ? (r.Enabled ? VmtRowState.Sending : VmtRowState.NoData)
            : locked ? VmtRowState.Disconnected : VmtRowState.Draft;
        return new VmtTrackerInfo(r.Index, r.Type, reg ?? r.Type, r.Path, r.Sending, locked, reg, state, locked && reg != r.Type);
    }

    // ---- lifecycle ----

    public void Start()
    {
        lock (_lock)
        {
            if (_sender != null) return;
            _status = new OutputStatus(EndpointState.Starting);
            try
            {
                _sender = new UdpOscSender("127.0.0.1", _driverPort);
            }
            catch (Exception ex)
            {
                _status = new OutputStatus(EndpointState.Error, ex.Message);
                throw;
            }
            _frames = 0; _windowStart = 0; _windowFrames = 0; _fps = 0;
            _running = true;
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_sender != null)
            {
                _builder.Reset();
                foreach (var r in _rows)
                    if (r.Enabled) AddMessage(r.Index, 0, default, default);
                Flush();
            }
            foreach (var r in _rows) r.Enabled = false;
            _sender?.Dispose(); _sender = null;
            _running = false;
            _status = OutputStatus.Stopped;
        }
    }

    // ---- data ----

    public void Send(OutputFrame frame)
    {
        lock (_lock)
        {
            if (_sender == null) return;
            long now = frame.TimestampTicks;
            long timeoutTicks = (long)(_timeoutSeconds * System.Diagnostics.Stopwatch.Frequency);
            _builder.Reset();

            foreach (var (desc, pose) in frame.Poses)
            {
                if (!desc.Path.IsDevice) continue;
                if (!_byPath.TryGetValue(desc.Path.Value, out var row) || !row.Sending) continue;
                if (pose.State != TrackingState.Ok) continue;
                row.Enabled = true;
                row.LastSeenTicks = now;
                AddMessage(row.Index, _hub.RegisteredType(row.Index) ?? row.Type, pose.Position, pose.Rotation);
            }

            foreach (var row in _rows)
            {
                if (row.Sending && row.Enabled && now - row.LastSeenTicks > timeoutTicks)
                {
                    AddMessage(row.Index, 0, default, default);
                    row.Enabled = false;
                }
            }

            Flush();

            _frames++;
            if (_windowStart == 0) { _windowStart = now; _windowFrames = 0; }
            else
            {
                _windowFrames++;
                if (now - _windowStart >= System.Diagnostics.Stopwatch.Frequency)
                {
                    _fps = _windowFrames * (double)System.Diagnostics.Stopwatch.Frequency / (now - _windowStart);
                    _windowStart = now;
                    _windowFrames = 0;
                }
            }
        }
    }

    // ---- routes ----

    /// <summary>Calls <see cref="SyncRoutedPaths"/> on every VMT output of the engine with the <c>Device/*</c> paths routed to it.</summary>
    public static void SyncAll(Engine engine)
    {
        foreach (var o in engine.Outputs)
        {
            if (o is not VmtOutput vmt) continue;
            vmt.SyncRoutedPaths(engine.Routes.GetRoutesForOutput(o.Id).Where(r => r.Path.IsDevice).Select(r => r.Path.Value).ToArray());
        }
    }

    /// <summary>
    /// Idempotent reconcile with the set of <c>Device/*</c> paths routed to this output. A routed path without a row gets one
    /// (an unassigned row of the default type is reused, otherwise a new draft row with the lowest free index; failing that, any
    /// unassigned row). A row whose path is no longer routed becomes unassigned (enable=0 is sent once if it was sending) and
    /// is dropped when SteamVR has not registered it.
    /// </summary>
    public void SyncRoutedPaths(IReadOnlyCollection<string> paths)
    {
        bool changed = false;
        lock (_lock)
        {
            var set = new HashSet<string>(paths.Where(p => p.StartsWith("Device/", StringComparison.Ordinal)), StringComparer.Ordinal);
            foreach (var row in _rows.ToArray())
                if (row.Path != null && !set.Contains(row.Path)) { UnassignLocked(row); changed = true; }
            foreach (var p in set.Order(StringComparer.Ordinal))
                if (!_byPath.ContainsKey(p) && AllocateLocked(p)) changed = true;
            if (_skipped.RemoveWhere(p => !set.Contains(p) || _byPath.ContainsKey(p)) > 0) changed = true;
        }
        if (changed) RaiseChanged();
        _hub.ReconcileOrphans();
    }

    /// <summary>Gives a routed path a row (caller holds the lock). Returns false when none is available.</summary>
    private bool AllocateLocked(string path)
    {
        var reuse = _rows.Where(r => r.Path == null && _hub.RegisteredType(r.Index) == DeviceType).OrderBy(r => r.Index).FirstOrDefault();
        if (reuse == null)
        {
            if (_hub.TryClaimFirstFree(this, Id, Name, out int idx))
            {
                _rows.Add(new Row { Index = idx, Type = DeviceType, Path = path });
                _byPath[path] = _rows[^1];
                _skipped.Remove(path);
                return true;
            }
            reuse = _rows.Where(r => r.Path == null).OrderBy(r => r.Index).FirstOrDefault();
        }
        if (reuse == null) return _skipped.Add(path);
        reuse.Path = path; reuse.Sending = false;
        _byPath[path] = reuse;
        _skipped.Remove(path);
        return true;
    }

    /// <summary>The row loses its device (caller holds the lock): disables it if it was sending, and drops it when it is not registered.</summary>
    private void UnassignLocked(Row row)
    {
        DisableIfSendingLocked(row);
        if (row.Path != null && _byPath.TryGetValue(row.Path, out var cur) && ReferenceEquals(cur, row)) _byPath.Remove(row.Path);
        row.Path = null; row.Sending = false;
        if (_hub.RegisteredType(row.Index) == null)
        {
            _rows.Remove(row);
            _hub.Release(this, row.Index);
        }
    }

    /// <summary>Sends enable=0 once when the row was sending (caller holds the lock).</summary>
    private void DisableIfSendingLocked(Row row)
    {
        bool was = row.Sending || row.Enabled;
        row.Enabled = false;
        if (!was || _sender == null) return;
        _builder.Reset();
        AddMessage(row.Index, 0, default, default);
        Flush();
    }

    /// <summary>
    /// Puts <paramref name="path"/> into the row with the given index (null = make the row unassigned). The caller is responsible for
    /// the matching route. If the device was in another row of this output, that row takes the path this row had (a swap), or becomes
    /// unassigned when this row had none.
    /// </summary>
    public bool AssignPathToRow(int index, string? path)
    {
        if (path != null && !path.StartsWith("Device/", StringComparison.Ordinal)) return false;
        lock (_lock)
        {
            var row = _rows.FirstOrDefault(r => r.Index == index);
            if (row == null) return false;
            if (path == row.Path) return true;
            if (path == null) UnassignLocked(row);
            else
            {
                string? displaced = row.Path;
                _byPath.TryGetValue(path, out var from);
                if (from != null && displaced == null)
                {
                    // The device moves here from another row, which becomes unassigned; the sending intent travels with the device.
                    row.Sending = from.Sending;
                    DisableIfSendingLocked(from);
                    from.Path = null; from.Sending = false;
                    row.Enabled = false;
                    row.Path = path;
                    if (_hub.RegisteredType(from.Index) == null) { _rows.Remove(from); _hub.Release(this, from.Index); }
                }
                else if (from != null)
                {
                    (row.Path, from.Path) = (path, displaced);
                    (row.Sending, from.Sending) = (from.Sending, row.Sending);
                }
                else
                {
                    if (displaced == null) row.Sending = false;
                    row.Path = path;
                }
                RebuildByPath();
                if (from == null && displaced != null) AllocateLocked(displaced);
            }
        }
        RaiseChanged();
        return true;
    }

    // ---- user edits ----

    /// <summary>Changes the type of a draft row. Rejected for locked (registered with SteamVR) and sending rows.</summary>
    public bool TrySetType(int index, int type, out string? error)
    {
        error = null;
        if (!VmtDeviceTypes.IsValid(type)) { error = L.T("vmt.error.type_invalid"); return false; }
        lock (_lock)
        {
            var row = _rows.FirstOrDefault(r => r.Index == index);
            if (row == null) { error = L.F("vmt.error.no_tracker", index); return false; }
            if (_hub.RegisteredType(index) != null) { error = L.T("vmt.error.registered_type"); return false; }
            if (row.Sending) { error = L.T("vmt.error.disconnect_type"); return false; }
            row.Type = type;
        }
        RaiseChanged();
        return true;
    }

    /// <summary>Moves a draft row to another free index. Rejected for locked and sending rows, and for indices held or registered.</summary>
    public bool TrySetIndex(int index, int newIndex, out string? error)
    {
        error = null;
        if (newIndex < 0 || newIndex > MaxIndex) { error = L.F("vmt.error.index_range", MaxIndex); return false; }
        lock (_lock)
        {
            var row = _rows.FirstOrDefault(r => r.Index == index);
            if (row == null) { error = L.F("vmt.error.no_tracker", index); return false; }
            if (newIndex == index) return true;
            if (_hub.RegisteredType(index) != null) { error = L.T("vmt.error.registered_index"); return false; }
            if (row.Sending) { error = L.T("vmt.error.disconnect_index"); return false; }
            if (_hub.RegisteredType(newIndex) != null || _rows.Any(r => r.Index == newIndex)
                || !_hub.TryClaim(this, Id, Name, newIndex, out var other))
            {
                error = L.F("vmt.error.index_in_use", newIndex);
                return false;
            }
            _hub.Release(this, index);
            row.Index = newIndex;
        }
        RaiseChanged();
        return true;
    }

    /// <summary>The 发送/断开 toggle. Sending requires a device; disconnecting sends enable=0 once.</summary>
    public bool SetSending(int index, bool sending)
    {
        lock (_lock)
        {
            var row = _rows.FirstOrDefault(r => r.Index == index);
            if (row == null) return false;
            if (sending)
            {
                if (row.Path == null) return false;
                row.Sending = true;
            }
            else
            {
                DisableIfSendingLocked(row);
                row.Sending = false;
            }
        }
        RaiseChanged();
        return true;
    }

    // ---- driver events (IVmtRowHost) ----

    void IVmtRowHost.OnSessionChanged()
    {
        lock (_lock)
        {
            // New SteamVR session: unassigned rows no longer exist in SteamVR. Everything else becomes unlocked
            // (the hub cleared the registered set); sending rows re-register with their own type on the next frame.
            foreach (var row in _rows.Where(r => r.Path == null).ToArray())
            {
                _rows.Remove(row);
                _hub.Release(this, row.Index);
            }
        }
    }

    bool IVmtRowHost.AdoptOrphan(int index, int type)
    {
        lock (_lock)
        {
            if (_rows.Any(r => r.Index == index)) return false;
            if (!_hub.TryClaim(this, Id, Name, index, out _)) return false;
            _rows.Add(new Row { Index = index, Type = type });
        }
        RaiseChanged();
        return true;
    }

    // ---- wire / status ----

    private void AddMessage(int index, int enable, Vector3 p, Quaternion q)
    {
        if (enable != 0 && q == default) q = Quaternion.Identity;
        ReadOnlySpan<OscArg> args =
        [
            OscArg.Int(index), OscArg.Int(enable), OscArg.Float(0f),
            OscArg.Float(p.X), OscArg.Float(p.Y), OscArg.Float(p.Z),
            OscArg.Float(q.X), OscArg.Float(q.Y), OscArg.Float(q.Z), OscArg.Float(q.W),
        ];
        _builder.AddMessage(RawSpace ? RawAddress : RoomAddress, args);
    }

    private void Flush()
    {
        if (_builder.MessageCount == 0) return;
        var sender = _sender!;
        foreach (var d in _builder.Flush())
            if (!sender.Send(d.Span)) _errors++;
    }

    private OutputStatus BuildStatus(EndpointState? state = null)
    {
        var parts = new List<string>();
        if (_skipped.Count > 0) parts.Add(L.N("vmt.status.skipped", _skipped.Count));
        parts.AddRange(_warnings);
        if (_driver != null) parts.Add(_driver.Status.Describe());
        int count = _rows.Count(r => r.Enabled);
        return new OutputStatus(state ?? _status.State, parts.Count == 0 ? null : string.Join("; ", parts), _fps, count, _errors + (_sender?.SendErrors ?? 0));
    }

    /// <summary>Settings including the <c>trackers</c> list (only rows that have a device are saved).</summary>
    public JsonElement GetSettings()
    {
        var trackers = new JsonArray();
        lock (_lock)
            foreach (var r in _rows.Where(r => r.Path != null).OrderBy(r => r.Index))
                trackers.Add(new JsonObject { ["index"] = r.Index, ["type"] = r.Type, ["path"] = r.Path, ["sending"] = r.Sending });
        var obj = new JsonObject
        {
            ["rateHz"] = RateHz,
            ["space"] = RawSpace ? "raw" : "room",
            ["deviceType"] = DeviceType,
            ["timeoutSeconds"] = _timeoutSeconds,
            ["trackers"] = trackers,
        };
        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return doc.RootElement.Clone();
    }

    public void Dispose()
    {
        Stop();
        _hub.Changed -= OnHubChanged;
        _hub.Detach(this);
        _hub.ReleaseAll(this);
        _hub.RaiseChanged();
        _hub.ReconcileOrphans();
    }
}
