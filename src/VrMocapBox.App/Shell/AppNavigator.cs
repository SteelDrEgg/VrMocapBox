using System.Diagnostics;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Dialogs;
using VrMocapBox.App.Services;
using VrMocapBox.App.Transceivers;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>
/// Opens the navigation targets of the hint buttons and the Tools menu: the SteamVR settings dialog, Steam / Windows pages and the
/// Windows Firewall check / fix flow (confirmation, elevated fix, re-check). The firewall is always read off the UI thread.
/// </summary>
public sealed class AppNavigator : INavigator
{
    /// <summary>Starts SteamVR (app id 250820) through Steam.</summary>
    public const string StartSteamVrUri = "steam://rungameid/250820";
    /// <summary>The firewall page of Windows Security.</summary>
    public const string FirewallSettingsUri = "windowsdefender://network/";

    private readonly IDialogService _dialogs;
    private readonly EngineHost _host;
    private readonly IEnvironmentState _environment;
    private readonly Func<IReadOnlyList<int>> _ports;
    private readonly Action<string> _report;
    private readonly Action<string> _openUri;
    private readonly Action<string, bool> _selectEndpoint;
    private readonly Dictionary<bool, TransceiversVm> _windows = new();
    private int _firewallBusy;

    /// <param name="selectEndpoint">Selects a source (true) / output (false) by id in the main window (users listed in the receivers / transmitters windows).</param>
    /// <param name="ports">The listening UDP ports the firewall check looks at (read on the UI thread).</param>
    /// <param name="report">Shows a one-line result in the title bar status.</param>
    /// <param name="openUri">Opens a URI with the shell (null = <see cref="Process.Start(ProcessStartInfo)"/>; smoke tests record instead).</param>
    public AppNavigator(IDialogService dialogs, EngineHost host, IEnvironmentState environment, Func<IReadOnlyList<int>> ports, Action<string> report,
        Action<string, bool> selectEndpoint, Action<string>? openUri = null)
    {
        _dialogs = dialogs; _host = host; _environment = environment; _ports = ports; _report = report; _selectEndpoint = selectEndpoint;
        _openUri = openUri ?? ShellOpen;
    }

    private static string Title => L.T("app.firewall.title");
    private static string Nl => Environment.NewLine;

    private IFirewallAccess Access => _environment.FirewallAccess;

    public async Task NavigateAsync(NavigationTarget target)
    {
        switch (target)
        {
            case NavigationTarget.SteamVrSettings:
                await _dialogs.ShowSteamVrSettingsAsync(new SteamVrSettingsVm(_dialogs, driver: new VmbDriverVm(_dialogs, new DefaultVmbDriverBackend(VmbDriverInstaller.CreateDefault(), _host.Driver))));
                _environment.RefreshNow();
                break;
            case NavigationTarget.StartSteamVr: _openUri(StartSteamVrUri); break;
            case NavigationTarget.FirewallAllow: await GuardedAsync(FirewallAllowAsync); break;
            case NavigationTarget.FirewallCheck: await GuardedAsync(FirewallCheckAsync); break;
            case NavigationTarget.FirewallSettings: _openUri(FirewallSettingsUri); break;
        }
    }

    /// <summary>Opens (or brings forward) the receivers / transmitters window; the view models live as long as the navigator.</summary>
    public void ShowTransceivers(bool receivers, string? selectId = null)
    {
        if (!_windows.TryGetValue(receivers, out var vm))
        {
            vm = new TransceiversVm(_host, new TransceiverService(_host), _environment, this, receivers, _selectEndpoint);
            _windows[receivers] = vm;
        }
        if (selectId is not null) vm.Select(selectId); else vm.Refresh();
        _dialogs.ShowTransceivers(vm);
    }

    /// <summary>One firewall flow at a time (a second click while a dialog is open does nothing).</summary>
    private async Task GuardedAsync(Func<Task> flow)
    {
        if (Interlocked.Exchange(ref _firewallBusy, 1) != 0) return;
        try { await flow(); }
        finally { Interlocked.Exchange(ref _firewallBusy, 0); }
    }

    private async Task<FirewallStatus> CheckNowAsync()
    {
        var ports = _ports();
        var access = Access;
        return await Task.Run(() => access.Check(ports));
    }

    /// <summary>Tools / Windows Firewall: checks now and shows the result; offers the fix when it helps.</summary>
    private async Task FirewallCheckAsync()
    {
        var s = await CheckNowAsync();
        _environment.RefreshNow();
        if (s.CanFix && (s.CurrentProfiles & FirewallEvaluator.TargetProfile) != 0) { await FixAsync(s, showStatus: true); return; }
        await _dialogs.MessageAsync(Title, FirewallTexts.Summary(s));
    }

    /// <summary>A hint's "Allow" button: fresh check, confirm, run the elevated fix (UAC), re-check.</summary>
    private async Task FirewallAllowAsync()
    {
        var s = await CheckNowAsync();
        if (s.CanFix) await FixAsync(s);
        else
        {
            _environment.RefreshNow();
            await _dialogs.MessageAsync(Title, FirewallTexts.Summary(s));
        }
    }

    private async Task FixAsync(FirewallStatus s, bool showStatus = false)
    {
        if (Access.ProgramPath is not { } path) return;
        string confirm = FirewallTexts.FixConfirmation(s, path);
        if (showStatus) confirm = FirewallTexts.Summary(s) + Nl + Nl + confirm; // the Tools menu has not shown the status yet
        if (!await _dialogs.ConfirmAsync(Title, confirm)) return;
        var outcome = await Access.AllowAsync();
        _report(FirewallTexts.FixResult(outcome));
        if (outcome.Result == FirewallFixResult.Cancelled) return;
        var after = await CheckNowAsync();
        _environment.RefreshNow();
        // success is visible enough (status line, the hint goes away); anything else gets the full picture
        if (outcome.Result == FirewallFixResult.Done && !after.NeedsAttention) return;
        await _dialogs.MessageAsync(Title, FirewallTexts.FixResult(outcome) + Nl + Nl + FirewallTexts.Summary(after));
    }

    private static void ShellOpen(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception) { /* no handler (e.g. Steam not installed): nothing to open */ }
    }
}
