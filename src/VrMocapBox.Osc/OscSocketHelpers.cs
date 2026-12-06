using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace VrMocapBox.Osc;

internal static class OscSocketHelpers
{
    /// <summary>Disable WSAECONNRESET reports for UDP (Windows only).</summary>
    public static void DisableConnReset(Socket s)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { s.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); }
        catch { /* best effort */ }
    }
}
