using System.Diagnostics;
using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.SteamVR;

/// <summary>Settings of <see cref="SteamVrSource"/>.</summary>
public sealed record SteamVrSettings(double RateHz = 60, bool ExcludeVirtual = true, bool IncludeTrackingReferences = false, double RetryIntervalSeconds = 3)
{
    public static SteamVrSettings FromJson(JsonElement e)
    {
        var d = new SteamVrSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        double rate = d.RateHz, retry = d.RetryIntervalSeconds;
        bool ev = d.ExcludeVirtual, tr = d.IncludeTrackingReferences;
        foreach (var p in e.EnumerateObject())
        {
            try
            {
                switch (p.Name.ToLowerInvariant())
                {
                    case "ratehz" when p.Value.ValueKind == JsonValueKind.Number: rate = p.Value.GetDouble(); break;
                    case "excludevirtual" when p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False: ev = p.Value.GetBoolean(); break;
                    case "includetrackingreferences" when p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False: tr = p.Value.GetBoolean(); break;
                    case "retryintervalseconds" when p.Value.ValueKind == JsonValueKind.Number: retry = p.Value.GetDouble(); break;
                }
            }
            catch (FormatException) { }
        }
        if (double.IsNaN(rate) || rate <= 0) rate = d.RateHz;
        if (double.IsNaN(retry) || retry <= 0) retry = d.RetryIntervalSeconds;
        return new SteamVrSettings(Math.Clamp(rate, 1, 1000), ev, tr, Math.Clamp(retry, 0.01, 60));
    }

    public JsonElement ToJson()
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["rateHz"] = RateHz,
            ["excludeVirtual"] = ExcludeVirtual,
            ["includeTrackingReferences"] = IncludeTrackingReferences,
            ["retryIntervalSeconds"] = RetryIntervalSeconds,
        });
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

/// <summary>Reads device poses from a running SteamVR (OpenVR background application) as trackers (one entry per device serial).</summary>
public sealed class SteamVrSource : ISource
{
    private sealed class DeviceInfo
    {
        public string Serial = "";
        public string TrackingSystem = "";
        public VrDeviceClass Class;
        public bool Filtered;
        public string DisplayName = "";
        public DeviceClass DeviceClass;
        public long LastSerialCheck;
        public TrackedPose LastPose = TrackedPose.Identity;
        public bool HasPose;
    }

    private static readonly long SerialRecheckTicks = Stopwatch.Frequency * 2;

    // OpenVR.Init/Shutdown are process-wide, so two sources using the real runtime would tear each other down.
    // Only one SteamVrSource that owns the real OpenVrRuntime may run at a time (injected test runtimes are exempt).
    private static readonly object s_ownerLock = new();
    private static SteamVrSource? s_activeOwner;
    private bool _refused;

    private readonly IOpenVrRuntime _runtime;
    private readonly SteamVrSettings _settings;
    private readonly object _gate = new();
    private readonly DeviceInfo?[] _devices;
    private readonly bool _ownsRuntime;
    private readonly FrameStore<TrackerFrame> _frames = new(TrackerType.Instance);
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private volatile SourceStatus _status = SourceStatus.Stopped;

    public SteamVrSource(string id, string name, JsonElement settings, IOpenVrRuntime? runtime = null)
        : this(id, name, settings, runtime ?? new OpenVrRuntime(), singleInstance: runtime == null) { }

