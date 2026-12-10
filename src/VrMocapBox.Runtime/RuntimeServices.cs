using VrMocapBox.Adapters.IFacialMocap;
using VrMocapBox.Adapters.PaperTracker;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Adapters.Vmb;
using VrMocapBox.Adapters.VrChat;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>The single place that knows which adapters exist. App and CLI both build their registry here.</summary>
public static class RuntimeAdapters
{
    /// <summary>Registry with all built-in adapters. <paramref name="driverProvider"/> supplies the VMB driver service to VMT outputs (null = none).</summary>
    public static AdapterRegistry CreateRegistry(Func<VmbDriverService?>? driverProvider = null)
    {
        Loc.RegisterAssembly(typeof(RuntimeAdapters).Assembly);
        var registry = new AdapterRegistry();
        VmcAdapters.Register(registry);
        VmbAdapters.Register(registry);
        SteamVrAdapters.Register(registry);
        VmtAdapters.Register(registry, driverProvider);
        IfmAdapters.Register(registry);
        PtAdapters.Register(registry);
        VrChatAdapters.Register(registry);
        return registry;
    }
}

/// <summary>
/// Process-wide services: the adapter registry and the (lazily created, owned) VMB driver service.
/// The driver service is only created and started when it is first needed (a VMT output is created or <see cref="Driver"/> is read).
/// </summary>
public sealed class RuntimeServices : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<VmbDriverService> _driverFactory = static () => new VmbDriverService();
    private VmbDriverService? _driver;
    private bool _disposed;

    /// <summary>Registry with all built-in adapters. With <paramref name="startDriver"/> the driver service is started immediately.</summary>
    public RuntimeServices(bool startDriver = false)
    {
        Registry = RuntimeAdapters.CreateRegistry(GetDriverOrNull);
        if (startDriver) _ = Driver;
    }

    /// <summary>Built-in adapters with a custom driver service factory (tests: ephemeral feedback port, no timer). The service is still created lazily and owned.</summary>
    public RuntimeServices(Func<VmbDriverService> driverFactory)
    {
        _driverFactory = driverFactory ?? throw new ArgumentNullException(nameof(driverFactory));
        Registry = RuntimeAdapters.CreateRegistry(GetDriverOrNull);
    }

    /// <summary>Uses a caller-provided registry (tests, embedding); the driver service is still created lazily on demand.</summary>
    public RuntimeServices(AdapterRegistry registry) => Registry = registry;

    public AdapterRegistry Registry { get; }

    /// <summary>True once the driver service has been created.</summary>
    public bool IsDriverCreated { get { lock (_gate) return _driver is not null; } }

    /// <summary>The VMB driver service (feedback listener + automatic room matrix); created and started on first access.</summary>
    public VmbDriverService Driver
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_driver is null)
                {
                    _driver = _driverFactory();
                    _driver.Start();
                }
                return _driver;
            }
        }
    }

    private VmbDriverService? GetDriverOrNull() => Driver;

    public void Dispose()
    {
        VmbDriverService? d;
        lock (_gate) { _disposed = true; d = _driver; _driver = null; }
        d?.Dispose();
    }
}
