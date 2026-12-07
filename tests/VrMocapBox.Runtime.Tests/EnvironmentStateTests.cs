using System.Diagnostics;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class EnvironmentStateTests
{
    private sealed class FakeFirewall : IFirewallAccess
    {
        public List<int[]> Checks { get; } = [];
        public Func<IReadOnlyCollection<int>, FirewallStatus>? Handler { get; set; }
        public bool IsSupported => true;
        public string? ProgramPath => @"C:\app.exe";
        public FirewallStatus Check(IReadOnlyCollection<int> ports)
        {
            Checks.Add(ports.ToArray());
            return Handler?.Invoke(ports) ?? new FirewallStatus(FirewallVerdict.Allowed, ports.ToList());
        }
        public Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default) => Task.FromResult(new FirewallFixOutcome(FirewallFixResult.Done));
    }

    private sealed class Rig : IDisposable
    {
        public long Now;
        public readonly FakeFirewall Firewall = new();
        public int InstallCalls, RunningCalls;
        public VmbDriverState State = VmbDriverState.Installed;
        public bool Running = true;
        public bool ThrowInstall, ThrowRunning;
        public readonly EnvironmentState Env;

        public Rig(EnvironmentStateOptions? options = null)
        {
            Env = new EnvironmentState(Firewall,
                () => throw new InvalidOperationException("no driver in tests"),
                () =>
                {
                    InstallCalls++;
                    if (ThrowInstall) throw new IOException("install");
                    return new VmbDriverStatus(State, false, null, null, "b", null, "r", null, []);
                },
                () =>
                {
                    RunningCalls++;
                    if (ThrowRunning) throw new IOException("running");
                    return Running;
                },
                options ?? new EnvironmentStateOptions { StartTimer = false, Clock = () => Now });
        }

        public void Advance(double seconds) => Now += (long)(seconds * Stopwatch.Frequency);
        public void Dispose() => Env.Dispose();
    }

    [Fact]
    public void NothingIsComputedBeforeAGetterWasRead()
    {
        using var rig = new Rig();
        rig.Env.Tick();
        rig.Advance(30);
        rig.Env.Tick();
        Assert.Equal(0, rig.InstallCalls);
        Assert.Equal(0, rig.RunningCalls);
        Assert.Empty(rig.Firewall.Checks);
        Assert.Equal(0, rig.Env.Version);
    }

    [Fact]
    public void SteamVr_IsNullUntilTheFirstTick_ThenDerivedFromInstallAndRunning()
    {
        using var rig = new Rig();
        Assert.Null(rig.Env.SteamVr);
        rig.Env.Tick();
        Assert.Equal(new SteamVrEnvironment(true, true), rig.Env.SteamVr);
        Assert.Equal(VmbDriverState.Installed, rig.Env.DriverInstall!.State);

        rig.State = VmbDriverState.SteamVrNotFound;
        rig.Running = false;
        rig.Advance(6);
        rig.Env.Tick();
        Assert.Equal(new SteamVrEnvironment(false, false), rig.Env.SteamVr);
    }

    [Fact]
    public void DriverInstall_AloneDoesNotCheckWhetherSteamVrRuns()
    {
        using var rig = new Rig();
        Assert.Null(rig.Env.DriverInstall);
        rig.Env.Tick();
        Assert.NotNull(rig.Env.DriverInstall);
        Assert.Equal(1, rig.InstallCalls);
        Assert.Equal(0, rig.RunningCalls);
    }

    [Fact]
    public void RefreshesFollowTheirIntervals()
    {
        using var rig = new Rig();
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        Assert.Equal((1, 1), (rig.InstallCalls, rig.RunningCalls));

        rig.Advance(1);
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        Assert.Equal((1, 1), (rig.InstallCalls, rig.RunningCalls));

        rig.Advance(1.5); // 2.5 s: running (2 s) is due, install (5 s) is not
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        Assert.Equal((1, 2), (rig.InstallCalls, rig.RunningCalls));

        rig.Advance(3); // 5.5 s
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        Assert.Equal((2, 3), (rig.InstallCalls, rig.RunningCalls));
    }

    [Fact]
    public void RefreshingStopsWhenNothingReadsAnymore_AndResumesOnRead()
    {
        using var rig = new Rig();
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        rig.Advance(20); // beyond the 15 s demand window
        rig.Env.Tick();
        Assert.Equal((1, 1), (rig.InstallCalls, rig.RunningCalls));

        Assert.Null(rig.Env.SteamVr); // stale running state was dropped
        rig.Env.Tick();
        Assert.NotNull(rig.Env.SteamVr);
        Assert.Equal((2, 2), (rig.InstallCalls, rig.RunningCalls));
    }

    [Fact]
    public void SteamVrRunningForSeconds_CountsFromFirstSeenRunning_AndResets()
    {
        using var rig = new Rig();
        Assert.Null(rig.Env.SteamVrRunningForSeconds);
        rig.Env.Tick();
        Assert.Equal(0, rig.Env.SteamVrRunningForSeconds!.Value, 3);
        rig.Advance(4);
        rig.Env.Tick();
        Assert.Equal(4, rig.Env.SteamVrRunningForSeconds!.Value, 3);

        rig.Running = false;
        rig.Advance(2);
        rig.Env.Tick();
        Assert.Null(rig.Env.SteamVrRunningForSeconds);

        rig.Running = true;
        rig.Advance(2);
        rig.Env.Tick();
        Assert.Equal(0, rig.Env.SteamVrRunningForSeconds!.Value, 3);
    }

    [Fact]
    public void ProviderExceptions_KeepTheOldSnapshot()
    {
        using var rig = new Rig();
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        rig.ThrowInstall = rig.ThrowRunning = true;
        rig.Running = false;
        rig.Advance(6);
        _ = rig.Env.SteamVr;
        rig.Env.Tick();
        Assert.Equal(new SteamVrEnvironment(true, true), rig.Env.SteamVr);
        Assert.Equal(2, rig.InstallCalls);
    }

    [Fact]
    public void ProviderException_BeforeTheFirstSnapshot_LeavesItNull()
    {
        using var rig = new Rig { ThrowInstall = true };
        _ = rig.Env.DriverInstall;
        rig.Env.Tick();
        Assert.Null(rig.Env.DriverInstall);
    }

    [Fact]
    public void DriverRuntime_NeverThrows()
    {
        using var rig = new Rig();
        var st = rig.Env.DriverRuntime;
        Assert.False(st.ListenerOk);
        Assert.Contains("no driver", st.ListenerError);
    }

    [Fact]
    public void Firewall_IsPerPortSet_AndOrderInsensitive()
    {
        using var rig = new Rig();
        Assert.Null(rig.Env.Firewall([39540, 39541]));
        Assert.Null(rig.Env.Firewall([39540]));
        rig.Env.Tick();
        Assert.Equal(2, rig.Firewall.Checks.Count);

        var both = rig.Env.Firewall([39541, 39540]);
        Assert.NotNull(both);
        Assert.Equal([39540, 39541], both.Ports);
        Assert.Equal([39540], rig.Env.Firewall([39540])!.Ports);
        Assert.Equal(2, rig.Firewall.Checks.Count); // reading again does not check again
    }

    [Fact]
    public void Firewall_EmptyPortSetIsNeverChecked()
    {
        using var rig = new Rig();
        Assert.Null(rig.Env.Firewall([]));
        rig.Env.Tick();
        Assert.Empty(rig.Firewall.Checks);
    }

    [Fact]
    public void Firewall_RechecksPeriodically_AndDropsEntriesThatAreNotRead()
    {
        using var rig = new Rig();
        _ = rig.Env.Firewall([1]);
        rig.Env.Tick();
        rig.Advance(5);
        _ = rig.Env.Firewall([1]);
        rig.Env.Tick();
        Assert.Single(rig.Firewall.Checks);
        rig.Advance(6); // 11 s since the check
        _ = rig.Env.Firewall([1]);
        rig.Env.Tick();
        Assert.Equal(2, rig.Firewall.Checks.Count);

        rig.Advance(16); // not read for longer than the demand window
        rig.Env.Tick();
        Assert.Equal(2, rig.Firewall.Checks.Count);
        Assert.Null(rig.Env.Firewall([1])); // entry was dropped; the read registers demand again
        rig.Env.Tick();
        Assert.Equal(3, rig.Firewall.Checks.Count);
    }

    [Fact]
    public void Firewall_ProviderException_BecomesFailedStatus()
    {
        using var rig = new Rig();
        rig.Firewall.Handler = _ => throw new InvalidOperationException("boom");
        _ = rig.Env.Firewall([7]);
        rig.Env.Tick();
        var st = rig.Env.Firewall([7])!;
        Assert.Equal(FirewallVerdict.Unknown, st.Verdict);
        Assert.Equal("boom", st.Error);
        Assert.Equal([7], st.Ports);
    }

    [Fact]
    public void RefreshNow_ForcesTheNextTickToRefreshEverythingInDemand()
    {
        using var rig = new Rig();
        _ = rig.Env.SteamVr;
        _ = rig.Env.Firewall([5]);
        rig.Env.Tick();
        Assert.Equal((1, 1, 1), (rig.InstallCalls, rig.RunningCalls, rig.Firewall.Checks.Count));

        rig.Env.Tick(); // nothing due
        Assert.Equal((1, 1, 1), (rig.InstallCalls, rig.RunningCalls, rig.Firewall.Checks.Count));

        rig.Env.RefreshNow();
        _ = rig.Env.SteamVr;
        _ = rig.Env.Firewall([5]);
        rig.Env.Tick();
        Assert.Equal((2, 2, 2), (rig.InstallCalls, rig.RunningCalls, rig.Firewall.Checks.Count));
        rig.Env.Tick();
        Assert.Equal((2, 2, 2), (rig.InstallCalls, rig.RunningCalls, rig.Firewall.Checks.Count));
    }

    [Fact]
    public void Version_ChangesOnlyWhenASnapshotChanges()
    {
        using var rig = new Rig();
        _ = rig.Env.SteamVr;
        _ = rig.Env.Firewall([5]);
        rig.Env.Tick();
        int v = rig.Env.Version;
        Assert.True(v > 0);

        rig.Env.RefreshNow(); // same results again
        _ = rig.Env.SteamVr;
        _ = rig.Env.Firewall([5]);
        rig.Env.Tick();
        Assert.Equal(v, rig.Env.Version);

        rig.Firewall.Handler = p => new FirewallStatus(FirewallVerdict.NotAllowed, p.ToList());
        rig.Env.RefreshNow();
        _ = rig.Env.Firewall([5]);
        rig.Env.Tick();
        Assert.True(rig.Env.Version > v);
        Assert.Equal(FirewallVerdict.NotAllowed, rig.Env.Firewall([5])!.Verdict);
    }

    [Fact]
    public void Timer_ComputesInTheBackground_AndDisposeStopsIt()
    {
        var fw = new FakeFirewall();
        using var env = new EnvironmentState(fw, () => throw new InvalidOperationException(),
            () => new VmbDriverStatus(VmbDriverState.NotInstalled, false, null, null, "b", null, "r", null, []), () => false,
            new EnvironmentStateOptions { TickInterval = TimeSpan.FromMilliseconds(20) });
        Assert.Null(env.SteamVr);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (env.SteamVr is null && DateTime.UtcNow < deadline) Thread.Sleep(10);
        Assert.Equal(new SteamVrEnvironment(true, false), env.SteamVr);
    }
}
