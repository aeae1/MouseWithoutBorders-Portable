// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// One stack per transfer window, including the time it spends hidden. Only
// detached display data enters the stack. No worker, file or socket is retained.
internal sealed class TransferUndo
{
    private sealed record Batch(TransferHistory History, ClipboardTransfers.Entry[] Clipboard,
        (int Index, TransferJob Job)[] Rows, string Errors, string LastFolder);
    private readonly LinkedList<Batch> stack = new();
    private int storedRows;
    internal bool CanUndo => stack.Count != 0;

    internal bool ClearFinished(TransferHistory history, ClipboardTransfers clipboard, Func<bool> confirm) =>
        Clear(history, clipboard, null, confirm);

    internal bool ClearItem(TransferJob item, TransferHistory history, ClipboardTransfers clipboard) =>
        item != null && Clear(history, clipboard, item, null);

    private bool Clear(TransferHistory history, ClipboardTransfers clipboard, TransferJob item, Func<bool> confirm)
    {
        var live = DurableTransfers.OrderedJobs(DurableTransfers.Jobs.Where(j => !j.Hidden));
        var displayed = history.DisplayOrder(live, clipboard);
        if (item != null && !displayed.Contains(item)) return false;
        bool Chosen(TransferJob row) => item == null || row == item ||
            (item.GroupId != null && row.GroupId == item.GroupId);

        var selected = live.Where(j => Chosen(j) && DurableTransfers.CanClearFinished(j)).ToHashSet();
        var past = history.Jobs.Where(Chosen).ToArray();
        var clips = clipboard.Entries.Values.Where(c => Chosen(c.Row) && c.Finished && c.Live == null).ToArray();
        var notices = DurableTransfers.Preparations.Where(p => item == null && !p.Hidden && p.Finished && p.Error.Length > 0).ToHashSet();
        string pastErrors = item == null ? history.PreparationText : "";
        string last = TransferExplorer.LastFolder;
        if (item != null && live.Any(j => Chosen(j) && !selected.Contains(j))) return false;
        if (confirm != null && !confirm()) return false;

        // Capture local folder names before a successful save can let the
        // maintenance worker compact the journal. A failed save changes no UI.
        var copy = new TransferHistory();
        copy.Remember(selected.Concat(past).ToArray(), history);
        string[] errors = Array.Empty<string>();
        if (item != null)
        {
            if (selected.Count > 0 && !DurableTransfers.ClearFinishedItem(selected.First())) return false;
        }
        else
        {
            var saved = DurableTransfers.ClearSelection(selected, notices);
            selected.IntersectWith(saved.Rows);
            errors = saved.Errors;
        }
        selected.UnionWith(past.Intersect(history.Jobs));
        var removed = selected.Select(j => j.Id).ToHashSet();
        copy.Remove(copy.Jobs, copy.Jobs.Where(j => !removed.Contains(j.Id)).Select(j => j.Id).ToHashSet(), "");
        clips = clips.Where(c => clipboard.ClearFinishedItem(c.Row.Id)).ToArray();
        var detached = copy.Jobs.Concat(clips.Select(c => c.Row)).ToDictionary(j => j.Id);
        string messages = string.Join("\n", errors.Append(pastErrors).Where(s => s.Length > 0));
        if (detached.Count == 0 && messages.Length == 0) return false;
        var rows = displayed.Select((j, index) => (index, j.Id)).Where(p => detached.ContainsKey(p.Id))
            .Select(p => (p.index, detached[p.Id])).ToArray();
        removed.UnionWith(detached.Keys);
        history.Remove(displayed, removed, pastErrors);

        bool Matches(TransferLocation location) => !location.Sending && !location.Staging &&
            string.Equals(location.Folder, last, StringComparison.OrdinalIgnoreCase);
        bool SavedHere(TransferJob j) => j.State == "Completed" && string.IsNullOrEmpty(j.RelativePath)
            && Matches(TransferLocation.ForJob(j));
        if (last != null && TransferExplorer.LastFolder == last &&
            (item == null || copy.Jobs.Any(SavedHere) || clips.Any(c => c.Succeeded && Matches(c.Location))) &&
            !clipboard.Entries.Values.Any(c => c.Succeeded && Matches(c.Location)) &&
            !DurableTransfers.Jobs.Concat(history.Jobs).Any(j => !j.Hidden && SavedHere(j)))
            TransferExplorer.ForgetLastFolder();
        else last = null;

        stack.AddLast(new Batch(copy, clips, rows, messages, last));
        storedRows += rows.Length;
        // Retain the most recent action intact, even for an unusually large batch.
        while (stack.Count > 1 && (stack.Count > 64 || storedRows > 16384))
        {
            storedRows -= stack.First.Value.Rows.Length;
            stack.RemoveFirst();
        }
        return true;
    }

    internal bool Restore(TransferHistory history, ClipboardTransfers clipboard, out string firstRoot)
    {
        firstRoot = null;
        if (!CanUndo) return false;
        var batch = stack.Last.Value;
        var live = DurableTransfers.OrderedJobs(DurableTransfers.Jobs.Where(j => !j.Hidden));
        var displayed = history.DisplayOrder(live, clipboard);
        var seen = displayed.Select(j => j.Id).ToHashSet();
        var rows = batch.Rows.Where(p => seen.Add(p.Job.Id)).ToArray();
        var clips = batch.Clipboard.Select(c => c.Row.Id).ToHashSet();
        history.Restore(displayed, batch.History, rows, clips, batch.Errors);
        var added = rows.Select(p => p.Job.Id).ToHashSet();
        foreach (var entry in batch.Clipboard)
            if (added.Contains(entry.Row.Id)) clipboard.Restore(entry);
        if (rows.Length > 0) firstRoot = DurableTransfers.QueueRoot(rows[0].Job);
        if (batch.LastFolder != null && rows.Length > 0) TransferExplorer.RestoreLastFolder(batch.LastFolder);
        stack.RemoveLast();
        storedRows -= batch.Rows.Length;
        return rows.Length > 0 || batch.Errors.Length > 0;
    }
}
