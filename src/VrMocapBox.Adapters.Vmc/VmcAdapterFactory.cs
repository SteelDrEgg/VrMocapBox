using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Factory for the VMC source (IsSource = true) or the VMC output (IsSource = false).</summary>
public sealed class VmcAdapterFactory : IAdapterFactory, IUdpPortClaim
{
    private static readonly IReadOnlyList<EndpointField> SourceFields =
    [
        new("port", "vmc.field.listen_port", EndpointFieldKind.Int, "39540", IsPort: true),
        new("loopbackOnly", "vmc.field.loopback_only", EndpointFieldKind.Bool, "false"),
    ];

    private static readonly IReadOnlyList<EndpointField> OutputFields =
    [
        new("host", "vmc.field.host", EndpointFieldKind.Text, "127.0.0.1"),
        new("port", "vmc.field.target_port", EndpointFieldKind.Int, "39539", IsPort: true),
        new("rateHz", "vmc.field.rate_hz", EndpointFieldKind.Double, "60"),
        new("sendVelocity", "vmc.field.send_velocity", EndpointFieldKind.Bool, "true"),
    ];

    public VmcAdapterFactory(bool isSource) => IsSource = isSource;

    public string Kind => "vmc";
    public bool IsSource { get; }
    public string KindLabel => L.T(IsSource ? "vmc.kind.source" : "vmc.kind.output");
    public string ShortLabel => L.T(IsSource ? "vmc.short.source" : "vmc.short.output");
    public string DefaultName => L.T(IsSource ? "vmc.default_name.source" : "vmc.default_name.output");
    public IReadOnlyList<EndpointField> Fields => IsSource ? SourceFields : OutputFields;

    public ISource CreateSource(string id, string name, JsonElement settings)
        => IsSource ? new VmcSource(id, name, settings) : throw new NotSupportedException("This factory creates VMC outputs.");

    public IOutput CreateOutput(string id, string name, JsonElement settings)
        => !IsSource ? new VmcOutput(id, name, settings) : throw new NotSupportedException("This factory creates VMC sources.");

    public int? ListenPort(JsonElement settings)
    {
        if (!IsSource) return null;
        int port = VmcSourceSettings.Parse(settings).Port;
        return port > 0 ? port : null;
    }

    public bool IsLoopbackOnly(JsonElement settings) => IsSource && VmcSourceSettings.Parse(settings).LoopbackOnly;
}

public static class VmcAdapters
{
    /// <summary>Registers the VMC source and VMC output factories.</summary>
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(VmcAdapters).Assembly);
        registry.Register(new VmcAdapterFactory(true));
        registry.Register(new VmcAdapterFactory(false));
    }
}
