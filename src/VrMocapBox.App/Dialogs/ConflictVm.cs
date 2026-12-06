using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.Core;

namespace VrMocapBox.App.Dialogs;

/// <summary>Node of the conflict tree: a group or a conflicting channel with a "replace" checkbox.</summary>
public sealed partial class ConflictNodeVm : ObservableObject
{
    private bool _suppress;

    public ConflictNodeVm(string name, ConflictNodeVm? parent, ChannelPath? path = null, string? existingSource = null)
    {
        Name = name; Parent = parent; Path = path; ExistingSource = existingSource;
        _isExpanded = true;
    }

    public string Name { get; }
    public ConflictNodeVm? Parent { get; }
    public ChannelPath? Path { get; }
    public bool IsLeaf => Path is not null;
    /// <summary>Name of the source that currently owns the channel (leaves only).</summary>
    public string? ExistingSource { get; }
    public string Detail => IsLeaf ? L.F("app.conflict.current_source", ExistingSource) : L.N("app.conflict.items", Children.Count, Children.Count);
    public ObservableCollection<ConflictNodeVm> Children { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool? _replace = false;

    partial void OnReplaceChanged(bool? value)
    {
        if (_suppress) return;
        if (value is null) return;
        foreach (var c in Children) c.SetReplaceDown(value.Value);
        Parent?.RecomputeFromChildren();
    }

    internal void SetReplaceDown(bool v)
    {
        _suppress = true;
        Replace = v;
        _suppress = false;
        foreach (var c in Children) c.SetReplaceDown(v);
    }

    internal void RecomputeFromChildren()
    {
        bool all = Children.All(c => c.Replace == true), none = Children.All(c => c.Replace == false);
        _suppress = true;
        Replace = all ? true : none ? false : null;
        _suppress = false;
        Parent?.RecomputeFromChildren();
    }

    public IEnumerable<ConflictNodeVm> Leaves()
    {
        if (IsLeaf) yield return this;
        foreach (var c in Children)
            foreach (var l in c.Leaves()) yield return l;
    }
}

/// <summary>Data of the conflict dialog (design section 6.2).</summary>
public sealed partial class ConflictVm : ObservableObject
{
    public ConflictVm(string sourceName, string outputName, IReadOnlyList<RouteConflict> conflicts, Func<string, string> sourceNameOf)
    {
        Header = L.N("app.conflict.header", conflicts.Count, sourceName, outputName, conflicts.Count);
        var groups = new Dictionary<string, ConflictNodeVm>();
        foreach (var c in conflicts)
        {
            ConflictNodeVm? parent = null;
            string key = "";
            foreach (var g in ChannelGrouping.GetGroupPath(c.Path))
            {
                key += "/" + g;
                if (!groups.TryGetValue(key, out var node))
                {
                    node = new ConflictNodeVm(g, parent);
                    groups[key] = node;
                    (parent?.Children ?? Roots).Add(node);
                }
                parent = node;
            }
            (parent?.Children ?? Roots).Add(new ConflictNodeVm(c.Path.IsRoot || c.Path.IsDevice ? c.Path.Value : c.Path.Leaf, parent, c.Path, sourceNameOf(c.ExistingSourceId)));
        }
    }

    public string Header { get; }
    public ObservableCollection<ConflictNodeVm> Roots { get; } = new();

    public ConflictResolution Resolution { get; set; } = ConflictResolution.SkipAll;
    public HashSet<ChannelPath> ReplaceSet { get; } = new();

    public void Choose(ConflictResolution r)
    {
        Resolution = r;
        ReplaceSet.Clear();
        if (r == ConflictResolution.Manual)
            foreach (var root in Roots)
                foreach (var l in root.Leaves())
                    if (l.Replace == true) ReplaceSet.Add(l.Path!.Value);
    }
}
