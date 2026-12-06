namespace VrMocapBox.Adapters.Vmt;

/// <summary>Pure presentation logic (localized UI texts, restart decision) for the VMB driver section of the settings dialog.</summary>
public static class VmbDriverUiLogic
{
    /// <summary>Seconds without an Alive message after which an installed driver in a running SteamVR counts as suspicious.</summary>
    public const double AliveGraceSeconds = 10;

    public static string InstallStateText(VmbDriverState state) => state switch
    {
        VmbDriverState.SteamVrNotFound => L.T("vmt.driver.state.steamvr_not_found"),
        VmbDriverState.BundleMissing => L.T("vmt.driver.state.bundle_missing"),
        VmbDriverState.NotInstalled => L.T("vmt.driver.state.not_installed"),
        VmbDriverState.Installed => L.T("vmt.driver.state.installed"),
        VmbDriverState.NeedsUpdate => L.T("vmt.driver.state.needs_update"),
        _ => state.ToString(),
    };

    public static string OutdatedDriverText => L.T("vmt.driver.outdated");

    public static string RuntimeText(VmbDriverRuntimeStatus st)
    {
        if (!st.ListenerOk) return L.F("vmt.driver.runtime.feedback_unavailable", st.ListenerError);
        if (!st.DriverAlive) return L.T("vmt.driver.runtime.not_running");
        string text = L.F("vmt.driver.runtime.running", st.DriverVersion ?? "?");
        return st.DriverOutdated ? L.F("vmt.driver.runtime.running_outdated", text, OutdatedDriverText) : text;
    }

    public static string RoomMatrixText(VmbDriverRuntimeStatus st) => st.MatrixSource switch
    {
        RoomMatrixSource.OpenVr => L.T("vmt.driver.matrix.openvr"),
        RoomMatrixSource.Identity => L.T("vmt.driver.matrix.identity"),
        _ => st.DriverRoomMatrix switch
        {
            DriverRoomMatrixState.Set => L.T("vmt.driver.matrix.set"),
            DriverRoomMatrixState.NotSet => L.T("vmt.driver.matrix.not_set"),
            _ => L.T("vmt.driver.matrix.unknown"),
        },
    };

    /// <summary>Case-insensitive comparison of normalized full paths; false when either is empty or invalid.</summary>
    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            string na = Path.GetFullPath(a).TrimEnd('\\', '/');
            string nb = Path.GetFullPath(b).TrimEnd('\\', '/');
            return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Returns the reason SteamVR should be restarted, or null when no restart is needed.</summary>
    public static string? RestartReason(VmbDriverStatus? install, VmbDriverRuntimeStatus runtime, bool operationRestartPending)
    {
        if (operationRestartPending) return L.T("vmt.driver.restart.registration_changed");
        if (install is null || !install.SteamVrRunning) return null;
        if (runtime.DriverAlive)
        {
            if (install.ExpectedInstallDir is { } expected && !string.IsNullOrEmpty(runtime.InstallPath) && !SamePath(runtime.InstallPath, expected))
                return L.F("vmt.driver.restart.other_location", runtime.InstallPath);
            return null;
        }
        if (install.State == VmbDriverState.Installed && (runtime.SecondsSinceAlive is not { } s || s > AliveGraceSeconds))
            return L.T("vmt.driver.restart.no_response");
        return null;
    }
}
