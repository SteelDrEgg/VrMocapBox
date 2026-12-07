using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>Factory of one VMB kind (<c>vmb-tracker</c> or <c>vmb-pose</c>), source or output side.</summary>
public sealed class VmbAdapterFactory : IAdapterFactory
{
    private readonly bool _isTracker;

    public VmbAdapterFactory(bool isTracker, bool isSource)
    {
        _isTracker = isTracker;
        IsSource = isSource;
    }

    public string Kind => _isTracker ? VmbTrackerSource.KindName : VmbPoseSource.KindName;
    public bool IsSource { get; }
    public DataType DataType => _isTracker ? TrackerType.Instance : PoseType.Instance;
    public string? ProtocolId => VmbAddresses.ProtocolId;
    public string KindLabel => L.T(_isTracker ? "vmb.kind.tracker" : "vmb.kind.pose");
    public string ShortLabel => L.T(_isTracker ? "vmb.short.tracker" : "vmb.short.pose");
    public string DefaultName => L.T($"vmb.default_name.{(_isTracker ? "tracker" : "pose")}.{(IsSource ? "source" : "output")}");
    public IReadOnlyList<EndpointField> Fields => [];

    public ISource CreateSource(string id, string name, JsonElement settings)
    {
        if (!IsSource) throw new NotSupportedException("This factory creates VMB outputs.");
        return _isTracker ? new VmbTrackerSource(id, name, settings) : new VmbPoseSource(id, name, settings);
    }

    public IOutput CreateOutput(string id, string name, JsonElement settings)
    {
        if (IsSource) throw new NotSupportedException("This factory creates VMB sources.");
        return _isTracker ? new VmbTrackerOutput(id, name, settings) : new VmbPoseOutput(id, name, settings);
    }
}

public static class VmbAdapters
{
    /// <summary>Registers the VMB protocol (default port 39590 both ways) and the four factories.</summary>
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(VmbAdapters).Assembly);
        registry.RegisterProtocol(new OscProtocol(VmbAddresses.ProtocolId, () => L.T("vmb.protocol"),
            VmbAddresses.DefaultPort, VmbAddresses.DefaultPort, () => new VmbFramer()));
        registry.Register(new VmbAdapterFactory(isTracker: true, isSource: true));
        registry.Register(new VmbAdapterFactory(isTracker: true, isSource: false));
        registry.Register(new VmbAdapterFactory(isTracker: false, isSource: true));
        registry.Register(new VmbAdapterFactory(isTracker: false, isSource: false));
    }
}
