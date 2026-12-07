using System.Diagnostics;
using VrMocapBox.Adapters.Vmt;

namespace VrMocapBox.Runtime;

/// <summary>What is known about SteamVR on this computer.</summary>
/// <param name="Installed">SteamVR was found (the VMB driver installer reports a state other than <see cref="VmbDriverState.SteamVrNotFound"/>).</param>
/// <param name="Running">A SteamVR process is running.</param>
public sealed record SteamVrEnvironment(bool Installed, bool Running);

/// <summary>
/// Read-only facts about the surroundings (SteamVR, the VMB driver, the Windows Firewall) that any adapter's UI may read. It only
/// reports; deciding what counts as a problem is up to the reader. Every getter returns immediately: the data is gathered on a
/// background worker, and only for parts that were read recently (the demand window).
/// </summary>
public interface IEnvironmentState : IDisposable
{
    /// <summary>Latest SteamVR snapshot, or null until the first refresh finished.</summary>
    SteamVrEnvironment? SteamVr { get; }

    /// <summary>Seconds since SteamVR was first seen running in its current run (null when it is not running or not known yet).</summary>
    double? SteamVrRunningForSeconds { get; }

    /// <summary>Install state of the VMB driver, or null until the first refresh finished.</summary>
    VmbDriverStatus? DriverInstall { get; }

    /// <summary>Live runtime status of the VMB driver service (cheap; read straight from <see cref="VmbDriverService.Status"/>).</summary>
    VmbDriverRuntimeStatus DriverRuntime { get; }

    /// <summary>
    /// Last firewall status for exactly this set of ports (order-insensitive), or null until the first check for it finished (or when
    /// the set is empty). Reading registers demand: a background check for the set runs soon and then periodically while it keeps being read.
    /// </summary>
    FirewallStatus? Firewall(IReadOnlyCollection<int> ports);

    /// <summary>The firewall access (for the fix and the network settings).</summary>
    IFirewallAccess FirewallAccess { get; }

    /// <summary>Forces a background refresh of everything that is in demand (e.g. after the driver dialog or the firewall fix). Never blocks.</summary>
    void RefreshNow();

    /// <summary>Incremented whenever any snapshot changes (UI may use it to skip work).</summary>
    int Version { get; }
}

