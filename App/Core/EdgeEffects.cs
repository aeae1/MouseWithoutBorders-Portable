// Licensed under the MIT license.
using System;
using System.Drawing;

namespace MouseWithoutBorders.Core;

// The overlay always uses centered Mist. Only visibility and RGB vary
// across user choices. Reading a snapshot does not touch the settings file.
internal sealed record EdgeLook(Color Color, int Length, int Depth, int Opacity, int Speed,
    int Fade, bool Enabled, bool Pulse, bool ShowArrival, bool ShowExit, int Approach)
{
    internal static readonly EdgeLook Default = new(System.Drawing.Color.FromArgb(0, 205, 185),
        245, 120, 100, 16, 201, false, true, true, false, 212);
    private static volatile EdgeLook current = Default;
    internal static EdgeLook Current
    {
        get => current;
        set => current = value ?? throw new ArgumentNullException(nameof(value));
    }
}

internal enum CueKind { Push, Exit, Arrival, Cancel }

// Normalized edge position lets the PC displaying the cursor choose its
// own bounds, style and timing. A cue is advisory and cannot move a cursor.
internal readonly record struct EdgeCue(CueKind Kind, string Side, int Along, int Percent, int Energy,
    long At, int Hold)
{
    // Positive only for projections created locally after draining all peers.
    // This field is never serialized or counted as a push.
    internal int ApproachPx { get; init; }
    internal const int Tag = 0x45465831; // EFX1. Optional Hi subtype, ignored by older builds.
    internal static int Fraction(bool vertical, MyRectangle bounds, int x, int y)
    {
        long start = vertical ? bounds.Top : bounds.Left;
        long extent = (vertical ? bounds.Bottom : bounds.Right) - start - 1;
        if (extent <= 0) return 0;
        return (int)(Math.Clamp((vertical ? y : x) - start, 0L, extent) * 65535L / extent);
    }

    internal Point Anchor(Rectangle desktop)
    {
        int x = desktop.Left + (int)((Math.Max(0, desktop.Width - 1L) * Along + 32767) / 65535);
        int y = desktop.Top + (int)((Math.Max(0, desktop.Height - 1L) * Along + 32767) / 65535);
        return Side switch
        {
            "Left" => new Point(desktop.Left, y),
            "Right" => new Point(desktop.Right - 1, y),
            "Top" => new Point(x, desktop.Top),
            _ => new Point(x, desktop.Bottom - 1),
        };
    }

    internal static string Opposite(string side) => side switch
    {
        "Right" => "Left", "Left" => "Right", "Top" => "Bottom", _ => "Top",
    };

    // NextMachine has no mouse buttons. Only between EFX1 peers, its
    // unused flags identify the true source edge even at an exact corner.
    internal static int ExitFlag(string side) => side switch
    {
        "Left" => 1, "Right" => 2, "Top" => 3, "Bottom" => 4, _ => 0,
    };

    internal static string ExitFromFlag(int flag) => flag switch
    {
        1 => "Left", 2 => "Right", 3 => "Top", 4 => "Bottom", _ => null,
    };

    // Fallback for a relative handoff sent by a build without effects.
    internal static string FromArrival(Point p)
    {
        int nearest = Math.Min(Math.Min(p.X, 65535 - p.X), Math.Min(p.Y, 65535 - p.Y));
        if (nearest == p.X) return "Right";
        if (nearest == 65535 - p.X) return "Left";
        return nearest == p.Y ? "Bottom" : "Top";
    }

    internal float Alpha(EdgeLook look, long now)
    {
        if (!look.Enabled || Kind == CueKind.Cancel || now < At ||
            (ApproachPx > 0 && ApproachPx > look.Approach) ||
            (Kind == CueKind.Arrival && !look.ShowArrival) || (Kind == CueKind.Exit && !look.ShowExit)) return 0;
        long age = Math.Max(0, now - At - Hold);
        // On retreat or timeout, never animate the meter toward completion.
        int fade = Kind == CueKind.Push ? Math.Min(90, look.Fade) : look.Fade;
        return Math.Clamp(1f - (float)age / fade, 0, 1);
    }

    internal (int X, int Y) Encode(long now)
    {
        int direction = Side switch { "Left" => 0, "Right" => 1, "Top" => 2, _ => 3 };
        int remaining = (int)Math.Clamp(At + Hold - now, 0, 1000);
        return (Along | (direction << 16) | ((int)Kind << 18) | (Percent << 20), Energy | (remaining << 8));
    }

    internal static bool TryDecode(int x, int y, long now, out EdgeCue cue)
    {
        cue = default;
        int pressure = x >> 20, energy = y & 255, hold = y >> 8;
        if (pressure is < 0 or > 100 || energy > 100 || hold is < 0 or > 1000) return false;
        var kind = (CueKind)((x >> 18) & 3);
        if (kind is CueKind.Exit or CueKind.Arrival && (pressure != 100 || hold != 0)) return false;
        string side = ((x >> 16) & 3) switch { 0 => "Left", 1 => "Right", 2 => "Top", _ => "Bottom" };
        cue = new EdgeCue(kind, side, x & 65535, pressure, energy, now, hold);
        return true;
    }
}

