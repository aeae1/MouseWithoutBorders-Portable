// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// Display data owned by the existing window. Keep the same row IDs and folder
// groups when recovery maintenance compacts the journal. Never retain workers,
// cancellation tokens or pending network actions, or put copies in the queue.
internal sealed class TransferHistory
{
    internal TransferJob[] Jobs { get; private set; } = Array.Empty<TransferJob>();
    internal Dictionary<string, TransferGroup> Groups { get; private set; } = new();
    internal string PreparationText { get; private set; } = "";
    private readonly Dictionary<string, int> restored = new();

    internal void Remember(TransferJob[] finished, TransferHistory previous = null)
    {
        restored.Clear();
        PreparationText = "";
        Jobs = finished.Select(j => new TransferJob
        {
            Id = j.Id, GroupId = j.GroupId, Name = j.Name, RelativePath = j.RelativePath,
            IsDirectory = j.IsDirectory, Peer = j.Peer, Sending = j.Sending,
            Source = j.Source, Folder = j.Folder, Destination = j.Destination,
            Length = j.Length, Bytes = j.Bytes, State = j.State, Error = j.Error,
            Order = j.Order, RootOrder = j.RootOrder, Offer = j.Offer,
        }).ToArray();
        var ids = Jobs.Where(j => j.GroupId != null).Select(j => j.GroupId).ToHashSet();
        Groups = DurableTransfers.Groups.Concat(previous == null ? Array.Empty<TransferGroup>() : previous.Groups.Values)
            .Where(g => ids.Contains(g.Id)).DistinctBy(g => g.Id).ToDictionary(g => g.Id,
                g => new TransferGroup { Id = g.Id, Name = g.Name, Folder = g.Folder, Sending = g.Sending, Peer = g.Peer });
    }

    internal void Clear()
    {
        Jobs = Array.Empty<TransferJob>();
        Groups.Clear();
        restored.Clear();
        PreparationText = "";
        TransferExplorer.ForgetLastFolder();
    }

    internal bool ClearItem(TransferJob item)
    {
        // The displayed snapshot may outlive the durable queue and its receipts.
        if (!Jobs.Contains(item)) return false;
        var root = DurableTransfers.QueueRoot(item);
        Jobs = Jobs.Where(j => DurableTransfers.QueueRoot(j) != root).ToArray();
        Groups.Remove(root);
        return true;
    }

    // Reinsert only detached rows. The relative order of the real queue
    // remains authoritative even if it changed while the list was cleared.
    internal TransferJob[] DisplayOrder(TransferJob[] live, ClipboardTransfers clipboard)
    {
        var all = live.Concat(clipboard.Entries.Values.Select(c => c.Row)).Concat(Jobs);
        if (restored.Count == 0) return all.ToArray();
        var items = all.ToArray();
        return Merge(items.Where(j => !restored.ContainsKey(j.Id)),
            items.Where(j => restored.ContainsKey(j.Id)).OrderBy(j => restored[j.Id]).Select(j => (restored[j.Id], j)));
    }

    private static TransferJob[] Merge(IEnumerable<TransferJob> remaining, IEnumerable<(int Index, TransferJob Job)> additions)
    {
        var merged = new List<TransferJob>();
        using var rows = remaining.GetEnumerator();
        foreach (var entry in additions)
        {
            while (merged.Count < entry.Index && rows.MoveNext()) merged.Add(rows.Current);
            merged.Add(entry.Job);
        }
        while (rows.MoveNext()) merged.Add(rows.Current);
        return merged.ToArray();
    }

    internal void Remove(TransferJob[] displayed, HashSet<string> removed, string previousErrors)
    {
        if (PreparationText == previousErrors) PreparationText = "";
        Jobs = Jobs.Where(j => !removed.Contains(j.Id)).ToArray();
        var ids = Jobs.Select(j => j.GroupId).ToHashSet();
        foreach (var id in Groups.Keys.Where(id => !ids.Contains(id)).ToArray()) Groups.Remove(id);
        if (restored.Count == 0) return;
        foreach (var id in removed) restored.Remove(id);
        int index = 0;
        foreach (var row in displayed.Where(j => !removed.Contains(j.Id)))
        {
            if (restored.ContainsKey(row.Id)) restored[row.Id] = index;
            index++;
        }
    }

    internal void Restore(TransferJob[] displayed, TransferHistory copy, (int Index, TransferJob Job)[] additions,
        HashSet<string> clips, string errors)
    {
        var merged = Merge(displayed, additions);
        var ids = additions.Select(p => p.Job.Id).ToHashSet();
        var groups = additions.Select(a => a.Job.GroupId).ToHashSet();
        foreach (var pair in copy.Groups)
            if (groups.Contains(pair.Key)) Groups.TryAdd(pair.Key, pair.Value);
        var jobs = Jobs.Select(j => j.Id).ToHashSet();
        jobs.UnionWith(ids.Where(id => !clips.Contains(id)));
        Jobs = merged.Where(j => jobs.Contains(j.Id)).ToArray();
        for (int i = 0; i < merged.Length; i++)
            if (ids.Contains(merged[i].Id) || restored.ContainsKey(merged[i].Id)) restored[merged[i].Id] = i;
        if (errors.Length > 0) PreparationText = string.IsNullOrEmpty(PreparationText) ? errors : PreparationText + "\n" + errors;
    }
}

internal static class TransferPrompts
{
    internal static bool Cancel(Control owner, Func<bool> confirm, bool closing) =>
        confirm?.Invoke() ?? MessageBox.Show(owner,
            (closing ? "Cancel all unfinished transfers in this window and close it?" : "Cancel all unfinished transfers in this window?") +
            "\n\nCompleted files will be kept. Temporary files on an offline PC can be cleaned up when it reconnects.",
            "Mouse Without Borders", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    internal static bool Clear(Control owner, Func<bool> confirm)
    {
        if (confirm != null) return confirm();
        using var dialog = new ClearTransfersDialog();
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }
}
