// Licensed under the MIT license.
using System.Collections.Generic;
using System.Threading;

namespace MouseWithoutBorders.Core;

// Copy only display data. Never hold the journal lock while measuring text,
// formatting numbers or painting. A checkpoint can wait until the next UI tick.
internal readonly record struct TransferProgress(string Id, string Peer, bool Sending, string State,
    long Length = 0, long Bytes = 0, double Speed = 0)
{
    internal static void Add(List<TransferProgress> items, TransferJob job)
    {
        if (job.Hidden || job.Terminal || job.Skipped || (job.IsDirectory && job.State != "Error")) return;
        string state = job.State;
        if (state == "Waiting" && (job.Bytes > 0 || job.Error?.Length > 0)) state = "Interrupted";
        if (state == "Waiting" || (state == "Preparing" && job.Declaring)) state = "Queued";
        items.Add(new(job.Id, job.Peer, job.Sending, state, job.Length, job.Bytes, job.Speed));
    }
}

internal static partial class DurableTransfers
{
    internal static bool TryReadProgress(List<TransferProgress> items)
    {
        if (!Monitor.TryEnter(Sync)) return false;
        try
        {
            if (journal != null)
                foreach (var job in journal.Jobs) TransferProgress.Add(items, job);
            foreach (var p in preparations)
            {
                if (p.Hidden) continue;
                if (p.Error.Length != 0) items.Add(new(null, p.Peer, p.Sending, "Error"));
                else if (!p.Finished && !p.Cancelled) items.Add(new(null, p.Peer, p.Sending, "Preparing"));
            }
            return true;
        }
        finally { Monitor.Exit(Sync); }
    }
}
