using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.Vmt;

public sealed class VmtAdapterFactory(Func<VmbDriverService?>? driverProvider = null) : IAdapterFactory
{
    public const string KindName = "vmt";

    private static readonly Lazy<IReadOnlyList<EndpointField>> SettingsFields = new(() =>
    [
        new("rateHz", "vmt.field.rate_hz", EndpointFieldKind.Double, "60"),
        new("space", "vmt.field.space", EndpointFieldKind.Choice, "room",
            [new("room", "vmt.choice.space_room"), new("raw", "vmt.choice.space_raw")]),
        new("deviceType", "vmt.field.device_type", EndpointFieldKind.IntChoice, "1",
            VmtUiLogic.TypeOptions().Select(t => new EndpointChoice(t.Type.ToString(), VmtUiLogic.TypeOptionKey(t.Type))).ToList()),
    ]);

    public string Kind => KindName;
    public bool IsSource => false;
    public DataType DataType => TrackerType.Instance;
    public string KindLabel => L.T("vmt.kind");
    public string Description => L.T("vmt.description");
    public string ShortLabel => L.T("vmt.short");
    public string DefaultName => L.T("vmt.default_name");
    public IReadOnlyList<EndpointField> Fields => SettingsFields.Value;

    public ISource CreateSource(string id, string name, JsonElement settings) =>
        throw new NotSupportedException("The SteamVR output (VMT) is an output only.");
    public IOutput CreateOutput(string id, string name, JsonElement settings) => new VmtOutput(id, name, settings, driverProvider?.Invoke());
}

/// <summary>Keeps the tracker rows of all VMT outputs in step with the routing table.</summary>
public sealed class VmtRouteObserver : IRouteObserver
{
    public void OnRoutesChanged(Engine engine) => VmtOutput.SyncAll(engine);
}

public static class VmtAdapters
{
    /// <summary>Registers the VMT output factory and the route observer that syncs tracker rows. <paramref name="driverProvider"/> is called whenever an output is created.</summary>
    public static void Register(AdapterRegistry registry, Func<VmbDriverService?>? driverProvider = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Loc.RegisterAssembly(typeof(VmtAdapters).Assembly);
        registry.Register(new VmtAdapterFactory(driverProvider));
        registry.AddRouteObserver(new VmtRouteObserver());
    }
}
