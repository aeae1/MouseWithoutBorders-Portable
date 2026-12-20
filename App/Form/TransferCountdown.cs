// Licensed under the MIT license.
using System;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// Child HWNDs (including native progress bars and scrollbars) do not bubble
// clicks to Form.Click. Observe the UI thread only while this window counts down.
internal sealed class TransferCountdown : Label, IMessageFilter
{
    private long? started;
    private bool pinned;

    internal TransferCountdown()
    {
        Name = "transferCountdown";
        Dock = DockStyle.Bottom;
        AutoSize = false;
        UseMnemonic = false;
        Padding = new Padding(12, 6, 12, 6);
        Visible = false;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitNotice();
    }

    private void FitNotice()
    {
        if (Text.Length == 0 || Width <= Padding.Horizontal) return;
        int needed = TextRenderer.MeasureText(Text, Font, new System.Drawing.Size(Width - Padding.Horizontal, 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Padding.Vertical;
        if (Height != needed) Height = needed;
    }

    internal bool ShouldClose(bool ready, long now)
    {
        if (!ready) { ResetTimer(); return false; }
        if (pinned)
        {
            if (Control.MouseButtons == MouseButtons.None) Visible = false;
            return false;
        }
        if (!started.HasValue)
        {
            started = now;
            Application.AddMessageFilter(this);
        }
        long remaining = 10 - (now - started.Value) / 1000;
        if (remaining <= 0) { ResetTimer(); return true; }
        Text = $"Closing in {remaining} {(remaining == 1 ? "second" : "seconds")}. Click anywhere in this window to keep it open.";
        FitNotice();
        Visible = true;
        return false;
    }

    internal void ResetTimer()
    {
        if (started.HasValue) Application.RemoveMessageFilter(this);
        started = null;
        Text = string.Empty;
        Visible = false;
    }

    // Clicking pins just this showing of the reusable transfer window.
    internal void EndShowing()
    {
        ResetTimer();
        pinned = false;
    }

    internal void KeepOpen()
    {
        if (!started.HasValue) return;
        Application.RemoveMessageFilter(this);
        started = null;
        pinned = true;
        // Keep the layout stable until the current click reaches its original target.
        Text = string.Empty;
        if (Control.MouseButtons == MouseButtons.None) Visible = false;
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
