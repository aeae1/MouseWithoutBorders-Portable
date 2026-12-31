// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private void AddDragLabTab()
    {
        var tab = new TabPage { Name = "dragLabTab", Text = "Drag Lab", AccessibleName = "Drag Lab", Padding = Padding.Empty, BackColor = tabPageOther.BackColor };
        var page = new OptionSheet(this, "dragLab");
        tab.Controls.Add(page);
        tabControlSetting.TabPages.Add(tab);

        void Tip(Control control, string text)
        {
            control.AccessibleDescription = text;
            toolTip.SetToolTip(control, text);
        }

        Button ActionButton(string name, string text, string hint)
        {
            var button = page.Add(new Button { Name = name, Text = text, UseVisualStyleBackColor = true });
            Tip(button, hint);
            return button;
        }

        var title = page.Caption("Next drag from this PC", true);
        tab.TextChanged += (_, _) => title.Text = tab.Text == "Lab" ? "Drag Lab · This PC" : "Next drag from this PC";
        var scope = page.Caption("Until exit");
        scope.TextAlign = ContentAlignment.MiddleRight;
        var mode = page.Add(new ComboBox { Name = "dragMode", AccessibleName = "Drag test" });
        ListChoices(mode, "A · Original", "A · Original", "B · Generic preview", "C · Compact preview",
            "D · TCP pointer", "E · No preview");
        const string source = "Choose on the PC where the files live. Only new drags use these settings. They reset when MWB exits.";
        Tip(title, source);
        Tip(scope, source);
        Tip(mode, source + "\n\nDefault: A · Original.");
        var reset = ActionButton("resetDragTest", "Reset", "Restore A with zero extra data and no delay. Keep the results.");
        var explanation = page.Caption("");
        var extra = AddLoad("dragPayload", "Extra data", "KiB", DragLab.MaxKiB, 128,
            "Send up to 4 MiB of dummy data with preview details before the drop. File contents stay untouched.");
        var delay = AddLoad("dragDelay", "Delay", "ms", DragLab.MaxDelay, 50,
            "Hold back preview details for up to two seconds. The pointer and file transfer get no artificial delay.");
        var loadHint = page.Caption("");
        var guide = page.Caption("Run this build on both PCs. Drag across, keep moving, then right-click to cancel.");
        Tip(guide, "No drop is needed. Keep moving for at least two seconds on the other PC. Copy results from both PCs to compare.");

        (Label Label, TrackBar Slider, NumericUpDown Number, Label Unit) AddLoad(
            string name, string text, string unit, int max, int step, string tip)
        {
            var label = page.Caption(text);
            var slider = page.Add(new TrackBar
            {
                Name = name + "Slider", AccessibleName = text + " in " + unit,
                Maximum = max, TickStyle = TickStyle.None, LargeChange = step,
            });
            var number = page.Add(new NumericUpDown
            {
                Name = name, AccessibleName = slider.AccessibleName, Maximum = max,
                Increment = step, TextAlign = HorizontalAlignment.Right,
            });
            var suffix = page.Caption(unit);
            foreach (var control in new Control[] { label, slider, number, suffix })
                Tip(control, tip + "\nAvailable in A, D and E. Default: 0 " + unit + ".");
            slider.ValueChanged += (_, _) => number.Value = slider.Value;
            number.ValueChanged += (_, _) => slider.Value = (int)number.Value;
            return (label, slider, number, suffix);
        }

        bool loading = false;
        void ApplyTest()
        {
            if (loading || mode.SelectedIndex < 0) return;
            var test = (DragLabMode)mode.SelectedIndex;
            var options = new DragLabOptions(test, extra.Slider.Value, delay.Slider.Value);
            bool stress = options.RequestsDetails;
            foreach (var row in new[] { extra, delay })
                row.Label.Enabled = row.Slider.Enabled = row.Number.Enabled = row.Unit.Enabled = stress;
            explanation.Text = test switch
            {
                DragLabMode.Generic => "Show a generic icon without requesting file details.",
                DragLabMode.Compact => "Send a small preview over the existing connection.",
                DragLabMode.Tcp => "Use TCP for the pointer. Keep the normal preview.",
                DragLabMode.Invisible => "Hide the preview but still fetch file details.",
                _ => "Start at zero to test the normal preview and pointer.",
            };
            loadHint.Text = stress
                ? "Send dummy bytes before the drop or delay preview details."
                : "This test ignores extra data and delay. Use A, D or E to try them.";
            // Retain the slider positions when comparing B or C with a loaded A.
            DragLab.Options = stress ? options : new(test, 0, 0);
        }

        void LoadTest(DragLabOptions options)
        {
            loading = true;
            mode.SelectedIndex = (int)options.Mode;
            extra.Number.Value = options.PayloadKiB;
            delay.Number.Value = options.DelayMs;
            loading = false;
            ApplyTest();
        }
        mode.SelectedIndexChanged += (_, _) => ApplyTest();
        extra.Number.ValueChanged += (_, _) => ApplyTest();
        delay.Number.ValueChanged += (_, _) => ApplyTest();
        reset.Click += (_, _) => LoadTest(DragLabOptions.Default);
        LoadTest(DragLab.Options);

        var summary = page.Caption("Waiting for a drag", true);
        summary.Name = "dragSummary";
        var stats = new[]
        {
            Stat("Peak gap in first 2 s", "Longest gap between mouse events in the first two seconds. Pausing the mouse also counts."),
            Stat("Peak gap overall", "Longest interval between local mouse moves on the source or applied moves on the receiver."),
            Stat("Preview shown", "Time until the receiver first shows the preview."),
            Stat("Details ready", "Time until preview details are ready. Compare this with the first two seconds of movement."),
            Stat("Peak UI wait", "Longest recorded wait for the app to process a queued update."),
            Stat("UDP / TCP", "Pointer messages sent by the source or received on the other PC."),
        };
        var note = page.Caption("");
        note.AutoEllipsis = true;
        (Label Label, Label Value) Stat(string text, string hint)
        {
            var label = page.Caption(text);
            var value = page.Caption("—");
            value.TextAlign = ContentAlignment.MiddleRight;
            Tip(label, hint);
            Tip(value, hint);
            return (label, value);
        }

        var recent = page.Caption("Recent drags", true);
        var selected = ActionButton("copyDrag", "Copy selected", "Copy the selected drag’s detailed timings, byte counts and result.");
        var all = ActionButton("copyDrags", "Copy all", "Copy the last 32 drags on this PC, newest first. File names and paths are excluded.");
        var clear = ActionButton("clearDrags", "Clear", "Clear completed drags on this PC. An active drag stays in the list.");
        var history = page.Add(new ListView
        {
            Name = "dragHistory", AccessibleName = recent.Text, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        });
        foreach (string column in new[] { "Time", "This PC", "Test", "Extra", "Delay", "Peak gap", "Result" })
            history.Columns.Add(column);
        history.ColumnWidthChanging += (_, e) =>
        {
            e.Cancel = true;
            e.NewWidth = history.Columns[e.ColumnIndex].Width;
        };
        Tip(history, "Select a drag for details. Peak gap includes pauses. A dash means no sample. Copy results on both PCs and match the offer numbers.");

        DragLabRow[] rows = [];
        DragLabRow Selection() => history.SelectedItems.Count > 0
            ? history.SelectedItems[0].Tag as DragLabRow : rows.FirstOrDefault();
        static string Milliseconds(double value) => value < 0 ? "—" : $"{value:0.#} ms";
        static char Letter(DragLabRow row) => (char)('A' + (int)row.Options.Mode);
        static string Role(DragLabRow row) => row.Sending ? "Source" : "Receiver";
        void DisplaySelection()
        {
            var row = Selection();
            summary.Text = row == null ? "Waiting for a drag" : $"{Letter(row)}  ·  {Role(row)}  ·  {row.Time:HH:mm:ss}";
            stats[0].Value.Text = Milliseconds(row?.EarlyGapMs ?? -1);
            stats[1].Value.Text = Milliseconds(row?.GapMs ?? -1);
            stats[2].Value.Text = Milliseconds(row?.PreviewMs ?? -1);
            stats[3].Value.Text = Milliseconds(row?.MetadataMs ?? -1);
            stats[4].Value.Text = Milliseconds(row?.UiMs ?? -1);
            stats[5].Value.Text = row == null ? "—" : $"{row.Udp} / {row.Tcp}";
            note.Text = row == null ? "A dash means no sample." :
                string.IsNullOrEmpty(row.Note) ? $"Offer {row.Offer}  ·  {row.Result}" : row.Note;
            string hint = row == null ? "Keep moving to measure the gaps. Pauses count too." : $"Offer {row.Offer}  ·  {row.Result}\n{row.Note}".Trim();
            if (note.AccessibleDescription != hint) Tip(note, hint);
            selected.Enabled = all.Enabled = row != null;
            clear.Enabled = rows.Any(r => !r.Active);
        }

        bool filling = false;
        history.SelectedIndexChanged += (_, _) => { if (!filling) DisplaySelection(); };
        long feedbackUntil = 0;
        void RefreshResults()
        {
            if (Environment.TickCount64 >= feedbackUntil) recent.Text = "Recent drags";
            var next = DragLabMetrics.Rows();
            if (rows.SequenceEqual(next)) return;
            bool newDrag = next.Length > 0 && (rows.Length == 0 || rows[0].Time != next[0].Time ||
                rows[0].Offer != next[0].Offer || rows[0].Sending != next[0].Sending);
            // Suspend native drawing only for structural changes. Toggling
            // redraw for every timing update would repaint the whole list.
            bool bulk = newDrag || rows.Length != next.Length;
            filling = true;
            if (bulk) history.BeginUpdate();
            try
            {
                // Update cells in place so a live reading cannot steal focus or reset scrolling.
                while (history.Items.Count > next.Length) history.Items.RemoveAt(history.Items.Count - 1);
                for (int i = 0; i < next.Length; i++)
                {
                    var r = next[i];
                    if (i < rows.Length && r == rows[i]) continue;
                    string[] cells = [r.Time.ToString("HH:mm:ss"), Role(r), Letter(r).ToString(),
                        $"{r.Options.PayloadKiB} KiB", $"{r.Options.DelayMs} ms", Milliseconds(r.GapMs), r.Result];
                    if (i >= rows.Length) history.Items.Add(new ListViewItem(cells) { Tag = r });
                    else
                    {
                        var item = history.Items[i];
                        item.Tag = r;
                        for (int j = 0; j < cells.Length; j++)
                            if (item.SubItems[j].Text != cells[j]) item.SubItems[j].Text = cells[j];
                    }
                }
                rows = next;
            }
            finally
            {
                if (bulk) history.EndUpdate();
                filling = false;
            }
            if (newDrag || (rows.Length > 0 && history.SelectedItems.Count == 0))
            {
                history.Items[0].Selected = true;
                history.Items[0].EnsureVisible();
            }
            DisplaySelection();
        }

        void Copy(string text)
        {
            try
            {
                Core.Clipboard.CopyUserText(text);
                recent.Text = "Copied";
            }
            catch (Exception error) when (error is ExternalException or System.Threading.ThreadStateException or ArgumentException or InvalidOperationException)
            {
                recent.Text = "Clipboard busy";
            }
            feedbackUntil = Environment.TickCount64 + 3000;
        }
        selected.Click += (_, _) => { if (Selection() is { } row) Copy(row.Details); };
        all.Click += (_, _) => Copy(DragLabMetrics.Report());
        clear.Click += (_, _) => { DragLabMetrics.Clear(); feedbackUntil = 0; RefreshResults(); };
        DisplaySelection();
        var refresh = new System.Windows.Forms.Timer(components) { Interval = 400 };
        refresh.Tick += (_, _) => RefreshResults();
        page.VisibleChanged += (_, _) =>
        {
            if (Disposing || IsDisposed) return;
            refresh.Enabled = page.Visible;
            if (page.Visible) RefreshResults();
        };
        RegisterDisabledOptionTips(page);

        page.Arrange = () =>
        {
            int f = page.Font.Height, pad = f * 2 / 3, w = page.ClientSize.Width - pad * 2, h = page.ClientSize.Height - pad * 2;
            if (w < f * 18 || h < f * 12) return;
            int left = (w - pad * 2) / 2, x = pad + left + 2 * pad, right = w + pad;
            int line = Math.Max(mode.PreferredHeight + 2, f * 5 / 3);
            int y = pad, titleHeight = f * 4 / 3;
            title.SetBounds(pad, y, left - 5 * f, titleHeight);
            scope.SetBounds(pad + left - 5 * f, y, 5 * f, titleHeight);
            y += titleHeight;
            mode.SetBounds(pad, y + (line - mode.PreferredHeight) / 2, left - f * 4 - pad, mode.PreferredHeight);
            reset.SetBounds(pad + left - f * 4, y, f * 4, line);
            y += line;
            explanation.SetBounds(pad, y, left, f * 2 + pad);
            y = explanation.Bottom;
            foreach (var (label, slider, number, suffix) in new[] { extra, delay })
            {
                label.SetBounds(pad, y, f * 5, line);
                suffix.SetBounds(pad + left - f * 2, y, f * 2, line);
                number.SetBounds(suffix.Left - f * 5, y + (line - number.PreferredHeight) / 2, f * 9 / 2, number.PreferredHeight);
                slider.SetBounds(label.Right, y, number.Left - label.Right - pad / 2, line);
                y += line;
            }
            loadHint.SetBounds(pad, y, left, f * 2 + pad);
            int bottom = loadHint.Bottom;
            int rowHeight = (bottom - pad) / (stats.Length + 2);
            summary.SetBounds(x, pad, right - x, rowHeight);
            y = summary.Bottom;
            foreach (var (label, value) in stats)
            {
                label.SetBounds(x, y, (right - x) * 56 / 100, rowHeight);
                value.SetBounds(label.Right, y, right - label.Right, rowHeight);
                y += rowHeight;
            }
            note.SetBounds(x, y, right - x, bottom - y);
            guide.SetBounds(pad, bottom, w, f * 5 / 3);
            y = guide.Bottom + pad / 2;
            clear.SetBounds(right - f * 4, y, f * 4, line);
            all.SetBounds(clear.Left - pad - 5 * f, y, 5 * f, line);
            selected.SetBounds(all.Left - pad - 7 * f, y, 7 * f, line);
            recent.SetBounds(pad, y, selected.Left - pad, line);
            y += line + pad / 2;
            history.SetBounds(pad, y, w, Math.Max(f, h + pad - y));
            int columns = Math.Max(1, w - SystemInformation.VerticalScrollBarWidth - 6);
            int[] widths = [15, 14, 9, 14, 14, 15, 19];
            for (int i = 0; i < widths.Length; i++)
            {
                int width = columns * widths[i] / 100;
                if (history.Columns[i].Width != width) history.Columns[i].Width = width;
            }
        };
        page.PerformLayout();
    }
}
#endif
