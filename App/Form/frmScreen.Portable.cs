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
            ToolTipText = "Choose how the pointer disappears on this PC at the next crossing. Restarting MWB resets it to A.",
        };
        menu.DropDown.ShowItemToolTips = true;
        var stats = new ToolStripLabel { Name = "cursorTestStats" };
        AddChoice(CursorMode.Standard, "A · Standard",
            "Use the usual top-center position. Choose A at any time to return to the stable behavior.");
        AddChoice(CursorMode.Early, "B · Early cover",
            "Keep the usual position and ask MWB to hide the pointer sooner.");
        AddChoice(CursorMode.Edge4, "C · Edge (4 px)",
            "Hide the pointer 4 pixels inside the edge you crossed.");
        AddChoice(CursorMode.Edge16, "D · Edge (16 px)",
            "Hide the pointer 16 pixels inside the edge you crossed.");
        AddChoice(CursorMode.Freeze, "E · Freeze at exit",
            "Hide the pointer where it stopped on this PC. The pointer on the other PC keeps moving.");
        AddChoice(CursorMode.Hybrid, "F · Hybrid",
            "Use the 4-pixel edge when the mouse is attached to this PC. Otherwise, hide the pointer in place.");

        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(stats);

        void AddChoice(CursorMode mode, string label, string hint)
        {
            var choice = new ToolStripMenuItem(label)
            {
                Name = "cursorTest" + mode,
                Tag = mode,
                ToolTipText = hint,
            };
            choice.Click += (_, _) =>
            {
                CursorTrial.Mode = mode;
                RefreshChoices();
            };
            menu.DropDownItems.Add(choice);
        }

        void RefreshChoices()
        {
            var selected = CursorTrial.Mode;
            foreach (ToolStripItem item in menu.DropDownItems)
            {
                if (item is ToolStripMenuItem choice && choice.Tag is CursorMode mode)
                    choice.Checked = mode == selected;
            }
            stats.Text = CursorTrial.Stats;
        }

        menu.DropDownOpening += (_, _) => RefreshChoices();
        RefreshChoices();
        return menu;
    }

    private void RefreshPortableMenu() { }
}

#endif
