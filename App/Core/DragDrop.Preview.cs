// Licensed under the MIT license.
using System;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class DragDrop
{
    // An offer can return to the same screen several times. A queued reply
    // belongs to just one visit, even if the source and offer are identical.
    private static PreviewTicket preview;

    internal sealed class PreviewTicket(ID source, int offer, bool compact)
    {
        internal readonly ID Source = source;
        internal readonly int Offer = offer;
        internal readonly bool Compact = compact;
        internal readonly DragSample Timing = DragTiming.Begin(offer, false, source, compact ? "Compact" : "Legacy");
        private CancellationTokenSource pending;
        private bool queued;

        // The worker owns disposal. Only it can register its preview socket,
        // and only before the drag ends. Never run socket callbacks on a hook.
        internal bool Attach(CancellationTokenSource stop)
        {
            lock (cancelSync)
            {
                if (Compact || pending != null || queued || !Active || stop.IsCancellationRequested) return false;
                pending = stop;
                return true;
            }
        }

        internal void Detach(CancellationTokenSource stop)
        {
            lock (cancelSync)
                if (pending == stop) pending = null;
        }

        internal void Retire(string reason)
        {
            // Called under cancelSync, serialized with worker disposal.
            if (pending != null) _ = pending.CancelAsync();
            pending = null;
            Timing.End(reason);
        }

        private bool Active => preview == this && IsDropping && incomingFileSource == Source && incomingFiles == Offer;
        internal bool AwaitingCompact => Compact && !queued && Active; // Under cancelSync.

        internal bool Current
        {
            get { lock (cancelSync) return Active; }
        }

        internal bool Details(TransferPreviewItem[] items, int total)
        {
            if (items == null || items.Length == 0 || items.Length > total || total > QueuedFileTransfer.MaxFiles)
                return false;
            lock (cancelSync)
            {
                if (!Active || queued) return false;
                queued = true;
            }
            long since = DragTiming.Now;
            Common.DoSomethingInUIThread(() =>
            {
                if (!Current || !Clipboard.CanReceive || !Setting.Values.TransferFile) return;
                Timing.Ui(since);
                Timing.Details();
                TransferDragVisual.SetFiles(Source, Offer, items, total);
            });
            return true;
        }
    }

    internal static object CompactTicket(ID source, int offer)
    {
        lock (cancelSync)
            return preview is { AwaitingCompact: true } ticket && ticket.Source == source && ticket.Offer == offer
                ? ticket : null;
    }

    internal static bool CompactDetails(ID source, int offer, TransferPreviewItem[] items, int total, object ticket) =>
        ticket is PreviewTicket { Compact: true } expected && expected.Source == source && expected.Offer == offer &&
        expected.Details(items, total);

    private static void RetirePreview(string reason)
    {
        // Callers hold cancelSync. Invalidate the visit before notifying the
        // worker, leaving the actual drop and transfer cancellation independent.
        var previous = preview;
        preview = null;
        previous?.Retire(reason);
    }

    private static void BeginSending(int offer, ID target)
    {
        RetirePreview("Switched");
        if (offer > 0 && target is not (ID.NONE or ID.ALL))
            DragTiming.Begin(offer, true, target, "Pending");
    }

    private static void EndSending(string reason)
    {
        if (DragTiming.Active is { Sending: true } run && run.Offer == offeredFiles) run.End(reason);
    }
}
