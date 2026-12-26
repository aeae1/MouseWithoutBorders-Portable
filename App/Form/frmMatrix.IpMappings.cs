// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private void ConfigureIpMappings()
    {
        groupBoxDNS.Visible = pictureBoxMouseWithoutBorders.Visible = textBoxDNS.Visible = false;
        var tab = tabPageAdvancedSettings;
        tab.AutoScroll = false;
        tab.Padding = new Padding(Math.Max(6, Font.Height / 2));
        bool hasPolicy = Setting.Values.Name2IpPolicyListIsGpoConfigured;
        var panel = new TableLayoutPanel
        {
            Name = "ipMappingsLayout", Dock = DockStyle.Fill, ColumnCount = 1, RowCount = hasPolicy ? 5 : 4,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, hasPolicy ? 60 : 100));
        if (hasPolicy) panel.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        int gap = Math.Max(3, Font.Height / 3);
        const string example = "OFFICE-PC 192.168.1.20";
        var title = new Label
        {
            AutoSize = true, Text = "IP address mappings" + (Setting.Values.Name2IpIsGpoConfigured ? " [Managed]" : ""),
            ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.DarkGreen,
        };
        var instructions = new Label
        {
            Name = "mappingInstructions", AutoSize = true, Dock = DockStyle.Fill,
            Text = "Most PCs connect automatically. If MWB can't find a PC, enter its name and local IP address, one PC per line."
                + Environment.NewLine + "Example   " + example,
            Margin = new Padding(3, gap, 3, gap),
        };
        panel.Controls.Add(title, 0, 0);
        panel.Controls.Add(instructions, 0, 1);

        const string details = "Use the exact name from Machine Setup and the PC's local IP address, separated by a space.\n"
            + "Example   " + example + "\n\nFind the IPv4 address in that PC's Windows network settings. "
            + "If it changes, update the entry here. A DHCP reservation on your router can keep the address the same.";
        toolTip.SetToolTip(textBoxMachineName2IP, details);
        toolTip.SetToolTip(instructions, details);
        PrepareMappingEditor(textBoxMachineName2IP);
        panel.Controls.Add(textBoxMachineName2IP, 0, 2);

        if (hasPolicy)
        {
            // Keep the administrator list read-only and inside the same height budget.
            groupBoxName2IPPolicyList.Text = "Administrator mappings (read-only)";
            groupBoxName2IPPolicyList.Dock = DockStyle.Fill;
            PrepareMappingEditor(textBoxMachineName2IPPolicyList);
            panel.Controls.Add(groupBoxName2IPPolicyList, 0, 3);
        }

        checkBoxReverseLookup.Text = "Check computer names against DNS" + (Setting.Values.ReverseLookupIsGpoConfigured ? " [Managed]" : "");
        checkBoxReverseLookup.ResetFont();
        checkBoxReverseLookup.Margin = new Padding(3, gap, 3, 0);
        SetOptionTip(checkBoxReverseLookup, "Off", "Ask the network's name service (DNS) to check that an IP address matches the expected PC name. "
            + "Some home networks have no matching DNS records, so enabling this check can prevent a connection.");
        panel.Controls.Add(checkBoxReverseLookup, 0, panel.RowCount - 1);
        tab.Controls.Add(panel);
        RegisterDisabledOptionTips(panel);
    }

    // Toggling TextBox.ScrollBars recreates the native edit control and clears undo.
    // Show only the existing bar, measuring display lines so wrapped entries count.
    [DllImport("user32.dll")]
    private static extern bool ShowScrollBar(IntPtr window, int bar, bool show);

    internal static void PrepareMappingEditor(TextBox box)
    {
        const int SB_VERT = 1, EM_GETLINECOUNT = 0x00BA;
        box.AutoSize = false;
        box.Dock = DockStyle.Fill;
        box.ResetFont();
        bool adjusting = false;
        void RefreshBar(object sender, EventArgs args)
        {
            if (adjusting || !box.IsHandleCreated || !box.Visible || box.ClientSize.Height <= 0) return;
            adjusting = true;
            try
            {
                int lines = (int)NativeMethods.SendMessage(box.Handle, EM_GETLINECOUNT, IntPtr.Zero, IntPtr.Zero);
                int lineHeight = box.Font.Height;
                if (lines > 1)
                {
                    int next = box.GetFirstCharIndexFromLine(1);
                    if (next > 0 && next < box.TextLength)
                    {
                        int step = box.GetPositionFromCharIndex(next).Y - box.GetPositionFromCharIndex(0).Y;
                        if (step > 0) lineHeight = step;
                    }
                }
                ShowScrollBar(box.Handle, SB_VERT, lines > box.ClientSize.Height / lineHeight);
            }
            finally { adjusting = false; }
        }
        box.HandleCreated += RefreshBar;
        box.VisibleChanged += RefreshBar;
        box.ClientSizeChanged += RefreshBar;
        box.FontChanged += RefreshBar;
        box.TextChanged += RefreshBar;
        RefreshBar(null, EventArgs.Empty);
    }
}
#endif
