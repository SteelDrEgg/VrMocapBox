using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.IFacialMocap;

/// <summary>Factory of the iFacialMocap input (<paramref name="isSource"/>) or output. Both are face type and do their own UDP I/O.</summary>
public sealed class IfmAdapterFactory(bool isSource) : IAdapterFactory, IUdpPortClaim
{
    public const string KindName = "ifacialmocap";

    private static readonly IReadOnlyList<EndpointField> SourceFields =
    [
        new("phoneAddress", "ifm.field.phone_address", EndpointFieldKind.Text, "", HintKey: "ifm.hint.phone_address", AllowEmpty: true),
        new("port", "ifm.field.listen_port", EndpointFieldKind.Int, IfmProtocol.DefaultPort.ToString(), IsPort: true),
    ];

    private static readonly IReadOnlyList<EndpointField> OutputFields =
    [
        new("address", "ifm.field.target_address", EndpointFieldKind.Text, "127.0.0.1", HintKey: "ifm.hint.target_address"),
        new("port", "ifm.field.target_port", EndpointFieldKind.Int, IfmProtocol.DefaultPort.ToString()),
        new("rateHz", "ifm.field.rate_hz", EndpointFieldKind.Double, "60"),
    ];

    public string Kind => KindName;
    public bool IsSource { get; } = isSource;
    public DataType DataType => FaceType.Instance;
    public string KindLabel => L.T("ifm.kind");
    public string Description => L.T(IsSource ? "ifm.description.in" : "ifm.description.out");
    public string ShortLabel => L.T("ifm.short");
    public string DefaultName => L.T(IsSource ? "ifm.default_name.in" : "ifm.default_name.out");
    public IReadOnlyList<EndpointField> Fields => IsSource ? SourceFields : OutputFields;

    public ISource CreateSource(string id, string name, JsonElement settings) =>
        IsSource ? new IfmSource(id, name, settings) : throw new NotSupportedException("This is the iFacialMocap output factory.");

    public IOutput CreateOutput(string id, string name, JsonElement settings) =>
        !IsSource ? new IfmOutput(id, name, settings) : throw new NotSupportedException("This is the iFacialMocap input factory.");

    public int? ListenPort(JsonElement settings) => IsSource ? IfmSourceSettings.FromJson(settings).Port : null;
}

public static class IfmAdapters
{
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(IfmAdapters).Assembly);
        registry.Register(new IfmAdapterFactory(true));
        registry.Register(new IfmAdapterFactory(false));
    }
}
