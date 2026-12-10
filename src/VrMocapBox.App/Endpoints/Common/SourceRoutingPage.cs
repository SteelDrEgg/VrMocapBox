using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Services;
using VrMocapBox.App.Dialogs;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

public sealed record OutputColumnVm(string Id, string Name);

/// <summary>
/// Routing page of a source: entry tree (from <c>Source.Frames.Entries</c>, grouped by <see cref="EntryInfo.GroupPath"/>) with live values and one
/// routing checkbox column per output of the same type. A group's checkbox selects all the entries it holds now.
/// </summary>
public sealed partial class SourceRoutingPage : DetailPageBase
{
    private readonly EngineHost _host;
    private readonly RoutingService _routing;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<string, EntryNodeVm> _nodes = new();
    private readonly HashSet<string> _expandedGroups = new();
    private readonly Frame _snapshot;
    private int _seenEntries = -1;
    private int _refreshRequested;

    public SourceRoutingPage(EndpointUiContext ctx)
    {
        _host = ctx.Host; _routing = ctx.Routing; _dialogs = ctx.Dialogs; Source = ctx.Source!;
        _snapshot = Source.Frames.Type.CreateFrame();
        SyncOutputs();
        SyncEntries();
    }

    public override string Key => "routing";
    public override string Title => L.T("app.page.routing");

    public ISource Source { get; }
    public ObservableCollection<EntryNodeVm> Roots { get; } = new();
    public ObservableCollection<OutputColumnVm> Columns { get; } = new();
    public bool HasColumns => Columns.Count > 0;
    [ObservableProperty] private string _entrySummary = "";
    [ObservableProperty] private string? _lastError;
    public bool HasLastError => !string.IsNullOrEmpty(LastError);
    partial void OnLastErrorChanged(string? value) => OnPropertyChanged(nameof(HasLastError));

    public void RequestRefresh() => Interlocked.Exchange(ref _refreshRequested, 1);
    public bool ConsumeRefreshRequest() => Interlocked.Exchange(ref _refreshRequested, 0) == 1;

    public override void Tick(DetailTick t)
    {
        if (t.Force || t.TopologyChanged) SyncOutputs();
        if (t.Force || _seenEntries != Source.Frames.EntriesVersion) SyncEntries();
        if (t.Force || t.RoutesChanged || ConsumeRefreshRequest()) RefreshCells();
        UpdateValues();
    }

    // ---- tree building ----

    /// <summary>Rebuilds the tree from the source's entry list when it changed (group expansion is kept).</summary>
    public void SyncEntries()
    {
        _seenEntries = Source.Frames.EntriesVersion;
        var entries = Source.Frames.Entries;
        foreach (var (key, node) in _nodes)
            if (!node.IsLeaf) { if (node.IsExpanded) _expandedGroups.Add(key); else _expandedGroups.Remove(key); }
        Roots.Clear();
        _nodes.Clear();
        var seenGroups = new HashSet<string>();
        foreach (var info in entries)
        {
            EntryNodeVm? parent = null;
            string key = "g";
            foreach (var g in info.GroupPath)
            {
                key += "/" + g;
                if (!_nodes.TryGetValue(key, out var node))
                {
                    // groups seen for the first time start collapsed; later rebuilds keep what the user chose
                    bool known = _knownGroups.Contains(key);
                    node = new EntryNodeVm(g, parent) { IsExpanded = known && _expandedGroups.Contains(key) };
                    _knownGroups.Add(key);
                    _nodes[key] = node;
                    (parent?.Children ?? Roots).Add(node);
                    AddCells(node);
                }
                parent = node;
            }
            var leaf = new EntryNodeVm(info.Label, parent, info);
            _nodes["e:" + info.Key.Name] = leaf;
            (parent?.Children ?? Roots).Add(leaf);
            AddCells(leaf);
        }
        EntrySummary = L.N("app.routing.entries_count", entries.Count, entries.Count);
        RefreshCells();
    }

    private readonly HashSet<string> _knownGroups = new();

    private void AddCells(EntryNodeVm node)
    {
        foreach (var col in Columns)
        {
            var o = _host.Engine.FindOutput(col.Id);
            if (o is not null) node.Cells.Add(new RouteCellVm(this, node, o));
        }
    }

    /// <summary>Rebuilds the output columns (outputs of the source's type only) after outputs were added / removed / recreated.</summary>
    public void SyncOutputs()
    {
        var outputs = _routing.RoutableOutputs(Source);
        if (outputs.Select(o => (o.Id, o.Name)).SequenceEqual(Columns.Select(c => (c.Id, c.Name)))) return;
        Columns.Clear();
        foreach (var o in outputs) Columns.Add(new OutputColumnVm(o.Id, o.Name));
        foreach (var n in _nodes.Values)
        {
            n.Cells.Clear();
            AddCells(n);
        }
        OnPropertyChanged(nameof(HasColumns));
        RefreshCells();
    }

    // ---- routing state ----

    public void RefreshCells()
    {
        foreach (var node in _nodes.Values)
        {
            foreach (var cell in node.Cells)
            {
                var info = _routing.GetCell(Source.Id, cell.Output, node.Leaves().Select(l => l.Entry!.Key));
                string? tip = !info.Enabled ? L.F("app.routing.cell_not_accepted", cell.Output.Name)
                    : info.OtherCount > 0 ? L.F("app.routing.cell_taken", info.OtherCount, info.OtherSourceName) : null;
                cell.Update(info.State, info.Enabled, tip);
            }
        }
    }

    /// <summary>Routes (or unroutes) all entries under <paramref name="node"/> to <paramref name="output"/>; shows the conflict dialog if needed.</summary>
    public async Task SetRoutedAsync(EntryNodeVm node, IOutput output, bool on)
    {
        try
        {
            var keys = node.Leaves().Select(l => l.Entry!.Key).ToList();
            if (!on)
            {
                _routing.RemoveFromSource(Source.Id, output.Id, keys);
                return;
            }
            var result = _routing.Apply(Source.Id, output.Id, keys);
            if (result.Applied) return;
            var vm = new ConflictVm(Source.Name, output.Name, result.Conflicts, _routing.SourceName, GroupOf, LabelOf);
            if (!await _dialogs.ResolveConflictsAsync(vm)) return;
            _routing.Resolve(Source.Id, output.Id, keys, vm.Resolution, vm.ReplaceSet);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private IReadOnlyList<string> GroupOf(EntryKey key)
        => Source.Frames.TryGetEntry(key.Name, out var info) ? info.GroupPath : Source.Frames.Type.GroupPath(key);

    private string LabelOf(EntryKey key) => Source.Frames.TryGetEntry(key.Name, out var info) ? info.Label : key.Name;

    // ---- values (30 Hz) ----

    /// <summary>Copies the source's published frame once and shows the values of the visible entries.</summary>
    public void UpdateValues()
    {
        Source.Frames.Snapshot(_snapshot);
        long now = Stopwatch.GetTimestamp();
        foreach (var n in _nodes.Values)
            if (n.IsLeaf && n.IsVisibleInTree) n.UpdateValue(_snapshot, now);
    }
}
