using System.Diagnostics;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Counts events per second over one-second windows. Thread-safe (one writer, any reader).</summary>
internal sealed class RateMeter
{
    private readonly object _gate = new();
    private long _windowStart;
    private int _count;
    private double _rate;

    public void Add() => Add(Stopwatch.GetTimestamp());

    public void Add(long now)
    {
        lock (_gate) { Roll(now); _count++; }
    }

    public double Read() => Read(Stopwatch.GetTimestamp());

    public double Read(long now)
    {
        lock (_gate) { Roll(now); return _rate; }
    }

    public void Reset()
    {
        lock (_gate) { _windowStart = 0; _count = 0; _rate = 0; }
    }

    private void Roll(long now)
    {
        if (_windowStart == 0) { _windowStart = now; return; }
        long elapsed = now - _windowStart;
        if (elapsed < Stopwatch.Frequency) return;
        _rate = _count * (double)Stopwatch.Frequency / elapsed;
        _count = 0;
        _windowStart = now;
    }
}