    /// <param name="singleInstance">Only one such source may run at a time (true for the real OpenVR runtime; tests pass a fake runtime with true).</param>
    internal SteamVrSource(string id, string name, JsonElement settings, IOpenVrRuntime runtime, bool singleInstance)
    {
        Id = id;
        Name = name;
        _settings = SteamVrSettings.FromJson(settings);
        _runtime = runtime;
        _ownsRuntime = singleInstance;
        _devices = new DeviceInfo?[Math.Max(1, _runtime.MaxDevices)];
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => SteamVrAdapterFactory.KindName;
    public FrameStore Frames => _frames;
    /// <summary>The rate counts pose polls, i.e. frames read from SteamVR (not network packets).</summary>
    public SourceStatus Status => _status with { RateUnit = SourceRateUnit.Frames };
    public SteamVrSettings Settings => _settings;

    public JsonElement GetSettings() => _settings.ToJson();

    /// <summary>Shortest wait before checking again whether SteamVR got installed (tests shorten it).</summary>
    internal TimeSpan MissingRuntimeRetry { get; init; } = TimeSpan.FromSeconds(2);

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            if (_ownsRuntime)
            {
                lock (s_ownerLock)
                {
                    if (s_activeOwner != null && s_activeOwner != this)
                    {
                        _refused = true;
                        _status = new SourceStatus(EndpointState.Error, L.F("steamvr.status.only_one", s_activeOwner.Name));
                        return;
                    }
                    s_activeOwner = this;
                    _refused = false;
                }
            }
            _cts = new CancellationTokenSource();
            _status = new SourceStatus(EndpointState.Starting, L.T("steamvr.status.waiting"));
            var ct = _cts.Token;
            _thread = new Thread(() => Run(ct)) { IsBackground = true, Name = "SteamVR poll " + Id };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? t;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            t = _thread; cts = _cts;
            _thread = null; _cts = null;
        }
        if (t == null)
        {
            if (_refused) { _refused = false; _status = SourceStatus.Stopped; }
            return;
        }
        cts!.Cancel();
        t.Join();
        cts.Dispose();
        if (_ownsRuntime)
            lock (s_ownerLock) { if (s_activeOwner == this) s_activeOwner = null; }
        _status = SourceStatus.Stopped;
    }

    public void Dispose() => Stop();

    private void Run(CancellationToken ct)
    {
        using var timer = new HighResolutionTimer();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!_runtime.IsInitialized && !ConnectOnce(ct)) continue;
                    PollLoop(timer, ct);
                }
                catch (Exception ex)
                {
                    // Never let an exception escape the thread (process crash) or end it: report and retry.
                    if (ct.IsCancellationRequested) break;
                    try { if (_runtime.IsInitialized) _runtime.Shutdown(); } catch (Exception) { }
                    _status = new SourceStatus(EndpointState.Error, L.F("steamvr.status.source_error", ex.Message));
                    WaitRetry(ct, TimeSpan.FromSeconds(_settings.RetryIntervalSeconds));
                }
            }
        }
        catch (Exception) { /* e.g. timer construction; thread must not throw */ }
        finally
        {
            try { if (_runtime.IsInitialized) _runtime.Shutdown(); }
            catch (Exception) { }
        }
    }

    /// <summary>One init attempt; waits retry interval after a failure. Returns true when connected.</summary>
    private bool ConnectOnce(CancellationToken ct)
    {
        bool ok = false;
        var wait = TimeSpan.FromSeconds(_settings.RetryIntervalSeconds);
        try
        {
            if (!_runtime.IsRuntimeInstalled())
            {
                _status = new SourceStatus(EndpointState.Error, L.T("steamvr.status.runtime_missing"));
                wait = Max(wait, MissingRuntimeRetry);
            }
            else if (_runtime.TryInit(out var error))
            {
                ok = true;
            }
            else
            {
                _status = new SourceStatus(EndpointState.Starting, string.IsNullOrEmpty(error) ? L.T("steamvr.status.waiting") : L.F("steamvr.status.waiting_error", error));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            _status = new SourceStatus(EndpointState.Error, L.F("steamvr.status.openvr_unavailable", ex.Message));
            wait = Max(wait, TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _status = new SourceStatus(EndpointState.Error, L.F("steamvr.status.init_failed", ex.Message));
        }

        if (!ok)
        {
            WaitRetry(ct, wait);
            return false;
        }
        Array.Clear(_devices);
        return true;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static void WaitRetry(CancellationToken ct, TimeSpan t)
    {
        try { ct.WaitHandle.WaitOne(t); } catch (ObjectDisposedException) { }
    }

    private void PollLoop(HighResolutionTimer timer, CancellationToken ct)
    {
        var poses = new RawDevicePose[_runtime.MaxDevices];
        long period = Math.Max(1, (long)(Stopwatch.Frequency / _settings.RateHz));
        long next = Stopwatch.GetTimestamp();
        long windowStart = next;
        int windowCount = 0;
        double fps = 0;
        int devCount = 0;
        bool statusDirty = true;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!HandleEvents(poses))
                {
                    // Quit: acknowledged and shut down; go back to waiting.
                    _status = new SourceStatus(EndpointState.Starting, L.T("steamvr.status.quitting"));
                    WaitRetry(ct, TimeSpan.FromSeconds(_settings.RetryIntervalSeconds));
                    return;
                }
                int count = _runtime.GetPoses(poses);
                devCount = WritePoses(poses.AsSpan(0, count));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OperationCanceledException)
            {
                try { _runtime.Shutdown(); } catch (Exception) { }
                _status = new SourceStatus(EndpointState.Starting, L.F("steamvr.status.connection_lost", ex.Message));
                WaitRetry(ct, TimeSpan.FromSeconds(_settings.RetryIntervalSeconds));
                return;
            }

            windowCount++;
            long now = Stopwatch.GetTimestamp();
            if (now - windowStart >= Stopwatch.Frequency)
            {
                fps = windowCount * (double)Stopwatch.Frequency / (now - windowStart);
                windowStart = now;
                windowCount = 0;
                statusDirty = true;
            }
            if (statusDirty || _status.State != EndpointState.Running)
            {
                _status = new SourceStatus(EndpointState.Running, L.N("steamvr.status.connected", devCount), fps);
                statusDirty = false;
            }

            next += period;
            if (next < now - period * 4) next = now + period; // fell behind, resync
            timer.WaitUntil(next, ct);
        }
    }

    /// <summary>Processes pending events. Returns false when a quit was handled (runtime shut down).</summary>
    private bool HandleEvents(RawDevicePose[] scratch)
    {
        int guard = 0;
        while (guard++ < 256 && _runtime.PollEvent(out var ev))
        {
            switch (ev.Kind)
            {
                case RuntimeEventKind.Quit:
                    _runtime.AcknowledgeQuit();
                    _runtime.Shutdown();
                    return false;
                case RuntimeEventKind.DeviceActivated:
                case RuntimeEventKind.DeviceDeactivated:
                    if (ev.DeviceIndex >= 0 && ev.DeviceIndex < _devices.Length) _devices[ev.DeviceIndex] = null;
                    break;
            }
        }
        return true;
    }

    private DeviceInfo? GetInfo(int index, in RawDevicePose raw, long now)
    {
        var info = _devices[index];
        if (info != null && now - info.LastSerialCheck > SerialRecheckTicks)
        {
            // Serial may change without events (driver swapping the device in a slot).
            if (_runtime.GetDeviceString(index, DeviceStringProperty.SerialNumber) != info.Serial) info = null;
            else info.LastSerialCheck = now;
        }
        if (info != null) return info;

        var cls = _runtime.GetDeviceClass(index);
        string serial = _runtime.GetDeviceString(index, DeviceStringProperty.SerialNumber);
        string trackingSystem = _runtime.GetDeviceString(index, DeviceStringProperty.TrackingSystemName);
        string model = _runtime.GetDeviceString(index, DeviceStringProperty.ModelNumber);
        if (string.IsNullOrWhiteSpace(serial)) serial = "device" + index;

        bool filtered = cls is VrDeviceClass.Invalid or VrDeviceClass.DisplayRedirect or VrDeviceClass.Other
            || (cls == VrDeviceClass.TrackingReference && !_settings.IncludeTrackingReferences)
            || (_settings.ExcludeVirtual && SteamVrMath.IsVirtualDevice(trackingSystem, serial));

        info = new DeviceInfo
        {
            Serial = serial,
            TrackingSystem = trackingSystem,
            Class = cls,
            Filtered = filtered,
            LastSerialCheck = now,
            DisplayName = string.IsNullOrWhiteSpace(model) ? serial : model,
            DeviceClass = SteamVrMath.MapDeviceClass(cls),
        };
        if (!filtered) _frames.Working.SetInfo(serial, info.DeviceClass, info.DisplayName);
        _devices[index] = info;
        return info;
    }

    private int WritePoses(ReadOnlySpan<RawDevicePose> poses)
    {
        long now = Stopwatch.GetTimestamp();
        int written = 0;
        for (int i = 0; i < poses.Length && i < _devices.Length; i++)
        {
            ref readonly var raw = ref poses[i];
            if (!raw.DeviceIsConnected)
            {
                _devices[i] = null; // re-read info when it reconnects
                continue;
            }
            var info = GetInfo(i, raw, now);
            if (info == null || info.Filtered) continue;

            TrackedPose pose;
            if (raw.PoseIsValid)
            {
                pose = SteamVrMath.ToUnityPose(raw);
                info.LastPose = pose;
                info.HasPose = true;
            }
            else
            {
                // Matrix is meaningless; keep the last known pose and flag it lost.
                pose = info.LastPose;
                pose.State = TrackingState.Lost;
            }
            if (_frames.Working.SetPose(info.Serial, pose, now)) written++;
        }
        _frames.Publish();
        return written;
    }
}
