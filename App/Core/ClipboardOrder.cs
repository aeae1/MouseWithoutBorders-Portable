// Licensed under the MIT license.
using System;
using System.Threading;
using System.Threading.Tasks;
using SystemClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    private static readonly object copyGate = new();
    private static long nextOrder, currentOrder;
    private static uint testSequence;
    private static int testToken;

    // Reserve arrival order before waiting for a handshake, a receive slot or
    // the UI thread. Unauthenticated connections cannot claim the clipboard.
    internal readonly record struct CopyStamp(long Order, uint Sequence)
    {
        internal bool Matches => Sequence == 0 || Sequence == GetClipboardSequenceNumber();
        internal bool Current => Order == Volatile.Read(ref currentOrder) && Matches;
        internal bool Claim()
        {
            lock (copyGate)
            {
                if (Order <= currentOrder || !Matches) return false;
                Volatile.Write(ref currentOrder, Order);
                return true;
            }
        }
    }

    internal static CopyStamp ReserveCopy() => new(Interlocked.Increment(ref nextOrder), GetClipboardSequenceNumber());

    private static void ClearOfferCore()
    {
        if (!DragDrop.IsDragging && !DragDrop.IsDropping) LastDragDropFile = null;
        var old = Published;
        Published = null;
        old?.Cancel();
        clipboardCopiedTime = 0;
    }

    internal static void ClearOldOffer()
    {
        lock (copyGate)
        {
            Volatile.Write(ref currentOrder, Interlocked.Increment(ref nextOrder));
            ClearOfferCore();
        }
    }

    internal static void InvalidateLocalCopy(uint sequence)
    {
        lock (copyGate)
            if (sequence == GetClipboardSequenceNumber() && !IsOurWrite(sequence)) ClearOldOffer();
    }

    // Only an explicit user copy can share the diagnostic report. Other
    // app-owned writes and incoming copies keep the normal echo filter.
    internal static void CopyUserText(string text)
    {
        double start = ProbeHistory.Clock;
        CopyStamp stamp;
        lock (copyGate)
        {
            SystemClipboard.SetText(text);
            RecordWrite();
            stamp = ReserveCopy();
            if (!stamp.Claim()) return;
            if (!CanShare) { ClearOldOffer(); return; }
        }
        _ = Task.Run(() => PrepareCopy("TXT" + text + TEXT_TYPE_SEP, stamp, true, start));
    }

    // Exercise the real helper, including Windows format discovery and IPC.
    // Only this exact generated selection may bypass the process-owner filter.
    internal static void CopyTestText(string text, ClipboardSample sample)
    {
        if (!ClipboardSample.TryParse(text, out var parsed) || parsed != sample)
            throw new ArgumentException("Invalid sample.");
        lock (copyGate)
        {
            double start = ProbeHistory.Clock;
            SystemClipboard.SetText(text);
            testSequence = GetClipboardSequenceNumber();
            testToken = CanShare ? sample.Token : 0;
            ClipboardTrial.Start(sample, start, testToken != 0);
            if (testToken == 0) ClearOldOffer();
        }
    }

    internal static void CaptureLocalCopy(ByteArrayOrString data, uint sequence)
    {
        double start = ProbeHistory.Clock;
        CopyStamp stamp;
        lock (copyGate)
        {
            if (sequence != 0 && sequence != GetClipboardSequenceNumber()) return;
            if (testToken != 0 && testSequence == sequence && data.IsString &&
                ClipboardTrial.TrySample(data.GetString(), out var sample) && sample.Token == testToken)
            {
                testToken = 0;
                RecordWrite();
            }
            else if (IsOurWrite(sequence)) return;
            if (!CanShare) { ClearOldOffer(); return; }
            stamp = new CopyStamp(Interlocked.Increment(ref nextOrder), sequence);
            if (!stamp.Claim()) return;
        }
        PrepareCopy(data, stamp, false, start);
    }
}
