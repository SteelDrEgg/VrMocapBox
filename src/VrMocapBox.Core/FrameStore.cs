namespace VrMocapBox.Core;

/// <summary>
/// The published frame of one source, plus the list of entries it has produced (for the UI and routing).
/// <para>Publishing model: the source writes into its private <see cref="FrameStore{TFrame}.Working"/> frame and calls
/// <see cref="FrameStore{TFrame}.Publish"/> after each packet / poll; Publish copies the working frame into the shared frame under
/// one lock, so the data of one packet becomes visible together. Readers (output ticks, UI) copy out of the shared frame under the
/// same lock. Entries not updated by a packet keep their old timestamps and expire naturally.</para>
/// </summary>
public abstract class FrameStore
{
    private protected readonly object Gate = new();
    private protected readonly Frame Shared;
    private volatile EntryInfo[] _entries = [];
    private volatile Dictionary<string, EntryInfo> _byName = new(StringComparer.Ordinal);
    private int _entriesVersion;
    private long _handlerErrors;

    private protected FrameStore(DataType type)
    {
        Type = type ?? throw new ArgumentNullException(nameof(type));
        Shared = type.CreateFrame();
    }

    /// <summary>The type of the data (the source's output type).</summary>
    public DataType Type { get; }

    /// <summary>Every entry produced so far (sorted by <see cref="DataType.SortRank"/>, then name). Immutable snapshot.</summary>
    public IReadOnlyList<EntryInfo> Entries => _entries;

    /// <summary>Incremented whenever <see cref="Entries"/> changes.</summary>
    public int EntriesVersion => Volatile.Read(ref _entriesVersion);

    /// <summary>Raised (outside the lock, on the publishing thread) when <see cref="Entries"/> changed. Handler exceptions are swallowed and counted.</summary>
    public event Action? EntriesChanged;

    public long HandlerErrorCount => Interlocked.Read(ref _handlerErrors);

    public bool TryGetEntry(string name, out EntryInfo info) => _byName.TryGetValue(name, out info!);

    /// <summary>Merging: copies the given entries of the shared frame into <paramref name="target"/> (skipping absent and older than
    /// <paramref name="minTimestamp"/>) under one lock. Returns the number copied.</summary>
    public int CopyTo(Frame target, ReadOnlySpan<EntryKey> keys, long minTimestamp)
    {
        ArgumentNullException.ThrowIfNull(target);
        int n = 0;
        lock (Gate)
            foreach (var k in keys)
                if (target.CopyEntry(Shared, k, minTimestamp)) n++;
        return n;
    }

    /// <summary>Copies the whole shared frame into <paramref name="target"/> (UI snapshots, tests).</summary>
    public void Snapshot(Frame target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (Gate) target.CopyAllFrom(Shared);
    }

    /// <summary>Called with <see cref="Gate"/> held after the shared frame changed structure: rebuilds the entry list.</summary>
    private protected void RebuildEntries()
    {
        var list = new List<EntryInfo>(Shared.Count);
        foreach (var k in Shared.Entries) list.Add(Shared.Describe(k));
        list.Sort((a, b) =>
        {
            int c = Type.SortRank(a.Key).CompareTo(Type.SortRank(b.Key));
            return c != 0 ? c : string.CompareOrdinal(a.Key.Name, b.Key.Name);
        });
        var byName = new Dictionary<string, EntryInfo>(list.Count, StringComparer.Ordinal);
        foreach (var e in list) byName[e.Key.Name] = e;
        _entries = list.ToArray();
        _byName = byName;
        Interlocked.Increment(ref _entriesVersion);
    }

    private protected void RaiseEntriesChanged()
    {
        var h = EntriesChanged;
        if (h is null) return;
        foreach (var d in h.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception) { Interlocked.Increment(ref _handlerErrors); }
        }
    }
}

/// <summary>Frame store of a source producing <typeparamref name="TFrame"/>.</summary>
public sealed class FrameStore<TFrame> : FrameStore where TFrame : Frame
{
    private long _publishedStructure;

    public FrameStore(DataType type) : base(type)
    {
        Working = type.CreateFrame() as TFrame
            ?? throw new ArgumentException($"{type.Id} does not create {typeof(TFrame).Name} frames.", nameof(type));
    }

    /// <summary>The source's private frame. Only the producing thread may touch it (one thread at a time).</summary>
    public TFrame Working { get; }

    /// <summary>Makes the working frame visible to readers (copy under the lock). Call once per packet / poll.</summary>
    public void Publish()
    {
        bool changed = false;
        lock (Gate)
        {
            Shared.CopyAllFrom(Working);
            if (Working.StructureVersion != _publishedStructure)
            {
                _publishedStructure = Working.StructureVersion;
                RebuildEntries();
                changed = true;
            }
        }
        if (changed) RaiseEntriesChanged();
    }

    /// <summary>Clears the working and the shared frame and the entry list (producing thread only).</summary>
    public void Reset()
    {
        bool had;
        lock (Gate)
        {
            had = Entries.Count > 0 || Shared.Count > 0;
            Working.Clear();
            Shared.Clear();
            _publishedStructure = -1;
            RebuildEntries();
            _publishedStructure = Working.StructureVersion;
        }
        if (had) RaiseEntriesChanged();
    }
}
