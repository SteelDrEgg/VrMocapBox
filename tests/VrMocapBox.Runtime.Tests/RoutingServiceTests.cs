using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class RoutingServiceTests : IDisposable
{
    private readonly EngineHost _host = new(new RuntimeServices(), ownsServices: true);
    private readonly RoutingService _routing;
    private readonly ISource _a, _b;
    private readonly IOutput _out;

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public RoutingServiceTests()
    {
        _routing = new RoutingService(_host);
        _a = _host.AddSource("vmc", "Quest", J("""{"port":0}"""));
        _b = _host.AddSource("vmc", "Glove", J("""{"port":0}"""));
        _out = _host.AddOutput("vmc", "Warudo", J("""{"host":"127.0.0.1","port":39539}"""));
        foreach (var s in new[] { _a, _b })
        {
            s.Store.Declare(new ChannelDescriptor(ChannelPath.Root, ChannelType.TrackedPose));
            foreach (var bone in new[] { "Hips", "Spine", "Chest" })
                s.Store.Declare(new ChannelDescriptor(ChannelPath.Body(bone), ChannelType.BoneLocal));
        }
    }

    public void Dispose() => _host.Dispose();

    private static ChannelPath[] Bones(params string[] names) => names.Select(ChannelPath.Body).ToArray();

    [Fact]
    public void ApplyWithoutConflictRoutesImmediately()
    {
        var r = _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        Assert.True(r.Applied);
        Assert.Empty(r.Conflicts);
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Hips")));
        Assert.Equal(2, _host.Engine.Routes.GetRoutesForOutput(_out.Id).Count);
        // re-applying the same source is not a conflict
        Assert.True(_routing.Apply(_a.Id, _out.Id, Bones("Hips")).Applied);
    }

    [Fact]
    public void ApplyWithConflictChangesNothingAndReportsThem()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        var r = _routing.Apply(_b.Id, _out.Id, Bones("Spine", "Chest"));
        Assert.False(r.Applied);
        var c = Assert.Single(r.Conflicts);
        Assert.Equal(ChannelPath.Body("Spine"), c.Path);
        Assert.Equal(_a.Id, c.ExistingSourceId);
        Assert.Equal(_b.Id, c.NewSourceId);
        Assert.Null(_routing.GetRoutedSource(_out.Id, ChannelPath.Body("Chest")));
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Spine")));
    }

    [Fact]
    public void ResolveReplaceAllTakesOverConflictsAndAddsTheRest()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        var paths = Bones("Spine", "Chest");
        _routing.Resolve(_b.Id, _out.Id, paths, ConflictResolution.ReplaceAll);
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Hips")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Spine")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Chest")));
    }

    [Fact]
    public void ResolveSkipAllKeepsExistingButAddsFreeChannels()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        _routing.Resolve(_b.Id, _out.Id, Bones("Spine", "Chest"), ConflictResolution.SkipAll);
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Spine")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Chest")));
    }

    [Fact]
    public void ResolveManualReplacesOnlyTheChosenChannels()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        var replace = new HashSet<ChannelPath> { ChannelPath.Body("Spine") };
        _routing.Resolve(_b.Id, _out.Id, Bones("Hips", "Spine", "Chest"), ConflictResolution.Manual, replace);
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Hips")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Spine")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Chest")));
    }

    [Fact]
    public void RemoveFromSourceLeavesRoutesOfOtherSources()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.Apply(_b.Id, _out.Id, Bones("Spine"));
        _routing.RemoveFromSource(_a.Id, _out.Id, Bones("Hips", "Spine"));
        Assert.Null(_routing.GetRoutedSource(_out.Id, ChannelPath.Body("Hips")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Spine")));
        _routing.Remove(_out.Id, ChannelPath.Body("Spine"));
        Assert.Empty(_host.Engine.Routes.GetRoutesForOutput(_out.Id));
    }

    [Fact]
    public void ChangeSourceReplacesWithoutAsking()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.ChangeSource(_out.Id, ChannelPath.Body("Hips"), _b.Id);
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, ChannelPath.Body("Hips")));
    }

    [Fact]
    public void FilterAcceptedDropsTypesTheOutputDoesNotTake()
    {
        _a.Store.Declare(new ChannelDescriptor(ChannelPath.Device("X"), ChannelType.TrackedPose, new ChannelMetadata("Tracker", "X", DeviceClass.Tracker)));
        var vmt = _host.AddOutput("vmt", "vmt", J("""{}"""));
        var all = _a.Store.Channels;
        Assert.Equal(all.Count, _routing.FilterAccepted(_out, all).Count); // VMC takes everything
        var accepted = _routing.FilterAccepted(vmt, all); // VMT takes tracked poses only: no bones
        Assert.Equal([ChannelPath.Root, ChannelPath.Device("X")], accepted);
    }

    [Fact]
    public void CellInfoCountsRoutedAndForeignChannels()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.Apply(_b.Id, _out.Id, Bones("Spine"));
        var chans = _a.Store.Channels.Where(c => c.Path.IsBody).ToList(); // Hips, Spine, Chest
        var cell = _routing.GetCell(_a.Id, _out, chans);
        Assert.Equal(3, cell.Total);
        Assert.Equal(1, cell.Routed);
        Assert.Equal(1, cell.OtherCount);
        Assert.Equal("Glove", cell.OtherSourceName);
        Assert.Null(cell.State);
        Assert.True(cell.Enabled);
        var none = _routing.GetCell(_a.Id, _out, chans.Where(c => c.Path.Leaf == "Chest"));
        Assert.False(none.State);
        var all = _routing.GetCell(_a.Id, _out, chans.Where(c => c.Path.Leaf == "Hips"));
        Assert.True(all.State);
    }

    [Fact]
    public void OutputRoutesAreOrderedAndOfferChoices()
    {
        _routing.Apply(_a.Id, _out.Id, [ChannelPath.Body("Chest"), ChannelPath.Root, ChannelPath.Body("Hips")]);
        var routes = _routing.GetOutputRoutes(_out.Id);
        Assert.Equal(["Root", "Hips", "Chest"], routes.Select(r => r.Label));
        var hips = routes[1];
        Assert.Equal(["Body"], hips.GroupPath);
        Assert.Equal(["Quest", "Glove"], hips.Choices.Select(c => c.Name));
        Assert.Equal(_a.Id, hips.Current.Id);
        Assert.False(hips.Missing);
    }

    [Fact]
    public void MissingSourceOrChannelIsShownAsSuch()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.Apply(_b.Id, _out.Id, Bones("Spine"));
        _host.RemoveSource(_b.Id); // drops its routes
        Assert.Single(_routing.GetOutputRoutes(_out.Id));
        // a routed channel that the source does not declare (any more): Missing with a Chinese hint
        _host.Engine.Routes.Apply(_out.Id, _a.Id, [ChannelPath.Body("Neck")], ConflictResolution.ReplaceAll);
        var neck = _routing.GetOutputRoutes(_out.Id).Single(r => r.Path == ChannelPath.Body("Neck"));
        Assert.True(neck.Missing);
        Assert.Equal("Quest（尚无此通道）", neck.Current.Name);
        Assert.Equal(neck.Current, neck.Choices[0]);
    }

    [Fact]
    public void RootHipsMismatchGetsTheChineseWarning()
    {
        _routing.Apply(_a.Id, _out.Id, [ChannelPath.Root]);
        _routing.Apply(_b.Id, _out.Id, Bones("Hips"));
        var w = Assert.Single(_routing.GetWarnings(_out.Id));
        Assert.Contains("Root 来自「Quest」，但 Body/Hips 来自「Glove」", w);
        Assert.Equal("Quest", _routing.SourceName(_a.Id));
        Assert.Equal("gone", _routing.SourceName("gone"));
    }
}
