using System.Globalization;
using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints;

/// <summary>
/// UI of one endpoint kind (one side): which detail pages it has, the badge color and the details line of its card.
/// New adapters need no module (<see cref="DefaultEndpointUi"/> generates status / settings / routing from the field descriptors).
/// </summary>
public interface IEndpointUiModule
{
    string Kind { get; }
    bool IsSource { get; }

    /// <summary>Badge color of the kind on cards, or null for the neutral default.</summary>
    Color? BadgeColor { get; }

    /// <summary>The tabs in order. Build on <see cref="DefaultPages.For"/> to replace or insert pages.</summary>
    IReadOnlyList<IDetailPage> CreatePages(EndpointUiContext ctx);

    /// <summary>Segments of the second card line (sources: address, outputs fed, channels; outputs: target, Hz, channels).</summary>
    IEnumerable<string> CardDetails(EndpointUiContext ctx) => DefaultCardDetails.For(ctx);

    /// <summary>Registers the views of the page / extra view models this module introduces.</summary>
    void RegisterViews(PageViewRegistry views);
}

/// <summary>The default segments of the card detail line.</summary>
public static class DefaultCardDetails
{
    public static IEnumerable<string> For(EndpointUiContext ctx)
    {
        if (ctx.Source is { } s)
        {
            string address = EndpointInfo.SourceAddress(s, ctx.Host.Registry);
            if (address.Length > 0) yield return address;
            yield return Counted("app.card.outputs", ctx.Routing.CountOutputsFedBy(s.Id));
            yield return Counted("app.card.channels", s.Store.Channels.Count);
        }
        else if (ctx.Output is { } o)
        {
            string target = EndpointInfo.OutputTarget(o);
            if (target.Length > 0) yield return target;
            yield return string.Create(CultureInfo.InvariantCulture, $"{o.RateHz:0.#} Hz");
            yield return Counted("app.card.channels", o.Status.ChannelCount);
        }
    }

    private static string Counted(string key, int count) => L.N(key, count, count);
}
