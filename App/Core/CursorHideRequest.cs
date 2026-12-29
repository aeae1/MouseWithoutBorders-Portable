// Licensed under the MIT license.
using System;

namespace MouseWithoutBorders.Core;

// The receive thread owns the peer input lock and must never wait for the UI
// thread, which can be closing that same connection. Every new show (even if
// already visible) makes callbacks for the previous switch obsolete.
internal sealed class CursorHideRequest
{
    private readonly object gate = new();
    private volatile bool visible = true;
    private int generation;
    private bool pending;

    internal bool Visible
    {
        get => visible;
        set
        {
            lock (gate)
            {
                generation++;
                pending = false;
                visible = value;
            }
        }
    }

    internal int StartCover()
    {
        lock (gate)
        {
            visible = true;
            pending = false;
            return ++generation;
        }
    }

    internal bool IsCurrent(int ticket)
    {
        lock (gate) return visible && !pending && generation == ticket;
    }

    internal void Post(Action<Action> dispatch, Action hide)
    {
        int ticket;
        lock (gate)
        {
            if (!visible || pending) return;
            pending = true;
            ticket = generation;
        }
        try
        {
            dispatch(() =>
            {
                lock (gate)
                {
                    if (ticket != generation) return;
                    pending = false;
                }
                hide();
            });
        }
        catch
        {
            lock (gate) { if (ticket == generation) pending = false; }
            throw;
        }
    }
}
