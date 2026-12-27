// Licensed under the MIT license.
using System;
using System.Threading;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Both endpoints advertise this version in the unused ping word before
// using any new control or payload format. All control messages are Hi
// frames on the original authenticated, ordered input socket.
internal sealed class ClipboardProtocol
{
    internal const int Enabled = 0x43503201, Disabled = 0x43503202;
    internal const int Offer = 0x43503203, Empty = 0x43503204, Read = 0x43503205,
        Ready = 0x43503206, Declined = 0x43503207, Abort = 0x43503208;

    internal const int Ordering = 0x43503301, TextOffer = 0x43503302, ImageOffer = 0x43503303,
        LeaveEmpty = 0x43503304;
    internal volatile bool Ordered;

    private sealed record Notice(int Id, int Test)
    {
        internal readonly TaskCompletionSource<bool> Cleared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal double QueuedAt = -1, SendingAt = -1;
    }
    private Notice notice;

    internal static int Micros(double ms) => (int)Math.Clamp(Math.Round(ms * 1000), 0, int.MaxValue);

    internal static bool Post(LiteLink link, int kind, int id, int y = 0, int z = 0) =>
        link.ClipboardReady && link.Post(new DATA { Des = link.Peer, Type = PackageType.Hi,
            Md = new MOUSEDATA { dwFlags = kind, X = id, Y = y, WheelDelta = z } });

    internal bool Announce(LiteLink link, int id, int token, bool image)
    {
        if (!link.AcceptsCopies) return false;
        var next = new Notice(id, token);
        Interlocked.Exchange(ref notice, next)?.Cleared.TrySetResult(false);
        if (token != 0) Volatile.Write(ref next.QueuedAt, ProbeHistory.Clock);
        if (token != 0 || !Ordered) return Post(link, Offer, id, token, image ? 1 : 0);
        long counter = link.Received.Copies.Local((uint)Common.MachineID).Counter;
        return Post(link, image ? ImageOffer : TextOffer, id, unchecked((int)counter), (int)(counter >> 32));
    }

    internal void Stop() => Interlocked.Exchange(ref notice, null)?.Cleared.TrySetResult(false);

    // Called on the dedicated input writer just before the socket send.
    // Bind to both IDs so a superseded offer cannot time its replacement.
    internal void SendingOffer(MOUSEDATA data)
    {
        var pending = Volatile.Read(ref notice);
        if (pending != null && pending.Test > 0 && pending.Id == data.X && pending.Test == data.Y)
            Volatile.Write(ref pending.SendingAt, ProbeHistory.Clock);
    }

    // Inline follows the announcement in the same byte stream. For a
    // different socket require confirmation before sending a payload.
    internal bool WaitForEmpty(Clipboard.CopyData data)
    {
        var pending = Volatile.Read(ref notice);
        return pending != null && pending.Id == data.Id &&
            pending.Cleared.Task.WaitAsync(TimeSpan.FromSeconds(5), data.Token).GetAwaiter().GetResult();
    }

    internal static void Failed(LiteLink link, Clipboard.CopyData copy)
    {
        Post(link, Abort, copy.Id);
        ClipboardTrial.Fail(copy.Test, "Send failed", ClipboardIssue.Sender);
    }

    internal bool Control(LiteLink link, MOUSEDATA data)
    {
        if (ClipboardRun.Control(link, data)) return true;
        int id = data.X;
        if (data.dwFlags == Ordering)
        {
            if (!Ordered && id == 1)
            {
                link.Received.Copies.Synchronize(((long)data.WheelDelta << 32) | (uint)data.Y);
                Ordered = true;
            }
            return true;
        }
        if (data.dwFlags is TextOffer or ImageOffer)
        {
            if (Ordered && id > 0)
                Clipboard.BeginIncoming(link, id, 0, data.dwFlags == ImageOffer,
                    new ClipboardVersion(((long)data.WheelDelta << 32) | (uint)data.Y, (uint)link.Peer));
            return true;
        }
        if (data.dwFlags == LeaveEmpty)
        {
            if (Ordered && id > 0) Clipboard.FinishEmpty(link, id);
            return true;
        }
        if (data.dwFlags == Offer)
        {
            if (id > 0 && data.Y >= 0 && data.WheelDelta is 0 or 1) Clipboard.BeginIncoming(link, id, data.Y, data.WheelDelta == 1);
            return true;
        }
        if (data.dwFlags == Abort)
        {
            Clipboard.AbortIncoming(link, id);
            return true;
        }
        if (data.dwFlags is not (Empty or Read or Ready or Declined)) return false;
        var sent = Volatile.Read(ref notice);
        if (sent == null || id != sent.Id) return true;
        switch (data.dwFlags)
        {
            case Empty:
                if (sent.Test > 0)
                    ClipboardTrial.Emptied(sent.Test, Volatile.Read(ref sent.QueuedAt), Volatile.Read(ref sent.SendingAt),
                        data.Y, data.WheelDelta);
                sent.Cleared.TrySetResult(true);
                break;
            case Declined:
                int reason = ClipboardIssue.Label(data.Y).Length == 0 ? ClipboardIssue.Declined : data.Y;
                ClipboardTrial.Fail(sent.Test, ClipboardIssue.Label(reason), reason);
                sent.Cleared.TrySetResult(false);
                break;
            case Read:
                ClipboardTrial.ReadTimes(sent.Test, data.Y / 1000.0, data.WheelDelta / 1000.0);
                break;
            case Ready:
                ClipboardTrial.Confirm(sent.Test, data.Y, link.ConnectedName, data.WheelDelta / 1000.0);
                break;
        }
        return true;
    }
}
