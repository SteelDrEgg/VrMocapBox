using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Services;

namespace VrMocapBox.App.Dialogs;

/// <summary>Seam over the installer and the runtime service so the VM can be driven by fakes.</summary>
public interface IVmbDriverBackend
{
    VmbDriverStatus GetStatus();
    VmbDriverOperationResult Install();
    VmbDriverOperationResult Uninstall();
    VmbDriverRuntimeStatus GetRuntime();
    bool IsSteamVrRunning();
}

public sealed class DefaultVmbDriverBackend(VmbDriverInstaller installer, VmbDriverService service) : IVmbDriverBackend
{
    public VmbDriverStatus GetStatus() => installer.GetStatus();
    public VmbDriverOperationResult Install() => installer.Install();
    public VmbDriverOperationResult Uninstall() => installer.Uninstall();
    public VmbDriverRuntimeStatus GetRuntime() => service.Status;
    public bool IsSteamVrRunning() => SteamVrSettingsEditor.IsSteamVrRunning();
}

/// <summary>"VMB driver" section of the SteamVR settings dialog: install state, runtime state and install/uninstall.</summary>
public sealed partial class VmbDriverVm : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly IVmbDriverBackend _backend;
    private VmbDriverStatus? _install;
    private bool _restartPending;

    public VmbDriverVm(IDialogService dialogs, IVmbDriverBackend backend)
    {
        _dialogs = dialogs; _backend = backend;
        RefreshInstall();
    }

    [ObservableProperty] private string _installState = "";
    [ObservableProperty] private string _installDir = "";
    [ObservableProperty] private string _registeredText = "";
    [ObservableProperty] private bool _hasRegisteredText;
    [ObservableProperty] private string _runtimeState = "";
    [ObservableProperty] private string _roomMatrix = "";
    [ObservableProperty] private bool _hasRoomMatrix;
    [ObservableProperty] private string _providerError = "";
    [ObservableProperty] private bool _hasProviderError;
    [ObservableProperty] private string _restartText = "";
    [ObservableProperty] private bool _showRestart;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _installLabel = L.T("app.driver.install");
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _canInstall;
    [ObservableProperty] private bool _canUninstall;

    /// <summary>Re-reads the install state (touches the file system; cheap enough for user-triggered refreshes).</summary>
    [RelayCommand]
    public void Refresh() => RefreshInstall();

    private void RefreshInstall()
    {
        try { _install = _backend.GetStatus(); }
        catch (Exception ex) { _install = null; InstallState = L.F("app.driver.read_failed", ex.Message); }
        if (_install is { } st)
        {
            InstallState = VmbDriverUiLogic.InstallStateText(st.State);
            InstallDir = st.ExpectedInstallDir ?? st.InstallRoot;
            var lines = st.RegisteredVmb.Select(r => r.Path + (r.Exists ? "" : L.T("app.driver.dir_missing")) + (r.UnderInstallRoot ? "" : L.T("app.driver.other_location"))).ToList();
            bool relevant = st.State == VmbDriverState.NeedsUpdate || (lines.Count > 0 && st.State != VmbDriverState.Installed);
            RegisteredText = relevant && lines.Count > 0 ? L.T("app.driver.registered_header") + Environment.NewLine + string.Join(Environment.NewLine, lines) : "";
            HasRegisteredText = RegisteredText.Length > 0;
            InstallLabel = L.T(st.State == VmbDriverState.NeedsUpdate ? "app.driver.update" : "app.driver.install");
        }
        else { InstallDir = ""; RegisteredText = ""; HasRegisteredText = false; }
        RefreshRuntime();
    }

    /// <summary>Cheap, no file system access besides the process check; safe to call from a UI timer.</summary>
    public void RefreshRuntime()
    {
        var rt = _backend.GetRuntime();
        RuntimeState = VmbDriverUiLogic.RuntimeText(rt);
        RoomMatrix = rt.ListenerOk && rt.DriverAlive ? VmbDriverUiLogic.RoomMatrixText(rt) : "";
        HasRoomMatrix = RoomMatrix.Length > 0;
        ProviderError = rt.ProviderError ?? "";
        HasProviderError = ProviderError.Length > 0;

        var install = _install is null ? null : _install with { SteamVrRunning = _backend.IsSteamVrRunning() };
        string? reason = VmbDriverUiLogic.RestartReason(install, rt, _restartPending);
        RestartText = reason is null ? "" : L.F("app.driver.restart_needed", reason);
        ShowRestart = reason is not null;

        var state = _install?.State;
        CanInstall = !IsBusy && state is VmbDriverState.NotInstalled or VmbDriverState.NeedsUpdate or VmbDriverState.Installed;
        CanUninstall = !IsBusy && _install is { RegisteredVmb.Count: > 0 };
    }

    partial void OnIsBusyChanged(bool value) => RefreshRuntime();

    /// <summary>The texts of one install / update / uninstall operation.</summary>
    private sealed record Operation(string Verb, string Confirm, string Working, string Done, string Failed);

    private Operation InstallOperation => _install?.State == VmbDriverState.NeedsUpdate
        ? new(L.T("app.driver.update"), L.T("app.driver.install_confirm"), L.T("app.driver.working_update"), L.T("app.driver.done_update"), L.T("app.driver.failed_update"))
        : new(L.T("app.driver.install"), L.T("app.driver.install_confirm"), L.T("app.driver.working_install"), L.T("app.driver.done_install"), L.T("app.driver.failed_install"));

    private static Operation UninstallOperation
        => new(L.T("app.driver.uninstall"), L.T("app.driver.uninstall_confirm"), L.T("app.driver.working_uninstall"), L.T("app.driver.done_uninstall"), L.T("app.driver.failed_uninstall"));

    [RelayCommand]
    private Task InstallDriver() => RunAsync(InstallOperation, () => _backend.Install());

    [RelayCommand]
    private Task UninstallDriver() => RunAsync(UninstallOperation, () => _backend.Uninstall());

    private async Task RunAsync(Operation op, Func<VmbDriverOperationResult> run)
    {
        if (IsBusy) return;
        string nl = Environment.NewLine;
        if (!await _dialogs.ConfirmAsync(L.F("app.driver.op_title", op.Verb), op.Confirm + nl + nl + L.T("app.driver.confirm_tail"))) return;
        IsBusy = true;
        Message = op.Working;
        try
        {
            var res = await Task.Run(run);
            var lines = new List<string>(res.Messages) { res.Success ? op.Done : op.Failed };
            if (res.Leftovers.Count > 0)
            {
                lines.Add(L.T("app.driver.leftovers"));
                lines.AddRange(res.Leftovers);
            }
            Message = string.Join(nl, lines);
            if (res.RestartRequired) _restartPending = true;
        }
        catch (Exception ex) { Message = op.Failed + " " + ex.Message; }
        finally { IsBusy = false; }
        RefreshInstall();
    }
}