// Coalesce the latest observation for each desktop. No work in this lock
// issues a window call, paints, waits for a peer or touches the input queue.
internal sealed class EdgeMailbox
{
    internal readonly record struct Entry(ID Desktop, EdgeCue Cue);
    private readonly Entry[] pending = new Entry[4];
    private int count;
    private volatile bool awake;
    internal bool WakePending => awake;
    private EdgeMotion? motion;
    private EdgeMotion lastNear;

    // A denied hover stops its timer. A modifier change may wake that
    // exact position once, with no polling and no synthesized movement.
    internal bool Recheck(ID controller, long now)
    {
        lock (pending)
        {
            if (lastNear.At == 0 || (controller != ID.ALL && lastNear.Controller != controller)) return false;
            motion = lastNear with { At = now, Rechecking = true };
            if (awake) return false;
            awake = true;
            return true;
        }
    }

    // Approach never replaces a real push or crossing in a desktop's slot.
    internal bool Observe(EdgeMotion sample)
    {
        lock (pending)
        {
            lastNear = sample;
            motion = sample;
            if (awake) return false;
            awake = true;
            return true;
        }
    }

    internal bool Offer(ID desktop, EdgeCue cue)
    {
        if (desktop is ID.NONE or ID.ALL) return false;
        lock (pending)
        {
            int i = 0;
            while (i < count && pending[i].Desktop != desktop) i++;
            if (i == pending.Length) return false;
            if (i == count) count++;
            pending[i] = new Entry(desktop, cue);
            if (awake) return false;
            awake = true;
            return true;
        }
    }

    internal int Drain(Span<Entry> buffer) => Drain(buffer, out _);

    internal int Drain(Span<Entry> buffer, out EdgeMotion? sample)
    {
        lock (pending)
        {
            sample = motion;
            motion = null;
            int n = count;
            pending.AsSpan(0, n).CopyTo(buffer);
            count = 0;
            return n;
        }
    }

    internal bool SleepIfEmpty()
    {
        lock (pending)
        {
            if (count > 0 || motion.HasValue) return false;
            awake = false;
            return true;
        }
    }

    internal void Reset()
    {
        lock (pending) { count = 0; motion = null; lastNear = default; awake = false; }
    }
}

internal static class EdgeFeedback
{
    internal static volatile Action<ID, EdgeCue> Sink;

    internal static void Cross(ID previous, ID target, Point point, string exit)
    {
        // Disabled means no animation wake-ups or cosmetic network traffic.
        if (!EdgeLook.Current.Enabled) return;
        var send = Sink;
        if (send == null || previous == target || (uint)point.X > 65535 || (uint)point.Y > 65535) return;
        exit ??= EdgeCue.FromArrival(point);
        int along = exit is "Left" or "Right" ? point.Y : point.X;
        long now = EdgeLab.Now;
        send(previous, new EdgeCue(CueKind.Exit, exit, along, 100, 100, now, 0));
        send(target, new EdgeCue(CueKind.Arrival, EdgeCue.Opposite(exit), along, 100, 100, now, 0));
    }
}
