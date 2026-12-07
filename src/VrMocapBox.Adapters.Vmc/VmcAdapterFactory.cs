using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Factory of one VMC kind, as source (receiver side) or output (transmitter side). The kinds have no settings of their own.</summary>
public sealed class VmcAdapterFactory : IAdapterFactory
{
    public const string ProtocolName = "vmc";

    private readonly string _locKey;
    private readonly Func<string, string, ISource>? _createSource;
    private readonly Func<string, string, IOutput>? _createOutput;

    private VmcAdapterFactory(string kind, string locKey, DataType type, Func<string, string, ISource>? source, Func<string, string, IOutput>? output)
    {
        Kind = kind;
        _locKey = locKey;
        DataType = type;
        _createSource = source;
        _createOutput = output;
    }

    public static VmcAdapterFactory Source(string kind, string locKey, DataType type, Func<string, string, ISource> create)
        => new(kind, locKey, type, create, null);

    public static VmcAdapterFactory Output(string kind, string locKey, DataType type, Func<string, string, IOutput> create)
        => new(kind, locKey, type, null, create);

    public string Kind { get; }
    public bool IsSource => _createSource is not null;
    public DataType DataType { get; }
    public string? ProtocolId => ProtocolName;
    public string KindLabel => L.T($"vmc.kind.{_locKey}");
    public string Description => L.T($"vmc.description.{_locKey}.{(IsSource ? "in" : "out")}");
    public string ShortLabel => L.T($"vmc.short.{_locKey}");
    public string DefaultName => L.T($"vmc.default_name.{_locKey}.{(IsSource ? "in" : "out")}");
    public IReadOnlyList<EndpointField> Fields { get; } = [];

    public ISource CreateSource(string id, string name, JsonElement settings)
        => _createSource?.Invoke(id, name) ?? throw new NotSupportedException("This factory creates VMC outputs.");

    public IOutput CreateOutput(string id, string name, JsonElement settings)
        => _createOutput?.Invoke(id, name) ?? throw new NotSupportedException("This factory creates VMC inputs.");
}

public static class VmcAdapters
{
    /// <summary>Registers the "vmc" protocol (receiver 39540, transmitter 39539) and the six kinds: vmc, vmc-tracker, vmc-pose, each as input and output.</summary>
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(VmcAdapters).Assembly);
        registry.RegisterProtocol(new OscProtocol(VmcAdapterFactory.ProtocolName, () => L.T("vmc.protocol"), 39540, 39539,
            () => new VmcFramer(), VmcAddresses.Control));

        registry.Register(VmcAdapterFactory.Source(VmcRawInput.KindName, "raw", VmcRawType.Instance, (id, n) => new VmcRawInput(id, n)));
        registry.Register(VmcAdapterFactory.Output(VmcRawInput.KindName, "raw", VmcRawType.Instance, (id, n) => new VmcRawOutput(id, n)));
        registry.Register(VmcAdapterFactory.Source(VmcTrackerInput.KindName, "tracker", TrackerType.Instance, (id, n) => new VmcTrackerInput(id, n)));
        registry.Register(VmcAdapterFactory.Output(VmcTrackerInput.KindName, "tracker", TrackerType.Instance, (id, n) => new VmcTrackerOutput(id, n)));
        registry.Register(VmcAdapterFactory.Source(VmcPoseInput.KindName, "pose", PoseType.Instance, (id, n) => new VmcPoseInput(id, n)));
        registry.Register(VmcAdapterFactory.Output(VmcPoseInput.KindName, "pose", PoseType.Instance, (id, n) => new VmcPoseOutput(id, n)));
    }
}
