namespace VrMocapBox.Adapters.Vmt;

/// <summary>Fixed identity of the bundled VMB SteamVR driver (fork of VMT, see third_party/vmb-driver.SOURCE.txt).</summary>
public static class VmbDriverConstants
{
    /// <summary>Driver name in driver.vrdrivermanifest; SteamVR requires it to be unique.</summary>
    public const string DriverName = "vmb";
    /// <summary>UDP port the driver listens on for /VMT/* OSC (upstream VMT uses 39570).</summary>
    public const int ReceivePort = 39580;
    /// <summary>UDP port on 127.0.0.1 the driver sends /VMT/Out/* feedback to (upstream VMT uses 39571).</summary>
    public const int SendPort = 39581;
    /// <summary>Prop_TrackingSystemName_String of the driver's trackers.</summary>
    public const string TrackingSystemName = "VrMocapBox";
    /// <summary>Serial number prefix of the driver's trackers (VMB_0 .. VMB_57).</summary>
    public const string SerialPrefix = "VMB_";
    /// <summary>Folder, relative to the application directory, that holds the bundled driver.</summary>
    public const string BundledRelativePath = @"driver\vmb";
}
