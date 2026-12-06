using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Vmc;
using VrMocapBox.App.Endpoints.Vmt;

namespace VrMocapBox.App.Endpoints;

/// <summary>Finds the UI module of an endpoint kind (falling back to the default pages) and owns the registry of page views.</summary>
public sealed class EndpointUiRegistry
{
    private readonly Dictionary<(string Kind, bool IsSource), IEndpointUiModule> _modules = new();

    public EndpointUiRegistry()
    {
        DefaultPages.RegisterViews(Views);
    }

    public PageViewRegistry Views { get; } = new();

    /// <summary>The built-in modules. A new adapter with special UI adds one line here.</summary>
    public static EndpointUiRegistry CreateDefault()
    {
        var r = new EndpointUiRegistry();
        r.Register(new VmcUiModule());
        r.Register(new DefaultEndpointUi("vmc", false, Color.Parse("#2E9E6B")));
        r.Register(new VmtUiModule());
        // SteamVR needs no dedicated pages, only a badge color.
        r.Register(new DefaultEndpointUi("steamvr", true, Color.Parse("#C98A1B")));
        return r;
    }

    public void Register(IEndpointUiModule module)
    {
        _modules[(module.Kind, module.IsSource)] = module;
        module.RegisterViews(Views);
    }

    /// <summary>The module of the kind, or a neutral <see cref="DefaultEndpointUi"/>.</summary>
    public IEndpointUiModule Find(string kind, bool isSource)
        => _modules.TryGetValue((kind, isSource), out var m) ? m : new DefaultEndpointUi(kind, isSource);

    /// <summary>Builds the detail host (pages of the endpoint's module) that preselects <paramref name="preferredKey"/> when the endpoint has such a page.</summary>
    public DetailHostVm CreateDetail(EndpointUiContext ctx, string? preferredKey)
        => new(Find(ctx.Kind, ctx.IsSource).CreatePages(ctx), Views, preferredKey);
}
