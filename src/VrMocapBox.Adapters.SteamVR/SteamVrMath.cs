using System.Numerics;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.SteamVR;

/// <summary>Pure helpers of the SteamVR adapter.</summary>
public static class SteamVrMath
{
    public const string VmtTrackingSystemName = "VirtualMotionTracker";
    public const string VmtSerialPrefix = "VMT_";
    // Our own SteamVR driver's devices. Must match VmbDriverConstants in the Vmt adapter (this project cannot reference it).
    public const string VmbTrackingSystemName = "VrMocapBox";
    public const string VmbSerialPrefix = "VMB_";

    /// <summary>Row-major 3x4 right-handed OpenVR transform to position + unit quaternion (still in OpenVR space).</summary>
    public static (Vector3 Position, Quaternion Rotation) MatrixToPose(in Matrix34 m)
    {
        var pos = new Vector3(m.M03, m.M13, m.M23);
        return (pos, MatrixToQuaternion(m));
    }

    /// <summary>Shepperd's method, picks the largest diagonal term for numerical stability. Rotation R acts on column vectors (v' = R v).</summary>
    public static Quaternion MatrixToQuaternion(in Matrix34 m)
    {
        double m00 = m.M00, m01 = m.M01, m02 = m.M02, m10 = m.M10, m11 = m.M11, m12 = m.M12, m20 = m.M20, m21 = m.M21, m22 = m.M22;
        if (!float.IsFinite(m.M00 + m.M01 + m.M02 + m.M10 + m.M11 + m.M12 + m.M20 + m.M21 + m.M22)
            || m00 * m00 + m10 * m10 + m20 * m20 < 1e-12)
            return Quaternion.Identity; // not a rotation (e.g. all zeros from an invalid pose)
        double w, x, y, z;
        double trace = m00 + m11 + m22;
        if (trace > 0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2;
            w = 0.25 * s; x = (m21 - m12) / s; y = (m02 - m20) / s; z = (m10 - m01) / s;
        }
        else if (m00 >= m11 && m00 >= m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2;
            w = (m21 - m12) / s; x = 0.25 * s; y = (m01 + m10) / s; z = (m02 + m20) / s;
        }
        else if (m11 >= m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2;
            w = (m02 - m20) / s; x = (m01 + m10) / s; y = 0.25 * s; z = (m12 + m21) / s;
        }
        else
        {
            double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2;
            w = (m10 - m01) / s; x = (m02 + m20) / s; y = (m12 + m21) / s; z = 0.25 * s;
        }

        double len = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (!(len > 1e-12) || double.IsNaN(len) || double.IsInfinity(len)) return Quaternion.Identity;
        return new Quaternion((float)(x / len), (float)(y / len), (float)(z / len), (float)(w / len));
    }

    public static DeviceClass MapDeviceClass(VrDeviceClass c) => c switch
    {
        VrDeviceClass.Hmd => DeviceClass.Hmd,
        VrDeviceClass.Controller => DeviceClass.Controller,
        VrDeviceClass.GenericTracker => DeviceClass.Tracker,
        VrDeviceClass.TrackingReference => DeviceClass.TrackingReference,
        _ => DeviceClass.Unknown,
    };

    /// <summary>True for virtual devices created by upstream VMT or by our own VrMocapBox driver, which must not loop back.</summary>
    public static bool IsVirtualDevice(string? trackingSystemName, string? serial) =>
        string.Equals(trackingSystemName, VmtTrackingSystemName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(trackingSystemName, VmbTrackingSystemName, StringComparison.OrdinalIgnoreCase)
        || (serial?.StartsWith(VmtSerialPrefix, StringComparison.OrdinalIgnoreCase) ?? false)
        || (serial?.StartsWith(VmbSerialPrefix, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>Inverse of a rigid transform: R^T and -R^T t.</summary>
    public static Matrix34 InvertRigid(in Matrix34 m) => new()
    {
        M00 = m.M00, M01 = m.M10, M02 = m.M20,
        M10 = m.M01, M11 = m.M11, M12 = m.M21,
        M20 = m.M02, M21 = m.M12, M22 = m.M22,
        M03 = -(m.M00 * m.M03 + m.M10 * m.M13 + m.M20 * m.M23),
        M13 = -(m.M01 * m.M03 + m.M11 * m.M13 + m.M21 * m.M23),
        M23 = -(m.M02 * m.M03 + m.M12 * m.M13 + m.M22 * m.M23),
    };

    /// <summary>True when all 12 values are finite and the first rotation column is non-degenerate (rejects all-zero matrices).</summary>
    public static bool IsValidRigid(in Matrix34 m)
    {
        float sum = m.M00 + m.M01 + m.M02 + m.M03 + m.M10 + m.M11 + m.M12 + m.M13 + m.M20 + m.M21 + m.M22 + m.M23;
        if (!float.IsFinite(sum)) return false;
        double c0 = (double)m.M00 * m.M00 + (double)m.M10 * m.M10 + (double)m.M20 * m.M20;
        double c1 = (double)m.M01 * m.M01 + (double)m.M11 * m.M11 + (double)m.M21 * m.M21;
        double c2 = (double)m.M02 * m.M02 + (double)m.M12 * m.M12 + (double)m.M22 * m.M22;
        return c0 > 1e-6 && c1 > 1e-6 && c2 > 1e-6;
    }

    /// <summary>Builds the pose in OpenVR space with the given tracking state, then converts to Unity left-handed space.</summary>
    public static TrackedPose ToUnityPose(in RawDevicePose raw)
    {
        var (pos, rot) = MatrixToPose(raw.Matrix);
        bool ok = raw.PoseIsValid && raw.TrackingRunningOk;
        var openVr = new TrackedPose(pos, rot, raw.Velocity, raw.AngularVelocity, ok ? TrackingState.Ok : TrackingState.Lost);
        return CoordinateConversion.OpenVrToUnity(openVr);
    }
}
