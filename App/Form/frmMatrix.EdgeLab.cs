// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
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
        var tab = new TabPage { Name = "screenEdgesTab", Text = "Screen Edges", BackColor = tabPageOther.BackColor };
        var page = new OptionSheet(this, "screenEdges");
        tab.Controls.Add(page);
        tabControlSetting.TabPages.Insert(tabControlSetting.TabPages.IndexOf(tabPageOther) + 1, tab);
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
        var bottom = page.Add(new Panel { BackColor = SystemColors.ControlLight });
        var status = page.Caption("");
        status.Name = "edgeStatus";
        var general = page.Add(new LinkLabel { Name = "edgeGeneralLink", TextAlign = ContentAlignment.MiddleRight,
            LinkBehavior = LinkBehavior.HoverUnderline, Text = "Switching settings in General" });
        if (!SystemInformation.HighContrast) general.LinkColor = Color.FromArgb(8, 107, 149);
        general.LinkClicked += (_, _) =>
        {
            tabControlSetting.SelectedTab = tabPageOther;
            if (shortcutsPage.Visible) ShowShortcutPage(false);
            comboBoxEasyMouseOption.Focus();
        };
        SetOptionTip(general, "Always", "Choose when this PC can switch at screen edges.");

        bool loading = false, customSample = false;
        (int Level, bool Glow, int Rgb, string Activation, bool Grouped)? displayed = null;
        void RefreshChoices()
        {
            if (loading || level.DroppedDown || page.IsDisposed) return;
            var current = EdgePreferences.Current;
            string activation = ActivationText;
            bool off = activation == "Off", grouped = SetupController.Current?.Book.Grouped == true;
            var next = (current.Level, current.Glow, current.Rgb, activation, grouped);
            if (displayed == next) return;
            loading = true;
            try
            {
                level.SelectedIndex = current.Level;
                hint.Text = current.Level switch { 0 => "Instant crossing", 1 => "Short push", 2 => "Longer push", _ => "Longest push" };
                heading.Enabled = level.Enabled = hint.Enabled = effects.Enabled = glow.Enabled = detail.Enabled = !off;
                bool resistance = current.Level != 0;
                glow.Checked = current.Glow;
                page.SetDefault(glow, resistance);
                detail.Text = resistance ? "It grows as you push toward the next PC." : "You can use the glow with instant crossing.";
                SetOptionTip(glow, resistance ? "On" : "Off",
                    "The glow defaults to off with None and on when you enable resistance. Changing strength keeps your choice.");
                glow.AccessibleDescription = toolTip.GetToolTip(glow);
                toolTip.SetToolTip(detail, glow.AccessibleDescription);
                toolTip.SetToolTip(effects, glow.AccessibleDescription);

                bool active = current.Glow && !off;
                label.Enabled = custom.Enabled = selected.Enabled = active;
                string name = "Custom";
                for (int i = 0; i < colors.Length; i++)
                {
                    var button = colors[i];
                    button.Enabled = active;
                    button.Chosen = button.Rgb == current.Rgb;
                    if (button.Chosen) name = EdgeColors[i].Name;
                    button.AccessibleName = EdgeColors[i].Name + (button.Chosen ? ", selected" : "");
                    button.Invalidate();
                }
                selected.Text = $"{name}  ·  #{current.Rgb:X6}";
                customSample = name == "Custom" && active;
                chip.Visible = customSample;
                chip.BackColor = EdgeTint(current.Rgb);
                string hold = activation is "Hold Shift" or "Hold Ctrl" ? activation + " to switch. " : "";
                status.Text = off ? "Edge switching is off on this PC." : hold + (grouped
                    ? "Changes save and sync with your group." : "Changes are saved on this PC.");
                general.Text = off ? "Enable switching in General" : "Switching settings in General";
                toolTip.SetToolTip(status, grouped
                    ? "Resistance, glow and color sync with the group. When PCs reconnect, the newest edit to each setting wins."
                    : "These settings are saved in this PC’s preferences.");
                displayed = next;
                page.PerformLayout();
            }
            finally { loading = false; }
        }

        void Save(Action change)
        {
            if (loading) return;
            try
            {
                if (ActivationText != "Off") change();
            }
            catch (Exception error) { SettingsError(error); }
            finally { displayed = null; RefreshChoices(); }
        }

        void SaveLevel()
        {
            int index = level.SelectedIndex;
            if (index >= 0 && index != displayed?.Level) Save(() => EdgePreferences.SetLevel(index));
        }
        // Arrowing through an open list is provisional. Only broadcast a
        // committed choice, or a keyboard change made with the list closed.
        level.SelectionChangeCommitted += (_, _) => SaveLevel();
        level.SelectedIndexChanged += (_, _) => { if (!level.DroppedDown) SaveLevel(); };
        level.DropDownClosed += (_, _) => RefreshChoices();
        glow.CheckedChanged += (_, _) => Save(() => EdgePreferences.SetGlow(glow.Checked));
        foreach (var color in colors) color.Click += (_, _) => Save(() => EdgePreferences.SetColor(color.Rgb));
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
            int f = page.Font.Height, gap = Math.Max(4, f / 2), x = f;
            int width = page.ClientSize.Width - 2 * x;
            if (width < 1) return;
            int column = width / 4, field = width * 3 / 10, right = x + column;
            int row = Math.Max(f + 2 * gap, level.PreferredHeight + 2);
            int line = Math.Max(1, f / 14), y = f;
            heading.SetBounds(x, y, column, row);
            level.SetBounds(right, y + (row - level.PreferredHeight) / 2, field, level.PreferredHeight);
            hint.SetBounds(right + field + gap, y, width - column - field - gap, row);
            y += row + f;
            divider.SetBounds(x, y, width, line);
            y += f;
            effects.SetBounds(x, y, column - f, row);
            glow.SetBounds(right, y, width - column, row);
            int indent = right + 2 * f, space = width - column - 2 * f;
            detail.SetBounds(indent, y + row, space, row);
            y += 2 * row + gap;
            label.SetBounds(indent, y, space, row);
            y += row;
            int button = Math.Min(space / 3, TextRenderer.MeasureText(custom.Text, page.Font).Width + 2 * gap);
            int pitch = Math.Max(1, Math.Min(f * 5 / 2, (space - button - gap) / colors.Length));
            int size = Math.Max(1, Math.Min(f * 2, pitch - 1));
            for (int i = 0; i < colors.Length; i++)
                colors[i].SetBounds(indent + i * pitch, y, size, size);
            custom.SetBounds(indent + colors.Length * pitch + gap, y, button, size);
            y += Math.Max(row, size) + gap;
            chip.SetBounds(indent, y + gap / 2, f, f);
            int sample = customSample ? f + gap : 0;
            selected.SetBounds(indent + sample, y, space - sample, f + gap);

            int footer = page.ClientSize.Height - row - gap;
            bottom.SetBounds(x, footer - gap, width, line);
            int link = Math.Min(width / 2, TextRenderer.MeasureText(general.Text, page.Font).Width + gap);
            status.SetBounds(x, footer, width - link - gap, row);
            general.SetBounds(x + width - link, footer, link, row);
        };
        page.PerformLayout();
        RefreshChoices();
    }
}
#endif
