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
        MainMenu.ShowItemToolTips = true;
        MainMenu.Items.Add(CursorTestMenu());
        MainMenu.Items.Add(menuAbout);
        MainMenu.Items.Add(new ToolStripSeparator());
        MainMenu.Items.Add(menuExit);
    }

    internal static ToolStripMenuItem CursorTestMenu()
    {
        var menu = new ToolStripMenuItem("Cursor test")
        {
            Name = "cursorTest",
            ToolTipText = "Compare how the pointer disappears on this PC. Restarting MWB resets the choice to A.",
        };
        var standard = new ToolStripMenuItem("A · Standard")
        {
            Name = "cursorTestStandard",
            ToolTipText = "Use the usual cursor behavior on this PC. Choose A to switch back at any time.",
        };
        var early = new ToolStripMenuItem("B · Early cover")
        {
            Name = "cursorTestEarly",
            ToolTipText = "Prepare the invisible cursor earlier to reduce the flash when you leave this screen.",
        };
        menu.DropDownItems.Add(standard);
        menu.DropDownItems.Add(early);
        menu.DropDown.ShowItemToolTips = true;

        void RefreshChecks()
        {
            bool useEarly = CursorTrial.Early;
            standard.Checked = !useEarly;
            early.Checked = useEarly;
        }

        standard.Click += (_, _) => { CursorTrial.Early = false; RefreshChecks(); };
        early.Click += (_, _) => { CursorTrial.Early = true; RefreshChecks(); };
        menu.DropDownOpening += (_, _) => RefreshChecks();
        RefreshChecks();
        return menu;
    }

    private void RefreshPortableMenu() { }
}

#endif
