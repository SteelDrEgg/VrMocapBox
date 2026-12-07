using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.App.Services;

namespace VrMocapBox.App.Endpoints.Vmt;

/// <summary>The hint of a VMT output: the precise reason SteamVR does not get the trackers (<see cref="VmbDriverDiagnosis"/>) and the button that helps.</summary>
public static class VmtHints
{
    public static HintsVm Create(EndpointUiContext ctx) => new(ctx.Navigator, () => Compute(ctx));

    public static IReadOnlyList<HintItem> Compute(EndpointUiContext ctx)
    {
        var env = ctx.Environment;
        var runtime = env.DriverRuntime;
        var problem = VmbDriverDiagnosis.Diagnose(env.DriverInstall, runtime, env.SteamVrRunningForSeconds);
        string text = VmbDriverDiagnosis.Text(problem, runtime);
        if (text.Length == 0) return [];
        return [new HintItem(text, Buttons(problem))];
    }

    private static HintButton[] Buttons(VmtProblem problem) => problem switch
    {
        VmtProblem.DriverNotInstalled or VmtProblem.DriverNeedsUpdate or VmtProblem.DriverOutdated or VmtProblem.NoResponse or VmtProblem.OtherLocation
            => [new(L.T("app.nav.steamvr_settings"), NavigationTarget.SteamVrSettings)],
        VmtProblem.SteamVrNotRunning => [new(L.T("app.nav.start_steamvr"), NavigationTarget.StartSteamVr)],
        _ => [],
    };
}
