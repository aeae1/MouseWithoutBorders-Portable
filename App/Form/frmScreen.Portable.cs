// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.

#if PORTABLE_SINGLE_FILE

using System;
using System.Windows.Forms;

using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmScreen
{
    private void InitializePortableMenu()
    {
        MainMenu.Items.Clear();
        MainMenu.Items.Add(menuMachineMatrix);
        var stopAll = new ToolStripMenuItem("Stop controlling all PCs") { Visible = false };
        MainMenu.Opening += (_, _) => stopAll.Visible = Common.DesMachineID == ID.ALL;
        // Queue the change with physical input so a late key-down cannot
        // arrive behind the releases for this mode.
        stopAll.Click += (_, _) => Common.DoSomethingInTheInputCallbackThread(() =>
        {
            if (Common.DesMachineID == ID.ALL) MachineStuff.SwitchToMultipleMode(false, true);
        }, blocking: false);
        MainMenu.Items.Add(stopAll);
        var transfers = new ToolStripMenuItem("File Transfers");
        transfers.Click += (_, _) => TransferCenter.Review();
        MainMenu.Items.Add(transfers);
        MainMenu.Opening += (_, _) =>
        {
            int paused = DurableTransfers.PausedCount;
            transfers.Text = TransferCenter.HasTransferWarning ? "File Transfers (needs attention)" :
                paused > 0 ? $"File Transfers ({paused} paused)" : "File Transfers";
        };
        var received = new ToolStripMenuItem("Open last received folder") { Visible = false };
        received.Click += (_, _) => TransferExplorer.Open(new TransferLocation(TransferExplorer.LastFolder), this);
        MainMenu.Opening += (_, _) => received.Visible = TransferExplorer.LastFolder != null;
        MainMenu.Items.Add(received);

        MainMenu.Items.Add(new ToolStripSeparator());
        MainMenu.Items.Add(CursorTestMenu());
        MainMenu.Items.Add(menuAbout);
        MainMenu.Items.Add(new ToolStripSeparator());
        MainMenu.Items.Add(menuExit);
    }

    internal static ToolStripMenuItem CursorTestMenu()
    {
        var menu = new ToolStripMenuItem("Cursor test")
        {
            ToolTipText = "Applies on this PC at the next crossing. Restarting restores A.",
        };
        menu.DropDown.ShowItemToolTips = true;
        var standard = new ToolStripMenuItem("A · Standard")
        {
            Name = "cursorTestStandard",
            ToolTipText = "Park at the top center as in 1.4.3.",
        };
        var bottom = new ToolStripMenuItem("G · Bottom center")
        {
            Name = "cursorTestBottom",
            ToolTipText = "Park on the last row so most of the arrow extends below the screen.",
        };
        menu.DropDownItems.Add(standard);
        menu.DropDownItems.Add(bottom);
        void RefreshChecks()
        {
            bool available = Common.HasBottomEdge(MachineStuff.PrimaryScreenBounds, MachineStuff.DesktopBounds);
            bool enabled = Class.Setting.Values.HideMouse;
            bottom.Enabled = enabled && available;
            bottom.Checked = bottom.Enabled && Common.BottomParking;
            standard.Checked = !bottom.Checked;
            bottom.Text = !enabled ? "G · Enable Hide mouse at screen edge first" :
                !available ? "G · Another display extends lower" : "G · Bottom center";
        }
        standard.Click += (_, _) => { Common.BottomParking = false; RefreshChecks(); };
        bottom.Click += (_, _) => { Common.BottomParking = true; RefreshChecks(); };
        menu.DropDownOpening += (_, _) => RefreshChecks();
        RefreshChecks();
        return menu;
    }

    private void RefreshPortableMenu() { }
}

#endif
