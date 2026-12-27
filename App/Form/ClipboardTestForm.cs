// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using Timer = System.Windows.Forms.Timer;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders;

internal sealed class ClipboardTestForm : System.Windows.Forms.Form
{
    private static ClipboardTestForm current;
    private static readonly string[] Patterns = ["Log lines", "Random text", "Repeating"];
    private sealed record Preset(string Label, int Count, int Pattern)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox preset = Choice("samplePreset", "Preset");
    private readonly ComboBox pattern = Choice("samplePattern", "Text pattern");
    private readonly NumericUpDown count = new()
    {
        Name = "sampleCharacters", AccessibleName = "Characters", Dock = DockStyle.Fill,
        Minimum = ClipboardSample.MinCharacters, Maximum = ClipboardSample.MaxCharacters, ThousandsSeparator = true,
        TextAlign = HorizontalAlignment.Right,
    };
    private readonly Button copy = ActionButton("copySample", "&Copy sample");
    private readonly Button verify = ActionButton("verifyPaste", "&Verify paste");
    private readonly Label outcome = Caption("On the receiving PC, choose Verify paste or press Ctrl+V to check every character.");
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
        ClientSize = new Size(810, 460);
        MinimumSize = new Size(740, 420);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        StandaloneBranding.Apply(this);

        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12),
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < page.RowCount; i++)
            page.RowStyles.Add(i switch
            {
                2 => new RowStyle(SizeType.Absolute, 68),
                5 => new RowStyle(SizeType.Percent, 100),
                _ => new RowStyle(SizeType.AutoSize),
            });
        page.Controls.Add(Caption("Send a text sample", true), 0, 0);
        page.Controls.Add(Caption("Open this window on both PCs. Copy sample replaces your clipboard. With sharing on, connected PCs get the sample."), 0, 1);

        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, Margin = new Padding(0, 7, 0, 4),
        };
        // A second auto-sized table can measure a fill button at unbounded
        // height. Reserve one DPI-scaled control row and give history the rest.
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (int width in new[] { 38, 32, 30 }) fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        fields.Controls.Add(Caption("Preset"), 0, 0);
        fields.Controls.Add(Caption("Text pattern"), 1, 0);
        fields.Controls.Add(Caption("Characters"), 2, 0);
        fields.Controls.Add(preset, 0, 1);
        fields.Controls.Add(pattern, 1, 1);
        fields.Controls.Add(count, 2, 1);
        fields.Controls.Add(copy, 3, 1);
        fields.Controls.Add(verify, 4, 1);
        page.Controls.Add(fields, 0, 2);
        outcome.Name = "sampleResult";
        outcome.Padding = new Padding(8);
        outcome.BackColor = SystemColors.Window;
        outcome.ForeColor = SystemColors.WindowText;
        outcome.AccessibleRole = AccessibleRole.StatusBar;
        page.Controls.Add(outcome, 0, 3);
        var heading = Caption("Recent tests · newest first", true);
        heading.Margin = new Padding(3, 12, 3, 3);
        page.Controls.Add(heading, 0, 4);
        foreach (string label in new[] { "Test ID", "Pattern", "Characters", "Packed bytes", "Route", "Time (ms)", "Status" })
            history.Columns.Add(label);
        foreach (int column in new[] { 2, 3, 5 }) history.Columns[column].TextAlign = HorizontalAlignment.Right;
        history.ClientSizeChanged += (_, _) => FitColumns();
        history.FontChanged += (_, _) => FitColumns();
        page.Controls.Add(history, 0, 5);
        page.Controls.Add(Caption("Packed bytes show the compressed size. Time runs from copy to confirmation of the remote clipboard write. For “On switch”, move the pointer to the other PC. Your wait before switching counts toward the time."), 0, 6);
        Controls.Add(page);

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
        pattern.SelectedIndexChanged += (_, _) => { if (!selecting) preset.SelectedIndex = 0; };
        preset.SelectedIndex = 1;
        copy.Click += async (_, _) => await RunAsync(true);
        verify.Click += async (_, _) => await RunAsync(false);
        timer.Tick += (_, _) => Display(ClipboardTrial.Snapshot());
        Shown += (_, _) =>
        {
            ClipboardTrial.Open = true;
            FitColumns();
            Display(ClipboardTrial.Snapshot());
            timer.Start();
        };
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

    private void FitColumns()
    {
        if (!history.IsHandleCreated || history.ClientSize.Width <= 0) return;
        int available = history.ClientSize.Width;
        string[] samples = ["00000000", "Random text", "32,000,000", "64,000,000", "Background", "99,999.9"];
        for (int i = 0; i < samples.Length; ++i)
        {
            var col = history.Columns[i];
            int width = Math.Max(TextRenderer.MeasureText(samples[i], history.Font).Width,
                TextRenderer.MeasureText(col.Text, history.Font).Width) + history.Font.Height;
            if (col.Width != width) col.Width = width;
            available -= width;
        }
        int last = Math.Max(7 * history.Font.Height, available - 2);
        if (history.Columns[6].Width != last) history.Columns[6].Width = last;
    }

    internal void Display(ClipboardTrial[] values)
    {
        if (previous.SequenceEqual(values)) return;
        var selected = history.SelectedItems.Count == 0 ? null : history.SelectedItems[0].Tag;
        var top = history.Items.Count == 0 ? null : history.TopItem;
        var anchor = top is { Index: > 0 } ? top.Tag : null;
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
                    item.Milliseconds >= 0 ? item.Milliseconds.ToString("N1") : "—", item.Status,
                }) { Tag = item.Token, ToolTipText = item.Status };
                history.Items.Add(row);
            }
            previous = values;
        }
        finally { history.EndUpdate(); }
        if (selected != null && history.Items.Cast<ListViewItem>().FirstOrDefault(r => Equals(r.Tag, selected)) is { } keep)
        {
            keep.Selected = true;
            keep.Focused = true;
        }
        if (anchor != null && history.Items.Cast<ListViewItem>().FirstOrDefault(r => Equals(r.Tag, anchor)) is { } saved)
            history.TopItem = saved;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.V)) return base.ProcessCmdKey(ref msg, keyData);
        if (verify.Enabled) verify.PerformClick();
        return true;
    }

    private async Task RunAsync(bool sending)
    {
        if (!copy.Enabled) return;
        copy.Enabled = verify.Enabled = preset.Enabled = count.Enabled = pattern.Enabled = false;
        try
        {
            if (sending)
            {
                var sample = new ClipboardSample(Random.Shared.Next(1, int.MaxValue), (int)count.Value, pattern.SelectedIndex);
                outcome.Text = $"Generating {sample.Characters:N0} characters…";
                string text = await Task.Run(() => sample.Generate());
                if (IsDisposed || Disposing) return;
                Core.Clipboard.CopyTestText(text, sample);
                outcome.Text = $"Copied test {sample.Token:X8} · {sample.Characters:N0} characters. Check this ID on the receiving PC.";
            }
            else
            {
                outcome.Text = "Checking the clipboard…";
                string text = WindowsClipboard.GetText(TextDataFormat.UnicodeText);
                string result = await Task.Run(() => CheckText(text));
                if (IsDisposed || Disposing) return;
                outcome.Text = result;
            }
            Display(ClipboardTrial.Snapshot());
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            if (!IsDisposed && !Disposing)
                outcome.Text = error is OutOfMemoryException ? "Insufficient memory. Try a smaller sample."
                    : sending ? "Could not copy the sample. Close any app holding the clipboard and retry."
                    : "Could not read the clipboard. Close any app holding it and retry.";
        }
        finally
        {
            if (!IsDisposed && !Disposing)
                copy.Enabled = verify.Enabled = preset.Enabled = count.Enabled = pattern.Enabled = true;
        }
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
            timer.Dispose();
            if (ReferenceEquals(current, this)) { current = null; ClipboardTrial.Open = false; }
        }
        base.Dispose(disposing);
    }
}
