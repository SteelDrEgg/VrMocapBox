using System.Diagnostics;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmt;

/// <summary>Where the room matrix last sent to the driver came from.</summary>
public enum RoomMatrixSource { None, OpenVr, Identity }

/// <summary>Room matrix state as last reported by the driver (/VMT/Out/Unavailable).</summary>
public enum DriverRoomMatrixState { Unknown, Set, NotSet }

/// <summary>Immutable snapshot of <see cref="VmbDriverService"/>.</summary>
public sealed record VmbDriverRuntimeStatus
{
    public bool ListenerOk { get; init; }
    public string? ListenerError { get; init; }
    public bool DriverAlive { get; init; }
    public string? DriverVersion { get; init; }
    public string? InstallPath { get; init; }
    /// <summary>Session id from the driver's Alive message (unique per driver process start); null for an old driver.</summary>
    public string? SessionId { get; init; }
    /// <summary>The driver is alive but does not report a session id (old driver version).</summary>
    public bool DriverOutdated { get; init; }
    /// <summary>Seconds since the last Alive message, or null if none was ever received.</summary>
    public double? SecondsSinceAlive { get; init; }
    public DriverRoomMatrixState DriverRoomMatrix { get; init; }
    /// <summary>Reason text of the driver's last Unavailable message.</summary>
    public string? DriverReason { get; init; }
    public RoomMatrixSource MatrixSource { get; init; }
    public string? ProviderError { get; init; }

    /// <summary>Short English description for status lines.</summary>
    public string Describe()
    {
        if (!ListenerOk) return L.F("vmt.driver_status.feedback_unavailable", ListenerError);
        if (!DriverAlive) return L.T("vmt.driver_status.not_running");
        string room = MatrixSource switch
        {
            RoomMatrixSource.OpenVr => L.T("vmt.driver_status.room_openvr"),
            RoomMatrixSource.Identity => L.T("vmt.driver_status.room_identity"),
            _ => DriverRoomMatrix switch
            {
                DriverRoomMatrixState.Set => L.T("vmt.driver_status.room_set"),
                DriverRoomMatrixState.NotSet => L.T("vmt.driver_status.room_not_set"),
                _ => L.T("vmt.driver_status.room_unknown"),
            },
        };
        return L.F(DriverOutdated ? "vmt.driver_status.running_outdated" : "vmt.driver_status.running", DriverVersion ?? "?", room);
    }

    /// <summary>True when everything except the continuously changing <see cref="SecondsSinceAlive"/> is equal.</summary>
    internal bool SameAs(VmbDriverRuntimeStatus other) => this with { SecondsSinceAlive = null } == other with { SecondsSinceAlive = null };
}

public sealed record VmbDriverServiceOptions
{
    /// <summary>Port the driver sends feedback to (0 = ephemeral, for tests).</summary>
    public int FeedbackPort { get; init; } = VmbDriverConstants.SendPort;
    public int DriverPort { get; init; } = VmbDriverConstants.ReceivePort;
    public TimeSpan AliveTimeout { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>Tick period; zero or <see cref="Timeout.InfiniteTimeSpan"/> disables the timer (tests call Tick themselves).</summary>
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Provider of the room matrix; null creates an <see cref="OpenVrRoomMatrixProvider"/> owned by the service.</summary>
    public IRoomMatrixProvider? MatrixProvider { get; init; }
    /// <summary>Monotonic clock in <see cref="Stopwatch.Frequency"/> ticks; null uses <see cref="Stopwatch.GetTimestamp"/>.</summary>
    public Func<long>? Clock { get; init; }
}

/// <summary>
/// Process-wide service that owns the single feedback listener of the VMB driver and keeps the driver's room matrix
/// up to date (read from OpenVR, or identity when SteamVR has no room setup and the driver has none).
/// </summary>
public sealed class VmbDriverService : IDisposable
{
    public const string RoomMatrixAddress = "/VMT/Set/RoomMatrix/Temporary";
    private const float Epsilon = 1e-4f;

    private readonly VmbDriverServiceOptions _options;
    private readonly Func<long> _clock;
    private readonly long _aliveTimeoutTicks;
    private readonly IRoomMatrixProvider _provider;
    private readonly bool _ownsProvider;
    private readonly object _gate = new();      // guards all state below
    private readonly object _tickLock = new();  // serializes Tick/Dispose
    private UdpOscReceiver? _receiver;
    private UdpOscSender? _sender;
    private Timer? _timer;
    private bool _disposed;
    private string? _listenerError;

