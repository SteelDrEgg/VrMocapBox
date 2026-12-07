using System.Diagnostics.CodeAnalysis;

namespace VrMocapBox.Osc;

/// <summary>Singleton representing the OSC Nil ('N') argument.</summary>
public sealed class OscNil
{
    public static readonly OscNil Value = new();
    private OscNil() { }
    public override string ToString() => "Nil";
}

public static class OscTimeTag
{
    /// <summary>The "immediately" time tag (0x0000000000000001).</summary>
    public const ulong Immediate = 1;
}

/// <summary>
/// An OSC message. Argument CLR types: int ('i'), float ('f'), string ('s'), byte[] ('b'),
/// long ('h'), double ('d'), bool ('T'/'F'), <see cref="OscNil"/> ('N').
/// </summary>
public sealed class OscMessage
{
    public string Address { get; }
    public IReadOnlyList<object> Arguments { get; }

    public OscMessage(string address, params object[] arguments)
    {
        Address = address ?? throw new ArgumentNullException(nameof(address));
        Arguments = arguments ?? Array.Empty<object>();
    }

    public OscMessage(string address, IReadOnlyList<object> arguments)
    {
        Address = address ?? throw new ArgumentNullException(nameof(address));
        Arguments = arguments ?? Array.Empty<object>();
    }

    public int Count => Arguments.Count;

    /// <summary>Float accessor; also accepts int, long and double arguments.</summary>
    public bool TryGetFloat(int index, out float value)
    {
        value = 0;
        if ((uint)index >= (uint)Arguments.Count) return false;
        switch (Arguments[index])
        {
            case float f: value = f; return true;
            case double d: value = (float)d; return true;
            case int i: value = i; return true;
            case long l: value = l; return true;
            default: return false;
        }
    }

    /// <summary>Int accessor; also accepts long (if in range) and integral-valued float/double.</summary>
    public bool TryGetInt(int index, out int value)
    {
        value = 0;
        if ((uint)index >= (uint)Arguments.Count) return false;
        switch (Arguments[index])
        {
            case int i: value = i; return true;
            case long l when l >= int.MinValue && l <= int.MaxValue: value = (int)l; return true;
            case float f when f == MathF.Floor(f) && Math.Abs(f) < int.MaxValue: value = (int)f; return true;
            case double d when d == Math.Floor(d) && Math.Abs(d) < int.MaxValue: value = (int)d; return true;
            default: return false;
        }
    }

    public bool TryGetString(int index, [NotNullWhen(true)] out string? value)
    {
        value = null;
        if ((uint)index >= (uint)Arguments.Count) return false;
        value = Arguments[index] as string;
        return value != null;
    }

    public bool TryGetBlob(int index, [NotNullWhen(true)] out byte[]? value)
    {
        value = null;
        if ((uint)index >= (uint)Arguments.Count) return false;
        value = Arguments[index] as byte[];
        return value != null;
    }

    public bool TryGetLong(int index, out long value)
    {
        value = 0;
        if ((uint)index >= (uint)Arguments.Count) return false;
        switch (Arguments[index])
        {
            case long l: value = l; return true;
            case int i: value = i; return true;
            default: return false;
        }
    }

    public bool TryGetDouble(int index, out double value)
    {
        value = 0;
        if ((uint)index >= (uint)Arguments.Count) return false;
        switch (Arguments[index])
        {
            case double d: value = d; return true;
            case float f: value = f; return true;
            case int i: value = i; return true;
            case long l: value = l; return true;
            default: return false;
        }
    }

    public bool TryGetBool(int index, out bool value)
    {
        value = false;
        if ((uint)index >= (uint)Arguments.Count) return false;
        if (Arguments[index] is bool b) { value = b; return true; }
        return false;
    }

    public float GetFloat(int index) => TryGetFloat(index, out var v) ? v : throw ArgError(index, "float");
    public int GetInt(int index) => TryGetInt(index, out var v) ? v : throw ArgError(index, "int");
    public long GetLong(int index) => TryGetLong(index, out var v) ? v : throw ArgError(index, "long");
    public double GetDouble(int index) => TryGetDouble(index, out var v) ? v : throw ArgError(index, "double");
    public bool GetBool(int index) => TryGetBool(index, out var v) ? v : throw ArgError(index, "bool");
    public string GetString(int index) => TryGetString(index, out var v) ? v : throw ArgError(index, "string");
    public byte[] GetBlob(int index) => TryGetBlob(index, out var v) ? v : throw ArgError(index, "blob");

