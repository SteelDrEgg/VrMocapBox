using System.Numerics;

namespace VrMocapBox.Core;

/// <summary>Stable string identity of a channel, e.g. "Body/LeftHand", "Root", "Device/LHR-1", "Face/JawOpen", "Param/X".</summary>
public readonly record struct ChannelPath(string Value)
{
    /// <summary>The "Root" channel (model root pose).</summary>
    public static ChannelPath Root { get; } = new("Root");

    public bool IsRoot => Value == "Root";
    public bool IsBody => Value.StartsWith("Body/", StringComparison.Ordinal);
    public bool IsDevice => Value.StartsWith("Device/", StringComparison.Ordinal);
    public bool IsFace => Value.StartsWith("Face/", StringComparison.Ordinal);
    public bool IsParam => Value.StartsWith("Param/", StringComparison.Ordinal);

    /// <summary>Text after the first '/', or the whole value when there is no prefix.</summary>
    public string Leaf
    {
        get
        {
            int i = Value.IndexOf('/');
            return i < 0 ? Value : Value[(i + 1)..];
        }
    }

    public static ChannelPath Body(string bone) => new("Body/" + bone);
    public static ChannelPath Device(string serial) => new("Device/" + serial);
    public static ChannelPath Face(string name) => new("Face/" + name);
    public static ChannelPath Param(string name) => new("Param/" + name);

    public override string ToString() => Value;
}

/// <summary>Kind of data carried by a channel.</summary>
public enum ChannelType { TrackedPose, BoneLocal, Scalar }

public enum DeviceClass { Unknown, Hmd, Controller, Tracker, TrackingReference }

public enum TrackingState { Ok, Lost, Invalid }

/// <summary>Optional descriptive data of a channel.</summary>
public sealed record ChannelMetadata(string? DisplayName = null, string? Serial = null, DeviceClass DeviceClass = DeviceClass.Unknown)
{
    public static ChannelMetadata Empty { get; } = new();
}

/// <summary>Declares a channel: path, type and metadata.</summary>
public sealed record ChannelDescriptor(ChannelPath Path, ChannelType Type, ChannelMetadata Metadata)
{
    public ChannelDescriptor(ChannelPath path, ChannelType type) : this(path, type, ChannelMetadata.Empty) { }
}

/// <summary>Absolute pose in space (Unity left-handed coordinates).</summary>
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

/// <summary>Humanoid bone pose relative to its parent bone.</summary>
public struct BoneLocal
{
    public Vector3 Position;
    public Quaternion Rotation;

    public BoneLocal(Vector3 position, Quaternion rotation)
    {
        Position = position;
        Rotation = rotation;
    }

    public static BoneLocal Identity => new(Vector3.Zero, Quaternion.Identity);
}
