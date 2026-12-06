using System.Numerics;

namespace VrMocapBox.Core;

/// <summary>OpenVR (right-handed, +Y up, -Z forward) to/from Unity (left-handed, +Y up, +Z forward).</summary>
public static class CoordinateConversion
{
    public static Vector3 OpenVrToUnityPosition(Vector3 v) => new(v.X, v.Y, -v.Z);
    public static Vector3 UnityToOpenVrPosition(Vector3 v) => new(v.X, v.Y, -v.Z);

    public static Vector3 OpenVrToUnityVelocity(Vector3 v) => new(v.X, v.Y, -v.Z);
    public static Vector3 UnityToOpenVrVelocity(Vector3 v) => new(v.X, v.Y, -v.Z);

    public static Quaternion OpenVrToUnityRotation(Quaternion q) => new(-q.X, -q.Y, q.Z, q.W);
    public static Quaternion UnityToOpenVrRotation(Quaternion q) => new(-q.X, -q.Y, q.Z, q.W);

    /// <summary>Angular velocity is a pseudovector, so it transforms as (-x, -y, z).</summary>
    public static Vector3 OpenVrToUnityAngularVelocity(Vector3 v) => new(-v.X, -v.Y, v.Z);
    public static Vector3 UnityToOpenVrAngularVelocity(Vector3 v) => new(-v.X, -v.Y, v.Z);

    public static TrackedPose OpenVrToUnity(in TrackedPose p) => new(
        OpenVrToUnityPosition(p.Position),
        OpenVrToUnityRotation(p.Rotation),
        p.Velocity is { } v ? OpenVrToUnityVelocity(v) : null,
        p.AngularVelocity is { } a ? OpenVrToUnityAngularVelocity(a) : null,
        p.State);

    public static TrackedPose UnityToOpenVr(in TrackedPose p) => new(
        UnityToOpenVrPosition(p.Position),
        UnityToOpenVrRotation(p.Rotation),
        p.Velocity is { } v ? UnityToOpenVrVelocity(v) : null,
        p.AngularVelocity is { } a ? UnityToOpenVrAngularVelocity(a) : null,
        p.State);
}
