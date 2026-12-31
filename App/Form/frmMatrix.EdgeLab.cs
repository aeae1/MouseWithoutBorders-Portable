// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private static readonly (string Name, int Rgb)[] EdgeColors =
    [
        ("Jade", 0x00CDB9), ("Sky", 0x2BA6FF), ("Violet", 0xAA77FF), ("Rose", 0xFF5287),
        ("Amber", 0xFFA926), ("Lime", 0x99DE24), ("White", 0xFFFFFF),
    ];

    private static Color EdgeTint(int rgb) => Color.FromArgb(255, rgb >> 16, (rgb >> 8) & 255, rgb & 255);

    private sealed class EdgeColorButton : Button
    {
        internal int Rgb;
        internal bool Chosen;
        internal Action<Keys> Navigate;

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (Enabled && keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End)
            {
                Navigate(keyData);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        internal EdgeColorButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            DoubleBuffered = ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Math.Min(Width, Height) - 6;
            if (d <= 6) return;
            float x = (Width - d) / 2, y = (Height - d) / 2;
            var tint = EdgeTint(Rgb);
            using var fill = new SolidBrush(Enabled ? tint : Color.FromArgb(100, tint));
            Color border = !Enabled ? SystemColors.ControlLight : Chosen
                ? (SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 102, 80))
                : SystemColors.ControlDark;
            using var ring = new Pen(border, Chosen ? Math.Max(2, d / 11) : 1);
            float inset = Math.Max(2, d / 12);
            g.FillEllipse(fill, x + inset, y + inset, d - inset * 2, d - inset * 2);
            g.DrawEllipse(ring, x, y, d, d);
            if (Chosen)
            {
                var ink = !Enabled ? SystemColors.GrayText :
                    tint.R * 299 + tint.G * 587 + tint.B * 114 >= 128000 ? Color.Black : Color.White;
                using var tick = new Pen(ink, Math.Max(1.5f, d / 12));
                g.DrawLines(tick, new PointF[] { new(x + d * .29f, y + d * .50f), new(x + d * .45f, y + d * .66f),
                    new(x + d * .73f, y + d * .34f) });
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1));
        }
    }

    private void AddScreenEdgesTab()
    {
        var tab = new TabPage { Name = "screenEdgesTab", Text = "Screen Edges", Padding = Padding.Empty, BackColor = tabPageOther.BackColor };
        var page = new OptionSheet(this, "screenEdges");
        tab.Controls.Add(page);
        tabControlSetting.TabPages.Insert(tabControlSetting.TabPages.IndexOf(tabPageOther) + 1, tab);

        // Reuse the native controls, but disconnect the old local-only writers
        // before either loading a group snapshot or polling for remote changes.
        comboBoxEasyMouseOption.TextChanged -= ComboBoxEasyMouseOption_TextChanged;
        checkBoxCircle.CheckedChanged -= CheckBoxCircle_CheckedChanged;
        checkBoxBlockMouseAtCorners.CheckedChanged -= CheckBoxBlockMouseAtCorners_CheckedChanged;
        var switching = page.Caption("Switch at edges", true);
        var mode = page.Add(comboBoxEasyMouseOption);
        mode.AccessibleName = switching.Text;
        ListChoices(mode, "Always", "Always", "Hold Ctrl", "Hold Shift");
        SetOptionTip(mode, "Always", "Choose whether to hold Ctrl or Shift when crossing an edge.");
        mode.AccessibleDescription = toolTip.GetToolTip(mode);
        toolTip.SetToolTip(switching, mode.AccessibleDescription);
        var wrap = page.Check(checkBoxCircle, "Wrap around the layout", false,
            "Move past the last PC to reach the first PC at the opposite edge.");
        var corners = page.Check(checkBoxBlockMouseAtCorners, "Block switching near corners", false,
            "Keep the corners available for window buttons and scroll bars.");
        var firstDivider = page.Add(new Panel { BackColor = SystemColors.ControlLight });

        const string instant = "No extra push is needed. Choose a higher setting to help prevent accidental switches.";
        const string push = "To prevent accidental switches, the pointer stops at the edge. Keep moving the mouse toward the next PC to cross.";
        var heading = page.Caption("Edge resistance", true);
        var level = page.Add(new ComboBox { Name = "edgeResistance", AccessibleName = heading.Text });
        ListChoices(level, "None", EdgeLab.PresetNames);
        var hint = page.Caption("");
        hint.Name = "edgeResistanceHint";
        SetOptionTip(level, "None", "Choose how far to push past the edge to switch PCs. None switches immediately. "
            + "Turning resistance on also enables the glow. You can turn the glow off separately.");
        level.AccessibleDescription = toolTip.GetToolTip(level);
        toolTip.SetToolTip(heading, level.AccessibleDescription);
        toolTip.SetToolTip(hint, level.AccessibleDescription);

        var divider = page.Add(new Panel { BackColor = SystemColors.ControlLight });
        var effects = page.Caption("Edge glow", true);
        var glow = page.Check(new CheckBox { Name = "edgeGlow" }, "Show a glow near the edge", false,
            "The glow turns on when you enable resistance. Choose your own preference at any strength.");
        var detail = page.Caption("");
        detail.Name = "edgeGlowHint";
        var label = page.Caption("Color", true);
        label.ForeColor = SystemColors.ControlText;
        var colors = new EdgeColorButton[EdgeColors.Length];
        for (int i = 0; i < EdgeColors.Length; i++)
        {
            var (name, rgb) = EdgeColors[i];
            var button = colors[i] = page.Add(new EdgeColorButton { Name = "edgeColor" + i, Rgb = rgb });
            SetOptionTip(button, "Jade", $"Use {name} (#{rgb:X6}) for the edge glow.");
            button.AccessibleDescription = toolTip.GetToolTip(button);
        }
        var custom = page.Add(new Button { Name = "edgeCustomColor", Text = "Custom…" });
        var chip = page.Add(new Panel { Name = "edgeCustomSample", BorderStyle = BorderStyle.FixedSingle });
        var selected = page.Caption("");
        selected.Name = "edgeColorName";
        foreach (var control in new Control[] { label, custom, chip, selected })
            SetOptionTip(control, "Jade", "Choose one of the presets or click Custom to pick a different glow color.");
        var layoutFooter = page.Footer();
        bool loading = false, customSample = false;
        EdgeOptions displayed = null;
        void RefreshChoices()
        {
            if (loading || page.IsDisposed || mode.DroppedDown || level.DroppedDown) return;
            var current = EdgePreferences.Current;
            if (displayed == current) return;
            loading = true;
            try
            {
                mode.SelectedIndex = current.Activation - (int)EasyMouseOption.Enable;
                wrap.Checked = current.Wrap;
                corners.Checked = current.Corners;
                level.SelectedIndex = current.Level;
                bool resistance = current.Level != 0;
                hint.Text = resistance ? push : instant;
                glow.Checked = current.Glow;
                page.SetDefault(glow, resistance);
                detail.Text = resistance ? "The glow expands as you push toward the next PC." : "You can show the glow even with instant crossing.";
                SetOptionTip(glow, resistance ? "On" : "Off",
                    "The glow defaults to off with None and on when you enable resistance. Changing strength keeps your choice.");
                glow.AccessibleDescription = toolTip.GetToolTip(glow);
                toolTip.SetToolTip(detail, glow.AccessibleDescription);
                toolTip.SetToolTip(effects, glow.AccessibleDescription);

                bool active = current.Glow;
                label.Enabled = custom.Enabled = selected.Enabled = active;
                string name = "Custom";
                for (int i = 0; i < colors.Length; i++)
                {
                    var button = colors[i];
                    button.Enabled = active;
                    button.Chosen = button.Rgb == current.Rgb;
                    button.TabStop = button.Chosen;
                    if (button.Chosen) name = EdgeColors[i].Name;
                    button.AccessibleName = EdgeColors[i].Name + (button.Chosen ? ", selected" : "");
                    button.Invalidate();
                }
                selected.Text = $"{name}  ·  #{current.Rgb:X6}";
                customSample = name == "Custom";
                if (customSample) colors[0].TabStop = true;
                chip.Visible = customSample;
                chip.BackColor = EdgeTint(current.Rgb);
                displayed = current;
                page.PerformLayout();
            }
            finally { loading = false; }
        }

        void Save(Action change)
        {
            if (loading) return;
            try { change(); }
            catch (Exception error) { SettingsError(error); }
            finally { displayed = null; RefreshChoices(); }
        }

        // Arrowing through an open list is provisional. Only broadcast a
        // committed choice, or a keyboard change made with the list closed.
        void BindChoice(ComboBox choice, Func<int> displayedIndex, Action<int> edit)
        {
            void Commit()
            {
                int index = choice.SelectedIndex;
                if (!loading && index >= 0 && index != displayedIndex()) Save(() => edit(index));
            }
            choice.SelectionChangeCommitted += (_, _) => Commit();
            choice.SelectedIndexChanged += (_, _) => { if (!choice.DroppedDown) Commit(); };
            choice.DropDownClosed += (_, _) => RefreshChoices();
        }
        BindChoice(mode, () => (displayed?.Activation ?? 0) - (int)EasyMouseOption.Enable,
            index => EdgePreferences.SetActivation(index + (int)EasyMouseOption.Enable));
        BindChoice(level, () => displayed?.Level ?? -1, EdgePreferences.SetLevel);
        wrap.CheckedChanged += (_, _) => Save(() => EdgePreferences.SetWrap(wrap.Checked));
        corners.CheckedChanged += (_, _) => Save(() => EdgePreferences.SetCorners(corners.Checked));
        glow.CheckedChanged += (_, _) => Save(() => EdgePreferences.SetGlow(glow.Checked));
        foreach (var color in colors)
        {
            color.Click += (_, _) => Save(() => EdgePreferences.SetColor(color.Rgb));
            color.Navigate = key =>
            {
                int index = Array.IndexOf(colors, color);
                int next = key switch
                {
                    Keys.Home => 0,
                    Keys.End => colors.Length - 1,
                    Keys.Left or Keys.Up => (index + colors.Length - 1) % colors.Length,
                    _ => (index + 1) % colors.Length,
                };
                colors[next].PerformClick();
                colors[next].Focus();
            };
        }
        custom.Click += (_, _) =>
        {
            int original = EdgePreferences.Current.Rgb;
            using var picker = new ColorDialog { FullOpen = true, Color = EdgeTint(original) };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            int rgb = picker.Color.ToArgb() & 0xffffff;
            if (rgb != original) Save(() => EdgePreferences.SetColor(rgb));
        };

        // Network updates publish immutable preferences. Only the visible page
        // checks them, and repainting the controls must never emit another edit.
        var refresh = new System.Windows.Forms.Timer(components) { Interval = 250 };
        refresh.Tick += (_, _) => RefreshChoices();
        page.VisibleChanged += (_, _) =>
        {
            if (Disposing || IsDisposed) return;
            refresh.Enabled = page.Visible;
            if (page.Visible) RefreshChoices();
        };
        RegisterDisabledOptionTips(page);
        page.Arrange = () =>
        {
            int f = page.Font.Height, x = f * 2 / 3, width = page.ClientSize.Width - 2 * x;
            if (width < 1) return;
            int bottom = layoutFooter(), column = width / 4, right = x + column;
            int field = width * 26 / 100, room = width - column;
            int indent = right + LogicalToDeviceUnits(18), space = x + width - indent;
            int button = Math.Min(space / 3, TextRenderer.MeasureText(custom.Text, page.Font).Width + f);
            int pitch = Math.Max(1, Math.Min(f * 5 / 2, (space - button - x) / colors.Length));
            int size = Math.Max(1, Math.Min(f * 2, pitch - 1));
            // Reserve both descriptions so changing a strength never moves the glow controls.
            int Required(string text) => TextRenderer.MeasureText(text, page.Font, new Size(room, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int help = Math.Max(Required(instant), Required(push)) + 2;
            int row = Math.Max(bottom / 13, Math.Max(mode.PreferredHeight, level.PreferredHeight) + 1);
            int note = f + f / 4, line = Math.Max(1, f / 14);
            int gap = Math.Max(1, (bottom - 5 * row - help - 3 * note - size - 2 * line) / 8);
            int y = gap;
            void Choice(Label title, ComboBox control)
            {
                title.SetBounds(x, y, column - f, row);
                control.SetBounds(right, y + (row - control.PreferredHeight) / 2, field, control.PreferredHeight);
                y += row + gap / 2;
            }
            void Divide(Panel divider)
            {
                divider.SetBounds(x, y + gap, width, line);
                y += 2 * gap + line;
            }
            Choice(switching, mode);
            wrap.SetBounds(right, y, room, row);
            corners.SetBounds(right, y + row, room, row);
            y += row * 2;
            Divide(firstDivider);
            Choice(heading, level);
            hint.SetBounds(right, y, room, help);
            y += help;
            Divide(divider);
            effects.SetBounds(x, y, column - f, row);
            glow.SetBounds(right, y, room, row);
            y += row;
            detail.SetBounds(indent, y, space, note);
            label.SetBounds(indent, y + note, space, note);
            y += 2 * note;
            for (int i = 0; i < colors.Length; i++)
                colors[i].SetBounds(indent + i * pitch, y, size, size);
            custom.SetBounds(indent + colors.Length * pitch + x, y + (size - row) / 2, button, row);
            y += size;
            chip.SetBounds(indent, y + (note - f) / 2, f, f);
            int sample = customSample ? f + f / 2 : 0;
            selected.SetBounds(indent + sample, y, space - sample, note);
        };
        page.PerformLayout();
        RefreshChoices();
    }
}
#endif
