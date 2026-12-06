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

/// <summary>Routing page of a source: channel tree with live values and one routing checkbox column per output.</summary>
public sealed partial class SourceRoutingPage : DetailPageBase
{
    private readonly EngineHost _host;
    private readonly RoutingService _routing;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<string, ChannelNodeVm> _nodes = new();
    private int _leafCount;
    private int _refreshRequested;

    public SourceRoutingPage(EndpointUiContext ctx)
    {
        _host = ctx.Host; _routing = ctx.Routing; _dialogs = ctx.Dialogs; Source = ctx.Source!;
        SyncChannels();
        SyncOutputs();
    }

    public override string Key => "routing";
    public override string Title => L.T("app.page.routing");

    public ISource Source { get; }
    public ObservableCollection<ChannelNodeVm> Roots { get; } = new();
    public ObservableCollection<OutputColumnVm> Columns { get; } = new();
    [ObservableProperty] private string _channelSummary = "";
    [ObservableProperty] private string? _lastError;
    public bool HasLastError => !string.IsNullOrEmpty(LastError);
    partial void OnLastErrorChanged(string? value) => OnPropertyChanged(nameof(HasLastError));

    public void RequestRefresh() => Interlocked.Exchange(ref _refreshRequested, 1);
    public bool ConsumeRefreshRequest() => Interlocked.Exchange(ref _refreshRequested, 0) == 1;

    public override void Tick(DetailTick t)
    {
        if (t.Force || t.TopologyChanged) SyncOutputs();
        if (t.Force || t.ChannelsChanged) SyncChannels();
        if (t.Force || t.RoutesChanged || ConsumeRefreshRequest()) RefreshCells();
        UpdateValues();
    }

    // ---- tree building ----

    /// <summary>Adds nodes for newly declared channels (existing nodes keep their expansion state).</summary>
    public void SyncChannels()
    {
        var chans = Source.Store.Channels;
        if (chans.Count < _leafCount)
        {
            Roots.Clear(); _nodes.Clear(); _leafCount = 0;
        }
        if (chans.Count == _leafCount) return;
        for (int i = _leafCount; i < chans.Count; i++)
        {
            var d = chans[i];
            ChannelNodeVm? parent = null;
            string key = "g";
            foreach (var g in ChannelGrouping.GetGroupPath(d.Path))
            {
                key += "/" + g;
                if (!_nodes.TryGetValue(key, out var node))
                {
                    node = new ChannelNodeVm(g, parent) { IsExpanded = parent is null };
                    _nodes[key] = node;
                    InsertSorted(parent?.Children ?? Roots, node);
                    AddCells(node);
                }
                parent = node;
            }
            var leaf = new ChannelNodeVm(EndpointInfo.SourceLeafLabel(d), parent, d);
            _nodes["c:" + d.Path.Value] = leaf;
            (parent?.Children ?? Roots).Add(leaf);
            AddCells(leaf);
        }
        _leafCount = chans.Count;
        ChannelSummary = L.N("app.routing.channels_count", _leafCount, _leafCount);
        RefreshCells();
    }

    private static readonly string[] RootOrder = ["Body", "Face", "Devices", "Params", "Other"];

    private static void InsertSorted(ObservableCollection<ChannelNodeVm> list, ChannelNodeVm node)
    {
        // Only top-level groups get a fixed order; deeper groups keep first-seen order.
        if (node.Parent is not null) { list.Add(node); return; }
        int rank = Array.IndexOf(RootOrder, node.Name);
        int idx = list.Count;
        for (int i = 0; i < list.Count; i++)
            if (Array.IndexOf(RootOrder, list[i].Name) > rank) { idx = i; break; }
        list.Insert(idx, node);
    }

    private void AddCells(ChannelNodeVm node)
    {
        foreach (var col in Columns)
        {
            var o = _host.Engine.FindOutput(col.Id);
            if (o is not null) node.Cells.Add(new RouteCellVm(this, node, o));
        }
    }

    /// <summary>Rebuilds the output columns after outputs were added/removed/recreated.</summary>
    public void SyncOutputs()
    {
        var outputs = _host.Engine.Outputs;
        if (outputs.Select(o => (o.Id, o.Name)).SequenceEqual(Columns.Select(c => (c.Id, c.Name)))) return;
        Columns.Clear();
        foreach (var o in outputs) Columns.Add(new OutputColumnVm(o.Id, o.Name));
        foreach (var n in _nodes.Values)
        {
            n.Cells.Clear();
            AddCells(n);
        }
        RefreshCells();
    }

    // ---- routing state ----

    public void RefreshCells()
    {
        foreach (var node in _nodes.Values)
        {
            foreach (var cell in node.Cells)
            {
                var info = _routing.GetCell(Source.Id, cell.Output, node.Leaves().Select(l => l.Descriptor!));
                string? tip = info.Total == 0 ? L.T("app.routing.cell_not_accepted")
                    : info.OtherCount > 0 ? L.F("app.routing.cell_taken", info.OtherCount, info.OtherSourceName) : null;
                cell.Update(info.State, info.Enabled, tip);
            }
        }
    }

    /// <summary>Routes (or unroutes) all leaves under <paramref name="node"/> to <paramref name="output"/>; shows the conflict dialog if needed.</summary>
    public async Task SetRoutedAsync(ChannelNodeVm node, IOutput output, bool on)
    {
        try
        {
            var paths = _routing.FilterAccepted(output, node.Leaves().Select(l => l.Descriptor!));
            if (!on)
            {
                _routing.RemoveFromSource(Source.Id, output.Id, paths);
                return;
            }
            var result = _routing.Apply(Source.Id, output.Id, paths);
            if (result.Applied) return;
            var vm = new ConflictVm(Source.Name, output.Name, result.Conflicts, _routing.SourceName);
            if (!await _dialogs.ResolveConflictsAsync(vm)) return;
            _routing.Resolve(Source.Id, output.Id, paths, vm.Resolution, vm.ReplaceSet);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    // ---- values (30 Hz) ----

    public void UpdateValues()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var n in _nodes.Values)
            if (n.IsLeaf && n.IsVisibleInTree) n.UpdateValue(Source.Store, now);
    }
}
