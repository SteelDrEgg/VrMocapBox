using VrMocapBox.Runtime;

namespace VrMocapBox.App.Services;

/// <summary>No firewall (screenshots, headless runs): the feature is hidden and nothing is read.</summary>
public sealed class NoFirewallAccess : IFirewallAccess
{
    public bool IsSupported => false;
    public string? ProgramPath => null;
    public FirewallStatus Check(IReadOnlyCollection<int> ports) => FirewallStatus.NotSupported;
    public Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default) => Task.FromResult(new FirewallFixOutcome(FirewallFixResult.Unsupported));
    public void OpenNetworkSettings() { }
}

/// <summary>
/// Smoke test stand-in: starts as "not allowed" for UDP 39540 (so the notice shows), and the fix succeeds without touching the real
/// firewall or showing a UAC prompt.
/// </summary>
public sealed class SmokeFirewallAccess : IFirewallAccess
{
    private volatile bool _allowed;

    public int AllowCalls { get; private set; }
    public bool IsSupported => true;
    public string? ProgramPath => Path.Combine(AppContext.BaseDirectory, "VrMocapBox.exe");

    public FirewallStatus Check(IReadOnlyCollection<int> ports)
        => new(_allowed ? FirewallVerdict.Allowed : FirewallVerdict.NotAllowed, [39540], FirewallProfiles.Private, _allowed ? FirewallProfiles.None : FirewallProfiles.Private);

    public Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default)
    {
        AllowCalls++;
        _allowed = true;
        return Task.FromResult(new FirewallFixOutcome(FirewallFixResult.Done));
    }

    public void OpenNetworkSettings() { }
}
