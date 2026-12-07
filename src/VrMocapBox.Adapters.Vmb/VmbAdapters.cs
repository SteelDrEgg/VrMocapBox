using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>The data types carried by VMB; one input and one output kind each.</summary>
public enum VmbKind { Tracker, Pose, Face }

/// <summary>Factory of one VMB kind (<c>vmb-tracker</c>, <c>vmb-pose</c> or <c>vmb-face</c>), source or output side.</summary>
public sealed class VmbAdapterFactory : IAdapterFactory
{
    private readonly VmbKind _kind;
    private readonly string _key;

    public VmbAdapterFactory(VmbKind kind, bool isSource)
    {
        _kind = kind;
        _key = kind switch { VmbKind.Tracker => "tracker", VmbKind.Pose => "pose", _ => "face" };
        IsSource = isSource;
    }

    public string Kind => _kind switch
    {
        VmbKind.Tracker => VmbTrackerSource.KindName,
        VmbKind.Pose => VmbPoseSource.KindName,
        _ => VmbFaceSource.KindName,
    };

    public bool IsSource { get; }

    public DataType DataType => _kind switch
    {
        VmbKind.Tracker => TrackerType.Instance,
        VmbKind.Pose => PoseType.Instance,
        _ => FaceType.Instance,
    };

    public string? ProtocolId => VmbAddresses.ProtocolId;
    public string KindLabel => L.T($"vmb.kind.{_key}");
    public string Description => L.T($"vmb.description.{_key}.{(IsSource ? "source" : "output")}");
    public string ShortLabel => L.T($"vmb.short.{_key}");
    public string DefaultName => L.T($"vmb.default_name.{_key}.{(IsSource ? "source" : "output")}");
    public IReadOnlyList<EndpointField> Fields => [];

    public ISource CreateSource(string id, string name, JsonElement settings)
    {
        if (!IsSource) throw new NotSupportedException("This factory creates VMB outputs.");
        return _kind switch
        {
            VmbKind.Tracker => new VmbTrackerSource(id, name, settings),
            VmbKind.Pose => new VmbPoseSource(id, name, settings),
            _ => new VmbFaceSource(id, name, settings),
        };
    }

    public IOutput CreateOutput(string id, string name, JsonElement settings)
    {
        if (IsSource) throw new NotSupportedException("This factory creates VMB sources.");
        return _kind switch
        {
            VmbKind.Tracker => new VmbTrackerOutput(id, name, settings),
            VmbKind.Pose => new VmbPoseOutput(id, name, settings),
            _ => new VmbFaceOutput(id, name, settings),
        };
    }
}

public static class VmbAdapters
{
    /// <summary>Registers the VMB protocol (default port 39590 both ways) and an input and an output factory per <see cref="VmbKind"/>.</summary>
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(VmbAdapters).Assembly);
        registry.RegisterProtocol(new OscProtocol(VmbAddresses.ProtocolId, () => L.T("vmb.protocol"),
            VmbAddresses.DefaultPort, VmbAddresses.DefaultPort, () => new VmbFramer()));
        foreach (var kind in Enum.GetValues<VmbKind>())
        {
            registry.Register(new VmbAdapterFactory(kind, isSource: true));
            registry.Register(new VmbAdapterFactory(kind, isSource: false));
        }
    }
}
