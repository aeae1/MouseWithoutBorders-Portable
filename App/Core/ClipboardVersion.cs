// Licensed under the MIT license.
using System;

namespace MouseWithoutBorders.Core;

// Lamport order for ordinary copies. A peer id is authenticated by the input
// link. It is never supplied by a clipboard payload or by a wall clock.
internal readonly record struct ClipboardVersion(long Counter, uint Origin) : IComparable<ClipboardVersion>
{
    internal ClipboardVersion Next(uint origin) => new(checked(Counter + 1), origin);
    public int CompareTo(ClipboardVersion other)
    {
        int order = Counter.CompareTo(other.Counter);
        return order == 0 ? Origin.CompareTo(other.Origin) : order;
    }
}

// One per pair of live peers, shared by both directions and their standby
// sockets. A dropped session has no outbox to replay on the next connection.
internal sealed class ClipboardClock
{
    private ClipboardVersion winner;
    private long known;
    private const long MaxRemote = (1L << 55) - 1;
    internal long Counter { get { lock (this) return known; } }

    internal void Synchronize(long counter)
    {
        lock (this)
            if (counter is > 0 and <= MaxRemote) known = Math.Max(known, counter);
    }

    internal ClipboardVersion Local(uint origin)
    {
        lock (this)
        {
            winner = new ClipboardVersion(known, origin).Next(origin);
            known = winner.Counter;
            return winner;
        }
    }

    internal bool Accept(ClipboardVersion version)
    {
        lock (this)
        {
            if (version.Counter is <= 0 or > MaxRemote || version.CompareTo(winner) <= 0) return false;
            winner = version;
            known = Math.Max(known, version.Counter);
            return true;
        }
    }
}
