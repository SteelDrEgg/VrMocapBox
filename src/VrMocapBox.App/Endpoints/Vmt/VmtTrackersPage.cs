using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Detail;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Vmt;

/// <summary>Routing page of a SteamVR (VMT) output: one row per virtual tracker (device, compatible type, number, state, send/disconnect).</summary>
public sealed partial class VmtTrackersPage : DetailPageBase
{
    private readonly VmtOutputService _service;
    private readonly VmtOutput _vmt;
    private readonly IReadOnlyList<VmtTypeOption> _types;
    private readonly Dictionary<int, VmtTrackerRowVm> _rows = new();
    private int _updatePending;
    private bool _disposed;

    public VmtTrackersPage(EndpointUiContext ctx)
    {
        _vmt = (VmtOutput)ctx.Output!;
        _service = new VmtOutputService(ctx.Host);
        _types = VmtUiLogic.TypeOptions().Select(t => new VmtTypeOption(t.Type, t.Text)).ToArray();
        _vmt.TrackersChanged += OnTrackersChanged;
        UpdateAssignments();
    }

    public override string Key => "routing";
    public override string Title => L.T("app.page.routing");

    public ObservableCollection<VmtTrackerRowVm> Trackers { get; } = new();
    public bool HasTrackers => Trackers.Count > 0;

    public override void Tick(DetailTick t)
    {
        if (t.Force || t.Slow || t.RoutesChanged || t.EntriesChanged) UpdateAssignments();
    }

    /// <summary>Unsubscribes from the output (the instance is replaced when the endpoint is edited; the new one gets new pages).</summary>
    public override void Dispose()
    {
        _disposed = true;
        _vmt.TrackersChanged -= OnTrackersChanged;
    }

    // Raised on arbitrary threads, possibly several times per change: coalesce into one UI-thread update.
    private void OnTrackersChanged()
    {
        if (Interlocked.Exchange(ref _updatePending, 1) != 0) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _updatePending, 0);
            if (!_disposed) UpdateAssignments();
        });
    }

    /// <summary>Re-reads the real state (used to revert a rejected edit in a dropdown).</summary>
    public void RequestRefresh() => OnTrackersChanged();

    /// <summary>
    /// Row-targeted device assignment from the dropdown of row <paramref name="index"/>: routes the chosen tracker to this output
    /// from the chosen source (or removes the route for "unassigned") and puts it into that row.
    /// </summary>
    public void AssignDevice(int index, VmtDeviceOption option)
    {
        _service.AssignDevice(_vmt, index, option.SourceId, option.Serial);
        RequestRefresh();
    }

    /// <summary>Syncs the tracker list (rows updated in place, keyed by index).</summary>
    public void UpdateAssignments()
    {
        if (_disposed) return;
        var snap = _service.GetSnapshot(_vmt);
        var keep = new HashSet<int>();
        for (int i = 0; i < snap.Rows.Count; i++)
        {
            var r = snap.Rows[i];
            var t = r.Tracker;
            keep.Add(t.Index);
            if (!_rows.TryGetValue(t.Index, out var row))
            {
                row = new VmtTrackerRowVm(this, _vmt, t.Index, _types);
                _rows[t.Index] = row;
                Trackers.Insert(Math.Min(i, Trackers.Count), row);
            }
            else
            {
                int cur = Trackers.IndexOf(row);
                if (cur != i && i < Trackers.Count) Trackers.Move(cur, i);
            }
            var opts = r.Options.Select(o => new VmtDeviceOption(o.SourceId, o.Serial, o.Text)).ToArray();
            var current = new VmtDeviceOption(r.Current.SourceId, r.Current.Serial, r.Current.Text);
            var indices = r.AvailableIndices.Select(n => new VmtIndexChoice(n)).ToArray();
            row.Update(t, opts, current, indices);
        }
        for (int i = Trackers.Count - 1; i >= 0; i--)
            if (!keep.Contains(Trackers[i].Index)) { _rows.Remove(Trackers[i].Index); Trackers.RemoveAt(i); }
        OnPropertyChanged(nameof(HasTrackers));
    }
}
