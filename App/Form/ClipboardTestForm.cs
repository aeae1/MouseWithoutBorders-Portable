// Licensed under the MIT license.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;
using Timer = System.Windows.Forms.Timer;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders;

internal sealed class ClipboardTestForm : System.Windows.Forms.Form
{
    private static ClipboardTestForm current;
    private static readonly string[] Patterns = ClipboardBattery.Patterns;
    private const int LiveRows = 1024;
    private const string Instructions =
        "Open on both PCs. Start on one (A). Tests use generated text and images. Copy results (Ctrl+C) replaces the shared clipboard.";
    private readonly Button run = ActionButton("runTests", "&Run full test");
    private readonly Button quick = ActionButton("quickTests", "&Quick test");
    private readonly Button robust = ActionButton("robustnessTests", "Ro&bustness");
    private readonly Button more = ActionButton("moreTests", "&More tests…");
    private readonly Button resume = ActionButton("resumeTests", "Re&sume");
    private readonly ContextMenuStrip menu = new() { ShowImageMargin = false };
    private readonly ToolStripMenuItem clearTiming = new("&Clear timing (82 transfers, both directions)") { Name = "clearTimingTests" };
    private readonly ToolStripMenuItem images = new("&Images (16 transfers, both directions)") { Name = "imageTests" };
    private readonly ToolStripMenuItem endurance = new("&Endurance (10,000 transfers)") { Name = "enduranceTests" };
    private readonly ToolStripMenuItem all = new("Run &all (full, robustness and endurance)") { Name = "allTests" };
    private readonly ToolStripMenuItem custom = new("C&ustom…") { Name = "customTests" };
    private readonly Button cancel = ActionButton("cancelTests", "Cancel");
    private readonly Button copy = ActionButton("copyResults", "&Copy results");
    private readonly Button export = ActionButton("exportResults", "&Export CSV…");
    private readonly Button clear = ActionButton("clearResults", "Clear");
    private readonly Button verify = ActionButton("verifyPaste", "&Verify paste");
    private readonly Label warning = Caption("testWarning",
        "Either PC can replace BOTH clipboards. Copy something else to stop. A new suite clears earlier results.");
    private readonly Label guide = Caption("testGuide", Instructions);
    private readonly Label peerLabel = Caption("testPeer", "Waiting for the other PC", true);
    private readonly Label counter = Caption("testCount", "0 results");
    private readonly Label outcome = Caption("sampleResult", "");
    private readonly Label selectedTest = Caption("testSelection", "", true);
    private readonly Label stats = Caption("testStatistics", "");
    private readonly Label stages = Caption("testStages", "");
    private readonly Panel details = new() { Name = "testDetails", BackColor = SystemColors.Window, AutoScroll = true };
    private readonly ProgressBar progress = new()
    {
        Name = "testProgress", AccessibleName = "Completed tests", Style = ProgressBarStyle.Continuous,
    };
    private readonly ListView history = new()
    {
        Name = "sampleHistory", AccessibleName = "Clipboard results, newest first",
        View = View.Details, FullRowSelect = true, HideSelection = false,
        MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        ShowItemToolTips = true, UseCompatibleStateImageBehavior = false,
    };
    private readonly Timer timer = new() { Interval = 250 };
    private readonly Button[] actions;
    private ClipboardTrial[] previous = [];
    private Step[] customPlan = [new(100_000, 0)];
    private bool attached, arranging, sizingColumns, rebuilding, exporting;
    private CancellationTokenSource checking;
    private string lastStatus, feedback;

    internal static void Open(IWin32Window owner)
    {
        if (current == null || current.IsDisposed)
        {
            current = new ClipboardTestForm();
            current.Show(owner);
            return;
        }
        if (current.WindowState == FormWindowState.Minimized) current.WindowState = FormWindowState.Normal;
        current.BringToFront();
        current.Activate();
    }

