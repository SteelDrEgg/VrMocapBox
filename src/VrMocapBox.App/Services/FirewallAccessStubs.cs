using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Services;

/// <summary>No firewall (screenshots, headless runs): the feature is hidden and nothing is read.</summary>
public sealed class NoFirewallAccess : IFirewallAccess
{
    public bool IsSupported => false;
    public string? ProgramPath => null;
    public FirewallStatus Check(IReadOnlyCollection<int> ports) => FirewallStatus.NotSupported;
    public Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default) => Task.FromResult(new FirewallFixOutcome(FirewallFixResult.Unsupported));
}

/// <summary>
/// Smoke test stand-in: starts as "not allowed" for the checked ports (so the hint shows), and the fix succeeds without touching the real
/// firewall or showing a UAC prompt.
/// </summary>
public sealed class SmokeFirewallAccess : IFirewallAccess
{
    private volatile bool _allowed;

    public int AllowCalls { get; private set; }
    public bool IsSupported => true;
    public string? ProgramPath => Path.Combine(AppContext.BaseDirectory, "VrMocapBox.exe");

    public FirewallStatus Check(IReadOnlyCollection<int> ports)
        => new(_allowed ? FirewallVerdict.Allowed : FirewallVerdict.NotAllowed, ports.Order().ToList(), FirewallProfiles.Private, _allowed ? FirewallProfiles.None : FirewallProfiles.Private);

    public Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default)
    {
        AllowCalls++;
        _allowed = true;
        return Task.FromResult(new FirewallFixOutcome(FirewallFixResult.Done));
    }

}

/// <summary>Environment that knows nothing (screenshots, headless runs): no hints, no firewall.</summary>
public sealed class NoEnvironmentState : IEnvironmentState
{
    public SteamVrEnvironment? SteamVr => null;
    public double? SteamVrRunningForSeconds => null;
    public VmbDriverStatus? DriverInstall => null;
    public VmbDriverRuntimeStatus DriverRuntime { get; } = new() { ListenerOk = true };
    public FirewallStatus? Firewall(IReadOnlyCollection<int> ports) => null;
    public IFirewallAccess FirewallAccess { get; } = new NoFirewallAccess();
    public void RefreshNow() { }
    public int Version => 0;
    public void Dispose() { }
}
