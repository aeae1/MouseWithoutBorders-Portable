// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MouseWithoutBorders;

// Read the per-user Windows app theme on window creation and setting changes,
// never on the progress timer. Respect high contrast throughout the window.
internal readonly record struct TransferTheme(bool Dark, bool Contrast)
{
    internal static TransferTheme Windows()
    {
        if (SystemInformation.HighContrast) return new(false, true);
        try
        {
            return new(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0, false);
        }
        catch (Exception) { return new(false, false); }
    }

    private Color Pick(Color system, int light, int dark) => Contrast ? system : Color.FromArgb((Dark ? dark : light) | unchecked((int)0xff000000));
    internal Color Canvas => Pick(SystemColors.Window, 0xffffff, 0x20272e);
    internal Color Text => Pick(SystemColors.WindowText, 0x1c2932, 0xf0f6fa);
    internal Color Secondary => Pick(SystemColors.WindowText, 0x506371, 0xc1cdd7);
    internal Color Border => Pick(SystemColors.WindowText, 0xd6e1e7, 0x43515b);
    internal Color Surface => Pick(SystemColors.Window, 0xf4f7f9, 0x28333d);
    internal Color Green => Pick(SystemColors.WindowText, 0x00785a, 0x74e6bc);
    internal Color Blue => Pick(SystemColors.WindowText, 0x2458ba, 0xa9ceff);
    internal Color Amber => Pick(SystemColors.WindowText, 0x9b5200, 0xffc57a);
    internal Color Error => Pick(SystemColors.WindowText, 0xb93326, 0xffada6);
    internal Color Tint(bool sending) => sending ? Pick(SystemColors.Window, 0xeaf2ff, 0x243b55) : Pick(SystemColors.Window, 0xe6f6ef, 0x193e38);
    internal Color Fill => Pick(SystemColors.WindowText, 0x00a571, 0x47d6a8);
    internal void Style(Button button, bool outline = true)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = outline ? 1 : 0;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.MouseOverBackColor = Contrast ? SystemColors.Window : Tint(true);
        button.BackColor = outline ? Canvas : Color.Empty;
        button.ForeColor = Text;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int enabled, int size);

    internal void ApplyTitle(Control window)
    {
        if (!window.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18985)) return;
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(window.Handle, 20, ref dark, sizeof(int));
    }
}

internal sealed class ClearTransfersDialog : System.Windows.Forms.Form
{
    internal ClearTransfersDialog()
    {
        Text = "File Transfers";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = ShowIcon = MinimizeBox = MaximizeBox = false;
        var palette = TransferTheme.Windows();
        BackColor = palette.Canvas;
        ForeColor = palette.Text;
        HandleCreated += (_, _) => palette.ApplyTitle(this);
        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(24, 17, 24, 17), Dock = DockStyle.Fill
        };
        layout.Controls.Add(new Label
        {
            Text = "Clear finished transfers?", Anchor = AnchorStyles.None, AutoSize = true,
            Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 4, 0, 10)
        });
        layout.Controls.Add(new Label
        {
            Text = "This removes finished transfers from the list.\nYour files and active transfers stay in place.",
            ForeColor = palette.Secondary, TextAlign = ContentAlignment.MiddleCenter, AutoSize = true,
            Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, 18)
        });
        var buttons = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.None, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, WrapContents = false
        };
        Button Add(string text, DialogResult result)
        {
            var button = new Button { Text = text, AutoSize = true, DialogResult = result, Padding = new Padding(12, 4, 12, 4), Margin = new Padding(5, 0, 5, 0) };
            palette.Style(button);
            buttons.Controls.Add(button);
            return button;
        }
        var cancel = Add("Cancel", DialogResult.Cancel);
        var clear = Add("Clear finished", DialogResult.OK);
        clear.ForeColor = palette.Blue;
        CancelButton = cancel;
        ActiveControl = null;
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Shown += (_, _) => cancel.Focus();
    }
}

// The direction line is decoration. Its full text is also exposed to readers.
internal sealed class TransferRoute : Control
{
    private string from, to, caption;
    private TransferTheme theme;
    private Color accent;
    internal TransferRoute()
    {
        DoubleBuffered = true;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    internal void Display(string peer, bool sending, bool staging, string counts, TransferTheme palette)
    {
        var next = (sending ? "Outgoing" : staging ? "Temporary" : "Incoming") + "  ·  " + counts + "  →";
        string a = sending ? "This PC" : peer, b = sending ? peer : "This PC";
        if (caption == next && from == a && to == b && theme == palette) return;
        from = a; to = b; caption = next; theme = palette;
        accent = staging ? palette.Secondary : sending ? palette.Blue : palette.Green;
        AccessibleName = from + " to " + to + ", " + caption;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (caption == null) return;
        var g = e.Graphics;
        int U(int units) => LogicalToDeviceUnits(units);
        using var bold = new Font(Font, FontStyle.Bold);
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        int gap = U(7), mid = Height / 2;
        int cap = Math.Min(Width / 2, TextRenderer.MeasureText(caption, Font).Width);
        int room = Math.Max(0, (Width - cap) / 2 - 2 * gap);
        using var divider = new Pen(theme.Border);
        using var line = new Pen(theme.Text, Math.Max(1, U(1)));
        void Device(string text, bool right)
        {
            int icon = U(17);
            int w = Math.Min(room, icon + gap + TextRenderer.MeasureText(text, bold).Width);
            int x = right ? Width - w : 0;
            g.DrawRectangle(line, x + 1, mid - U(7), icon - 2, U(11));
            g.DrawLine(line, x + icon / 2, mid + U(4), x + icon / 2, mid + U(7));
            g.DrawLine(line, x + icon / 4, mid + U(7), x + icon * 3 / 4, mid + U(7));
            TextRenderer.DrawText(g, text, bold, new Rectangle(x + icon + gap, 0, Math.Max(0, w - icon - gap), Height), theme.Text, flags);
            int edge = (Width - cap) / 2 - gap;
            if (right) g.DrawLine(divider, Width - edge, mid, x - gap, mid);
            else g.DrawLine(divider, w + gap, mid, edge, mid);
        }
        Device(from, false);
        Device(to, true);
        TextRenderer.DrawText(g, caption, Font, new Rectangle((Width - cap) / 2, 0, cap, Height), accent, flags | TextFormatFlags.HorizontalCenter);
    }
}

internal sealed class TransferMeter : ProgressBar
{
    private Color fill, track;
    internal TransferMeter()
    {
        Maximum = 1000;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    }
    protected override CreateParams CreateParams
    {
        get
        {
            var style = base.CreateParams;
            // The native progress control reserves a sunken border. Keep
            // all rows of pixels available for the flat progress rail.
            style.Style &= ~0x00800000; // WS_BORDER
            style.ExStyle &= ~(0x200 | 0x20000); // WS_EX_CLIENTEDGE | WS_EX_STATICEDGE
            return style;
        }
    }

    internal void PaintValue(int value, Color color, TransferTheme palette)
    {
        if (fill == color && track == palette.Border && Value == value) return;
        fill = color; track = palette.Border;
        Value = value;
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(track);
        using var brush = new SolidBrush(fill);
        e.Graphics.FillRectangle(brush, 0, 0, Width * Value / Maximum, Height);
    }
}
