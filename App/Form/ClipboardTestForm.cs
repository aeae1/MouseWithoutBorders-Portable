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
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;
using Timer = System.Windows.Forms.Timer;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders;

internal sealed class ClipboardTestForm : System.Windows.Forms.Form
{
    private static ClipboardTestForm current;
    private static readonly string[] Patterns = ClipboardBattery.Patterns;
    private CancellationTokenSource running;
    private bool rebuilding;
    private readonly ComboBox route = Choice("sampleRoute", "Route");
    private readonly ComboBox compression = Choice("sampleCompression", "Compression");
    private readonly NumericUpDown repeats = new()
    {
        Name = "sampleRepeats", AccessibleName = "Repeats", Dock = DockStyle.Fill, Minimum = 1, Maximum = 24, Value = 1,
    };
    private readonly Button run = ActionButton("runTests", "&Run tests");
    private readonly Button cancel = ActionButton("cancelTests", "Cancel");
    private readonly Button export = ActionButton("exportResults", "&Export CSV…");
    private readonly Button clear = ActionButton("clearResults", "Clear");
    private readonly Label peerLabel = Caption("", true);
    private readonly Label stats = Caption("");
    private readonly Label stages = Caption("");
    private readonly Label heading = Caption("Recent results · newest first", true);
    private readonly ProgressBar progress = new()
    {
        Name = "testProgress", AccessibleName = "Completed tests", Dock = DockStyle.Fill, Style = ProgressBarStyle.Continuous,
    };
    private sealed record Preset(string Label, int Count, int Pattern)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox preset = Choice("samplePreset", "Preset");
    private readonly ComboBox pattern = Choice("samplePattern", "Sample pattern");
    private readonly NumericUpDown count = new()
    {
        Name = "sampleCharacters", AccessibleName = "Characters or pixels", Dock = DockStyle.Fill,
        Minimum = ClipboardSample.MinCharacters, Maximum = ClipboardSample.MaxCharacters, ThousandsSeparator = true,
        TextAlign = HorizontalAlignment.Right,
    };
    private readonly Button copy = ActionButton("copySample", "Run &custom");
    private readonly Button verify = ActionButton("verifyPaste", "&Verify paste");
    private readonly Label outcome = Caption("Choose Run tests for the full comparison or Run custom for the settings above.");
    private readonly ListView history = new()
    {
        Name = "sampleHistory", AccessibleName = "Recent clipboard tests",
        View = View.Details, FullRowSelect = true, HideSelection = false,
        MultiSelect = false, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        ShowItemToolTips = true, UseCompatibleStateImageBehavior = false,
    };
    private readonly Timer timer = new() { Interval = 300 };
    private ClipboardTrial[] previous = [];
    private bool selecting;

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
        Text = "Clipboard test · Mouse Without Borders";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(900, 540);
        MinimumSize = new Size(800, 472);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        StandaloneBranding.Apply(this);

        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, Padding = new Padding(10),
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < page.RowCount; i++)
            page.RowStyles.Add(i switch
            {
                0 => new RowStyle(SizeType.Absolute, 36),
                2 => new RowStyle(SizeType.Absolute, 64),
                4 => new RowStyle(SizeType.Absolute, 29),
                5 => new RowStyle(SizeType.Percent, 100),
                _ => new RowStyle(SizeType.AutoSize),
            });
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = Padding.Empty,
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int width in new[] { 110, 78, 108, 70, 114 })
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        peerLabel.Name = "testPeer";
        peerLabel.AutoSize = false;
        peerLabel.AutoEllipsis = true;
        peerLabel.TextAlign = ContentAlignment.MiddleLeft;
        Control[] buttons = [peerLabel, run, cancel, verify, clear, export];
        for (int i = 0; i < buttons.Length; i++) actions.Controls.Add(buttons[i], i, 0);
        page.Controls.Add(actions, 0, 0);
        page.Controls.Add(Caption($"Tests replace both clipboards. The {ClipboardBattery.Plan().Length}-test suite clears earlier results. Copying something else on this PC stops the run."), 0, 1);

        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 2, Margin = new Padding(0, 3, 0, 4),
        };
        // Give each action one DPI-scaled row. A nested auto-sized table can
        // otherwise measure a fill button at unbounded height.
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (int width in new[] { 23, 20, 19, 20, 18 }) fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 65));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        string[] labels = ["Text preset", "Pattern", "Chars / px", "Route", "Compression", "Repeats"];
        for (int i = 0; i < labels.Length; i++) fields.Controls.Add(Caption(labels[i]), i, 0);
        Control[] inputs = [preset, pattern, count, route, compression, repeats, copy];
        for (int i = 0; i < inputs.Length; i++) fields.Controls.Add(inputs[i], i, 1);
        page.Controls.Add(fields, 0, 2);
        outcome.Name = "sampleResult";
        outcome.Padding = new Padding(7);
        outcome.BackColor = SystemColors.Window;
        outcome.ForeColor = SystemColors.WindowText;
        outcome.AccessibleRole = AccessibleRole.StatusBar;
        page.Controls.Add(outcome, 0, 3);
        var summary = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        heading.TextAlign = ContentAlignment.MiddleLeft;
        summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        progress.Margin = new Padding(3, 4, 3, 4);
        summary.Controls.Add(heading, 0, 0);
        summary.Controls.Add(progress, 1, 0);
        page.Controls.Add(summary, 0, 4);
        foreach (string label in new[] { "Test ID", "Pattern", "Chars / px", "Packed bytes", "Route", "Compression", "Empty ms", "Ready ms", "Status" })
            history.Columns.Add(label);
        foreach (int column in new[] { 2, 3, 6, 7 }) history.Columns[column].TextAlign = HorizontalAlignment.Right;
        history.ClientSizeChanged += (_, _) => FitColumns();
        history.FontChanged += (_, _) => FitColumns();
        history.SelectedIndexChanged += (_, _) => { if (!rebuilding) ShowDetails(); };
        page.Controls.Add(history, 0, 5);
        stats.Name = "testStatistics";
        stages.Name = "testStages";
        page.Controls.Add(stats, 0, 6);
        page.Controls.Add(stages, 0, 7);
        page.Controls.Add(Caption("Empty and Ready show when the other PC confirmed clearing and filling its clipboard. Send and receive overlap. Verify paste (Ctrl+V) checks the local sample."), 0, 8);
        Controls.Add(page);
        ShowDetails();
        run.Enabled = cancel.Enabled = copy.Enabled = export.Enabled = clear.Enabled = false;
        route.Items.AddRange(ClipboardBattery.Routes);
        compression.Items.AddRange(ClipboardBattery.Compressions);
        route.SelectedIndex = compression.SelectedIndex = 0;
        pattern.Items.AddRange(Patterns);
        preset.Items.Add(new Preset("Custom", 0, 0));
        preset.Items.Add(new Preset("Log · 100K", 100_000, 0));
        foreach (var size in new[] { 128, 1_000, 4_000, 16_000, 32_000, 100_000, 500_000, 1_000_000,
            2_000_000, 4_000_000, 8_000_000, 12_000_000, 16_000_000, 32_000_000 })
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
        preset.SelectedIndex = 1;
        run.Click += async (_, _) => await RunAsync(ClipboardBattery.Plan(), true);
        copy.Click += async (_, _) => await RunAsync(Enumerable.Repeat(
            new Step((int)count.Value, pattern.SelectedIndex, route.Text, compression.Text), (int)repeats.Value).ToArray(), false);
        verify.Click += async (_, _) => await VerifyAsync();
        cancel.Click += (_, _) => running?.Cancel();
        clear.Click += (_, _) =>
        {
            ClipboardTrial.Clear();
            progress.Value = 0;
            outcome.Text = "Test results cleared.";
            RefreshState();
        };
        export.Click += (_, _) => Export();
        timer.Tick += (_, _) => RefreshState();
        Shown += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            if (!area.Contains(Bounds))
            {
                var size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Bounds = new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
            }
            ClipboardTrial.Open = true;
            FitColumns();
            RefreshState();
            timer.Start();
        };
    }

    private void RefreshState()
    {
        string peer = ClipboardTrial.ReadyPeer;
        bool ready = !string.IsNullOrEmpty(peer);
        peerLabel.Text = ready ? $"Connected · {peer}" : "Waiting for a PC with clipboard sharing on";
        Display(ClipboardTrial.Snapshot());
        bool idle = running == null;
        run.Enabled = copy.Enabled = idle && ready;
        cancel.Enabled = !idle;
        verify.Enabled = preset.Enabled = pattern.Enabled = repeats.Enabled = idle;
        count.Enabled = route.Enabled = compression.Enabled = idle && pattern.SelectedIndex < 3;
        export.Enabled = clear.Enabled = idle && previous.Length > 0;
    }

    private static ComboBox Choice(string name, string label) => new()
    {
        Name = name, AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
    };

    private static Button ActionButton(string name, string text) => new()
    {
        Name = name, Text = text,
        Dock = DockStyle.Fill, UseVisualStyleBackColor = true,
    };

    private static Label Caption(string text, bool accent = false) => new()
    {
        Text = text, AutoSize = true, Dock = DockStyle.Fill, UseMnemonic = false, Margin = new Padding(3),
        ForeColor = accent && !SystemInformation.HighContrast ? Color.DarkGreen : SystemColors.ControlText,
    };

    private bool sizingColumns;
    private void FitColumns()
    {
        // Changing a width can synchronously show/hide a scrollbar and
        // trigger a nested resize while the other columns still have old widths.
        if (sizingColumns || !history.IsHandleCreated || history.ClientSize.Width <= 0) return;
        sizingColumns = true;
        try { SetColumnWidths(); }
        finally { sizingColumns = false; }
    }

    private void SetColumnWidths()
    {
        int available = history.ClientSize.Width;
        string[] samples = ["00000000", "Random text", "32,000,000", "64,000,000", "Background", "Optimal", "99,999.9", "99,999.9"];
        for (int i = 0; i < samples.Length; ++i)
        {
            var col = history.Columns[i];
            int width = Math.Max(TextRenderer.MeasureText(samples[i], history.Font).Width,
                TextRenderer.MeasureText(col.Text, history.Font).Width) + history.Font.Height;
            if (col.Width != width) col.Width = width;
            available -= width;
        }
        int last = Math.Max(7 * history.Font.Height, available - 2);
        if (history.Columns[8].Width != last) history.Columns[8].Width = last;
    }

    internal void Display(ClipboardTrial[] values)
    {
        if (previous.SequenceEqual(values)) return;
        var selected = history.SelectedItems.Count == 0 ? null : history.SelectedItems[0].Tag;
        var top = history.Items.Count == 0 ? null : history.TopItem;
        var anchor = top is { Index: > 0 } ? top.Tag : null;
        rebuilding = true;
        history.BeginUpdate();
        try
        {
            history.Items.Clear();
            foreach (var item in values.Take(24))
            {
                var row = new ListViewItem(new[]
                {
                    item.Token.ToString("X8"), Patterns[item.Pattern], item.Characters.ToString("N0"),
                    item.PackedBytes > 0 ? item.PackedBytes.ToString("N0") : "—", item.Route,
                    item.Compression, Time(item.EmptyMs), Time(item.Milliseconds), item.Status,
                }) { Tag = item.Token, ToolTipText = item.Status };
                history.Items.Add(row);
            }
            previous = values;
        }
        finally { history.EndUpdate(); rebuilding = false; }
        if (selected != null && history.Items.Cast<ListViewItem>().FirstOrDefault(r => Equals(r.Tag, selected)) is { } keep)
        {
            keep.Selected = true;
            keep.Focused = true;
        }
        if (anchor != null && history.Items.Cast<ListViewItem>().FirstOrDefault(r => Equals(r.Tag, anchor)) is { } saved)
            history.TopItem = saved;
        ShowDetails();
    }

    private static string Time(double value) => value < 0 ? "—" : value.ToString("N1");

    private void ShowDetails()
    {
        var trial = history.SelectedItems.Count > 0
            ? previous.FirstOrDefault(t => Equals(t.Token, history.SelectedItems[0].Tag))
            : previous.FirstOrDefault();
        if (trial == null)
        {
            stats.Text = "Select a result to see its timing and repeat statistics.";
            stages.Text = "No samples yet.";
            return;
        }
        var s = ClipboardBattery.Statistics(previous, trial);
        stats.Text = $"Test {trial.Token:X8}  ·  " + (s.Count == 0 ? trial.Status :
            $"{s.Count} matching results  ·  Ready (ms)    Min {s.Min:N1}    Max {s.Max:N1}    Average {s.Average:N1}    P95 {s.P95:N1}");
        stages.Text = $"Sender (ms)    Capture {Time(trial.CaptureMs)}    IPC {Time(trial.IpcMs)}    Compress {Time(trial.CompressMs)}    Connect {Time(trial.ConnectMs)}    Send {Time(trial.SendMs)}" +
            $"\r\nReceiver (ms)    Receive {Time(trial.ReceiveMs)}    Decode {Time(trial.DecodeMs)}    Write {Time(trial.WriteMs)}";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && running != null)
        {
            running.Cancel();
            return true;
        }
        if (keyData != (Keys.Control | Keys.V)) return base.ProcessCmdKey(ref msg, keyData);
        if (verify.Enabled) verify.PerformClick();
        return true;
    }

    private async Task RunAsync(Step[] plan, bool fullSuite)
    {
        string peer = ClipboardTrial.ReadyPeer;
        uint sequence = SharedClipboard.GetClipboardSequenceNumber();
        if (running != null || string.IsNullOrEmpty(peer)) return;
        if (sequence == 0)
        {
            outcome.Text = "Windows could not identify the current clipboard. Try again.";
            return;
        }

        using var operation = new CancellationTokenSource();
        var stop = operation.Token;
        running = operation;
        int active = 0;
        double start = ProbeHistory.Clock;
        try
        {
            if (fullSuite) ClipboardTrial.Clear();
            RefreshState();
            progress.Value = 0;
            progress.Maximum = plan.Length;
            for (int i = 0; i < plan.Length; i++)
            {
                var step = plan[i];
                var sample = new ClipboardSample(Random.Shared.Next(1, int.MaxValue), step.Characters, step.Pattern);
                string unit = step.Pattern >= 3 ? "pixels" : "characters";
                string label = $"{i + 1} of {plan.Length}  ·  {Patterns[step.Pattern]}  ·  {step.Characters:N0} {unit}  ·  {step.Route} / {step.Compression}";
                outcome.Text = $"{label}  ·  Generating…";
                if (step.Pattern >= 3)
                {
                    using var image = await Task.Run(() => ClipboardPicture.Generate(sample), stop);
                    stop.ThrowIfCancellationRequested();
                    if (!CanContinue(peer, sequence)) return;
                    active = sample.Token;
                    sequence = SharedClipboard.CopyTestImage(image, sample, sequence, peer);
                }
                else
                {
                    string text = await Task.Run(sample.Generate, stop);
                    stop.ThrowIfCancellationRequested();
                    if (!CanContinue(peer, sequence)) return;
                    active = sample.Token;
                    sequence = SharedClipboard.CopyTestText(text, sample, sequence, peer, step.Route, step.Compression);
                }
                if (sequence == 0)
                {
                    outcome.Text = "Stopped. The clipboard or connection changed before the copy.";
                    return;
                }

                // Only the remote ready receipt permits another write. The empty
                // receipt measures progress and does not mean a paste is safe.
                outcome.Text = $"{label}  ·  Waiting for {peer}…";
                double nextUpdate = 0;
                while (true)
                {
                    stop.ThrowIfCancellationRequested();
                    if (!CanContinue(peer, sequence)) return;
                    var trial = ClipboardTrial.Snapshot().FirstOrDefault(t => t.Token == sample.Token);
                    if (trial == null || !trial.Pending)
                    {
                        active = 0;
                        if (trial == null || trial.Milliseconds < 0)
                        {
                            outcome.Text = $"Stopped at test {i + 1}. {trial?.Status ?? "Result unavailable"}.";
                            return;
                        }
                        break;
                    }
                    double now = ProbeHistory.Clock;
                    if (now >= nextUpdate)
                    {
                        heading.Text = $"Test {i + 1} of {plan.Length}  ·  {trial.Status}  ·  {(now - start) / 1000:N1} s elapsed";
                        nextUpdate = now + 250;
                    }
                    await Task.Delay(40, stop);
                }
                progress.Value = i + 1;
                Display(ClipboardTrial.Snapshot());
            }
            outcome.Text = $"{plan.Length} of {plan.Length} confirmed by {peer} in {(ProbeHistory.Clock - start) / 1000:N1} s. Select a result for details.";
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && !Disposing) outcome.Text = $"Canceled after {progress.Value} of {plan.Length} tests.";
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or ArgumentException or OutOfMemoryException or IOException)
        {
            if (!IsDisposed && !Disposing)
                outcome.Text = error is OutOfMemoryException ? "Insufficient memory. Try a smaller sample."
                    : "Test stopped. Check the connection and close any app holding the clipboard, then retry.";
        }
        finally
        {
            if (active != 0) ClipboardTrial.Cancel(active);
            running = null;
            if (!IsDisposed && !Disposing)
            {
                heading.Text = "Recent results · newest first";
                RefreshState();
            }
        }
    }

    private bool CanContinue(string peer, uint sequence)
    {
        if (SharedClipboard.GetClipboardSequenceNumber() != sequence)
            outcome.Text = "Stopped because the clipboard changed. Your newer copy was left in place.";
        else if (ClipboardTrial.ReadyPeer != peer)
            outcome.Text = "Stopped because the receiving PC is no longer ready.";
        else return true;
        return false;
    }

    private async Task VerifyAsync()
    {
        if (running != null) return;
        using var operation = new CancellationTokenSource();
        running = operation;
        try
        {
            RefreshState();
            outcome.Text = "Checking the clipboard…";
            string result;
            if (WindowsClipboard.ContainsFileDropList())
                result = "The clipboard contains files. Copy a test sample before verifying.";
            else if (WindowsClipboard.ContainsImage())
            {
                using var image = WindowsClipboard.GetImage();
                result = image is Bitmap bitmap ? await Task.Run(() => CheckImage(bitmap))
                    : "No test image found.";
            }
            else
            {
                string text = WindowsClipboard.GetText(TextDataFormat.UnicodeText);
                result = await Task.Run(() => CheckText(text));
            }
            if (!IsDisposed && !Disposing) outcome.Text = operation.IsCancellationRequested ? "Verification canceled." : result;
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            if (!IsDisposed && !Disposing)
                outcome.Text = error is OutOfMemoryException ? "Insufficient memory. Try a smaller sample."
                    : "Could not read the clipboard. Close any app holding it and retry.";
        }
        finally
        {
            running = null;
            if (!IsDisposed && !Disposing) RefreshState();
        }
    }

    private void Export()
    {
        var results = previous;
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv", DefaultExt = "csv",
            FileName = $"Clipboard-tests-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Title = "Export clipboard test results",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dialog.FileName, ClipboardBattery.Csv(results), new UTF8Encoding(true));
            outcome.Text = $"Saved {results.Length} results to {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            outcome.Text = "Could not save the results. Choose another location or close the file and retry.";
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            running?.Cancel();
            timer.Dispose();
            if (ReferenceEquals(current, this)) { current = null; ClipboardTrial.Open = false; }
        }
        base.Dispose(disposing);
    }
}
