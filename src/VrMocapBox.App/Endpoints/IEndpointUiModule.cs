using System.Globalization;
using Avalonia.Media;
using VrMocapBox.App.Detail;
using VrMocapBox.Core;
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

    /// <summary>Segments of the second card line (type first; sources: address, outputs fed, entries; outputs: target, Hz, entries).</summary>
    IEnumerable<string> CardDetails(EndpointUiContext ctx) => DefaultCardDetails.For(ctx);

    /// <summary>Registers the views of the page / extra view models this module introduces.</summary>
    void RegisterViews(PageViewRegistry views);
}

/// <summary>The default segments of the card detail line: the data type, where it gets / sends its data (transceiver alias, address), routes and entries.</summary>
public static class DefaultCardDetails
{
    public static IEnumerable<string> For(EndpointUiContext ctx)
    {
        yield return ctx.Factory.DataType.Label;
        if (ctx.Source is { } s)
        {
            string address = EndpointInfo.SourceAddress(ctx.Host.Engine, s, ctx.Host.Registry);
            if (address.Length > 0) yield return address;
            yield return Counted("app.card.outputs", ctx.Routing.CountOutputsFedBy(s.Id));
            yield return Counted("app.card.entries", s.Frames.Entries.Count);
        }
        else if (ctx.Output is { } o)
        {
            string target = EndpointInfo.OutputTarget(ctx.Host.Engine, o);
            if (target.Length > 0) yield return target;
            if (OutputRates.RateHz(ctx.Host.Engine, o) is double hz) yield return string.Create(CultureInfo.InvariantCulture, $"{hz:0.#} Hz");
            yield return Counted("app.card.entries", o.Status.EntryCount);
        }
    }

    private static string Counted(string key, int count) => L.N(key, count, count);
}

/// <summary>The send rate of an output: its own (<see cref="IScheduledOutput"/>) or the one of its transmitter; null when it has neither.</summary>
public static class OutputRates
{
    public static double? RateHz(Engine engine, IOutput o)
    {
        if (o is IScheduledOutput s) return s.RateHz;
        return engine.TransmitterOf(o.Id) is { } id && engine.FindTransmitter(id) is { } t ? t.Settings.RateHz : null;
    }
}
