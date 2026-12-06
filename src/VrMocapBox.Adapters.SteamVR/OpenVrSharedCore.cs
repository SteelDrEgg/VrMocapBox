using System.Text;
using Valve.VR;

namespace VrMocapBox.Adapters.SteamVR;

/// <summary>Low-level OpenVR calls used by <see cref="OpenVrSharedCore"/>. Not thread-safe; the core serializes all calls.</summary>
internal interface IOpenVrBackend
{
    int MaxDevices { get; }
    bool IsRuntimeInstalled();
    /// <summary>Connects as a background application (never starts SteamVR).</summary>
    bool Init(out string error);
    void Shutdown();
    bool PollNextEvent(out RuntimeEvent ev);
    void AcknowledgeQuit();
    /// <summary><paramref name="scratch"/> is a caller-owned buffer of <see cref="MaxDevices"/> entries.</summary>
    int GetPoses(Span<RawDevicePose> poses, TrackedDevicePose_t[] scratch);
    VrDeviceClass GetDeviceClass(int index);
    string GetDeviceString(int index, DeviceStringProperty property, StringBuilder sb);
    /// <summary>Raw tracking space to standing space (CVRSystem.GetRawZeroPoseToStandingAbsoluteTrackingPose).</summary>
    bool TryGetRawZeroToStanding(out Matrix34 rawToStanding);
    /// <summary>Working-copy standing to raw (CVRChaperoneSetup); false when the chaperone setup interface is unavailable.</summary>
    bool TryGetWorkingStandingToRaw(out Matrix34 standingToRaw);
}

/// <summary>
/// Process-wide ref-counted OpenVR connection shared by every <see cref="OpenVrRuntime"/>.
/// OpenVR.Init/Shutdown and the event queue are process-wide, so this class initializes once, shuts down on the last
/// release, fans events out into one queue per holder and serializes all OpenVR calls with a single lock.
/// </summary>
internal sealed class OpenVrSharedCore
{
    internal const int MaxQueuedEvents = 1024;
    private const int MaxDrainPerPoll = 8192;

    public static OpenVrSharedCore Default { get; } = new(new ValveOpenVrBackend());

    private readonly IOpenVrBackend _backend;
    private readonly object _lock = new();
    private readonly Dictionary<object, Queue<RuntimeEvent>> _holders = new(ReferenceEqualityComparer.Instance);
    private bool _connected;
    private bool _quitting;
    private bool _acknowledged;

    public OpenVrSharedCore(IOpenVrBackend backend) => _backend = backend;

    public int MaxDevices => _backend.MaxDevices;
    public bool IsRuntimeInstalled() { lock (_lock) return _backend.IsRuntimeInstalled(); }

    public bool IsHeld(object holder) { lock (_lock) return _holders.ContainsKey(holder); }

    public bool Acquire(object holder, out string error)
    {
        lock (_lock)
        {
            error = "";
            if (_holders.ContainsKey(holder)) return true;
            if (_quitting) { error = "SteamVR is quitting"; return false; }
            if (!_connected)
            {
                if (!_backend.Init(out error)) return false;
                _connected = true;
                _acknowledged = false;
            }
            _holders[holder] = new Queue<RuntimeEvent>();
            return true;
        }
    }

    public void Release(object holder)
    {
        lock (_lock)
        {
            if (!_holders.Remove(holder)) return;
            if (_holders.Count > 0) return;
            _connected = false;
            _quitting = false;
            _acknowledged = false;
            _backend.Shutdown();
        }
    }

    public bool PollEvent(object holder, out RuntimeEvent ev)
    {
        lock (_lock)
        {
            ev = default;
            if (!_holders.TryGetValue(holder, out var own)) return false;
            for (int i = 0; i < MaxDrainPerPoll && _backend.PollNextEvent(out var e); i++)
            {
                if (e.Kind == RuntimeEventKind.Quit) _quitting = true;
                foreach (var q in _holders.Values)
                {
                    if (q.Count >= MaxQueuedEvents) q.Dequeue();
                    q.Enqueue(e);
                }
            }
            return own.TryDequeue(out ev);
        }
    }

