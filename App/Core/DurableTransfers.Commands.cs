// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.IO;
using System.Linq;

namespace MouseWithoutBorders.Core;

internal static partial class DurableTransfers
{
    // Caller holds Sync. Mark cleanup in the same saved transaction as cancellation.
    private static void MarkGroupCleanup(TransferJob job)
    {
        if (job.State != "Cancelled" || job.Sending || job.GroupId == null) return;
        var group = journal.Groups.FirstOrDefault(g => g.Id == job.GroupId);
        if (group != null) group.CleanupPending = true;
    }

    // Terminal receipts are authoritative. An acknowledgement for an older
    // command must never clear a newer intent (including pause/resume/pause).
    internal static void ConfirmAction(TransferJob job, int revision, string action, TransferActionResult result)
    {
        if (result.State is "Completed" or "Cancelled" && result.Code == null)
        {
            if (result.State == "Completed") MarkCompleted(job);
            else if (!job.Terminal) { ApplyAction(job, "cancel", fromPeer: true); MarkGroupCleanup(job); }
            job.PendingAction = null;
        }
        else
        {
            if (job.CommandRevision != revision || job.PendingAction != action) return;
            if (result.Code != null && !(result.Code == "Unknown" && action == "cancel"))
            {
                if (result.Code == "Unknown")
                {
                    // A forgotten identity cannot be recreated by another action.
                    if (!job.Terminal) { job.State = "Error"; job.Error = result.Error ?? "The peer no longer has this transfer."; }
                    job.PendingAction = null;
                }
                else if (!job.CleanupPending) job.Detail = "Waiting for the other PC. " + TransferErrors.FromPeer(result.Error);
                return;
            }
            if (!job.Terminal && action is "pause" or "resume" or "queue"
                && result.State is "Paused" or "Waiting" && job.State != result.State)
                job.State = result.State;
            job.PendingAction = null;
        }
        job.RecoveryPause = false;
        if (!job.CleanupPending) job.Detail = "";
    }

    // Folder-wide controls share one request and journal save. Every ID is checked
    // against the authenticated peer; missing records never authorize new copies.
    internal static TransferActionResult[] ApplyPeerActions(string peer, string[] ids, string action, string error = null)
    {
        if (ids == null || ids.Length == 0 || ids.Length > TransferFolders.MaxEntries || ids.Any(id => !TransferJournal.ValidId(id))
            || ids.Distinct().Count() != ids.Length || action is not ("pause" or "resume" or "queue" or "cancel" or "fail"))
            throw new InvalidDataException("Invalid transfer actions.");
        lock (Sync)
        {
            var known = journal.Jobs.Where(j => SamePeer(j.Peer, peer)).ToDictionary(j => j.Id);
            var results = ids.Select(id =>
            {
                if (!known.TryGetValue(id, out var job))
                {
                    var receipt = journal.Receipts.FirstOrDefault(r => r.Id == id && SamePeer(r.Peer, peer));
                    return receipt != null ? new TransferActionResult { Id = id, State = receipt.State }
                        : new TransferActionResult { Id = id, Code = "Unknown", Error = "This transfer record has expired. Check received files before dragging again." };
                }
                if (!job.Terminal)
                {
                    if (action is "resume" or "queue")
                    {
                        if (stopping || recoveryError.Length != 0 || (job.PendingAction == "pause" && !job.RecoveryPause))
                            return new TransferActionResult { Id = id, State = "Paused" };
                        if (job.RecoveryPause && job.PendingAction == "pause")
                        {
                            // The user has resumed on the peer. If a recovery pause
                            // already left on another socket, follow its reply with
                            // the newer intent before a sender may begin copying.
                            job.CommandRevision++;
                            job.PendingAction = job.CommandRunning ? action : null;
                            job.RecoveryPause = false;
                        }
                    }
                    ApplyAction(job, action, fromPeer: true);
                    if (action == "fail") job.Error = error ?? "The other PC could not finish this file.";
                    job.Attempt?.Cancel();
                }
                if (action == "cancel") { job.CommandRevision++; job.PendingAction = null; }
                MarkGroupCleanup(job);
                return new TransferActionResult { Id = id, State = job.State };
            }).ToArray();
            Save();
            WakeScheduler();
            Logger.Log($"Transfers: {peer} requested {action} for {ids.Length} items.");
            return results;
        }
    }
}
