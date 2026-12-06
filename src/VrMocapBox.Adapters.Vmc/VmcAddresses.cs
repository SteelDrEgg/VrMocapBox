namespace VrMocapBox.Adapters.Vmc;

/// <summary>OSC addresses used by the VMC protocol and our velocity extension.</summary>
public static class VmcAddresses
{
    public const string Ok = "/VMC/Ext/OK";
    public const string Time = "/VMC/Ext/T";
    public const string RootPos = "/VMC/Ext/Root/Pos";
    public const string BonePos = "/VMC/Ext/Bone/Pos";
    public const string BlendVal = "/VMC/Ext/Blend/Val";
    public const string BlendApply = "/VMC/Ext/Blend/Apply";
    public const string HmdPos = "/VMC/Ext/Hmd/Pos";
    public const string ConPos = "/VMC/Ext/Con/Pos";
    public const string TraPos = "/VMC/Ext/Tra/Pos";
    /// <summary>Custom extension: s:serial fff:linearVelocity fff:angularVelocity (Unity left-handed).</summary>
    public const string TraVel = "/VMB/Tra/Vel";
    /// <summary>Custom extension: s:serial i:deviceClass (<see cref="VrMocapBox.Core.DeviceClass"/> as int) s:displayName.</summary>
    public const string DevInfo = "/VMB/Dev/Info";
}
