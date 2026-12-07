using System.Diagnostics;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>Events per second over one-second windows; reading after a quiet period yields 0.</summary>
internal sealed class RateMeter
{
    private readonly object _gate = new();
    private long _start = Stopwatch.GetTimestamp();
    private long _count;
    private double _rate;

    public void Add(long n = 1)
    {
        lock (_gate) _count += n;
    }

    public double Rate
    {
        get
        {
            lock (_gate)
            {
                long now = Stopwatch.GetTimestamp();
                double elapsed = (now - _start) / (double)Stopwatch.Frequency;
                if (elapsed >= 1.0)
                {
                    _rate = _count / elapsed;
                    _count = 0;
                    _start = now;
                }
                return _rate;
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _start = Stopwatch.GetTimestamp();
            _count = 0;
            _rate = 0;
        }
    }
}
