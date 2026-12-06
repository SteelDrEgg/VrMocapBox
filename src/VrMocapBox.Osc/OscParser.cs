using System.Buffers.Binary;
using System.Text;

namespace VrMocapBox.Osc;

/// <summary>OSC 1.0 parser. Never throws on malformed input; returns false instead.</summary>
public static class OscParser
{
    public const int MaxBundleDepth = 16;

    /// <summary>
    /// Parses a datagram and invokes <paramref name="onMessage"/> for each message, flattening bundles.
    /// Returns false if the packet is malformed; messages preceding the malformed part may already
    /// have been delivered. Exceptions thrown by the callback are NOT swallowed.
    /// </summary>
    public static bool Parse(ReadOnlySpan<byte> packet, Action<OscMessage> onMessage)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        return ParseElement(packet, onMessage, null, 0);
    }

    /// <summary>Parses a datagram into an <see cref="OscMessage"/> or <see cref="OscBundle"/>.</summary>
    public static bool TryParse(ReadOnlySpan<byte> packet, out object? result)
    {
        result = null;
        var list = new List<object>(1);
        if (!ParseElement(packet, null, list, 0) || list.Count != 1) return false;
        result = list[0];
        return true;
    }

    private static bool ParseElement(ReadOnlySpan<byte> data, Action<OscMessage>? cb, List<object>? into, int depth)
    {
        if (data.Length < 4 || (data.Length & 3) != 0) return false;
        if (data[0] == (byte)'#')
            return ParseBundle(data, cb, into, depth);
        if (data[0] != (byte)'/') return false;
        if (!TryParseMessage(data, out var msg)) return false;
        cb?.Invoke(msg);
        into?.Add(msg);
        return true;
    }

    private static bool ParseBundle(ReadOnlySpan<byte> data, Action<OscMessage>? cb, List<object>? into, int depth)
    {
        if (depth >= MaxBundleDepth) return false;
        if (data.Length < 16 || !data.Slice(0, 8).SequenceEqual("#bundle\0"u8)) return false;
        ulong tag = BinaryPrimitives.ReadUInt64BigEndian(data.Slice(8));
        List<object>? children = into != null ? new List<object>() : null;
        int p = 16;
        bool ok = true;
        while (p < data.Length)
        {
            if (data.Length - p < 4) { ok = false; break; }
            int len = BinaryPrimitives.ReadInt32BigEndian(data.Slice(p));
            p += 4;
            if (len <= 0 || (len & 3) != 0 || len > data.Length - p) { ok = false; break; }
            if (!ParseElement(data.Slice(p, len), cb, children, depth + 1)) { ok = false; break; }
            p += len;
        }
        if (ok && into != null) into.Add(new OscBundle(tag, children!));
        return ok;
    }

    internal static bool TryParseMessage(ReadOnlySpan<byte> data, out OscMessage message)
    {
        message = null!;
        int p = 0;
        if (!TryReadString(data, ref p, out var addr) || addr.Length == 0 || addr[0] != '/') return false;
        if (p == data.Length)
        {
            message = new OscMessage(addr, Array.Empty<object>());
            return true;
        }
        if (data[p] != (byte)',') return false;
        // type tag string: up to NUL
        int tagStart = p + 1;
        int nul = data.Slice(p).IndexOf((byte)0);
        if (nul < 0) return false;
        int tagEnd = p + nul;
        int padded = (nul + 4) & ~3; // include NUL then pad
        if (p + padded > data.Length) return false;
        for (int i = tagEnd; i < p + padded; i++) if (data[i] != 0) return false;
        var tags = data.Slice(tagStart, tagEnd - tagStart);
        p += padded;

        if (tags.Length == 0) { message = new OscMessage(addr, Array.Empty<object>()); return p == data.Length; }
        var args = new object[tags.Length];
        for (int i = 0; i < tags.Length; i++)
        {
            switch ((char)tags[i])
            {
                case 'i':
                    if (data.Length - p < 4) return false;
                    args[i] = BinaryPrimitives.ReadInt32BigEndian(data.Slice(p)); p += 4; break;
                case 'f':
                    if (data.Length - p < 4) return false;
                    args[i] = BinaryPrimitives.ReadSingleBigEndian(data.Slice(p)); p += 4; break;
                case 'h':
                    if (data.Length - p < 8) return false;
                    args[i] = BinaryPrimitives.ReadInt64BigEndian(data.Slice(p)); p += 8; break;
                case 'd':
                    if (data.Length - p < 8) return false;
                    args[i] = BinaryPrimitives.ReadDoubleBigEndian(data.Slice(p)); p += 8; break;
                case 's':
                    if (!TryReadString(data, ref p, out var s)) return false;
                    args[i] = s; break;
                case 'b':
                {
                    if (data.Length - p < 4) return false;
                    int len = BinaryPrimitives.ReadInt32BigEndian(data.Slice(p));
                    p += 4;
                    if (len < 0 || len > data.Length - p) return false;
                    int plen = (len + 3) & ~3;
                    if (plen > data.Length - p) return false;
                    args[i] = data.Slice(p, len).ToArray();
                    p += plen;
                    break;
                }
                case 'T': args[i] = true; break;
                case 'F': args[i] = false; break;
                case 'N': args[i] = OscNil.Value; break;
                default: return false;
            }
        }
        if (p != data.Length) return false;
        message = new OscMessage(addr, args);
        return true;
    }

    private static bool TryReadString(ReadOnlySpan<byte> data, ref int p, out string value)
    {
        value = "";
        var rest = data.Slice(p);
        int nul = rest.IndexOf((byte)0);
        if (nul < 0) return false;
        int padded = (nul + 4) & ~3;
        if (padded > rest.Length) return false;
        for (int i = nul; i < padded; i++) if (rest[i] != 0) return false;
        value = Encoding.UTF8.GetString(rest.Slice(0, nul));
        p += padded;
        return true;
    }
}
