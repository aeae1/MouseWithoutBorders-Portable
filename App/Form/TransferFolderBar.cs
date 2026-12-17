// Licensed under the MIT license.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal readonly record struct TransferLocation(string Folder, string Selection = null, bool Sending = false, bool Staging = false)
{
    internal bool Available => !string.IsNullOrWhiteSpace(Folder) && Path.IsPathFullyQualified(Folder);

    internal static TransferLocation ForJob(TransferJob job, TransferGroup group = null)
    {
        if (job.Sending)
        {
            if (string.IsNullOrEmpty(job.Source)) return default;
            return job.IsDirectory ? new(job.Source, Sending: true) : new(Path.GetDirectoryName(job.Source), job.Source, true);
        }
        if (group != null) return new(group.Folder);
        if (job.IsDirectory && job.Destination != null) return new(job.Destination);
        return new(job.Folder, job.State == "Completed" ? job.Destination : null);
    }

    internal static TransferLocation Shared(TransferLocation[] locations)
    {
        if (locations.Length == 0) return default;
        var first = locations[0];
        if (locations.Length == 1) return first;
        return locations.All(item => item.Sending == first.Sending && item.Staging == first.Staging &&
            string.Equals(item.Folder, first.Folder, StringComparison.OrdinalIgnoreCase))
            ? first with { Selection = null } : default;
    }

    // Only newly completed local saves can open Explorer. Reopening the list or
    // restoring yesterday's journal must never open those folders again.
    internal static void NotifyCompleted(TransferJob[] jobs, Action<TransferLocation> received)
    {
        if (!jobs.Any(j => j.ReceivedHere)) return;
        foreach (var batch in jobs.Where(j => !j.Sending).GroupBy(j => (j.Peer, j.Offer)))
        {
            if (!batch.Any(j => j.ReceivedHere) || batch.Any(j => !j.Terminal || j.Running || j.CleanupPending)) continue;
            foreach (var item in batch) item.ReceivedHere = false;
            if (batch.Any(j => j.State != "Completed")) continue;
            var roots = batch.Where(j => string.IsNullOrEmpty(j.RelativePath)).ToArray();
            if (roots.Length == 1) received(ForJob(roots[0]));
            else if (roots.Length > 1) received(new TransferLocation(roots[0].Folder));
        }
    }
}

internal sealed class TransferFolderBar : TableLayoutPanel
{
    private readonly Label caption = new() { AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
    private readonly Label path = new PathLabel { Name = "transferPath", Dock = DockStyle.Fill, UseMnemonic = false };
    private readonly Button open = new() { Name = "openTransferFolder", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly ToolTip tips = new();
    internal TransferLocation Target { get; private set; }

    internal TransferFolderBar()
    {
        Name = "folderBar";
        ColumnCount = 3;
        RowCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(6, 3, 6, 3);
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Controls.Add(caption, 0, 0);
        Controls.Add(path, 1, 0);
        Controls.Add(open, 2, 0);
        open.Click += (_, _) => TransferExplorer.Open(Target, this);
        Visible = false;
    }

    internal void Display(TransferLocation location)
    {
        if (Target == location) return;
        Target = location;
        Visible = location.Available;
        if (!location.Available) return;
        caption.Text = location.Sending ? "Source folder" : location.Staging ? "Clipboard copy in" : "Receiving folder";
        path.Text = location.Folder;
        open.Text = location.Sending ? "Open source folder" : "Open folder";
        tips.SetToolTip(path, location.Folder);
        tips.SetToolTip(open, location.Selection ?? location.Folder);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }

    private sealed class PathLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
        }
    }
}