    /// <summary>Calls AcknowledgeQuit_Exiting at most once per connection.</summary>
    public void AcknowledgeQuit(object holder)
    {
        lock (_lock)
        {
            if (!_holders.ContainsKey(holder) || _acknowledged) return;
            _acknowledged = true;
            _backend.AcknowledgeQuit();
        }
    }

    public int GetPoses(object holder, Span<RawDevicePose> poses, TrackedDevicePose_t[] scratch)
    {
        lock (_lock)
        {
            if (!_holders.ContainsKey(holder)) throw new InvalidOperationException("OpenVR is not initialized.");
            return _backend.GetPoses(poses, scratch);
        }
    }

    public VrDeviceClass GetDeviceClass(object holder, int index)
    {
        lock (_lock) return _holders.ContainsKey(holder) ? _backend.GetDeviceClass(index) : VrDeviceClass.Invalid;
    }

    public string GetDeviceString(object holder, int index, DeviceStringProperty property, StringBuilder sb)
    {
        lock (_lock) return _holders.ContainsKey(holder) ? _backend.GetDeviceString(index, property, sb) : "";
    }

    public bool TryGetStandingToRawMatrix(object holder, out Matrix34 standingToRaw)
    {
        lock (_lock)
        {
            standingToRaw = default;
            if (!_holders.ContainsKey(holder) || !_backend.TryGetRawZeroToStanding(out var rawToStanding)) return false;
            if (!SteamVrMath.IsValidRigid(rawToStanding)) return false;
            standingToRaw = SteamVrMath.InvertRigid(rawToStanding);
            return true;
        }
    }

    public bool TryGetWorkingStandingToRawMatrix(object holder, out Matrix34 standingToRaw)
    {
        lock (_lock)
        {
            standingToRaw = default;
            if (!_holders.ContainsKey(holder) || !_backend.TryGetWorkingStandingToRaw(out var m)) return false;
            if (!SteamVrMath.IsValidRigid(m)) return false;
            standingToRaw = m;
            return true;
        }
    }
}

/// <summary>The real Valve-backed implementation.</summary>
internal sealed class ValveOpenVrBackend : IOpenVrBackend
{
    private CVRSystem? _system;
    private readonly uint _eventSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<VREvent_t>();

    public int MaxDevices => (int)OpenVR.k_unMaxTrackedDeviceCount;

    public bool IsRuntimeInstalled() => OpenVR.IsRuntimeInstalled();

    public bool Init(out string error)
    {
        error = "";
        var err = EVRInitError.None;
        // Background: attaches to a running SteamVR only (VRInitError_Init_NoServerForBackgroundApp otherwise); never starts it.
        var sys = OpenVR.Init(ref err, EVRApplicationType.VRApplication_Background);
        if (err != EVRInitError.None || sys == null)
        {
            error = err == EVRInitError.Init_NoServerForBackgroundApp
                ? "SteamVR is not running"
                : OpenVR.GetStringForHmdError(err) + " (" + err + ")";
            return false;
        }
        _system = sys;
        return true;
    }

    public void Shutdown()
    {
        if (_system == null) return;
        _system = null;
        OpenVR.Shutdown();
    }

    public bool PollNextEvent(out RuntimeEvent ev)
    {
        ev = default;
        if (_system == null) return false;
        var e = new VREvent_t();
        if (!_system.PollNextEvent(ref e, _eventSize)) return false;
        var type = (EVREventType)e.eventType;
        var kind = type switch
        {
            EVREventType.VREvent_Quit or EVREventType.VREvent_DriverRequestedQuit => RuntimeEventKind.Quit,
            EVREventType.VREvent_TrackedDeviceActivated => RuntimeEventKind.DeviceActivated,
            EVREventType.VREvent_TrackedDeviceDeactivated => RuntimeEventKind.DeviceDeactivated,
            _ => RuntimeEventKind.Other,
        };
        ev = new RuntimeEvent(kind, (int)e.trackedDeviceIndex);
        return true;
    }

    public void AcknowledgeQuit() => _system?.AcknowledgeQuit_Exiting();

