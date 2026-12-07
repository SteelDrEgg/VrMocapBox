using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class EndpointCatalogTests
{
    [Fact]
    public void CategoryFollowsTheSemanticType()
    {
        Assert.Equal(EndpointCategory.Face, EndpointCatalog.CategoryOf(FaceType.Instance));
        Assert.Equal(EndpointCategory.Motion, EndpointCatalog.CategoryOf(PoseType.Instance));
        Assert.Equal(EndpointCategory.Motion, EndpointCatalog.CategoryOf(TrackerType.Instance));
        var reg = RuntimeAdapters.CreateRegistry();
        Assert.Equal(EndpointCategory.Other, EndpointCatalog.CategoryOf(reg.Find("vmc", true)!.DataType));
    }

    [Fact]
    public void GroupListsEveryCategoryInOrderWithTheKindsOfOneSide()
    {
        var reg = RuntimeAdapters.CreateRegistry();
        var sources = EndpointCatalog.Group(reg.Factories, isSource: true);
        Assert.Equal([EndpointCategory.Face, EndpointCategory.Motion, EndpointCategory.Other], sources.Select(g => g.Category));
        Assert.All(sources.SelectMany(g => g.Kinds), f => Assert.True(f.IsSource));
        Assert.Contains("ifacialmocap", sources[0].Kinds.Select(f => f.Kind));
        Assert.Contains("vmc-pose", sources[1].Kinds.Select(f => f.Kind));
        Assert.Contains("steamvr", sources[1].Kinds.Select(f => f.Kind));
        Assert.Equal(["vmc"], sources[2].Kinds.Select(f => f.Kind));
        // every kind lands in exactly one category
        Assert.Equal(reg.Factories.Count(f => f.IsSource), sources.Sum(g => g.Kinds.Count));

        var outputs = EndpointCatalog.Group(reg.Factories, isSource: false);
        Assert.Contains("vmt", outputs[1].Kinds.Select(f => f.Kind));
        Assert.DoesNotContain("steamvr", outputs.SelectMany(g => g.Kinds).Select(f => f.Kind));
    }

    [Fact]
    public void EveryBuiltInKindHasADescription()
    {
        foreach (var f in RuntimeAdapters.CreateRegistry().Factories)
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Description), $"{f.Kind} ({(f.IsSource ? "in" : "out")})");
            Assert.DoesNotContain(".description", f.Description); // a missing locale key comes back as the key
        }
    }
}
