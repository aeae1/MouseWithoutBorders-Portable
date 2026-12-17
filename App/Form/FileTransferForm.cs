// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal sealed class FileTransferForm : System.Windows.Forms.Form
{
    private static FileTransferForm current;
    private readonly List<FileTransferSession> sessions = new();
    private readonly ListView files = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    private FileTransferSession session => sessions.FirstOrDefault(s => !s.Snapshot.Finished && s.Snapshot.Status != "Queued")
        ?? sessions.FirstOrDefault(s => !s.Snapshot.Finished) ?? sessions.Last();
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Maximum = 1000 };
    private readonly TransferReadout readout = new() { Dock = DockStyle.Fill };
    private readonly Button cancel = new() { Text = "Cancel all", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private readonly Stopwatch visibleTime = new();
    private readonly TransferCountdown countdown = new();
    private readonly TransferFolderBar location = new() { Dock = DockStyle.Top };
    private readonly List<FileTransferSession[]> batches = new();
    private bool terminal;
    private bool closingCancelled;
    private bool confirming;
    private bool reviewing;

    internal static bool HasWindow => current != null && !current.IsDisposed;

    internal static void Review()
    {
        if (!HasWindow) return;
        current.reviewing = true;
        current.countdown.ResetTimer();
        current.WindowState = FormWindowState.Normal;
        current.BringToFront();
        current.Activate();
    }

    internal FileTransferForm(FileTransferSession[] added, Func<bool> autoCloseFinished = null, Func<bool> confirmCancellation = null)
    {
        sessions.AddRange(added);
        batches.Add(added);
        Text = "File transfers — Mouse Without Borders";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(640, 460);
        MinimumSize = new Size(540, 446);
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        DoubleBuffered = true;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        files.Columns.Add("File", 330);
        files.Columns.Add("Status", 180);
        files.MultiSelect = false;
        files.HideSelection = false;
        foreach (var item in sessions) files.Items.Add(new ListViewItem(new[] { item.DisplayName, item.Snapshot.Status }));
        files.SelectedIndexChanged += (_, _) => RefreshLocation();
        layout.Controls.Add(files);
        layout.Controls.Add(progress);
        layout.Controls.Add(readout);
        layout.Controls.Add(cancel);
        Controls.Add(layout); Controls.Add(location); Controls.Add(countdown);
        void RequestCancellation(bool closing)
        {
            if (confirming || closingCancelled) return;
            confirming = true;
            try
            {
                if (!TransferPrompts.Cancel(this, confirmCancellation, closing)) return;
                closingCancelled = closing;
                CancelAll();
            }
            finally { confirming = false; }
        }
        cancel.Click += (_, _) => RequestCancellation(false);
        FormClosing += (_, e) =>
        {
            if (!sessions.Any(s => !s.Snapshot.Finished)) return;
            if (e.CloseReason != CloseReason.UserClosing) { CancelAll(); return; }
            e.Cancel = true;
            RequestCancellation(true);
        };
        timer.Tick += (_, _) =>
        {
            // Bring the window forward only at startup. Never take focus on progress ticks.
            if (TopMost && visibleTime.Elapsed >= TimeSpan.FromSeconds(2)) TopMost = false;
            if (confirming) return;
            RefreshProgress();
            foreach (var batch in batches.Where(b => b.All(s => s.CleanupCompleted.IsCompleted)).ToArray())
            {
                batches.Remove(batch);
                if (batch.All(s => s.Snapshot.Succeeded && !s.Sending))
                    TransferExplorer.Received(TransferLocation.Shared(batch.Select(s => s.Location).ToArray()), this);
            }
            bool ready = terminal && batches.Count == 0 && sessions.All(s => s.Snapshot.Succeeded);
            if (closingCancelled && terminal && batches.Count == 0) { Close(); return; }
            if (countdown.ShouldClose(!reviewing && ready && (autoCloseFinished?.Invoke() ?? Setting.Values.AutoCloseTransferWindow), Environment.TickCount64))
                Close();
            else if (terminal && batches.Count == 0 && !ready) { TopMost = false; timer.Stop(); }
        };
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            TransferHistory.Remember(sessions);
            if (current == this) current = null;
        };
        RefreshProgress();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        visibleTime.Start();
        TopMost = true;
        BringToFront();
        Activate();
        _ = NativeMethods.SetForegroundWindow(Handle);
        timer.Start();
    }

    private void RefreshLocation()
    {
        if (!IsDisposed && !Disposing && sessions.Count != 0)
            location.Display((files.SelectedIndices.Count == 1 ? sessions[files.SelectedIndices[0]] : session).Location);
    }

    internal void RefreshProgress()
    {
        RefreshLocation();
        var active = session;
        var snapshot = active.Snapshot;
        terminal = sessions.All(s => s.Snapshot.Finished);
        for (int i = 0; i < sessions.Count; i++)
        {
            string status = sessions[i].Snapshot.Status;
            string name = sessions[i].DisplayName;
            if (files.Items[i].Text != name) files.Items[i].Text = name;
            if (files.Items[i].SubItems[1].Text != status) files.Items[i].SubItems[1].Text = status;
        }
        int value = active.Length == 0 ? (snapshot.Succeeded ? 1000 : 0)
            : Math.Clamp((int)(snapshot.Bytes / (double)active.Length * 1000), 0, snapshot.Succeeded ? 1000 : 999);
        if (progress.Value != value) progress.Value = value;
        double bytesPerSecond = snapshot.Seconds > 0 ? snapshot.Bytes / snapshot.Seconds : 0;
        string remaining = !terminal && bytesPerSecond > 0
            ? $"About {TimeSpan.FromSeconds(Math.Min(864000, (active.Length - snapshot.Bytes) / bytesPerSecond)):d\\.hh\\:mm\\:ss} remaining" : "";
        readout.UpdateDisplay(
            $"{FormatSize(snapshot.Bytes)} of {FormatSize(active.Length)} · {FormatSize((long)bytesPerSecond)}/s",
            remaining, active.DisplayName + " · " + snapshot.Status);
        cancel.Visible = !terminal;
        bool enabled = !terminal && sessions.Any(s => s.Snapshot.CanCancel);
        if (cancel.Enabled != enabled) cancel.Enabled = enabled;
    }

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.0} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0.0} MB" : $"{bytes / 1024d:0.0} KB";

    private void CancelAll()
    {
        foreach (var item in sessions) item.Cancel();
    }

    private void AddTransfers(FileTransferSession[] added)
    {
        foreach (var item in added)
        {
            sessions.Add(item);
            files.Items.Add(new ListViewItem(new[] { item.DisplayName, item.Snapshot.Status }));
        }
        terminal = false;
        closingCancelled = false;
        batches.Add(added);
        countdown.ResetTimer();
        RefreshProgress();
        timer.Start();
        // OnShown handles the initial batch; avoid activating a not-yet-shown form.
        if (!Visible) return;
        // Only an explicit new transfer brings the window forward, never progress updates.
        WindowState = FormWindowState.Normal;
        TopMost = true;
        visibleTime.Restart();
        BringToFront();
        Activate();
        _ = NativeMethods.SetForegroundWindow(Handle);
    }

    internal static void ShowTransfer(FileTransferSession session) => ShowTransfers(new[] { session });

    internal static void ShowTransfers(FileTransferSession[] added)
    {
        var owner = Common.MainForm;
        if (owner == null || owner.IsDisposed || !owner.IsHandleCreated) return;
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                if (owner.IsDisposed) return;
                try
                {
                    if (current == null || current.IsDisposed)
                    {
                        current = new FileTransferForm(added);
                        current.Show();
                    }
                    else current.AddTransfers(added);
                }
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
