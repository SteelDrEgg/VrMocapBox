namespace VrMocapBox.Adapters.Vmt;

/// <summary>Why a VMT output cannot reach SteamVR right now (most specific reason first).</summary>
public enum VmtProblem
{
    /// <summary>Driver alive, current and loaded from the expected location.</summary>
    None,
    /// <summary>Nothing known yet, or SteamVR is running with the driver installed but still within <see cref="VmbDriverUiLogic.AliveGraceSeconds"/>.</summary>
    Checking,
    /// <summary>The feedback listener failed (port in use): the driver state cannot be told.</summary>
    FeedbackUnavailable,
    SteamVrNotInstalled,
    /// <summary>The app's bundled driver files are missing (broken app installation).</summary>
    BundleMissing,
    DriverNotInstalled,
    /// <summary>The registered copy differs from the bundled one and the driver is not running.</summary>
    DriverNeedsUpdate,
    SteamVrNotRunning,
    /// <summary>Installed, SteamVR running, but no Alive message for longer than the grace time: SteamVR needs a restart.</summary>
    NoResponse,
    /// <summary>Alive but an old driver version: update the driver, then restart SteamVR.</summary>
    DriverOutdated,
    /// <summary>Alive but loaded from another folder than the expected install folder: restart SteamVR.</summary>
    OtherLocation,
}

/// <summary>Pure diagnosis of the VMB driver / SteamVR situation from the install state and the live driver status.</summary>
public static class VmbDriverDiagnosis
{
    /// <param name="install">Install state of the driver (null = not checked yet).</param>
    /// <param name="runtime">Live status of the driver service.</param>
    /// <param name="steamVrRunningForSeconds">How long SteamVR has been seen running (null = unknown: treated as long enough).</param>
    public static VmtProblem Diagnose(VmbDriverStatus? install, VmbDriverRuntimeStatus runtime, double? steamVrRunningForSeconds = null)
    {
        if (!runtime.ListenerOk) return VmtProblem.FeedbackUnavailable;
        if (runtime.DriverAlive)
        {
            if (install?.ExpectedInstallDir is { } expected && !string.IsNullOrEmpty(runtime.InstallPath) && !VmbDriverUiLogic.SamePath(runtime.InstallPath, expected))
                return VmtProblem.OtherLocation;
            return runtime.DriverOutdated ? VmtProblem.DriverOutdated : VmtProblem.None;
        }
        if (install is null) return VmtProblem.Checking;
        switch (install.State)
        {
            case VmbDriverState.SteamVrNotFound: return VmtProblem.SteamVrNotInstalled;
            case VmbDriverState.BundleMissing: return VmtProblem.BundleMissing;
            case VmbDriverState.NotInstalled: return VmtProblem.DriverNotInstalled;
            case VmbDriverState.NeedsUpdate: return VmtProblem.DriverNeedsUpdate;
        }
        if (!install.SteamVrRunning) return VmtProblem.SteamVrNotRunning;
        return steamVrRunningForSeconds is { } s && s <= VmbDriverUiLogic.AliveGraceSeconds ? VmtProblem.Checking : VmtProblem.NoResponse;
    }

    /// <summary>One-paragraph localized hint: what is wrong and what to do (empty for <see cref="VmtProblem.None"/> and <see cref="VmtProblem.Checking"/>).</summary>
    public static string Text(VmtProblem p, VmbDriverRuntimeStatus runtime) => p switch
    {
        VmtProblem.FeedbackUnavailable => L.F("vmt.problem.feedback_unavailable", runtime.ListenerError ?? ""),
        VmtProblem.SteamVrNotInstalled => L.T("vmt.problem.steamvr_not_installed"),
        VmtProblem.BundleMissing => L.T("vmt.problem.bundle_missing"),
        VmtProblem.DriverNotInstalled => L.T("vmt.problem.driver_not_installed"),
        VmtProblem.DriverNeedsUpdate => L.T("vmt.problem.driver_needs_update"),
        VmtProblem.SteamVrNotRunning => L.T("vmt.problem.steamvr_not_running"),
        VmtProblem.NoResponse => L.T("vmt.problem.no_response"),
        VmtProblem.DriverOutdated => L.T("vmt.problem.driver_outdated"),
        VmtProblem.OtherLocation => L.T("vmt.problem.other_location"),
        _ => "",
    };
}
