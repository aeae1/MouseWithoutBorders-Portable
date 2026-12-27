// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseWithoutBorders;

/// <summary>
/// Displays the small diagnostic report without changing the clipboard unless
/// the user explicitly asks to copy it.
/// </summary>
internal sealed class MiniLogForm : System.Windows.Forms.Form
{
    private static MiniLogForm activeForm;
    private readonly Label titleLabel;
    private readonly Label descriptionLabel;
    private readonly TextBox logTextBox;
    private readonly Button testButton;
    private readonly Button transferButton;
    private readonly Button copyButton;
    private bool arranging;

    internal static void ShowOrActivate(IWin32Window owner, string miniLog)
    {
        if (activeForm is null || activeForm.IsDisposed)
        {
            activeForm = new MiniLogForm(miniLog);
            activeForm.FormClosed += ActiveForm_FormClosed;
            activeForm.Show(owner);
            return;
        }

        activeForm.logTextBox.Text = miniLog ?? string.Empty;
        if (activeForm.WindowState == FormWindowState.Minimized)
        {
            activeForm.WindowState = FormWindowState.Normal;
        }

        activeForm.BringToFront();
        activeForm.Activate();
    }

    internal MiniLogForm(string miniLog)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(700, 561);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        MinimumSize = new Size(500, 350);
        Opacity = 1D;
        Padding = new Padding(12);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Mouse Without Borders — Diagnostic Log";

        StandaloneBranding.Apply(this);

        titleLabel = new Label
        {
            AutoSize = true,
            Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold),
            Text = "Diagnostic Log",
        };

        descriptionLabel = new Label
        {
            UseMnemonic = false,
            Text = "Copy all can share PC names, IP addresses and paths with connected PCs. The key is redacted.",
        };

        logTextBox = new TextBox
        {
            Font = new Font(FontFamily.GenericMonospace, 9F),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            ShortcutsEnabled = true,
            Text = miniLog ?? string.Empty,
            WordWrap = false,
        };

        testButton = new Button
        {
            Name = "testClipboard",
            Text = "&Test clipboard…",
            UseVisualStyleBackColor = true,
        };
        testButton.Click += (_, _) => ClipboardTestForm.Open(this);

        transferButton = new Button
        {
            Name = "testTransfers",
            Text = "Test trans&fers…",
            UseVisualStyleBackColor = true,
        };
        transferButton.Click += (_, _) => TransferTestForm.Open(this);

        copyButton = new Button
        {
            Name = "copyAll",
            Text = "Copy &all",
            UseVisualStyleBackColor = true,
        };
        copyButton.Click += CopyButton_Click;

        Controls.Add(titleLabel);
        Controls.Add(descriptionLabel);
        Controls.Add(logTextBox);
        Controls.Add(testButton);
        Controls.Add(transferButton);
        Controls.Add(copyButton);
        ResumeLayout(true);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (arranging || Disposing || IsDisposed) return;
        arranging = true;
        try
        {
            base.OnLayout(e);
            if (copyButton?.Parent != this) return;

            // Measure the captions independently of the previous bounds. A
            // GrowOnly button's preferred size can include its current size.
            var area = new Rectangle(Padding.Left, Padding.Top,
                ClientSize.Width - Padding.Horizontal, ClientSize.Height - Padding.Vertical);
            // Large text on an unscaled display can need a second row.
            // Keep its margins compact enough for the log to remain usable.
            int gap = Math.Max(6, Math.Min(Font.Height * 2 / 5, Padding.Left / 2));
            static Size Caption(Button button) =>
                TextRenderer.MeasureText(button.Text.Replace("&", string.Empty), button.Font);
            Size test = Caption(testButton);
            Size transfer = Caption(transferButton);
            Size copy = Caption(copyButton);
            int height = Math.Max(transfer.Height, Math.Max(test.Height, copy.Height)) + 2 * gap + 2;
            int testWidth = Math.Max(test.Width + 3 * gap, LogicalToDeviceUnits(134));
            int transferWidth = Math.Max(transfer.Width + 3 * gap, LogicalToDeviceUnits(134));
            int copyWidth = Math.Max(copy.Width + 3 * gap, LogicalToDeviceUnits(86));
            int bottom = area.Bottom - height;
            bool stack = testWidth + transferWidth + copyWidth + 2 * gap > area.Width;
            bool split = testWidth + transferWidth + gap > area.Width;
            testButton.SetBounds(area.Left, stack ? bottom - height - gap : bottom, testWidth, height);
            transferButton.SetBounds(split ? area.Left : testButton.Right + gap, split ? bottom : testButton.Top,
                transferWidth, height);
            copyButton.SetBounds(area.Right - copyWidth, bottom, copyWidth, height);

            titleLabel.Location = area.Location;
            int width = Math.Max(1, area.Width);
            int descriptionHeight = descriptionLabel.GetPreferredSize(new Size(width, 0)).Height;
            descriptionLabel.SetBounds(area.Left, titleLabel.Bottom + gap, width, descriptionHeight + 2);
            int top = descriptionLabel.Bottom + gap;
            logTextBox.SetBounds(area.Left, top, width, Math.Max(0, testButton.Top - gap - top));
        }
        finally { arranging = false; }
    }

    private void CopyButton_Click(object sender, EventArgs e)
    {
        try
        {
            // The helper ignores clipboard changes from this process to prevent echoes.
            Core.Clipboard.CopyUserText(logTextBox.Text);
        }
        catch (Exception ex) when (ex is ExternalException or System.Threading.ThreadStateException or ArgumentException)
        {
            _ = MessageBox.Show(
                this,
                "The mini log could not be copied to the clipboard.\r\n\r\n" + ex.Message,
                "Copy failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private static void ActiveForm_FormClosed(object sender, FormClosedEventArgs e)
    {
        activeForm = null;
    }
}
