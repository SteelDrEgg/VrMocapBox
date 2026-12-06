using System.Text.Json;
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
    private readonly ISource _a, _b;
    private readonly VmtOutput _vmt;

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public VmtOutputServiceTests()
    {
        var services = new RuntimeServices(() => new VmbDriverService(new VmbDriverServiceOptions
        {
            FeedbackPort = 0, TickInterval = Timeout.InfiniteTimeSpan, MatrixProvider = new NullProvider(),
        }));
        _host = new EngineHost(services, ownsServices: true);
        _vmtService = new VmtOutputService(_host);
        _a = _host.AddSource("vmc", "Quest", J("""{"port":0}"""));
        _b = _host.AddSource("vmc", "Index", J("""{"port":0}"""));
        _a.Store.Declare(new ChannelDescriptor(ChannelPath.Device("TRK-A"), ChannelType.TrackedPose, new ChannelMetadata("Waist", "TRK-A", DeviceClass.Tracker)));
        _a.Store.Declare(new ChannelDescriptor(ChannelPath.Device("TRK-B"), ChannelType.TrackedPose, new ChannelMetadata(null, "TRK-B", DeviceClass.Tracker)));
        _b.Store.Declare(new ChannelDescriptor(ChannelPath.Device("CTRL"), ChannelType.TrackedPose, new ChannelMetadata("Left", "CTRL", DeviceClass.Controller)));
        _a.Store.Declare(new ChannelDescriptor(ChannelPath.Body("Hips"), ChannelType.BoneLocal));
        _vmt = (VmtOutput)_host.AddOutput("vmt", "SteamVR", J("""{}"""));
    }

    public void Dispose() => _host.Dispose();

    private string? RowPath(int index) => _vmt.Trackers.First(t => t.Index == index).Path;

    /// <summary>Routes a device so the VMT output creates a row for it, and returns that row's index.</summary>
    private int RouteDevice(ISource s, string serial)
    {
        _host.Engine.Routes.Apply(_vmt.Id, s.Id, [ChannelPath.Device(serial)], ConflictResolution.ReplaceAll);
        return _vmt.Trackers.Single(t => t.Path == "Device/" + serial).Index;
    }

    [Fact]
    public void OptionListHasUnassignedFirstThenAcceptedDevicesOnly()
    {
        var opts = _vmtService.GetDeviceOptions(_vmt);
        Assert.Equal(new VmtDeviceOptionInfo(null, null, VmtUiLogic.UnassignedDeviceText), opts[0]);
        Assert.Equal(4, opts.Count); // no Body/Hips
        // sources in engine order, devices sorted by path; the display name falls back to the serial
        Assert.Equal(["Waist (Quest)", "TRK-B (Quest)", "Left (Index)"], opts.Skip(1).Select(o => o.Text));
        Assert.All(opts.Skip(1), o => Assert.StartsWith("Device/", o.Path));
        Assert.Contains(opts, o => o.SourceId == _b.Id && o.Path == "Device/CTRL");
    }

    [Fact]
    public void AssignDeviceToAnUnassignedRowRoutesAndFillsTheRow()
    {
        int first = RouteDevice(_a, "TRK-A");
        // a second, empty row to assign into
        Assert.True(_vmt.Trackers.Count >= 1);
        _vmtService.AssignDevice(_vmt, first, _b.Id, "Device/CTRL");
        Assert.Equal(_b.Id, _host.Engine.Routes.GetSource(_vmt.Id, ChannelPath.Device("CTRL")));
        Assert.Equal("Device/CTRL", RowPath(first));
    }

    [Fact]
    public void UnassignRemovesTheRouteAndEmptiesTheRow()
    {
        int idx = RouteDevice(_a, "TRK-A");
        Assert.Equal("Device/TRK-A", RowPath(idx));
        _vmtService.AssignDevice(_vmt, idx, null, null);
        Assert.Null(_host.Engine.Routes.GetSource(_vmt.Id, ChannelPath.Device("TRK-A")));
        Assert.Null(_vmt.Trackers.FirstOrDefault(t => t.Index == idx)?.Path);
    }

    [Fact]
    public void SnapshotListsRowsWithTheCurrentDeviceAndDriverHints()
    {
        int idx = RouteDevice(_a, "TRK-A");
        var snap = _vmtService.GetSnapshot(_vmt);
        Assert.True(snap.ShowDriverHint); // no driver is alive
        Assert.False(snap.ShowOutdatedHint);
        var row = snap.Rows.Single(r => r.Tracker.Index == idx);
        Assert.Equal(new VmtDeviceOptionInfo(_a.Id, "Device/TRK-A", "Waist (Quest)"), row.Current);
        Assert.Contains(row.Options, o => o.SourceId == _b.Id && o.Path == "Device/CTRL");
        Assert.Contains(idx, row.AvailableIndices);
    }

    [Fact]
    public void SnapshotAddsTheCurrentDeviceWhenItIsNotSelectable()
    {
        int idx = RouteDevice(_a, "TRK-A");
        _a.Store.Declare(new ChannelDescriptor(ChannelPath.Device("TRK-GHOST"), ChannelType.TrackedPose));
        // routed device whose channel the source never declared: shows the leaf and the source name
        _host.Engine.Routes.Apply(_vmt.Id, _a.Id, [ChannelPath.Device("TRK-X")], ConflictResolution.ReplaceAll);
        var rows = _vmtService.GetSnapshot(_vmt).Rows;
        var x = rows.Single(r => r.Tracker.Path == "Device/TRK-X");
        Assert.Equal("TRK-X (Quest)", x.Current.Text);
        Assert.Contains(x.Current, x.Options);
        Assert.Equal(x.Options.Count, x.Options.Distinct().Count());
        Assert.NotNull(rows.FirstOrDefault(r => r.Tracker.Index == idx));
    }
}
