// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// Preserve Button's native focus, automation, click and keyboard behavior.
internal sealed class TransferButton : Button
{
    private const TextFormatFlags Centered = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
    private readonly FrmMatrix owner;
    private readonly ToolTip hints;
    private readonly Timer pulse = new() { Interval = 50 };
    private Font statsFont;
    private TransferSignal signal;
    private string stats = "";
    private bool hovered;
    private bool pressed;

    internal TransferButton(FrmMatrix owner, ToolTip hints)
    {
        this.owner = owner;
        this.hints = hints;
        DoubleBuffered = true;
        hints.SetToolTip(this, Hint);
        pulse.Tick += (_, _) => Invalidate();
        owner.Resize += CheckVisibility;
        VisibleChanged += CheckVisibility;
    }

    private string Hint => signal switch
    {
        TransferSignal.Active => "Transferring files. Click to view progress.",
        TransferSignal.Failed => "A file transfer failed. Click to review transfers.",
        _ => "Show or restore the transfer window.",
    };

    private bool CanShow => IsHandleCreated && Visible && owner.WindowState != FormWindowState.Minimized
        && !Disposing && !IsDisposed && !owner.Disposing;

    private void CheckVisibility(object sender, EventArgs e)
    {
        if (!CanShow) pulse.Stop();
        else RefreshActivity();
    }

    // Called by the existing Settings timer. Paint/animation never query transfers.
    internal void RefreshActivity()
    {
        if (!CanShow) return;
        var activity = TransferCenter.Activity;
        Display(activity.Signal, activity.ButtonText);
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, out int result, uint flags);

    internal bool Pulsing => pulse.Enabled;

    internal void Display(TransferSignal next, string details)
    {
        const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
        bool animate = next == TransferSignal.Active && CanShow && !SystemInformation.HighContrast
            && SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out int enabled, 0) && enabled != 0;
        if (Pulsing == animate && signal == next && stats == details) return;
        pulse.Enabled = animate;
        if (signal != next)
        {
            signal = next;
            hints.SetToolTip(this, Hint);
        }
        stats = details;
        AccessibleDescription = string.IsNullOrEmpty(stats) ? Hint : Hint + " " + stats;
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        statsFont?.Dispose();
        statsFont = null;
        base.OnFontChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e) { hovered = true; base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; base.OnMouseDown(e); }
    protected override void OnMouseCaptureChanged(EventArgs e) { pressed = false; base.OnMouseCaptureChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (signal == TransferSignal.Idle || !Enabled)
        {
            base.OnPaint(e);
            return;
        }

        var g = e.Graphics;
        bool failure = signal == TransferSignal.Failed;
        bool contrast = SystemInformation.HighContrast;
        Color ink = contrast ? SystemColors.ControlText : failure ? Color.FromArgb(130, 19, 34) : Color.FromArgb(3, 68, 116);
        Color line = contrast ? ink : failure ? Color.FromArgb(191, 32, 49) : Color.FromArgb(0, 107, 196);
        Color surface = contrast ? SystemColors.Control : failure ? Color.FromArgb(255, 228, 228) : Color.FromArgb(216, 239, 255);
        int glow = Pulsing ? (int)(24 + 23 * Math.Sin(Environment.TickCount64 % 2300 * Math.Tau / 2300)) : 0;
        int tint = hovered ? (pressed ? 42 : 18) : 0;
        g.Clear(surface);
        using var brush = new SolidBrush(Color.FromArgb(glow / 2 + tint, line));
        g.FillRectangle(brush, ClientRectangle);
        ControlPaint.DrawBorder(g, ClientRectangle, line, ButtonBorderStyle.Solid);
        // Keep the pulse inside the hit target so it never paints over a tab.
        if (glow > 0)
        {
            int depth = Math.Max(2, Font.Height / 4);
            using var halo = new Pen(line);
            for (int i = 1; i <= depth; i++)
            {
                halo.Color = Color.FromArgb(glow * 2 * (depth + 1 - i) / depth, line);
                g.DrawRectangle(halo, i, i, Width - 1 - 2 * i, Height - 1 - 2 * i);
            }
        }

        statsFont ??= new Font(Font.FontFamily, Math.Max(6f, Font.SizeInPoints * .74f), FontStyle.Bold);
        int small = string.IsNullOrEmpty(stats) ? 0 : statsFont.Height;
        int top = Math.Max(1, (Height - Font.Height - small) / 2);
        int label = TextRenderer.MeasureText(g, Text, Font, Size.Empty, Centered).Width;
        int icon = Math.Max(0, Math.Min(Font.Height * 3 / 4, Width - label - 6));
        int x = (Width - label - icon) / 2;
        var title = new Rectangle(x + icon, top, label, Font.Height);
        TextRenderer.DrawText(g, Text, Font, title, ink, Centered);
        if (icon >= 6)
        {
            var mark = new Rectangle(x, top, icon - 2, Font.Height);
            if (failure)
            {
                int size = mark.Width;
                var circle = new Rectangle(x, mark.Top + (mark.Height - size) / 2, size, size);
                var smoothing = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var badge = new SolidBrush(line);
                g.FillEllipse(badge, circle);
                g.SmoothingMode = smoothing;
                TextRenderer.DrawText(g, "!", statsFont, mark, contrast ? surface : Color.White, Centered);
            }
            else DrawArrows(g, mark, line);
        }
        if (small > 0)
        {
            var row = new Rectangle(2, title.Bottom, Width - 4, Math.Max(1, Height - title.Bottom - 1));
            string text = stats;
            if (TextRenderer.MeasureText(g, text, statsFont, Size.Empty, Centered).Width > row.Width)
                text = text.Replace(" · ETA ", " · ~", StringComparison.Ordinal);
            if (TextRenderer.MeasureText(g, text, statsFont, Size.Empty, Centered).Width > row.Width)
                text = text.Replace(" ", "", StringComparison.Ordinal);
            TextRenderer.DrawText(g, text, statsFont, row, ink, Centered | TextFormatFlags.EndEllipsis);
        }
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2), ink, surface);
    }

    private static void DrawArrows(Graphics g, Rectangle box, Color color)
    {
        float tip = Math.Max(2, box.Width / 4f);
        float y = box.Top + box.Height / 2f;
        using var pen = new Pen(color, Math.Max(1, box.Height / 12f));
        g.DrawLine(pen, box.Left, y - tip, box.Right, y - tip);
        g.DrawLine(pen, box.Right, y - tip, box.Right - tip, y - 2 * tip);
        g.DrawLine(pen, box.Right, y - tip, box.Right - tip, y);
        g.DrawLine(pen, box.Right, y + tip, box.Left, y + tip);
        g.DrawLine(pen, box.Left, y + tip, box.Left + tip, y);
        g.DrawLine(pen, box.Left, y + tip, box.Left + tip, y + 2 * tip);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            owner.Resize -= CheckVisibility;
            VisibleChanged -= CheckVisibility;
            pulse.Dispose();
            statsFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}
#endif
