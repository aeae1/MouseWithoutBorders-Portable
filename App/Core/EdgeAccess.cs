// Licensed under the MIT license.
using System;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Optional Hi messages on the existing input link. They never inject a key,
// alter membership, save preferences or authorize a switch.
internal static class EdgeAccess
{
    internal const int KeysTag = 0x45474B31; // EGK1
    internal const int EditTag = 0x45474D31; // EGM1
    private static int serial;

    internal static bool Allows(int mode, int keys) => (EasyMouseOption)mode switch
    {
        EasyMouseOption.Ctrl => (keys & 1) != 0,
        EasyMouseOption.Shift => (keys & 2) != 0,
        EasyMouseOption.Enable => true,
        _ => false,
    };

    internal static MOUSEDATA Announcement => new() { dwFlags = KeysTag, X = -1, Y = 1 };
    internal static MOUSEDATA Snapshot(int mode, int keys) => new()
    {
        dwFlags = KeysTag, X = keys, Y = mode, WheelDelta = Interlocked.Increment(ref serial),
    };

    internal static MOUSEDATA Notice(EdgeOptions edit) => new()
    {
        dwFlags = EditTag, X = unchecked((int)edit.ActivationEdit.UtcTicks),
        Y = (int)(edit.ActivationEdit.UtcTicks >> 32), WheelDelta = edit.Activation,
    };
}

// Shared across the two possible streams to the same controller. Ordered
// under PacketWindow.Gate, immutable snapshots for the display thread.
internal sealed class PeerEdgeKeys
{
    private sealed record State(object Stream, int Sequence, int Mode, int Keys, long Until);
    private volatile State state;

    // A missing or expired modifier report cannot light a key-gated edge.
    // Older peers still get their relative switch requests checked at source.
    internal bool Allows(int mode, long now, bool relative = false)
    {
        var held = state;
        if (held?.Stream == null || now >= held.Until) return relative || mode == (int)EasyMouseOption.Enable;
        return EdgeAccess.Allows(mode, held.Keys) && EdgeAccess.Allows(held.Mode, held.Keys);
    }

    internal bool Update(object stream, MOUSEDATA data, long now)
    {
        if (stream == null || data.dwFlags != EdgeAccess.KeysTag || data.X is < 0 or > 3 || data.Y is < 1 or > 3) return false;
        var prior = state;
        if (prior != null && unchecked(data.WheelDelta - prior.Sequence) <= 0) return false;
        state = new(stream, data.WheelDelta, data.Y, data.X, now + 1800);
        return prior?.Stream == null || now >= prior.Until || prior.Keys != data.X || prior.Mode != data.Y;
    }

    internal bool Clear(object stream)
    {
        var prior = state;
        if (prior?.Stream == null || !ReferenceEquals(prior.Stream, stream)) return false;
        state = prior with { Stream = null, Keys = 0, Until = 0 };
        return true;
    }
}

// The short notice covers the time between clicking Hold Ctrl / Shift on a
// remote desktop and the normal authenticated settings exchange completing.
// Never weaken the saved policy, even if a notice is lost, late or malformed.
internal sealed record EdgeNotice(EdgeVersion Version, int Mode, long Until)
{
    internal static EdgeNotice Read(MOUSEDATA data, Guid author, EdgeOptions saved, EdgeNotice previous, long now)
    {
        long ticks = ((long)data.Y << 32) | (uint)data.X;
        var version = new EdgeVersion(ticks, author);
        int mode = data.WheelDelta;
        if (data.dwFlags != EdgeAccess.EditTag || mode is < 1 or > 3 || ticks <= 0 ||
            !version.Valid() || ticks > DateTime.UtcNow.AddDays(1).Ticks ||
            !version.Wins(saved.ActivationEdit, mode, saved.Activation) ||
            (previous != null && !version.Wins(previous.Version, mode, previous.Mode))) return null;
        return new(version, mode, now + 2000);
    }

    internal bool Active(EdgeOptions saved, long now) =>
        now < Until && Version.Wins(saved.ActivationEdit, Mode, saved.Activation);

    internal bool Permits(EdgeOptions saved, int keys, long now) =>
        !Active(saved, now) || EdgeAccess.Allows(Mode, keys);
}

internal sealed partial class SetupController
{
    private sealed record PendingMode(LiteLink From, Guid Generation, EdgeNotice Notice);
    private PendingMode pendingMode;

    // The hook only reads snapshots. The setup lock can be held during a disk save.
    internal bool PermitsEdge(int keys)
    {
        var pending = Volatile.Read(ref pendingMode);
        if (pending == null || Common.DesMachineID != pending.From.Peer) return true;
        long now = Environment.TickCount64;
        if (pending.From.Alive && book.Desk.Change == pending.Generation && now < pending.Notice.Until)
            return pending.Notice.Permits(edges, keys, now);
        Interlocked.CompareExchange(ref pendingMode, null, pending);
        return true;
    }

    internal void ReceiveModeNotice(LiteLink from, MOUSEDATA data)
    {
        var desk = book.Desk;
        var author = desk.ByName(from.ConnectedName);
        if (author == null || author.Device == book.Device || !from.Alive || Common.DesMachineID != from.Peer) return;
        while (true)
        {
            var prior = Volatile.Read(ref pendingMode);
            var notice = EdgeNotice.Read(data, author.Device, edges,
                prior?.Generation == desk.Change && prior.From.Peer == from.Peer && prior.From.Alive
                    ? prior.Notice : null, Environment.TickCount64);
            if (notice == null) return;
            var next = new PendingMode(from, desk.Change, notice);
            if (ReferenceEquals(Interlocked.CompareExchange(ref pendingMode, next, prior), prior)) return;
        }
    }

    internal void ForgetModeNotice(LiteLink link)
    {
        var pending = Volatile.Read(ref pendingMode);
        if (pending?.From == link) Interlocked.CompareExchange(ref pendingMode, null, pending);
    }

    private void NotifyActivation(EdgeOptions edit)
    {
        if (Current != this || !book.Grouped || Common.Sk?.Hub.Active is not { } links) return;
        var message = EdgeAccess.Notice(edit);
        foreach (var link in links)
            if (link.EdgeKeysCapable && book.Desk.ByName(link.ConnectedName) != null)
                link.PostModeNotice(message);
    }
}
