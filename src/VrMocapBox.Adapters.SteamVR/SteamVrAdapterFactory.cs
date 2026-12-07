using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.SteamVR;

public sealed class SteamVrAdapterFactory : IAdapterFactory
{
    public const string KindName = "steamvr";

    private static readonly IReadOnlyList<EndpointField> SettingsFields =
    [
        new("rateHz", "steamvr.field.rate_hz", EndpointFieldKind.Double, "60"),
        new("excludeVirtual", "steamvr.field.exclude_virtual", EndpointFieldKind.Bool, "true"),
    ];

    public string Kind => KindName;
    public bool IsSource => true;
    public DataType DataType => TrackerType.Instance;
    public string KindLabel => L.T("steamvr.kind");
    public string Description => L.T("steamvr.description");
    public string ShortLabel => L.T("steamvr.short");
    public string DefaultName => L.T("steamvr.default_name");
    public IReadOnlyList<EndpointField> Fields => SettingsFields;

    public ISource CreateSource(string id, string name, JsonElement settings) => new SteamVrSource(id, name, settings);

    public IOutput CreateOutput(string id, string name, JsonElement settings) =>
        throw new NotSupportedException("SteamVR is a source-only adapter.");
}

public static class SteamVrAdapters
{
    public static void Register(AdapterRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(SteamVrAdapters).Assembly);
        registry.Register(new SteamVrAdapterFactory());
    }
}
