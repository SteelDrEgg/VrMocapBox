using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VrMocapBox.Core;

/// <summary>
/// Waits until a Stopwatch timestamp. Uses a high-resolution waitable timer on Windows,
/// otherwise (or on failure) Thread.Sleep plus a final spin. One instance per thread.
/// </summary>
public sealed class HighResolutionTimer : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;
    private const int MaxChunkMs = 50;

    private static readonly long SpinTicks = Stopwatch.Frequency / 5000; // 0.2 ms
    private IntPtr _handle;
    private bool _periodRaised;

    public HighResolutionTimer()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var h = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
                if (h != IntPtr.Zero) _handle = h;
            }
            catch (Exception) { _handle = IntPtr.Zero; }
            if (_handle == IntPtr.Zero) RaiseTimerPeriod();
        }
    }

    // Fallback path: Thread.Sleep granularity is ~15 ms unless the system timer period is raised.
    private void RaiseTimerPeriod()
    {
        try { _periodRaised = timeBeginPeriod(1) == 0; }
        catch (Exception) { _periodRaised = false; }
    }

    /// <summary>True if a high-resolution waitable timer is in use.</summary>
    public bool IsHighResolution => _handle != IntPtr.Zero;

    /// <summary>Blocks until <paramref name="targetTimestamp"/> or until cancelled (checked at least every 50 ms).</summary>
    public void WaitUntil(long targetTimestamp, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            long remaining = targetTimestamp - Stopwatch.GetTimestamp();
            if (remaining <= 0) return;
            if (remaining > SpinTicks)
            {
                double ms = (remaining - SpinTicks) * 1000.0 / Stopwatch.Frequency;
                if (_handle != IntPtr.Zero && ms >= 0.1)
                {
                    double chunk = Math.Min(ms, MaxChunkMs);
                    if (!WaitHandleTimer(chunk)) { CloseHandle(_handle); _handle = IntPtr.Zero; RaiseTimerPeriod(); }
                }
                else if (ms >= 2)
                {
                    Thread.Sleep((int)Math.Min(ms - 1, MaxChunkMs));
                }
                else
                {
                    Thread.SpinWait(50);
                }
            }
            else
            {
                Thread.SpinWait(50);
            }
        }
    }

    private bool WaitHandleTimer(double ms)
    {
        long due = -(long)(ms * 10000.0); // 100 ns units, negative = relative
        if (due == 0) due = -1;
        if (!SetWaitableTimer(_handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) return false;
        WaitForSingleObject(_handle, (uint)(ms + 5));
        return true;
    }

    public void Dispose()
    {
        var h = _handle;
        _handle = IntPtr.Zero;
        if (h != IntPtr.Zero) CloseHandle(h);
        if (_periodRaised)
        {
            _periodRaised = false;
            try { timeEndPeriod(1); } catch (Exception) { }
        }
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeEndPeriod(uint period);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint desiredAccess);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completionRoutine, IntPtr arg, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
