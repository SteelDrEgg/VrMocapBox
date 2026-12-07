using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.Vmt.Tests;

/// <summary>A merged tracker frame plus the tick time it is sent at.</summary>
internal sealed record TickFrame(TrackerFrame Frame, long Ticks);

internal static class TickFrameExtensions
{
    public static void Send(this VmtOutput o, TickFrame f) => o.Send(f.Frame, f.Ticks);
}
