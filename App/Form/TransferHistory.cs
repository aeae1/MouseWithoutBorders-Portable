// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// A display-only snapshot of the most recently dismissed list. No jobs,
// sockets or recovery records are retained or re-enqueued by the viewer.
internal static class TransferHistory
{
    internal sealed record Entry(string Name, string Computer, string Status, TransferLocation Location);
    internal static Entry[] Last { get; private set; } = Array.Empty<Entry>();

    internal static void RememberQueue()
    {
        var saved = DurableTransfers.OrderedJobs(DurableTransfers.Jobs.Where(j =>
            !j.Hidden && j.Terminal && !j.Running && !j.CleanupPending)).Select(j =>
        {
            string name = string.IsNullOrEmpty(j.RelativePath) ? j.Name : j.RelativePath;
            if (!j.Sending && j.State == "Completed" && j.Destination != null)
                name = Path.Combine(Path.GetDirectoryName(name) ?? "", Path.GetFileName(j.Destination));
            return new Entry(name, (j.Sending ? "To " : "From ") + j.Peer, j.State, TransferLocation.ForJob(j));
        }).ToArray();
        if (saved.Length > 0) Last = saved;
    }

    internal static void Remember(IEnumerable<FileTransferSession> sessions)
    {
        var saved = sessions.Where(s => s.Snapshot.Finished)
            .Select(s => new Entry(s.DisplayName, s.Sending ? "Sent" : "Received", s.Snapshot.Status, s.Location)).ToArray();
        if (saved.Length > 0) Last = saved;
    }

    internal static void Clear()
    {
        Last = Array.Empty<Entry>();
        TransferExplorer.ForgetLastFolder();
    }
}

internal sealed class TransferHistoryView : Panel
{
    private readonly ListView items = new()
    {
        Name = "finishedList", Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        VirtualMode = true, ShowItemToolTips = true,
    };
    private readonly TransferFolderBar folder = new() { Dock = DockStyle.Bottom };
    private TransferHistory.Entry[] displayed = Array.Empty<TransferHistory.Entry>();

    internal TransferHistoryView()
    {
        Name = "transferHistory";
        Padding = new Padding(10, 3, 10, 2);
        var heading = new Label { Text = "Last finished transfers", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 3, 0, 5) };
        items.Columns.Add("Item");
        items.Columns.Add("Computer");
        items.Columns.Add("Status");
        items.Columns.Add("Folder");
        items.RetrieveVirtualItem += (_, e) =>
        {
            var entry = displayed[e.ItemIndex];
            e.Item = new ListViewItem(new[] { entry.Name, entry.Computer, entry.Status, entry.Location.Folder ?? "" })
                { ToolTipText = entry.Name + "\n" + entry.Status + "\n" + entry.Location.Folder };
        };
        items.SizeChanged += (_, _) =>
        {
            int width = Math.Max(100, items.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
            items.Columns[0].Width = width * 30 / 100;
            items.Columns[1].Width = width * 19 / 100;
            items.Columns[2].Width = width * 17 / 100;
            items.Columns[3].Width = width * 34 / 100;
        };
        items.SelectedIndexChanged += (_, _) =>
        {
            if (items.SelectedIndices.Count == 1 && items.SelectedIndices[0] < displayed.Length)
                folder.Display(displayed[items.SelectedIndices[0]].Location);
        };
        Controls.Add(items); Controls.Add(heading); Controls.Add(folder);
        Visible = false;
    }

    internal void Display(TransferHistory.Entry[] saved, bool alongsideQueue)
    {
        if (saved.Length == 0) { Visible = false; }
        if (!ReferenceEquals(saved, displayed))
        {
            items.SelectedIndices.Clear();
            items.VirtualListSize = 0;
            displayed = saved;
            items.VirtualListSize = saved.Length;
            folder.Display(saved.Length == 0 ? default : saved[0].Location);
            if (saved.Length > 0) items.SelectedIndices.Add(0);
        }
        if (saved.Length == 0) return;
        Dock = alongsideQueue ? DockStyle.Bottom : DockStyle.Fill;
        if (alongsideQueue)
        {
            int rows = Math.Min(3, saved.Length);
            Height = Math.Min(Parent.ClientSize.Height / 2, (Font.Height + 5) * (rows + 2) + Font.Height + 36);
        }
        Visible = true;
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

    internal static bool Clear(Control owner, Func<bool> confirm) =>
        confirm?.Invoke() ?? MessageBox.Show(owner,
            "Clear all finished transfers from the list?\n\nYour files and any active transfers will be left alone.",
            "Mouse Without Borders", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}
