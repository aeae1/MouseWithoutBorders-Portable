// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private void AddEdgeLabTab()
    {
        var tab = new TabPage { Name = "edgeLabTab", Text = "Edge Lab", BackColor = tabPageOther.BackColor };
        tab.Controls.Add(new EdgeLabView(toolTip) { Dock = DockStyle.Fill });
        tabControlSetting.TabPages.Add(tab);
    }

    // Keep experimental tuning out of the user's portable preferences. The page
    // can be destroyed and recreated while a different PC owns the pointer.
    private sealed class EdgeLabView : Panel
    {
        private static Color Jade => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(14, 96, 78);
        private static Color Faint => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(80, 93, 90);
        private static Color Pale => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(227, 241, 236);
        private readonly ToolTip tips;
        private readonly Timer clock = new() { Interval = 85 };
        private readonly Label title, help, recent, foot;
        private readonly ComboBox mode;
        private readonly Button defaults, clear, copy, older, newer, effects;
        private EdgeEffectsWindow studio;
        private readonly CheckBox freeze;
        private readonly TrackBar[] sliders = new TrackBar[3];
        private readonly NumericUpDown[] numbers = new NumericUpDown[3];
        private readonly Label[] captions = new Label[3], units = new Label[3];
        private readonly LabCanvas meter, history;
        private bool updating, arranging;
        private EdgeReading[] rows = [];
        private int offset;
        private const int PageSize = 4;
        private long restoreNote;
        private Font heading;

        private sealed class LabCanvas : Panel
        {
            internal LabCanvas()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                AccessibleRole = AccessibleRole.StaticText;
            }
        }

        internal EdgeLabView(ToolTip tips)
        {
            this.tips = tips;
            Name = "edgeLabView";
            DoubleBuffered = true;
            ResizeRedraw = true;
            SuspendLayout();
            title = Caption("Test preset", true);
            effects = ActionButton("edgeEffects", "Edge effects…",
                "Preview twelve effects and choose how far from the edge the glow begins. Changes last until you exit MWB.", OpenStudio);
            mode = Add(new ComboBox { Name = "edgeMode", DropDownStyle = ComboBoxStyle.DropDownList,
                AccessibleName = "Edge resistance preset", MaxDropDownItems = EdgeLab.PresetNames.Length });
            mode.Items.AddRange(EdgeLab.PresetNames);
            Tip(mode, "Light (default) takes 700 px of outward travel, Medium 1,300 px and Strong 2,000 px. Changes also apply in Options until you exit MWB.");
            defaults = ActionButton("edgeDefaults", "Reset", "Restore this preset’s starting values. Other presets keep their settings.",
                () =>
                {
                    EdgeLab.EditPreset(EdgeProfile.Default(EdgeLab.Current.Mode));
                    RefreshPreset();
                });
            help = Caption("");
            help.Name = "edgeExplanation";
            help.ForeColor = Faint;
            string[] ids = ["edgeDistance", "edgeDuration", "edgeResetTime"];
            for (int i = 0; i < 3; i++)
            {
                int slot = i;
                captions[i] = Caption("");
                sliders[i] = Add(new TrackBar { Name = ids[i], TickStyle = TickStyle.None, AutoSize = false,
                    BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 247, 245) });
                numbers[i] = Add(new NumericUpDown { Name = ids[i] + "Value", TextAlign = HorizontalAlignment.Right });
                units[i] = Caption(i == 0 ? "px" : "ms");
                sliders[i].ValueChanged += (_, _) => Tune(slot, FromSlider(slot, sliders[slot].Value));
                numbers[i].ValueChanged += (_, _) => Tune(slot, (int)numbers[slot].Value);
            }

            meter = Add(new LabCanvas { Name = "edgeMeter", AccessibleName = "Edge pressure", BackColor = Pale });
            meter.Paint += (_, e) => DrawMeter(e.Graphics);
            Tip(meter, "Shows the latest eligible contact. Travel counts outward movement after contact. Reports counts input samples. A pass means the resistance check allowed a handoff. It does not confirm a connection.");

            recent = Caption("Recent attempts", true);
            freeze = Add(new CheckBox { Name = "edgeFreeze", Text = "Freeze", UseVisualStyleBackColor = true });
            Tip(freeze, "Pause this display to inspect or copy results. New attempts are still measured. Default is off.");
            freeze.CheckedChanged += (_, _) => { offset = 0; RefreshResults(true); };
            newer = ActionButton("edgeNewer", "‹", "Show newer attempts.", () => Page(-1));
            older = ActionButton("edgeOlder", "›", "Show older attempts. Browsing freezes the display.", () => Page(1));
            clear = ActionButton("edgeClear", "Clear", "Clear the in-memory results and resume the display. Your preset stays selected.", () =>
            {
                EdgeLab.Clear();
                offset = 0;
                freeze.Checked = false;
                restoreNote = 0;
                RefreshResults(true);
            });
            copy = ActionButton("edgeCopy", "Copy results", "Copy the current preset and all captured rows as plain text. Includes no PC names or keys. Clipboard sharing may send the text to your paired PCs.", CopyResults);
            history = Add(new LabCanvas { Name = "edgeHistory", AccessibleName = "Recent edge attempts" });
            history.Paint += (_, e) => DrawHistory(e.Graphics);
            Tip(history, "Newest first. Local is movement on this PC. Remote is the virtual pointer controlled from here. Relative is movement received here from the other PC. Copy results for the exact settings on each attempt.");
            foot = Caption("");
            foot.Name = "edgeNote";
            foot.ForeColor = Faint;
            mode.SelectedIndexChanged += (_, _) =>
            {
                if (updating || mode.SelectedIndex < 0) return;
                EdgeLab.SelectPreset(mode.SelectedIndex);
                RefreshPreset();
            };
            clock.Tick += (_, _) => RefreshResults(false);
            VisibleChanged += (_, _) =>
            {
                clock.Enabled = Visible;
                if (Visible) RefreshPreset();
            };
            Sync();
            RefreshResults(true);
            ResumeLayout(true);
        }

        private void OpenStudio()
        {
            if (studio == null || studio.IsDisposed)
            {
                studio = new EdgeEffectsWindow();
                studio.Show(FindForm());
            }
            else
            {
                if (studio.WindowState == FormWindowState.Minimized) studio.WindowState = FormWindowState.Normal;
                studio.Activate();
            }
        }

        private T Add<T>(T control) where T : Control
        {
            control.AutoSize = false;
            control.TabIndex = Controls.Count;
            Controls.Add(control);
            return control;
        }

        private Label Caption(string text, bool bold = false)
        {
            var c = Add(new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true });
            if (bold) c.ForeColor = Jade;
            return c;
        }

        private void Tip(Control c, string text)
        {
            tips.SetToolTip(c, text);
            c.AccessibleDescription = text;
        }

        private Button ActionButton(string name, string text, string explanation, Action click)
        {
            var c = Add(new Button { Name = name, Text = text, UseVisualStyleBackColor = true });
            c.Click += (_, _) => click();
            Tip(c, explanation);
            return c;
        }

        private void RefreshPreset()
        {
            restoreNote = 0;
            Sync();
            RefreshResults(true);
        }

        // Give the original 1–400 px range about half of the track. Above
        // 400 px each slider step adds 10 px. The number box stays exact.
        private const int FineDistance = 400;
        private const int MaxDistance = 4000;
        private static int FromSlider(int slot, int position) =>
            slot == 0 && position > FineDistance ? FineDistance + (position - FineDistance) * 10 : position;
        private static int ToSlider(int slot, int value) =>
            slot == 0 && value > FineDistance ? FineDistance + (value - FineDistance) / 10 : value;

        private void Tune(int i, int value)
        {
            if (updating || !sliders[i].Enabled) return;
            var p = EdgeLab.Current;
            var next = i switch
            {
                0 => p with { Pixels = value },
                1 => p with { DurationMs = value },
                _ => p with { ResetMs = value },
            };
            if (p == next) return;
            updating = true;
            try
            {
                sliders[i].Value = ToSlider(i, value);
                numbers[i].Value = value;
                EdgeLab.EditPreset(next);
            }
            finally { updating = false; }
            restoreNote = 0;
            RefreshResults(true);
        }

        private void Sync()
        {
            if (updating) return;
            updating = true;
            try
            {
                var p = EdgeLab.Current;
                var start = EdgeProfile.Default(p.Mode);
                mode.SelectedIndex = EdgeLab.SelectedPreset;
                help.Text = "Push past the edge to switch PCs. Strong takes more travel than Medium or Light.";
                Tip(help, help.Text);
                Row(0, "Distance", 1, MaxDistance, p.Pixels, start.Pixels,
                    "Outward travel after contact, from 1 to 4,000 px. Above 400 px the slider moves in 10 px steps. Type a number for exact control.");
                Row(1, "Min. push", 10, 1200, p.DurationMs, start.DurationMs,
                    "Minimum push time. Waiting without outward movement never switches PCs.");
                Row(2, "Idle reset", 1, 500, p.ResetMs, start.ResetMs,
                    "Longest gap between outward movements, from 1 to 500 ms. At 1 ms, a 2 ms gap resets your push. Increase this if attempts keep timing out.");
            }
            finally { updating = false; }
        }

        private void Row(int i, string text, int min, int max, int value, int initial, string explanation)
        {
            captions[i].Text = text;
            var s = sliders[i];
            var n = numbers[i];
            n.Minimum = s.Minimum = 0;
            s.Maximum = ToSlider(i, max);
            n.Maximum = max;
            s.Minimum = min;
            n.Minimum = s.Minimum;
            s.LargeChange = Math.Max(1, s.Maximum / 20);
            s.SmallChange = 1;
            n.Value = Math.Clamp(value, s.Minimum, max);
            s.Value = ToSlider(i, (int)n.Value);
            s.AccessibleName = text;
            n.AccessibleName = text + " in " + units[i].Text;
            string tooltip = $"{explanation} Default for this preset is {initial} {units[i].Text}.";
            Tip(captions[i], tooltip);
            Tip(s, tooltip);
            Tip(n, tooltip);
            Tip(units[i], tooltip);
        }

        private void Page(int delta)
        {
            int next = offset + PageSize * delta;
            if (next < 0 || next >= rows.Length) return;
            freeze.Checked = true;
            offset = next;
            RefreshResults(true);
        }

        private void RefreshResults(bool force)
        {
            if (!freeze.Checked)
            {
                var data = EdgeLab.Read();
                if (!data.AsSpan().SequenceEqual(rows))
                {
                    rows = data;
                    offset = 0;
                    force = true;
                }
            }
            if (Environment.TickCount64 >= restoreNote)
            {
                var activation = ActivationText;
                string note = activation != "Always"
                    ? activation == "Off" ? "Switch at edges is off. Enable it in Options to try this preset." :
                        activation + " as you push. Change Switch at edges in Options."
                    : Setting.Values.MoveMouseRelatively ? "Relative movement uses the other PC’s preset on the way back."
                    : "Applies immediately on this PC. Lab settings reset when MWB exits.";
                if (foot.Text != note) foot.Text = note;
            }
            if (!force) return;
            copy.Enabled = clear.Enabled = rows.Length > 0;
            newer.Enabled = offset > 0;
            older.Enabled = offset + PageSize < rows.Length;
            recent.Text = rows.Length <= PageSize ? "Recent attempts" :
                $"Attempts {offset + 1}–{Math.Min(offset + PageSize, rows.Length)} of {rows.Length}";
            meter.AccessibleDescription = rows.Length == 0 ? "Waiting for input" :
                $"{rows[0].Side} edge, {rows[0].Reason}. {rows[0].Progress} percent, {rows[0].Distance} pixels in {rows[0].ElapsedMs} milliseconds.";
            meter.Invalidate();
            history.Invalidate();
        }

        private void CopyResults()
        {
            var p = EdgeLab.Current;
            var b = new StringBuilder("MWB 1.5.0-rc.5 · Edge Lab\n");
            b.AppendLine($"{EdgeLab.PresetName(p.Mode)} · Switch at edges = {ActivationText} · Relative = {Setting.Values.MoveMouseRelatively}");
            b.AppendLine($"Selected target = {p.Pixels} px / {p.DurationMs} ms / idle {p.ResetMs} ms");
            b.AppendLine("Attempt\tMode\tEdge\tInput\tTravel_px\tGoal_px\tMin_push_ms\tReset_ms\tElapsed_ms\tReports\tProgress_%\tResult");
            foreach (var r in rows)
            {
                b.AppendLine($"{r.Id}\t{EdgeLab.PresetName(r.Mode)}\t{r.Side}\t{r.Path}\t{r.Distance}\t{r.Goal}\t{r.DurationMs}\t{r.ResetMs}\t{r.ElapsedMs}\t{r.Reports}\t{r.Progress}\t{r.Reason}");
            }
            try
            {
                System.Windows.Forms.Clipboard.SetText(b.ToString());
                foot.Text = $"Copied {rows.Length} attempts. You can paste them into a message.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                foot.Text = "The clipboard is busy. Try copying again.";
            }
            restoreNote = Environment.TickCount64 + 3200;
        }

        private static void Print(Graphics g, string text, Font font, Color color, Rectangle r, bool center = false)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis |
                (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }

        private void DrawMeter(Graphics g)
        {
            int width = meter.ClientSize.Width, height = meter.ClientSize.Height;
            int margin = Font.Height * 2 / 3, w = width - 2 * margin;
            if (w <= 0 || height < 5) return;
            int row = (height - margin) / 6;
            bool any = rows.Length != 0;
            var r = any ? rows[0] : default;
            Color ink = SystemColors.ControlText;
            string label = freeze.Checked ? "Frozen" : !any ? "Live pressure" : r.Active ? "Live push" : "Last attempt";
            Print(g, label + (any ? "  ·  " + EdgeLab.PresetName(r.Mode) : ""), heading ?? Font, Jade,
                new Rectangle(margin, margin / 2, w * 2 / 3, row));
            Print(g, any ? $"{r.Progress}%" : "0%", heading ?? Font, Jade,
                new Rectangle(margin + w * 2 / 3, margin / 2, w / 3, row), true);
            int y = margin / 2 + row;
            Print(g, any ? $"{r.Path}  ·  {r.Side} edge" : "Push toward a connected PC.", Font, ink,
                new Rectangle(margin, y, w, row));
            y += row;
            int h = Math.Max(3, row / 3);
            using var track = new SolidBrush(SystemInformation.HighContrast ? SystemColors.ControlDark : Color.FromArgb(191, 219, 208));
            using var fill = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 113, 88));
            g.FillRectangle(track, margin, y + (row - h) / 2, w, h);
            if (any) g.FillRectangle(fill, margin, y + (row - h) / 2, w * Math.Clamp(r.Progress, 0, 100) / 100, h);
            y += row;
            string status = any ? r.Reason : "Waiting for an edge";
            Print(g, status, heading ?? Font, any && r.Allowed ? Jade : ink, new Rectangle(margin, y, w, row), true);
            y += row;
            int cell = width / 3;
            void Metric(int pos, string caption, int amount)
            {
                Print(g, any ? amount.ToString() : "—", heading ?? Font, ink, new Rectangle(cell * pos, y, cell, row), true);
                Print(g, caption, Font, Faint, new Rectangle(cell * pos, y + row, cell, row), true);
            }
            Metric(0, "Travel px", r.Distance);
            Metric(1, "Time ms", r.ElapsedMs);
            Metric(2, "Reports", r.Reports);
        }

        private void DrawHistory(Graphics g)
        {
            int w = history.ClientSize.Width, h = history.ClientSize.Height;
            int row = h / (PageSize + 1);
            if (row < 1) return;
            int[] x = [1, 14, 25, 38, 52, 63, 73, 100];
            string[] labels = ["Mode", "Edge", "Input", "Travel", "Time", "Push", "Result"];
            using var shade = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(235, 239, 237));
            g.FillRectangle(shade, 0, 0, w, row);
            void Cell(int index, int line, string value, Color color)
            {
                int a = w * x[index] / 100;
                Print(g, value, Font, color, new Rectangle(a, line * row, w * x[index + 1] / 100 - a - 2, row));
            }
            for (int i = 0; i < labels.Length; i++) Cell(i, 0, labels[i], Faint);
            if (rows.Length == 0)
            {
                Print(g, "Push against an active edge to record your first attempt.", Font, Faint,
                    new Rectangle(0, row, w, h - row), true);
            }
            for (int i = 0; i < PageSize && i + offset < rows.Length; i++)
            {
                var r = rows[i + offset];
                int n = i + 1;
                var ink = SystemColors.ControlText;
                if (i > 0) g.DrawLine(SystemPens.ControlLight, 0, n * row, w, n * row);
                Cell(0, n, EdgeLab.PresetName(r.Mode), Jade);
                Cell(1, n, r.Side, ink);
                Cell(2, n, r.Path, ink);
                Cell(3, n, $"{r.Distance} px", ink);
                Cell(4, n, $"{r.ElapsedMs} ms", ink);
                Cell(5, n, $"{r.Progress}%", ink);
                Cell(6, n, r.Reason, r.Allowed ? Jade : ink);
            }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (title != null) UpdateHeading();
        }

        private void UpdateHeading()
        {
            var previous = heading;
            heading = new Font(Font, FontStyle.Bold);
            title.Font = recent.Font = heading;
            previous?.Dispose();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging) return;
            arranging = true;
            try
            {
                base.OnLayout(e);
                if (foot == null || ClientSize.Width < 180 || ClientSize.Height < 140) return;
                if (heading == null) UpdateHeading();
                int f = Font.Height, margin = Math.Max(5, f * 2 / 3), gap = Math.Max(3, f / 3);
                int width = ClientSize.Width - 2 * margin, height = ClientSize.Height;
                int col = width * 52 / 100, right = margin + col + margin;
                int row = Math.Max(mode.PreferredHeight, f * 8 / 5);
                int y = gap, titleHeight = f + gap;
                int actionWidth = Math.Max(f * 7, TextRenderer.MeasureText(effects.Text, Font).Width + 3 * gap);
                title.SetBounds(margin, y, col - actionWidth - gap, titleHeight);
                effects.SetBounds(margin + col - actionWidth, y - 1, actionWidth, titleHeight + 2);
                y += titleHeight + gap;
                int resetWidth = Math.Max(f * 4, TextRenderer.MeasureText(defaults.Text, Font).Width + gap);
                mode.SetBounds(margin, y, col - resetWidth - gap, mode.PreferredHeight);
                defaults.SetBounds(margin + col - resetWidth, y - 1, resetWidth, mode.PreferredHeight + 2);
                y += mode.PreferredHeight + gap;
                help.SetBounds(margin, y, col, 2 * f + 2);
                y += help.Height + gap;
                int headerBottom = Math.Max(y + 3 * row, height * 51 / 100);
                int label = Math.Max(1, col * 30 / 100), number = Math.Max(1, col * 22 / 100), unit = f * 3 / 2;
                int end = margin + col - unit - gap;
                for (int i = 0; i < 3; i++)
                {
                    int a = y + i * (headerBottom - y) / 3, b = y + (i + 1) * (headerBottom - y) / 3;
                    int nh = numbers[i].PreferredHeight;
                    captions[i].SetBounds(margin, a, label, b - a);
                    sliders[i].SetBounds(margin + label, a + (b - a - row) / 2, end - number - gap - margin - label, row);
                    numbers[i].SetBounds(end - number, a + (b - a - nh) / 2, number, nh);
                    units[i].SetBounds(end + gap, a, unit, b - a);
                }
                meter.SetBounds(right, margin, margin + width - right, headerBottom - margin);
                y = headerBottom + gap;
                int x = margin + width;
                void Place(Control c, int size)
                {
                    x -= size;
                    c.SetBounds(x, y, size, row);
                    x -= gap;
                }
                Place(copy, f * 6);
                Place(clear, f * 4);
                Place(freeze, f * 5);
                Place(older, row);
                Place(newer, row);
                recent.SetBounds(margin, y, x - margin, row);
                y += row + gap;
                int footerTop = height - f - 2 * gap;
                history.SetBounds(margin, y, width, Math.Max(1, footerTop - gap - y));
                foot.SetBounds(margin, footerTop, width, f + gap);
            }
            finally { arranging = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { studio?.Dispose(); clock.Dispose(); heading?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
#endif
