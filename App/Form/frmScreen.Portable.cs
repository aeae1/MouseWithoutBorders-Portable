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
        var receive = new ToolStripMenuItem("Receive copied items…") { Visible = false };
        receive.Click += (_, _) => Core.Clipboard.TryPasteFiles();
        MainMenu.Opening += (_, _) =>
        {
            int paused = DurableTransfers.PausedCount;
            transfers.Text = TransferCenter.HasTransferWarning ? "File Transfers (needs attention)" :
                paused > 0 ? $"File Transfers ({paused} paused)" : "File Transfers";
            receive.Visible = Core.Clipboard.CanPasteFiles;
        };
        MainMenu.Items.Add(receive);
        var received = new ToolStripMenuItem("Open last received folder") { Visible = false };
        received.Click += (_, _) => TransferExplorer.Open(new TransferLocation(TransferExplorer.LastFolder), this);
        MainMenu.Opening += (_, _) => received.Visible = TransferExplorer.LastFolder != null;
        MainMenu.Items.Add(received);

        MainMenu.Items.Add(new ToolStripSeparator());
        MainMenu.Items.Add(menuAbout);
        MainMenu.Items.Add(new ToolStripSeparator());
        MainMenu.Items.Add(menuExit);
    }

    private void RefreshPortableMenu() { }
}

#endif
