using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class RoutingServiceTests : IDisposable
{
    private readonly EngineHost _host = new(new RuntimeServices(), ownsServices: true);
    private readonly RoutingService _routing;
    private readonly FakeSource<PoseFrame> _a, _b;
    private readonly FakeSource<TrackerFrame> _trackers;
    private readonly IOutput _out;

    public RoutingServiceTests()
    {
        _routing = new RoutingService(_host);
        _a = Fakes.Pose("pose-a", "Quest", "Root", "Hips", "Spine", "Chest");
        _b = Fakes.Pose("pose-b", "Glove", "Root", "Hips", "Spine", "Chest");
        _trackers = Fakes.Tracker("trk", "Trackers", "TRK-A");
        _host.Engine.AddSource(_a);
        _host.Engine.AddSource(_b);
        _host.Engine.AddSource(_trackers);
        _out = _host.AddOutput("vmc-pose", "Warudo", Fakes.J("{}"));
    }

    public void Dispose() => _host.Dispose();

    private static EntryKey[] Bones(params string[] names) => Fakes.Poses(names);

    private static EntryKey Key(string name) => Fakes.Key(name);

    [Fact]
    public void ApplyWithoutConflictRoutesImmediately()
    {
        var r = _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        Assert.True(r.Applied);
        Assert.Empty(r.Conflicts);
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, Key("Hips")));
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
        Assert.Equal(Key("Spine"), c.Entry);
        Assert.Equal(_a.Id, c.ExistingSourceId);
        Assert.Equal(_b.Id, c.NewSourceId);
        Assert.Null(_routing.GetRoutedSource(_out.Id, Key("Chest")));
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, Key("Spine")));
    }

    [Fact]
    public void ResolveReplaceAllTakesOverConflictsAndAddsTheRest()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        _routing.Resolve(_b.Id, _out.Id, Bones("Spine", "Chest"), ConflictResolution.ReplaceAll);
        Assert.Equal(_a.Id, _routing.GetRoutedSource(_out.Id, Key("Hips")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, Key("Spine")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, Key("Chest")));
    }

    [Fact]
    public void RemoveFromSourceLeavesRoutesOfOtherSources()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.Apply(_b.Id, _out.Id, Bones("Spine"));
        _routing.RemoveFromSource(_a.Id, _out.Id, Bones("Hips", "Spine"));
        Assert.Null(_routing.GetRoutedSource(_out.Id, Key("Hips")));
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, Key("Spine")));
        _routing.Remove(_out.Id, Key("Spine"));
        Assert.Empty(_host.Engine.Routes.GetRoutesForOutput(_out.Id));
    }

    [Fact]
    public void ChangeSourceReplacesWithoutAsking()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.ChangeSource(_out.Id, Key("Hips"), _b.Id);
        Assert.Equal(_b.Id, _routing.GetRoutedSource(_out.Id, Key("Hips")));
    }

    // ---- types ----

    [Fact]
    public void RoutesBetweenDifferentTypesAreRefused()
    {
        Assert.True(_routing.CanRoute(_a.Id, _out.Id));
        Assert.False(_routing.CanRoute(_trackers.Id, _out.Id));
        var ex = Assert.Throws<ArgumentException>(() => _routing.Apply(_trackers.Id, _out.Id, [new EntryKey("TRK-A")]));
        Assert.Contains("Trackers", ex.Message);
        Assert.Throws<ArgumentException>(() => _routing.ChangeSource(_out.Id, Key("Hips"), _trackers.Id));
        Assert.Throws<ArgumentException>(() => _routing.Resolve(_trackers.Id, _out.Id, [new EntryKey("TRK-A")], ConflictResolution.ReplaceAll));
        Assert.Empty(_host.Engine.Routes.GetRoutesForOutput(_out.Id));
    }

    [Fact]
    public void RoutableOutputsAndSourcesAreOfTheSameType()
    {
        var trackerOut = _host.AddOutput("vmc-tracker", "Trackers out", Fakes.J("{}"));
        Assert.Equal([_out.Id], _routing.RoutableOutputs(_a).Select(o => o.Id));
        Assert.Equal([trackerOut.Id], _routing.RoutableOutputs(_trackers).Select(o => o.Id));
        Assert.Equal([_a.Id, _b.Id], _routing.RoutableSources(_out).Select(s => s.Id));
        Assert.Equal([_trackers.Id], _routing.RoutableSources(trackerOut).Select(s => s.Id));
    }

    [Fact]
    public void CellInfoCountsRoutedAndForeignEntries()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.Apply(_b.Id, _out.Id, Bones("Spine"));
        var entries = Bones("Hips", "Spine", "Chest");
        var cell = _routing.GetCell(_a.Id, _out, entries);
        Assert.Equal(3, cell.Total);
        Assert.Equal(1, cell.Routed);
        Assert.Equal(1, cell.OtherCount);
        Assert.Equal("Glove", cell.OtherSourceName);
        Assert.Null(cell.State);
        Assert.True(cell.Enabled);
        Assert.False(_routing.GetCell(_a.Id, _out, Bones("Chest")).State);
        Assert.True(_routing.GetCell(_a.Id, _out, Bones("Hips")).State);
    }

    [Fact]
    public void CellInfoIsDisabledForOutputsOfAnotherType()
    {
        var cell = _routing.GetCell(_trackers.Id, _out, [new EntryKey("TRK-A")]);
        Assert.False(cell.Enabled);
        Assert.False(cell.State);
        Assert.Equal(0, cell.Total);
    }

    [Fact]
    public void OutputRoutesAreOrderedAndOfferChoices()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Chest", "Root", "Hips"));
        var routes = _routing.GetOutputRoutes(_out.Id);
        Assert.Equal(["Root", "Hips", "Chest"], routes.Select(r => r.Label));
        var hips = routes[1];
        Assert.Empty(hips.GroupPath);
        Assert.Equal(["Quest", "Glove"], hips.Choices.Select(c => c.Name));
        Assert.Equal(_a.Id, hips.Current.Id);
        Assert.False(hips.Missing);
    }

    [Fact]
    public void ChoicesOnlyListSourcesThatHaveTheEntry()
    {
        Fakes.SetPose(_a, "Neck");
        _routing.Apply(_a.Id, _out.Id, Bones("Neck"));
        var neck = Assert.Single(_routing.GetOutputRoutes(_out.Id));
        Assert.Equal(["Quest"], neck.Choices.Select(c => c.Name)); // Glove has no Neck
    }

    [Fact]
    public void TrackerRoutesAreLabelledWithTheDeviceInfo()
    {
        var trackerOut = _host.AddOutput("vmc-tracker", "Trackers out", Fakes.J("{}"));
        Fakes.SetTracker(_trackers, "TRK-B", DeviceClass.Controller, "Left hand");
        _routing.Apply(_trackers.Id, trackerOut.Id, [new EntryKey("TRK-B")]);
        var r = Assert.Single(_routing.GetOutputRoutes(trackerOut.Id));
        Assert.Equal("TRK-B - Left hand [Controller]", r.Label);
    }

    [Fact]
    public void MissingSourceOrEntryIsShownAsSuch()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Hips"));
        _routing.Apply(_b.Id, _out.Id, Bones("Spine"));
        _host.RemoveSource(_b.Id); // drops its routes
        Assert.Single(_routing.GetOutputRoutes(_out.Id));
        // a routed entry that the source does not have (yet)
        _host.Engine.Routes.Apply(_out.Id, _a.Id, Bones("Neck"), ConflictResolution.ReplaceAll);
        var neck = _routing.GetOutputRoutes(_out.Id).Single(r => r.Entry == Key("Neck"));
        Assert.True(neck.Missing);
        Assert.Equal(L("runtime.routing.choice_no_entry", "Quest"), neck.Current.Name);
        Assert.Equal(neck.Current, neck.Choices[0]);
    }

    [Fact]
    public void RootHipsMismatchGetsTheWarningOnPoseOutputsOnly()
    {
        _routing.Apply(_a.Id, _out.Id, Bones("Root"));
        _routing.Apply(_b.Id, _out.Id, Bones("Hips"));
        var w = Assert.Single(_routing.GetWarnings(_out.Id));
        Assert.Contains("Quest", w);
        Assert.Contains("Glove", w);
        Assert.Equal("Quest", _routing.SourceName(_a.Id));
        Assert.Equal("gone", _routing.SourceName("gone"));
        _routing.Resolve(_b.Id, _out.Id, Bones("Root"), ConflictResolution.ReplaceAll);
        Assert.Empty(_routing.GetWarnings(_out.Id));
        var trackerOut = _host.AddOutput("vmc-tracker", "Trackers out", Fakes.J("{}"));
        Assert.Empty(_routing.GetWarnings(trackerOut.Id));
    }

    [Fact]
    public void CountOutputsFedByCountsDistinctOutputs()
    {
        var o2 = _host.AddOutput("vmc-pose", "second", Fakes.J("{}"));
        Assert.Equal(0, _routing.CountOutputsFedBy(_a.Id));
        _routing.Apply(_a.Id, _out.Id, Bones("Hips", "Spine"));
        Assert.Equal(1, _routing.CountOutputsFedBy(_a.Id));
        _routing.Apply(_a.Id, o2.Id, Bones("Hips"));
        Assert.Equal(2, _routing.CountOutputsFedBy(_a.Id));
        Assert.Equal(0, _routing.CountOutputsFedBy(_b.Id));
    }

    [Fact]
    public void EntriesTheOutputDoesNotAcceptAreNeverRouted()
    {
        var face = new FakeSource<FaceFrame>("face", "Phone", FaceType.Instance, "fake-face");
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        face.Store.Working.Set(FaceKey.JawOpen, 0.5f, now);
        face.Store.Working.SetHead(RigidTransform.Identity, now);
        face.Store.Publish();
        _host.Engine.AddSource(face);
        var vmcFace = _host.AddOutput("vmc-face", "Warudo", Fakes.J("{}"));
        EntryKey jaw = new(nameof(FaceKey.JawOpen), (int)FaceKey.JawOpen), head = FaceType.HeadKey;

        // the head cell is disabled, a group containing it counts only the rest
        Assert.False(_routing.GetCell(face.Id, vmcFace, [head]).Enabled);
        Assert.Equal(1, _routing.GetCell(face.Id, vmcFace, [jaw, head]).Total);

        // routing the whole face skips the head; Resolve and ChangeSource do too
        Assert.True(_routing.Apply(face.Id, vmcFace.Id, [jaw, head]).Applied);
        _routing.Resolve(face.Id, vmcFace.Id, [head], ConflictResolution.ReplaceAll);
        _routing.ChangeSource(vmcFace.Id, head, face.Id);
        Assert.Equal(face.Id, _routing.GetRoutedSource(vmcFace.Id, jaw));
        Assert.Null(_routing.GetRoutedSource(vmcFace.Id, head));
        Assert.Equal(1, _routing.GetCell(face.Id, vmcFace, [jaw, head]).Routed);
        Assert.True(_routing.GetCell(face.Id, vmcFace, [jaw, head]).State);
    }

    private static string L(string key, params object[] args) => Loc.F(key, args);
}
