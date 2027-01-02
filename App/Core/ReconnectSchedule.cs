// Licensed under the MIT license.
using System;
using System.Threading;

namespace MouseWithoutBorders.Core;

// UI thread only. Use the existing desktop timer so shutdown or a desktop
// change cannot leave a delayed callback operating on a replacement hub.
internal sealed class ReconnectSchedule
{
    internal enum Work { None, Reopen, RefreshClients, Hotkey }

    private sealed record Pending(object Owner, long Due, int Request);
    private Pending pending;

    // Drop only work scheduled for the old desktop, keeping any newer request.
    internal void Cancel(ref int signal)
    {
        if (pending != null) Consume(ref signal);
    }

    private bool Consume(ref int signal)
    {
        int request = pending.Request;
        pending = null;
        return Interlocked.CompareExchange(ref signal, request > 0 ? request - 1 : 0, request) == request;
    }

    internal Work Poll(ref int signal, object owner, long now, bool periodic, Func<bool> connected)
    {
        int request = Volatile.Read(ref signal);
        if (pending?.Request != request) pending = null;

        if (request == InitAndCleanup.REOPEN_WHEN_HOTKEY)
            return Interlocked.CompareExchange(ref signal, 0, request) == request ? Work.Hotkey : Work.None;

        bool reset = request == InitAndCleanup.REOPEN_WHEN_WSAECONNRESET;
        if (pending == null)
        {
            if (!reset && request != 10 && !(periodic && request > 0)) return Work.None;
            if (!reset && request != 10 && connected())
            {
                Interlocked.CompareExchange(ref signal, 0, request);
                return Work.None;
            }

            pending = new Pending(owner, now + 1000, request);
            return Work.None;
        }

        bool replaced = !ReferenceEquals(pending.Owner, owner);
        if (!replaced && now < pending.Due) return Work.None;
        if (!Consume(ref signal) || replaced) return Work.None;
        if (reset) return Work.RefreshClients;
        return connected() ? Work.None : Work.Reopen;
    }
}
