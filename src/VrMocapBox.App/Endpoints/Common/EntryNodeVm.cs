using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.Core;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>One "route to output X" checkbox of an entry / group row.</summary>
public sealed class RouteCellVm : ObservableObject
{
    private readonly SourceRoutingPage _owner;
    private readonly EntryNodeVm _node;
    private bool? _state = false;
    private bool _enabled = true;
    private string? _tip;

    public RouteCellVm(SourceRoutingPage owner, EntryNodeVm node, IOutput output)
    {
        _owner = owner; _node = node; Output = output;
    }

    public IOutput Output { get; }

    public bool IsEnabled { get => _enabled; private set => SetProperty(ref _enabled, value); }
    public string? Tip { get => _tip; private set => SetProperty(ref _tip, value); }

    /// <summary>true = all routed from this source, null = some, false = none. Setting it from the UI toggles the routes.</summary>
    public bool? IsChecked
    {
        get => _state;
        set
        {
            // A click on a partially routed (null) or unrouted box routes everything; on a fully routed box removes.
            bool turnOn = _state != true;
            _ = _owner.SetRoutedAsync(_node, Output, turnOn).ContinueWith(_ => Dispatcher_Resync(), TaskScheduler.Default);
        }
    }

    // After the user action (possibly with a dialog) make the checkbox show the real state again.
    private void Dispatcher_Resync() => _owner.RequestRefresh();

    public void Update(bool? state, bool enabled, string? tip)
    {
        _state = state;
        IsEnabled = enabled;
        Tip = tip;
        OnPropertyChanged(nameof(IsChecked));
    }
}

/// <summary>Group or entry row of the source's entry tree. A group's checkbox is "select all" of the entries it holds right now.</summary>
public sealed partial class EntryNodeVm : ObservableObject
{
    public EntryNodeVm(string name, EntryNodeVm? parent, EntryInfo? entry = null)
    {
        Name = name; Parent = parent; Entry = entry;
    }

    public string Name { get; }
    public EntryNodeVm? Parent { get; }
    public EntryInfo? Entry { get; }
    public bool IsLeaf => Entry is not null;
    public ObservableCollection<EntryNodeVm> Children { get; } = new();
    public ObservableCollection<RouteCellVm> Cells { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private double _fraction;
    [ObservableProperty] private bool _hasFraction;
    [ObservableProperty] private bool _isStale = true;

    public IEnumerable<EntryNodeVm> Leaves()
    {
        if (IsLeaf) yield return this;
        foreach (var c in Children)
            foreach (var l in c.Leaves()) yield return l;
    }

    public bool IsVisibleInTree
    {
        get
        {
            for (var p = Parent; p is not null; p = p.Parent)
                if (!p.IsExpanded) return false;
            return true;
        }
    }

    /// <summary>Reads the current value from the page's snapshot of the source frame (called at ~30 Hz for visible leaves).</summary>
    public void UpdateValue(Frame snapshot, long now)
    {
        if (Entry is not { } info) return;
        var v = snapshot.GetValue(info.Key);
        if (v.Timestamp == 0)
        {
            ValueText = L.T("app.routing.no_data");
            HasFraction = false;
            IsStale = true;
            return;
        }
        ValueText = v.Text;
        HasFraction = v.Fraction.HasValue;
        Fraction = v.Fraction is double f && double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0;
        IsStale = now - v.Timestamp > System.Diagnostics.Stopwatch.Frequency; // 1 s
    }
}
