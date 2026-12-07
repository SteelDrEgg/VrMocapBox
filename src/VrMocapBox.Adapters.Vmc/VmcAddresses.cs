namespace VrMocapBox.Adapters.Vmc;

/// <summary>OSC addresses of the official VMC protocol (https://protocol.vmc.info/specification). Nothing custom.</summary>
public static class VmcAddresses
{
    public const string Prefix = "/VMC/Ext/";

    public const string Ok = "/VMC/Ext/OK";
    public const string Time = "/VMC/Ext/T";
    public const string RootPos = "/VMC/Ext/Root/Pos";
    public const string BonePos = "/VMC/Ext/Bone/Pos";
    public const string BlendVal = "/VMC/Ext/Blend/Val";
    public const string BlendApply = "/VMC/Ext/Blend/Apply";
    public const string HmdPos = "/VMC/Ext/Hmd/Pos";
    public const string ConPos = "/VMC/Ext/Con/Pos";
    public const string TraPos = "/VMC/Ext/Tra/Pos";
    public const string HmdPosLocal = "/VMC/Ext/Hmd/Pos/Local";
    public const string ConPosLocal = "/VMC/Ext/Con/Pos/Local";
    public const string TraPosLocal = "/VMC/Ext/Tra/Pos/Local";

    /// <summary>Protocol control messages: never "unknown" on a receiver, never stored by an input, sent by <see cref="VmcFramer"/>.</summary>
    public static IReadOnlyCollection<string> Control { get; } = [Ok, Time, BlendApply];

    public static bool IsControl(string address) => address is Ok or Time or BlendApply;
}
