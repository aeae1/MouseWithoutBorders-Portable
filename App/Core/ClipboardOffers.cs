// Licensed under the MIT license.
namespace MouseWithoutBorders.Core;

// Switching arms a selection for a keyboard paste. Only an explicit request
// can reserve it for consent. Replacing a selection never inherits consent.
internal sealed class ClipboardOffers
{
    internal sealed record Copy(ID Source, int Offer, int Count, long Time,
        uint Sequence = 0, object Session = null)
    {
        internal bool Fresh(long now) => now >= Time && now - Time <= Clipboard.BIG_CLIPBOARD_DATA_TIMEOUT;
        internal bool Live(long now, uint sequence, object session) =>
            Fresh(now) && Sequence == sequence && Session != null && ReferenceEquals(Session, session);
    }
    private readonly object sync = new();
    private Copy latest, active;
    private bool armed, requested;

    internal void Replace(Copy value)
    {
        lock (sync)
        {
            latest = value;
            armed = requested = false;
        }
    }

    internal void Revoke(ID source, int offer)
    {
        lock (sync)
        {
            if (latest?.Source == source && latest.Offer == offer)
            {
                latest = null;
                armed = requested = false;
            }
        }
    }

    internal bool Arm(ID source)
    {
        lock (sync) return armed = latest != null && latest.Source == source;
    }

    internal void Disarm()
    {
        lock (sync) armed = false;
    }

    internal Copy Candidate(ID source, bool keyboard)
    {
        lock (sync)
        {
            if (latest == null || (keyboard && !armed) ||
                (source != ID.NONE && source != latest.Source)) return null;
            return latest;
        }
    }

    internal bool Request(ID source, out Copy copy, Copy expected = null, bool keyboard = false)
    {
        lock (sync)
        {
            copy = null;
            if (latest == null || (source != ID.NONE && latest.Source != source) ||
                (expected != null && !ReferenceEquals(expected, latest)) || (keyboard && !armed)) return false;
            if (active == null) copy = active = latest;
            else if (!ReferenceEquals(active, latest)) requested = true;
            return true;
        }
    }

    internal bool Current(Copy copy, long now)
    {
        lock (sync)
            return copy != null && ReferenceEquals(copy, latest) && ReferenceEquals(copy, active) && copy.Fresh(now);
    }

    internal Copy Finish(Copy copy)
    {
        lock (sync)
        {
            if (!ReferenceEquals(active, copy)) return null;
            if (ReferenceEquals(latest, active)) latest = null;
            active = requested ? latest : null;
            requested = false;
            return active;
        }
    }
}
