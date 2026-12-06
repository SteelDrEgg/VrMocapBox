using System.Numerics;

namespace VrMocapBox.Adapters.SteamVR;

/// <summary>Device class as reported by OpenVR (mirrors ETrackedDeviceClass without exposing Valve types).</summary>
public enum VrDeviceClass { Invalid, Hmd, Controller, GenericTracker, TrackingReference, DisplayRedirect, Other }

public enum DeviceStringProperty { SerialNumber, TrackingSystemName, ModelNumber, ManufacturerName }

public enum RuntimeEventKind { Other, Quit, DeviceActivated, DeviceDeactivated }

public readonly record struct RuntimeEvent(RuntimeEventKind Kind, int DeviceIndex);

/// <summary>Row-major 3x4 rigid transform (OpenVR HmdMatrix34_t): rotation in M00..M22, translation in M03/M13/M23.</summary>
public struct Matrix34
{
    public float M00, M01, M02, M03;
    public float M10, M11, M12, M13;
    public float M20, M21, M22, M23;

    public static Matrix34 Identity => new() { M00 = 1, M11 = 1, M22 = 1 };

    /// <summary>Builds from 12 row-major values.</summary>
    public static Matrix34 FromRowMajor(ReadOnlySpan<float> m)
    {
        if (m.Length < 12) throw new ArgumentException("Need 12 values.", nameof(m));
        return new Matrix34
        {
            M00 = m[0], M01 = m[1], M02 = m[2], M03 = m[3],
            M10 = m[4], M11 = m[5], M12 = m[6], M13 = m[7],
            M20 = m[8], M21 = m[9], M22 = m[10], M23 = m[11],
        };
    }
}

/// <summary>One raw pose entry, as returned by GetDeviceToAbsoluteTrackingPose (right-handed OpenVR space).</summary>
public struct RawDevicePose
{
    public Matrix34 Matrix;
    public Vector3 Velocity;
    public Vector3 AngularVelocity;
    public bool PoseIsValid;
    public bool DeviceIsConnected;
    /// <summary>True when eTrackingResult == Running_OK.</summary>
    public bool TrackingRunningOk;
}

/// <summary>Thin abstraction over the OpenVR API so the source can be tested without SteamVR.</summary>
public interface IOpenVrRuntime
{
    /// <summary>Maximum number of device slots (k_unMaxTrackedDeviceCount, 64).</summary>
    int MaxDevices { get; }
    bool IsInitialized { get; }
    /// <summary>True if a SteamVR runtime is installed. May throw DllNotFoundException when openvr_api.dll is missing.</summary>
    bool IsRuntimeInstalled();
    /// <summary>Initializes as a background application. Never launches SteamVR; fails if it is not running.</summary>
    bool TryInit(out string error);
    void Shutdown();
    /// <summary>Fills <paramref name="poses"/> (standing universe, 0 s prediction); returns the number of entries filled.</summary>
    int GetPoses(Span<RawDevicePose> poses);
    VrDeviceClass GetDeviceClass(int index);
    string GetDeviceString(int index, DeviceStringProperty property);
    /// <summary>Pops the next pending event, if any.</summary>
    bool PollEvent(out RuntimeEvent ev);
    /// <summary>Calls AcknowledgeQuit_Exiting (at most once per shared OpenVR connection).</summary>
    void AcknowledgeQuit();
    /// <summary>
    /// Standing-universe origin expressed in raw tracking space (the inverse of GetRawZeroPoseToStandingAbsoluteTrackingPose).
    /// False when not initialized or the runtime returned an invalid (non-finite / zero-rotation) matrix.
    /// </summary>
    bool TryGetStandingToRawMatrix(out Matrix34 standingToRaw);
    /// <summary>Same as <see cref="TryGetStandingToRawMatrix"/> but from the chaperone setup working copy (diagnostics/comparison).</summary>
    bool TryGetWorkingStandingToRawMatrix(out Matrix34 standingToRaw);
}
