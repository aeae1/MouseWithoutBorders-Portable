// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// A native message box can outlive a clipboard offer. This dialog only
// stays open while the exact copy, local clipboard and peer remain valid.
internal sealed class ReceiveFilesDialog : System.Windows.Forms.Form
{
    private readonly Timer expiry = new() { Interval = 250 };

    internal ReceiveFilesDialog(string peer, int count, string folder, Func<bool> current, bool trayOnly)
    {
        Text = "File Transfers";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = trayOnly ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        ShowInTaskbar = TopMost = trayOnly;
        MinimizeBox = MaximizeBox = ShowIcon = false;
        var theme = TransferTheme.Windows();
        BackColor = theme.Canvas;
        ForeColor = theme.Text;
        HandleCreated += (_, _) => theme.ApplyTitle(this);
        var body = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            ColumnCount = 1, RowCount = 3, Padding = new Padding(20, 16, 20, 16)
        };
        var items = count == 1 ? "1 copied item" : $"{count} copied items";
        body.Controls.Add(new Label
        {
            Text = $"Receive {items} from {peer}?\nFolders include their contents.\n\nSave to",
            UseMnemonic = false, AutoSize = true, MaximumSize = new Size(420, 0)
        });
        body.Controls.Add(new TextBox
        {
            Text = folder, ReadOnly = true, Multiline = true, WordWrap = true,
            ScrollBars = ScrollBars.Vertical, TabStop = false, Size = new Size(400, 54),
            BackColor = theme.Surface, ForeColor = theme.Text, Margin = new Padding(3, 4, 3, 16)
        });
        var buttons = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.None, AutoSize = true, WrapContents = false, Margin = Padding.Empty
        };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(12, 4, 12, 4) };
        var receive = new Button { Text = "Receive", DialogResult = DialogResult.OK, AutoSize = true, Padding = cancel.Padding };
        theme.Style(cancel);
        theme.Style(receive);
        receive.ForeColor = theme.Blue;
        CancelButton = cancel;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(receive);
        body.Controls.Add(buttons);
        Controls.Add(body);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        expiry.Tick += (_, _) => { if (!current()) DialogResult = DialogResult.Cancel; };
        Shown += (_, _) =>
        {
            if (!current()) { DialogResult = DialogResult.Cancel; return; }
            Activate();
            cancel.Focus();
            expiry.Start();
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) expiry.Dispose();
        base.Dispose(disposing);
    }
}
