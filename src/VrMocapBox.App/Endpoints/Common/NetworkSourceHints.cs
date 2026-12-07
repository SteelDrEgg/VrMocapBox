using VrMocapBox.App.Services;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>
/// Hint of something that listens on a UDP port for other computers: the Windows Firewall (or a non-private network) keeps its data out.
/// Receivers get it in the receivers window (<see cref="ForPorts"/>); self-transport sources whose factory is an <see cref="IUdpPortClaim"/>
/// get it on their status page (<see cref="DefaultPages.For"/> adds it; a module with its own pages adds it with
/// <c>status.Extras.Add(NetworkSourceHints.Create(ctx))</c>).
/// </summary>
public static class NetworkSourceHints
{
    public static HintsVm Create(EndpointUiContext ctx) => new(ctx.Navigator, () => Compute(ctx));

    /// <summary>Hint for the given listening ports (read on every refresh, e.g. <c>EndpointInfo.NetworkListenPorts(receiver)</c>).</summary>
    public static HintsVm ForPorts(IEnvironmentState environment, INavigator navigator, Func<IReadOnlyList<int>> ports)
        => new(navigator, () => Compute(environment, ports()));

    private static IReadOnlyList<HintItem> Compute(IEnvironmentState environment, IReadOnlyList<int> ports)
    {
        if (!environment.FirewallAccess.IsSupported || ports.Count == 0) return [];
        if (environment.Firewall(ports) is not { NeedsAttention: true } status) return [];
        return [Firewall(status)];
    }

    /// <summary>The listen port of the source when it is open to the network (null: no port, port 0 or loopback only).</summary>
    public static int? NetworkPort(EndpointUiContext ctx)
    {
        if (ctx.Source is not { } source || ctx.Factory is not IUdpPortClaim claim) return null;
        var settings = source.GetSettings();
        return claim.ListenPort(settings) is int port && port > 0 && !claim.IsLoopbackOnly(settings) ? port : null;
    }

    public static IReadOnlyList<HintItem> Compute(EndpointUiContext ctx)
    {
        return NetworkPort(ctx) is int port ? Compute(ctx.Environment, [port]) : [];
    }

    /// <summary>The structured status (<see cref="FirewallTexts.StatusLines"/>) with the button that helps: the one-click fix on a private
    /// network, else the firewall settings (rules edited by hand).</summary>
    public static HintItem Firewall(FirewallStatus status)
    {
        bool privateNetwork = (status.CurrentProfiles & FirewallEvaluator.TargetProfile) != 0;
        var button = status.CanFix && privateNetwork
            ? new HintButton(L.T("app.nav.allow_firewall"), NavigationTarget.FirewallAllow)
            : new HintButton(L.T("app.nav.firewall_settings"), NavigationTarget.FirewallSettings);
        return new HintItem(string.Join(Environment.NewLine, FirewallTexts.StatusLines(status)), button);
    }
}
