// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.IO;
using System.Linq;

namespace MouseWithoutBorders.Core;

internal static partial class DurableTransfers
{
    private static string recoveryError = "";
    internal static string RecoveryError { get { lock (Sync) return recoveryError; } }

    private static void RecordRecoveryFailure(Exception error)
    {
        recoveryError = "Transfers paused. MWB couldn’t save your progress. Check disk space and folder access, then choose Resume or Retry. " + TransferErrors.Describe(error);
        foreach (var job in journal.Jobs.Where(j => !j.Terminal))
        {
            job.CommandRevision++;
            job.RecoveryPause = false;
            job.State = "Paused";
            job.PendingAction = job.Declared && job.Protocol == 2 ? "pause" : null;
            job.Attempt?.Cancel();
        }
        Logger.Log(recoveryError);
    }

    private static bool RecoverStorage()
    {
        if (recoveryError.Length == 0) return true;
        try { journal.Save(JournalPath); recoveryError = ""; return true; }
        catch (Exception error) { RecordRecoveryFailure(error); return false; }
    }

    internal static void AcceptSourceInfo(TransferJob job, TransferMessage message)
    {
        lock (Sync)
        {
            if (job.Sending || job.IsDirectory || job.Terminal || job.Running || message.Offset < 0
                || message.Files?.Length != 1 || message.Files[0] == null)
                throw new InvalidDataException("This file cannot be rescanned in its current state.");
            var modified = message.Files[0].ModifiedUtc;
            // Replayed acknowledgement after a disconnect must be harmless.
            if (!job.NeedsSourceScan)
            {
                if (job.Length != message.Offset || job.ModifiedUtc != modified)
                    throw new InvalidDataException("The source changed. Cancel and drag again.");
                return;
            }
            if (job.Bytes != 0 || File.Exists(job.Partial)) throw new IOException("Rescan refused existing partial data.");
            job.Length = message.Offset; job.ModifiedUtc = modified; job.NeedsSourceScan = false; job.Error = "";
            Save();
        }
    }

    private static void CompactHistory()
    {
        // Hiding a row must not discard a directory's identity, a batch's real
        // destination, or part of a manifest that may still need confirmation.
        // Keep the batch intact until cleanup and the Explorer notification.
        var recently = DateTime.UtcNow.AddMinutes(-2);
        var pendingGroups = journal.Groups.Where(g => g.CleanupPending).Select(g => g.Id).ToHashSet();
        var pending = journal.Jobs.Where(j => !j.Terminal || j.Declaring || j.Running || j.CleanupPending
            || pendingGroups.Contains(j.GroupId) || (j.ReceivedHere && j.Updated >= recently))
            .Select(j => (j.Sending, Peer: j.Peer?.ToUpperInvariant(), j.Offer)).ToHashSet();
        var finished = journal.Jobs.Where(j => j.Hidden && j.Terminal && !j.CommandRunning && j.PendingAction == null
            && !pending.Contains((j.Sending, j.Peer?.ToUpperInvariant(), j.Offer))).ToArray();
        if (finished.Length > 0)
        {
            var remove = finished.ToHashSet();
            journal.Receipts.AddRange(finished.Select(TransferReceipt.From));
            journal.Jobs.RemoveAll(remove.Contains);
        }
        journal.Receipts.RemoveAll(r => DateTime.UtcNow - r.Updated > TimeSpan.FromDays(1));
        if (journal.Receipts.Count > 32768)
            journal.Receipts = journal.Receipts.OrderByDescending(r => r.Updated).Take(32768).ToList();
    }
}
