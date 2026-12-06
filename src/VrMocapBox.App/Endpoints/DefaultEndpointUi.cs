using Avalonia.Media;
using VrMocapBox.App.Detail;

namespace VrMocapBox.App.Endpoints;

/// <summary>
/// UI module with the default pages [status, settings, routing]. Used for every kind that has no dedicated module (neutral badge);
/// kinds that only want a badge color (e.g. SteamVR) are registered as <c>new DefaultEndpointUi(kind, isSource, color)</c>.
/// </summary>
public sealed class DefaultEndpointUi(string kind, bool isSource, Color? badgeColor = null) : IEndpointUiModule
{
    public string Kind { get; } = kind;
    public bool IsSource { get; } = isSource;
    public Color? BadgeColor { get; } = badgeColor;

    public IReadOnlyList<IDetailPage> CreatePages(EndpointUiContext ctx) => DefaultPages.For(ctx);

    public void RegisterViews(PageViewRegistry views) { }
}
