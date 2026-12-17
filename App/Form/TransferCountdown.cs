// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// Child HWNDs (including native progress bars and scrollbars) do not bubble
// clicks to Form.Click. Observe the UI thread only while this window counts down.
internal sealed class TransferCountdown : TableLayoutPanel, IMessageFilter
{
    private readonly Label notice = new() { Name = "closeNotice", AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
    private readonly Button keep = new() { Name = "keepOpen", Text = "Keep open", AutoSize = true, Anchor = AnchorStyles.Right };
    private long? started;
    private bool pinned;

    internal TransferCountdown()
    {
        Name = "transferCountdown";
        Dock = DockStyle.Bottom;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(8, 2, 8, 2);
        ColumnCount = 2;
        RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Controls.Add(notice, 0, 0);
        Controls.Add(keep, 1, 0);
        keep.Click += (_, _) => KeepOpen();
        Visible = false;
    }

    internal bool ShouldClose(bool ready, long now)
    {
        if (!ready) { ResetTimer(); return false; }
        if (pinned)
        {
            notice.Text = "This window will stay open until you close it.";
            keep.Visible = false;
            Visible = true;
            return false;
        }
        if (!started.HasValue)
        {
            started = now;
            Application.AddMessageFilter(this);
        }
        long remaining = 10 - (now - started.Value) / 1000;
        if (remaining <= 0) { ResetTimer(); return true; }
        notice.Text = $"Closing in {remaining} {(remaining == 1 ? "second" : "seconds")}. Click anywhere in this window to keep it open.";
        Visible = true;
        return false;
    }

    internal void ResetTimer()
    {
        if (started.HasValue) Application.RemoveMessageFilter(this);
        started = null;
        Visible = false;
    }

    private void KeepOpen()
    {
        if (!started.HasValue) return;
        Application.RemoveMessageFilter(this);
        started = null;
        pinned = true;
        // Keep the layout stable until the current click reaches its original target.
        notice.Text = "This window will stay open until you close it.";
    }

    public bool PreFilterMessage(ref Message m)
    {
        // Client and non-client mouse buttons, double-clicks, extra buttons, touch and pen.
        if (started.HasValue && m.Msg is (0x201 or 0x203 or 0x204 or 0x206 or 0x207 or 0x209 or 0x20B or 0x20D
            or 0xA1 or 0xA3 or 0xA4 or 0xA6 or 0xA7 or 0xA9 or 0xAB or 0xAD or 0x246 or 0x242)
            && FindForm() is { } owner && Control.FromChildHandle(m.HWnd)?.FindForm() == owner)
            KeepOpen();
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && started.HasValue) { Application.RemoveMessageFilter(this); started = null; }
        base.Dispose(disposing);
    }
}
