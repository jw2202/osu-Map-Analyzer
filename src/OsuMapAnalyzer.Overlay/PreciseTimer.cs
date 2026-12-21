using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// A timer whose waits take as long as asked.
/// </summary>
/// <remarks>
/// The ordinary waits (Thread.Sleep, a wait with a timeout) only end on the system's timer tick, which for a
/// program nobody is looking at comes every 15.6 ms: a wait of 16 ms then takes 16 to 31, measured at 26 on
/// average on the machine this was written on, and asking for a finer tick (timeBeginPeriod) is not honoured
/// for windows that cannot be seen. Windows 10 (1803) and later have a kind of waitable timer that is exempt
/// from all that; a wait of 8.33 ms on it measured 8.4 to 9.1.
/// </remarks>
internal sealed class PreciseTimer : WaitHandle
{
    private const uint create_waitable_timer_high_resolution = 0x00000002;
    private const uint timer_all_access = 0x1F0003;

    private PreciseTimer(IntPtr handle)
    {
        SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }

    /// <summary>Null where the system has no such timer; the caller then makes do with ordinary waits.</summary>
    public static PreciseTimer? TryCreate()
    {
        IntPtr handle = CreateWaitableTimerExW(IntPtr.Zero, null, create_waitable_timer_high_resolution, timer_all_access);
        return handle == IntPtr.Zero ? null : new PreciseTimer(handle);
    }

    /// <summary>Makes the timer signal once, <paramref name="delay"/> from now. Wait on it like on any wait handle.</summary>
    public void Start(TimeSpan delay)
    {
        // Negative: relative to now, in units of 100 ns.
        long due = -Math.Max(1, delay.Ticks);
        SetWaitableTimer(SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr routine, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}

/// <summary>
/// Calls back at a steady pace on a thread of its own while it is running: the beat a transition is drawn to
/// when it has to be drawn picture by picture.
/// </summary>
internal sealed class FrameClock : IDisposable
{
    private readonly TimeSpan interval;
    private readonly Action tick;
    private readonly PreciseTimer? timer = PreciseTimer.TryCreate();
    private readonly ManualResetEventSlim running = new ManualResetEventSlim();
    private readonly ManualResetEventSlim stopped = new ManualResetEventSlim();
    private readonly Thread thread;

    public FrameClock(TimeSpan interval, Action tick)
    {
        this.interval = interval;
        this.tick = tick;
        thread = new Thread(run) { IsBackground = true, Name = "frame clock" };
        thread.Start();
    }

    public bool IsRunning => running.IsSet;

    public void Start() => running.Set();

    public void Stop() => running.Reset();

    private void run()
    {
        var handles = timer == null ? null : new WaitHandle[] { stopped.WaitHandle, timer };

        while (!stopped.IsSet)
        {
            // Idle until there is a transition to draw.
            if (WaitHandle.WaitAny(new[] { stopped.WaitHandle, running.WaitHandle }) == 0)
                return;

            if (timer != null)
            {
                timer.Start(interval);

                if (WaitHandle.WaitAny(handles!) == 0)
                    return;
            }
            else if (stopped.Wait(interval))
                return;

            if (running.IsSet)
                tick();
        }
    }

    public void Dispose()
    {
        stopped.Set();
        thread.Join(TimeSpan.FromSeconds(1));
        timer?.Dispose();
    }
}
