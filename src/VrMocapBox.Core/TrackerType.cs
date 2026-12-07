using System.Globalization;

namespace VrMocapBox.Core;

/// <summary>
/// Trackers: tracked devices in space (HMD, controllers, trackers), one entry per device serial. Open set. Each entry has a pose
/// (absolute, Unity left-handed, meters; optional velocities) plus device class and display name.
/// </summary>
public sealed class TrackerType : DataType
{
    public static TrackerType Instance { get; } = new();

    private static readonly string[] Group = ["Devices"];

    private TrackerType() : base("tracker", "core.type.tracker") { }

    public override Frame CreateFrame() => new TrackerFrame();

    public override bool TryGetKey(string name, out EntryKey key)
    {
        key = string.IsNullOrEmpty(name) ? default : new EntryKey(name);
        return !string.IsNullOrEmpty(name);
    }

    public override IReadOnlyList<string> GroupPath(EntryKey key) => Group;

    /// <summary>"serial [class]" or "serial - name [class]".</summary>
    public static string LabelOf(string serial, DeviceClass cls, string? displayName)
        => string.IsNullOrEmpty(displayName) || displayName == serial ? $"{serial} [{cls}]" : $"{serial} - {displayName} [{cls}]";
}

/// <summary>Frame of <see cref="TrackerType"/>: serial → pose, timestamp, device class and display name.</summary>
public sealed class TrackerFrame : Frame<TrackerFrame>
{
    /// <summary>At most this many devices; further serials are dropped (<see cref="SetPose"/> returns false).</summary>
    public const int MaxDevices = 256;

    public struct Entry
    {
        public TrackedPose Pose;
        public long Timestamp;
        public DeviceClass Class;
        public string? DisplayName;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private int _present;

    public override DataType Type => TrackerType.Instance;
    public override int Count => _present;

    /// <summary>All devices with a pose (allocation-free enumeration via <see cref="Devices"/> is preferred on hot paths).</summary>
    public override IEnumerable<EntryKey> Entries
    {
        get
        {
            foreach (var s in _order)
                if (_entries[s].Timestamp != 0) yield return new EntryKey(s);
        }
    }

    /// <summary>The devices in first-seen order (including ones whose pose is absent: check <see cref="Entry.Timestamp"/>).</summary>
    public IReadOnlyList<string> Serials => _order;

    public bool TryGet(string serial, out Entry entry)
    {
        if (_entries.TryGetValue(serial, out entry) && entry.Timestamp != 0) return true;
        entry = default;
        return false;
    }

    /// <summary>Writes a pose. A new serial keeps the class/name given by an earlier <see cref="SetInfo"/> or defaults to Unknown/null.</summary>
    public bool SetPose(string serial, in TrackedPose pose, long timestamp)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        if (!_entries.TryGetValue(serial, out var e))
        {
            if (_entries.Count >= MaxDevices) return false;
            _order.Add(serial);
            e = default;
        }
        if (e.Timestamp == 0 && timestamp != 0) { _present++; BumpStructure(); }
        e.Pose = pose;
        e.Timestamp = timestamp;
        _entries[serial] = e;
        return true;
    }

    /// <summary>Sets the descriptive data of a device (kept when the pose is absent). Bumps the structure only on a real change.</summary>
    public bool SetInfo(string serial, DeviceClass cls, string? displayName)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        if (!_entries.TryGetValue(serial, out var e))
        {
            if (_entries.Count >= MaxDevices) return false;
            _order.Add(serial);
            e = default;
        }
        else if (e.Class == cls && e.DisplayName == displayName) return true;
        e.Class = cls;
        e.DisplayName = displayName;
        _entries[serial] = e;
        if (e.Timestamp != 0) BumpStructure();
        return true;
    }

    public override void Clear()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        _order.Clear();
        _present = 0;
        BumpStructure();
    }

    public override long TimestampOf(EntryKey key) => _entries.TryGetValue(key.Name, out var e) ? e.Timestamp : 0;

    public override bool CopyEntry(TrackerFrame from, EntryKey key, long minTimestamp)
    {
        if (!from._entries.TryGetValue(key.Name, out var e) || e.Timestamp == 0 || e.Timestamp < minTimestamp) return false;
        if (!_entries.TryGetValue(key.Name, out var mine))
        {
            if (_entries.Count >= MaxDevices) return false;
            _order.Add(key.Name);
            mine = default;
        }
        if (mine.Timestamp == 0) { _present++; BumpStructure(); }
        _entries[key.Name] = e;
        return true;
    }

    protected override void CopyDataFrom(TrackerFrame from)
    {
        _entries.Clear();
        _order.Clear();
        foreach (var s in from._order) { _order.Add(s); _entries[s] = from._entries[s]; }
        _present = from._present;
    }

    public override EntryInfo Describe(EntryKey key)
    {
        _entries.TryGetValue(key.Name, out var e);
        return new EntryInfo(key, TrackerType.LabelOf(key.Name, e.Class, e.DisplayName), Type.GroupPath(key));
    }

    public override EntryValue GetValue(EntryKey key)
    {
        if (!_entries.TryGetValue(key.Name, out var e) || e.Timestamp == 0) return default;
        var p = e.Pose;
        string text = string.Create(CultureInfo.InvariantCulture, $"{p.Position.X,7:F3} {p.Position.Y,7:F3} {p.Position.Z,7:F3}")
            + (p.State == TrackingState.Ok ? "" : $" [{p.State}]");
        return new EntryValue(text, null, e.Timestamp);
    }
}
