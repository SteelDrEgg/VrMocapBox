using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class VmtOutputServiceTests : IDisposable
{
    private sealed class NullProvider : IRoomMatrixProvider
    {
        public RoomMatrixResult Poll() => RoomMatrixResult.Failure("none");
    }

    private readonly EngineHost _host;
    private readonly VmtOutputService _vmtService;
    private readonly FakeSource<TrackerFrame> _a, _b;
    private readonly FakeSource<PoseFrame> _pose;
    private readonly VmtOutput _vmt;

    public VmtOutputServiceTests()
    {
        var services = new RuntimeServices(() => new VmbDriverService(new VmbDriverServiceOptions
        {
            FeedbackPort = 0, TickInterval = Timeout.InfiniteTimeSpan, MatrixProvider = new NullProvider(),
        }));
        _host = new EngineHost(services, ownsServices: true);
        _vmtService = new VmtOutputService(_host);
        _a = Fakes.Tracker("trk-a", "Quest");
        Fakes.SetTracker(_a, "TRK-A", DeviceClass.Tracker, "Waist");
        Fakes.SetTracker(_a, "TRK-B");
        _b = Fakes.Tracker("trk-b", "Index");
        Fakes.SetTracker(_b, "CTRL", DeviceClass.Controller, "Left");
        _pose = Fakes.Pose("pose-a", "Body", "Hips");
        _host.Engine.AddSource(_a);
        _host.Engine.AddSource(_b);
        _host.Engine.AddSource(_pose);
        _vmt = (VmtOutput)_host.AddOutput("vmt", "SteamVR", Fakes.J("{}"));
    }

    public void Dispose() => _host.Dispose();

    private string? RowPath(int index) => _vmt.Trackers.First(t => t.Index == index).Path;

    /// <summary>Routes a device so the VMT output creates a row for it, and returns that row's index.</summary>
    private int RouteDevice(ISource s, string serial)
    {
        _host.Engine.Routes.Apply(_vmt.Id, s.Id, [new EntryKey(serial)], ConflictResolution.ReplaceAll);
        return _vmt.Trackers.Single(t => t.Path == serial).Index;
    }

    [Fact]
    public void OptionListHasUnassignedFirstThenTrackersOfTrackerSourcesOnly()
    {
        var opts = _vmtService.GetDeviceOptions(_vmt);
        Assert.Equal(new VmtDeviceOptionInfo(null, null, VmtUiLogic.UnassignedDeviceText), opts[0]);
        Assert.Equal(4, opts.Count); // the pose source does not take part
        // sources in engine order, trackers sorted by serial; the label comes from the entry info
        Assert.Equal(["TRK-A - Waist [Tracker] (Quest)", "TRK-B [Tracker] (Quest)", "CTRL - Left [Controller] (Index)"], opts.Skip(1).Select(o => o.Text));
        Assert.Contains(opts, o => o.SourceId == _b.Id && o.Serial == "CTRL");
        Assert.DoesNotContain(opts, o => o.SourceId == _pose.Id);
    }

    [Fact]
    public void AssignDeviceToARowRoutesAndFillsTheRow()
    {
        int first = RouteDevice(_a, "TRK-A");
        _vmtService.AssignDevice(_vmt, first, _b.Id, "CTRL");
        Assert.Equal(_b.Id, _host.Engine.Routes.GetSource(_vmt.Id, new EntryKey("CTRL")));
        Assert.Equal("CTRL", RowPath(first));
    }

    [Fact]
    public void UnassignRemovesTheRouteAndEmptiesTheRow()
    {
        int idx = RouteDevice(_a, "TRK-A");
        Assert.Equal("TRK-A", RowPath(idx));
        _vmtService.AssignDevice(_vmt, idx, null, null);
        Assert.Null(_host.Engine.Routes.GetSource(_vmt.Id, new EntryKey("TRK-A")));
        Assert.Null(_vmt.Trackers.FirstOrDefault(t => t.Index == idx)?.Path);
    }

    [Fact]
    public void SnapshotListsRowsWithTheCurrentDevice()
    {
        int idx = RouteDevice(_a, "TRK-A");
        var snap = _vmtService.GetSnapshot(_vmt);
        var row = snap.Rows.Single(r => r.Tracker.Index == idx);
        Assert.Equal(new VmtDeviceOptionInfo(_a.Id, "TRK-A", "TRK-A - Waist [Tracker] (Quest)"), row.Current);
        Assert.Contains(row.Options, o => o.SourceId == _b.Id && o.Serial == "CTRL");
        Assert.Contains(idx, row.AvailableIndices);
    }

    [Fact]
    public void SnapshotAddsTheCurrentDeviceWhenItIsNotSelectable()
    {
        int idx = RouteDevice(_a, "TRK-A");
        // a routed device the source does not have (any more): shows the serial and the source name
        _host.Engine.Routes.Apply(_vmt.Id, _a.Id, [new EntryKey("TRK-X")], ConflictResolution.ReplaceAll);
        var rows = _vmtService.GetSnapshot(_vmt).Rows;
        var x = rows.Single(r => r.Tracker.Path == "TRK-X");
        Assert.Equal("TRK-X (Quest)", x.Current.Text);
        Assert.Contains(x.Current, x.Options);
        Assert.Equal(x.Options.Count, x.Options.Distinct().Count());
        Assert.NotNull(rows.FirstOrDefault(r => r.Tracker.Index == idx));
    }
}
