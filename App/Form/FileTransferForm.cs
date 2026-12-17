// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// Preserve the clipboard callers' UI-thread entry point. Clipboard transfers
// share the transfer center's lifetime, commands and countdown.
internal static class FileTransferForm
{
    internal static void ShowTransfer(FileTransferSession session) => ShowTransfers(new[] { session });

    internal static void ShowTransfers(FileTransferSession[] added)
    {
        var owner = Common.MainForm;
        if (added.Length == 0 || owner == null || owner.IsDisposed || !owner.IsHandleCreated) return;
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                if (owner.IsDisposed) return;
                try { TransferCenter.ShowClipboard(added); }
                catch (Exception error)
                {
                    foreach (var item in added) item.Cancel();
                    Logger.Log(error);
                    Common.ShowToolTip("The transfer window could not be opened; the transfer was cancelled.", 5000, ToolTipIcon.Error);
                }
            }));
        }
        catch (InvalidOperationException) { }
    }
}

// Keep the existing clipboard list, selected folder, progress and readout
// together, even when a drag/drop queue is in the same window.
internal sealed class ClipboardTransferPanel : Panel
{
    private sealed class Entry
    {
        internal FileTransferSession Live;
        internal long Length;
        internal string DisplayName;
        internal TransferLocation Location;
        internal (long Bytes, string Status, bool Finished, bool Succeeded, bool CanCancel, double Seconds) Snapshot;

        internal void Refresh()
        {
            if (Live == null) return;
            bool cleaned = Live.CleanupCompleted.IsCompleted;
            Snapshot = Live.Snapshot;
            DisplayName = Live.DisplayName;
            Location = Live.Location;
            if (cleaned) Live = null;
        }
    }

