using System.Numerics;

namespace VrMocapBox.Core;

public enum DeviceClass { Unknown, Hmd, Controller, Tracker, TrackingReference }

public enum TrackingState { Ok, Lost, Invalid }

/// <summary>Position + rotation (Unity left-handed coordinates, meters). Used for bones (relative to the parent), the model root and the face head pose.</summary>
public struct RigidTransform : IEquatable<RigidTransform>
{
    public Vector3 Position;
    public Quaternion Rotation;

    public RigidTransform(Vector3 position, Quaternion rotation)
    {
        Position = position;
        Rotation = rotation;
    }

    public static RigidTransform Identity => new(Vector3.Zero, Quaternion.Identity);

    public readonly bool Equals(RigidTransform other) => Position == other.Position && Rotation == other.Rotation;
    public override readonly bool Equals(object? obj) => obj is RigidTransform t && Equals(t);
    public override readonly int GetHashCode() => HashCode.Combine(Position, Rotation);
    public static bool operator ==(RigidTransform a, RigidTransform b) => a.Equals(b);
    public static bool operator !=(RigidTransform a, RigidTransform b) => !a.Equals(b);
}

/// <summary>Absolute pose of a tracked device in space (Unity left-handed coordinates, meters).</summary>
public struct TrackedPose
{
    public Vector3 Position;
    public Quaternion Rotation;
    public Vector3? Velocity;
    public Vector3? AngularVelocity;
    public TrackingState State;

    public TrackedPose(Vector3 position, Quaternion rotation, Vector3? velocity = null, Vector3? angularVelocity = null, TrackingState state = TrackingState.Ok)
    {
        Position = position;
        Rotation = rotation;
        Velocity = velocity;
        AngularVelocity = angularVelocity;
        State = state;
    }

    public static TrackedPose Identity => new(Vector3.Zero, Quaternion.Identity);
}
