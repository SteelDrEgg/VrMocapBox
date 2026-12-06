using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Services;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>
/// The Windows Firewall notice under the title bar and the Tools / Windows Firewall command. The read-only check runs off the UI thread
/// when the app starts, whenever the UDP ports the sources listen on change and, while the notice is visible, every ~10 s (so allowing
/// the app in the Windows prompt or switching the network to private makes it disappear). All texts come from <see cref="FirewallTexts"/>.
/// The notice only appears when a source listens for other computers (<see cref="EndpointInfo.NetworkListenPorts"/>).
/// </summary>
public sealed partial class FirewallVm : ObservableObject
{
    private const int RecheckSlowTicks = 20; // the shell's slow tick is ~2 Hz

    private readonly IFirewallAccess _access;
    private readonly IDialogService _dialogs;
    private readonly Func<IReadOnlyList<int>> _ports;
    private readonly Action<string> _report;
    private readonly Action _onDismiss;
    private IReadOnlyList<int>? _checkedPorts;
    private bool _checking;
    private int _slowTicks;

    /// <param name="ports">The listening UDP ports to check (read on the UI thread).</param>
    /// <param name="report">Shows a one-line result in the title bar status.</param>
    /// <param name="dismissed">The user chose "don't show again" earlier (the menu command keeps working).</param>
    /// <param name="onDismiss">Remembers "don't show again".</param>
    public FirewallVm(IFirewallAccess access, IDialogService dialogs, Func<IReadOnlyList<int>> ports, Action<string> report, bool dismissed, Action onDismiss)
    {
        _access = access; _dialogs = dialogs; _ports = ports; _report = report; _onDismiss = onDismiss;
        IsDismissed = dismissed;
    }

    /// <summary>False when there is no Windows Firewall: the menu item is hidden and nothing is checked.</summary>
    public bool IsSupported => _access.IsSupported;

    public bool IsDismissed { get; private set; }

    /// <summary>Result of the last check (null before the first one finished).</summary>
    public FirewallStatus? Status { get; private set; }

    [ObservableProperty] private bool _showNotice;
    [ObservableProperty] private string _noticeText = "";
    [ObservableProperty] private bool _canFix;
    [ObservableProperty] private bool _canOpenNetworkSettings;

    private static string Title => L.T("app.firewall.title");
    private static string Nl => Environment.NewLine;

    /// <summary>Called from the shell's slow tick: re-checks when the listening ports changed, and periodically while the notice is shown.</summary>
    public void Tick()
    {
        if (!IsSupported) return;
        bool portsChanged = _checkedPorts is null || !_ports().SequenceEqual(_checkedPorts);
        if (portsChanged || ShowNotice && ++_slowTicks >= RecheckSlowTicks) _ = RefreshAsync();
    }

    /// <summary>Background check that only updates the notice (skipped while another check runs).</summary>
    public async Task RefreshAsync()
    {
        if (!IsSupported || _checking) return;
        _checking = true;
        try { await CheckNowAsync(); }
        finally { _checking = false; }
    }

    private async Task<FirewallStatus> CheckNowAsync()
    {
        _slowTicks = 0;
        var ports = _ports();
        _checkedPorts = ports;
        var status = await Task.Run(() => _access.Check(ports));
        Apply(status);
        return status;
    }

    private void Apply(FirewallStatus s)
    {
        Status = s;
        NoticeText = FirewallTexts.Notice(s);
        CanFix = s.CanFix;
        CanOpenNetworkSettings = s.Verdict == FirewallVerdict.NonPrivateNetwork;
        ShowNotice = !IsDismissed && s.NeedsAttention && s.Ports.Count > 0;
    }

    /// <summary>The notice caches a localized text: rebuild it after a language switch.</summary>
    public void Relabel()
    {
        if (Status is { } s) NoticeText = FirewallTexts.Notice(s);
    }

    /// <summary>Tools / Windows Firewall: checks now and shows the result; offers the fix (or the network settings) when they help.</summary>
    [RelayCommand]
    private async Task Check()
    {
        var s = await CheckNowAsync();
        if (s.CanFix) { await FixAsync(s); return; }
        string summary = FirewallTexts.Summary(s, _access.ProgramPath);
        if (s.Verdict == FirewallVerdict.NonPrivateNetwork)
        {
            if (await _dialogs.ConfirmAsync(Title, summary + Nl + Nl + L.T("app.firewall.open_network_settings_question"))) _access.OpenNetworkSettings();
            return;
        }
        await _dialogs.MessageAsync(Title, summary);
    }

    /// <summary>The notice's "Allow" button: confirm, run the elevated fix (UAC), re-check.</summary>
    [RelayCommand]
    private async Task Fix()
    {
        var s = await CheckNowAsync();
        if (s.CanFix) await FixAsync(s);
        else await _dialogs.MessageAsync(Title, FirewallTexts.Summary(s, _access.ProgramPath));
    }

    private async Task FixAsync(FirewallStatus s)
    {
        if (_access.ProgramPath is not { } path) return;
        if (!await _dialogs.ConfirmAsync(Title, FirewallTexts.Notice(s) + Nl + Nl + FirewallTexts.FixConfirmation(s, path))) return;
        var outcome = await _access.AllowAsync();
        _report(FirewallTexts.FixResult(outcome));
        if (outcome.Result == FirewallFixResult.Cancelled) return;
        var after = await CheckNowAsync();
        // success is visible enough (status line, the notice disappears); anything else gets the full picture
        if (outcome.Result == FirewallFixResult.Done && !after.NeedsAttention) return;
        await _dialogs.MessageAsync(Title, FirewallTexts.FixResult(outcome) + Nl + Nl + FirewallTexts.Summary(after, path));
    }

    [RelayCommand]
    private void OpenNetworkSettings() => _access.OpenNetworkSettings();

    /// <summary>"Don't show again": hides the notice now and on later starts (remembered in the preferences).</summary>
    [RelayCommand]
    private void Dismiss()
    {
        IsDismissed = true;
        ShowNotice = false;
        _onDismiss();
    }
}
