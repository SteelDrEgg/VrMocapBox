using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.App.Services;

namespace VrMocapBox.App.Endpoints.SteamVr;

/// <summary>SteamVR source: the default pages; the status page warns when SteamVR is not installed or not running.</summary>
public sealed class SteamVrUiModule : IEndpointUiModule
{
    public string Kind => "steamvr";
    public bool IsSource => true;
    public Color? BadgeColor => Color.Parse("#C98A1B");

    public IReadOnlyList<IDetailPage> CreatePages(EndpointUiContext ctx)
    {
        var pages = DefaultPages.For(ctx);
        pages.OfType<StatusPage>().First().Extras.Add(new HintsVm(ctx.Navigator, () => Compute(ctx)));
        return pages;
    }

    public void RegisterViews(PageViewRegistry views) { }

    private static IReadOnlyList<HintItem> Compute(EndpointUiContext ctx) => ctx.Environment.SteamVr switch
    {
        { Installed: false } => [new HintItem(L.T("app.hint.steamvr_not_installed"))],
        { Running: false } => [new HintItem(L.T("app.hint.steamvr_not_running"), new HintButton(L.T("app.nav.start_steamvr"), NavigationTarget.StartSteamVr))],
        _ => [],
    };
}