    private bool _hasAlive;
    private long _lastAlive;
    private string? _version, _installPath, _reason, _sessionId;
    private bool _forceResend;
    private DriverRoomMatrixState _driverState;
    private long _unavailableSeq, _unavailableSeqAtSend = -1;
    private Matrix34 _lastSent;
    private RoomMatrixSource _source;
    private string? _providerError;
    private long _feedbackCount;
    private long _matricesSent;
    private VmbDriverRuntimeStatus? _lastRaised;

    public VmbDriverService(VmbDriverServiceOptions? options = null)
    {
        _options = options ?? new VmbDriverServiceOptions();
        _clock = _options.Clock ?? Stopwatch.GetTimestamp;
        _aliveTimeoutTicks = (long)(_options.AliveTimeout.TotalSeconds * Stopwatch.Frequency);
        _ownsProvider = _options.MatrixProvider == null;
        _provider = _options.MatrixProvider ?? new OpenVrRoomMatrixProvider();
    }

    /// <summary>Index coordination and registered-type tracking shared by all VMT outputs of this service.</summary>
    public VmtHub Hub { get; } = new();

    /// <summary>Raised (outside any lock, on an arbitrary thread) when the status changed.</summary>
    public event Action<VmbDriverRuntimeStatus>? StatusChanged;

    /// <summary>Local port of the feedback listener (0 if it is not bound).</summary>
    public int FeedbackLocalPort => _receiver?.LocalPort ?? 0;

    /// <summary>Number of driver feedback messages processed so far.</summary>
    public long FeedbackMessagesReceived => Interlocked.Read(ref _feedbackCount);

    /// <summary>Number of room matrix messages sent to the driver so far.</summary>
    public long RoomMatricesSent => Interlocked.Read(ref _matricesSent);

    public VmbDriverRuntimeStatus Status { get { lock (_gate) return BuildStatus(); } }

