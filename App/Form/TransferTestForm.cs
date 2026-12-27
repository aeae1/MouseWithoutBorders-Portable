// Licensed under the MIT license.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal sealed class TransferTestForm : System.Windows.Forms.Form
{
    private static TransferTestForm current;
    private readonly Button full = Action("fullTransfer", "&Run full test");
    private readonly Button quick = Action("quickTransfer", "&Quick test");
    private readonly Button stop = Action("stopTransfer", "&Stop");
    private readonly Button copy = Action("copyTransfer", "&Copy results");
    private readonly Button export = Action("exportTransfer", "&Export CSV…");
    private readonly Label guide = Caption("transferGuide",
        "Open on both PCs. Either PC can start. Tests can saturate your network.");
    private readonly Label budget = Caption("transferBudget",
        "Full ~6–10 min, up to 12 GiB. Quick ~1–2 min, up to 2 GiB.");
    private readonly Label peer = Caption("transferPeer", "Waiting for the other PC");
    private readonly Label count = Caption("transferCount", "0 stages");
    private readonly ProgressBar progress = new() { Name = "transferProgress", AccessibleName = "Completed stages" };
    private readonly TextBox status = Readout("transferStatus", "Current stage");
    private readonly TextBox details = Readout("transferDetails", "Recommendations and selected stage");
    private readonly ListView history = new()
    {
        Name = "transferRows", AccessibleName = "Transfer results, newest first",
        View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true, UseCompatibleStateImageBehavior = false,
    };
    private readonly Timer timer = new() { Interval = 200 };
    private readonly Button[] actions;
    private bool attached, arranging, sizing, updating, exporting;
    private TransferView last;
    private string feedback, summary;

    internal static void Open(IWin32Window owner)
    {
        if (current == null || current.IsDisposed)
        {
            current = new TransferTestForm();
            current.Show(owner);
            return;
        }
        if (current.WindowState == FormWindowState.Minimized) current.WindowState = FormWindowState.Normal;
        current.BringToFront();
        current.Activate();
    }

    private TransferTestForm()
    {
        SuspendLayout();
        Text = "File transfer tests · Mouse Without Borders";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(910, 565);
        MinimumSize = new Size(770, 535);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        StandaloneBranding.Apply(this);
        if (!SystemInformation.HighContrast)
        {
            guide.ForeColor = Color.FromArgb(130, 57, 18);
            foreach (var primary in new[] { full, copy })
            {
                primary.FlatStyle = FlatStyle.Flat;
                primary.EnabledChanged += (_, _) =>
                {
                    primary.BackColor = primary.Enabled ? SystemColors.Highlight : SystemColors.Control;
                    primary.ForeColor = primary.Enabled ? SystemColors.HighlightText : SystemColors.GrayText;
                };
            }
        }

        copy.AccessibleDescription = "Copy the report (Ctrl+C). Normal clipboard sharing applies.";
        stop.AccessibleDescription = "Stop the test on both PCs.";
        foreach (string heading in new[] { "#", "Direction", "Test", "Limit", "MiB/s", "TCP p95 ms", "TCP max ms", "UDP p95 ms", "Latency" })
            history.Columns.Add(heading);
        for (int i = 3; i < 8; i++) history.Columns[i].TextAlign = HorizontalAlignment.Right;
        history.SelectedIndexChanged += (_, _) => { if (!updating) ShowDetails(); };
        history.ClientSizeChanged += (_, _) => FitColumns();
        history.FontChanged += (_, _) => FitColumns();

        actions = [full, quick, stop, export, copy];
        foreach (var button in actions) button.Enabled = false;
        Controls.AddRange(actions);
        Controls.AddRange([guide, budget, peer, progress, count, status, history, details]);
        ResumeLayout(true);

        full.Click += (_, _) => Start(true);
        quick.Click += (_, _) => Start(false);
        stop.Click += (_, _) => { TransferLab.Stop(); RefreshState(); };
        copy.Click += (_, _) => CopyResults();
        export.Click += async (_, _) => await ExportAsync();
        timer.Tick += (_, _) => { if (Visible && WindowState != FormWindowState.Minimized) RefreshState(); };
        Shown += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            if (!area.Contains(Bounds))
            {
                MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
                var size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Bounds = new Rectangle(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2,
                    size.Width, size.Height);
            }
            TransferLab.Attach();
            attached = true;
            RefreshState();
            timer.Start();
        };
    }

    private static Button Action(string name, string text) => new() { Name = name, Text = text, UseVisualStyleBackColor = true };
    private static Label Caption(string name, string text) => new()
    {
        Name = name, Text = text, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
    };
    private static TextBox Readout(string name, string caption) => new()
    {
        Name = name, AccessibleName = caption, Multiline = true, WordWrap = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText,
        BorderStyle = BorderStyle.FixedSingle,
    };

    private void Start(bool runFull)
    {
        if (!attached || exporting) return;
        var view = TransferLab.View();
        if (!view.Running && view.CanStart)
        {
            feedback = null;
            TransferLab.Start(runFull);
        }
        RefreshState();
    }

    private void RefreshState()
    {
        if (attached && !IsDisposed && !Disposing) Display(TransferLab.View());
    }

    internal void Display(TransferView view)
    {
        if (view.Running || last?.Status != view.Status) feedback = null;
        bool layout = last == null || last.Total != view.Total || last.Done != view.Done;
        bool changed = last == null || !last.Rows.SequenceEqual(view.Rows);
        bool refreshSummary = changed || last.Running != view.Running || last.Done != view.Done || last.Total != view.Total;
        last = view;
        full.Enabled = quick.Enabled = !view.Running && view.CanStart && !exporting;
        stop.Enabled = view.Running;
        export.Enabled = !view.Running && !exporting && view.Rows.Length > 0;
        copy.Enabled = !view.Running && !exporting && (view.Rows.Length > 0 || view.Total > 0);
        string partner = string.IsNullOrWhiteSpace(view.Partner) ? "Waiting for the other PC"
            : view.Running ? $"{(view.Initiator ? "B" : "A")} · {view.Partner}"
            : view.CanStart ? $"Connected · {view.Partner}" : $"Last test · {view.Partner}";
        if (peer.Text != partner)
        {
            peer.Text = partner;
            layout = true;
        }
        if (!SystemInformation.HighContrast)
            peer.ForeColor = view.Running || view.CanStart ? Color.DarkGreen : SystemColors.ControlText;
        count.Text = view.Total > 0 ? $"{view.Done} of {view.Total}" : "0 stages";
        progress.Maximum = Math.Max(view.Total, 1);
        progress.Value = Math.Clamp(view.Done, 0, progress.Maximum);
        string message = string.IsNullOrWhiteSpace(view.Status) ? view.CanStart
            ? "Ready. Keep both windows open. Either PC can start a test."
            : "Connect just two PCs using the same build and open Test transfers on both." : view.Status;
        string shown = feedback == null ? message : $"{feedback}  {message}";
        if (status.Text != shown)
        {
            status.Text = shown;
            layout = true;
        }
        if (refreshSummary)
        {
            summary = view.Rows.Length == 0 ? "" : TransferReport.Summary(view);
            if (changed) DisplayRows(view.Rows);
            ShowDetails();
        }
        if (layout) PerformLayout();
    }

    private static string Number(double n) => n >= 0 && double.IsFinite(n) ? n.ToString("N1") : "—";

    private static string Meaning(string mode) => mode switch
    {
        "Idle" => "Reference latency with no transfer.",
        "1.2.8" => "Released pacing with continuous input assumed.",
        "Fixed" => "Fixed limit in MiB/s.",
        "Open" => "No speed limit.",
        "Small" => "No speed limit, 512 KiB chunks.",
        "Disk" => "No speed limit, with temporary disk writes and flushes.",
        "Adaptive" => "Trial speed limit adjusted using input latency.",
        _ => "",
    };

    private void DisplayRows(TransferTrial[] rows)
    {
        // Follow new results unless the user has selected an older measurement.
        int selected = history.SelectedIndices.Count == 0 ? 0 : history.SelectedIndices[0];
        int pin = selected == 0 ? -1 : ((TransferTrial)history.Items[selected].Tag).Step;
        updating = true;
        history.BeginUpdate();
        try
        {
            history.Items.Clear();
            foreach (var t in rows.OrderByDescending(r => r.Step))
            {
                var lag = t.Latency;
                history.Items.Add(new ListViewItem(new[] {
                    t.Step.ToString(), t.Direction, t.Mode, t.Target > 0 ? Number(t.Target) : "—",
                    t.Bytes > 0 ? Number(t.Rate) : "—", Number(lag.P95), Number(lag.Max), Number(lag.UdpP95),
                    TransferReport.Check(rows, t),
                }) { Tag = t, ToolTipText = Meaning(t.Mode) + " Latency is checked against the idle stage on the same pass." });
            }
        }
        finally
        {
            history.EndUpdate();
            updating = false;
        }
        if (rows.Length > 0)
        {
            var row = history.Items.Cast<ListViewItem>().FirstOrDefault(i => ((TransferTrial)i.Tag).Step == pin) ?? history.Items[0];
            row.Selected = true;
            row.EnsureVisible();
        }
        FitColumns();
    }

    private void ShowDetails()
    {
        const string help = "Start on one PC (A) and leave both windows open. Both directions use generated data. " +
            "Disk checks use a temporary file of up to 4 MiB. Timing probes measure round trips on the input connection without moving the pointer. " +
            "A new test replaces earlier results. No settings change. " +
            "Copy results (Ctrl+C) replaces your clipboard and uses normal sharing.";
        string text = string.IsNullOrWhiteSpace(summary) ? help : summary;
        if (history.SelectedItems.Count > 0 && history.SelectedItems[0].Tag is TransferTrial t)
        {
            var p = t.Latency;
            text += Environment.NewLine +
                $"#{t.Step}  {t.Direction}  ·  {t.Mode}  ·  Pass {t.Pass}  ·  Latency {TransferReport.Check(last.Rows, t)}  ·  {t.Seconds:N1} s";
            if (t.Bytes > 0) text += $"  ·  {t.Bytes / 1048576d:N1} MiB  ·  {t.Chunks} chunks of {t.ChunkKiB:N0} KiB  ·  {Number(t.Rate)} MiB/s";
            if (t.Target > 0) text += $"  ·  Target {Number(t.Target)} MiB/s";
            text += Environment.NewLine +
                $"TCP round trip (ms)  Median {Number(p.Median)}   p95 {Number(p.P95)}   p99 {Number(p.P99)}   Max {Number(p.Max)}   " +
                $"Queue peak {Number(p.QueuePeak)}   Missed {p.Missed}/{p.Sent}" + Environment.NewLine +
                (p.UdpSent > 0 ? $"UDP round trip (ms)  Median {Number(p.UdpMedian)}   p95 {Number(p.UdpP95)}   Max {Number(p.UdpMax)}   Missed {p.UdpMissed}/{p.UdpSent}"
                    : "No UDP probes") + $"   ·   Remote mouse events {t.Mouse:N0}";
            if (t.Bytes > 0) text += Environment.NewLine +
                $"Totals (ms)  Pacing {Number(t.WaitMs)}   Send {Number(t.SendMs)}   Ack {Number(t.AckMs)}   Hash {Number(t.HashMs)}   " +
                $"Write {Number(t.WriteMs)}   Flush {Number(t.FlushMs)}";
            if (t.Mode == "1.2.8") text += Environment.NewLine +
                $"Requested delays per 64 KiB before smoothing   4 ms × {t.Gap4}   12 ms × {t.Gap12}   30 ms × {t.Gap30}   100 ms × {t.Gap100}";
            if (t.Mode == "Adaptive") text += Environment.NewLine +
                $"Adaptive (MiB/s)  Low {Number(t.LowRate)}   High {Number(t.HighRate)}   End {Number(t.EndRate)}   " +
                $"Decreases {t.Cuts}   Increases {t.Raises}" + Environment.NewLine +
                $"Warnings per window (can overlap)   Sparse {t.Blind}   TCP {t.TcpPressure}   Queue {t.QueuePressure}   UDP {t.UdpPressure}";
            text += Environment.NewLine + Meaning(t.Mode);
        }
        if (details.Text == text) return;
        details.Text = text;
        details.Select(0, 0);
        details.ScrollToCaret();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.C) && copy.Enabled)
        {
            CopyResults();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void CopyResults()
    {
        if (!attached || exporting) return;
        var view = TransferLab.View();
        if (view.Running || (view.Rows.Length == 0 && view.Total == 0)) return;
        Display(view);
        try
        {
            Core.Clipboard.CopyUserText(TransferReport.Build(view));
            feedback = "Report copied. Paste with Ctrl+V.";
        }
        catch (Exception error) when (error is ExternalException or System.Threading.ThreadStateException or ArgumentException or InvalidOperationException)
        {
            feedback = "Clipboard busy. Try Copy results again.";
        }
        RefreshState();
    }

    private async Task ExportAsync()
    {
        if (!attached || exporting) return;
        var view = TransferLab.View();
        if (view.Running || view.Rows.Length == 0) return;
        Display(view);
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv", DefaultExt = "csv",
            FileName = $"Transfer-tests-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Title = "Export file transfer test results",
        };
        exporting = true;
        try
        {
            RefreshState();
            if (dialog.ShowDialog(this) != DialogResult.OK || !attached) return;
            string path = dialog.FileName;
            await Task.Run(() => File.WriteAllText(path, TransferReport.Csv(view), new UTF8Encoding(true)));
            feedback = $"Saved {view.Rows.Length} results.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            feedback = "Could not save the report. Check permissions or choose another folder.";
        }
        finally
        {
            exporting = false;
            RefreshState();
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (arranging || Disposing || IsDisposed) return;
        arranging = true;
        try
        {
            base.OnLayout(e);
            if (actions == null || details.Parent != this) return;
            int line = Font.Height, gap = Math.Clamp(line / 3, 5, 7), pad = 2 * gap;
            int left = pad, top = pad, width = ClientSize.Width - 2 * pad;
            if (width <= 0) return;
            int WidthOf(Control c) => TextRenderer.MeasureText(c.Text.Replace("&", ""), c.Font).Width + 2 * gap;
            int[] actionWidths = actions.Select(WidthOf).ToArray();
            int surplus = width - actionWidths.Sum() - gap * (actions.Length - 1);
            for (int i = 0; i < actions.Length; i++)
            {
                if (actions[i] == export && surplus > 0) left += surplus;
                if (left + actionWidths[i] > width + pad)
                {
                    left = pad;
                    top += line + 3 * gap + 2;
                }
                actions[i].SetBounds(left, top, actionWidths[i], line + 2 * gap + 2);
                left += actionWidths[i] + gap;
            }
            top += line + 3 * gap + 2;
            foreach (Label label in new[] { guide, budget })
            {
                int h = TextRenderer.MeasureText(label.Text, label.Font, new Size(width - 3, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height + 2;
                label.SetBounds(pad, top, width, h);
                top += h;
            }
            top += gap;
            int countWidth = WidthOf(count);
            int peerWidth = Math.Min(WidthOf(peer), width - countWidth - 4 * line);
            int barHeight = line + gap;
            peer.AutoEllipsis = true;
            peer.SetBounds(pad, top, peerWidth, barHeight);
            count.SetBounds(pad + width - countWidth, top, countWidth, barHeight);
            progress.SetBounds(peer.Right + gap, top + gap / 2, count.Left - peer.Right - 2 * gap, line);
            top += barHeight + gap;
            int statusHeight = TextRenderer.MeasureText(status.Text, status.Font,
                new Size(Math.Max(1, width - SystemInformation.VerticalScrollBarWidth - 8), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
            status.SetBounds(pad, top, width, Math.Clamp(statusHeight, line, 2 * line) + gap + 2);
            top = status.Bottom + gap;
            int available = ClientSize.Height - pad - top - gap;
            int footer = Math.Min(line * 7 + 2 * gap, Math.Max(2 * line + gap, available - 5 * line));
            // On a short screen with enlarged text keep at least one result
            // below the header. Both text areas can scroll independently.
            footer = Math.Min(footer, Math.Max(line + gap + 2, available - 3 * line));
            history.SetBounds(pad, top, width, Math.Max(1, available - footer));
            details.SetBounds(pad, history.Bottom + gap, width, footer);
            FitColumns();
        }
        finally { arranging = false; }
    }

    private void FitColumns()
    {
        if (sizing || Disposing || IsDisposed || !history.IsHandleCreated ||
            history.ClientSize.Width < 1 || history.Columns.Count != 9) return;
        sizing = true;
        try
        {
            string[] examples = ["999", "A to B", "Adaptive", "999.9", "999.9", "999.9", "9,999.9", "999.9", "UDP changed"];
            int available = history.ClientSize.Width - 3;
            int[] widths = examples.Select((s, i) => Math.Max(TextRenderer.MeasureText(s, history.Font).Width,
                TextRenderer.MeasureText(history.Columns[i].Text, history.Font).Width) + Math.Max(10, history.Font.Height / 2)).ToArray();
            foreach (int i in new[] { 6, 0, 7, 8, 3 })
            {
                if (widths.Sum() <= available) break;
                widths[i] = 0;
            }
            int extra = Math.Max(0, available - widths.Sum());
            if (widths[8] == 0) widths[2] += extra;
            else
            {
                widths[2] += extra / 2;
                widths[8] += extra - extra / 2;
            }
            for (int i = 0; i < widths.Length; i++)
                if (history.Columns[i].Width != widths[i]) history.Columns[i].Width = widths[i];
        }
        finally { sizing = false; }
    }

    private void Detach()
    {
        if (!attached) return;
        attached = false;
        timer.Stop();
        TransferLab.Detach();
        if (ReferenceEquals(current, this)) current = null;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Detach();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Detach();
            timer.Dispose();
        }
        base.Dispose(disposing);
    }
}
