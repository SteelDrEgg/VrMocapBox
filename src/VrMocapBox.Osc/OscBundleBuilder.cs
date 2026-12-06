using System.Buffers.Binary;

namespace VrMocapBox.Osc;

/// <summary>
/// Packs messages into bundles no larger than a maximum datagram size. Reusable and allocation-free
/// in steady state (internal arena grows once). Not thread-safe.
/// Usage: Add*/AddMessage... then <see cref="Flush"/>; the returned datagrams are valid until the next Add/Reset.
/// A single message too large for a bundle within the limit is emitted alone as a bare message.
/// </summary>
public sealed class OscBundleBuilder
{
    public const int DefaultMaxDatagramSize = 1400;
    private const int BundleHeader = 16;

    private readonly List<(int Offset, int Length)> _closed = new();
    private readonly List<ReadOnlyMemory<byte>> _result = new();
    private byte[] _arena;
    private int _used;
    private int _bundleStart = -1; // start of open bundle in arena, or -1
    private int _bundleCount;
    private bool _flushed;

    public int MaxDatagramSize { get; }
    public ulong TimeTag { get; set; } = OscTimeTag.Immediate;

    public OscBundleBuilder(int maxDatagramSize = DefaultMaxDatagramSize)
    {
        if (maxDatagramSize < BundleHeader + 8) throw new ArgumentOutOfRangeException(nameof(maxDatagramSize));
        MaxDatagramSize = maxDatagramSize;
        _arena = new byte[Math.Max(4096, maxDatagramSize * 2)];
    }

    /// <summary>Number of messages added since the last Flush/Reset.</summary>
    public int MessageCount { get; private set; }

    public void Add(OscMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        BeginAdd();
        AddCore(OscWriter.GetSize(message), message, default, null);
    }

    /// <summary>Fast path: no per-message allocations (strings are encoded straight into the buffer).</summary>
    public void AddMessage(string address, ReadOnlySpan<OscArg> args)
    {
        BeginAdd();
        AddCore(OscWriter.GetSize(address, args), null, args, address);
    }

    private void BeginAdd()
    {
        if (_flushed) { Reset(); }
    }

    private void AddCore(int msgSize, OscMessage? msg, ReadOnlySpan<OscArg> args, string? address)
    {
        MessageCount++;
        int need = 4 + msgSize;
        if (BundleHeader + need > MaxDatagramSize)
        {
            // Oversize: close the open bundle, then emit the message alone as a bare message.
            CloseBundle();
            Ensure(msgSize);
            int start = _used;
            WriteMsg(msgSize, msg, args, address, start);
            _used += msgSize;
            _closed.Add((start, msgSize));
            return;
        }

        if (_bundleStart >= 0 && (_used - _bundleStart) + need > MaxDatagramSize)
            CloseBundle();

        if (_bundleStart < 0)
        {
            Ensure(BundleHeader);
            _bundleStart = _used;
            OscWriter.WriteBundleHeader(_arena.AsSpan(_used), TimeTag);
            _used += BundleHeader;
            _bundleCount = 0;
        }

        Ensure(need);
        BinaryPrimitives.WriteInt32BigEndian(_arena.AsSpan(_used), msgSize);
        WriteMsg(msgSize, msg, args, address, _used + 4);
        _used += need;
        _bundleCount++;
    }

    private void WriteMsg(int size, OscMessage? msg, ReadOnlySpan<OscArg> args, string? address, int at)
    {
        var span = _arena.AsSpan(at, size);
        if (msg != null) OscWriter.Write(msg, span);
        else OscWriter.Write(address!, args, span);
    }

    private void CloseBundle()
    {
        if (_bundleStart < 0) return;
        _closed.Add((_bundleStart, _used - _bundleStart));
        _bundleStart = -1;
        _bundleCount = 0;
    }

    private void Ensure(int extra)
    {
        if (_used + extra <= _arena.Length) return;
        // Growing invalidates nothing we hand out (slices are created at Flush time).
        Array.Resize(ref _arena, Math.Max(_arena.Length * 2, _used + extra));
    }

    /// <summary>
    /// Closes the open bundle and returns all datagrams produced since the last Flush/Reset.
    /// The memory is valid until the next Add/AddMessage/Reset call.
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Flush()
    {
        CloseBundle();
        _result.Clear();
        foreach (var (o, l) in _closed) _result.Add(new ReadOnlyMemory<byte>(_arena, o, l));
        _flushed = true;
        return _result;
    }

    /// <summary>Flush and invoke <paramref name="send"/> for each datagram.</summary>
    public void Flush(Action<ReadOnlyMemory<byte>> send)
    {
        foreach (var d in Flush()) send(d);
    }

    public void Reset()
    {
        _closed.Clear();
        _result.Clear();
        _used = 0;
        _bundleStart = -1;
        _bundleCount = 0;
        MessageCount = 0;
        _flushed = false;
    }
}
