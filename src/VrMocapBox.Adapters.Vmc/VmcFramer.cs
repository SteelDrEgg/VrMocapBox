using System.Diagnostics;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>
/// Per-frame VMC trailer (one instance per transmitter): <c>/VMC/Ext/Blend/Apply</c> (only when blend shapes were sent this frame),
/// <c>/VMC/Ext/T</c> (seconds since the framer was created) and <c>/VMC/Ext/OK i:1</c>, in that order, after all outputs.
/// </summary>
public sealed class VmcFramer : IOscFramer
{
    private readonly long _startTicks;

    public VmcFramer() : this(Stopwatch.GetTimestamp()) { }

    /// <summary>Test seam: <paramref name="startTicks"/> is the Stopwatch timestamp that counts as time zero.</summary>
    public VmcFramer(long startTicks) => _startTicks = startTicks;

    public void EndFrame(IOscSink sink)
    {
        if (sink.HasSent(VmcAddresses.BlendVal)) sink.Add(VmcAddresses.BlendApply, ReadOnlySpan<OscArg>.Empty);
        double seconds = Math.Max(0, (sink.NowTicks - _startTicks) / (double)Stopwatch.Frequency);
        sink.Add(VmcAddresses.Time, [OscArg.Float((float)seconds)]);
        sink.Add(VmcAddresses.Ok, [OscArg.Int(1)]);
    }
}