public sealed record EnvironmentStateOptions
{
    /// <summary>A part is refreshed only if it was read within this window.</summary>
    public TimeSpan DemandWindow { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan SteamVrInterval { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan DriverInstallInterval { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Per port set.</summary>
    public TimeSpan FirewallInterval { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(0.5);
    /// <summary>False: no timer; the caller drives <see cref="EnvironmentState.Tick"/> (tests).</summary>
    public bool StartTimer { get; init; } = true;
    /// <summary>Monotonic clock in <see cref="Stopwatch.Frequency"/> ticks; null uses <see cref="Stopwatch.GetTimestamp"/>.</summary>
    public Func<long>? Clock { get; init; }
}

/// <summary>The real <see cref="IEnvironmentState"/>: one background worker that refreshes the parts in demand.</summary>
public sealed class EnvironmentState : IEnvironmentState
{
    private sealed class FirewallEntry(int[] ports, long lastRead)
    {
        public int[] Ports { get; } = ports;
        public long LastRead = lastRead;
        public long? LastChecked;
        public int CheckedEpoch;
        public FirewallStatus? Status;
    }

    private readonly IFirewallAccess _firewall;
    private readonly Func<VmbDriverService> _driver;
    private readonly Func<VmbDriverStatus> _installStatus;
    private readonly Func<bool> _isSteamVrRunning;
    private readonly EnvironmentStateOptions _options;
    private readonly Func<long> _clock;
    private readonly long _demandTicks, _steamVrTicks, _installTicks, _firewallTicks;
    private readonly object _gate = new();      // guards all state below
    private readonly object _tickLock = new();  // one worker pass at a time
    private readonly Dictionary<string, FirewallEntry> _firewallEntries = [];
    private Timer? _timer;
    private bool _disposed;
    private int _version, _epoch;

    private long? _steamVrReadAt, _installReadAt;
    private long? _runningChecked, _installChecked;
    private int _runningEpoch, _installEpoch;
    private bool? _running;
    private long? _runningSince;
    private VmbDriverStatus? _install;

    public EnvironmentState(IFirewallAccess firewall, Func<VmbDriverService> driver, Func<VmbDriverStatus> installStatus,
        Func<bool> isSteamVrRunning, EnvironmentStateOptions? options = null)
    {
        _firewall = firewall ?? throw new ArgumentNullException(nameof(firewall));
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _installStatus = installStatus ?? throw new ArgumentNullException(nameof(installStatus));
        _isSteamVrRunning = isSteamVrRunning ?? throw new ArgumentNullException(nameof(isSteamVrRunning));
        _options = options ?? new EnvironmentStateOptions();
        _clock = _options.Clock ?? Stopwatch.GetTimestamp;
        _demandTicks = ToTicks(_options.DemandWindow);
        _steamVrTicks = ToTicks(_options.SteamVrInterval);
        _installTicks = ToTicks(_options.DriverInstallInterval);
        _firewallTicks = ToTicks(_options.FirewallInterval);
        var interval = _options.TickInterval;
        if (_options.StartTimer && interval > TimeSpan.Zero && interval != Timeout.InfiniteTimeSpan)
            _timer = new Timer(_ => SafeTick(), null, interval, interval);
    }

    /// <summary>The default wiring: the real installer / process checks and the driver service of <paramref name="services"/>.</summary>
    public static EnvironmentState CreateDefault(RuntimeServices services, IFirewallAccess firewall)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new EnvironmentState(firewall, () => services.Driver, VmbDriverInstaller.CreateDefault().GetStatus, SteamVrSettingsEditor.IsSteamVrRunning);
    }

    private static long ToTicks(TimeSpan t) => (long)(t.TotalSeconds * Stopwatch.Frequency);

    public IFirewallAccess FirewallAccess => _firewall;

    public int Version => Volatile.Read(ref _version);

    public SteamVrEnvironment? SteamVr
    {
        get
        {
            lock (_gate)
            {
                long now = _clock();
                _steamVrReadAt = now;
                _installReadAt = now;
                return _install is { } i && _running is { } r ? new SteamVrEnvironment(i.State != VmbDriverState.SteamVrNotFound, r) : null;
            }
        }
    }

    public double? SteamVrRunningForSeconds
    {
        get
        {
            lock (_gate)
            {
                long now = _clock();
                _steamVrReadAt = now;
                return _runningSince is { } since && _running == true ? (double)(now - since) / Stopwatch.Frequency : null;
            }
        }
    }

    public VmbDriverStatus? DriverInstall
    {
        get
        {
            lock (_gate)
            {
                _installReadAt = _clock();
                return _install;
            }
        }
    }

    public VmbDriverRuntimeStatus DriverRuntime
    {
        get
        {
            try { return _driver().Status; }
            catch (Exception ex) { return new VmbDriverRuntimeStatus { ListenerOk = false, ListenerError = ex.Message }; }
        }
    }

    public FirewallStatus? Firewall(IReadOnlyCollection<int> ports)
    {
        ArgumentNullException.ThrowIfNull(ports);
        int[] key = ports.Distinct().Order().ToArray();
        if (key.Length == 0) return null;
        string id = string.Join(',', key);
        lock (_gate)
        {
            long now = _clock();
            if (!_firewallEntries.TryGetValue(id, out var entry))
                _firewallEntries[id] = entry = new FirewallEntry(key, now);
            entry.LastRead = now;
            return entry.Status;
        }
    }

    public void RefreshNow()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _epoch++;
        }
        if (_timer is null) return; // tests drive Tick themselves
        try { ThreadPool.QueueUserWorkItem(_ => SafeTick()); } catch { }
    }

    private void SafeTick()
    {
        // A pass that is still running (slow firewall check) simply skips this timer beat.
        if (!Monitor.TryEnter(_tickLock)) return;
        try { Pass(); }
        catch { /* a failing pass must never kill the worker */ }
        finally { Monitor.Exit(_tickLock); }
    }

    /// <summary>One scheduling pass: runs every refresh that is due and in demand, synchronously (tests call this instead of the timer).</summary>
    public void Tick()
    {
        lock (_tickLock) Pass();
    }

    private bool InDemand(long? readAt, long now) => readAt is { } r && now - r <= _demandTicks;

    private void Pass()
    {
        bool doRunning, doInstall;
        int epoch;
        lock (_gate)
        {
            if (_disposed) return;
            long now = _clock();
            epoch = _epoch;
            if (!InDemand(_steamVrReadAt, now) && _running is not null)
            {
                // Nobody looks at it any more: its timing would be stale on the next read.
                _running = null; _runningSince = null; _runningChecked = null;
                Bump();
            }
            doRunning = InDemand(_steamVrReadAt, now) && Due(_runningChecked, _runningEpoch, epoch, _steamVrTicks, now);
            doInstall = (InDemand(_installReadAt, now) || InDemand(_steamVrReadAt, now)) && Due(_installChecked, _installEpoch, epoch, _installTicks, now);
            foreach (var key in _firewallEntries.Where(e => now - e.Value.LastRead > _demandTicks).Select(e => e.Key).ToList())
                _firewallEntries.Remove(key);
        }

        if (doInstall) RefreshInstall(epoch);
        if (doRunning) RefreshRunning(epoch);

        List<FirewallEntry> due;
        lock (_gate)
        {
            long now = _clock();
            due = _firewallEntries.Values.Where(e => Due(e.LastChecked, e.CheckedEpoch, _epoch, _firewallTicks, now)).ToList();
        }
        foreach (var entry in due)
        {
            int e0;
            lock (_gate) e0 = _epoch;
            FirewallStatus status;
            try { status = _firewall.Check(entry.Ports); }
            catch (Exception ex) { status = FirewallStatus.Failed(ex.Message, entry.Ports); }
            lock (_gate)
            {
                entry.LastChecked = _clock();
                entry.CheckedEpoch = e0;
                if (entry.Status is null || !SameStatus(entry.Status, status)) Bump();
                entry.Status = status;
            }
        }
    }

    private static bool Due(long? last, int checkedEpoch, int epoch, long interval, long now)
        => last is not { } l || checkedEpoch != epoch || now - l >= interval;

    private void RefreshInstall(int epoch)
    {
        VmbDriverStatus? status = null;
        try { status = _installStatus(); } catch { /* keep the old snapshot */ }
        lock (_gate)
        {
            _installChecked = _clock();
            _installEpoch = epoch;
            if (status is null) return;
            if (_install is null || !SameInstall(_install, status)) Bump();
            _install = status;
        }
    }

    private void RefreshRunning(int epoch)
    {
        bool? running = null;
        try { running = _isSteamVrRunning(); } catch { /* keep the old snapshot */ }
        lock (_gate)
        {
            long now = _clock();
            _runningChecked = now;
            _runningEpoch = epoch;
            if (running is not { } r) return;
            if (_running != r) Bump();
            _running = r;
            if (!r) _runningSince = null;
            else _runningSince ??= now;
        }
    }

    private void Bump() => Interlocked.Increment(ref _version);

    private static bool SameInstall(VmbDriverStatus a, VmbDriverStatus b)
        => a with { RegisteredVmb = [] } == b with { RegisteredVmb = [] } && a.RegisteredVmb.SequenceEqual(b.RegisteredVmb);

    private static bool SameStatus(FirewallStatus a, FirewallStatus b)
        => a with { Ports = [], OtherBlockingRules = null } == b with { Ports = [], OtherBlockingRules = null }
           && a.Ports.SequenceEqual(b.Ports) && a.OtherBlockingRuleNames.SequenceEqual(b.OtherBlockingRuleNames);

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            timer = _timer; _timer = null;
        }
        timer?.Dispose();
    }
}
