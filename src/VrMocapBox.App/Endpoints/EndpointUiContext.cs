using VrMocapBox.App.Services;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints;

/// <summary>Everything a UI module needs to build the pages of one endpoint. Module-specific services (e.g. <c>VmtOutputService</c>) are created by the module.</summary>
public sealed class EndpointUiContext(EngineHost host, RoutingService routing, IDialogService dialogs, IEnvironmentState environment, INavigator navigator, bool isSource, string id, ISource? source, IOutput? output, IAdapterFactory factory)
{
    public EngineHost Host { get; } = host;
    public RoutingService Routing { get; } = routing;
    public IDialogService Dialogs { get; } = dialogs;
    /// <summary>Read-only facts about SteamVR, the VMB driver and the firewall (hints read them; reading never blocks).</summary>
    public IEnvironmentState Environment { get; } = environment;
    /// <summary>Opens the targets of hint buttons.</summary>
    public INavigator Navigator { get; } = navigator;
    public bool IsSource { get; } = isSource;
    public string Id { get; } = id;
    /// <summary>The source (when <see cref="IsSource"/>).</summary>
    public ISource? Source { get; } = source;
    /// <summary>The output (when not <see cref="IsSource"/>).</summary>
    public IOutput? Output { get; } = output;
    public IAdapterFactory Factory { get; } = factory;

    public string Kind => Factory.Kind;
    public string Name => Source?.Name ?? Output?.Name ?? Id;

    public static EndpointUiContext ForSource(EngineHost host, RoutingService routing, IDialogService dialogs, IEnvironmentState environment, INavigator navigator, ISource source)
        => new(host, routing, dialogs, environment, navigator, true, source.Id, source, null, host.Registry.Find(source.Kind, true)!);

    public static EndpointUiContext ForOutput(EngineHost host, RoutingService routing, IDialogService dialogs, IEnvironmentState environment, INavigator navigator, IOutput output)
        => new(host, routing, dialogs, environment, navigator, false, output.Id, null, output, host.Registry.Find(output.Kind, false)!);
}
