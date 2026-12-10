using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Factory of one VMC kind, as source (receiver side) or output (transmitter side). Only the face output has settings.</summary>
public sealed class VmcAdapterFactory : IAdapterFactory
{
    public const string ProtocolName = "vmc";

    private readonly string _locKey;
    private readonly Func<string, string, ISource>? _createSource;
    private readonly Func<string, string, JsonElement, IOutput>? _createOutput;

    private VmcAdapterFactory(string kind, string locKey, DataType type, Func<string, string, ISource>? source,
        Func<string, string, JsonElement, IOutput>? output, IReadOnlyList<EndpointField>? fields)
    {
        Kind = kind;
        _locKey = locKey;
        DataType = type;
        _createSource = source;
        _createOutput = output;
        Fields = fields ?? [];
    }

    public static VmcAdapterFactory Source(string kind, string locKey, DataType type, Func<string, string, ISource> create)
        => new(kind, locKey, type, create, null, null);

    public static VmcAdapterFactory Output(string kind, string locKey, DataType type, Func<string, string, IOutput> create)
        => new(kind, locKey, type, null, (id, n, _) => create(id, n), null);

    public static VmcAdapterFactory Output(string kind, string locKey, DataType type, Func<string, string, JsonElement, IOutput> create,
        IReadOnlyList<EndpointField> fields)
        => new(kind, locKey, type, null, create, fields);

    public string Kind { get; }
    public bool IsSource => _createSource is not null;
    public DataType DataType { get; }
    public string? ProtocolId => ProtocolName;
    public string KindLabel => L.T($"vmc.kind.{_locKey}");
    public string Description => L.T($"vmc.description.{_locKey}.{(IsSource ? "in" : "out")}");
    public string ShortLabel => L.T($"vmc.short.{_locKey}");
    public string DefaultName => L.T($"vmc.default_name.{_locKey}.{(IsSource ? "in" : "out")}");
    public IReadOnlyList<EndpointField> Fields { get; }

    public ISource CreateSource(string id, string name, JsonElement settings)
        => _createSource?.Invoke(id, name) ?? throw new NotSupportedException("This factory creates VMC outputs.");

    public IOutput CreateOutput(string id, string name, JsonElement settings)
        => _createOutput?.Invoke(id, name, settings) ?? throw new NotSupportedException("This factory creates VMC inputs.");
}

public static class VmcAdapters
{
    private static readonly IReadOnlyList<EndpointField> FaceOutputFields =
    [
        new(VmcFaceOutputSettings.NamingKey, "vmc.field.naming", EndpointFieldKind.Choice, "unity",
            [new("unity", "vmc.choice.naming_unity"), new("apple", "vmc.choice.naming_apple")], HintKey: "vmc.hint.naming"),
    ];

    /// <summary>Registers the "vmc" protocol (receiver 39540, transmitter 39539) and the eight kinds: vmc, vmc-tracker, vmc-pose, vmc-face, each as input and output.</summary>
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
        registry.Register(VmcAdapterFactory.Source(VmcFaceInput.KindName, "face", FaceType.Instance, (id, n) => new VmcFaceInput(id, n)));
        registry.Register(VmcAdapterFactory.Output(VmcFaceInput.KindName, "face", FaceType.Instance, (id, n, s) => new VmcFaceOutput(id, n, s),
            FaceOutputFields));
    }
}
