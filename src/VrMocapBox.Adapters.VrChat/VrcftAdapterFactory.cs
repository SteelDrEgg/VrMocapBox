using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.VrChat;

/// <summary>Factory of the VRCFT input (face type, own UDP I/O): VRCFaceTracking's VRChat native face tracking output. Input only.</summary>
public sealed class VrcftAdapterFactory : IAdapterFactory, IUdpPortClaim
{
    public const string KindName = "vrcft";

    private static readonly IReadOnlyList<EndpointField> SourceFields =
    [
        new("port", "vrcft.field.listen_port", EndpointFieldKind.Int, VrcftSourceSettings.DefaultPort.ToString(), HintKey: "vrcft.hint.listen_port", IsPort: true),
        new("face", "vrcft.field.face", EndpointFieldKind.Bool, "true", HintKey: "vrcft.hint.face"),
        new("eyes", "vrcft.field.eyes", EndpointFieldKind.Bool, "true", HintKey: "vrcft.hint.eyes"),
    ];

    public string Kind => KindName;
    public bool IsSource => true;
    public DataType DataType => FaceType.Instance;
    public string KindLabel => L.T("vrcft.kind");
    public string Description => L.T("vrcft.description");
    public string ShortLabel => L.T("vrcft.short");
    public string DefaultName => L.T("vrcft.default_name");
    public IReadOnlyList<EndpointField> Fields => SourceFields;

    public ISource CreateSource(string id, string name, JsonElement settings) => new VrcftSource(id, name, settings);

    public IOutput CreateOutput(string id, string name, JsonElement settings) =>
        throw new NotSupportedException("VRCFT is an input only.");

    public int? ListenPort(JsonElement settings) => VrcftSourceSettings.FromJson(settings).Port;
}

public static class VrChatAdapters
{
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(VrChatAdapters).Assembly);
        registry.Register(new VrcftAdapterFactory());
    }
}
