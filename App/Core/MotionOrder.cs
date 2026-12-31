// Licensed under the MIT license.
using System.Threading;

namespace MouseWithoutBorders.Core;

// Both sockets of a peer share this state under PacketWindow.Gate. A datagram
// can overtake its TCP checkpoint. Keep at most the newest such position for
// one checkpoint interval. Never guess the ordering of a key or button event.
internal sealed class MotionOrder
{
    private object stream;
    private int current;
    private (object Stream, int Epoch, MOUSEDATA Point, long At)? pending;
    private long skipped, recovered, heldSince;
    internal long Skipped => Interlocked.Read(ref skipped);
    internal long Recovered => Interlocked.Read(ref recovered);

    internal bool Position(object source, int epoch, MOUSEDATA point, long now, DragLabRun run = null)
    {
        if (epoch == current && (stream == null || ReferenceEquals(source, stream)))
            return true;

        if (stream == null || unchecked(epoch - current) > 0)
        {
            if (pending.HasValue) { Interlocked.Increment(ref skipped); run?.Skipped(); }
            else heldSince = run == null ? 0 : DragLabMetrics.Now;
            pending = (source, epoch, point, now);
        }
        else { Interlocked.Increment(ref skipped); run?.Skipped(); }
        return false;
    }

    internal bool Checkpoint(object source, DATA packet, long now, out MOUSEDATA point, DragLabRun run = null)
    {
        point = default;
        stream = source;
        current = packet.Id;
        if (pending is not { } next) return false;
        if (ReferenceEquals(next.Stream, source) && InputQueue.Move(packet) && InputQueue.Absolute(packet.Md)
            && now - next.At <= 120)
        {
            if (unchecked(next.Epoch - current) > 0) return false;
            if (next.Epoch == current)
            {
                pending = null;
                point = next.Point;
                if (run != null && heldSince >= run.Started) run.Checkpoint(heldSince);
                run?.Recovered();
                Interlocked.Increment(ref recovered);
                return true;
            }
        }
        pending = null;
        if (run != null && heldSince >= run.Started) run.Checkpoint(heldSince);
        run?.Skipped();
        Interlocked.Increment(ref skipped);
        return false;
    }
}

// Keep delay spikes visible for a minute without retaining individual moves.
internal sealed class QueuePeaks
{
    private readonly (long Second, int Peak)[] samples = new (long, int)[60];

    internal void Record(long now, int delay)
    {
        if (delay <= 0) return;
        long second = now / 1000;
        lock (samples)
        {
            ref var sample = ref samples[second % samples.Length];
            if (sample.Second != second || sample.Peak < delay) sample = (second, delay);
        }
    }

    internal int Read(long now)
    {
        int peak = 0;
        lock (samples)
        {
            foreach (var entry in samples)
                if (entry.Second > now / 1000 - samples.Length && entry.Peak > peak) peak = entry.Peak;
        }
        return peak;
    }
}
