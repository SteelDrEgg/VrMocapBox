using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Detail;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

public sealed record SourceChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Row of the output tree: a group, or a routed entry with its current source.</summary>
public sealed partial class OutputNodeVm : ObservableObject
{
    private readonly OutputRoutingPage _owner;
    private bool _loading;

    public OutputNodeVm(OutputRoutingPage owner, string name, OutputNodeVm? parent, EntryKey? entry = null)
    {
        _owner = owner; Name = name; Parent = parent; Entry = entry;
        _isExpanded = parent is null;
    }

    public string Name { get; }
    public OutputNodeVm? Parent { get; }
    public EntryKey? Entry { get; }
    public bool IsLeaf => Entry is not null;
    public ObservableCollection<OutputNodeVm> Children { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private IReadOnlyList<SourceChoice> _choices = [];
    [ObservableProperty] private SourceChoice? _selectedChoice;
    [ObservableProperty] private bool _isMissing;

    public IEnumerable<OutputNodeVm> Leaves()
    {
        if (IsLeaf) yield return this;
        foreach (var c in Children)
            foreach (var l in c.Leaves()) yield return l;
    }

    public void Load(IReadOnlyList<SourceChoice> choices, SourceChoice current, bool missing)
    {
        _loading = true;
        Choices = choices;
        SelectedChoice = current;
        IsMissing = missing;
        _loading = false;
    }

    partial void OnSelectedChoiceChanged(SourceChoice? value)
    {
        if (_loading || value is null || Entry is null) return;
        _owner.ChangeSource(Entry.Value, value.Id);
    }

    [RelayCommand]
    private void Remove()
    {
        foreach (var l in Leaves().ToList()) _owner.RemoveRoute(l.Entry!.Value);
    }
}

/// <summary>Routing page of an output: tree of the routed entries with their current source (changeable) and the routing warnings.</summary>
public sealed partial class OutputRoutingPage : DetailPageBase
{
    private readonly EngineHost _host;
    private readonly RoutingService _routing;
    private readonly HashSet<string> _expandedGroups = new();
    private readonly HashSet<string> _knownGroups = new();

    public OutputRoutingPage(EndpointUiContext ctx)
    {
        _host = ctx.Host; _routing = ctx.Routing; Output = ctx.Output!;
        Refresh();
    }

    public override string Key => "routing";
    public override string Title => L.T("app.page.routing");

    public IOutput Output { get; }
    public ObservableCollection<OutputNodeVm> Roots { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    public bool HasWarnings => Warnings.Count > 0;
    [ObservableProperty] private string _summary = "";

    public void ChangeSource(EntryKey entry, string sourceId) => _routing.ChangeSource(Output.Id, entry, sourceId);

    public void RemoveRoute(EntryKey entry) => _routing.Remove(Output.Id, entry);

    public override void Tick(DetailTick t)
    {
        if (t.Force || t.RoutesChanged || t.EntriesChanged) Refresh();
    }

    /// <summary>Rebuilds the tree from the routing table (expansion state is kept).</summary>
    public void Refresh()
    {
        foreach (var n in Walk(Roots))
            if (!n.IsLeaf) { var key = KeyOf(n); if (n.IsExpanded) _expandedGroups.Add(key); else _expandedGroups.Remove(key); }

        Roots.Clear();
        var groups = new Dictionary<string, OutputNodeVm>();
        var routes = _routing.GetOutputRoutes(Output.Id);
        foreach (var r in routes)
        {
            OutputNodeVm? parent = null;
            string key = "g";
            foreach (var g in r.GroupPath)
            {
                key += "/" + g;
                if (!groups.TryGetValue(key, out var node))
                {
                    // groups seen for the first time start expanded when top-level; later rebuilds keep what the user chose
                    node = new OutputNodeVm(this, g, parent) { IsExpanded = _knownGroups.Contains(key) ? _expandedGroups.Contains(key) : parent is null };
                    _knownGroups.Add(key);
                    groups[key] = node;
                    (parent?.Children ?? Roots).Add(node);
                }
                parent = node;
            }
            var leaf = new OutputNodeVm(this, r.Label, parent, r.Entry);
            var choices = r.Choices.Select(c => new SourceChoice(c.Id, c.Name)).ToList();
            leaf.Load(choices, choices.First(c => c.Id == r.Current.Id), r.Missing);
            (parent?.Children ?? Roots).Add(leaf);
        }
        foreach (var g in groups.Values) { int n = g.Leaves().Count(); g.Summary = L.N("app.routing.entries_count", n, n); }
        Summary = L.N("app.routing.routed_count", routes.Count, routes.Count);

        Warnings.Clear();
        foreach (var w in _routing.GetWarnings(Output.Id)) Warnings.Add(w);
        OnPropertyChanged(nameof(HasWarnings));
    }

    private static string KeyOf(OutputNodeVm n)
    {
        var parts = new List<string>();
        for (var p = n; p is not null; p = p.Parent) parts.Insert(0, p.Name);
        return "g/" + string.Join("/", parts);
    }

    private static IEnumerable<OutputNodeVm> Walk(IEnumerable<OutputNodeVm> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in Walk(n.Children)) yield return c;
        }
    }
}
