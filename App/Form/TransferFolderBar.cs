// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Collections.Generic;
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
            // Clear finished can hide the root while a nested child is active.
            if (job.GroupId != null && !string.IsNullOrEmpty(job.RelativePath) &&
                job.Source.EndsWith(Path.DirectorySeparatorChar + job.RelativePath, StringComparison.OrdinalIgnoreCase))
                return new(job.Source[..^(job.RelativePath.Length + 1)], Sending: true);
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
        var opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in jobs.Where(j => !j.Sending).GroupBy(j => (j.Peer, j.Offer)))
        {
            if (!batch.Any(j => j.ReceivedHere) || batch.Any(j => !j.Terminal || j.Running || j.CleanupPending)) continue;
            foreach (var item in batch) item.ReceivedHere = false;
            if (batch.Any(j => j.State != "Completed")) continue;
            // One Explorer request for each distinct top-level save folder.
            // A copied folder may have been renamed to avoid an existing item.
            var roots = batch.Where(j => string.IsNullOrEmpty(j.RelativePath)).Select(j => ForJob(j));
            foreach (var folder in roots.Where(x => x.Available).GroupBy(x => x.Folder, StringComparer.OrdinalIgnoreCase))
                if (opened.Add(folder.Key)) received(Shared(folder.ToArray()));
        }
    }
}

internal sealed class TransferFolderBar : TableLayoutPanel
{
    private readonly Label caption = new() { AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
    private readonly Label path = new PathLabel { Name = "transferPath", Dock = DockStyle.Fill, UseMnemonic = false };
    private readonly Button open = new() { Name = "openTransferFolder", AutoSize = true, Anchor = AnchorStyles.Right, Padding = new Padding(6, 1, 6, 1) };
    private readonly Button fold = new() { Name = "foldLocation", Anchor = AnchorStyles.Left, Margin = Padding.Empty };
    private readonly Label count = new() { Name = "locationCount", Anchor = AnchorStyles.Right, AutoSize = true, Margin = new Padding(4, 0, 8, 0) };
    private readonly FolderGlyph glyph = new() { Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 2, 0) };
    private readonly ToolTip tips = new();
    private TransferTheme theme;
    private Action toggle;
    internal TransferLocation Target { get; private set; }

    internal TransferFolderBar()
    {
        Name = "folderBar";
        DoubleBuffered = true;
        ColumnCount = 6;
        RowCount = 1;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < ColumnCount; i++) ColumnStyles.Add(i == 3
            ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        Controls.Add(fold, 0, 0);
        Controls.Add(glyph, 1, 0);
        Controls.Add(caption, 2, 0);
        Controls.Add(path, 3, 0);
        Controls.Add(count, 4, 0);
        Controls.Add(open, 5, 0);
        open.Click += (_, _) => TransferExplorer.Open(Target, this);
        fold.Click += (_, _) => toggle?.Invoke();
        Visible = false;
        DpiChangedAfterParent += (_, _) => SizeGlyphs();
        SizeGlyphs();
    }

    private void SizeGlyphs()
    {
        int side = LogicalToDeviceUnits(22);
        glyph.Size = fold.Size = new Size(side, side);
        Padding = new Padding(LogicalToDeviceUnits(6), 0, LogicalToDeviceUnits(5), 0);
    }

    internal void Display(TransferLocation location, TransferTheme palette, string summary, Action toggle)
    {
        bool canFold = toggle != null;
        bool changed = (this.toggle != null) != canFold;
        this.toggle = toggle;
        if (Target == location && theme == palette && count.Text == summary && !changed) return;
        Target = location;
        theme = palette;
        Visible = location.Available;
        if (!location.Available) return;
        SuspendLayout();
        try
        {
            BackColor = location.Staging ? palette.Surface : palette.Tint(location.Sending);
            ForeColor = palette.Text;
            caption.ForeColor = glyph.ForeColor = count.ForeColor = location.Staging ? palette.Secondary : location.Sending ? palette.Blue : palette.Green;
            caption.Text = location.Sending ? "Source folder" : location.Staging ? "Clipboard copy in" : "Receiving folder";
            glyph.Sending = location.Sending;
            glyph.Invalidate();
            path.Text = location.Folder;
            open.Text = location.Sending ? "Open source folder" : "Open folder";
            palette.Style(open);
            palette.Style(fold, false);
            fold.Visible = canFold;
            fold.Text = summary.Length > 0 ? "▶" : "▼";
            fold.AccessibleName = (summary.Length > 0 ? "Expand " : "Collapse ") + location.Folder;
            count.Text = summary;
            count.Visible = summary.Length > 0;
            tips.SetToolTip(fold, fold.AccessibleName);
            tips.SetToolTip(path, location.Folder);
            tips.SetToolTip(open, location.Selection ?? location.Folder);
        }
        finally { ResumeLayout(); }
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
            using var bold = new Font(Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, Text, bold, ClientRectangle, ForeColor,
                TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
        }
    }

    private sealed class FolderGlyph : Control
    {
        internal bool Sending;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.ScaleTransform(Width / 24f, Height / 24f);
            using var fill = new SolidBrush(ForeColor);
            using var stroke = new Pen(BackColor, 1.7f);
            g.FillPolygon(fill, new Point[] { new(2, 4), new(10, 4), new(13, 7), new(22, 7), new(22, 20), new(2, 20) });
            if (!Sending) { g.TranslateTransform(0, 28); g.ScaleTransform(1, -1); }
            g.DrawLine(stroke, 12, 10, 12, 18);
            g.DrawLines(stroke, new Point[] { new(8, 14), new(12, 10), new(16, 14) });
        }
    }
}
