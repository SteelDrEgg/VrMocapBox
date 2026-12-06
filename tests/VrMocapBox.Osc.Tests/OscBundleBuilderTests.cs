using VrMocapBox.Osc;

namespace VrMocapBox.Osc.Tests;

public class OscBundleBuilderTests
{
    private static readonly OscArg[] BoneArgs = { "LeftUpperArm", 0.1f, 0.2f, 0.3f, 0f, 0f, 0f, 1f };

    [Fact]
    public void SixtyBoneMessages_SplitWithinLimit_AllDelivered()
    {
        var b = new OscBundleBuilder();
        for (int i = 0; i < 60; i++) b.AddMessage("/VMC/Ext/Bone/Pos", BoneArgs);
        var dgs = b.Flush();
        Assert.True(dgs.Count > 1);
        int total = 0;
        foreach (var d in dgs)
        {
            Assert.True(d.Length <= 1400);
            Assert.True(OscParser.Parse(d.Span, m => { total++; Assert.Equal("/VMC/Ext/Bone/Pos", m.Address); Assert.Equal(8, m.Arguments.Count); }));
        }
        Assert.Equal(60, total);
    }

    [Fact]
    public void ObjectAndFastPath_ProduceSameBytes()
    {
        var b1 = new OscBundleBuilder(); var b2 = new OscBundleBuilder();
        b1.Add(new OscMessage("/VMC/Ext/Bone/Pos", "LeftUpperArm", 0.1f, 0.2f, 0.3f, 0f, 0f, 0f, 1f));
        b2.AddMessage("/VMC/Ext/Bone/Pos", BoneArgs);
        Assert.Equal(b1.Flush()[0].ToArray(), b2.Flush()[0].ToArray());
    }

    [Fact]
    public void SmallBatch_SingleBundle_AndReuse()
    {
        var b = new OscBundleBuilder();
        b.AddMessage("/VMC/Ext/OK", new OscArg[] { 1 });
        b.AddMessage("/VMC/Ext/T", new OscArg[] { 0.5f });
        var d = b.Flush();
        Assert.Single(d);
        Assert.True(OscParser.TryParse(d[0].Span, out var o));
        Assert.IsType<OscBundle>(o);
        // reuse after flush
        b.AddMessage("/x", ReadOnlySpan<OscArg>.Empty);
        Assert.Single(b.Flush());
        Assert.Empty(new OscBundleBuilder().Flush());
    }

    [Fact]
    public void OversizeSingleMessage_SentAloneAsBareMessage_OrderPreserved()
    {
        var b = new OscBundleBuilder(1400);
        b.Add(new OscMessage("/before", 1));
        b.Add(new OscMessage("/big", new byte[3000]));
        b.Add(new OscMessage("/after", 2));
        var d = b.Flush();
        Assert.Equal(3, d.Count);
        Assert.IsType<OscBundle>(Parse(d[0]));
        var big = Assert.IsType<OscMessage>(Parse(d[1]));
        Assert.Equal(3000, big.GetBlob(0).Length);
        Assert.IsType<OscBundle>(Parse(d[2]));
    }

    private static object? Parse(ReadOnlyMemory<byte> m) { Assert.True(OscParser.TryParse(m.Span, out var o)); return o; }
}
