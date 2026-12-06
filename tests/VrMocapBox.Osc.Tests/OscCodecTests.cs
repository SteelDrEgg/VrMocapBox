using VrMocapBox.Osc;

namespace VrMocapBox.Osc.Tests;

public class OscCodecTests
{
    private static OscMessage RoundTrip(OscMessage m)
    {
        var bytes = OscWriter.ToBytes(m);
        Assert.Equal(0, bytes.Length % 4);
        Assert.Equal(bytes.Length, OscWriter.GetSize(m));
        Assert.True(OscParser.TryParse(bytes, out var o));
        return Assert.IsType<OscMessage>(o);
    }

    [Fact]
    public void SpecExample_OscillatorFrequency()
    {
        var expected = new byte[]
        {
            0x2f,0x6f,0x73,0x63,0x69,0x6c,0x6c,0x61,0x74,0x6f,0x72,0x2f,0x34,0x2f,0x66,0x72,
            0x65,0x71,0x75,0x65,0x6e,0x63,0x79,0x00,
            0x2c,0x66,0x00,0x00,
            0x43,0xdc,0x00,0x00,
        };
        var bytes = OscWriter.ToBytes(new OscMessage("/oscillator/4/frequency", 440.0f));
        Assert.Equal(expected, bytes);
        Assert.True(OscParser.TryParse(expected, out var o));
        var m = (OscMessage)o!;
        Assert.Equal("/oscillator/4/frequency", m.Address);
        Assert.Equal(440.0f, m.GetFloat(0));
    }

