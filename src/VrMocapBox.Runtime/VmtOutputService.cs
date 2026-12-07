using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Entry of a row's device dropdown: a tracker (by serial) of a source, or "Unassigned" (null serial).</summary>
public sealed record VmtDeviceOptionInfo(string? SourceId, string? Serial, string Text);

/// <summary>One tracker row: its state, the chosen device and the dropdown contents.</summary>
/// <param name="Options">The device list (plus <paramref name="Current"/> when it is not in it, e.g. the source vanished).</param>
/// <param name="AvailableIndices">Indices this row may switch to.</param>
public sealed record VmtRowSnapshot(VmtTrackerInfo Tracker, VmtDeviceOptionInfo Current, IReadOnlyList<VmtDeviceOptionInfo> Options, IReadOnlyList<int> AvailableIndices);

/// <summary>Everything a VMT output view shows: the tracker rows.</summary>
public sealed record VmtOutputSnapshot(IReadOnlyList<VmtRowSnapshot> Rows);

/// <summary>Device assignment of VMT outputs (route + row) and the data of the tracker list, as plain records.</summary>
public sealed class VmtOutputService(EngineHost host)
{
    /// <summary>
    /// Row-targeted device assignment: routes the chosen tracker to the output from the chosen source (or removes the route
    /// for "未分配", <paramref name="serial"/> = null) and puts it into row <paramref name="index"/>.
    /// </summary>
    public void AssignDevice(VmtOutput vmt, int index, string? sourceId, string? serial)
    {
        var routes = host.Engine.Routes;
        if (serial is null)
        {
            var cur = vmt.Trackers.FirstOrDefault(t => t.Index == index)?.Path;
            if (cur is not null) routes.Remove(vmt.Id, new EntryKey(cur)); // the route-removal sync makes the row unassigned
            vmt.AssignPathToRow(index, null);
        }
        else
        {
            routes.Apply(vmt.Id, sourceId!, [new EntryKey(serial)], ConflictResolution.ReplaceAll);
            vmt.AssignPathToRow(index, serial);
            host.SyncRoutes();
        }
    }

    /// <summary>The selectable devices: "未分配" first, then every tracker of every tracker-type source (sorted by serial).</summary>
    public IReadOnlyList<VmtDeviceOptionInfo> GetDeviceOptions(IOutput output)
    {
        var list = new List<VmtDeviceOptionInfo> { new(null, null, VmtUiLogic.UnassignedDeviceText) };
        foreach (var s in host.Engine.Sources)
        {
            if (!ReferenceEquals(s.Frames.Type, output.InputType)) continue;
            foreach (var e in s.Frames.Entries.OrderBy(e => e.Key.Name, StringComparer.Ordinal))
                list.Add(new VmtDeviceOptionInfo(s.Id, e.Key.Name, VmtUiLogic.DeviceOptionText(e.Label, s.Name)));
        }
        return list;
    }

    /// <summary>Reads the current rows (cheap; called from the UI refresh).</summary>
    public VmtOutputSnapshot GetSnapshot(VmtOutput vmt)
    {
        var devices = GetDeviceOptions(vmt);
        var rows = new List<VmtRowSnapshot>();
        foreach (var t in vmt.Trackers)
        {
            var current = devices[0];
            IReadOnlyList<VmtDeviceOptionInfo> opts = devices;
            if (t.Path is not null)
            {
                var src = host.Engine.Routes.GetSource(vmt.Id, new EntryKey(t.Path));
                current = devices.FirstOrDefault(d => d.Serial == t.Path && d.SourceId == src)
                    ?? new VmtDeviceOptionInfo(src, t.Path, VmtUiLogic.DeviceOptionText(t.Path, src is null ? VmtUiLogic.NoRouteText : host.Engine.FindSource(src)?.Name ?? src));
                if (!devices.Any(d => d.SourceId == current.SourceId && d.Serial == current.Serial)) opts = [.. devices, current];
            }
            rows.Add(new VmtRowSnapshot(t, current, opts, vmt.AvailableIndices(t.Index).ToArray()));
        }
        return new(rows);
    }
}
