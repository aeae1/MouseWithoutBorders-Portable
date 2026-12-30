// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private OptionSheet optionsPage, shortcutsPage;
    private CheckBox stayFullscreen, automaticUdp, openReceived, automaticTransferClose;
    private ComboBox edgeResistance;
    private Button shortcutButton, resetReceivingFolder;
    private Label shortcutHint;
    private ComboBox[] shortcutChoices;

    // Keep the native checks, focus rectangles and accessibility intact. The
    // dots are painted in the gutter and never change when a box is clicked.
    private sealed class OptionSheet : Panel
    {
        private readonly FrmMatrix owner;
        private readonly Dictionary<CheckBox, bool> defaults = new();
        private readonly Font heading;
        private bool arranging;
        internal Action Arrange;

        internal OptionSheet(FrmMatrix owner, string name)
        {
            this.owner = owner;
            Name = name;
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            ResizeRedraw = true;
            heading = new Font(owner.tabPageOther.Font, FontStyle.Bold);
        }

        internal T Add<T>(T control) where T : Control
        {
            control.AutoSize = false;
            control.Dock = DockStyle.None;
            control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            control.TabIndex = Controls.Count;
            control.ResetFont();
            Controls.Add(control);
            return control;
        }

        internal Label Caption(string text, bool title = false)
        {
            var label = Add(new Label { Text = text, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft });
            if (title)
            {
                label.Font = heading;
                label.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(16, 95, 80);
            }
            return label;
        }

        internal CheckBox Check(CheckBox box, string text, bool defaultOn, string tip)
        {
            Add(box);
            box.Text = text + (box.Text.EndsWith("[Managed]", StringComparison.Ordinal) ? " [Managed]" : "");
            box.AutoEllipsis = true;
            box.UseMnemonic = false;
            box.TextAlign = ContentAlignment.MiddleLeft;
            defaults.Add(box, defaultOn);
            owner.SetOptionTip(box, defaultOn ? "On" : "Off", tip);
            box.AccessibleDescription = owner.toolTip.GetToolTip(box);
            return box;
        }

        internal Label Choice(ComboBox combo, string text, string initial, string tip)
        {
            var label = Caption(text);
            Add(combo);
            combo.AccessibleName = text;
            owner.SetOptionTip(combo, initial, tip);
            combo.AccessibleDescription = owner.toolTip.GetToolTip(combo);
            owner.toolTip.SetToolTip(label, combo.AccessibleDescription);
            return label;
        }

        internal Label Legend(string name)
        {
            var legend = Add(new Label { Name = name, AccessibleName = "Defaults. Filled circle means on. Hollow circle means off." });
            legend.Paint += (_, e) =>
            {
                int x = 0, space = Math.Max(3, Font.Height / 3);
                void Word(string text)
                {
                    const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
                    int w = TextRenderer.MeasureText(e.Graphics, text, Font, Size.Empty, flags).Width;
                    TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(x, 0, w, legend.Height), SystemColors.ControlText, flags);
                    x += w + space;
                }
                Word("Defaults");
                foreach (bool on in new[] { true, false })
                {
                    Dot(e.Graphics, x + space, legend.Height / 2, on);
                    x += space * 3;
                    Word(on ? "On" : "Off");
                }
            };
            owner.toolTip.SetToolTip(legend, "The circle shows the default. The checkbox shows your current choice.");
            return legend;
        }

        private void Dot(Graphics g, int x, int y, bool on)
        {
            float r = Math.Max(3, Font.Height * 0.24f);
            Color ink = SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(116, 116, 116);
            var antialias = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(ink, Math.Max(1f, Font.Height / 15f));
            if (on) g.FillEllipse(pen.Brush, x - r, y - r, 2 * r, 2 * r);
            g.DrawEllipse(pen, x - r, y - r, 2 * r, 2 * r);
            g.SmoothingMode = antialias;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            foreach (var (box, on) in defaults)
                Dot(e.Graphics, box.Left - Font.Height * 2 / 3, box.Top + box.Height / 2, on);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging) return;
            arranging = true;
            try
            {
                base.OnLayout(e);
                Arrange?.Invoke();
            }
            finally { arranging = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) heading.Dispose();
            base.Dispose(disposing);
        }
    }

    private void LayoutPortableSettingsPages()
    {
        tabPageOther.SuspendLayout();
        try
        {
            tabPageOther.Text = "Options";
            tabPageOther.Padding = Padding.Empty;
            tabPageOther.BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 247, 245);
            groupBoxOtherOptions.Visible = groupBoxShortcuts.Visible = false;
            optionsPage = new OptionSheet(this, "optionsMain");
            shortcutsPage = new OptionSheet(this, "optionsKeys") { Visible = false };
            tabPageOther.Controls.Add(optionsPage);
            tabPageOther.Controls.Add(shortcutsPage);
            ConfigureOptions(optionsPage);
            ConfigureShortcuts(shortcutsPage);
            RegisterDisabledOptionTips(optionsPage);
            RegisterDisabledOptionTips(shortcutsPage);
            UpdateOptionDependencies();
            ConfigureIpMappings();
            checkBoxTwoRow.Text = "Two rows";
            toolTip.SetToolTip(checkBoxTwoRow, "Arrange the computers in two rows to match screens above and below each other.");
        }
        finally { tabPageOther.ResumeLayout(true); }
    }

    private static void ListChoices(ComboBox combo, string value, params string[] choices)
    {
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.Items.Clear();
        combo.Items.AddRange(choices);
        combo.SelectedItem = value;
    }

    private static string ActivationText => (EasyMouseOption)Setting.Values.EasyMouse switch
    {
        EasyMouseOption.Ctrl => "Hold Ctrl",
        EasyMouseOption.Shift => "Hold Shift",
        EasyMouseOption.Disable => "Off",
        _ => "Always",
    };

    private void RefreshPortableEasyMouseControls()
    {
        if (optionsPage == null || comboBoxEasyMouseOption.DroppedDown) return;
        if (comboBoxEasyMouseOption.Text != ActivationText) comboBoxEasyMouseOption.SelectedItem = ActivationText;
    }

    private void UpdateOptionDependencies()
    {
        bool edges = comboBoxEasyMouseOption.Text != "Off";
        edgeResistance.Enabled = checkBoxCircle.Enabled = checkBoxBlockMouseAtCorners.Enabled = stayFullscreen.Enabled = edges;
        automaticUdp.Enabled = !checkBoxMouseMoveRelatively.Checked;
        bool files = checkBoxShareClipboard.Checked && checkBoxTransferFile.Checked;
        receivingFolderPath.Enabled = resetReceivingFolder.Enabled = openReceived.Enabled = automaticTransferClose.Enabled = files;
        UpdatePortableShortcutControlState();
    }

    private CheckBox Preference(OptionSheet page, string name, string text, bool defaultOn, string tip,
        Func<bool> read, Action<bool> write)
    {
        var box = page.Check(new CheckBox { Name = name, Checked = read() }, text, defaultOn, tip);
        box.CheckedChanged += (_, _) =>
        {
            if (box.Checked == read()) return;
            try { write(box.Checked); }
            catch (Exception error) { box.Checked = read(); SettingsError(error); }
        };
        return box;
    }

    private void ConfigureOptions(OptionSheet page)
    {
        var mouse = page.Caption("Mouse and screen edges", true);
        comboBoxEasyMouseOption.TextChanged -= ComboBoxEasyMouseOption_TextChanged;
        ListChoices(comboBoxEasyMouseOption, ActivationText, "Always", "Hold Ctrl", "Hold Shift", "Off");
        var activation = page.Choice(comboBoxEasyMouseOption, "Switch at edges", "Always",
            "Move across an edge to switch PCs. You can require Ctrl or Shift, or turn edge switching off and use a keyboard shortcut.");
        edgeResistance = new ComboBox { Name = "edgeResistance" };
        string[] levels = ["None", "Light push", "Firm push"];
        ListChoices(edgeResistance, levels[Math.Clamp(Setting.Values.EdgeResistance, 0, 2)], levels);
        var resistance = page.Choice(edgeResistance, "Original resistance", "None",
            "Only used by the Original preset in Edge Lab. None crosses immediately. Light and Firm require 8 and 24 extra pixels.");
        var wrap = page.Check(checkBoxCircle, "Wrap around the layout", false,
            "Move past the last PC in a row to continue on the first PC at the opposite edge.");
        var corners = page.Check(checkBoxBlockMouseAtCorners, "Block switching near corners", false,
            "Keep the pointer on this PC near the corners so you can reach window buttons without switching screens.");
        stayFullscreen = Preference(page, "stayFullscreen", "Stay on this PC in full-screen apps", true,
            "Pause edge switching when Windows detects a full-screen app or presentation on this PC. You can still use a shortcut to switch.",
            () => Setting.Values.DisableEasyMouseWhenForegroundWindowIsFullscreen,
            value => { Setting.Values.DisableEasyMouseWhenForegroundWindowIsFullscreen = value; Setting.Values.SaveSettings(); });
        var home = Preference(page, "emergencyReturn", "Return to this PC (Ctrl+Alt+Home)", false,
            "Press Ctrl+Alt+Home on this keyboard to bring the mouse and keyboard back here. This works even if other keyboard shortcuts are off.",
            () => Setting.Values.EmergencyReturnEnabled, value => Setting.Values.SetEmergencyReturnEnabled(value));
        var hide = page.Check(checkBoxHideMouse, "Hide pointer when on another PC", true,
            "Hide this PC’s pointer while you control another PC. It reappears when you come back.");
        var fallback = page.Check(checkBoxDrawMouse, "Show a fallback cursor", true,
            "Draw a replacement pointer if Windows reports an invisible cursor. Turn this off if an app hides its pointer on purpose.");
        var relative = page.Check(checkBoxMouseMoveRelatively, "Use relative mouse movement", false,
            "Send movement instead of screen positions. Try this if movement feels uneven. Relative movement uses TCP and the remote PC’s own edge resistance.");
        automaticUdp = Preference(page, "automaticUdp", "Use UDP for pointer movement", true,
            "Use UDP for ordinary pointer movement when available. MWB falls back to TCP automatically. Clicks, drags, typing, scrolling and relative movement use TCP.",
            () => Setting.Values.LiteUdp, value => Setting.Values.SetLiteUdp(value));

        var sharing = page.Caption("Clipboard and file transfers", true);
        var clipboard = page.Check(checkBoxShareClipboard, "Share copied text and pictures", true,
            "Copy text and pictures on one PC and paste on another. Turning this off also pauses file dragging. Files stay local until you drag them.");
        var files = page.Check(checkBoxTransferFile, "Drag files and folders between PCs", true,
            "Drag files and folders between PCs. Requires clipboard sharing. Dropping into an Explorer folder uses that folder instead of the default.");
        var folder = page.Caption("Default receiving folder", true);
        folder.ForeColor = SystemColors.ControlText;
        receivingFolderPath = page.Add(new FolderButton { Name = "receivingFolderPath", TextAlign = ContentAlignment.MiddleLeft });
        receivingFolderPath.Click += ChooseReceivingFolder;
        resetReceivingFolder = page.Add(new Button { Name = "resetReceivingFolder", Text = "Reset" });
        resetReceivingFolder.Click += ResetReceivingFolder;
        RefreshFolderButton();
        SetOptionTip(folder, DefaultFolderLabel, "Choose where files go when you drop them outside a File Explorer folder.");
        SetOptionTip(resetReceivingFolder, DefaultFolderLabel, "Restore the default receiving folder for future transfers.");
        openReceived = Preference(page, "openReceivedFolder", "Open folder after receiving files", true,
            "Open the destination folder in File Explorer after a successful transfer. If it’s already open, bring it to the front.",
            () => Setting.Values.OpenReceivedFolder, value => Setting.Values.SetOpenReceivedFolder(value));
        automaticTransferClose = Preference(page, "automaticTransferClose", "Auto-close File Transfers window", true,
            "The window closes 10 seconds after all transfers and cleanup finish. Click anywhere in it during the countdown to keep it open. If a transfer fails, the window stays open.",
            () => Setting.Values.AutoCloseTransferWindow, value => Setting.Values.SetAutoCloseTransferWindow(value));
        var divider = page.Add(new Panel { Name = "backgroundDivider", BackColor = SystemColors.ControlLight });
        var background = page.Caption("Background activity", true);
        var saver = page.Check(checkBoxBlockScreenSaver, "Prevent screen savers on other PCs", true,
            "Keep screen savers from starting on other PCs while you’re active here. MWB may move an idle pointer slightly.");
        backgroundNotifications = Preference(page, "backgroundNotifications", "Show background notifications", false,
            "Show occasional Windows notifications for connections, clipboard activity and shortcuts. You can always check connection history on the Network tab.",
            () => Setting.Values.ShowClipNetStatus, value => Setting.Values.SetBackgroundNotifications(value));
        var footer = page.Add(new Panel { Name = "optionsDivider", BackColor = SystemColors.ControlLight });
        var legend = page.Legend("defaultLegend");
        var saves = page.Caption("Changes save automatically on this PC.");
        saves.TextAlign = ContentAlignment.MiddleCenter;
        void ShowPreset()
        {
            var selected = EdgeLab.Current.Mode;
            saves.Text = selected == EdgeMode.Original ? "Changes save automatically on this PC."
                : $"Edge Lab {(char)('A' + (int)selected - 1)} overrides resistance.";
            saves.ForeColor = SystemInformation.HighContrast || selected == EdgeMode.Original
                ? SystemColors.ControlText : Color.FromArgb(14, 96, 78);
        }
        page.VisibleChanged += (_, _) => { if (page.Visible) ShowPreset(); };
        ShowPreset();
        saves.Cursor = Cursors.Hand;
        saves.Click += (_, _) => tabControlSetting.SelectedTab = tabControlSetting.TabPages["edgeLabTab"];
        toolTip.SetToolTip(saves, "Open Edge Lab to try a preset or select Original. Options still save normally.");
        shortcutButton = page.Add(new Button { Name = "keyboardShortcutsButton", Text = "Keyboard shortcuts…" });
        shortcutButton.Click += (_, _) => ShowShortcutPage(true);
        SetOptionTip(shortcutButton, "Shortcuts off", "Assign keys for switching, reconnecting or controlling several PCs. Return to this PC works independently.");

        comboBoxEasyMouseOption.SelectedIndexChanged += (_, _) =>
        {
            if (comboBoxEasyMouseOption.SelectedIndex < 0) return;
            if (comboBoxEasyMouseOption.Text != ActivationText)
                Setting.Values.EasyMouse = (int)(comboBoxEasyMouseOption.Text switch
                {
                    "Hold Ctrl" => EasyMouseOption.Ctrl,
                    "Hold Shift" => EasyMouseOption.Shift,
                    "Off" => EasyMouseOption.Disable,
                    _ => EasyMouseOption.Enable,
                });
            UpdateOptionDependencies();
        };
        edgeResistance.SelectedIndexChanged += (_, _) =>
        {
            if (edgeResistance.SelectedIndex < 0 || edgeResistance.SelectedIndex == Setting.Values.EdgeResistance) return;
            try { Setting.Values.EdgeResistance = edgeResistance.SelectedIndex; }
            catch (Exception error)
            {
                edgeResistance.SelectedIndex = Math.Clamp(Setting.Values.EdgeResistance, 0, 2);
                SettingsError(error);
            }
        };
        relative.CheckedChanged += (_, _) => UpdateOptionDependencies();
        clipboard.CheckedChanged += (_, _) => UpdateOptionDependencies();
        files.CheckedChanged += (_, _) => UpdateOptionDependencies();

        CheckBox[] pointer = [wrap, corners, stayFullscreen, home, hide, fallback, relative, automaticUdp];
        page.Arrange = () =>
        {
            int f = page.Font.Height, gap = f * 2 / 3, inset = gap, width = page.ClientSize.Width;
            int col = (width - 4 * gap) / 2, right = width - inset - col, gutter = gap * 2;
            int row = Math.Max(f + 2, (page.ClientSize.Height - 4 * gap) / 13);
            int line = Math.Max(1, f / 14);
            int top = gap, y = top + row;
            mouse.SetBounds(inset, top, col, row);
            sharing.SetBounds(right, top, col, row);
            int field = Math.Max(row, comboBoxEasyMouseOption.PreferredHeight + 2);
            int choice = Math.Min(col / 2, 7 * f);
            void PlaceChoice(Label label, ComboBox combo)
            {
                label.SetBounds(inset, y, col - choice, field);
                combo.SetBounds(inset + col - choice, y + (field - combo.PreferredHeight) / 2, choice, combo.PreferredHeight);
                y += field;
            }
            PlaceChoice(activation, comboBoxEasyMouseOption);
            PlaceChoice(resistance, edgeResistance);
            foreach (var box in pointer)
            {
                box.SetBounds(inset + gutter, y, col - gutter, row);
                y += row;
            }
            int x = right + gutter, w = col - gutter;
            y = top + row;
            clipboard.SetBounds(x, y, w, row);
            files.SetBounds(x, y + row, w, row);
            // Leave the default folder readable even when scaled text is wider
            // than usual. A custom path can still use the full folder tooltip.
            int reset = Math.Min(w / 3, TextRenderer.MeasureText(resetReceivingFolder.Text, page.Font).Width + gap);
            int room = TextRenderer.MeasureText(DefaultFolderLabel, page.Font).Width + f + reset + gap / 2;
            int indent = Math.Clamp(col - room, 0, gutter);
            folder.SetBounds(right + indent, y + 2 * row, col - indent, row);
            receivingFolderPath.SetBounds(right + indent, y + 3 * row, col - indent - reset - gap / 2, row);
            resetReceivingFolder.SetBounds(x + w - reset, y + 3 * row, reset, row);
            openReceived.SetBounds(x, y + 4 * row + gap / 2, w, row);
            automaticTransferClose.SetBounds(x, y + 5 * row + gap / 2, w, row);
            y += 6 * row + gap;
            divider.SetBounds(right, y, col, line);
            y += gap / 2;
            background.SetBounds(right, y, col, row);
            saver.SetBounds(x, y + row, w, row);
            backgroundNotifications.SetBounds(x, y + 2 * row, w, row);
            int buttons = Math.Max(row, f + gap);
            y = page.ClientSize.Height - buttons - gap;
            footer.SetBounds(inset, y - gap, width - 2 * inset, line);
            int legendWidth = Math.Min(8 * f, width / 3);
            int keyboardWidth = Math.Min(9 * f, width / 3);
            legend.SetBounds(inset, y, legendWidth, buttons);
            saves.SetBounds(inset + legendWidth, y, width - 2 * inset - legendWidth - keyboardWidth, buttons);
            shortcutButton.SetBounds(width - inset - keyboardWidth, y, keyboardWidth, buttons);
        };
        page.PerformLayout();
    }

    private const string DefaultFolderLabel = @"Desktop\MouseWithoutBorders";
    private void RefreshFolderButton()
    {
        string location = ReceivingFolderText();
        receivingFolderPath.Text = string.IsNullOrEmpty(Setting.Values.DefaultReceivingFolder) ? DefaultFolderLabel : location;
        receivingFolderPath.AccessibleName = "Choose receiving folder. " + location;
        SetOptionTip(receivingFolderPath, DefaultFolderLabel, "Choose a folder for new transfers. Existing transfers keep their destination.\n" + location);
    }

    // Keep the actual path available to assistive technology and the tooltip
    // even when only the drive and final folder fit in the path field.
    private sealed class FolderButton : Button
    {
        internal FolderButton()
        {
            FlatStyle = FlatStyle.Flat;
            UseMnemonic = false;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Enabled ? SystemColors.Window : SystemColors.Control);
            var rect = ClientRectangle;
            ControlPaint.DrawBorder(e.Graphics, rect, Focused ? SystemColors.Highlight : SystemColors.ControlDark, ButtonBorderStyle.Solid);
            var color = Enabled ? SystemColors.WindowText : SystemColors.GrayText;
            int gap = Math.Max(2, Font.Height / 5);
            int x = rect.Right - 3 * gap - 1, y = rect.Height / 2;
            using var pen = new Pen(color, Math.Max(1, Font.Height / 10));
            e.Graphics.DrawLines(pen, new Point[] { new(x - gap, y - gap / 2), new(x, y + gap / 2 + 1), new(x + gap, y - gap / 2) });
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(gap, 1, Math.Max(1, x - 3 * gap), rect.Height - 2), color,
                TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.PathEllipsis | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(rect, -2, -2));
        }
    }

    private void ConfigureShortcuts(OptionSheet page)
    {
        var title = page.Caption("Keyboard shortcuts", true);
        checkBoxEnableKeyboardShortcuts = Preference(page, "checkBoxEnableKeyboardShortcuts", "Enable keyboard shortcuts", false,
            "Assignments are remembered when shortcuts are off. Ctrl+Alt+Home has its own setting.",
            () => Setting.Values.KeyboardShortcutsEnabled, value => Setting.Values.KeyboardShortcutsEnabled = value);
        var note = page.Caption("Hold Ctrl+Alt and press the assigned key. Ctrl+Alt+Home works independently.");
        var direct = new ComboBox { Name = "directSwitch" };
        var saved = Setting.Values.HotKeySwitchMachine;
        ListChoices(direct, saved == (int)VK.F1 ? "F1 to F4" : saved == '1' ? "1, 2, 3, 4" : "None",
            "None", "1, 2, 3, 4", "F1 to F4");
        direct.SelectedIndexChanged += (_, _) =>
        {
            if (direct.SelectedIndex >= 0)
                Setting.Values.HotKeySwitchMachine = direct.SelectedIndex switch { 1 => '1', 2 => (int)VK.F1, _ => 0 };
        };
        shortcutChoices = [direct, comboBoxReconnect, comboBoxEasyMouse, comboBoxSwitchToAllPC, comboBoxLockMachine];
        string[] keys = ["None", .. Enumerable.Range('A', 26).Select(c => ((char)c).ToString())];
        ListChoices(comboBoxReconnect, PortableHotkeyText(Setting.Values.HotKeyReconnect), keys);
        ListChoices(comboBoxEasyMouse, PortableHotkeyText(Setting.Values.HotKeyToggleEasyMouse), keys);
        ListChoices(comboBoxSwitchToAllPC, PortableHotkeyText(Setting.Values.HotKeySwitch2AllPC), keys);
        ListChoices(comboBoxLockMachine, PortableHotkeyText(Setting.Values.HotKeyLockMachine), keys);
        Label[] captions =
        [
            page.Choice(direct, "Switch directly to a PC", "None", "Press Ctrl+Alt and the corresponding number or function key to jump to a PC in layout order."),
            page.Choice(comboBoxReconnect, "Reconnect", "None", "Reconnect to the PCs in your existing layout."),
            page.Choice(comboBoxEasyMouse, "Toggle edge switching", "None", "Switch between Always and Off. Unavailable while Hold Ctrl or Hold Shift is selected."),
            page.Choice(comboBoxSwitchToAllPC, "Control all PCs at once", "None", "Send mouse and keyboard input to all connected PCs. Press the shortcut again to stop."),
            page.Choice(comboBoxLockMachine, "Send lock shortcut", "None", "Press once for the current remote PC. Press twice quickly to include this PC and the others. Each receiving PC needs the same shortcut enabled."),
        ];
        checkBoxEnableKeyboardShortcuts.CheckedChanged += (_, _) => UpdatePortableShortcutControlState();
        shortcutHint = page.Caption("");
        shortcutHint.Name = "shortcutHint";
        shortcutHint.Padding = new Padding(6, 1, 6, 1);
        var back = page.Add(new Button { Name = "backToOptions", Text = "Back to Options" });
        back.Click += (_, _) => ShowShortcutPage(false);
        toolTip.SetToolTip(back, "Return to Options. Changes are saved automatically.");
        var legend = page.Legend("shortcutLegend");
        page.Arrange = () =>
        {
            int f = page.Font.Height, inset = f, w = page.ClientSize.Width - 2 * inset;
            int row = Math.Max(direct.PreferredHeight + 2, (page.ClientSize.Height - 2 * inset) / 11);
            int field = Math.Min(w / 2, 9 * f);
            int y = inset / 2;
            title.SetBounds(inset, y, w, row);
            y += row;
            checkBoxEnableKeyboardShortcuts.SetBounds(2 * inset, y, w - inset, row);
            y += row;
            note.SetBounds(inset, y, w, row);
            y += row;
            for (int i = 0; i < shortcutChoices.Length; i++)
            {
                var combo = shortcutChoices[i];
                captions[i].SetBounds(inset, y, w - field - f / 2, row);
                combo.SetBounds(inset + w - field, y + (row - combo.PreferredHeight) / 2, field, combo.PreferredHeight);
                y += row;
            }
            shortcutHint.SetBounds(inset, y + f / 3, w, 2 * row - f / 2);
            int bottom = page.ClientSize.Height - row - inset / 2;
            legend.SetBounds(inset, bottom, w - field, row);
            back.SetBounds(inset + w - field, bottom, field, row);
        };
        page.PerformLayout();
    }

    private void ShowShortcutPage(bool open)
    {
        HideDisabledTip();
        optionsPage.Visible = !open;
        shortcutsPage.Visible = open;
        if (open) checkBoxEnableKeyboardShortcuts.Focus();
        else shortcutButton.Focus();
    }

    private void UpdatePortableShortcutControlState()
    {
        if (shortcutHint == null) return;
        bool enabled = checkBoxEnableKeyboardShortcuts.Checked;
        bool hold = comboBoxEasyMouseOption.Text is "Hold Ctrl" or "Hold Shift";
        foreach (var choice in shortcutChoices)
            choice.Enabled = enabled && (choice != comboBoxEasyMouse || !hold);
        var conflict = shortcutChoices.Where(c => c.Enabled && c.SelectedIndex > 0 && c.Text.Length == 1)
            .GroupBy(c => c.Text).FirstOrDefault(g => g.Count() > 1);
        shortcutHint.BackColor = SystemInformation.HighContrast ? SystemColors.Control :
            conflict != null ? Color.FromArgb(255, 240, 218) : Color.FromArgb(227, 241, 236);
        shortcutHint.Text = !enabled ? "Shortcuts are off. Your assignments are remembered." :
            conflict != null ? $"Ctrl+Alt+{conflict.Key} is assigned twice. Choose a different letter for one action." :
            hold ? "Toggle edge switching only works with Always or Off." :
            comboBoxLockMachine.SelectedIndex > 0 ? "Other PCs need the same lock shortcut enabled. Double-tap to include this PC." :
            "Choose None to leave an action unassigned.";
    }
}
#endif
