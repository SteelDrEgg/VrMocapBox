using System.Buffers.Binary;
using System.Text;

namespace VrMocapBox.Osc;

/// <summary>OSC 1.0 serializer (big-endian, 4-byte padded).</summary>
public static class OscWriter
{
    internal static char TagOf(object o) => o switch
    {
        int => 'i',
        float => 'f',
        string => 's',
        byte[] => 'b',
        long => 'h',
        double => 'd',
        bool b => b ? 'T' : 'F',
        OscNil => 'N',
        null => 'N',
        _ => throw new ArgumentException($"Unsupported OSC argument type {o.GetType()}."),
    };

    private static int Pad4(int n) => (n + 3) & ~3;
    private static int StringSize(string s) => Pad4(Encoding.UTF8.GetByteCount(s) + 1);

    // ---- sizes ----

    public static int GetSize(OscMessage message)
    {
        int size = StringSize(message.Address) + Pad4(message.Arguments.Count + 2);
        foreach (var a in message.Arguments) size += ArgSize(OscArg.FromObject(a));
        return size;
    }

    public static int GetSize(string address, ReadOnlySpan<OscArg> args)
    {
        int size = StringSize(address) + Pad4(args.Length + 2);
        foreach (var a in args) size += ArgSize(a);
        return size;
    }

    public static int GetSize(OscBundle bundle)
    {
        int size = 16;
        foreach (var e in bundle.Elements) size += 4 + GetElementSize(e);
        return size;
    }

    private static int GetElementSize(object e) => e switch
    {
        OscMessage m => GetSize(m),
        OscBundle b => GetSize(b),
        _ => throw new ArgumentException("Bundle elements must be OscMessage or OscBundle."),
    };

    private static int ArgSize(in OscArg a) => a.Tag switch
    {
        'i' or 'f' => 4,
        'h' or 'd' => 8,
        's' => StringSize((string)a.Ref!),
        'b' => 4 + Pad4(((byte[])a.Ref!).Length),
        _ => 0,
    };

    // ---- writing ----

    /// <summary>Writes a message; throws <see cref="ArgumentException"/> if the buffer is too small.</summary>
    public static int Write(OscMessage message, Span<byte> buffer)
    {
        if (!TryWrite(message, buffer, out int n)) throw new ArgumentException("Buffer too small.", nameof(buffer));
        return n;
    }

    public static bool TryWrite(OscMessage message, Span<byte> buffer, out int written)
    {
        written = 0;
        int size = GetSize(message);
        if (buffer.Length < size) return false;
        written = WriteMessageUnchecked(message.Address, message.Arguments, buffer);
        return true;
    }

    /// <summary>Allocation-free message write. Returns false if the buffer is too small.</summary>
    public static bool TryWrite(string address, ReadOnlySpan<OscArg> args, Span<byte> buffer, out int written)
    {
        written = 0;
        if (buffer.Length < GetSize(address, args)) return false;
        written = WriteUnchecked(address, args, buffer);
        return true;
    }

    public static int Write(string address, ReadOnlySpan<OscArg> args, Span<byte> buffer)
    {
        if (!TryWrite(address, args, buffer, out int n)) throw new ArgumentException("Buffer too small.", nameof(buffer));
        return n;
    }

    public static int Write(OscBundle bundle, Span<byte> buffer)
    {
        int size = GetSize(bundle);
        if (buffer.Length < size) throw new ArgumentException("Buffer too small.", nameof(buffer));
        return WriteBundleUnchecked(bundle, buffer);
    }

    public static byte[] ToBytes(OscMessage message)
    {
        var buf = new byte[GetSize(message)];
        Write(message, buf);
        return buf;
    }

    public static byte[] ToBytes(OscBundle bundle)
    {
        var buf = new byte[GetSize(bundle)];
        Write(bundle, buf);
        return buf;
    }

    private static int WriteMessageUnchecked(string address, IReadOnlyList<object> args, Span<byte> buf)
    {
        int p = WriteString(buf, 0, address);
        int count = args.Count;
        buf[p++] = (byte)',';
        for (int i = 0; i < count; i++) buf[p++] = (byte)TagOf(args[i]);
        buf[p++] = 0;
        while ((p & 3) != 0) buf[p++] = 0;
        for (int i = 0; i < count; i++) p = WriteArg(buf, p, OscArg.FromObject(args[i]));
        return p;
    }

    internal static int WriteUnchecked(string address, ReadOnlySpan<OscArg> args, Span<byte> buf)
    {
        int p = WriteString(buf, 0, address);
        buf[p++] = (byte)',';
        foreach (var a in args) buf[p++] = (byte)a.Tag;
        buf[p++] = 0;
        while ((p & 3) != 0) buf[p++] = 0;
        foreach (var a in args) p = WriteArg(buf, p, a);
        return p;
    }

    private static int WriteBundleUnchecked(OscBundle bundle, Span<byte> buf)
    {
        int p = WriteBundleHeader(buf, bundle.TimeTag);
        foreach (var e in bundle.Elements)
        {
            var lenSlot = buf.Slice(p, 4);
            p += 4;
            int n = e switch
            {
                OscMessage m => WriteMessageUnchecked(m.Address, m.Arguments, buf.Slice(p)),
                OscBundle b => WriteBundleUnchecked(b, buf.Slice(p)),
                _ => throw new ArgumentException("Bundle elements must be OscMessage or OscBundle."),
            };
            BinaryPrimitives.WriteInt32BigEndian(lenSlot, n);
            p += n;
        }
        return p;
    }

    internal static int WriteBundleHeader(Span<byte> buf, ulong timeTag)
    {
        "#bundle"u8.CopyTo(buf);
        buf[7] = 0;
        BinaryPrimitives.WriteUInt64BigEndian(buf.Slice(8), timeTag);
        return 16;
    }

    private static int WriteString(Span<byte> buf, int p, string s)
    {
        int n = Encoding.UTF8.GetBytes(s, buf.Slice(p));
        p += n;
        buf[p++] = 0;
        while ((p & 3) != 0) buf[p++] = 0;
        return p;
    }

    private static int WriteArg(Span<byte> buf, int p, in OscArg a)
    {
        switch (a.Tag)
        {
            case 'i':
            case 'f':
                BinaryPrimitives.WriteInt32BigEndian(buf.Slice(p), (int)a.Bits);
                return p + 4;
            case 'h':
            case 'd':
                BinaryPrimitives.WriteInt64BigEndian(buf.Slice(p), a.Bits);
                return p + 8;
            case 's':
                return WriteString(buf, p, (string)a.Ref!);
            case 'b':
            {
                var b = (byte[])a.Ref!;
                BinaryPrimitives.WriteInt32BigEndian(buf.Slice(p), b.Length);
                p += 4;
                b.CopyTo(buf.Slice(p));
                p += b.Length;
                while ((p & 3) != 0) buf[p++] = 0;
                return p;
            }
            default:
                return p;
        }
    }
}
