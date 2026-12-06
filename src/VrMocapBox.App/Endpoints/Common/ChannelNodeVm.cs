using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.Core;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>One "route to output X" checkbox of a channel/group row.</summary>
public sealed class RouteCellVm : ObservableObject
{
    private readonly SourceRoutingPage _owner;
    private readonly ChannelNodeVm _node;
    private bool? _state = false;
    private bool _enabled = true;
    private string? _tip;

    public RouteCellVm(SourceRoutingPage owner, ChannelNodeVm node, IOutput output)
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

/// <summary>Group or channel row of the source channel tree.</summary>
public sealed partial class ChannelNodeVm : ObservableObject
{
    public ChannelNodeVm(string name, ChannelNodeVm? parent, ChannelDescriptor? descriptor = null)
    {
        Name = name; Parent = parent; Descriptor = descriptor;
    }

    public string Name { get; }
    public ChannelNodeVm? Parent { get; }
    public ChannelDescriptor? Descriptor { get; }
    public bool IsLeaf => Descriptor is not null;
    public bool IsScalar => Descriptor?.Type == ChannelType.Scalar;
    public ObservableCollection<ChannelNodeVm> Children { get; } = new();
    public ObservableCollection<RouteCellVm> Cells { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private double _scalarFraction;
    [ObservableProperty] private bool _isStale = true;

    public IEnumerable<ChannelNodeVm> Leaves()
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

    /// <summary>Reads the current value from the store (called at ~30 Hz for visible leaves).</summary>
    public void UpdateValue(ChannelStore store, long now)
    {
        if (Descriptor is null) return;
        long ts;
        long stale = Stopwatch.Frequency; // 1 s
        var ci = CultureInfo.InvariantCulture;
        switch (Descriptor.Type)
        {
            case ChannelType.TrackedPose:
                if (store.TryReadPose(Descriptor.Path, out var p, out ts))
                {
                    ValueText = string.Create(ci, $"{p.Position.X,7:F3} {p.Position.Y,7:F3} {p.Position.Z,7:F3}") + (p.State == TrackingState.Ok ? "" : $" [{p.State}]");
                    IsStale = now - ts > stale;
                }
                else { ValueText = L.T("app.routing.no_data"); IsStale = true; }
                break;
            case ChannelType.BoneLocal:
                if (store.TryReadBone(Descriptor.Path, out var b, out ts))
                {
                    var e = ToEuler(b.Rotation);
                    ValueText = string.Create(ci, $"{e.X,7:F1}° {e.Y,7:F1}° {e.Z,7:F1}°");
                    IsStale = now - ts > stale;
                }
                else { ValueText = L.T("app.routing.no_data"); IsStale = true; }
                break;
            default:
                if (store.TryReadScalar(Descriptor.Path, out var s, out ts))
                {
                    ValueText = string.Create(ci, $"{s,6:F3}");
                    ScalarFraction = Math.Clamp(double.IsFinite(s) ? s : 0, 0, 1);
                    IsStale = now - ts > stale;
                }
                else { ValueText = L.T("app.routing.no_data"); IsStale = true; }
                break;
        }
    }

    /// <summary>Unity-style (Z-X-Y order) euler angles in degrees.</summary>
    public static Vector3 ToEuler(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float sinX = 2 * (q.W * q.X - q.Y * q.Z);
        float x = MathF.Abs(sinX) >= 1 ? MathF.CopySign(MathF.PI / 2, sinX) : MathF.Asin(sinX);
        float y = MathF.Atan2(2 * (q.W * q.Y + q.Z * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        float z = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        const float r = 180f / MathF.PI;
        return new Vector3(x * r, y * r, z * r);
    }
}
