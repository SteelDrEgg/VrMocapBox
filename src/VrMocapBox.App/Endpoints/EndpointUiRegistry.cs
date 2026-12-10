using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.SteamVr;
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

    private static readonly Color VmcColor = Color.Parse("#2E9E6B");
    private static readonly Color VmbColor = Color.Parse("#1E88A8");
    private static readonly Color IfmColor = Color.Parse("#8E5BC9");
    private static readonly Color PtColor = Color.Parse("#C2588A");
    private static readonly Color VrcftColor = Color.Parse("#B5473A");

    /// <summary>The built-in modules. A new adapter with special UI adds one line here.</summary>
    public static EndpointUiRegistry CreateDefault()
    {
        var r = new EndpointUiRegistry();
        // protocol families share a badge color: VMC green, VMB teal (both sides of every kind)
        foreach (var kind in new[] { "vmc", "vmc-tracker", "vmc-pose", "vmc-face" })
            foreach (bool isSource in new[] { true, false })
                r.Register(new DefaultEndpointUi(kind, isSource, VmcColor));
        foreach (var kind in new[] { "vmb-tracker", "vmb-pose", "vmb-face" })
            foreach (bool isSource in new[] { true, false })
                r.Register(new DefaultEndpointUi(kind, isSource, VmbColor));
        foreach (bool isSource in new[] { true, false })
            r.Register(new DefaultEndpointUi("ifacialmocap", isSource, IfmColor));
        r.Register(new DefaultEndpointUi("papertracker", true, PtColor));
        r.Register(new DefaultEndpointUi("vrcft", true, VrcftColor));
        r.Register(new VmtUiModule());
        r.Register(new SteamVrUiModule());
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
