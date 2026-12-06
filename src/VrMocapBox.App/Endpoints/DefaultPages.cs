using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Common;

namespace VrMocapBox.App.Endpoints;

/// <summary>The standard pages of every endpoint: status, settings, routing. Modules take this list and replace or insert pages.</summary>
public static class DefaultPages
{
    public static List<IDetailPage> For(EndpointUiContext ctx) =>
    [
        new StatusPage(ctx),
        new SettingsPage(ctx),
        ctx.IsSource ? new SourceRoutingPage(ctx) : new OutputRoutingPage(ctx),
    ];

    /// <summary>Registers the views of the common pages.</summary>
    public static void RegisterViews(PageViewRegistry views)
    {
        views.Register<StatusPage>(() => new StatusPageView());
        views.Register<SettingsPage>(() => new SettingsPageView());
        views.Register<SourceRoutingPage>(() => new SourceRoutingView());
        views.Register<OutputRoutingPage>(() => new OutputRoutingView());
    }
}
