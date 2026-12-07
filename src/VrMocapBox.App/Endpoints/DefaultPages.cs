using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.Core;

namespace VrMocapBox.App.Endpoints;

/// <summary>The standard pages of every endpoint: status, settings, routing. Modules take this list and replace or insert pages.</summary>
public static class DefaultPages
{
    public static List<IDetailPage> For(EndpointUiContext ctx)
    {
        var status = new StatusPage(ctx);
        // sources that listen on a UDP port get the firewall hint
        if (ctx.IsSource && ctx.Factory is IUdpPortClaim) status.Extras.Add(NetworkSourceHints.Create(ctx));
        return
        [
            status,
            new SettingsPage(ctx),
            ctx.IsSource ? new SourceRoutingPage(ctx) : new OutputRoutingPage(ctx),
        ];
    }

    /// <summary>Registers the views of the common pages.</summary>
    public static void RegisterViews(PageViewRegistry views)
    {
        views.Register<StatusPage>(() => new StatusPageView());
        views.Register<HintsVm>(() => new HintsView());
        views.Register<SettingsPage>(() => new SettingsPageView());
        views.Register<SourceRoutingPage>(() => new SourceRoutingView());
        views.Register<OutputRoutingPage>(() => new OutputRoutingView());
    }
}
