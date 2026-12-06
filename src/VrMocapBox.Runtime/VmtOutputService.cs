using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Entry of a row's device dropdown: a <c>Device/*</c> channel of a source, or "Unassigned" (null path).</summary>
public sealed record VmtDeviceOptionInfo(string? SourceId, string? Path, string Text);

/// <summary>One tracker row: its state, the chosen device and the dropdown contents.</summary>
/// <param name="Options">The device list (plus <paramref name="Current"/> when it is not in it, e.g. the source vanished).</param>
/// <param name="AvailableIndices">Indices this row may switch to.</param>
public sealed record VmtRowSnapshot(VmtTrackerInfo Tracker, VmtDeviceOptionInfo Current, IReadOnlyList<VmtDeviceOptionInfo> Options, IReadOnlyList<int> AvailableIndices);

/// <summary>Everything a VMT output view shows: driver hints and the rows.</summary>
public sealed record VmtOutputSnapshot(bool ShowDriverHint, bool ShowOutdatedHint, IReadOnlyList<VmtRowSnapshot> Rows);

/// <summary>Device assignment of VMT outputs (route + row) and the data of the tracker list, as plain records.</summary>
public sealed class VmtOutputService(EngineHost host)
{
    /// <summary>Hint text shown when the driver is outdated.</summary>
    public static string OutdatedHintText => VmbDriverUiLogic.OutdatedDriverText;

    /// <summary>
    /// Row-targeted device assignment: routes the chosen channel to the output from the chosen source (or removes the route
    /// for "未分配", <paramref name="path"/> = null) and puts it into row <paramref name="index"/>.
    /// </summary>
    public void AssignDevice(VmtOutput vmt, int index, string? sourceId, string? path)
    {
        var routes = host.Engine.Routes;
        if (path is null)
        {
            var cur = vmt.Trackers.FirstOrDefault(t => t.Index == index)?.Path;
            if (cur is not null) routes.Remove(vmt.Id, new ChannelPath(cur)); // the route-removal sync makes the row unassigned
            vmt.AssignPathToRow(index, null);
        }
        else
        {
            routes.Apply(vmt.Id, sourceId!, [new ChannelPath(path)], ConflictResolution.ReplaceAll);
            vmt.AssignPathToRow(index, path);
            host.SyncRoutes();
        }
    }

    /// <summary>The selectable devices: "未分配" first, then every <c>Device/*</c> channel of every source that the output accepts.</summary>
    public IReadOnlyList<VmtDeviceOptionInfo> GetDeviceOptions(IOutput output)
    {
        var list = new List<VmtDeviceOptionInfo> { new(null, null, VmtUiLogic.UnassignedDeviceText) };
        foreach (var s in host.Engine.Sources)
            foreach (var d in s.Store.Channels.Where(c => c.Path.IsDevice && output.AcceptedTypes.Contains(c.Type)).OrderBy(c => c.Path.Value, StringComparer.Ordinal))
                list.Add(new VmtDeviceOptionInfo(s.Id, d.Path.Value, VmtUiLogic.DeviceOptionText(DeviceDisplay(d), s.Name)));
        return list;
    }

    private static string DeviceDisplay(ChannelDescriptor d)
        => !string.IsNullOrEmpty(d.Metadata.DisplayName) ? d.Metadata.DisplayName! : d.Path.Leaf;

    /// <summary>Driver hints: no driver running, or the running driver is outdated.</summary>
    public (bool ShowDriverHint, bool ShowOutdatedHint) GetDriverHints()
    {
        var status = host.Driver.Status;
        return (!status.DriverAlive, status.DriverAlive && status.DriverOutdated);
    }

    /// <summary>Reads the current rows and driver hints (cheap; called from the UI refresh).</summary>
    public VmtOutputSnapshot GetSnapshot(VmtOutput vmt)
    {
        var (showDriver, showOutdated) = GetDriverHints();
        var devices = GetDeviceOptions(vmt);
        var rows = new List<VmtRowSnapshot>();
        foreach (var t in vmt.Trackers)
        {
            var current = devices[0];
            IReadOnlyList<VmtDeviceOptionInfo> opts = devices;
            if (t.Path is not null)
            {
                var src = host.Engine.Routes.GetSource(vmt.Id, new ChannelPath(t.Path));
                current = devices.FirstOrDefault(d => d.Path == t.Path && d.SourceId == src)
                    ?? new VmtDeviceOptionInfo(src, t.Path, VmtUiLogic.DeviceOptionText(new ChannelPath(t.Path).Leaf, src is null ? VmtUiLogic.NoRouteText : host.Engine.FindSource(src)?.Name ?? src));
                if (!devices.Any(d => d.SourceId == current.SourceId && d.Path == current.Path)) opts = [.. devices, current];
            }
            rows.Add(new VmtRowSnapshot(t, current, opts, vmt.AvailableIndices(t.Index).ToArray()));
        }
        return new(showDriver, showOutdated, rows);
    }
}