    public int GetPoses(Span<RawDevicePose> poses, TrackedDevicePose_t[] scratch)
    {
        var sys = _system ?? throw new InvalidOperationException("OpenVR is not initialized.");
        sys.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0f, scratch);
        int n = Math.Min(poses.Length, scratch.Length);
        for (int i = 0; i < n; i++)
        {
            ref readonly var p = ref scratch[i];
            poses[i] = new RawDevicePose
            {
                Matrix = ToMatrix34(p.mDeviceToAbsoluteTracking),
                Velocity = new System.Numerics.Vector3(p.vVelocity.v0, p.vVelocity.v1, p.vVelocity.v2),
                AngularVelocity = new System.Numerics.Vector3(p.vAngularVelocity.v0, p.vAngularVelocity.v1, p.vAngularVelocity.v2),
                PoseIsValid = p.bPoseIsValid,
                DeviceIsConnected = p.bDeviceIsConnected,
                TrackingRunningOk = p.eTrackingResult == ETrackingResult.Running_OK,
            };
        }
        return n;
    }

    public VrDeviceClass GetDeviceClass(int index)
    {
        if (_system == null) return VrDeviceClass.Invalid;
        return _system.GetTrackedDeviceClass((uint)index) switch
        {
            ETrackedDeviceClass.Invalid => VrDeviceClass.Invalid,
            ETrackedDeviceClass.HMD => VrDeviceClass.Hmd,
            ETrackedDeviceClass.Controller => VrDeviceClass.Controller,
            ETrackedDeviceClass.GenericTracker => VrDeviceClass.GenericTracker,
            ETrackedDeviceClass.TrackingReference => VrDeviceClass.TrackingReference,
            ETrackedDeviceClass.DisplayRedirect => VrDeviceClass.DisplayRedirect,
            _ => VrDeviceClass.Other,
        };
    }

    public string GetDeviceString(int index, DeviceStringProperty property, StringBuilder sb)
    {
        if (_system == null) return "";
        var prop = property switch
        {
            DeviceStringProperty.SerialNumber => ETrackedDeviceProperty.Prop_SerialNumber_String,
            DeviceStringProperty.TrackingSystemName => ETrackedDeviceProperty.Prop_TrackingSystemName_String,
            DeviceStringProperty.ModelNumber => ETrackedDeviceProperty.Prop_ModelNumber_String,
            _ => ETrackedDeviceProperty.Prop_ManufacturerName_String,
        };
        var err = ETrackedPropertyError.TrackedProp_Success;
        sb.Clear();
        uint needed = _system.GetStringTrackedDeviceProperty((uint)index, prop, sb, (uint)sb.Capacity, ref err);
        if (err == ETrackedPropertyError.TrackedProp_BufferTooSmall && needed > 0)
        {
            sb.EnsureCapacity((int)needed);
            _system.GetStringTrackedDeviceProperty((uint)index, prop, sb, needed, ref err);
        }
        return err == ETrackedPropertyError.TrackedProp_Success ? sb.ToString() : "";
    }

    public bool TryGetRawZeroToStanding(out Matrix34 rawToStanding)
    {
        rawToStanding = default;
        if (_system == null) return false;
        rawToStanding = ToMatrix34(_system.GetRawZeroPoseToStandingAbsoluteTrackingPose());
        return true;
    }

    public bool TryGetWorkingStandingToRaw(out Matrix34 standingToRaw)
    {
        standingToRaw = default;
        if (_system == null) return false;
        var setup = OpenVR.ChaperoneSetup;
        if (setup == null) return false;
        var m = new HmdMatrix34_t();
        if (!setup.GetWorkingStandingZeroPoseToRawTrackingPose(ref m)) return false;
        standingToRaw = ToMatrix34(m);
        return true;
    }

    private static Matrix34 ToMatrix34(HmdMatrix34_t m) => new()
    {
        M00 = m.m0, M01 = m.m1, M02 = m.m2, M03 = m.m3,
        M10 = m.m4, M11 = m.m5, M12 = m.m6, M13 = m.m7,
        M20 = m.m8, M21 = m.m9, M22 = m.m10, M23 = m.m11,
    };
}