    private readonly List<Entry> sessions = new();
    private int retained;
    private readonly ListView files = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    private Entry session => sessions.FirstOrDefault(s => !s.Snapshot.Finished && s.Snapshot.Status != "Queued")
        ?? sessions.FirstOrDefault(s => !s.Snapshot.Finished) ?? sessions.Last();
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Maximum = 1000 };
    private readonly TransferReadout readout = new() { Dock = DockStyle.Fill };
    private readonly TransferFolderBar location = new() { Dock = DockStyle.Top };
    private readonly List<FileTransferSession[]> batches = new();
    internal bool HasItems => sessions.Count > 0;
    internal bool HasNew => sessions.Count > retained;
    internal bool HasFinished => sessions.Any(s => s.Live == null);
    internal bool Unfinished => sessions.Any(s => !s.Snapshot.Finished);
    internal bool CanCancel => sessions.Any(s => s.Snapshot.CanCancel);
    internal bool Clean => batches.Count == 0;
    internal bool Successful => Clean && sessions.Skip(retained).All(s => s.Snapshot.Succeeded);

    internal ClipboardTransferPanel()
    {
        Name = "clipboardTransfers";
        DoubleBuffered = true;
        Margin = Padding.Empty;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 4), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        files.Columns.Add("File", 330);
        files.Columns.Add("Status", 180);
        files.MultiSelect = false;
        files.HideSelection = false;
        files.SelectedIndexChanged += (_, _) => RefreshLocation();
        layout.Controls.Add(files);
        layout.Controls.Add(progress);
        layout.Controls.Add(readout);
        Controls.Add(layout);
        Controls.Add(location);
    }

    internal void AddTransfers(FileTransferSession[] added)
    {
        files.SelectedIndices.Clear();
        foreach (var item in added)
        {
            var entry = new Entry { Live = item, Length = item.Length };
            entry.Refresh();
            sessions.Add(entry);
            files.Items.Add(new ListViewItem(new[] { entry.DisplayName, entry.Snapshot.Status }));
        }
        batches.Add(added);
    }

    internal void CancelAll()
    {
        foreach (var item in sessions) item.Live?.Cancel();
    }

    internal void ClearFinished() => RemoveEntries(discardPreviousOnly: false);
    internal void Remember()
    {
        RemoveEntries(discardPreviousOnly: true);
        retained = sessions.Count;
    }

    private void RemoveEntries(bool discardPreviousOnly)
    {
        if (sessions.Count == 0) return;
        files.BeginUpdate();
        try
        {
            for (int i = sessions.Count - 1; i >= 0; --i)
            {
                if (discardPreviousOnly ? i >= retained : sessions[i].Live != null) continue;
                sessions.RemoveAt(i);
                files.Items.RemoveAt(i);
            }
            retained = 0;
        }
        finally { files.EndUpdate(); }
        RefreshLocation();
        if (sessions.Count == 0) readout.UpdateDisplay("", "", "");
    }

    private void RefreshLocation()
    {
        if (IsDisposed || Disposing) return;
        int i = files.SelectedIndices.Count == 1 ? files.SelectedIndices[0] : -1;
        location.Display(!HasItems ? default : i >= 0 && i < sessions.Count ? sessions[i].Location : session.Location);
    }

    internal void RefreshProgress(Control owner)
    {
        if (!HasItems) return;
        foreach (var batch in batches.Where(b => b.All(s => s.CleanupCompleted.IsCompleted)).ToArray())
        {
            batches.Remove(batch);
            if (batch.All(s => s.Snapshot.Succeeded && !s.Sending))
                TransferExplorer.Received(TransferLocation.Shared(batch.Select(s => s.Location).ToArray()), owner);
        }
        for (int i = retained; i < sessions.Count; i++)
        {
            var item = sessions[i];
            item.Refresh();
            if (files.Items[i].Text != item.DisplayName) files.Items[i].Text = item.DisplayName;
            if (files.Items[i].SubItems[1].Text != item.Snapshot.Status) files.Items[i].SubItems[1].Text = item.Snapshot.Status;
        }
        RefreshLocation();
        var active = session;
        var snapshot = active.Snapshot;
        int value = active.Length == 0 ? (snapshot.Succeeded ? 1000 : 0)
            : Math.Clamp((int)(snapshot.Bytes / (double)active.Length * 1000), 0, snapshot.Succeeded ? 1000 : 999);
        if (progress.Value != value) progress.Value = value;
        double bytesPerSecond = snapshot.Seconds > 0 ? snapshot.Bytes / snapshot.Seconds : 0;
        string remaining = !snapshot.Finished && bytesPerSecond > 0
            ? $"About {TimeSpan.FromSeconds(Math.Min(864000, (active.Length - snapshot.Bytes) / bytesPerSecond)):d\\.hh\\:mm\\:ss} remaining" : "";
        readout.UpdateDisplay(
            $"{FormatSize(snapshot.Bytes)} of {FormatSize(active.Length)} · {FormatSize((long)bytesPerSecond)}/s",
            remaining, active.DisplayName + " · " + snapshot.Status);
    }

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.0} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0.0} MB" : $"{bytes / 1024d:0.0} KB";

    // Paint changing text without WM_SETTEXT, tooltip updates, layout, or cursor changes.
    private sealed class TransferReadout : Control
    {
        private string details = "", remaining = "", status = "";

        internal TransferReadout()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false;
        }

        internal void UpdateDisplay(string newDetails, string newRemaining, string newStatus)
        {
            if (details == newDetails && remaining == newRemaining && status == newStatus) return;
            details = newDetails;
            remaining = newRemaining;
            status = newStatus;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int line = Font.Height + 6;
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(e.Graphics, details, Font, new Rectangle(0, 6, Width, line), ForeColor, flags);
            TextRenderer.DrawText(e.Graphics, remaining, Font, new Rectangle(0, 6 + line, Width, line), ForeColor, flags);
            TextRenderer.DrawText(e.Graphics, status, Font, new Rectangle(0, 6 + line * 2, Width, Math.Max(line, Height - 6 - line * 2)),
                ForeColor, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        }
    }
}
