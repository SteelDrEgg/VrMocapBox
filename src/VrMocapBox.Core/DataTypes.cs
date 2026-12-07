namespace VrMocapBox.Core;

/// <summary>
/// Identity of one entry of a <see cref="DataType"/> (a tracker serial, a bone, a face key, a VMC message key). Equality is by
/// <see cref="Name"/> only. <see cref="Index"/> is the array slot of fixed-set types (resolved once by <see cref="DataType.TryGetKey"/>),
/// -1 for open-set types.
/// </summary>
public readonly struct EntryKey : IEquatable<EntryKey>
{
    public EntryKey(string name, int index = -1)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Index = index;
    }

    public string Name { get; }
    public int Index { get; }

    public bool Equals(EntryKey other) => string.Equals(Name, other.Name, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is EntryKey k && Equals(k);
    public override int GetHashCode() => Name is null ? 0 : StringComparer.Ordinal.GetHashCode(Name);
    public static bool operator ==(EntryKey a, EntryKey b) => a.Equals(b);
    public static bool operator !=(EntryKey a, EntryKey b) => !a.Equals(b);
    public override string ToString() => Name ?? "";
}

/// <summary>What the UI shows for an entry: its label and where it sits in the group tree (group names from the top, without the entry itself).</summary>
public sealed record EntryInfo(EntryKey Key, string Label, IReadOnlyList<string> GroupPath);

/// <summary>Current value of an entry for display. <see cref="Fraction"/> is set for scalar entries (0..1 bar); <see cref="Timestamp"/> 0 = absent.</summary>
public readonly record struct EntryValue(string Text, double? Fraction, long Timestamp);

/// <summary>
/// A semantic data type: what the data means (e.g. "trackers", "humanoid pose", "face in Unified Expressions"). Sources produce exactly
/// one type, outputs accept exactly one; a route is only possible between equal types (reference equality). A type defines the frame
/// structure (<see cref="CreateFrame"/>), its entries (<see cref="TryGetKey"/>) and how they are grouped in the UI.
/// Core defines <see cref="TrackerType"/>, <see cref="PoseType"/> and <see cref="FaceType"/>; adapters may define their own (e.g. raw VMC).
/// </summary>
public abstract class DataType
{
    protected DataType(string id, string labelKey)
    {
        Id = id;
        LabelKey = labelKey;
    }

    /// <summary>Stable id, e.g. "tracker", "pose", "face", "vmc-raw".</summary>
    public string Id { get; }

    /// <summary>Locale key of the type name (resolve with <see cref="Loc.T"/> on every read).</summary>
    public string LabelKey { get; }

    public string Label => Loc.T(LabelKey);

    public abstract Frame CreateFrame();

    /// <summary>
    /// Resolves an entry name (as stored in profiles). Fixed-set types return false for unknown names and set <see cref="EntryKey.Index"/>;
    /// open-set types accept any non-empty name.
    /// </summary>
    public abstract bool TryGetKey(string name, out EntryKey key);

    /// <summary>UI group path of an entry (empty = top level).</summary>
    public virtual IReadOnlyList<string> GroupPath(EntryKey key) => [];

    /// <summary>Display order of entries (smaller first); ties are ordered by name.</summary>
    public virtual int SortRank(EntryKey key) => int.MaxValue;

    public override string ToString() => Id;
}

/// <summary>
/// The data of one <see cref="DataType"/> at one moment: a set of entries, each with a value and a timestamp
/// (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> ticks; 0 = the entry is absent). Not thread-safe.
/// <para>Absent is not zero: outputs skip absent entries, and the engine drops entries older than the entry timeout when merging.</para>
/// </summary>
public abstract class Frame
{
    public abstract DataType Type { get; }

    /// <summary>
    /// Incremented whenever an entry becomes present for the first time or its descriptive info (<see cref="Describe"/>) changes.
    /// <see cref="FrameStore"/> uses it to refresh the entry list; <see cref="CopyAllFrom"/> copies it.
    /// </summary>
    public long StructureVersion { get; protected set; }

    /// <summary>Removes all entries.</summary>
    public abstract void Clear();

    /// <summary>Number of present entries.</summary>
    public abstract int Count { get; }

    /// <summary>The present entries (fixed-set types in index order, open-set types in first-seen order).</summary>
    public abstract IEnumerable<EntryKey> Entries { get; }

    /// <summary>Timestamp of the entry, 0 when absent.</summary>
    public abstract long TimestampOf(EntryKey key);

    public bool Has(EntryKey key) => TimestampOf(key) != 0;

    /// <summary>
    /// Merging: copies one entry (value, timestamp and descriptive info) from <paramref name="from"/> (same type) when it is present there
    /// and its timestamp is at least <paramref name="minTimestamp"/>. Returns true when copied.
    /// </summary>
    public abstract bool CopyEntry(Frame from, EntryKey key, long minTimestamp);

    /// <summary>Makes this frame an exact copy of <paramref name="from"/> (same type), including <see cref="StructureVersion"/>.</summary>
    public abstract void CopyAllFrom(Frame from);

    /// <summary>Label and group of an entry. Types whose entries carry descriptive data (trackers) override this.</summary>
    public virtual EntryInfo Describe(EntryKey key) => new(key, key.Name, Type.GroupPath(key));

    /// <summary>Current value for display.</summary>
    public abstract EntryValue GetValue(EntryKey key);

    protected void BumpStructure() => StructureVersion++;
}

/// <summary>Typed base of frames: implements the untyped copy members by casting.</summary>
public abstract class Frame<TSelf> : Frame where TSelf : Frame<TSelf>
{
    public sealed override bool CopyEntry(Frame from, EntryKey key, long minTimestamp) => CopyEntry(Cast(from), key, minTimestamp);

    public sealed override void CopyAllFrom(Frame from)
    {
        var f = Cast(from);
        if (ReferenceEquals(f, this)) return;
        CopyDataFrom(f);
        StructureVersion = f.StructureVersion;
    }

    public abstract bool CopyEntry(TSelf from, EntryKey key, long minTimestamp);

    /// <summary>Copies all data (the base class copies <see cref="Frame.StructureVersion"/>).</summary>
    protected abstract void CopyDataFrom(TSelf from);

    private static TSelf Cast(Frame f) => f as TSelf
        ?? throw new ArgumentException($"Expected a {typeof(TSelf).Name}, got {f?.GetType().Name ?? "null"}.", nameof(f));
}
