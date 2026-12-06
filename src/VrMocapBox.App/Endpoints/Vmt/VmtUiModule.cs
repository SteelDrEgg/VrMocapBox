using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Vmt;

/// <summary>SteamVR (VMT) output: the common status and settings pages (the status page gets the driver hints) and the virtual tracker list as the routing page.</summary>
public sealed class VmtUiModule : IEndpointUiModule
{
    public string Kind => "vmt";
    public bool IsSource => false;
    public Color? BadgeColor => Color.Parse("#5B6CD6");

    public IReadOnlyList<IDetailPage> CreatePages(EndpointUiContext ctx)
    {
        var status = new StatusPage(ctx);
        status.Extras.Add(new VmtDriverHintVm(new VmtOutputService(ctx.Host)));
        return [status, new SettingsPage(ctx), new VmtTrackersPage(ctx)];
    }

    public void RegisterViews(PageViewRegistry views)
    {
        views.Register<VmtTrackersPage>(() => new VmtTrackersView());
        views.Register<VmtDriverHintVm>(() => new VmtDriverHintView());
    }
}
