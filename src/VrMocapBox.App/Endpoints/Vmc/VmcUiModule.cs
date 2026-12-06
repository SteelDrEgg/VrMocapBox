using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Common;

namespace VrMocapBox.App.Endpoints.Vmc;

/// <summary>VMC receiver: the default pages plus, after routing, a page listing the unrecognised OSC addresses.</summary>
public sealed class VmcUiModule : IEndpointUiModule
{
    public string Kind => "vmc";
    public bool IsSource => true;
    public Color? BadgeColor => Color.Parse("#2E9E6B");

    public IReadOnlyList<IDetailPage> CreatePages(EndpointUiContext ctx)
    {
        var pages = DefaultPages.For(ctx);
        pages.Add(new UnknownAddressesPage(ctx.Source!));
        return pages;
    }

    public void RegisterViews(PageViewRegistry views) => views.Register<UnknownAddressesPage>(() => new UnknownAddressesPageView());
}
