// Licensed under the MIT license.
namespace MouseWithoutBorders.Core;

// Only one consent prompt can be visible. While it is open, keep the most
// recent replacement and its switch request together, under the same lock.
internal sealed class ClipboardOffers
{
    internal sealed record Copy(ID Source, int Offer, int Count, long Time);
    private readonly object sync = new();
    private Copy latest, active;
    private bool requested;

    internal void Replace(Copy value)
    {
        lock (sync)
        {
            latest = value;
            requested = value != null && active?.Source == value.Source;
        }
    }

    internal void Revoke(ID source, int offer)
    {
        lock (sync)
        {
            if (latest?.Source == source && latest.Offer == offer)
            {
                latest = null;
                requested = false;
            }
        }
    }

    internal bool Request(ID source, out Copy copy)
    {
        lock (sync)
        {
            copy = null;
            if (latest == null || (source != ID.NONE && latest.Source != source)) return false;
            if (active == null) copy = active = latest;
            else if (active != latest) requested = true;
            return true;
        }
    }

    internal bool Current(Copy copy, long now)
    {
        lock (sync)
            return copy != null && copy == latest && copy == active &&
                now - copy.Time <= Clipboard.BIG_CLIPBOARD_DATA_TIMEOUT;
    }

    internal Copy Finish(Copy copy)
    {
        lock (sync)
        {
            if (active != copy) return null;
            if (latest == active) latest = null;
            active = requested ? latest : null;
            requested = false;
            return active;
        }
    }
}
