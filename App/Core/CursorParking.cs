// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace MouseWithoutBorders.Core;

// Both windows live on the main UI thread. Preparing the destination first
// avoids ever moving the visible pointer to an uncovered parking spot.
internal sealed class CursorParking : IDisposable
{
    private readonly FormDot departure = new() { Passive = true };
    private readonly FormDot parked = new();

    internal CursorParking()
    {
        _ = departure.Handle;
        _ = parked.Handle;
    }

    internal bool Active => departure.Visible || parked.Visible;
    internal bool Blank => departure.HasBlankCursor || parked.HasBlankCursor;

    internal bool Park(Point target, Func<bool> current, Action<Point> move)
    {
        if (!current()) return false;
        bool keep = false;
        try
        {
            parked.ShowAt(target);
            Point from = Cursor.Position;
            if (!parked.Covers(from))
            {
                departure.ShowAt(from);
                if (!departure.TryBlank() || !parked.Covers(target) || !current() ||
                    Cursor.Position != from) return false;
                move(target);
            }

            // Switch to the destination's own blank handle before hiding
            // departure so its cleanup cannot restore an arrow over the target.
            keep = current() && parked.TryBlank();
            return keep;
        }
        finally
        {
            departure.Hide();
            if (!keep) parked.Hide();
        }
    }

    internal void Hide()
    {
        departure.Hide();
        parked.Hide();
    }

    public void Dispose()
    {
        departure.Dispose();
        parked.Dispose();
    }
}
