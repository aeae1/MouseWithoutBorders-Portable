// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private void AddAboutTab()
    {
        var tab = new TabPage { Text = "About", Name = "aboutTab", BackColor = tabPageOther.BackColor };
        int gap = Math.Max(6, Font.Height / 2);
        var content = new SettingsStack { Padding = new Padding(gap * 2) };
        var heading = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2 };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int size = Font.Height * 4;
        var logo = new PictureBox
        {
            Size = new Size(size, size), SizeMode = PictureBoxSizeMode.Zoom,
            Image = StandaloneBranding.CreateProductIconBitmap(new Size(128, 128)),
            Margin = new Padding(0, 0, gap * 2, 0), TabStop = false,
        };
        var headingFont = new Font(Font.FontFamily, Font.SizeInPoints * 1.35f, FontStyle.Bold);
        var title = new Label
        {
            Text = "Mouse Without Borders", ForeColor = Color.DarkGreen, AutoSize = true,
            Font = headingFont,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
        };
        var version = new Label
        {
            Name = "aboutVersion", AutoSize = true,
            Text = $"Portable   ·   Version {Application.ProductVersion}   ·   {RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}",
        };
        logo.Disposed += (_, _) => logo.Image?.Dispose();
        title.Disposed += (_, _) => headingFont.Dispose();
        heading.Controls.Add(logo, 0, 0);
        heading.SetRowSpan(logo, 2);
        heading.Controls.Add(title, 1, 0);
        heading.Controls.Add(version, 1, 1);
        content.Add(heading);

        linkLabelHelp.Padding = new Padding(0, gap * 2, 0, 0);
        toolTip.SetToolTip(linkLabelHelp, StandaloneProduct.ProjectUrl);
        content.Add(linkLabelHelp);
        content.Add(Explanation("Open the project on GitHub for setup instructions, release notes and support."));

        var check = SettingsButton("Check for updates");
        check.Name = "aboutCheckUpdates";
        var result = new LinkLabel { Name = "aboutUpdateResult", AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
        FrmAbout.BindUpdateCheck(this, check, result);
        var updates = Actions(check, result);
        updates.Padding = new Padding(0, gap, 0, 0);
        content.Add(updates);
        content.Add(Explanation("Updates are downloaded and installed manually."));

        var credit = Explanation("Created by Truong Do and developed by Microsoft and PowerToys contributors. "
            + "This unofficial portable edition is maintained by aeae1.");
        credit.Padding = new Padding(0, gap * 2, 0, 0);
        content.Add(credit);
        HostStack(tab, content);
        tabControlSetting.TabPages.Add(tab);
    }
}
#endif