    public void Start()
    {
        lock (_tickLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VmbDriverService));
            if (_sender != null) return;
            try
            {
                var rx = new UdpOscReceiver(_options.FeedbackPort, loopbackOnly: true);
                rx.MessageReceived += OnFeedback;
                rx.Start();
                _receiver = rx;
                _listenerError = null;
            }
            catch (Exception ex)
            {
                _receiver = null;
                lock (_gate) _listenerError = ex.Message;
            }
            _sender = new UdpOscSender("127.0.0.1", _options.DriverPort);
            var interval = _options.TickInterval;
            if (interval > TimeSpan.Zero && interval != Timeout.InfiniteTimeSpan)
                _timer = new Timer(_ => SafeTick(), null, interval, interval);
        }
        RaiseIfChanged();
    }

    private void SafeTick()
    {
        try { Tick(); } catch { /* a failing tick must never kill the timer thread */ }
    }

    /// <summary>One service cycle: polls the provider and pushes the room matrix to the driver when needed.</summary>
    public void Tick()
    {
        lock (_tickLock)
        {
            if (_disposed || _sender == null) return;
            RoomMatrixResult res;
            try { res = _provider.Poll(); }
            catch (Exception ex) { res = RoomMatrixResult.Failure(ex.Message); }

            Matrix34? toSend = null;
            RoomMatrixSource sendSource = RoomMatrixSource.None;
            lock (_gate)
            {
                _providerError = res.Ok ? null : res.Error;
                long now = _clock();
                bool alive = _hasAlive && now - _lastAlive <= _aliveTimeoutTicks;
                if (alive)
                {
                    // A NotSet report counts only if it arrived after our last send (otherwise it may predate it).
                    bool notSet = _driverState == DriverRoomMatrixState.NotSet && _unavailableSeq > _unavailableSeqAtSend;
                    if (res.Ok)
                    {
                        if (_forceResend || notSet || _source != RoomMatrixSource.OpenVr || Differs(res.Matrix, _lastSent))
                        { toSend = res.Matrix; sendSource = RoomMatrixSource.OpenVr; }
                    }
                    else if (notSet)
                    {
                        toSend = Matrix34.Identity; sendSource = RoomMatrixSource.Identity;
                    }
                }
            }

            if (toSend is { } m && _sender!.Send(OscWriter.ToBytes(ToMessage(m))))
            {
                Interlocked.Increment(ref _matricesSent);
                lock (_gate)
                {
                    _lastSent = m;
                    _source = sendSource;
                    _forceResend = false;
                    _unavailableSeqAtSend = _unavailableSeq;
                }
            }
        }
        RaiseIfChanged();
    }

    private static OscMessage ToMessage(Matrix34 m) => new(RoomMatrixAddress,
        m.M00, m.M01, m.M02, m.M03, m.M10, m.M11, m.M12, m.M13, m.M20, m.M21, m.M22, m.M23);

    private static bool Differs(Matrix34 a, Matrix34 b) =>
        Math.Abs(a.M00 - b.M00) > Epsilon || Math.Abs(a.M01 - b.M01) > Epsilon || Math.Abs(a.M02 - b.M02) > Epsilon || Math.Abs(a.M03 - b.M03) > Epsilon ||
        Math.Abs(a.M10 - b.M10) > Epsilon || Math.Abs(a.M11 - b.M11) > Epsilon || Math.Abs(a.M12 - b.M12) > Epsilon || Math.Abs(a.M13 - b.M13) > Epsilon ||
        Math.Abs(a.M20 - b.M20) > Epsilon || Math.Abs(a.M21 - b.M21) > Epsilon || Math.Abs(a.M22 - b.M22) > Epsilon || Math.Abs(a.M23 - b.M23) > Epsilon;

    private void OnFeedback(OscMessage m, System.Net.IPEndPoint from)
    {
        if (m.Address == "/VMT/Out/Alive")
        {
            bool newSession = false;
            string? sid = m.TryGetString(2, out var sidArg) && sidArg.Length > 0 ? sidArg : null;
            lock (_gate)
            {
                long now = _clock();
                if (sid != null)
                {
                    // New drivers report a session id that is unique per driver process start.
                    newSession = sid != _sessionId;
                }
                else if (!_hasAlive || now - _lastAlive > _aliveTimeoutTicks)
                {
                    // Old driver without session id: a heartbeat gap means it (re)started.
                    newSession = true;
                }
                if (newSession)
                {
                    // Driver (re)started: it has forgotten any temporary room matrix.
                    _forceResend = true;
                    _driverState = DriverRoomMatrixState.Unknown;
                    _reason = null;
                }
                _sessionId = sid;
                _hasAlive = true;
                _lastAlive = now;
                _version = m.TryGetString(0, out var v) ? v : null;
                _installPath = m.TryGetString(1, out var p) ? p : null;
            }
            if (newSession) Hub.BeginSession(sid);
        }
        else if (m.Address == "/VMT/Out/Registered")
        {
            // (string sessionId, int index0, int type0, int index1, int type1, ...)
            if (!m.TryGetString(0, out var sid)) return;
            var items = new List<(int, int)>();
            for (int i = 1; i + 1 < m.Count; i += 2)
                if (m.TryGetInt(i, out int index) && m.TryGetInt(i + 1, out int type)) items.Add((index, type));
            Hub.SetRegistered(sid, items);
        }
        else if (m.Address == "/VMT/Out/Unavailable")
        {
            m.TryGetInt(0, out var code);
            lock (_gate)
            {
                _driverState = code == 0 ? DriverRoomMatrixState.Set : DriverRoomMatrixState.NotSet;
                _reason = m.TryGetString(1, out var r) ? r : null;
                _unavailableSeq++;
            }
        }
        else return;
        RaiseIfChanged();
        // Counted only once fully handled (StatusChanged included), so callers waiting on the count see the whole effect.
        Interlocked.Increment(ref _feedbackCount);
    }

    private VmbDriverRuntimeStatus BuildStatus()
    {
        long now = _clock();
        bool alive = _hasAlive && now - _lastAlive <= _aliveTimeoutTicks;
        return new VmbDriverRuntimeStatus
        {
            ListenerOk = _listenerError == null,
            ListenerError = _listenerError,
            DriverAlive = alive,
            DriverVersion = _hasAlive ? _version : null,
            InstallPath = _hasAlive ? _installPath : null,
            SessionId = _hasAlive ? _sessionId : null,
            DriverOutdated = alive && _sessionId == null,
            SecondsSinceAlive = _hasAlive ? (double)(now - _lastAlive) / Stopwatch.Frequency : null,
            DriverRoomMatrix = _driverState,
            DriverReason = _reason,
            MatrixSource = _source,
            ProviderError = _providerError,
        };
    }

    private void RaiseIfChanged()
    {
        VmbDriverRuntimeStatus st;
        lock (_gate)
        {
            st = BuildStatus();
            if (_lastRaised != null && _lastRaised.SameAs(st)) return;
            _lastRaised = st;
        }
        try { StatusChanged?.Invoke(st); } catch { }
    }

    public void Dispose()
    {
        UdpOscReceiver? rx;
        Timer? timer;
        lock (_tickLock)
        {
            if (_disposed) return;
            _disposed = true;
            timer = _timer; _timer = null;
            rx = _receiver;
            _sender?.Dispose(); _sender = null;
        }
        timer?.Dispose();
        // Outside the locks: the receive thread's handler takes _gate, and disposing joins that thread.
        if (rx != null)
        {
            rx.MessageReceived -= OnFeedback;
            rx.Dispose();
        }
        if (_ownsProvider && _provider is IDisposable d) d.Dispose();
    }
}
