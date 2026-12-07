using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.PaperTracker;

/// <summary>Factory of the PaperTracker input (face type, own UDP I/O). PaperTracker only sends, so there is no output.</summary>
public sealed class PtAdapterFactory : IAdapterFactory, IUdpPortClaim
{
    public const string KindName = "papertracker";

    private static readonly IReadOnlyList<EndpointField> SourceFields =
    [
        new("port", "pt.field.listen_port", EndpointFieldKind.Int, PtSourceSettings.DefaultPort.ToString(), HintKey: "pt.hint.listen_port", IsPort: true),
    ];

    public string Kind => KindName;
    public bool IsSource => true;
    public DataType DataType => FaceType.Instance;
    public string KindLabel => L.T("pt.kind");
    public string Description => L.T("pt.description");
    public string ShortLabel => L.T("pt.short");
    public string DefaultName => L.T("pt.default_name");
    public IReadOnlyList<EndpointField> Fields => SourceFields;

    public ISource CreateSource(string id, string name, JsonElement settings) => new PtSource(id, name, settings);

    public IOutput CreateOutput(string id, string name, JsonElement settings) =>
        throw new NotSupportedException("PaperTracker is an input only.");

    public int? ListenPort(JsonElement settings) => PtSourceSettings.FromJson(settings).Port;
}

public static class PtAdapters
{
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(PtAdapters).Assembly);
        registry.Register(new PtAdapterFactory());
    }
}
