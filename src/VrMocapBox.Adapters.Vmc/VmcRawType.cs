using System.Globalization;
using System.Text;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>
/// Raw VMC: every non-control VMC message, kept as received. Open set; entry name = "address|first string argument" (just the address
/// when the first argument is not a string). Used to pass messages through unchanged (e.g. blend shapes).
/// </summary>
public sealed class VmcRawType : DataType
{
    public static VmcRawType Instance { get; } = new();

    private VmcRawType() : base("vmc-raw", "vmc.type.raw") { }

    public override Frame CreateFrame() => new VmcRawFrame();

    public override bool TryGetKey(string name, out EntryKey key)
    {
        key = string.IsNullOrEmpty(name) ? default : new EntryKey(name);
        return !string.IsNullOrEmpty(name);
    }

    /// <summary>The entry name of a message.</summary>
    public static string KeyOf(OscMessage m)
        => m.TryGetString(0, out var s) ? KeyOf(m.Address, s) : m.Address;

    public static string KeyOf(string address, string? firstString) => firstString is null ? address : address + "|" + firstString;

    /// <summary>The group of an entry: its address without the "/VMC/Ext/" prefix (e.g. "Bone/Pos").</summary>
    public static string GroupOf(string keyName)
    {
        int bar = keyName.IndexOf('|');
        string address = bar < 0 ? keyName : keyName[..bar];
        return address.StartsWith(VmcAddresses.Prefix, StringComparison.Ordinal) ? address[VmcAddresses.Prefix.Length..] : address;
    }

    /// <summary>The label of an entry: the first string argument, or the address when there is none.</summary>
    public static string LabelOf(string keyName)
    {
        int bar = keyName.IndexOf('|');
        return bar < 0 ? keyName : keyName[(bar + 1)..];
    }

    public override IReadOnlyList<string> GroupPath(EntryKey key) => [GroupOf(key.Name)];
}

/// <summary>Frame of <see cref="VmcRawType"/>: key → latest message + timestamp.</summary>
public sealed class VmcRawFrame : Frame<VmcRawFrame>
{
    /// <summary>At most this many keys; further keys are dropped (<see cref="Set"/> returns false).</summary>
    public const int MaxKeys = 2048;

    private struct Entry
    {
        public OscMessage? Message;
        public long Timestamp;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private int _present;

    public override DataType Type => VmcRawType.Instance;
    public override int Count => _present;

    public override IEnumerable<EntryKey> Entries
    {
        get
        {
            foreach (var s in _order)
                if (_entries[s].Timestamp != 0) yield return new EntryKey(s);
        }
    }

    /// <summary>Stores the message under <paramref name="key"/>. Returns false when the key is new and the limit is reached.</summary>
    public bool Set(string key, OscMessage message, long timestamp)
    {
        if (!_entries.TryGetValue(key, out var e))
        {
            if (_entries.Count >= MaxKeys) return false;
            _order.Add(key);
            e = default;
        }
        if (e.Timestamp == 0 && timestamp != 0) { _present++; BumpStructure(); }
        e.Message = message;
        e.Timestamp = timestamp;
        _entries[key] = e;
        return true;
    }

    public bool TryGet(string key, out OscMessage message)
    {
        if (_entries.TryGetValue(key, out var e) && e.Timestamp != 0) { message = e.Message!; return true; }
        message = null!;
        return false;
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

    public override bool CopyEntry(VmcRawFrame from, EntryKey key, long minTimestamp)
    {
        if (!from._entries.TryGetValue(key.Name, out var e) || e.Timestamp == 0 || e.Timestamp < minTimestamp) return false;
        return Set(key.Name, e.Message!, e.Timestamp);
    }

    protected override void CopyDataFrom(VmcRawFrame from)
    {
        _entries.Clear();
        _order.Clear();
        foreach (var s in from._order) { _order.Add(s); _entries[s] = from._entries[s]; }
        _present = from._present;
    }

    public override EntryInfo Describe(EntryKey key) => new(key, VmcRawType.LabelOf(key.Name), Type.GroupPath(key));

    public override EntryValue GetValue(EntryKey key)
    {
        if (!_entries.TryGetValue(key.Name, out var e) || e.Timestamp == 0) return default;
        var sb = new StringBuilder();
        var args = e.Message!.Arguments;
        for (int i = 0; i < args.Count && sb.Length < 80; i++)
        {
            if (i == 0 && args[0] is string) continue; // already in the label
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(args[i] switch
            {
                float f => f.ToString("F3", CultureInfo.InvariantCulture),
                double d => d.ToString("F3", CultureInfo.InvariantCulture),
                null => "nil",
                var o => Convert.ToString(o, CultureInfo.InvariantCulture),
            });
        }
        return new EntryValue(sb.ToString(), null, e.Timestamp);
    }
}
