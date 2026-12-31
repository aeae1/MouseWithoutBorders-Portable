// Licensed under the MIT license.
using System;
using Drop = MouseWithoutBorders.TransferDropDestination.Drop;

namespace MouseWithoutBorders.Core;

internal static partial class DragDrop
{
    // Only the controller knows where the user let go while the remote
    // Explorer helper was still identifying the selection. These two fields
    // are unused on older ExplorerDragDrop / ClipboardDragDropOperation frames.
    internal const int ReturnDragMarker = 0x4D574252;
    private static uint returnSequence = (uint)Random.Shared.Next();
    private sealed record ReturnProbe(ID Source, ID Token, long Deadline, Drop? Released = null);
    private static volatile ReturnProbe pendingReturn;
    private static bool returningHere;

    internal static void MarkReturnProbe(DATA request, long now)
    {
        if (request.Src != Common.MachineID || request.Des is ID.NONE or ID.ALL || request.Des == request.Src) return;
        lock (cancelSync)
        {
            if (dragCancelledUntilPress || !MouseDown || DragMachine != request.Des) return;
            if (unchecked(++returnSequence) == 0) returnSequence++;
            request.Machine1 = (ID)returnSequence;
            request.Machine4 = (ID)ReturnDragMarker;
            pendingReturn = new(request.Des, request.Machine1, now + 3000);
        }
    }

    internal static void CancelPendingReturn(ID peer = ID.NONE)
    {
        lock (cancelSync)
        {
            if (peer == ID.NONE || pendingReturn?.Source == peer) pendingReturn = null;
        }
    }

    internal static void SourceDisconnected(LiteHub owner, ID peer)
    {
        lock (cancelSync)
        {
            // A reconnect or hub replacement can win the race with Detach.
            // During shutdown the old hub drains after Common.Sk is cleared.
            if (peer is ID.NONE or ID.ALL ||
                (Common.Sk?.Hub is { } current && !ReferenceEquals(current, owner)) ||
                owner.Connected(peer)) return;

            if (DragTiming.For(peer) is { Sending: true } outgoing) outgoing.End("Disconnected");
            if (pendingReturn?.Source == peer) pendingReturn = null;
            if (!IsDropping || incomingFileSource != peer) return;

            // Retire this preview only. A late release must not fetch the old
            // offer, and a network event must never synthesize a local click.
            RetirePreview("Disconnected");
            RememberCancelledDrag(peer, incomingFiles);
            incomingFiles = 0;
            incomingFileSource = ID.NONE;
            returningHere = IsDropping = false;
            if (!IsDragging && MachineStuff.dropMachineID == Common.MachineID) MachineStuff.dropMachineID = ID.NONE;
            if (Clipboard.LastIDWithClipboardData == peer) Clipboard.LastIDWithClipboardData = ID.NONE;
        }
    }

    // Serialize both orders of the race. Either the offer arms the preview
    // and the physical release finishes it, or the offer consumes the saved
    // release directly. Never redraw, move the cursor or synthesize a click.
    internal static bool TryBeginDrop(DATA packet, long now, out int offer, out Drop? released) =>
        TryBeginDrop(packet, now, out offer, out released, false, out _);

    internal static bool TryBeginDrop(DATA packet, long now, out int offer, out Drop? released,
        bool compact, out PreviewTicket ticket)
    {
        ticket = null;
        offer = packet.Machine3 == (ID)QueuedFileTransfer.Marker ? (int)packet.Machine2 : 0;
        released = null;
        lock (cancelSync)
        {
            if (WasDragCancelled(packet.Src, offer)) return false;
            var probe = pendingReturn;
            bool tagged = packet.Machine4 == (ID)ReturnDragMarker;
            if (tagged)
            {
                if (probe == null || packet.Src != probe.Source || packet.Machine1 != probe.Token ||
                    offer <= 0 || dragCancelledUntilPress || now >= probe.Deadline ||
                    MachineStuff.NewDesMachineID != Common.MachineID) return false;
                released = probe.Released;
            }
            else if (probe != null && now < probe.Deadline)
            {
                // Older peers cannot identify a saved release. They can still
                // start their normal preview while the button is held.
                if (probe.Source != packet.Src || probe.Released.HasValue) return false;
            }
            if (released.HasValue)
            {
                pendingReturn = null;
                Clipboard.LastIDWithClipboardData = ID.NONE;
                return true;
            }
            RetirePreview("Replaced");
            dragCancelledUntilPress = false;
            returningHere = tagged;
            PreviewStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            incomingFiles = offer;
            incomingFileSource = packet.Src;
            MachineStuff.dropMachineID = Common.MachineID;
            if (offer > 0) ticket = preview = new PreviewTicket(packet.Src, offer, compact);
            IsDropping = true;
            // Publish the preview state before retiring the probe. The hook
            // tests for a pending return first, so it cannot miss both.
            pendingReturn = null;
            return true;
        }
    }

    internal static bool TryReleaseDrop(Drop target, long now, bool fromPeer, out ID source, out int offer)
    {
        lock (cancelSync)
        {
            source = incomingFileSource;
            offer = incomingFiles;
            if (dragCancelledUntilPress || (fromPeer && IsDropping && returningHere)) return false;
            if (!IsDropping && !IsDragging)
            {
                if (!fromPeer && pendingReturn is { Released: null } probe &&
                    now < probe.Deadline && MachineStuff.NewDesMachineID == Common.MachineID)
                    pendingReturn = probe with { Released = target };
                return false;
            }
            bool receive = IsDropping;
            RetirePreview("Released");
            EndSending("Released");
            incomingFiles = 0;
            returningHere = IsDropping = IsDragging = false;
            Clipboard.LastIDWithClipboardData = ID.NONE;
            return receive;
        }
    }
}
