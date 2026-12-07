using System.Diagnostics;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// Per-frame framing of VMB: sends <c>/VMB/Hello s:version</c> on the first frame and then at least once per second, so receivers can
/// check the protocol version. One instance per transmitter.
/// </summary>
public sealed class VmbFramer : IOscFramer
{
    private readonly long _intervalTicks;
    private bool _sentOnce;
    private long _lastHello;

    public VmbFramer() : this(TimeSpan.FromSeconds(1)) { }

    public VmbFramer(TimeSpan interval) => _intervalTicks = (long)(interval.TotalSeconds * Stopwatch.Frequency);

    public void EndFrame(IOscSink sink)
    {
        long now = sink.NowTicks;
        if (_sentOnce && now - _lastHello < _intervalTicks) return;
        _sentOnce = true;
        _lastHello = now;
        sink.Add(VmbAddresses.Hello, [OscArg.String(VmbAddresses.Version)]);
    }
}
