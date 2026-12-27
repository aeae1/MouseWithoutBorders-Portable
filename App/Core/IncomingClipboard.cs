// Licensed under the MIT license.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    private sealed class PendingCopy(LiteLink link, int id, int token, bool image, CopyStamp original)
    {
        internal readonly LiteLink Link = link;
        internal readonly int Id = id, Test = token;
        internal readonly bool Image = image;
        internal double ReceivedAt;
        internal readonly CopyStamp Original = original;
        internal readonly TaskCompletionSource<CopyStamp> Cleared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Started;
        internal volatile bool EmptyOnly;
        internal bool Active => ReferenceEquals(this, pending) && Link.ClipboardReady && CanReceive &&
            Volatile.Read(ref currentOrder) == Original.Order;
    }

    private static volatile PendingCopy pending;

    // Announcements can arrive on a different socket from the test controls.
    // Consume a one-use permit before claiming arrival order, even when the
    // UI thread has not yet processed a late packet after Cancel or Close.
    private sealed record TestPermit(ID Peer, int Token, int Precursor, bool Image, uint Sequence, bool Optional);
    private static TestPermit armed;

    internal static void ArmIncomingTest(ID peer, ClipboardSample sample, int precursor, uint sequence, bool optional = false)
    {
        lock (copyGate) armed = new(peer, sample.Token, precursor, sample.Pattern >= 3, sequence, optional);
    }

    private static bool TakePermit(ID peer, int token, bool image, uint sequence)
    {
        if (token == 0) return true;
        if (armed is not { } a || a.Peer != peer || a.Image != image ||
            a.Sequence == 0 || sequence != a.Sequence) return false;
        if (token == a.Token && (a.Precursor == 0 || a.Optional)) armed = null;
        else if (token == a.Precursor) armed = a with { Precursor = 0 };
        else return false;
        return true;
    }

    private static void AdvancePermit(PendingCopy copy, uint sequence)
    {
        if (copy.Test != 0 && armed is { } a && a.Peer == copy.Link.Peer)
            armed = a with { Sequence = sequence };
    }

    internal static bool IsExpected(ID peer, int id) =>
        pending is { EmptyOnly: false } p && p.Link.Peer == peer && p.Id == id && p.Active;

    private static void CancelPending()
    {
        var previous = pending;
        pending = null;
        previous?.Cleared.TrySetCanceled();
    }

    // This terminal message can arrive before the UI thread gets a chance
    // to clear. It always completes the one existing request, never creates
    // a new one, and must not undo a later local or remote selection.
    internal static void FinishEmpty(LiteLink link, int id)
    {
        lock (copyGate)
        {
            var copy = pending;
            if (copy == null || copy.Link != link || copy.Id != id || !copy.Active ||
                copy.Image || Volatile.Read(ref copy.Started) != 0) return;
            copy.EmptyOnly = true;
            if (copy.Cleared.Task.IsCompletedSuccessfully) CancelPending();
        }
    }

    internal static void BeginIncoming(LiteLink link, int id, int token, bool image, ClipboardVersion? version = null)
    {
        double receivedAt = token > 0 ? ProbeHistory.Clock : -1;
        if (!CanReceive || !link.ClipboardReady || !MachineStuff.InMachineMatrix(link.ConnectedName))
        {
            ClipboardProtocol.Post(link, ClipboardProtocol.Declined, id, ClipboardIssue.Access);
            return;
        }
        PendingCopy next;
        lock (copyGate)
        {
            // EmptyFor and a completed write both advance the permit. Sample
            // the Windows sequence and consume that permit in the same turn.
            CopyStamp stamp = ReserveCopy();
            if (!TakePermit(link.Peer, token, image, stamp.Sequence) ||
                (version is { } candidate && !link.Received.Copies.Accept(candidate)) || !stamp.Claim())
            {
                ClipboardProtocol.Post(link, ClipboardProtocol.Declined, id, ClipboardIssue.Unexpected);
                return;
            }
            next = new PendingCopy(link, id, token, image, stamp) { ReceivedAt = receivedAt };
            CancelPending();
            ClearOfferCore();
            pending = next;
        }
        // The TCP reader can immediately continue serving input and slices.
        Common.DoSomethingInUIThread(() => EmptyFor(next));
        _ = ExpireIncoming(next);
    }

    private static async Task ExpireIncoming(PendingCopy copy)
    {
        await Task.Delay(90000).ConfigureAwait(false);
        if (ReferenceEquals(pending, copy)) Reject(copy, ClipboardIssue.Expired);
    }

    // Check the sequence with exclusive access. A local copy that won the
    // race is never erased. EmptyClipboard sends no placeholder text.
    internal static bool TryEmpty(CopyStamp stamp, out CopyStamp cleared)
    {
        cleared = default;
        if (!CanReceive || !stamp.Current || !OpenClipboard(IntPtr.Zero)) return false;
        try
        {
            if (!stamp.Current || !CanReceive || !EmptyClipboard()) return false;
            uint sequence = GetClipboardSequenceNumber();
            if (sequence == 0) return false;
            Volatile.Write(ref lastWrite, sequence);
            cleared = new CopyStamp(stamp.Order, sequence);
            return true;
        }
        finally { CloseClipboard(); }
    }

    private static async void EmptyFor(PendingCopy copy)
    {
        double firstAttempt = -1;
        try
        {
            for (int retry = 0; retry < 8; ++retry)
            {
                lock (copyGate)
                {
                    if (!copy.Active || !copy.Original.Current) break;
                    if (copy.Test > 0 && retry == 0) firstAttempt = ProbeHistory.Clock;
                    if (TryEmpty(copy.Original, out var cleared))
                    {
                        var timing = copy.Test > 0
                            ? ClipboardClearTiming.Response(copy.ReceivedAt, firstAttempt, ProbeHistory.Clock, retry)
                            : default;
                        AdvancePermit(copy, cleared.Sequence);
                        ClipboardRun.Emptied(copy.Link, copy.Test, cleared.Sequence);
                        ClearOfferCore();
                        ClipboardProtocol.Post(copy.Link, ClipboardProtocol.Empty, copy.Id, timing.Dispatch, timing.Attempt);
                        copy.Cleared.TrySetResult(cleared);
                        if (copy.EmptyOnly) CancelPending();
                        return;
                    }
                }
                await Task.Delay(12);
            }
        }
        catch (Exception ex) { Logger.Log("Clipboard clear failed: " + ex.GetType().Name); }
        Reject(copy, copy.Original.Current ? ClipboardIssue.Clear : ClipboardIssue.BeforeClear);
    }

    private static void Reject(PendingCopy copy, int issue)
    {
        lock (copyGate)
        {
            if (!ReferenceEquals(pending, copy)) return;
            if (issue is ClipboardIssue.BeforeClear or ClipboardIssue.BeforeDecode or ClipboardIssue.DuringDecode or
                ClipboardIssue.BeforeWrite or ClipboardIssue.DuringWrite)
            {
                if (!copy.Link.ClipboardReady || !CanReceive) issue = ClipboardIssue.Access;
                else if (copy.Original.Order != currentOrder) issue = ClipboardIssue.NewOrder;
            }
            pending = null;
            copy.Cleared.TrySetCanceled();
        }
        ClipboardProtocol.Post(copy.Link, ClipboardProtocol.Declined, copy.Id, issue);
        ClipboardActivity.Record("Receive", ClipboardIssue.Label(issue), 0, ProbeHistory.Clock);
    }

    internal static void StopIncomingTest(ID peer)
    {
        lock (copyGate)
        {
            if (armed?.Peer == peer) armed = null;
            if (pending is { Test: > 0 } copy && copy.Link.Peer == peer) Reject(copy, ClipboardIssue.Cancel);
        }
    }

    internal static void AbortIncoming(LiteLink link, int id)
    {
        lock (copyGate)
        {
            if (pending is not { } copy || copy.Link != link || copy.Id != id) return;
            // An abort may outrun the UI work that clears the previous item.
            // For ordinary text, still finish that clear and forbid any body.
            if (copy.Test == 0 && !copy.Image && !copy.Cleared.Task.IsCompleted)
            {
                copy.EmptyOnly = true;
                return;
            }
            Reject(copy, ClipboardIssue.Sender);
        }
    }

    internal static void Incoming(ID peer, int id, byte[] bytes, bool image, string route, double receiveMs)
    {
        var copy = pending;
        if (copy == null || copy.EmptyOnly || copy.Link.Peer != peer || copy.Id != id || !copy.Active ||
            Interlocked.Exchange(ref copy.Started, 1) != 0) return;
        if (image != copy.Image) { Reject(copy, ClipboardIssue.InvalidFormat); return; }
        _ = Task.Run(async () =>
        {
            try
            {
                var stamp = await copy.Cleared.Task.WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                if (copy.EmptyOnly || !copy.Active || !stamp.Current) { Reject(copy, ClipboardIssue.BeforeDecode); return; }
                double now = ProbeHistory.Clock;
                var receipt = new ReceivedCopy(stamp, peer, now - receiveMs, route, bytes.Length, copy, receiveMs);
                if (image)
                {
                    using var stream = new MemoryStream(bytes, false);
                    using var decoded = Image.FromStream(stream);
                    var bitmap = new Bitmap(decoded);
                    ClipboardSample sample = default;
                    if (copy.Test != 0) ClipboardPicture.TrySample(bitmap, out sample);
                    SetImage(bitmap, receipt.Decoded(), sample);
                }
                else SetClipboardData(bytes, receipt);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) ClipboardActivity.Record(route, ex.GetType().Name, bytes.Length, ProbeHistory.Clock);
                Reject(copy, ex is TimeoutException ? ClipboardIssue.Expired : ClipboardIssue.Decode);
            }
        });
    }
}