    private ClipboardTestForm()
    {
        Text = "Clipboard tests · Mouse Without Borders";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(960, 600);
        MinimumSize = new Size(730, 490);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        StandaloneBranding.Apply(this);
        outcome.AccessibleRole = AccessibleRole.StatusBar;
        outcome.BackColor = SystemColors.Window;
        outcome.ForeColor = stats.ForeColor = stages.ForeColor = SystemColors.WindowText;
        warning.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(130, 57, 18);
        if (!SystemInformation.HighContrast)
        {
            foreach (var primary in new[] { run, copy })
            {
                primary.FlatStyle = FlatStyle.Flat;
                primary.EnabledChanged += (_, _) =>
                {
                    primary.BackColor = primary.Enabled ? SystemColors.Highlight : SystemColors.Control;
                    primary.ForeColor = primary.Enabled ? SystemColors.HighlightText : SystemColors.GrayText;
                };
            }
        }
        copy.AccessibleDescription = "Copy a summary for pasting into chat (Ctrl+C). This replaces the clipboard.";
        resume.AccessibleDescription = "Resume from the starting PC while both tester windows stay open.";
        var saveNotice = new ToolStripLabel("Both save a CSV in Clipboard-tests beside the app.")
        {
            Name = "autoSaveNotice",
        };
        more.AccessibleDescription = "Test clipboard clearing and images in both directions. Endurance and Run all save a CSV in Clipboard-tests beside the app. Also offers Custom tests.";
        menu.Items.AddRange(new ToolStripItem[]
        {
            clearTiming, images, new ToolStripSeparator(), endurance, all, saveNotice, new ToolStripSeparator(), custom,
        });
        more.ContextMenuStrip = menu;
        actions = [run, quick, robust, more, cancel, resume, verify, clear, export, copy];
        foreach (string name in new[] { "Direction", "Pattern", "Size", "Packed bytes", "Route", "Compression", "Empty ms", "Ready ms", "Status" })
            history.Columns.Add(name);
        foreach (int index in new[] { 2, 3, 6, 7 }) history.Columns[index].TextAlign = HorizontalAlignment.Right;
        history.ClientSizeChanged += (_, _) => FitColumns();
        history.FontChanged += (_, _) => FitColumns();
        history.SelectedIndexChanged += (_, _) => { if (!rebuilding) ShowDetails(); };
        SuspendLayout();
        details.Controls.AddRange([selectedTest, stats, stages]);
        Controls.AddRange(actions);
        Controls.AddRange([warning, guide, peerLabel, counter, progress, outcome, history, details]);
        run.Enabled = cancel.Enabled = quick.Enabled = robust.Enabled = resume.Enabled = false;
        copy.Enabled = export.Enabled = clear.Enabled = false;
        clearTiming.Enabled = images.Enabled = endurance.Enabled = all.Enabled = false;
        ShowDetails();
        ResumeLayout(true);

        run.Click += (_, _) => Start(null);
        quick.Click += (_, _) => Start(ClipboardBattery.Plan());
        robust.Click += (_, _) => Start(ClipboardPlan.Robustness());
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        clearTiming.Click += (_, _) => Start(ClipboardPlan.ClearChecks());
        images.Click += (_, _) => Start(ClipboardPlan.ImageChecks());
        endurance.Click += (_, _) => Start(ClipboardPlan.Endurance());
        all.Click += (_, _) => Start(ClipboardPlan.Everything());
        resume.Click += (_, _) =>
        {
            if (ClipboardRun.Active || !ClipboardRun.CanResume || checking != null || exporting) return;
            feedback = null;
            ClipboardRun.Resume();
            RefreshState();
        };
        copy.Click += (_, _) => CopyResults();
        custom.Click += (_, _) =>
        {
            using var setup = new CustomDialog(customPlan, !string.IsNullOrEmpty(ClipboardRun.Partner));
            if (setup.ShowDialog(this) != DialogResult.OK) return;
            customPlan = setup.Selection();
            Start(customPlan);
        };
        verify.Click += async (_, _) => await VerifyAsync();
        cancel.Click += (_, _) => StopRun();
        clear.Click += (_, _) =>
        {
            ClipboardRun.Clear();
            RefreshState();
            Report("Test results cleared.");
        };
        export.Click += async (_, _) => await ExportAsync();
        timer.Tick += (_, _) =>
        {
            if (attached && !Disposing && !IsDisposed && Visible && WindowState != FormWindowState.Minimized)
                RefreshState();
        };
        Shown += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            if (!area.Contains(Bounds))
            {
                var size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Bounds = new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
            }
            ClipboardTrial.Open = true;
            ClipboardRun.Attach(this);
            attached = true;
            RefreshState();
            timer.Start();
        };
    }

    private void Start(Step[] plan)
    {
        if (ClipboardRun.Active || checking != null || exporting) return;
        if (string.IsNullOrEmpty(ClipboardRun.Partner))
        {
            Report("Open this test on one connected PC with clipboard sharing enabled.");
            return;
        }
        feedback = null;
        if (plan == null) ClipboardRun.Start();
        else ClipboardRun.Start(plan);
        RefreshState();
    }

    private void StopRun()
    {
        checking?.Cancel();
        if (ClipboardRun.Active) ClipboardRun.Cancel();
        RefreshState();
    }

    internal void RefreshState()
    {
        string peer = ClipboardRun.Partner;
        bool active = ClipboardRun.Active;
        string status = ClipboardRun.Status;
        if (active || lastStatus != status) feedback = null;
        lastStatus = status;
        string prompt = string.IsNullOrEmpty(peer)
            ? "Open this tester on both PCs using the same build. Connect one other PC and enable clipboard sharing."
            : "Robustness tests rapid copies, 1080p images and simulated failures. Start on one PC only.";
        string message = feedback ?? (string.IsNullOrWhiteSpace(status) ? prompt : status);
        bool idle = !active && checking == null && !exporting;
        bool ready = idle && !string.IsNullOrEmpty(peer);
        bool canResume = ready && ClipboardRun.CanResume;
        guide.Text = canResume
            ? "Keep both windows open to resume on PC A. Copy results (Ctrl+C) replaces the clipboard and uses normal sharing."
            : active && ClipboardRun.Progress > LiveRows
                ? $"Showing the newest {LiveRows:N0} results during the run. Keep both windows open to resume on PC A."
                : Instructions;
        // Keep long runs responsive. Restore the full selectable history once
        // stopped without allocating ten thousand entries on every idle tick.
        if (active) Display(ClipboardTrial.Recent(LiveRows));
        else if (previous.Length <= LiveRows ||
            !previous.AsSpan(0, LiveRows).SequenceEqual(ClipboardTrial.Recent(LiveRows)))
            Display(ClipboardTrial.Snapshot());
        ShowProgress(peer, message, ClipboardRun.Progress, ClipboardRun.Maximum);
        run.Enabled = quick.Enabled = robust.Enabled = ready;
        clearTiming.Enabled = images.Enabled = endurance.Enabled = all.Enabled = ready;
        resume.Enabled = canResume;
        cancel.Enabled = active || checking != null;
        verify.Enabled = more.Enabled = custom.Enabled = idle;
        copy.Enabled = clear.Enabled = idle && (previous.Length > 0 || !string.IsNullOrWhiteSpace(status));
        export.Enabled = idle && previous.Length > 0;
    }

    internal void ShowProgress(string peer, string status, int completed, int total)
    {
        string connection = string.IsNullOrEmpty(peer) ? "Waiting for the other PC" : $"Connected · {peer}";
        string count = total > 0 ? $"{completed:N0} of {total:N0} complete" : $"{previous.Length:N0} results";
        progress.Maximum = Math.Max(1, total);
        progress.Value = Math.Clamp(completed, 0, progress.Maximum);
        if (outcome.Text == status && peerLabel.Text == connection && counter.Text == count) return;
        peerLabel.Text = connection;
        counter.Text = count;
        outcome.Text = status;
        PerformLayout();
    }

    private void Report(string text)
    {
        feedback = text;
        outcome.Text = text;
        PerformLayout();
    }

    private static Button ActionButton(string name, string text) => new()
    {
        Name = name, Text = text, UseVisualStyleBackColor = true,
    };

    private static Label Caption(string name, string text, bool accent = false) => new()
    {
        Name = name, Text = text, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = accent && !SystemInformation.HighContrast ? Color.DarkGreen : SystemColors.ControlText,
    };

    private static int Measure(Control control) =>
        TextRenderer.MeasureText(control.Text.Replace("&", ""), control.Font).Width;

    private static int ParagraphHeight(Label label, int width)
    {
        const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        int height = TextRenderer.MeasureText(label.Text, label.Font, new Size(Math.Max(1, width - 4), int.MaxValue), flags).Height;
        return Math.Max(label.Font.Height, height) + 3;
    }

    // Geometry scales from the actual label and button fonts. A user can set
    // Windows text size independently of display DPI or the monitor resolution.
    protected override void OnLayout(LayoutEventArgs e)
    {
        if (arranging || Disposing || IsDisposed) return;
        arranging = true;
        try
        {
            base.OnLayout(e);
            if (actions != null && details.Parent == this) Arrange();
        }
        finally { arranging = false; }
    }

    private void Arrange()
    {
        int line = Font.Height, gap = Math.Max(5, line / 3), pad = 2 * gap;
        int width = ClientSize.Width - 2 * pad;
        if (width < 1) return;
        int buttonHeight = line + 3 * gap;
        int[] widths = actions.Select(b => Measure(b) + line + gap).ToArray();
        int sum = widths.Sum() + gap * (widths.Length - 1);
        int top = pad, left = pad;
        for (int i = 0; i < actions.Length; i++)
        {
            if ((sum > width && actions[i] == resume) || left + widths[i] > width + pad)
            {
                top += buttonHeight + gap;
                left = pad;
            }
            if (sum <= width && actions[i] == resume) left += width - sum;
            actions[i].SetBounds(left, top, widths[i], buttonHeight);
            left += widths[i] + gap;
        }
        top += buttonHeight + gap;
        foreach (var text in new[] { warning, guide })
        {
            text.SetBounds(pad, top, width, ParagraphHeight(text, width));
            top += text.Height;
        }
        top += gap;
        int rightWidth = Measure(counter) + gap;
        int peerWidth = Math.Min(Measure(peerLabel) + gap, width - rightWidth - 3 * line);
        int barHeight = Math.Max(ParagraphHeight(peerLabel, peerWidth), line + gap);
        peerLabel.SetBounds(pad, top, peerWidth, barHeight);
        counter.SetBounds(pad + width - rightWidth, top, rightWidth, barHeight);
        progress.SetBounds(peerLabel.Right + gap, top + gap / 2, counter.Left - peerLabel.Right - gap * 2, barHeight - gap);
        top += barHeight + gap;
        outcome.Padding = new Padding(gap, 0, gap, 0);
        outcome.SetBounds(pad, top, width, ParagraphHeight(outcome, width - 2 * gap) + 2 * gap);
        top = outcome.Bottom + gap;

        int textWidth = width - 2 * gap - SystemInformation.VerticalScrollBarWidth;
        int detailHeight = gap;
        foreach (var text in new[] { selectedTest, stats, stages })
        {
            int y = detailHeight + details.AutoScrollPosition.Y;
            text.SetBounds(gap, y, textWidth, ParagraphHeight(text, textWidth));
            detailHeight += text.Height + gap / 2;
        }
        int available = ClientSize.Height - top - pad - gap;
        int height = Math.Min(detailHeight + gap, Math.Max(line * 3, available - line * 7));
        history.SetBounds(pad, top, width, Math.Max(line * 2, available - height));
        details.SetBounds(pad, history.Bottom + gap, width, height);
        FitColumns();
    }

    private void FitColumns()
    {
        // Column changes can synchronously change the vertical scroll bar.
        if (sizingColumns || Disposing || IsDisposed || !history.IsHandleCreated ||
            history.ClientSize.Width <= 0 || history.Columns.Count != 9) return;
        sizingColumns = true;
        try
        {
            var font = history.Font;
            int available = history.ClientSize.Width - 3;
            int WidthFor(string value) => TextRenderer.MeasureText(value, font).Width + font.Height;
            string[] samples = ["A to B", "Random text", "32,000,000", "64,000,000", "Background", "Optimal", "99,999.9", "99,999.9", "See details"];
            var widths = samples.Select((s, i) => Math.Max(WidthFor(s), WidthFor(history.Columns[i].Text))).ToArray();
            widths[1] = Math.Max(widths[1], Patterns.Max(WidthFor));
            // Never sacrifice the right-hand status column. Less important
            // columns remain in the selection details even on a small monitor.
            foreach (int i in new[] { 5, 3, 6, 4, 2 })
            {
                if (widths.Sum() <= available) break;
                widths[i] = 0;
            }
            widths[^1] += Math.Max(0, available - widths.Sum());
            for (int i = 0; i < widths.Length; ++i)
                if (history.Columns[i].Width != widths[i]) history.Columns[i].Width = widths[i];
        }
        finally { sizingColumns = false; }
    }

    private static string PatternName(int index) =>
        (uint)index < (uint)Patterns.Length ? Patterns[index] : "Sample";

    private static string Time(double value) => value < 0 ? "—" : value.ToString("N1");

    private static string Status(ClipboardTrial t)
    {
        if (t.Validation == "Failed" || t.FailureCode > 0 && t.Milliseconds < 0) return "Failed";
        if (t.Pending) return "Running";
        if (t.Status.StartsWith("Received by ", StringComparison.Ordinal)) return "Received";
        if (t.Status.Length <= 8) return t.Status;
        return t.Milliseconds >= 0 ? "Complete" : "See details";
    }

    private static ListViewItem Row(ClipboardTrial t) => new(new[]
    {
        t.Direction, PatternName(t.Pattern), t.Characters.ToString("N0"),
        t.PackedBytes > 0 ? t.PackedBytes.ToString("N0") : "—", t.Route,
        t.Compression, Time(t.EmptyMs), Time(t.Milliseconds), Status(t),
    }) { Tag = t.Token, ToolTipText = t.Status };

    internal void Display(ClipboardTrial[] values)
    {
        if (previous.SequenceEqual(values)) return;
        var selected = history.SelectedItems.Count == 0 ? null : history.SelectedItems[0].Tag;
        var top = history.Items.Count == 0 ? null : history.TopItem;
        var anchor = top is { Index: > 0 } ? top : null;

        // Match from the oldest retained result. Rapid-copy tests remove
        // their temporary first row, which must not rebuild all older rows.
        int end = values.Length == 0 ? -1 : Array.FindLastIndex(previous, t => t.Token == values[^1].Token);
        int keep = 0;
        while (keep <= end && keep < values.Length && previous[end - keep].Token == values[values.Length - 1 - keep].Token)
            keep++;
        int removed = end + 1 - keep;
        int added = values.Length - keep;

        rebuilding = true;
        history.BeginUpdate();
        try
        {
            if (keep == 0)
            {
                history.Items.Clear();
                history.Items.AddRange(values.Select(Row).ToArray());
            }
            else
            {
                while (history.Items.Count > end + 1) history.Items.RemoveAt(history.Items.Count - 1);
                for (int i = 0; i < removed; ++i) history.Items.RemoveAt(0);
                for (int i = 0; i < keep; ++i)
                {
                    var value = values[i + added];
                    if (previous[removed + i] == value) continue;
                    var item = history.Items[i];
                    var update = Row(value);
                    for (int j = 0; j < update.SubItems.Count; j++)
                        if (item.SubItems[j].Text != update.SubItems[j].Text) item.SubItems[j].Text = update.SubItems[j].Text;
                    item.ToolTipText = value.Status;
                }
                for (int i = added - 1; i >= 0; i--) history.Items.Insert(0, Row(values[i]));
            }
            previous = values.ToArray();
        }
        finally { history.EndUpdate(); rebuilding = false; }
        if (selected != null && (history.SelectedItems.Count == 0 || !Equals(history.SelectedItems[0].Tag, selected)))
        {
            int index = Array.FindIndex(values, t => Equals(t.Token, selected));
            if (index >= 0) history.Items[index].Selected = true;
        }
        if (anchor?.ListView == history) history.TopItem = anchor;
        else if (history.Items.Count > 0 && history.TopItem?.Index > 0) history.TopItem = history.Items[0];
        ShowDetails();
    }

    private static string ClearStages(ClipboardTrial t)
    {
        string retries = t.ClearRetries < 0 ? "—" : t.ClearRetries.ToString();
        return $"\r\nClear request (ms)    Notify to queue {Time(t.NotifyToQueueMs)}    Queue wait {Time(t.ClearQueueMs)}    Round trip {Time(t.ClearRoundTripMs)}" +
            $"\r\nWithin round trip (ms)    UI dispatch {Time(t.ClearDispatchMs)}    Clear attempts {Time(t.ClearAttemptMs)}    Retries {retries}";
    }

    private void ShowDetails()
    {
        var trial = history.SelectedIndices.Count > 0
            ? previous.ElementAtOrDefault(history.SelectedIndices[0]) : previous.FirstOrDefault();
        if (trial == null)
        {
            selectedTest.Text = "Results appear here on both PCs";
            stats.Text = "Copy results (Ctrl+C) puts a short report on the clipboard. Export CSV saves full details.";
            stages.Text = "Empty and Ready measure how long the remote clipboard took to clear and refill, including confirmation.";
        }
        else if (trial.Pattern == 7)
        {
            selectedTest.Text = $"Simulation  ·  {trial.Direction}  ·  {trial.Phase}  ·  Repeat {trial.Repeat}  ·  {trial.Status}";
            stats.Text = $"{trial.Characters:N0} bytes read  ·  {Time(trial.SimulationMs)} ms";
            stages.Text = trial.Validation;
        }
        else
        {
            bool timing = trial.Phase is "Clear timing" or "Clear setup";
            var s = timing ? default : ClipboardBattery.Statistics(previous, trial);
            string step = trial.Row > 0 ? $"Step {trial.Row}" : $"#{trial.Token:X8}";
            string unit = trial.Pattern >= 3 ? "pixels" : "characters";
            string repeat = trial.Repeat > 0 ? $"  ·  Repeat {trial.Repeat}" : "";
            string validation = string.IsNullOrEmpty(trial.Validation) ? "" : $"  ·  {trial.Validation}";
            if (!string.IsNullOrEmpty(trial.Failure) && trial.Failure != trial.Status)
                validation += $"  ·  {trial.Failure}";
            string packed = trial.PackedBytes > 0 ? $"  ·  {trial.PackedBytes:N0} packed bytes" : "";
            string method = timing ? (trial.Details.Preflight >= 0 ? trial.CapturePath :
                trial.SplitCapture ? "Split" : "Combined") : trial.Mode;
            selectedTest.Text = $"{step}  ·  {trial.Phase}{repeat}  ·  {trial.Direction}  ·  {method}  ·  {trial.Status}{validation}";
            if (timing)
            {
                string before = trial.PriorCharacters < 0 ? "—" : trial.PriorCharacters.ToString("N0");
                stats.Text = $"Previous {before}  →  New {trial.Characters:N0} characters  ·  {trial.Route} / {trial.Compression}{packed}" +
                    $"\r\nNotify to empty {Time(trial.NotifyToEmptyMs)} ms  ·  Empty {Time(trial.EmptyMs)} ms  ·  Ready {Time(trial.Milliseconds)} ms";
            }
            else
                stats.Text = $"{PatternName(trial.Pattern)}  {trial.Characters:N0} {unit}  ·  {trial.Route} / {trial.Compression}{packed}  ·  Empty {Time(trial.EmptyMs)} ms  ·  Ready {Time(trial.Milliseconds)} ms";
            if (s.Count > 0)
                stats.Text += $"\r\nReady (ms)  ·  {s.Count} matching  ·  Min {s.Min:N1}    Max {s.Max:N1}    Average {s.Average:N1}    P95 {s.P95:N1}";
            stages.Text = $"From copy (ms)    Local write {Time(trial.LocalWriteMs)}    Notification {Time(trial.NotificationMs)}    Capture {Time(trial.CaptureMs)}" +
                (timing ? ClearStages(trial) : "") +
                $"\r\nSender (ms)    IPC {Time(trial.IpcMs)}    Compress {Time(trial.CompressMs)}    Connect {Time(trial.ConnectMs)}    Send {Time(trial.SendMs)}" +
                $"\r\nReceiver (ms)    Receive {Time(trial.ReceiveMs)}    Decode {Time(trial.DecodeMs)}    Write {Time(trial.WriteMs)}    Verify {Time(trial.VerifyMs)}";
            if (trial.ReplaceAfterMs >= 0)
                stages.Text += $"\r\nReplacement (ms)    Target {trial.ReplaceAfterMs}    Actual {Time(trial.ReplacementMs)}    {trial.ReplacedState}";
            if (trial.CaptureRetries > 0 || trial.WriteRetries > 0 || trial.VerifyRetries > 0)
                stages.Text += $"\r\nRetries    Capture {trial.CaptureRetries}    Write {trial.WriteRetries}    Verify {trial.VerifyRetries}";
            if (trial.GdiCount >= 0) stages.Text += $"\r\nSender GDI objects    {trial.GdiCount}";
            if (trial.MemoryMiB >= 0)
                stages.Text += $"\r\nSender working set    {trial.MemoryMiB:N0} MiB";
        }
        PerformLayout();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && (ClipboardRun.Active || checking != null))
        {
            StopRun();
            return true;
        }
        if (keyData == (Keys.Control | Keys.C))
        {
            CopyResults();
            return true;
        }
        if (keyData != (Keys.Control | Keys.V)) return base.ProcessCmdKey(ref msg, keyData);
        if (verify.Enabled) verify.PerformClick();
        return true;
    }

    private async Task VerifyAsync()
    {
        if (checking != null || ClipboardRun.Active) return;
        using var operation = new CancellationTokenSource();
        checking = operation;
        try
        {
            RefreshState();
            Report("Checking the clipboard…");
            string result;
            uint expected = Core.Clipboard.GetClipboardSequenceNumber();
            if (WindowsClipboard.ContainsFileDropList())
                result = "The clipboard contains files. Copy a test sample before verifying.";
            else if (ClipboardCaptureRecovery.Bitmap || WindowsClipboard.ContainsImage())
            {
                using var image = Core.Clipboard.ReadBitmap(expected, out _, Handle);
                result = image is Bitmap bitmap ? await Task.Run(() => CheckImage(bitmap))
                    : "No test image found.";
            }
            else
            {
                string text = WindowsClipboard.GetText(TextDataFormat.UnicodeText);
                result = await Task.Run(() => CheckText(text));
            }
            if (!IsDisposed && !Disposing) Report(operation.IsCancellationRequested ? "Verification canceled." : result);
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            if (!IsDisposed && !Disposing)
                Report(error is OutOfMemoryException ? "Insufficient memory. Try a smaller sample."
                    : "Could not read the clipboard. Close any app holding it and retry.");
        }
        finally
        {
            checking = null;
            if (!IsDisposed && !Disposing) RefreshState();
        }
    }

    private void CopyResults()
    {
        // A remote run can start or finish between the UI timer and this click.
        if (!attached || ClipboardRun.Active || checking != null || exporting) return;
        var rows = ClipboardTrial.Snapshot();
        string status = ClipboardRun.Status;
        if (rows.Length == 0 && string.IsNullOrWhiteSpace(status)) return;
        string message;
        try
        {
            string report = ClipboardReport.Format(rows, status, ClipboardRun.Progress, ClipboardRun.Maximum);
            Core.Clipboard.CopyUserText(report);
            message = "Summary copied. Paste into chat with Ctrl+V.";
        }
        catch (Exception ex) when (ex is ExternalException or System.Threading.ThreadStateException or ArgumentException or InvalidOperationException)
        {
            message = "Could not copy results. Check the clipboard and try again.";
        }
        if (!attached || ClipboardRun.Active || ClipboardRun.Status != status) return;
        lastStatus = status;
        Report(string.IsNullOrWhiteSpace(status) ? message : $"{message}  {status}");
    }

    private async Task ExportAsync()
    {
        if (exporting || checking != null || ClipboardRun.Active) return;
        var results = ClipboardTrial.Snapshot();
        if (results.Length == 0) return;
        string initialStatus = ClipboardRun.Status;
        bool StillCurrent() => attached && !Disposing && !IsDisposed && !ClipboardRun.Active &&
            initialStatus == ClipboardRun.Status && results.SequenceEqual(ClipboardTrial.Snapshot());
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv", DefaultExt = "csv",
            FileName = $"Clipboard-tests-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Title = "Export clipboard test results",
        };
        exporting = true;
        try
        {
            RefreshState();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string path = dialog.FileName;
            await Task.Run(() => File.WriteAllText(path, ClipboardBattery.Csv(results), new UTF8Encoding(true)));
            if (StillCurrent())
                Report($"Saved {results.Length} results to {Path.GetFileName(path)}.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (StillCurrent())
                Report("Could not save the results. Choose another location or close the file and retry.");
        }
        finally
        {
            exporting = false;
            if (attached && !Disposing && !IsDisposed) RefreshState();
        }
    }

    internal static string CheckImage(Bitmap image)
    {
        if (!ClipboardPicture.TrySample(image, out var sample)) return "No test image found.";
        if (!ClipboardPicture.Matches(image, sample)) return $"Test {sample.Token:X8} has changed pixels.";
        return $"Verified test {sample.Token:X8} · all {sample.Characters:N0} pixels match.";
    }

    internal static string CheckText(string text)
    {
        if (!ClipboardSample.TryParse(text, out var sample))
            return "No complete test sample found. Copy a sample first, then verify it here.";
        if (!string.Equals(text, sample.Generate(), StringComparison.Ordinal))
            return $"Test {sample.Token:X8} has the expected length, but the text has changed.";
        return $"Verified test {sample.Token:X8} · all {text.Length:N0} characters match.";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Detach();
        base.OnFormClosed(e);
    }

    private void Detach()
    {
        if (!attached) return;
        attached = false;
        timer.Stop();
        checking?.Cancel();
        ClipboardRun.Detach(this);
        ClipboardTrial.Open = false;
        if (ReferenceEquals(current, this)) current = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Detach();
            timer.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }

    // Custom options get a separate dialog so the common one-click test and
    // results remain usable at high DPI without squeezing seven fields across.
    internal sealed class CustomDialog : System.Windows.Forms.Form
    {
        private sealed record Preset(string Label, int Count, int Pattern)
        {
            public override string ToString() => Label;
        }

        private bool selecting, arranging;
        private readonly ComboBox preset = Choice("samplePreset", "Text preset");
        private readonly ComboBox pattern = Choice("samplePattern", "Pattern");
        private readonly ComboBox route = Choice("sampleRoute", "Route");
        private readonly ComboBox compression = Choice("sampleCompression", "Compression");
        private readonly NumericUpDown repeats = new()
        {
            Name = "sampleRepeats", AccessibleName = "Repeats", Minimum = 1, Maximum = 24, Value = 1,
        };
        private readonly NumericUpDown count = new()
        {
            Name = "sampleCharacters", AccessibleName = "Characters or pixels",
            Minimum = ClipboardSample.MinCharacters, Maximum = ClipboardSample.MaxCharacters,
            ThousandsSeparator = true, TextAlign = HorizontalAlignment.Right,
        };
        private readonly Button start = ActionButton("copySample", "Run &custom");
        private readonly Button close = ActionButton("closeCustom", "Cancel");
        private readonly Label message = Caption("customWarning",
            "Sends generated samples to the other PC and replaces both clipboards. Image sizes are fixed.");
        private readonly Control[] fields;
        private readonly Label[] labels;

        private static ComboBox Choice(string name, string label) => new()
        {
            Name = name, AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDownList,
        };

        internal CustomDialog(Step[] plan, bool ready)
        {
            Text = "Custom clipboard test";
            Font = SystemFonts.MessageBoxFont;
            ShowInTaskbar = MaximizeBox = MinimizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            StandaloneBranding.Apply(this);
            SuspendLayout();
            fields = [preset, pattern, count, route, compression, repeats];
            labels = fields.Select(f => Caption(f.Name + "Label", f.AccessibleName)).ToArray();
            Controls.AddRange(labels);
            Controls.AddRange(fields);
            Controls.AddRange([message, start, close]);
            start.DialogResult = DialogResult.OK;
            close.DialogResult = DialogResult.Cancel;
            start.Enabled = ready;
            if (!ready) message.Text = "Open the test on the other PC first. This test replaces both clipboards.";
            AcceptButton = start;
            CancelButton = close;
            route.Items.AddRange(ClipboardBattery.Routes);
            compression.Items.AddRange(ClipboardBattery.Compressions);
            route.SelectedIndex = compression.SelectedIndex = 0;
            pattern.Items.AddRange(Patterns.Take(5).ToArray());
            preset.Items.Add(new Preset("Custom", 0, 0));
            preset.Items.Add(new Preset("Log · 100K", 100_000, 0));
            foreach (var size in new[] { 128, 1_000, 4_000, 16_000, 32_000, 100_000, 500_000, 1_000_000,
                2_000_000, 4_000_000, 8_000_000 })
            {
                if (size > ClipboardSample.MaxCharacters) continue;
                string label = size >= 1_000_000 ? $"{size / 1_000_000}M" : size >= 1000 ? $"{size / 1000}K" : size.ToString();
                preset.Items.Add(new Preset($"Random · {label}", size, 1));
            }
            preset.SelectedIndexChanged += (_, _) =>
            {
                if (preset.SelectedItem is not Preset { Count: > 0 } item) return;
                selecting = true;
                try { pattern.SelectedIndex = item.Pattern; count.Value = item.Count; }
                finally { selecting = false; }
            };
            count.ValueChanged += (_, _) => { if (!selecting) preset.SelectedIndex = 0; };
            pattern.SelectedIndexChanged += (_, _) =>
            {
                if (!selecting) preset.SelectedIndex = 0;
                bool picture = pattern.SelectedIndex >= 3;
                count.Enabled = route.Enabled = compression.Enabled = !picture;
                if (picture)
                {
                    count.Value = ClipboardBattery.Picture(pattern.SelectedIndex).Characters;
                    route.SelectedIndex = 0;
                    if (!compression.Items.Contains("PNG")) compression.Items.Add("PNG");
                    compression.SelectedItem = "PNG";
                }
                else if (compression.Items.Contains("PNG"))
                {
                    compression.SelectedIndex = 0;
                    compression.Items.Remove("PNG");
                }
            };
            var initial = plan[0];
            preset.SelectedIndex = 0;
            pattern.SelectedIndex = initial.Pattern;
            count.Value = initial.Characters;
            route.SelectedItem = initial.Route;
            compression.SelectedItem = initial.Compression;
            repeats.Value = plan.Length;
            for (int i = 1; i < preset.Items.Count; i++)
                if (preset.Items[i] is Preset p && p.Pattern == initial.Pattern && p.Count == initial.Characters)
                    preset.SelectedIndex = i;
            ResumeLayout(true);
        }

        internal Step[] Selection()
        {
            var step = pattern.SelectedIndex >= 3 ? ClipboardBattery.Picture(pattern.SelectedIndex)
                : new Step((int)count.Value, pattern.SelectedIndex, route.Text, compression.Text);
            return Enumerable.Repeat(step, (int)repeats.Value).ToArray();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging || Disposing || IsDisposed) return;
            arranging = true;
            try
            {
                base.OnLayout(e);
                if (labels == null) return;
                int line = Font.Height, gap = Math.Max(6, line / 2), pad = 2 * gap;
                int labelWidth = labels.Max(Measure) + gap;
                int fieldWidth = Math.Max(14 * line, fields.OfType<ComboBox>().SelectMany(f => f.Items.Cast<object>())
                    .Select(o => TextRenderer.MeasureText(o.ToString(), Font).Width).DefaultIfEmpty().Max() + 3 * line);
                int width = labelWidth + fieldWidth;
                int y = pad;
                for (int i = 0; i < labels.Length; i++)
                {
                    var field = fields[i];
                    int height = Math.Max(field.PreferredSize.Height, line + gap);
                    labels[i].SetBounds(pad, y, labelWidth, height);
                    field.SetBounds(pad + labelWidth, y, fieldWidth, height);
                    y += Math.Max(height, field.Height) + gap;
                }
                message.SetBounds(pad, y, width, ParagraphHeight(message, width));
                int buttonHeight = line + 2 * gap;
                close.SetBounds(pad + width - Measure(close) - 2 * line, message.Bottom + pad, Measure(close) + 2 * line, buttonHeight);
                start.SetBounds(close.Left - gap - Measure(start) - 2 * line, close.Top, Measure(start) + 2 * line, buttonHeight);
                var size = new Size(width + pad * 2, close.Bottom + pad);
                if (ClientSize != size) ClientSize = size;
            }
            finally { arranging = false; }
        }
    }
}
