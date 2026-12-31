// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#if PORTABLE_SINGLE_FILE

using System;
using System.Drawing;
using System.Windows.Forms;

using Microsoft.PowerToys.Settings.UI.Library;

using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private CheckBox checkBoxEnableKeyboardShortcuts;
    internal SetupPage Setup { get; private set; }

    protected override void OnLoad(EventArgs e)
    {
        // Keep Settings in the normal window order even when a transfer opens from the tray.
        TopMost = false;
        base.OnLoad(e);

        LayoutPortableSettingsPages();
        AddScreenEdgesTab();
        AddNetworkTab();
        AddDragLabTab();
        AddPortableSettingsTab();
        AddAboutTab();
        AddFileTransfersButton();
        InitAll();
        ConfigurePortableMachineTiles();
    }

    private TransferButton transfers;

    private void AddFileTransfersButton()
    {
        var tabs = tabControlSetting;
        transfers = new TransferButton(this, toolTip)
        {
            Name = "showFileTransfers", Text = "File Transfers", UseVisualStyleBackColor = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Right, TabIndex = tabs.TabIndex + 1,
        };
        transfers.Click += (_, _) => TransferCenter.Review();

        // Reserve space on the right using the actual native tab rectangles.
        // A fixed pixel offset would overlap Installation or About at larger fonts.
        bool arranging = false;
        // On a desktop narrower than the scaled window, native tab widths
        // and right anchoring can settle *after* the initial SizeChanged.
        // Adjust only the button, never the window, on a later tab switch.
        void KeepClear()
        {
            if (IsDisposed || Disposing || tabs.TabCount == 0 || !tabs.IsHandleCreated || tabs.Parent != this) return;
            int start = tabs.GetTabRect(tabs.TabCount - 1).Right + 4;
            if (transfers.Left >= start) return;
            int minimum = TextRenderer.MeasureText(transfers.Text, transfers.Font).Width + 4;
            // The native control imposes a minimum width even for a short
            // tab. Re-measure after each abbreviation on a capped desktop.
            if (start + minimum + 2 > ClientSize.Width)
            {
                if (tabs.TabPages["dragLabTab"] is { Text: "Drag Lab" } lab)
                    lab.Text = "Lab";
                start = tabs.GetTabRect(tabs.TabCount - 1).Right + 4;
                if (start + minimum + 2 > ClientSize.Width && tabPageAdvancedSettings.Text == "IP Mappings")
                {
                    tabPageAdvancedSettings.AccessibleName = "IP Mappings";
                    tabPageAdvancedSettings.Text = "IP Map";
                    start = tabs.GetTabRect(tabs.TabCount - 1).Right + 4;
                }
            }
            int left = Math.Min(start, ClientSize.Width - minimum - 2);
            if (left > transfers.Left)
                transfers.SetBounds(left, 0, Math.Max(minimum, transfers.Right - left), transfers.Height);
        }
        void Arrange()
        {
            if (arranging || tabs.TabCount == 0 || !tabs.IsHandleCreated || tabs.Parent != this || WindowState == FormWindowState.Minimized) return;
            arranging = true;
            try
            {
                int gap = Math.Max(4, Font.Height / 3);
                var text = TextRenderer.MeasureText(transfers.Text, transfers.Font);
                int width = text.Width + gap * 4;
                int NeededWidth() => tabs.GetTabRect(tabs.TabCount - 1).Right + gap * 2 + width;
                int needed = NeededWidth();
                // Give Drag Lab room in the existing window before growing it.
                if (needed > ClientSize.Width || needed > Screen.FromControl(this).WorkingArea.Width - (Width - ClientSize.Width))
                {
                    tabPageMain.Text = "Setup";
                    needed = NeededWidth();
                    if (needed > ClientSize.Width && tabs.Padding.X > 3)
                    {
                        // The focus rectangle of a flat native tab clips
                        // the last letter at one pixel of horizontal padding.
                        tabs.Padding = new Point(3, tabs.Padding.Y);
                        needed = NeededWidth();
                    }
                }
                if (ClientSize.Width < needed) ClientSize = new Size(needed, ClientSize.Height);
                if (ClientSize.Width < needed)
                {
                    tabPageMain.Text = "Setup";
                    tabs.Padding = new Point(2, tabs.Padding.Y);
                    gap = 2;
                    width = text.Width + 4;
                }
                int height = Math.Max(text.Height + 4, tabs.DisplayRectangle.Top - 2);
                transfers.SetBounds(ClientSize.Width - gap - width, 0, width, height);
                KeepClear();
            }
            finally { arranging = false; }
        }
        // Reserve both lines once, keeping the same page area even while idle.
        tabs.Padding = new Point(4, 3);
        int originalTop = tabs.DisplayRectangle.Top;
        tabs.Padding = new Point(4, 3 + Math.Max(4, Font.Height / 3));
        int extra = tabs.DisplayRectangle.Top - originalTop;
        if (extra > 0) ClientSize = new Size(ClientSize.Width, ClientSize.Height + extra);
        Controls.Add(transfers);
        transfers.BringToFront();
        tabs.SizeChanged += (_, _) => Arrange();
        tabs.FontChanged += (_, _) => Arrange();
        tabs.HandleCreated += (_, _) => Arrange();
        DpiChanged += (_, _) => Arrange();
        Shown += (_, _) => Arrange();
        tabs.SelectedIndexChanged += (_, _) => KeepClear();
        Arrange();
        if (IsHandleCreated) BeginInvoke((Action)KeepClear);
    }

    private void ConfigurePortableMachineTiles()
    {
        if (Setup != null) return;

        foreach (Machine machine in machines) machine.ConfigurePortableArtwork();
        AllowDrop = false;
        DoubleBuffered = true;
        checkBoxTwoRow.CheckedChanged -= CheckBoxTwoRow_CheckedChanged;
        groupBoxKeySetup.Visible = groupBoxMachineMatrix.Visible = false;
        matrixSurface = new MatrixSurface(this);
        Setup = new SetupPage(this);
        Setup.Initialize();
        RefreshMatrixConnections();
    }

    private static string PortableHotkeyText(HotkeySettings hotkey)
    {
        return hotkey == null || hotkey.IsEmpty() || hotkey.Code < 'A' || hotkey.Code > 'Z'
            ? "None"
            : ((char)hotkey.Code).ToString();
    }

    private static HotkeySettings PortableCtrlAltHotkey(string selection)
    {
        if (string.IsNullOrWhiteSpace(selection)
            || selection.Contains("Disable", StringComparison.OrdinalIgnoreCase)
            || selection.Contains("None", StringComparison.OrdinalIgnoreCase))
        {
            return new HotkeySettings();
        }

        char key = char.ToUpperInvariant(selection[0]);
        return key is >= 'A' and <= 'Z'
            ? new HotkeySettings(false, true, true, false, key)
            : new HotkeySettings();
    }

    private void InstallPortableCopyButton_Click(object sender, EventArgs e)
    {
        if (!PortableApplication.PromptToInstallCurrentPortableCopy(this))
        {
            Hide();
            Common.MainForm?.Quit(cleanup: true, isFormClosing: false);
        }
    }
}

#endif