    private FormatException ArgError(int index, string expected) =>
        new($"OSC message '{Address}': argument {index} is missing or not convertible to {expected}.");

    /// <summary>Type tag string without the leading comma, e.g. "sffffffff".</summary>
    public string TypeTags
    {
        get
        {
            var chars = new char[Arguments.Count];
            for (int i = 0; i < chars.Length; i++) chars[i] = OscWriter.TagOf(Arguments[i]);
            return new string(chars);
        }
    }

    public override string ToString() => $"{Address} ,{TypeTags}";
}

/// <summary>An OSC bundle. Elements are <see cref="OscMessage"/> or nested <see cref="OscBundle"/>.</summary>
public sealed class OscBundle
{
    public ulong TimeTag { get; }
    public IReadOnlyList<object> Elements { get; }

    public OscBundle(ulong timeTag, IReadOnlyList<object> elements)
    {
        TimeTag = timeTag;
        Elements = elements ?? throw new ArgumentNullException(nameof(elements));
    }

    public OscBundle(IReadOnlyList<object> elements) : this(OscTimeTag.Immediate, elements) { }

    /// <summary>Enumerates all messages, flattening nested bundles.</summary>
    public IEnumerable<OscMessage> Flatten()
    {
        foreach (var e in Elements)
        {
            if (e is OscMessage m) yield return m;
            else if (e is OscBundle b)
                foreach (var inner in b.Flatten()) yield return inner;
        }
    }
}

/// <summary>Allocation-free argument value for the fast write path.</summary>
public readonly struct OscArg
{
    internal readonly char Tag;
    internal readonly long Bits;
    internal readonly object? Ref;

    private OscArg(char tag, long bits, object? reference) { Tag = tag; Bits = bits; Ref = reference; }

    public static OscArg Int(int v) => new('i', v, null);
    public static OscArg Float(float v) => new('f', BitConverter.SingleToInt32Bits(v), null);
    public static OscArg String(string v) => new('s', 0, v ?? throw new ArgumentNullException(nameof(v)));
    public static OscArg Blob(byte[] v) => new('b', 0, v ?? throw new ArgumentNullException(nameof(v)));
    public static OscArg Long(long v) => new('h', v, null);
    public static OscArg Double(double v) => new('d', BitConverter.DoubleToInt64Bits(v), null);
    public static OscArg Bool(bool v) => new(v ? 'T' : 'F', 0, null);
    public static OscArg Nil() => new('N', 0, null);

    public static implicit operator OscArg(int v) => Int(v);
    public static implicit operator OscArg(float v) => Float(v);
    public static implicit operator OscArg(string v) => String(v);
    public static implicit operator OscArg(long v) => Long(v);
    public static implicit operator OscArg(double v) => Double(v);
    public static implicit operator OscArg(bool v) => Bool(v);
    public static implicit operator OscArg(byte[] v) => Blob(v);

    /// <summary>True (and the value) when this argument is an OSC string; allocation-free.</summary>
    public bool TryGetString([NotNullWhen(true)] out string? value)
    {
        value = Tag == 's' ? (string?)Ref : null;
        return value != null;
    }

    /// <summary>The boxed CLR value (same mapping as <see cref="OscMessage.Arguments"/>; Nil = <see cref="OscNil.Value"/>).</summary>
    public object ToObject() => Tag switch
    {
        'i' => (int)Bits,
        'f' => BitConverter.Int32BitsToSingle((int)Bits),
        's' => (string)Ref!,
        'b' => (byte[])Ref!,
        'h' => Bits,
        'd' => BitConverter.Int64BitsToDouble(Bits),
        'T' => true,
        'F' => false,
        _ => OscNil.Value,
    };

    internal static OscArg FromObject(object o) => o switch
    {
        int i => Int(i),
        float f => Float(f),
        string s => String(s),
        byte[] b => Blob(b),
        long l => Long(l),
        double d => Double(d),
        bool bo => Bool(bo),
        OscNil => Nil(),
        null => Nil(),
        _ => throw new ArgumentException($"Unsupported OSC argument type {o.GetType()}."),
    };
}
