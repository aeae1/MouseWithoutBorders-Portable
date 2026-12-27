// Licensed under the MIT license.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MouseWithoutBorders.Core;

// One worker owns one reusable, unnamed, auto-reset timer. No changes to
// Windows timer resolution, and no spinning for the last fraction of a ms.
internal sealed class TransferClock : IDisposable
{
    private const uint HighResolutionFlag = 0x2, SynchronizeAndModify = 0x00100002;
    private const int MaxSliceMs = 1000;
    private readonly object gate = new();
    private readonly ManualResetEvent shutdown = new(false);
    private readonly WaitHandle[] fallback;
    private WaitHandle[] precise;
    private int disposed;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
        nint callback, nint argument, bool resume);

    private sealed class TimerWait : WaitHandle
    {
        internal TimerWait(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    internal TransferClock() : this(true) { }

    internal TransferClock(bool allowHighResolution)
    {
        fallback = [shutdown, null];
        if (!allowHighResolution || !OperatingSystem.IsWindows()) return;
        try
        {
            var handle = CreateWaitableTimerExW(0, 0, HighResolutionFlag, SynchronizeAndModify);
            if (handle.IsInvalid) handle.Dispose();
            else precise = [shutdown, null, new TimerWait(handle)];
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    internal bool HighResolution => Volatile.Read(ref precise) != null;

    // A negative native due time means relative 100 ns units. Slice longer
    // deadlines so resume from sleep is rechecked against the monotonic clock.
    internal static long RelativeTicks(double ms) =>
        -(long)Math.Ceiling(Math.Min(ms, MaxSliceMs) * TimeSpan.TicksPerMillisecond);

    private bool Arm(double remaining)
    {
        if (precise == null) return false;
        long ticks = RelativeTicks(remaining);
        try
        {
            if (SetWaitableTimer(precise[2].SafeWaitHandle, ref ticks, 0, 0, 0, false)) return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        DisableTimer();
        return false;
    }

    internal void WaitUntil(double dueMs, CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            if (!double.IsFinite(dueMs) || dueMs - ProbeHistory.Clock > 1_200_000)
                throw new ArgumentOutOfRangeException(nameof(dueMs));
            while (true)
            {
                double remaining = dueMs - ProbeHistory.Clock;
                if (remaining <= 0) return;
                bool armed = Arm(remaining);
                var handles = armed ? precise : fallback;
                handles[1] = token.WaitHandle;
                int result;
                try
                {
                    int timeout = (int)Math.Ceiling(Math.Min(remaining, MaxSliceMs));
                    // A failed timer must never strand the benchmark worker.
                    result = WaitHandle.WaitAny(handles, armed ? timeout + 100 : timeout);
                }
                finally { handles[1] = null; } // Do not retain the caller's cancellation handle.
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
                if (armed && result == WaitHandle.WaitTimeout) DisableTimer();
            }
        }
    }

    private void DisableTimer() => Interlocked.Exchange(ref precise, null)?[2].Dispose();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        shutdown.Set();
        lock (gate)
        {
            DisableTimer();
            shutdown.Dispose();
        }
    }
}
