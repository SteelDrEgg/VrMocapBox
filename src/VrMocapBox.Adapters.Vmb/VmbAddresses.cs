namespace VrMocapBox.Adapters.Vmb;

/// <summary>OSC addresses and constants of the VMB protocol (see README for the message table).</summary>
public static class VmbAddresses
{
    public const string ProtocolId = "vmb";

    /// <summary>Current protocol version, sent in <see cref="Hello"/>.</summary>
    public const string Version = "1";

    public const int DefaultPort = 39590;

    public const string Hello = "/VMB/Hello";

    public const string TrackerPos = "/VMB/Tra/Pos";
    public const string TrackerInfo = "/VMB/Tra/Info";
    public const string TrackerEnd = "/VMB/Tra/End";

    public const string PoseRoot = "/VMB/Pose/Root";
    public const string PoseBone = "/VMB/Pose/Bone";
    public const string PoseEnd = "/VMB/Pose/End";

    // Reserved for face data (not implemented yet).
    public const string FaceVal = "/VMB/Face/Val";
    public const string FaceHead = "/VMB/Face/Head";
    public const string FaceEnd = "/VMB/Face/End";
}