    [Fact]
    public void RoundTrip_AllTypes()
    {
        var blob = new byte[] { 1, 2, 3, 4, 5 };
        var m = RoundTrip(new OscMessage("/all", 42, 1.5f, "héllo", blob, 1L << 40, 2.25, true, false, OscNil.Value));
        Assert.Equal("ifsbhdTFN", m.TypeTags);
        Assert.Equal(42, m.Arguments[0]);
        Assert.Equal(1.5f, m.Arguments[1]);
        Assert.Equal("héllo", m.Arguments[2]);
        Assert.Equal(blob, (byte[])m.Arguments[3]);
        Assert.Equal(1L << 40, m.Arguments[4]);
        Assert.Equal(2.25, m.Arguments[5]);
        Assert.Equal(true, m.Arguments[6]);
        Assert.Equal(false, m.Arguments[7]);
        Assert.Same(OscNil.Value, m.Arguments[8]);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(7)] [InlineData(8)]
    public void BlobAndStringPadding(int n)
    {
        var blob = Enumerable.Range(0, n).Select(i => (byte)(i + 1)).ToArray();
        var str = new string('x', n);
        var m = RoundTrip(new OscMessage("/p", blob, str, 7));
        Assert.Equal(blob, m.GetBlob(0));
        Assert.Equal(str, m.GetString(1));
        Assert.Equal(7, m.GetInt(2));
    }

    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(8)] [InlineData(9)]
    public void AddressLengthPadding(int len)
    {
        var addr = "/" + new string('a', len - 1);
        var bytes = OscWriter.ToBytes(new OscMessage(addr));
        Assert.Equal(0, bytes.Length % 4);
        Assert.True(OscParser.TryParse(bytes, out var o));
        Assert.Equal(addr, ((OscMessage)o!).Address);
    }

    [Fact]
    public void NoArguments_RoundTrip()
    {
        var m = RoundTrip(new OscMessage("/VMC/Ext/OK"));
        Assert.Empty(m.Arguments);
    }

    [Fact]
    public void Leniency_Accessors()
    {
        var m = new OscMessage("/x", 3, 2.5, 7L, "s");
        Assert.Equal(3f, m.GetFloat(0));
        Assert.Equal(2.5f, m.GetFloat(1));
        Assert.Equal(7f, m.GetFloat(2));
        Assert.False(m.TryGetFloat(3, out _));
        Assert.False(m.TryGetFloat(9, out _));
        Assert.Throws<FormatException>(() => m.GetString(0));
    }

    [Fact]
    public void FastPath_MatchesObjectPath()
    {
        var a = OscWriter.ToBytes(new OscMessage("/VMC/Ext/Bone/Pos", "Hips", 0f, 1f, 2f, 0f, 0f, 0f, 1f));
        var buf = new byte[256];
        var args = new OscArg[] { "Hips", 0f, 1f, 2f, 0f, 0f, 0f, 1f };
        int n = OscWriter.Write("/VMC/Ext/Bone/Pos", args, buf);
        Assert.Equal(a, buf.AsSpan(0, n).ToArray());
        Assert.False(OscWriter.TryWrite("/VMC/Ext/Bone/Pos", args, new byte[10], out _));
    }

    [Fact]
    public void NestedBundles_Flatten_AndStructure()
    {
        var inner = new OscBundle(5UL, new object[] { new OscMessage("/c", 3) });
        var outer = new OscBundle(new object[] { new OscMessage("/a", 1), inner, new OscMessage("/b", 2) });
        var bytes = OscWriter.ToBytes(outer);
        Assert.Equal(OscWriter.GetSize(outer), bytes.Length);

        var got = new List<string>();
        Assert.True(OscParser.Parse(bytes, m => got.Add(m.Address)));
        Assert.Equal(new[] { "/a", "/c", "/b" }, got);

        Assert.True(OscParser.TryParse(bytes, out var o));
        var b = Assert.IsType<OscBundle>(o);
        Assert.Equal(OscTimeTag.Immediate, b.TimeTag);
        Assert.Equal(3, b.Elements.Count);
        Assert.Equal(5UL, ((OscBundle)b.Elements[1]).TimeTag);
        Assert.Equal(3, b.Flatten().Count());
    }

    [Fact]
    public void Malformed_NeverThrows()
    {
        var good = OscWriter.ToBytes(new OscMessage("/abc", 1, "str", 2.0f));
        var bundle = OscWriter.ToBytes(new OscBundle(new object[] { new OscMessage("/a", 1), new OscMessage("/b", "zz") }));
        var cases = new List<byte[]> { Array.Empty<byte>(), new byte[] { 0x2f }, new byte[4], "hello world!"u8.ToArray() };
        for (int len = 0; len < good.Length; len++) cases.Add(good.AsSpan(0, len).ToArray());
        for (int len = 0; len < bundle.Length; len++) cases.Add(bundle.AsSpan(0, len).ToArray());

        // bad type tag
        var badTag = (byte[])good.Clone(); badTag[8] = (byte)',';
        badTag[9] = (byte)'Z'; cases.Add(badTag);
        // unterminated string / no padding
        cases.Add("/abc"u8.ToArray());
        cases.Add(new byte[] { 0x2f, 0x61, 0x62, 0x63, 0x2c, 0x69, 0x00, 0x00 }); // missing int payload
        // bundle with huge / negative / unaligned element size
        foreach (int sz in new[] { int.MaxValue, -1, 0, 3, 1000 })
        {
            var b = (byte[])bundle.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), sz);
            cases.Add(b);
        }
        // blob with huge length
        var blob = OscWriter.ToBytes(new OscMessage("/b", new byte[] { 1, 2, 3, 4 }));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(blob.AsSpan(blob.Length - 8), int.MaxValue);
        cases.Add(blob);
        // trailing garbage
        cases.Add(good.Concat(new byte[4]).ToArray());
        // deeply nested bundle
        var deep = OscWriter.ToBytes(new OscMessage("/x"));
        for (int i = 0; i < 40; i++) deep = Wrap(deep);
        cases.Add(deep);

        foreach (var c in cases)
        {
            var ex = Record.Exception(() => { OscParser.Parse(c, _ => { }); OscParser.TryParse(c, out _); });
            Assert.Null(ex);
        }
        Assert.False(OscParser.Parse(Array.Empty<byte>(), _ => { }));
        Assert.False(OscParser.Parse(good.AsSpan(0, good.Length - 4), _ => { }));
        Assert.False(OscParser.Parse(badTag, _ => { }));
        Assert.False(OscParser.Parse(deep, _ => { }));
        Assert.False(OscParser.Parse("/abc"u8, _ => { }));
        Assert.False(OscParser.Parse(good.Concat(new byte[4]).ToArray(), _ => { }));
    }

    private static byte[] Wrap(byte[] inner)
    {
        var res = new byte[16 + 4 + inner.Length];
        "#bundle"u8.CopyTo(res);
        res[15] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(res.AsSpan(16), inner.Length);
        inner.CopyTo(res, 20);
        return res;
    }

    [Fact]
    public void RandomGarbage_NeverThrows()
    {
        var rnd = new Random(1234);
        var good = OscWriter.ToBytes(new OscBundle(new object[] { new OscMessage("/a", 1, "x", new byte[3]) }));
        for (int i = 0; i < 5000; i++)
        {
            var b = (byte[])good.Clone();
            for (int k = 0; k < 3; k++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
            var ex = Record.Exception(() => OscParser.Parse(b, _ => { }));
            Assert.Null(ex);
        }
    }
}
