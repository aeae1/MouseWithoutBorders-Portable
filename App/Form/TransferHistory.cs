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

    internal void Remember(TransferJob[] finished)
    {
        Jobs = finished.Select(j => new TransferJob
        {
            Id = j.Id, GroupId = j.GroupId, Name = j.Name, RelativePath = j.RelativePath,
            IsDirectory = j.IsDirectory, Peer = j.Peer, Sending = j.Sending,
            Source = j.Source, Folder = j.Folder, Destination = j.Destination,
            Length = j.Length, Bytes = j.Bytes, State = j.State, Error = j.Error,
        }).ToArray();
        var ids = Jobs.Where(j => j.GroupId != null).Select(j => j.GroupId).ToHashSet();
        Groups = DurableTransfers.Groups.Where(g => ids.Contains(g.Id)).ToDictionary(g => g.Id,
            g => new TransferGroup { Id = g.Id, Name = g.Name, Folder = g.Folder });
    }

    internal void Clear()
    {
        Jobs = Array.Empty<TransferJob>();
        Groups.Clear();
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
