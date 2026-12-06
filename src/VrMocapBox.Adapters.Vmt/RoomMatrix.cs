using VrMocapBox.Adapters.SteamVR;

namespace VrMocapBox.Adapters.Vmt;

/// <summary>Outcome of one <see cref="IRoomMatrixProvider.Poll"/> call.</summary>
public readonly record struct RoomMatrixResult(bool Ok, Matrix34 Matrix, string? Error)
{
    public static RoomMatrixResult Success(Matrix34 m) => new(true, m, null);
    public static RoomMatrixResult Failure(string error) => new(false, default, error);
}

/// <summary>Supplies the standing-to-raw tracking matrix (the "room matrix") that the VMB driver needs for Room-space input.</summary>
public interface IRoomMatrixProvider
{
    /// <summary>Called on every service tick; implementations may use it to pump events. Must not throw.</summary>
    RoomMatrixResult Poll();
}

/// <summary>
/// Reads the room matrix from OpenVR (<see cref="IOpenVrRuntime.TryGetStandingToRawMatrix"/>). Initialization is retried
/// at most once per <see cref="RetryInterval"/>; SteamVR quit events are honoured so the shared connection is released.
/// </summary>
public sealed class OpenVrRoomMatrixProvider : IRoomMatrixProvider, IDisposable
{
    public static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromSeconds(5);

    private readonly object _lock = new();
    private readonly IOpenVrRuntime _runtime;
    private readonly Func<long> _clock;
    private readonly long _retryTicks;
    private long _lastAttempt;
    private bool _attempted;
    private string _lastError = "OpenVR is not connected.";

    public TimeSpan RetryInterval { get; }

    public OpenVrRoomMatrixProvider(IOpenVrRuntime? runtime = null, Func<long>? clock = null, TimeSpan? retryInterval = null)
    {
        _runtime = runtime ?? new OpenVrRuntime();
        _clock = clock ?? System.Diagnostics.Stopwatch.GetTimestamp;
        RetryInterval = retryInterval ?? DefaultRetryInterval;
        _retryTicks = (long)(RetryInterval.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
    }

    public RoomMatrixResult Poll()
    {
        lock (_lock)
        {
            try
            {
                long now = _clock();
                if (!_runtime.IsInitialized)
                {
                    if (_attempted && now - _lastAttempt < _retryTicks) return RoomMatrixResult.Failure(_lastError);
                    _attempted = true;
                    _lastAttempt = now;
                    if (!_runtime.IsRuntimeInstalled()) return Fail(L.T("vmt.room_matrix.not_installed"));
                    if (!_runtime.TryInit(out var err)) return Fail(string.IsNullOrWhiteSpace(err) ? L.T("vmt.room_matrix.init_failed") : err);
                }

                while (_runtime.PollEvent(out var ev))
                {
                    if (ev.Kind != RuntimeEventKind.Quit) continue;
                    _runtime.AcknowledgeQuit();
                    _runtime.Shutdown();
                    _attempted = true;
                    _lastAttempt = now;
                    return Fail(L.T("vmt.room_matrix.shutting_down"));
                }

                if (!_runtime.TryGetStandingToRawMatrix(out var m))
                    return Fail(L.T("vmt.room_matrix.no_room"));
                _lastError = "";
                return RoomMatrixResult.Success(m);
            }
            catch (Exception ex)
            {
                return Fail(ex is DllNotFoundException ? L.T("vmt.room_matrix.dll_not_found") : ex.Message);
            }
        }
    }

    private RoomMatrixResult Fail(string error)
    {
        _lastError = error;
        return RoomMatrixResult.Failure(error);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _runtime.Shutdown(); } catch { }
        }
    }
}
